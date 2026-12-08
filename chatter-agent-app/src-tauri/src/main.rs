#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod clients;
mod control;
mod mascot;
mod mascot_app;
#[cfg(target_os = "macos")]
mod screen;
mod server;
mod text;
mod update;

use std::path::PathBuf;
use std::sync::Mutex;
use std::thread;

use clients::Clients;
use serde::{Deserialize, Serialize};
use server::{Manager, Status};
use tauri::image::Image;
use tauri::menu::{CheckMenuItemBuilder, MenuBuilder, MenuItemBuilder, PredefinedMenuItem};
use tauri::tray::TrayIconBuilder;
use tauri::{Manager as _, RunEvent};
use tauri_plugin_autostart::{MacosLauncher, ManagerExt as _};
use tauri_plugin_opener::OpenerExt as _;

/// ChatterAgent 自身の設定。
#[derive(Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct Settings {
    dev_core_dir: Option<PathBuf>,
    #[serde(default = "yes")]
    mascot_visible: bool,
    #[serde(default = "yes")]
    check_updates: bool,
    /// 検証用に、更新の取得元を `owner/repo` で差し替える。
    #[serde(default)]
    dev_update_repo: Option<String>,
    /// 画面の表示を許可した端末。
    #[serde(default)]
    screen_peers: Vec<ScreenPeer>,
    /// 画面を共有している間の、Mac の音の扱い。
    #[serde(default)]
    screen_audio: ScreenAudio,
    /// 共有中、端末のマイクを Mac の BlackHole へ流す。
    #[serde(default)]
    screen_mic: bool,
    /// 共有中、端末からの操作を Mac のマウスとして入れる。
    #[serde(default)]
    screen_control: bool,
    /// 端末の接続中、ホストのディスプレイを暗くする。
    #[serde(default)]
    screen_dim: bool,
    /// 共有していない間も `port + 1` で待ち受け、承認済みの端末と繋いだままにする。
    #[serde(default)]
    screen_standby: bool,
}

/// 共有中の音。`Remote` は端末だけで鳴らし、`Both` は Mac でも鳴らす。
#[derive(Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
enum ScreenAudio {
    Off,
    #[default]
    Remote,
    Both,
}

/// 許可した端末。`label` は許可したときの IP。
#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct ScreenPeer {
    fingerprint: String,
    label: String,
    approved_at: String,
}

fn yes() -> bool {
    true
}

impl Default for Settings {
    fn default() -> Self {
        Settings {
            dev_core_dir: None,
            mascot_visible: true,
            check_updates: true,
            dev_update_repo: None,
            screen_peers: Vec::new(),
            screen_audio: ScreenAudio::default(),
            screen_mic: false,
            screen_control: false,
            screen_dim: false,
            screen_standby: false,
        }
    }
}

/// 読み→差し替え→書きを直列にする。メニューと `Clients` が別スレッドから書くため。
static SETTINGS_LOCK: Mutex<()> = Mutex::new(());

/// 他のキーを残して差し替える。
pub(crate) fn update_settings(
    path: &std::path::Path,
    change: impl FnOnce(&mut Settings),
) -> std::io::Result<()> {
    let _guard = SETTINGS_LOCK.lock().unwrap_or_else(|e| e.into_inner());
    let mut settings = Settings::read(path)?;
    change(&mut settings);
    settings.save(path)
}

impl Settings {
    /// 無ければ既定値。あっても JSON として読めなければ `Err`（書き直して壊さないため）。
    fn read(path: &std::path::Path) -> std::io::Result<Self> {
        match std::fs::read_to_string(path) {
            Ok(s) => serde_json::from_str(&s)
                .map_err(|e| std::io::Error::new(std::io::ErrorKind::InvalidData, e)),
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(Settings::default()),
            Err(e) => Err(e),
        }
    }

    fn load(path: &std::path::Path) -> Self {
        Self::read(path).unwrap_or_default()
    }

    /// tmp に書いてから rename し、書きかけを残さない。
    fn save(&self, path: &std::path::Path) -> std::io::Result<()> {
        if let Some(dir) = path.parent() {
            std::fs::create_dir_all(dir)?;
        }
        let tmp = path.with_extension("json.tmp");
        std::fs::write(&tmp, serde_json::to_vec_pretty(self)?)?;
        std::fs::rename(tmp, path)
    }
}

#[derive(serde::Serialize)]
struct About {
    version: String,
    notice: &'static str,
}

