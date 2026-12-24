using ChatterMascot.Xr;
using NUnit.Framework;
using UnityEngine;

namespace ChatterMascot.Tests
{
    [TestFixture]
    public sealed class XrBoardRulesTests
    {
        private const float Tolerance = 1e-4f;
        private static readonly Vector3 Head = new Vector3(0f, 1.6f, 0f);
        private static readonly Vector2 Size = new Vector2(1.2f, 0.75f);

        // 板は +Z 方向 1.1m、視点へ正対（板の +Z は視点と反対側を向く）
        private static readonly Vector3 Center = new Vector3(0f, 1.6f, 1.1f);
        private static readonly Quaternion Facing = Quaternion.identity;

        private static Ray RayTo(Vector3 target) => new Ray(Head, (target - Head).normalized);

        // ── DefaultDisplayLongSide ──────────────────────────────────

        [TestCase(1872, 1216, 1.337f)]
        [TestCase(3472, 1952, 2.48f)]
        [TestCase(1952, 3472, 2.48f)]
        [TestCase(8000, 100, XrBoardRules.MaxLongSide)]
        [TestCase(0, 0, XrBoardRules.MinLongSide)]
        public void DisplayBoardGrowsWithTheDisplay(int width, int height, float expected)
        {
            Assert.That(XrBoardRules.DefaultDisplayLongSide(new Vector2Int(width, height)), Is.EqualTo(expected).Within(0.001f));
        }

        // ── InitialPose ──────────────────────────────────

        [Test]
        public void InitialPoseIsInFrontAtEyeHeightAndDistance()
        {
            var viewer = new Vector3(1f, 1.6f, 2f);
            var (position, rotation) = XrBoardRules.InitialPose(viewer, Vector3.right);
            Assert.That(position.x, Is.EqualTo(1f + XrBoardRules.DefaultDistance).Within(Tolerance));
            Assert.That(position.y, Is.EqualTo(1.6f).Within(Tolerance));
            Assert.That(position.z, Is.EqualTo(2f).Within(Tolerance));
            Assert.That(Vector3.Dot(rotation * Vector3.forward, Vector3.right), Is.EqualTo(1f).Within(Tolerance));
            Assert.That((rotation * Vector3.up).y, Is.EqualTo(1f).Within(Tolerance));
        }

        [Test]
        public void InitialPoseStaysLevelWhenLookingDown()
        {
            var (position, _) = XrBoardRules.InitialPose(Head, new Vector3(0f, -1f, 1f));
            Assert.That(position.y, Is.EqualTo(Head.y).Within(Tolerance));
            Assert.That(Vector3.Distance(position, Head), Is.EqualTo(XrBoardRules.DefaultDistance).Within(Tolerance));
        }

        [Test]
        public void InitialPoseFallsBackWhenLookingStraightDown()
        {
            var (position, rotation) = XrBoardRules.InitialPose(Head, Vector3.down);
            Assert.That(position.z, Is.EqualTo(XrBoardRules.DefaultDistance).Within(Tolerance));
            Assert.That(Vector3.Dot(rotation * Vector3.forward, Vector3.forward), Is.EqualTo(1f).Within(Tolerance));
        }

        // ── Pick ─────────────────────────────────────────

        private const int TopRight = 3;
        private const int BottomLeft = 0;

        private static BoardPart PickAt(Vector2 local)
        {
            var target = Center + new Vector3(local.x, local.y, 0f);
            return XrBoardRules.Pick(RayTo(target), Center, Facing, Size, out _);
        }

        private static BoardPart PickSidesAt(Vector2 local)
        {
            var target = Center + new Vector3(local.x, local.y, 0f);
            return XrBoardRules.Pick(RayTo(target), Center, Facing, Size, out _, true);
        }

        private static Vector2 TopRightCorner => Size * 0.5f;

        [Test]
        public void PickHitsTheBody()
        {
            var part = XrBoardRules.Pick(RayTo(Center), Center, Facing, Size, out var distance);
            Assert.That(part, Is.EqualTo(BoardPart.Body));
            Assert.That(distance, Is.EqualTo(1.1f).Within(Tolerance));
        }

        [Test]
        public void PickHitsTheCornerBandByPositionAlone()
        {
            Assert.That(PickAt(TopRightCorner + new Vector2(0.02f, 0.02f)), Is.EqualTo(BoardPart.Corner));
            Assert.That(PickAt(-TopRightCorner - new Vector2(0.02f, 0.02f)), Is.EqualTo(BoardPart.Corner));
            Assert.That(PickAt(new Vector2(-TopRightCorner.x - 0.02f, TopRightCorner.y + 0.02f)), Is.EqualTo(BoardPart.Corner));
        }

        [Test]
        public void PickTakesTheCornerAlongTheSideWithinReach()
        {
            var inside = TopRightCorner + new Vector2(-XrBoardRules.CornerReach * 0.5f, 0.02f);
            var outside = TopRightCorner + new Vector2(-XrBoardRules.CornerReach - 0.02f, 0.02f);
            Assert.That(PickAt(inside), Is.EqualTo(BoardPart.Corner));
            Assert.That(PickAt(outside), Is.EqualTo(BoardPart.Edge));
        }

        [Test]
        public void PickHitsTheEdgeInTheMiddleOfASide()
        {
            Assert.That(PickAt(new Vector2(0f, Size.y / 2f + XrBoardRules.BandWidth * 0.5f)), Is.EqualTo(BoardPart.Edge));
            Assert.That(PickAt(new Vector2(-Size.x / 2f - XrBoardRules.BandWidth * 0.5f, 0f)), Is.EqualTo(BoardPart.Edge));
        }

        [Test]
        public void PickDoesNotLetTheCornerIntoTheBoard()
        {
            var local = TopRightCorner - new Vector2(0.01f, 0.01f);
            Assert.That(PickAt(local), Is.EqualTo(BoardPart.Body));
        }

        [Test]
        public void PickRoundsTheOuterCornerOfTheBand()
        {
            var d = XrBoardRules.BandWidth * 0.9f;
            // 各軸では帯の幅以内だが、角の点からは帯の幅より遠い
            Assert.That(PickAt(TopRightCorner + new Vector2(d, d)), Is.EqualTo(BoardPart.None));
            Assert.That(PickAt(TopRightCorner + new Vector2(d, 0f)), Is.Not.EqualTo(BoardPart.None));
        }

