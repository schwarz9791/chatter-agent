//! 画面の配信の線上の形と、エンコード・配信の定数。

use std::collections::{BTreeMap, VecDeque};

pub const HELLO: u8 = 0;
pub const VIDEO: u8 = 1;
pub const KEEPALIVE: u8 = 2;
pub const AUDIO: u8 = 3;
pub const MIC: u8 = 4;
/// クライアント → ChatterAgent。
pub const MIC_AUDIO: u8 = 5;
pub const POINTER: u8 = 6;
pub const SCROLL: u8 = 7;
pub const LEAVE: u8 = 8;
pub const KEY: u8 = 9;
/// ChatterAgent → クライアント。映像ごとに、その共有が終わっても接続は残るときに送る（本文は `{"stream":N}`）。
pub const VIDEO_END: u8 = 10;
/// ChatterAgent → クライアント。共有できるウインドウとディスプレイの一覧（または許可が無いこと）。
pub const WINDOWS: u8 = 11;
/// クライアント → ChatterAgent。一覧を求める・求めるのをやめる。
pub const LIST_REQUEST: u8 = 12;
/// クライアント → ChatterAgent。指したウインドウかディスプレイの共有を始める。
pub const SHARE_WINDOW: u8 = 13;
/// クライアント → ChatterAgent。共有をやめる。本文が空なら全部、`{"stream":N}` ならその共有だけ。
pub const STOP_SHARE: u8 = 14;
/// クライアント → ChatterAgent。指したアプリを開き、出たウインドウの共有を始める。
pub const OPEN_APP: u8 = 15;
/// クライアント → ChatterAgent。共有しているウインドウの大きさ（ポイント）を決める。
pub const WINDOW_SIZE: u8 = 16;
/// ChatterAgent → クライアント。暗くする設定の現在値 `{"on":bool}`。繋いだ直後と、値が変わるたびに送る。
pub const DIM: u8 = 17;
/// クライアント → ChatterAgent。暗くする設定を変える `{"on":bool}`。保存したら `DIM` で答える。
pub const DIM_SET: u8 = 18;
/// クライアント → ChatterAgent。板の見え方 `{"stream":N,"view":"full"|"edge"|"hidden"}`。
pub const VIEW: u8 = 19;
/// クライアントから受ける 1 フレームの本文の上限。
pub const MAX_INCOMING_BODY: usize = 64 * 1024;

/// 種別 16 で受け付けるウインドウの大きさ（ポイント）の上限。
pub const MAX_WINDOW_POINTS: (f64, f64) = (3200.0, 2130.0);

/// これを超える映像は縦横比を保って縮める。ただし `fit_size` は、広いものをこれより広く取ることがある。
pub const MAX_PIXELS: u64 = 1920 * 1200;
/// 出力の一辺の上限。これを超えると、H.264 のエンコードがハードウェアから外れる。
const MAX_SIDE: f64 = 4096.0;
const FPS: i32 = 30;
const BITRATE: i32 = 8_000_000;
pub const KEYFRAME_INTERVAL_SECS: f64 = 10.0;
/// 詰まったときに古い映像を持ち続けないための上限。映像ごと。
pub const QUEUE_LIMIT: usize = 6;
/// 送れずに溜まった音は、遅れて届けるより古い方から捨てる。AAC の 1 フレームは約 21 ミリ秒。
pub const AUDIO_QUEUE_LIMIT: usize = 10;

/// `u32be 本文の長さ | u8 種別 | 本文`
pub fn frame(kind: u8, payload: &[u8]) -> Vec<u8> {
    let mut out = Vec::with_capacity(5 + payload.len());
    out.extend_from_slice(&(payload.len() as u32).to_be_bytes());
    out.push(kind);
    out.extend_from_slice(payload);
    out
}

#[derive(Debug, PartialEq)]
pub struct BodyTooLarge;

/// クライアントから届く `u32be 長さ | u8 種別 | 本文` を、バイト列の切れ目に関わらず取り出す。
#[derive(Default)]
pub struct FrameReader {
    buf: Vec<u8>,
}

impl FrameReader {
    /// 1 フレームを取り出すたびに `on_frame` を呼ぶ。本文が上限を超えたら、揃うのを待たずに `Err`。
    pub fn push(
        &mut self,
        bytes: &[u8],
        mut on_frame: impl FnMut(u8, &[u8]),
    ) -> Result<(), BodyTooLarge> {
        self.buf.extend_from_slice(bytes);
        let mut at = 0;
        let result = loop {
            let Some(head) = self.buf[at..].first_chunk::<5>() else {
                break Ok(());
            };
            let len = u32::from_be_bytes([head[0], head[1], head[2], head[3]]) as usize;
            if len > MAX_INCOMING_BODY {
                break Err(BodyTooLarge);
            }
            let Some(body) = self.buf[at + 5..].get(..len) else {
                break Ok(());
            };
            on_frame(head[4], body);
            at += 5 + len;
        };
        self.buf.drain(..at);
        result
    }
}

#[derive(Debug, PartialEq)]
pub struct Truncated;

