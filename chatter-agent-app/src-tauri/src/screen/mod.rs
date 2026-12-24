//! Mac の画面を XR の板へ送る。server は通らず、`port + 1` で待ち受ける。
//! 待ち受けと接続の寿命は、取得とエンコード（共有）の寿命から切り離してある。

mod audio;
mod ax;
mod capture;
mod control;
mod crop;
mod dim;
mod hal;
mod mic;
mod panel;
mod sizing;
mod tls;
mod windows;
mod wire;

use std::collections::{HashMap, HashSet};
use std::io::Write;
use std::net::{IpAddr, Shutdown, TcpListener, TcpStream};
use std::os::fd::AsRawFd;
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, AtomicU32, AtomicU64, AtomicUsize, Ordering};
use std::sync::{Arc, Condvar, Mutex};
use std::thread;
use std::time::{Duration, Instant};

use objc2::{AllocAnyThread as _, Message as _};
use objc2_screen_capture_kit::{SCContentFilter, SCShareableContent, SCStream, SCWindow};
use rustls::{ServerConfig, ServerConnection};
use tauri::{AppHandle, Manager as _};
use tauri_plugin_dialog::{DialogExt as _, MessageDialogKind};
use tauri_plugin_opener::OpenerExt as _;

use crate::control::Failure;
use crate::server::{lock, Manager};
use crate::{text, update_settings, ScreenAudio, ScreenPeer, Settings};
use capture::Capture;
use control::{Control, Rect, Target};
use tls::{Decision, Reader, Writer};
use wire::{Frame, FrameReader, Outgoing, SendQueue, ShareRequest, StopShare};

const HANDSHAKE_TIMEOUT: Duration = Duration::from_secs(5);
const WRITE_TIMEOUT: Duration = Duration::from_secs(5);
const KEEPALIVE_AFTER: Duration = Duration::from_secs(2);
/// 認証の前の相手がアプリ全体の記述子を食い潰せないようにする。握手には期限があるので枠はすぐ空く。
const MAX_CONNECTIONS: usize = 16;
const ACCEPT_POLL: Duration = Duration::from_millis(100);
/// マイクを求めるかどうかを見直す間隔。
const MIC_POLL: Duration = Duration::from_secs(1);
/// 待機中に、server の host / port の変化を拾い直す間隔。
const STANDBY_POLL: Duration = Duration::from_secs(5);
/// 視聴者が切れてから共有を続ける猶予。端末はアプリを離れたのか終了したのかを伝えられない。
const VIEWER_GRACE: Duration = Duration::from_secs(60);
/// 詰まりをカーネルに隠さず、送信待ちの上限で受けるための小さな送信バッファ。
const SEND_BUFFER: libc::c_int = 256 * 1024;

/// 同時に持てる共有の数（一時的な共有を除く）。上限に達していると、端末からの共有の開始は何もしない。
const MAX_SHARES: usize = 5;

/// メニューに映す状態。
pub struct View {
    /// 共有が 1 つでもあれば真。
    pub sharing: bool,
    pub viewer: Option<IpAddr>,
}

type Queue = Arc<(Mutex<SendQueue>, Condvar)>;

struct Viewer {
    queue: Queue,
    generation: u64,
    ip: IpAddr,
    fingerprint: String,
    socket: TcpStream,
}

impl Viewer {
    fn close(&self) {
        let _ = self.socket.shutdown(Shutdown::Both);
        self.queue.1.notify_all();
    }
}

/// 待ち受け。拒否した相手の記憶は待ち受けの間だけ持ち、共有を始めるたびに忘れる。
struct Listener {
    id: u64,
    host: String,
    port: u16,
    stop: Arc<AtomicBool>,
    denied_fingerprints: HashSet<String>,
    denied_ips: HashSet<IpAddr>,
}

/// 共有の始まり方。
enum Origin {
    /// メニューから。共有が 1 つも無いときだけ始める。
    Menu,
    /// 端末から。`seq` はその要求の番号、`window` は共有するウインドウ。
    Device { seq: u64, window: u32 },
    /// 端末から選んだディスプレイ。`seq` はその要求の番号。
    DeviceDisplay { seq: u64, display: u32 },
    /// macOS の共有の項目から足されたウインドウ。`parent` は知らせを受けた共有の番号で、
    /// それが消えていれば（全部やめた後など）置かない。
    Picker { window: u32, parent: u32 },
    /// どの共有の窓にも付かずに出たパネル。出ている間だけの一時的な共有で、上限の外に 1 つだけ。
    Panel { window: u32 },
}

/// 共有の記録を置けなかった理由。
enum Refused {
    /// 共有が既にある（メニューから）、または後から別の要求が来ていた。
    Superseded,
    Full,
    AlreadyShared,
}

/// 共有の種類。ウインドウの共有とディスプレイの共有は併存しない。
#[derive(Clone, Copy, Debug, PartialEq)]
enum Kind {
    Window,
    Display,
    /// ピッカーで対象を選んでいる最中や、対象が分からないもの。どちらとも併存する。
    Undecided,
}

impl Kind {
    fn of(window_id: Option<u32>, target: Target) -> Kind {
        match target {
            _ if window_id.is_some() => Kind::Window,
            Target::Window { .. } => Kind::Window,
            Target::Display(_) => Kind::Display,
            Target::Unknown => Kind::Undecided,
        }
    }

    fn excludes(self, other: Kind) -> bool {
        matches!(
            (self, other),
            (Kind::Window, Kind::Display) | (Kind::Display, Kind::Window)
        )
    }
}

/// `kind` と併存できない共有を外して返す。
fn take_excluded(shares: &mut Vec<Share>, kind: Kind) -> Vec<Share> {
    let (excluded, kept) = std::mem::take(shares)
        .into_iter()
        .partition(|s| kind.excludes(s.kind()));
    *shares = kept;
    excluded
}

/// 取得とエンコード。映像の番号は共有ごとに 1 つで、共有が続く間（ピッカーの選び直しを含む）変わらない。
struct Share {
    stream: u32,
    /// 共有しているウインドウ。取得が始まる前から分かるように、置く時点で持つ。
    window_id: Option<u32>,
    capture: Arc<Capture>,
    size: Option<(u32, u32)>,
    shared: mic::Shared,
    target: Target,
    /// hello に載せるウインドウの情報。ウインドウの共有のときだけ。hello を作る側は AX を呼ばない。
    window: Option<wire::WindowInfo>,
    /// 最初に大きさを変える直前の位置と大きさ。共有が終わるときなどに戻す。
    original: Option<Rect>,
    /// 最後に種別 16 で決まった大きさ（ポイント）。Mac で変えられたらこれへ戻す。
    held: Option<(f64, f64)>,
    /// パネルが出ている間だけの共有か。端末が決める大きさ・前面化・復帰の対象にしない。
    transient: bool,
}

impl Share {
    fn kind(&self) -> Kind {
        Kind::of(self.window_id, self.target)
    }

    /// パネルを一時的な板として出す拠り所になるか。ディスプレイの共有はパネルを映すので、窓の共有だけ。
    fn anchors_panel(&self) -> bool {
        !self.transient && matches!(self.target, Target::Window { .. })
    }

    /// メニューから始めて、対象を選んでいる最中か。
    fn picking(&self) -> bool {
        self.size.is_none() && self.window_id.is_none() && self.target == Target::Unknown
    }
}

/// マイクを求めている状態。
#[derive(Default)]
struct MicState {
    /// 端末へ最後に伝えた `(on, 印を出す板の番号)`。接続の始まりは off。
    sent: (bool, Vec<u32>),
    /// 鳴らしている BlackHole。
    device: Option<u32>,
}

pub struct Hub {
    app: AppHandle,
    settings_path: PathBuf,
    tls: Arc<ServerConfig>,
    on_change: Box<dyn Fn(&View) + Send + Sync>,
    shares: Mutex<Vec<Share>>,
    /// システムのピッカーの見張り。共有がある間だけ有効。
    picker: capture::Picker,
    /// 映像の番号の採番。起動の間は増える一方で、使い回さない。
    next_stream: AtomicU32,
    listener: Mutex<Option<Listener>>,
    viewer: Mutex<Option<Viewer>>,
    has_viewer: AtomicBool,
    asking: AtomicBool,
    encode_failure_logged: AtomicBool,
    audio_failure_logged: AtomicBool,
    mic_failure_logged: AtomicBool,
    control_unknown_logged: AtomicBool,
    control_denied_logged: AtomicBool,
    /// 起動ごとに 1 回だけ案内する。
    control_access_asked: AtomicBool,
    /// ホストが付けた fn を外したこと。接続ごとに 1 回だけ残す。
    key_fn_logged: AtomicBool,
    /// 直近のクリックで見つけた、Session が持たない OS の修飾ビット。同じ状態は続けて残さない。
    stray_modifiers_logged: AtomicU64,
    /// 一覧を求められたのに画面収録の許可が無いこと。ログは接続ごとに 1 回、案内は起動ごとに 1 回。
    windows_denied_logged: AtomicBool,
    windows_access_asked: AtomicBool,
    /// 一覧を求める・やめるたびに進める。古い見張りと、アプリを開くのを待つ側は、これが変わると終わる。
    windows_seq: AtomicU64,
    /// 種別 13〜15 を受ける・視聴者が替わるたびに進める。アプリを開くのを待つ側はこれが変わると諦める。
    share_seq: AtomicU64,
    /// 視聴者が繋がる・切れるたびに進める。猶予の見張りは、これが変わっていたら何もしない。
    grace_seq: AtomicU64,
    /// ウインドウの位置・大きさを AX で書くものを直列にする。`share` より先に取る。
    sizing: Mutex<()>,
    /// 視聴者を確かめてから見え方を書くまでを、視聴者が替わったときの見え方の初期化と前後させない。
    /// ほかの鍵を持ったまま取らない。
    views: Mutex<()>,
    /// 種別 16 を受けるたびに、その番号の分を進める。番号ごとに、最後の 1 つだけが適用される。
    sizing_seq: Mutex<HashMap<u32, u64>>,
    /// 現在の視聴者（世代）に最後に送った一覧のアプリ。
    listed: Mutex<(u64, windows::Listed)>,
    /// 設定の値。イベントのたびにファイルを読まない。
    screen_control: AtomicBool,
    /// 端末の接続中にホストの画面を暗くする設定の値。
    screen_dim: AtomicBool,
    /// 暗くしている間だけ置く。落とすと元へ戻る。
    dimmer: Mutex<Option<dim::Dimmer>>,
    /// 共有していない間も待ち受けるか。
    standby: AtomicBool,
    /// 最新の待機の見張りだけが動く。
    standby_generation: AtomicU64,
    /// 視聴者ごとのポインタの状態。
    control: Mutex<Control>,
    /// 離れた後の猶予を見張るスレッドが居るか。立てる・下ろすのは `control` を持ったまま。
    restore_pending: AtomicBool,
    /// 求めるかどうかの判断と切り替えを直列にする。
    mic: Mutex<MicState>,
    /// 端末の音を鳴らしている間だけ置く。
    mic_play: Mutex<Option<Arc<mic::Playback>>>,
    /// 動いている取得とその時のモード。視聴者が居るときだけ置く。
    audio: Mutex<Option<(ScreenAudio, audio::Tap)>>,
    next_id: AtomicU64,
    connections: AtomicUsize,
}

