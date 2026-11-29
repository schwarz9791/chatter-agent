//! Mac 全体の音の取得（Core Audio のプロセスタップ）と AAC-LC エンコード。
//!
//! macOS 14.2 未満でも起動できるよう、タップの生成と破棄は `dlsym` で実行時に引く。

use std::ffi::{c_void, CStr};
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::ptr::{null, null_mut, NonNull};
use std::sync::{Arc, Mutex, OnceLock};
use std::time::{Duration, Instant};

use block2::{Block, RcBlock};
use dispatch2::{DispatchQueue, DispatchRetained};
use objc2::rc::Retained;
use objc2::AllocAnyThread;
use objc2_audio_toolbox::{
    kAudioCodecBitRateControlMode_VariableConstrained, kAudioCodecPropertyBitRateControlMode,
    kAudioConverterEncodeBitRate, AudioConverterDispose, AudioConverterFillComplexBuffer,
    AudioConverterNew, AudioConverterRef, AudioConverterSetProperty,
};
use objc2_core_audio::{
    kAudioAggregateDeviceIsPrivateKey, kAudioAggregateDeviceMainSubDeviceKey,
    kAudioAggregateDeviceNameKey, kAudioAggregateDeviceSubDeviceListKey,
    kAudioAggregateDeviceTapAutoStartKey, kAudioAggregateDeviceTapListKey,
    kAudioAggregateDeviceUIDKey, kAudioDevicePropertyDeviceUID, kAudioDevicePropertyMute,
    kAudioDevicePropertyVolumeDecibels, kAudioDevicePropertyVolumeScalar,
    kAudioHardwarePropertyDefaultOutputDevice, kAudioHardwarePropertyDefaultSystemOutputDevice,
    kAudioObjectPropertyElementMain, kAudioObjectPropertyScopeGlobal,
    kAudioObjectPropertyScopeOutput, kAudioObjectSystemObject, kAudioSubDeviceUIDKey,
    kAudioSubTapDriftCompensationKey, kAudioSubTapUIDKey, kAudioTapPropertyFormat,
    AudioDeviceCreateIOProcIDWithBlock, AudioDeviceDestroyIOProcID, AudioDeviceIOProcID,
    AudioDeviceStart, AudioDeviceStop, AudioHardwareCreateAggregateDevice,
    AudioHardwareDestroyAggregateDevice, AudioObjectGetPropertyData, AudioObjectID,
    AudioObjectPropertyAddress, CATapDescription, CATapMuteBehavior,
};
use objc2_core_audio_types::{
    kAudioFormatFlagIsFloat, kAudioFormatFlagIsNonInterleaved, kAudioFormatFlagIsPacked,
    kAudioFormatLinearPCM, kAudioFormatMPEG4AAC, AudioBuffer, AudioBufferList,
    AudioStreamBasicDescription, AudioStreamPacketDescription, AudioTimeStamp,
};
use objc2_core_foundation::{CFArray, CFBoolean, CFDictionary, CFRetained, CFString, CFType};
use objc2_foundation::{NSArray, NSNumber};

use super::Hub;
use crate::ScreenAudio;

const SAMPLE_RATE: f64 = 48_000.0;
const CHANNELS: u32 = 2;
const BIT_RATE: u32 = 128_000;
/// `kMPEG4Object_AAC_LC`
const AAC_LC: u32 = 2;
const AAC_FRAME_SAMPLES: u32 = 1024;
/// 1 パケットの上限（2ch の AAC の最大長に余裕を足した値）。
const PACKET_CAPACITY: usize = 2048;
/// 入力が尽きたことをコンバータへ伝える私的な状態値。エラーではない。
const NEED_MORE_INPUT: i32 = 0x6e6d_6474;
/// Mac の音量とミュートを読み直す間隔。音量キーを押した手応えが遅れない程度に間引く。
const GAIN_POLL: Duration = Duration::from_millis(100);
/// 端末の音量とも掛かって小さく聞こえるので、Mac の音量で下げる幅（dB）を縮める。音量の全域は効いたまま残る。
const MAC_VOLUME_DB_SCALE: f32 = 0.5;

