//! ウインドウの共有を、ディスプレイの映像から窓の範囲だけ切り出す形で取る。
//! 窓単独のフィルターには、メニュー・ポップアップ・IME の候補窓のような別ウインドウが映らない。
//! 持ち主のアプリと、入力メソッドや窓の中身を受け持つ拡張のプロセスだけを含むディスプレイのフィルターなら、
//! それらが映り、他のアプリの窓が重なっても共有する窓は隠れない。
//! 判定は純粋な関数に分け、ScreenCaptureKit とプロセスの情報に触る部分を薄く保つ。

use std::collections::{BTreeMap, BTreeSet, HashMap};
use std::time::Instant;

use objc2::rc::Retained;
use objc2::AllocAnyThread as _;
use objc2_core_graphics::{CGError, CGGetActiveDisplayList};
use objc2_foundation::NSArray;
use objc2_screen_capture_kit::{SCContentFilter, SCShareableContent, SCWindow};

use super::control::{Rect, Target};

/// 窓の位置と、それを映すディスプレイの位置（グローバル座標、ポイント）。
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Placement {
    pub window: Rect,
    pub display: Rect,
}

/// 取得の設定へ渡す矩形。
#[derive(Debug, PartialEq)]
pub struct Geometry {
    /// ディスプレイの左上を原点にした、切り出す範囲（ポイント）。
    pub source: Rect,
    /// 出力の中で、切り出した範囲を置く位置（画素）。
    pub dest: Rect,
}

pub fn intersect(a: Rect, b: Rect) -> Option<Rect> {
    let (x0, y0) = (a.x.max(b.x), a.y.max(b.y));
    let (x1, y1) = ((a.x + a.w).min(b.x + b.w), (a.y + a.h).min(b.y + b.h));
    (x1 > x0 && y1 > y0).then_some(Rect {
        x: x0,
        y: y0,
        w: x1 - x0,
        h: y1 - y0,
    })
}

/// 窓と重なる面積が最も大きいディスプレイ。同じなら先のもの。どれとも重ならなければ `None`。
pub fn best_display(window: Rect, displays: &[(u32, Rect)]) -> Option<u32> {
    let mut best: Option<(u32, f64)> = None;
    for (id, frame) in displays {
        let Some(r) = intersect(window, *frame) else {
            continue;
        };
        let area = r.w * r.h;
        if best.is_none_or(|(_, a)| area > a) {
            best = Some((*id, area));
        }
    }
    best.map(|(id, _)| id)
}

/// ウインドウの元の矩形 `original` が、今のどのディスプレイにも掛からないとき（置いていたディスプレイが外されたとき）に、
/// 戻す大きさ。今ウインドウがある（`now`）ディスプレイの大きさまで。元の場所へ戻せるなら `None`。
pub fn size_without_home(
    original: Rect,
    now: Option<Rect>,
    displays: &[(u32, Rect)],
) -> Option<(f64, f64)> {
    let first = displays.first()?.1;
    if displays
        .iter()
        .any(|(_, d)| intersect(original, *d).is_some())
    {
        return None;
    }
    let room = now
        .and_then(|w| best_display(w, displays))
        .and_then(|id| displays.iter().find(|(d, _)| *d == id))
        .map_or(first, |(_, d)| *d);
    Some((original.w.min(room.w), original.h.min(room.h)))
}

/// 窓がディスプレイをほぼ覆っているか。出入りの動きの間だけディスプレイ全体の大きさになるパネルがある。
fn covers(window: Rect, display: Rect) -> bool {
    intersect(window, display).is_some_and(|r| r.w * r.h >= display.w * display.h * 0.9)
}

/// 窓がいずれかのディスプレイをほぼ覆っているか。
pub fn covers_display(window: Rect) -> bool {
    displays().iter().any(|(_, d)| covers(window, *d))
}

/// 窓の全体が縦横比を保って中央に収まる出力の上で、ディスプレイに出ている部分を置く位置を求める。
/// 画面の端からはみ出した部分は切り、映像の幾何は窓の全体と一致させる（端末の操作の座標がこれに頼る）。
/// 切り出しと置き先の縦横比が同じなので、アスペクト比の保持の設定に結果が左右されない。
pub fn geometry(p: &Placement, out: (u32, u32)) -> Option<Geometry> {
    let (w, d) = (p.window, p.display);
    if w.w <= 0.0 || w.h <= 0.0 || out.0 == 0 || out.1 == 0 {
        return None;
    }
    let visible = intersect(w, d)?;
    let (ow, oh) = (f64::from(out.0), f64::from(out.1));
    let s = (ow / w.w).min(oh / w.h);
    let (left, top) = ((ow - w.w * s) / 2.0, (oh - w.h * s) / 2.0);
    Some(Geometry {
        source: Rect {
            x: visible.x - d.x,
            y: visible.y - d.y,
            w: visible.w,
            h: visible.h,
        },
        dest: Rect {
            x: left + (visible.x - w.x) * s,
            y: top + (visible.y - w.y) * s,
            w: visible.w * s,
            h: visible.h * s,
        },
    })
}