/// tauri の管理下に置く入口。
pub struct Screen(Arc<Hub>);

impl Screen {
    pub fn new(
        app: AppHandle,
        settings_path: PathBuf,
        on_change: impl Fn(&View) + Send + Sync + 'static,
    ) -> Result<Self, String> {
        let dir = app.path().app_data_dir().map_err(|e| e.to_string())?;
        let identity = tls::load_or_create(&dir.join("screen")).map_err(|e| e.to_string())?;
        let tls = tls::server_config(&identity).map_err(|e| e.to_string())?;
        let settings = Settings::load(&settings_path);
        let hub = Arc::new_cyclic(|weak| Hub {
            app,
            settings_path,
            tls,
            on_change: Box::new(on_change),
            shares: Mutex::new(Vec::new()),
            picker: capture::Picker::new(weak.clone()),
            next_stream: AtomicU32::new(0),
            listener: Mutex::new(None),
            viewer: Mutex::new(None),
            has_viewer: AtomicBool::new(false),
            asking: AtomicBool::new(false),
            encode_failure_logged: AtomicBool::new(false),
            audio_failure_logged: AtomicBool::new(false),
            mic_failure_logged: AtomicBool::new(false),
            control_unknown_logged: AtomicBool::new(false),
            control_denied_logged: AtomicBool::new(false),
            control_access_asked: AtomicBool::new(false),
            key_fn_logged: AtomicBool::new(false),
            stray_modifiers_logged: AtomicU64::new(0),
            windows_denied_logged: AtomicBool::new(false),
            windows_access_asked: AtomicBool::new(false),
            windows_seq: AtomicU64::new(0),
            share_seq: AtomicU64::new(0),
            grace_seq: AtomicU64::new(0),
            sizing: Mutex::new(()),
            views: Mutex::new(()),
            sizing_seq: Mutex::new(HashMap::new()),
            listed: Mutex::new((0, Default::default())),
            screen_control: AtomicBool::new(settings.screen_control),
            screen_dim: AtomicBool::new(settings.screen_dim),
            dimmer: Mutex::new(None),
            standby: AtomicBool::new(settings.screen_standby),
            standby_generation: AtomicU64::new(0),
            control: Mutex::new(Control::default()),
            restore_pending: AtomicBool::new(false),
            mic: Mutex::new(MicState::default()),
            mic_play: Mutex::new(None),
            audio: Mutex::new(None),
            next_id: AtomicU64::new(0),
            connections: AtomicUsize::new(0),
        });
        if settings.screen_standby {
            hub.start_standby();
        }
        Ok(Screen(hub))
    }

    pub fn toggle(&self) {
        let hub = &self.0;
        if !lock(&hub.shares).is_empty() {
            hub.stop_all_shares();
            return;
        }
        let t = text::current();
        let env = hub.app.state::<Manager>().env();
        let (host, port) = match crate::control::server_listen(&env) {
            Ok(listen) => listen,
            Err(Failure::UnsupportedHost) => {
                hub.notice(t.screen_unsupported_host.into());
                return;
            }
            Err(_) => {
                hub.notice(t.screen_no_server.into());
                return;
            }
        };
        if let Err(e) = hub.ensure_listener(&host, port) {
            hub.log(&format!("Cannot listen for screen viewers: {e}"));
            hub.notice(t.screen_bind_failed(&e));
            return;
        }
        // 待機中は待ち受けが共有を跨いで残るので、拒否の記憶は共有を始めるたびに忘れる
        if let Some(l) = lock(&hub.listener).as_mut() {
            l.denied_fingerprints.clear();
            l.denied_ips.clear();
        }
        let capture = Arc::new(Capture::new(hub.app.clone(), hub.clone()));
        // 応答を待つ間に別の操作が先に始めていたら、そちらに任せる
        if hub.install_share(&capture, Origin::Menu).is_err() {
            return;
        }
        hub.changed();
        capture.present();
        // ここならユーザーは Mac の前に居る。
        if Settings::load(&hub.settings_path).screen_audio != ScreenAudio::Off {
            hub.ask_audio_access();
        }
    }

    /// 終了のときに呼ぶ。共有を全部止め、大きさを変えたウインドウを元の位置と大きさへ戻す。
    /// 共有を止めるのは、続けると視聴者の応答でウインドウの大きさがまた変わるため。
    pub fn stop_for_exit(&self) {
        let hub = &self.0;
        hub.share_seq.fetch_add(1, Ordering::SeqCst);
        hub.stop_all_shares();
        // 共有を止めても、暗くしたまま終わらせない
        lock(&hub.dimmer).take();
    }

    /// 設定が変わったときに、取得を合わせる。
    pub fn audio_changed(&self, from: ScreenAudio, to: ScreenAudio) {
        let hub = &self.0;
        let present = !lock(&hub.shares).is_empty() || hub.standby.load(Ordering::SeqCst);
        if from == ScreenAudio::Off && to != ScreenAudio::Off && present {
            hub.ask_audio_access();
        }
        hub.sync_audio();
    }

    /// 待機の設定が変わったとき。入れたら待ち受けを始め、切ったら共有していなければ待ち受けを閉じる。
    pub fn standby_changed(&self, enabled: bool) {
        let hub = &self.0;
        hub.standby.store(enabled, Ordering::SeqCst);
        if enabled {
            hub.start_standby();
            // ここならユーザーは Mac の前に居る。
            if Settings::load(&hub.settings_path).screen_audio != ScreenAudio::Off {
                hub.ask_audio_access();
            }
        } else {
            hub.standby_generation.fetch_add(1, Ordering::SeqCst);
            hub.release_listener_if_unused();
        }
    }

    /// マイクの設定が変わったときに、すぐ求め直す。
    pub fn mic_changed(&self) {
        self.0.mic_sync();
    }

    /// 操作の設定が変わったとき。切ったら押されたままのボタンを離し、操作の状態を捨てる。
    pub fn control_changed(&self, enabled: bool) {
        self.0.screen_control.store(enabled, Ordering::SeqCst);
        if !enabled {
            self.0.control_end("control disabled");
        }
    }

    /// 暗くする設定が変わったとき。
    pub fn dim_changed(&self, enabled: bool) {
        self.0.dim_set(enabled);
    }

    /// いま繋がっている端末の指紋。
    pub fn viewer_fingerprint(&self) -> Option<String> {
        lock(&self.0.viewer).as_ref().map(|v| v.fingerprint.clone())
    }

    /// 解除した端末が映っていれば切る。
    pub fn disconnect_fingerprint(&self, fingerprint: &str) {
        if let Some(v) = lock(&self.0.viewer).as_ref() {
            if v.fingerprint == fingerprint {
                v.close();
            }
        }
    }
}

impl Hub {
    pub(crate) fn log(&self, msg: &str) {
        if let Some(m) = self.app.try_state::<Manager>() {
            m.log(msg);
        }
    }

    fn notice(&self, msg: String) {
        let app = self.app.clone();
        thread::spawn(move || {
            app.dialog()
                .message(msg)
                .title(text::current().screen_title)
                .kind(MessageDialogKind::Warning)
                .blocking_show();
        });
    }

    fn changed(&self) {
        let view = View {
            sharing: !lock(&self.shares).is_empty(),
            viewer: lock(&self.viewer).as_ref().map(|v| v.ip),
        };
        (self.on_change)(&view);
        self.picker
            .sync(&self.app, || !lock(&self.shares).is_empty());
        self.dim_sync();
    }

    /// 設定が有効で、端末が繋がっているあいだ暗くする。ただしホストのメニューから始めた共有が
    /// 対象を選ぶ画面を出している間は、その画面が見えるよう暗くしない。
    fn dim_sync(&self) {
        // 判断と切り替えを同じ鍵の中で行い、切断の後始末と入れ違っても暗くし直さない
        let mut dimmer = lock(&self.dimmer);
        let picking = lock(&self.shares).iter().any(Share::picking);
        let attached = lock(&self.viewer).is_some();
        let want = self.screen_dim.load(Ordering::SeqCst) && attached && !picking;
        if !want {
            dimmer.take();
        } else if dimmer.is_none() {
            let app = self.app.clone();
            *dimmer = Some(dim::Dimmer::start(move |msg| {
                if let Some(m) = app.try_state::<Manager>() {
                    m.log(msg);
                }
            }));
        }
    }