pub fn available() -> bool {
    objc2::available!(macos = 14.2)
}

// ── 許可（システムオーディオ録音） ──

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Access {
    Allowed,
    Denied,
    Undetermined,
    /// 判定する手段が見つからない。
    Unknown,
}

type Preflight = unsafe extern "C-unwind" fn(*const CFString, *const c_void) -> i32;
type Request =
    unsafe extern "C-unwind" fn(*const CFString, *const c_void, *const Block<dyn Fn(u8)>);

struct Tcc {
    preflight: Preflight,
    request: Request,
}

/// 公開された API が無いので、非公開の TCC を実行時に引く。見つからなければ判定しない。
fn tcc() -> Option<&'static Tcc> {
    static TCC: OnceLock<Option<Tcc>> = OnceLock::new();
    TCC.get_or_init(|| unsafe {
        let lib = libc::dlopen(
            c"/System/Library/PrivateFrameworks/TCC.framework/Versions/A/TCC".as_ptr(),
            libc::RTLD_LAZY,
        );
        if lib.is_null() {
            return None;
        }
        let preflight = libc::dlsym(lib, c"TCCAccessPreflight".as_ptr());
        let request = libc::dlsym(lib, c"TCCAccessRequest".as_ptr());
        if preflight.is_null() || request.is_null() {
            return None;
        }
        Some(Tcc {
            preflight: std::mem::transmute::<*mut c_void, Preflight>(preflight),
            request: std::mem::transmute::<*mut c_void, Request>(request),
        })
    })
    .as_ref()
}

pub fn access() -> Access {
    let Some(tcc) = tcc() else {
        return Access::Unknown;
    };
    let service = CFString::from_static_str("kTCCServiceAudioCapture");
    match unsafe { (tcc.preflight)(&*service, null()) } {
        0 => Access::Allowed,
        1 => Access::Denied,
        _ => Access::Undetermined,
    }
}

/// 許可のダイアログを出す。答えが出たら `done` を呼ぶ。
pub fn request(done: impl Fn() + 'static) {
    let Some(tcc) = tcc() else {
        return;
    };
    let service = CFString::from_static_str("kTCCServiceAudioCapture");
    let block = RcBlock::new(move |_granted: u8| done());
    unsafe { (tcc.request)(&*service, null(), RcBlock::as_ptr(&block)) };
}

// ── エンコード ──

/// 取得した PCM をステレオの AAC-LC にする。
struct Aac {
    converter: AudioConverterRef,
    /// 入力は常に float32 のインターリーブ。
    pending: Vec<f32>,
    vbr: bool,
}

unsafe impl Send for Aac {}

struct Feed {
    data: *const f32,
    frames: usize,
    used: usize,
}

unsafe extern "C-unwind" fn feed(
    _converter: AudioConverterRef,
    packets: NonNull<u32>,
    data: NonNull<AudioBufferList>,
    _description: *mut *mut AudioStreamPacketDescription,
    user: *mut c_void,
) -> i32 {
    let feed = unsafe { &mut *(user as *mut Feed) };
    let list = unsafe { &mut *data.as_ptr() };
    let n = (unsafe { *packets.as_ptr() } as usize).min(feed.frames - feed.used);
    if n == 0 {
        unsafe { *packets.as_ptr() = 0 };
        list.mBuffers[0].mDataByteSize = 0;
        return NEED_MORE_INPUT;
    }
    list.mNumberBuffers = 1;
    list.mBuffers[0] = AudioBuffer {
        mNumberChannels: CHANNELS,
        mDataByteSize: (n * CHANNELS as usize * 4) as u32,
        mData: unsafe { feed.data.add(feed.used * CHANNELS as usize) } as *mut c_void,
    };
    feed.used += n;
    unsafe { *packets.as_ptr() = n as u32 };
    0
}

