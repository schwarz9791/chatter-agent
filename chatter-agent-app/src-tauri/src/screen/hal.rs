//! Core Audio のプロパティ問い合わせ。

use std::mem::{size_of, MaybeUninit};
use std::ptr::{null, NonNull};

use objc2_core_audio::{
    kAudioHardwarePropertyTranslatePIDToProcessObject, kAudioObjectPropertyElementMain,
    kAudioObjectPropertyScopeGlobal, kAudioObjectSystemObject, AudioObjectGetPropertyData,
    AudioObjectGetPropertyDataSize, AudioObjectID, AudioObjectPropertyAddress,
};

pub const SYSTEM: AudioObjectID = kAudioObjectSystemObject as AudioObjectID;
pub const GLOBAL: u32 = kAudioObjectPropertyScopeGlobal;

fn address(selector: u32, scope: u32) -> AudioObjectPropertyAddress {
    AudioObjectPropertyAddress {
        mSelector: selector,
        mScope: scope,
        mElement: kAudioObjectPropertyElementMain,
    }
}

/// 固定長の値を 1 つ読む。読めなければ `None`。
pub fn scalar<T: Copy>(object: AudioObjectID, selector: u32, scope: u32) -> Option<T> {
    let mut address = address(selector, scope);
    let mut size = size_of::<T>() as u32;
    let mut out = MaybeUninit::<T>::zeroed();
    let status = unsafe {
        AudioObjectGetPropertyData(
            object,
            NonNull::from(&mut address),
            0,
            null(),
            NonNull::from(&mut size),
            NonNull::new(out.as_mut_ptr())?.cast(),
        )
    };
    (status == 0 && size as usize == size_of::<T>()).then(|| unsafe { out.assume_init() })
}

/// 可変長の配列を読む。読めなければ空。
pub fn list<T: Copy>(object: AudioObjectID, selector: u32, scope: u32) -> Vec<T> {
    let mut address = address(selector, scope);
    let mut size = 0u32;
    let status = unsafe {
        AudioObjectGetPropertyDataSize(
            object,
            NonNull::from(&mut address),
            0,
            null(),
            NonNull::from(&mut size),
        )
    };
    let count = size as usize / size_of::<T>();
    if status != 0 || count == 0 {
        return Vec::new();
    }
    let mut out = Vec::<T>::with_capacity(count);
    let Some(buffer) = NonNull::new(out.as_mut_ptr()) else {
        return Vec::new();
    };
    let mut size = (count * size_of::<T>()) as u32;
    let status = unsafe {
        AudioObjectGetPropertyData(
            object,
            NonNull::from(&mut address),
            0,
            null(),
            NonNull::from(&mut size),
            buffer.cast(),
        )
    };
    if status != 0 {
        return Vec::new();
    }
    unsafe { out.set_len((size as usize / size_of::<T>()).min(count)) };
    out
}

/// 8 バイト境界の生のバイト列。`AudioBufferList` のような可変長の構造体を読む。
pub fn raw(object: AudioObjectID, selector: u32, scope: u32) -> Vec<u64> {
    list::<u64>(object, selector, scope)
}

/// プロセスの ID に対応するプロセスオブジェクト。まだ Core Audio に現れていなければ `None`。
pub fn process_object(pid: i32) -> Option<AudioObjectID> {
    let mut address = address(
        kAudioHardwarePropertyTranslatePIDToProcessObject,
        kAudioObjectPropertyScopeGlobal,
    );
    let mut qualifier = pid;
    let mut size = size_of::<AudioObjectID>() as u32;
    let mut out: AudioObjectID = 0;
    let status = unsafe {
        AudioObjectGetPropertyData(
            SYSTEM,
            NonNull::from(&mut address),
            size_of::<i32>() as u32,
            (&mut qualifier as *mut i32).cast_const().cast(),
            NonNull::from(&mut size),
            NonNull::from(&mut out).cast(),
        )
    };
    (status == 0 && out != 0).then_some(out)
}