/// 長さ前置きの NAL 列を開始コード形式にする。キーフレームでは先頭に SPS / PPS を付ける。
pub fn avcc_to_annexb(
    data: &[u8],
    nal_length_size: usize,
    parameter_sets: &[&[u8]],
) -> Result<Vec<u8>, Truncated> {
    const START: [u8; 4] = [0, 0, 0, 1];
    if !(1..=4).contains(&nal_length_size) {
        return Err(Truncated);
    }
    let mut out = Vec::with_capacity(data.len() + 64);
    for ps in parameter_sets {
        out.extend_from_slice(&START);
        out.extend_from_slice(ps);
    }
    let mut rest = data;
    while !rest.is_empty() {
        let (len_bytes, tail) = rest.split_at_checked(nal_length_size).ok_or(Truncated)?;
        let len = len_bytes
            .iter()
            .fold(0usize, |acc, b| (acc << 8) | *b as usize);
        let (nal, tail) = tail.split_at_checked(len).ok_or(Truncated)?;
        out.extend_from_slice(&START);
        out.extend_from_slice(nal);
        rest = tail;
    }
    Ok(out)
}

/// 板の見え方。並びは「見える度合い」の順。
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, PartialOrd, Ord)]
pub enum View {
    Hidden,
    Edge,
    #[default]
    Full,
}

impl View {
    /// フレームレート。見えていない板も止めない（目を戻した瞬間に古い画を見せないため）。
    pub fn fps(self) -> i32 {
        match self {
            View::Full => FPS,
            View::Edge => FPS / 2,
            View::Hidden => 1,
        }
    }

    /// 平均ビットレート。`MAX_PIXELS` を超える映像は、動いたときに粗くならないよう増やす。
    /// 大きい映像ほど 1 画素あたりに要る量は減るので、画素数の比より緩く増やす。
    pub fn bitrate(self, pixels: u64) -> i32 {
        let full = f64::from(BITRATE) * (pixels as f64 / MAX_PIXELS as f64).max(1.0).powf(0.75);
        full as i32
            / match self {
                View::Full => 1,
                View::Edge => 2,
                View::Hidden => 8,
            }
    }
}

/// 種別 19 の本文。知らない段・型違いは本文ごと捨てる。
pub fn parse_view(body: &[u8]) -> Option<(u32, View)> {
    let v: serde_json::Value = serde_json::from_slice(body).ok()?;
    let view = match v.get("view")?.as_str()? {
        "hidden" => View::Hidden,
        "edge" => View::Edge,
        "full" => View::Full,
        _ => return None,
    };
    Some((stream_of(&v)?, view))
}

/// 大きさ `w`×`h`（ポイント）の内容を、倍率 `scale` の画面から取るときの映像の大きさ。
/// 拡大はせず、縦横比を保って縮める。広い板は一部だけが視界に入るので、全体の画素数で抑えると、見ている所の
/// 文字が潰れる。1 ポイントあたり 1 画素を下回るまでは縮めない（種別 16 で頼める最大の大きさまで）。
/// 寸法は 16 の倍数（切り下げ）で最小 16。
/// ★ H.264 のマクロブロックに満たない寸法では、デコーダーが詰め物ごと出す。切り落としを効かせない受け手
///   （XR の板）は詰め物まで映し、右と下に緑の線が出る。縦横比が合わない分は、取得が黒い余白にする。
pub fn fit_size(w: f64, h: f64, scale: f64) -> (u32, u32) {
    let points = (w * h).min(MAX_WINDOW_POINTS.0 * MAX_WINDOW_POINTS.1);
    let (w, h) = ((w * scale).max(1.0), (h * scale).max(1.0));
    let s = (points.max(MAX_PIXELS as f64) / (w * h))
        .sqrt()
        .min(MAX_SIDE / w)
        .min(MAX_SIDE / h)
        .min(1.0);
    let align = |v: f64| ((v as u32) & !15).max(16);
    (align(w * s), align(h * s))
}

/// 大きさが 2 回続けて同じ値で、今の大きさと違うときだけ作り直す。ウインドウの途中の大きさを追わないため。
pub fn resize_due(
    current: (u32, u32),
    previous_poll: Option<(u32, u32)>,
    seen: (u32, u32),
) -> bool {
    seen != current && previous_poll == Some(seen)
}

/// Mac で大きさが変わったと見なす差（ポイント）。
const WINDOW_SIZE_TOLERANCE: f64 = 1.0;

pub fn size_differs(a: (f64, f64), b: (f64, f64)) -> bool {
    (a.0 - b.0).abs() > WINDOW_SIZE_TOLERANCE || (a.1 - b.1).abs() > WINDOW_SIZE_TOLERANCE
}

/// 決めた大きさと違う大きさが 2 回続けて同じ値で見えたときだけ、戻す。ウインドウの途中の大きさを追わないため。
pub fn revert_due(held: (f64, f64), previous_poll: Option<(f64, f64)>, seen: (f64, f64)) -> bool {
    size_differs(held, seen) && previous_poll.is_some_and(|p| !size_differs(p, seen))
}

/// 本文の `stream`。`u32` に収まる整数のときだけ。
pub fn stream_of(v: &serde_json::Value) -> Option<u32> {
    u32::try_from(v.get("stream")?.as_u64()?).ok()
}