    /// 共有の記録を置く。端末からのときは、その後に別の要求が来ていたり、上限に達していたり、
    /// 同じウインドウやディスプレイを既に共有していたりすれば置かない。判断は鍵の中で行う。
    /// 置いたときは、併存できない共有を外して返す。呼び出し側は、取得を始める前に `finish_excluded` へ渡す。
    fn install_share(&self, capture: &Arc<Capture>, origin: Origin) -> Result<Vec<Share>, Refused> {
        let mut shares = lock(&self.shares);
        let mut target = Target::Unknown;
        let window_id = match origin {
            Origin::Menu => {
                if !shares.is_empty() {
                    return Err(Refused::Superseded);
                }
                None
            }
            Origin::Device { seq, window } => {
                if self.share_seq.load(Ordering::SeqCst) != seq {
                    return Err(Refused::Superseded);
                }
                Some(window)
            }
            Origin::DeviceDisplay { seq, display } => {
                if self.share_seq.load(Ordering::SeqCst) != seq {
                    return Err(Refused::Superseded);
                }
                target = Target::Display(display);
                None
            }
            Origin::Picker { window, parent } => {
                if !shares.iter().any(|s| s.stream == parent) {
                    return Err(Refused::Superseded);
                }
                Some(window)
            }
            Origin::Panel { window } => {
                if !shares.iter().any(Share::anchors_panel) {
                    return Err(Refused::Superseded);
                }
                if shares.iter().any(|s| s.transient) {
                    return Err(Refused::Full);
                }
                Some(window)
            }
        };
        let transient = matches!(origin, Origin::Panel { .. });
        let kind = Kind::of(window_id, target);
        // 上限は、併存できない共有を閉じた後に残る数で数える
        let remaining = shares
            .iter()
            .filter(|s| !s.transient && !kind.excludes(s.kind()))
            .count();
        if !transient && remaining >= MAX_SHARES {
            return Err(Refused::Full);
        }
        if shares.iter().any(|s| {
            (window_id.is_some() && s.window_id == window_id)
                || (target != Target::Unknown && s.target == target)
        }) {
            return Err(Refused::AlreadyShared);
        }
        let excluded = take_excluded(&mut shares, kind);
        self.encode_failure_logged.store(false, Ordering::SeqCst);
        self.control_unknown_logged.store(false, Ordering::SeqCst);
        self.control_denied_logged.store(false, Ordering::SeqCst);
        let stream = self.next_stream.fetch_add(1, Ordering::SeqCst) + 1;
        capture.set_stream(stream);
        shares.push(Share {
            stream,
            window_id,
            capture: capture.clone(),
            size: None,
            shared: mic::Shared::Display,
            target,
            window: None,
            original: None,
            held: None,
            transient,
        });
        Ok(excluded)
    }

    /// 併存できずに外した共有を止める。★ どの鍵も持たずに呼ぶこと。
    fn finish_excluded(self: &Arc<Self>, excluded: Vec<Share>) {
        let Some(first) = excluded.first() else {
            return;
        };
        let reason = match first.kind() {
            Kind::Display => "Display shares closed because a window share started",
            _ => "Window shares closed because a display share started",
        };
        let streams: Vec<u32> = excluded.iter().map(|s| s.stream).collect();
        self.log(&format!("{reason}: streams {streams:?}"));
        self.finish_stop(excluded);
        // 新しい共有の映像が始まるまで、端末は映像が無く、キーの解放を送ってこない
        self.control_end("shares replaced");
    }

    /// 共有しているディスプレイの ID。
    fn shared_displays(&self) -> HashSet<u32> {
        lock(&self.shares)
            .iter()
            .filter_map(|s| match s.target {
                Target::Display(id) => Some(id),
                _ => None,
            })
            .collect()
    }

    /// 共有しているウインドウの ID。
    fn shared_windows(&self) -> HashSet<u32> {
        lock(&self.shares)
            .iter()
            .filter_map(|s| s.window_id)
            .collect()
    }

    /// 端末が一覧を求めた・やめた。求めている間は、変わったときだけ送る。
    fn windows_request(self: &Arc<Self>, generation: u64, body: &[u8]) {
        let Some(open) = serde_json::from_slice::<serde_json::Value>(body)
            .ok()
            .and_then(|v| v.get("open")?.as_bool())
        else {
            return;
        };
        if !self.is_viewer(generation) {
            return;
        }
        let seq = self.windows_seq.fetch_add(1, Ordering::SeqCst) + 1;
        if !open {
            return;
        }
        let hub = self.clone();
        thread::spawn(move || {
            let current =
                || hub.is_viewer(generation) && hub.windows_seq.load(Ordering::SeqCst) == seq;
            let mut last: Option<String> = None;
            while current() {
                if let Some((body, listed)) = hub.windows_body() {
                    if last.as_deref() != Some(&body) && current() {
                        if let Some(v) = lock(&hub.viewer).as_ref() {
                            *lock(&hub.listed) = (generation, listed);
                            lock(&v.queue.0).push_control(wire::WINDOWS, body.clone().into_bytes());
                            v.queue.1.notify_one();
                        }
                        last = Some(body);
                    }
                }
                for _ in 0..(windows::POLL.as_millis() / ACCEPT_POLL.as_millis()) {
                    if !current() {
                        return;
                    }
                    thread::sleep(ACCEPT_POLL);
                }
            }
        });
    }

    /// 送る一覧。許可が無ければ `denied`。取れなかったときは `None`。
    fn windows_body(&self) -> Option<(String, windows::Listed)> {
        if windows::permitted() {
            // 画面はメインスレッドで取るので、鍵を持たないうちに済ませる
            let screens = sizing::screen_names(&self.app);
            return windows::snapshot_json(
                &self.shared_windows(),
                screens,
                &self.shared_displays(),
            );
        }
        if !self.windows_denied_logged.swap(true, Ordering::SeqCst) {
            self.log("Window list was not sent: Screen Recording access is not allowed");
        }
        if !self.windows_access_asked.swap(true, Ordering::SeqCst) {
            let app = self.app.clone();
            thread::spawn(move || {
                let t = text::current();
                if crate::mascot::confirm_blocking(
                    &app,
                    t.screen_title.into(),
                    t.screen_list_needs_permission.into(),
                    t.screen_open_settings.into(),
                    t.screen_close.into(),
                ) {
                    let url = crate::privacy_pane_url(&crate::PrivacyPane::ScreenCapture);
                    let _ = app.opener().open_url(url, None::<&str>);
                }
            });
        }
        Some((windows::DENIED_JSON.into(), Default::default()))
    }

    /// 端末が選んだウインドウやディスプレイの共有を、新しい番号で足す。ウインドウが複数あれば配列の順に足す。
    fn share_request(self: &Arc<Self>, generation: u64, body: &[u8]) {
        let Some(request) = wire::parse_share(body) else {
            return;
        };
        if !self.is_viewer(generation) {
            return;
        }
        let seq = self.share_seq.fetch_add(1, Ordering::SeqCst) + 1;
        match request {
            ShareRequest::Windows(ids) => self.share_windows(generation, seq, ids),
            ShareRequest::Display(id) => self.share_display(generation, seq, id),
        }
    }

    fn share_windows(self: &Arc<Self>, generation: u64, seq: u64, ids: Vec<u32>) {
        let (ids, dropped) = {
            let listed = lock(&self.listed);
            let kept: Vec<u32> = if listed.0 == generation {
                ids.iter()
                    .copied()
                    .filter(|id| listed.1.windows.contains(id))
                    .collect()
            } else {
                Vec::new()
            };
            let dropped = kept.len() < ids.len();
            (
                kept.into_iter().take(MAX_SHARES).collect::<Vec<_>>(),
                dropped,
            )
        };
        if dropped {
            self.log("Window share requested by the device was ignored: the window is not in the last list sent");
        }
        if ids.is_empty() {
            return;
        }
        // 読み取りスレッドを、一覧の取得や共有の開始で止めない。番号を配列の順に振るため、1 本で順に始める
        let hub = self.clone();
        thread::spawn(move || {
            for id in ids {
                hub.start_window_share(id, seq);
            }
        });
    }

    fn share_display(self: &Arc<Self>, generation: u64, seq: u64, id: u32) {
        let listed = {
            let listed = lock(&self.listed);
            listed.0 == generation && listed.1.displays.contains(&id)
        };
        if !listed {
            self.log("Display share requested by the device was ignored: the display is not in the last list sent");
            return;
        }
        let hub = self.clone();
        thread::spawn(move || hub.start_display_share(id, seq));
    }

    fn start_display_share(self: &Arc<Self>, id: u32, seq: u64) {
        if !windows::permitted() {
            self.log("Display share requested by the device was ignored: Screen Recording access is not allowed");
            return;
        }
        let began = Instant::now();
        let Some(content) = windows::shareable() else {
            self.log(
                "Display share requested by the device was ignored: cannot list shareable content",
            );
            return;
        };
        let listed = began.elapsed();
        // 今ある共有を閉じる前に、取得の材料を揃える
        let Some(filter) = windows::display_filter(&content, id) else {
            self.log(
                "Display share requested by the device was ignored: the display no longer exists",
            );
            return;
        };
        let capture = Arc::new(Capture::new(self.app.clone(), self.clone()));
        match self.install_share(&capture, Origin::DeviceDisplay { seq, display: id }) {
            Ok(excluded) => {
                self.finish_excluded(excluded);
                self.changed();
                capture.start_with(&filter, Target::Display(id));
                self.log(&format!(
                    "Display share requested by the device started: display {id} (shareable content {} ms, total {} ms)",
                    listed.as_millis(),
                    began.elapsed().as_millis()
                ));
            }
            Err(Refused::Superseded) => {}
            Err(Refused::Full) => {
                self.log(
                    "Display share requested by the device was ignored: the share limit is reached",
                );
            }
            Err(Refused::AlreadyShared) => {
                self.log("Display share requested by the device was ignored: the display is already shared");
            }
        }
    }

    /// 端末が選んだアプリを開き、共有できるウインドウが出たらその共有を始める。
    fn open_app(self: &Arc<Self>, generation: u64, body: &[u8]) {
        let Some(id) = serde_json::from_slice::<serde_json::Value>(body)
            .ok()
            .and_then(|v| v.get("app")?.as_str().map(str::to_owned))
        else {
            return;
        };
        if !self.is_viewer(generation) {
            return;
        }
        let seq = self.share_seq.fetch_add(1, Ordering::SeqCst) + 1;
        let url = {
            let listed = lock(&self.listed);
            (listed.0 == generation && !id.is_empty())
                .then(|| listed.1.apps.get(&id).cloned())
                .flatten()
        };
        let Some(url) = url else {
            self.log("App open requested by the device was ignored: the app is not in the last list sent");
            return;
        };
        if !windows::permitted() {
            self.log("App open requested by the device was ignored: Screen Recording access is not allowed");
            return;
        }
        if !windows::open_app(&id, url.as_deref()) {
            self.log("App open requested by the device was ignored: cannot find the app");
            return;
        }
        // 一覧を閉じる・出し直すと（種別 12）、待つのを諦める。選んだ直後にパネルを閉じても、種別 13 の共有は取り消さない
        let list_seq = self.windows_seq.load(Ordering::SeqCst);
        let hub = self.clone();
        thread::spawn(move || {
            let deadline = Instant::now() + windows::OPEN_TIMEOUT;
            while Instant::now() < deadline {
                if hub.share_seq.load(Ordering::SeqCst) != seq
                    || hub.windows_seq.load(Ordering::SeqCst) != list_seq
                    || !hub.is_viewer(generation)
                {
                    return;
                }
                if let Some(window) = windows::find_app_window(&id, &hub.shared_windows()) {
                    hub.start_window_share(window, seq);
                    return;
                }
                thread::sleep(windows::OPEN_POLL);
            }
            hub.log("App open requested by the device timed out: no shareable window appeared");
        });
    }

