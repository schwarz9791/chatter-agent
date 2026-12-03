using ChatterMascot.Xr;
using NUnit.Framework;

namespace ChatterMascot.Tests
{
    [TestFixture]
    public sealed class XrKeyTargetTests
    {
        [Test]
        public void StartsWithoutATarget()
        {
            Assert.That(new XrKeyTarget().Current, Is.EqualTo(0));
        }

        [Test]
        public void TouchedStreamBecomesTheTarget()
        {
            var target = new XrKeyTarget();

            Assert.That(target.Touch(1), Is.True);
            Assert.That(target.Touch(2), Is.True);
            Assert.That(target.Touch(2), Is.False);
            Assert.That(target.Current, Is.EqualTo(2));
        }

        [Test]
        public void RemovingTheTargetFallsBackToTheLastOneUsed()
        {
            var target = new XrKeyTarget();
            target.Touch(1);
            target.Touch(2);
            target.Touch(3);
            target.Touch(1);

            Assert.That(target.Remove(1), Is.True);
            Assert.That(target.Current, Is.EqualTo(3));
            Assert.That(target.Remove(2), Is.False);
            Assert.That(target.Current, Is.EqualTo(3));
        }

        [Test]
        public void RemovingTheLastStreamLeavesNoTarget()
        {
            var target = new XrKeyTarget();
            target.Touch(4);

            Assert.That(target.Remove(4), Is.True);
            Assert.That(target.Current, Is.EqualTo(0));
            Assert.That(target.Remove(4), Is.False);
        }
    }
}