/// 種別 16 の本文。番号と、幅・高さ。幅・高さが有限の正の数のときだけ受け、上限へ切り詰める。
pub fn parse_window_size(body: &[u8]) -> Option<(u32, (f64, f64))> {
    let v: serde_json::Value = serde_json::from_slice(body).ok()?;
    let number = |key: &str| v.get(key)?.as_f64().filter(|n| n.is_finite() && *n > 0.0);
    Some((
        stream_of(&v)?,
        (
            number("width")?.min(MAX_WINDOW_POINTS.0),
            number("height")?.min(MAX_WINDOW_POINTS.1),
        ),
    ))
}

/// 種別 14 の本文が指す共有。
#[derive(Debug, PartialEq)]
pub enum StopShare {
    All,
    One(u32),
}

/// 本文が空なら全部、番号があればその共有。読めない本文は `None`（何もしない）。
pub fn parse_stop_share(body: &[u8]) -> Option<StopShare> {
    if body.is_empty() {
        return Some(StopShare::All);
    }
    let v: serde_json::Value = serde_json::from_slice(body).ok()?;
    stream_of(&v).map(StopShare::One)
}

/// 種別 13 で端末が共有を求めた対象。
#[derive(Debug, PartialEq)]
pub enum ShareRequest {
    Windows(Vec<u32>),
    Display(u32),
}

/// 種別 13 の本文。キーは `windows`・`window`・`display` の順で、最初にあるものだけを見る。
/// 型の違うもの・空の配列は本文ごと捨てる。
pub fn parse_share(body: &[u8]) -> Option<ShareRequest> {
    let v: serde_json::Value = serde_json::from_slice(body).ok()?;
    let id = |v: &serde_json::Value| u32::try_from(v.as_u64()?).ok();
    if let Some(list) = v.get("windows") {
        let ids = list
            .as_array()?
            .iter()
            .map(id)
            .collect::<Option<Vec<_>>>()?;
        return (!ids.is_empty()).then_some(ShareRequest::Windows(ids));
    }
    if let Some(window) = v.get("window") {
        return Some(ShareRequest::Windows(vec![id(window)?]));
    }
    Some(ShareRequest::Display(id(v.get("display")?)?))
}

/// hello の `window`。ウインドウの共有のときだけ付く。
#[derive(Clone, Debug, PartialEq)]
pub struct WindowInfo {
    /// ウインドウの ID。種別 11 の `id`、種別 13 の `window` と同じ。
    pub id: u32,
    pub width: u32,
    pub height: u32,
    pub resizable: bool,
    /// 端末が種別 16 で決めた大きさを保っているか。hello を作るときに共有の記録から入れる。
    pub held: bool,
    pub app: String,
    pub title: String,
    /// 普通のウインドウか（ダイアログやパネルでない）。判定できないときは `false`。
    pub standard: bool,
    /// ChatterAgent が自分で足した一時的な共有か。端末は位置も共有も覚えない。hello を作るときに共有の記録から入れる。
    pub transient: bool,
}

pub fn hello_json(stream: u32, width: u32, height: u32, window: Option<&WindowInfo>) -> String {
    let mut hello = serde_json::json!({ "stream": stream, "width": width, "height": height });
    if let Some(w) = window {
        hello["window"] = serde_json::json!({
            "id": w.id,
            "width": w.width,
            "height": w.height,
            "resizable": w.resizable,
            "held": w.held,
            "app": w.app,
            "title": w.title,
            "standard": w.standard,
            "transient": w.transient,
        });
    }
    hello.to_string()
}

/// 映像の終わりの本文。
pub fn video_end_json(stream: u32) -> String {
    serde_json::json!({ "stream": stream }).to_string()
}

/// 暗くする設定の本文。
pub fn dim_json(on: bool) -> String {
    serde_json::json!({ "on": on }).to_string()
}

/// `on` が真偽値の JSON オブジェクトだけを受ける。
pub fn parse_dim(body: &[u8]) -> Option<bool> {
    serde_json::from_slice::<serde_json::Value>(body)
        .ok()?
        .get("on")?
        .as_bool()
}

/// マイクの本文。`indicator` は印を出す板の番号。
pub fn mic_json(on: bool, indicator: &[u32]) -> String {
    serde_json::json!({ "on": on, "indicator": indicator }).to_string()
}

/// 種別 1 のフレーム全体。本文の先頭に番号が付く。
pub fn video_frame(stream: u32, data: &[u8]) -> Vec<u8> {
    let mut out = Vec::with_capacity(9 + data.len());
    out.extend_from_slice(&((data.len() + 4) as u32).to_be_bytes());
    out.push(VIDEO);
    out.extend_from_slice(&stream.to_be_bytes());
    out.extend_from_slice(data);
    out
}

pub struct Frame {
    pub data: Vec<u8>,
    pub keyframe: bool,
}

/// 送信待ちから取り出した 1 件。
pub enum Outgoing {
    /// 種別と本文。
    Control(u8, Vec<u8>),
    Audio(Vec<u8>),
    /// 映像の番号とフレーム。
    Video(u32, Frame),
}

