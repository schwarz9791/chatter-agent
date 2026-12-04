using ChatterMascot.Xr;
using NUnit.Framework;
using UnityEngine;

namespace ChatterMascot.Tests
{
    [TestFixture]
    public sealed class XrToolbarRulesTests
    {
        private static readonly Vector2 Size = new Vector2(1.2f, 0.8f);

        private const float Tile = XrToolbarRules.ButtonSize + XrToolbarRules.ButtonGap;

        private static Vector2 Center(BoardPart part, bool apps = true, bool arrange = true) =>
            XrToolbarRules.ButtonCenter(Size, part, apps, arrange);

        [Test]
        public void ThreeButtonsSitJustOutsideTheBottomBandInOrder()
        {
            var apps = Center(BoardPart.ToolbarApps);
            var arrange = Center(BoardPart.ToolbarArrange);
            var close = Center(BoardPart.ToolbarClose);

            Assert.That(apps.y, Is.EqualTo(close.y));
            Assert.That(arrange.y, Is.EqualTo(close.y));
            Assert.That(apps.y + Tile * 0.5f, Is.EqualTo(-(Size.y * 0.5f + XrBoardRules.BandWidth)).Within(1e-5f));
            Assert.That(apps.x, Is.EqualTo(-Tile).Within(1e-5f));
            Assert.That(arrange.x, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(close.x, Is.EqualTo(Tile).Within(1e-5f));
        }

        [Test]
        public void ButtonsHuddleToTheMiddleWhateverIsHidden()
        {
            var noApps = new[] { Center(BoardPart.ToolbarArrange, false), Center(BoardPart.ToolbarClose, false) };
            Assert.That(noApps[0].x, Is.EqualTo(-Tile * 0.5f).Within(1e-5f));
            Assert.That(noApps[1].x, Is.EqualTo(Tile * 0.5f).Within(1e-5f));

            var noArrange = new[] { Center(BoardPart.ToolbarApps, true, false), Center(BoardPart.ToolbarClose, true, false) };
            Assert.That(noArrange[0].x, Is.EqualTo(-Tile * 0.5f).Within(1e-5f));
            Assert.That(noArrange[1].x, Is.EqualTo(Tile * 0.5f).Within(1e-5f));

            var closeOnly = Center(BoardPart.ToolbarClose, false, false);
            Assert.That(closeOnly.x, Is.EqualTo(0f));
            Assert.That(XrToolbarRules.ButtonAt(closeOnly, Size, false, false), Is.EqualTo(BoardPart.ToolbarClose));
            Assert.That(XrToolbarRules.ButtonAt(new Vector2(-Tile, closeOnly.y), Size, false, false), Is.EqualTo(BoardPart.None));
        }

        [Test]
        public void HiddenButtonsHaveNoPlaceAndNoHit()
        {
            Assert.That(Center(BoardPart.ToolbarApps, false), Is.EqualTo(Vector2.zero));
            Assert.That(Center(BoardPart.ToolbarArrange, true, false), Is.EqualTo(Vector2.zero));
            Assert.That(Center(BoardPart.Body), Is.EqualTo(Vector2.zero));
            Assert.That(XrToolbarRules.ButtonAt(Center(BoardPart.ToolbarArrange), Size, true, false), Is.Not.EqualTo(BoardPart.ToolbarArrange));
        }

        [Test]
        public void PointPicksTheButtonItIsOver()
        {
            foreach (var part in new[] { BoardPart.ToolbarApps, BoardPart.ToolbarArrange, BoardPart.ToolbarClose })
            {
                Assert.That(XrToolbarRules.ButtonAt(Center(part), Size, true, true), Is.EqualTo(part));
            }
            Assert.That(XrToolbarRules.ButtonAt(Vector2.zero, Size, true, true), Is.EqualTo(BoardPart.None));
            Assert.That(XrToolbarRules.ButtonAt(new Vector2(0.5f, -Size.y * 0.5f - 0.5f), Size, true, true), Is.EqualTo(BoardPart.None));
        }

        [Test]
        public void AllToolbarPartsAreToolbar()
        {
            Assert.That(XrToolbarRules.IsToolbar(BoardPart.ToolbarArrange), Is.True);
            Assert.That(XrToolbarRules.IsToolbar(BoardPart.Body), Is.False);
        }

        [Test]
        public void ToolbarStartsRightAfterTheBandSoItDoesNotCollideWithTheEdge()
        {
            var y = -(Size.y * 0.5f + XrBoardRules.BandWidth) - 0.001f;
            var ray = new Ray(new Vector3(0f, y, -2f), Vector3.forward);

            Assert.That(XrBoardRules.Pick(ray, Vector3.zero, Quaternion.identity, Size, out _), Is.EqualTo(BoardPart.None));
            Assert.That(XrToolbarRules.Pick(ray, Vector3.zero, Quaternion.identity, Size, true, true, out var distance),
                Is.EqualTo(BoardPart.ToolbarArrange));
            Assert.That(distance, Is.EqualTo(2f).Within(1e-4f));
        }

        [Test]
        public void ButtonsFollowTheBoardPose()
        {
            var rotation = Quaternion.Euler(0f, 90f, 0f);
            var center = new Vector3(3f, 1f, 0f);
            var local = Center(BoardPart.ToolbarClose);
            var world = center + rotation * new Vector3(local.x, local.y, 0f);
            var ray = new Ray(world - rotation * Vector3.forward * 2f, rotation * Vector3.forward);

            Assert.That(XrToolbarRules.Pick(ray, center, rotation, Size, true, true, out _), Is.EqualTo(BoardPart.ToolbarClose));
        }
    }
}
