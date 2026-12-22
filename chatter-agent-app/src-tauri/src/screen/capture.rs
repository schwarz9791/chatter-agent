//! 画面の取得（ScreenCaptureKit）と H.264 エンコード（VideoToolbox）。
//! ピッカーで選んだ内容の取得に、画面収録の権限は要らない。ウインドウをディスプレイから切り出して映すのは、権限があるときだけ。

use std::collections::HashSet;
use std::ffi::c_void;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::ptr::{null_mut, NonNull};
use std::sync::atomic::{AtomicBool, AtomicU32, AtomicU64, Ordering};
use std::sync::{Arc, Mutex, Weak};
use std::thread;
use std::time::{Duration, Instant};

use block2::RcBlock;
use dispatch2::DispatchQueue;
use objc2::rc::Retained;
use objc2::runtime::ProtocolObject;
use objc2::{define_class, msg_send, AllocAnyThread, DefinedClass, Message};
use objc2_core_foundation::{
    CFBoolean, CFDictionary, CFNumber, CFRetained, CFString, CFType, CGPoint, CGRect, CGSize,
};
use objc2_core_media::{
    kCMTimeInvalid, kCMVideoCodecType_H264, CMClock, CMSampleBuffer, CMTime,
    CMVideoFormatDescriptionGetH264ParameterSetAtIndex,
};
use objc2_core_video::{
    kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange, CVImageBuffer, CVPixelBufferGetHeight,
    CVPixelBufferGetWidth,
};
use objc2_foundation::{NSError, NSObject, NSObjectProtocol};
use objc2_screen_capture_kit::{
    SCContentFilter, SCContentSharingPicker, SCContentSharingPickerConfiguration,
    SCContentSharingPickerMode, SCContentSharingPickerObserver, SCFrameStatus, SCScreenshotManager,
    SCStream, SCStreamConfiguration, SCStreamDelegate, SCStreamErrorCode, SCStreamFrameInfoStatus,
    SCStreamOutput, SCStreamOutputType,
};
use objc2_video_toolbox::{
    kVTCompressionPropertyKey_AllowFrameReordering, kVTCompressionPropertyKey_AverageBitRate,
    kVTCompressionPropertyKey_ExpectedFrameRate,
    kVTCompressionPropertyKey_MaxKeyFrameIntervalDuration, kVTCompressionPropertyKey_ProfileLevel,
    kVTCompressionPropertyKey_RealTime, kVTEncodeFrameOptionKey_ForceKeyFrame,
    kVTProfileLevel_H264_Main_AutoLevel, VTCompressionSession, VTEncodeInfoFlags,
    VTSessionSetProperty,
};

use super::control::{Rect, Target};
use super::crop::{self, Crop, Placement, Tracker};
use super::wire::{self, Frame};
use super::Hub;
use crate::server::lock;

/// 窓の大きさを見直す間隔。
const RESIZE_POLL: Duration = Duration::from_millis(500);

/// フィルターの作り直しに失敗したとき、次に試すまでの間隔。
const FILTER_RETRY: Duration = Duration::from_secs(5);

/// ログは英語だけにするので、OS の言語で返る説明文は使わない。
fn describe(error: &NSError) -> String {
    format!("{} {}", error.domain(), error.code())
}

/// 取得とエンコードのスレッドを跨いで持つ Objective-C / CF のオブジェクト。
pub(super) struct Unsync<T>(pub(super) T);
unsafe impl<T> Send for Unsync<T> {}
unsafe impl<T> Sync for Unsync<T> {}

struct Ivars {
    inner: Arc<Inner>,
    /// この世代のストリームのものだけを受ける。選び直しで止めた古いストリームの残りを捨てる。
    generation: u64,
}

define_class!(
    #[unsafe(super(NSObject))]
    #[ivars = Ivars]
    struct Handler;

    unsafe impl NSObjectProtocol for Handler {}

    unsafe impl SCStreamOutput for Handler {
        #[unsafe(method(stream:didOutputSampleBuffer:ofType:))]
        fn did_output(
            &self,
            _stream: &SCStream,
            buffer: &CMSampleBuffer,
            kind: SCStreamOutputType,
        ) {
            if kind != SCStreamOutputType::Screen {
                return;
            }
            let iv = self.ivars();
            let _ = catch_unwind(AssertUnwindSafe(|| iv.inner.sample(iv.generation, buffer)));
        }
    }

    unsafe impl SCStreamDelegate for Handler {
        #[unsafe(method(stream:didStopWithError:))]
        fn did_stop(&self, _stream: &SCStream, error: &NSError) {
            let iv = self.ivars();
            if iv.generation != iv.inner.generation.load(Ordering::SeqCst) {
                return;
            }
            // 利用者の操作（メニューから止めた・共有中のウインドウを閉じた）は警告しない
            let user = [
                SCStreamErrorCode::UserStopped.0,
                SCStreamErrorCode::NoCaptureSource.0,
            ]
            .contains(&error.code());
            let reason = (!user).then(|| format!("stream stopped: {}", describe(error)));
            let _ = catch_unwind(AssertUnwindSafe(|| iv.inner.ended(reason)));
        }
    }
);

impl Handler {
    fn new(inner: Arc<Inner>, generation: u64) -> Retained<Self> {
        let this = Self::alloc().set_ivars(Ivars { inner, generation });
        unsafe { msg_send![super(this), init] }
    }
}

struct PickerIvars {
    hub: Weak<Hub>,
}

