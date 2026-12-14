using System.Collections.Generic;
using ChatterMascot.Xr;
using NUnit.Framework;
using UnityEngine;

namespace ChatterMascot.Tests
{
    [TestFixture]
    public sealed class XrDimmingRulesTests
    {
        // 原点に置いた、+Z を向く縦横 90 度のピンホールカメラ
        private static Vector3 ToViewport(Vector3 world, Quaternion view)
        {
            var p = Quaternion.Inverse(view) * world;
            if (p.z <= 0f) return new Vector3(0f, 0f, p.z);
            return new Vector3(p.x / p.z * 0.5f + 0.5f, p.y / p.z * 0.5f + 0.5f, p.z);
        }

        private static Ray ToRay(Vector2 viewport, Quaternion view) =>
            new Ray(Vector3.zero, view * new Vector3((viewport.x - 0.5f) * 2f, (viewport.y - 0.5f) * 2f, 1f));

        private static BoardView Measure(Vector3 center, Vector2 size, Quaternion view)
        {
            // 板は視点へ正対させる
            var rotation = Quaternion.LookRotation(center.normalized, Vector3.up);
            return XrDimmingRules.Measure(
                center, rotation, size, w => ToViewport(w, view), v => ToRay(v, view));
        }

        private static readonly BoardView Between = new BoardView(0.30f, false);

        [Test]
        public void SmallBoardInFront_IsLooking()
        {
            var view = Measure(new Vector3(0f, 0f, 2f), new Vector2(1.2f, 0.75f), Quaternion.identity);
            Assert.That(view.Coverage, Is.EqualTo(1f).Within(1e-4f));
            Assert.That(XrDimmingRules.IsLooking(false, new[] { view }), Is.True);
        }

        [Test]
        public void BoardLargerThanView_IsStillLooking()
        {
            var view = Measure(new Vector3(0f, 0f, 1f), new Vector2(6f, 4f), Quaternion.identity);
            Assert.That(view.Coverage, Is.GreaterThan(0.9f));
            Assert.That(XrDimmingRules.IsLooking(false, new[] { view }), Is.True);
        }

        [Test]
        public void BoardMostlyToTheSide_IsOut()
        {
            // 左端だけが視界にかかる
            var view = Measure(new Vector3(2.5f, 0f, 2f), new Vector2(1.2f, 0.75f), Quaternion.identity);
            Assert.That(view.Coverage, Is.LessThanOrEqualTo(XrDimmingRules.OutThreshold));
            Assert.That(view.Above, Is.False);
            Assert.That(XrDimmingRules.IsLooking(true, new[] { view }), Is.False);
        }

        [Test]
        public void BoardAboveView_IsOutEarlier()
        {
            // 視界の上端に下の 2〜3 割がかかる。横へ外れたのなら、まだ見ている扱いの量
            var view = Measure(new Vector3(0f, 2.2f, 2f), new Vector2(1.2f, 0.75f), Quaternion.identity);
            Assert.That(view.Above, Is.True);
            Assert.That(view.Coverage, Is.GreaterThan(XrDimmingRules.OutThreshold));
            Assert.That(view.Coverage, Is.LessThanOrEqualTo(XrDimmingRules.OutThresholdAbove));
            Assert.That(XrDimmingRules.IsLooking(true, new[] { view }), Is.False);
            Assert.That(XrDimmingRules.IsLooking(true, new[] { new BoardView(view.Coverage, false) }), Is.True);
        }

        [Test]
        public void Hysteresis_NeedsTheInThresholdToComeBack()
        {
            Assert.That(XrDimmingRules.IsLooking(false, new[] { new BoardView(0.30f, false) }), Is.False);
            Assert.That(XrDimmingRules.IsLooking(false, new[] { new BoardView(0.35f, false) }), Is.True);
            Assert.That(XrDimmingRules.IsLooking(true, new[] { new BoardView(0.30f, false) }), Is.True);
            Assert.That(XrDimmingRules.IsLooking(true, new[] { new BoardView(0.20f, false) }), Is.False);
            Assert.That(XrDimmingRules.IsLooking(false, new[] { new BoardView(0.45f, true) }), Is.False);
            Assert.That(XrDimmingRules.IsLooking(false, new[] { new BoardView(0.50f, true) }), Is.True);
        }

        [Test]
        public void SeveralBoards_LeaveOnlyWhenAllAreOut_ComeBackWhenAnyIsIn()
        {
            var gone = new BoardView(0.05f, false);
            Assert.That(XrDimmingRules.IsLooking(true, new[] { gone, Between }), Is.True);
            Assert.That(XrDimmingRules.IsLooking(true, new[] { gone, gone }), Is.False);
            Assert.That(XrDimmingRules.IsLooking(false, new[] { gone, new BoardView(0.40f, false) }), Is.True);
            Assert.That(XrDimmingRules.IsLooking(false, new[] { gone, Between }), Is.False);
        }

        [Test]
        public void NoBoards_KeepsState()
        {
            var none = new List<BoardView>();
            Assert.That(XrDimmingRules.IsLooking(true, none), Is.True);
            Assert.That(XrDimmingRules.IsLooking(false, none), Is.False);
        }

        [Test]
        public void Restore_ReachedTarget_IsDone()
        {
            Assert.AreEqual(DimmingRestore.Restored, XrDimmingRules.ResolveRestore(true, true, false, false));
            Assert.AreEqual(DimmingRestore.Restored, XrDimmingRules.ResolveRestore(true, false, false, true));
        }

        [Test]
        public void Restore_StillAtLastRequest_RequestsTarget()
        {
            Assert.AreEqual(DimmingRestore.RequestTarget, XrDimmingRules.ResolveRestore(false, true, true, false));
        }

        [Test]
        public void Restore_ChangedElsewhere_IsLeftAlone()
        {
            Assert.AreEqual(DimmingRestore.ChangedElsewhere, XrDimmingRules.ResolveRestore(false, true, false, false));
        }

        [Test]
        public void Restore_TriesOnce_ThenGivesUp()
        {
            Assert.AreEqual(DimmingRestore.NotReached, XrDimmingRules.ResolveRestore(false, true, true, true));
            Assert.AreEqual(DimmingRestore.NotReached, XrDimmingRules.ResolveRestore(false, true, false, true));
        }

        [Test]
        public void Restore_NeverRequested_IsLeftAlone()
        {
            Assert.AreEqual(DimmingRestore.NotRequested, XrDimmingRules.ResolveRestore(false, false, false, false));
        }
    }
}
