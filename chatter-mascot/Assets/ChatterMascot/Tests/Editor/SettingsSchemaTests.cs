using System;
using System.Collections.Generic;
using System.Linq;
using ChatterMascot.Settings;
using ChatterMascot.Ui;
using ChatterMascot.Vrm;
using ChatterMascot.Xr;
using NUnit.Framework;

namespace ChatterMascot.Tests
{
    [TestFixture]
    public sealed class SettingsSchemaTests
    {
        private static SettingSpec Find(IReadOnlyList<SettingSpec> items, string key)
        {
            return items.FirstOrDefault(s => s.Key == key);
        }

        /// <summary>★ 重複すると、どちらの項目を触っても同じ振り分け先に飛ぶ</summary>
        [Test]
        public void KeysAreUnique()
        {
            foreach (var layout in XrLayouts())
            {
                var keys = layout
                    .Where(s => s.Kind != SettingKind.Section && s.Kind != SettingKind.Tab && s.Kind != SettingKind.Footer)
                    .Select(s => s.Key)
                    .ToList();

                Assert.That(keys, Is.Unique);
                Assert.That(keys, Is.All.Not.Null.And.All.Not.Empty);
            }
        }

        /// <summary>見出し以外はキーを持ち、見出しはキーを持たない</summary>
        [Test]
        public void SectionsAndTabsHaveNoKeyAndEverythingElseDoes()
        {
            foreach (var spec in XrLayouts().SelectMany(l => l))
            {
                if (spec.Kind == SettingKind.Section || spec.Kind == SettingKind.Tab || spec.Kind == SettingKind.Footer)
                    Assert.That(spec.Key, Is.Null, spec.Label);
                else Assert.That(spec.Key, Is.Not.Null.And.Not.Empty, spec.Label);
                // ★ 「モーションを確認」は見出しの直下に置くのでラベルを持たない
                if (spec.Key != SettingKeys.MotionPreview) Assert.That(spec.Label, Is.Not.Null.And.Not.Empty);
            }
        }

        /// <summary>★ 選択肢に無い値を選択済みにすると、開いた瞬間に別の選択肢へ切り替わって見える</summary>
        [Test]
        public void ChoiceValuesExistInTheirChoices()
        {
            foreach (var spec in XrLayouts().SelectMany(l => l).Where(s => s.Kind == SettingKind.Choice || s.Kind == SettingKind.Slider))
            {
                if (spec.Choices.Count == 0) continue;
                Assert.That(spec.Choices.Select(c => c.Value), Contains.Item(spec.Value), spec.Key);
            }
        }

        /// <summary>
        /// ★ 表示と「再生」が同じ解決を通ること。一度も選び直していない（空）なら先頭、
        ///   一覧に無い id なら先頭、一覧が無ければ空文字（実機で「選べるモーションがありません」を踏んだ）。
        /// </summary>
        [Test]
        public void EffectiveMotionPreviewFallsBackToTheFirstChoice()
        {
            var choices = new[] { new SettingChoice("idle/a.vrma", "idle/a.vrma"), new SettingChoice("sad/b.vrma", "sad/b.vrma") };

            Assert.That(SettingsSchema.EffectiveMotionPreview(choices, ""), Is.EqualTo("idle/a.vrma"));
            Assert.That(SettingsSchema.EffectiveMotionPreview(choices, "sad/b.vrma"), Is.EqualTo("sad/b.vrma"));
            Assert.That(SettingsSchema.EffectiveMotionPreview(choices, "gone/x.vrma"), Is.EqualTo("idle/a.vrma"));
            Assert.That(SettingsSchema.EffectiveMotionPreview(null, "sad/b.vrma"), Is.EqualTo(""));
            Assert.That(SettingsSchema.EffectiveMotionPreview(new SettingChoice[0], ""), Is.EqualTo(""));
        }

        /// <summary>
        /// ★★ 実装が無い項目を出さないこと。押しても何も起きない項目は
        ///   「動いて見える死体」で、グレーアウトでも「今はできない」と「壊れている」を
        ///   ユーザーが区別できない。
        /// </summary>
        [Test]
        public void DoesNotOfferFeaturesThatDoNotExistYet()
        {
            var keys = SettingsSchema.BuildXr(XrContext()).Select(s => s.Key).ToList();

            // #83（音声出力デバイス）と #70（発話・感情モーション）
            Assert.That(keys, Has.None.EqualTo("outputDevice"));
            Assert.That(keys, Has.None.EqualTo("speechMotion"));
            Assert.That(keys, Has.None.EqualTo("coolMotion"));
            Assert.That(keys, Has.None.EqualTo("cuteMotion"));
        }

        [Test]
        public void ShowsTheBuildVersionAsTheXrFooter()
        {
            var last = SettingsSchema.BuildXr(new SettingsContext { AppVersion = "1.2.3" }).Last();

            Assert.That(last.Kind, Is.EqualTo(SettingKind.Footer));
            Assert.That(last.Label, Does.Contain("1.2.3"));
        }

        /// <summary>★ null を渡されても落ちないこと（起動直後に呼ばれうる）</summary>
        [Test]
        public void SurvivesANullContext()
        {
            Assert.That(SettingsSchema.BuildXr(null), Is.Not.Empty);
        }

        // ── #70 派生: モーションを確認 ─────────────────────────────

        private static readonly MotionClip Idle01 =
            new MotionClip(MotionCategory.Idle, "/x/idle/Hub_Idle01.vrma", "Hub_Idle01.vrma", MotionStyle.Natural);