        [Test]
        public void PickMissesBeyondTheBand()
        {
            var local = new Vector2(Size.x / 2f + XrBoardRules.BandWidth + 0.02f, 0f);
            Assert.That(PickAt(local), Is.EqualTo(BoardPart.None));
        }

        [Test]
        public void PickMissesWhenTheRayPointsAway()
        {
            var away = new Ray(Head, Vector3.back);
            Assert.That(XrBoardRules.Pick(away, Center, Facing, Size, out _), Is.EqualTo(BoardPart.None));
        }

        [Test]
        public void PickHitsTheSideMiddleOnlyWhenSidesAreEnabled()
        {
            var top = new Vector2(0f, Size.y / 2f + 0.02f);
            var left = new Vector2(-Size.x / 2f - 0.02f, 0f);
            Assert.That(PickSidesAt(top), Is.EqualTo(BoardPart.Side));
            Assert.That(PickSidesAt(left), Is.EqualTo(BoardPart.Side));
            Assert.That(PickAt(top), Is.EqualTo(BoardPart.Edge));
            Assert.That(PickAt(left), Is.EqualTo(BoardPart.Edge));
        }

        [Test]
        public void PickSideIsEdgeBeyondTheReachAlongTheSide()
        {
            var inside = new Vector2(XrBoardRules.CornerReach * 0.9f, Size.y / 2f + 0.02f);
            var outside = new Vector2(XrBoardRules.CornerReach * 1.2f, Size.y / 2f + 0.02f);
            Assert.That(PickSidesAt(inside), Is.EqualTo(BoardPart.Side));
            Assert.That(PickSidesAt(outside), Is.EqualTo(BoardPart.Edge));
        }

        [Test]
        public void PickPrefersTheCornerAndTheBodyOverTheSide()
        {
            Assert.That(PickSidesAt(TopRightCorner + new Vector2(0.02f, 0.02f)), Is.EqualTo(BoardPart.Corner));
            Assert.That(PickSidesAt(new Vector2(0f, Size.y / 2f - 0.01f)), Is.EqualTo(BoardPart.Body));
        }

        // ── SideOf / TryNearHandle ───────────────────────

        [Test]
        public void SideOfTellsTheSideByTheLargerOverhang()
        {
            Assert.That(XrBoardRules.SideOf(new Vector2(Size.x / 2f + 0.03f, 0.01f), Size), Is.EqualTo(new Vector2(1f, 0f)));
            Assert.That(XrBoardRules.SideOf(new Vector2(-Size.x / 2f - 0.03f, 0.01f), Size), Is.EqualTo(new Vector2(-1f, 0f)));
            Assert.That(XrBoardRules.SideOf(new Vector2(0.01f, Size.y / 2f + 0.03f), Size), Is.EqualTo(new Vector2(0f, 1f)));
            Assert.That(XrBoardRules.SideOf(new Vector2(0.01f, -Size.y / 2f - 0.03f), Size), Is.EqualTo(new Vector2(0f, -1f)));
        }

        [Test]
        public void NearHandlePicksTheClosestCorner()
        {
            Assert.That(XrBoardRules.TryNearHandle(TopRightCorner - new Vector2(0.05f, 0.05f), Size, false, out var sign), Is.True);
            Assert.That(sign, Is.EqualTo(new Vector2(1f, 1f)));
            Assert.That(XrBoardRules.TryNearHandle(-TopRightCorner + new Vector2(0.05f, 0.05f), Size, true, out sign), Is.True);
            Assert.That(sign, Is.EqualTo(new Vector2(-1f, -1f)));
            Assert.That(XrBoardRules.TryNearHandle(new Vector2(TopRightCorner.x, -TopRightCorner.y), Size, true, out sign), Is.True);
            Assert.That(sign, Is.EqualTo(new Vector2(1f, -1f)));
        }

        [Test]
        public void NearHandlePicksASideMiddleOnlyWhenSidesAreEnabled()
        {
            var nearTop = new Vector2(0.02f, Size.y / 2f - 0.05f);
            Assert.That(XrBoardRules.TryNearHandle(nearTop, Size, true, out var sign), Is.True);
            Assert.That(sign, Is.EqualTo(new Vector2(0f, 1f)));
            Assert.That(XrBoardRules.TryNearHandle(new Vector2(-Size.x / 2f, 0f), Size, true, out sign), Is.True);
            Assert.That(sign, Is.EqualTo(new Vector2(-1f, 0f)));
            Assert.That(XrBoardRules.TryNearHandle(nearTop, Size, false, out _), Is.False);
        }

        [Test]
        public void NearHandleChoosesTheNearerOfCornerAndSide()
        {
            // 小さい板では角と辺の中点が近い。角のすぐ内側は角のほうが近い
            var small = new Vector2(0.4f, 0.3f);
            Assert.That(XrBoardRules.TryNearHandle(new Vector2(0.12f, 0.12f), small, true, out var sign), Is.True);
            Assert.That(sign, Is.EqualTo(new Vector2(1f, 1f)));
            Assert.That(XrBoardRules.TryNearHandle(new Vector2(0.02f, 0.12f), small, true, out sign), Is.True);
            Assert.That(sign, Is.EqualTo(new Vector2(0f, 1f)));
        }

        [Test]
        public void NearHandleIsNoneBeyondTheGlowRadius()
        {
            Assert.That(XrBoardRules.TryNearHandle(Vector2.zero, Size, true, out _), Is.False);
            var far = TopRightCorner - new Vector2(XrBoardRules.GlowRadius + 0.05f, 0f);
            Assert.That(XrBoardRules.TryNearHandle(far, new Vector2(3f, 3f), false, out _), Is.False);
        }

        [Test]
        public void CornerSignMatchesTheCornerNumbering()
        {
            for (var i = 0; i < 4; i++)
            {
                var sign = XrBoardRules.CornerSign(i);
                Assert.That(Mathf.Abs(sign.x), Is.EqualTo(1f));
                Assert.That(Mathf.Abs(sign.y), Is.EqualTo(1f));
                Assert.That(sign.x < 0f, Is.EqualTo((i & 1) == 0));
                Assert.That(sign.y < 0f, Is.EqualTo((i & 2) == 0));
            }
        }

        // ── BoardDrag ────────────────────────────────────

        private static BoardDrag Begin(Vector3 grab, Vector3 center)
        {
            Assert.That(BoardDrag.TryBegin(RayTo(grab), Head, center, out var drag), Is.True);
            return drag;
        }