impl Aac {
    fn new(sample_rate: f64) -> Result<Self, String> {
        let mut source = AudioStreamBasicDescription {
            mSampleRate: sample_rate,
            mFormatID: kAudioFormatLinearPCM,
            mFormatFlags: kAudioFormatFlagIsFloat | kAudioFormatFlagIsPacked,
            mBytesPerPacket: CHANNELS * 4,
            mFramesPerPacket: 1,
            mBytesPerFrame: CHANNELS * 4,
            mChannelsPerFrame: CHANNELS,
            mBitsPerChannel: 32,
            mReserved: 0,
        };
        let mut dest = AudioStreamBasicDescription {
            mSampleRate: SAMPLE_RATE,
            mFormatID: kAudioFormatMPEG4AAC,
            mFormatFlags: AAC_LC,
            mBytesPerPacket: 0,
            mFramesPerPacket: AAC_FRAME_SAMPLES,
            mBytesPerFrame: 0,
            mChannelsPerFrame: CHANNELS,
            mBitsPerChannel: 0,
            mReserved: 0,
        };
        let mut converter: AudioConverterRef = null_mut();
        let status = unsafe {
            AudioConverterNew(
                NonNull::from(&mut source),
                NonNull::from(&mut dest),
                NonNull::from(&mut converter),
            )
        };
        if status != 0 || converter.is_null() {
            return Err(format!("AudioConverterNew failed ({status})"));
        }
        let mut aac = Aac {
            converter,
            pending: Vec::new(),
            vbr: false,
        };
        // 無音を小さく保つため可変にする。受け付けなければ固定のまま使う。
        aac.vbr = aac
            .set_u32(
                kAudioCodecPropertyBitRateControlMode,
                kAudioCodecBitRateControlMode_VariableConstrained,
            )
            .is_ok();
        aac.set_u32(kAudioConverterEncodeBitRate, BIT_RATE)?;
        Ok(aac)
    }

    fn set_u32(&self, property: u32, mut value: u32) -> Result<(), String> {
        let status = unsafe {
            AudioConverterSetProperty(
                self.converter,
                property,
                4,
                NonNull::from(&mut value).cast(),
            )
        };
        if status == 0 {
            Ok(())
        } else {
            Err(format!("AudioConverterSetProperty failed ({status})"))
        }
    }

    /// インターリーブのステレオを渡し、できあがったパケットを 1 つずつ `sink` に渡す。
    fn encode(&mut self, samples: &[f32], mut sink: impl FnMut(&[u8])) -> Result<(), String> {
        self.pending.extend_from_slice(samples);
        let mut feed_state = Feed {
            data: self.pending.as_ptr(),
            frames: self.pending.len() / CHANNELS as usize,
            used: 0,
        };
        let mut packet = [0u8; PACKET_CAPACITY];
        let result = loop {
            let mut list = AudioBufferList {
                mNumberBuffers: 1,
                mBuffers: [AudioBuffer {
                    mNumberChannels: CHANNELS,
                    mDataByteSize: PACKET_CAPACITY as u32,
                    mData: packet.as_mut_ptr().cast(),
                }],
            };
            let mut description = AudioStreamPacketDescription {
                mStartOffset: 0,
                mVariableFramesInPacket: 0,
                mDataByteSize: 0,
            };
            let mut count = 1u32;
            let status = unsafe {
                AudioConverterFillComplexBuffer(
                    self.converter,
                    Some(feed),
                    (&mut feed_state as *mut Feed).cast(),
                    NonNull::from(&mut count),
                    NonNull::from(&mut list),
                    &mut description,
                )
            };
            if count > 0 {
                let start = description.mStartOffset as usize;
                let end = start + description.mDataByteSize as usize;
                if let Some(bytes) = packet.get(start..end) {
                    sink(bytes);
                }
            }
            match status {
                0 => {}
                NEED_MORE_INPUT => break Ok(()),
                e => break Err(format!("AudioConverterFillComplexBuffer failed ({e})")),
            }
        };
        self.pending.drain(..feed_state.used * CHANNELS as usize);
        result
    }

