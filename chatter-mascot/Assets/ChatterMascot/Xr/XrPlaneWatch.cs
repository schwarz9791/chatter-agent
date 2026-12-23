using System.Collections;
using System.Collections.Generic;
using ChatterMascot.Ui;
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
    /// ★ 立て直しは、ランタイムの平面トラッカーを作り直す（→ <see cref="Rebuild"/>）。OpenXR のセッションと
    ///   XR Origin には触らない。キャラや板の位置が飛ぶおそれがある。
    /// ★ <c>ARPlaneManager</c> は権限が下りてから付くので、遅れて見つける。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class XrPlaneWatch : MonoBehaviour
    {
        private const float SummaryIntervalSeconds = 1f;

        /// <summary>
        /// 前のトラッカーを破棄してから、次のトラッカーで面を取り始めるまでの時間。
        /// ★ 空けないと、システムは使う人が居なくなったことに気づかず、平面検知を止めないまま使い回す。
        /// </summary>
        private const float DetectionOffSeconds = 1f;

        private readonly XrPlaneHealth _health = new XrPlaneHealth();
        private ARPlaneManager _manager;
        private (int total, int sized, int tracking, int landable, bool enabled, bool running, PlaneDetectionMode requested, PlaneDetectionMode current, bool sameSubsystem)? _lastSummary;
        private float _nextSummaryAt;
        private bool _summaryNow;
        private bool _rebuilding;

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
            if (_rebuilding) return;
            if (_manager == null && !TryGetComponent(out _manager)) return;

            var now = Time.unscaledTime;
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

            if (_health.ShouldRebuild(total, sized, now))
            {
                Debug.Log($"[Mascot] XR plane watch: rebuild attempt {_health.Attempts}/{XrPlaneHealth.MaxAttempts}");
                StartCoroutine(Rebuild());
            }
            else if (_health.TakeGaveUp(now))
            {
                Debug.LogWarning("[Mascot] XR plane watch: planes did not come back after all rebuild attempts");
                DeviceToast.Show(UiText.For(Application.systemLanguage).XrPlanesLost);
            }
        }

        /// <summary>ランタイムの平面トラッカーを作り直して、検知を再開する。</summary>
        private IEnumerator Rebuild()
        {
            _rebuilding = true;

            // ★ 先に面を全部消す。マネージャーは、サブシステムを差し替えただけでは前の面を捨てない。
            //   マネージャーの Update との前後が決まっていないので、2 フレーム待つ
            _manager.requestedDetectionMode = PlaneDetectionMode.None;
            yield return null;
            yield return null;

            _manager.enabled = false;
            RecreateSubsystems();
            // ★ トラッカーが作られるのは、マネージャーが次に面を取りに行ったとき
            yield return new WaitForSecondsRealtime(DetectionOffSeconds);

            _manager.requestedDetectionMode = PlaneDetectionMode.Horizontal;
            _manager.enabled = true;
            _rebuilding = false;
        }

        /// <summary>
        /// セッションと平面のサブシステムを作り直す。<b>マネージャーを無効にしてから呼ぶこと。</b>
        ///
        /// ★ トラッカーを破棄するのは、平面ではなくセッションのサブシステム。平面の方だけ作り直しても、
        ///   検知モードを入れ直しても、同じトラッカーを使い続ける。
        /// ★ <b>平面 → セッションの順に破棄し、セッション → 平面の順に作る。</b> 平面のサブシステムは
        ///   破棄されたトラッカーを掴んだままになるので、間で面を取りに行かせるとネイティブで落ちうる。
        /// ★ OpenXR のセッションは作り直さない。<c>ARSession</c> を置くようにしたら、それも
        ///   無効 → 有効にして新しいサブシステムを掴ませること。
        /// </summary>
        private void RecreateSubsystems()
        {
            var loader = XRGeneralSettings.Instance?.Manager?.activeLoader as XRLoaderHelper;
            var session = loader != null ? loader.GetLoadedSubsystem<XRSessionSubsystem>() : null;
            var plane = loader != null ? loader.GetLoadedSubsystem<XRPlaneSubsystem>() : null;
            if (session == null || plane == null)
            {
                Debug.LogWarning("[Mascot] XR plane watch: cannot recreate the plane tracker " +
                                 $"(session={session != null} plane={plane != null})");
                return;
            }

            var sessionId = session.subsystemDescriptor.id;
            var planeId = plane.subsystemDescriptor.id;
            loader.DestroySubsystem<XRPlaneSubsystem>();
            loader.DestroySubsystem<XRSessionSubsystem>();
            loader.CreateSubsystem<XRSessionSubsystemDescriptor, XRSessionSubsystem>(
                new List<XRSessionSubsystemDescriptor>(), sessionId);
            loader.CreateSubsystem<XRPlaneSubsystemDescriptor, XRPlaneSubsystem>(
                new List<XRPlaneSubsystemDescriptor>(), planeId);
            Debug.Log($"[Mascot] XR plane watch: recreated the plane tracker leftover={_manager.trackables.count}");
        }
    }
}
