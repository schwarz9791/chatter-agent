using System.Collections.Generic;
using ChatterMascot.Xr;
using NUnit.Framework;
using UnityEngine;

namespace ChatterMascot.Tests
{
    [TestFixture]
    public sealed class XrBoardLayoutTests
    {
        private static readonly Vector2 Size = new Vector2(1.2f, 0.8f);
        private static readonly List<BoardFootprint> None = new List<BoardFootprint>();

        private static readonly Vector3 Viewer = new Vector3(0.5f, 1.4f, -1f);

        private static BoardFootprint Front(Vector2 size, float distance = 1.5f, float yawDegrees = 0f, float height = 1.4f)
        {
            var direction = Quaternion.Euler(0f, yawDegrees, 0f) * Vector3.forward;
            var position = new Vector3(Viewer.x, height, Viewer.z) + direction * distance;
            return new BoardFootprint(position, Quaternion.LookRotation(direction, Vector3.up), size);
        }

        private static float YawOf(Vector3 position)
        {
            var d = position - Viewer;
            return Mathf.Atan2(d.x, d.z);
        }

        private static float FlatDistance(Vector3 position)
        {
            var d = position - Viewer;
            return new Vector2(d.x, d.z).magnitude;
        }

        [Test]
        public void NewBoardKeepsTheSourceDistanceAndHeight()
        {
            var source = Front(Size, distance: 2.2f, yawDegrees: 30f, height: 1.7f);

            var (position, _) = XrBoardLayout.NextTo(Viewer, source, new Vector2(0.6f, 0.9f), new List<BoardFootprint> { source });

            Assert.That(FlatDistance(position), Is.EqualTo(2.2f).Within(1e-3f));
            Assert.That(position.y, Is.EqualTo(1.7f).Within(1e-4f));
        }

