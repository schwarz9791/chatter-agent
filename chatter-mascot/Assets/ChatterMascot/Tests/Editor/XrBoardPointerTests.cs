using System.Collections.Generic;
using ChatterMascot.Xr;
using NUnit.Framework;
using UnityEngine;

namespace ChatterMascot.Tests
{
    [TestFixture]
    public sealed class XrBoardPointerTests
    {
        private static readonly Vector2 Uv0 = new Vector2(0.3f, 0.4f);
        private static readonly Vector3 Forward = Vector3.forward;

        // 遊びの内側・外側になる向き
        private static readonly Vector3 Inside = Quaternion.Euler(0f, XrBoardPinch.SlopDegrees * 0.5f, 0f) * Vector3.forward;
        private static readonly Vector3 Outside = Quaternion.Euler(0f, XrBoardPinch.SlopDegrees * 2f, 0f) * Vector3.forward;

        private readonly List<BoardPointerEvent> _events = new List<BoardPointerEvent>();
        private XrBoardPinch _pinch;

        [SetUp]
        public void SetUp()
        {
            _events.Clear();
            _pinch = new XrBoardPinch();
            _pinch.Begin(Uv0, Forward, 0f);
        }

        private void Step(Vector2 uv, Vector3 direction, bool pinching, float now) =>
            _pinch.Step(uv, direction, pinching, now, _events);

        private void AssertPointer(int index, Vector2 uv, int buttons)
        {
            var e = _events[index];
            Assert.That(e.Kind, Is.EqualTo(BoardPointerEvent.Type.Pointer));
            Assert.That(e.Uv, Is.EqualTo(uv));
            Assert.That(e.Buttons, Is.EqualTo(buttons));
        }

        [Test]
        public void ReleasingWithoutMovingIsALeftClickAtTheGrabPoint()
        {
            Step(Uv0, Inside, true, 0.1f);
            Step(new Vector2(0.31f, 0.4f), Inside, false, 0.2f);
            Assert.That(_events.Count, Is.EqualTo(2));
            AssertPointer(0, Uv0, XrBoardPinch.ButtonLeft);
            AssertPointer(1, Uv0, 0);
            Assert.That(_pinch.Active, Is.False);
        }

        [Test]
        public void MovingBeforeTheHoldScrollsTheContentWithTheHand()
        {
            Step(new Vector2(0.35f, 0.5f), Outside, true, 0.1f);
            Step(new Vector2(0.4f, 0.6f), Outside, true, 0.2f);
            Assert.That(_events.Count, Is.EqualTo(2));
            Assert.That(_events[0].Kind, Is.EqualTo(BoardPointerEvent.Type.Scroll));
            Assert.That(_events[0].Uv, Is.EqualTo(Uv0));
            Assert.That(_events[0].Delta.x, Is.EqualTo(0.05f).Within(1e-5f));
            Assert.That(_events[0].Delta.y, Is.EqualTo(0.1f).Within(1e-5f));
            Assert.That(_events[1].Delta.x, Is.EqualTo(0.05f).Within(1e-5f));
        }

        [Test]
        public void ScrollingSendsNothingOnReleaseAndNoClick()
        {
            Step(new Vector2(0.35f, 0.4f), Outside, true, 0.1f);
            _events.Clear();
            Step(new Vector2(0.35f, 0.4f), Outside, false, 0.2f);
            Assert.That(_events, Is.Empty);
        }

        [Test]
        public void ScrollingDoesNotTurnIntoADragAfterTheHold()
        {
            Step(new Vector2(0.35f, 0.4f), Outside, true, 0.1f);
            _events.Clear();
            Step(new Vector2(0.36f, 0.4f), Outside, true, 1f);
            Assert.That(_events.Count, Is.EqualTo(1));
            Assert.That(_events[0].Kind, Is.EqualTo(BoardPointerEvent.Type.Scroll));
        }

