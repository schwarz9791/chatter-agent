using ChatterMascot.Xr;
using NUnit.Framework;

namespace ChatterMascot.Tests
{
    [TestFixture]
    public sealed class XrBoardPickTests
    {
        [Test]
        public void AnythingBeatsNothing()
        {
            Assert.That(XrBoardPick.IsFront(BoardPart.Edge, 5f, BoardPart.None, 0f), Is.True);
        }

        [Test]
        public void NothingNeverWins()
        {
            Assert.That(XrBoardPick.IsFront(BoardPart.None, 0f, BoardPart.Body, 9f), Is.False);
        }

        [Test]
        public void NearerHidingPartWins()
        {
            Assert.That(XrBoardPick.IsFront(BoardPart.Body, 1f, BoardPart.Corner, 2f), Is.True);
            Assert.That(XrBoardPick.IsFront(BoardPart.Body, 2f, BoardPart.Side, 1f), Is.False);
        }

        [Test]
        public void NearerEdgeWinsOverABodyBehindIt()
        {
            Assert.That(XrBoardPick.IsFront(BoardPart.Edge, 1f, BoardPart.Body, 2f), Is.True);
            Assert.That(XrBoardPick.IsFront(BoardPart.Body, 2f, BoardPart.Edge, 1f), Is.False);
        }

        [Test]
        public void EdgeBehindABodyLoses()
        {
            Assert.That(XrBoardPick.IsFront(BoardPart.Edge, 2f, BoardPart.Body, 1f), Is.False);
            Assert.That(XrBoardPick.IsFront(BoardPart.Body, 1f, BoardPart.Edge, 2f), Is.True);
        }

        [Test]
        public void EdgeDoesNotHideWhatIsBehindIt()
        {
            Assert.That(XrBoardPick.HidesBehind(BoardPart.Edge), Is.False);
        }

        [Test]
        public void NearerEdgeWinsAmongEdges()
        {
            Assert.That(XrBoardPick.IsFront(BoardPart.Edge, 1f, BoardPart.Edge, 2f), Is.True);
            Assert.That(XrBoardPick.IsFront(BoardPart.Edge, 2f, BoardPart.Edge, 1f), Is.False);
        }

        [Test]
        public void ToolbarButtonsHideWhatIsBehindThem()
        {
            Assert.That(XrBoardPick.HidesBehind(BoardPart.ToolbarApps), Is.True);
            Assert.That(XrBoardPick.HidesBehind(BoardPart.ToolbarArrange), Is.True);
            Assert.That(XrBoardPick.HidesBehind(BoardPart.ToolbarClose), Is.True);
            Assert.That(XrBoardPick.IsFront(BoardPart.ToolbarClose, 1f, BoardPart.Edge, 2f), Is.True);
        }
    }
}
