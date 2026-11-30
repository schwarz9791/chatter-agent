//! 端末のマイクの音を Mac の BlackHole へ流す。
//!
//! 端末から届く AAC-LC（48kHz モノラル）を復号し、BlackHole の出力へ AUHAL で書く。
//! 会議アプリが BlackHole を入力に選んでいる間だけ求める。

use std::collections::{HashMap, HashSet};
use std::ffi::c_void;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::ptr::{null_mut, NonNull};
use std::sync::{Arc, Mutex, OnceLock};

use objc2::sel;
use objc2_audio_toolbox::{
    kAudioConverterDecompressionMagicCookie, kAudioOutputUnitProperty_CurrentDevice,
    kAudioUnitManufacturer_Apple, kAudioUnitProperty_SetRenderCallback,
    kAudioUnitProperty_StreamFormat, kAudioUnitScope_Global, kAudioUnitScope_Input,
    kAudioUnitSubType_HALOutput, kAudioUnitType_Output, AURenderCallbackStruct,
    AudioComponentDescription, AudioComponentFindNext, AudioComponentInstanceDispose,
    AudioComponentInstanceNew, AudioConverterDispose, AudioConverterFillComplexBuffer,
    AudioConverterNew, AudioConverterRef, AudioConverterSetProperty, AudioOutputUnitStart,
    AudioOutputUnitStop, AudioUnit, AudioUnitInitialize, AudioUnitRenderActionFlags,
    AudioUnitSetProperty, AudioUnitUninitialize,
};
use objc2_core_audio::{
    kAudioAggregateDevicePropertyActiveSubDeviceList, kAudioDevicePropertyStreamConfiguration,
    kAudioHardwarePropertyDevices, kAudioHardwarePropertyProcessObjectList,
    kAudioObjectPropertyName, kAudioObjectPropertyScopeInput, kAudioObjectPropertyScopeOutput,
    kAudioProcessPropertyDevices, kAudioProcessPropertyPID, AudioObjectID,
};
use objc2_core_audio_types::{
    kAudioFormatFlagIsFloat, kAudioFormatFlagIsPacked, kAudioFormatLinearPCM, kAudioFormatMPEG4AAC,
    AudioBuffer, AudioBufferList, AudioStreamBasicDescription, AudioStreamPacketDescription,
    AudioTimeStamp,
};
use objc2_core_foundation::{CFRetained, CFString};
use objc2_foundation::NSObjectProtocol;
use objc2_screen_capture_kit::{SCContentFilter, SCShareableContentStyle};

use super::audio::{symbol, AAC_FRAME_SAMPLES, AAC_LC, NEED_MORE_INPUT, SAMPLE_RATE};
use super::hal;
use crate::server::lock;

/// 鳴らし待ちに溜めてよい長さ。超えた分は古い方から捨てて追従する。
const MAX_QUEUED_MS: usize = 150;
/// これだけ溜まれば鳴らし始める。AAC の 1 フレーム。
const START_FRAMES: usize = 1024;
/// コンバーターは AudioSpecificConfig（`0x11 0x88`）そのままではなく、ES 記述子に包んだものを受け取る。
const AAC_MONO_COOKIE: [u8; 27] = [
    0x03, 0x19, 0x00, 0x00, 0x00, // ES_Descriptor
    0x04, 0x11, 0x40, 0x15, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
    0, // DecoderConfigDescriptor（AAC）
    0x05, 0x02, 0x11, 0x88, // AudioSpecificConfig
    0x06, 0x01, 0x02, // SLConfigDescriptor
];

// ── 鳴らし待ちの列 ──

/// 復号した PCM と、鳴らす側の間の列。溜まりすぎたら古い方を捨て、空になったら
/// 一定量が溜まるまで無音を返す。
pub struct Ring {
    samples: std::collections::VecDeque<f32>,
    cap: usize,
    start: usize,
    playing: bool,
}

impl Ring {
    pub fn new(cap: usize, start: usize) -> Self {
        Ring {
            samples: std::collections::VecDeque::new(),
            cap,
            start,
            playing: false,
        }
    }

    pub fn push(&mut self, samples: &[f32]) {
        self.samples.extend(samples);
        let over = self.samples.len().saturating_sub(self.cap);
        self.samples.drain(..over);
    }

