namespace ChatterMascot.Ui
{
    /// <summary>接続できないときに端末へ出す案内の種類。</summary>
    public enum UnreachableNotice
    {
        /// <summary>サーバーの起動状態の確認とアプリの再起動を促すトースト。</summary>
        ServerDown,

        /// <summary>固定の接続先へ繋がらないことを知らせるトースト。再起動では直らない。</summary>
        TargetDown,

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
        /// ★ 再起動で直るのは LAN から探し直す繋ぎ方だけ。固定の接続先は繋ぎ方とサーバーの確認を促す。
        /// </summary>
        public static UnreachableNotice Decide(bool hasToken, bool connectedOnce, bool canPrompt, bool fixedTarget)
        {
            if (hasToken || connectedOnce) return fixedTarget ? UnreachableNotice.TargetDown : UnreachableNotice.ServerDown;
            return canPrompt ? UnreachableNotice.PairingPrompt : UnreachableNotice.PairingToast;
        }

        /// <summary>
        /// 応答の有無を調べるか。LAN は既定値（ループバック）へ倒れているだけのことがあり、
        /// 応答が無いのは当然なので、調べずにペアリングを促す。固定の接続先だけ調べる。
        /// </summary>
        public static bool NeedsProbe(UnreachableNotice decided, bool fixedTarget)
        {
            var pairing = decided == UnreachableNotice.PairingPrompt || decided == UnreachableNotice.PairingToast;
            return pairing && fixedTarget;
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
