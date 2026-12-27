using ChatterMascot.Xr;
using NUnit.Framework;
using UnityEngine;

namespace ChatterMascot.Tests
{
    /// <summary><see cref="XrMenuRules.ShowInvoker"/> の猶予・パネルが開いている間の扱い。</summary>
    [TestFixture]
    public sealed class XrMenuRulesTests
    {
        [Test]
        public void ShowsRightAfterAHit()
        {
            Assert.That(XrMenuRules.ShowInvoker(false, now: 10.0, lastHitAt: 10.0), Is.True);
        }

        [Test]
        public void StaysVisibleWithinTheGraceWindow()
        {
            var lastHitAt = 10.0 - (XrMenuRules.GearVisibleSeconds - 0.1);
            Assert.That(XrMenuRules.ShowInvoker(false, now: 10.0, lastHitAt: lastHitAt), Is.True);
        }

        [Test]
        public void HidesAfterTheGraceWindowElapses()
        {
            var lastHitAt = 10.0 - (XrMenuRules.GearVisibleSeconds + 0.1);
            Assert.That(XrMenuRules.ShowInvoker(false, now: 10.0, lastHitAt: lastHitAt), Is.False);
        }

        [Test]
        public void NeverShowsWhileThePanelIsOpen()
        {
            Assert.That(XrMenuRules.ShowInvoker(true, now: 10.0, lastHitAt: 10.0), Is.False);
        }

        [Test]
        public void HidesImmediatelyWhenNeverHit()
        {
            Assert.That(XrMenuRules.ShowInvoker(false, now: 10.0, lastHitAt: double.NegativeInfinity), Is.False);
        }

        [Test]
        public void RespectsACustomGraceWindow()
        {
            Assert.That(XrMenuRules.ShowInvoker(false, now: 10.0, lastHitAt: 5.0, graceSeconds: 4f), Is.False);
            Assert.That(XrMenuRules.ShowInvoker(false, now: 10.0, lastHitAt: 5.0, graceSeconds: 6f), Is.True);
        }

        [Test]
        public void HandTrackingAvailableRightAfterATrackedJoint()
        {
            Assert.That(XrMenuRules.HandTrackingAvailable(now: 10.0, lastTrackedAt: 10.0), Is.True);
        }

        [Test]
        public void HandTrackingAvailableStaysWithinTheGraceWindow()
        {
            var lastTrackedAt = 10.0 - (XrMenuRules.PalmTrackingGraceSeconds - 0.1);
            Assert.That(XrMenuRules.HandTrackingAvailable(now: 10.0, lastTrackedAt: lastTrackedAt), Is.True);
        }

        [Test]
        public void HandTrackingUnavailableAfterTheGraceWindowElapses()
        {
            var lastTrackedAt = 10.0 - (XrMenuRules.PalmTrackingGraceSeconds + 0.1);
            Assert.That(XrMenuRules.HandTrackingAvailable(now: 10.0, lastTrackedAt: lastTrackedAt), Is.False);
        }

        [Test]
        public void PalmFacingEntersAboveTheEnterThreshold()
        {
            Assert.That(XrMenuRules.IsPalmFacingSelf(false, XrMenuRules.PalmFacingEnterDot + 0.01f), Is.True);
            Assert.That(XrMenuRules.IsPalmFacingSelf(false, XrMenuRules.PalmFacingEnterDot - 0.01f), Is.False);
        }

        [Test]
        public void PalmFacingStaysOnWithinTheHysteresisBand()
        {
            // 抜け閾値と入り閾値の間では、いったん向けていた判定を保つ
            var dot = (XrMenuRules.PalmFacingEnterDot + XrMenuRules.PalmFacingExitDot) / 2f;
            Assert.That(XrMenuRules.IsPalmFacingSelf(true, dot), Is.True);
            Assert.That(XrMenuRules.IsPalmFacingSelf(false, dot), Is.False);
        }

        [Test]
        public void PalmFacingExitsBelowTheExitThreshold()
        {
            Assert.That(XrMenuRules.IsPalmFacingSelf(true, XrMenuRules.PalmFacingExitDot - 0.01f), Is.False);
            Assert.That(XrMenuRules.IsPalmFacingSelf(true, XrMenuRules.PalmFacingExitDot + 0.01f), Is.True);
        }

