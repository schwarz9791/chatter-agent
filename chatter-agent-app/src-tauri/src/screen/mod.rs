//! Mac の画面を XR の板へ送る。server は通らず、共有している間だけ `port + 1` で待ち受ける。

mod audio;
mod capture;
mod control;
mod hal;
mod mic;
mod tls;
mod wire;

use std::collections::HashSet;
use std::io::Write;
use std::net::{IpAddr, Shutdown, TcpListener, TcpStream};
use std::os::fd::AsRawFd;
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, AtomicU64, AtomicUsize, Ordering};
use std::sync::{Arc, Condvar, Mutex};
use std::thread;
use std::time::{Duration, Instant};

use rustls::{ServerConfig, ServerConnection};
use tauri::{AppHandle, Manager as _};
use tauri_plugin_dialog::{DialogExt as _, MessageDialogKind};

use crate::control::Failure;
use crate::server::{lock, Manager};
use crate::{text, update_settings, ScreenAudio, ScreenPeer, Settings};
use capture::Capture;
use control::{Control, Target};
use tls::{Decision, Reader, Writer};
use wire::{Frame, FrameReader, Outgoing, SendQueue};

const HANDSHAKE_TIMEOUT: Duration = Duration::from_secs(5);
const WRITE_TIMEOUT: Duration = Duration::from_secs(5);
const KEEPALIVE_AFTER: Duration = Duration::from_secs(2);
/// 認証の前の相手がアプリ全体の記述子を食い潰せないようにする。握手には期限があるので枠はすぐ空く。
const MAX_CONNECTIONS: usize = 16;
const ACCEPT_POLL: Duration = Duration::from_millis(100);
/// マイクを求めるかどうかを見直す間隔。
const MIC_POLL: Duration = Duration::from_secs(1);
/// 詰まりをカーネルに隠さず、送信待ちの上限で受けるための小さな送信バッファ。
const SEND_BUFFER: libc::c_int = 256 * 1024;

/// メニューに映す状態。
pub struct View {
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

struct Share {
    id: u64,
    capture: Arc<Capture>,
    host: String,
    port: u16,
    listening: bool,
    stop: Arc<AtomicBool>,
    size: Option<(u32, u32)>,
    denied_fingerprints: HashSet<String>,
    denied_ips: HashSet<IpAddr>,
    shared: mic::Shared,
    target: Target,
}

/// マイクを求めている状態。
#[derive(Default)]
struct MicState {
    /// 端末へ最後に伝えた `(on, indicator)`。接続の始まりは off。
    sent: (bool, bool),
    /// 鳴らしている BlackHole。
    device: Option<u32>,
}

pub struct Hub {
    app: AppHandle,
    settings_path: PathBuf,
    tls: Arc<ServerConfig>,
    on_change: Box<dyn Fn(&View) + Send + Sync>,
    share: Mutex<Option<Share>>,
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
    /// 設定の値。イベントのたびにファイルを読まない。
    screen_control: AtomicBool,
    /// 視聴者ごとのポインタの状態。
    control: Mutex<Control>,
    /// 求めるかどうかの判断と切り替えを直列にする。
    mic: Mutex<MicState>,
    /// 端末の音を鳴らしている間だけ置く。
    mic_play: Mutex<Option<Arc<mic::Playback>>>,
    /// 動いている取得とその時のモード。視聴者が居て共有中のときだけ置く。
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
        let screen_control = Settings::load(&settings_path).screen_control;
        Ok(Screen(Arc::new(Hub {
            app,
            settings_path,
            tls,
            on_change: Box::new(on_change),
            share: Mutex::new(None),
            viewer: Mutex::new(None),
            has_viewer: AtomicBool::new(false),
            asking: AtomicBool::new(false),
            encode_failure_logged: AtomicBool::new(false),
            audio_failure_logged: AtomicBool::new(false),
            mic_failure_logged: AtomicBool::new(false),
            control_unknown_logged: AtomicBool::new(false),
            control_denied_logged: AtomicBool::new(false),
            control_access_asked: AtomicBool::new(false),
            screen_control: AtomicBool::new(screen_control),
            control: Mutex::new(Control::default()),
            mic: Mutex::new(MicState::default()),
            mic_play: Mutex::new(None),
            audio: Mutex::new(None),
            next_id: AtomicU64::new(0),
            connections: AtomicUsize::new(0),
        })))
    }

