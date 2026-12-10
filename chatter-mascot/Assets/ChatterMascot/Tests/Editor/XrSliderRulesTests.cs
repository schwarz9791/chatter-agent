using ChatterMascot.Xr;
using NUnit.Framework;

namespace ChatterMascot.Tests
{
    /// <summary><see cref="XrSliderRules"/> の、x と段の番号の対応。</summary>
    [TestFixture]
    public sealed class XrSliderRulesTests
    {
        private const float Left = 10f;
        private const float Right = 110f;
        private const float Tolerance = 1e-4f;

        [Test]
        public void NearestStepAtTheEnds()
        {
            Assert.That(XrSliderRules.NearestStep(Left, Left, Right, 5), Is.EqualTo(0));
            Assert.That(XrSliderRules.NearestStep(Right, Left, Right, 5), Is.EqualTo(4));
        }

        [Test]
        public void NearestStepInTheMiddle()
        {
            // 5 段なら段の間隔は 25
            Assert.That(XrSliderRules.NearestStep(60f, Left, Right, 5), Is.EqualTo(2));
            Assert.That(XrSliderRules.NearestStep(35f, Left, Right, 5), Is.EqualTo(1));
            Assert.That(XrSliderRules.NearestStep(47f, Left, Right, 5), Is.EqualTo(1));
            Assert.That(XrSliderRules.NearestStep(48f, Left, Right, 5), Is.EqualTo(2));
        }

        [Test]
        public void NearestStepClampsOutsideTheTrack()
        {
            Assert.That(XrSliderRules.NearestStep(-500f, Left, Right, 5), Is.EqualTo(0));
            Assert.That(XrSliderRules.NearestStep(500f, Left, Right, 5), Is.EqualTo(4));
        }

        [Test]
        public void TwoStepsSplitAtTheMiddle()
        {
            Assert.That(XrSliderRules.NearestStep(59f, Left, Right, 2), Is.EqualTo(0));
            Assert.That(XrSliderRules.NearestStep(61f, Left, Right, 2), Is.EqualTo(1));
        }

        [Test]
        public void DegenerateCounts()
        {
            Assert.That(XrSliderRules.NearestStep(50f, Left, Right, 1), Is.EqualTo(0));
            Assert.That(XrSliderRules.NearestStep(50f, Left, Right, 0), Is.EqualTo(-1));
        }

        [Test]
        public void StepXSpacesStepsEvenly()
        {
            Assert.That(XrSliderRules.StepX(0, Left, Right, 5), Is.EqualTo(Left).Within(Tolerance));
            Assert.That(XrSliderRules.StepX(2, Left, Right, 5), Is.EqualTo(60f).Within(Tolerance));
            Assert.That(XrSliderRules.StepX(4, Left, Right, 5), Is.EqualTo(Right).Within(Tolerance));
            Assert.That(XrSliderRules.StepX(9, Left, Right, 5), Is.EqualTo(Right).Within(Tolerance));
            Assert.That(XrSliderRules.StepX(0, Left, Right, 1), Is.EqualTo(Left).Within(Tolerance));
        }

        [Test]
        public void StepXAndNearestStepRoundTrip()
        {
            for (var i = 0; i < 6; i++)
            {
                Assert.That(XrSliderRules.NearestStep(XrSliderRules.StepX(i, Left, Right, 6), Left, Right, 6), Is.EqualTo(i));
            }
        }
    }
}