/// 通知はビルド時にリポジトリの NOTICE を埋め込む。コピーを持たないので食い違わない。
#[tauri::command]
fn about(app: tauri::AppHandle) -> About {
    About {
        version: app.package_info().version.to_string(),
        notice: include_str!("../../../NOTICE"),
    }
}

fn settings_file(app: &tauri::AppHandle) -> Result<PathBuf, String> {
    Ok(app
        .path()
        .app_config_dir()
        .map_err(|e| e.to_string())?
        .join("settings.json"))
}

#[tauri::command]
fn screen_peers(app: tauri::AppHandle) -> Result<Vec<ScreenPeer>, String> {
    Ok(Settings::read(&settings_file(&app)?)
        .map_err(|e| e.to_string())?
        .screen_peers)
}

#[tauri::command]
fn screen_viewer(app: tauri::AppHandle) -> Option<String> {
    #[cfg(target_os = "macos")]
    if let Some(screen) = app.try_state::<screen::Screen>() {
        return screen.viewer_fingerprint();
    }
    let _ = app;
    None
}

#[tauri::command]
fn screen_audio(app: tauri::AppHandle) -> Result<ScreenAudio, String> {
    Ok(Settings::read(&settings_file(&app)?)
        .map_err(|e| e.to_string())?
        .screen_audio)
}

#[tauri::command]
async fn screen_audio_set(app: tauri::AppHandle, mode: ScreenAudio) -> Result<(), String> {
    tauri::async_runtime::spawn_blocking(move || {
        let mut before = mode;
        update_settings(&settings_file(&app)?, |s| {
            before = std::mem::replace(&mut s.screen_audio, mode)
        })
        .map_err(|e| e.to_string())?;
        #[cfg(target_os = "macos")]
        if let Some(screen) = app.try_state::<screen::Screen>() {
            screen.audio_changed(before, mode);
        }
        #[cfg(not(target_os = "macos"))]
        let _ = before;
        Ok(())
    })
    .await
    .map_err(|e| e.to_string())?
}

#[tauri::command]
fn screen_mic(app: tauri::AppHandle) -> Result<bool, String> {
    Ok(Settings::read(&settings_file(&app)?)
        .map_err(|e| e.to_string())?
        .screen_mic)
}

#[tauri::command]
async fn screen_mic_set(app: tauri::AppHandle, enabled: bool) -> Result<(), String> {
    tauri::async_runtime::spawn_blocking(move || {
        update_settings(&settings_file(&app)?, |s| s.screen_mic = enabled)
            .map_err(|e| e.to_string())?;
        #[cfg(target_os = "macos")]
        if let Some(screen) = app.try_state::<screen::Screen>() {
            screen.mic_changed();
        }
        Ok(())
    })
    .await
    .map_err(|e| e.to_string())?
}

#[tauri::command]
fn screen_standby(app: tauri::AppHandle) -> Result<bool, String> {
    Ok(Settings::read(&settings_file(&app)?)
        .map_err(|e| e.to_string())?
        .screen_standby)
}

#[tauri::command]
async fn screen_standby_set(app: tauri::AppHandle, enabled: bool) -> Result<(), String> {
    tauri::async_runtime::spawn_blocking(move || {
        update_settings(&settings_file(&app)?, |s| s.screen_standby = enabled)
            .map_err(|e| e.to_string())?;
        #[cfg(target_os = "macos")]
        if let Some(screen) = app.try_state::<screen::Screen>() {
            screen.standby_changed(enabled);
        }
        Ok(())
    })
    .await
    .map_err(|e| e.to_string())?
}

#[tauri::command]
fn screen_control(app: tauri::AppHandle) -> Result<bool, String> {
    Ok(Settings::read(&settings_file(&app)?)
        .map_err(|e| e.to_string())?
        .screen_control)
}

#[tauri::command]
async fn screen_control_set(app: tauri::AppHandle, enabled: bool) -> Result<(), String> {
    tauri::async_runtime::spawn_blocking(move || {
        update_settings(&settings_file(&app)?, |s| s.screen_control = enabled)
            .map_err(|e| e.to_string())?;
        #[cfg(target_os = "macos")]
        if let Some(screen) = app.try_state::<screen::Screen>() {
            screen.control_changed(enabled);
        }
        Ok(())
    })
    .await
    .map_err(|e| e.to_string())?
}