        [Test]
        public void DragWithTheSameRayDoesNotMove()
        {
            var grab = Center + new Vector3(0.4f, 0.2f, 0f);
            var drag = Begin(grab, Center);
            Assert.That(drag.TryMove(RayTo(grab), Head, 0f, out var position, out _), Is.True);
            Assert.That(Vector3.Distance(position, Center), Is.LessThan(1e-3f));
        }

        [Test]
        public void DragKeepsTheDistance()
        {
            var drag = Begin(Center, Center);
            Assert.That(drag.TryMove(RayTo(Center + new Vector3(1f, 0.3f, 0f)), Head, 0f, out var position, out _), Is.True);
            Assert.That(Vector3.Distance(position, Head), Is.EqualTo(1.1f).Within(1e-3f));
        }

        [Test]
        public void DragFromTheEdgeDoesNotJumpToTheCentre()
        {
            var edge = Center + new Vector3(0.55f, -0.3f, 0f);
            var drag = Begin(edge, Center);
            drag.TryMove(RayTo(edge + new Vector3(0.1f, 0f, 0f)), Head, 0f, out var position, out _);
            // 掴んだ点が動いたぶんだけ中心が動く（中心を指した位置へは飛ばない）
            Assert.That(position.x, Is.GreaterThan(0f));
            Assert.That(Vector3.Distance(position, edge), Is.GreaterThan(0.3f));
        }

        [Test]
        public void DragClampsElevation()
        {
            var drag = Begin(Center, Center);
            Assert.That(drag.TryMove(RayTo(Head + new Vector3(0f, 2f, 1f)), Head, 0f, out var position, out _), Is.True);
            var elevation = Mathf.Asin((position.y - Head.y) / Vector3.Distance(position, Head)) * Mathf.Rad2Deg;
            Assert.That(elevation, Is.EqualTo(XrBoardRules.MaxElevationDegrees).Within(1e-2f));
        }

        [Test]
        public void DragHoldsWhenPointingNearlyStraightUpOrDown()
        {
            var drag = Begin(Center, Center);
            Assert.That(drag.TryMove(RayTo(Head + new Vector3(0f, 5f, 1f)), Head, 0f, out _, out _), Is.False);
            Assert.That(drag.TryMove(RayTo(Head + new Vector3(0f, -5f, 1f)), Head, 0f, out _, out _), Is.False);
        }

        [Test]
        public void DragStillMovesJustBelowThePointLimit()
        {
            var drag = Begin(Center, Center);
            Assert.That(drag.TryMove(RayTo(Head + new Vector3(0.2f, 3f, 1f)), Head, 0f, out var position, out _), Is.True);
            Assert.That(position.x, Is.GreaterThan(0f));
        }

        [Test]
        public void DragFacesTheHeadWithoutRoll()
        {
            var drag = Begin(Center, Center);
            drag.TryMove(RayTo(Head + new Vector3(1f, 0.5f, 1f)), Head, 0f, out var position, out var rotation);
            Assert.That(Vector3.Dot(rotation * Vector3.forward, (position - Head).normalized), Is.EqualTo(1f).Within(Tolerance));
            Assert.That(Vector3.Dot(rotation * Vector3.right, Vector3.up), Is.EqualTo(0f).Within(Tolerance));
        }

        [Test]
        public void DragReturnsFalseWhenTheRayMissesTheSphere()
        {
            var drag = Begin(Center, Center);
            Assert.That(drag.TryMove(new Ray(Head + new Vector3(10f, 0f, 0f), Vector3.forward), Head, 0f, out _, out _), Is.False);
        }

        [Test]
        public void DragKeepsTheRadiusWhenTheHeadMoves()
        {
            var drag = Begin(Center, Center);
            var moved = Head + new Vector3(0.3f, 0.1f, -0.2f);
            var ray = new Ray(moved, (Center - moved).normalized);
            Assert.That(drag.TryMove(ray, moved, 0f, out var position, out _), Is.True);
            Assert.That(Vector3.Distance(position, moved), Is.EqualTo(1.1f).Within(1e-3f));
        }

        [Test]
        public void DragMovesTheDistanceByTheDepthOffset()
        {
            var drag = Begin(Center, Center);
            var ray = RayTo(Center + new Vector3(0.5f, 0.2f, 0f));
            Assert.That(drag.TryMove(ray, Head, 0.4f, out var far, out _), Is.True);
            Assert.That(Vector3.Distance(far, Head), Is.EqualTo(1.5f).Within(1e-3f));
            Assert.That(drag.TryMove(ray, Head, -0.3f, out var near, out _), Is.True);
            Assert.That(Vector3.Distance(near, Head), Is.EqualTo(0.8f).Within(1e-3f));
        }

        [Test]
        public void DragFacesTheHeadWithoutRollWhenTheDepthChanges()
        {
            var drag = Begin(Center, Center);
            drag.TryMove(RayTo(Head + new Vector3(1f, 0.5f, 1f)), Head, 0.6f, out var position, out var rotation);
            Assert.That(Vector3.Dot(rotation * Vector3.forward, (position - Head).normalized), Is.EqualTo(1f).Within(Tolerance));
            Assert.That(Vector3.Dot(rotation * Vector3.right, Vector3.up), Is.EqualTo(0f).Within(Tolerance));
        }

        [Test]
        public void DragClampsTheDistanceToTheDragRadiusRange()
        {
            var drag = Begin(Center, Center);
            var ray = RayTo(Center);
            Assert.That(drag.TryMove(ray, Head, 100f, out var far, out _), Is.True);
            Assert.That(Vector3.Distance(far, Head), Is.EqualTo(XrBoardRules.MaxDragRadius).Within(1e-3f));
            Assert.That(drag.TryMove(ray, Head, -100f, out var near, out _), Is.True);
            Assert.That(Vector3.Distance(near, Head), Is.EqualTo(XrBoardRules.MinDragRadius).Within(1e-3f));
        }

        [Test]
        public void DragFromCloserThanTheMinimumDoesNotJump()
        {
            var close = Head + new Vector3(0f, 0f, 0.4f);
            var drag = Begin(close, close);
            Assert.That(drag.TryMove(RayTo(close), Head, 0f, out var position, out _), Is.True);
            Assert.That(Vector3.Distance(position, close), Is.LessThan(1e-3f));
        }

        // 板の局所座標（右・上）で見た、レイと板の面の交点
        private static Vector2 LocalHit(Ray ray, Vector3 position, Quaternion rotation)
        {
            var normal = rotation * Vector3.forward;
            var t = Vector3.Dot(position - ray.origin, normal) / Vector3.Dot(ray.direction, normal);
            var d = ray.GetPoint(t) - position;
            return new Vector2(Vector3.Dot(d, rotation * Vector3.right), Vector3.Dot(d, rotation * Vector3.up));
        }

