namespace ChatterMascot.Ui
{
    internal sealed class EnUiText : UiText
    {
        // ── 共通 ──────────────────────────────────
        public override string Mute => "Mute";

        // ── モーションの確認 ──────────────────────────────────
        public override string NoMotionToPlay => "No motions available.";

        // ── 画面共有 ──────────────────────────────────
        public override string SectionScreenSharing => "Screen Sharing";

        // ── キャラクター ──────────────────────────────────
        public override string Size => "Size";

        // ── モーション ──────────────────────────────────
        public override string SectionMotion => "Motion";
        public override string Play => "Play";
        public override string MotionPreviewIdleOff => "Can't play while idle motion is off.";
        public override string MotionPreviewLoading => "Loading motions…";
        public override string MotionPreviewEmpty => "Put .vrma files in ~/.config/chatter-agent/animations/<emotion>/ to choose them.";
        public override string Blink => "Blink";

        // ── リセット ──────────────────────────────────
        public override string SectionReset => "Reset";

        // ── 注記・通知 ──────────────────────────────────
        public override string AppliesFromNextLaunch => "Takes effect on next launch.";

        // ── モーション再生の結果 ──────────────────────────────────
        public override string MotionPlayStarted(string id) => $"Playing {id}.";
        public override string MotionPlayBusy => "Already playing. Try again when it ends.";
        public override string MotionPlayIdleNotLoaded => "Can't play: the idle motion VRMA isn't loaded.";
        public override string MotionPlayIdleDisabled => "Idle motion is off.";
        public override string MotionPlayNotLoaded => "This motion isn't loaded.";
        public override string MotionPlayDisposed => "The character is unavailable.";

        // ── XR ──────────────────────────────────
        public override string XrLoadingModel => "Loading model…";
        public override string XrActualSize(string cm) => $"Life-size ({cm} cm)";
        public override string XrVersion(string version) => $"Version {version}";
        public override string XrSyncAssets => "Sync model & motions";
        public override string XrSyncNow => "Sync Now";
        public override string XrSyncing => "Syncing…";
        public override string XrSyncOffNote => "Unavailable while sync is off.";
        public override string XrSyncNowNote => "Re-fetches from the server.";
        public override string XrSyncNotStarted => "Couldn't start syncing.";
        public override string XrWalk => "Walk";
        public override string XrDimming => "Room Dimming";
        public override string XrShowPlanes => "Show Detected Planes";
        public override string XrHandControl => "Use Hands to Control the Screen";
        public override string XrDimmingNote => "Dims the glasses only while you look at a shared screen.";
        public override string XrHostDim => "Darken the Host's Screen";
        public override string XrHostDimNote => "Turns the host's screen black while connected.";
        public override string XrHostDimOfflineNote => "Available while connected to the host.";
        public override string XrCursorGaze => "Eyes follow pointer";
        public override string XrResetPosition => "Reset Character Position";
        public override string XrResetScreenPosition => "Reset Screen Position";
        public override string XrResetAll => "Reset All Settings";
        public override string XrResetAllNote => "Keeps the server connection.";
        public override string XrResetAllConfirmNote => "Press again to reset everything.";
        public override string SectionApp => "App";
        public override string XrQuit => "Quit the App";
        public override string XrQuitNote => "Shared screens close too.";
        public override string XrQuitConfirmNote => "Press again to quit.";
        public override string XrClose => "Close";

        public override string XrTabMascot => "Mascot";
        public override string XrTabConnection => "Connection & Room";
        public override string SectionSync => "Sync";
        public override string SectionAudio => "Audio";
        public override string SectionModel => "Model";
        public override string SectionRoom => "Room";
        public override string SectionWidgets => "Widgets";
        public override string Volume => "Volume";
        public override string XrServerAddress => "Server";
        public override string XrServerSearching => "Searching…";
        public override string XrServerConnectedNote => "Connected";
        public override string XrServerConnectingNote => "Connecting…";
        public override string XrServerUnreachableNote => "Can't connect";
        public override string XrConnectionMode => "Connect via";
        public override string XrModeLan => "Local network";
        public override string XrModeTailscale => "Tailscale";
        public override string XrModeCustom => "Custom address";
        public override string XrModeLanNote => "Connects to a server on the same network.";
        public override string XrModeLanNoTailscaleNote => "Once connected, Tailscale appears if the host uses it.";
        public override string XrModeTailscaleNote => "Connects to the server over Tailscale.";
        public override string XrModeCustomNote => "Connects to ChatterAgent at the IP or host name you enter.";
        public override string XrConnectionUrl => "Enter address…";
        public override string XrConnectionUrlUnset => "Not set";
        public override string XrConnectionUrlMalformed => "Enter a URL starting with ws:// or wss://.";
        public override string XrConnectionUrlInsecure => "Use wss:// over the internet.";
        public override string XrConnectionUrlKeyboardUnavailable => "Couldn't open the keyboard.";
        public override string XrShareStart => "Share Screen…";
        public override string XrShareStop => "Stop Sharing";
        public override string XrShareStartNote => "Choose windows to share.";
        public override string XrShareStopNote => "Stops every shared screen.";
        public override string XrShareOfflineNote => "Available while connected to the host.";
        public override string XrScreenScale => "Display Scale";