define_class!(
    #[unsafe(super(NSObject))]
    #[ivars = PickerIvars]
    struct PickerObserver;

    unsafe impl NSObjectProtocol for PickerObserver {}

    unsafe impl SCContentSharingPickerObserver for PickerObserver {
        #[unsafe(method(contentSharingPicker:didCancelForStream:))]
        fn did_cancel(&self, _picker: &SCContentSharingPicker, stream: Option<&SCStream>) {
            if let Some(hub) = self.ivars().hub.upgrade() {
                let _ = catch_unwind(AssertUnwindSafe(|| hub.picker_cancelled(stream)));
            }
        }

        #[unsafe(method(contentSharingPicker:didUpdateWithFilter:forStream:))]
        fn did_update(
            &self,
            _picker: &SCContentSharingPicker,
            filter: &SCContentFilter,
            stream: Option<&SCStream>,
        ) {
            if let Some(hub) = self.ivars().hub.upgrade() {
                let _ = catch_unwind(AssertUnwindSafe(|| hub.picker_updated(filter, stream)));
            }
        }

        #[unsafe(method(contentSharingPickerStartDidFailWithError:))]
        fn start_failed(&self, error: &NSError) {
            let msg = describe(error);
            if let Some(hub) = self.ivars().hub.upgrade() {
                let _ = catch_unwind(AssertUnwindSafe(|| hub.picker_failed(&msg)));
            }
        }
    }
);

/// システムのピッカーの見張り。共有がある間だけ有効にし、macOS の共有の項目から足された内容も受ける。
pub(super) struct Picker {
    observer: Unsync<Retained<PickerObserver>>,
    active: Mutex<bool>,
}

impl Picker {
    pub(super) fn new(hub: Weak<Hub>) -> Self {
        let this = PickerObserver::alloc().set_ivars(PickerIvars { hub });
        let observer: Retained<PickerObserver> = unsafe { msg_send![super(this), init] };
        Picker {
            observer: Unsync(observer),
            active: Mutex::new(false),
        }
    }

    /// `want` の結果に有効・無効を合わせる。判断と切り替えの投げ込みを同じ鍵の中で行い、最後の状態が残るようにする。
    pub(super) fn sync(&self, app: &tauri::AppHandle, want: impl FnOnce() -> bool) {
        let mut active = lock(&self.active);
        let want = want();
        if *active == want {
            return;
        }
        *active = want;
        let observer = Unsync(self.observer.0.clone());
        let _ = app.run_on_main_thread(move || unsafe {
            let observer = observer;
            let picker = SCContentSharingPicker::sharedPicker();
            if want {
                let config = SCContentSharingPickerConfiguration::new();
                config.setAllowedPickerModes(
                    SCContentSharingPickerMode::SingleWindow
                        | SCContentSharingPickerMode::SingleDisplay,
                );
                // macOS の共有の項目に「ウインドウを追加…」を出すかはこの値で決まる
                config.setAllowsChangingSelectedContent(true);
                picker.setDefaultConfiguration(&config);
                picker.addObserver(ProtocolObject::from_ref(&*observer.0));
                picker.setActive(true);
            } else {
                picker.removeObserver(ProtocolObject::from_ref(&*observer.0));
                picker.setActive(false);
            }
        });
    }
}

/// 出力コールバックの refcon。どの映像のフレームかを持つ。
struct Refcon {
    hub: Arc<Hub>,
    stream: u32,
}

struct Encoder {
    session: CFRetained<VTCompressionSession>,
    /// コールバックの refcon。`session` を無効にした後の `Drop` で手放す。
    refcon: *mut Refcon,
    width: usize,
    height: usize,
}

unsafe impl Send for Encoder {}

impl Encoder {
    fn new(
        hub: &Arc<Hub>,
        stream: u32,
        width: u32,
        height: u32,
        view: wire::View,
    ) -> Result<Self, String> {
        let refcon = Box::into_raw(Box::new(Refcon {
            hub: hub.clone(),
            stream,
        }));
        let mut out: *mut VTCompressionSession = null_mut();
        let status = unsafe {
            VTCompressionSession::create(
                None,
                width as i32,
                height as i32,
                kCMVideoCodecType_H264,
                None,
                None,
                None,
                Some(vt_output),
                refcon as *mut c_void,
                NonNull::from(&mut out),
            )
        };
        let Some(raw) = NonNull::new(out).filter(|_| status == 0) else {
            drop(unsafe { Box::from_raw(refcon) });
            return Err(format!("VTCompressionSessionCreate failed ({status})"));
        };
        let enc = Encoder {
            session: unsafe { CFRetained::from_raw(raw) },
            refcon,
            width: width as usize,
            height: height as usize,
        };
        enc.configure(view)?;
        Ok(enc)
    }

    fn set(&self, key: &CFString, value: &CFType) -> Result<(), String> {
        let status = unsafe { VTSessionSetProperty(self.session.as_ref(), key, Some(value)) };
        if status == 0 {
            Ok(())
        } else {
            Err(format!("VTSessionSetProperty failed ({status})"))
        }
    }

    /// 見え方に応じた平均ビットレートと想定フレームレート。動いているエンコーダーにも掛け直せる。
    fn set_rates(&self, view: wire::View) -> Result<(), String> {
        let (fps, bitrate) = (view.fps(), view.bitrate((self.width * self.height) as u64));
        unsafe {
            self.set(
                kVTCompressionPropertyKey_AverageBitRate,
                &CFNumber::new_i32(bitrate),
            )?;
            self.set(
                kVTCompressionPropertyKey_ExpectedFrameRate,
                &CFNumber::new_i32(fps),
            )
        }
    }

    fn configure(&self, view: wire::View) -> Result<(), String> {
        unsafe {
            self.set(kVTCompressionPropertyKey_RealTime, CFBoolean::new(true))?;
            self.set(
                kVTCompressionPropertyKey_AllowFrameReordering,
                CFBoolean::new(false),
            )?;
            self.set(
                kVTCompressionPropertyKey_ProfileLevel,
                kVTProfileLevel_H264_Main_AutoLevel,
            )?;
            self.set_rates(view)?;
            self.set(
                kVTCompressionPropertyKey_MaxKeyFrameIntervalDuration,
                &CFNumber::new_f64(wire::KEYFRAME_INTERVAL_SECS),
            )?;
            let status = self.session.prepare_to_encode_frames();
            if status != 0 {
                return Err(format!("prepare failed ({status})"));
            }
        }
        Ok(())
    }

