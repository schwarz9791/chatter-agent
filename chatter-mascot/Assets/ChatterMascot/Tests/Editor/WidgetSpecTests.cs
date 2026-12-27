using System;
using System.IO;
using System.Linq;
using ChatterMascot.Ui;
using ChatterMascot.Xr;
using NUnit.Framework;
using UnityEngine;

namespace ChatterMascot.Tests
{
    /// <summary>
    /// <see cref="WidgetSpec"/>。同梱は固定リストで持つので、フォルダとの一致もここで固定する。
    /// </summary>
    [TestFixture]
    public sealed class WidgetSpecTests
    {
        private static string Root => Path.Combine(Application.dataPath, "StreamingAssets", WidgetSpec.FolderName);

        private static readonly string[] Folders = { "/data/widgets/sample", "/streaming/widgets/sample" };

        private static WidgetSpec Parse(string json)
        {
            Assert.That(WidgetSpec.TryParse("sample", Folders, json, out var spec, out var error), Is.True, error);
            return spec;
        }

        [Test]
        public void BundledListEqualsTheFolders()
        {
            var onDisk = Directory.GetDirectories(Root).Select(Path.GetFileName).ToList();

            Assert.That(WidgetSpec.Bundled, Is.EquivalentTo(onDisk));
        }

        [Test]
        public void EveryBundledWidgetParsesAndModelsHaveTheirFile()
        {
            foreach (var id in WidgetSpec.Bundled)
            {
                var folder = Path.Combine(Root, id);
                var json = File.ReadAllText(Path.Combine(folder, WidgetSpec.JsonFile));
                Assert.That(WidgetSpec.TryParse(id, new[] { folder }, json, out var spec, out var error), Is.True, id + ": " + error);
                if (spec.Type != WidgetType.Model) continue;
                Assert.That(File.Exists(Path.Combine(folder, WidgetSpec.ModelFile)), Is.True, id);
            }
        }

        [TestCase("")]
        [TestCase("{")]
        [TestCase("[]")]
        [TestCase("null")]
        [TestCase("{}")]
        [TestCase("{\"type\":\"radio\"}")]
        [TestCase("{\"type\":1}")]
        [TestCase("{\"type\":\"model\",\"fitHeight\":0}")]
        [TestCase("{\"type\":\"model\",\"fitHeight\":-1}")]
        [TestCase("{\"type\":\"model\",\"fitHeight\":\"1.7\"}")]
        [TestCase("{\"type\":\"model\",\"fitHeight\":null}")]
        [TestCase("{\"type\":\"model\",\"fitHeight\":1e999}")]
        [TestCase("{\"type\":\"clock\",\"hover\":-0.01}")]
        [TestCase("{\"type\":\"clock\",\"onHead\":\"true\"}")]
        [TestCase("{\"type\":\"clock\",\"hover\":\"0.01\"}")]
        public void RejectsWithAReason(string json)
        {
            Assert.That(WidgetSpec.TryParse("sample", Folders, json, out var spec, out var error), Is.False);
            Assert.That(spec, Is.Null);
            Assert.That(error, Is.Not.Empty);
        }

        [Test]
        public void IgnoresUnknownKeys()
        {
            var spec = Parse("{\"type\":\"model\",\"fitHeight\":2,\"seat\":[0,1,2],\"extra\":{}}");

            Assert.That(spec.Type, Is.EqualTo(WidgetType.Model));
            Assert.That(spec.FitHeight, Is.EqualTo(2f));
        }

        [Test]
        public void HoverIsZeroUnlessWritten()
        {
            Assert.That(Parse("{\"type\":\"clock\"}").Hover, Is.EqualTo(0f));
            Assert.That(Parse("{\"type\":\"clock\",\"hover\":0.015}").Hover, Is.EqualTo(0.015f));
        }

        [Test]
        public void RidesOnTheHeadOnlyWhenWritten()
        {
            Assert.That(Parse("{\"type\":\"clock\"}").OnHead, Is.False);
            Assert.That(Parse("{\"type\":\"clock\",\"onHead\":false}").OnHead, Is.False);
            Assert.That(Parse("{\"type\":\"clock\",\"onHead\":true}").OnHead, Is.True);
        }

        [Test]
        public void NameFollowsTheLanguageThenTheOtherThenTheId()
        {
            var both = Parse("{\"type\":\"clock\",\"name\":{\"ja\":\"時計\",\"en\":\"Clock\"}}");
            Assert.That(both.Name(UiText.Ja), Is.EqualTo("時計"));
            Assert.That(both.Name(UiText.En), Is.EqualTo("Clock"));
            Assert.That(Parse("{\"type\":\"clock\",\"name\":{\"ja\":\"時計\"}}").Name(UiText.En), Is.EqualTo("時計"));
            Assert.That(Parse("{\"type\":\"clock\",\"name\":\"Watch\"}").Name(UiText.Ja), Is.EqualTo("Watch"));
            Assert.That(Parse("{\"type\":\"clock\"}").Name(UiText.Ja), Is.EqualTo("sample"));
        }

        /// <summary>設定を手置きから読んでも、モデルは同梱からも探せる。</summary>
        [Test]
        public void KeepsEveryFolderToLookForTheModelIn()
        {
            Assert.That(Parse("{\"type\":\"model\"}").Folders, Is.EqualTo(Folders));
        }

        [Test]
        public void CandidatesPutUserFoldersFirstAndUserOnlyWidgetsLast()
        {
            var candidates = WidgetSpec.Candidates(
                new[] { "zeta", "chair", "Alpha", ".hidden", "with space" }, "/data", "/streaming");

            Assert.That(candidates.Select(c => c.Id), Is.EqualTo(new[] { "clock", "battery", "chair", "Alpha", "zeta" }));
            Assert.That(candidates[0].Folders, Is.EqualTo(new[] { "/streaming/widgets/clock" }));
            Assert.That(candidates[2].Folders, Is.EqualTo(new[] { "/data/widgets/chair", "/streaming/widgets/chair" }));
            Assert.That(candidates[3].Folders, Is.EqualTo(new[] { "/data/widgets/Alpha" }));
        }
    }
}
