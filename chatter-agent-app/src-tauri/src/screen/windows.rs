//! 端末へ渡す「共有できるアプリ・ウインドウ・ディスプレイ」の一覧。
//!
//! 絞り込み・グループ化・JSON は純粋な関数に分け、ScreenCaptureKit と AppKit に触る部分を薄く保つ。

use std::collections::{HashMap, HashSet};
use std::sync::mpsc;
use std::sync::{Mutex, OnceLock};
use std::time::Duration;

use base64::Engine as _;
use block2::RcBlock;
use objc2::rc::{autoreleasepool, Retained};
use objc2::{sel, AllocAnyThread};
use objc2_app_kit::{
    NSApplicationActivationPolicy, NSBitmapImageFileType, NSBitmapImageRep, NSCompositingOperation,
    NSGraphicsContext, NSImage, NSRunningApplication, NSWorkspace, NSWorkspaceOpenConfiguration,
};
use objc2_core_foundation::{
    CFPreferencesAppSynchronize, CFPreferencesCopyAppValue, CFPropertyListCreateData,
    CFPropertyListFormat, CFString,
};
use objc2_core_foundation::{CGPoint, CGRect, CGSize};
use objc2_core_graphics::CGPreflightScreenCaptureAccess;
use objc2_foundation::{NSArray, NSDictionary, NSError, NSObjectProtocol as _, NSString, NSURL};
use objc2_screen_capture_kit::{SCContentFilter, SCShareableContent, SCWindow};
use serde_json::json;

use super::capture::Unsync;
use super::control::Rect;
use crate::server::lock;

/// 一覧の変化を見直す間隔。
pub const POLL: Duration = Duration::from_secs(2);
/// アプリを開いてから、共有できるウインドウが出るのを待つ上限と見直す間隔。
pub const OPEN_TIMEOUT: Duration = Duration::from_secs(15);
pub const OPEN_POLL: Duration = Duration::from_millis(500);
/// ScreenCaptureKit の応答を待つ上限。
const CONTENT_TIMEOUT: Duration = Duration::from_secs(5);
/// これより小さいウインドウは候補にしない（ポイント）。
const MIN_SIDE: f64 = 40.0;
const ICON_SIDE: f64 = 128.0;

// ── 純粋な部分 ──

pub struct AppInfo {
    pub pid: i32,
    /// バンドル ID。無ければ空。
    pub id: String,
    pub name: String,
    /// Dock に出る通常のアプリか。
    pub regular: bool,
}

pub struct WindowInfo {
    pub id: u32,
    pub pid: Option<i32>,
    pub layer: i64,
    pub width: f64,
    pub height: f64,
    pub title: String,
    pub on_screen: bool,
}

/// Dock に固定されたアプリ。
#[derive(Debug, PartialEq)]
pub struct DockEntry {
    pub id: String,
    pub name: String,
    /// 開くときの `file://` の URL。無ければ ID から引く。
    pub url: Option<String>,
}

#[derive(Debug, PartialEq)]
pub struct AppGroup {
    /// アイコンの鍵。ID が無いアプリは pid から作る。
    pub key: String,
    /// バンドル ID。無ければ空。
    pub id: String,
    /// 起動していなければ `None`。
    pub pid: Option<i32>,
    pub name: String,
    pub url: Option<String>,
    pub windows: Vec<(u32, String)>,
}

/// 最後に送った一覧。
#[derive(Default)]
pub struct Listed {
    /// アプリ ID と、開くときの URL。
    pub apps: HashMap<String, Option<String>>,
    pub windows: HashSet<u32>,
    pub displays: HashSet<u32>,
}

const FINDER: &str = "com.apple.finder";
// ponytail: ウインドウを出さないランチャーの固定リスト。増えたら Info.plist の LSUIElement 相当で見分ける。
const LAUNCHERS: &[&str] = &["com.apple.apps.launcher", "com.apple.launchpad.launcher"];