    /// 渡したら `true`。大きさが違う画は捨てる。
    fn encode(&self, image: &CVImageBuffer, force_key: bool) -> bool {
        if CVPixelBufferGetWidth(image) != self.width
            || CVPixelBufferGetHeight(image) != self.height
        {
            return false;
        }
        let props = force_key.then(|| unsafe {
            CFDictionary::<CFString, CFBoolean>::from_slices(
                &[kVTEncodeFrameOptionKey_ForceKeyFrame],
                &[CFBoolean::new(true)],
            )
        });
        unsafe {
            // 再エンコードでも単調に増えるよう、時刻はホストの時計から取る。
            let pts = CMClock::host_time_clock().time();
            let mut flags = VTEncodeInfoFlags(0);
            let status = self.session.encode_frame(
                image,
                pts,
                kCMTimeInvalid,
                props.as_ref().map(|p| p.as_opaque()),
                null_mut(),
                &mut flags,
            );
            if status != 0 {
                if let Some(refcon) = self.refcon.as_ref() {
                    refcon.hub.encode_failed(status);
                }
            }
        }
        true
    }
}

impl Drop for Encoder {
    fn drop(&mut self) {
        unsafe {
            self.session.complete_frames(kCMTimeInvalid);
            self.session.invalidate();
            // `invalidate` の後は出力コールバックが呼ばれないので、refcon を手放してよい
            drop(Box::from_raw(self.refcon));
        }
    }
}

/// VideoToolbox のスレッドから呼ばれる。触るのは視聴者側の鍵だけで、エンコーダの鍵は取らない。
unsafe extern "C-unwind" fn vt_output(
    refcon: *mut c_void,
    _source: *mut c_void,
    status: i32,
    _flags: VTEncodeInfoFlags,
    sample: *mut CMSampleBuffer,
) {
    let _ = catch_unwind(AssertUnwindSafe(|| {
        let (Some(Refcon { hub, stream }), Some(sample)) =
            (unsafe { (refcon as *const Refcon).as_ref() }, unsafe {
                sample.as_ref()
            })
        else {
            return;
        };
        if status != 0 {
            hub.encode_failed(status);
            return;
        }
        match annexb_of(sample) {
            Some(frame) => hub.push_frame(*stream, frame),
            None => hub.log("Dropped an encoded frame that could not be converted"),
        }
    }));
}

fn annexb_of(sample: &CMSampleBuffer) -> Option<Frame> {
    unsafe {
        let keyframe = match sample.sample_attachments_array(false) {
            Some(arr) if arr.count() > 0 => {
                let dict = (arr.value_at_index(0) as *const CFDictionary).as_ref()?;
                !dict.contains_ptr_key(
                    objc2_core_media::kCMSampleAttachmentKey_NotSync as *const CFString
                        as *const c_void,
                )
            }
            _ => true,
        };

        let desc = sample.format_description()?;
        let mut sets: Vec<&[u8]> = Vec::new();
        let mut nal_len: i32 = 0;
        if keyframe {
            let mut index = 0;
            loop {
                let (mut ptr, mut size, mut count) = (std::ptr::null(), 0usize, 0usize);
                let status = CMVideoFormatDescriptionGetH264ParameterSetAtIndex(
                    &desc,
                    index,
                    &mut ptr,
                    &mut size,
                    &mut count,
                    &mut nal_len,
                );
                if status != 0 || ptr.is_null() {
                    return None;
                }
                sets.push(std::slice::from_raw_parts(ptr, size));
                index += 1;
                if index >= count {
                    break;
                }
            }
        } else {
            let (mut ptr, mut size, mut count) = (std::ptr::null(), 0usize, 0usize);
            if CMVideoFormatDescriptionGetH264ParameterSetAtIndex(
                &desc,
                0,
                &mut ptr,
                &mut size,
                &mut count,
                &mut nal_len,
            ) != 0
            {
                return None;
            }
        }

        let block = sample.data_buffer()?;
        let (mut at_offset, mut total) = (0usize, 0usize);
        let mut data: *mut std::ffi::c_char = null_mut();
        if block.data_pointer(0, &mut at_offset, &mut total, &mut data) != 0
            || data.is_null()
            || at_offset != total
        {
            return None;
        }
        let bytes = std::slice::from_raw_parts(data as *const u8, total);
        let data = wire::avcc_to_annexb(bytes, usize::try_from(nal_len).ok()?, &sets).ok()?;
        Some(Frame { data, keyframe })
    }
}

#[derive(Default)]
struct Objects {
    stream: Option<Unsync<Retained<SCStream>>>,
    /// ストリームに今かかっているフィルター。大きさを替えた後の静止画の取得に使う。
    filter: Option<Unsync<Retained<SCContentFilter>>>,
    /// デリゲートと出力は弱参照なので、ストリームの間はここで生かす。
    handler: Option<Unsync<Retained<Handler>>>,
}