    fn start_window_share(self: &Arc<Self>, id: u32, seq: u64) {
        if !windows::permitted() {
            self.log("Window share requested by the device was ignored: Screen Recording access is not allowed");
            return;
        }
        let began = Instant::now();
        let Some(content) = windows::shareable() else {
            self.log(
                "Window share requested by the device was ignored: cannot list shareable content",
            );
            return;
        };
        let listed = began.elapsed();
        let Some(window) = windows::find_window(&content, id) else {
            self.log(
                "Window share requested by the device was ignored: the window no longer exists",
            );
            return;
        };
        // 後から別の要求が来ていたり、上限や重複に当たったりしたら、何も始めない
        match self.start_scwindow_share(&window, &content, Origin::Device { seq, window: id }) {
            Ok(()) => self.log(&format!(
                "Window share requested by the device started: window {id} (shareable content {} ms, total {} ms)",
                listed.as_millis(),
                began.elapsed().as_millis()
            )),
            Err(Refused::Superseded) => {}
            Err(Refused::Full) => {
                self.log(
                    "Window share requested by the device was ignored: the share limit is reached",
                );
            }
            Err(Refused::AlreadyShared) => {
                self.log("Window share requested by the device was ignored: the window is already shared");
            }
        }
    }

    /// 画面収録の許可があるとき、ウインドウの共有はディスプレイから窓を切り出して取る。
    /// 切り出せなければ、そのウインドウ単独のフィルターで取る。
    fn start_window(&self, capture: &Capture, window: &SCWindow, content: &SCShareableContent) {
        let target = window_target(window);
        match crop::build(content, window) {
            Some((filter, c)) => capture.start_crop(&filter, target, c),
            None => {
                self.log("Window share falls back to the single-window filter: cannot build the display filter");
                capture.start_with(&window_filter(window), target);
            }
        }
    }

    /// 新しい共有として置き、ウインドウの取得を始める。`content` は画面収録の許可があるときに取ったもの。
    fn start_scwindow_share(
        self: &Arc<Self>,
        window: &SCWindow,
        content: &SCShareableContent,
        origin: Origin,
    ) -> Result<(), Refused> {
        let capture = Arc::new(Capture::new(self.app.clone(), self.clone()));
        let excluded = self.install_share(&capture, origin)?;
        self.finish_excluded(excluded);
        self.changed();
        let target = window_target(window);
        // 最小化されている間は映らない
        if let Target::Window { id, pid } = target {
            ax::unminimize(pid, id);
        }
        self.start_window(&capture, window, content);
        Ok(())
    }

    /// 知らせの宛先。`stream` があればその取得の共有、無ければ対象を選んでいる最中の共有。
    /// 取り除いた共有の古いストリームからの知らせは `None`。
    fn picker_target(&self, stream: Option<&SCStream>) -> Option<(Arc<Capture>, u32, Option<u32>)> {
        lock(&self.shares)
            .iter()
            .find(|s| match stream {
                Some(st) => s.capture.runs(st),
                None => s.picking(),
            })
            .map(|s| (s.capture.clone(), s.stream, s.window_id))
    }

    fn picker_cancelled(&self, stream: Option<&SCStream>) {
        if let Some((capture, _, _)) = self.picker_target(stream) {
            capture.picker_cancelled();
        }
    }

    fn picker_failed(&self, msg: &str) {
        match self.picker_target(None) {
            Some((capture, _, _)) => capture.fail(format!("picker failed: {msg}")),
            None => self.log(&format!("Content sharing picker failed: {msg}")),
        }
    }

    /// ピッカーが内容を返した。画面収録の許可があれば、ウインドウは切り出して映す。
    /// macOS の共有の項目からウインドウを足したときは、ウインドウごとの共有に分ける。
    /// 許可が無ければ、単独のウインドウも複数の窓も届いた形のまま 1 枚に映す。
    fn picker_updated(self: &Arc<Self>, filter: &SCContentFilter, stream: Option<&SCStream>) {
        let Some((capture, parent, own)) = self.picker_target(stream) else {
            self.log("Content sharing picker update ignored: no share for the stream");
            return;
        };
        let windows = windows::included(filter);
        if windows.is_empty() {
            capture.picked(filter);
            return;
        }
        if !windows::permitted() {
            if windows.len() > 1 {
                self.log("Windows added from the macOS menu are shown on one board: Screen Recording access is not allowed");
            }
            capture.picked(filter);
            return;
        }
        // コールバックは UI のスレッドで来うるので、共有できる内容の取得（応答待ち）は別のスレッドでする
        let (hub, filter, windows) = (
            self.clone(),
            capture::Unsync(filter.retain()),
            capture::Unsync(windows),
        );
        thread::spawn(move || {
            // フィールドではなく丸ごと取り込ませる
            let (filter, windows) = (filter, windows);
            let (filter, windows) = (filter.0, windows.0);
            let Some(content) = windows::shareable() else {
                hub.log("Content sharing picker update was shown as picked: cannot list shareable content");
                capture.picked(&filter);
                return;
            };
            let at = windows
                .iter()
                .position(|w| Some(unsafe { w.windowID() }) == own)
                .unwrap_or(0);
            // システムが選んだ内容を当てられる前に、自分のウインドウだけへ作り直す
            hub.start_window(&capture, &windows[at], &content);
            for (i, window) in windows.iter().enumerate() {
                if i == at {
                    continue;
                }
                let id = unsafe { window.windowID() };
                match hub.start_scwindow_share(window, &content, Origin::Picker { window: id, parent }) {
                    Ok(()) | Err(Refused::Superseded) => {}
                    Err(Refused::Full) => hub.log(
                        "Window added from the macOS menu was not shared: the share limit is reached",
                    ),
                    Err(Refused::AlreadyShared) => hub.log(
                        "Window added from the macOS menu was not shared: the window is already shared",
                    ),
                }
            }
        });
    }

    /// 端末が板の見え方を伝えた。
    fn view_request(&self, generation: u64, body: &[u8]) {
        let Some((stream, view)) = wire::parse_view(body) else {
            return;
        };
        let _views = lock(&self.views);
        if !self.is_viewer(generation) {
            return;
        }
        // `Capture` の中で別の鍵を取るので、`shares` は放してから呼ぶ
        let capture = lock(&self.shares)
            .iter()
            .find(|s| s.stream == stream)
            .map(|s| s.capture.clone());
        if let Some(capture) = capture {
            capture.set_view(view);
        }
    }

    /// 端末がウインドウの大きさを決めた。ウインドウの共有の間だけ受け、必ず hello を返す。
    fn window_size_request(self: &Arc<Self>, generation: u64, body: &[u8]) {
        let Some((stream, size)) = wire::parse_window_size(body) else {
            return;
        };
        if !self.is_viewer(generation) {
            return;
        }
        // パネルの大きさは変えない。hello も返さない
        if lock(&self.shares)
            .iter()
            .any(|s| s.stream == stream && s.transient)
        {
            return;
        }
        let seq = {
            let mut latest = lock(&self.sizing_seq);
            let seq = latest.entry(stream).or_default();
            *seq += 1;
            *seq
        };
        // 読み取りスレッドを、AX の応答待ちで止めない
        let hub = self.clone();
        thread::spawn(move || hub.apply_window_size(generation, stream, seq, size));
    }

    fn apply_window_size(
        self: &Arc<Self>,
        generation: u64,
        stream: u32,
        seq: u64,
        (w, h): (f64, f64),
    ) {
        // 画面はメインスレッドで取るので、メインスレッドが待ちうる鍵を取る前に済ませる
        let screens = sizing::screen_areas(&self.app);
        let (capture, capture_generation, actual, target) = {
            let _sizing = lock(&self.sizing);
            let latest = lock(&self.sizing_seq).get(&stream) == Some(&seq);
            if !latest || !self.is_viewer(generation) {
                return;
            }
            let (capture, id, pid) = match lock(&self.shares).iter().find(|s| s.stream == stream) {
                Some(Share {
                    capture,
                    target: Target::Window { id, pid },
                    ..
                }) => (capture.clone(), *id, *pid),
                _ => return,
            };
            let capture_generation = capture.generation();
            // 引けなかったとき（別の Space・AX の応答待ち）は、変えられるかを前の値のままにする
            let resizable = ax::resizable(pid, id);
            let before = (resizable == Some(true))
                .then(|| ax::frame(pid, id))
                .flatten();
            let actual = match before {
                Some(before) => {
                    // 共有が終わった後に、ウインドウを触らない
                    {
                        let mut guard = lock(&self.shares);
                        let Some(share) = guard
                            .iter_mut()
                            .find(|s| s.stream == stream && Arc::ptr_eq(&s.capture, &capture))
                        else {
                            return;
                        };
                        share.original.get_or_insert(before);
                    }
                    // 先に左上へ寄せる。画面の端のまま大きくすると、画面に収まるよう縮めるアプリがある。
                    // 倍率の高い画面へ移すのは、文字の細かさが置かれた画面の倍率で描いた時点で決まるため
                    match sizing::destination(before, (w, h), &screens) {
                        Some(r) => {
                            let shown = control::bounds(Target::Window { id, pid });
                            ax::place(pid, id, r);
                            // 映像の大きさは移った先の倍率で決まるので、移る前の位置で決めさせない
                            if let Some(shown) = shown.filter(|_| r != before) {
                                control::wait_until_moved(Target::Window { id, pid }, shown);
                            }
                            ax::size(pid, id).unwrap_or((r.w, r.h))
                        }
                        None => {
                            let (w, h) = (w.round(), h.round());
                            ax::set_size(pid, id, (w, h));
                            ax::size(pid, id).unwrap_or((w, h))
                        }
                    }
                }
                None => ax::size(pid, id)
                    .or_else(|| control::bounds(Target::Window { id, pid }).map(|r| (r.w, r.h)))
                    .unwrap_or((w, h)),
            };
            let title = ax::title(pid, id);
            let mut guard = lock(&self.shares);
            let Some(share) = guard
                .iter_mut()
                .find(|s| s.stream == stream && Arc::ptr_eq(&s.capture, &capture))
            else {
                return;
            };
            match (before.is_some(), resizable) {
                (true, _) => share.held = Some(actual),
                (false, Some(false)) => share.held = None,
                // 引けないときは今の大きさを決めた大きさにする。決めた大きさが無いまま返すと、端末が種別 16 を送り直し続ける
                _ => {
                    share.held.get_or_insert(actual);
                }
            }
            if let Some(info) = share.window.as_mut() {
                (info.width, info.height) = (sizing::points(actual.0), sizing::points(actual.1));
                if before.is_some() {
                    info.resizable = true;
                } else if resizable == Some(false) {
                    info.resizable = false;
                }
                if let Some(t) = title {
                    info.title = t;
                }
            }
            (
                capture.clone(),
                capture_generation,
                actual,
                Target::Window { id, pid },
            )
        };
        capture.refit(capture_generation, target, actual.0, actual.1);
    }