/// 映像 1 本ぶんの待ち。
struct VideoQueue {
    frames: VecDeque<Frame>,
    waiting_keyframe: bool,
    needs_keyframe: bool,
}

impl VideoQueue {
    fn new() -> Self {
        VideoQueue {
            frames: VecDeque::new(),
            waiting_keyframe: true,
            needs_keyframe: false,
        }
    }

    fn push(&mut self, f: Frame) {
        if f.keyframe {
            self.waiting_keyframe = false;
        } else if self.waiting_keyframe {
            return;
        }
        if self.frames.len() >= QUEUE_LIMIT {
            self.frames.clear();
            if !f.keyframe {
                self.waiting_keyframe = true;
                self.needs_keyframe = true;
                return;
            }
        }
        self.frames.push_back(f);
    }

    fn reset(&mut self) {
        self.frames.clear();
        self.waiting_keyframe = true;
        self.needs_keyframe = true;
    }
}

/// 視聴者ごとの送信待ち。P フレームだけが欠けた列を渡さないよう、映像ごとに、捨てたらキーフレームまで待つ。
pub struct SendQueue {
    videos: BTreeMap<u32, VideoQueue>,
    /// 次に映像を取り出すときに、ここ以降の番号から探す。番号を順に回して、1 本が帯域を占めないようにする。
    next_video: u32,
    audio: VecDeque<Vec<u8>>,
    control: VecDeque<(u8, Vec<u8>)>,
}

impl SendQueue {
    pub fn new() -> Self {
        SendQueue {
            videos: BTreeMap::new(),
            next_video: 0,
            audio: VecDeque::new(),
            control: VecDeque::new(),
        }
    }

    pub fn push(&mut self, stream: u32, f: Frame) {
        self.videos
            .entry(stream)
            .or_insert_with(VideoQueue::new)
            .push(f);
    }

    pub fn push_audio(&mut self, frame: Vec<u8>) {
        if self.audio.len() >= AUDIO_QUEUE_LIMIT {
            self.audio.pop_front();
        }
        self.audio.push_back(frame);
    }

    /// 状態の通知は音と映像より先に、積んだ順に出す。溜まっても捨てない（数が増えるのは状態が変わったときだけ）。
    pub fn push_control(&mut self, kind: u8, body: Vec<u8>) {
        self.control.push_back((kind, body));
    }

    /// その番号の映像を切り替える前に呼ぶ。古い映像を捨て、次のキーフレームから出し直す。
    pub fn reset_video(&mut self, stream: u32) {
        self.videos
            .entry(stream)
            .or_insert_with(VideoQueue::new)
            .reset();
    }

    /// その番号の映像を、待ちごと手放す。
    pub fn remove_video(&mut self, stream: u32) {
        self.videos.remove(&stream);
    }

    /// 制御 → 音 → 映像の順。音は映像より先に出す。
    pub fn pop(&mut self) -> Option<Outgoing> {
        if let Some((kind, body)) = self.control.pop_front() {
            return Some(Outgoing::Control(kind, body));
        }
        if let Some(a) = self.audio.pop_front() {
            return Some(Outgoing::Audio(a));
        }
        let ready = |(_, q): &(&u32, &VideoQueue)| !q.frames.is_empty();
        let stream = self
            .videos
            .range(self.next_video..)
            .chain(self.videos.range(..self.next_video))
            .find(ready)
            .map(|(s, _)| *s)?;
        self.next_video = stream.saturating_add(1);
        let frame = self.videos.get_mut(&stream)?.frames.pop_front()?;
        Some(Outgoing::Video(stream, frame))
    }