        private static readonly MotionClip Idle02 =
            new MotionClip(MotionCategory.Idle, "/x/idle/Hub_Idle02.vrma", "Hub_Idle02.vrma", MotionStyle.Natural);

        private static readonly MotionClip Wave =
            new MotionClip(MotionCategory.Happy, "/x/happy/Wave.vrma", "Wave.vrma", MotionStyle.Natural);

        /// <summary>
        /// ★ id もラベルも <c>"&lt;カテゴリ&gt;/&lt;ファイル名&gt;"</c>。ファイル名と実際の
        ///   モーションが一致しているかを確かめるのがこの項目の目的なので、見せる文言を
        ///   作り込まない。
        /// ★ 並びはカテゴリ順・ファイル名順（呼び出し側——<c>VrmCharacter.MotionClips</c>——が
        ///   <c>MotionCategories.All</c> の順に連結する。ここではその連結済みの一覧を渡すだけ）。
        /// </summary>
        [Test]
        public void ConvertsMotionClipsToChoicesInCategoryAndFileOrder()
        {
            var choices = SettingsSchema.MotionPreviewChoices(new[] { Idle01, Idle02, Wave });

            Assert.That(choices.Count, Is.EqualTo(3));
            Assert.That(choices[0].Value, Is.EqualTo("idle/Hub_Idle01.vrma"));
            Assert.That(choices[0].Label, Is.EqualTo("idle/Hub_Idle01.vrma"));
            Assert.That(choices[1].Value, Is.EqualTo("idle/Hub_Idle02.vrma"));
            Assert.That(choices[2].Value, Is.EqualTo("happy/Wave.vrma"));
        }

        /// <summary>
        /// ★★ <c>null</c> を <c>null</c> のまま返すこと。「読み込み中」（一覧が無い）と
        ///   「読み込み済みだが1本も無い」を区別するための契約（→ <c>SettingsContext.MotionClips</c>）。
        /// </summary>
        [Test]
        public void MotionPreviewChoicesKeepsTheLoadingStateDistinctFromEmpty()
        {
            Assert.That(SettingsSchema.MotionPreviewChoices(null), Is.Null);
            Assert.That(SettingsSchema.MotionPreviewChoices(Array.Empty<MotionClip>()), Is.Empty);
        }

        [Test]
        public void DisablesMotionPreviewWhileTheManifestIsLoading()
        {
            var context = XrContext();
            context.MotionClips = null; // 読み込み中

            var choice = Find(SettingsSchema.BuildXr(context), SettingKeys.MotionPreview);
            var button = Find(SettingsSchema.BuildXr(context), SettingKeys.MotionPreviewPlay);

            Assert.That(choice.Enabled, Is.False);
            Assert.That(choice.Note, Does.Contain("読み込み中"));
            Assert.That(button.Enabled, Is.False);
        }

        [Test]
        public void DisablesMotionPreviewWhenThereAreNoClips()
        {
            var context = XrContext();
            context.MotionClips = Array.Empty<SettingChoice>();

            var choice = Find(SettingsSchema.BuildXr(context), SettingKeys.MotionPreview);
            var button = Find(SettingsSchema.BuildXr(context), SettingKeys.MotionPreviewPlay);

            Assert.That(choice.Enabled, Is.False);
            Assert.That(choice.Note, Does.Contain("animations"));
            Assert.That(button.Enabled, Is.False);
        }

        /// <summary>★ VrmMotionPlayer.Play は待機モーション OFF の間は常に拒否するので、押しても何も起きない</summary>
        [Test]
        public void DisablesMotionPreviewWhenIdleMotionIsOff()
        {
            var context = XrContext();
            context.MotionClips = SettingsSchema.MotionPreviewChoices(new[] { Idle01 });
            context.Settings = MascotSettings.Defaults.WithIdleMotion(false);

            var choice = Find(SettingsSchema.BuildXr(context), SettingKeys.MotionPreview);
            var button = Find(SettingsSchema.BuildXr(context), SettingKeys.MotionPreviewPlay);

            Assert.That(choice.Enabled, Is.False);
            Assert.That(choice.Note, Does.Contain("待機モーション"));
            Assert.That(button.Enabled, Is.False);
        }

        /// <summary>★ 選択済みの値が無ければ先頭を既定にする（→ ChoiceValuesExistInTheirChoices の不変条件）</summary>
        [Test]
        public void DefaultsMotionPreviewToTheFirstClip()
        {
            var context = XrContext();
            context.MotionClips = SettingsSchema.MotionPreviewChoices(new[] { Idle01, Idle02 });

            var choice = Find(SettingsSchema.BuildXr(context), SettingKeys.MotionPreview);

            Assert.That(choice.Value, Is.EqualTo("idle/Hub_Idle01.vrma"));
        }

        [Test]
        public void KeepsTheChosenMotionPreview()
        {
            var context = XrContext();
            context.MotionClips = SettingsSchema.MotionPreviewChoices(new[] { Idle01, Idle02 });
            context.MotionPreview = "idle/Hub_Idle02.vrma";

            var choice = Find(SettingsSchema.BuildXr(context), SettingKeys.MotionPreview);

            Assert.That(choice.Value, Is.EqualTo("idle/Hub_Idle02.vrma"));
        }

        // ── XR の設定パネル ─────────────────────────────

        private static SettingsContext XrContext()
        {
            return new SettingsContext
            {
                XrHeightChoices = SettingsMapping.XrHeightChoices(SettingsMapping.XrHeightSteps(160f), UiText.Ja),
                XrDimmingSupported = true,
                XrScreenAvailable = true,
                XrPlanesAvailable = true,
            };
        }