#[tauri::command]
fn screen_dim(app: tauri::AppHandle) -> Result<bool, String> {
    Ok(Settings::read(&settings_file(&app)?)
        .map_err(|e| e.to_string())?
        .screen_dim)
}

#[tauri::command]
async fn screen_dim_set(app: tauri::AppHandle, enabled: bool) -> Result<(), String> {
    tauri::async_runtime::spawn_blocking(move || {
        update_settings(&settings_file(&app)?, |s| s.screen_dim = enabled)
            .map_err(|e| e.to_string())?;
        #[cfg(target_os = "macos")]
        if let Some(screen) = app.try_state::<screen::Screen>() {
            screen.dim_changed(enabled);
        }
        Ok(())
    })
    .await
    .map_err(|e| e.to_string())?
}

/// URL は WebView から受け取らず、ここで固定する。
#[tauri::command]
async fn open_blackhole_page(app: tauri::AppHandle) -> Result<(), String> {
    tauri::async_runtime::spawn_blocking(move || {
        app.opener()
            .open_url(
                "https://github.com/ExistentialAudio/BlackHole",
                None::<&str>,
            )
            .map_err(|e| e.to_string())
    })
    .await
    .map_err(|e| e.to_string())?
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct Permissions {
    screen_capture: bool,
    accessibility: bool,
    /// 判定できないときは `None`。
    audio_capture: Option<bool>,
    /// マイクの転送先にできる BlackHole が入っているか。
    blackhole: bool,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
enum PrivacyPane {
    ScreenCapture,
    Accessibility,
    AudioCapture,
}

#[cfg(target_os = "macos")]
mod tcc {
    #[link(name = "ApplicationServices", kind = "framework")]
    extern "C" {
        /// `Boolean`（`unsigned char`）で返る。
        pub fn AXIsProcessTrusted() -> u8;
    }
}

/// アクセシビリティ（デバイスの制御とデータへのアクセス）の許可。システム設定の切り替えがその場で反映される。
#[cfg(target_os = "macos")]
pub(crate) fn accessibility_trusted() -> bool {
    // SAFETY: 引数も副作用も無い問い合わせ。
    unsafe { tcc::AXIsProcessTrusted() != 0 }
}

/// macOS の許可の現況。確かめるだけで、許可のダイアログは出さない。
#[tauri::command]
async fn permissions() -> Result<Permissions, String> {
    tauri::async_runtime::spawn_blocking(|| {
        #[cfg(target_os = "macos")]
        {
            Ok(Permissions {
                screen_capture: objc2_core_graphics::CGPreflightScreenCaptureAccess(),
                accessibility: accessibility_trusted(),
                audio_capture: screen::audio_permission(),
                blackhole: screen::blackhole_present(),
            })
        }
        #[cfg(not(target_os = "macos"))]
        Err("unsupported".to_string())
    })
    .await
    .map_err(|e| e.to_string())?
}

fn privacy_pane_url(pane: &PrivacyPane) -> String {
    let anchor = match pane {
        PrivacyPane::ScreenCapture => "Privacy_ScreenCapture",
        PrivacyPane::Accessibility => "Privacy_Accessibility",
        PrivacyPane::AudioCapture => "Privacy_AudioCapture",
    };
    format!("x-apple.systempreferences:com.apple.preference.security?{anchor}")
}

/// URL は WebView から受け取らず、ここで固定する。
#[tauri::command]
async fn open_privacy_pane(app: tauri::AppHandle, pane: PrivacyPane) -> Result<(), String> {
    let url = privacy_pane_url(&pane);
    tauri::async_runtime::spawn_blocking(move || {
        app.opener()
            .open_url(url, None::<&str>)
            .map_err(|e| e.to_string())
    })
    .await
    .map_err(|e| e.to_string())?
}

#[tauri::command]
fn screen_revoke(app: tauri::AppHandle, fingerprint: String) -> Result<(), String> {
    update_settings(&settings_file(&app)?, |s| {
        s.screen_peers.retain(|p| p.fingerprint != fingerprint)
    })
    .map_err(|e| e.to_string())?;
    #[cfg(target_os = "macos")]
    if let Some(screen) = app.try_state::<screen::Screen>() {
        screen.disconnect_fingerprint(&fingerprint);
    }
    Ok(())
}

/// 設定窓を前面に出す。無ければ作る。
fn open_settings(app: &tauri::AppHandle, title: &str) {
    if let Some(w) = app.get_webview_window("settings") {
        let _ = w.unminimize();
        let _ = w.show();
        let _ = w.set_focus();
        return;
    }
    let built = tauri::WebviewWindowBuilder::new(
        app,
        "settings",
        tauri::WebviewUrl::App("index.html".into()),
    )
    .title(title)
    .inner_size(520.0, 720.0)
    // 幅は固定で、高さだけ変えられる。
    .min_inner_size(520.0, 400.0)
    .max_inner_size(520.0, 4000.0)
    .resizable(true)
    .build();
    // Accessory アプリは自分から前面に出ない。
    if let Ok(w) = built {
        let _ = w.set_focus();
    }
}

/// ペアリング窓を前面に出す。無ければ作る。
fn open_pairing(app: &tauri::AppHandle, title: &str) {
    if let Some(w) = app.get_webview_window("pairing") {
        let _ = w.unminimize();
        let _ = w.show();
        let _ = w.set_focus();
        return;
    }
    let built = tauri::WebviewWindowBuilder::new(
        app,
        "pairing",
        tauri::WebviewUrl::App("pairing.html".into()),
    )
    .title(title)
    .inner_size(360.0, 340.0)
    .resizable(false)
    .build();
    if let Ok(w) = built {
        let _ = w.set_focus();
    }
}

fn main() {
    tauri::Builder::default()
        .plugin(tauri_plugin_dialog::init())
        .plugin(tauri_plugin_opener::init())
        .plugin(tauri_plugin_updater::Builder::new().build())
        .plugin(tauri_plugin_global_shortcut::Builder::new().build())
        .plugin(tauri_plugin_autostart::init(
            MacosLauncher::LaunchAgent,
            None,
        ))
        .invoke_handler(tauri::generate_handler![
            control::server_request,
            mascot::mascot_settings_get,
            mascot::mascot_settings_set,
            mascot::pick_vrm,
            mascot::confirm,
            mascot::mascot_reset,
            mascot::mascot_state,
            mascot::mascot_version,
            mascot::mascot_request,
            text::lang,
            update::update_info,
            update::update_set_auto,
            screen_peers,
            screen_viewer,
            screen_revoke,
            screen_audio,
            screen_audio_set,
            screen_mic,
            screen_mic_set,
            screen_control,
            screen_control_set,
            screen_dim,
            screen_dim_set,
            screen_standby,
            screen_standby_set,
            open_blackhole_page,
            permissions,
            open_privacy_pane,
            about,
        ])
        .setup(|app| {
            // tao は起動時に Regular へ戻すため、LSUIElement だけでは Dock に出る。
            #[cfg(target_os = "macos")]
            app.set_activation_policy(tauri::ActivationPolicy::Accessory);

            let t = text::current();
            let settings_path = settings_file(app.handle())?;
            let visible = Settings::load(&settings_path).mascot_visible;
            let status_item = MenuItemBuilder::with_id("status", t.status(&Status::Stopped))
                .enabled(false)
                .build(app)?;
            let mute_item = CheckMenuItemBuilder::with_id("mute", t.mute).build(app)?;
            let visible_item = MenuItemBuilder::with_id(
                "visible",
                if visible {
                    t.hide_mascot
                } else {
                    t.show_mascot
                },
            )
            .build(app)?;
            let settings_item = MenuItemBuilder::with_id("settings", t.settings).build(app)?;
            let pairing_item = MenuItemBuilder::with_id("pairing", t.pairing).build(app)?;
            // 画面の取得に使うピッカーは macOS 14 から。端末との接続の状態は、共有の操作と別の行に出す。
            #[cfg(target_os = "macos")]
            let screen_items = objc2::available!(macos = 14.0)
                .then(|| -> tauri::Result<_> {
                    Ok((
                        MenuItemBuilder::with_id("screen_status", t.screen_device_none)
                            .enabled(false)
                            .build(app)?,
                        MenuItemBuilder::with_id("screen", t.screen_share).build(app)?,
                    ))
                })
                .transpose()?;
            let update_item = MenuItemBuilder::with_id("update", t.update_check).build(app)?;
            let restart_item = MenuItemBuilder::with_id("restart", t.start)
                .enabled(false)
                .build(app)?;
            let open_log_item = MenuItemBuilder::with_id("open_log", t.open_log).build(app)?;
            let autostart_item = CheckMenuItemBuilder::with_id("autostart", t.autostart)
                .checked(app.autolaunch().is_enabled().unwrap_or(false))
                .build(app)?;
            let quit_item = MenuItemBuilder::with_id("quit", t.quit).build(app)?;
            let mut menu = MenuBuilder::new(app)
                .item(&status_item)
                .item(&PredefinedMenuItem::separator(app)?)
                .item(&mute_item)
                .item(&visible_item)
                .item(&PredefinedMenuItem::separator(app)?)
                .item(&settings_item);
            #[cfg(target_os = "macos")]
            if let Some((status, item)) = &screen_items {
                menu = menu.item(status).item(item);
            }
            let menu = menu
                .item(&pairing_item)
                .item(&update_item)
                .item(&restart_item)
                .item(&open_log_item)
                .item(&autostart_item)
                .item(&PredefinedMenuItem::separator(app)?)
                .item(&quit_item)
                .build()?;

            let log_path = app.path().app_log_dir()?.join("server.log");
            let (si, ri) = (status_item.clone(), restart_item.clone());
            let (settings, settings_err) = match Settings::read(&settings_path) {
                Ok(s) => (s, None),
                Err(e) => (Settings::default(), Some(e)),
            };
            let core = server::pick_core(settings.dev_core_dir, server::bundled_bin());
            let dev = matches!(core, Some(server::Core::Dir(_)));
            let (mi, vi) = (mute_item.clone(), visible_item.clone());
            let clients = Clients::new(
                app.handle().clone(),
                settings_path.clone(),
                visible,
                move |visible, mute| {
                    let _ = mi.set_checked(mute);
                    let _ = vi.set_text(if visible {
                        t.hide_mascot
                    } else {
                        t.show_mascot
                    });
                },
            );
            let c = clients.clone();
            let manager = Manager::new(log_path.clone(), core, move |s| {
                let _ = si.set_text(if dev {
                    format!("{}{}", t.status(s), t.dev_core_dir)
                } else {
                    t.status(s)
                });
                let _ = ri.set_text(if matches!(s, Status::Running(_)) {
                    t.restart
                } else {
                    t.start
                });
                // 外で動いている server と処理中は触れない。
                let _ = ri.set_enabled(matches!(
                    s,
                    Status::Running(_) | Status::Stopped | Status::Crashed(_) | Status::Cannot(_)
                ));
                // 環境が解決したあとに、繋ぐクライアントを決め直す。
                c.request();
            });
            if let Some(e) = settings_err {
                manager.log(&format!(
                    "Cannot read settings.json (running with defaults and not overwriting it): {e}"
                ));
            }
            clients.attach(manager.clone());
            app.manage(manager.clone());
            app.manage(clients.clone());
            #[cfg(target_os = "macos")]
            if let Some((status, item)) = screen_items.clone() {
                match screen::Screen::new(app.handle().clone(), settings_path.clone(), move |v| {
                    let _ = item.set_text(if v.sharing {
                        t.screen_stop
                    } else {
                        t.screen_share
                    });
                    let _ = status.set_text(match (v.sharing, v.viewer) {
                        (_, None) => t.screen_device_none.into(),
                        (false, Some(ip)) => t.screen_device_connected(&ip.to_string()),
                        (true, Some(ip)) => t.screen_device_viewing(&ip.to_string()),
                    });
                }) {
                    Ok(screen) => {
                        app.manage(screen);
                    }
                    Err(e) => manager.log(&format!("Screen sharing is unavailable: {e}")),
                }
            }
            app.manage(update::Updates::new(
                app.handle(),
                update_item,
                settings_path.clone(),
            ));

            // 2x を埋め込む。Retina でも等倍でもシステムが縮小して使う。
            let icon = Image::from_bytes(include_bytes!("../icons/tray/trayTemplate@2x.png"))?;
            let m = manager.clone();
            let cl = clients.clone();
            let log_dir = log_path.parent().map(PathBuf::from).unwrap_or_default();
            TrayIconBuilder::new()
                .icon(icon)
                .icon_as_template(true)
                .tooltip("Chatter Agent")
                .menu(&menu)
                .show_menu_on_left_click(true)
                .on_menu_event(move |app, event| match event.id().as_ref() {
                    "restart" => {
                        m.start_or_restart();
                    }
                    "mute" => {
                        // クリックでチェックは先に切り替わっている。その値を書く。
                        let on = mute_item.is_checked().unwrap_or(false);
                        let c = cl.clone();
                        thread::spawn(move || c.set_mute(on));
                    }
                    "visible" => {
                        let c = cl.clone();
                        thread::spawn(move || c.toggle_visible());
                    }
                    "settings" => open_settings(app, t.settings_title),
                    "pairing" => open_pairing(app, t.pairing_title),
                    #[cfg(target_os = "macos")]
                    "screen" => {
                        let app = app.clone();
                        thread::spawn(move || {
                            if let Some(screen) = app.try_state::<screen::Screen>() {
                                screen.toggle();
                            }
                        });
                    }
                    "update" => {
                        let app = app.clone();
                        thread::spawn(move || update::run_from_menu(app));
                    }
                    "open_log" => {
                        // ファイルがまだ無ければディレクトリを開く。
                        let target = if log_path.exists() {
                            &log_path
                        } else {
                            &log_dir
                        };
                        let _ = app
                            .opener()
                            .open_path(target.to_string_lossy(), None::<&str>);
                    }
                    "autostart" => {
                        // クリックでチェックは先に切り替わっている。失敗したら戻す。
                        let on = autostart_item.is_checked().unwrap_or(false);
                        let launcher = app.autolaunch();
                        let result = if on {
                            launcher.enable()
                        } else {
                            launcher.disable()
                        };
                        if result.is_err() {
                            let _ = autostart_item.set_checked(!on);
                        }
                    }
                    "quit" => {
                        // player → マスコット → server の順に止める。
                        let (app, m) = (app.clone(), m.clone());
                        cl.shutdown(move || m.quit(move || app.exit(0)));
                    }
                    _ => {}
                })
                .build(app)?;

            manager.spawn_monitor();
            clients.spawn_monitor();
            update::spawn_watcher(app.handle().clone());
            manager.start_or_restart();
            Ok(())
        })
        .build(tauri::generate_context!())
        .expect("failed to start ChatterAgent")
        .run(|app, event| {
            match event {
                // 常駐アプリなので、設定窓を全部閉じても終了しない。メニューの「終了」は
                // `app.exit(0)`（code が Some）なので止まらない。
                RunEvent::ExitRequested {
                    code: None, api, ..
                } => api.prevent_exit(),
                // マスコットの右クリックと Finder 等からの開き直しで設定窓を出す。
                #[cfg(target_os = "macos")]
                RunEvent::Reopen { .. } => {
                    open_settings(app, text::current().settings_title);
                }
                RunEvent::Exit => {
                    // 共有を止め、大きさを変えたウインドウを、アプリごと消える前に戻す
                    #[cfg(target_os = "macos")]
                    if let Some(s) = app.try_state::<screen::Screen>() {
                        s.stop_for_exit();
                    }
                    if let Some(c) = app.try_state::<Clients>() {
                        c.stop_sync();
                    }
                    if let Some(m) = app.try_state::<Manager>() {
                        m.stop_sync();
                    }
                }
                _ => {}
            }
        });
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn update_keeps_other_keys_and_visible_defaults_to_true() {
        let d =
            std::env::temp_dir().join(format!("chatter-agent-app-settings-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&d);
        let path = d.join("settings.json");
        assert!(Settings::load(&path).mascot_visible);
        // 旧い形式（mascotVisible 無し）は表示ありとして読む。
        std::fs::create_dir_all(&d).unwrap();
        std::fs::write(&path, r#"{"devCoreDir":"/c"}"#).unwrap();
        assert!(Settings::load(&path).mascot_visible);
        update_settings(&path, |s| s.mascot_visible = false).unwrap();
        let s = Settings::load(&path);
        assert!(!s.mascot_visible);
        assert_eq!(s.dev_core_dir, Some(PathBuf::from("/c")));
        update_settings(&path, |s| s.dev_core_dir = Some("/d".into())).unwrap();
        let s = Settings::load(&path);
        assert!(!s.mascot_visible && s.dev_core_dir == Some(PathBuf::from("/d")));
        // 旧キーは読まない。
        std::fs::write(&path, r#"{"coreDir":"/c"}"#).unwrap();
        assert_eq!(Settings::load(&path).dev_core_dir, None);
        // 壊れたファイルは書き直さない。
        let broken = r#"{"devCoreDir":"/c",}"#;
        std::fs::write(&path, broken).unwrap();
        assert!(update_settings(&path, |s| s.mascot_visible = false).is_err());
        assert_eq!(std::fs::read_to_string(&path).unwrap(), broken);
        let _ = std::fs::remove_dir_all(&d);
    }
}