    pub fn toggle(&self) {
        let hub = &self.0;
        if lock(&hub.share).is_some() {
            hub.stop_sharing();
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
        let capture = Arc::new(Capture::new(hub.app.clone(), hub.clone()));
        {
            // 応答を待つ間に別の操作が先に始めていたら、そちらに任せる
            let mut share = lock(&hub.share);
            if share.is_some() {
                return;
            }
            hub.encode_failure_logged.store(false, Ordering::SeqCst);
            hub.audio_failure_logged.store(false, Ordering::SeqCst);
            hub.mic_failure_logged.store(false, Ordering::SeqCst);
            hub.control_unknown_logged.store(false, Ordering::SeqCst);
            hub.control_denied_logged.store(false, Ordering::SeqCst);
            *share = Some(Share {
                id: hub.next_id.fetch_add(1, Ordering::SeqCst) + 1,
                capture: capture.clone(),
                host,
                port,
                listening: false,
                stop: Arc::new(AtomicBool::new(false)),
                size: None,
                denied_fingerprints: HashSet::new(),
                denied_ips: HashSet::new(),
                shared: mic::Shared::Display,
                target: Target::Unknown,
            });
        }
        hub.changed();
        capture.present();
        // ここならユーザーは Mac の前に居る。
        if Settings::load(&hub.settings_path).screen_audio != ScreenAudio::Off {
            hub.ask_audio_access();
        }
    }

    /// 設定が変わったときに、取得を合わせる。
    pub fn audio_changed(&self, from: ScreenAudio, to: ScreenAudio) {
        let hub = &self.0;
        if from == ScreenAudio::Off && to != ScreenAudio::Off && lock(&hub.share).is_some() {
            hub.ask_audio_access();
        }
        hub.sync_audio();
    }

    /// マイクの設定が変わったときに、すぐ求め直す。
    pub fn mic_changed(&self) {
        self.0.mic_sync();
    }

    /// 操作の設定が変わったとき。切ったら押されたままのボタンを離す。
    pub fn control_changed(&self, enabled: bool) {
        self.0.screen_control.store(enabled, Ordering::SeqCst);
        if !enabled {
            self.0.control_release();
        }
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
            sharing: lock(&self.share).is_some(),
            viewer: lock(&self.viewer).as_ref().map(|v| v.ip),
        };
        (self.on_change)(&view);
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
        state.sent = (false, false);
    }