    /// AAC の設定（ES 記述子に包まれて返る）。
    #[cfg(test)]
    fn magic_cookie(&self) -> Vec<u8> {
        use objc2_audio_toolbox::{
            kAudioConverterCompressionMagicCookie, AudioConverterGetProperty,
        };
        let mut bytes = vec![0u8; 256];
        let mut size = bytes.len() as u32;
        let status = unsafe {
            AudioConverterGetProperty(
                self.converter,
                kAudioConverterCompressionMagicCookie,
                NonNull::from(&mut size),
                NonNull::new(bytes.as_mut_ptr()).unwrap().cast(),
            )
        };
        assert_eq!(status, 0);
        bytes.truncate(size as usize);
        bytes
    }
}

impl Drop for Aac {
    fn drop(&mut self) {
        unsafe { AudioConverterDispose(self.converter) };
    }
}

/// 取得したバッファをインターリーブのステレオにして `out` へ足す。形が合わなければ `false`。
fn interleave_into(out: &mut Vec<f32>, buffers: &[&[f32]], non_interleaved: bool) -> bool {
    match (non_interleaved, buffers) {
        (true, [left, right]) => {
            let n = left.len().min(right.len());
            out.reserve(n * 2);
            for i in 0..n {
                out.push(left[i]);
                out.push(right[i]);
            }
            true
        }
        (false, [all]) => {
            out.extend_from_slice(&all[..all.len() & !1]);
            true
        }
        _ => false,
    }
}

// ── タップ ──

type CreateTap = unsafe extern "C-unwind" fn(*const CATapDescription, *mut AudioObjectID) -> i32;
type IoBlock = dyn Fn(
    NonNull<AudioTimeStamp>,
    NonNull<AudioBufferList>,
    NonNull<AudioTimeStamp>,
    NonNull<AudioBufferList>,
    NonNull<AudioTimeStamp>,
);
type DestroyTap = unsafe extern "C-unwind" fn(AudioObjectID) -> i32;

fn symbol(name: &CStr) -> Option<NonNull<c_void>> {
    NonNull::new(unsafe { libc::dlsym(libc::RTLD_DEFAULT, name.as_ptr()) })
}

fn property<T>(object: AudioObjectID, selector: u32, out: &mut T) -> Result<(), String> {
    property_in(
        object,
        selector,
        kAudioObjectPropertyScopeGlobal,
        kAudioObjectPropertyElementMain,
        out,
    )
}

fn property_in<T>(
    object: AudioObjectID,
    selector: u32,
    scope: u32,
    element: u32,
    out: &mut T,
) -> Result<(), String> {
    let mut address = AudioObjectPropertyAddress {
        mSelector: selector,
        mScope: scope,
        mElement: element,
    };
    let mut size = std::mem::size_of::<T>() as u32;
    let status = unsafe {
        AudioObjectGetPropertyData(
            object,
            NonNull::from(&mut address),
            0,
            null(),
            NonNull::from(&mut size),
            NonNull::from(out).cast(),
        )
    };
    if status == 0 {
        Ok(())
    } else {
        Err(format!("AudioObjectGetPropertyData failed ({status})"))
    }
}

/// 主の要素を持たない機器は、チャンネルごとに持つ。
fn output_property<T: Default>(device: AudioObjectID, selector: u32) -> Option<T> {
    [kAudioObjectPropertyElementMain, 1]
        .into_iter()
        .find_map(|element| {
            let mut value = T::default();
            property_in(
                device,
                selector,
                kAudioObjectPropertyScopeOutput,
                element,
                &mut value,
            )
            .ok()
            .map(|_| value)
        })
}