        public override string XrShareHeading => "Choose what to share";
        public override string XrShareDisplay => "Display";
        public override string XrShareResume(int count) => count > 1 ? "Resume last shares (" + count + ")" : "Resume last shares";
        public override string XrShareBack => "Back";
        public override string XrShareLoading => "Loading…";
        public override string XrShareEmpty => "No windows to share";
        public override string XrShareOpening(string app) => "Opening " + app + "…";
        public override string XrShareOpenFailed(string app) => "Couldn't open " + app;
        public override string XrShareNotConnected =>
            "Not connected to the host. Turn on \"Stay connected to the device when not sharing\" in ChatterAgent.";
        public override string XrShareDenied =>
            "Screen recording is not allowed on the host. Allow it there, then reopen ChatterAgent.";

        public override string SectionPairing => "Connection";
        public override string XrPairOpen => "Pair…";
        public override string XrWidgetsOpen => "Widgets…";
        public override string XrPairingPin => "PIN";
        public override string XrPairKeyboard => "Type with keyboard";
        public override string XrPairKeyboardUnavailable => "Couldn't open the keyboard.";
        public override string XrPairKeyboardInvalid => "Enter a 4-digit number.";
        public override string XrPair => "Pair";
        public override string XrPairNote => "Enter the 4-digit PIN shown on the host.";
        public override string XrPairing => "Pairing…";
        public override string XrPairDone => "Paired.";
        public override string XrPairWrongPin(int remaining) => $"Wrong PIN ({remaining} left).";
        public override string XrPairReissue => "Show a new PIN from \"Pair with Android…\" in the host's menu.";
        public override string XrPairNotFound => "Couldn't find the server.";
        public override string XrPairUnreachable => "Couldn't reach the server.";
        public override string XrPairOldServer => "This server doesn't support pairing. Please update it.";
        public override string XrPairBadResponse => "Couldn't read the server's response.";
        public override string XrBack => "Back";
        public override string ServerUnreachableToast =>
            "Can't reach the server\nCheck that it is running, then restart the app.";
        public override string ServerNotFoundToast =>
            "Can't find the server\nCheck the same network and that it is exposed to the LAN.";
        public override string PairingNeededToast =>
            "Pair from \"Pair…\" in the settings panel\nThe PIN is under \"Pair with Android…\" in ChatterAgent.";
        public override string AddressUnreachableToast =>
            "Can't reach the address\nCheck the address and port.";
        public override string TargetUnreachableToast =>
            "Can't reach the server\nCheck \"Connect via\" and that the server is running.";
        public override string UpdateAvailableToast(string version) =>
            $"A new version {version} is available\nInstall the APK from the Release page with adb install -r.";
        public override string PairingDialogMessage =>
            "Enter the 4-digit PIN shown from \"Pair with Android…\" in the ChatterAgent menu on the host.";
        public override string Cancel => "Cancel";
        public override string XrScreenApprove(string code) =>
            $"Allow the connection on the host\nConfirmation code {code}";
        public override string XrScreenCertChanged =>
            "The host's certificate changed, so it can't connect.\nResetting all settings lets it reconnect.";
        public override string XrMicOn => "Forwarding the microphone to the host";
        public override string XrMicOff => "Stopped forwarding the microphone";
        public override string XrMicPermissionDenied =>
            "Microphone permission is off, so it can't be forwarded to the host.\nAllow it in the device settings.";
        public override string XrPlanesLost => "Can't detect planes\nRestart the app.";
        public override string XrWidgetModelFailed(string name) =>
            $"Can't load the model for \"{name}\"\nCheck its model.glb.";
    }
}
