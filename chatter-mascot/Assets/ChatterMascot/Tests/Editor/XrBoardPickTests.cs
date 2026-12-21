using System.Collections.Generic;
using System.Linq;
using ChatterMascot.Xr;
using NUnit.Framework;
using UnityEngine;

namespace ChatterMascot.Tests
{
    [TestFixture]
    public sealed class XrBoardPickTests
    {
        private static readonly Vector3 Head = new Vector3(0.1f, 1.5f, -0.2f);
        private static readonly Vector2 Wide = new Vector2(1.2f, 0.75f);
        private static readonly Vector2 Tall = new Vector2(0.6f, 1f);

        private readonly struct Board
        {
            public readonly Vector3 Position;
            public readonly Quaternion Rotation;
            public readonly Vector2 Size;
            public readonly int Order;

            public Board(Vector3 position, Vector2 size, int order)
            {
                Position = position;
                Rotation = Quaternion.LookRotation(position - Head);
                Size = size;
                Order = order;
            }

            public Vector3 At(float x, float y) => Position + Rotation * new Vector3(x, y, 0f);

            public BoardHit Hit(Ray ray)
            {
                var part = XrBoardRules.Pick(ray, Position, Rotation, Size, out var distance, true);
                if (part == BoardPart.None) return default;
                return new BoardHit(part, distance,
                    XrBoardRules.Overhang(ray.GetPoint(distance), Position, Rotation, Size), Position, Size, Order);
            }
        }

        private static Board At(float yawDegrees, float distance, Vector2 size, int order) =>
            new Board(Head + Quaternion.Euler(0f, yawDegrees, 0f) * Vector3.forward * distance, size, order);

        /// <summary>点を指したときに選ばれる板の番号。板を見る順に依らないことも確かめる。</summary>
        private static int PickAt(IReadOnlyList<Board> boards, Vector3 target)
        {
            var ray = new Ray(Head, (target - Head).normalized);
            var forward = Scan(boards, ray, Enumerable.Range(0, boards.Count));
            Assert.That(Scan(boards, ray, Enumerable.Range(0, boards.Count).Reverse()), Is.EqualTo(forward));
            return forward;
        }

        private static int Scan(IReadOnlyList<Board> boards, Ray ray, IEnumerable<int> indices)
        {
            var found = -1;
            BoardHit best = default;
            foreach (var i in indices)
            {
                var hit = boards[i].Hit(ray);
                if (!XrBoardPick.IsFront(Head, hit, best)) continue;
                best = hit;
                found = i;
            }
            return found;
        }

        private static List<Board> Row(params Vector2[] sizes) =>
            XrBoardLayout.Row(Head, Vector3.forward, sizes)
                .Select((pose, i) => new Board(pose.position, sizes[i], -1 - i)).ToList();

        private static List<Board> PushedAway(List<Board> boards, float depth)
        {
            var ray = new Ray(Head, (boards[0].Position - Head).normalized);
            Assert.That(BoardGroupDrag.TryBegin(ray, Head, boards.ConvertAll(b => b.Position), 0, out var drag), Is.True);
            Assert.That(drag.TryMove(ray, Head, depth, out var poses), Is.True);
            return boards.Select((b, i) => new Board(poses[i].position, b.Size, b.Order)).ToList();
        }

        private static void AssertBodiesAreTheirOwn(List<Board> boards)
        {
            for (var i = 0; i < boards.Count; i++)
            {
                for (var x = -10; x <= 10; x++)
                {
                    for (var y = -10; y <= 10; y++)
                    {
                        var target = boards[i].At(boards[i].Size.x * 0.0499f * x, boards[i].Size.y * 0.0499f * y);
                        Assert.That(PickAt(boards, target), Is.EqualTo(i), $"board={i} x={x} y={y}");
                    }
                }
            }
        }

        [Test]
        public void AnythingBeatsNothing()
        {
            var edge = new BoardHit(BoardPart.Edge, 5f, 0.05f, Head + Vector3.forward * 5f, Wide, -1);
            Assert.That(XrBoardPick.IsFront(Head, edge, default), Is.True);
            Assert.That(XrBoardPick.IsFront(Head, default, edge), Is.False);
            Assert.That(XrBoardPick.IsFront(Head, default, default), Is.False);
        }

        // ── 前後のある板 ─────────────────────────────────