        [Test]
        public void PanelFollowsOnlyAfterLeavingTheGazeWidely()
        {
            Assert.That(XrMenuRules.ShouldFollowPanel(false, XrMenuRules.PanelFollowStartDegrees - 1f), Is.False);
            Assert.That(XrMenuRules.ShouldFollowPanel(false, XrMenuRules.PanelFollowStartDegrees + 1f), Is.True);
        }

        [Test]
        public void PanelKeepsFollowingUntilItIsBackInFront()
        {
            var between = (XrMenuRules.PanelFollowStartDegrees + XrMenuRules.PanelFollowStopDegrees) / 2f;
            Assert.That(XrMenuRules.ShouldFollowPanel(true, between), Is.True);
            Assert.That(XrMenuRules.ShouldFollowPanel(true, XrMenuRules.PanelFollowStopDegrees - 1f), Is.False);
        }

        [Test]
        public void ShowsThePalmButtonOnlyWhenTrackedAndFacing()
        {
            Assert.That(XrMenuRules.ShowPalmButton(panelOpen: false, handTrackingAvailable: true, palmRaised: true), Is.True);
            Assert.That(XrMenuRules.ShowPalmButton(panelOpen: false, handTrackingAvailable: true, palmRaised: false), Is.False);
            Assert.That(XrMenuRules.ShowPalmButton(panelOpen: false, handTrackingAvailable: false, palmRaised: true), Is.False);
            Assert.That(XrMenuRules.ShowPalmButton(panelOpen: true, handTrackingAvailable: true, palmRaised: true), Is.False);
        }

        [Test]
        public void GearScaleIsOneAtTheReferenceHeight()
        {
            Assert.That(XrMenuRules.GearScale(XrMenuRules.GearReferenceHeightMeters), Is.EqualTo(1f));
        }

        [Test]
        public void GearScaleIsMonotonicNonDecreasingWithHeight()
        {
            var previous = XrMenuRules.GearScale(0.15f);
            for (var h = 0.2f; h <= 3.0f; h += 0.1f)
            {
                var current = XrMenuRules.GearScale(h);
                Assert.That(current, Is.GreaterThanOrEqualTo(previous));
                previous = current;
            }
        }

        [Test]
        public void GearScaleStaysWithinItsBounds()
        {
            foreach (var h in new[] { 0.01f, 0.15f, XrMenuRules.GearReferenceHeightMeters, 1f, 2f, 100f })
            {
                var scale = XrMenuRules.GearScale(h);
                Assert.That(scale, Is.GreaterThanOrEqualTo(1f));
                Assert.That(scale, Is.LessThanOrEqualTo(XrMenuRules.GearScaleMax));
            }
        }

        private static float GearGap(float h) =>
            XrMenuRules.GearHeightAboveHead(h) - XrMenuRules.InvokerWorldSizeMeters * 0.5f * XrMenuRules.GearScale(h);

        [Test]
        public void GearGapIsClampedToItsMinimumForATinyCharacter()
        {
            Assert.That(GearGap(0.05f), Is.EqualTo(XrMenuRules.GearMinGapMeters).Within(1e-6f));
        }

        [Test]
        public void GearGapIsProportionalToHeightForALifeSizeCharacter()
        {
            Assert.That(GearGap(1.6f), Is.EqualTo(XrMenuRules.GearGapToHeightRatio * 1.6f).Within(1e-5f));
        }

        [Test]
        public void GearHeightAboveHeadIsMonotonicNonDecreasingWithHeight()
        {
            var previous = XrMenuRules.GearHeightAboveHead(0.15f);
            for (var h = 0.2f; h <= 3.0f; h += 0.1f)
            {
                var current = XrMenuRules.GearHeightAboveHead(h);
                Assert.That(current, Is.GreaterThanOrEqualTo(previous));
                previous = current;
            }
        }

        [Test]
        public void GearHitRadiusNeverReachesBelowTheTopOfTheHead()
        {
            for (var h = 0.15f; h <= 3.0f; h += 0.1f)
            {
                Assert.That(XrMenuRules.GearHitRadius(h), Is.LessThanOrEqualTo(XrMenuRules.GearHeightAboveHead(h)));
            }
        }

        [Test]
        public void GearHitRadiusKeepsItsFullSizeWhenThereIsRoom()
        {
            Assert.That(XrMenuRules.GearHitRadius(1.6f),
                Is.EqualTo(XrMenuRules.InvokerHitRadiusMeters * XrMenuRules.GearScale(1.6f)).Within(1e-5f));
        }

