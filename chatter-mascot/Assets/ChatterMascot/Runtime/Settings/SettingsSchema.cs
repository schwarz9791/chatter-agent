using System;
using System.Collections.Generic;
using ChatterMascot.Ui;
using ChatterMascot.Vrm;
using ChatterMascot.Xr;

namespace ChatterMascot.Settings
{
    /// <summary>
    /// 設定項目のキー。XR の設定パネルが項目を取り違えないための語彙。
    /// </summary>
    public static class SettingKeys
    {
        /// <summary>XR の設定パネルだけに出す</summary>
        public const string Mute = "mute";

        /// <summary>音量（0〜1）。XR の設定パネルではスライダーで出す</summary>
        public const string Volume = "volume";

        /// <summary>接続先の表示。値は持たない（表示だけ）。XR の設定パネルだけに出す</summary>
        public const string ServerInfo = "serverInfo";

        /// <summary>繋ぎ方（<see cref="MascotSettings.Mode"/>）。XR の設定パネルだけに出す</summary>
        public const string ConnectionMode = "connectionMode";

        /// <summary>
        /// 「指定」する接続先をキーボードで入れる。繋ぎ方が <c>custom</c> のときだけ出す。
        /// XR の設定パネルだけに出す。
        /// </summary>
        public const string ConnectionUrl = "connectionUrl";

        /// <summary>共有の開始・停止。押した瞬間だけ意味を持つ。XR の設定パネルだけに出す</summary>
        public const string XrShareToggle = "xrShareToggle";

        /// <summary>Mac の画面の板の表示倍率。XR の設定パネルだけに出す</summary>
        public const string XrScreenScale = "xrScreenScale";

        /// <summary>XR の「大きさ」（cm）</summary>
        public const string XrHeight = "xrHeight";

        /// <summary>
        /// モデルとモーションをサーバーから受け取るか（→ <see cref="MascotSettings.AssetSync"/>）。
        /// XR の設定パネルだけに出す。
        /// </summary>
        public const string AssetSync = "assetSync";

        /// <summary>今すぐ同期する。XR の設定パネルだけに出す。押した瞬間だけ意味を持つ（値は持たない）。</summary>
        public const string AssetSyncNow = "assetSyncNow";

        /// <summary>
        /// 「モーションを確認」の選択中の1本。<b>保存しない</b>
        /// （→ <see cref="SettingsContext.MotionPreview"/> の doc）。
        /// </summary>
        public const string MotionPreview = "motionPreview";

        /// <summary>「モーションを確認」の「再生」ボタン。押した瞬間だけ意味を持つ</summary>
        public const string MotionPreviewPlay = "motionPreviewPlay";

        public const string CursorGaze = "cursorGaze";
        public const string Blink = "blink";

        /// <summary>XR で歩行範囲の円を出し、指した先へ歩かせるか。XR の設定パネルだけに出す</summary>
        public const string Walk = "walk";

        /// <summary>部屋の減光。XR の設定パネルだけに出す</summary>
        public const string XrDimming = "xrDimming";

        /// <summary>検知した平面を矩形で描くか。XR の設定パネルだけに出す</summary>
        public const string XrShowPlanes = "xrShowPlanes";

        /// <summary>手で Mac の画面を操作するか。XR の設定パネルだけに出す</summary>
        public const string XrHandControl = "xrHandControl";

        /// <summary>ホストの画面を暗くするか。値はホストが持つ。XR の設定パネルだけに出す</summary>
        public const string XrHostDim = "xrHostDim";

        /// <summary>ペアリングのサブページを開く／閉じる。XR の設定パネルだけに出す</summary>
        public const string PairingOpen = "pairingOpen";
        public const string PairingBack = "pairingBack";

        /// <summary>4 桁のダイヤル。値は 4 桁の数字の文字列</summary>
        public const string PairingPin = "pairingPin";

        /// <summary>端末のキーボードで PIN を入れる。入力が済むと、そのままペアリングへ進む</summary>
        public const string PairingKeyboard = "pairingKeyboard";

        /// <summary>PIN を送って繋ぎ直す。押した瞬間だけ意味を持つ</summary>
        public const string PairingClaim = "pairingClaim";