/// 入力メソッドの置き場にある実行ファイルか。
pub fn is_input_method(path: &str, home: &str) -> bool {
    path.starts_with("/System/Library/Input Methods/")
        || path.starts_with("/Library/Input Methods/")
        || (!home.is_empty() && path.starts_with(&format!("{home}/Library/Input Methods/")))
}

/// 共有している窓の描画に加わりうる、別プロセスの種類。
#[derive(Clone, Copy, Debug, PartialEq)]
enum Helper {
    InputMethod,
    Extension,
}

fn helper_kind(path: &str, home: &str) -> Option<Helper> {
    if is_input_method(path, home) {
        Some(Helper::InputMethod)
    } else if path.contains(".appex/") {
        Some(Helper::Extension)
    } else {
        None
    }
}

/// 画面に出ているかを問わずウインドウを持つプロセスと、共有している窓と同じ矩形のウインドウを持つか。
pub type Owners = BTreeMap<i32, bool>;

/// `windows` は全ウインドウの `(持ち主, 矩形)`。
pub fn owners(
    shared: Option<Rect>,
    windows: impl IntoIterator<Item = (i32, Option<Rect>)>,
) -> Owners {
    let mut owners = Owners::new();
    for (pid, rect) in windows {
        *owners.entry(pid).or_default() |= shared.is_some() && rect == shared;
    }
    owners
}

/// 同じアプリの別ウインドウを映さないかと、その判定を覚えてよいか。
/// 普通のウインドウだけを外し、シートやポップオーバーのような付属の窓は映す。
/// `subroles` は AX の窓の一覧（AX が使えなければ `None`）。一覧に無い窓は、普通のウインドウではないか、
/// AX がまだ載せていない新しい普通のウインドウなので、覚えずに次の見直しで確かめる。
/// AX が使えないときは、レイヤーで見て覚えない。
pub fn decide(subroles: Option<&HashMap<u32, String>>, id: u32, layer: i64) -> (bool, bool) {
    match subroles {
        Some(map) => match map.get(&id) {
            Some(role) => (role == "AXStandardWindow", true),
            None => (false, false),
        },
        None => (layer == 0, false),
    }
}

/// フィルターの中身を決める、窓の外の条件。これが変わったときだけフィルターを作り直す。
#[derive(Clone, Debug, Default, PartialEq)]
pub struct Members {
    pub display: u32,
    /// 一緒に映す別プロセス。ウインドウを持つ入力メソッドと、共有している窓の中身を受け持つ拡張。
    pub helpers: BTreeSet<i32>,
    /// 映さない、同じアプリの別の普通のウインドウ。
    pub except: BTreeSet<u32>,
}

/// 共有している窓について、フィルターの条件を見張る。
pub struct Tracker {
    pub id: u32,
    pub pid: i32,
    /// 今のフィルターに反映した条件。
    pub members: Members,
    /// 窓ごとの判定。AX への問い合わせを繰り返さない。
    excepted: HashMap<u32, bool>,
    /// プロセスごとの種類。パスの問い合わせを繰り返さない。
    kinds: HashMap<i32, Option<Helper>>,
    /// フィルターの作り直しに失敗したとき、次に試す時刻。それまでは条件が変わっていても試さない。
    pub retry: Option<Instant>,
}

impl Tracker {
    fn new(id: u32, pid: i32) -> Self {
        Tracker {
            id,
            pid,
            members: Members::default(),
            excepted: HashMap::new(),
            kinds: HashMap::new(),
            retry: None,
        }
    }