        /// <summary>本体とペアリングのサブページ（実行中を含む）。不変条件はどちらにも掛ける</summary>
        private static IEnumerable<IReadOnlyList<SettingSpec>> XrLayouts()
        {
            yield return SettingsSchema.BuildXr(XrContext());
            var pairing = XrContext();
            pairing.PairingOpen = true;
            yield return SettingsSchema.BuildXr(pairing);
            pairing.PairingRunning = true;
            yield return SettingsSchema.BuildXr(pairing);
        }

        [Test]
        public void XrPairingPageOffersPinKeyboardClaimAndBackInOrder()
        {
            var context = XrContext();
            context.PairingOpen = true;
            context.PairingPin = "0427";

            var items = SettingsSchema.BuildXr(context);

            Assert.That(items.Select(s => s.Key), Is.EqualTo(new[]
            {
                null,
                SettingKeys.PairingPin,
                SettingKeys.PairingKeyboard, SettingKeys.PairingClaim, SettingKeys.PairingBack,
            }));
            var pin = Find(items, SettingKeys.PairingPin);
            Assert.That(pin.Kind, Is.EqualTo(SettingKind.Pin));
            Assert.That(pin.Value, Is.EqualTo("0427"));
        }

        [Test]
        public void XrPairingPinIsDisabledWhileRunning()
        {
            var context = XrContext();
            context.PairingOpen = true;

            Assert.That(Find(SettingsSchema.BuildXr(context), SettingKeys.PairingPin).Enabled, Is.True);
            context.PairingRunning = true;
            Assert.That(Find(SettingsSchema.BuildXr(context), SettingKeys.PairingPin).Enabled, Is.False);
        }

        [TestCase("0427", 0, true, "1427")]
        [TestCase("9999", 2, true, "9909")]
        [TestCase("0000", 3, false, "0009")]
        [TestCase("0427", 1, false, "0327")]
        [TestCase(null, 1, true, "0100")]
        [TestCase("12", 3, true, "1201")]
        [TestCase("a1b2", 0, true, "1102")]
        [TestCase("0427", 4, true, "0427")]
        [TestCase("0427", -1, false, "0427")]
        [TestCase("ab", 9, true, "0000")]
        public void StepPinDigitWrapsAndNormalizes(string pin, int index, bool up, string expected)
        {
            Assert.That(SettingsSchema.StepPinDigit(pin, index, up), Is.EqualTo(expected));
        }

        [Test]
        public void XrPairingKeyboardIsDisabledWhileRunning()
        {
            var context = XrContext();
            context.PairingOpen = true;

            Assert.That(Find(SettingsSchema.BuildXr(context), SettingKeys.PairingKeyboard).Enabled, Is.True);
            context.PairingRunning = true;
            Assert.That(Find(SettingsSchema.BuildXr(context), SettingKeys.PairingKeyboard).Enabled, Is.False);
        }

        [TestCase("0427", "0427")]
        [TestCase(" 0 4 2 7 ", "0427")]
        [TestCase("042", null)]
        [TestCase("04271", null)]
        [TestCase("０４２７", null)]
        [TestCase(null, null)]
        public void ParseTypedPinKeepsOnlyExactlyFourAsciiDigits(string typed, string expected)
        {
            Assert.That(SettingsSchema.ParseTypedPin(typed), Is.EqualTo(expected));
        }

        /// <summary>★ note の有無が変わるとパネルが行を作り直して、押そうとした行がずれる</summary>
        [Test]
        public void XrPairingClaimIsDisabledWhileRunningAndKeepsItsNote()
        {
            var context = XrContext();
            context.PairingOpen = true;

            var idle = Find(SettingsSchema.BuildXr(context), SettingKeys.PairingClaim);
            context.PairingRunning = true;
            var running = Find(SettingsSchema.BuildXr(context), SettingKeys.PairingClaim);

            Assert.That(idle.Enabled, Is.True);
            Assert.That(idle.Note, Is.Not.Empty);
            Assert.That(running.Enabled, Is.False);
            Assert.That(running.Note, Is.Not.Empty);
        }

        [Test]
        public void XrMainPageOffersPairingBeforeReset()
        {
            var keys = SettingsSchema.BuildXr(XrContext()).Select(s => s.Key).ToList();

            Assert.That(keys.IndexOf(SettingKeys.PairingOpen), Is.LessThan(keys.IndexOf(SettingKeys.ResetPosition)));
            Assert.That(keys, Has.None.EqualTo(SettingKeys.PairingClaim));
        }

        [TestCase("0427", 2, "2")]
        [TestCase("12", 3, "0")]
        [TestCase("ab12", 0, "0")]
        [TestCase(null, 1, "0")]
        public void PinDigitAtFallsBackToZero(string pin, int index, string expected)
        {
            Assert.That(SettingsSchema.PinDigitAt(pin, index), Is.EqualTo(expected));
        }

        [Test]
        public void XrOffersOnlyTheListedKeysInOrder()
        {
            var keys = SettingsSchema.BuildXr(XrContext()).Select(s => s.Key).ToList();

            Assert.That(keys, Is.EqualTo(new[]
            {
                null, null, SettingKeys.Mute, SettingKeys.Volume,
                null, SettingKeys.XrHeight, SettingKeys.WidgetsOpen,
                null, SettingKeys.MotionPreview, SettingKeys.MotionPreviewPlay,
                SettingKeys.Walk, SettingKeys.CursorGaze, SettingKeys.Blink,
                null, SettingKeys.AssetSync, SettingKeys.AssetSyncNow,
                null, null, SettingKeys.ServerInfo, SettingKeys.ConnectionMode, SettingKeys.PairingOpen,
                null, SettingKeys.XrDimming, SettingKeys.XrShowPlanes,
                null, SettingKeys.ResetPosition, SettingKeys.ResetScreenPosition, SettingKeys.ResetAll,
                null, SettingKeys.Quit,
                null, SettingKeys.XrShareToggle, SettingKeys.XrScreenScale, SettingKeys.XrHandControl, SettingKeys.XrHostDim,
                null,
            }));
        }