        /// <summary>ウィジェットの一覧のサブページを開く／閉じる。XR の設定パネルだけに出す</summary>
        public const string WidgetsOpen = "widgetsOpen";
        public const string WidgetsBack = "widgetsBack";

        /// <summary>一覧の行。後ろにウィジェットの id が付く</summary>
        public const string WidgetPrefix = "widget:";

        public const string ResetPosition = "resetPosition";
        public const string ResetScreenPosition = "resetScreenPosition";
        public const string ResetAll = "resetAll";
        public const string Quit = "quit";
    }

    /// <summary>
    /// XR の設定パネルの<b>並び順を持つ唯一の場所</b>。
    ///
    /// ★★ <b>「押しても何も起きない項目」を出さないこと。</b> グレーアウトで出す案も採らない ——
    ///   「今はできない」と「壊れている」がユーザーから区別できない。実装が無いものは
    ///   <b>項目ごと出さず、ここにコメントで場所だけ確保する</b>。
    /// </summary>
    public static class SettingsSchema
    {
        /// <summary>
        /// XR の設定パネル（<c>Xr/XrSettingsPanel</c>）向けの並び。
        ///
        /// ★ <b>ここに出さないもの</b>: 待機モーションの ON/OFF・フレームレート・
        ///   音声系（ミュートと音量を除く）・AI要約・感情判定・終了。手のひらメニュー／歯車から開く前提で、
        ///   項目を絞る。
        /// ★ <b>ミュートと音量は出す。</b> XR にはパネル以外に声だけを消す手段が無く、端末の音量は
        ///   ほかのアプリと共有なので、声の大きさだけを合わせるにはパネルで変えるしかない。
        /// ★ <b>3 つのタブ</b>（マスコット／接続・環境／画面共有）。画面共有は
        ///   <see cref="SettingsContext.XrScreenAvailable"/> のときだけ。
        /// </summary>
        public static IReadOnlyList<SettingSpec> BuildXr(SettingsContext context)
        {
            var c = context ?? new SettingsContext();
            if (c.PairingOpen) return BuildXrPairing(c);
            if (c.WidgetsOpen) return BuildXrWidgets(c);

            var settings = c.Settings;
            var text = c.Text;
            var items = new List<SettingSpec>();

            // ★ パネルは高さの上限で全体を縮めるので、1 画面に載せる行数を絞るためにタブで分ける。
            //   どのタブにも押せる行を置く（Info だけのタブを作らない）。

            // ── マスコット ───────────────────────────────────
            items.Add(SettingSpec.Tab(text.XrTabMascot));
            items.Add(SettingSpec.Section(text.SectionAudio));
            items.Add(SettingSpec.Bool(SettingKeys.Mute, text.Mute, settings.Muted));
            items.Add(SettingSpec.Slider(
                SettingKeys.Volume, text.Volume,
                SettingsMapping.Format(SettingsMapping.RoundToStep(settings.Volume, SettingsMapping.VolumeStep)),
                SettingsMapping.VolumeChoices()));

            // ★ 「大きさ」だけでは何の大きさか読めないので、見出しで対象を示す
            items.Add(SettingSpec.Section(text.SectionModel));
            items.Add(BuildXrHeightSlider(c, settings));
            // ★ 手の追跡が無くても一覧を開けるように、手のひらのボタンと別に置く。
            //   接続・環境のタブはパネルの高さを決めるので、そちらには足さない
            items.Add(SettingSpec.Button(SettingKeys.WidgetsOpen, text.XrWidgetsOpen));

            items.Add(SettingSpec.Section(text.SectionMotion));
            AddMotionPreview(items, c, settings);
            items.Add(SettingSpec.Bool(SettingKeys.Walk, text.XrWalk, settings.Walk));
            items.Add(SettingSpec.Bool(SettingKeys.CursorGaze, text.XrCursorGaze, settings.CursorGaze));
            items.Add(SettingSpec.Bool(SettingKeys.Blink, text.Blink, settings.Blink));

            items.Add(SettingSpec.Section(text.SectionSync));
            var syncOn = settings.AssetSync != SettingsMapping.AssetSyncOff;
            items.Add(SettingSpec.Bool(
                SettingKeys.AssetSync, text.XrSyncAssets,
                syncOn,
                note: text.AppliesFromNextLaunch));
            // ★ note はどの状態でも出す。有無が変わると XrSettingsPanel.Signature が変わってパネルが
            //   行を作り直し、押そうとした行がずれる。
            items.Add(SettingSpec.Button(
                SettingKeys.AssetSyncNow, text.XrSyncNow,
                enabled: syncOn && !c.AssetSyncRunning,
                note: c.AssetSyncRunning ? text.XrSyncing : !syncOn ? text.XrSyncOffNote : text.XrSyncNowNote));

            // ── 接続・環境 ───────────────────────────────────
            items.Add(SettingSpec.Tab(text.XrTabConnection));
            items.Add(SettingSpec.Section(text.SectionPairing));
            // ★ note は接続の状態によらず常に出す（有無が変わるとパネルが行を作り直す）。
            //   トークンは表示しない。
            items.Add(SettingSpec.Info(
                SettingKeys.ServerInfo, text.XrServerAddress,
                // ★ 読めない接続先を「探しています…」と出さない（探していないのに探しているように見える）
                c.ServerAddress == null ? text.XrServerSearching : c.ServerAddress.Length > 0 ? c.ServerAddress : "—",
                note: c.ServerConnected ? text.XrServerConnectedNote
                    : c.ServerUnreachable ? text.XrServerUnreachableNote : text.XrServerConnectingNote));
            AddConnectionMode(items, c, settings);
            // ★ PIN の入力の行はここに直に足さない。1 タブに載せる行が増えると文字が小さくなるので、
            //   入力はサブページに逃がす
            items.Add(SettingSpec.Button(SettingKeys.PairingOpen, text.XrPairOpen));

            // ★ 中身の無い見出しを出さない
            if (c.XrDimmingSupported || c.XrPlanesAvailable) items.Add(SettingSpec.Section(text.SectionRoom));
            if (c.XrDimmingSupported)
            {
                items.Add(SettingSpec.Slider(
                    SettingKeys.XrDimming, text.XrDimming,
                    SettingsMapping.Format(settings.XrDimming), SettingsMapping.XrDimmingChoices(),
                    note: text.XrDimmingNote));
            }
            if (c.XrPlanesAvailable) items.Add(SettingSpec.Bool(SettingKeys.XrShowPlanes, text.XrShowPlanes, settings.XrShowPlanes));

            items.Add(SettingSpec.Section(text.SectionReset));
            items.Add(SettingSpec.Button(SettingKeys.ResetPosition, text.XrResetPosition));
            // ★ 板が出ていなくても行は出す。有無が変わるとパネルが行を作り直してずれる
            items.Add(SettingSpec.Button(SettingKeys.ResetScreenPosition, text.XrResetScreenPosition));
            // ★ モデルファイルは消さない。
            //   同期して取ってきたものを次の起動でまた取りに行けばよいので、消す必要が無い
            items.Add(SettingSpec.Button(
                SettingKeys.ResetAll, text.XrResetAll, note: text.XrResetAllNote));
            // ★ OS の閉じる操作がたどりにくいので置く。手のひらには置かない（触れただけで落ちうる）
            items.Add(SettingSpec.Section(text.SectionApp));
            items.Add(SettingSpec.Button(SettingKeys.Quit, text.XrQuit, note: text.XrQuitNote));

            // ── 画面共有 ─────────────────────────────────────
            if (c.XrScreenAvailable)
            {
                items.Add(SettingSpec.Tab(text.SectionScreenSharing));
                // ★ note はどの状態でも出す（有無が変わるとパネルが行を作り直す）。
                //   繋がっていなくても行は消さず、理由を note に書く
                items.Add(SettingSpec.Button(
                    SettingKeys.XrShareToggle,
                    c.ShareLink == ShareLink.Sharing ? text.XrShareStop : text.XrShareStart,
                    enabled: c.ShareLink != ShareLink.Disconnected,
                    note: c.ShareLink == ShareLink.Sharing ? text.XrShareStopNote
                        : c.ShareLink == ShareLink.Connected ? text.XrShareStartNote
                        : text.XrShareOfflineNote));
                items.Add(SettingSpec.Slider(
                    SettingKeys.XrScreenScale, text.XrScreenScale,
                    SettingsMapping.Format(SettingsMapping.RoundToStep(settings.XrScreenScale, SettingsMapping.XrScreenScaleStep)),
                    SettingsMapping.XrScreenScaleChoices()));
                items.Add(SettingSpec.Bool(SettingKeys.XrHandControl, text.XrHandControl, settings.XrHandControl));
                // ★ note はどの状態でも出す。有無が変わると XrSettingsPanel.Signature が変わってパネルが行を作り直す。
                items.Add(SettingSpec.Bool(
                    SettingKeys.XrHostDim, text.XrHostDim, c.XrHostDim ?? false,
                    enabled: c.XrHostDim.HasValue,
                    note: c.XrHostDim.HasValue ? text.XrHostDimNote : text.XrHostDimOfflineNote));
            }

            // ★ 報告がどのビルドのものかを、どのタブを開いていても確かめられるようにする
            items.Add(SettingSpec.Footer(text.XrVersion(c.AppVersion)));

            return items;
        }

