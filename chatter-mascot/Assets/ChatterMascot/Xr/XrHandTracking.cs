using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.Android;
using UnityEngine.XR.Hands;
using UnityEngine.XR.Hands.Gestures;
using UnityEngine.XR.Hands.OpenXR;

namespace ChatterMascot.Xr
{
    /// <summary>
    /// <c>XRHandSubsystem</c> から手の関節姿勢を読む唯一の場所。<see cref="XrSettingsBridge"/> が
    /// 毎フレーム <see cref="Tick"/> を呼び、開いた手のひらを自分が見ているかどうかを判定する。
    ///
    /// ★ <b>つまみ判定・押す操作にはここを使わない。</b> <see cref="XrGrab"/> が読む aim レイ・pinchValue の
    ///   ままにする——ここが読むのは、手のひらのメニューを出すかどうかを決める手のひらの向き・
    ///   視野との位置関係・指の開き具合だけ。
    ///
    /// ★ <b>subsystem は許可が下りるまで走らせない。</b> <c>HandTracking.
    ///   automaticallyInitializeSubsystem</c> を <c>SubsystemRegistration</c> の時点で false にし、
    ///   <c>HAND_TRACKING</c> の許可（<see cref="XrGrab"/> が起動時にまとめて要求する）が下りてから
    ///   <c>EnsureSubsystemInitialized()</c> を呼ぶ。未許可のまま走らせるとランタイムが毎フレーム
    ///   エラーを出す。
    /// </summary>
    internal sealed class XrHandTracking
    {
        /// <summary>
        /// 手のひらの法線（ローカル -Y）。<c>Unity.XR.Hands</c> の
        /// <c>Gestures.XRHandOrientationUtility.GetHandAxisDirection</c> が Palm Direction を
        /// <c>rootRotation * (0,-1,0)</c> として求めており、Thumb Direction と違って左右で
        /// 符号を変えていない——関節ごとの姿勢もプロバイダが同じ規約へ変換したものなので、
        /// Palm / Wrist の関節姿勢にもそのまま使える。
        /// </summary>
        private static readonly Vector3 PalmNormalLocal = Vector3.down;

        /// <summary>手のひらボタンを、手のひらから頭側へ離す距離（メートル）。既定値。</summary>
        private const float ButtonOffsetMeters = 0.06f;

        /// <summary>指の曲がり具合を見る指（親指は除く）。</summary>
        private static readonly XRHandFingerID[] CurlFingers =
        {
            XRHandFingerID.Index, XRHandFingerID.Middle, XRHandFingerID.Ring, XRHandFingerID.Little,
        };

        /// <summary>許可の確認を間引く間隔（秒）。既定値。</summary>
        private const double PermissionCheckIntervalSeconds = 1.0;

        private bool _subsystemRequested;

        /// <summary>次に許可を確認してよい時刻。<see cref="EnsureSubsystem"/> が進める。</summary>
        private double _nextPermissionCheckAt = double.NegativeInfinity;
        // ★ 左右それぞれ、3 つの判定ごとにヒステリシスの状態を持つ（向き・視線・開き具合）
        private readonly bool[] _facing = new bool[2];
        private readonly bool[] _inView = new bool[2];
        private readonly bool[] _open = new bool[2];
        private readonly float[] _viewRadius = new float[2];
        private readonly float[] _yaw = new float[2];
        private readonly float[] _pitch = new float[2];
        private readonly Vector3[] _buttonPosition = new Vector3[2];
        private readonly Quaternion[] _buttonRotation = new Quaternion[2];
        private readonly double[] _lastJointTrackedAt = { double.NegativeInfinity, double.NegativeInfinity };

        /// <summary>手のひらの向きの判定に使える状態か（<see cref="XrMenuRules.HandTrackingAvailable"/>）。</summary>
        public bool TrackingAvailable { get; private set; }

        /// <summary>
        /// 開いた手のひらを自分（頭）へ向け、かつそれを見ているか。向き・視線・開き具合の
        /// 3 つの判定が全部通っている手が 1 つでもあること。
        /// </summary>
        public bool PalmRaised => PalmHand >= 0;

