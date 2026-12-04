using ChatterMascot.Xr;
using NUnit.Framework;
using UnityEngine;

namespace ChatterMascot.Tests
{
    [TestFixture]
    public sealed class XrToolbarRulesTests
    {
        private static readonly Vector2 Size = new Vector2(1.2f, 0.8f);

        [Test]
        public void ButtonsSitJustOutsideTheBottomBand()
        {
            var apps = XrToolbarRules.ButtonCenter(Size, BoardPart.ToolbarApps, true);
            var close = XrToolbarRules.ButtonCenter(Size, BoardPart.ToolbarClose, true);

            Assert.That(apps.y, Is.EqualTo(close.y));
            Assert.That(apps.y + (XrToolbarRules.ButtonSize + XrToolbarRules.ButtonGap) * 0.5f,
                Is.EqualTo(-(Size.y * 0.5f + XrBoardRules.BandWidth)).Within(1e-5f));
            Assert.That(apps.x, Is.LessThan(0f));
            Assert.That(close.x, Is.GreaterThan(0f));
            Assert.That(apps.x + close.x, Is.EqualTo(0f).Within(1e-5f));
        }

        [Test]
        public void CloseIsCenteredWhenThereIsNoAppsButton()
        {
            var close = XrToolbarRules.ButtonCenter(Size, BoardPart.ToolbarClose, false);

            Assert.That(close.x, Is.EqualTo(0f));
            Assert.That(XrToolbarRules.ButtonAt(close, Size, false), Is.EqualTo(BoardPart.ToolbarClose));
            Assert.That(XrToolbarRules.ButtonAt(new Vector2(-0.2f, close.y), Size, false), Is.EqualTo(BoardPart.None));
        }

        [Test]
        public void PointPicksTheButtonItIsOver()
        {
            Assert.That(XrToolbarRules.ButtonAt(
                XrToolbarRules.ButtonCenter(Size, BoardPart.ToolbarApps, true), Size, true), Is.EqualTo(BoardPart.ToolbarApps));
            Assert.That(XrToolbarRules.ButtonAt(
                XrToolbarRules.ButtonCenter(Size, BoardPart.ToolbarClose, true), Size, true), Is.EqualTo(BoardPart.ToolbarClose));
            Assert.That(XrToolbarRules.ButtonAt(Vector2.zero, Size, true), Is.EqualTo(BoardPart.None));
            Assert.That(XrToolbarRules.ButtonAt(new Vector2(0.5f, -Size.y * 0.5f - 0.5f), Size, true), Is.EqualTo(BoardPart.None));
        }

        [Test]
        public void ToolbarStartsRightAfterTheBandSoItDoesNotCollideWithTheEdge()
        {
            var y = -(Size.y * 0.5f + XrBoardRules.BandWidth) - 0.001f;
            var ray = new Ray(new Vector3(0f, y, -2f), Vector3.forward);

            Assert.That(XrBoardRules.Pick(ray, Vector3.zero, Quaternion.identity, Size, out _), Is.EqualTo(BoardPart.None));
            Assert.That(XrToolbarRules.Pick(ray, Vector3.zero, Quaternion.identity, Size, true, out var distance),
                Is.EqualTo(BoardPart.ToolbarClose).Or.EqualTo(BoardPart.ToolbarApps));
            Assert.That(distance, Is.EqualTo(2f).Within(1e-4f));
        }

        [Test]
        public void ButtonsFollowTheBoardPose()
        {
            var rotation = Quaternion.Euler(0f, 90f, 0f);
            var center = new Vector3(3f, 1f, 0f);
            var local = XrToolbarRules.ButtonCenter(Size, BoardPart.ToolbarClose, true);
            var world = center + rotation * new Vector3(local.x, local.y, 0f);
            var ray = new Ray(world - rotation * Vector3.forward * 2f, rotation * Vector3.forward);

            Assert.That(XrToolbarRules.Pick(ray, center, rotation, Size, true, out _), Is.EqualTo(BoardPart.ToolbarClose));
        }
    }
}
