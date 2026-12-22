//! どの共有の窓にも付かずに出るパネル（Raycast・Spotlight など）を、出ている間だけ一時的な共有として送る。
//! パネルは最前面のアプリを変えずにキーのフォーカスだけを受けるので、そのずれで見分ける
//! （→ docs/knowledge/agent.md「どの窓にも付かずに出るパネルは、キーのフォーカスで見分ける」）。

use std::sync::Arc;
use std::thread;
use std::time::Duration;

use objc2::rc::autoreleasepool;
use objc2_app_kit::NSRunningApplication;

use super::control::Rect;
use super::{ax, control, crop, sizing, windows, Hub, Origin, Refused, Share};
use crate::server::lock;

const POLL: Duration = Duration::from_millis(250);
/// 移したパネルの位置が変わるのを待つ間隔と回数。
const MOVE_POLL: Duration = Duration::from_millis(20);
const MOVE_CHECKS: usize = 10;

/// 今のキーのフォーカスの見え方。
#[derive(Clone, Copy, Debug, PartialEq)]
enum Seen {
    /// フォーカスのアプリか窓が引けない。出た直後などに一瞬起こるので、判断に使わない。
    Unknown,
    /// パネルの候補でない。
    Other,
    Panel {
        id: u32,
        rect: Rect,
    },
}

/// 見張りの状態。
#[derive(Default)]
struct Watch {
    last: Option<(u32, Rect)>,
    /// 始めた（または始めようとした）パネル。フォーカスが残ったまま共有だけが消えても、始め直さない。
    started: Option<u32>,
}

impl Watch {
    /// `current` は今ある一時的な共有の窓。戻りは `(やめる窓, 始める窓)`。
    /// 出た直後は大きさが落ち着かないパネルがあるので、同じ矩形が続いてから始める。
    fn step(&mut self, seen: Seen, current: Option<u32>) -> (Option<u32>, Option<u32>) {
        let stop = match (current, seen) {
            (Some(c), Seen::Other) => Some(c),
            (Some(c), Seen::Panel { id, .. }) if id != c => Some(c),
            _ => None,
        };
        let mut start = None;
        match seen {
            Seen::Panel { id, rect } => {
                if self.started != Some(id) {
                    self.started = None;
                    if self.last == Some((id, rect)) && current != Some(id) {
                        start = Some(id);
                        self.started = start;
                    }
                }
                self.last = Some((id, rect));
            }
            Seen::Other => {
                self.started = None;
                self.last = None;
            }
            Seen::Unknown => {}
        }
        (stop, start)
    }
}

/// `current` は今ある一時的な共有の窓。
fn look(current: Option<u32>) -> Seen {
    let Some(pid) = ax::focused_application() else {
        return Seen::Unknown;
    };
    if pid == std::process::id() as i32 {
        return Seen::Other;
    }
    let Some(active) = autoreleasepool(|_| {
        NSRunningApplication::runningApplicationWithProcessIdentifier(pid).map(|a| a.isActive())
    }) else {
        return Seen::Unknown;
    };
    // 最前面のアプリの窓は拾わない。ただし共有中のパネルは、触ったことで持ち主が前面になっても続ける
    if active && current.is_none() {
        return Seen::Other;
    }
    let Some(id) = ax::focused_window(pid) else {
        return Seen::Unknown;
    };
    if active && current != Some(id) {
        return Seen::Other;
    }
    match control::layer_and_rect(id) {
        // 出入りの動きの間だけディスプレイ全体の大きさになるパネルがある。落ち着くまで決めない
        Some((layer, rect)) if layer > 0 && crop::covers_display(rect) => Seen::Unknown,
        Some((layer, rect)) if layer > 0 => Seen::Panel { id, rect },
        _ => Seen::Other,
    }
}

impl Hub {
    /// 視聴者が居る間、パネルの出入りを見張り続ける。
    pub(super) fn panel_watch(self: &Arc<Self>, generation: u64) {
        let hub = self.clone();
        thread::spawn(move || {
            let mut watch = Watch::default();
            while hub.is_viewer(generation) {
                hub.panel_sync(&mut watch);
                thread::sleep(POLL);
            }
        });
    }

    fn panel_sync(self: &Arc<Self>, watch: &mut Watch) {
        let (permanent, transient) = {
            let shares = lock(&self.shares);
            let permanent = shares.iter().any(Share::anchors_panel);
            let transient = shares
                .iter()
                .find(|s| s.transient)
                .map(|s| (s.stream, s.window_id));
            (permanent, transient)
        };
        if !permanent {
            *watch = Watch::default();
            // ウインドウの共有が無くなったら、パネルだけを残さない
            if let Some((stream, _)) = transient {
                self.log(&format!(
                    "Panel share stopped: stream {stream} no other share"
                ));
                self.stop_one(stream);
            }
            return;
        }
        if !windows::permitted() || !crate::accessibility_trusted() {
            *watch = Watch::default();
            return;
        }
        let current = transient.and_then(|(_, window)| window);
        let (stop, start) = watch.step(look(current), current);
        if let (Some(_), Some((stream, _))) = (stop, transient) {
            self.log(&format!("Panel share stopped: stream {stream} focus moved"));
            self.stop_one(stream);
        }
        if let Some(id) = start {
            self.start_panel(id);
        }
    }

