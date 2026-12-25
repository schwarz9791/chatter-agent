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

        [Test]
        public void TheColumnGrowsWithTheCharacter()
        {
            var top = new Vector3(0f, 1.6f, 0f);
            Assert.That(WidgetRules.IsOverHead(top + Vector3.right * 0.3f, top, 1.6f), Is.True);
        }
    }
}
