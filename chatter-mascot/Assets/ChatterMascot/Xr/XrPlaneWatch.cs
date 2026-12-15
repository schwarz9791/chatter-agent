using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using UnityEngine.XR.Management;

namespace ChatterMascot.Xr
{
    /// <summary>
    /// 平面検知の健全さを見て、死んでいれば動かし直す係。あわせて、何が起きたかをログに残す。
    ///
    /// ★ 「死んでいる」＝面は届いているのに、大きさのある面が無い（<see cref="XrPlaneHealth"/>）。
    /// ★ 立て直しはサブシステムの破棄や XR ローダーの作り直しをしない。キャラや板の位置が飛ぶおそれがある。
    ///   マネージャーが古いサブシステムを掴んでいれば掴み直させ、そうでなければ検知モードを入れ直すだけ。
    /// ★ <c>ARPlaneManager</c> は権限が下りてから付くので、遅れて見つける。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class XrPlaneWatch : MonoBehaviour
    {
        private const float SummaryIntervalSeconds = 1f;
        private const float DetectionOffSeconds = 1f;

        private readonly XrPlaneHealth _health = new XrPlaneHealth();
        private ARPlaneManager _manager;
        private (int total, int sized, int tracking, int landable, bool enabled, bool running, PlaneDetectionMode requested, PlaneDetectionMode current, bool sameSubsystem)? _lastSummary;
        private float _nextSummaryAt;
        private bool _summaryNow;
        private float _restoreModeAt = -1f;

        private void OnApplicationFocus(bool focus)
        {
            Debug.Log($"[Mascot] XR plane watch: focus={focus}");
            _summaryNow = true;
        }

        private void OnApplicationPause(bool paused)
        {
            Debug.Log($"[Mascot] XR plane watch: pause={paused}");
            // ★ 平面検知が死ぬきっかけは復帰なので、戻るたびに試行を数え直す。眠っている間の経過を「死んでいる時間」に数えない
            if (!paused) _health.Reset();
            _summaryNow = true;
        }

        private void Update()
        {
            if (_manager == null && !TryGetComponent(out _manager)) return;

            var now = Time.unscaledTime;
            if (_restoreModeAt >= 0f)
            {
                if (now < _restoreModeAt) return;
                _restoreModeAt = -1f;
                _manager.requestedDetectionMode = PlaneDetectionMode.Horizontal;
                Debug.Log("[Mascot] XR plane watch: detection mode restored to Horizontal");
            }

            var total = 0;
            var sized = 0;
            var tracking = 0;
            var landable = 0;
            foreach (var plane in _manager.trackables)
            {
                total++;
                var hasSize = plane.extents.x > 0f && plane.extents.y > 0f;
                if (hasSize) sized++;
                if (plane.trackingState == TrackingState.Tracking) tracking++;
                if (hasSize && XrGrab.CanLandOn(plane)) landable++;
            }

            var subsystem = _manager.subsystem;
            var loaderSubsystem = XRGeneralSettings.Instance?.Manager?.activeLoader?.GetLoadedSubsystem<XRPlaneSubsystem>();
            var sameSubsystem = subsystem != null && ReferenceEquals(subsystem, loaderSubsystem);

            // ★ 毎フレーム文字列を作らないよう、値のまま比べて、出すときだけ組み立てる
            var enabled = _manager.enabled;
            var running = subsystem != null && subsystem.running;
            var requested = _manager.requestedDetectionMode;
            var current = _manager.currentDetectionMode;
            var summary = (total, sized, tracking, landable, enabled, running, requested, current, sameSubsystem);
            if (_summaryNow || (now >= _nextSummaryAt && summary != _lastSummary))
            {
                _summaryNow = false;
                _nextSummaryAt = now + SummaryIntervalSeconds;
                _lastSummary = summary;
                Debug.Log($"[Mascot] XR plane watch: total={total} sized={sized} tracking={tracking} landable={landable} " +
                          $"enabled={enabled} running={running} requested={requested} current={current} " +
                          $"sameAsLoader={sameSubsystem}");
            }

            if (!_health.ShouldRebuild(total, sized, now)) return;

            Debug.Log($"[Mascot] XR plane watch: rebuild attempt {_health.Attempts}/{XrPlaneHealth.MaxAttempts}");
            if (!sameSubsystem)
            {
                Debug.Log("[Mascot] XR plane watch: manager holds a stale subsystem, re-enabling the manager");
                _manager.enabled = false;
                _manager.enabled = true;
            }
            else
            {
                Debug.Log("[Mascot] XR plane watch: toggling detection mode None -> Horizontal");
                _manager.requestedDetectionMode = PlaneDetectionMode.None;
                _restoreModeAt = now + DetectionOffSeconds;
            }
        }
    }
}