    /// パネルを、収まる画面のうち今より倍率の高いものへ移す。文字の細かさは、置かれた画面の倍率で描いた時点で決まる。
    /// 出たときに 1 回だけ動かす。閉じても元へは戻さない（次に出る所は、パネルのアプリが決める）。
    fn move_panel_to_denser_screen(&self, id: u32) {
        let (Some(pid), Some((_, rect))) = (ax::focused_application(), control::layer_and_rect(id))
        else {
            return;
        };
        let Some(at) = sizing::denser_position(rect, &sizing::screen_areas(&self.app)) else {
            return;
        };
        // 取得は、始めたときの位置から画面と倍率を決めるので、移ってから始める
        let moved = ax::set_position(pid, id, at)
            && (0..MOVE_CHECKS).any(|_| {
                thread::sleep(MOVE_POLL);
                control::layer_and_rect(id).is_some_and(|(_, r)| r != rect)
            });
        self.log(&format!(
            "Panel {} to the denser screen: window {id} ({}, {}) -> ({}, {})",
            if moved { "moved" } else { "did not move" },
            rect.x,
            rect.y,
            at.0,
            at.1
        ));
    }

    fn start_panel(self: &Arc<Self>, id: u32) {
        self.move_panel_to_denser_screen(id);
        let Some(content) = windows::shareable() else {
            self.log("Panel share was not started: cannot list shareable content");
            return;
        };
        let Some(window) = windows::find_window(&content, id) else {
            self.log("Panel share was not started: the window no longer exists");
            return;
        };
        let capture = Arc::new(super::Capture::new(self.app.clone(), self.clone()));
        match self.install_share(&capture, Origin::Panel { window: id }) {
            Ok(()) => {
                self.changed();
                self.start_window(&capture, &window, &content);
                let stream = lock(&self.shares)
                    .iter()
                    .find(|s| Arc::ptr_eq(&s.capture, &capture))
                    .map(|s| s.stream);
                self.log(&format!(
                    "Panel share started: stream {} window {id}",
                    stream.unwrap_or(0)
                ));
            }
            Err(Refused::Full) => {
                self.log("Panel share was not started: a panel is already shared")
            }
            Err(Refused::AlreadyShared) => {
                self.log("Panel share was not started: the window is already shared");
            }
            Err(Refused::Superseded) => {}
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn r(w: f64) -> Rect {
        Rect {
            x: 0.0,
            y: 0.0,
            w,
            h: 100.0,
        }
    }

    fn panel(id: u32, w: f64) -> Seen {
        Seen::Panel { id, rect: r(w) }
    }

    #[test]
    fn starts_after_the_same_rect_twice() {
        let mut w = Watch::default();
        assert_eq!(w.step(panel(1, 500.0), None), (None, None));
        assert_eq!(w.step(panel(1, 500.0), None), (None, Some(1)));
    }

    #[test]
    fn does_not_start_while_the_rect_changes() {
        let mut w = Watch::default();
        assert_eq!(w.step(panel(1, 3840.0), None), (None, None));
        assert_eq!(w.step(panel(1, 520.0), None), (None, None));
        assert_eq!(w.step(panel(1, 520.0), None), (None, Some(1)));
    }

    #[test]
    fn unknown_does_not_stop() {
        let mut w = Watch::default();
        assert_eq!(w.step(Seen::Unknown, Some(1)), (None, None));
    }

    #[test]
    fn unknown_keeps_the_watch_state() {
        let mut w = Watch::default();
        w.step(panel(1, 500.0), None);
        assert_eq!(w.step(panel(1, 500.0), None), (None, Some(1)));
        assert_eq!(w.step(Seen::Unknown, None), (None, None));
        w.step(panel(1, 500.0), None);
        assert_eq!(w.step(panel(1, 500.0), None), (None, None));
    }

    #[test]
    fn other_stops() {
        let mut w = Watch::default();
        assert_eq!(w.step(Seen::Other, Some(1)), (Some(1), None));
    }

    #[test]
    fn moving_from_a_to_b_stops_a_then_starts_b() {
        let mut w = Watch::default();
        assert_eq!(w.step(panel(2, 500.0), Some(1)), (Some(1), None));
        assert_eq!(w.step(panel(2, 500.0), None), (None, Some(2)));
    }

    #[test]
    fn does_not_restart_when_the_share_is_gone_but_focus_stays() {
        let mut w = Watch::default();
        w.step(panel(1, 500.0), None);
        assert_eq!(w.step(panel(1, 500.0), None), (None, Some(1)));
        assert_eq!(w.step(panel(1, 500.0), None), (None, None));
        assert_eq!(w.step(panel(1, 500.0), None), (None, None));
    }

    #[test]
    fn reopening_with_the_same_id_starts_again() {
        let mut w = Watch::default();
        w.step(panel(1, 500.0), None);
        assert_eq!(w.step(panel(1, 500.0), None), (None, Some(1)));
        assert_eq!(w.step(Seen::Other, Some(1)), (Some(1), None));
        w.step(panel(1, 500.0), None);
        assert_eq!(w.step(panel(1, 500.0), None), (None, Some(1)));
    }
}