/// Dock の並び（Finder、固定のアプリ、それ以外の起動中のアプリ）。ウインドウは渡された順のまま。
/// 画面に出ていないウインドウは、最小化したものだけ残す（ウインドウタブの裏・隠したウインドウ・別の Space のものは映らない）。
/// アプリはバンドル ID で同じものと見なす（パスは当てにならない）。
pub fn group(
    dock: &[DockEntry],
    apps: &[AppInfo],
    windows: &[WindowInfo],
    minimized: &HashSet<u32>,
    own_pid: i32,
) -> Vec<AppGroup> {
    let usable = |a: &&AppInfo| a.regular && a.pid != own_pid;
    let windows_of = |pid: i32| -> Vec<(u32, String)> {
        windows
            .iter()
            .filter(|w| {
                w.pid == Some(pid)
                    && w.layer == 0
                    && w.width >= MIN_SIDE
                    && w.height >= MIN_SIDE
                    && (w.on_screen || minimized.contains(&w.id))
            })
            .map(|w| (w.id, w.title.clone()))
            .collect()
    };
    let finder = DockEntry {
        id: FINDER.into(),
        name: "Finder".into(),
        url: None,
    };
    let mut seen = HashSet::new();
    let mut out = Vec::new();
    for e in std::iter::once(&finder).chain(dock) {
        if LAUNCHERS.contains(&e.id.as_str())
            || apps.iter().any(|a| a.pid == own_pid && a.id == e.id)
            || !seen.insert(e.id.clone())
        {
            continue;
        }
        let running = apps.iter().find(|a| usable(a) && a.id == e.id);
        out.push(AppGroup {
            key: e.id.clone(),
            id: e.id.clone(),
            pid: running.map(|a| a.pid),
            name: running
                .map(|a| a.name.clone())
                .filter(|n| !n.is_empty())
                .unwrap_or_else(|| e.name.clone()),
            url: e.url.clone(),
            windows: running.map(|a| windows_of(a.pid)).unwrap_or_default(),
        });
    }
    for a in apps.iter().filter(usable) {
        if LAUNCHERS.contains(&a.id.as_str()) || (!a.id.is_empty() && !seen.insert(a.id.clone())) {
            continue;
        }
        let windows = windows_of(a.pid);
        if a.id.is_empty() && windows.is_empty() {
            continue;
        }
        out.push(AppGroup {
            key: if a.id.is_empty() {
                format!("pid:{}", a.pid)
            } else {
                a.id.clone()
            },
            id: a.id.clone(),
            pid: Some(a.pid),
            name: a.name.clone(),
            url: None,
            windows,
        });
    }
    out
}

/// ディスプレイを左から（同じ位置なら上から）並べ、同じ名前のものは並び順の番号で区別する。
/// 枠は Cocoa の座標（y が上向き）。
pub fn label_displays(mut displays: Vec<(u32, String, Rect)>) -> Vec<(u32, String)> {
    displays.sort_by(|(_, _, a), (_, _, b)| a.x.total_cmp(&b.x).then(b.y.total_cmp(&a.y)));
    let mut total: HashMap<&str, usize> = HashMap::new();
    for (_, name, _) in &displays {
        *total.entry(name).or_default() += 1;
    }
    let mut seen: HashMap<&str, usize> = HashMap::new();
    displays
        .iter()
        .map(|(id, name, _)| {
            if total[name.as_str()] < 2 {
                return (*id, name.clone());
            }
            let n = seen.entry(name).or_default();
            *n += 1;
            (*id, format!("{name} ({n})"))
        })
        .collect()
}

/// `shared` は、いま共有しているウインドウの ID。`shared_displays` はディスプレイの ID。
pub fn list_json(
    groups: &[AppGroup],
    shared: &HashSet<u32>,
    displays: &[(u32, String)],
    shared_displays: &HashSet<u32>,
    icon: impl Fn(&str) -> String,
) -> String {
    let apps: Vec<_> = groups
        .iter()
        .map(|g| {
            json!({
                "app": g.id,
                "name": g.name,
                "icon": icon(&g.key),
                "windows": g.windows.iter().map(|(id, title)| json!({"id": id, "title": title, "shared": shared.contains(id)})).collect::<Vec<_>>(),
            })
        })
        .collect();
    let displays: Vec<_> = displays
        .iter()
        .map(|(id, name)| json!({"id": id, "name": name, "shared": shared_displays.contains(id)}))
        .collect();
    json!({ "apps": apps, "displays": displays }).to_string()
}

