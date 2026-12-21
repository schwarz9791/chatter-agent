using ChatterMascot.Settings;

namespace ChatterMascot.Net
{
    /// <summary>
    /// 繋ぎ方（<see cref="MascotSettings.Mode"/>）から、使う接続先とトークンを決める<b>純粋関数</b>。
    ///
    /// ★ <b>トークンは接続先と対になる値。</b> <c>custom</c> は専用の <see cref="MascotSettings.CustomToken"/>
    ///   だけを使う。指定先へ Mac のトークンを送ると、別のホストへ資格情報を渡すことになる。
    /// ★ 接続先が空の <c>custom</c> / <c>tailscale</c> は <c>lan</c> と同じに扱う。
    /// </summary>
    public readonly struct ConnectionTarget
    {
        private ConnectionTarget(string url, string token)
        {
            Url = url;
            Token = token;
        }

        /// <summary>固定の接続先。<c>null</c> なら <c>lan</c>（探索か既定）</summary>
        public string Url { get; }

        public bool IsLan => Url == null;

        /// <summary>この接続先に送るトークン。空なら未指定</summary>
        public string Token { get; }

        public static ConnectionTarget Resolve(MascotSettings settings)
        {
            switch (settings.Mode)
            {
                case SettingsMapping.ModeCustom:
                    if (!string.IsNullOrEmpty(settings.ServerUrl))
                        return new ConnectionTarget(settings.ServerUrl, settings.CustomToken ?? "");
                    break;
                case SettingsMapping.ModeTailscale:
                    if (!string.IsNullOrEmpty(settings.TailscaleUrl))
                        return new ConnectionTarget(settings.TailscaleUrl, settings.Token ?? "");
                    break;
            }
            return new ConnectionTarget(null, settings.Token ?? "");
        }

        /// <summary>
        /// 「接続先を指定」を選んだだけで、まだアドレスを入れていない状態。
        /// 保存だけして今の接続を保つ（空のまま <c>lan</c> として繋ぎ直すと、入力前に接続が切れる）。
        /// </summary>
        public static bool AwaitingAddress(MascotSettings settings)
        {
            return settings.Mode == SettingsMapping.ModeCustom && string.IsNullOrEmpty(settings.ServerUrl);
        }

        /// <summary>
        /// ペアリングで受け取ったトークンを保存した後の設定。保存先は繋ぎ方で決まる。
        ///
        /// ★ <c>lan</c> でトークンが替わったなら別の Mac なので、覚えている Tailscale のアドレスは捨てる
        ///   （同じトークンなら同じ Mac なので残す）。
        /// </summary>
        public static MascotSettings WithPairedToken(MascotSettings settings, string token)
        {
            var target = Resolve(settings);
            if (!target.IsLan && settings.Mode == SettingsMapping.ModeCustom) return settings.WithCustomToken(token);
            if (!target.IsLan) return settings.WithToken(token);

            var paired = settings.WithToken(token);
            return string.Equals(settings.Token ?? "", token ?? "", System.StringComparison.Ordinal)
                ? paired
                : paired.WithTailscaleUrl("");
        }

        /// <summary>
        /// 今の接続先が Mac のサーバーか。Mac のトークンを送っている接続先は Mac だと言える
        /// （指定した接続先は専用のトークンを使うので、Mac のトークンとは一致しない）。
        /// </summary>
        public static bool IsMacServer(string serverToken, string macToken)
        {
            return !string.IsNullOrEmpty(serverToken)
                && string.Equals(serverToken, macToken ?? "", System.StringComparison.Ordinal);
        }
    }
}