        [TestCase(0.64f, 0f, 0f, 0.005f, 2.8f)]
        [TestCase(0.64f, 0f, 0f, 0.005f, 0.7f)]
        [TestCase(0f, 0.36f, 0f, 0.005f, 2.8f)]
        [TestCase(0f, 0.36f, 0f, 0.005f, 0.7f)]
        [TestCase(0.64f, 0.36f, 0f, 0.005f, 2.8f)]
        [TestCase(0.64f, 0.36f, 0f, 0.005f, 0.7f)]
        [TestCase(0.64f, 0f, 1f, 0.005f, 2.8f)]
        [TestCase(0.64f, 0f, 1f, 0.005f, 0.7f)]
        [TestCase(0f, 0.36f, 1f, 0.005f, 2.8f)]
        [TestCase(0f, 0.36f, 1f, 0.005f, 0.7f)]
        [TestCase(0.64f, 0.36f, 1f, 0.005f, 2.8f)]
        [TestCase(0.64f, 0.36f, 1f, 0.005f, 0.7f)]
        public void GrabbedPointStaysUnderTheRayWhenTheDistanceChanges(
            float localX, float localY, float fromHand, float tolerance, float newRadius)
        {
            var center = Head + new Vector3(0f, 0f, 1.2f);
            var origin = Head + fromHand * new Vector3(0.2f, -0.4f, 0.3f);
            var grabPoint = center + new Vector3(localX, localY, 0f);
            var ray = new Ray(origin, (grabPoint - origin).normalized);
            Assert.That(BoardDrag.TryBegin(ray, Head, center, out var drag), Is.True);

            var before = LocalHit(ray, center, Quaternion.LookRotation(Vector3.forward));
            Assert.That(drag.TryMove(ray, Head, newRadius - 1.2f, out var position, out var rotation), Is.True);
            var after = LocalHit(ray, position, rotation);

            Assert.That(after.x, Is.EqualTo(before.x).Within(tolerance));
            Assert.That(after.y, Is.EqualTo(before.y).Within(tolerance));
        }

        [Test]
        public void MoveWithTheSameRayKeepsTheCenterWhenTheRayStartsAtTheHand()
        {
            var center = Head + new Vector3(0f, 0f, 1.2f);
            var origin = Head + new Vector3(0.2f, -0.4f, 0.3f);
            var ray = new Ray(origin, (center + new Vector3(0.64f, 0.36f, 0f) - origin).normalized);
            Assert.That(BoardDrag.TryBegin(ray, Head, center, out var drag), Is.True);
            Assert.That(drag.TryMove(ray, Head, 0f, out var position, out _), Is.True);
            Assert.That(Vector3.Distance(position, center), Is.LessThan(1e-3f));
        }

        [Test]
        public void BeginFailsWhenTheBoardIsAtTheHead()
        {
            Assert.That(BoardDrag.TryBegin(new Ray(Head, Vector3.forward), Head, Head, out _), Is.False);
        }

        [Test]
        public void BeginFailsWhenGrabbingNearlyStraightUp()
        {
            Assert.That(BoardDrag.TryBegin(RayTo(Head + new Vector3(0f, 5f, 1f)), Head, Center, out _), Is.False);
        }

        // ── BoardGroupDrag ───────────────────────────────

        // 左の板をつまむ。端の板で動かしても、列が傾かないことを見る
        private const int Held = 0;

        private static readonly Vector3[] Row =
        {
            Head + new Vector3(-1.2f, 0f, 1.6f),
            Head + new Vector3(0f, 0f, 2f),
            Head + new Vector3(1.2f, 0f, 1.6f),
            Head + new Vector3(0f, 0.9f, 1.8f),
        };

        private static BoardGroupDrag BeginGroup(Vector3[] positions)
        {
            Assert.That(BoardGroupDrag.TryBegin(RayTo(positions[Held]), Head, positions, Held, out var group), Is.True);
            return group;
        }

        private static Vector3 FromHead(float yawDegrees, float elevationDegrees) =>
            Head + Quaternion.Euler(-elevationDegrees, yawDegrees, 0f) * Vector3.forward;

        private static float ElevationOf(Vector3 position) => XrBoardRules.Elevation(position - Head);

        [Test]
        public void GroupDoesNotMoveWithinTheDepthSlop()
        {
            var group = BeginGroup(Row);
            Assert.That(group.TryMove(RayTo(Row[Held]), Head, BoardGroupDrag.DepthSlop * 0.9f, out _), Is.False);
            Assert.That(group.Moved, Is.False);
            Assert.That(group.TryMove(RayTo(Row[Held]), Head, BoardGroupDrag.DepthSlop * 1.1f, out _), Is.True);
            Assert.That(group.Moved, Is.True);
        }

        [TestCase(1f)]
        [TestCase(4.5f)]
        public void GroupDoesNotMoveWithinTheRaySlopAtAnyDistance(float distance)
        {
            var group = BeginGroup(new[] { Head + new Vector3(0f, 0f, distance) });
            Assert.That(group.TryMove(RayTo(FromHead(XrBoardPinch.SlopDegrees * 0.9f, 0f)), Head, 0f, out _), Is.False);
            Assert.That(group.Moved, Is.False);
            Assert.That(group.TryMove(RayTo(FromHead(XrBoardPinch.SlopDegrees * 1.1f, 0f)), Head, 0f, out _), Is.True);
            Assert.That(group.Moved, Is.True);
        }

        [Test]
        public void GroupCountsAsMovedEvenWhenTheRayIsTooSteepToFollow()
        {
            // 板の下のボタンをつまみ、真下の方へ動かす
            var positions = new[] { FromHead(0f, -45f) };
            Assert.That(BoardGroupDrag.TryBegin(RayTo(FromHead(0f, -73f)), Head, positions, 0, out var group), Is.True);
            Assert.That(group.TryMove(RayTo(FromHead(0f, -78f)), Head, 0f, out _), Is.False);
            Assert.That(group.Moved, Is.True);
        }

        [Test]
        public void GroupStaysMovedAfterComingBack()
        {
            var group = BeginGroup(Row);
            group.TryMove(RayTo(FromHead(0f, 0f)), Head, 0f, out _);
            Assert.That(group.TryMove(RayTo(Row[Held]), Head, 0f, out var poses), Is.True);
            Assert.That(group.Moved, Is.True);
            for (var i = 0; i < Row.Length; i++)
                Assert.That(Vector3.Distance(poses[i].position, Row[i]), Is.LessThan(1e-3f));
        }