pub(crate) struct Inner {
    hub: Arc<Hub>,
    objects: Mutex<Objects>,
    generation: AtomicU64,
    /// 映像の番号。共有として置かれるときに決まり、選び直しでは変わらない。
    stream: AtomicU32,
    encoder: Mutex<Option<Encoder>>,
    /// 窓を最小化した間などはフレームが来ないので、最後の1枚を持っておく。
    latest: Mutex<Option<Unsync<CFRetained<CVImageBuffer>>>>,
    force_key: AtomicBool,
    streaming: AtomicBool,
    /// 点から画素への倍率（`f64` のビット列）。選んだ時に決まり、切り出しの間は映すディスプレイが替わるたびに合わせ直す。
    scale: AtomicU64,
    /// Mac のカーソルを映像に描くか。大きさの変更でも設定を作り直すので、ここに持つ。
    cursor: AtomicBool,
    /// 端末が伝えた板の見え方。選び直し・大きさの変更を跨いで残る。
    view: Mutex<wire::View>,
    /// 設定の読み取りから `updateConfiguration` の呼び出しまでを直列化する。
    /// 重なると古い大きさの設定が後から届き、映像が止まる。
    config_order: Mutex<()>,
    /// 窓をディスプレイから切り出して映しているときの、窓とディスプレイの位置。
    crop: Mutex<Option<Placement>>,
    /// 切り出しの間の、窓とフィルターの条件の見張り。これを持ったまま他の鍵を取ってよいが、逆はしない。
    tracker: Mutex<Option<Tracker>>,
    /// 切り出しの間、窓が画面に出ていないか。ディスプレイは映り続けるので、その間のフレームは捨てる。
    hold: AtomicBool,
    /// 窓が見えていた最後の確認の時点の画。見えなくなったときに、黒い画の代わりに戻す。
    shown: Mutex<Option<Unsync<CFRetained<CVImageBuffer>>>>,
    /// 直近の hello を伝えた時刻と、その後の最初のフレームを見たか。診断ログで、hello の後に映像が流れ始めたかを測る。
    /// 大きさを替えた後に、静止画で補う必要がまだあるか（新しい大きさの画が未送出か）の判断にも使う。
    since_hello: Mutex<Option<(Instant, bool)>>,
}

pub struct Capture {
    inner: Arc<Inner>,
    app: tauri::AppHandle,
}

impl Capture {
    pub fn new(app: tauri::AppHandle, hub: Arc<Hub>) -> Self {
        Capture {
            inner: Arc::new(Inner {
                hub,
                objects: Mutex::new(Objects::default()),
                generation: AtomicU64::new(0),
                stream: AtomicU32::new(0),
                encoder: Mutex::new(None),
                latest: Mutex::new(None),
                force_key: AtomicBool::new(false),
                streaming: AtomicBool::new(false),
                scale: AtomicU64::new(1f64.to_bits()),
                cursor: AtomicBool::new(true),
                view: Mutex::new(wire::View::default()),
                config_order: Mutex::new(()),
                crop: Mutex::new(None),
                tracker: Mutex::new(None),
                hold: AtomicBool::new(false),
                shown: Mutex::new(None),
                since_hello: Mutex::new(None),
            }),
            app,
        }
    }

    /// この取得が、`inner` を持つものか。
    pub(super) fn owns(&self, inner: &Arc<Inner>) -> bool {
        Arc::ptr_eq(&self.inner, inner)
    }

    /// 共有として置かれるときに、映像の番号を決める。取得を始める前に呼ぶ。
    pub(super) fn set_stream(&self, stream: u32) {
        self.inner.stream.store(stream, Ordering::SeqCst);
    }

    /// 今のストリームの世代。`refit` に渡して、その間に選び直されていたら何もしないようにする。
    pub(super) fn generation(&self) -> u64 {
        self.inner.generation()
    }

    /// ウインドウの大きさ（ポイント）に映像を合わせる。大きさが変わらなくても hello を送る。
    /// `generation` のストリームが続いていなければ何もしない。
    pub(super) fn refit(&self, generation: u64, target: Target, w: f64, h: f64) {
        self.inner.refit(generation, target, w, h);
    }

    /// ピッカーを出す。設定と見張りは、共有がある間 Hub が有効にしている。
    pub fn present(&self) {
        let _ = self.app.run_on_main_thread(|| unsafe {
            SCContentSharingPicker::sharedPicker().present();
        });
    }

    /// ピッカーが返したフィルターで取得を始め直す。
    pub(super) fn picked(&self, filter: &SCContentFilter) {
        self.inner.selected(filter, None, None);
    }

    pub(super) fn picker_cancelled(&self) {
        self.inner.picker_cancelled();
    }

    pub(super) fn fail(&self, reason: String) {
        self.inner.ended(Some(reason));
    }

    /// `stream` が、この取得の今のストリームか。
    pub(super) fn runs(&self, stream: &SCStream) -> bool {
        lock(&self.inner.objects)
            .stream
            .as_ref()
            .is_some_and(|s| std::ptr::eq(&*s.0, stream))
    }

    /// ピッカーを介さず、与えられたフィルターで取得を始める。対象は呼び側が知っているものを渡す。
    pub fn start_with(&self, filter: &SCContentFilter, target: Target) {
        self.inner.selected(filter, Some(target), None);
    }

    /// ディスプレイから窓を切り出すフィルターで、取得を始める。
    pub(super) fn start_crop(&self, filter: &SCContentFilter, target: Target, crop: Crop) {
        self.inner.selected(filter, Some(target), Some(crop));
    }

    pub fn stop(&self) {
        self.inner.stop_stream();
    }

    /// カーソルを映像に描くかを替える。変わらなければ何もしない。取得が無い間は値だけ覚える。
    pub(super) fn set_cursor(&self, on: bool) {
        self.inner.set_cursor(on);
    }

    /// 板の見え方を替える。見える度合いが上がったら、中身の止まった窓でも新しい質で見られるよう最後の1枚を出し直す。
    /// キーフレームは強いない（強いなくても質は戻り、量が少ない）。
    pub(super) fn set_view(&self, view: wire::View) {
        let previous = std::mem::replace(&mut *lock(&self.inner.view), view);
        if previous == view {
            return;
        }
        self.inner.apply_rates();
        self.inner.update_stream(self.inner.generation(), false);
        if view > previous {
            self.resend_latest();
        }
    }

    /// 視聴者が付いたとき、フレームが来ない間でも最初のキーフレームを出す。
    pub fn request_keyframe(&self) {
        self.inner.force_key.store(true, Ordering::SeqCst);
        self.resend_latest();
    }

    /// フレームが来ない間も今のレートの質で見せるため、最後の1枚をもう一度エンコードする。
    fn resend_latest(&self) {
        let held = lock(&self.inner.latest)
            .as_ref()
            .map(|b| Unsync(b.0.clone()));
        if let Some(Unsync(image)) = held {
            self.inner.encode(&image);
        }
    }
}

impl Inner {
    fn view(&self) -> wire::View {
        *lock(&self.view)
    }

