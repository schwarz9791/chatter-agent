using ChatterMascot.Xr;
using NUnit.Framework;

namespace ChatterMascot.Tests
{
    public class XrViewRulesTests
    {
        [TestCase(ViewLevel.Hidden, XrDimmingRules.InThreshold, ViewLevel.Full)]
        [TestCase(ViewLevel.Full, 0f, ViewLevel.Hidden)]
        [TestCase(ViewLevel.Hidden, 0.01f, ViewLevel.Edge)]
        [TestCase(ViewLevel.Full, XrDimmingRules.OutThreshold, ViewLevel.Edge)]
        [TestCase(ViewLevel.Full, 0.3f, ViewLevel.Full)]
        [TestCase(ViewLevel.Edge, 0.3f, ViewLevel.Edge)]
        public void Target_FollowsCoverageWithHysteresis(ViewLevel current, float coverage, ViewLevel expected)
        {
            Assert.That(BoardViewing.Target(current, coverage), Is.EqualTo(expected));
        }

        [Test]
        public void Update_RaisingIsImmediate()
        {
            var v = new BoardViewing();
            v.Update(0f, 0f);
            Assert.That(v.Update(2f, 0f), Is.True);
            Assert.That(v.Level, Is.EqualTo(ViewLevel.Hidden));
            Assert.That(v.Update(2.1f, 0.1f), Is.True);
            Assert.That(v.Level, Is.EqualTo(ViewLevel.Edge));
            Assert.That(v.Update(2.2f, 1f), Is.True);
            Assert.That(v.Level, Is.EqualTo(ViewLevel.Full));
        }

        [Test]
        public void Update_LoweringWaitsSettleSeconds()
        {
            var v = new BoardViewing();
            Assert.That(v.Update(0f, 0f), Is.False);
            Assert.That(v.Update(1.9f, 0f), Is.False);
            Assert.That(v.Level, Is.EqualTo(ViewLevel.Full));
            Assert.That(v.Update(2f, 0f), Is.True);
            Assert.That(v.Level, Is.EqualTo(ViewLevel.Hidden));
            Assert.That(v.Update(10f, 0f), Is.False);
        }

        [Test]
        public void Update_LookingBackRestartsTheWait()
        {
            var v = new BoardViewing();
            v.Update(0f, 0f);
            v.Update(1.5f, 1f);
            v.Update(2f, 0f);
            Assert.That(v.Update(3.9f, 0f), Is.False);
            Assert.That(v.Update(4f, 0f), Is.True);
        }

        [Test]
        public void Update_MovingBetweenEdgeAndHidden_KeepsWaitingAndTakesTheLatest()
        {
            var v = new BoardViewing();
            v.Update(0f, 0.1f);
            v.Update(1f, 0f);
            Assert.That(v.Update(2f, 0.1f), Is.True);
            Assert.That(v.Level, Is.EqualTo(ViewLevel.Edge));
        }
    }
}