        [TestCase(20f, 0f, 0f)]
        [TestCase(-36f, 25f, 0f)]
        [TestCase(-36f, -30f, 0f)]
        [TestCase(-36f, 0f, 1f)]
        [TestCase(10f, 15f, -0.5f)]
        public void GroupKeepsTheArrangement(float yaw, float elevation, float depth)
        {
            var ray = RayTo(FromHead(yaw, elevation));
            Assert.That(BeginGroup(Row).TryMove(ray, Head, depth, out var poses), Is.True);

            // つまんだ板は、1 枚で動かしたときと同じ所へ行く
            Assert.That(Begin(Row[Held], Row[Held]).TryMove(ray, Head, depth, out var alone, out _), Is.True);
            Assert.That(Vector3.Distance(poses[Held].position, alone), Is.LessThan(1e-3f));

            for (var i = 0; i < Row.Length; i++)
            {
                for (var j = 0; j < i; j++)
                {
                    Assert.That(Vector3.Distance(poses[i].position, poses[j].position),
                        Is.EqualTo(Vector3.Distance(Row[i], Row[j])).Within(1e-3f));
                    Assert.That(poses[i].position.y - poses[j].position.y, Is.EqualTo(Row[i].y - Row[j].y).Within(1e-3f));
                }
                Assert.That(Vector3.Dot(poses[i].rotation * Vector3.forward, (poses[i].position - Head).normalized),
                    Is.EqualTo(1f).Within(Tolerance));
                Assert.That(Vector3.Dot(poses[i].rotation * Vector3.right, Vector3.up), Is.EqualTo(0f).Within(Tolerance));
            }
        }

        [Test]
        public void GroupStopsTogetherAtTheElevationLimitButStillTurns()
        {
            // 上の板が先に限界へ来る並び
            var stack = new[] { Head + new Vector3(0f, 0f, 2f), Head + new Vector3(0f, 1.5f, 1.8f) };
            var group = BeginGroup(stack);
            for (var elevation = 1f; elevation <= 50f; elevation++)
                group.TryMove(RayTo(FromHead(0f, elevation)), Head, 0f, out _);
            Assert.That(group.TryMove(RayTo(FromHead(40f, 50f)), Head, 0f, out var poses), Is.True);

            Assert.That(ElevationOf(poses[1].position), Is.LessThanOrEqualTo(XrBoardRules.MaxElevationDegrees + 0.02f));
            Assert.That(ElevationOf(poses[1].position), Is.GreaterThan(XrBoardRules.MaxElevationDegrees - 2f));
            Assert.That(poses[1].position.y - poses[0].position.y, Is.EqualTo(1.5f).Within(1e-3f));
            var held = poses[0].position - Head;
            Assert.That(Mathf.Atan2(held.x, held.z) * Mathf.Rad2Deg, Is.EqualTo(40f).Within(1e-2f));
        }

        [Test]
        public void GroupStopsTogetherBeforeANearBoardReachesTheHead()
        {
            var positions = new[] { Head + new Vector3(0f, 0f, 3f), Head + new Vector3(0f, 0f, 1f) };
            var group = BeginGroup(positions);
            for (var depth = -0.1f; depth >= -2f; depth -= 0.1f)
                group.TryMove(RayTo(positions[0]), Head, depth, out _);
            Assert.That(group.TryMove(RayTo(positions[0]), Head, -2f, out var poses), Is.True);

            Assert.That(poses[1].position.z - Head.z, Is.GreaterThanOrEqualTo(XrBoardRules.MinDragRadius - 0.02f));
            Assert.That(poses[1].position.z - Head.z, Is.LessThan(XrBoardRules.MinDragRadius + 0.12f));
            Assert.That(poses[0].position.z - poses[1].position.z, Is.EqualTo(2f).Within(1e-3f));
        }

        [Test]
        public void GroupDoesNotJumpOverTheHeadInOneFrame()
        {
            var positions = new[] { Head + new Vector3(0f, 0f, 3f), Head + new Vector3(0f, 0f, 1f) };
            Assert.That(BeginGroup(positions).TryMove(RayTo(positions[0]), Head, -2f, out var poses), Is.True);
            Assert.That(poses[1].position.z - Head.z, Is.EqualTo(XrBoardRules.MinDragRadius).Within(0.03f));
        }

        // ── Size ─────────────────────────────────────────

        [Test]
        public void SizeOfALandscapeVideoIsTheLongSideWide()
        {
            var size = XrBoardRules.Size(1.2f, 9f / 16f);
            Assert.That(size.x, Is.EqualTo(1.2f).Within(Tolerance));
            Assert.That(size.y, Is.EqualTo(0.675f).Within(Tolerance));
        }

        [Test]
        public void SizeOfAPortraitVideoIsTheLongSideTall()
        {
            var size = XrBoardRules.Size(1.2f, 16f / 9f);
            Assert.That(size.x, Is.EqualTo(0.675f).Within(Tolerance));
            Assert.That(size.y, Is.EqualTo(1.2f).Within(Tolerance));
        }

        [Test]
        public void SizeOfASquareVideoIsSquare()
        {
            var size = XrBoardRules.Size(1.2f, 1f);
            Assert.That(size.x, Is.EqualTo(1.2f).Within(Tolerance));
            Assert.That(size.y, Is.EqualTo(1.2f).Within(Tolerance));
        }

        // ── ResizedLongSide ─────────────────────────────────

        [Test]
        public void ResizedLongSideIsUnchangedAtTheSamePoint()
        {
            var grab = Center + new Vector3(0.6f, 0.375f, 0f);
            Assert.That(XrBoardRules.ResizedLongSide(1.2f, Center, grab, grab), Is.EqualTo(1.2f).Within(Tolerance));
        }

        [Test]
        public void ResizedLongSideScalesWithTheDistanceFromTheCentre()
        {
            var grab = Center + new Vector3(0.6f, 0.375f, 0f);
            var doubled = Center + new Vector3(1.2f, 0.75f, 0f);
            Assert.That(XrBoardRules.ResizedLongSide(1.2f, Center, grab, doubled), Is.EqualTo(2.4f).Within(Tolerance));
        }