        /// <summary>
        /// 繋ぎ方の Choice と、<c>custom</c> のときだけ出す接続先の入力ボタン（→ <see cref="BuildXr"/>）。
        ///
        /// ★ <b>覚えた Tailscale のアドレスが無い間は <c>tailscale</c> を選択肢に入れない</b>。
        ///   選んでも繋ぎ先が無く、<c>lan</c> と同じに動くだけになる。
        ///   ファイルに <c>tailscale</c> と書かれていても、アドレスが無ければ <c>lan</c> として出す
        ///   （選択中の値は選択肢の中にあること）。
        /// ★ <b>note は常に出す。</b> 有無が変わると <c>XrSettingsPanel.Signature</c> が変わってパネルが
        ///   行を作り直し、押そうとした行がずれる。
        /// </summary>
        private static void AddConnectionMode(List<SettingSpec> items, SettingsContext c, MascotSettings settings)
        {
            var text = c.Text;
            var hasTailscale = !string.IsNullOrEmpty(settings.TailscaleUrl);
            var mode = settings.Mode;
            if (!SettingsMapping.IsKnownMode(mode) || (mode == SettingsMapping.ModeTailscale && !hasTailscale))
            {
                mode = SettingsMapping.ModeLan;
            }

            var choices = new List<SettingChoice>
            {
                new SettingChoice(SettingsMapping.ModeLan, text.XrModeLan),
            };
            if (hasTailscale) choices.Add(new SettingChoice(SettingsMapping.ModeTailscale, text.XrModeTailscale));
            choices.Add(new SettingChoice(SettingsMapping.ModeCustom, text.XrModeCustom));

            string note;
            switch (mode)
            {
                case SettingsMapping.ModeTailscale: note = text.XrModeTailscaleNote; break;
                case SettingsMapping.ModeCustom: note = text.XrModeCustomNote; break;
                default: note = hasTailscale ? text.XrModeLanNote : text.XrModeLanNoTailscaleNote; break;
            }
            // ★ ペアリングの間は替えさせない。ペアリングは始めた時点の繋ぎ方で送り先を決め、終わると
            //   そこへ繋ぎ直すので、途中で替えると設定と実際の接続先が食い違う
            items.Add(SettingSpec.Choice(
                SettingKeys.ConnectionMode, text.XrConnectionMode, mode, choices,
                enabled: !c.PairingRunning, note: note));

            if (mode != SettingsMapping.ModeCustom) return;
            items.Add(SettingSpec.Button(
                SettingKeys.ConnectionUrl, text.XrConnectionUrl,
                enabled: !c.PairingRunning,
                note: string.IsNullOrEmpty(settings.ServerUrl) ? text.XrConnectionUrlUnset : settings.ServerUrl));
        }