        // ── 繋ぎ方 ───────────────────────────────

        private static SettingsContext ConnectionContext(string mode, string tailscaleUrl = "", string serverUrl = "")
        {
            var context = XrContext();
            context.Settings = MascotSettings.Defaults
                .WithMode(mode).WithTailscaleUrl(tailscaleUrl).WithServerUrl(serverUrl);
            return context;
        }

        /// <summary>★ 覚えていない間は選べない。選んでも繋ぎ先が無い</summary>
        [Test]
        public void TailscaleIsNotOfferedUntilItHasBeenRemembered()
        {
            var items = SettingsSchema.BuildXr(ConnectionContext("lan"));

            var choice = Find(items, SettingKeys.ConnectionMode);
            Assert.That(choice.Kind, Is.EqualTo(SettingKind.Choice));
            Assert.That(choice.Choices.Select(c => c.Value), Is.EqualTo(new[] { "lan", "custom" }));
            Assert.That(choice.Value, Is.EqualTo("lan"));
            Assert.That(choice.Note, Is.EqualTo(UiText.Ja.XrModeLanNoTailscaleNote));
        }

        [Test]
        public void TailscaleIsOfferedOnceRemembered()
        {
            var items = SettingsSchema.BuildXr(ConnectionContext("tailscale", "ws://100.101.102.103:8570"));

            var choice = Find(items, SettingKeys.ConnectionMode);
            Assert.That(choice.Choices.Select(c => c.Value), Is.EqualTo(new[] { "lan", "tailscale", "custom" }));
            Assert.That(choice.Value, Is.EqualTo("tailscale"));
            Assert.That(choice.Note, Is.EqualTo(UiText.Ja.XrModeTailscaleNote));
            Assert.That(Find(SettingsSchema.BuildXr(ConnectionContext("lan", "ws://100.101.102.103:8570")),
                SettingKeys.ConnectionMode).Note, Is.EqualTo(UiText.Ja.XrModeLanNote));
        }

        /// <summary>★ ファイルが tailscale でもアドレスが無ければ、選択中の値が選択肢の外に出ないよう lan として出す</summary>
        [Test]
        public void TailscaleWithoutAnAddressIsShownAsLan()
        {
            var choice = Find(SettingsSchema.BuildXr(ConnectionContext("tailscale")), SettingKeys.ConnectionMode);

            Assert.That(choice.Value, Is.EqualTo("lan"));
        }

        [Test]
        public void TheAddressRowAppearsOnlyForCustom()
        {
            Assert.That(Find(SettingsSchema.BuildXr(ConnectionContext("lan")), SettingKeys.ConnectionUrl), Is.Null);
            Assert.That(Find(SettingsSchema.BuildXr(ConnectionContext("tailscale", "ws://100.101.102.103:8570")),
                SettingKeys.ConnectionUrl), Is.Null);

            var unset = Find(SettingsSchema.BuildXr(ConnectionContext("custom")), SettingKeys.ConnectionUrl);
            Assert.That(unset.Kind, Is.EqualTo(SettingKind.Button));
            Assert.That(unset.Note, Is.EqualTo(UiText.Ja.XrConnectionUrlUnset));

            var set = Find(SettingsSchema.BuildXr(ConnectionContext("custom", serverUrl: "wss://mascot.example:443")),
                SettingKeys.ConnectionUrl);
            Assert.That(set.Note, Is.EqualTo("wss://mascot.example:443"));
        }

        /// <summary>★ ペアリングは始めた時点の繋ぎ方で送り先を決めるので、その間は替えさせない</summary>
        [Test]
        public void TheConnectionCannotChangeWhilePairing()
        {
            var context = ConnectionContext("custom");
            Assert.That(Find(SettingsSchema.BuildXr(context), SettingKeys.ConnectionMode).Enabled, Is.True);
            Assert.That(Find(SettingsSchema.BuildXr(context), SettingKeys.ConnectionUrl).Enabled, Is.True);

            context.PairingRunning = true;
            Assert.That(Find(SettingsSchema.BuildXr(context), SettingKeys.ConnectionMode).Enabled, Is.False);
            Assert.That(Find(SettingsSchema.BuildXr(context), SettingKeys.ConnectionUrl).Enabled, Is.False);
        }

        [Test]
        public void TheAddressRowSitsBetweenTheModeAndPairing()
        {
            var keys = SettingsSchema.BuildXr(ConnectionContext("custom")).Select(s => s.Key).ToList();

            Assert.That(keys.IndexOf(SettingKeys.ConnectionMode) + 1, Is.EqualTo(keys.IndexOf(SettingKeys.ConnectionUrl)));
            Assert.That(keys.IndexOf(SettingKeys.ConnectionUrl) + 1, Is.EqualTo(keys.IndexOf(SettingKeys.PairingOpen)));
        }

