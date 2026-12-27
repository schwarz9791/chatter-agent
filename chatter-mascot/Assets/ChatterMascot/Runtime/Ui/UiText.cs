using UnityEngine;

namespace ChatterMascot.Ui
{
    /// <summary>
    /// 画面に出す文言の表。<b>ログは持たない。</b>
    ///
    /// ★ 端末の言語は<b>呼び出し側</b>が読んで <see cref="For"/> に渡す。<c>Runtime</c> の純粋関数を
    ///   テストで固定するため、ここでは <c>Application.systemLanguage</c> を読まない。
    /// ★ 言語を足すときは、サブクラスを1つ足して <see cref="For"/> に分岐を足す。
    ///   抽象メンバーを埋め忘れるとコンパイルが通らない。
    /// </summary>
    public abstract class UiText
    {
        public static readonly UiText Ja = new JaUiText();
        public static readonly UiText En = new EnUiText();

        /// <summary>日本語なら <see cref="Ja"/>、それ以外は <see cref="En"/>。</summary>
        public static UiText For(SystemLanguage language)
        {
            return language == SystemLanguage.Japanese ? Ja : En;
        }

        // ── 共通 ──────────────────────────────────
        public abstract string Mute { get; }

        // ── モーションの確認 ──────────────────────────────────
        public abstract string NoMotionToPlay { get; }

        // ── 画面共有 ──────────────────────────────────
        public abstract string SectionScreenSharing { get; }

        // ── キャラクター ──────────────────────────────────
        public abstract string Size { get; }

        // ── モーション ──────────────────────────────────
        public abstract string SectionMotion { get; }
        public abstract string Play { get; }
        public abstract string MotionPreviewIdleOff { get; }
        public abstract string MotionPreviewLoading { get; }
        public abstract string MotionPreviewEmpty { get; }
        public abstract string Blink { get; }

        // ── リセット ──────────────────────────────────
        public abstract string SectionReset { get; }

        // ── 注記・通知 ──────────────────────────────────
        public abstract string AppliesFromNextLaunch { get; }

        // ── モーション再生の結果 ──────────────────────────────────
        public abstract string MotionPlayStarted(string id);
        public abstract string MotionPlayBusy { get; }
        public abstract string MotionPlayIdleNotLoaded { get; }
        public abstract string MotionPlayIdleDisabled { get; }
        public abstract string MotionPlayNotLoaded { get; }
        public abstract string MotionPlayDisposed { get; }

        // ── XR ──────────────────────────────────
        public abstract string XrLoadingModel { get; }
        public abstract string XrActualSize(string cm);
        public abstract string XrVersion(string version);
        public abstract string XrSyncAssets { get; }
        public abstract string XrSyncNow { get; }
        public abstract string XrSyncing { get; }
        public abstract string XrSyncOffNote { get; }
        public abstract string XrSyncNowNote { get; }
        public abstract string XrSyncNotStarted { get; }
        public abstract string XrWalk { get; }
        public abstract string XrDimming { get; }
        public abstract string XrShowPlanes { get; }
        public abstract string XrHandControl { get; }
        public abstract string XrHostDim { get; }
        public abstract string XrHostDimNote { get; }
        public abstract string XrDimmingNote { get; }
        public abstract string XrHostDimOfflineNote { get; }
        public abstract string XrCursorGaze { get; }
        public abstract string XrResetPosition { get; }
        public abstract string XrResetScreenPosition { get; }
        public abstract string XrResetAll { get; }
        public abstract string XrResetAllNote { get; }
        public abstract string XrResetAllConfirmNote { get; }
        public abstract string SectionApp { get; }
        public abstract string XrQuit { get; }
        public abstract string XrQuitNote { get; }
        public abstract string XrQuitConfirmNote { get; }
        public abstract string XrClose { get; }

        // ── XR: タブ・音量・接続先・画面共有の操作 ──────────────────────────────────
        public abstract string XrTabMascot { get; }
        public abstract string XrTabConnection { get; }
        public abstract string SectionSync { get; }
        public abstract string SectionAudio { get; }
        public abstract string SectionModel { get; }
        public abstract string SectionRoom { get; }
        public abstract string SectionWidgets { get; }
        public abstract string Volume { get; }
        public abstract string XrServerAddress { get; }
        public abstract string XrServerSearching { get; }
        public abstract string XrServerConnectedNote { get; }
        public abstract string XrServerConnectingNote { get; }
        public abstract string XrServerUnreachableNote { get; }
        public abstract string XrConnectionMode { get; }
        public abstract string XrModeLan { get; }
        public abstract string XrModeTailscale { get; }
        public abstract string XrModeCustom { get; }
        public abstract string XrModeLanNote { get; }
        public abstract string XrModeLanNoTailscaleNote { get; }
        public abstract string XrModeTailscaleNote { get; }
        public abstract string XrModeCustomNote { get; }
        public abstract string XrConnectionUrl { get; }
        public abstract string XrConnectionUrlUnset { get; }
        public abstract string XrConnectionUrlMalformed { get; }
        public abstract string XrConnectionUrlInsecure { get; }
        public abstract string XrConnectionUrlKeyboardUnavailable { get; }
        public abstract string XrShareStart { get; }
        public abstract string XrShareStop { get; }
        public abstract string XrShareStartNote { get; }
        public abstract string XrShareStopNote { get; }
        public abstract string XrShareOfflineNote { get; }
        public abstract string XrScreenScale { get; }

        // ── XR: 共有するウインドウを選ぶ ──────────────────────────────────
        public abstract string XrShareHeading { get; }
        public abstract string XrShareDisplay { get; }
        public abstract string XrShareResume(int count);
        public abstract string XrShareBack { get; }
        public abstract string XrShareLoading { get; }
        public abstract string XrShareEmpty { get; }
        public abstract string XrShareNotConnected { get; }
        public abstract string XrShareDenied { get; }
        public abstract string XrShareOpening(string app);
        public abstract string XrShareOpenFailed(string app);

        // ── XR: 接続（ペアリング） ──────────────────────────────────
        public abstract string SectionPairing { get; }
        public abstract string XrPairOpen { get; }
        public abstract string XrWidgetsOpen { get; }
        public abstract string XrPairingPin { get; }
        public abstract string XrPairKeyboard { get; }
        public abstract string XrPairKeyboardUnavailable { get; }
        public abstract string XrPairKeyboardInvalid { get; }
        public abstract string XrPair { get; }
        public abstract string XrPairNote { get; }
        public abstract string XrPairing { get; }
        public abstract string XrPairDone { get; }
        public abstract string XrPairWrongPin(int remaining);
        public abstract string XrPairReissue { get; }
        public abstract string XrPairNotFound { get; }
        public abstract string XrPairUnreachable { get; }
        public abstract string XrPairOldServer { get; }
        public abstract string XrPairBadResponse { get; }
        public abstract string XrBack { get; }
        public abstract string ServerUnreachableToast { get; }
        public abstract string ServerNotFoundToast { get; }
        public abstract string PairingNeededToast { get; }
        public abstract string AddressUnreachableToast { get; }
        public abstract string TargetUnreachableToast { get; }
        public abstract string UpdateAvailableToast(string version);
        public abstract string PairingDialogMessage { get; }
        public abstract string Cancel { get; }
        public abstract string XrScreenApprove(string code);
        public abstract string XrScreenCertChanged { get; }
        public abstract string XrMicOn { get; }
        public abstract string XrMicOff { get; }
        public abstract string XrMicPermissionDenied { get; }
        public abstract string XrPlanesLost { get; }
        public abstract string XrWidgetModelFailed(string name);
    }
}