        /// <summary>
        /// ペアリングのサブページ。<see cref="SettingsContext.PairingOpen"/> のときの並び。
        ///
        /// ★ <b>ボタンの note は常に出す。</b> 有無が変わると <c>XrSettingsPanel.Signature</c> が変わって
        ///   行を作り直し、押そうとした行がずれる（→ <see cref="BuildXr"/> の同期ボタン）。
        ///   結果の通知は呼び出し側が note を上書きする。
        /// </summary>
        private static IReadOnlyList<SettingSpec> BuildXrPairing(SettingsContext c)
        {
            var text = c.Text;
            var items = new List<SettingSpec>();

            items.Add(SettingSpec.Section(text.SectionPairing));
            items.Add(SettingSpec.Pin(SettingKeys.PairingPin, text.XrPairingPin, NormalizePin(c.PairingPin), enabled: !c.PairingRunning));
            items.Add(SettingSpec.Button(SettingKeys.PairingKeyboard, text.XrPairKeyboard, enabled: !c.PairingRunning));
            items.Add(SettingSpec.Button(
                SettingKeys.PairingClaim, text.XrPair,
                enabled: !c.PairingRunning,
                note: c.PairingRunning ? text.XrPairing : text.XrPairNote));
            items.Add(SettingSpec.Button(SettingKeys.PairingBack, text.XrBack));
            return items;
        }