    /// マイクを求める条件が揃っていれば、鳴らす先と、板に印を出すかどうか。
    fn mic_wanted(&self) -> Option<(mic::Device, bool)> {
        if !self.has_viewer() || !audio::available() {
            return None;
        }
        if !Settings::load(&self.settings_path).screen_mic {
            return None;
        }
        let shared = lock(&self.share).as_ref()?.shared.clone();
        let devices = mic::blackhole_devices();
        let users = mic::input_users(&devices, std::process::id() as i32)?;
        let indicator = shared.includes(&users.pids, mic::responsible_pid);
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
            self.mic_notify(&mut state, false, false);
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
                    self.mic_notify(&mut state, false, false);
                    return;
                }
            }
        }
        self.mic_notify(&mut state, true, indicator);
    }

    fn mic_notify(&self, state: &mut MicState, on: bool, indicator: bool) {
        let value = (on, on && indicator);
        if state.sent != value {
            self.log(&format!(
                "Microphone requested from the viewer: on={}, indicator={}",
                value.0, value.1
            ));
            let body = format!("{{\"on\":{},\"indicator\":{}}}", value.0, value.1);
            if let Some(v) = lock(&self.viewer).as_ref() {
                lock(&v.queue.0).push_mic(body.into_bytes());
                v.queue.1.notify_one();
            }
        }
        state.sent = value;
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

    /// 取得を「共有中で視聴者が居て、設定が送る」ときだけ動かす。誰も聞いていないのに
    /// タップを残すと、Mac だけが黙ってしまう。
    pub(crate) fn sync_audio(self: &Arc<Self>) {
        let mut current = lock(&self.audio);
        let want = if lock(&self.share).is_some() && self.has_viewer() {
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

    pub(crate) fn push_frame(&self, frame: Frame) {
        if let Some(v) = lock(&self.viewer).as_ref() {
            lock(&v.queue.0).push(frame);
            v.queue.1.notify_one();
        }
    }

    /// 解像度が変わるときは、映している相手を切ってから繋ぎ直させる。
    /// 待ち受けを始められなければ共有をやめて `false`。
    pub(crate) fn selected(
        self: &Arc<Self>,
        width: u32,
        height: u32,
        shared: mic::Shared,
        target: Target,
    ) -> bool {
        self.disconnect_viewer();
        let start = {
            let mut guard = lock(&self.share);
            let Some(share) = guard.as_mut() else {
                return false;
            };
            share.size = Some((width, height));
            share.shared = shared;
            share.target = target;
            let first = !share.listening;
            share.listening = true;
            first.then(|| (share.id, share.host.clone(), share.port, share.stop.clone()))
        };
        if target == Target::Unknown && !self.control_unknown_logged.swap(true, Ordering::SeqCst) {
            self.log("Input from the device is unavailable: cannot identify the shared display or window");
        }
        if let Some((id, host, port, stop)) = start {
            if let Err(e) = self.listen(id, &host, port, stop) {
                self.log(&format!("Cannot listen for screen viewers: {e}"));
                self.stop_sharing();
                self.notice(text::current().screen_bind_failed(&e));
                return false;
            }
        }
        true
    }

    pub(crate) fn capture_ended(self: &Arc<Self>, reason: Option<String>) {
        if lock(&self.share).is_none() {
            return;
        }
        self.stop_sharing();
        if let Some(r) = reason {
            self.log(&format!("Screen sharing ended: {r}"));
            self.notice(text::current().screen_failed.into());
        }
    }

    fn stop_sharing(self: &Arc<Self>) {
        let share = lock(&self.share).take();
        if let Some(share) = share {
            share.stop.store(true, Ordering::SeqCst);
            share.capture.stop();
        }
        self.disconnect_viewer();
        self.control_end();
        self.sync_audio();
        self.changed();
    }

    fn disconnect_viewer(&self) {
        if let Some(v) = lock(&self.viewer).as_ref() {
            v.close();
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

    fn is_sharing(&self, id: u64) -> bool {
        lock(&self.share).as_ref().is_some_and(|s| s.id == id)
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
            let guard = lock(&self.share);
            let Some(share) = guard.as_ref().filter(|s| s.id == id) else {
                return Ok(());
            };
            let busy = self.asking.load(Ordering::SeqCst);
            tls::decide(
                &fingerprint,
                ip,
                approved,
                &share.denied_fingerprints,
                &share.denied_ips,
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
                if !self.is_sharing(id) {
                    return Ok(());
                }
                if !allowed {
                    if let Some(share) = lock(&self.share).as_mut() {
                        share.denied_fingerprints.insert(fingerprint);
                        share.denied_ips.insert(ip);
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
        let (capture, size) = {
            let guard = lock(&self.share);
            match guard.as_ref().filter(|s| s.id == id) {
                Some(Share {
                    capture,
                    size: Some(size),
                    ..
                }) => (capture.clone(), *size),
                _ => return Ok(()),
            }
        };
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
        self.control_end();
        self.mic_stop();
        self.changed();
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
                        _ => {}
                    })
                    .map_err(|_| "frame body too large".to_string())
            });
            if let Err(e) = result {
                hub.log(&format!("Screen viewer {ip} read failed: {e}"));
            }
            hub.close_viewer(generation);
        });

        let result = self.write_loop(generation, &mut out, &queue, &capture, size);

        let mut guard = lock(&self.viewer);
        if guard.as_ref().is_some_and(|v| v.generation == generation) {
            if let Some(v) = guard.take() {
                v.close();
            }
            self.has_viewer.store(false, Ordering::SeqCst);
            drop(guard);
            self.control_end();
            self.mic_stop();
            self.sync_audio();
            self.changed();
        }
        result
    }

    fn write_loop(
        self: &Arc<Self>,
        generation: u64,
        out: &mut impl Write,
        queue: &Queue,
        capture: &Capture,
        (width, height): (u32, u32),
    ) -> Result<(), String> {
        let send = |out: &mut dyn Write, kind: u8, body: &[u8]| -> Result<(), String> {
            out.write_all(&wire::frame(kind, body))
                .and_then(|_| out.flush())
                .map_err(|e| e.to_string())
        };
        let current = || {
            lock(&self.viewer)
                .as_ref()
                .is_some_and(|v| v.generation == generation)
        };
        let hello = format!("{{\"width\":{width},\"height\":{height}}}");
        send(out, wire::HELLO, hello.as_bytes())?;
        capture.request_keyframe();
        self.sync_audio();
        self.mic_watch(generation);

        let mut last_write = Instant::now();
        while current() {
            let (next, need_key) = {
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
            if need_key {
                capture.request_keyframe();
            }
            match next {
                Some(Outgoing::Mic(m)) => send(out, wire::MIC, &m)?,
                Some(Outgoing::Audio(a)) => send(out, wire::AUDIO, &a)?,
                Some(Outgoing::Video(f)) => send(out, wire::VIDEO, &f.data)?,
                None if last_write.elapsed() >= KEEPALIVE_AFTER => send(out, wire::KEEPALIVE, &[])?,
                None => continue,
            }
            last_write = Instant::now();
        }
        Ok(())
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
