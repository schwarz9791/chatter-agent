//! 共有している間、ホストのディスプレイを真っ黒にする。ガンマだけを落とすので、取得する画像には影響しない。

use std::sync::{Arc, Condvar, Mutex};
use std::thread;
use std::time::Duration;

use objc2_core_graphics::{
    CGDirectDisplayID, CGDisplayRestoreColorSyncSettings, CGGetOnlineDisplayList,
    CGSetDisplayTransferByFormula,
};

/// 抜き差し・スリープ明け・他のアプリによるガンマの上書きに追従する間隔。
// ponytail: OS や他のアプリがガンマを戻すと、最長でこの間隔だけ画面が見える。ディスプレイ構成の変更通知に乗せれば縮められる。
const REAPPLY: Duration = Duration::from_secs(1);
const MAX_DISPLAYS: usize = 32;

/// 生きている間だけ暗くする。落とすと元へ戻す。
pub struct Dimmer {
    state: Arc<(Mutex<bool>, Condvar)>,
}

impl Dimmer {
    pub fn start(log: impl Fn(&str) + Send + 'static) -> Self {
        let state = Arc::new((Mutex::new(false), Condvar::new()));
        let shared = state.clone();
        thread::spawn(move || {
            let (stopped, cv) = &*shared;
            let mut failed = Vec::new();
            let mut guard = stopped.lock().unwrap_or_else(|e| e.into_inner());
            // 停止の判定と暗くする操作を同じ鍵の中で行い、解除の後に暗くし直さない。
            while !*guard {
                darken(&mut failed, &log);
                guard = match cv.wait_timeout(guard, REAPPLY) {
                    Ok((g, _)) => g,
                    Err(e) => e.into_inner().0,
                };
            }
        });
        Dimmer { state }
    }
}

impl Drop for Dimmer {
    fn drop(&mut self) {
        let (stopped, cv) = &*self.state;
        let mut guard = stopped.lock().unwrap_or_else(|e| e.into_inner());
        *guard = true;
        CGDisplayRestoreColorSyncSettings();
        drop(guard);
        cv.notify_all();
    }
}

fn darken(failed: &mut Vec<CGDirectDisplayID>, log: &impl Fn(&str)) {
    let mut ids = [0 as CGDirectDisplayID; MAX_DISPLAYS];
    let mut count = 0u32;
    // SAFETY: 配列と件数の書き込み先は、渡した長さの分だけ有効。
    let err = unsafe { CGGetOnlineDisplayList(MAX_DISPLAYS as u32, ids.as_mut_ptr(), &mut count) };
    if err.0 != 0 {
        return;
    }
    for &id in &ids[..count as usize] {
        let err = CGSetDisplayTransferByFormula(id, 0.0, 0.0, 1.0, 0.0, 0.0, 1.0, 0.0, 0.0, 1.0);
        if err.0 != 0 && !failed.contains(&id) {
            failed.push(id);
            log(&format!("Cannot darken display {id}: CGError {}", err.0));
        }
    }
}