        [Test]
        public void MovingInTheFrameTheHoldIsReachedScrollsInsteadOfDragging()
        {
            Step(new Vector2(0.35f, 0.4f), Outside, true, XrBoardPinch.HoldSeconds + 0.01f);
            Assert.That(_pinch.Armed, Is.False);
            Assert.That(_events.Count, Is.EqualTo(1));
            Assert.That(_events[0].Kind, Is.EqualTo(BoardPointerEvent.Type.Scroll));
        }

        [Test]
        public void HoldingStillArmsAndReleasingIsARightClick()
        {
            Step(Uv0, Inside, true, XrBoardPinch.HoldSeconds + 0.01f);
            Assert.That(_pinch.Armed, Is.True);
            Assert.That(_events, Is.Empty);
            Step(Uv0, Inside, false, 1f);
            Assert.That(_events.Count, Is.EqualTo(2));
            AssertPointer(0, Uv0, XrBoardPinch.ButtonRight);
            AssertPointer(1, Uv0, 0);
        }

        [Test]
        public void MovingAfterArmingDragsWithTheLeftButton()
        {
            Step(Uv0, Inside, true, XrBoardPinch.HoldSeconds + 0.01f);
            var uv1 = new Vector2(0.5f, 0.5f);
            Step(uv1, Outside, true, 0.6f);
            Assert.That(_pinch.Armed, Is.False);
            Assert.That(_events.Count, Is.EqualTo(2));
            AssertPointer(0, Uv0, XrBoardPinch.ButtonLeft);
            AssertPointer(1, uv1, XrBoardPinch.ButtonLeft);

            // 変わらないフレームでは送らない
            Step(uv1, Outside, true, 0.7f);
            Assert.That(_events.Count, Is.EqualTo(2));

            var uv2 = new Vector2(0.6f, 0.5f);
            Step(uv2, Outside, true, 0.8f);
            Step(uv2, Outside, false, 0.9f);
            Assert.That(_events.Count, Is.EqualTo(4));
            AssertPointer(2, uv2, XrBoardPinch.ButtonLeft);
            AssertPointer(3, uv2, 0);
        }

        [Test]
        public void DraggingWithoutUvChangeStillPressesAtTheGrabPoint()
        {
            Step(Uv0, Inside, true, XrBoardPinch.HoldSeconds + 0.01f);
            Step(Uv0, Outside, true, 0.6f);
            Assert.That(_events.Count, Is.EqualTo(1));
            AssertPointer(0, Uv0, XrBoardPinch.ButtonLeft);
        }

        [Test]
        public void CancelStopsWithoutEvents()
        {
            Step(Uv0, Inside, true, 0.1f);
            _pinch.Cancel(Uv0, _events);
            Step(Uv0, Inside, false, 0.2f);
            Assert.That(_events, Is.Empty);
            Assert.That(_pinch.Active, Is.False);
        }

        [Test]
        public void CancelWhileDraggingReleasesTheButton()
        {
            Step(Uv0, Inside, true, XrBoardPinch.HoldSeconds + 0.01f);
            var uv1 = new Vector2(0.5f, 0.5f);
            Step(uv1, Outside, true, 0.6f);
            _events.Clear();
            _pinch.Cancel(uv1, _events);
            Assert.That(_events.Count, Is.EqualTo(1));
            AssertPointer(0, uv1, 0);
        }

        [Test]
        public void WheelDeltaIsARatioOfTheVideoSize()
        {
            var delta = XrBoardWheel.Delta(new Vector2(0f, 1f), 1000, 500);
            Assert.That(delta.x, Is.EqualTo(0f));
            Assert.That(delta.y, Is.EqualTo(XrBoardWheel.Sign.y * XrBoardWheel.PixelsPerNotch / 500f).Within(1e-6f));
            Assert.That(XrBoardWheel.Delta(Vector2.one, 0, 0), Is.EqualTo(Vector2.zero));
        }
    }
}