/// `com.apple.dock` の `persistent-apps` から、バンドル ID を持つものだけを並び順のまま取る。
fn parse_dock(prefs: &plist::Value) -> Vec<DockEntry> {
    let Some(items) = prefs.as_array() else {
        return Vec::new();
    };
    items
        .iter()
        .filter_map(|item| {
            let tile = item.as_dictionary()?.get("tile-data")?.as_dictionary()?;
            let id = tile.get("bundle-identifier")?.as_string()?;
            let url = tile
                .get("file-data")
                .and_then(|f| f.as_dictionary()?.get("_CFURLString")?.as_string());
            let name = tile
                .get("file-label")
                .and_then(|n| n.as_string())
                .unwrap_or_default();
            (!id.is_empty()).then(|| DockEntry {
                id: id.into(),
                name: name.into(),
                url: url.map(Into::into),
            })
        })
        .collect()
}

pub const DENIED_JSON: &str = r#"{"denied":true}"#;

// ── ScreenCaptureKit / AppKit ──

pub fn permitted() -> bool {
    CGPreflightScreenCaptureAccess()
}

/// 応答しない・失敗したときは `None`。画面収録の許可は呼ぶ前に確かめる。
pub fn shareable() -> Option<Retained<SCShareableContent>> {
    let (tx, rx) = mpsc::channel();
    let done = RcBlock::new(
        move |content: *mut SCShareableContent, _err: *mut NSError| {
            let content = unsafe { Retained::retain(content) }.map(Unsync);
            let _ = tx.send(content);
        },
    );
    // 最小化した窓も候補にするため、画面上のものに絞らない（絞り込みは `group`）
    unsafe {
        SCShareableContent::getShareableContentExcludingDesktopWindows_onScreenWindowsOnly_completionHandler(
            true, false, &done,
        )
    };
    rx.recv_timeout(CONTENT_TIMEOUT).ok()?.map(|u| u.0)
}

/// `id` の窓。無ければ `None`。
pub fn find_window(content: &SCShareableContent, id: u32) -> Option<Retained<SCWindow>> {
    unsafe { content.windows() }
        .iter()
        .find(|w| unsafe { w.windowID() } == id)
}

/// ディスプレイ全体（メニューバー・Dock・デスクトップを含む）のフィルター。ディスプレイが無ければ `None`。
pub fn display_filter(content: &SCShareableContent, id: u32) -> Option<Retained<SCContentFilter>> {
    let display = unsafe { content.displays() }
        .iter()
        .find(|d| unsafe { d.displayID() } == id)?;
    Some(unsafe {
        SCContentFilter::initWithDisplay_excludingWindows(
            SCContentFilter::alloc(),
            &display,
            &NSArray::new(),
        )
    })
}

/// フィルターに含まれるウインドウ。`includedWindows` は macOS 15.2 以上で、無ければ空。
pub fn included(filter: &SCContentFilter) -> Vec<Retained<SCWindow>> {
    unsafe {
        if filter.respondsToSelector(sel!(includedWindows)) {
            filter.includedWindows().iter().collect()
        } else {
            Vec::new()
        }
    }
}

fn apps() -> Vec<(AppInfo, Retained<NSRunningApplication>)> {
    NSWorkspace::sharedWorkspace()
        .runningApplications()
        .iter()
        .map(|a| {
            let info = AppInfo {
                pid: a.processIdentifier(),
                id: a
                    .bundleIdentifier()
                    .map(|n| n.to_string())
                    .unwrap_or_default(),
                name: a.localizedName().map(|n| n.to_string()).unwrap_or_default(),
                regular: a.activationPolicy() == NSApplicationActivationPolicy::Regular,
            };
            (info, a)
        })
        .collect()
}

fn window_infos(content: &SCShareableContent) -> Vec<WindowInfo> {
    unsafe { content.windows() }
        .iter()
        .map(|w| unsafe {
            let frame = w.frame();
            WindowInfo {
                id: w.windowID(),
                pid: w.owningApplication().map(|a| a.processID()),
                layer: w.windowLayer() as i64,
                width: frame.size.width,
                height: frame.size.height,
                title: w.title().map(|t| t.to_string()).unwrap_or_default(),
                on_screen: w.isOnScreen(),
            }
        })
        .collect()
}

