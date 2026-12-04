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

        [Test]
        public void NewBoardGoesToTheRightOfTheSourceWithAGap()
        {
            var rotation = Quaternion.LookRotation(Vector3.forward);
            var source = new BoardFootprint(new Vector3(0f, 1.5f, 1.5f), rotation, Size);
            var size = new Vector2(0.6f, 0.9f);

            var position = XrBoardLayout.NextTo(source, size, new List<BoardFootprint> { source });

            var expected = Size.x * 0.5f + XrBoardLayout.BoardGap + size.x * 0.5f;
            Assert.That(position.x - source.Position.x, Is.EqualTo(expected).Within(1e-4f));
            Assert.That(position.y, Is.EqualTo(source.Position.y).Within(1e-4f));
            Assert.That(position.z, Is.EqualTo(source.Position.z).Within(1e-4f));
        }

        [Test]
        public void FollowsTheSourceRotation()
        {
            var rotation = Quaternion.Euler(0f, 90f, 0f);
            var source = new BoardFootprint(Vector3.zero, rotation, Size);

            var position = XrBoardLayout.NextTo(source, Size, None);

            Assert.That(Vector3.Dot(position, rotation * Vector3.right), Is.GreaterThan(1f));
            Assert.That(Vector3.Dot(position, rotation * Vector3.forward), Is.EqualTo(0f).Within(1e-4f));
        }

        [Test]
        public void SlidesFurtherRightPastBoardsInTheWay()
        {
            var rotation = Quaternion.identity;
            var source = new BoardFootprint(Vector3.zero, rotation, Size);
            var firstSlot = Size.x + XrBoardLayout.BoardGap;
            var blocker = new BoardFootprint(new Vector3(firstSlot, 0f, 0f), rotation, Size);

            var position = XrBoardLayout.NextTo(source, Size, new List<BoardFootprint> { source, blocker });

            Assert.That(position.x, Is.EqualTo(firstSlot + Size.x + XrBoardLayout.BoardGap).Within(1e-4f));
        }

        [Test]
        public void SlidesPastSeveralBoardsInARow()
        {
            var rotation = Quaternion.identity;
            var source = new BoardFootprint(Vector3.zero, rotation, Size);
            var pitch = Size.x + XrBoardLayout.BoardGap;
            var others = new List<BoardFootprint>
            {
                source,
                new BoardFootprint(new Vector3(pitch, 0f, 0f), rotation, Size),
                new BoardFootprint(new Vector3(pitch * 2f, 0f, 0f), rotation, Size),
            };

            var position = XrBoardLayout.NextTo(source, Size, others);

            Assert.That(position.x, Is.EqualTo(pitch * 3f).Within(1e-4f));
        }

        [Test]
        public void BoardsAboveOrBelowDoNotBlock()
        {
            var rotation = Quaternion.identity;
            var source = new BoardFootprint(Vector3.zero, rotation, Size);
            var above = new BoardFootprint(new Vector3(Size.x + XrBoardLayout.BoardGap, Size.y + 0.1f, 0f), rotation, Size);

            var position = XrBoardLayout.NextTo(source, Size, new List<BoardFootprint> { source, above });

            Assert.That(position.x, Is.EqualTo(Size.x + XrBoardLayout.BoardGap).Within(1e-4f));
        }

        [Test]
        public void RowIsCenteredInFrontOfTheViewerAtEyeHeight()
        {
            var viewer = new Vector3(1f, 1.4f, 2f);
            var sizes = new List<Vector2> { Size, new Vector2(0.6f, 0.9f), Size };
            var positions = new List<Vector3> { Vector3.zero, Vector3.one, Vector3.one * 2f };

            var row = XrBoardLayout.Row(viewer, Vector3.forward, positions, sizes);

            var total = Size.x * 2f + 0.6f + XrBoardLayout.BoardGap * 2f;
            var lowest = float.MaxValue;
            var highest = float.MinValue;
            for (var i = 0; i < row.Length; i++)
            {
                Assert.That(row[i].position.y, Is.EqualTo(viewer.y).Within(1e-4f));
                Assert.That(row[i].position.z, Is.EqualTo(viewer.z + XrBoardRules.DefaultDistance).Within(1e-4f));
                lowest = Mathf.Min(lowest, row[i].position.x - sizes[i].x * 0.5f);
                highest = Mathf.Max(highest, row[i].position.x + sizes[i].x * 0.5f);
            }
            Assert.That(highest - lowest, Is.EqualTo(total).Within(1e-3f));
            Assert.That((highest + lowest) * 0.5f, Is.EqualTo(viewer.x).Within(1e-3f));
        }

        [Test]
        public void RowKeepsTheLeftToRightOrderAndLeavesAGap()
        {
            var sizes = new List<Vector2> { Size, Size, Size };
            // 入力の並びと左右の並びを一致させない
            var positions = new List<Vector3> { new Vector3(2f, 0f, 1.5f), new Vector3(-2f, 0f, 1.5f), new Vector3(0f, 0f, 1.5f) };

            var row = XrBoardLayout.Row(Vector3.zero, Vector3.forward, positions, sizes);

            Assert.That(row[1].position.x, Is.LessThan(row[2].position.x));
            Assert.That(row[2].position.x, Is.LessThan(row[0].position.x));
            Assert.That(row[2].position.x - row[1].position.x, Is.EqualTo(Size.x + XrBoardLayout.BoardGap).Within(1e-4f));
        }

        [Test]
        public void RowBoardsFaceTheViewerLevel()
        {
            var sizes = new List<Vector2> { Size, Size };
            var positions = new List<Vector3> { Vector3.zero, Vector3.one };

            var row = XrBoardLayout.Row(Vector3.zero, Vector3.forward, positions, sizes);

            foreach (var (position, rotation) in row)
            {
                var forward = rotation * Vector3.forward;
                Assert.That(forward.y, Is.EqualTo(0f).Within(1e-4f));
                Assert.That(Vector3.Dot(forward, position.normalized), Is.GreaterThan(0.999f));
            }
        }

        [Test]
        public void RowOfOneMatchesTheInitialPose()
        {
            var viewer = new Vector3(0.5f, 1.3f, -1f);
            var forward = new Vector3(1f, 0.2f, 1f);

            var row = XrBoardLayout.Row(viewer, forward, new List<Vector3> { Vector3.zero }, new List<Vector2> { Size });
            var (position, rotation) = XrBoardRules.InitialPose(viewer, forward);

            Assert.That(Vector3.Distance(row[0].position, position), Is.LessThan(1e-4f));
            Assert.That(Quaternion.Angle(row[0].rotation, rotation), Is.LessThan(0.01f));
        }

        [Test]
        public void EmptyRowIsEmpty()
        {
            Assert.That(XrBoardLayout.Row(Vector3.zero, Vector3.forward, new List<Vector3>(), new List<Vector2>()), Is.Empty);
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
        public void HighestOrderIsTheFrontRank()
        {
            Assert.That(XrBoardLayout.RanksOf(new[] { -3, -1, -2 }), Is.EqualTo(new[] { 2, 0, 1 }));
        }

        [Test]
        public void RanksMatchWhenOrdersAlreadyFollowDistance()
        {
            var distances = new[] { 2f, 1f, 3f };
            var orders = new[] { -5, -2, -9 };

            Assert.That(XrBoardLayout.RanksOf(orders), Is.EqualTo(XrBoardLayout.DepthRanks(distances)));
        }
    }
}
