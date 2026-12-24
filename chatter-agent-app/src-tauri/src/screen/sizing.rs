//! ウインドウの共有で、XR から決められた大きさにウインドウを合わせるための周辺。
//! 位置の計算（純粋な部分）と、画面・アプリ名・ウインドウの情報の取得。

use std::sync::mpsc;
use std::time::Duration;

use objc2::rc::autoreleasepool;
use objc2::MainThreadMarker;
use objc2_app_kit::{NSRunningApplication, NSScreen};
use objc2_foundation::{NSNumber, NSRect, NSString};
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

/// 映像の寸法が `PIXEL_STEP` の倍数になるよう、画面 `area` に置くウインドウの大きさ（ポイント）を丸める。
/// 収まっていた大きさを、丸めで画面からあふれさせない。
fn snap(size: (f64, f64), area: &ScreenArea) -> (f64, f64) {
    // `MAX_PIXELS` より広いと、映像は倍率に依らず 1 ポイントあたり 1 画素になる（`wire::fit_size`）
    let step = if size.0 * size.1 > wire::MAX_PIXELS as f64 {
        PIXEL_STEP
    } else {
        PIXEL_STEP / area.scale
    };
    let round = |v: f64, room: f64| {
        let near = (v / step).round();
        let steps = if near * step > room && v <= room {
            (v / step).floor()
        } else {
            near
        };
        steps.max(1.0) * step
    };
    (round(size.0, area.visible.w), round(size.1, area.visible.h))
}

/// 大きさ `size`（ポイント）のウインドウの、今ある画面と、置く先の画面。`window` はグローバル座標（左上原点）。
/// 置く先は、その大きさが収まる画面のうち倍率が最も高いもの。同じ倍率なら今ある画面、次に `NSScreen.screens` の順。
/// どこにも収まらなければ、最も広く見える画面（はみ出した部分は映らないため）。
/// 今ある画面は、ウインドウの中心がある画面で、どこにも無ければ先頭（メニューバーのある画面）。
fn choose(
    window: Rect,
    size: (f64, f64),
    screens: &[ScreenArea],
) -> Option<(&ScreenArea, &ScreenArea)> {
    let top = top_of(screens)?;
    // グローバル座標（y が下向き）から Cocoa（y が上向き）へ
    let (cx, cy) = (window.x + window.w / 2.0, top - (window.y + window.h / 2.0));
    let current = screens
        .iter()
        .position(|s| {
            let f = s.frame;
            cx >= f.x && cx < f.x + f.w && cy >= f.y && cy < f.y + f.h
        })
        .unwrap_or(0);
    let fits = |s: &ScreenArea| size.0 <= s.visible.w && size.1 <= s.visible.h;
    let shown = |s: &ScreenArea| size.0.min(s.visible.w) * size.1.min(s.visible.h);
    let better = |a: &ScreenArea, b: &ScreenArea| match (fits(a), fits(b)) {
        (true, true) => a.scale > b.scale,
        (false, false) => shown(a) > shown(b),
        (a_fits, _) => a_fits,
    };
    // 今の画面から始め、厳密に良いときだけ置き換える。同点は先に見たものが残る
    let mut best = current;
    for i in 0..screens.len() {
        if better(&screens[i], &screens[best]) {
            best = i;
        }
    }
    Some((&screens[current], &screens[best]))
}

/// グローバル座標の原点（主画面の上端）の、Cocoa での y。
fn top_of(screens: &[ScreenArea]) -> Option<f64> {
    screens.first().map(|s| s.frame.y + s.frame.h)
}

/// 大きさ `size`（ポイント）にしたウインドウを置く先。置く画面（`choose`）の、メニューバーの下の左上へ置く。
/// 返す大きさは、行き先の画面で丸めたもの（`snap`）。
pub(super) fn destination(window: Rect, size: (f64, f64), screens: &[ScreenArea]) -> Option<Rect> {
    let (_, area) = choose(window, size, screens)?;
    let (w, h) = snap(size, area);
    Some(Rect {
        x: area.visible.x,
        y: top_of(screens)? - (area.visible.y + area.visible.h),
        w,
        h,
    })
}

/// 大きさを変えずに、今より倍率の高い画面へ移すときの左上の位置。移す先が無ければ `None`。
/// 自分の出る位置を覚えるパネルがあるので、画面の中での相対の位置を保つ。
pub(super) fn denser_position(window: Rect, screens: &[ScreenArea]) -> Option<(f64, f64)> {
    let (from, to) = choose(window, (window.w, window.h), screens)?;
    if to.scale <= from.scale {
        return None;
    }
    let top = top_of(screens)?;
    let left_top = |s: &ScreenArea| (s.visible.x, top - (s.visible.y + s.visible.h));
    let ((fx, fy), (tx, ty)) = (left_top(from), left_top(to));
    let carry = |at: f64, from_room: f64, to_room: f64| {
        (at / from_room.max(1.0)).clamp(0.0, 1.0) * to_room.max(0.0)
    };
    let (w, h) = (window.w, window.h);
    Some((
        (tx + carry(window.x - fx, from.visible.w - w, to.visible.w - w)).round(),
        (ty + carry(window.y - fy, from.visible.h - h, to.visible.h - h)).round(),
    ))
}