        /// <summary>ウィジェットの一覧のサブページ。<see cref="SettingsContext.WidgetsOpen"/> のときの並び。</summary>
        private static IReadOnlyList<SettingSpec> BuildXrWidgets(SettingsContext c)
        {
            var text = c.Text;
            var items = new List<SettingSpec>();

            items.Add(SettingSpec.Section(text.SectionWidgets));
            foreach (var widget in c.Widgets)
            {
                items.Add(SettingSpec.Bool(SettingKeys.WidgetPrefix + widget.Id, widget.Name, widget.Placed));
            }
            items.Add(SettingSpec.Button(SettingKeys.WidgetsBack, text.XrBack));
            return items;
        }

        /// <summary>
        /// キーボードの入力から PIN を取り出す。数字（半角）以外は捨て、ちょうど 4 桁でなければ <c>null</c>。
        /// </summary>
        public static string ParseTypedPin(string typed)
        {
            if (typed == null) return null;
            var digits = new System.Text.StringBuilder(4);
            foreach (var ch in typed)
            {
                if (ch >= '0' && ch <= '9') digits.Append(ch);
            }
            return digits.Length == 4 ? digits.ToString() : null;
        }

        /// <summary>
        /// <paramref name="pin"/> の <paramref name="index"/> 桁目。数字でなければ "0"。
        /// ★ 壊れた値を 4 桁の数字へ整える土台（→ <see cref="NormalizePin"/>）。
        /// </summary>
        public static string PinDigitAt(string pin, int index)
        {
            if (pin == null || index >= pin.Length) return "0";
            var ch = pin[index];
            return ch >= '0' && ch <= '9' ? ch.ToString() : "0";
        }

        public const int PinLength = 4;

        /// <summary><see cref="PinDigitAt"/> と同じ規則で、ちょうど 4 桁の数字に整える。</summary>
        public static string NormalizePin(string pin)
        {
            var digits = new char[PinLength];
            for (var i = 0; i < PinLength; i++) digits[i] = PinDigitAt(pin, i)[0];
            return new string(digits);
        }

        /// <summary>
        /// <paramref name="index"/> 桁目を ±1（0〜9 を巡回）した 4 桁の PIN。範囲外の桁は整えただけで返す。
        /// </summary>
        public static string StepPinDigit(string pin, int index, bool up)
        {
            var digits = NormalizePin(pin).ToCharArray();
            if (index < 0 || index >= PinLength) return new string(digits);

            var next = (digits[index] - '0' + (up ? 1 : 9)) % 10;
            digits[index] = (char)('0' + next);
            return new string(digits);
        }

        /// <summary>
        /// 「大きさ」の行。<see cref="SettingsContext.XrHeightChoices"/> が <c>null</c>
        /// （モデルの実寸がまだ分からない）間は選べない——段を実寸から作る
        /// <see cref="SettingsMapping.XrHeightSteps"/> はモデルを読み込んでからでないと呼べない。
        /// </summary>
        private static SettingSpec BuildXrHeightSlider(SettingsContext c, MascotSettings settings)
        {
            var choices = c.XrHeightChoices;
            if (choices == null)
            {
                return SettingSpec.Slider(
                    SettingKeys.XrHeight, c.Text.Size, "", null,
                    enabled: false, note: c.Text.XrLoadingModel);
            }

            return SettingSpec.Slider(
                SettingKeys.XrHeight, c.Text.Size, SnappedXrHeightValue(choices, settings.XrHeight), choices);
        }