        /// <summary>ボタンを載せている手（0 = 左、1 = 右）。<see cref="PalmRaised"/> でなければ -1。</summary>
        public int PalmHand { get; private set; } = -1;

        /// <summary>手のひらボタンのワールド位置。<see cref="PalmRaised"/> のときだけ意味を持つ。</summary>
        public Vector3 ButtonPosition { get; private set; }

        /// <summary>手のひらボタンのワールド回転。</summary>
        public Quaternion ButtonRotation { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void SuppressAutomaticInitialization()
        {
            // ★ 許可が下りるまで subsystem を走らせない（docs の既定パターン）。ここは対象外の
            //   プラットフォームではアセンブリごと存在しないので、常にこの分岐だけでよい。
            HandTracking.automaticallyInitializeSubsystem = false;
        }

        /// <summary>毎フレーム呼ぶ。関節が読めた・読めなかったに関わらず、判定結果を更新する。</summary>
        public void Tick(XROrigin origin, double now)
        {
            EnsureSubsystem(now);

            var subsystem = HandTracking.subsystem;
            var running = subsystem != null && subsystem.running;

            if (running && origin != null && origin.CameraFloorOffsetObject != null && origin.Camera != null)
            {
                var offset = origin.CameraFloorOffsetObject.transform;
                var head = origin.Camera.transform;

                // ★ 左右を別々に判定する。片手の手のひらを向け、もう片方の手でつまんで押すのが
                //   本来の使い方なので、どちらかを優先すると向けた側を見落とす
                UpdateHand(0, subsystem.leftHand, offset, head, now);
                UpdateHand(1, subsystem.rightHand, offset, head, now);
            }

            // ★ 見失いは手ごとに見る。もう片方の手が見えているだけで、消えた手の
            //   判定が残り続けないようにする
            var available = false;
            for (var i = 0; i < _facing.Length; i++)
            {
                if (XrMenuRules.HandTrackingAvailable(now, _lastJointTrackedAt[i]))
                {
                    available = true;
                    continue;
                }
                _facing[i] = false;
                _inView[i] = false;
                _open[i] = false;
            }
            // ★ 両手が通ったら前フレームの手を保ち、無ければより正面で見ている方にボタンを載せる
            var anchor = XrMenuRules.PalmAnchorHand(PalmHand, Passes(0), _viewRadius[0], Passes(1), _viewRadius[1]);
            if (available != TrackingAvailable)
            {
                Debug.Log($"[Mascot] XR: hand joints → {(available ? "available" : "unavailable")}");
            }
            TrackingAvailable = available;
            LogRaisedTransition(anchor, now);
            PalmHand = anchor;

            if (anchor >= 0)
            {
                ButtonPosition = _buttonPosition[anchor];
                ButtonRotation = _buttonRotation[anchor];
            }
        }

        private bool Passes(int index) => _facing[index] && _inView[index] && _open[index];

        /// <summary>出す・下ろすの切り替わりだけログに出す。閾値を実機のログから詰められるように。</summary>
        private void LogRaisedTransition(int anchor, double now)
        {
            var raised = anchor >= 0;
            if (raised == PalmRaised) return;
            if (raised)
            {
                Debug.Log($"[Mascot] XR: palm raised hand={HandLabel(anchor)} yaw={_yaw[anchor]:F1} pitch={_pitch[anchor]:F1}");
                return;
            }
            // ★ 呼ぶのは PalmHand を更新する前なので、下ろす直前まで載せていた手を指す
            var i = PalmHand;
            if (!XrMenuRules.HandTrackingAvailable(now, _lastJointTrackedAt[i]))
            {
                Debug.Log($"[Mascot] XR: palm lowered hand={HandLabel(i)} reason=lost");
                return;
            }
            Debug.Log($"[Mascot] XR: palm lowered hand={HandLabel(i)} reason=gates facing={(_facing[i] ? 1 : 0)} inView={(_inView[i] ? 1 : 0)} " +
                      $"open={(_open[i] ? 1 : 0)} yaw={_yaw[i]:F1} pitch={_pitch[i]:F1}");
        }

        private static string HandLabel(int index) => index == 0 ? "L" : "R";

        private void UpdateHand(int index, XRHand hand, Transform offset, Transform head, double now)
        {
            // ★ 関節が取れなかった手は、猶予のあいだ直前の向きをそのまま保つ
            if (!TryGetPalmPose(hand, offset, out var pose)) return;

            _lastJointTrackedAt[index] = now;

            var normal = pose.rotation * PalmNormalLocal;
            var toHead = (head.position - pose.position).normalized;
            _facing[index] = XrMenuRules.IsPalmFacingSelf(_facing[index], Vector3.Dot(normal, toHead));

            // ★ 頭の後ろ側にある手は視野の外
            var local = head.InverseTransformPoint(pose.position);
            if (local.z > 0f)
            {
                _yaw[index] = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
                _pitch[index] = Mathf.Atan2(local.y, local.z) * Mathf.Rad2Deg;
                _inView[index] = XrMenuRules.IsPalmInView(_inView[index], _yaw[index], _pitch[index]);
                _viewRadius[index] = XrMenuRules.ViewRadius(false, _yaw[index], _pitch[index]);
            }
            else
            {
                _yaw[index] = float.NaN;
                _pitch[index] = float.NaN;
                _inView[index] = false;
                _viewRadius[index] = float.PositiveInfinity;
            }
            _open[index] = XrMenuRules.IsPalmOpen(_open[index], MeanCurl(hand));

            _buttonPosition[index] = pose.position + toHead * ButtonOffsetMeters;
            // ★ 歯車と同じく、見た目はカメラの向きへ揃えるだけ（常にユーザーへ正対させる）
            _buttonRotation[index] = head.rotation;
        }

        /// <summary>
        /// 親指を除く 4 本の曲がり具合の平均。1 本も読めなければ 0（開いている扱い）——
        /// 指の関節を返さない端末でも、手のひらのメニューは出す。
        /// </summary>
        private static float MeanCurl(XRHand hand)
        {
            var sum = 0f;
            var count = 0;
            foreach (var finger in CurlFingers)
            {
                if (!hand.CalculateFingerShape(finger, XRFingerShapeTypes.FullCurl).TryGetFullCurl(out var curl)) continue;
                sum += curl;
                count++;
            }
            return count > 0 ? sum / count : 0f;
        }

        private void EnsureSubsystem(double now)
        {
            if (_subsystemRequested) return;
            // ★ XrGrab.Start と同じ理由でプラットフォームを絞る（Editor では許可の概念が無い）
            if (Application.platform != RuntimePlatform.Android) return;

            // ★ HasUserAuthorizedPermission は JNI 呼び出しで、毎フレーム呼ぶと積み重なる。
            //   許可はシステム設定から後で下りることもあるので確認自体はやめず、間隔だけ空ける
            if (now < _nextPermissionCheckAt) return;
            _nextPermissionCheckAt = now + PermissionCheckIntervalSeconds;
            if (!Permission.HasUserAuthorizedPermission(XrGrab.HandTrackingPermission)) return;

            _subsystemRequested = true;
            HandTracking.EnsureSubsystemInitialized();
            Debug.Log("[Mascot] XR: started the HandTracking subsystem for the palm menu");
        }

        /// <summary>Palm の関節姿勢（取れなければ Wrist）をワールド空間で返す。手が追跡されていない・
        /// どちらの関節も取れなければ false。</summary>
        private static bool TryGetPalmPose(XRHand hand, Transform offset, out Pose worldPose)
        {
            worldPose = default;
            if (!hand.isTracked) return false;

            if (!hand.GetJoint(XRHandJointID.Palm).TryGetPose(out var localPose) &&
                !hand.GetJoint(XRHandJointID.Wrist).TryGetPose(out localPose))
            {
                return false;
            }

            // ★ offset（CameraFloorOffsetObject）基準の変換。XrGrab.ReadAimRay の
            //   TransformPoint/TransformDirection と同じ空間の扱い
            worldPose = offset.TransformPose(localPose);
            return true;
        }
    }
}
