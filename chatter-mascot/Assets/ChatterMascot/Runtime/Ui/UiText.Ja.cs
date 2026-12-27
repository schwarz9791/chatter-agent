namespace ChatterMascot.Ui
{
    internal sealed class JaUiText : UiText
    {
        // ── 共通 ──────────────────────────────────
        public override string Mute => "ミュート";

        // ── モーションの確認 ──────────────────────────────────
        public override string NoMotionToPlay => "選べるモーションがありません";

        // ── 画面共有 ──────────────────────────────────
        public override string SectionScreenSharing => "画面共有";

        // ── キャラクター ──────────────────────────────────
        public override string Size => "大きさ";

        // ── モーション ──────────────────────────────────
        public override string SectionMotion => "モーション";
        public override string Play => "再生";
        public override string MotionPreviewIdleOff => "待機モーションが OFF の間は再生できません";
        public override string MotionPreviewLoading => "モーションを読み込み中です";
        public override string MotionPreviewEmpty => "~/.config/chatter-agent/animations/<感情>/ に .vrma を置くと選べます";
        public override string Blink => "まばたき";

        // ── リセット ──────────────────────────────────
        public override string SectionReset => "リセット";

        // ── 注記・通知 ──────────────────────────────────
        public override string AppliesFromNextLaunch => "次回の起動から反映されます";

        // ── モーション再生の結果 ──────────────────────────────────
        public override string MotionPlayStarted(string id) => $"{id} を再生します";
        public override string MotionPlayBusy => "再生中です。終わってからもう一度押してください";
        public override string MotionPlayIdleNotLoaded => "待機モーションの VRMA が読めていないので再生できません";
        public override string MotionPlayIdleDisabled => "待機モーションが OFF です";
        public override string MotionPlayNotLoaded => "このモーションは読み込めていません";
        public override string MotionPlayDisposed => "キャラクターが無効です";

        // ── XR ──────────────────────────────────
        public override string XrLoadingModel => "モデルを読み込んでいます";
        public override string XrActualSize(string cm) => $"実寸（{cm} cm）";
        public override string XrVersion(string version) => $"バージョン {version}";
        public override string XrSyncAssets => "モデルとモーションを同期";
        public override string XrSyncNow => "今すぐ同期";
        public override string XrSyncing => "同期しています…";
        public override string XrSyncOffNote => "同期が OFF の間は使えません";
        public override string XrSyncNowNote => "サーバーから取り直します";
        public override string XrSyncNotStarted => "同期を始められませんでした";
        public override string XrWalk => "歩く";
        public override string XrDimming => "減光";
        public override string XrShowPlanes => "検知した平面を表示";
        public override string XrHandControl => "画面操作に手を使用する";
        public override string XrDimmingNote => "共有中の画面を見ている間だけ、グラスを暗くします";
        public override string XrHostDim => "ホストの画面を暗くする";
        public override string XrHostDimNote => "接続している間、ホストの画面を真っ黒にします";
        public override string XrHostDimOfflineNote => "ホストと接続すると切り替えられます";
        public override string XrCursorGaze => "指している先を目で追う";
        public override string XrResetPosition => "キャラクターの位置をリセット";
        public override string XrResetScreenPosition => "画面の位置をリセット";
        public override string XrResetAll => "すべての設定をリセット";
        public override string XrResetAllNote => "接続先は残します";
        public override string XrResetAllConfirmNote => "もう一度押すとすべての設定をリセットします";
        public override string SectionApp => "アプリ";
        public override string XrQuit => "アプリを終了";
        public override string XrQuitNote => "共有中の画面も閉じます";
        public override string XrQuitConfirmNote => "もう一度押すと終了します";
        public override string XrClose => "閉じる";

        public override string XrTabMascot => "マスコット";
        public override string XrTabConnection => "接続・環境";
        public override string SectionSync => "同期";
        public override string SectionAudio => "音声";
        public override string SectionModel => "モデル";
        public override string SectionRoom => "環境";
        public override string SectionWidgets => "ウィジェット";
        public override string Volume => "音量";
        public override string XrServerAddress => "接続先";
        public override string XrServerSearching => "探しています…";
        public override string XrServerConnectedNote => "接続中";
        public override string XrServerConnectingNote => "接続しています…";
        public override string XrServerUnreachableNote => "接続できません";
        public override string XrConnectionMode => "繋ぎ方";
        public override string XrModeLan => "ローカルネットワーク";
        public override string XrModeTailscale => "Tailscale";
        public override string XrModeCustom => "接続先を指定";
        public override string XrModeLanNote => "同じネットワークにあるサーバーへ繋ぎます";
        public override string XrModeLanNoTailscaleNote => "ホストが Tailscale を使っていれば、繋いだ後に選べます";
        public override string XrModeTailscaleNote => "Tailscale 越しにサーバーへ繋ぎます";
        public override string XrModeCustomNote => "入力した IP やホスト名の ChatterAgent に接続します";
        public override string XrConnectionUrl => "接続先を入力…";
        public override string XrConnectionUrlUnset => "未設定";
        public override string XrConnectionUrlMalformed => "ws:// か wss:// で始まる URL を入れてください";
        public override string XrConnectionUrlInsecure => "インターネット越しは wss:// を使ってください";
        public override string XrConnectionUrlKeyboardUnavailable => "キーボードを開けません";
        public override string XrShareStart => "画面を共有…";
        public override string XrShareStop => "共有をやめる";
        public override string XrShareStartNote => "共有するウインドウを選びます";
        public override string XrShareStopNote => "共有中の画面をすべて止めます";
        public override string XrShareOfflineNote => "ホストと接続すると共有できます";
        public override string XrScreenScale => "表示の倍率";

        public override string XrShareHeading => "共有するものを選ぶ";
        public override string XrShareDisplay => "画面全体";
        public override string XrShareResume(int count) => count > 1 ? "前回の共有を再開（" + count + "）" : "前回の共有を再開";
        public override string XrShareBack => "戻る";
        public override string XrShareLoading => "読み込み中…";
        public override string XrShareEmpty => "共有できるウインドウがありません";
        public override string XrShareOpening(string app) => app + " を開いています…";
        public override string XrShareOpenFailed(string app) => app + " を開けませんでした";
        public override string XrShareNotConnected =>
            "ホストと繋がっていません。ChatterAgent の「共有していない間も端末と繋ぐ」をオンにしてください";
        public override string XrShareDenied =>
            "ホストで画面収録が許可されていません。ホストで許可してから、ChatterAgent を開き直してください";

        public override string SectionPairing => "接続";
        public override string XrPairOpen => "ペアリング…";
        public override string XrWidgetsOpen => "ウィジェット…";
        public override string XrPairingPin => "PIN";
        public override string XrPairKeyboard => "キーボードで入力";
        public override string XrPairKeyboardUnavailable => "キーボードを開けません";
        public override string XrPairKeyboardInvalid => "4 桁の数字を入れてください";
        public override string XrPair => "ペアリング";
        public override string XrPairNote => "ホストに表示された 4 桁の PIN を入れます";
        public override string XrPairing => "ペアリングしています…";
        public override string XrPairDone => "ペアリングしました";
        public override string XrPairWrongPin(int remaining) => $"PIN が違います（あと {remaining} 回）";
        public override string XrPairReissue => "ホストのメニュー「Android とペアリング…」で PIN を出し直してください";
        public override string XrPairNotFound => "サーバーが見つかりません";
        public override string XrPairUnreachable => "サーバーに繋がりません";
        public override string XrPairOldServer => "このサーバーはペアリングに対応していません。更新してください";
        public override string XrPairBadResponse => "サーバーの応答を読めませんでした";
        public override string XrBack => "戻る";
        public override string ServerUnreachableToast =>
            "サーバーに繋がりません\nサーバーの起動状態を確かめて、アプリを再起動してください";
        public override string ServerNotFoundToast =>
            "サーバーが見つかりません\n同じネットワークにいるか、LAN に公開されているか確かめてください";
        public override string PairingNeededToast =>
            "設定パネルの「ペアリング…」でペアリングしてください\nPIN は ChatterAgent の「Android とペアリング…」に出ます";
        public override string AddressUnreachableToast =>
            "接続先に繋がりません\nアドレスとポートを確かめてください";
        public override string TargetUnreachableToast =>
            "接続先に繋がりません\n繋ぎ方と、サーバーの起動状態を確かめてください";
        public override string UpdateAvailableToast(string version) =>
            $"新しい版 {version} があります\nRelease ページの APK を adb install -r で入れてください";
        public override string PairingDialogMessage =>
            "ホストの ChatterAgent のメニュー「Android とペアリング…」に出る 4 桁の PIN を入力してください";
        public override string Cancel => "キャンセル";
        public override string XrScreenApprove(string code) =>
            $"ホストで接続を許可してください\n確認コード {code}";
        public override string XrScreenCertChanged =>
            "ホストの証明書が変わったため、接続できません\nすべての設定をリセットすると、繋ぎ直せます";
        public override string XrMicOn => "マイクの音声をホストに転送します";
        public override string XrMicOff => "マイクの転送を停止しました";
        public override string XrMicPermissionDenied =>
            "マイクの許可がオフのため、ホストに音声を転送できません\n端末の設定で許可してください";
        public override string XrPlanesLost => "平面を検知できません\nアプリを再起動してください";
        public override string XrWidgetModelFailed(string name) =>
            $"「{name}」のモデルを読み込めません\nmodel.glb を確かめてください";
    }
}