    /// Mac で決めた大きさから外れた共有中のウインドウを、決めた大きさへ戻す。戻せなければ、その大きさを受け入れて
    /// hello を送る。決めた大きさが無ければ何もしない。
    pub(super) fn revert_window_size(&self, owner: &Arc<capture::Inner>) {
        let (generation, actual, target) = {
            let _sizing = lock(&self.sizing);
            let (held, id, pid) = match lock(&self.shares).iter().find(|s| s.capture.owns(owner)) {
                Some(Share {
                    target: Target::Window { id, pid },
                    held: Some(held),
                    ..
                }) => (*held, *id, *pid),
                _ => return,
            };
            let generation = owner.generation();
            ax::set_size(pid, id, (held.0.round(), held.1.round()));
            let actual = ax::size(pid, id).unwrap_or(held);
            // 戻せたなら、映像も端末の板も今のままでよい
            if !wire::size_differs(held, actual) {
                return;
            }
            let mut guard = lock(&self.shares);
            let Some(share) = guard.iter_mut().find(|s| s.capture.owns(owner)) else {
                return;
            };
            share.held = Some(actual);
            if let Some(info) = share.window.as_mut() {
                (info.width, info.height) = (sizing::points(actual.0), sizing::points(actual.1));
            }
            (generation, actual, Target::Window { id, pid })
        };
        owner.refit(generation, target, actual.0, actual.1);
    }

    /// 共有中のウインドウの大きさを読み、hello に載せる値へ反映して返す。`sizing` の下で読むので、
    /// 決めた直後の値を古い読み取りで上書きしない。AX で引けなければ `fallback`。
    pub(super) fn sample_window_size(
        &self,
        owner: &Arc<capture::Inner>,
        (id, pid): (u32, i32),
        fallback: (f64, f64),
    ) -> (f64, f64) {
        let _sizing = lock(&self.sizing);
        let (w, h) = ax::size(pid, id).unwrap_or(fallback);
        if let Some(info) = lock(&self.shares)
            .iter_mut()
            .find(|s| s.capture.owns(owner))
            .and_then(|s| s.window.as_mut())
        {
            (info.width, info.height) = (sizing::points(w), sizing::points(h));
        }
        (w, h)
    }

    /// 決めた大きさ。無ければ `None`。
    pub(super) fn held_size(&self, owner: &Arc<capture::Inner>) -> Option<(f64, f64)> {
        lock(&self.shares)
            .iter()
            .find(|s| s.capture.owns(owner))
            .and_then(|s| s.held)
    }

    /// 取り外した共有に記録が残っていれば、ウインドウを元へ戻す。
    fn restore_original(&self, mut share: Share) {
        let _sizing = lock(&self.sizing);
        if let Some((target, rect)) = take_original(&mut share) {
            restore_frame(target, rect);
        }
    }

    /// 全部の共有のウインドウを元へ戻し、映像を戻した大きさに合わせる。hello を送った共有の番号を返す。
    /// 戻すものが無い共有は何もしない。
    fn restore_current(&self) -> Vec<u32> {
        let restored = {
            let _sizing = lock(&self.sizing);
            let mut guard = lock(&self.shares);
            let mut restored = Vec::new();
            for share in guard.iter_mut() {
                let Some((target, rect)) = take_original(share) else {
                    continue;
                };
                if let Some(info) = share.window.as_mut() {
                    (info.width, info.height) = (sizing::points(rect.w), sizing::points(rect.h));
                }
                restored.push((share.stream, share.capture.clone(), target, rect));
            }
            drop(guard);
            restored
                .into_iter()
                .map(|(stream, capture, target, rect)| {
                    restore_frame(target, rect);
                    let generation = capture.generation();
                    (stream, capture, generation, target)
                })
                .collect::<Vec<_>>()
        };
        let mut sent = Vec::new();
        for (stream, capture, generation, target) in restored {
            // ★ `if let` の条件で鍵を取ると本体まで握り続け、`refit` が同じ鍵を取りにいって止まる
            let size = lock(&self.shares)
                .iter()
                .find(|s| s.stream == stream && Arc::ptr_eq(&s.capture, &capture))
                .and_then(|s| s.window.as_ref().map(|i| (i.width, i.height)));
            let Some((w, h)) = size else {
                continue;
            };
            capture.refit(generation, target, f64::from(w), f64::from(h));
            sent.push(stream);
        }
        sent
    }

    /// 端末が共有をやめるよう求めた。番号があればその共有だけ、無ければ全部。知らない番号は何もしない。
    fn stop_share_request(self: &Arc<Self>, generation: u64, body: &[u8]) {
        let Some(target) = wire::parse_stop_share(body) else {
            return;
        };
        if !self.is_viewer(generation) {
            return;
        }
        match target {
            StopShare::All => {
                self.log("Screen share stop requested by the device: all shares");
                self.share_seq.fetch_add(1, Ordering::SeqCst);
                self.stop_all_shares();
            }
            StopShare::One(stream) => {
                self.log(&format!(
                    "Screen share stop requested by the device: stream {stream}"
                ));
                self.stop_one(stream);
            }
        }
    }

    /// その番号の共有だけを外して止める。知らない番号は何もしない。
    /// 他の板を閉じただけで、アプリを開くのを待つ共有の開始を取り消さない（`share_seq` は進めない）。
    fn stop_one(self: &Arc<Self>, stream: u32) {
        let share = {
            let mut shares = lock(&self.shares);
            let at = shares.iter().position(|s| s.stream == stream);
            at.map(|i| shares.remove(i))
        };
        if let Some(share) = share {
            self.finish_stop(vec![share]);
        }
    }

    pub(crate) fn has_viewer(&self) -> bool {
        self.has_viewer.load(Ordering::SeqCst)
    }

    /// 板が固まる原因を追えるように残す。フレームごとに書かないよう、共有ごとに 1 回だけ。
    pub(crate) fn encode_failed(&self, status: i32) {
        if !self.encode_failure_logged.swap(true, Ordering::SeqCst) {
            self.log(&format!("Screen encoding failed ({status})"));
        }
    }

    pub(crate) fn audio_failed(&self, reason: &str) {
        if !self.audio_failure_logged.swap(true, Ordering::SeqCst) {
            self.log(&format!("System audio capture failed: {reason}"));
        }
    }

    pub(crate) fn mic_failed(&self, reason: &str) {
        if !self.mic_failure_logged.swap(true, Ordering::SeqCst) {
            self.log(&format!("Microphone forwarding failed: {reason}"));
        }
    }

    fn is_viewer(&self, generation: u64) -> bool {
        lock(&self.viewer)
            .as_ref()
            .is_some_and(|v| v.generation == generation)
    }

    /// 視聴者が替わる・居なくなるときに、鳴らすのをやめて「伝えた状態」を初期へ戻す。
    fn mic_stop(&self) {
        let mut state = lock(&self.mic);
        *lock(&self.mic_play) = None;
        if state.device.take().is_some() {
            self.log("Microphone forwarding stopped");
        }
        state.sent = (false, Vec::new());
    }

    /// マイクを求める条件が揃っていれば、鳴らす先と、印を出す板の番号（小さい順）。
    fn mic_wanted(&self) -> Option<(mic::Device, Vec<u32>)> {
        if !self.has_viewer() || !audio::available() {
            return None;
        }
        if !Settings::load(&self.settings_path).screen_mic {
            return None;
        }
        let devices = mic::blackhole_devices();
        let users = mic::input_users(&devices, std::process::id() as i32)?;
        // 板が無ければ、印を付ける先が無い
        let mut indicator: Vec<u32> = lock(&self.shares)
            .iter()
            .filter(|s| s.size.is_some() && s.shared.includes(&users.pids, mic::responsible_pid))
            .map(|s| s.stream)
            .collect();
        indicator.sort_unstable();
        Some((users.device, indicator))
    }

    /// 求めるかどうかを見直し、変わっていれば端末へ伝える。
    pub(crate) fn mic_sync(self: &Arc<Self>) {
        let mut state = lock(&self.mic);
        let Some((device, indicator)) = self.mic_wanted() else {
            *lock(&self.mic_play) = None;
            if state.device.take().is_some() {
                self.log("Microphone forwarding stopped");
            }
            self.mic_notify(&mut state, false, Vec::new());
            return;
        };
        if state.device != Some(device.id) {
            *lock(&self.mic_play) = None;
            state.device = None;
            match mic::Playback::start(&device) {
                Ok(play) => {
                    *lock(&self.mic_play) = Some(Arc::new(play));
                    state.device = Some(device.id);
                    self.log(&format!("Microphone forwarding started: {}", device.name));
                }
                Err(e) => {
                    self.mic_failed(&e);
                    self.mic_notify(&mut state, false, Vec::new());
                    return;
                }
            }
        }
        self.mic_notify(&mut state, true, indicator);
    }

