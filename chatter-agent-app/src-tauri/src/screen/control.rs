//! 端末の操作（ポインタ・スクロール・キー）を、Mac のマウスとキーボードの入力にする。
//!
//! 受け付けるかどうかは Mac 側だけで決め、端末には知らせない。純粋な部分（解析・座標・ボタンの差分）と、
//! CGEvent を作って入れる薄い部分を分けてある。

use std::ffi::{c_void, CStr};
use std::sync::atomic::Ordering;
use std::sync::{Arc, OnceLock};
use std::thread;
use std::time::{Duration, Instant};

use objc2::rc::autoreleasepool;
use objc2::{class, msg_send, sel};
use objc2_app_kit::{NSApplicationActivationOptions, NSRunningApplication};
use objc2_core_foundation::{CFBoolean, CFDictionary, CFNumber, CFString, CGPoint, CGRect};
use objc2_core_graphics::{
    kCGWindowBounds, kCGWindowIsOnscreen, kCGWindowLayer, kCGWindowNumber, kCGWindowOwnerPID,
    CGDisplayBounds, CGEvent, CGEventField, CGEventFlags, CGEventSource, CGEventSourceStateID,
    CGEventTapLocation, CGEventType, CGMouseButton, CGRectMakeWithDictionaryRepresentation,
    CGScrollEventUnit, CGSessionCopyCurrentDictionary, CGWindowListCopyWindowInfo,
    CGWindowListOption,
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
/// キーを入れる前に前面化を待つ間隔と上限。
const FRONT_WAIT_STEP: Duration = Duration::from_millis(10);
const FRONT_WAIT_MAX: Duration = Duration::from_millis(200);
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
                SCShareableContentStyle::Window => {
                    let windows = super::windows::included(filter);
                    match windows.as_slice() {
                        [w] => w
                            .owningApplication()
                            .map(|app| Target::Window {
                                id: w.windowID(),
                                pid: app.processID(),
                            })
                            .unwrap_or(Target::Unknown),
                        _ => Target::Unknown,
                    }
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
    /// `code` は Linux の入力イベントのキーコード。
    Key {
        code: u16,
        down: bool,
    },
    Leave,
}

fn number(v: &Value, key: &str) -> Option<f64> {
    v.get(key)?.as_f64().filter(|n| n.is_finite())
}

/// 送り先の映像の番号と操作。壊れた本文・数でない値・番号の無いフレームは `None`（捨てる）。
/// 知らないキーとボタンのビットは無視する。キーの解放だけは番号を見ない（押されたまま残さないため）。
pub fn parse(kind: u8, body: &[u8]) -> Option<(u32, Input)> {
    let v: Value = serde_json::from_slice(body).ok()?;
    let stream = wire::stream_of(&v);
    let at = |key| number(&v, key).map(|n| n.clamp(0.0, 1.0));
    let delta = |key| number(&v, key).map(|n| n.clamp(-1.0, 1.0));
    match kind {
        wire::LEAVE => Some((stream?, Input::Leave)),
        wire::POINTER => Some((
            stream?,
            Input::Pointer(Pointer {
                x: at("x")?,
                y: at("y")?,
                buttons: (v.get("buttons")?.as_u64()? & u64::from(LEFT | RIGHT)) as u8,
            }),
        )),
        wire::SCROLL => Some((
            stream?,
            Input::Scroll(Scroll {
                x: at("x")?,
                y: at("y")?,
                dx: delta("dx")?,
                dy: delta("dy")?,
            }),
        )),
        wire::KEY => {
            let code = v
                .get("code")?
                .as_u64()
                .filter(|c| (1..=0x2FF).contains(c))?;
            let down = v.get("down")?.as_bool()?;
            let stream = if down { stream? } else { stream.unwrap_or(0) };
            Some((
                stream,
                Input::Key {
                    code: code as u16,
                    down,
                },
            ))
        }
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
    pub(super) fn from_cg(r: CGRect) -> Option<Rect> {
        let r = Rect {
            x: r.origin.x,
            y: r.origin.y,
            w: r.size.width,
            h: r.size.height,
        };
        (r.w > 0.0 && r.h > 0.0).then_some(r)
    }

    fn contains(&self, (x, y): Point) -> bool {
        x >= self.x && x < self.x + self.w && y >= self.y && y < self.y + self.h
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

// ── キー ──

/// Linux の入力イベントのキーコードを macOS の仮想キーコードへ。物理的な位置で対応づける。
/// 知らないキーは `None`（捨てる）。
fn mac_key(code: u16) -> Option<u16> {
    Some(match code {
        // 英字
        30 => 0x00,
        31 => 0x01,
        32 => 0x02,
        33 => 0x03,
        35 => 0x04,
        34 => 0x05,
        44 => 0x06,
        45 => 0x07,
        46 => 0x08,
        47 => 0x09,
        48 => 0x0B,
        16 => 0x0C,
        17 => 0x0D,
        18 => 0x0E,
        19 => 0x0F,
        21 => 0x10,
        20 => 0x11,
        24 => 0x1F,
        22 => 0x20,
        23 => 0x22,
        25 => 0x23,
        38 => 0x25,
        36 => 0x26,
        37 => 0x28,
        49 => 0x2D,
        50 => 0x2E,
        // 数字
        2 => 0x12,
        3 => 0x13,
        4 => 0x14,
        5 => 0x15,
        6 => 0x17,
        7 => 0x16,
        8 => 0x1A,
        9 => 0x1C,
        10 => 0x19,
        11 => 0x1D,
        // 記号
        12 => 0x1B,
        13 => 0x18,
        26 => 0x21,
        27 => 0x1E,
        43 => 0x2A,
        39 => 0x29,
        40 => 0x27,
        41 => 0x32,
        51 => 0x2B,
        52 => 0x2F,
        53 => 0x2C,
        86 => 0x0A,
        // 制御
        1 => 0x35,
        14 => 0x33,
        15 => 0x30,
        28 => 0x24,
        57 => 0x31,
        58 => 0x39,
        110 => 0x72,
        111 => 0x75,
        102 => 0x73,
        107 => 0x77,
        104 => 0x74,
        109 => 0x79,
        105 => 0x7B,
        106 => 0x7C,
        108 => 0x7D,
        103 => 0x7E,
        // PC のキーボードでは PrintScreen / ScrollLock / Pause を F13〜F15 として扱う
        99 => 0x69,
        70 => 0x6B,
        119 => 0x71,
        // 修飾。Android XR は Meta をシステムのショートカットに取って端末のアプリへ渡さないので、
        // その隣の左 Alt を ⌘ にする。⌥ は右 Alt だけになる
        29 => 0x3B,
        97 => 0x3E,
        42 => 0x38,
        54 => 0x3C,
        56 => 0x37,
        100 => 0x3D,
        125 => 0x37,
        126 => 0x36,
        // F キー
        59 => 0x7A,
        60 => 0x78,
        61 => 0x63,
        62 => 0x76,
        63 => 0x60,
        64 => 0x61,
        65 => 0x62,
        66 => 0x64,
        67 => 0x65,
        68 => 0x6D,
        87 => 0x67,
        88 => 0x6F,
        183 => 0x69,
        184 => 0x6B,
        185 => 0x71,
        186 => 0x6A,
        187 => 0x40,
        188 => 0x4F,
        189 => 0x50,
        190 => 0x5A,
        // テンキー
        69 => 0x47,
        98 => 0x4B,
        55 => 0x43,
        74 => 0x4E,
        78 => 0x45,
        96 => 0x4C,
        83 => 0x41,
        117 => 0x51,
        82 => 0x52,
        79 => 0x53,
        80 => 0x54,
        81 => 0x55,
        75 => 0x56,
        76 => 0x57,
        77 => 0x58,
        71 => 0x59,
        72 => 0x5B,
        73 => 0x5C,
        95 => 0x5F,
        // 日本語。かな（0x68）と英数（0x66）
        124 => 0x5D,
        89 => 0x5E,
        122 | 92 | 93 => 0x68,
        123 | 94 => 0x66,
        _ => return None,
    })
}

/// 修飾キーの仮想キーコードから、それが立てるフラグと左右のビット。
/// 実キーのイベントと同じ値にするため、左右のビットも持つ。
fn modifier_of_vk(vk: u16) -> Option<CGEventFlags> {
    let (mask, side) = match vk {
        0x38 => (CGEventFlags::MaskShift, 0x2),
        0x3C => (CGEventFlags::MaskShift, 0x4),
        0x3B => (CGEventFlags::MaskControl, 0x1),
        0x3E => (CGEventFlags::MaskControl, 0x2000),
        0x3A => (CGEventFlags::MaskAlternate, 0x20),
        0x3D => (CGEventFlags::MaskAlternate, 0x40),
        0x37 => (CGEventFlags::MaskCommand, 0x8),
        0x36 => (CGEventFlags::MaskCommand, 0x10),
        _ => return None,
    };
    Some(CGEventFlags(mask.0 | side))
}

fn vk_text(code: u16) -> String {
    mac_key(code).map_or_else(|| "none".into(), |vk| format!("0x{vk:02X}"))
}

/// 板 `stream` に Mac のカーソルを描くか。端末のポインタが板の中身を指している間は、
/// 端末が自分で矢印を描くので、遅れて動く映像のカーソルと重ならないよう全部に描かない。
/// 指していないときは、操作中の板があればそこだけ。
/// まだ操作していない・その板の共有が終わっているときは全部に描く。
fn shows_cursor(inside: bool, active: Option<u32>, live: &[u32], stream: u32) -> bool {
    !inside && active.is_none_or(|a| a == stream || !live.contains(&a))
}

/// OS の修飾状態のうち、Session が持っていないもの（デバイス非依存のビット）。
fn stray_modifiers(os: u64, held: u64) -> u64 {
    os & MODIFIERS & !held
}

/// Linux のキーコードが修飾キーなら、立てるフラグ。
fn modifier_flag(code: u16) -> Option<CGEventFlags> {
    mac_key(code).and_then(modifier_of_vk)
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct KeyEvent {
    pub vk: u16,
    pub down: bool,
    pub repeat: bool,
    /// このキー自身の押下・解放を反映した後の修飾の状態。
    pub flags: CGEventFlags,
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
    /// ポインタが最後に居た映像の番号。
    stream: Option<u32>,
    /// 押されているキー（入力イベントのコード）。押した順。
    keys: Vec<u16>,
    /// 入れなかった押下のボタン。離すまでは押していないことにする。
    swallowed: u8,
    /// 板の中身から離れた時刻。猶予が過ぎるまでは、まだ指している扱いのまま。
    left_at: Option<Instant>,
}

/// 板の中身から離れてから、カーソルを映像へ戻すまでの猶予。縁での手のぶれや、別の板へ移る間に
/// 映像のカーソルが点滅しないようにする。
const LEAVE_GRACE: Duration = Duration::from_millis(300);

const BUTTONS: [(u8, Button); 2] = [(LEFT, Button::Left), (RIGHT, Button::Right)];

impl Session {
    pub fn leave(&mut self) {
        self.inside = false;
        self.left_at = None;
    }

    /// `stream` の中身から離れた。今ポインタが居る番号で、指している間なら猶予を始める（始めたか）。
    /// 猶予の間は指している扱いのままで、戻る側のポインタが来れば取り消される。
    pub fn begin_leave(&mut self, stream: u32, now: Instant) -> bool {
        if self.stream != Some(stream) || !self.inside || self.left_at.is_some() {
            return false;
        }
        self.left_at = Some(now);
        true
    }

    /// 猶予が終わるまでの残り。`None` は猶予中でない、ゼロは終わっている。
    pub fn leave_wait(&self, now: Instant) -> Option<Duration> {
        self.left_at
            .map(|t| (t + LEAVE_GRACE).saturating_duration_since(now))
    }

    /// カーソルの描き分けを決める状態（最後の板, 指している間か）。
    pub fn cursor_state(&self) -> (Option<u32>, bool) {
        (self.stream, self.inside)
    }

    /// `stream` の共有が終わる・選び直される。ポインタが居たのがその番号なら、押されたままのボタンを
    /// 最後の点で離し、次のポインタで前面に出し直す。キーは共有でなく接続に付くので触らない。
    pub fn end_stream(&mut self, stream: u32) -> Option<(Point, Vec<Action>)> {
        if self.stream != Some(stream) {
            return None;
        }
        self.leave();
        self.carry = (0.0, 0.0);
        self.release()
    }

    /// `stream` のポインタが届いた。前のポインタと違う番号なら、前の番号からは離れた扱いにして、
    /// 押されたままのボタンを前の最後の点で離す（最後の点と、入れるイベント）。
    pub fn enter(&mut self, stream: u32) -> Option<(Point, Vec<Action>)> {
        let previous = self.stream.replace(stream);
        if previous.is_none_or(|p| p == stream) {
            return None;
        }
        self.leave();
        self.carry = (0.0, 0.0);
        self.release()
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

    /// `buttons` が、左か右を新たに押すか。
    pub fn presses(&self, buttons: u8) -> bool {
        (buttons & !self.buttons) & (LEFT | RIGHT) != 0
    }

    /// 届いたボタンから、入れなかった押下を除く。離されたものは忘れる。
    pub fn unswallowed(&mut self, buttons: u8) -> u8 {
        self.swallowed &= buttons;
        buttons & !self.swallowed
    }

    /// 今の押下を入れない。押したまま動いても、離すまで押下にしない。
    pub fn swallow(&mut self, buttons: u8) {
        self.swallowed |= buttons & !self.buttons & (LEFT | RIGHT);
    }

    pub fn pointer(&mut self, buttons: u8, at: Point, now: Instant, interval: Duration) -> Plan {
        let activate = !self.inside;
        self.inside = true;
        self.left_at = None;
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

    /// 押されているキーから作る修飾の状態（左右のビット込み）。マウスのイベントにも付ける。
    pub fn flags(&self) -> CGEventFlags {
        self.keys
            .iter()
            .filter_map(|c| modifier_flag(*c))
            .fold(CGEventFlags::empty(), |a, f| CGEventFlags(a.0 | f.0))
    }

    /// 押下・解放を状態へ反映する。知らないキーと、押されていないキーの解放は `None`。
    /// 押されたままのキーの押下はリピート。
    pub fn key(&mut self, code: u16, down: bool) -> Option<KeyEvent> {
        let vk = mac_key(code)?;
        let held = self.keys.contains(&code);
        // 直接繋いだキーボードは、修飾キーだけの押しっぱなしではリピートしない
        if down && held && modifier_flag(code).is_some() {
            return None;
        }
        if down && !held {
            self.keys.push(code);
        } else if !down {
            if !held {
                return None;
            }
            self.keys.retain(|c| *c != code);
        }
        Some(KeyEvent {
            vk,
            down,
            repeat: down && held,
            flags: self.flags(),
        })
    }

    /// 押されたままのキーを離す。修飾キーは最後。
    pub fn release_keys(&mut self) -> Vec<KeyEvent> {
        let mut codes = self.keys.clone();
        codes.sort_by_key(|c| modifier_flag(*c).is_some());
        codes
            .into_iter()
            .filter_map(|c| self.key(c, false))
            .collect()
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

/// キーが本来持つ fn（🌐）と NumericPad のビット。
/// fn: 矢印・Help・Home・End・PgUp・PgDn・Fwd Delete・F1〜F20。NumericPad: 矢印・テンキー。
fn native_flags(vk: u16) -> u64 {
    let function = matches!(
        vk,
        0x72..=0x7E
            | 0x60..=0x65
            | 0x67
            | 0x69
            | 0x6A
            | 0x6B
            | 0x6D
            | 0x6F
            | 0x71
            | 0x40
            | 0x4F
            | 0x50
            | 0x5A
    );
    let pad = matches!(
        vk,
        0x7B..=0x7E
            | 0x41
            | 0x43
            | 0x45
            | 0x47
            | 0x4B
            | 0x4C
            | 0x4E
            | 0x51..=0x59
            | 0x5B
            | 0x5C
            | 0x5F
    );
    let mut bits = 0;
    if function {
        bits |= CGEventFlags::MaskSecondaryFn.0;
    }
    if pad {
        bits |= CGEventFlags::MaskNumericPad.0;
    }
    bits
}

/// ⇧⌃⌥⌘（デバイス非依存のビット）。
const MODIFIERS: u64 = CGEventFlags::MaskShift.0
    | CGEventFlags::MaskControl.0
    | CGEventFlags::MaskAlternate.0
    | CGEventFlags::MaskCommand.0;
/// 修飾と、その左右のビット。
const MODIFIER_BITS: u64 = MODIFIERS | 0x207F;
/// 本来持つキーにだけ残すビット。
const NATIVE_ONLY: u64 = CGEventFlags::MaskSecondaryFn.0 | CGEventFlags::MaskNumericPad.0;

/// 生成時のフラグ（Caps Lock など）は消さずに、こちらの修飾を足す。
/// 生成時のフラグはホストの今の状態を引き継ぎ、投げたイベントのフラグがホストの状態になる。
/// ★ 修飾は Session だけで決める。生成時の修飾を残すと、一度ホストに紛れ込んだ修飾を以後のイベントが
///   投げ直し続け、そのキーを押して離すまで押されたまま残る。
/// ★ fn（SecondaryFn）と NumericPad は、本来持つキーにだけ残す。fn が残ると文字キーが 🌐 のショートカット
///   （🌐E で絵文字と記号、🌐D で音声入力）になり、NumericPad が残ると修飾を厳密に比べるアプリで
///   ⌘ のショートカットが一致しなくなる。
fn merged_flags(created: u64, ours: u64, native: u64) -> u64 {
    (created & !(NATIVE_ONLY | MODIFIER_BITS)) | (created & native) | ours
}

/// フラグを付ける。`native` はそのキーが本来持つビット（マウス・スクロールは 0）。本来持たない fn を外したら `true`。
fn add_flags(event: &CGEvent, flags: CGEventFlags, native: u64) -> bool {
    let created = CGEvent::flags(Some(event)).0;
    CGEvent::set_flags(
        Some(event),
        CGEventFlags(merged_flags(created, flags.0, native)),
    );
    created & CGEventFlags::MaskSecondaryFn.0 & !native != 0
}

fn post_action(action: Action, at: Point, flags: CGEventFlags) {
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
    add_flags(&event, flags, 0);
    CGEvent::post(CGEventTapLocation::HIDEventTap, Some(&event));
}

/// 本来持たない fn を外したら `true`（ホストに fn が残っている印）。
fn post_key(key: KeyEvent) -> bool {
    let Some(event) = CGEvent::new_keyboard_event(None, key.vk, key.down) else {
        return false;
    };
    let dropped = add_flags(&event, key.flags, native_flags(key.vk));
    if key.repeat {
        CGEvent::set_integer_value_field(Some(&event), CGEventField::KeyboardEventAutorepeat, 1);
    }
    CGEvent::post(CGEventTapLocation::HIDEventTap, Some(&event));
    dropped
}

fn post_scroll(vertical: i32, horizontal: i32, flags: CGEventFlags) {
    if let Some(event) =
        CGEvent::new_scroll_wheel_event2(None, CGScrollEventUnit::Pixel, 2, vertical, horizontal, 0)
    {
        add_flags(&event, flags, 0);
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

/// 動かしたウインドウの位置が変わるのを待つ間隔と回数。
const MOVE_POLL: Duration = Duration::from_millis(20);
const MOVE_CHECKS: usize = 10;

/// 動かしたウインドウの `bounds` が、動かす前の `from` から変わるのを待つ。変わらなければ `false`。
/// AX で動かしても、アプリが応えて `bounds` に出るまでに間がある。
pub(super) fn wait_until_moved(window: Target, from: Rect) -> bool {
    (0..MOVE_CHECKS).any(|i| {
        if i > 0 {
            thread::sleep(MOVE_POLL);
        }
        bounds(window).is_some_and(|r| r != from)
    })
}

/// 今のグローバル座標。ウインドウは動くので、イベントのたびに引く。
pub(super) fn bounds(target: Target) -> Option<Rect> {
    match target {
        Target::Display(id) => Rect::from_cg(CGDisplayBounds(id)),
        Target::Window { id, .. } => unsafe {
            let list = CGWindowListCopyWindowInfo(CGWindowListOption::OptionIncludingWindow, id)?;
            if list.count() == 0 {
                return None;
            }
            rect_of((list.value_at_index(0) as *const CFDictionary).as_ref()?)
        },
        Target::Unknown => None,
    }
}

/// 画面に出ている窓 `id` の `(layer, 矩形)`。出ていない・引けなければ `None`。
pub(super) fn layer_and_rect(id: u32) -> Option<(i64, Rect)> {
    unsafe {
        let list = CGWindowListCopyWindowInfo(CGWindowListOption::OptionIncludingWindow, id)?;
        if list.count() == 0 {
            return None;
        }
        let info = (list.value_at_index(0) as *const CFDictionary).as_ref()?;
        if !on_screen(info) {
            return None;
        }
        let layer = (info.value(kCGWindowLayer as *const CFString as *const c_void)
            as *const CFNumber)
            .as_ref()
            .and_then(|n| n.as_i64())
            .unwrap_or(0);
        Some((layer, rect_of(info)?))
    }
}

fn rect_of(info: &CFDictionary) -> Option<Rect> {
    let dict = unsafe {
        (info.value(kCGWindowBounds as *const CFString as *const c_void) as *const CFDictionary)
            .as_ref()?
    };
    let mut rect = CGRect::default();
    unsafe { CGRectMakeWithDictionaryRepresentation(Some(dict), &mut rect) }
        .then(|| Rect::from_cg(rect))?
}

/// ウインドウの矩形と、画面に出ているか。閉じられていれば `None`。
pub(super) type WindowState = Option<(Option<Rect>, bool)>;

fn on_screen(info: &CFDictionary) -> bool {
    unsafe {
        (info.value(kCGWindowIsOnscreen as *const CFString as *const c_void) as *const CFBoolean)
            .as_ref()
            .is_some_and(|b| b.as_bool())
    }
}

/// ウインドウ `id` の状態と、同じ一覧から `pid` が持つ画面に出ているウインドウの `(ID, レイヤー)`、
/// 画面に出ているかを問わず全ウインドウの持ち主。後ろの 2 つは `pid` があるときだけ集める。
/// ★ 最小化・隠したウインドウは `OptionIncludingWindow` では引けないので、全ウインドウの一覧から探す。
pub(super) fn window_scan(
    id: u32,
    pid: Option<i32>,
) -> (WindowState, Vec<(u32, i64)>, super::crop::Owners) {
    let Some(list) = CGWindowListCopyWindowInfo(CGWindowListOption::OptionAll, 0) else {
        return (None, Vec::new(), super::crop::Owners::new());
    };
    let mut state = None;
    let mut siblings = Vec::new();
    let mut windows = Vec::new();
    for i in 0..list.count() {
        let Some(info) = (unsafe { (list.value_at_index(i) as *const CFDictionary).as_ref() })
        else {
            continue;
        };
        let number = |key: &CFString| unsafe {
            (info.value(key as *const CFString as *const c_void) as *const CFNumber)
                .as_ref()
                .and_then(|n| n.as_i64())
        };
        let Some(window) = number(unsafe { kCGWindowNumber }) else {
            continue;
        };
        let owner = number(unsafe { kCGWindowOwnerPID });
        if pid.is_some() {
            windows.extend(
                owner
                    .and_then(|o| i32::try_from(o).ok())
                    .map(|o| (o, rect_of(info))),
            );
        }
        if window == id as i64 {
            let on_screen = on_screen(info);
            state = Some((rect_of(info), on_screen));
        } else if pid.is_some() && owner == pid.map(i64::from) && on_screen(info) {
            siblings.push((
                window as u32,
                number(unsafe { kCGWindowLayer }).unwrap_or(0),
            ));
        }
    }
    let owners = super::crop::owners(state.and_then(|(rect, _)| rect), windows);
    (state, siblings, owners)
}

/// 画面から消えた共有中のウインドウを戻す。消えている間は映像が来ない。
/// 戻せる・戻る途中・別の Space にある・最小化と閉じたのを見分けられないときは `true`。
/// `false` は、閉じたのに捨てずに残っているウインドウや、裏に回ったタブ。
pub(super) fn restore(target: Target) -> bool {
    let Target::Window { id, pid } = target else {
        return false;
    };
    let hidden = autoreleasepool(|_| {
        NSRunningApplication::runningApplicationWithProcessIdentifier(pid)
            .filter(|app| app.isHidden())
            .map(|app| app.unhide())
            .is_some()
    });
    keeps_window(hidden, || super::ax::unminimize(pid, id), || ordered_in(id))
}

/// 画面から消えて見える窓を、共有に残すか。
/// AX が使えない（最小化と閉じたのを見分けられない）・別の Space にある窓は残す。
/// AX の窓の一覧にも無く、どの Space でも前に出ていない窓だけが閉じられたものとして `false`。
fn keeps_window(
    hidden: bool,
    ax: impl FnOnce() -> Option<bool>,
    ordered_in: impl FnOnce() -> bool,
) -> bool {
    hidden
        || match ax() {
            None | Some(true) => true,
            Some(false) => ordered_in(),
        }
}

type MainConnection = unsafe extern "C" fn() -> i32;
type WindowIsOrderedIn = unsafe extern "C" fn(i32, u32, *mut u8) -> i32;

/// 窓がいずれかの Space で前に出ているか（非公開 API）。引けない・失敗したときは `true`。
fn ordered_in(id: u32) -> bool {
    static F: OnceLock<Option<(MainConnection, WindowIsOrderedIn)>> = OnceLock::new();
    let f = F.get_or_init(|| {
        let sym = |a: &CStr, b: &CStr| super::audio::symbol(a).or_else(|| super::audio::symbol(b));
        let conn = sym(c"CGSMainConnectionID", c"SLSMainConnectionID")?;
        let ordered = sym(c"CGSWindowIsOrderedIn", c"SLSWindowIsOrderedIn")?;
        // SAFETY: 実在するシンボルの型を、呼び側の宣言と揃えて読み替える。
        Some(unsafe {
            (
                std::mem::transmute::<*mut c_void, MainConnection>(conn.as_ptr()),
                std::mem::transmute::<*mut c_void, WindowIsOrderedIn>(ordered.as_ptr()),
            )
        })
    });
    let Some((conn, ordered)) = f else {
        return true;
    };
    let mut flag = 0u8;
    // SAFETY: 出力は有効な u8 へ。
    let status = unsafe { ordered(conn(), id, &mut flag) };
    status != 0 || flag != 0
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

/// 共有しているウインドウが前面か。AX で窓を判定できないときはアプリ単位。
fn is_front(app: &NSRunningApplication, id: u32) -> bool {
    app.isActive() && super::ax::is_focused(app.processIdentifier(), id).unwrap_or(true)
}

/// 共有しているウインドウを前面に出す。`force` でなければ、前面に居るときは何もしない。
/// 前面化を依頼したら true。
// ponytail: AX で窓を引けないとき（許可が無い・別の Space など）はアプリ単位で、対象の窓が奥に残りうる。
fn bring_to_front(target: Target, force: bool) -> bool {
    let Target::Window { id, pid } = target else {
        return false;
    };
    autoreleasepool(|_| {
        let Some(app) = NSRunningApplication::runningApplicationWithProcessIdentifier(pid) else {
            return false;
        };
        if !force && is_front(&app, id) {
            return false;
        }
        // 窓を先に出せたなら、アプリの他の窓までは引き上げない
        let options = if super::ax::raise(pid, id) {
            NSApplicationActivationOptions::empty()
        } else {
            NSApplicationActivationOptions::ActivateAllWindows
        };
        app.activateWithOptions(options);
        true
    })
}

/// 前面化の依頼は戻るだけなので、キーは対象の窓が前面に来るまで待ってから入れる。上限つき。
fn wait_until_active(target: Target) {
    let Target::Window { id, pid } = target else {
        return;
    };
    let start = Instant::now();
    while start.elapsed() < FRONT_WAIT_MAX {
        let active = autoreleasepool(|_| {
            NSRunningApplication::runningApplicationWithProcessIdentifier(pid)
                .is_none_or(|app| is_front(&app, id))
        });
        if active {
            return;
        }
        thread::sleep(FRONT_WAIT_STEP);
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
    pub(super) fn control_input(self: &Arc<Self>, generation: u64, kind: u8, body: &[u8]) {
        let Some((stream, input)) = parse(kind, body) else {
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
            if session.begin_leave(stream, Instant::now()) {
                self.start_restore();
            }
            return;
        }
        // 修飾キーの押されたままを追うための診断。打った文字は残さないので、修飾キーだけ。
        let modifier = match input {
            Input::Key { code, .. } => modifier_flag(code).map(|_| code),
            _ => None,
        };
        // キーは差分なので、解放を捨てると Mac で押されたまま残る。ゲートに依らず通す。
        if let Input::Key { code, down: false } = input {
            let key = session.key(code, false);
            if modifier.is_some() {
                self.log(&format!(
                    "Modifier release received: stream={stream} code={code} vk={} held={}",
                    vk_text(code),
                    key.is_some()
                ));
            }
            if let Some(key) = key {
                if post_key(key) {
                    self.key_fn_dropped(key.vk);
                }
            }
            return;
        }
        if !self.screen_control.load(Ordering::SeqCst) {
            if let Some(code) = modifier {
                self.modifier_dropped(stream, code, "control disabled");
            }
            return;
        }
        // 今の共有に無い番号の操作は捨てる
        let Some((target, video, transient, panel)) = ({
            let shares = lock(&self.shares);
            let panel = shares
                .iter()
                .find(|s| s.transient)
                .and_then(|s| s.window_id);
            shares
                .iter()
                .find(|s| s.stream == stream)
                .and_then(|s| Some((s.target, s.size?, s.transient, panel)))
        }) else {
            if let Some(code) = modifier {
                self.modifier_dropped(stream, code, "unknown stream");
            }
            return;
        };
        if target == Target::Unknown {
            if let Some(code) = modifier {
                self.modifier_dropped(stream, code, "unknown target");
            }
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
            if let Some(code) = modifier {
                self.modifier_dropped(stream, code, "screen locked");
            }
            return;
        }
        if !gate.allowed {
            if let Some(code) = modifier {
                self.modifier_dropped(stream, code, "accessibility not allowed");
            }
            let acts = match input {
                Input::Pointer(p) => p.buttons != 0,
                Input::Scroll(_) => true,
                Input::Key { .. } => true,
                Input::Leave => false,
            };
            if acts {
                self.control_denied();
            }
            return;
        }
        // キーは座標が要らない
        if let Input::Key { code, down } = input {
            let Some(key) = session.key(code, down) else {
                return;
            };
            if down && !key.repeat {
                // パネルの持ち主は最前面にならない。前面化にいくとパネルを壊す
                if !transient && bring_to_front(target, false) {
                    wait_until_active(target);
                }
                *front_checked = Some(Instant::now());
            }
            if modifier.is_some() {
                self.log(&format!(
                    "Modifier press posted: stream={stream} code={code} vk=0x{:02X}",
                    key.vk
                ));
            }
            if post_key(key) {
                self.key_fn_dropped(key.vk);
            }
            return;
        }
        let Some(rect) = bounds(target) else {
            return;
        };
        // ディスプレイを覆う間は映像の大きさが追いつかず、座標が合わない
        if transient && super::crop::covers_display(rect) {
            return;
        }
        let flags = session.flags();
        // 別の板へ移ったら、前の板で押されたままのボタンを離してから、新しい板の最初のポインタとして扱う
        let before = session.cursor_state();
        if matches!(input, Input::Pointer(_) | Input::Scroll(_)) {
            if let Some((at, actions)) = session.enter(stream) {
                for action in actions {
                    post_action(action, at, flags);
                }
            }
        }
        // ★ 描き分けの同期は適用が終わってから 1 回だけ。途中で同期すると、別の板へ移るたびに
        // 両方の板へ一瞬カーソルが戻り、設定の更新が余計に走る。
        'apply: {
            match input {
                Input::Pointer(p) => {
                    let Some(at) = to_global(rect, video, p.x, p.y) else {
                        break 'apply;
                    };
                    let now = Instant::now();
                    // 窓の板はパネルを描かないので、パネルの下に見えている位置を押すとパネルに入る。その範囲の押下は入れない。
                    // 前面のアプリを前面化し直しても、パネルは閉じない
                    let window = matches!(target, Target::Window { .. });
                    let buttons = session.unswallowed(p.buttons);
                    if panel.is_some_and(|id| {
                        window
                            && !transient
                            && session.presses(buttons)
                            && layer_and_rect(id).is_some_and(|(_, r)| r.contains(at))
                    }) {
                        session.swallow(buttons);
                        break 'apply;
                    }
                    let plan = session.pointer(buttons, at, now, double_click_interval());
                    let pressing = plan.actions.iter().any(|a| matches!(a, Action::Down(..)));
                    if pressing {
                        self.log_stray_modifiers(flags);
                    }
                    // パネルが出ている間は、ほかの板を指しただけでは前面化しない（前面化するとパネルが閉じる）。押したら合わせる
                    if !transient && (panel.is_none() || pressing) {
                        if plan.activate {
                            bring_to_front(target, true);
                            *front_checked = Some(now);
                        } else if front_check_due(*front_checked, now, pressing) {
                            bring_to_front(target, false);
                            *front_checked = Some(now);
                        }
                    }
                    for action in plan.actions {
                        post_action(action, at, flags);
                    }
                }
                Input::Scroll(s) => {
                    let (Some(at), Some((dx, dy))) = (
                        to_global(rect, video, s.x, s.y),
                        scroll_points(rect, video, s.dx, s.dy),
                    ) else {
                        break 'apply;
                    };
                    if let Some(action) = session.moved(at) {
                        post_action(action, at, flags);
                    }
                    if let Some((vertical, horizontal)) = session.wheel(dx, dy) {
                        post_scroll(vertical, horizontal, flags);
                    }
                }
                Input::Key { .. } | Input::Leave => {}
            }
        }
        self.sync_if_changed(before, session);
    }

    /// 猶予のあとにカーソルを戻す見張りを、無ければ 1 本だけ起こす。`control` を持って呼ぶ。
    fn start_restore(self: &Arc<Self>) {
        if self.restore_pending.swap(true, Ordering::SeqCst) {
            return;
        }
        let hub = Arc::clone(self);
        std::thread::spawn(move || hub.restore_after_grace());
    }

    /// 猶予が終わった離脱を確定させ、猶予中の離脱が無くなったら終わる。
    /// フラグを下ろすのは `control` を持ったまま。新しい離脱も `control` の下で始まるので、取りこぼさない。
    fn restore_after_grace(&self) {
        loop {
            let wait = {
                let mut control = lock(&self.control);
                let wait = control
                    .session
                    .as_ref()
                    .and_then(|(_, s)| s.leave_wait(Instant::now()));
                match wait {
                    None => {
                        self.restore_pending.store(false, Ordering::SeqCst);
                        return;
                    }
                    Some(d) if d.is_zero() => {
                        if let Some((_, s)) = control.session.as_mut() {
                            s.leave();
                            let (active, inside) = s.cursor_state();
                            self.sync_cursors(active, inside);
                        }
                        continue;
                    }
                    Some(d) => d,
                }
            };
            std::thread::sleep(wait);
        }
    }

    /// 視聴者が居なくなる・替わるとき、離してから状態を捨てる。
    pub(super) fn control_end(&self, reason: &str) {
        let mut control = lock(&self.control);
        let released = Self::release_held(&mut control);
        control.session = None;
        self.log_modifier_release(reason, &released);
        // 操作している板が無くなるので、全部の板に描く
        self.sync_cursors(None, false);
    }

    /// 共有が増減したあとに、カーソルを描く板を決め直す。`control` を持ったまま同期するので、`control` も `shares` も持たずに呼ぶ。
    pub(super) fn refresh_cursors(&self) {
        let control = lock(&self.control);
        let (active, inside) = control
            .session
            .as_ref()
            .map_or((None, false), |(_, s)| s.cursor_state());
        self.sync_cursors(active, inside);
    }

    /// 描き分けの状態が変わったときだけ同期する。ポインタのたびに `shares` を取らないため。
    fn sync_if_changed(&self, before: (Option<u32>, bool), session: &Session) {
        let now = session.cursor_state();
        if now != before {
            self.sync_cursors(now.0, now.1);
        }
    }

    /// 板ごとにカーソルを描くかを反映する。変わる板だけが設定を更新する。
    /// ★ ロックの順は `control` → `shares`。`shares` を持ったまま呼ばないこと。
    fn sync_cursors(&self, active: Option<u32>, inside: bool) {
        let targets: Vec<_> = {
            let shares = lock(&self.shares);
            let live: Vec<u32> = shares.iter().map(|s| s.stream).collect();
            shares
                .iter()
                .map(|s| {
                    (
                        s.capture.clone(),
                        shows_cursor(inside, active, &live, s.stream),
                    )
                })
                .collect()
        };
        for (capture, on) in targets {
            capture.set_cursor(on);
        }
    }

    /// 1 つの共有が終わる・選び直されるとき、その番号で押されたままのボタンだけを離す。
    /// ロック中や許可が無い間は入れない。セッションは残す。
    pub(super) fn control_end_stream(&self, stream: u32) {
        let mut control = lock(&self.control);
        let Some((_, session)) = control.session.as_mut() else {
            return;
        };
        let flags = session.flags();
        let Some((at, actions)) = session.end_stream(stream) else {
            return;
        };
        let gate = Gate::now();
        if gate.allowed && !gate.locked {
            for action in actions {
                post_action(action, at, flags);
            }
        }
    }

    /// 離した修飾キーの vk を返す。
    fn release_held(control: &mut Control) -> Vec<u16> {
        let Some((_, session)) = control.session.as_mut() else {
            return Vec::new();
        };
        let flags = session.flags();
        let buttons = session.release();
        let keys = session.release_keys();
        if buttons.is_none() && keys.is_empty() {
            return Vec::new();
        }
        let gate = Gate::now();
        if gate.allowed && !gate.locked {
            if let Some((at, actions)) = buttons {
                for action in actions {
                    post_action(action, at, flags);
                }
            }
        }
        // キーの解放はゲートに依らず投げる（未許可の間は OS が捨てるだけ）
        let mut modifiers = Vec::new();
        for key in keys {
            if modifier_of_vk(key.vk).is_some() {
                modifiers.push(key.vk);
            }
            let _ = post_key(key);
        }
        modifiers
    }

    fn log_modifier_release(&self, reason: &str, vks: &[u16]) {
        if !vks.is_empty() {
            let list: Vec<String> = vks.iter().map(|v| format!("0x{v:02X}")).collect();
            self.log(&format!(
                "Released held modifier keys ({reason}): vk={}",
                list.join(",")
            ));
        }
    }

    fn modifier_dropped(&self, stream: u32, code: u16, reason: &str) {
        self.log(&format!(
            "Modifier press discarded ({reason}): stream={stream} code={code} vk={}",
            vk_text(code)
        ));
    }

    /// クリックの直前に、Session が持っていない修飾が OS で立っていたら残す。状態が変わったときだけ。
    fn log_stray_modifiers(&self, held: CGEventFlags) {
        let os = CGEventSource::flags_state(CGEventSourceStateID::CombinedSessionState);
        let stray = stray_modifiers(os.0, held.0);
        if self.stray_modifiers_logged.swap(stray, Ordering::SeqCst) != stray && stray != 0 {
            self.log(&format!(
                "Click while the host has modifiers the viewer does not hold: os=0x{:X} held=0x{:X}",
                os.0, held.0
            ));
        }
    }

    /// 本来持たない fn を付けたキーを作ってしまったとき。ホストに fn が残っている印なので、接続ごとに 1 回残す。
    fn key_fn_dropped(&self, vk: u16) {
        if !self.key_fn_logged.swap(true, Ordering::SeqCst) {
            self.log(&format!(
                "Dropped the fn flag that the host added to a key event: vk=0x{vk:02X}"
            ));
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
        parse(wire::POINTER, body.as_bytes()).map(|(_, i)| i)
    }

    #[test]
    fn cursor_goes_only_to_the_active_stream() {
        let live = [1, 2, 3];
        assert!(live.iter().all(|&s| shows_cursor(false, None, &live, s)));
        assert!(shows_cursor(false, Some(2), &live, 2));
        assert!(!shows_cursor(false, Some(2), &live, 1));
        assert!(!shows_cursor(false, Some(2), &live, 3));
        // 操作していた板の共有が終わったら、全部に描く
        assert!(live.iter().all(|&s| shows_cursor(false, Some(9), &live, s)));
    }

    #[test]
    fn cursor_hides_everywhere_while_pointing() {
        let live = [1, 2, 3];
        for active in [None, Some(2), Some(9)] {
            assert!(live.iter().all(|&s| !shows_cursor(true, active, &live, s)));
        }
    }

    fn inside(stream: u32, now: Instant) -> Session {
        let mut s = Session::default();
        s.enter(stream);
        s.pointer(0, (1.0, 1.0), now, Duration::ZERO);
        s
    }

    #[test]
    fn leaving_waits_for_the_grace_before_it_is_due() {
        let t = Instant::now();
        let mut s = inside(2, t);
        assert_eq!(s.leave_wait(t), None);
        assert!(s.begin_leave(2, t));
        assert_eq!(s.cursor_state(), (Some(2), true));
        assert_eq!(s.leave_wait(t), Some(LEAVE_GRACE));
        assert_eq!(s.leave_wait(t + LEAVE_GRACE), Some(Duration::ZERO));
        s.leave();
        assert_eq!(s.leave_wait(t + LEAVE_GRACE), None);
        assert_eq!(s.cursor_state(), (Some(2), false));
    }

    #[test]
    fn a_pointer_within_the_grace_cancels_the_leave() {
        let t = Instant::now();
        let mut s = inside(2, t);
        assert!(s.begin_leave(2, t));
        s.pointer(0, (2.0, 2.0), t, Duration::ZERO);
        assert_eq!(s.leave_wait(t), None);
        assert_eq!(s.cursor_state(), (Some(2), true));
    }

    #[test]
    fn leaving_another_stream_is_not_pending() {
        let t = Instant::now();
        let mut s = inside(2, t);
        assert!(!s.begin_leave(1, t));
        assert_eq!(s.leave_wait(t), None);
        let mut idle = Session::default();
        assert!(!idle.begin_leave(2, t));
    }

    #[test]
    fn presses_only_on_a_new_left_or_right() {
        let mut s = Session::default();
        assert!(s.presses(LEFT));
        assert!(s.presses(RIGHT));
        assert!(!s.presses(4));
        s.buttons = LEFT;
        assert!(!s.presses(LEFT));
        assert!(s.presses(LEFT | RIGHT));
        assert!(!s.presses(0));
    }

    #[test]
    fn a_swallowed_press_stays_released_until_let_go() {
        let mut s = Session::default();
        let pressed = s.unswallowed(LEFT);
        s.swallow(pressed);
        // 押したまま動いても押下にならない
        assert_eq!(s.unswallowed(LEFT), 0);
        let held = s.unswallowed(LEFT);
        assert!(s
            .pointer(held, (1.0, 1.0), Instant::now(), INTERVAL)
            .actions
            .iter()
            .all(|a| matches!(a, Action::Move)));
        // 離した後の押下は入る
        assert_eq!(s.unswallowed(0), 0);
        assert_eq!(s.unswallowed(LEFT), LEFT);
        assert!(s.presses(LEFT));
    }

    #[test]
    fn stray_modifiers_ignore_what_the_session_holds() {
        let shift = CGEventFlags::MaskShift.0;
        let cmd = CGEventFlags::MaskCommand.0;
        assert_eq!(stray_modifiers(shift | cmd, shift), cmd);
        assert_eq!(stray_modifiers(shift, shift | cmd), 0);
        // 修飾でないビットは見ない
        assert_eq!(stray_modifiers(CGEventFlags::MaskAlphaShift.0, 0), 0);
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
            pointer(r#"{"stream":1,"x":0.25,"y":0.5,"buttons":1,"extra":true}"#),
            Some(Input::Pointer(Pointer {
                x: 0.25,
                y: 0.5,
                buttons: 1
            }))
        );
        // 知らないビットは落とす
        let Some(Input::Pointer(p)) = pointer(r#"{"stream":1,"x":0,"y":0,"buttons":15}"#) else {
            panic!("parse failed");
        };
        assert_eq!(p.buttons, 3);
    }

    #[test]
    fn parse_requires_a_numeric_stream() {
        let body = |stream: &str| format!(r#"{{{stream}"x":0.5,"y":0.5,"buttons":0}}"#);
        let p = |stream: &str| parse(wire::POINTER, body(stream).as_bytes());
        assert_eq!(p(r#""stream":7,"#).map(|(s, _)| s), Some(7));
        assert_eq!(p(""), None);
        assert_eq!(p(r#""stream":"7","#), None);
        assert_eq!(p(r#""stream":null,"#), None);
        assert_eq!(p(r#""stream":-1,"#), None);
        assert_eq!(p(r#""stream":1.5,"#), None);
        assert_eq!(p(r#""stream":4294967296,"#), None);
        assert_eq!(
            parse(wire::SCROLL, br#"{"x":0.5,"y":0.5,"dx":0,"dy":0}"#),
            None
        );
    }

    #[test]
    fn key_release_ignores_the_stream() {
        let k = |body: &str| parse(wire::KEY, body.as_bytes());
        assert_eq!(
            k(r#"{"stream":3,"code":30,"down":true}"#).map(|(s, _)| s),
            Some(3)
        );
        assert_eq!(k(r#"{"code":30,"down":true}"#), None);
        assert_eq!(k(r#"{"stream":"x","code":30,"down":true}"#), None);
        assert_eq!(
            k(r#"{"code":30,"down":false}"#),
            Some((
                0,
                Input::Key {
                    code: 30,
                    down: false
                }
            ))
        );
        assert_eq!(
            k(r#"{"stream":9,"code":30,"down":false}"#).map(|(s, _)| s),
            Some(9)
        );
    }

    #[test]
    fn parse_clamps_and_discards() {
        let Some(Input::Pointer(p)) = pointer(r#"{"stream":1,"x":-3,"y":9,"buttons":0}"#) else {
            panic!("parse failed");
        };
        assert_eq!((p.x, p.y), (0.0, 1.0));
        assert_eq!(pointer("not json"), None);
        assert_eq!(pointer(r#"{"stream":1,"x":0.5,"buttons":0}"#), None);
        assert_eq!(
            pointer(r#"{"stream":1,"x":null,"y":0.5,"buttons":0}"#),
            None
        );
        assert_eq!(
            pointer(r#"{"stream":1,"x":"0.5","y":0.5,"buttons":0}"#),
            None
        );
        assert_eq!(
            pointer(r#"{"stream":1,"x":1e999,"y":0.5,"buttons":0}"#),
            None
        );
        assert_eq!(
            pointer(r#"{"stream":1,"x":0.5,"y":0.5,"buttons":-1}"#),
            None
        );
        assert_eq!(parse(99, b"{}"), None);
    }

    #[test]
    fn parse_scroll_and_leave() {
        assert_eq!(
            parse(
                wire::SCROLL,
                br#"{"stream":1,"x":0.5,"y":0.5,"dx":-40,"dy":0.1}"#
            ),
            Some((
                1,
                Input::Scroll(Scroll {
                    x: 0.5,
                    y: 0.5,
                    dx: -1.0,
                    dy: 0.1
                })
            ))
        );
        assert_eq!(
            parse(wire::SCROLL, br#"{"stream":1,"x":0.5,"y":0.5,"dx":0}"#),
            None
        );
        assert_eq!(
            parse(wire::LEAVE, br#"{"stream":4}"#),
            Some((4, Input::Leave))
        );
        assert_eq!(parse(wire::LEAVE, b""), None);
        assert_eq!(parse(wire::LEAVE, b"{}"), None);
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
    fn switching_stream_releases_the_old_one_and_activates_the_new_one() {
        let now = Instant::now();
        let mut s = Session::default();
        assert_eq!(s.enter(1), None);
        s.pointer(1, at(7.0), now, INTERVAL);
        assert_eq!(s.enter(1), None);
        let (point, actions) = s.enter(2).unwrap();
        assert_eq!(point, at(7.0));
        assert_eq!(actions, vec![Action::Up(Button::Left, 1)]);
        assert!(s.pointer(0, at(1.0), now, INTERVAL).activate);
        // 押されていなければ離すものは無いが、新しい番号は最初のポインタ扱い
        s.pointer(0, at(2.0), now, INTERVAL);
        assert_eq!(s.enter(3), None);
        assert!(s.pointer(0, at(3.0), now, INTERVAL).activate);
    }

    #[test]
    fn leave_applies_only_to_the_current_stream() {
        let now = Instant::now();
        let mut s = Session::default();
        s.enter(1);
        s.pointer(0, at(1.0), now, INTERVAL);
        assert!(!s.begin_leave(2, now));
        assert!(!s.pointer(0, at(2.0), now, INTERVAL).activate);
        assert!(s.begin_leave(1, now));
        s.leave();
        assert!(s.pointer(0, at(3.0), now, INTERVAL).activate);
    }

    #[test]
    fn end_stream_releases_buttons_only_on_that_stream() {
        let now = Instant::now();
        let mut s = Session::default();
        assert_eq!(s.end_stream(1), None);
        s.enter(1);
        s.pointer(1, at(7.0), now, INTERVAL);
        assert_eq!(s.end_stream(2), None);
        let (point, actions) = s.end_stream(1).unwrap();
        assert_eq!(point, at(7.0));
        assert_eq!(actions, vec![Action::Up(Button::Left, 1)]);
        assert_eq!(s.end_stream(1), None);
        // 離れた扱いなので、次のポインタで前面に出し直す
        assert!(s.pointer(0, at(8.0), now, INTERVAL).activate);
    }

    #[test]
    fn end_stream_keeps_keys() {
        let mut s = Session::default();
        s.enter(1);
        s.key(30, true);
        s.end_stream(1);
        assert_eq!(s.release_keys().len(), 1);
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

    fn key(body: &str) -> Option<Input> {
        parse(wire::KEY, body.as_bytes()).map(|(_, i)| i)
    }

    #[test]
    fn parse_key() {
        assert_eq!(
            key(r#"{"stream":1,"code":30,"down":true}"#),
            Some(Input::Key {
                code: 30,
                down: true
            })
        );
        assert_eq!(
            key(r#"{"stream":1,"code":767,"down":false}"#),
            Some(Input::Key {
                code: 767,
                down: false
            })
        );
        assert_eq!(key(r#"{"stream":1,"code":0,"down":true}"#), None);
        assert_eq!(key(r#"{"stream":1,"code":768,"down":true}"#), None);
        assert_eq!(key(r#"{"stream":1,"code":-1,"down":true}"#), None);
        assert_eq!(key(r#"{"stream":1,"code":"30","down":true}"#), None);
        assert_eq!(key(r#"{"stream":1,"code":30.5,"down":true}"#), None);
        assert_eq!(key(r#"{"stream":1,"down":true}"#), None);
        assert_eq!(key(r#"{"stream":1,"code":30}"#), None);
        assert_eq!(key(r#"{"stream":1,"code":30,"down":1}"#), None);
    }

    #[test]
    fn key_table_samples() {
        for (code, vk) in [
            (30, 0x00),
            (2, 0x12),
            (28, 0x24),
            (125, 0x37),
            (56, 0x37),
            (100, 0x3D),
            (124, 0x5D),
            (89, 0x5E),
            (122, 0x68),
            (123, 0x66),
        ] {
            assert_eq!(mac_key(code), Some(vk), "code {code}");
        }
        assert_eq!(mac_key(0), None);
        assert_eq!(mac_key(0x2FF), None);
    }

    #[test]
    fn fn_and_numeric_pad_kept_only_on_native_keys() {
        let fn_bit = CGEventFlags::MaskSecondaryFn.0;
        let shift = CGEventFlags::MaskShift.0;
        let pad = CGEventFlags::MaskNumericPad.0;
        // E（0x0E）に引き継いだ fn と NumericPad は外し、修飾と生成時のほかのビットは残す
        assert_eq!(native_flags(0x0E), 0);
        assert_eq!(merged_flags(fn_bit | pad | 0x100, shift, 0), 0x100 | shift);
        // ← は fn と NumericPad を持ったまま
        assert_eq!(
            merged_flags(fn_bit | pad, 0, native_flags(0x7B)),
            fn_bit | pad
        );
        // F1・Home・Fwd Delete・F20・F15 は fn だけ。英数・かなはどちらも持たない
        assert!([0x7A, 0x73, 0x75, 0x5A, 0x71]
            .iter()
            .all(|vk| native_flags(*vk) == fn_bit));
        assert_eq!(native_flags(0x66) | native_flags(0x68), 0);
        // テンキーはどのキーも NumericPad だけ
        for code in [
            69, 98, 55, 74, 78, 96, 83, 117, 82, 79, 80, 81, 75, 76, 77, 71, 72, 73, 95,
        ] {
            assert_eq!(native_flags(mac_key(code).unwrap()), pad, "code={code}");
        }
    }

    #[test]
    fn created_modifiers_give_way_to_the_session() {
        let shift = CGEventFlags::MaskShift.0;
        let command = CGEventFlags::MaskCommand.0;
        let pad = CGEventFlags::MaskNumericPad.0;
        // ホストに残っていた左⌘と NumericPad は、クリックから外れる
        assert_eq!(merged_flags(command | 0x8 | pad | 0x100, 0, 0), 0x100);
        // ホストに右⇧が残っていても、Session が押している左⇧だけになる
        assert_eq!(merged_flags(shift | 0x4, shift | 0x2, 0), shift | 0x2);
        // 修飾の表のどのキーも、作った時点の修飾は外れる
        for vk in 0x36..=0x3E {
            if let Some(f) = modifier_of_vk(vk) {
                assert_eq!(merged_flags(f.0, 0, 0), 0, "vk=0x{vk:02X}");
            }
        }
    }

    #[test]
    fn key_down_up_and_repeat() {
        let mut s = Session::default();
        let e = s.key(30, true).unwrap();
        assert_eq!((e.vk, e.down, e.repeat), (0x00, true, false));
        assert!(e.flags.is_empty());
        // 押されたままの押下はリピート
        let e = s.key(30, true).unwrap();
        assert!(e.down && e.repeat);
        let e = s.key(30, false).unwrap();
        assert!(!e.down && !e.repeat);
        // 離したあとの解放は何も出ない
        assert_eq!(s.key(30, false), None);
        assert!(!s.key(30, true).unwrap().repeat);
    }

    #[test]
    fn key_ignores_unknown() {
        let mut s = Session::default();
        assert_eq!(s.key(0x2FF, true), None);
        assert_eq!(s.key(0x2FF, false), None);
        assert_eq!(s.release_keys(), vec![]);
    }

    fn side(mask: CGEventFlags, bits: u64) -> CGEventFlags {
        CGEventFlags(mask.0 | bits)
    }

    #[test]
    fn modifiers_flag_following_events() {
        let mut s = Session::default();
        let left_shift = side(CGEventFlags::MaskShift, 0x2);
        let shift = s.key(42, true).unwrap();
        assert_eq!(shift.flags, left_shift);
        assert_eq!(s.key(30, true).unwrap().flags, left_shift);
        assert_eq!(s.flags(), left_shift);
        // 修飾キー自身の解放は、離した後の状態
        assert!(s.key(42, false).unwrap().flags.is_empty());
        s.key(30, false);
        assert!(s.flags().is_empty());
        // 左 Alt は ⌘、右 Alt は ⌥。左右のビットも付く
        s.key(56, true);
        let command = side(CGEventFlags::MaskCommand, 0x8);
        assert_eq!(s.flags(), command);
        s.release_keys();
        s.key(100, true);
        let option = side(CGEventFlags::MaskAlternate, 0x40);
        assert_eq!(s.key(30, true).unwrap().flags, option);
        s.key(56, true);
        assert_eq!(s.flags(), CGEventFlags(command.0 | option.0));
        s.release_keys();
        assert!(s.flags().is_empty());
    }

    #[test]
    fn modifier_repeat_is_dropped() {
        let mut s = Session::default();
        assert!(s.key(42, true).is_some());
        assert_eq!(s.key(42, true), None);
        assert!(s.key(42, false).is_some());
        // 通常のキーのリピートは残る
        s.key(30, true);
        assert!(s.key(30, true).unwrap().repeat);
    }

    #[test]
    fn release_keys_modifiers_last() {
        let mut s = Session::default();
        s.key(42, true);
        s.key(30, true);
        s.key(29, true);
        s.key(31, true);
        let events = s.release_keys();
        let order: Vec<(u16, CGEventFlags)> = events.iter().map(|e| (e.vk, e.flags)).collect();
        let shift = side(CGEventFlags::MaskShift, 0x2);
        let control = side(CGEventFlags::MaskControl, 0x1);
        let both = CGEventFlags(shift.0 | control.0);
        assert_eq!(
            order,
            vec![
                (0x00, both),
                (0x01, both),
                (0x38, control),
                (0x3B, CGEventFlags::empty()),
            ]
        );
        assert!(events.iter().all(|e| !e.down && !e.repeat));
        assert!(s.flags().is_empty());
        assert_eq!(s.release_keys(), vec![]);
        assert_eq!(s.key(30, false), None);
    }

    #[test]
    fn closed_window_is_dropped_only_when_nothing_explains_its_absence() {
        let never = || -> Option<bool> { panic!("not asked") };
        assert!(keeps_window(true, never, || panic!("not asked")));
        assert!(keeps_window(false, || None, || panic!("not asked")));
        assert!(keeps_window(false, || Some(true), || panic!("not asked")));
        assert!(keeps_window(false, || Some(false), || true));
        assert!(!keeps_window(false, || Some(false), || false));
    }
}