    /// `out` を埋める。足りない分は無音。
    pub fn pop(&mut self, out: &mut [f32]) {
        if !self.playing {
            if self.samples.len() < self.start {
                out.fill(0.0);
                return;
            }
            self.playing = true;
        }
        for (i, o) in out.iter_mut().enumerate() {
            match self.samples.pop_front() {
                Some(s) => *o = s,
                None => {
                    self.playing = false;
                    out[i..].fill(0.0);
                    return;
                }
            }
        }
    }
}

/// 先頭の `frames` 個のモノラルを、インターリーブの全チャンネルへ広げる。
fn expand_channels(buf: &mut [f32], frames: usize, channels: usize) {
    if channels <= 1 {
        return;
    }
    for i in (0..frames).rev() {
        let s = buf[i];
        buf[i * channels..(i + 1) * channels].fill(s);
    }
}

// ── 復号 ──

struct Input {
    data: *const u8,
    len: usize,
    description: AudioStreamPacketDescription,
    done: bool,
}

unsafe extern "C-unwind" fn feed_packet(
    _converter: AudioConverterRef,
    packets: NonNull<u32>,
    data: NonNull<AudioBufferList>,
    description: *mut *mut AudioStreamPacketDescription,
    user: *mut c_void,
) -> i32 {
    let input = unsafe { &mut *(user as *mut Input) };
    let list = unsafe { &mut *data.as_ptr() };
    if input.done || input.len == 0 {
        unsafe { *packets.as_ptr() = 0 };
        list.mBuffers[0].mDataByteSize = 0;
        return NEED_MORE_INPUT;
    }
    input.done = true;
    input.description = AudioStreamPacketDescription {
        mStartOffset: 0,
        mVariableFramesInPacket: 0,
        mDataByteSize: input.len as u32,
    };
    list.mNumberBuffers = 1;
    list.mBuffers[0] = AudioBuffer {
        mNumberChannels: 1,
        mDataByteSize: input.len as u32,
        mData: input.data as *mut c_void,
    };
    if !description.is_null() {
        unsafe { *description = &mut input.description };
    }
    unsafe { *packets.as_ptr() = 1 };
    0
}

/// AAC-LC のモノラルを float の PCM にする。
struct Decoder {
    converter: AudioConverterRef,
}

unsafe impl Send for Decoder {}