        [Test]
        public void ResizedLongSideIsClamped()
        {
            var grab = Center + new Vector3(0.6f, 0.375f, 0f);
            Assert.That(XrBoardRules.ResizedLongSide(1.2f, Center, grab, Center + (grab - Center) * 10f),
                Is.EqualTo(XrBoardRules.MaxLongSide));
            Assert.That(XrBoardRules.ResizedLongSide(1.2f, Center, grab, Center + (grab - Center) * 0.01f),
                Is.EqualTo(XrBoardRules.MinLongSide));
        }

        [Test]
        public void ResizedLongSideStopsAtTheMinimumOnTheOtherSide()
        {
            var grab = Center + new Vector3(0.6f, 0.375f, 0f);
            Assert.That(XrBoardRules.ResizedLongSide(1.2f, Center, grab, Center - (grab - Center)),
                Is.EqualTo(XrBoardRules.MinLongSide));
        }

        // ── DimmingReached ──────────────────────────────────────────

        private static readonly float[] FineLevels = { 0.0039f, 0.25f, 0.5f, 0.75f, 0.9961f };

        [Test]
        public void DimmingReachedWhenTheValueEqualsTheRequest()
        {
            Assert.That(XrBoardRules.DimmingReached(0.5f, 0.5f, FineLevels), Is.True);
        }

        [Test]
        public void DimmingReachedAtTheRoundedEnds()
        {
            Assert.That(XrBoardRules.DimmingReached(0.0039f, 0f, FineLevels), Is.True);
            Assert.That(XrBoardRules.DimmingReached(0.9961f, 1f, FineLevels), Is.True);
        }

        [Test]
        public void DimmingNotReachedForAStaleValue()
        {
            Assert.That(XrBoardRules.DimmingReached(0.5f, 0.75f, FineLevels), Is.False);
        }

        [Test]
        public void DimmingReachedComparesWithTheClosestOfCoarseLevels()
        {
            var levels = new[] { 0f, 0.4f, 1f };
            Assert.That(XrBoardRules.DimmingReached(0.4f, 0.5f, levels), Is.True);
            Assert.That(XrBoardRules.DimmingReached(1f, 0.5f, levels), Is.False);
        }

        [Test]
        public void DimmingReachedAcceptsEitherOfEquallyCloseLevels()
        {
            var levels = new[] { 0f, 0.5f, 1f };
            Assert.That(XrBoardRules.DimmingReached(0f, 0.25f, levels), Is.True);
            Assert.That(XrBoardRules.DimmingReached(0.5f, 0.25f, levels), Is.True);
            Assert.That(XrBoardRules.DimmingReached(1f, 0.25f, levels), Is.False);
        }

        [Test]
        public void DimmingReachedAcceptsTheLevelBelowTheRequest()
        {
            var levels = new[] { 0.0039f, 0.4f, 0.9961f };
            Assert.That(XrBoardRules.DimmingReached(0.0039f, 0.25f, levels), Is.True);
            Assert.That(XrBoardRules.DimmingReached(0.4f, 0.75f, levels), Is.True);
            Assert.That(XrBoardRules.DimmingReached(0.0039f, 0.75f, levels), Is.False);
        }

        [Test]
        public void DimmingNotReachedForTheLevelAboveThatIsNotTheClosest()
        {
            var levels = new[] { 0.0039f, 0.4f, 0.9961f };
            Assert.That(XrBoardRules.DimmingReached(0.9961f, 0.5f, levels), Is.False);
        }

        [Test]
        public void DimmingReachedWithoutLevelsComparesWithTheRequest()
        {
            var none = new float[0];
            Assert.That(XrBoardRules.DimmingReached(0.25f, 0.25f, none), Is.True);
            Assert.That(XrBoardRules.DimmingReached(0.5f, 0.25f, none), Is.False);
            Assert.That(XrBoardRules.DimmingReached(0.0039f, 0f, none), Is.True);
        }

        // ── Uv ───────────────────────────────────────────

        [Test]
        public void UvIsTopLeftZeroAndBottomRightOne()
        {
            var topLeft = XrBoardRules.Uv(new Vector2(-Size.x * 0.5f, Size.y * 0.5f), Size);
            var bottomRight = XrBoardRules.Uv(new Vector2(Size.x * 0.5f, -Size.y * 0.5f), Size);
            Assert.That(topLeft.x, Is.EqualTo(0f).Within(Tolerance));
            Assert.That(topLeft.y, Is.EqualTo(0f).Within(Tolerance));
            Assert.That(bottomRight.x, Is.EqualTo(1f).Within(Tolerance));
            Assert.That(bottomRight.y, Is.EqualTo(1f).Within(Tolerance));
            Assert.That(XrBoardRules.Uv(Vector2.zero, Size), Is.EqualTo(new Vector2(0.5f, 0.5f)));
        }

        [Test]
        public void UvClampsOutsideToTheEdge()
        {
            var uv = XrBoardRules.Uv(new Vector2(5f, 5f), Size);
            Assert.That(uv, Is.EqualTo(new Vector2(1f, 0f)));
        }

        // ── ウインドウの共有 ─────────────────────────────

        [Test]
        public void PointsMapOneAndTwoTenthsMetersTo1280()
        {
            Assert.That(XrBoardRules.PointsFromMeters(new Vector2(1.2f, 0.75f)), Is.EqualTo(new Vector2Int(1280, 800)));
            Assert.That(XrBoardRules.MetersFromPoints(1280f, 800f).x, Is.EqualTo(1.2f).Within(Tolerance));
        }

        [Test]
        public void PointsFromMetersAreClamped()
        {
            Assert.That(XrBoardRules.PointsFromMeters(new Vector2(10f, 10f)), Is.EqualTo(new Vector2Int(3200, 2130)));
            Assert.That(XrBoardRules.PointsFromMeters(Vector2.zero), Is.EqualTo(new Vector2Int(1, 1)));
        }

        [Test]
        public void InitialWindowPointsKeepTheAspectAtTheLongSide()
        {
            Assert.That(XrBoardRules.InitialWindowPoints(1.2f, 800, 600), Is.EqualTo(new Vector2Int(1280, 960)));
            Assert.That(XrBoardRules.InitialWindowPoints(1.2f, 600, 800), Is.EqualTo(new Vector2Int(960, 1280)));
        }

        [Test]
        public void InitialWindowPointsFitTheLimitsKeepingTheAspect()
        {
            // 3m は 3200pt。高さの上限 2130 に収まるよう、縦横比のまま縮む
            var size = XrBoardRules.InitialWindowPoints(3f, 800, 600);
            Assert.That(size.x, Is.EqualTo(2840).Within(1));
            Assert.That(size.y, Is.EqualTo(2130));
        }