    /// 動いているエンコーダーへ今の段のレートを掛け直す。失敗しても共有は続ける。
    fn apply_rates(&self) {
        let view = self.view();
        let result = lock(&self.encoder).as_ref().map(|e| e.set_rates(view));
        if let Some(Err(e)) = result {
            self.hub
                .log(&format!("Failed to update encoder rates: {e}"));
        }
    }

    fn encode(&self, image: &CVImageBuffer) {
        let encoded = {
            let guard = lock(&self.encoder);
            match guard.as_ref() {
                Some(enc) => {
                    // 渡せなかった画に、キーフレームの要求を食わせない
                    let force = self.force_key.load(Ordering::SeqCst);
                    let ok = enc.encode(image, force);
                    if ok && force {
                        self.force_key.store(false, Ordering::SeqCst);
                    }
                    ok
                }
                None => false,
            }
        };
        if encoded {
            if let Some((t, _)) = lock(&self.since_hello).take() {
                self.hub.log(&format!(
                    "Capture encoded the first frame since hello: stream {} after {} ms",
                    self.stream(),
                    t.elapsed().as_millis()
                ));
            }
        }
    }

    /// 共有を終える。この取得が今の共有でなければ何もしない。
    fn ended(self: &Arc<Self>, reason: Option<String>) {
        self.hub.capture_ended(self, reason);
    }

    fn picker_cancelled(self: &Arc<Self>) {
        // 選び直しをやめただけなら、映している内容はそのまま。
        if !self.streaming.load(Ordering::SeqCst) {
            self.ended(None);
        }
    }

    fn sample(&self, generation: u64, buffer: &CMSampleBuffer) {
        if generation != self.generation.load(Ordering::SeqCst) {
            return;
        }
        let complete = unsafe {
            buffer
                .sample_attachments_array(false)
                .filter(|a| a.count() > 0)
                .and_then(|a| {
                    (a.value_at_index(0) as *const CFDictionary)
                        .as_ref()
                        .map(|d| {
                            let v = d.value(SCStreamFrameInfoStatus as *const _ as *const c_void)
                                as *const CFNumber;
                            v.as_ref().and_then(|n| n.as_i64())
                                == Some(SCFrameStatus::Complete.0 as i64)
                        })
                })
                .unwrap_or(false)
        };
        if !complete {
            return;
        }
        let Some(image) = (unsafe { buffer.image_buffer() }) else {
            return;
        };
        let first = {
            let mut m = lock(&self.since_hello);
            match m.as_mut() {
                Some((t, logged)) if !*logged => {
                    *logged = true;
                    Some(t.elapsed().as_millis())
                }
                _ => None,
            }
        };
        let held = self.hold.load(Ordering::SeqCst);
        if let Some(ms) = first {
            let note = if held {
                " (held)"
            } else if !self.hub.has_viewer() {
                " (no viewer)"
            } else {
                ""
            };
            self.hub.log(&format!(
                "Capture delivered the first frame since hello: stream {} {}x{} after {} ms{}",
                self.stream(),
                CVPixelBufferGetWidth(&image),
                CVPixelBufferGetHeight(&image),
                ms,
                note
            ));
        }
        if held {
            return;
        }
        *lock(&self.latest) = Some(Unsync(image.clone()));
        if self.hub.has_viewer() {
            self.encode(&image);
        }
    }

    /// 取得とエンコードを止める。ピッカーはそのまま。
    fn stop_stream(&self) {
        self.generation.fetch_add(1, Ordering::SeqCst);
        self.streaming.store(false, Ordering::SeqCst);
        let stream = {
            let mut o = lock(&self.objects);
            o.handler = None;
            o.filter = None;
            o.stream.take()
        };
        if let Some(Unsync(s)) = stream {
            let done = RcBlock::new(|_: *mut NSError| {});
            unsafe { s.stopCaptureWithCompletionHandler(Some(&done)) };
        }
        *lock(&self.encoder) = None;
        *lock(&self.latest) = None;
        *lock(&self.shown) = None;
        *lock(&self.crop) = None;
        self.hold.store(false, Ordering::SeqCst);
        *lock(&self.since_hello) = None;
    }

    fn set_cursor(self: &Arc<Self>, on: bool) {
        if self.cursor.swap(on, Ordering::SeqCst) != on {
            self.update_stream(self.generation(), false);
        }
    }

    /// 今の大きさと設定を、動いているストリームへ反映する。ストリームが無ければ次の `start` が拾う。
    /// `resized` は大きさを替えた呼び出しか。失敗しても映像が続くカーソルだけの更新は、共有を終えない。
    fn update_stream(self: &Arc<Self>, generation: u64, resized: bool) {
        let _order = lock(&self.config_order);
        let Some((w, h)) = self.encoder_size() else {
            return;
        };
        let stream = lock(&self.objects)
            .stream
            .as_ref()
            .map(|s| Unsync(s.0.clone()));
        let Some(Unsync(stream)) = stream else {
            return;
        };
        let crop = *lock(&self.crop);
        let config = stream_config(
            w,
            h,
            self.cursor.load(Ordering::SeqCst),
            self.view(),
            crop.as_ref(),
        );
        let inner = self.clone();
        let done = RcBlock::new(move |err: *mut NSError| {
            if let Some(e) = unsafe { err.as_ref() } {
                // 選び直しで別の stream になっていれば関係ない
                if inner.generation.load(Ordering::SeqCst) != generation {
                    return;
                }
                let message = format!("updateConfiguration failed: {}", describe(e));
                if resized {
                    // 映像が止まったままになるので共有を終える
                    inner.ended(Some(message));
                } else {
                    inner.hub.log(&message);
                }
            } else if resized {
                // 取得は内容が変わったときにしかフレームを送らないので、止まった窓では新しい大きさの画が来ない。静止画で補う
                inner.still(generation);
            }
        });
        unsafe { stream.updateConfiguration_completionHandler(&config, Some(&done)) };
    }