        [Test]
        public void NewBoardFacesTheViewerLevel()
        {
            var source = Front(Size, yawDegrees: -20f);

            var (position, rotation) = XrBoardLayout.NextTo(Viewer, source, Size, None);

            var forward = rotation * Vector3.forward;
            var away = new Vector3(position.x - Viewer.x, 0f, position.z - Viewer.z).normalized;
            Assert.That(forward.y, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(Vector3.Dot(forward, away), Is.GreaterThan(0.9999f));
        }

        [Test]
        public void NewBoardIsToTheRightWithAGap()
        {
            var source = Front(Size, yawDegrees: 15f);
            var size = new Vector2(0.6f, 0.9f);

            var (position, _) = XrBoardLayout.NextTo(Viewer, source, size, new List<BoardFootprint> { source });

            var distance = 1.5f;
            var expected = Mathf.Atan(Size.x * 0.5f / distance) + Mathf.Atan(XrBoardLayout.BoardGap / distance)
                           + Mathf.Atan(size.x * 0.5f / distance);
            Assert.That(YawOf(position) - YawOf(source.Position), Is.EqualTo(expected).Within(1e-3f));
        }

        [Test]
        public void SlidesFurtherRightPastBoardsInTheWay()
        {
            var source = Front(Size);
            var (first, _) = XrBoardLayout.NextTo(Viewer, source, Size, None);
            var blocker = new BoardFootprint(first, Quaternion.identity, Size);

            var (position, _) = XrBoardLayout.NextTo(Viewer, source, Size, new List<BoardFootprint> { source, blocker });

            var distance = 1.5f;
            var expected = YawOf(first) + Mathf.Atan(Size.x * 0.5f / distance) * 2f + Mathf.Atan(XrBoardLayout.BoardGap / distance);
            Assert.That(YawOf(position), Is.EqualTo(expected).Within(1e-3f));
        }

        [Test]
        public void SlidesPastSeveralBoardsInARow()
        {
            var source = Front(Size);
            var others = new List<BoardFootprint> { source };
            var last = Vector3.zero;
            for (var i = 0; i < 3; i++)
            {
                var (p, r) = XrBoardLayout.NextTo(Viewer, source, Size, others);
                Assert.That(YawOf(p), Is.GreaterThan(i == 0 ? YawOf(source.Position) : YawOf(last)));
                others.Add(new BoardFootprint(p, r, Size));
                last = p;
            }
        }

        [Test]
        public void BoardsAboveOrBelowDoNotBlock()
        {
            var source = Front(Size);
            var (free, _) = XrBoardLayout.NextTo(Viewer, source, Size, None);
            var above = new BoardFootprint(free + Vector3.up * (Size.y + 0.1f), Quaternion.identity, Size);

            var (position, _) = XrBoardLayout.NextTo(Viewer, source, Size, new List<BoardFootprint> { source, above });

            Assert.That(Vector3.Distance(position, free), Is.LessThan(1e-4f));
        }

        private static float ElevationOf(Vector3 position)
        {
            var d = position - Viewer;
            return Mathf.Atan2(d.y, new Vector2(d.x, d.z).magnitude);
        }

        private static BoardFootprint At((Vector3 position, Quaternion rotation) pose, Vector2 size) =>
            new BoardFootprint(pose.position, pose.rotation, size);

        // 中心の板を足した直後（ほかに板が無い）の次の板
        private static (Vector3 position, Quaternion rotation) NextAround(
            BoardFootprint center, Vector2 size, params BoardFootprint[] others)
        {
            var all = new List<BoardFootprint> { center };
            all.AddRange(others);
            return XrBoardLayout.Around(Viewer, center, size, all);
        }

        [Test]
        public void SecondBoardGoesLeftThirdRightFourthAbove()
        {
            var center = Front(Size, yawDegrees: 25f);
            var second = NextAround(center, Size);
            var third = NextAround(center, Size, At(second, Size));
            var fourth = NextAround(center, Size, At(second, Size), At(third, Size));

            Assert.That(YawOf(second.position), Is.LessThan(YawOf(center.Position)));
            Assert.That(YawOf(third.position), Is.GreaterThan(YawOf(center.Position)));
            Assert.That(YawOf(fourth.position), Is.EqualTo(YawOf(center.Position)).Within(1e-3f));
            Assert.That(ElevationOf(fourth.position), Is.GreaterThan(ElevationOf(center.Position)));
        }

        [Test]
        public void AroundKeepsTheCenterDistanceAndFacesTheViewer()
        {
            var center = Front(Size, distance: 2.4f, yawDegrees: -40f, height: 1.9f);
            var offset = center.Position - Viewer;

            var pose = NextAround(center, new Vector2(0.6f, 0.9f));

            Assert.That(Vector3.Distance(pose.position, Viewer), Is.EqualTo(offset.magnitude).Within(1e-3f));
            Assert.That(Vector3.Dot(pose.rotation * Vector3.forward, (pose.position - Viewer).normalized), Is.GreaterThan(0.9999f));
        }

        [Test]
        public void AroundFollowsTheCenterAndNotTheGaze()
        {
            var center = Front(Size, yawDegrees: 70f);

            var pose = NextAround(center, Size);

            var distance = DistanceOf(center);
            var expected = Mathf.Atan(Size.x * 0.5f / distance) * 2f + Mathf.Atan(XrBoardLayout.BoardGap / distance);
            Assert.That(YawOf(center.Position) - YawOf(pose.position), Is.EqualTo(expected).Within(1e-3f));
        }

        private static float DistanceOf(BoardFootprint board) => (board.Position - Viewer).magnitude;

        [Test]
        public void AroundSkipsAnOccupiedSlot()
        {
            var center = Front(Size);
            var left = NextAround(center, Size);

            var pose = NextAround(center, Size, At(left, Size));

            Assert.That(YawOf(pose.position), Is.GreaterThan(YawOf(center.Position)));
            Assert.That(Vector3.Distance(pose.position, left.position), Is.GreaterThan(Size.x * 0.5f));
        }

        [Test]
        public void AroundIgnoresASlotTakenOnlyAtAnotherHeight()
        {
            var center = Front(Size);
            var left = NextAround(center, Size);
            var far = new BoardFootprint(left.position + Vector3.up * 3f, Quaternion.identity, Size);

            var pose = NextAround(center, Size, far);

            Assert.That(Vector3.Distance(pose.position, left.position), Is.LessThan(1e-3f));
        }

        [Test]
        public void AroundFallsBackToTheRightOfTheCenterWhenEverySlotIsTaken()
        {
            var center = Front(Size);
            var second = At(NextAround(center, Size), Size);
            var third = At(NextAround(center, Size, second), Size);
            var fourth = At(NextAround(center, Size, second, third), Size);

            var pose = NextAround(center, Size, second, third, fourth);

            var taken = new[] { center, second, third, fourth };
            foreach (var board in taken)
            {
                Assert.That(Vector3.Distance(pose.position, board.Position), Is.GreaterThan(0.5f));
            }
            Assert.That(YawOf(pose.position), Is.GreaterThan(YawOf(third.Position)));
        }

        [Test]
        public void AroundPutsTheTopSlotAboveAnElevatedCenter()
        {
            var center = Front(Size, height: 1.8f);

            var fourthPose = NextAround(center, Size, At(NextAround(center, Size), Size),
                At(NextAround(center, Size, At(NextAround(center, Size), Size)), Size));

            Assert.That(ElevationOf(fourthPose.position), Is.GreaterThan(ElevationOf(center.Position) + Mathf.Atan(Size.y * 0.5f / 1.5f)));
        }

        [Test]
        public void SlotZeroIsTheCenter()
        {
            var (position, _) = XrBoardLayout.Slot(Viewer, 0.3f, 0.2f, 2f, 0, new[] { Size });

            Assert.That(YawOf(position), Is.EqualTo(0.3f).Within(1e-4f));
            Assert.That(ElevationOf(position), Is.EqualTo(0.2f).Within(1e-4f));
            Assert.That(Vector3.Distance(position, Viewer), Is.EqualTo(2f).Within(1e-4f));
        }

        [Test]
        public void RowOfOneMatchesTheInitialPose()
        {
            var viewer = new Vector3(0.5f, 1.3f, -1f);
            var forward = new Vector3(1f, 0.2f, 1f);

            var row = XrBoardLayout.Row(viewer, forward, new List<Vector2> { Size });
            var (position, rotation) = XrBoardRules.InitialPose(viewer, forward);

            Assert.That(Vector3.Distance(row[0].position, position), Is.LessThan(1e-4f));
            Assert.That(Quaternion.Angle(row[0].rotation, rotation), Is.LessThan(0.01f));
        }

        [Test]
        public void EmptyRowIsEmpty()
        {
            Assert.That(XrBoardLayout.Row(Vector3.zero, Vector3.forward, new List<Vector2>()), Is.Empty);
        }

        private static List<Vector2> FourSizes() =>
            new List<Vector2> { Size, new Vector2(0.6f, 0.9f), new Vector2(1.0f, 0.5f), new Vector2(0.9f, 1.1f) };

        [Test]
        public void EveryRowBoardIsAtTheSameDistanceAndFacesTheViewer()
        {
            var viewer = new Vector3(1f, 1.4f, 2f);
            var row = XrBoardLayout.Row(viewer, new Vector3(1f, 0f, 1f), FourSizes());

            Assert.That(row.Length, Is.EqualTo(4));
            foreach (var (position, rotation) in row)
            {
                Assert.That(Vector3.Distance(viewer, position), Is.EqualTo(XrBoardRules.DefaultDistance).Within(1e-3f));
                Assert.That(Vector3.Dot(rotation * Vector3.forward, (position - viewer).normalized), Is.GreaterThan(0.9999f));
            }
        }

        [Test]
        public void RowPutsSecondOnTheLeftThirdOnTheRightAndFourthAbove()
        {
            var viewer = new Vector3(0f, 1.4f, 0f);
            var sizes = FourSizes();
            var row = XrBoardLayout.Row(viewer, Vector3.forward, sizes);

            Assert.That(row[0].position.x, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(row[0].position.y, Is.EqualTo(viewer.y).Within(1e-4f));
            Assert.That(row[1].position.x, Is.LessThan(row[0].position.x));
            Assert.That(row[2].position.x, Is.GreaterThan(row[0].position.x));
            Assert.That(row[3].position.x, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(row[3].position.y, Is.GreaterThan(viewer.y));

            // 4 枚目の下端は、横に並んだ板の上端より上（仰角で見て重ならない）
            var distance = XrBoardRules.DefaultDistance;
            var fourthBottom = Mathf.Asin((row[3].position.y - viewer.y) / distance) - Mathf.Atan(sizes[3].y * 0.5f / distance);
            for (var i = 0; i < 3; i++)
            {
                Assert.That(fourthBottom, Is.GreaterThan(Mathf.Atan(sizes[i].y * 0.5f / distance)));
            }
        }

        [Test]
        public void RowSideBoardsLeaveAGapAngle()
        {
            var viewer = Vector3.zero;
            var distance = XrBoardRules.DefaultDistance;
            var row = XrBoardLayout.Row(viewer, Vector3.forward, FourSizes());

            var expected = Mathf.Atan(Size.x * 0.5f / distance) + Mathf.Atan(XrBoardLayout.BoardGap / distance)
                           + Mathf.Atan(0.6f * 0.5f / distance);
            Assert.That(-Mathf.Atan2(row[1].position.x, row[1].position.z), Is.EqualTo(expected).Within(1e-3f));
        }

        [Test]
        public void RowOfThreeUsesTheFirstSlots()
        {
            var four = XrBoardLayout.Row(Vector3.zero, Vector3.forward, FourSizes());
            var three = XrBoardLayout.Row(Vector3.zero, Vector3.forward, FourSizes().GetRange(0, 3));

            Assert.That(three.Length, Is.EqualTo(3));
            for (var i = 0; i < 3; i++)
            {
                Assert.That(Vector3.Distance(three[i].position, four[i].position), Is.LessThan(1e-4f));
            }
        }

        [Test]
        public void RowOfTwoPutsTheSeamInFront()
        {
            var sizes = FourSizes().GetRange(0, 2);
            var row = XrBoardLayout.Row(Vector3.zero, Vector3.forward, sizes);

            var d = XrBoardRules.DefaultDistance;
            var right = Mathf.Atan2(row[0].position.x, row[0].position.z) - Mathf.Atan(sizes[0].x * 0.5f / d);
            var left = -Mathf.Atan2(row[1].position.x, row[1].position.z) - Mathf.Atan(sizes[1].x * 0.5f / d);
            Assert.That(right, Is.GreaterThan(0f));
            Assert.That(left, Is.EqualTo(right).Within(1e-4f));
        }

        [TestCase(0.4f)]
        [TestCase(1.4f)]
        [TestCase(2.6f)]
        public void SeamKeepsTheFirstOfTwoInPlaceAndCentersItOnceAThirdComes(float height)
        {
            var first = Front(Size, distance: 2f, yawDegrees: 30f, height: height);

            var seam = XrBoardLayout.SeamOf(Viewer, first.Position, FourSizes()[0]);
            var two = XrBoardLayout.Arrange(Viewer, seam, FourSizes().GetRange(0, 2));
            var three = XrBoardLayout.Arrange(Viewer, seam, FourSizes().GetRange(0, 3));

            Assert.That(Vector3.Distance(two[0].position, first.Position), Is.LessThan(1e-4f));
            Assert.That(YawOf(two[1].position), Is.LessThan(YawOf(seam)));
            Assert.That(Vector3.Distance(three[0].position, seam), Is.LessThan(1e-4f));
        }

        private static List<Vector2> FiveSizes()
        {
            var sizes = FourSizes();
            sizes.Add(new Vector2(1.3f, 0.6f));
            return sizes;
        }

        [Test]
        public void RowOfFivePutsTwoOnTopAndKeepsTheBottomRow()
        {
            var three = XrBoardLayout.Row(Vector3.zero, Vector3.forward, FiveSizes().GetRange(0, 3));
            var five = XrBoardLayout.Row(Vector3.zero, Vector3.forward, FiveSizes());

            for (var i = 0; i < 3; i++) Assert.That(Vector3.Distance(five[i].position, three[i].position), Is.LessThan(1e-4f));
            Assert.That(five[3].position.x, Is.LessThan(0f));
            Assert.That(five[4].position.x, Is.GreaterThan(0f));
            Assert.That(five[3].position.y, Is.GreaterThan(0f));
            Assert.That(five[4].position.y, Is.GreaterThan(0f));
        }

        [TestCase(1f)]
        [TestCase(1.5f)]
        public void TopPairCornersStayOnTheirOwnSideOfTheFront(float scale)
        {
            var sizes = FiveSizes();
            for (var i = 0; i < sizes.Count; i++) sizes[i] *= scale;

            var row = XrBoardLayout.Row(Vector3.zero, Vector3.forward, sizes);

            foreach (var (slot, side) in new[] { (3, -1f), (4, 1f) })
            {
                foreach (var x in new[] { -0.5f, 0.5f })
                {
                    foreach (var y in new[] { -0.5f, 0.5f })
                    {
                        var corner = row[slot].position + row[slot].rotation * new Vector3(sizes[slot].x * x, sizes[slot].y * y, 0f);
                        Assert.That(corner.x * side, Is.GreaterThan(0f), $"slot {slot} corner {x},{y}");
                    }
                }
            }
        }

        [TestCase(3, 4)]
        [TestCase(4, 3)]
        public void AroundFillsTheFreeTopCornerNextToTheOtherTopBoard(int taken, int free)
        {
            var sizes = FiveSizes();
            var center = Front(sizes[0], distance: 2f);
            var five = XrBoardLayout.Arrange(Viewer, center.Position, sizes);
            var others = new List<BoardFootprint>();
            foreach (var slot in new[] { 0, 1, 2, taken }) others.Add(At(five[slot], sizes[slot]));

            var pose = XrBoardLayout.Around(Viewer, others[0], sizes[free], others);

            Assert.That(Mathf.Sign(YawOf(pose.position)), Is.EqualTo(Mathf.Sign(YawOf(five[free].position))));
            Assert.That(ElevationOf(pose.position), Is.GreaterThan(Mathf.Atan(sizes[0].y * 0.5f / 2f)));
        }

        [Test]
        public void BothTopBoardsGoBelowTogether()
        {
            var sizes = new List<Vector2> { Size, Size, Size, new Vector2(0.6f, 0.2f), new Vector2(0.6f, 1.4f) };
            // 低い方だけなら上限に収まり、高い方は越える仰角
            var center = Viewer + Quaternion.Euler(-25f, 0f, 0f) * Vector3.forward * 1.5f;

            var poses = XrBoardLayout.Arrange(Viewer, center, sizes);

            Assert.That(poses[3].position.y, Is.LessThan(center.y));
            Assert.That(poses[4].position.y, Is.LessThan(center.y));
        }

        [Test]
        public void RowReturnsOnlyUpToTheMaximum()
        {
            var sizes = FiveSizes();
            sizes.Add(Size);

            Assert.That(XrBoardLayout.Row(Vector3.zero, Vector3.forward, sizes).Length, Is.EqualTo(XrBoardLayout.MaxBoards));
        }

        [Test]
        public void NearestBoardHasRankZero()
        {
            Assert.That(XrBoardLayout.DepthRanks(new[] { 2f, 1f, 3f }), Is.EqualTo(new[] { 1, 0, 2 }));
        }

        [Test]
        public void EqualDistancesKeepTheirOrder()
        {
            Assert.That(XrBoardLayout.DepthRanks(new[] { 1f, 1f }), Is.EqualTo(new[] { 0, 1 }));
        }

        [Test]
        public void SmallDepthDifferenceDoesNotNeedRearranging()
        {
            Assert.That(XrBoardLayout.NeedsRearrange(new[] { 1f, 1f }, new[] { -1, -2 }), Is.False);
            Assert.That(XrBoardLayout.NeedsRearrange(new[] { 1f, 1.05f }, new[] { -1, -2 }), Is.False);
            Assert.That(XrBoardLayout.NeedsRearrange(new[] { 1.05f, 1f }, new[] { -1, -2 }), Is.False);
        }

        [Test]
        public void DepthDifferenceBeyondToleranceAgainstTheOrderNeedsRearranging()
        {
            // 手前（Order が大きい）の板の方が、幅を超えて遠い
            Assert.That(XrBoardLayout.NeedsRearrange(new[] { 2f, 1f }, new[] { -1, -2 }), Is.True);
        }

        [Test]
        public void DepthDifferenceFollowingTheOrderNeverNeedsRearranging()
        {
            Assert.That(XrBoardLayout.NeedsRearrange(new[] { 1f, 5f, 3f }, new[] { -1, -9, -4 }), Is.False);
        }

        [TestCase(30f)]
        [TestCase(40f)]
        public void SideSlotsLeaveAGapWhenTheCenterIsElevated(float elevationDegrees)
        {
            var flat = 1.5f;
            var center = Front(Size, distance: flat, height: Viewer.y + Mathf.Tan(elevationDegrees * Mathf.Deg2Rad) * flat);

            var left = NextAround(center, Size);
            var right = NextAround(center, Size, At(left, Size));

            var needed = 2f * Mathf.Atan(Size.x * 0.5f / flat);
            Assert.That(YawOf(center.Position) - YawOf(left.position), Is.GreaterThan(needed));
            Assert.That(YawOf(right.position) - YawOf(center.Position), Is.GreaterThan(needed));
            Assert.That(FlatDistance(left.position), Is.EqualTo(flat).Within(1e-3f));
        }

        [Test]
        public void TopSlotToolbarClearsTheBoardsBelow()
        {
            var viewer = Vector3.zero;
            var sizes = new List<Vector2> { Size, Size, Size, Size };

            var row = XrBoardLayout.Row(viewer, Vector3.forward, sizes);

            var toolbarBottom = (row[3].position - row[3].rotation * Vector3.up * (Size.y * 0.5f + XrToolbarRules.Overhang)).y;
            for (var i = 0; i < 3; i++) Assert.That(toolbarBottom, Is.GreaterThan(row[i].position.y + Size.y * 0.5f));
        }

        private static void AssertNoOverlap((Vector3 position, Quaternion rotation)[] poses, IReadOnlyList<Vector2> sizes)
        {
            for (var a = 0; a < poses.Length; a++)
            {
                for (var b = a + 1; b < poses.Length; b++)
                {
                    var oa = poses[a].position - Viewer;
                    var ob = poses[b].position - Viewer;
                    var fa = new Vector2(oa.x, oa.z).magnitude;
                    var fb = new Vector2(ob.x, ob.z).magnitude;
                    var dYaw = Mathf.Abs(Mathf.DeltaAngle(Mathf.Atan2(oa.x, oa.z) * Mathf.Rad2Deg, Mathf.Atan2(ob.x, ob.z) * Mathf.Rad2Deg)) * Mathf.Deg2Rad;
                    var dElevation = Mathf.Abs(Mathf.Atan2(oa.y, fa) - Mathf.Atan2(ob.y, fb));
                    var apartInYaw = dYaw >= Mathf.Atan(sizes[a].x * 0.5f / fa) + Mathf.Atan(sizes[b].x * 0.5f / fb);
                    var apartInElevation = dElevation >= Mathf.Atan(sizes[a].y * 0.5f / oa.magnitude) + Mathf.Atan(sizes[b].y * 0.5f / ob.magnitude);
                    Assert.That(apartInYaw || apartInElevation, Is.True, $"boards {a} and {b} overlap");
                }
            }
        }

        [Test]
        public void ArrangeKeepsTheCenterBoardWhereItIs()
        {
            var center = Front(Size, distance: 2.3f, yawDegrees: 40f, height: 2.2f);
            var poses = XrBoardLayout.Arrange(Viewer, center.Position, FourSizes());

            Assert.That(poses.Length, Is.EqualTo(4));
            Assert.That(Vector3.Distance(poses[0].position, center.Position), Is.LessThan(1e-4f));
        }

        [Test]
        public void ArrangeKeepsTheOtherBoardsAtTheCentersDistance()
        {
            var center = Front(Size, distance: 2.3f, yawDegrees: -25f, height: 0.6f);
            var poses = XrBoardLayout.Arrange(Viewer, center.Position, FourSizes());

            var distance = Vector3.Distance(Viewer, center.Position);
            foreach (var (position, rotation) in poses)
            {
                Assert.That(Vector3.Distance(Viewer, position), Is.EqualTo(distance).Within(1e-3f));
                Assert.That(Vector3.Dot(rotation * Vector3.forward, (position - Viewer).normalized), Is.GreaterThan(0.9999f));
            }
        }

        [Test]
        public void ArrangedBoardsDoNotOverlapWhateverTheCentersHeight()
        {
            foreach (var height in new[] { -0.5f, 0.4f, 1.4f, 3.0f, 5.0f })
            {
                var center = Front(Size, distance: 2f, yawDegrees: 10f, height: height);
                AssertNoOverlap(XrBoardLayout.Arrange(Viewer, center.Position, FourSizes()), FourSizes());
            }
        }

        [Test]
        public void ArrangedBoardsDoNotOverlapWhenScaledUp()
        {
            var sizes = new List<Vector2>();
            foreach (var size in FourSizes()) sizes.Add(size * 2.5f);
            var center = Front(sizes[0], distance: 2f, yawDegrees: 0f, height: 1.4f);

            AssertNoOverlap(XrBoardLayout.Arrange(Viewer, center.Position, sizes), sizes);
        }

        [Test]
        public void TopSlotGoesBelowWhenAboveWouldPassTheElevationLimit()
        {
            var center = Viewer + Quaternion.Euler(-55f, 20f, 0f) * Vector3.forward * 1.2f;
            var poses = XrBoardLayout.Arrange(Viewer, center, FourSizes());

            var centerElevation = Mathf.Atan2(center.y - Viewer.y, new Vector2(center.x - Viewer.x, center.z - Viewer.z).magnitude);
            var top = poses[3].position - Viewer;
            // 天頂を回り込むと方位が反転し、重なりの判定では拾えないので、仰角で見る
            Assert.That(Mathf.Atan2(top.y, new Vector2(top.x, top.z).magnitude), Is.LessThan(centerElevation));
            AssertNoOverlap(poses, FourSizes());
        }

        [Test]
        public void ArrangeOfNothingIsEmpty()
        {
            Assert.That(XrBoardLayout.Arrange(Viewer, Vector3.forward, new List<Vector2>()), Is.Empty);
        }
    }
}
