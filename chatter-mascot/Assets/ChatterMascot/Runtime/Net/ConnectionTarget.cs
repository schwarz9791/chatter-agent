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
    }
}