    /// 今の設定で静止画を1枚撮り、hello の後の画がまだ送られていなければ送る。
    fn still(self: &Arc<Self>, generation: u64) {
        if !objc2::available!(macos = 14.0) {
            return;
        }
        let Some((w, h)) = self.encoder_size() else {
            return;
        };
        let crop = *lock(&self.crop);
        let config = stream_config(
            w,
            h,
            self.cursor.load(Ordering::SeqCst),
            self.view(),
            crop.as_ref(),
        );
        let filter = lock(&self.objects)
            .filter
            .as_ref()
            .map(|f| Unsync(f.0.clone()));
        let Some(Unsync(filter)) = filter else {
            return;
        };
        let inner = self.clone();
        let done = RcBlock::new(move |sample: *mut CMSampleBuffer, err: *mut NSError| {
            if inner.generation.load(Ordering::SeqCst) != generation {
                return;
            }
            if let Some(e) = unsafe { err.as_ref() } {
                inner
                    .hub
                    .log(&format!("Still capture failed: {}", describe(e)));
                return;
            }
            if inner.hold.load(Ordering::SeqCst) || lock(&inner.since_hello).is_none() {
                return;
            }
            let Some(image) = (unsafe { sample.as_ref().and_then(|s| s.image_buffer()) }) else {
                return;
            };
            inner.hub.log(&format!(
                "Still captured: stream {} {}x{}",
                inner.stream(),
                CVPixelBufferGetWidth(&image),
                CVPixelBufferGetHeight(&image)
            ));
            *lock(&inner.latest) = Some(Unsync(image.clone()));
            inner.encode(&image);
        });
        unsafe {
            SCScreenshotManager::captureSampleBufferWithFilter_configuration_completionHandler(
                &filter,
                &config,
                Some(&done),
            )
        };
    }

    /// 映像の大きさを、ウインドウの大きさ（ポイント）に合わせる。変わらなければ hello だけ送り直す。
    /// 切り出しているときは、窓の位置も今のものへ読み直す。
    pub(super) fn refit(self: &Arc<Self>, generation: u64, target: Target, w: f64, h: f64) {
        if self.generation() != generation {
            return;
        }
        // 切り出しでは、窓が移った先のディスプレイへフィルターと倍率を合わせてから、大きさを決める
        let cropped = lock(&self.tracker).is_some();
        if cropped {
            if let Target::Window { id, pid } = target {
                if let (Some((Some(rect), true)), siblings, owners) =
                    super::control::window_scan(id, Some(pid))
                {
                    self.follow_crop(generation, rect, &siblings, &owners);
                }
            }
        }
        let fit = wire::fit_window(w, h, self.scale());
        if self.encoder_size().is_some_and(|c| c != fit) {
            self.resize(generation, fit.0, fit.1);
        } else {
            self.hub.hello_again(self.stream());
        }
    }

    fn scale(&self) -> f64 {
        f64::from_bits(self.scale.load(Ordering::SeqCst))
    }

    pub(super) fn generation(&self) -> u64 {
        self.generation.load(Ordering::SeqCst)
    }

    fn stream(&self) -> u32 {
        self.stream.load(Ordering::SeqCst)
    }

    fn encoder_size(&self) -> Option<(u32, u32)> {
        lock(&self.encoder)
            .as_ref()
            .map(|e| (e.width as u32, e.height as u32))
    }

    /// `crop` があるときは、フィルターはディスプレイ全体を指すので、大きさと映っているものは窓から決める。
    fn selected(
        self: &Arc<Self>,
        filter: &SCContentFilter,
        known: Option<Target>,
        crop: Option<Crop>,
    ) {
        self.stop_stream();
        let (size, scale, shared) = unsafe {
            let scale = filter.pointPixelScale() as f64;
            match &crop {
                // マイクの印は窓のアプリで見る。一緒に映す別プロセスは数えない
                Some(c) => (
                    (c.placement.window.w, c.placement.window.h),
                    scale,
                    super::mic::Shared::Apps(HashSet::from([c.tracker.pid])),
                ),
                None => {
                    let rect = filter.contentRect();
                    (
                        (rect.size.width, rect.size.height),
                        scale,
                        super::mic::Shared::of(filter),
                    )
                }
            }
        };
        self.scale.store(scale.to_bits(), Ordering::SeqCst);
        let target = known.unwrap_or_else(|| Target::of(filter));
        let (w, h) = match target {
            Target::Window { .. } => wire::fit_window(size.0, size.1, scale),
            _ => wire::fit_size(size.0 * scale, size.1 * scale),
        };
        let is_crop = crop.is_some();
        *lock(&self.crop) = crop.as_ref().map(|c| c.placement);
        self.hold
            .store(crop.as_ref().is_some_and(|c| !c.visible), Ordering::SeqCst);
        *lock(&self.tracker) = crop.map(|c| c.tracker);
        let held = self.hold.load(Ordering::SeqCst);
        let window = match target {
            Target::Window { id, pid } => Some(super::sizing::window_info(id, pid, size)),
            _ => None,
        };
        if !self.hub.selected(self, w, h, shared, target, window) {
            return;
        }
        *lock(&self.since_hello) = Some((Instant::now(), false));
        match self.start(filter, w, h) {
            Ok(generation) => {
                // 開始の間に別の共有へ置き換わっていたら、始めたぶんを止める
                if !self.hub.is_current(self) {
                    self.stop_stream();
                    return;
                }
                self.streaming.store(true, Ordering::SeqCst);
                self.hub.log(&format!(
                    "Capture started: stream {} {}x{} {:?} {}{}",
                    self.stream(),
                    w,
                    h,
                    target,
                    if is_crop { "crop" } else { "filter" },
                    if held { " held" } else { "" }
                ));
                // ponytail: ウインドウ単独のフィルターでは、点から画素への倍率は選んだ時のまま固定で、密度の違う画面へ窓を動かしても追わない。
                // ponytail: 画面の共有はディスプレイのモード変更に追従しない。
                if matches!(target, Target::Window { .. }) {
                    self.watch_resize(generation, target);
                }
            }
            Err(e) => self.ended(Some(e)),
        }
    }

