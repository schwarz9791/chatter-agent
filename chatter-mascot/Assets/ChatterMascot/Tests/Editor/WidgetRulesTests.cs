using System;
using ChatterMascot.Xr;
using NUnit.Framework;
using UnityEngine;

namespace ChatterMascot.Tests
{
    [TestFixture]
    public sealed class WidgetRulesTests
    {
        [Test]
        public void TimeAndDateDoNotDependOnTheDeviceLanguage()
        {
            var now = new DateTime(2027, 1, 6, 12, 34, 56);

            Assert.That(WidgetRules.Time(now), Is.EqualTo("12:34"));
            Assert.That(WidgetRules.Date(now), Is.EqualTo("1/6 Wed"));
        }

        [Test]
        public void ModelScaleFollowsTheCharacterAndFallsBackToOne()
        {
            Assert.That(WidgetRules.ModelScale(0.34f, 1.7f), Is.EqualTo(0.2f).Within(1e-6f));
            Assert.That(WidgetRules.ModelScale(0.34f, null), Is.EqualTo(1f));
            Assert.That(WidgetRules.ModelScale(0f, 1.7f), Is.EqualTo(1f));
            Assert.That(WidgetRules.ModelScale(float.NaN, 1.7f), Is.EqualTo(1f));
        }

        [TestCase(0f, 0f, true)]
        [TestCase(0.05f, 0f, true)]
        [TestCase(0.07f, 0f, false)]
        [TestCase(0f, 1f, true)]
        [TestCase(0f, -0.05f, true)]
        [TestCase(0f, -0.07f, false)]
        public void OverTheHeadIsAColumnAboveTheTopOfTheHead(float side, float up, bool expected)
        {
            var top = new Vector3(1f, 0.25f, 2f);
            Assert.That(WidgetRules.IsOverHead(top + new Vector3(side, up, 0f), top, 0.2f), Is.EqualTo(expected));
        }

        [TestCase(-0.5f)] // 床より下
        [TestCase(0.7f)]  // 別の机の上
        public void ABoxOffTheBodyHeightIsNotAnObstacle(float centerY)
        {
            var box = new Vector3(0.1f, 0.1f, 0.1f);
            Assert.That(WidgetRules.TryObstacle(new Vector3(0f, centerY, 0f), box, 0f, 0f, 0.25f, out _), Is.False);
        }

        [TestCase(0f)]
        [TestCase(-1f)]
        [TestCase(float.NaN)]
        public void WithoutACharacterHeightThereIsNoObstacle(float height)
        {
            Assert.That(WidgetRules.TryObstacle(Vector3.zero, Vector3.one, 0f, 0f, height, out _), Is.False);
        }

        [Test]
        public void ABoxAtBodyHeightBecomesAnObstacleWidenedByTheBody()
        {
            var found = WidgetRules.TryObstacle(
                new Vector3(1f, 0.1f, 2f), new Vector3(0.2f, 0.1f, 0.02f), 0f, 0f, 0.25f, out var obstacle);

            Assert.That(found, Is.True);
            // 半分の寸法 (0.1, 0.01) に体の半径 0.03 を足した範囲
            Assert.That(obstacle.Contains(new Vector2(1.129f, 2.039f)), Is.True);
            Assert.That(obstacle.Contains(new Vector2(1.131f, 2f)), Is.False);
            Assert.That(obstacle.Contains(new Vector2(1f, 2.041f)), Is.False);
        }

        [Test]
        public void TheColumnGrowsWithTheCharacter()
        {
            var top = new Vector3(0f, 1.6f, 0f);
            Assert.That(WidgetRules.IsOverHead(top + Vector3.right * 0.3f, top, 1.6f), Is.True);
        }
    }
}