fn url_of(s: &str) -> Option<Retained<NSURL>> {
    NSURL::URLWithString(&NSString::from_str(s))
}

fn path_of(url: &NSURL) -> Option<String> {
    url.path().map(|p| p.to_string())
}

/// Dock の固定アプリ。アプリが無くなったものは落とす。Dock の設定が読めなければ空。
fn dock_entries() -> Vec<DockEntry> {
    let domain = CFString::from_str("com.apple.dock");
    CFPreferencesAppSynchronize(&domain);
    let Some(value) = CFPreferencesCopyAppValue(&CFString::from_str("persistent-apps"), &domain)
    else {
        return Vec::new();
    };
    // plist として読むため、バイナリの plist に直して渡す
    // SAFETY: 値は CFPreferences が返したプロパティリスト。エラーは受け取らない。
    let Some(data) = (unsafe {
        CFPropertyListCreateData(
            None,
            Some(&value),
            CFPropertyListFormat::BinaryFormat_v1_0,
            0,
            std::ptr::null_mut(),
        )
    }) else {
        return Vec::new();
    };
    let Ok(prefs) = plist::Value::from_reader(std::io::Cursor::new(data.to_vec())) else {
        return Vec::new();
    };
    parse_dock(&prefs)
        .into_iter()
        .filter_map(|mut e| {
            let url = url_of(e.url.as_deref()?)?;
            let path = path_of(&url)?;
            if !std::path::Path::new(&path).exists() {
                return None;
            }
            if e.name.is_empty() {
                e.name = std::path::Path::new(&path)
                    .file_stem()?
                    .to_string_lossy()
                    .into_owned();
            }
            Some(e)
        })
        .collect()
}

/// 許可があるときの一覧の JSON と、送った一覧のアプリとディスプレイ。取れなければ `None`。
/// `screens` は `sizing::screen_names` の結果。
pub fn snapshot_json(
    shared: &HashSet<u32>,
    screens: Vec<(u32, String, Rect)>,
    shared_displays: &HashSet<u32>,
) -> Option<(String, Listed)> {
    let content = shareable()?;
    let capturable: HashSet<u32> = unsafe { content.displays() }
        .iter()
        .map(|d| unsafe { d.displayID() })
        .collect();
    let displays = label_displays(
        screens
            .into_iter()
            .filter(|(id, _, _)| capturable.contains(id))
            .collect(),
    );
    autoreleasepool(|_| {
        let running = apps();
        let infos: Vec<AppInfo> = running
            .iter()
            .map(|(i, _)| AppInfo {
                pid: i.pid,
                id: i.id.clone(),
                name: i.name.clone(),
                regular: i.regular,
            })
            .collect();
        let windows = window_infos(&content);
        // 最小化は AX でしか分からないので、画面に出ていないウインドウを持つアプリにだけ聞く
        let hidden: HashSet<i32> = windows
            .iter()
            .filter(|w| !w.on_screen && w.layer == 0)
            .filter_map(|w| w.pid)
            .collect();
        let minimized: HashSet<u32> = infos
            .iter()
            .filter(|a| a.regular && hidden.contains(&a.pid))
            .flat_map(|a| super::ax::minimized(a.pid))
            .collect();
        let groups = group(
            &dock_entries(),
            &infos,
            &windows,
            &minimized,
            std::process::id() as i32,
        );
        let mut cache = lock(icons());
        // 一覧から外れたアプリの分は捨てる
        cache.retain(|key, _| groups.iter().any(|g| g.key == *key));
        for g in &groups {
            cache.entry(g.key.clone()).or_insert_with(|| {
                let image = match g.pid {
                    Some(pid) => running
                        .iter()
                        .find(|(i, _)| i.pid == pid)
                        .and_then(|(_, a)| a.icon()),
                    None => {
                        let url = g
                            .url
                            .as_deref()
                            .and_then(url_of)
                            .or_else(|| bundle_url(&g.id));
                        url.and_then(|u| path_of(&u)).map(|p| {
                            NSWorkspace::sharedWorkspace().iconForFile(&NSString::from_str(&p))
                        })
                    }
                };
                image.and_then(|i| icon_png_base64(&i)).unwrap_or_default()
            });
        }
        let json = list_json(&groups, shared, &displays, shared_displays, |key| {
            cache.get(key).cloned().unwrap_or_default()
        });
        let listed = Listed {
            displays: displays.iter().map(|(id, _)| *id).collect(),
            windows: groups
                .iter()
                .flat_map(|g| g.windows.iter().map(|(id, _)| *id))
                .collect(),
            apps: groups
                .into_iter()
                .filter(|g| !g.id.is_empty())
                .map(|g| (g.id, g.url))
                .collect(),
        };
        Some((json, listed))
    })
}