        [Test]
        public void GearPlacementStaysFinitePositiveForInvalidInput()
        {
            foreach (var h in new[] { 0f, -1f, float.NaN, float.PositiveInfinity })
            {
                Assert.That(float.IsFinite(XrMenuRules.GearHeightAboveHead(h)) && XrMenuRules.GearHeightAboveHead(h) > 0f, Is.True);
                Assert.That(float.IsFinite(XrMenuRules.GearHitRadius(h)) && XrMenuRules.GearHitRadius(h) > 0f, Is.True);
            }
        }

        [Test]
        public void GearScaleFallsBackToOneForNonPositiveOrNonFiniteInput()
        {
            Assert.That(XrMenuRules.GearScale(0f), Is.EqualTo(1f));
            Assert.That(XrMenuRules.GearScale(-1f), Is.EqualTo(1f));
            Assert.That(XrMenuRules.GearScale(float.NaN), Is.EqualTo(1f));
            Assert.That(XrMenuRules.GearScale(float.PositiveInfinity), Is.EqualTo(1f));
        }

        [Test]
        public void PalmSlotsAreSpacedByTheButtonSpacing()
        {
            var order = new[]
            {
                XrMenuRules.PalmSlot.Settings, XrMenuRules.PalmSlot.Mute, XrMenuRules.PalmSlot.HostDim,
                XrMenuRules.PalmSlot.HandControl, XrMenuRules.PalmSlot.Widgets, XrMenuRules.PalmSlot.Share,
            };
            for (var i = 0; i < order.Length; i++)
            {
                var a = XrMenuRules.PalmSlotOffset(order[i]);
                var b = XrMenuRules.PalmSlotOffset(order[(i + 1) % order.Length]);
                Assert.That(Vector2.Distance(a, b), Is.EqualTo(XrMenuRules.PalmButtonSpacingMeters).Within(1e-5f));
            }
        }

        [Test]
        public void SettingsAndMuteMirrorAtTheSameHeight()
        {
            var settings = XrMenuRules.PalmSlotOffset(XrMenuRules.PalmSlot.Settings);
            var mute = XrMenuRules.PalmSlotOffset(XrMenuRules.PalmSlot.Mute);
            Assert.That(settings.x, Is.LessThan(0f));
            Assert.That(mute.x, Is.EqualTo(-settings.x).Within(1e-6f));
            Assert.That(mute.y, Is.EqualTo(settings.y).Within(1e-6f));
            Assert.That(settings.y, Is.GreaterThan(XrMenuRules.PalmRingLiftMeters));
        }