/// 取れる音は出力機器の音量とミュートより手前なので、同じだけ下げて Mac の操作を端末にも効かせる。
fn output_gain() -> f32 {
    let mut device: AudioObjectID = 0;
    if property(
        kAudioObjectSystemObject as AudioObjectID,
        kAudioHardwarePropertyDefaultOutputDevice,
        &mut device,
    )
    .is_err()
    {
        return 1.0;
    }
    gain_of(
        output_property::<u32>(device, kAudioDevicePropertyMute),
        output_property::<f32>(device, kAudioDevicePropertyVolumeScalar),
        output_property::<f32>(device, kAudioDevicePropertyVolumeDecibels),
    )
}

/// 音量を持たない機器では下げない。
fn gain_of(mute: Option<u32>, scalar: Option<f32>, decibels: Option<f32>) -> f32 {
    if mute.is_some_and(|m| m != 0) || scalar.is_some_and(|s| s <= 0.0) {
        return 0.0;
    }
    decibels.map_or(1.0, |db| {
        10f32.powf(db * MAC_VOLUME_DB_SCALE / 20.0).clamp(0.0, 1.0)
    })
}

/// インターリーブのステレオに掛ける。段差で音が割れないよう、バッファの中で `from` から `to` へ均す。
fn apply_gain(samples: &mut [f32], from: f32, to: f32) {
    if from == 1.0 && to == 1.0 {
        return;
    }
    let frames = samples.len() / CHANNELS as usize;
    for (i, frame) in samples
        .as_chunks_mut::<{ CHANNELS as usize }>()
        .0
        .iter_mut()
        .enumerate()
    {
        let g = from + (to - from) * (i + 1) as f32 / frames as f32;
        for s in frame {
            *s *= g;
        }
    }
}

/// IOProc の中で持ち回る状態。
struct Io {
    aac: Aac,
    scratch: Vec<f32>,
    gain: f32,
    gain_read_at: Instant,
}

fn cf(s: &CStr) -> CFRetained<CFString> {
    CFString::from_str(&s.to_string_lossy())
}

/// 動いている間だけ Mac の音を取り、AAC のフレームを `Hub::push_audio` へ流す。
/// 破棄すると止まり、ミュートも戻る。
pub struct Tap {
    destroy_tap: Option<DestroyTap>,
    tap: AudioObjectID,
    aggregate: AudioObjectID,
    io_proc: AudioDeviceIOProcID,
    started: bool,
    _block: Option<RcBlock<IoBlock>>,
    _queue: Option<DispatchRetained<DispatchQueue>>,
}

unsafe impl Send for Tap {}

