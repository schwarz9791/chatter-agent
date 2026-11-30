//! 共有している間、Mac をスリープさせない。

use objc2::rc::Retained;
use objc2::runtime::ProtocolObject;
use objc2_foundation::{NSActivityOptions, NSObjectProtocol, NSProcessInfo, NSString};

/// 持っている間だけ、ディスプレイとシステムのアイドルスリープを止める。落とせば終える。
pub struct Activity(Retained<ProtocolObject<dyn NSObjectProtocol>>);

// SAFETY: 終了を渡すだけで、中身に触れない。
unsafe impl Send for Activity {}

impl Activity {
    pub fn begin() -> Self {
        let options = NSActivityOptions::IdleDisplaySleepDisabled
            | NSActivityOptions::IdleSystemSleepDisabled;
        let reason = NSString::from_str("Sharing the screen to a device");
        Activity(NSProcessInfo::processInfo().beginActivityWithOptions_reason(options, &reason))
    }
}

impl Drop for Activity {
    fn drop(&mut self) {
        // SAFETY: `begin` が返したトークンで、一度しか終えない。
        unsafe { NSProcessInfo::processInfo().endActivity(&self.0) };
    }
}