    fn mic_notify(&self, state: &mut MicState, on: bool, indicator: Vec<u32>) {
        let value = (on, if on { indicator } else { Vec::new() });
        if state.sent != value {
            self.log(&format!(
                "Microphone requested from the viewer: on={}, indicator={:?}",
                value.0, value.1
            ));
            let body = wire::mic_json(value.0, &value.1);
            if let Some(v) = lock(&self.viewer).as_ref() {
                lock(&v.queue.0).push_control(wire::MIC, body.into_bytes());
                v.queue.1.notify_one();
            }
        }
        state.sent = value;
    }

    /// 暗くする設定の現在値を、繋がっている端末へ伝える。
    fn dim_notify(&self) {
        let body = wire::dim_json(self.screen_dim.load(Ordering::SeqCst));
        if let Some(v) = lock(&self.viewer).as_ref() {
            lock(&v.queue.0).push_control(wire::DIM, body.into_bytes());
            v.queue.1.notify_one();
        }
    }

    /// 暗くする設定の新しい値を、暗さと端末の表示に反映する。設定窓からも端末からもここを通る。
    fn dim_set(&self, on: bool) {
        self.screen_dim.store(on, Ordering::SeqCst);
        self.dim_sync();
        self.dim_notify();
    }

    /// 端末からの設定の切り替え。保存できたときだけ反映し、結果にかかわらず現在値を返す。
    fn dim_set_request(&self, generation: u64, body: &[u8]) {
        if !self.is_viewer(generation) {
            return;
        }
        let Some(on) = wire::parse_dim(body) else {
            return;
        };
        match update_settings(&self.settings_path, |s| s.screen_dim = on) {
            Err(e) => {
                self.log(&format!(
                    "Cannot save the screen dim setting requested by the device: {e}"
                ));
                self.dim_notify();
            }
            Ok(()) => {
                self.dim_set(on);
                self.log(if on {
                    "Screen dim turned on by the device"
                } else {
                    "Screen dim turned off by the device"
                });
            }
        }
    }

    /// 端末のマイクの音。求めていない間は捨てる。
    fn mic_input(&self, generation: u64, packet: &[u8]) {
        if !self.is_viewer(generation) {
            return;
        }
        let play = lock(&self.mic_play).clone();
        if let Some(play) = play {
            if let Err(e) = play.feed(packet) {
                self.mic_failed(&e);
            }
        }
    }

    /// 視聴者が居る間、マイクを求めるかどうかを見直し続ける。
    fn mic_watch(self: &Arc<Self>, generation: u64) {
        let hub = self.clone();
        thread::spawn(move || {
            while hub.is_viewer(generation) {
                hub.mic_sync();
                for _ in 0..10 {
                    if !hub.is_viewer(generation) {
                        return;
                    }
                    thread::sleep(MIC_POLL / 10);
                }
            }
        });
    }

    fn close_viewer(&self, generation: u64) {
        if let Some(v) = lock(&self.viewer)
            .as_ref()
            .filter(|v| v.generation == generation)
        {
            v.close();
        }
    }

    pub(crate) fn push_audio(&self, frame: Vec<u8>) {
        if let Some(v) = lock(&self.viewer).as_ref() {
            lock(&v.queue.0).push_audio(frame);
            v.queue.1.notify_one();
        }
    }

    /// 許可が未決のときだけダイアログを出す。答えが出たら取得を張り直す。
    fn ask_audio_access(self: &Arc<Self>) {
        if !audio::available() || audio::access() != audio::Access::Undetermined {
            return;
        }
        let hub = self.clone();
        audio::request(move || {
            let hub = hub.clone();
            thread::spawn(move || {
                // 答えが出る前に張ったタップは、許可の無いまま無音を流し続けうる
                *lock(&hub.audio) = None;
                hub.sync_audio();
            });
        });
    }

    /// 取得を「視聴者が居て、設定が送る」ときだけ動かす。誰も聞いていないのに
    /// タップを残すと、Mac だけが黙ってしまう。共有しているかどうかには依らない。
    pub(crate) fn sync_audio(self: &Arc<Self>) {
        let mut current = lock(&self.audio);
        let want = if self.has_viewer() {
            Some(Settings::load(&self.settings_path).screen_audio)
                .filter(|m| *m != ScreenAudio::Off)
        } else {
            None
        };
        if current.as_ref().map(|(m, _)| *m) == want {
            return;
        }
        *current = None;
        let Some(mode) = want else {
            return;
        };
        if !audio::available() {
            return;
        }
        if audio::access() == audio::Access::Denied {
            self.audio_failed("System Audio Recording is not allowed");
            return;
        }
        match audio::Tap::start(self.clone(), mode) {
            Ok(tap) => *current = Some((mode, tap)),
            Err(e) => self.audio_failed(&e),
        }
    }

    pub(crate) fn push_frame(&self, stream: u32, frame: Frame) {
        if let Some(v) = lock(&self.viewer).as_ref() {
            lock(&v.queue.0).push(stream, frame);
            v.queue.1.notify_one();
        }
    }

    /// 映す対象が決まった。繋いでいる相手には映像の始まりとして伝え、切らない。
    /// 共有が既に無い・`owner` が今の共有の取得でなければ `false`。
    pub(super) fn selected(
        self: &Arc<Self>,
        owner: &Arc<capture::Inner>,
        width: u32,
        height: u32,
        shared: mic::Shared,
        target: Target,
        window: Option<wire::WindowInfo>,
    ) -> bool {
        let stream;
        let excluded = {
            let _sizing = lock(&self.sizing);
            let (old, excluded) = {
                let mut guard = lock(&self.shares);
                let Some(share) = guard.iter_mut().find(|s| s.capture.owns(owner)) else {
                    return false;
                };
                stream = share.stream;
                // 同じ対象の選び直しなら、決めた大きさもそのまま持つ
                let old = (share.target != target)
                    .then(|| take_original(share))
                    .flatten();
                share.size = Some((width, height));
                share.shared = shared;
                match target {
                    Target::Window { id, .. } => share.window_id = Some(id),
                    Target::Display(_) => share.window_id = None,
                    Target::Unknown => {}
                }
                share.target = target;
                share.window = window.map(|mut w| {
                    if share.transient {
                        w.transient = true;
                        w.resizable = false;
                    }
                    w
                });
                let kind = share.kind();
                (old, take_excluded(&mut guard, kind))
            };
            // 選び直しで対象が替わったら、前のウインドウを戻す
            if let Some((target, rect)) = old {
                restore_frame(target, rect);
            }
            excluded
        };
        // 前の番号の映像の終わりを、新しい hello より先に届ける
        self.finish_excluded(excluded);
        if target == Target::Unknown && !self.control_unknown_logged.swap(true, Ordering::SeqCst) {
            self.log("Input from the device is unavailable: cannot identify the shared display or window");
        }
        // 繋いだままの相手が押していたボタンを、対象が変わる前に放す
        self.control_end_stream(stream);
        self.refresh_cursors();
        self.announce_hello(stream, width, height);
        self.dim_sync();
        true
    }

    /// 映している大きさが変わった。
    pub(crate) fn resized(&self, stream: u32, width: u32, height: u32) {
        if let Some(share) = lock(&self.shares).iter_mut().find(|s| s.stream == stream) {
            share.size = Some((width, height));
        }
        self.announce_hello(stream, width, height);
    }

    /// 繋いでいる相手のその番号の映像を切り替える。古い映像は捨て、次のキーフレームから出し直す。
    fn announce_hello(&self, stream: u32, width: u32, height: u32) {
        let window = lock(&self.shares)
            .iter()
            .find(|s| s.stream == stream)
            .and_then(|s| {
                let mut w = s.window.clone()?;
                w.held = s.held.is_some();
                w.transient = s.transient;
                Some(w)
            });
        let hello = wire::hello_json(stream, width, height, window.as_ref());
        if let Some(v) = lock(&self.viewer).as_ref() {
            {
                let mut q = lock(&v.queue.0);
                q.reset_video(stream);
                q.push_control(wire::HELLO, hello.into_bytes());
            }
            v.queue.1.notify_one();
        }
    }

    /// 繋いでいる相手に、その番号の映像の終わりを伝える。
    fn announce_end(&self, stream: u32) {
        if let Some(v) = lock(&self.viewer).as_ref() {
            {
                let mut q = lock(&v.queue.0);
                q.remove_video(stream);
                q.push_control(wire::VIDEO_END, wire::video_end_json(stream).into_bytes());
            }
            v.queue.1.notify_one();
        }
    }

    /// 映像の大きさはそのままで、その番号の hello を送り直す。
    pub(super) fn hello_again(&self, stream: u32) {
        let size = lock(&self.shares)
            .iter()
            .find(|s| s.stream == stream)
            .and_then(|s| s.size);
        if let Some((w, h)) = size {
            self.announce_hello(stream, w, h);
        }
    }

    /// `owner` の共有がパネルの一時的な共有か。
    pub(super) fn is_transient(&self, owner: &Arc<capture::Inner>) -> bool {
        lock(&self.shares)
            .iter()
            .any(|s| s.capture.owns(owner) && s.transient)
    }

    /// `owner` が今ある共有の取得か。
    pub(super) fn is_current(&self, owner: &Arc<capture::Inner>) -> bool {
        lock(&self.shares).iter().any(|s| s.capture.owns(owner))
    }

    /// 取得が終わった。既に取り除いた共有の取得からの知らせは無視する。
    pub(super) fn capture_ended(
        self: &Arc<Self>,
        owner: &Arc<capture::Inner>,
        reason: Option<String>,
    ) {
        let share = {
            let mut shares = lock(&self.shares);
            let Some(at) = shares.iter().position(|s| s.capture.owns(owner)) else {
                return;
            };
            shares.remove(at)
        };
        self.finish_stop(vec![share]);
        if let Some(r) = reason {
            self.log(&format!("Screen sharing ended: {r}"));
            self.notice(text::current().screen_failed.into());
        }
    }