    /// 窓が今の位置にあるときの条件。映すディスプレイが無ければ `None`。
    /// `siblings` は、同じアプリのウインドウの `(ID, レイヤー)`。
    /// 一緒に映す別プロセスは `owners` から選ぶ。
    pub fn desired(
        &mut self,
        window: Rect,
        siblings: &[(u32, i64)],
        owners: &Owners,
    ) -> Option<Members> {
        let display = best_display(window, &displays())?;
        let siblings: Vec<_> = siblings.iter().filter(|(id, _)| *id != self.id).collect();
        self.excepted
            .retain(|id, _| siblings.iter().any(|(s, _)| s == id));
        // AX の一覧は、判定の無い窓があるときだけ読む
        let unknown = siblings
            .iter()
            .any(|(id, _)| !self.excepted.contains_key(id));
        let subroles = unknown
            .then(|| super::ax::window_subroles(self.pid))
            .flatten();
        let mut except = BTreeSet::new();
        for &&(id, layer) in &siblings {
            let excepted = match self.excepted.get(&id) {
                Some(&e) => e,
                None => {
                    let (e, settled) = decide(subroles.as_ref(), id, layer);
                    if settled {
                        self.excepted.insert(id, e);
                    }
                    e
                }
            };
            if excepted {
                except.insert(id);
            }
        }
        Some(Members {
            display,
            helpers: self.helper_pids(owners),
            except,
        })
    }

    /// 一緒に映す別プロセス。パスを引くのは、初めて見るプロセスだけ。
    /// 窓の中身を拡張に任せるアプリ（システム設定など）では、メニューも拡張のウインドウになる。
    /// 今の中身を受け持つ拡張は、本体と同じ矩形のウインドウを持つので、それで選ぶ。
    fn helper_pids(&mut self, owners: &Owners) -> BTreeSet<i32> {
        let home = std::env::var("HOME").unwrap_or_default();
        self.kinds.retain(|pid, _| owners.contains_key(pid));
        owners
            .iter()
            .filter(|(pid, same_rect)| {
                let kind = *self
                    .kinds
                    .entry(**pid)
                    .or_insert_with(|| pid_path(**pid).and_then(|p| helper_kind(&p, &home)));
                match kind {
                    Some(Helper::InputMethod) => true,
                    Some(Helper::Extension) => **same_rect,
                    None => false,
                }
            })
            .map(|(pid, _)| *pid)
            .collect()
    }
}

/// 取得を始めるときの切り出しの状態。
pub struct Crop {
    pub placement: Placement,
    pub tracker: Tracker,
    /// 始めた時点で、窓が画面に出ているか。
    pub visible: bool,
}

/// 使えるディスプレイの番号と、グローバル座標（左上原点）の矩形。どのスレッドからも引ける。
pub fn displays() -> Vec<(u32, Rect)> {
    let mut ids = [0u32; 16];
    let mut count = 0u32;
    // SAFETY: 配列の長さと出力の先は、渡した大きさと合っている。
    let status = unsafe { CGGetActiveDisplayList(ids.len() as u32, ids.as_mut_ptr(), &mut count) };
    if status != CGError::Success {
        return Vec::new();
    }
    ids.iter()
        .take(count as usize)
        .filter_map(|&id| Some((id, super::control::bounds(Target::Display(id))?)))
        .collect()
}

fn pid_path(pid: i32) -> Option<String> {
    let mut buf = [0u8; libc::PROC_PIDPATHINFO_MAXSIZE as usize];
    // SAFETY: バッファの長さを渡している。
    let len = unsafe { libc::proc_pidpath(pid, buf.as_mut_ptr().cast(), buf.len() as u32) };
    (len > 0).then(|| String::from_utf8_lossy(&buf[..len as usize]).into_owned())
}

/// `members` の条件のディスプレイフィルター。必要なものが `content` に無ければ `None`。
// ponytail: 後から現れた窓は次の見直しまで映る。サンドボックスのアプリが開く保存・読み込みのパネルのような、
// 別プロセス（リモートビューサービス）の窓は含まれない。
pub fn filter(
    content: &SCShareableContent,
    id: u32,
    pid: i32,
    members: &Members,
) -> Option<Retained<SCContentFilter>> {
    unsafe {
        let display = content
            .displays()
            .iter()
            .find(|d| d.displayID() == members.display)?;
        let windows = content.windows();
        let owner = super::windows::find_window(content, id)?.owningApplication()?;
        let mut apps = vec![owner];
        apps.extend(content.applications().iter().filter(|a| {
            let p = a.processID();
            p != pid && members.helpers.contains(&p)
        }));
        let except: Vec<Retained<SCWindow>> = windows
            .iter()
            .filter(|w| members.except.contains(&w.windowID()))
            .collect();
        Some(
            SCContentFilter::initWithDisplay_includingApplications_exceptingWindows(
                SCContentFilter::alloc(),
                &display,
                &NSArray::from_retained_slice(&apps),
                &NSArray::from_retained_slice(&except),
            ),
        )
    }
}

