//! 端末の操作（ポインタ・スクロール）を、Mac のマウスの入力にする。
//!
//! 受け付けるかどうかは Mac 側だけで決め、端末には知らせない。純粋な部分（解析・座標・ボタンの差分）と、
//! CGEvent を作って入れる薄い部分を分けてある。

use std::ffi::c_void;
use std::sync::atomic::Ordering;
use std::thread;
use std::time::{Duration, Instant};

use objc2::rc::autoreleasepool;
use objc2::{class, msg_send, sel};
use objc2_app_kit::{NSApplicationActivationOptions, NSRunningApplication};
use objc2_core_foundation::{CFBoolean, CFDictionary, CFString, CGPoint, CGRect};
use objc2_core_graphics::{
    kCGWindowBounds, CGDisplayBounds, CGEvent, CGEventField, CGEventTapLocation, CGEventType,
    CGMouseButton, CGRectMakeWithDictionaryRepresentation, CGScrollEventUnit,
    CGSessionCopyCurrentDictionary, CGWindowListCopyWindowInfo, CGWindowListOption,
};
use objc2_foundation::NSObjectProtocol as _;
use objc2_screen_capture_kit::{SCContentFilter, SCShareableContentStyle};
use serde_json::Value;
use tauri_plugin_opener::OpenerExt as _;

use super::{wire, Hub};
use crate::server::lock;
use crate::text;

/// 許可とロックの確認は、移動のたびには呼ばない。
const GATE_TTL: Duration = Duration::from_secs(1);
/// 共有しているウインドウのアプリが前面かどうかの確認は、移動のたびには呼ばない。
const FRONT_CHECK_INTERVAL: Duration = Duration::from_millis(250);
/// 手のレイは揺れるので、ダブルクリックと見なす距離は macOS の既定より広くとる（ポイント）。
const DOUBLE_CLICK_RADIUS: f64 = 12.0;
/// 端末の「正は中身が右・下へ動く向き」を、CGEvent のスクロールの符号へ直す係数。
const WHEEL_SIGN: f64 = 1.0;
const LEFT: u8 = 1;
const RIGHT: u8 = 2;

pub type Point = (f64, f64);

// ── 共有の対象 ──

#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Target {
    Display(u32),
    Window {
        id: u32,
        pid: i32,
    },
    /// 取れなかったもの。操作は受けない。
    Unknown,
}

impl Target {
    /// ピッカーが返したフィルターから。`includedDisplays` などは macOS 15.2 以上。
    pub fn of(filter: &SCContentFilter) -> Target {
        unsafe {
            match filter.style() {
                SCShareableContentStyle::Display
                    if filter.respondsToSelector(sel!(includedDisplays)) =>
                {
                    // 映像と座標の基準が決まらないので、ちょうど 1 つのときだけ受ける
                    let displays = filter.includedDisplays();
                    match (displays.count() == 1)
                        .then(|| displays.iter().next())
                        .flatten()
                    {
                        Some(d) => Target::Display(d.displayID()),
                        None => Target::Unknown,
                    }
                }
                SCShareableContentStyle::Window
                    if filter.respondsToSelector(sel!(includedWindows)) =>
                {
                    let windows = filter.includedWindows();
                    (windows.count() == 1)
                        .then(|| windows.iter().next())
                        .flatten()
                        .and_then(|w| {
                            Some(Target::Window {
                                id: w.windowID(),
                                pid: w.owningApplication()?.processID(),
                            })
                        })
                        .unwrap_or(Target::Unknown)
                }
                _ => Target::Unknown,
            }
        }
    }
}