        [Test]
        public void BandOfAnOverlappingBoardInFrontWins()
        {
            var boards = new[] { At(0f, 2f, new Vector2(1.6f, 1f), -2), At(0f, 1.5f, new Vector2(0.8f, 0.5f), -1) };
            foreach (var outside in new[] { 0.01f, 0.05f, 0.09f })
            {
                Assert.That(PickAt(boards, boards[1].At(0.4f + outside, 0.1f)), Is.EqualTo(1));
                Assert.That(PickAt(boards, boards[1].At(0.1f, -0.25f - outside)), Is.EqualTo(1));
            }
            Assert.That(PickAt(boards, boards[1].At(0.55f, 0.1f)), Is.EqualTo(0));
        }

        [TestCase(-2, -1, 1)]
        [TestCase(-1, -2, 0)]
        public void OverlappingBoardsAtTheSameDistanceFollowTheDrawnOrder(int order0, int order1, int front)
        {
            var boards = new[] { At(0f, 2f, Wide, order0), At(20f, 2f, Wide, order1) };
            // 2 枚の中身が重なる所と、手前の板の帯が奥の板の中身に重なる所
            Assert.That(PickAt(boards, Vector3.Lerp(boards[0].Position, boards[1].Position, 0.5f)), Is.EqualTo(front));
            var toward = front == 1 ? -1f : 1f;
            Assert.That(PickAt(boards, boards[front].At(toward * 0.65f, 0.1f)), Is.EqualTo(front));
        }

        [Test]
        public void BandOfABoardClearlyInFrontWinsWithoutOverlapping()
        {
            // 中身どうしは離れていて、手前の板の帯だけが奥の板の中身に掛かる
            var boards = new[] { At(0f, 2f, Wide, -2), At(29f, 1.5f, Tall, -1) };
            Assert.That(XrBoardLayout.Overlaps(
                Head, boards[0].Position, Wide, boards[1].Position, Tall, 0f), Is.False);
            var target = boards[1].At(-0.38f, 0.1f);
            Assert.That(boards[0].Hit(new Ray(Head, (target - Head).normalized)).Part, Is.EqualTo(BoardPart.Body));
            Assert.That(PickAt(boards, target), Is.EqualTo(1));
        }

        // ── 横に並んだ板 ─────────────────────────────────

        [Test]
        public void BandsYieldToTheContentsOfNeighbors()
        {
            AssertBodiesAreTheirOwn(Row(Wide, Wide, Wide, Wide));
            AssertBodiesAreTheirOwn(Row(Wide, Tall, Tall));
            AssertBodiesAreTheirOwn(Row(Tall, Wide, Wide));
        }

        [TestCase(1f)]
        [TestCase(3f)]
        public void BandsYieldToTheContentsOfNeighborsAfterPushingAllAway(float depth)
        {
            AssertBodiesAreTheirOwn(PushedAway(Row(Wide, Wide, Wide), depth));
        }

        [Test]
        public void BandsYieldToTheContentsWhenTheCenterGrows()
        {
            var boards = Row(Wide, Wide, Wide);
            boards[0] = new Board(boards[0].Position, new Vector2(1.4f, 0.875f), 0);
            AssertBodiesAreTheirOwn(boards);
        }

        [Test]
        public void HandlesWinOverTheBandsOfNeighbors()
        {
            var boards = Row(Wide, Tall, Tall);
            foreach (var side in new[] { -1f, 1f })
            {
                for (var outside = 0.01f; outside < 0.1f; outside += 0.02f)
                {
                    // 角のうち、横へ張り出した所
                    Assert.That(PickAt(boards, boards[0].At(side * (0.6f + outside), 0.36f)), Is.EqualTo(0));
                }
            }
        }

        [Test]
        public void GapBelongsToTheCloserBoard()
        {
            // 向かい合う辺のハンドルどうし
            var boards = Row(Wide, Tall, Tall);
            Assert.That(PickAt(boards, boards[0].At(0.62f, 0f)), Is.EqualTo(0));
            Assert.That(PickAt(boards, boards[2].At(-0.32f, 0f)), Is.EqualTo(2));
        }

        // ── 奥を隠すか ───────────────────────────────────

        [Test]
        public void EdgeDoesNotHideWhatIsBehindIt()
        {
            Assert.That(XrBoardPick.HidesBehind(BoardPart.Edge), Is.False);
        }

        [Test]
        public void ToolbarButtonsHideWhatIsBehindThem()
        {
            Assert.That(XrBoardPick.HidesBehind(BoardPart.ToolbarApps), Is.True);
            Assert.That(XrBoardPick.HidesBehind(BoardPart.ToolbarArrange), Is.True);
            Assert.That(XrBoardPick.HidesBehind(BoardPart.ToolbarClose), Is.True);
        }
    }
}