fn rect_of(r: NSRect) -> Rect {
    Rect {
        x: r.origin.x,
        y: r.origin.y,
        w: r.size.width,
        h: r.size.height,
    }
}

/// AppKit の画面はメインスレッドからしか引けないので、そこで取って待つ。引けなければ空。
/// ★ 呼び側が、メインスレッドが待ちうる鍵を持っていないこと。
fn on_screens<T: Send + 'static>(app: &AppHandle, read: fn(&NSScreen) -> Option<T>) -> Vec<T> {
    let (tx, rx) = mpsc::channel();
    let queued = app.run_on_main_thread(move || {
        let found = MainThreadMarker::new()
            .map(|mtm| {
                autoreleasepool(|_| {
                    NSScreen::screens(mtm)
                        .iter()
                        .filter_map(|s| read(&s))
                        .collect()
                })
            })
            .unwrap_or_default();
        let _ = tx.send(found);
    });
    if queued.is_err() {
        return Vec::new();
    }
    rx.recv_timeout(SCREEN_TIMEOUT).unwrap_or_default()
}

/// 今の画面の一覧。★ 鍵の条件は `on_screens` と同じ。
pub(super) fn screen_areas(app: &AppHandle) -> Vec<ScreenArea> {
    on_screens(app, |s| {
        Some(ScreenArea {
            frame: rect_of(s.frame()),
            visible: rect_of(s.visibleFrame()),
            scale: s.backingScaleFactor(),
        })
    })
}

/// 画面の `(displayID, 名前, 枠)`。枠は Cocoa の座標。★ 鍵の条件は `on_screens` と同じ。
pub(super) fn screen_names(app: &AppHandle) -> Vec<(u32, String, Rect)> {
    on_screens(app, |s| {
        let id = s
            .deviceDescription()
            .objectForKey(&NSString::from_str("NSScreenNumber"))?
            .downcast::<NSNumber>()
            .ok()?
            .as_u32();
        Some((id, s.localizedName().to_string(), rect_of(s.frame())))
    })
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
    fn a_size_that_fits_nowhere_goes_where_most_of_it_shows() {
        assert_eq!(
            destination(
                r(1500.0, -300.0, 400.0, 300.0),
                (5000.0, 5000.0),
                &with_retina_external()
            ),
            Some(r(1440.0, -380.0 + 25.0, 5008.0, 5008.0))
        );
        // 狭いが倍率の高い画面へ移った後に広げたら、広い画面へ戻る
        let mut s = screens();
        s[0].scale = 2.0;
        assert_eq!(
            destination(r(0.0, 25.0, 1200.0, 700.0), (2200.0, 1200.0), &s),
            Some(r(1440.0, -380.0 + 25.0, 2208.0, 1200.0))
        );
    }

    #[test]
    fn rounding_does_not_push_a_fitting_size_off_the_screen() {
        // 使える高さ 1055 に収まる 1048 は、四捨五入の 1056 ではなく 1040 にする
        let mut s = screens();
        s[0].scale = 2.0;
        assert_eq!(
            destination(r(0.0, 25.0, 1200.0, 700.0), (1900.0, 1048.0), &s),
            Some(r(1440.0, -380.0 + 25.0, 1904.0, 1040.0))
        );
    }

    #[test]
    fn a_panel_moves_only_to_a_denser_screen_and_keeps_its_relative_place() {
        // 主画面の中央（余白の半分）にあるパネルは、2 倍の外部画面でも中央へ
        let centered = r(520.0, 25.0 + 252.5, 400.0, 300.0);
        assert_eq!(
            denser_position(centered, &with_retina_external()),
            Some((1440.0 + 760.0, (-380.0f64 + 25.0 + 377.5).round()))
        );
        // もう一番細かい画面にある・同じ倍率しか無い・収まらない
        let external = r(1500.0, -300.0, 400.0, 300.0);
        assert_eq!(denser_position(external, &with_retina_external()), None);
        assert_eq!(denser_position(centered, &screens()), None);
        assert_eq!(denser_position(centered, &screens()[..1]), None);
        let mut small = with_retina_external();
        small[1].visible = r(1440.0, 200.0, 300.0, 200.0);
        assert_eq!(denser_position(centered, &small), None);
    }

    #[test]
    fn size_is_rounded_so_pixels_are_a_multiple_of_the_step() {
        let area = |scale| ScreenArea {
            frame: r(0.0, 0.0, 2560.0, 1440.0),
            visible: r(0.0, 0.0, 2560.0, 1410.0),
            scale,
        };
        assert_eq!(snap((1097.0, 1090.0), &area(1.0)), (1104.0, 1088.0));
        assert_eq!(snap((1097.0, 1.0), &area(2.0)), (1096.0, 8.0));
        assert_eq!(snap((1.0, 0.0), &area(1.0)), (16.0, 16.0));
        // 広いウインドウの映像は 1 ポイントあたり 1 画素になるので、2 倍の画面でも縮みが残らない
        let (w, h) = snap((2040.0, 1288.0), &area(2.0));
        assert_eq!(wire::fit_size(w, h, 2.0), (w as u32, h as u32));
    }
}