        /// <summary>
        /// 現在の cm（<see cref="MascotSettings.XrHeight"/>）に一番近い選択肢の <c>Value</c>。
        ///
        /// ★ <see cref="SettingsMapping.NearestXrHeight"/> が返す <c>float</c> をそのまま
        ///   フォーマットし直すのではなく、<paramref name="choices"/> 側の文字列を返すこと——
        ///   <c>ChoiceValuesExistInTheirChoices</c> が守る不変条件（選択中の値は選択肢の中に
        ///   あること）を、書式の丸め誤差に左右されずに満たすため。
        /// </summary>
        private static string SnappedXrHeightValue(IReadOnlyList<SettingChoice> choices, float currentCm)
        {
            if (choices.Count == 0) return "";

            var steps = new float[choices.Count];
            for (var i = 0; i < steps.Length; i++) steps[i] = SettingsMapping.Parse(choices[i].Value, 0f);

            var nearest = SettingsMapping.NearestXrHeight(currentCm, steps);
            for (var i = 0; i < steps.Length; i++)
            {
                if (steps[i] == nearest) return choices[i].Value;
            }
            return choices[0].Value;
        }

        /// <summary>
        /// 「モーションを確認」の Choice + 「再生」Button（→ <see cref="BuildXr"/>）。
        ///
        /// ★★ 保存しない。settings.json にも core にも書かない
        ///   （→ SettingsContext.MotionPreview の doc）——本番の発話に連動する再生と
        ///   混同しないため、確認用の選択はパネルを閉じたら忘れてよい。
        ///
        /// ★ ラベルは出さない。見出し「モーション」の直下に置くので、
        ///   何の行かは見出しで分かる。
        /// </summary>
        private static void AddMotionPreview(List<SettingSpec> items, SettingsContext c, MascotSettings settings)
        {
            // ★ #70 派生。ファイル名と実際に再生されるモーションが一致しているかを、
            //   本番と同じ経路（VrmMotionPlayer.Play）で確かめられるようにする。
            var motionClips = c.MotionClips;
            var motionEnabled = settings.IdleMotion && motionClips != null && motionClips.Count > 0;
            var motionValue = EffectiveMotionPreview(motionClips, c.MotionPreview);
            items.Add(SettingSpec.Choice(
                SettingKeys.MotionPreview, "", motionValue, motionClips,
                enabled: motionEnabled, note: MotionPreviewNote(motionClips, settings.IdleMotion, c.Text)));
            items.Add(SettingSpec.Button(SettingKeys.MotionPreviewPlay, c.Text.Play, enabled: motionEnabled));
        }

        /// <summary>
        /// <see cref="MotionClip"/> 1本の選択肢 id / ラベル。<b>"&lt;カテゴリ&gt;/&lt;ファイル名&gt;"</b>
        /// （例: <c>"idle/Hub_Idle01.vrma"</c>）。
        ///
        /// ★ <b>id とラベルを同じ文字列にすること。</b> この項目の目的は「ファイル名と
        ///   モーションが一致しているか」を確かめることなので、見せる文言を作り込むと
        ///   かえって確かめにくくなる。
        /// ★ <b>id → <c>MotionClip</c> の引き当ても<see cref="MotionPreviewId"/>を使うこと。</b>
        ///   変換を2箇所に書くと、片方だけ直したときに一致しなくなる。
        /// </summary>
        public static string MotionPreviewId(MotionClip clip)
        {
            return MotionCategories.DirectoryName(clip.Category) + "/" + clip.FileName;
        }

        /// <summary>
        /// #70 派生。<see cref="MotionClip"/> 一覧 → 選択肢一覧への<b>純粋</b>変換。
        ///
        /// ★★ <b><c>null</c> を <c>null</c> のまま返すこと。</b> 空配列にすると
        ///   「読み込み中」（まだ一覧が無い）と「読み込み済みだが1本も無い」が
        ///   区別できなくなる（→ <see cref="SettingsContext.MotionClips"/> の doc）。
        /// ★ <c>MotionClip</c> は Runtime の型（<c>Assets/ChatterMascot/Runtime/Vrm/AnimationManifest.cs</c>）
        ///   なのでここから使ってよいが、<c>ChatterMascot.Vrm</c> アセンブリ（VRM10 依存）の型
        ///   （<c>VrmCharacter</c> など）は持ち込まないこと——テストが1行も当たらなくなる。
        /// </summary>
        public static IReadOnlyList<SettingChoice> MotionPreviewChoices(IReadOnlyList<MotionClip> clips)
        {
            if (clips == null) return null;

            var choices = new SettingChoice[clips.Count];
            for (var i = 0; i < clips.Count; i++)
            {
                var id = MotionPreviewId(clips[i]);
                choices[i] = new SettingChoice(id, id);
            }
            return choices;
        }