    fn stop_all_shares(self: &Arc<Self>) {
        let stopped = std::mem::take(&mut *lock(&self.shares));
        self.finish_stop(stopped);
    }

    /// 取り外した共有を止める。待機の間と、ほかの共有が残る間は、映像の終わりを伝えて接続を残す。
    fn finish_stop(self: &Arc<Self>, stopped: Vec<Share>) {
        if stopped.is_empty() {
            return;
        }
        let streams: Vec<u32> = stopped.iter().map(|s| s.stream).collect();
        for share in stopped {
            share.capture.stop();
            self.restore_original(share);
        }
        let remaining = !lock(&self.shares).is_empty();
        if self.standby.load(Ordering::SeqCst) || remaining {
            for &stream in &streams {
                self.announce_end(stream);
            }
        } else {
            self.release_listener_if_unused();
        }
        if remaining {
            for stream in streams {
                self.control_end_stream(stream);
            }
            self.refresh_cursors();
        } else {
            // 端末は映像が無い間はキーの解放を送らないので、最後の共有が終わるときにキーも離す
            self.control_end("last share ended");
        }
        self.sync_audio();
        self.changed();
    }

    fn disconnect_viewer(&self) {
        if let Some(v) = lock(&self.viewer).as_ref() {
            v.close();
        }
    }

    /// 同じ host / port で待ち受けていれば何もしない。違えば閉じて張り直す。
    fn ensure_listener(self: &Arc<Self>, host: &str, port: u16) -> Result<(), String> {
        let mut guard = lock(&self.listener);
        if guard
            .as_ref()
            .is_some_and(|l| l.host == host && l.port == port)
        {
            return Ok(());
        }
        if let Some(old) = guard.take() {
            old.stop.store(true, Ordering::SeqCst);
            // 古い待ち受けに繋いだ相手を残さない（閉じた経路から音や入力が流れ続けないように）
            self.disconnect_viewer();
        }
        let id = self.next_id.fetch_add(1, Ordering::SeqCst) + 1;
        let stop = Arc::new(AtomicBool::new(false));
        self.listen(id, host, port, stop.clone())?;
        *guard = Some(Listener {
            id,
            host: host.into(),
            port,
            stop,
            denied_fingerprints: HashSet::new(),
            denied_ips: HashSet::new(),
        });
        Ok(())
    }

    /// 待機が切れていて共有も無ければ、待ち受けを閉じて繋いでいる相手を切る。
    fn release_listener_if_unused(&self) {
        if self.standby.load(Ordering::SeqCst) || !lock(&self.shares).is_empty() {
            return;
        }
        self.close_listener();
    }

    /// 待ち受けを閉じて、繋いでいる相手を切る。
    fn close_listener(&self) {
        if let Some(l) = lock(&self.listener).take() {
            l.stop.store(true, Ordering::SeqCst);
        }
        self.disconnect_viewer();
    }

    /// 待機の間、server の host / port に待ち受けを合わせ続ける。
    fn start_standby(self: &Arc<Self>) {
        let generation = self.standby_generation.fetch_add(1, Ordering::SeqCst) + 1;
        let hub = self.clone();
        thread::spawn(move || {
            let current = || {
                hub.standby.load(Ordering::SeqCst)
                    && hub.standby_generation.load(Ordering::SeqCst) == generation
            };
            let mut last_failure: Option<String> = None;
            while current() {
                match hub.standby_attempt() {
                    Ok(()) => last_failure = None,
                    Err(msg) => {
                        if last_failure.as_deref() != Some(&msg) {
                            hub.log(&msg);
                            last_failure = Some(msg);
                        }
                    }
                }
                for _ in 0..(STANDBY_POLL.as_millis() / ACCEPT_POLL.as_millis()) {
                    if !current() {
                        break;
                    }
                    thread::sleep(ACCEPT_POLL);
                }
            }
            // 切られた直後の試行が、閉じた後に待ち受けを作り直していないようにする
            hub.release_listener_if_unused();
        });
    }

    fn standby_attempt(self: &Arc<Self>) -> Result<(), String> {
        let not_responding = || "Screen standby: server is not responding, retrying".to_string();
        let manager = self.app.try_state::<Manager>().ok_or_else(not_responding)?;
        match crate::control::server_listen(&manager.env()) {
            Ok((host, port)) => self
                .ensure_listener(&host, port)
                .map_err(|e| format!("Cannot listen for screen viewers: {e}")),
            Err(Failure::UnsupportedHost) => {
                self.close_listener();
                Err("Screen standby: host is a specific LAN address, cannot listen".into())
            }
            Err(_) => Err(not_responding()),
        }
    }

    fn listen(
        self: &Arc<Self>,
        id: u64,
        host: &str,
        port: u16,
        stop: Arc<AtomicBool>,
    ) -> Result<(), String> {
        let port = port.checked_add(1).ok_or("port out of range")?;
        let listener =
            TcpListener::bind((host, port)).map_err(|e| format!("{host}:{port}: {e}"))?;
        listener.set_nonblocking(true).map_err(|e| e.to_string())?;
        self.log(&format!("Listening for screen viewers on {host}:{port}"));
        let hub = self.clone();
        thread::spawn(move || {
            let mut failing = false;
            while !stop.load(Ordering::SeqCst) {
                match listener.accept() {
                    Ok((tcp, peer)) => {
                        failing = false;
                        if hub.connections.fetch_add(1, Ordering::SeqCst) >= MAX_CONNECTIONS {
                            hub.connections.fetch_sub(1, Ordering::SeqCst);
                            continue;
                        }
                        let hub = hub.clone();
                        thread::spawn(move || hub.serve(id, tcp, peer.ip()));
                    }
                    Err(e) if e.kind() == std::io::ErrorKind::WouldBlock => {
                        thread::sleep(ACCEPT_POLL)
                    }
                    Err(e) => {
                        // 記述子の枯渇などは一時的なので、待ち受けを止めない
                        if !failing {
                            failing = true;
                            hub.log(&format!("Screen listener accept failed: {e}"));
                        }
                        thread::sleep(ACCEPT_POLL);
                    }
                }
            }
        });
        Ok(())
    }

    fn is_listening(&self, id: u64) -> bool {
        lock(&self.listener).as_ref().is_some_and(|l| l.id == id)
    }

    fn serve(self: Arc<Self>, id: u64, tcp: TcpStream, ip: IpAddr) {
        let result = self.serve_inner(id, tcp, ip);
        self.connections.fetch_sub(1, Ordering::SeqCst);
        if let Err(e) = result {
            self.log(&format!("Screen viewer {ip} disconnected: {e}"));
        }
    }

    fn serve_inner(self: &Arc<Self>, id: u64, tcp: TcpStream, ip: IpAddr) -> Result<(), String> {
        let e = |e: std::io::Error| e.to_string();
        tcp.set_nonblocking(false).map_err(e)?;
        tcp.set_nodelay(true).map_err(e)?;
        set_send_buffer(&tcp);
        tcp.set_read_timeout(Some(HANDSHAKE_TIMEOUT)).map_err(e)?;
        tcp.set_write_timeout(Some(WRITE_TIMEOUT)).map_err(e)?;
        let socket = tcp.try_clone().map_err(e)?;
        let mut conn = ServerConnection::new(self.tls.clone()).map_err(|e| e.to_string())?;
        let mut tcp = tcp;
        tls::handshake(&mut conn, &mut tcp, HANDSHAKE_TIMEOUT)
            .map_err(|e| format!("handshake: {e}"))?;
        let fingerprint = conn
            .peer_certificates()
            .and_then(|c| c.first())
            .map(|c| tls::fingerprint(c))
            .ok_or("no client certificate")?;

        let approved = Settings::load(&self.settings_path)
            .screen_peers
            .iter()
            .any(|p| p.fingerprint == fingerprint);
        let decision = {
            let guard = lock(&self.listener);
            let Some(listener) = guard.as_ref().filter(|l| l.id == id) else {
                return Ok(());
            };
            let busy = self.asking.load(Ordering::SeqCst);
            tls::decide(
                &fingerprint,
                ip,
                approved,
                &listener.denied_fingerprints,
                &listener.denied_ips,
                busy,
            )
        };
        match decision {
            Decision::Reject => return Ok(()),
            Decision::Attach => {}
            Decision::Ask => {
                if self.asking.swap(true, Ordering::SeqCst) {
                    return Ok(());
                }
                let allowed = self.ask(ip, &fingerprint);
                self.asking.store(false, Ordering::SeqCst);
                if !self.is_listening(id) {
                    return Ok(());
                }
                if !allowed {
                    if let Some(l) = lock(&self.listener).as_mut().filter(|l| l.id == id) {
                        l.denied_fingerprints.insert(fingerprint);
                        l.denied_ips.insert(ip);
                    }
                    return Ok(());
                }
                let peer = ScreenPeer {
                    fingerprint: fingerprint.clone(),
                    label: ip.to_string(),
                    approved_at: chrono::Local::now().to_rfc3339(),
                };
                if let Err(err) = update_settings(&self.settings_path, |s| {
                    s.screen_peers.retain(|p| p.fingerprint != peer.fingerprint);
                    s.screen_peers.push(peer);
                }) {
                    self.log(&format!("Cannot save the approved screen viewer: {err}"));
                }
            }
        }

        // 握手の期限は読みには要らない。届くのを待ち続ける。
        tcp.set_read_timeout(None).map_err(e)?;
        let conn = Arc::new(Mutex::new(conn));
        let reader = Reader::new(conn.clone(), tcp.try_clone().map_err(e)?);
        self.attach(id, Writer::new(conn, tcp), reader, socket, ip, fingerprint)
    }

    /// 確認ダイアログ。メインスレッドでは呼ばない。
    fn ask(&self, ip: IpAddr, fingerprint: &str) -> bool {
        let t = text::current();
        let mut message = t.screen_confirm(&ip.to_string(), &tls::confirm_code(fingerprint));
        // 操作の設定は端末ごとではないので、表示のつもりの許可が操作も許すことを伝える
        if self.screen_control.load(Ordering::SeqCst) {
            message.push_str("\n\n");
            message.push_str(t.screen_confirm_control);
        }
        crate::mascot::confirm_blocking(
            &self.app,
            t.screen_title.into(),
            message,
            t.screen_allow.into(),
            t.screen_deny.into(),
        )
    }