        private static float MaxWidth => XrBoardRules.MaxWindowWidthPoints / XrBoardRules.PointsPerMeter;
        private static float MaxHeight => XrBoardRules.MaxWindowHeightPoints / XrBoardRules.PointsPerMeter;

        [Test]
        public void ResizedWindowSizeKeepsTheAspect()
        {
            var grab = Center + new Vector3(0.6f, 0.375f, 0f);
            var size = XrBoardRules.ResizedWindowSize(Size, Center, grab, Center + new Vector3(0.9f, 0.5625f, 0f));
            Assert.That(size.x, Is.EqualTo(1.8f).Within(Tolerance));
            Assert.That(size.y, Is.EqualTo(1.125f).Within(Tolerance));
        }

        [Test]
        public void ResizedWindowSizeStopsAtTheWidthLimitForAWideBoard()
        {
            var wide = new Vector2(2f, 0.5f);
            var grab = Center + new Vector3(1f, 0.25f, 0f);
            var size = XrBoardRules.ResizedWindowSize(wide, Center, grab, Center + (grab - Center) * 100f);
            Assert.That(size.x, Is.EqualTo(MaxWidth).Within(Tolerance));
            Assert.That(size.y, Is.EqualTo(MaxWidth * 0.25f).Within(Tolerance));
        }

        [Test]
        public void ResizedWindowSizeStopsAtTheHeightLimitEvenWhenTheBoardIsWide()
        {
            // 縦横比が上限の比（高さ / 幅）より縦長なら、幅が収まっていても高さが先に届く
            var size0 = new Vector2(1.2f, 0.9f);
            var grab = Center + new Vector3(0.6f, 0.45f, 0f);
            var size = XrBoardRules.ResizedWindowSize(size0, Center, grab, Center + (grab - Center) * 100f);
            Assert.That(size.y, Is.EqualTo(MaxHeight).Within(Tolerance));
            Assert.That(size.x, Is.EqualTo(MaxHeight * 1.2f / 0.9f).Within(Tolerance));
            Assert.That(size.x, Is.LessThan(MaxWidth));
        }

        [Test]
        public void ResizedWindowSizeStopsAtTheHeightLimitForATallBoard()
        {
            var tall = new Vector2(0.5f, 1.2f);
            var grab = Center + new Vector3(0.25f, 0.6f, 0f);
            var size = XrBoardRules.ResizedWindowSize(tall, Center, grab, Center + (grab - Center) * 100f);
            Assert.That(size.y, Is.EqualTo(MaxHeight).Within(Tolerance));
            Assert.That(size.x, Is.EqualTo(tall.x * MaxHeight / tall.y).Within(Tolerance));
        }

        [Test]
        public void ResizedWindowSizeStopsAtTheMinimumLongSide()
        {
            var grab = Center + new Vector3(0.6f, 0.375f, 0f);
            var size = XrBoardRules.ResizedWindowSize(Size, Center, grab, Center - (grab - Center));
            Assert.That(Mathf.Max(size.x, size.y), Is.EqualTo(XrBoardRules.MinLongSide).Within(Tolerance));
            Assert.That(size.y / size.x, Is.EqualTo(Size.y / Size.x).Within(Tolerance));
        }

        [Test]
        public void ResizedSideSizeChangesOnlyTheSideAxis()
        {
            var grab = Center + new Vector3(0.6f, 0f, 0f);
            var size = XrBoardRules.ResizedSideSize(Size, new Vector2(1f, 0f), Center, Facing, grab, Center + new Vector3(1.2f, 0.3f, 0f));
            Assert.That(size.x, Is.EqualTo(2.4f).Within(Tolerance));
            Assert.That(size.y, Is.EqualTo(Size.y).Within(Tolerance));

            var top = Center + new Vector3(0f, 0.375f, 0f);
            size = XrBoardRules.ResizedSideSize(Size, new Vector2(0f, 1f), Center, Facing, top, Center + new Vector3(0.4f, 0.5625f, 0f));
            Assert.That(size.x, Is.EqualTo(Size.x).Within(Tolerance));
            Assert.That(size.y, Is.EqualTo(1.125f).Within(Tolerance));
        }

        [Test]
        public void ResizedSideSizeIsClampedToTheMinimumAndTheHostLimit()
        {
            var grab = Center + new Vector3(0.6f, 0f, 0f);
            var right = new Vector2(1f, 0f);
            Assert.That(XrBoardRules.ResizedSideSize(Size, right, Center, Facing, grab, Center + new Vector3(60f, 0f, 0f)).x,
                Is.EqualTo(MaxWidth).Within(Tolerance));
            Assert.That(XrBoardRules.ResizedSideSize(Size, right, Center, Facing, grab, Center + new Vector3(-0.6f, 0f, 0f)).x,
                Is.EqualTo(XrBoardRules.MinLongSide).Within(Tolerance));

            var top = Center + new Vector3(0f, 0.375f, 0f);
            var up = new Vector2(0f, 1f);
            Assert.That(XrBoardRules.ResizedSideSize(Size, up, Center, Facing, top, Center + new Vector3(0f, 60f, 0f)).y,
                Is.EqualTo(MaxHeight).Within(Tolerance));
            Assert.That(XrBoardRules.ResizedSideSize(Size, up, Center, Facing, top, Center).y,
                Is.EqualTo(XrBoardRules.MinLongSide).Within(Tolerance));
        }

        [Test]
        public void ResizedSideSizeNeverJumpsOnAnAxisBelowTheMinimum()
        {
            var thin = new Vector2(1.2f, 0.2f);
            var top = Center + new Vector3(0f, 0.1f, 0f);
            var up = new Vector2(0f, 1f);
            var same = XrBoardRules.ResizedSideSize(thin, up, Center, Facing, top, top);
            Assert.That(same.y, Is.EqualTo(thin.y).Within(Tolerance));
            Assert.That(same.x, Is.EqualTo(thin.x).Within(Tolerance));

            var smaller = XrBoardRules.ResizedSideSize(thin, up, Center, Facing, top, Center + new Vector3(0f, 0.05f, 0f));
            Assert.That(smaller.y, Is.EqualTo(thin.y).Within(Tolerance));

            var larger = XrBoardRules.ResizedSideSize(thin, up, Center, Facing, top, Center + new Vector3(0f, 0.2f, 0f));
            Assert.That(larger.y, Is.EqualTo(0.4f).Within(Tolerance));
            Assert.That(larger.x, Is.EqualTo(thin.x).Within(Tolerance));
        }

