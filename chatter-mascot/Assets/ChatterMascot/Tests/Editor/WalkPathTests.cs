using ChatterMascot.Xr;
using NUnit.Framework;
using UnityEngine;

namespace ChatterMascot.Tests
{
    [TestFixture]
    public sealed class WalkPathTests
    {
        private const float Radius = 0.2f;
        private const float BodyRadius = 0.03f;
        private static readonly Vector2 Center = Vector2.zero;
        private static readonly WalkObstacle Clock =
            new WalkObstacle(Vector2.zero, new Vector2(0.08f, 0.01f), 0f, BodyRadius);

        [TestCase(30f)]
        [TestCase(90f)]
        [TestCase(-135f)]
        public void YawHasTheSameSignAsUnity(float yaw)
        {
            var obstacle = new WalkObstacle(Vector2.zero, new Vector2(0.1f, 0.001f), yaw, 0.001f);
            var tip = Quaternion.Euler(0f, yaw, 0f) * new Vector3(0.09f, 0f, 0f);

            Assert.That(obstacle.Contains(new Vector2(tip.x, tip.z)), Is.True);
        }

        [Test]
        public void WithoutObstaclesTheNextPointIsTheDestination()
        {
            var to = new Vector2(0.1f, 0.1f);

            Assert.That(new WalkPath().TryNext(Center, to, null, Center, Radius, out var next), Is.True);
            Assert.That(next, Is.EqualTo(to));
        }

        [Test]
        public void GoesAroundAClockInTheMiddle()
        {
            var path = new WalkPath();
            var obstacles = new[] { Clock };
            var from = new Vector2(0f, -0.15f);
            var to = new Vector2(0f, 0.15f);

            // 次の点まで瞬時に進んで辿る。どの区間も時計を横切らずに目的地へ着く
            for (var i = 0; from != to; i++)
            {
                Assert.That(i, Is.LessThan(5));
                Assert.That(path.TryNext(from, to, obstacles, Center, Radius, out var next), Is.True);
                Assert.That(Clock.Crosses(from, next), Is.False);
                from = next;
            }
        }

        [Test]
        public void FailsWhenTheDestinationIsInsideAnObstacle()
        {
            Assert.That(new WalkPath().TryNext(new Vector2(0f, -0.15f), Center, new[] { Clock }, Center, Radius, out _), Is.False);
        }

        [Test]
        public void LeavesThroughTheNearestSideWhenStartingInside()
        {
            var from = new Vector2(0.02f, 0.01f);

            var found = new WalkPath().TryNext(from, new Vector2(0f, -0.15f), new[] { Clock }, Center, Radius, out var next);

            Assert.That(found, Is.True);
            Assert.That(next.x, Is.EqualTo(from.x).Within(1e-5f));
            Assert.That(next.y, Is.GreaterThan(from.y));
            Assert.That(Clock.Contains(next), Is.False);
        }

        [Test]
        public void LeavesOverlappingObstaclesInAnyOrder()
        {
            var chair = new WalkObstacle(new Vector2(-0.196f, 0.003f), new Vector2(0.0345f, 0.035f), 230f, BodyRadius);
            var clock = new WalkObstacle(new Vector2(-0.148f, -0.089f), new Vector2(0.08f, 0.01f), 105f, BodyRadius);
            var from = new Vector2(-0.162f, -0.035f);
            var to = new Vector2(0.1f, 0.1f);
            var path = new WalkPath();

            Assert.That(path.TryNext(from, to, new[] { chair, clock }, Center, Radius, out var next), Is.True);
            Assert.That(path.TryNext(from, to, new[] { clock, chair }, Center, Radius, out var swapped), Is.True);
            Assert.That(swapped, Is.EqualTo(next));
        }

        [Test]
        public void LeavesTowardTheSideThatReachesTheDestination()
        {
            var clock = new WalkObstacle(new Vector2(0f, 0.15f), new Vector2(0.08f, 0.01f), 0f, BodyRadius);

            var found = new WalkPath().TryNext(
                new Vector2(0f, 0.17f), new Vector2(0f, -0.1f), new[] { clock }, Center, Radius, out var next);

            Assert.That(found, Is.True);
            Assert.That(next.y, Is.LessThan(0.15f));
        }

        [Test]
        public void LeavesThroughTheOppositeSideWhenTheNearestIsBlocked()
        {
            var lid = new WalkObstacle(new Vector2(0f, 0.08f), new Vector2(0.03f, 0.01f), 0f, BodyRadius);
            var from = new Vector2(0f, 0.001f);

            var found = new WalkPath().TryNext(
                from, new Vector2(0f, -0.15f), new[] { Clock, lid }, Center, Radius, out var next);

            Assert.That(found, Is.True);
            Assert.That(next.x, Is.EqualTo(from.x).Within(1e-5f));
            Assert.That(next.y, Is.LessThan(from.y));
        }

        [Test]
        public void FailsWhenAWallClosesTheCircle()
        {
            var wall = new WalkObstacle(Center, new Vector2(0.3f, 0.01f), 0f, BodyRadius);

            var found = new WalkPath().TryNext(
                new Vector2(0f, -0.15f), new Vector2(0f, 0.15f), new[] { wall }, Center, Radius, out _);

            Assert.That(found, Is.False);
        }
    }
}
