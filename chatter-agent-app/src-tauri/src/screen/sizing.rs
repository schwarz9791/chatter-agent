//! ウインドウの共有で、XR から決められた大きさにウインドウを合わせるための周辺。
//! 位置の計算（純粋な部分）と、画面・アプリ名・ウインドウの情報の取得。

use std::sync::mpsc;
use std::time::Duration;

use objc2::rc::autoreleasepool;
use objc2::MainThreadMarker;
use objc2_app_kit::{NSRunningApplication, NSScreen};
use objc2_foundation::NSRect;
use tauri::AppHandle;

use super::control::{Rect, Target};
use super::{ax, wire};

/// メインスレッドでの画面の取得を待つ上限。
const SCREEN_TIMEOUT: Duration = Duration::from_secs(2);

/// 1 枚の画面の枠と、メニューバーと Dock を除いた領域。Cocoa の座標（左下原点）。
#[derive(Clone, Copy, Debug, PartialEq)]
pub(super) struct ScreenArea {
    pub frame: Rect,
    pub visible: Rect,
}

/// `window`（グローバル座標、左上原点）がある画面の、メニューバーの下の左上（グローバル座標、左上原点）。
/// 画面は `NSScreen.screens` の順で、先頭がメニューバーのある画面。中心がどの画面にも無ければ先頭の画面。
pub(super) fn top_left_of(window: Rect, screens: &[ScreenArea]) -> Option<(f64, f64)> {
    let primary = screens.first()?;
    let top = primary.frame.y + primary.frame.h;
    // グローバル座標（y が下向き）から Cocoa（y が上向き）へ
    let (cx, cy) = (window.x + window.w / 2.0, top - (window.y + window.h / 2.0));
    let area = screens
        .iter()
        .find(|s| {
            let f = s.frame;
            cx >= f.x && cx < f.x + f.w && cy >= f.y && cy < f.y + f.h
        })
        .unwrap_or(primary);
    Some((area.visible.x, top - (area.visible.y + area.visible.h)))
}

fn rect_of(r: NSRect) -> Rect {
    Rect {
        x: r.origin.x,
        y: r.origin.y,
        w: r.size.width,
        h: r.size.height,
    }
}

/// 今の画面の一覧。AppKit の画面はメインスレッドからしか引けないので、そこで取って待つ。
/// ★ 呼び側が、メインスレッドが待ちうる鍵を持っていないこと。
pub(super) fn screen_areas(app: &AppHandle) -> Vec<ScreenArea> {
    let (tx, rx) = mpsc::channel();
    let queued = app.run_on_main_thread(move || {
        let areas = MainThreadMarker::new()
            .map(|mtm| {
                autoreleasepool(|_| {
                    NSScreen::screens(mtm)
                        .iter()
                        .map(|s| ScreenArea {
                            frame: rect_of(s.frame()),
                            visible: rect_of(s.visibleFrame()),
                        })
                        .collect()
                })
            })
            .unwrap_or_default();
        let _ = tx.send(areas);
    });
    if queued.is_err() {
        return Vec::new();
    }
    rx.recv_timeout(SCREEN_TIMEOUT).unwrap_or_default()
}

fn app_name(pid: i32) -> String {
    autoreleasepool(|_| {
        NSRunningApplication::runningApplicationWithProcessIdentifier(pid)
            .and_then(|a| a.localizedName())
            .map(|n| n.to_string())
            .unwrap_or_default()
    })
}

/// hello に載せるウインドウの情報。`fallback` は、AX でも `kCGWindowBounds` でも大きさが引けないときの値。
pub(super) fn window_info(id: u32, pid: i32, fallback: (f64, f64)) -> wire::WindowInfo {
    let (w, h) = ax::size(pid, id)
        .or_else(|| super::control::bounds(Target::Window { id, pid }).map(|r| (r.w, r.h)))
        .unwrap_or(fallback);
    wire::WindowInfo {
        id,
        width: points(w),
        height: points(h),
        // 判定できない（別の Space にあるなど）ときは、変えられる側に倒す。戻ってくれば種別 16 で変えられる
        resizable: ax::resizable(pid, id) != Some(false),
        held: false,
        app: app_name(pid),
        title: ax::title(pid, id).unwrap_or_default(),
        // シートのように AX のウインドウ一覧に出ないものは subrole を読めない。アプリの大きさを当てないよう、普通のウインドウとして扱わない
        standard: ax::subrole(pid, id).is_some_and(|r| r == "AXStandardWindow"),
        transient: false,
    }
}

pub(super) fn points(v: f64) -> u32 {
    v.round().max(0.0) as u32
}

#[cfg(test)]
mod tests {
    use super::*;

    fn r(x: f64, y: f64, w: f64, h: f64) -> Rect {
        Rect { x, y, w, h }
    }

    /// 主画面 1440x900（メニューバー 25・Dock 70）と、その右上にずれた外部画面 1920x1080。
    fn screens() -> [ScreenArea; 2] {
        [
            ScreenArea {
                frame: r(0.0, 0.0, 1440.0, 900.0),
                visible: r(0.0, 70.0, 1440.0, 805.0),
            },
            ScreenArea {
                frame: r(1440.0, 200.0, 1920.0, 1080.0),
                visible: r(1440.0, 200.0, 1920.0, 1055.0),
            },
        ]
    }

    #[test]
    fn primary_screen_top_left_is_below_the_menu_bar() {
        assert_eq!(
            top_left_of(r(100.0, 100.0, 400.0, 300.0), &screens()),
            Some((0.0, 25.0))
        );
    }

    #[test]
    fn secondary_screen_is_found_by_the_window_center() {
        // 外部画面の上端は、グローバルの y = 900 - (200 + 1080) = -380
        assert_eq!(
            top_left_of(r(1500.0, -300.0, 400.0, 300.0), &screens()),
            Some((1440.0, -380.0 + 25.0))
        );
    }

    #[test]
    fn a_window_outside_every_screen_falls_back_to_the_primary() {
        assert_eq!(
            top_left_of(r(-5000.0, 5000.0, 400.0, 300.0), &screens()),
            Some((0.0, 25.0))
        );
        assert_eq!(top_left_of(r(0.0, 0.0, 1.0, 1.0), &[]), None);
    }
}