        [Test]
        public void ParseWindowReadsTheFields()
        {
            var info = XrBoardRules.ParseWindow(
                "{\"width\":1280,\"height\":800,\"resizable\":true,\"held\":false,\"app\":\"Safari\",\"title\":\"Apple\"}");
            Assert.That(info.width, Is.EqualTo(1280));
            Assert.That(info.resizable, Is.True);
            Assert.That(info.held, Is.False);
            Assert.That(info.app, Is.EqualTo("Safari"));
            Assert.That(info.title, Is.EqualTo("Apple"));
        }

        [Test]
        public void ParseWindowRejectsMissingBrokenAndEmptySizes()
        {
            Assert.That(XrBoardRules.ParseWindow(null), Is.Null);
            Assert.That(XrBoardRules.ParseWindow("{"), Is.Null);
            Assert.That(XrBoardRules.ParseWindow("{\"width\":0,\"height\":800}"), Is.Null);
            Assert.That(XrBoardRules.ParseWindow("{\"width\":10,\"height\":8}").title, Is.EqualTo(""));
        }

        [Test]
        public void ParseWindowReadsTheIdAndTreatsAMissingOneAsUnknown()
        {
            Assert.That(XrBoardRules.ParseWindow("{\"id\":4294967295,\"width\":10,\"height\":8}").id, Is.EqualTo(4294967295L));
            Assert.That(XrBoardRules.ParseWindow("{\"width\":10,\"height\":8}").id, Is.EqualTo(0L));
        }

        [Test]
        public void ParseWindowReadsStandardAndTreatsAMissingOneAsFalse()
        {
            Assert.That(XrBoardRules.ParseWindow("{\"standard\":true,\"width\":10,\"height\":8}").standard, Is.True);
            Assert.That(XrBoardRules.ParseWindow("{\"width\":10,\"height\":8}").standard, Is.False);
        }

        [Test]
        public void ParseWindowReadsTransientAndTreatsAMissingOneAsFalse()
        {
            Assert.That(XrBoardRules.ParseWindow("{\"transient\":true,\"width\":10,\"height\":8}").transient, Is.True);
            Assert.That(XrBoardRules.ParseWindow("{\"width\":10,\"height\":8}").transient, Is.False);
        }

        [Test]
        public void TransientPoseSitsInFrontAtTheDefaultDistanceWhenNothingIsNearer()
        {
            var viewer = new Vector3(1f, 1.5f, 2f);
            var (position, rotation) = XrBoardRules.TransientPose(viewer, new Vector3(0f, 0.5f, 1f), float.PositiveInfinity);
            Assert.That(position.y, Is.EqualTo(viewer.y).Within(Tolerance));
            Assert.That(Vector3.Distance(viewer, position), Is.EqualTo(XrBoardRules.DefaultDistance).Within(Tolerance));
            Assert.That((rotation * Vector3.forward).z, Is.EqualTo(1f).Within(Tolerance));
        }

        [Test]
        public void TransientPoseComesNearerThanTheNearestOtherBoardButStaysWithinReach()
        {
            var near = XrBoardRules.TransientPose(Vector3.zero, Vector3.forward, 1.5f).position;
            Assert.That(near.magnitude, Is.EqualTo(1.5f - XrBoardRules.TransientFrontGap).Within(Tolerance));
            var tooNear = XrBoardRules.TransientPose(Vector3.zero, Vector3.forward, 0.5f).position;
            Assert.That(tooNear.magnitude, Is.EqualTo(XrBoardRules.MinDragRadius).Within(Tolerance));
            var far = XrBoardRules.TransientPose(Vector3.zero, Vector3.forward, 4f).position;
            Assert.That(far.magnitude, Is.EqualTo(XrBoardRules.DefaultDistance).Within(Tolerance));
        }

        [Test]
        public void ChooseWindowPointsPrefersRememberedThenSavedThenTheInitialSize()
        {
            var remembered = new Vector2Int(900, 700);
            var saved = new Vector2Int(1000, 500);
            Assert.That(XrBoardRules.ChooseWindowPoints(remembered, saved, 1.2f, 800, 600), Is.EqualTo(remembered));
            Assert.That(XrBoardRules.ChooseWindowPoints(default, saved, 1.2f, 800, 600), Is.EqualTo(saved));
            Assert.That(XrBoardRules.ChooseWindowPoints(default, default, 1.2f, 800, 600), Is.EqualTo(new Vector2Int(1280, 960)));
        }

        [Test]
        public void ChooseWindowPointsClampsToTheLimits()
        {
            var size = XrBoardRules.ChooseWindowPoints(new Vector2Int(9000, 9000), default, 1.2f, 800, 600);
            Assert.That(size, Is.EqualTo(new Vector2Int(XrBoardRules.MaxWindowWidthPoints, XrBoardRules.MaxWindowHeightPoints)));
        }

        [Test]
        public void AppSizesRoundTrip()
        {
            var sizes = new System.Collections.Generic.Dictionary<string, Vector2Int>
            {
                ["Safari"] = new Vector2Int(1200, 800),
                ["ターミナル"] = new Vector2Int(640, 480),
            };
            var parsed = XrAppSizes.Parse(XrAppSizes.Serialize(sizes));
            Assert.That(parsed.Count, Is.EqualTo(2));
            Assert.That(parsed["Safari"], Is.EqualTo(new Vector2Int(1200, 800)));
            Assert.That(parsed["ターミナル"], Is.EqualTo(new Vector2Int(640, 480)));
        }

        [Test]
        public void AppSizesParseNeverThrowsAndDropsBadEntries()
        {
            Assert.That(XrAppSizes.Parse(null), Is.Empty);
            Assert.That(XrAppSizes.Parse(""), Is.Empty);
            Assert.That(XrAppSizes.Parse("not json"), Is.Empty);
            Assert.That(XrAppSizes.Parse("{}"), Is.Empty);
            var parsed = XrAppSizes.Parse(
                "{\"sizes\":[{\"app\":\"\",\"width\":1,\"height\":1},{\"app\":\"A\",\"width\":0,\"height\":5},{\"app\":\"B\",\"width\":3,\"height\":4}]}");
            Assert.That(parsed.Count, Is.EqualTo(1));
            Assert.That(parsed["B"], Is.EqualTo(new Vector2Int(3, 4)));
        }
    }
}
