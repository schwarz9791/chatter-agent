using ChatterMascot.Xr;
using NUnit.Framework;
using UnityEngine;

namespace ChatterMascot.Tests
{
    [TestFixture]
    public sealed class XrShareRulesTests
    {
        [Test]
        public void ParsesAppsAndWindows()
        {
            var list = XrShareRules.Parse(
                "{\"apps\":[{\"name\":\"Safari\",\"icon\":\"AAAA\",\"windows\":[{\"id\":4294967297,\"title\":\"Apple\"},{\"id\":2,\"title\":\"\"}]}]}");

            Assert.That(list.denied, Is.False);
            Assert.That(list.apps.Length, Is.EqualTo(1));
            Assert.That(list.apps[0].name, Is.EqualTo("Safari"));
            Assert.That(list.apps[0].windows[0].id, Is.EqualTo(4294967297L));
            Assert.That(list.apps[0].windows[1].title, Is.EqualTo(""));
        }

        [Test]
        public void ParsesWhichWindowsAreAlreadyBoards()
        {
            var list = XrShareRules.Parse(
                "{\"apps\":[{\"name\":\"Safari\",\"windows\":[{\"id\":1,\"title\":\"a\",\"shared\":true},{\"id\":2,\"title\":\"b\",\"shared\":false},{\"id\":3,\"title\":\"c\"}]}]}");

            Assert.That(list.apps[0].windows[0].shared, Is.True);
            Assert.That(list.apps[0].windows[1].shared, Is.False);
            Assert.That(list.apps[0].windows[2].shared, Is.False);
        }

        [Test]
        public void ParsesDenied()
        {
            var list = XrShareRules.Parse("{\"denied\":true}");

            Assert.That(list.denied, Is.True);
            Assert.That(list.apps, Is.Empty);
        }

        [Test]
        public void KeepsAppsWithoutWindows()
        {
            var list = XrShareRules.Parse(
                "{\"apps\":[{\"name\":\"A\",\"app\":\"com.a\",\"windows\":[]},{\"name\":\"B\",\"windows\":[{\"id\":1}]},{\"name\":\"C\"}]}");

            Assert.That(list.apps.Length, Is.EqualTo(3));
            Assert.That(list.apps[0].app, Is.EqualTo("com.a"));
            Assert.That(list.apps[0].windows, Is.Empty);
            Assert.That(list.apps[1].app, Is.EqualTo(""));
            Assert.That(list.apps[1].icon, Is.EqualTo(""));
            Assert.That(list.apps[1].windows[0].title, Is.EqualTo(""));
            Assert.That(list.apps[2].windows, Is.Empty);
        }

        [Test]
        public void ParsesDisplaysAndPutsThemFirst()
        {
            var list = XrShareRules.Parse(
                "{\"apps\":[{\"name\":\"A\"}],\"displays\":[{\"id\":1,\"name\":\"LG\",\"shared\":true},{\"id\":2}]}");
            var apps = XrShareRules.WithDisplays(list, "Display");

            Assert.That(apps.Length, Is.EqualTo(2));
            Assert.That(apps[0].isDisplays, Is.True);
            Assert.That(apps[0].name, Is.EqualTo("Display"));
            Assert.That(apps[0].windows[0].title, Is.EqualTo("LG"));
            Assert.That(apps[0].windows[0].shared, Is.True);
            Assert.That(apps[0].windows[1].id, Is.EqualTo(2L));
            Assert.That(apps[0].windows[1].title, Is.EqualTo(""));
            Assert.That(apps[0].windows[1].shared, Is.False);
            Assert.That(apps[1].name, Is.EqualTo("A"));
            Assert.That(apps[1].isDisplays, Is.False);
            Assert.That(XrShareRules.SharingDisplay(list), Is.True);
        }

        [Test]
        public void NoDisplaysFromAnOlderHost()
        {
            var list = XrShareRules.Parse("{\"apps\":[{\"name\":\"A\"}]}");

            Assert.That(list.displays, Is.Empty);
            Assert.That(XrShareRules.WithDisplays(list, "Display"), Is.SameAs(list.apps));
            Assert.That(XrShareRules.SharingDisplay(list), Is.False);
            Assert.That(XrShareRules.SharingDisplay(null), Is.False);
        }