    /// 読んだら下ろす。キーフレームを求め直す番号の一覧。
    pub fn take_needs_keyframe(&mut self) -> Vec<u32> {
        self.videos
            .iter_mut()
            .filter_map(|(s, q)| std::mem::take(&mut q.needs_keyframe).then_some(*s))
            .collect()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn video(o: Option<Outgoing>) -> Option<Frame> {
        match o {
            Some(Outgoing::Video(_, f)) => Some(f),
            _ => None,
        }
    }

    fn video_of(o: Option<Outgoing>) -> Option<(u32, Frame)> {
        match o {
            Some(Outgoing::Video(s, f)) => Some((s, f)),
            _ => None,
        }
    }

    fn f(keyframe: bool) -> Frame {
        Frame {
            data: vec![keyframe as u8],
            keyframe,
        }
    }

    #[test]
    fn dim_body() {
        assert_eq!(dim_json(true), r#"{"on":true}"#);
        assert_eq!(parse_dim(br#"{"on":true}"#), Some(true));
        assert_eq!(parse_dim(br#"{"on":false}"#), Some(false));
        assert_eq!(parse_dim(b"{}"), None);
        assert_eq!(parse_dim(br#"{"on":1}"#), None);
        assert_eq!(parse_dim(b"on"), None);
    }

    #[test]
    fn frame_layout() {
        assert_eq!(frame(VIDEO, &[9, 8]), vec![0, 0, 0, 2, 1, 9, 8]);
        assert_eq!(
            video_frame(0x0102_0304, &[9, 8]),
            vec![0, 0, 0, 6, 1, 1, 2, 3, 4, 9, 8]
        );
        assert_eq!(frame(KEEPALIVE, &[]), vec![0, 0, 0, 0, 2]);
    }

    #[test]
    fn annexb_converts_and_prepends_parameter_sets() {
        let avcc = [0, 0, 0, 2, 0xAA, 0xBB, 0, 0, 0, 1, 0xCC];
        let out = avcc_to_annexb(&avcc, 4, &[&[0x67, 1], &[0x68, 2]]).unwrap();
        assert_eq!(
            out,
            [0, 0, 0, 1, 0x67, 1, 0, 0, 0, 1, 0x68, 2, 0, 0, 0, 1, 0xAA, 0xBB, 0, 0, 0, 1, 0xCC]
        );
        assert_eq!(
            avcc_to_annexb(&[0, 3, 7, 8, 9], 2, &[]).unwrap(),
            [0, 0, 0, 1, 7, 8, 9]
        );
    }

    #[test]
    fn annexb_rejects_truncated_or_bad_length_size() {
        assert_eq!(avcc_to_annexb(&[0, 0, 0, 5, 1, 2], 4, &[]), Err(Truncated));
        assert_eq!(avcc_to_annexb(&[0, 0], 4, &[]), Err(Truncated));
        assert_eq!(avcc_to_annexb(&[0, 0, 0, 1, 1], 0, &[]), Err(Truncated));
        assert_eq!(avcc_to_annexb(&[0, 0, 0, 1, 1], 5, &[]), Err(Truncated));
    }

    #[test]
    fn fit_size_never_upscales_and_keeps_limits() {
        assert_eq!(fit_size(1280.0, 720.0, 1.0), (1280, 720));
        assert_eq!(fit_size(1281.0, 721.0, 1.0), (1280, 720));
        assert_eq!(fit_size(1800.0, 1068.0, 1.0), (1792, 1056));
        assert_eq!(fit_size(1.0, 1.0, 1.0), (16, 16));
        assert_eq!(fit_size(0.0, -1.0, 1.0), (16, 16));
        for (w, h) in [
            (3840.0, 4260.0),
            (7680.0, 4320.0),
            (5120.0, 1440.0),
            (3456.0, 2234.0),
            (100_000.0, 10.0),
        ] {
            let (a, b) = fit_size(w, h, 1.0);
            assert!(
                f64::from(a) * f64::from(b) <= MAX_WINDOW_POINTS.0 * MAX_WINDOW_POINTS.1,
                "{w}x{h}"
            );
            assert!(a % 16 == 0 && b % 16 == 0 && a >= 16 && b >= 16, "{w}x{h}");
            assert!(a <= 4096 && b <= 4096, "{w}x{h}");
            let ratio = (w / h) / (a as f64 / b as f64);
            if w.min(h) > 1000.0 {
                assert!((0.98..1.02).contains(&ratio), "{w}x{h}");
            }
        }
    }

    #[test]
    fn fit_size_keeps_a_pixel_per_point() {
        // 上限に収まるウインドウは、倍率のとおりに取る
        assert_eq!(fit_size(960.0, 600.0, 2.0), (1920, 1200));
        // 2 倍で上限を超えたら、上限まで縮める
        assert_eq!(fit_size(1280.0, 800.0, 2.0), (1920, 1200));
        // 広いウインドウは、上限を超えても 1 ポイントあたり 1 画素を残す
        assert_eq!(fit_size(3200.0, 1792.0, 1.0), (3200, 1792));
        assert_eq!(fit_size(3200.0, 2128.0, 1.0), (3200, 2128));
        assert_eq!(fit_size(2000.0, 1296.0, 2.0), (2000, 1296));
        // 種別 16 で頼める大きさより広いものと、一辺が長すぎるものは縮める
        let (a, b) = fit_size(3840.0, 2160.0, 1.0);
        assert!(f64::from(a) * f64::from(b) <= MAX_WINDOW_POINTS.0 * MAX_WINDOW_POINTS.1);
        assert_eq!(fit_size(5120.0, 1280.0, 1.0), (4096, 1024));
    }

    #[test]
    fn bitrate_grows_only_above_the_pixel_limit() {
        let full = |w: u64, h: u64| View::Full.bitrate(w * h);
        assert_eq!(full(1280, 800), BITRATE);
        assert_eq!(full(1920, 1200), BITRATE);
        assert!(full(3200, 2128) > 2 * BITRATE && full(3200, 2128) < 3 * BITRATE);
    }

    #[test]
    fn less_visible_views_get_lower_rates() {
        assert_eq!(View::default(), View::Full);
        assert!(View::Hidden < View::Edge && View::Edge < View::Full);
        let rates = |v: View| (v.fps(), v.bitrate(MAX_PIXELS));
        let (hidden, edge, full) = (rates(View::Hidden), rates(View::Edge), rates(View::Full));
        assert!(hidden.0 < edge.0 && edge.0 < full.0);
        assert!(hidden.1 < edge.1 && edge.1 < full.1);
        assert!(hidden.0 > 0);
    }

    #[test]
    fn parse_view_cases() {
        let ok = |b: &str| parse_view(b.as_bytes());
        assert_eq!(
            ok(r#"{"stream":1,"view":"hidden"}"#),
            Some((1, View::Hidden))
        );
        assert_eq!(ok(r#"{"stream":2,"view":"edge"}"#), Some((2, View::Edge)));
        assert_eq!(ok(r#"{"stream":3,"view":"full"}"#), Some((3, View::Full)));
        assert_eq!(ok(r#"{"stream":1,"view":"huge"}"#), None);
        assert_eq!(ok(r#"{"stream":1,"view":2}"#), None);
        assert_eq!(ok(r#"{"stream":1}"#), None);
        assert_eq!(ok(r#"{"view":"full"}"#), None);
        assert_eq!(ok("full"), None);
    }

    #[test]
    fn queue_starts_at_a_keyframe() {
        let mut q = SendQueue::new();
        q.push(1, f(false));
        assert!(q.pop().is_none());
        q.push(1, f(true));
        q.push(1, f(false));
        assert!(video(q.pop()).unwrap().keyframe);
        assert!(!video(q.pop()).unwrap().keyframe);
    }

    #[test]
    fn overflow_drops_until_next_keyframe() {
        let mut q = SendQueue::new();
        q.push(1, f(true));
        for _ in 0..QUEUE_LIMIT - 1 {
            q.push(1, f(false));
        }
        assert!(q.take_needs_keyframe().is_empty());
        q.push(1, f(false));
        assert!(q.pop().is_none());
        assert_eq!(q.take_needs_keyframe(), [1]);
        assert!(q.take_needs_keyframe().is_empty());
        q.push(1, f(false));
        assert!(q.pop().is_none());
        q.push(1, f(true));
        q.push(1, f(false));
        assert!(video(q.pop()).unwrap().keyframe);
        assert!(!video(q.pop()).unwrap().keyframe);
    }

    #[test]
    fn overflow_keeps_an_incoming_keyframe() {
        let mut q = SendQueue::new();
        q.push(1, f(true));
        for _ in 0..QUEUE_LIMIT - 1 {
            q.push(1, f(false));
        }
        q.push(1, f(true));
        assert!(q.take_needs_keyframe().is_empty());
        assert!(video(q.pop()).unwrap().keyframe);
        assert!(q.pop().is_none());
    }

    #[test]
    fn audio_goes_out_before_video() {
        let mut q = SendQueue::new();
        q.push(1, f(true));
        q.push_audio(vec![1]);
        q.push_audio(vec![2]);
        assert!(matches!(q.pop(), Some(Outgoing::Audio(a)) if a == [1]));
        assert!(matches!(q.pop(), Some(Outgoing::Audio(a)) if a == [2]));
        assert!(video(q.pop()).unwrap().keyframe);
        assert!(q.pop().is_none());
    }

    #[test]
    fn audio_overflow_drops_the_oldest_and_leaves_video_alone() {
        let mut q = SendQueue::new();
        q.push(1, f(true));
        for i in 0..AUDIO_QUEUE_LIMIT as u8 + 3 {
            q.push_audio(vec![i]);
        }
        assert!(q.take_needs_keyframe().is_empty());
        for i in 3..AUDIO_QUEUE_LIMIT as u8 + 3 {
            assert!(matches!(q.pop(), Some(Outgoing::Audio(a)) if a == [i]));
        }
        assert!(video(q.pop()).unwrap().keyframe);
    }

    #[test]
    fn control_goes_out_first_in_order() {
        let mut q = SendQueue::new();
        q.push(1, f(true));
        q.push_audio(vec![1]);
        q.push_control(MIC, vec![9]);
        q.push_control(HELLO, vec![8]);
        assert!(matches!(q.pop(), Some(Outgoing::Control(MIC, m)) if m == [9]));
        assert!(matches!(q.pop(), Some(Outgoing::Control(HELLO, m)) if m == [8]));
        assert!(matches!(q.pop(), Some(Outgoing::Audio(_))));
        assert!(video(q.pop()).unwrap().keyframe);
    }

    #[test]
    fn reset_video_drops_frames_and_waits_for_a_keyframe() {
        let mut q = SendQueue::new();
        q.push(1, f(true));
        q.push(1, f(false));
        q.reset_video(1);
        assert!(q.pop().is_none());
        assert_eq!(q.take_needs_keyframe(), [1]);
        assert!(q.take_needs_keyframe().is_empty());
        q.push(1, f(false));
        assert!(q.pop().is_none());
        q.push(1, f(true));
        assert!(video(q.pop()).unwrap().keyframe);
    }

    #[test]
    fn resize_needs_two_equal_polls_that_differ_from_current() {
        let cur = (1280, 720);
        let new = (800, 600);
        assert!(!resize_due(cur, None, new));
        assert!(!resize_due(cur, Some((900, 600)), new));
        assert!(resize_due(cur, Some(new), new));
        assert!(!resize_due(cur, Some(cur), cur));
    }

    fn read_all(r: &mut FrameReader, chunks: &[&[u8]]) -> Vec<(u8, Vec<u8>)> {
        let mut got = Vec::new();
        for c in chunks {
            r.push(c, |k, b| got.push((k, b.to_vec()))).unwrap();
        }
        got
    }

    #[test]
    fn reader_joins_frames_split_anywhere() {
        let mut bytes = frame(MIC_AUDIO, &[1, 2, 3]);
        bytes.extend(frame(KEEPALIVE, &[]));
        bytes.extend(frame(MIC_AUDIO, &[4]));
        for step in 1..bytes.len() {
            let mut r = FrameReader::default();
            let chunks: Vec<&[u8]> = bytes.chunks(step).collect();
            let got = read_all(&mut r, &chunks);
            assert_eq!(
                got,
                [
                    (MIC_AUDIO, vec![1, 2, 3]),
                    (KEEPALIVE, vec![]),
                    (MIC_AUDIO, vec![4])
                ],
                "step {step}"
            );
        }
    }

    #[test]
    fn reader_keeps_a_partial_frame_for_the_next_push() {
        let mut r = FrameReader::default();
        assert!(read_all(&mut r, &[&[0, 0, 0, 2, 5, 7]]).is_empty());
        assert_eq!(read_all(&mut r, &[&[8]]), [(5, vec![7, 8])]);
    }

    #[test]
    fn reader_rejects_an_oversized_body_without_waiting_for_it() {
        let mut r = FrameReader::default();
        let len = (MAX_INCOMING_BODY as u32 + 1).to_be_bytes();
        let head = [len[0], len[1], len[2], len[3], 5];
        assert_eq!(r.push(&head, |_, _| {}), Err(BodyTooLarge));
        let mut ok = FrameReader::default();
        let max = frame(5, &vec![0; MAX_INCOMING_BODY]);
        assert_eq!(read_all(&mut ok, &[&max]).len(), 1);
    }

    #[test]
    fn reader_passes_unknown_kinds_through() {
        let mut r = FrameReader::default();
        assert_eq!(read_all(&mut r, &[&frame(99, &[1])]), [(99, vec![1])]);
    }

    #[test]
    fn window_size_is_validated_and_clamped() {
        let p = |s: &str| parse_window_size(s.as_bytes());
        assert_eq!(
            p(r#"{"stream":2,"width":800,"height":600.5}"#),
            Some((2, (800.0, 600.5)))
        );
        assert_eq!(
            p(r#"{"stream":1,"width":99999,"height":99999}"#),
            Some((1, (3200.0, 2130.0)))
        );
        assert_eq!(p(r#"{"width":800,"height":600}"#), None);
        assert_eq!(p(r#"{"stream":"1","width":800,"height":600}"#), None);
        assert_eq!(p(r#"{"stream":-1,"width":800,"height":600}"#), None);
        assert_eq!(p(r#"{"stream":1.5,"width":800,"height":600}"#), None);
        assert_eq!(p(r#"{"stream":4294967296,"width":800,"height":600}"#), None);
        assert_eq!(p(r#"{"stream":1,"width":0,"height":600}"#), None);
        assert_eq!(p(r#"{"stream":1,"width":800,"height":-1}"#), None);
        assert_eq!(p(r#"{"stream":1,"width":"800","height":600}"#), None);
        assert_eq!(p(r#"{"stream":1,"width":null,"height":600}"#), None);
        assert_eq!(p(r#"{"stream":1,"width":800}"#), None);
        assert_eq!(p(r#"{"stream":1,"width":NaN,"height":600}"#), None);
        assert_eq!(p(r#"{"stream":1,"width":1e999,"height":600}"#), None);
        assert_eq!(p("not json"), None);
        assert_eq!(p("[800,600]"), None);
    }

    #[test]
    fn share_windows_accepts_one_or_many() {
        use ShareRequest::Windows;
        let p = |s: &str| parse_share(s.as_bytes());
        assert_eq!(p(r#"{"window":7}"#), Some(Windows(vec![7])));
        assert_eq!(p(r#"{"windows":[3,1,2]}"#), Some(Windows(vec![3, 1, 2])));
        // 両方あれば `windows` を採る
        assert_eq!(
            p(r#"{"window":7,"windows":[1,2]}"#),
            Some(Windows(vec![1, 2]))
        );
        assert_eq!(p(r#"{"window":7,"windows":[]}"#), None);
    }

    #[test]
    fn share_windows_rejects_wrong_types() {
        let p = |s: &str| parse_share(s.as_bytes());
        assert_eq!(p(r#"{"windows":[]}"#), None);
        assert_eq!(p(r#"{"windows":5}"#), None);
        assert_eq!(p(r#"{"windows":[1,"2"]}"#), None);
        assert_eq!(p(r#"{"windows":[1,-2]}"#), None);
        assert_eq!(p(r#"{"windows":[1,2.5]}"#), None);
        assert_eq!(p(r#"{"windows":[4294967296]}"#), None);
        assert_eq!(p(r#"{"window":"7"}"#), None);
        assert_eq!(p(r#"{"window":4294967296}"#), None);
        assert_eq!(p("{}"), None);
        assert_eq!(p("not json"), None);
    }

    #[test]
    fn share_display_comes_after_the_window_keys() {
        let p = |s: &str| parse_share(s.as_bytes());
        assert_eq!(p(r#"{"display":5}"#), Some(ShareRequest::Display(5)));
        assert_eq!(
            p(r#"{"display":5,"window":7}"#),
            Some(ShareRequest::Windows(vec![7]))
        );
        assert_eq!(p(r#"{"display":5,"windows":[]}"#), None);
        assert_eq!(p(r#"{"display":5,"window":"7"}"#), None);
        assert_eq!(p(r#"{"display":"5"}"#), None);
    }

    #[test]
    fn hello_has_window_only_for_window_shares() {
        let plain: serde_json::Value =
            serde_json::from_str(&hello_json(3, 1920, 1200, None)).unwrap();
        assert_eq!(
            plain,
            serde_json::json!({"stream":3,"width":1920,"height":1200})
        );
        let info = WindowInfo {
            id: 42,
            width: 1280,
            height: 800,
            resizable: true,
            held: false,
            app: "Safari".into(),
            title: "a \"quoted\" \\ title".into(),
            standard: false,
            transient: false,
        };
        let hello = hello_json(3, 1920, 1200, Some(&info));
        let v: serde_json::Value = serde_json::from_str(&hello).unwrap();
        assert_eq!(v["window"]["id"], 42);
        assert_eq!(v["window"]["width"], 1280);
        assert_eq!(v["window"]["resizable"], true);
        assert_eq!(v["window"]["held"], false);
        assert_eq!(v["window"]["standard"], false);
        assert_eq!(v["window"]["transient"], false);
        assert_eq!(v["window"]["app"], "Safari");
        assert_eq!(v["window"]["title"], "a \"quoted\" \\ title");
        assert_eq!(v["width"], 1920);
        assert_eq!(v["stream"], 3);
    }

    #[test]
    fn revert_needs_a_stable_difference_beyond_tolerance() {
        let held = (800.0, 600.0);
        assert!(!revert_due(held, None, (900.0, 600.0)));
        assert!(!revert_due(held, Some((850.0, 600.0)), (900.0, 600.0)));
        assert!(revert_due(held, Some((900.0, 600.0)), (900.0, 600.0)));
        assert!(!revert_due(held, Some((800.5, 600.0)), (800.5, 600.0)));
    }

    #[test]
    fn streams_wait_for_their_own_keyframe() {
        let mut q = SendQueue::new();
        q.push(1, f(true));
        q.push(2, f(false));
        assert_eq!(video_of(q.pop()).unwrap().0, 1);
        assert!(q.pop().is_none());
        q.push(2, f(true));
        assert_eq!(video_of(q.pop()).unwrap().0, 2);
    }

    #[test]
    fn overflow_and_reset_affect_only_their_stream() {
        let mut q = SendQueue::new();
        q.push(1, f(true));
        q.push(2, f(true));
        for _ in 0..QUEUE_LIMIT {
            q.push(1, f(false));
        }
        assert_eq!(q.take_needs_keyframe(), [1]);
        assert_eq!(video_of(q.pop()).unwrap().0, 2);
        assert!(q.pop().is_none());
        q.push(2, f(true));
        q.reset_video(2);
        assert_eq!(q.take_needs_keyframe(), [2]);
        assert!(q.pop().is_none());
        q.push(1, f(true));
        assert_eq!(video_of(q.pop()).unwrap().0, 1);
    }

    #[test]
    fn pop_rotates_through_streams() {
        let mut q = SendQueue::new();
        for s in [1, 2, 3] {
            q.push(s, f(true));
            q.push(s, f(false));
        }
        let order: Vec<u32> = std::iter::from_fn(|| video_of(q.pop()).map(|(s, _)| s)).collect();
        assert_eq!(order, [1, 2, 3, 1, 2, 3]);
        q.push(2, f(true));
        q.push(1, f(true));
        assert_eq!(video_of(q.pop()).unwrap().0, 1);
        assert_eq!(video_of(q.pop()).unwrap().0, 2);
    }

    #[test]
    fn removed_stream_is_forgotten() {
        let mut q = SendQueue::new();
        q.push(1, f(true));
        q.reset_video(1);
        q.remove_video(1);
        assert!(q.pop().is_none());
        assert!(q.take_needs_keyframe().is_empty());
        q.push(1, f(false));
        assert!(q.pop().is_none());
    }

    #[test]
    fn stop_share_body() {
        assert_eq!(parse_stop_share(b""), Some(StopShare::All));
        assert_eq!(
            parse_stop_share(br#"{"stream":7}"#),
            Some(StopShare::One(7))
        );
        assert_eq!(parse_stop_share(b"{}"), None);
        assert_eq!(parse_stop_share(br#"{"stream":"7"}"#), None);
        assert_eq!(parse_stop_share(b"nope"), None);
    }

    #[test]
    fn mic_and_end_bodies() {
        let mic: serde_json::Value = serde_json::from_str(&mic_json(true, &[1, 3])).unwrap();
        assert_eq!(mic, serde_json::json!({"on":true,"indicator":[1,3]}));
        let off: serde_json::Value = serde_json::from_str(&mic_json(false, &[])).unwrap();
        assert_eq!(off, serde_json::json!({"on":false,"indicator":[]}));
        assert_eq!(video_end_json(5), r#"{"stream":5}"#);
    }
}