        /// <summary>
        /// 「モーションを確認」の無効化の理由。優先順は
        /// <b>待機モーション OFF → 読み込み中 → 一覧が空</b>。
        ///
        /// ★ OFF を先に見ること。OFF にした本人にとっては「読み込み中」や「一覧が空」より
        ///   こちらが直接の理由——<c>VrmMotionPlayer.Play</c> は待機モーション OFF の間
        ///   常に拒否するので、一覧の状態に関わらず押しても何も起きない。
        /// </summary>
        private static string MotionPreviewNote(IReadOnlyList<SettingChoice> clips, bool idleMotionEnabled, UiText text)
        {
            if (!idleMotionEnabled) return text.MotionPreviewIdleOff;
            if (clips == null) return text.MotionPreviewLoading;
            if (clips.Count == 0) return text.MotionPreviewEmpty;
            return "";
        }

        /// <summary>
        /// 「モーションを確認」で<b>実際に</b>選ばれている id。<see cref="SettingsContext.MotionPreview"/> が
        /// 空（一度も触っていない）か一覧に無ければ先頭、一覧が無ければ空文字。
        ///
        /// ★★ <b>表示（<see cref="BuildXr"/>）と「再生」の解決の
        ///   両方がここを通ること。</b> 表示だけ先頭に倒して、押した側が生の
        ///   <c>MotionPreview</c>（空）を引くと、<b>一度も選び直していないときに「再生」が
        ///   「選べるモーションがありません」になる</b>（実機で踏んだ。2026-09-05）。
        /// </summary>
        public static string EffectiveMotionPreview(IReadOnlyList<SettingChoice> choices, string selected)
        {
            if (choices == null || choices.Count == 0) return "";
            return ContainsChoiceValue(choices, selected) ? selected : choices[0].Value;
        }

        /// <summary>
        /// ★ <see cref="SettingsContext.MotionPreview"/> が古い一覧の id を持ち越していても
        ///   壊れないための保険。一覧が変わった直後（マニフェストの読み込み完了・
        ///   ファイルの追加）に、存在しない id を選択済みのまま出すと
        ///   <c>SettingsSchemaTests.ChoiceValuesExistInTheirChoices</c> が固定した不変条件
        ///   （選択中の値は選択肢の中にあること）が破れる。
        /// </summary>
        private static bool ContainsChoiceValue(IReadOnlyList<SettingChoice> choices, string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            for (var i = 0; i < choices.Count; i++)
            {
                if (string.Equals(choices[i].Value, value, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        /// <summary>
        /// 「モーションを確認」の「再生」ボタンの結果通知（#70 レビュー #5）。
        /// <c>VrmMotionPlayer.Play</c> の拒否条件と 1 対 1 で対応する<b>純粋関数</b>——
        /// 呼び手はこれを呼ぶだけにして、文言をここの
        /// テストで固定する。
        /// </summary>
        /// <param name="result">再生を試みた結果</param>
        /// <param name="id">試みたモーションの id（<see cref="MotionPreviewId"/> の形。<see cref="MotionPlayResult.Started"/> の文言にだけ使う）</param>
        public static string MotionPlayNotice(MotionPlayResult result, string id, UiText text)
        {
            switch (result)
            {
                case MotionPlayResult.Started: return text.MotionPlayStarted(id);
                case MotionPlayResult.Busy: return text.MotionPlayBusy;
                case MotionPlayResult.IdleNotLoaded: return text.MotionPlayIdleNotLoaded;
                case MotionPlayResult.IdleDisabled: return text.MotionPlayIdleDisabled;
                case MotionPlayResult.NotLoaded: return text.MotionPlayNotLoaded;
                case MotionPlayResult.Disposed: return text.MotionPlayDisposed;
                default: return "";
            }
        }
    }
}