impl Tap {
    pub fn start(hub: Arc<Hub>, mode: ScreenAudio) -> Result<Tap, String> {
        let create: CreateTap = symbol(c"AudioHardwareCreateProcessTap")
            .map(|p| unsafe { std::mem::transmute::<*mut c_void, CreateTap>(p.as_ptr()) })
            .ok_or("process taps are unavailable")?;
        let destroy: DestroyTap = symbol(c"AudioHardwareDestroyProcessTap")
            .map(|p| unsafe { std::mem::transmute::<*mut c_void, DestroyTap>(p.as_ptr()) })
            .ok_or("process taps are unavailable")?;
        let mut this = Tap {
            destroy_tap: Some(destroy),
            tap: 0,
            aggregate: 0,
            io_proc: None,
            started: false,
            _block: None,
            _queue: None,
        };

        let excluded: Retained<NSArray<NSNumber>> = NSArray::new();
        let description = unsafe {
            CATapDescription::initStereoGlobalTapButExcludeProcesses(
                CATapDescription::alloc(),
                &excluded,
            )
        };
        unsafe {
            description.setPrivate(true);
            description.setMuteBehavior(match mode {
                ScreenAudio::Both => CATapMuteBehavior::Unmuted,
                _ => CATapMuteBehavior::MutedWhenTapped,
            });
        }
        let status = unsafe { create(&*description, &mut this.tap) };
        if status != 0 {
            this.tap = 0;
            return Err(format!("AudioHardwareCreateProcessTap failed ({status})"));
        }
        let tap_uid = CFString::from_str(&unsafe { description.UUID().UUIDString() }.to_string());

        let mut output: AudioObjectID = 0;
        property(
            1, // kAudioObjectSystemObject
            kAudioHardwarePropertyDefaultSystemOutputDevice,
            &mut output,
        )?;
        let mut uid_ptr: *const CFString = null();
        property(output, kAudioDevicePropertyDeviceUID, &mut uid_ptr)?;
        let output_uid = NonNull::new(uid_ptr as *mut CFString)
            .map(|p| unsafe { CFRetained::from_raw(p) })
            .ok_or("no output device")?;

        let yes = CFBoolean::new(true);
        let no = CFBoolean::new(false);
        let sub_device = CFDictionary::<CFString, CFType>::from_slices(
            &[&*cf(kAudioSubDeviceUIDKey)],
            &[output_uid.as_ref()],
        );
        let sub_tap = CFDictionary::<CFString, CFType>::from_slices(
            &[
                &*cf(kAudioSubTapDriftCompensationKey),
                &*cf(kAudioSubTapUIDKey),
            ],
            &[yes.as_ref(), tap_uid.as_ref()],
        );
        let devices = CFArray::from_retained_objects(&[sub_device]);
        let taps = CFArray::from_retained_objects(&[sub_tap]);
        let aggregate_uid =
            CFString::from_str(&format!("chatter-agent.tap.{}", std::process::id()));
        let name = CFString::from_static_str("ChatterAgent audio tap");
        let aggregate_description = CFDictionary::<CFString, CFType>::from_slices(
            &[
                &*cf(kAudioAggregateDeviceNameKey),
                &*cf(kAudioAggregateDeviceUIDKey),
                &*cf(kAudioAggregateDeviceMainSubDeviceKey),
                &*cf(kAudioAggregateDeviceIsPrivateKey),
                &*cf(c"stacked"),
                &*cf(kAudioAggregateDeviceTapAutoStartKey),
                &*cf(kAudioAggregateDeviceSubDeviceListKey),
                &*cf(kAudioAggregateDeviceTapListKey),
            ],
            &[
                name.as_ref(),
                aggregate_uid.as_ref(),
                output_uid.as_ref(),
                yes.as_ref(),
                no.as_ref(),
                yes.as_ref(),
                devices.as_ref(),
                taps.as_ref(),
            ],
        );
        let status = unsafe {
            AudioHardwareCreateAggregateDevice(
                aggregate_description.as_opaque(),
                NonNull::from(&mut this.aggregate),
            )
        };
        if status != 0 {
            this.aggregate = 0;
            return Err(format!(
                "AudioHardwareCreateAggregateDevice failed ({status})"
            ));
        }

        let mut format = AudioStreamBasicDescription {
            mSampleRate: 0.0,
            mFormatID: 0,
            mFormatFlags: 0,
            mBytesPerPacket: 0,
            mFramesPerPacket: 0,
            mBytesPerFrame: 0,
            mChannelsPerFrame: 0,
            mBitsPerChannel: 0,
            mReserved: 0,
        };
        property(this.tap, kAudioTapPropertyFormat, &mut format)?;
        if format.mFormatID != kAudioFormatLinearPCM
            || format.mFormatFlags & kAudioFormatFlagIsFloat == 0
            || format.mBitsPerChannel != 32
            || format.mChannelsPerFrame != CHANNELS
            || format.mSampleRate <= 0.0
        {
            return Err("unsupported tap format".into());
        }
        let non_interleaved = format.mFormatFlags & kAudioFormatFlagIsNonInterleaved != 0;
        let aac = Aac::new(format.mSampleRate)?;
        if !aac.vbr {
            hub.log("System audio encoder is using a constant bit rate");
        }

        let state = Mutex::new(Io {
            aac,
            scratch: Vec::new(),
            gain: output_gain(),
            gain_read_at: Instant::now(),
        });
        let sink_hub = hub.clone();
        let block = RcBlock::new(
            move |_now: NonNull<AudioTimeStamp>,
                  input: NonNull<AudioBufferList>,
                  _input_time: NonNull<AudioTimeStamp>,
                  _output: NonNull<AudioBufferList>,
                  _output_time: NonNull<AudioTimeStamp>| {
                let _ = catch_unwind(AssertUnwindSafe(|| {
                    let list = unsafe { input.as_ref() };
                    let buffers: Vec<&[f32]> = unsafe {
                        std::slice::from_raw_parts(
                            list.mBuffers.as_ptr(),
                            list.mNumberBuffers as usize,
                        )
                    }
                    .iter()
                    .filter(|b| !b.mData.is_null())
                    .map(|b| unsafe {
                        std::slice::from_raw_parts(
                            b.mData as *const f32,
                            b.mDataByteSize as usize / 4,
                        )
                    })
                    .collect();
                    let mut guard = state.lock().unwrap_or_else(|e| e.into_inner());
                    let io = &mut *guard;
                    io.scratch.clear();
                    if !interleave_into(&mut io.scratch, &buffers, non_interleaved) {
                        sink_hub.audio_failed("unexpected buffer layout");
                        return;
                    }
                    let target = if io.gain_read_at.elapsed() >= GAIN_POLL {
                        io.gain_read_at = Instant::now();
                        output_gain()
                    } else {
                        io.gain
                    };
                    apply_gain(&mut io.scratch, io.gain, target);
                    io.gain = target;
                    if let Err(e) = io
                        .aac
                        .encode(&io.scratch, |packet| sink_hub.push_audio(packet.to_vec()))
                    {
                        sink_hub.audio_failed(&e);
                    }
                }));
            },
        );
        // IOProc は専用のキューで走らせ、リアルタイムのスレッドでエンコードしない。
        let queue = DispatchQueue::new("chatter-agent.screen.audio", None);
        let status = unsafe {
            AudioDeviceCreateIOProcIDWithBlock(
                NonNull::from(&mut this.io_proc),
                this.aggregate,
                Some(&queue),
                RcBlock::as_ptr(&block),
            )
        };
        if status != 0 {
            this.io_proc = None;
            return Err(format!(
                "AudioDeviceCreateIOProcIDWithBlock failed ({status})"
            ));
        }
        this._block = Some(block);
        this._queue = Some(queue);
        let status = unsafe { AudioDeviceStart(this.aggregate, this.io_proc) };
        if status != 0 {
            return Err(format!("AudioDeviceStart failed ({status})"));
        }
        this.started = true;
        Ok(this)
    }
}