        [Test]
        public void RestorableIgnoresDisplays()
        {
            var list = XrShareRules.Parse("{\"displays\":[{\"id\":1,\"name\":\"LG\"}]}");
            XrShareRules.WithDisplays(list, "A");

            Assert.That(XrShareRules.Restorable(Snapshot("A", 1), list), Is.Empty);
        }

        [TestCase(5, 5, 0f, XrShareRules.OpenOutcome.Waiting)]
        [TestCase(5, 5, 20f, XrShareRules.OpenOutcome.TimedOut)]
        [TestCase(5, 6, 1f, XrShareRules.OpenOutcome.Started)]
        [TestCase(5, 6, 30f, XrShareRules.OpenOutcome.Started)]
        public void OpenProgressFollowsAppearedBoardsAndTime(int at, int now, float elapsed, XrShareRules.OpenOutcome expected)
        {
            Assert.That(XrShareRules.OpenProgress(at, now, elapsed, 20f), Is.EqualTo(expected));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("not json")]
        public void BrokenBodyIsNull(string json)
        {
            Assert.That(XrShareRules.Parse(json), Is.Null);
        }

        [Test]
        public void EmptyTitleFallsBackToNameAndOrdinal()
        {
            Assert.That(XrShareRules.WindowLabel("Finder", "", 1), Is.EqualTo("Finder 2"));
            Assert.That(XrShareRules.WindowLabel("Finder", "  ", 0), Is.EqualTo("Finder 1"));
            Assert.That(XrShareRules.WindowLabel("Finder", "Docs", 1), Is.EqualTo("Docs"));
        }

        [TestCase(3, ShareLink.Sharing)]
        [TestCase(4, ShareLink.Sharing)]
        [TestCase(6, ShareLink.Connected)]
        [TestCase(0, ShareLink.Disconnected)]
        [TestCase(2, ShareLink.Disconnected)]
        public void LinkOfMapsReceiverState(int state, ShareLink expected)
        {
            Assert.That(XrShareRules.LinkOf(state), Is.EqualTo(expected));
        }

        [Test]
        public void EllipsizeKeepsWhatFits()
        {
            System.Func<string, float> measure = t => t.Length * 10f;

            Assert.That(XrShareRules.Ellipsize("abcd", 40f, measure), Is.EqualTo("abcd"));
            Assert.That(XrShareRules.Ellipsize("abcdefgh", 50f, measure), Is.EqualTo("abcd…"));
            Assert.That(XrShareRules.Ellipsize("abcdefgh", 5f, measure), Is.EqualTo("…"));
            Assert.That(XrShareRules.Ellipsize("", 5f, measure), Is.EqualTo(""));
        }

        [Test]
        public void ColumnsIsAtLeastOne()
        {
            Assert.That(XrShareRules.Columns(100f, 30f), Is.EqualTo(3));
            Assert.That(XrShareRules.Columns(10f, 30f), Is.EqualTo(1));
            Assert.That(XrShareRules.Rows(0, 3), Is.EqualTo(0));
            Assert.That(XrShareRules.Rows(7, 3), Is.EqualTo(3));
        }

        [Test]
        public void HitIndexMatchesCellOrigin()
        {
            const float width = 400f, cw = 100f, ch = 120f;
            var columns = XrShareRules.Columns(width, cw);
            for (var i = 0; i < 6; i++)
            {
                var origin = XrShareRules.CellOrigin(i, columns, width, cw, ch);
                Assert.That(XrShareRules.HitIndex(origin + new Vector2(1f, 1f), 6, columns, width, cw, ch), Is.EqualTo(i));
                Assert.That(XrShareRules.HitIndex(origin + new Vector2(cw - 1f, ch - 1f), 6, columns, width, cw, ch), Is.EqualTo(i));
            }
        }

