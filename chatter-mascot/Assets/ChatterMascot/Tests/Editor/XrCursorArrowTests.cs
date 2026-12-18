using ChatterMascot.Xr;
using NUnit.Framework;
using UnityEngine;

namespace ChatterMascot.Tests
{
    [TestFixture]
    public sealed class XrCursorArrowTests
    {
        private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        // 凹の多角形なので、半平面ではなく偶奇で判定する
        private static bool Inside(Vector2[] polygon, Vector2 p)
        {
            var inside = false;
            for (var i = 0; i < polygon.Length; i++)
            {
                var a = polygon[i];
                var b = polygon[(i + 1) % polygon.Length];
                if ((a.y > p.y) != (b.y > p.y) && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
            }

            return inside;
        }

        [TestCase(XrCursorArrow.CornerRadius)]
        [TestCase(XrCursorArrow.CornerRadius + XrCursorArrow.BorderWidth)]
        public void FanTrianglesAllFaceTheSameWay(float distance)
        {
            var outline = XrCursorArrow.Outline(distance);
            var c = XrCursorArrow.FanCenter;
            var triangles = XrCursorArrow.FanTriangles(outline.Length);
            for (var t = 0; t < triangles.Length; t += 3)
            {
                Vector2 V(int i) => i == outline.Length ? c : outline[i];
                Assert.That(Cross(V(triangles[t + 1]) - c, V(triangles[t + 2]) - c), Is.GreaterThan(0f));
            }
        }

        [Test]
        public void BorderTipSitsAtOrigin()
        {
            var nearest = float.MaxValue;
            foreach (var p in XrCursorArrow.Outline(XrCursorArrow.CornerRadius + XrCursorArrow.BorderWidth))
                nearest = Mathf.Min(nearest, p.magnitude);
            Assert.That(nearest, Is.LessThan(1e-4f));
        }

        [Test]
        public void FillLiesInsideBorder()
        {
            var border = XrCursorArrow.Outline(XrCursorArrow.CornerRadius + XrCursorArrow.BorderWidth);
            foreach (var p in XrCursorArrow.Outline(XrCursorArrow.CornerRadius))
                Assert.That(Inside(border, p), Is.True);
        }
    }
}
