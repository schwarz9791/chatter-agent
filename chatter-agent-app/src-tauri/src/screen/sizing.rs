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
    /// 点から画素への倍率（`backingScaleFactor`）。
    pub scale: f64,
}

/// 映像の寸法（画素）が揃える単位。
const PIXEL_STEP: f64 = 16.0;

/// 映像の寸法が `PIXEL_STEP` の倍数になるよう、倍率 `scale` の画面でのウインドウの大きさ（ポイント）を丸める。
fn snap(v: f64, scale: f64) -> f64 {
    (v * scale / PIXEL_STEP).round().max(1.0) * PIXEL_STEP / scale
}

/// 大きさ `size`（ポイント）にしたウインドウを置く先。`window`（グローバル座標、左上原点）の今ある画面を基準に、
/// その大きさが収まる画面のうち倍率が最も高いものの、メニューバーの下の左上へ置く。
/// 同じ倍率なら今ある画面、次に `NSScreen.screens` の順。どこにも収まらなければ今ある画面。
/// 今ある画面は、ウインドウの中心がある画面で、どこにも無ければ先頭（メニューバーのある画面）。
/// 返す大きさは、行き先の倍率で `PIXEL_STEP` に丸めたもの。収まるかも、丸めた後の大きさで見る。
pub(super) fn destination(window: Rect, size: (f64, f64), screens: &[ScreenArea]) -> Option<Rect> {
    let primary = screens.first()?;
    let top = primary.frame.y + primary.frame.h;
    // グローバル座標（y が下向き）から Cocoa（y が上向き）へ
    let (cx, cy) = (window.x + window.w / 2.0, top - (window.y + window.h / 2.0));
    let current = screens
        .iter()
        .position(|s| {
            let f = s.frame;
            cx >= f.x && cx < f.x + f.w && cy >= f.y && cy < f.y + f.h
        })
        .unwrap_or(0);
    let fits = |s: &ScreenArea| {
        let (w, h) = (snap(size.0, s.scale), snap(size.1, s.scale));
        w <= s.visible.w && h <= s.visible.h
    };
    // 今の画面を先頭に並べ、倍率が厳密に高いときだけ置き換える。同点は先に見たものが残る
    let mut best: Option<usize> = None;
    for i in std::iter::once(current).chain(0..screens.len()) {
        if fits(&screens[i]) && best.is_none_or(|b| screens[i].scale > screens[b].scale) {
            best = Some(i);
        }
    }
    let best = best.unwrap_or(current);
    let area = &screens[best];
    Some(Rect {
        x: area.visible.x,
        y: top - (area.visible.y + area.visible.h),
        w: snap(size.0, area.scale),
        h: snap(size.1, area.scale),
    })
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
                            scale: s.backingScaleFactor(),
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

    /// 主画面 1440x900 等倍（メニューバー 25・Dock 70）と、その右上にずれた外部画面 1920x1080 等倍。
    fn screens() -> [ScreenArea; 2] {
        [
            ScreenArea {
                frame: r(0.0, 0.0, 1440.0, 900.0),
                visible: r(0.0, 70.0, 1440.0, 805.0),
                scale: 1.0,
            },
            ScreenArea {
                frame: r(1440.0, 200.0, 1920.0, 1080.0),
                visible: r(1440.0, 200.0, 1920.0, 1055.0),
                scale: 1.0,
            },
        ]
    }

    /// `screens()` の外部画面を 2 倍にしたもの。
    fn with_retina_external() -> [ScreenArea; 2] {
        let mut s = screens();
        s[1].scale = 2.0;
        s
    }

    #[test]
    fn primary_screen_top_left_is_below_the_menu_bar() {
        assert_eq!(
            destination(r(100.0, 100.0, 400.0, 300.0), (400.0, 304.0), &screens()),
            Some(r(0.0, 25.0, 400.0, 304.0))
        );
    }

    #[test]
    fn secondary_screen_is_found_by_the_window_center() {
        // 外部画面の上端は、グローバルの y = 900 - (200 + 1080) = -380
        assert_eq!(
            destination(r(1500.0, -300.0, 400.0, 300.0), (400.0, 304.0), &screens()),
            Some(r(1440.0, -380.0 + 25.0, 400.0, 304.0))
        );
    }

    #[test]
    fn a_window_outside_every_screen_falls_back_to_the_primary() {
        assert_eq!(
            destination(r(-5000.0, 5000.0, 400.0, 300.0), (400.0, 304.0), &screens()),
            Some(r(0.0, 25.0, 400.0, 304.0))
        );
        assert_eq!(destination(r(0.0, 0.0, 1.0, 1.0), (1.0, 1.0), &[]), None);
    }

    #[test]
    fn moves_to_the_higher_density_screen() {
        // 等倍の主画面にあるウインドウが、2 倍の外部画面へ行く。2 倍では 8pt 刻み
        assert_eq!(
            destination(
                r(100.0, 100.0, 400.0, 300.0),
                (1097.0, 680.0),
                &with_retina_external()
            ),
            Some(r(1440.0, -380.0 + 25.0, 1096.0, 680.0))
        );
    }

    #[test]
    fn stays_on_the_current_screen_when_density_is_equal() {
        // 外部画面にあれば、同じ倍率の主画面へは動かない
        assert_eq!(
            destination(r(1500.0, -300.0, 400.0, 300.0), (400.0, 304.0), &screens()),
            Some(r(1440.0, -380.0 + 25.0, 400.0, 304.0))
        );
    }

    #[test]
    fn falls_back_to_a_fitting_screen_when_the_dense_one_is_too_small() {
        let mut s = with_retina_external();
        s[1].visible = r(1440.0, 200.0, 1000.0, 600.0);
        assert_eq!(
            destination(r(100.0, 100.0, 400.0, 300.0), (1200.0, 700.0), &s),
            Some(r(0.0, 25.0, 1200.0, 704.0))
        );
    }

    #[test]
    fn a_size_that_fits_nowhere_stays_on_the_current_screen() {
        assert_eq!(
            destination(
                r(1500.0, -300.0, 400.0, 300.0),
                (5000.0, 5000.0),
                &with_retina_external()
            ),
            Some(r(1440.0, -380.0 + 25.0, 5000.0, 5000.0))
        );
    }

    #[test]
    fn size_is_rounded_so_pixels_are_a_multiple_of_the_step() {
        assert_eq!(snap(1097.0, 1.0), 1104.0);
        assert_eq!(snap(1090.0, 1.0), 1088.0);
        assert_eq!(snap(1097.0, 2.0), 1096.0);
        assert_eq!(snap(1.0, 1.0), 16.0);
        assert_eq!(snap(1.0, 2.0), 8.0);
        assert_eq!(snap(0.0, 2.0), 8.0);
    }
}
