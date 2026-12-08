using ChatterMascot.Xr;
using NUnit.Framework;
using UnityEngine;

namespace ChatterMascot.Tests
{
    /// <summary>
    /// <see cref="XrGrabRules.IsPinching"/> のヒステリシス、<see cref="XrGrabRules.HeldDistance"/> の
    /// 奥行き、<see cref="XrGrabRules.TryYawToFace"/> のヨー。
    /// </summary>
    [TestFixture]
    public sealed class XrGrabRulesTests
    {
        private const float Tolerance = 1e-4f;

        [Test]
        public void EntersPinchOnlyAtOrAboveTheEnterThreshold()
        {
            Assert.That(XrGrabRules.IsPinching(false, XrGrabRules.PinchEnterValue), Is.True);
            Assert.That(XrGrabRules.IsPinching(false, XrGrabRules.PinchEnterValue - 0.001f), Is.False);
        }

        [Test]
        public void ExitsPinchOnlyBelowTheExitThreshold()
        {
            Assert.That(XrGrabRules.IsPinching(true, XrGrabRules.PinchExitValue), Is.True);
            Assert.That(XrGrabRules.IsPinching(true, XrGrabRules.PinchExitValue - 0.001f), Is.False);
        }

        /// <summary>入りと抜けの間（ヒステリシス帯）では、直前の状態を保つ。</summary>
        [Test]
        public void HoldsThePreviousStateInsideTheHysteresisBand()
        {
            var midBand = (XrGrabRules.PinchEnterValue + XrGrabRules.PinchExitValue) / 2f;
            Assert.That(XrGrabRules.IsPinching(true, midBand), Is.True);
            Assert.That(XrGrabRules.IsPinching(false, midBand), Is.False);
        }

        private static readonly Vector3[] FromPoints =
        {
            Vector3.zero,
            new Vector3(0.3f, 1.5f, -0.2f),
            new Vector3(-1f, 0.9f, 2f),
        };

        [TestCase(0f, 1f)]    // +Z
        [TestCase(1f, 0f)]    // +X
        [TestCase(0f, -1f)]   // -Z
        [TestCase(-1f, 0f)]   // -X
        [TestCase(1f, 1f)]    // 斜め
        [TestCase(-1f, -1f)]  // 斜め
        [TestCase(-1f, 1f)]   // 斜め
        [TestCase(1f, -1f)]   // 斜め
        public void YawFacesTheHorizontalDirectionToTheTarget(float dx, float dz)
        {
            foreach (var from in FromPoints)
            {
                // 高さも変えて、水平方向だけが効くことを確かめる
                var to = from + new Vector3(dx, 2.5f, dz);
                var ok = XrGrabRules.TryYawToFace(from, to, out var yaw);
                Assert.That(ok, Is.True);

                // ★ 期待値を実装と同じ式で組まないこと（XrPlacementTests と同じ方針）。
                //   「ローカル −Z（Vector3.back）を yaw で回すと、水平方向が to を向く」という
                //   不変条件で検査する。
                var facing = Quaternion.Euler(0f, yaw, 0f) * Vector3.back;
                var expected = new Vector3(dx, 0f, dz).normalized;
                Assert.That(Vector3.Distance(facing, expected), Is.LessThan(Tolerance));
            }
        }

        [Test]
        public void YawIsUndefinedWhenTheTargetIsDirectlyAboveOrBelow()
        {
            var from = new Vector3(1f, 0f, 2f);

            Assert.That(XrGrabRules.TryYawToFace(from, from + Vector3.up * 3f, out _), Is.False);
            Assert.That(XrGrabRules.TryYawToFace(from, from + Vector3.down * 3f, out _), Is.False);
        }

        [Test]
        public void ReachDoesNotChangeWhenTheHandRotatesAroundTheReachOrigin()
        {
            var head = new Vector3(0.3f, 1.6f, -0.2f);
            var origin = head + Vector3.down * XrGrabRules.ReachOriginDropMeters;
            var expected = XrGrabRules.Reach(head, origin + Vector3.forward * 0.5f);
            foreach (var direction in new[] { Vector3.up, Vector3.down, Vector3.left, new Vector3(1f, 1f, -1f).normalized })
            {
                Assert.That(XrGrabRules.Reach(head, origin + direction * 0.5f), Is.EqualTo(expected).Within(Tolerance));
            }
        }

        [Test]
        public void DepthOffsetIsZeroWithoutChangeAndScalesByTheGain()
        {
            Assert.That(XrGrabRules.DepthOffset(0.5f, 0.5f), Is.EqualTo(0f).Within(Tolerance));
            Assert.That(XrGrabRules.DepthOffset(0.5f, 0.6f), Is.EqualTo(0.1f * XrGrabRules.DepthGain).Within(Tolerance));
            Assert.That(XrGrabRules.DepthOffset(0.5f, 0.4f), Is.EqualTo(-0.1f * XrGrabRules.DepthGain).Within(Tolerance));
        }

        [Test]
        public void HeldDistanceClampsToTheRange()
        {
            Assert.That(XrGrabRules.HeldDistance(1f, 100f), Is.EqualTo(XrGrabRules.MaxHeldDistance).Within(Tolerance));
            Assert.That(XrGrabRules.HeldDistance(1f, -100f), Is.EqualTo(XrGrabRules.MinHeldDistance).Within(Tolerance));
            // 手が動いたぶんは始点の移動で乗るので、距離へ足すのは残りだけ
            var expected = 1f + 0.5f * (XrGrabRules.DepthGain - 1f) / XrGrabRules.DepthGain;
            Assert.That(XrGrabRules.HeldDistance(1f, 0.5f), Is.EqualTo(expected).Within(Tolerance));
        }

        [Test]
        public void HandMovedAlongTheRayMovesTheHeldPointByTheDepthGain()
        {
            const float r0 = 0.5f;
            const float delta = 0.1f;
            const float grab = 1f;
            var depthOffset = XrGrabRules.DepthOffset(r0, r0 + delta);
            var originShift = delta;
            var moved = originShift + XrGrabRules.HeldDistance(grab, depthOffset) - grab;
            Assert.That(moved, Is.EqualTo(XrGrabRules.DepthGain * delta).Within(Tolerance));
        }

        [Test]
        public void HeldDistanceDoesNotJumpWhenTheGrabDistanceIsOutsideTheRange()
        {
            Assert.That(XrGrabRules.HeldDistance(0.1f, 0f), Is.EqualTo(0.1f).Within(Tolerance));
            Assert.That(XrGrabRules.HeldDistance(5f, 0f), Is.EqualTo(5f).Within(Tolerance));
        }
    }
}