    /// 窓の大きさが 2 回続けて変わったままなら、接続を切らずに映像の大きさを替える。
    /// 大きさが決められている間は、Mac で変えられても映像は追わず、決めた大きさへ戻す。
    /// 窓が 2 回続けて見つからなければ、閉じられたものとして共有を終える。
    /// 切り出しているときは、窓の位置・ディスプレイ・フィルターの条件にも追従する。
    fn watch_resize(self: &Arc<Self>, generation: u64, target: Target) {
        let Target::Window { id, pid } = target else {
            return;
        };
        let inner = self.clone();
        thread::spawn(move || {
            let transient = inner.hub.is_transient(&inner);
            let cropped = lock(&inner.tracker).is_some();
            let mut previous = None;
            let mut previous_points: Option<(f64, f64)> = None;
            let mut gone = 0;
            loop {
                thread::sleep(RESIZE_POLL);
                if inner.generation() != generation {
                    return;
                }
                // 閉じられた・戻せない形で画面から消えたら、共有を終える。消えている間の大きさは追わない
                let (state, siblings, owners) =
                    super::control::window_scan(id, cropped.then_some(pid));
                let visible = matches!(state, Some((_, true)));
                if cropped {
                    inner.track_visibility(generation, visible);
                }
                if !visible {
                    previous = None;
                    previous_points = None;
                    // 隠れたアプリを表に出すと、閉じたパネルを出し直しかねない
                    let recoverable =
                        state.is_some() && !transient && super::control::restore(target);
                    gone = if recoverable { 0 } else { gone + 1 };
                    if (gone >= 2 || transient)
                        && inner.generation.load(Ordering::SeqCst) == generation
                    {
                        inner.ended(None);
                        return;
                    }
                    continue;
                }
                gone = 0;
                let Some((Some(rect), _)) = state else {
                    continue;
                };
                // 出入りの動きの間だけディスプレイ全体の大きさになるパネルがある。その間は位置も大きさも追わない
                if transient && crop::covers_display(rect) {
                    continue;
                }
                if cropped {
                    inner.follow_crop(generation, rect, &siblings, &owners);
                }
                // Mission Control の間は `kCGWindowBounds` が縮小表示の大きさになるので、引ければ AX の大きさを使う
                let (w, h) = inner
                    .hub
                    .sample_window_size(&inner, (id, pid), (rect.w, rect.h));
                if let Some(held) = inner.hub.held_size(&inner) {
                    if wire::revert_due(held, previous_points, (w, h)) {
                        inner.hub.revert_window_size(&inner);
                        previous_points = None;
                        continue;
                    }
                    previous_points = Some((w, h));
                    // 戻す前の大きさでは、映像を作り直さない
                    if wire::size_differs(held, (w, h)) {
                        continue;
                    }
                }
                let seen = wire::fit_window(w, h, inner.scale());
                let Some(current) = inner.encoder_size() else {
                    continue;
                };
                if wire::resize_due(current, previous, seen)
                    && !inner.resize(generation, seen.0, seen.1)
                {
                    return;
                }
                previous = Some(seen);
            }
        });
    }

    /// 切り出しの間、窓が見えなくなったら映像を止め、見えていた最後の画を出し直す。見えたら再開する。
    /// ponytail: 窓が消えてから次の確認までの間は、ディスプレイの映像がそのまま流れる。
    fn track_visibility(self: &Arc<Self>, generation: u64, visible: bool) {
        if visible {
            if !self.hold.swap(false, Ordering::SeqCst) {
                *lock(&self.shown) = lock(&self.latest).as_ref().map(|b| Unsync(b.0.clone()));
            } else {
                self.hub
                    .log(&format!("Window share resumed: stream {}", self.stream()));
                // 止めている間の画は捨てているので、中身の止まった窓からは次の画が来ない
                if lock(&self.since_hello).is_some() {
                    self.still(generation);
                }
            }
        } else if !self.hold.swap(true, Ordering::SeqCst) {
            self.hub.log(&format!(
                "Window share paused: stream {} window is not on screen",
                self.stream()
            ));
            let shown = lock(&self.shown).as_ref().map(|b| Unsync(b.0.clone()));
            if let Some(Unsync(image)) = shown {
                *lock(&self.latest) = Some(Unsync(image.clone()));
                self.force_key.store(true, Ordering::SeqCst);
                self.encode(&image);
            }
        }
    }

    /// 窓の位置の変化を取得の設定へ、フィルターの条件（ディスプレイ・一緒に映すプロセス・映さない窓）の変化をフィルターへ反映する。
    /// 失敗しても共有は続ける。
    fn follow_crop(
        self: &Arc<Self>,
        generation: u64,
        window: Rect,
        siblings: &[(u32, i64)],
        owners: &crop::Owners,
    ) {
        let mut guard = lock(&self.tracker);
        let Some(tracker) = guard.as_mut() else {
            return;
        };
        let Some(members) = tracker.desired(window, siblings, owners) else {
            return;
        };
        // 条件の取得には AX への問い合わせが入るので、その間に選び直されていたら何も書かない
        if self.generation() != generation {
            return;
        }
        let mut refreshed = None;
        if members != tracker.members && tracker.retry.is_none_or(|t| Instant::now() >= t) {
            let filter = super::windows::shareable()
                .and_then(|c| crop::filter(&c, tracker.id, tracker.pid, &members));
            if self.generation() != generation {
                return;
            }
            match filter {
                // 切り出しの位置は、フィルターに反映できた条件のディスプレイに合わせる
                Some(f) => {
                    tracker.members = members;
                    tracker.retry = None;
                    // 映すディスプレイが替われば、点から画素への倍率も替わる
                    self.scale.store(
                        (unsafe { f.pointPixelScale() } as f64).to_bits(),
                        Ordering::SeqCst,
                    );
                    refreshed = Some(f);
                }
                None => {
                    self.hub.log(
                        "Failed to refresh the content filter of the window share; retrying later",
                    );
                    tracker.retry = Some(Instant::now() + FILTER_RETRY);
                }
            }
        }
        let Some(display) = super::control::bounds(Target::Display(tracker.members.display)) else {
            return;
        };
        // フィルターを移った先のディスプレイへ作り直せていない間は、設定を替えない。
        // 切り出す範囲が無くなり、元のディスプレイの全体が映る
        if crop::intersect(window, display).is_none() {
            return;
        }
        let placement = Placement { window, display };
        let moved = {
            let mut current = lock(&self.crop);
            let moved = *current != Some(placement);
            *current = Some(placement);
            moved
        };
        match refreshed {
            Some(filter) => self.update_filter(generation, &filter),
            None if moved => self.update_stream(generation, false),
            None => {}
        }
    }