impl Decoder {
    fn new() -> Result<Self, String> {
        let mut source = AudioStreamBasicDescription {
            mSampleRate: SAMPLE_RATE,
            mFormatID: kAudioFormatMPEG4AAC,
            mFormatFlags: AAC_LC,
            mBytesPerPacket: 0,
            mFramesPerPacket: AAC_FRAME_SAMPLES,
            mBytesPerFrame: 0,
            mChannelsPerFrame: 1,
            mBitsPerChannel: 0,
            mReserved: 0,
        };
        let mut dest = AudioStreamBasicDescription {
            mSampleRate: SAMPLE_RATE,
            mFormatID: kAudioFormatLinearPCM,
            mFormatFlags: kAudioFormatFlagIsFloat | kAudioFormatFlagIsPacked,
            mBytesPerPacket: 4,
            mFramesPerPacket: 1,
            mBytesPerFrame: 4,
            mChannelsPerFrame: 1,
            mBitsPerChannel: 32,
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
        let this = Decoder { converter };
        let mut config = AAC_MONO_COOKIE;
        let status = unsafe {
            AudioConverterSetProperty(
                converter,
                kAudioConverterDecompressionMagicCookie,
                config.len() as u32,
                NonNull::new(config.as_mut_ptr()).unwrap().cast(),
            )
        };
        if status != 0 {
            return Err(format!("AudioConverterSetProperty failed ({status})"));
        }
        Ok(this)
    }

    /// 1 パケットを復号して `out` へ足す。
    fn decode(&mut self, packet: &[u8], out: &mut Vec<f32>) -> Result<(), String> {
        let mut input = Input {
            data: packet.as_ptr(),
            len: packet.len(),
            description: AudioStreamPacketDescription {
                mStartOffset: 0,
                mVariableFramesInPacket: 0,
                mDataByteSize: 0,
            },
            done: false,
        };
        let mut pcm = [0f32; AAC_FRAME_SAMPLES as usize];
        loop {
            let mut list = AudioBufferList {
                mNumberBuffers: 1,
                mBuffers: [AudioBuffer {
                    mNumberChannels: 1,
                    mDataByteSize: std::mem::size_of_val(&pcm) as u32,
                    mData: pcm.as_mut_ptr().cast(),
                }],
            };
            let mut count = AAC_FRAME_SAMPLES;
            let status = unsafe {
                AudioConverterFillComplexBuffer(
                    self.converter,
                    Some(feed_packet),
                    (&mut input as *mut Input).cast(),
                    NonNull::from(&mut count),
                    NonNull::from(&mut list),
                    null_mut(),
                )
            };
            out.extend_from_slice(&pcm[..(count as usize).min(pcm.len())]);
            match status {
                0 if count > 0 => {}
                0 | NEED_MORE_INPUT => return Ok(()),
                e => return Err(format!("AudioConverterFillComplexBuffer failed ({e})")),
            }
        }
    }
}

impl Drop for Decoder {
    fn drop(&mut self) {
        unsafe { AudioConverterDispose(self.converter) };
    }
}

// ── 出力（AUHAL） ──

unsafe extern "C-unwind" fn render(
    refcon: NonNull<c_void>,
    _flags: NonNull<AudioUnitRenderActionFlags>,
    _time: NonNull<AudioTimeStamp>,
    _bus: u32,
    _frames: u32,
    data: *mut AudioBufferList,
) -> i32 {
    let _ = catch_unwind(AssertUnwindSafe(|| {
        let ring = unsafe { &*(refcon.as_ptr() as *const Mutex<Ring>) };
        let list = unsafe { &mut *data };
        let buffers = unsafe {
            std::slice::from_raw_parts_mut(list.mBuffers.as_mut_ptr(), list.mNumberBuffers as usize)
        };
        for (i, b) in buffers.iter_mut().enumerate() {
            if b.mData.is_null() {
                continue;
            }
            let samples = unsafe {
                std::slice::from_raw_parts_mut(b.mData as *mut f32, b.mDataByteSize as usize / 4)
            };
            let channels = (b.mNumberChannels as usize).max(1);
            let frames = samples.len() / channels;
            if i == 0 {
                lock(ring).pop(&mut samples[..frames]);
                expand_channels(samples, frames, channels);
            } else {
                samples.fill(0.0);
            }
        }
    }));
    0
}

/// BlackHole の出力へ、モノラルの PCM を全チャンネルに複製して書く。
/// レートの違いは AUHAL が吸収する。
struct Output {
    unit: AudioUnit,
    ring: *const Mutex<Ring>,
    initialized: bool,
    started: bool,
}

unsafe impl Send for Output {}
unsafe impl Sync for Output {}

impl Output {
    fn start(device: &Device, ring: Arc<Mutex<Ring>>) -> Result<Output, String> {
        let mut this = Output {
            unit: null_mut(),
            ring: Arc::into_raw(ring),
            initialized: false,
            started: false,
        };
        let description = AudioComponentDescription {
            componentType: kAudioUnitType_Output,
            componentSubType: kAudioUnitSubType_HALOutput,
            componentManufacturer: kAudioUnitManufacturer_Apple,
            componentFlags: 0,
            componentFlagsMask: 0,
        };
        let component = unsafe { AudioComponentFindNext(null_mut(), NonNull::from(&description)) };
        if component.is_null() {
            return Err("the HAL output unit is unavailable".into());
        }
        check("AudioComponentInstanceNew", unsafe {
            AudioComponentInstanceNew(component, NonNull::from(&mut this.unit))
        })?;
        let set = |property, scope, value: *const c_void, size: usize| {
            check("AudioUnitSetProperty", unsafe {
                AudioUnitSetProperty(this.unit, property, scope, 0, value, size as u32)
            })
        };
        let id: AudioObjectID = device.id;
        set(
            kAudioOutputUnitProperty_CurrentDevice,
            kAudioUnitScope_Global,
            (&id as *const AudioObjectID).cast(),
            4,
        )?;
        let format = AudioStreamBasicDescription {
            mSampleRate: SAMPLE_RATE,
            mFormatID: kAudioFormatLinearPCM,
            mFormatFlags: kAudioFormatFlagIsFloat | kAudioFormatFlagIsPacked,
            mBytesPerPacket: device.channels * 4,
            mFramesPerPacket: 1,
            mBytesPerFrame: device.channels * 4,
            mChannelsPerFrame: device.channels,
            mBitsPerChannel: 32,
            mReserved: 0,
        };
        set(
            kAudioUnitProperty_StreamFormat,
            kAudioUnitScope_Input,
            (&format as *const AudioStreamBasicDescription).cast(),
            std::mem::size_of::<AudioStreamBasicDescription>(),
        )?;
        let callback = AURenderCallbackStruct {
            inputProc: Some(render),
            inputProcRefCon: this.ring as *mut c_void,
        };
        set(
            kAudioUnitProperty_SetRenderCallback,
            kAudioUnitScope_Global,
            (&callback as *const AURenderCallbackStruct).cast(),
            std::mem::size_of::<AURenderCallbackStruct>(),
        )?;
        check("AudioUnitInitialize", unsafe {
            AudioUnitInitialize(this.unit)
        })?;
        this.initialized = true;
        check("AudioOutputUnitStart", unsafe {
            AudioOutputUnitStart(this.unit)
        })?;
        this.started = true;
        Ok(this)
    }
}

fn check(what: &str, status: i32) -> Result<(), String> {
    if status == 0 {
        Ok(())
    } else {
        Err(format!("{what} failed ({status})"))
    }
}

impl Drop for Output {
    fn drop(&mut self) {
        unsafe {
            if self.started {
                AudioOutputUnitStop(self.unit);
            }
            if self.initialized {
                AudioUnitUninitialize(self.unit);
            }
            if !self.unit.is_null() {
                AudioComponentInstanceDispose(self.unit);
            }
            // 鳴らす側が止まってから手放す。
            drop(Arc::from_raw(self.ring));
        }
    }
}

/// 端末から届いた音を鳴らしている間だけ置く。
pub struct Playback {
    decoder: Mutex<Decoder>,
    ring: Arc<Mutex<Ring>>,
    scratch: Mutex<Vec<f32>>,
    _output: Output,
}

impl Playback {
    pub fn start(device: &Device) -> Result<Playback, String> {
        let ring = Arc::new(Mutex::new(Ring::new(
            SAMPLE_RATE as usize * MAX_QUEUED_MS / 1000,
            START_FRAMES,
        )));
        let decoder = Decoder::new()?;
        let output = Output::start(device, ring.clone())?;
        Ok(Playback {
            decoder: Mutex::new(decoder),
            ring,
            scratch: Mutex::new(Vec::new()),
            _output: output,
        })
    }