// ── 受信 ──

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Pointer {
    pub x: f64,
    pub y: f64,
    pub buttons: u8,
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Scroll {
    pub x: f64,
    pub y: f64,
    pub dx: f64,
    pub dy: f64,
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Input {
    Pointer(Pointer),
    Scroll(Scroll),
    Leave,
}

fn number(v: &Value, key: &str) -> Option<f64> {
    v.get(key)?.as_f64().filter(|n| n.is_finite())
}

/// 壊れた本文・数でない値のフレームは `None`（捨てる）。知らないキーとボタンのビットは無視する。
pub fn parse(kind: u8, body: &[u8]) -> Option<Input> {
    if kind == wire::LEAVE {
        return Some(Input::Leave);
    }
    let v: Value = serde_json::from_slice(body).ok()?;
    let at = |key| number(&v, key).map(|n| n.clamp(0.0, 1.0));
    let delta = |key| number(&v, key).map(|n| n.clamp(-1.0, 1.0));
    match kind {
        wire::POINTER => Some(Input::Pointer(Pointer {
            x: at("x")?,
            y: at("y")?,
            buttons: (v.get("buttons")?.as_u64()? & u64::from(LEFT | RIGHT)) as u8,
        })),
        wire::SCROLL => Some(Input::Scroll(Scroll {
            x: at("x")?,
            y: at("y")?,
            dx: delta("dx")?,
            dy: delta("dy")?,
        })),
        _ => None,
    }
}

// ── 座標 ──

/// グローバル座標（ポイント、左上原点）の矩形。
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Rect {
    pub x: f64,
    pub y: f64,
    pub w: f64,
    pub h: f64,
}

impl Rect {
    fn from_cg(r: CGRect) -> Option<Rect> {
        let r = Rect {
            x: r.origin.x,
            y: r.origin.y,
            w: r.size.width,
            h: r.size.height,
        };
        (r.w > 0.0 && r.h > 0.0).then_some(r)
    }
}

/// 映像に縦横比を保って収まった中身が、映像の幅・高さに占める割合。中央に置かれる。
fn content_fraction(rect: Rect, video: (u32, u32)) -> Option<(f64, f64)> {
    if rect.w <= 0.0 || rect.h <= 0.0 || video.0 == 0 || video.1 == 0 {
        return None;
    }
    let video_aspect = f64::from(video.0) / f64::from(video.1);
    let content_aspect = rect.w / rect.h;
    Some(if content_aspect > video_aspect {
        (1.0, video_aspect / content_aspect)
    } else {
        (content_aspect / video_aspect, 1.0)
    })
}

/// 映像の上の位置（0..1）を今のグローバル座標へ。余白を指した位置は中身の端に寄せる。
pub fn to_global(rect: Rect, video: (u32, u32), x: f64, y: f64) -> Option<Point> {
    let (fw, fh) = content_fraction(rect, video)?;
    let u = ((x - (1.0 - fw) / 2.0) / fw).clamp(0.0, 1.0);
    let v = ((y - (1.0 - fh) / 2.0) / fh).clamp(0.0, 1.0);
    // 右・下の端は 1 ポイント内側に留め、隣の画面やウインドウの外へはみ出させない
    Some((
        rect.x + u * (rect.w - 1.0).max(0.0),
        rect.y + v * (rect.h - 1.0).max(0.0),
    ))
}

/// スクロールの量（映像に対する比）を、中身のポイントへ。
pub fn scroll_points(rect: Rect, video: (u32, u32), dx: f64, dy: f64) -> Option<(f64, f64)> {
    let (fw, fh) = content_fraction(rect, video)?;
    Some((dx / fw * rect.w, dy / fh * rect.h))
}

// ── ボタンの差分 → イベント ──

#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Button {
    Left,
    Right,
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Action {
    Move,
    Drag(Button),
    /// 押下。`clickState` を伴う。
    Down(Button, i64),
    Up(Button, i64),
}

pub struct Plan {
    /// 離れた状態からの最初のポインタ。
    pub activate: bool,
    pub actions: Vec<Action>,
}

#[derive(Default)]
struct Clicks {
    last: Option<(Instant, Point, Button)>,
    count: i64,
    held: [i64; 2],
}

fn distance(a: Point, b: Point) -> f64 {
    (a.0 - b.0).hypot(a.1 - b.1)
}

impl Clicks {
    fn press(&mut self, button: Button, at: Point, now: Instant, interval: Duration) -> i64 {
        let again = self.last.is_some_and(|(t, p, b)| {
            b == button
                && now.saturating_duration_since(t) <= interval
                && distance(p, at) <= DOUBLE_CLICK_RADIUS
        });
        self.count = if again { self.count + 1 } else { 1 };
        self.last = Some((now, at, button));
        self.held[button as usize] = self.count;
        self.count
    }

    fn release(&self, button: Button) -> i64 {
        self.held[button as usize].max(1)
    }
}

/// 視聴者 1 人ぶんの状態。接続の始まりは中にいない。
#[derive(Default)]
pub struct Session {
    buttons: u8,
    last: Option<Point>,
    inside: bool,
    clicks: Clicks,
    carry: (f64, f64),
}

const BUTTONS: [(u8, Button); 2] = [(LEFT, Button::Left), (RIGHT, Button::Right)];

impl Session {
    pub fn leave(&mut self) {
        self.inside = false;
    }

    /// カーソルが動くときの移動。押している間はドラッグになる。
    pub fn moved(&mut self, at: Point) -> Option<Action> {
        if self.last == Some(at) {
            return None;
        }
        self.last = Some(at);
        Some(if self.buttons & LEFT != 0 {
            Action::Drag(Button::Left)
        } else if self.buttons & RIGHT != 0 {
            Action::Drag(Button::Right)
        } else {
            Action::Move
        })
    }

    pub fn pointer(&mut self, buttons: u8, at: Point, now: Instant, interval: Duration) -> Plan {
        let activate = !self.inside;
        self.inside = true;
        let mut actions: Vec<Action> = self.moved(at).into_iter().collect();
        for (bit, button) in BUTTONS {
            let (was, is) = (self.buttons & bit != 0, buttons & bit != 0);
            if is && !was {
                actions.push(Action::Down(
                    button,
                    self.clicks.press(button, at, now, interval),
                ));
            } else if was && !is {
                actions.push(Action::Up(button, self.clicks.release(button)));
            }
        }
        self.buttons = buttons;
        Plan { activate, actions }
    }

    /// 押されたままのボタンを離す。最後の点と、入れるイベント。
    pub fn release(&mut self) -> Option<(Point, Vec<Action>)> {
        let at = self.last?;
        let actions: Vec<Action> = BUTTONS
            .iter()
            .filter(|(bit, _)| self.buttons & bit != 0)
            .map(|(_, b)| Action::Up(*b, self.clicks.release(*b)))
            .collect();
        self.buttons = 0;
        (!actions.is_empty()).then_some((at, actions))
    }

    /// ポイントを整数に丸め、端数は次へ持ち越す。`(縦, 横)`。
    pub fn wheel(&mut self, dx: f64, dy: f64) -> Option<(i32, i32)> {
        let vertical = take(&mut self.carry.1, dy * WHEEL_SIGN);
        let horizontal = take(&mut self.carry.0, dx * WHEEL_SIGN);
        (vertical != 0 || horizontal != 0).then_some((vertical, horizontal))
    }
}

fn take(carry: &mut f64, amount: f64) -> i32 {
    let total = *carry + amount;
    let whole = total.trunc().clamp(-1e6, 1e6);
    *carry = total - whole;
    whole as i32
}

// ── CGEvent ──

fn post_action(action: Action, at: Point) {
    let (kind, button, click) = match action {
        Action::Move => (CGEventType::MouseMoved, CGMouseButton::Left, None),
        Action::Drag(Button::Left) => (CGEventType::LeftMouseDragged, CGMouseButton::Left, None),
        Action::Drag(Button::Right) => (CGEventType::RightMouseDragged, CGMouseButton::Right, None),
        Action::Down(Button::Left, n) => (CGEventType::LeftMouseDown, CGMouseButton::Left, Some(n)),
        Action::Down(Button::Right, n) => {
            (CGEventType::RightMouseDown, CGMouseButton::Right, Some(n))
        }
        Action::Up(Button::Left, n) => (CGEventType::LeftMouseUp, CGMouseButton::Left, Some(n)),
        Action::Up(Button::Right, n) => (CGEventType::RightMouseUp, CGMouseButton::Right, Some(n)),
    };
    let point = CGPoint { x: at.0, y: at.1 };
    let Some(event) = CGEvent::new_mouse_event(None, kind, point, button) else {
        return;
    };
    if let Some(n) = click {
        CGEvent::set_integer_value_field(Some(&event), CGEventField::MouseEventClickState, n);
    }
    CGEvent::post(CGEventTapLocation::HIDEventTap, Some(&event));
}

fn post_scroll(vertical: i32, horizontal: i32) {
    if let Some(event) =
        CGEvent::new_scroll_wheel_event2(None, CGScrollEventUnit::Pixel, 2, vertical, horizontal, 0)
    {
        CGEvent::post(CGEventTapLocation::HIDEventTap, Some(&event));
    }
}

// 読み取りスレッドは接続の間終わらないので、AppKit を呼ぶところはプールで包む（→ knowledge/agent.md）。

fn double_click_interval() -> Duration {
    // SAFETY: 引数の無いクラスメソッド。
    let secs: f64 = autoreleasepool(|_| unsafe { msg_send![class!(NSEvent), doubleClickInterval] });
    Duration::from_secs_f64(if secs.is_finite() {
        secs.clamp(0.1, 5.0)
    } else {
        0.5
    })
}

/// 今のグローバル座標。ウインドウは動くので、イベントのたびに引く。
fn bounds(target: Target) -> Option<Rect> {
    match target {
        Target::Display(id) => Rect::from_cg(CGDisplayBounds(id)),
        Target::Window { id, .. } => unsafe {
            let list = CGWindowListCopyWindowInfo(CGWindowListOption::OptionIncludingWindow, id)?;
            if list.count() == 0 {
                return None;
            }
            let info = (list.value_at_index(0) as *const CFDictionary).as_ref()?;
            let dict = (info.value(kCGWindowBounds as *const CFString as *const c_void)
                as *const CFDictionary)
                .as_ref()?;
            let mut rect = CGRect::default();
            CGRectMakeWithDictionaryRepresentation(Some(dict), &mut rect)
                .then(|| Rect::from_cg(rect))?
        },
        Target::Unknown => None,
    }
}

fn screen_locked() -> bool {
    let Some(session) = CGSessionCopyCurrentDictionary() else {
        return false;
    };
    let key = CFString::from_str("CGSSessionScreenIsLocked");
    unsafe {
        (session.value(&*key as *const CFString as *const c_void) as *const CFBoolean)
            .as_ref()
            .is_some_and(|b| b.as_bool())
    }
}

/// 共有しているウインドウのアプリを前面に出す。`force` でなければ、前面に居るときは何もしない。
// ponytail: アプリ単位で前面に出すだけで、複数の窓を持つアプリでは対象の窓が奥に残りうる。
fn bring_to_front(target: Target, force: bool) {
    if let Target::Window { pid, .. } = target {
        autoreleasepool(|_| {
            if let Some(app) = NSRunningApplication::runningApplicationWithProcessIdentifier(pid) {
                if force || !app.isActive() {
                    app.activateWithOptions(NSApplicationActivationOptions::ActivateAllWindows);
                }
            }
        });
    }
}

/// 前面の確認をするか。押下は、入れる前に必ず確かめる。
fn front_check_due(last: Option<Instant>, now: Instant, pressing: bool) -> bool {
    pressing || last.is_none_or(|t| now.saturating_duration_since(t) >= FRONT_CHECK_INTERVAL)
}

// ── Hub ──

#[derive(Clone, Copy)]
struct Gate {
    allowed: bool,
    locked: bool,
}

impl Gate {
    fn now() -> Gate {
        Gate {
            allowed: crate::accessibility_trusted(),
            locked: screen_locked(),
        }
    }
}

#[derive(Default)]
pub(super) struct Control {
    /// 視聴者の世代と、その状態。
    session: Option<(u64, Session)>,
    gate: Option<(Instant, Gate)>,
    front_checked: Option<Instant>,
}

impl Hub {
    /// 端末から届いた操作。受け付ける条件が揃わなければ捨てる。
    pub(super) fn control_input(&self, generation: u64, kind: u8, body: &[u8]) {
        let Some(input) = parse(kind, body) else {
            return;
        };
        // 視聴者の入れ替えと後始末が同じロックの下で行われるので、古い視聴者の操作は入らない
        let mut control = lock(&self.control);
        if !self.is_viewer(generation) {
            return;
        }
        let Control {
            session,
            gate,
            front_checked,
        } = &mut *control;
        if session.as_ref().is_none_or(|(g, _)| *g != generation) {
            *session = Some((generation, Session::default()));
        }
        let Some((_, session)) = session.as_mut() else {
            return;
        };
        if input == Input::Leave {
            session.leave();
            return;
        }
        if !self.screen_control.load(Ordering::SeqCst) {
            return;
        }
        let Some((target, video)) = lock(&self.share)
            .as_ref()
            .and_then(|s| Some((s.target, s.size?)))
        else {
            return;
        };
        if target == Target::Unknown {
            return;
        }
        let gate = match gate {
            Some((at, g)) if at.elapsed() < GATE_TTL => *g,
            _ => {
                let g = Gate::now();
                *gate = Some((Instant::now(), g));
                g
            }
        };
        if gate.locked {
            return;
        }
        if !gate.allowed {
            let acts = match input {
                Input::Pointer(p) => p.buttons != 0,
                Input::Scroll(_) => true,
                Input::Leave => false,
            };
            if acts {
                self.control_denied();
            }
            return;
        }
        let Some(rect) = bounds(target) else {
            return;
        };
        match input {
            Input::Pointer(p) => {
                let Some(at) = to_global(rect, video, p.x, p.y) else {
                    return;
                };
                let now = Instant::now();
                let plan = session.pointer(p.buttons, at, now, double_click_interval());
                let pressing = plan.actions.iter().any(|a| matches!(a, Action::Down(..)));
                if plan.activate {
                    bring_to_front(target, true);
                    *front_checked = Some(now);
                } else if front_check_due(*front_checked, now, pressing) {
                    bring_to_front(target, false);
                    *front_checked = Some(now);
                }
                for action in plan.actions {
                    post_action(action, at);
                }
            }
            Input::Scroll(s) => {
                let (Some(at), Some((dx, dy))) = (
                    to_global(rect, video, s.x, s.y),
                    scroll_points(rect, video, s.dx, s.dy),
                ) else {
                    return;
                };
                if let Some(action) = session.moved(at) {
                    post_action(action, at);
                }
                if let Some((vertical, horizontal)) = session.wheel(dx, dy) {
                    post_scroll(vertical, horizontal);
                }
            }
            Input::Leave => {}
        }
    }

    /// 押されたままのボタンを、最後の点で離す。ロック中や許可が無い間は入れない。
    pub(super) fn control_release(&self) {
        Self::release_held(&mut lock(&self.control));
    }

    /// 視聴者が居なくなる・替わるとき、離してから状態を捨てる。
    pub(super) fn control_end(&self) {
        let mut control = lock(&self.control);
        Self::release_held(&mut control);
        control.session = None;
    }

    fn release_held(control: &mut Control) {
        let Some((_, session)) = control.session.as_mut() else {
            return;
        };
        let Some((at, actions)) = session.release() else {
            return;
        };
        let gate = Gate::now();
        if gate.allowed && !gate.locked {
            for action in actions {
                post_action(action, at);
            }
        }
    }

    /// 許可が無いまま操作が届いたとき。ログは共有ごとに 1 回、ダイアログは起動ごとに 1 回。
    fn control_denied(&self) {
        if !self.control_denied_logged.swap(true, Ordering::SeqCst) {
            self.log("Input from the device was discarded: Accessibility access is not allowed");
        }
        if self.control_access_asked.swap(true, Ordering::SeqCst) {
            return;
        }
        let app = self.app.clone();
        // 読み取りスレッドを止めない
        thread::spawn(move || {
            let t = text::current();
            if crate::mascot::confirm_blocking(
                &app,
                t.screen_title.into(),
                t.screen_control_needs_access.into(),
                t.screen_open_settings.into(),
                t.screen_close.into(),
            ) {
                let url = crate::privacy_pane_url(&crate::PrivacyPane::Accessibility);
                let _ = app.opener().open_url(url, None::<&str>);
            }
        });
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const VIDEO: (u32, u32) = (1920, 1080);

    fn rect(x: f64, y: f64, w: f64, h: f64) -> Rect {
        Rect { x, y, w, h }
    }

    fn pointer(body: &str) -> Option<Input> {
        parse(wire::POINTER, body.as_bytes())
    }

    #[test]
    fn front_check_is_throttled_except_for_presses() {
        let t0 = Instant::now();
        let soon = t0 + FRONT_CHECK_INTERVAL / 2;
        let later = t0 + FRONT_CHECK_INTERVAL;
        assert!(front_check_due(None, t0, false));
        assert!(!front_check_due(Some(t0), soon, false));
        assert!(front_check_due(Some(t0), later, false));
        assert!(front_check_due(Some(t0), soon, true));
    }

    #[test]
    fn parse_pointer() {
        assert_eq!(
            pointer(r#"{"x":0.25,"y":0.5,"buttons":1,"extra":true}"#),
            Some(Input::Pointer(Pointer {
                x: 0.25,
                y: 0.5,
                buttons: 1
            }))
        );
        // 知らないビットは落とす
        let Some(Input::Pointer(p)) = pointer(r#"{"x":0,"y":0,"buttons":15}"#) else {
            panic!("parse failed");
        };
        assert_eq!(p.buttons, 3);
    }

    #[test]
    fn parse_clamps_and_discards() {
        let Some(Input::Pointer(p)) = pointer(r#"{"x":-3,"y":9,"buttons":0}"#) else {
            panic!("parse failed");
        };
        assert_eq!((p.x, p.y), (0.0, 1.0));
        assert_eq!(pointer("not json"), None);
        assert_eq!(pointer(r#"{"x":0.5,"buttons":0}"#), None);
        assert_eq!(pointer(r#"{"x":null,"y":0.5,"buttons":0}"#), None);
        assert_eq!(pointer(r#"{"x":"0.5","y":0.5,"buttons":0}"#), None);
        assert_eq!(pointer(r#"{"x":1e999,"y":0.5,"buttons":0}"#), None);
        assert_eq!(pointer(r#"{"x":0.5,"y":0.5,"buttons":-1}"#), None);
        assert_eq!(parse(99, b"{}"), None);
    }

    #[test]
    fn parse_scroll_and_leave() {
        assert_eq!(
            parse(wire::SCROLL, br#"{"x":0.5,"y":0.5,"dx":-40,"dy":0.1}"#),
            Some(Input::Scroll(Scroll {
                x: 0.5,
                y: 0.5,
                dx: -1.0,
                dy: 0.1
            }))
        );
        assert_eq!(parse(wire::SCROLL, br#"{"x":0.5,"y":0.5,"dx":0}"#), None);
        assert_eq!(parse(wire::LEAVE, b""), Some(Input::Leave));
    }

    #[test]
    fn global_without_margin() {
        let r = rect(0.0, 0.0, 1920.0, 1080.0);
        assert_eq!(to_global(r, VIDEO, 0.0, 0.0), Some((0.0, 0.0)));
        assert_eq!(to_global(r, VIDEO, 1.0, 1.0), Some((1919.0, 1079.0)));
    }

    #[test]
    fn global_negative_origin() {
        let r = rect(-1440.0, -200.0, 1440.0, 810.0);
        assert_eq!(to_global(r, VIDEO, 0.0, 0.0), Some((-1440.0, -200.0)));
        let (x, y) = to_global(r, VIDEO, 0.5, 0.5).unwrap();
        assert!((x - (-1440.0 + 719.5)).abs() < 1e-9 && (y - (-200.0 + 404.5)).abs() < 1e-9);
    }

    #[test]
    fn global_pillarbox_clamps_to_edge() {
        // 縦長の中身は左右に余白ができ、余白を指すと中身の左右の端になる
        let r = rect(100.0, 50.0, 540.0, 1080.0);
        let (left, _) = to_global(r, VIDEO, 0.0, 0.5).unwrap();
        let (right, _) = to_global(r, VIDEO, 1.0, 0.5).unwrap();
        assert_eq!((left, right), (100.0, 100.0 + 539.0));
        let (x, _) = to_global(r, VIDEO, 0.5, 0.5).unwrap();
        assert!((x - (100.0 + 269.5)).abs() < 1e-9);
    }

    #[test]
    fn global_letterbox_clamps_to_edge() {
        let r = rect(0.0, 0.0, 1920.0, 540.0);
        let (_, top) = to_global(r, VIDEO, 0.5, 0.0).unwrap();
        let (_, bottom) = to_global(r, VIDEO, 0.5, 1.0).unwrap();
        assert_eq!((top, bottom), (0.0, 539.0));
    }

    #[test]
    fn global_rejects_empty() {
        assert_eq!(to_global(rect(0.0, 0.0, 0.0, 100.0), VIDEO, 0.5, 0.5), None);
        assert_eq!(
            to_global(rect(0.0, 0.0, 100.0, 100.0), (0, 0), 0.5, 0.5),
            None
        );
    }

    #[test]
    fn scroll_scales_by_content() {
        let r = rect(0.0, 0.0, 1920.0, 1080.0);
        let (dx, dy) = scroll_points(r, VIDEO, 0.1, -0.5).unwrap();
        assert!((dx - 192.0).abs() < 1e-9 && (dy + 540.0).abs() < 1e-9);
        // 縦長の中身は映像の幅の一部だけを占めるので、比は中身の幅に対して大きくなる
        let tall = rect(0.0, 0.0, 540.0, 1080.0);
        let (dx, dy) = scroll_points(tall, VIDEO, 0.0703125, 0.5).unwrap();
        assert!((dx - 135.0).abs() < 1e-9 && (dy - 540.0).abs() < 1e-9);
    }

    fn at(x: f64) -> Point {
        (x, 10.0)
    }

    const INTERVAL: Duration = Duration::from_millis(500);

    #[test]
    fn move_then_drag_then_release() {
        let now = Instant::now();
        let mut s = Session::default();
        let p = s.pointer(0, at(1.0), now, INTERVAL);
        assert!(p.activate);
        assert_eq!(p.actions, vec![Action::Move]);
        // 同じ位置・同じボタンでは何も入れない
        let p = s.pointer(0, at(1.0), now, INTERVAL);
        assert!(!p.activate);
        assert!(p.actions.is_empty());
        let p = s.pointer(1, at(1.0), now, INTERVAL);
        assert_eq!(p.actions, vec![Action::Down(Button::Left, 1)]);
        let p = s.pointer(1, at(5.0), now, INTERVAL);
        assert_eq!(p.actions, vec![Action::Drag(Button::Left)]);
        let p = s.pointer(0, at(5.0), now, INTERVAL);
        assert_eq!(p.actions, vec![Action::Up(Button::Left, 1)]);
    }

    #[test]
    fn press_and_move_in_one_sample() {
        let now = Instant::now();
        let mut s = Session::default();
        s.pointer(0, at(1.0), now, INTERVAL);
        // 移動は押す前の状態で入り、その後に押下
        let p = s.pointer(1, at(9.0), now, INTERVAL);
        assert_eq!(p.actions, vec![Action::Move, Action::Down(Button::Left, 1)]);
        // 離すと同時の移動は、押している間のドラッグになってから解放
        let p = s.pointer(0, at(20.0), now, INTERVAL);
        assert_eq!(
            p.actions,
            vec![Action::Drag(Button::Left), Action::Up(Button::Left, 1)]
        );
    }

    #[test]
    fn right_button() {
        let now = Instant::now();
        let mut s = Session::default();
        s.pointer(0, at(1.0), now, INTERVAL);
        let p = s.pointer(2, at(1.0), now, INTERVAL);
        assert_eq!(p.actions, vec![Action::Down(Button::Right, 1)]);
        let p = s.pointer(2, at(3.0), now, INTERVAL);
        assert_eq!(p.actions, vec![Action::Drag(Button::Right)]);
        let p = s.pointer(0, at(3.0), now, INTERVAL);
        assert_eq!(p.actions, vec![Action::Up(Button::Right, 1)]);
    }

    #[test]
    fn double_click_counts() {
        let t0 = Instant::now();
        let mut s = Session::default();
        let click = |s: &mut Session, t: Instant, x: f64| {
            let down = s.pointer(1, at(x), t, INTERVAL).actions;
            let up = s.pointer(0, at(x), t, INTERVAL).actions;
            (down, up)
        };
        let (down, up) = click(&mut s, t0, 1.0);
        assert_eq!(down.last(), Some(&Action::Down(Button::Left, 1)));
        assert_eq!(up, vec![Action::Up(Button::Left, 1)]);
        // 間隔内・距離内なら 2、さらに続けば 3
        let (down, up) = click(&mut s, t0 + Duration::from_millis(300), 4.0);
        assert_eq!(down.last(), Some(&Action::Down(Button::Left, 2)));
        assert_eq!(up, vec![Action::Up(Button::Left, 2)]);
        let (down, _) = click(&mut s, t0 + Duration::from_millis(600), 4.0);
        assert_eq!(down.last(), Some(&Action::Down(Button::Left, 3)));
        // 間隔を超えたら 1 に戻る
        let (down, _) = click(&mut s, t0 + Duration::from_millis(1300), 4.0);
        assert_eq!(down.last(), Some(&Action::Down(Button::Left, 1)));
        // 距離が遠ければ 1 に戻る
        let (down, _) = click(
            &mut s,
            t0 + Duration::from_millis(1400),
            4.0 + DOUBLE_CLICK_RADIUS + 1.0,
        );
        assert_eq!(down.last(), Some(&Action::Down(Button::Left, 1)));
    }

    #[test]
    fn other_button_resets_count() {
        let now = Instant::now();
        let mut s = Session::default();
        s.pointer(1, at(1.0), now, INTERVAL);
        s.pointer(0, at(1.0), now, INTERVAL);
        let p = s.pointer(2, at(1.0), now, INTERVAL);
        assert_eq!(p.actions, vec![Action::Down(Button::Right, 1)]);
    }

    #[test]
    fn leave_activates_again() {
        let now = Instant::now();
        let mut s = Session::default();
        assert!(s.pointer(0, at(1.0), now, INTERVAL).activate);
        assert!(!s.pointer(0, at(2.0), now, INTERVAL).activate);
        s.leave();
        assert!(s.pointer(0, at(3.0), now, INTERVAL).activate);
    }

    #[test]
    fn release_held_buttons_once() {
        let now = Instant::now();
        let mut s = Session::default();
        assert_eq!(s.release(), None);
        s.pointer(3, at(7.0), now, INTERVAL);
        let (point, actions) = s.release().unwrap();
        assert_eq!(point, at(7.0));
        assert_eq!(
            actions,
            vec![Action::Up(Button::Left, 1), Action::Up(Button::Right, 1)]
        );
        assert_eq!(s.release(), None);
    }

    #[test]
    fn wheel_carries_fractions() {
        let sign = WHEEL_SIGN as i32;
        let mut s = Session::default();
        assert_eq!(s.wheel(0.0, 0.4), None);
        assert_eq!(s.wheel(0.0, 0.4), None);
        // 0.4 を 3 回で 1.2。1 を出し、残りの 0.2 は持ち越す
        assert_eq!(s.wheel(0.0, 0.4), Some((sign, 0)));
        assert_eq!(s.wheel(0.0, 0.8), Some((sign, 0)));
        // 横も同じ。-2.5 は -2 を出して -0.5 を持ち越す
        assert_eq!(s.wheel(-2.5, 0.0), Some((0, -2 * sign)));
        assert_eq!(s.wheel(-0.5, 0.0), Some((0, -sign)));
    }
}