        [Test]
        public void TheRingIsCentredAboveTheReferencePoint()
        {
            var sum = Vector2.zero;
            for (var i = 0; i < XrMenuRules.PalmSlotCount; i++) sum += XrMenuRules.PalmSlotOffset((XrMenuRules.PalmSlot)i);
            var mean = sum / XrMenuRules.PalmSlotCount;
            Assert.That(mean.x, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(mean.y, Is.EqualTo(XrMenuRules.PalmRingLiftMeters).Within(1e-5f));
        }

        [Test]
        public void ShareAndHostDimMirrorAtTheHeightOfTheCentre()
        {
            var share = XrMenuRules.PalmSlotOffset(XrMenuRules.PalmSlot.Share);
            var hostDim = XrMenuRules.PalmSlotOffset(XrMenuRules.PalmSlot.HostDim);
            Assert.That(share.x, Is.LessThan(0f));
            Assert.That(hostDim.x, Is.EqualTo(-share.x).Within(1e-6f));
            Assert.That(hostDim.y, Is.EqualTo(share.y).Within(1e-6f));
            Assert.That(share.y, Is.EqualTo(XrMenuRules.PalmRingLiftMeters).Within(1e-6f));
        }

        [Test]
        public void WidgetsAndHandControlMirrorBelowTheCentre()
        {
            var widgets = XrMenuRules.PalmSlotOffset(XrMenuRules.PalmSlot.Widgets);
            var handControl = XrMenuRules.PalmSlotOffset(XrMenuRules.PalmSlot.HandControl);
            Assert.That(widgets.x, Is.LessThan(0f));
            Assert.That(handControl.x, Is.EqualTo(-widgets.x).Within(1e-6f));
            Assert.That(handControl.y, Is.EqualTo(widgets.y).Within(1e-6f));
            Assert.That(widgets.y, Is.LessThan(XrMenuRules.PalmRingLiftMeters));
        }

        [Test]
        public void PalmHitSpheresOfNeighboursDoNotOverlap()
        {
            Assert.That(XrMenuRules.PalmHitRadius * 2f, Is.LessThanOrEqualTo(XrMenuRules.PalmButtonSpacingMeters + 1e-6f));
        }

        [Test]
        public void PalmInViewAtTheCentreAndNearTheSides()
        {
            Assert.That(XrMenuRules.IsPalmInView(false, 0f, 0f), Is.True);
            Assert.That(XrMenuRules.IsPalmInView(false, 20f, 0f), Is.True);
            Assert.That(XrMenuRules.IsPalmInView(false, XrMenuRules.PalmViewEnterYawDegrees + 1f, 0f), Is.False);
        }

        [Test]
        public void PalmInViewIsStricterVerticallyAndKeepsHysteresis()
        {
            Assert.That(XrMenuRules.IsPalmInView(false, 0f, 15f), Is.False);
            Assert.That(XrMenuRules.IsPalmInView(true, 0f, 15f), Is.True);
            Assert.That(XrMenuRules.IsPalmInView(true, 0f, 20f), Is.False);
        }

        [Test]
        public void PalmInViewIsAnEllipseNotABox()
        {
            // 縦横それぞれの半軸の内側でも、斜めでは楕円の外になる
            Assert.That(XrMenuRules.IsPalmInView(false, 20f, 9f), Is.False);
            Assert.That(XrMenuRules.IsPalmInView(false, 15f, 6f), Is.True);
        }

        [Test]
        public void ViewRadiusIsOneAtTheEdge()
        {
            Assert.That(XrMenuRules.ViewRadius(false, XrMenuRules.PalmViewEnterYawDegrees, 0f), Is.EqualTo(1f).Within(1e-5f));
            Assert.That(XrMenuRules.ViewRadius(true, 0f, XrMenuRules.PalmViewExitPitchDegrees), Is.EqualTo(1f).Within(1e-5f));
        }

        [Test]
        public void PalmOpensBelowTheEnterCurlAndClosesAboveTheExitCurl()
        {
            Assert.That(XrMenuRules.IsPalmOpen(false, XrMenuRules.PalmOpenEnterCurl - 0.01f), Is.True);
            Assert.That(XrMenuRules.IsPalmOpen(false, XrMenuRules.PalmOpenEnterCurl + 0.01f), Is.False);
            var between = (XrMenuRules.PalmOpenEnterCurl + XrMenuRules.PalmOpenExitCurl) / 2f;
            Assert.That(XrMenuRules.IsPalmOpen(true, between), Is.True);
            Assert.That(XrMenuRules.IsPalmOpen(false, between), Is.False);
            Assert.That(XrMenuRules.IsPalmOpen(true, XrMenuRules.PalmOpenExitCurl + 0.01f), Is.False);
        }

        [Test]
        public void AnchorIsNoneWhenNeitherHandPasses()
        {
            Assert.That(XrMenuRules.PalmAnchorHand(-1, false, 0.1f, false, 0.2f), Is.EqualTo(-1));
        }

        [Test]
        public void AnchorIsTheOnlyPassingHand()
        {
            Assert.That(XrMenuRules.PalmAnchorHand(1, true, 0.9f, false, 0.1f), Is.EqualTo(0));
            Assert.That(XrMenuRules.PalmAnchorHand(0, false, 0.1f, true, 0.9f), Is.EqualTo(1));
        }

        [Test]
        public void AnchorIsTheSmallerRadiusWhenBothPassWithoutAPreviousHand()
        {
            Assert.That(XrMenuRules.PalmAnchorHand(-1, true, 0.2f, true, 0.5f), Is.EqualTo(0));
            Assert.That(XrMenuRules.PalmAnchorHand(-1, true, 0.5f, true, 0.2f), Is.EqualTo(1));
        }

        [Test]
        public void AnchorKeepsThePreviousHandWhenBothPass()
        {
            Assert.That(XrMenuRules.PalmAnchorHand(1, true, 0.2f, true, 0.5f), Is.EqualTo(1));
            Assert.That(XrMenuRules.PalmAnchorHand(0, true, 0.5f, true, 0.2f), Is.EqualTo(0));
        }

        [Test]
        public void AnchorMovesToTheOtherHandWhenThePreviousOneNoLongerPasses()
        {
            Assert.That(XrMenuRules.PalmAnchorHand(0, false, 0.1f, true, 0.9f), Is.EqualTo(1));
        }
    }
}
