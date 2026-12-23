using ChatterMascot.Xr;
using NUnit.Framework;

namespace ChatterMascot.Tests
{
    /// <summary>
    /// <see cref="XrPlaneHealth"/> の判定。死んでいる条件、待ち、間隔、上限、健全に戻ったときの回数。
    /// </summary>
    [TestFixture]
    public sealed class XrPlaneHealthTests
    {
        private const double Dead = XrPlaneHealth.DeadSeconds;
        private const double Retry = XrPlaneHealth.RetrySeconds;

        [Test]
        public void NoPlanesIsNotDead()
        {
            var health = new XrPlaneHealth();
            Assert.That(health.ShouldRebuild(0, 0, 0), Is.False);
            Assert.That(health.ShouldRebuild(0, 0, Dead * 10), Is.False);
        }

        [Test]
        public void OneSizedPlaneIsHealthy()
        {
            var health = new XrPlaneHealth();
            Assert.That(health.ShouldRebuild(60, 1, 0), Is.False);
            Assert.That(health.ShouldRebuild(60, 1, Dead * 10), Is.False);
        }

        [Test]
        public void WaitsUntilDeadLongEnough()
        {
            var health = new XrPlaneHealth();
            Assert.That(health.ShouldRebuild(60, 0, 100), Is.False);
            Assert.That(health.ShouldRebuild(60, 0, 100 + Dead - 0.1), Is.False);
            Assert.That(health.ShouldRebuild(60, 0, 100 + Dead), Is.True);
        }

        [Test]
        public void SpacesAttempts()
        {
            var health = new XrPlaneHealth();
            health.ShouldRebuild(60, 0, 0);
            Assert.That(health.ShouldRebuild(60, 0, Dead), Is.True);
            Assert.That(health.ShouldRebuild(60, 0, Dead + Retry - 0.1), Is.False);
            Assert.That(health.ShouldRebuild(60, 0, Dead + Retry), Is.True);
        }

        [Test]
        public void StopsAtTheLimit()
        {
            var health = new XrPlaneHealth();
            var now = 0.0;
            health.ShouldRebuild(60, 0, now);
            now += Dead;
            for (var i = 0; i < XrPlaneHealth.MaxAttempts; i++)
            {
                Assert.That(health.ShouldRebuild(60, 0, now), Is.True);
                now += Retry;
            }

            Assert.That(health.ShouldRebuild(60, 0, now + Retry * 10), Is.False);
        }

        [Test]
        public void AttemptsResetWhenHealthy()
        {
            var health = new XrPlaneHealth();
            health.ShouldRebuild(60, 0, 0);
            Assert.That(health.ShouldRebuild(60, 0, Dead), Is.True);
            Assert.That(health.Attempts, Is.EqualTo(1));

            health.ShouldRebuild(60, 1, Dead + 1);
            Assert.That(health.Attempts, Is.EqualTo(0));

            // 次に死んだときは、待ちからやり直す。
            Assert.That(health.ShouldRebuild(60, 0, 100), Is.False);
            Assert.That(health.ShouldRebuild(60, 0, 100 + Dead), Is.True);
        }

        [Test]
        public void ResetStartsOverAfterTheLimit()
        {
            var health = new XrPlaneHealth();
            var now = 0.0;
            health.ShouldRebuild(60, 0, now);
            now += Dead;
            for (var i = 0; i < XrPlaneHealth.MaxAttempts; i++)
            {
                Assert.That(health.ShouldRebuild(60, 0, now), Is.True);
                now += Retry;
            }

            Assert.That(health.ShouldRebuild(60, 0, now), Is.False);

            health.Reset();
            Assert.That(health.Attempts, Is.EqualTo(0));
            Assert.That(health.ShouldRebuild(60, 0, now), Is.False);
            Assert.That(health.ShouldRebuild(60, 0, now + Dead), Is.True);
        }

        [Test]
        public void EmptyAfterRebuildIsStillDead()
        {
            var health = new XrPlaneHealth();
            var now = 0.0;
            health.ShouldRebuild(60, 0, now);
            now += Dead;
            Assert.That(health.ShouldRebuild(60, 0, now), Is.True);

            for (var i = 1; i < XrPlaneHealth.MaxAttempts; i++)
            {
                Assert.That(health.ShouldRebuild(0, 0, now + 1), Is.False);
                now += Retry;
                Assert.That(health.ShouldRebuild(0, 0, now), Is.True);
            }

            Assert.That(health.ShouldRebuild(0, 0, now + Retry), Is.False);
        }

        [Test]
        public void EmptyAfterRebuildIsStillDeadAcrossReset()
        {
            var health = new XrPlaneHealth();
            health.ShouldRebuild(60, 0, 0);
            Assert.That(health.ShouldRebuild(60, 0, Dead), Is.True);

            health.Reset();
            var now = Dead + 1;
            Assert.That(health.ShouldRebuild(0, 0, now), Is.False);
            now += Dead;
            for (var i = 0; i < XrPlaneHealth.MaxAttempts; i++)
            {
                if (i > 0) now += Retry;
                Assert.That(health.ShouldRebuild(0, 0, now), Is.True);
            }

            Assert.That(health.TakeGaveUp(now + Retry), Is.True);

            // 健全に戻った後の0枚は、何も見えていないだけ
            health.ShouldRebuild(1, 1, now + Retry);
            health.Reset();
            Assert.That(health.ShouldRebuild(0, 0, now + Retry), Is.False);
            Assert.That(health.ShouldRebuild(0, 0, now + Retry + Dead * 10), Is.False);
        }

        [Test]
        public void GivesUpOnceAfterTheLastAttemptFails()
        {
            var health = new XrPlaneHealth();
            var now = GiveUp(health, 0);

            Assert.That(health.TakeGaveUp(now + Retry), Is.False, "2回目は知らせない");

            // 健全に戻った後にもう一度死んだら、あらためて知らせる
            health.ShouldRebuild(60, 1, now + Retry);
            GiveUp(health, now + Retry * 2);
        }

        [Test]
        public void DoesNotGiveUpWhenTheLastAttemptWorks()
        {
            var health = new XrPlaneHealth();
            var now = UseAllAttempts(health, 0);

            health.ShouldRebuild(1, 1, now + 1);
            Assert.That(health.TakeGaveUp(now + Retry), Is.False);
        }

        [Test]
        public void ResetAllowsGivingUpAgain()
        {
            var health = new XrPlaneHealth();
            var now = GiveUp(health, 0);

            health.Reset();
            Assert.That(health.TakeGaveUp(now + Retry), Is.False);
            GiveUp(health, now + Retry);
        }

        /// <summary>上限まで立て直す。返り値は最後の試行の時刻。</summary>
        private static double UseAllAttempts(XrPlaneHealth health, double now)
        {
            health.ShouldRebuild(60, 0, now);
            now += Dead;
            for (var i = 0; i < XrPlaneHealth.MaxAttempts; i++)
            {
                if (i > 0) now += Retry;
                Assert.That(health.ShouldRebuild(60, 0, now), Is.True);
                Assert.That(health.TakeGaveUp(now), Is.False);
            }

            return now;
        }

        /// <summary>上限まで立て直して諦めるところまで進める。返り値は諦めた時刻。</summary>
        private static double GiveUp(XrPlaneHealth health, double now)
        {
            now = UseAllAttempts(health, now);
            Assert.That(health.TakeGaveUp(now + Retry - 0.1), Is.False);
            now += Retry;
            Assert.That(health.ShouldRebuild(60, 0, now), Is.False);
            Assert.That(health.TakeGaveUp(now), Is.True);
            return now;
        }
    }
}