    pub fn feed(&self, packet: &[u8]) -> Result<(), String> {
        let mut scratch = lock(&self.scratch);
        scratch.clear();
        lock(&self.decoder).decode(packet, &mut scratch)?;
        lock(&self.ring).push(&scratch);
        Ok(())
    }
}

// ── BlackHole と、それを入力に使っているプロセス ──

#[derive(Clone, Debug)]
pub struct Device {
    pub id: AudioObjectID,
    pub name: String,
    pub channels: u32,
}

fn name_of(device: AudioObjectID) -> Option<String> {
    let raw: *const CFString = hal::scalar(device, kAudioObjectPropertyName, hal::GLOBAL)?;
    let name = unsafe { CFRetained::from_raw(NonNull::new(raw as *mut CFString)?) };
    Some(name.to_string())
}

fn output_channels(device: AudioObjectID) -> u32 {
    let bytes = hal::raw(
        device,
        kAudioDevicePropertyStreamConfiguration,
        kAudioObjectPropertyScopeOutput,
    );
    if bytes.is_empty() {
        return 0;
    }
    // SAFETY: 8 バイト境界の領域に Core Audio が書いた `AudioBufferList`。
    unsafe {
        let list = bytes.as_ptr() as *const AudioBufferList;
        let n = ((*list).mNumberBuffers as usize).min(bytes.len() * 8 / 16);
        std::slice::from_raw_parts((*list).mBuffers.as_ptr(), n)
            .iter()
            .map(|b| b.mNumberChannels)
            .sum()
    }
}

fn all_devices() -> Vec<AudioObjectID> {
    hal::list(hal::SYSTEM, kAudioHardwarePropertyDevices, hal::GLOBAL)
}

/// 名前に BlackHole を含む、出力できる機器。
pub fn blackhole_devices() -> Vec<Device> {
    all_devices()
        .into_iter()
        .filter_map(|id| {
            let name = name_of(id).filter(|n| n.contains("BlackHole"))?;
            let channels = output_channels(id);
            (channels > 0).then_some(Device { id, name, channels })
        })
        .collect()
}

/// BlackHole を入力に使っているプロセス。
pub struct InputUse {
    pub device: Device,
    pub pids: Vec<i32>,
}

/// 機器 → それが指す BlackHole（集約デバイスは、サブデバイスに含む BlackHole）。
fn resolve_map(devices: &[Device], all: &[AudioObjectID]) -> HashMap<AudioObjectID, AudioObjectID> {
    let mut map: HashMap<AudioObjectID, AudioObjectID> =
        devices.iter().map(|d| (d.id, d.id)).collect();
    for &id in all {
        if map.contains_key(&id) {
            continue;
        }
        let subs: Vec<AudioObjectID> = hal::list(
            id,
            kAudioAggregateDevicePropertyActiveSubDeviceList,
            hal::GLOBAL,
        );
        if let Some(bh) = subs.iter().find(|s| devices.iter().any(|d| d.id == **s)) {
            map.insert(id, *bh);
        }
    }
    map
}

/// 入力に BlackHole を使っているプロセスのうち、`own` 以外。最初に見つかった BlackHole を採る。
fn match_users(
    map: &HashMap<AudioObjectID, AudioObjectID>,
    processes: &[(i32, Vec<AudioObjectID>)],
    own: i32,
) -> Option<(AudioObjectID, Vec<i32>)> {
    let mut device = None;
    let mut pids = Vec::new();
    for (pid, inputs) in processes {
        if *pid == own {
            continue;
        }
        if let Some(&bh) = inputs.iter().find_map(|d| map.get(d)) {
            if *device.get_or_insert(bh) == bh {
                pids.push(*pid);
            }
        }
    }
    device.map(|d| (d, pids))
}

pub fn input_users(devices: &[Device], own: i32) -> Option<InputUse> {
    let map = resolve_map(devices, &all_devices());
    let processes: Vec<(i32, Vec<AudioObjectID>)> = hal::list::<AudioObjectID>(
        hal::SYSTEM,
        kAudioHardwarePropertyProcessObjectList,
        hal::GLOBAL,
    )
    .into_iter()
    .filter_map(|p| {
        let pid: i32 = hal::scalar(p, kAudioProcessPropertyPID, hal::GLOBAL)?;
        let inputs = hal::list(
            p,
            kAudioProcessPropertyDevices,
            kAudioObjectPropertyScopeInput,
        );
        Some((pid, inputs))
    })
    .collect();
    let (id, pids) = match_users(&map, &processes, own)?;
    let device = devices.iter().find(|d| d.id == id)?.clone();
    Some(InputUse { device, pids })
}

// ── 共有しているものに、マイクを使っているアプリが含まれるか ──

/// 共有しているもの。
#[derive(Clone, Debug, PartialEq)]
pub enum Shared {
    /// ディスプレイ。画面にあるものは何でも映りうる。
    Display,
    /// アプリ・ウインドウ。持ち主のプロセス。
    Apps(HashSet<i32>),
}

impl Shared {
    /// 使っているプロセス（またはその責任元）が映っていれば `true`。
    pub fn includes(&self, pids: &[i32], responsible: impl Fn(i32) -> i32) -> bool {
        match self {
            Shared::Display => true,
            Shared::Apps(set) => pids
                .iter()
                .any(|p| set.contains(p) || set.contains(&responsible(*p))),
        }
    }