fn bundle_url(id: &str) -> Option<Retained<NSURL>> {
    NSWorkspace::sharedWorkspace().URLForApplicationWithBundleIdentifier(&NSString::from_str(id))
}

fn running_with_id(id: &str) -> Vec<Retained<NSRunningApplication>> {
    NSRunningApplication::runningApplicationsWithBundleIdentifier(&NSString::from_str(id))
        .iter()
        .collect()
}

/// アプリを開く。起動していれば開き直しを頼む。開く先が引けなければ `false`。
pub fn open_app(id: &str, dock_url: Option<&str>) -> bool {
    let url = dock_url
        .and_then(url_of)
        .filter(|u| path_of(u).is_some_and(|p| std::path::Path::new(&p).exists()))
        .or_else(|| running_with_id(id).iter().find_map(|a| a.bundleURL()))
        .or_else(|| bundle_url(id));
    let Some(url) = url else {
        return false;
    };
    NSWorkspace::sharedWorkspace().openApplicationAtURL_configuration_completionHandler(
        &url,
        &NSWorkspaceOpenConfiguration::configuration(),
        None,
    );
    true
}

/// アプリの共有できるウインドウ。`shared` に入っているものは選ばない。フォーカスのある窓があればそれ、無ければ先頭。
pub fn find_app_window(id: &str, shared: &HashSet<u32>) -> Option<u32> {
    let content = shareable()?;
    autoreleasepool(|_| {
        let infos: Vec<AppInfo> = running_with_id(id)
            .iter()
            .map(|a| AppInfo {
                pid: a.processIdentifier(),
                id: id.into(),
                name: String::new(),
                regular: true,
            })
            .collect();
        let windows = window_infos(&content);
        let minimized: HashSet<u32> = infos
            .iter()
            .flat_map(|a| super::ax::minimized(a.pid))
            .collect();
        let found = group(&[], &infos, &windows, &minimized, std::process::id() as i32);
        let ids: Vec<u32> = found
            .iter()
            .flat_map(|g| g.windows.iter().map(|(w, _)| *w))
            .filter(|w| !shared.contains(w))
            .collect();
        let focused = found
            .iter()
            .filter_map(|g| g.pid)
            .find_map(super::ax::focused_window)
            .filter(|w| ids.contains(w));
        focused.or_else(|| ids.first().copied())
    })
}

fn icons() -> &'static Mutex<HashMap<String, String>> {
    static CACHE: OnceLock<Mutex<HashMap<String, String>>> = OnceLock::new();
    CACHE.get_or_init(Default::default)
}