impl Drop for Tap {
    fn drop(&mut self) {
        unsafe {
            if self.started {
                AudioDeviceStop(self.aggregate, self.io_proc);
            }
            if self.io_proc.is_some() {
                AudioDeviceDestroyIOProcID(self.aggregate, self.io_proc);
            }
            if self.aggregate != 0 {
                AudioHardwareDestroyAggregateDevice(self.aggregate);
            }
            if let (Some(destroy), true) = (self.destroy_tap, self.tap != 0) {
                destroy(self.tap);
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn tone(rate: f64, seconds: f64, amplitude: f32) -> Vec<f32> {
        let n = (rate * seconds) as usize;
        (0..n)
            .flat_map(|i| {
                let v = amplitude * (i as f32 * 440.0 * std::f32::consts::TAU / rate as f32).sin();
                [v, v]
            })
            .collect()
    }

    fn run(rate: f64, samples: &[f32]) -> (Aac, Vec<Vec<u8>>) {
        let mut aac = Aac::new(rate).unwrap();
        let mut packets = Vec::new();
        // 実際の IOProc に近い小さな単位で渡す。
        for chunk in samples.chunks(512 * 2) {
            aac.encode(chunk, |p| packets.push(p.to_vec())).unwrap();
        }
        (aac, packets)
    }

    #[test]
    fn encodes_at_any_input_rate_into_48k_frames() {
        for rate in [44_100.0, 48_000.0, 96_000.0] {
            let (_, packets) = run(rate, &tone(rate, 1.0, 0.5));
            // 1 秒ぶんの入力で、1024 サンプルごとに 1 パケットになる。
            assert!(
                (44..=48).contains(&packets.len()),
                "{rate}: {}",
                packets.len()
            );
            assert!(packets
                .iter()
                .all(|p| !p.is_empty() && p.len() < PACKET_CAPACITY));
        }
    }

    #[test]
    fn silence_keeps_producing_small_frames() {
        let (_, packets) = run(48_000.0, &vec![0.0; 48_000 * 2]);
        assert!(packets.len() >= 40);
        let tail = &packets[packets.len() / 2..];
        let loud = run(48_000.0, &tone(48_000.0, 1.0, 0.5)).1;
        let mean = |p: &[Vec<u8>]| p.iter().map(Vec::len).sum::<usize>() / p.len();
        assert!(mean(tail) < mean(&loud));
    }

    #[test]
    fn audio_specific_config_is_lc_48k_stereo() {
        let (aac, _) = run(48_000.0, &tone(48_000.0, 0.2, 0.5));
        let cookie = aac.magic_cookie();
        // DecoderSpecificInfo（tag 0x05）。長さは 0x80 で埋めた 4 バイト形式で来ることがある。
        let at = cookie.iter().position(|b| *b == 0x05).unwrap();
        let rest = &cookie[at + 1..];
        let rest = &rest[rest.iter().take_while(|b| **b == 0x80).count()..];
        assert_eq!(&rest[..3], [0x02, 0x11, 0x90], "{cookie:02x?}");
    }

    #[test]
    fn gain_follows_mute_and_volume() {
        assert_eq!(gain_of(Some(1), Some(1.0), Some(0.0)), 0.0);
        assert_eq!(gain_of(Some(0), Some(0.0), Some(-30.0)), 0.0);
        assert_eq!(gain_of(Some(0), Some(1.0), Some(0.0)), 1.0);
        // -40dB の Mac の音量は、半分の -20dB だけ下げる
        assert!((gain_of(Some(0), Some(0.3), Some(-40.0)) - 0.1).abs() < 1e-6);
        assert_eq!(gain_of(None, None, None), 1.0);
        assert_eq!(gain_of(None, None, Some(6.0)), 1.0);
    }

    #[test]
    fn gain_ramps_within_a_buffer() {
        let mut s = vec![1.0; 8];
        apply_gain(&mut s, 1.0, 0.0);
        assert_eq!(s, [0.75, 0.75, 0.5, 0.5, 0.25, 0.25, 0.0, 0.0]);
        let mut s = vec![1.0; 4];
        apply_gain(&mut s, 0.5, 0.5);
        assert_eq!(s, [0.5; 4]);
        let mut s = vec![0.3; 4];
        apply_gain(&mut s, 1.0, 1.0);
        assert_eq!(s, [0.3; 4]);
    }

    #[test]
    fn interleaves_planar_and_keeps_packed() {
        let mut out = Vec::new();
        assert!(interleave_into(
            &mut out,
            &[&[1.0, 2.0], &[10.0, 20.0]],
            true
        ));
        assert_eq!(out, [1.0, 10.0, 2.0, 20.0]);
        out.clear();
        assert!(interleave_into(&mut out, &[&[1.0, 2.0, 3.0]], false));
        assert_eq!(out, [1.0, 2.0]);
        assert!(!interleave_into(&mut out, &[&[1.0], &[2.0], &[3.0]], true));
        assert!(!interleave_into(&mut out, &[], false));
    }
}
