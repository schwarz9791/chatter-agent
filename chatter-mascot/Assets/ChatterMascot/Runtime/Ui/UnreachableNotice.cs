namespace ChatterMascot.Ui
{
    /// <summary>接続できないときに端末へ出す案内の種類。</summary>
    public enum UnreachableNotice
    {
        /// <summary>サーバーの起動状態の確認とアプリの再起動を促すトースト。</summary>
        ServerDown,

        /// <summary>ペアリングの入力を促すダイアログ（設定パネルの無い端末）。</summary>
        PairingPrompt,

        /// <summary>設定パネルでのペアリングを促すトースト。</summary>
        PairingToast,

        /// <summary>接続先で何も応答しないことを知らせるトースト。</summary>
        AddressUnreachable,
    }

    /// <summary>繋がらないときの案内の選び方。描画にも時刻にも依存しない。</summary>
    public static class UnreachableNotices
    {
        /// <summary>
        /// 接続できない旨を案内する頃合いか。設定パネルで接続先を替えた直後は、最初の失敗で案内する。
        /// </summary>
        public static bool ShouldNotify(int consecutiveFailures, bool switchedByUser, int normalThreshold)
        {
            if (consecutiveFailures <= 0) return false;
            return switchedByUser || consecutiveFailures >= normalThreshold;
        }

        /// <summary>
        /// ★ トークンが無いなら、再起動ではなくペアリングが打てる手。ただし一度繋がっていれば
        ///   接続先は合っている（adb reverse の経路を含む）ので、ペアリングしても直らない。
        /// </summary>
        public static UnreachableNotice Decide(bool hasToken, bool connectedOnce, bool canPrompt)
        {
            if (hasToken || connectedOnce) return UnreachableNotice.ServerDown;
            return canPrompt ? UnreachableNotice.PairingPrompt : UnreachableNotice.PairingToast;
        }

        /// <summary>
        /// ペアリングの案内は、接続先で server が応答するときだけ正しい。応答しないなら、
        /// ペアリングではなくアドレスの確認を促す。
        /// </summary>
        public static UnreachableNotice Refine(UnreachableNotice decided, bool serverResponds)
        {
            var pairing = decided == UnreachableNotice.PairingPrompt || decided == UnreachableNotice.PairingToast;
            return pairing && !serverResponds ? UnreachableNotice.AddressUnreachable : decided;
        }
    }
}