        /// <summary>★ note の有無が変わるとパネルが行を作り直す。どの状態でも出す</summary>
        [Test]
        public void ConnectionRowsAlwaysCarryANote()
        {
            foreach (var context in new[]
            {
                ConnectionContext("lan"), ConnectionContext("lan", "ws://100.101.102.103:8570"),
                ConnectionContext("tailscale", "ws://100.101.102.103:8570"),
                ConnectionContext("custom"), ConnectionContext("custom", serverUrl: "wss://a.example"),
            })
            {
                var items = SettingsSchema.BuildXr(context);
                Assert.That(Find(items, SettingKeys.ConnectionMode).Note, Is.Not.Empty);
                var url = Find(items, SettingKeys.ConnectionUrl);
                if (url != null) Assert.That(url.Note, Is.Not.Empty);
            }
        }

        /// <summary>★ 増えるのは最大 2 行。マスコットのタブ（行数が最多）より高くしない</summary>
        [Test]
        public void TheConnectionTabStaysShorterThanTheMascotTab()
        {
            var tabs = TabsOf(SettingsSchema.BuildXr(ConnectionContext("custom", "ws://100.101.102.103:8570")));

            Assert.That(tabs[1].Value.Count, Is.LessThanOrEqualTo(tabs[0].Value.Count));
        }

        /// <summary>タブごとの中身。次の Tab までの項目を、タブのラベルで引く。</summary>
        private static List<KeyValuePair<string, List<SettingSpec>>> TabsOf(IReadOnlyList<SettingSpec> items)
        {
            var tabs = new List<KeyValuePair<string, List<SettingSpec>>>();
            foreach (var spec in items)
            {
                if (spec.Kind == SettingKind.Tab) tabs.Add(new KeyValuePair<string, List<SettingSpec>>(spec.Label, new List<SettingSpec>()));
                else if (tabs.Count > 0) tabs[tabs.Count - 1].Value.Add(spec);
            }
            return tabs;
        }

        private static bool IsPressable(SettingSpec spec)
        {
            return spec.Kind == SettingKind.Bool || spec.Kind == SettingKind.Choice || spec.Kind == SettingKind.Slider
                || spec.Kind == SettingKind.Button || spec.Kind == SettingKind.Pin;
        }

        [Test]
        public void XrHasThreeTabsEachWithAPressableRow()
        {
            var tabs = TabsOf(SettingsSchema.BuildXr(XrContext()));

            Assert.That(tabs.Select(t => t.Key), Is.EqualTo(new[]
            {
                UiText.Ja.XrTabMascot, UiText.Ja.XrTabConnection, UiText.Ja.SectionScreenSharing,
            }));
            foreach (var tab in tabs) Assert.That(tab.Value.Any(IsPressable), Is.True, tab.Key);
        }

        [Test]
        public void XrHasTwoTabsWithoutTheScreenBoard()
        {
            var context = XrContext();
            context.XrScreenAvailable = false;

            var tabs = TabsOf(SettingsSchema.BuildXr(context));

            Assert.That(tabs.Count, Is.EqualTo(2));
            foreach (var tab in tabs) Assert.That(tab.Value.Any(IsPressable), Is.True, tab.Key);
        }

        [Test]
        public void XrPairingPageHasNoTabs()
        {
            var context = XrContext();
            context.PairingOpen = true;

            Assert.That(SettingsSchema.BuildXr(context).Any(s => s.Kind == SettingKind.Tab), Is.False);
        }

        [Test]
        public void XrVolumeAndScreenScaleDefaultsExistInTheirChoices()
        {
            var items = SettingsSchema.BuildXr(XrContext());

            foreach (var key in new[] { SettingKeys.Volume, SettingKeys.XrScreenScale })
            {
                var spec = Find(items, key);
                Assert.That(spec.Choices.Select(c => c.Value), Contains.Item(spec.Value), key);
            }
            Assert.That(Find(items, SettingKeys.Volume).Choices.Last().Label, Is.EqualTo("100%"));
            Assert.That(Find(items, SettingKeys.XrScreenScale).Choices.First().Label, Is.EqualTo("50%"));
        }

        [TestCase(0f)]
        [TestCase(0.3f)]
        [TestCase(0.7f)]
        [TestCase(1f)]
        public void XrVolumeValuesExistInTheirChoices(float volume)
        {
            var context = XrContext();
            context.Settings = MascotSettings.Defaults.WithVolume(volume);

            var spec = Find(SettingsSchema.BuildXr(context), SettingKeys.Volume);

            Assert.That(spec.Choices.Select(c => c.Value), Contains.Item(spec.Value));
        }

        [TestCase(0.5f)]
        [TestCase(1.25f)]
        [TestCase(2f)]
        public void XrScreenScaleValuesExistInTheirChoices(float scale)
        {
            var context = XrContext();
            context.Settings = MascotSettings.Defaults.WithXrScreenScale(scale);

            var spec = Find(SettingsSchema.BuildXr(context), SettingKeys.XrScreenScale);

            Assert.That(spec.Choices.Select(c => c.Value), Contains.Item(spec.Value));
        }

        [Test]
        public void XrServerInfoShowsTheAddressOrSearchingAndAlwaysHasANote()
        {
            var context = XrContext();

            var searching = Find(SettingsSchema.BuildXr(context), SettingKeys.ServerInfo);
            context.ServerAddress = "192.168.1.5:8570";
            context.ServerConnected = true;
            var connected = Find(SettingsSchema.BuildXr(context), SettingKeys.ServerInfo);

            Assert.That(searching.Kind, Is.EqualTo(SettingKind.Info));
            Assert.That(searching.Value, Is.EqualTo(UiText.Ja.XrServerSearching));
            Assert.That(searching.Note, Is.EqualTo(UiText.Ja.XrServerConnectingNote));
            Assert.That(connected.Value, Is.EqualTo("192.168.1.5:8570"));
            Assert.That(connected.Note, Is.EqualTo(UiText.Ja.XrServerConnectedNote));

            context.ServerConnected = false;
            context.ServerUnreachable = true;
            var unreachable = Find(SettingsSchema.BuildXr(context), SettingKeys.ServerInfo);
            Assert.That(unreachable.Note, Is.EqualTo(UiText.Ja.XrServerUnreachableNote));
        }