    fn attach(
        self: &Arc<Self>,
        id: u64,
        mut out: Writer,
        input: Reader,
        socket: TcpStream,
        ip: IpAddr,
        fingerprint: String,
    ) -> Result<(), String> {
        if !self.is_listening(id) {
            return Ok(());
        }
        let queue: Queue = Arc::new((Mutex::new(SendQueue::new()), Condvar::new()));
        let generation = self.next_id.fetch_add(1, Ordering::SeqCst) + 1;
        if let Some(old) = lock(&self.viewer).replace(Viewer {
            queue: queue.clone(),
            generation,
            ip,
            fingerprint,
            socket,
        }) {
            old.close();
        }
        self.has_viewer.store(true, Ordering::SeqCst);
        self.audio_failure_logged.store(false, Ordering::SeqCst);
        self.mic_failure_logged.store(false, Ordering::SeqCst);
        self.key_fn_logged.store(false, Ordering::SeqCst);
        self.stray_modifiers_logged.store(0, Ordering::SeqCst);
        self.windows_denied_logged.store(false, Ordering::SeqCst);
        self.share_seq.fetch_add(1, Ordering::SeqCst);
        self.grace_seq.fetch_add(1, Ordering::SeqCst);
        self.control_end("viewer replaced");
        self.mic_stop();
        // 前の相手が伝えた見え方と、決めた大きさは、新しい相手に持ち越さない
        {
            let _views = lock(&self.views);
            let captures: Vec<Arc<Capture>> = lock(&self.shares)
                .iter()
                .map(|s| s.capture.clone())
                .collect();
            for capture in captures {
                capture.set_view(wire::View::default());
            }
        }
        // 戻したときの `refit` が hello を送るので、その共有には続けて送らない
        let restored = self.restore_current();
        // 共有の最中に繋いだ相手には、共有ごとに今の映像の始まりを伝える
        let sizes: Vec<(u32, (u32, u32))> = lock(&self.shares)
            .iter()
            .filter(|s| !restored.contains(&s.stream))
            .filter_map(|s| Some((s.stream, s.size?)))
            .collect();
        for (stream, (w, h)) in sizes {
            self.announce_hello(stream, w, h);
        }
        self.changed();
        self.dim_notify();
        self.log(&format!("Screen viewer attached: {ip}"));

        // 端末から届くのはマイクの音と操作。切れたら書き側も止める。
        let hub = self.clone();
        thread::spawn(move || {
            let mut frames = FrameReader::default();
            let result = input.run(|data| {
                frames
                    .push(data, |kind, body| match kind {
                        wire::MIC_AUDIO => hub.mic_input(generation, body),
                        wire::POINTER | wire::SCROLL | wire::LEAVE | wire::KEY => {
                            hub.control_input(generation, kind, body)
                        }
                        wire::LIST_REQUEST => hub.windows_request(generation, body),
                        wire::SHARE_WINDOW => hub.share_request(generation, body),
                        wire::STOP_SHARE => hub.stop_share_request(generation, body),
                        wire::OPEN_APP => hub.open_app(generation, body),
                        wire::WINDOW_SIZE => hub.window_size_request(generation, body),
                        wire::VIEW => hub.view_request(generation, body),
                        wire::DIM_SET => hub.dim_set_request(generation, body),
                        _ => {}
                    })
                    .map_err(|_| "frame body too large".to_string())
            });
            if let Err(e) = result {
                hub.log(&format!("Screen viewer {ip} read failed: {e}"));
            }
            hub.close_viewer(generation);
        });

        let result = self.write_loop(generation, &mut out, &queue);

        let mut guard = lock(&self.viewer);
        if guard.as_ref().is_some_and(|v| v.generation == generation) {
            if let Some(v) = guard.take() {
                v.close();
            }
            self.has_viewer.store(false, Ordering::SeqCst);
            drop(guard);
            self.control_end("viewer detached");
            self.restore_current();
            self.mic_stop();
            self.sync_audio();
            self.changed();
            self.start_viewer_grace();
        }
        result
    }

    /// 視聴者が戻らないまま猶予が過ぎたら、切れた時点の共有が残っていれば全部やめる。
    fn start_viewer_grace(self: &Arc<Self>) {
        let streams: Vec<u32> = lock(&self.shares).iter().map(|s| s.stream).collect();
        if streams.is_empty() {
            return;
        }
        let seq = self.grace_seq.fetch_add(1, Ordering::SeqCst) + 1;
        let hub = self.clone();
        thread::spawn(move || {
            thread::sleep(VIEWER_GRACE);
            if hub.grace_seq.load(Ordering::SeqCst) != seq || hub.has_viewer() {
                return;
            }
            if !lock(&hub.shares)
                .iter()
                .any(|s| streams.contains(&s.stream))
            {
                return;
            }
            hub.log("Screen viewer did not return: stopping all shares");
            hub.share_seq.fetch_add(1, Ordering::SeqCst);
            hub.stop_all_shares();
        });
    }

    fn write_loop(
        self: &Arc<Self>,
        generation: u64,
        out: &mut impl Write,
        queue: &Queue,
    ) -> Result<(), String> {
        let put = |out: &mut dyn Write, bytes: &[u8]| -> Result<(), String> {
            out.write_all(bytes)
                .and_then(|_| out.flush())
                .map_err(|e| e.to_string())
        };
        let send = |out: &mut dyn Write, kind: u8, body: &[u8]| -> Result<(), String> {
            put(out, &wire::frame(kind, body))
        };
        let current = || {
            lock(&self.viewer)
                .as_ref()
                .is_some_and(|v| v.generation == generation)
        };
        // 承認の合図。最初のフレームが届いたら、端末は繋がったとみなす
        send(out, wire::KEEPALIVE, &[])?;
        self.sync_audio();
        self.mic_watch(generation);
        self.panel_watch(generation);

        let mut last_write = Instant::now();
        while current() {
            let (next, need_keys) = {
                let (m, cv) = &**queue;
                let mut q = lock(m);
                let mut frame = q.pop();
                if frame.is_none() {
                    let wait = KEEPALIVE_AFTER.saturating_sub(last_write.elapsed());
                    q = cv
                        .wait_timeout(q, wait)
                        .unwrap_or_else(|e| e.into_inner())
                        .0;
                    frame = q.pop();
                }
                (frame, q.take_needs_keyframe())
            };
            if !need_keys.is_empty() {
                let captures: Vec<_> = lock(&self.shares)
                    .iter()
                    .filter(|s| need_keys.contains(&s.stream))
                    .map(|s| s.capture.clone())
                    .collect();
                for capture in captures {
                    capture.request_keyframe();
                }
            }
            match next {
                Some(Outgoing::Control(kind, body)) => send(out, kind, &body)?,
                Some(Outgoing::Audio(a)) => send(out, wire::AUDIO, &a)?,
                Some(Outgoing::Video(stream, f)) => put(out, &wire::video_frame(stream, &f.data))?,
                None if last_write.elapsed() >= KEEPALIVE_AFTER => send(out, wire::KEEPALIVE, &[])?,
                None => continue,
            }
            last_write = Instant::now();
        }
        Ok(())
    }
}

fn window_target(window: &SCWindow) -> Target {
    unsafe {
        match window.owningApplication() {
            Some(app) => Target::Window {
                id: window.windowID(),
                pid: app.processID(),
            },
            None => Target::Unknown,
        }
    }
}

fn window_filter(window: &SCWindow) -> objc2::rc::Retained<SCContentFilter> {
    unsafe { SCContentFilter::initWithDesktopIndependentWindow(SCContentFilter::alloc(), window) }
}

/// 記録してある元の位置と大きさを取り出し、決めた大きさも手放す。
fn take_original(share: &mut Share) -> Option<(Target, Rect)> {
    share.held = None;
    share.original.take().map(|r| (share.target, r))
}

/// 戻せなくても（ウインドウが閉じられたなど）何もしない。
/// 元の画面が外されていたら、今の位置のまま大きさだけ戻す。無い画面の座標を渡すと、端にほとんど隠れた位置へ置かれる。
/// ★ 終了のときなどメインスレッドからも呼ばれるので、`sizing::screen_areas` は使わない。
fn restore_frame(target: Target, rect: Rect) {
    if let Target::Window { id, pid } = target {
        match crop::size_without_home(rect, control::bounds(target), &crop::displays()) {
            Some(size) => {
                ax::set_size(pid, id, size);
            }
            None => ax::place(pid, id, rect),
        }
    }
}

fn set_send_buffer(tcp: &TcpStream) {
    unsafe {
        libc::setsockopt(
            tcp.as_raw_fd(),
            libc::SOL_SOCKET,
            libc::SO_SNDBUF,
            &SEND_BUFFER as *const _ as *const libc::c_void,
            std::mem::size_of_val(&SEND_BUFFER) as libc::socklen_t,
        );
    }
}

/// マイクの転送先にできる BlackHole が入っているか。
pub fn blackhole_present() -> bool {
    !mic::blackhole_devices().is_empty()
}

/// 設定窓に出す、システムオーディオ録音の許可。判定できないときは `None`。
pub fn audio_permission() -> Option<bool> {
    if !audio::available() {
        return None;
    }
    match audio::access() {
        audio::Access::Allowed => Some(true),
        audio::Access::Denied => Some(false),
        _ => None,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_window_and_display_shares_exclude_each_other() {
        let window = Target::Window { id: 1, pid: 2 };
        // 取得が始まる前のウインドウの共有は、番号だけを持つ
        assert_eq!(Kind::of(Some(1), Target::Unknown), Kind::Window);
        assert_eq!(Kind::of(None, window), Kind::Window);
        assert_eq!(Kind::of(None, Target::Display(1)), Kind::Display);
        assert_eq!(Kind::of(None, Target::Unknown), Kind::Undecided);
        let all = [Kind::Window, Kind::Display, Kind::Undecided];
        for a in all {
            for b in all {
                let expected = a != b && a != Kind::Undecided && b != Kind::Undecided;
                assert_eq!(a.excludes(b), expected, "{a:?} {b:?}");
            }
        }
    }
}