    /// 動いているストリームのフィルターを替え、位置の設定も合わせる。
    fn update_filter(self: &Arc<Self>, generation: u64, filter: &SCContentFilter) {
        let stream = lock(&self.objects)
            .stream
            .as_ref()
            .map(|s| Unsync(s.0.clone()));
        let Some(Unsync(stream)) = stream else {
            return;
        };
        let inner = self.clone();
        let done = RcBlock::new(move |err: *mut NSError| {
            if let Some(e) = unsafe { err.as_ref() } {
                if inner.generation.load(Ordering::SeqCst) == generation {
                    inner
                        .hub
                        .log(&format!("updateContentFilter failed: {}", describe(e)));
                }
            }
        });
        unsafe { stream.updateContentFilter_completionHandler(filter, Some(&done)) };
        lock(&self.objects).filter = Some(Unsync(filter.retain()));
        self.update_stream(generation, false);
    }

    /// エンコーダと取得の大きさを替える。この世代のストリームが続いていなければ `false`。
    fn resize(self: &Arc<Self>, generation: u64, w: u32, h: u32) -> bool {
        let mut encoder = lock(&self.encoder);
        if self.generation.load(Ordering::SeqCst) != generation {
            return false;
        }
        // 古いエンコーダの残りを出し切ってから、新しい大きさの始まりを伝える
        *encoder = None;
        self.hub.resized(self.stream(), w, h);
        *lock(&self.since_hello) = Some((Instant::now(), false));
        match Encoder::new(&self.hub, self.stream(), w, h, self.view()) {
            Ok(enc) => *encoder = Some(enc),
            Err(e) => {
                drop(encoder);
                self.ended(Some(e));
                return false;
            }
        }
        *lock(&self.latest) = None;
        self.force_key.store(true, Ordering::SeqCst);
        drop(encoder);
        self.hub.log(&format!(
            "Capture resized: stream {} {}x{}",
            self.stream(),
            w,
            h
        ));
        self.update_stream(generation, true);
        true
    }

    fn start(self: &Arc<Self>, filter: &SCContentFilter, w: u32, h: u32) -> Result<u64, String> {
        let view = self.view();
        *lock(&self.encoder) = Some(Encoder::new(&self.hub, self.stream(), w, h, view)?);
        let generation = self.generation.fetch_add(1, Ordering::SeqCst) + 1;
        let handler = Handler::new(self.clone(), generation);
        let queue = DispatchQueue::new("chatter-agent.screen", None);
        unsafe {
            let cursor = self.cursor.load(Ordering::SeqCst);
            let crop = *lock(&self.crop);
            let config = stream_config(w, h, cursor, view, crop.as_ref());
            let stream = SCStream::initWithFilter_configuration_delegate(
                SCStream::alloc(),
                filter,
                &config,
                Some(ProtocolObject::from_ref(&*handler)),
            );
            stream
                .addStreamOutput_type_sampleHandlerQueue_error(
                    ProtocolObject::from_ref(&*handler),
                    SCStreamOutputType::Screen,
                    Some(&queue),
                )
                .map_err(|e| format!("addStreamOutput failed: {}", describe(&e)))?;
            let inner = self.clone();
            let started = RcBlock::new(move |err: *mut NSError| {
                if let Some(e) = err.as_ref() {
                    if inner.generation.load(Ordering::SeqCst) == generation {
                        inner.ended(Some(format!("startCapture failed: {}", describe(e))));
                    }
                }
            });
            stream.startCaptureWithCompletionHandler(Some(&started));
            let mut o = lock(&self.objects);
            o.stream = Some(Unsync(stream));
            o.filter = Some(Unsync(filter.retain()));
            o.handler = Some(Unsync(handler));
            drop(o);
            // 設定を作ってからストリームを置くまでの間に替わっていたら、反映し直す
            if self.view() != view {
                self.apply_rates();
            }
            if self.cursor.load(Ordering::SeqCst) != cursor || self.view() != view {
                self.update_stream(generation, false);
            }
        }
        Ok(generation)
    }
}

/// 開始時・大きさの変更・カーソルと見え方の切り替えで同じ設定を使う。
/// `crop` があれば、ディスプレイの映像から窓の範囲だけを出力へ写す。
fn stream_config(
    w: u32,
    h: u32,
    cursor: bool,
    view: wire::View,
    crop: Option<&Placement>,
) -> Retained<SCStreamConfiguration> {
    unsafe {
        let config = SCStreamConfiguration::new();
        config.setWidth(w as usize);
        config.setHeight(h as usize);
        config.setMinimumFrameInterval(CMTime::new(1, view.fps()));
        config.setPixelFormat(kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange);
        config.setShowsCursor(cursor);
        config.setPreservesAspectRatio(true);
        config.setQueueDepth(6);
        if let Some(g) = crop.and_then(|p| crop::geometry(p, (w, h))) {
            let cg = |r: Rect| CGRect::new(CGPoint::new(r.x, r.y), CGSize::new(r.w, r.h));
            config.setSourceRect(cg(g.source));
            config.setDestinationRect(cg(g.dest));
        }
        config
    }
}