        /// <summary>読めない接続先は、探している最中と見分けがつくように出す</summary>
        [Test]
        public void XrServerInfoDoesNotLookSearchingWhenTheAddressIsUnreadable()
        {
            var context = XrContext();
            context.ServerAddress = "";

            var spec = Find(SettingsSchema.BuildXr(context), SettingKeys.ServerInfo);

            Assert.That(spec.Value, Is.Not.EqualTo(UiText.Ja.XrServerSearching).And.Not.Empty);
        }

        [Test]
        public void XrShareToggleFollowsTheLinkAndAlwaysHasANote()
        {
            var context = XrContext();

            var offline = Find(SettingsSchema.BuildXr(context), SettingKeys.XrShareToggle);
            context.ShareLink = ShareLink.Connected;
            var connected = Find(SettingsSchema.BuildXr(context), SettingKeys.XrShareToggle);
            context.ShareLink = ShareLink.Sharing;
            var sharing = Find(SettingsSchema.BuildXr(context), SettingKeys.XrShareToggle);

            Assert.That(offline.Enabled, Is.False);
            Assert.That(connected.Enabled, Is.True);
            Assert.That(connected.Label, Is.EqualTo(UiText.Ja.XrShareStart));
            Assert.That(sharing.Enabled, Is.True);
            Assert.That(sharing.Label, Is.EqualTo(UiText.Ja.XrShareStop));
            foreach (var spec in new[] { offline, connected, sharing }) Assert.That(spec.Note, Is.Not.Empty);
        }

        [Test]
        public void XrOmitsTheRoomSectionWhenItWouldBeEmpty()
        {
            var context = XrContext();
            context.XrDimmingSupported = false;
            context.XrPlanesAvailable = false;

            var labels = SettingsSchema.BuildXr(context).Where(s => s.Kind == SettingKind.Section).Select(s => s.Label);

            Assert.That(labels, Has.None.EqualTo(UiText.Ja.SectionRoom));
        }

        [Test]
        public void XrWidgetsPageListsEveryWidgetWithItsStateAndBack()
        {
            var context = XrContext();
            context.WidgetsOpen = true;
            context.Widgets = new[] { ("clock", "時計", true), ("chair", "椅子", false) };

            var items = SettingsSchema.BuildXr(context);

            Assert.That(items.Select(s => s.Key), Is.EqualTo(new[]
            {
                null, SettingKeys.WidgetPrefix + "clock", SettingKeys.WidgetPrefix + "chair", SettingKeys.WidgetsBack,
            }));
            Assert.That(items[1].Value, Is.EqualTo("true"));
            Assert.That(items[2].Value, Is.EqualTo("false"));
        }

        [Test]
        public void XrOmitsTheDimmingRowWhenUnsupported()
        {
            var context = XrContext();
            context.XrDimmingSupported = false;

            Assert.That(Find(SettingsSchema.BuildXr(context), SettingKeys.XrDimming), Is.Null);
            Assert.That(Find(SettingsSchema.BuildXr(new SettingsContext()), SettingKeys.XrDimming), Is.Null);
        }

        [Test]
        public void XrOffersTheDimmingRowWithoutTheScreenBoard()
        {
            var context = XrContext();
            context.XrScreenAvailable = false;

            Assert.That(Find(SettingsSchema.BuildXr(context), SettingKeys.XrDimming), Is.Not.Null);
        }