/// 窓を切り出して映すフィルターと、見張りの状態。窓の持ち主やディスプレイが引けなければ `None`。
pub fn build(
    content: &SCShareableContent,
    window: &SCWindow,
) -> Option<(Retained<SCContentFilter>, Crop)> {
    let (id, frame, visible, pid) = unsafe {
        (
            window.windowID(),
            Rect::from_cg(window.frame())?,
            window.isOnScreen(),
            window.owningApplication()?.processID(),
        )
    };
    let siblings: Vec<(u32, i64)> = unsafe { content.windows() }
        .iter()
        .filter(|w| unsafe { w.isOnScreen() })
        .filter(|w| {
            unsafe { w.owningApplication() }.is_some_and(|a| unsafe { a.processID() } == pid)
        })
        .map(|w| unsafe { (w.windowID(), w.windowLayer() as i64) })
        .collect();
    let owners = owners(
        Some(frame),
        unsafe { content.windows() }.iter().filter_map(|w| unsafe {
            Some((w.owningApplication()?.processID(), Rect::from_cg(w.frame())))
        }),
    );
    let mut tracker = Tracker::new(id, pid);
    tracker.members = tracker.desired(frame, &siblings, &owners)?;
    let filter = filter(content, id, pid, &tracker.members)?;
    let placement = Placement {
        window: frame,
        display: super::control::bounds(Target::Display(tracker.members.display))?,
    };
    Some((
        filter,
        Crop {
            placement,
            tracker,
            visible,
        },
    ))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn r(x: f64, y: f64, w: f64, h: f64) -> Rect {
        Rect { x, y, w, h }
    }

    #[test]
    fn display_with_largest_overlap_wins() {
        let displays = [
            (1, r(0.0, 0.0, 1000.0, 800.0)),
            (2, r(1000.0, 0.0, 1000.0, 800.0)),
        ];
        assert_eq!(
            best_display(r(100.0, 100.0, 300.0, 300.0), &displays),
            Some(1)
        );
        assert_eq!(
            best_display(r(900.0, 100.0, 400.0, 300.0), &displays),
            Some(2)
        );
        // 同じ面積なら先のもの
        assert_eq!(
            best_display(r(800.0, 0.0, 400.0, 100.0), &displays),
            Some(1)
        );
        assert_eq!(best_display(r(5000.0, 0.0, 10.0, 10.0), &displays), None);
    }

    #[test]
    fn covering_the_display_ignores_the_menu_bar_gap() {
        let display = r(-1041.0, -2160.0, 3840.0, 2160.0);
        // メニューバーの分だけ低い、ディスプレイ全体の大きさの窓
        assert!(covers(r(-1041.0, -2130.0, 3840.0, 2130.0), display));
        assert!(!covers(r(593.0, -1612.0, 520.0, 137.0), display));
        assert!(!covers(
            r(0.0, 0.0, 3840.0, 2160.0),
            r(4000.0, 0.0, 100.0, 100.0)
        ));
    }

    #[test]
    fn fully_visible_window_maps_to_whole_output() {
        let p = Placement {
            window: r(100.0, 50.0, 400.0, 300.0),
            display: r(0.0, 0.0, 1000.0, 800.0),
        };
        let g = geometry(&p, (800, 600)).unwrap();
        assert_eq!(g.source, r(100.0, 50.0, 400.0, 300.0));
        assert_eq!(g.dest, r(0.0, 0.0, 800.0, 600.0));
    }

    #[test]
    fn source_is_local_to_the_display() {
        let p = Placement {
            window: r(1100.0, 50.0, 400.0, 300.0),
            display: r(1000.0, 0.0, 1000.0, 800.0),
        };
        assert_eq!(
            geometry(&p, (400, 300)).unwrap().source,
            r(100.0, 50.0, 400.0, 300.0)
        );
    }

    #[test]
    fn clipped_window_keeps_the_offset_of_the_visible_part() {
        // 左へ 100pt、上へ 50pt はみ出している。出力は 2 倍
        let p = Placement {
            window: r(-100.0, -50.0, 400.0, 300.0),
            display: r(0.0, 0.0, 1000.0, 800.0),
        };
        let g = geometry(&p, (800, 600)).unwrap();
        assert_eq!(g.source, r(0.0, 0.0, 300.0, 250.0));
        assert_eq!(g.dest, r(200.0, 100.0, 600.0, 500.0));
    }

    #[test]
    fn clipped_at_the_right_and_bottom_edge() {
        let p = Placement {
            window: r(800.0, 600.0, 400.0, 300.0),
            display: r(0.0, 0.0, 1000.0, 800.0),
        };
        let g = geometry(&p, (400, 300)).unwrap();
        assert_eq!(g.source, r(800.0, 600.0, 200.0, 200.0));
        assert_eq!(g.dest, r(0.0, 0.0, 200.0, 200.0));
    }

    #[test]
    fn output_with_other_aspect_centers_the_window() {
        let p = Placement {
            window: r(0.0, 0.0, 400.0, 200.0),
            display: r(0.0, 0.0, 1000.0, 800.0),
        };
        let g = geometry(&p, (800, 800)).unwrap();
        assert_eq!(g.dest, r(0.0, 200.0, 800.0, 400.0));
    }

    #[test]
    fn a_window_whose_display_is_gone_gets_only_its_size_back() {
        let internal = (1, r(0.0, 0.0, 1800.0, 1169.0));
        let external = (2, r(-1041.0, -2160.0, 3840.0, 2160.0));
        let original = r(879.0, -2130.0, 1920.0, 2130.0);
        let now = Some(r(0.0, 39.0, 1312.0, 840.0));
        assert_eq!(
            size_without_home(original, now, &[internal, external]),
            None
        );
        assert_eq!(
            size_without_home(original, now, &[internal]),
            Some((1800.0, 1169.0))
        );
        // 今の位置が引けなければ先頭のディスプレイで見る。一覧が引けなければ、元の場所へ戻す
        assert_eq!(
            size_without_home(original, None, &[internal]),
            Some((1800.0, 1169.0))
        );
        assert_eq!(size_without_home(original, now, &[]), None);
    }

    #[test]
    fn offscreen_window_has_no_geometry() {
        let p = Placement {
            window: r(2000.0, 0.0, 100.0, 100.0),
            display: r(0.0, 0.0, 1000.0, 800.0),
        };
        assert_eq!(geometry(&p, (100, 100)), None);
    }

    #[test]
    fn input_method_folders() {
        let home = "/Users/me";
        assert!(is_input_method(
            "/System/Library/Input Methods/JapaneseIM.app/x",
            home
        ));
        assert!(is_input_method(
            "/Library/Input Methods/Mozc.app/Contents/Resources/MozcRenderer.app/x",
            home
        ));
        assert!(is_input_method(
            "/Users/me/Library/Input Methods/Meltype.app/x",
            home
        ));
        assert!(!is_input_method(
            "/Users/other/Library/Input Methods/X.app/x",
            home
        ));
        assert!(!is_input_method("/Applications/Safari.app/x", home));
        assert!(!is_input_method(
            "/Users/me/Library/Input Methods/X.app/x",
            ""
        ));
    }

    #[test]
    fn helpers_are_input_methods_and_the_extension_over_the_window() {
        let ext = "/System/Library/ExtensionKit/Extensions/Sound.appex/Contents/MacOS/Sound";
        assert_eq!(helper_kind(ext, ""), Some(Helper::Extension));
        assert_eq!(helper_kind("/Applications/Slack.app/x", ""), None);

        let shared = r(0.0, 39.0, 740.0, 840.0);
        let owners = owners(
            Some(shared),
            [
                (1, Some(shared)),                     // 本体
                (2, Some(r(-12000.0, 0.0, 9.0, 9.0))), // 今のページの拡張（ほかの窓も持つ）
                (2, Some(shared)),
                (3, Some(r(0.0, 329.0, 740.0, 840.0))), // 前のページの拡張
                (4, Some(shared)),                      // 同じ矩形の、関係の無いアプリ
                (5, None),                              // 入力メソッド
            ],
        );
        let mut tracker = Tracker::new(10, 1);
        tracker.kinds = [
            (1, None),
            (2, Some(Helper::Extension)),
            (3, Some(Helper::Extension)),
            (4, None),
            (5, Some(Helper::InputMethod)),
        ]
        .into();
        assert_eq!(tracker.helper_pids(&owners), [2, 5].into());
        // 矩形が引けないときは、どの拡張も選ばない
        assert_eq!(super::owners(None, [(2, None)]), [(2, false)].into());
    }

    #[test]
    fn only_standard_windows_in_the_ax_list_are_excepted() {
        let map: HashMap<u32, String> = [
            (1, "AXStandardWindow".to_string()),
            (2, "AXFloatingWindow".to_string()),
        ]
        .into();
        assert_eq!(decide(Some(&map), 1, 0), (true, true));
        assert_eq!(decide(Some(&map), 2, 0), (false, true));
        // 一覧に無い窓（シートなど）は映し、覚えない
        assert_eq!(decide(Some(&map), 3, 0), (false, false));
        // AX が使えなければレイヤーで見て、覚えない
        assert_eq!(decide(None, 3, 0), (true, false));
        assert_eq!(decide(None, 3, 101), (false, false));
    }
}