    /// ピッカーが返したフィルターから。判別できなければ、隠すより映す側に倒す。
    pub fn of(filter: &SCContentFilter) -> Shared {
        unsafe {
            match filter.style() {
                SCShareableContentStyle::Application
                    if filter.respondsToSelector(sel!(includedApplications)) =>
                {
                    Shared::Apps(
                        filter
                            .includedApplications()
                            .iter()
                            .map(|a| a.processID())
                            .collect(),
                    )
                }
                SCShareableContentStyle::Window
                    if filter.respondsToSelector(sel!(includedWindows)) =>
                {
                    Shared::Apps(
                        filter
                            .includedWindows()
                            .iter()
                            .filter_map(|w| w.owningApplication())
                            .map(|a| a.processID())
                            .collect(),
                    )
                }
                _ => Shared::Display,
            }
        }
    }
}

/// ヘルパープロセスを起こした、利用者から見たアプリの pid。引けなければ自分自身。
pub fn responsible_pid(pid: i32) -> i32 {
    type Responsible = unsafe extern "C" fn(i32) -> i32;
    static F: OnceLock<Option<Responsible>> = OnceLock::new();
    let f = F.get_or_init(|| {
        symbol(c"responsibility_get_pid_responsible_for_pid")
            .map(|p| unsafe { std::mem::transmute::<*mut c_void, Responsible>(p.as_ptr()) })
    });
    match f {
        Some(f) => match unsafe { f(pid) } {
            r if r > 0 => r,
            _ => pid,
        },
        None => pid,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::screen::audio::Aac;

    #[test]
    fn ring_waits_for_the_start_amount_then_plays() {
        let mut r = Ring::new(100, 4);
        let mut out = [9.0; 3];
        r.push(&[1.0, 2.0, 3.0]);
        r.pop(&mut out);
        assert_eq!(out, [0.0; 3]);
        r.push(&[4.0]);
        r.pop(&mut out);
        assert_eq!(out, [1.0, 2.0, 3.0]);
    }

    #[test]
    fn ring_goes_silent_when_empty_and_waits_again() {
        let mut r = Ring::new(100, 2);
        r.push(&[1.0, 2.0]);
        let mut out = [9.0; 4];
        r.pop(&mut out);
        assert_eq!(out, [1.0, 2.0, 0.0, 0.0]);
        r.push(&[5.0]);
        let mut out = [9.0; 2];
        r.pop(&mut out);
        assert_eq!(out, [0.0, 0.0]);
        r.push(&[6.0]);
        r.pop(&mut out);
        assert_eq!(out, [5.0, 6.0]);
    }

    #[test]
    fn ring_drops_the_oldest_beyond_the_cap() {
        let mut r = Ring::new(3, 1);
        r.push(&[1.0, 2.0, 3.0, 4.0, 5.0]);
        let mut out = [0.0; 3];
        r.pop(&mut out);
        assert_eq!(out, [3.0, 4.0, 5.0]);
    }

    #[test]
    fn mono_is_copied_to_every_channel() {
        let mut buf = [1.0, 2.0, 3.0, 0.0, 0.0, 0.0];
        expand_channels(&mut buf, 3, 2);
        assert_eq!(buf, [1.0, 1.0, 2.0, 2.0, 3.0, 3.0]);
        let mut buf = [1.0, 2.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0];
        expand_channels(&mut buf, 2, 4);
        assert_eq!(buf, [1.0, 1.0, 1.0, 1.0, 2.0, 2.0, 2.0, 2.0]);
        let mut buf = [1.0, 2.0];
        expand_channels(&mut buf, 2, 1);
        assert_eq!(buf, [1.0, 2.0]);
    }

    #[test]
    fn users_exclude_ourselves_and_resolve_aggregates() {
        let map = HashMap::from([(10, 10), (20, 10), (30, 30)]);
        let procs = vec![
            (100, vec![5]),
            (200, vec![1, 20]),
            (300, vec![10]),
            (400, vec![30]),
        ];
        assert_eq!(match_users(&map, &procs, 300), Some((10, vec![200])));
        assert_eq!(match_users(&map, &procs, 200).unwrap().1, vec![300]);
        // 別の BlackHole を使うアプリは数えない
        assert_eq!(
            match_users(&map, &[(400, vec![30]), (200, vec![20])], 1),
            Some((30, vec![400]))
        );
        // 自分だけが使っているときは求めない
        assert_eq!(match_users(&map, &[(300, vec![10])], 300), None);
        assert_eq!(match_users(&map, &[], 1), None);
    }

    #[test]
    fn indicator_follows_the_shared_apps_and_their_responsible_process() {
        let responsible = |pid| if pid == 501 { 500 } else { pid };
        assert!(Shared::Display.includes(&[501], responsible));
        let apps = Shared::Apps(HashSet::from([500]));
        assert!(apps.includes(&[500], responsible));
        assert!(apps.includes(&[501], responsible));
        assert!(!apps.includes(&[502], responsible));
        assert!(!apps.includes(&[], responsible));
        assert!(!Shared::Apps(HashSet::new()).includes(&[501], responsible));
    }

    #[test]
    fn aac_mono_round_trips_through_the_decoder() {
        let mut aac = Aac::with_channels(SAMPLE_RATE, 1).unwrap();
        let tone: Vec<f32> = (0..48_000)
            .map(|i| 0.5 * (i as f32 * 440.0 * std::f32::consts::TAU / 48_000.0).sin())
            .collect();
        let mut packets = Vec::new();
        for chunk in tone.chunks(512) {
            aac.encode(chunk, |p| packets.push(p.to_vec())).unwrap();
        }
        assert!(packets.len() >= 40, "{}", packets.len());
        let mut decoder = Decoder::new().unwrap();
        let mut pcm = Vec::new();
        for p in &packets {
            decoder.decode(p, &mut pcm).unwrap();
        }
        // 1 パケットで 1024 サンプルになる
        assert_eq!(pcm.len(), packets.len() * 1024);
        let peak = pcm.iter().fold(0f32, |m, s| m.max(s.abs()));
        assert!(peak > 0.3 && peak < 0.8, "{peak}");
    }
}