        [Test]
        public void XrOmitsTheShowPlanesRowWhenUnavailable()
        {
            var context = XrContext();
            context.XrPlanesAvailable = false;

            Assert.That(Find(SettingsSchema.BuildXr(context), SettingKeys.XrShowPlanes), Is.Null);
            Assert.That(Find(SettingsSchema.BuildXr(new SettingsContext()), SettingKeys.XrShowPlanes), Is.Null);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void XrHostDimRowFollowsTheHostValue(bool value)
        {
            var context = XrContext();
            context.XrHostDim = value;

            var row = Find(SettingsSchema.BuildXr(context), SettingKeys.XrHostDim);

            Assert.That(row.Enabled, Is.True);
            Assert.That(row.Value, Is.EqualTo(value ? "true" : "false"));
            Assert.That(row.Note, Is.Not.Empty);
        }

        [Test]
        public void XrHostDimRowIsDisabledWithTheOfflineNoteUntilTheHostReports()
        {
            var row = Find(SettingsSchema.BuildXr(XrContext()), SettingKeys.XrHostDim);

            Assert.That(row.Enabled, Is.False);
            Assert.That(row.Note, Is.EqualTo(UiText.Ja.XrHostDimOfflineNote));
        }

        [Test]
        public void XrOmitsTheHostDimRowWithoutTheScreenBoard()
        {
            var context = XrContext();
            context.XrScreenAvailable = false;
            context.XrHostDim = true;

            Assert.That(Find(SettingsSchema.BuildXr(context), SettingKeys.XrHostDim), Is.Null);
        }

        [Test]
        public void XrOmitsTheHandControlRowWithoutTheScreenBoard()
        {
            var context = XrContext();
            context.XrScreenAvailable = false;

            Assert.That(Find(SettingsSchema.BuildXr(context), SettingKeys.XrHandControl), Is.Null);
        }

        [TestCase(0f)]
        [TestCase(0.25f)]
        [TestCase(0.5f)]
        [TestCase(0.75f)]
        [TestCase(1f)]
        public void XrDimmingValuesExistInTheirChoices(float level)
        {
            var context = XrContext();
            context.Settings = MascotSettings.Defaults.WithXrDimming(level);

            var spec = Find(SettingsSchema.BuildXr(context), SettingKeys.XrDimming);

            Assert.That(spec.Choices.Select(c => c.Value), Contains.Item(spec.Value));
            Assert.That(spec.Value, Is.EqualTo(SettingsMapping.Format(level)));
        }

        [Test]
        public void XrReflectsTheWalkSetting()
        {
            var context = XrContext();
            context.Settings = MascotSettings.Defaults.WithWalk(false);

            var spec = Find(SettingsSchema.BuildXr(context), SettingKeys.Walk);

            Assert.That(spec.Kind, Is.EqualTo(SettingKind.Bool));
            Assert.That(spec.Value, Is.EqualTo("false"));
            Assert.That(spec.Label, Is.EqualTo("歩く"));
        }

        [Test]
        public void XrHeightIsDisabledUntilTheModelIsLoaded()
        {
            var context = XrContext();
            context.XrHeightChoices = null;

            var spec = Find(SettingsSchema.BuildXr(context), SettingKeys.XrHeight);

            Assert.That(spec.Enabled, Is.False);
            Assert.That(spec.Note, Does.Contain("読み込んでいます"));
            Assert.That(spec.Choices, Is.Empty);
        }

        /// <summary>★ 値は現在の cm を段に寄せたもの（→ SettingsMapping.NearestXrHeight）</summary>
        [Test]
        public void XrHeightSnapsTheCurrentValueToTheNearestStep()
        {
            var context = XrContext();
            context.Settings = MascotSettings.Defaults.WithXrHeight(33f); // 15/25/40/60/100/160 の 40 に寄る

            var spec = Find(SettingsSchema.BuildXr(context), SettingKeys.XrHeight);

            Assert.That(spec.Enabled, Is.True);
            Assert.That(spec.Value, Is.EqualTo("40"));
            Assert.That(spec.Choices.Select(c => c.Value), Contains.Item(spec.Value));
        }

        [Test]
        public void XrAssetSyncReflectsWhetherSyncIsOff()
        {
            var on = XrContext();
            on.Settings = MascotSettings.Defaults.WithAssetSync(SettingsMapping.AssetSyncAuto);
            Assert.That(Find(SettingsSchema.BuildXr(on), SettingKeys.AssetSync).Value, Is.EqualTo("true"));

            var off = XrContext();
            off.Settings = MascotSettings.Defaults.WithAssetSync(SettingsMapping.AssetSyncOff);
            Assert.That(Find(SettingsSchema.BuildXr(off), SettingKeys.AssetSync).Value, Is.EqualTo("false"));
        }

        [Test]
        public void XrAssetSyncNoteSaysItAppliesOnTheNextLaunch()
        {
            var spec = Find(SettingsSchema.BuildXr(XrContext()), SettingKeys.AssetSync);
            Assert.That(spec.Note, Does.Contain("次回の起動"));
        }

        [Test]
        public void XrAssetSyncNowIsDisabledWithANoteWhenSyncIsOff()
        {
            var c = XrContext();
            c.Settings = MascotSettings.Defaults.WithAssetSync(SettingsMapping.AssetSyncOff);

            var spec = Find(SettingsSchema.BuildXr(c), SettingKeys.AssetSyncNow);
            Assert.That(spec.Enabled, Is.False);
            Assert.That(spec.Note, Is.Not.Empty);
        }

        [Test]
        public void XrAssetSyncNowIsDisabledWhileSyncing()
        {
            var c = XrContext();
            c.Settings = MascotSettings.Defaults.WithAssetSync(SettingsMapping.AssetSyncAuto);
            c.AssetSyncRunning = true;

            var spec = Find(SettingsSchema.BuildXr(c), SettingKeys.AssetSyncNow);
            Assert.That(spec.Enabled, Is.False);
            Assert.That(spec.Note, Does.Contain("同期しています"));
        }

        [Test]
        public void XrAssetSyncNowIsEnabledWhenSyncIsOnAndIdle()
        {
            var c = XrContext();
            c.Settings = MascotSettings.Defaults.WithAssetSync(SettingsMapping.AssetSyncAuto);

            var spec = Find(SettingsSchema.BuildXr(c), SettingKeys.AssetSyncNow);
            Assert.That(spec.Enabled, Is.True);
            Assert.That(spec.Note, Is.Not.Empty);
        }

        [Test]
        public void XrAssetSyncNowKeepsShowingSyncingWhenSyncIsTurnedOffMidway()
        {
            var c = XrContext();
            c.Settings = MascotSettings.Defaults.WithAssetSync(SettingsMapping.AssetSyncOff);
            c.AssetSyncRunning = true;

            var spec = Find(SettingsSchema.BuildXr(c), SettingKeys.AssetSyncNow);
            Assert.That(spec.Enabled, Is.False);
            Assert.That(spec.Note, Does.Contain("同期しています"));
        }

        /// <summary>★ note の有無が変わるとパネルが作り直されるため、どの状態でも note を出す</summary>
        [Test]
        public void XrAssetSyncNowAlwaysHasANote()
        {
            foreach (var (mode, running) in new[]
            {
                (SettingsMapping.AssetSyncAuto, false),
                (SettingsMapping.AssetSyncAuto, true),
                (SettingsMapping.AssetSyncOff, false),
            })
            {
                var c = XrContext();
                c.Settings = MascotSettings.Defaults.WithAssetSync(mode);
                c.AssetSyncRunning = running;

                var spec = Find(SettingsSchema.BuildXr(c), SettingKeys.AssetSyncNow);
                Assert.That(spec.Note, Is.Not.Empty, $"mode={mode} running={running}");
            }
        }

        /// <summary>★ ラベルは aim レイ向けの言い回しに変わるが、キーは共通</summary>
        [Test]
        public void XrCursorGazeUsesTheAimRayWording()
        {
            var spec = Find(SettingsSchema.BuildXr(XrContext()), SettingKeys.CursorGaze);
            Assert.That(spec.Label, Is.EqualTo("指している先を目で追う"));
        }

        [Test]
        public void XrResetPositionDoesNotMentionTheSize()
        {
            var spec = Find(SettingsSchema.BuildXr(XrContext()), SettingKeys.ResetPosition);
            Assert.That(spec.Label, Is.EqualTo("キャラクターの位置をリセット"));
        }

        [Test]
        public void XrResetScreenPositionHasItsOwnRow()
        {
            var spec = Find(SettingsSchema.BuildXr(XrContext()), SettingKeys.ResetScreenPosition);
            Assert.That(spec.Label, Is.EqualTo("画面の位置をリセット"));
        }

        /// <summary>★ モデルファイルは消さない。note で接続先が残ることだけ伝える</summary>
        [Test]
        public void XrResetAllKeepsTheConnectionNote()
        {
            var spec = Find(SettingsSchema.BuildXr(XrContext()), SettingKeys.ResetAll);
            Assert.That(spec.Note, Does.Contain("接続先"));
        }

        /// <summary>★ 「モーションを確認」の enabled は一覧の読み込み状態に従う</summary>
        [Test]
        public void DisablesMotionPreviewWhileTheManifestIsLoadingOnXr()
        {
            var context = XrContext();
            context.MotionClips = null; // 読み込み中

            var choice = Find(SettingsSchema.BuildXr(context), SettingKeys.MotionPreview);
            var button = Find(SettingsSchema.BuildXr(context), SettingKeys.MotionPreviewPlay);

            Assert.That(choice.Enabled, Is.False);
            Assert.That(choice.Note, Does.Contain("読み込み中"));
            Assert.That(button.Enabled, Is.False);
        }

        /// <summary>★ 見出し「モーション」の直下に置くので、ラベルが無くても何の行か分かる</summary>
        [Test]
        public void XrMotionPreviewHasNoLabel()
        {
            var spec = Find(SettingsSchema.BuildXr(XrContext()), SettingKeys.MotionPreview);
            Assert.That(spec.Label, Is.Empty);
        }

        /// <summary>段のある値はスライダーで出し、選べるスライダーは段を 2 つ以上持つ</summary>
        [Test]
        public void XrSteppedValuesAreSlidersWithSteps()
        {
            var sliders = XrLayouts().SelectMany(l => l).Where(s => s.Kind == SettingKind.Slider).ToList();
            Assert.That(sliders.Select(s => s.Key), Does.Contain(SettingKeys.Volume));
            Assert.That(sliders.Select(s => s.Key), Does.Contain(SettingKeys.XrHeight));
            Assert.That(sliders.Select(s => s.Key), Does.Contain(SettingKeys.XrScreenScale));
            foreach (var spec in sliders.Where(s => s.Enabled)) Assert.That(spec.Choices.Count, Is.GreaterThan(1), spec.Key);
        }

        [Test]
        public void XrChoiceValuesExistInTheirChoices()
        {
            var context = XrContext();
            context.Settings = MascotSettings.Defaults.WithXrHeight(999f); // 実寸へクランプされる側

            foreach (var spec in SettingsSchema.BuildXr(context).Where(s => s.Kind == SettingKind.Choice || s.Kind == SettingKind.Slider))
            {
                if (spec.Choices.Count == 0) continue;
                Assert.That(spec.Choices.Select(c => c.Value), Contains.Item(spec.Value), spec.Key);
            }
        }

        /// <summary>
        /// <c>MotionPlayResult</c> の6分岐すべてに文言が割り当たっていること
        /// （<c>VrmMotionPlayer.Play</c> の拒否条件と1対1）。
        /// </summary>
        [Test]
        public void MotionPlayNoticeCoversAllSixResults()
        {
            Assert.That(SettingsSchema.MotionPlayNotice(MotionPlayResult.Started, "happy/a.vrma", UiText.Ja),
                Is.EqualTo("happy/a.vrma を再生します"));
            Assert.That(SettingsSchema.MotionPlayNotice(MotionPlayResult.Busy, "happy/a.vrma", UiText.Ja),
                Is.EqualTo("再生中です。終わってからもう一度押してください"));
            Assert.That(SettingsSchema.MotionPlayNotice(MotionPlayResult.IdleNotLoaded, "happy/a.vrma", UiText.Ja),
                Is.EqualTo("待機モーションの VRMA が読めていないので再生できません"));
            Assert.That(SettingsSchema.MotionPlayNotice(MotionPlayResult.IdleDisabled, "happy/a.vrma", UiText.Ja),
                Is.EqualTo("待機モーションが OFF です"));
            Assert.That(SettingsSchema.MotionPlayNotice(MotionPlayResult.NotLoaded, "happy/a.vrma", UiText.Ja),
                Is.EqualTo("このモーションは読み込めていません"));
            Assert.That(SettingsSchema.MotionPlayNotice(MotionPlayResult.Disposed, "happy/a.vrma", UiText.Ja),
                Is.EqualTo("キャラクターが無効です"));
        }
    }
}