        [Test]
        public void HitIndexRejectsOutsideAndEmptySlots()
        {
            const float width = 350f, cw = 100f, ch = 120f;
            var columns = XrShareRules.Columns(width, cw); // 3 列、左右 25 ずつ余る
            Assert.That(XrShareRules.HitIndex(new Vector2(10f, 10f), 5, columns, width, cw, ch), Is.EqualTo(-1));
            Assert.That(XrShareRules.HitIndex(new Vector2(340f, 10f), 5, columns, width, cw, ch), Is.EqualTo(-1));
            Assert.That(XrShareRules.HitIndex(new Vector2(150f, -1f), 5, columns, width, cw, ch), Is.EqualTo(-1));
            // 5 個なので 2 行目の 3 つ目（番号 5）は空き
            Assert.That(XrShareRules.HitIndex(new Vector2(300f, 130f), 5, columns, width, cw, ch), Is.EqualTo(-1));
            Assert.That(XrShareRules.HitIndex(new Vector2(200f, 130f), 5, columns, width, cw, ch), Is.EqualTo(4));
        }

        [Test]
        public void PalmHitRadiusStaysWithinHalfTheSpacing()
        {
            Assert.That(XrMenuRules.PalmHitRadius, Is.LessThanOrEqualTo(XrMenuRules.PalmButtonSpacingMeters * 0.5f));
            Assert.That(XrMenuRules.PalmHitRadius, Is.LessThanOrEqualTo(XrMenuRules.InvokerHitRadiusMeters));
        }

        private static ShareWindowList ListOf(params (long id, bool shared)[] windows)
        {
            var list = new ShareWindow[windows.Length];
            for (var i = 0; i < windows.Length; i++) list[i] = new ShareWindow { id = windows[i].id, title = "", shared = windows[i].shared };
            return new ShareWindowList { apps = new[] { new ShareApp { name = "A", windows = list } } };
        }

        private static (long, string)[] Snapshot(string app, params long[] ids)
        {
            var result = new (long, string)[ids.Length];
            for (var i = 0; i < ids.Length; i++) result[i] = (ids[i], app);
            return result;
        }

        [Test]
        public void LastSharesSurviveARoundTrip()
        {
            var shares = new (long, string)[] { (4294967297L, "Safari"), (2, "メモ") };

            Assert.That(XrShareRules.ParseLastShares(XrShareRules.SerializeLastShares(shares)), Is.EqualTo(shares));
        }

        [Test]
        public void BrokenLastSharesAreDropped()
        {
            foreach (var json in new[] { null, "", "{", "null", "{}", "{\"shares\":null}" })
            {
                Assert.That(XrShareRules.ParseLastShares(json), Is.Empty, json);
            }
            Assert.That(
                XrShareRules.ParseLastShares("{\"shares\":[{\"app\":\"A\"},{\"id\":-1,\"app\":\"A\"},{\"id\":2},{\"id\":3,\"app\":\"A\"}]}"),
                Is.EqualTo(new (long, string)[] { (3, "A") }));
        }

        [Test]
        public void RestorableKeepsTheSnapshotOrderAndDropsGoneAndSharedWindows()
        {
            var list = ListOf((1, false), (2, true), (3, false), (5, false));
            Assert.That(XrShareRules.Restorable(Snapshot("A", 5, 4, 2, 1, 5), list), Is.EqualTo(new long[] { 5, 1 }));
        }

        [Test]
        public void RestorableDropsAWindowThatNowSitsUnderAnotherApp()
        {
            var list = ListOf((1, false), (2, false));
            var snapshot = new (long, string)[] { (2, "B"), (1, "A") };
            Assert.That(XrShareRules.Restorable(snapshot, list), Is.EqualTo(new long[] { 1 }));
        }

        [Test]
        public void RestorableIsEmptyWithoutAListOrWhenDenied()
        {
            Assert.That(XrShareRules.Restorable(Snapshot("A", 1), null), Is.Empty);
            var denied = ListOf((1, false));
            denied.denied = true;
            Assert.That(XrShareRules.Restorable(Snapshot("A", 1), denied), Is.Empty);
            Assert.That(XrShareRules.Restorable(Snapshot("A"), ListOf((1, false))), Is.Empty);
        }
    }
}