/// アイコンを 128×128 の PNG にして base64 で返す。
fn icon_png_base64(icon: &NSImage) -> Option<String> {
    unsafe {
        let rep = NSBitmapImageRep::initWithBitmapDataPlanes_pixelsWide_pixelsHigh_bitsPerSample_samplesPerPixel_hasAlpha_isPlanar_colorSpaceName_bytesPerRow_bitsPerPixel(
            NSBitmapImageRep::alloc(),
            std::ptr::null_mut(),
            ICON_SIDE as isize,
            ICON_SIDE as isize,
            8,
            4,
            true,
            false,
            &NSString::from_str("NSDeviceRGBColorSpace"),
            0,
            0,
        )?;
        let ctx = NSGraphicsContext::graphicsContextWithBitmapImageRep(&rep)?;
        NSGraphicsContext::saveGraphicsState_class();
        NSGraphicsContext::setCurrentContext(Some(&ctx));
        icon.drawInRect_fromRect_operation_fraction(
            CGRect::new(CGPoint::new(0.0, 0.0), CGSize::new(ICON_SIDE, ICON_SIDE)),
            CGRect::ZERO,
            NSCompositingOperation::SourceOver,
            1.0,
        );
        ctx.flushGraphics();
        NSGraphicsContext::restoreGraphicsState_class();
        let png = rep
            .representationUsingType_properties(NSBitmapImageFileType::PNG, &NSDictionary::new())?;
        Some(base64::engine::general_purpose::STANDARD.encode(png.to_vec()))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn app(pid: i32, id: &str, name: &str, regular: bool) -> AppInfo {
        AppInfo {
            pid,
            id: id.into(),
            name: name.into(),
            regular,
        }
    }

    fn dock(id: &str, name: &str, url: &str) -> DockEntry {
        DockEntry {
            id: id.into(),
            name: name.into(),
            url: Some(url.into()),
        }
    }

    fn win(id: u32, pid: Option<i32>, title: &str) -> WindowInfo {
        WindowInfo {
            id,
            pid,
            layer: 0,
            width: 800.0,
            height: 600.0,
            title: title.into(),
            on_screen: true,
        }
    }

    fn ids(g: &[AppGroup]) -> Vec<&str> {
        g.iter().map(|g| g.id.as_str()).collect()
    }

    #[test]
    fn finder_then_dock_then_running_others() {
        let d = [
            dock("b", "B", "file:///B.app/"),
            dock("a", "A", "file:///A.app/"),
        ];
        let apps = [
            app(1, "x", "X", true),
            app(2, "a", "A", true),
            app(3, "com.apple.finder", "Finder", true),
        ];
        let g = group(&d, &apps, &[], &HashSet::new(), 99);
        assert_eq!(ids(&g), ["com.apple.finder", "b", "a", "x"]);
    }

    #[test]
    fn dedupes_by_bundle_id_across_paths() {
        let d = [
            dock("a", "A", "file:///System/Cryptexes/A.app/"),
            dock("a", "A2", "file:///Applications/A.app/"),
        ];
        let apps = [app(1, "a", "A", true), app(2, "a", "A", true)];
        let g = group(&d, &apps, &[], &HashSet::new(), 99);
        assert_eq!(ids(&g), ["com.apple.finder", "a"]);
        assert_eq!(g[1].pid, Some(1));
    }

    #[test]
    fn not_running_dock_app_has_no_windows_and_dock_name() {
        let d = [dock("a", "Label", "file:///A.app/")];
        let g = group(&d, &[], &[], &HashSet::new(), 99);
        assert_eq!(g[1].pid, None);
        assert_eq!(g[1].name, "Label");
        assert!(g[1].windows.is_empty());
        assert_eq!(g[1].url.as_deref(), Some("file:///A.app/"));
    }

    #[test]
    fn running_name_wins_over_dock_label() {
        let d = [dock("a", "Label", "file:///A.app/")];
        let g = group(&d, &[app(1, "a", "Real", true)], &[], &HashSet::new(), 99);
        assert_eq!(g[1].name, "Real");
    }

    #[test]
    fn excludes_launchers_own_app_and_non_regular() {
        let d = [
            dock(
                "com.apple.launchpad.launcher",
                "Launchpad",
                "file:///L.app/",
            ),
            dock("own", "Own", "file:///Own.app/"),
        ];
        let apps = [
            app(1, "com.apple.apps.launcher", "Apps", true),
            app(3, "own", "Own", true),
            app(4, "acc", "Accessory", false),
        ];
        let g = group(&d, &apps, &[], &HashSet::new(), 3);
        assert_eq!(ids(&g), ["com.apple.finder"]);
    }

    #[test]
    fn id_less_running_app_only_with_windows() {
        let apps = [app(1, "", "NoWin", true), app(2, "", "Win", true)];
        let windows = [win(10, Some(2), "w")];
        let g = group(&[], &apps, &windows, &HashSet::new(), 99);
        assert_eq!(g.len(), 2);
        assert_eq!((g[1].key.as_str(), g[1].id.as_str()), ("pid:2", ""));
    }

    #[test]
    fn windows_keep_order_and_filter() {
        let mut small = win(20, Some(1), "small");
        small.width = 10.0;
        let mut overlay = win(21, Some(1), "overlay");
        overlay.layer = 25;
        let mut tab = win(30, Some(1), "tab");
        tab.on_screen = false;
        let mut min = win(31, Some(1), "min");
        min.on_screen = false;
        let windows = [
            small,
            overlay,
            win(22, Some(1), "ok"),
            tab,
            min,
            win(25, None, "orphan"),
            win(23, Some(2), "other"),
        ];
        let g = group(
            &[],
            &[app(1, "a", "A", true)],
            &windows,
            &HashSet::from([31]),
            0,
        );
        assert_eq!(
            g[1].windows,
            vec![(22, "ok".to_string()), (31, "min".to_string())]
        );
    }

    #[test]
    fn json_shape_with_empty_title_and_icon() {
        let g = group(
            &[],
            &[app(1, "a", "A", true)],
            &[win(7, Some(1), "")],
            &HashSet::new(),
            0,
        );
        let v: serde_json::Value = serde_json::from_str(&list_json(
            &g,
            &HashSet::new(),
            &[],
            &HashSet::new(),
            |_| String::new(),
        ))
        .unwrap();
        assert_eq!(
            v["apps"][1],
            serde_json::json!({"app":"a","name":"A","icon":"","windows":[{"id":7,"title":"","shared":false}]})
        );
    }

    #[test]
    fn json_marks_shared_windows() {
        let g = group(
            &[],
            &[app(1, "a", "A", true)],
            &[win(7, Some(1), "x"), win(8, Some(1), "y")],
            &HashSet::new(),
            0,
        );
        let v: serde_json::Value = serde_json::from_str(&list_json(
            &g,
            &HashSet::from([8]),
            &[],
            &HashSet::new(),
            |_| String::new(),
        ))
        .unwrap();
        let flags: Vec<_> = v["apps"][1]["windows"]
            .as_array()
            .unwrap()
            .iter()
            .map(|w| (w["id"].as_u64().unwrap(), w["shared"].as_bool().unwrap()))
            .collect();
        assert_eq!(flags, [(7, false), (8, true)]);
    }

    #[test]
    fn parses_dock_prefs() {
        let xml = r#"<plist><array>
          <dict><key>tile-data</key><dict>
            <key>bundle-identifier</key><string>com.apple.Safari</string>
            <key>file-label</key><string>Safari</string>
            <key>file-data</key><dict><key>_CFURLString</key><string>file:///Safari.app/</string></dict>
          </dict></dict>
          <dict><key>tile-data</key><dict><key>file-label</key><string>No id</string></dict></dict>
        </array></plist>"#;
        let v = plist::Value::from_reader_xml(xml.as_bytes()).unwrap();
        assert_eq!(
            parse_dock(&v),
            vec![dock("com.apple.Safari", "Safari", "file:///Safari.app/")]
        );
    }

    #[test]
    fn denied_is_valid_json() {
        let v: serde_json::Value = serde_json::from_str(DENIED_JSON).unwrap();
        assert_eq!(v["denied"], true);
    }

    #[test]
    fn displays_are_ordered_and_only_duplicate_names_are_numbered() {
        let at = |x, y| Rect {
            x,
            y,
            w: 100.0,
            h: 100.0,
        };
        let got = label_displays(vec![
            (1, "LG".into(), at(100.0, 0.0)),
            (2, "Built-in".into(), at(0.0, 0.0)),
            (3, "LG".into(), at(100.0, 100.0)),
        ]);
        assert_eq!(
            got,
            [
                (2, "Built-in".to_string()),
                (3, "LG (1)".to_string()),
                (1, "LG (2)".to_string()),
            ]
        );
    }

    #[test]
    fn list_always_carries_displays() {
        let parse = |displays: &[(u32, String)]| -> serde_json::Value {
            serde_json::from_str(&list_json(
                &[],
                &HashSet::new(),
                displays,
                &HashSet::from([2]),
                |_| String::new(),
            ))
            .unwrap()
        };
        assert_eq!(parse(&[])["displays"], json!([]));
        assert_eq!(
            parse(&[(2, "A".into())])["displays"],
            json!([{"id": 2, "name": "A", "shared": true}])
        );
    }
}
