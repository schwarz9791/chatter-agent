using System;
using System.Net;

namespace ChatterMascot.Net
{
    /// <summary>
    /// WebSocket の接続先から HTTP の口を導く。
    ///
    /// ★ <b>サーバーは自分の到達アドレスを知らない。</b> 配信フレームに載るのは
    ///   <b>相対パス</b>だけで、authority を補うのはクライアントの責務
    ///   （→ <c>docs/protocol.md</c>）。音声（<c>/audio/…</c>）も制御 API（<c>/v1/*</c>）も
    ///   同じポートに相乗りしているので、導出は1箇所で足りる。
    /// </summary>
    public static class ServerUrl
    {
        /// <summary><c>ws://host:port</c> / <c>wss://host:port</c> → <c>http(s)://host:port</c></summary>
        public static string ToHttpBase(string serverUrl)
        {
            var uri = new Uri(serverUrl);
            var scheme = uri.Scheme == "wss" ? "https" : "http";
            return scheme + "://" + uri.Authority;
        }

        /// <summary>
        /// 表示用の <c>host:port</c>（スキームを外した形）。読めない URL は空文字。
        /// ★ URL にはトークンを載せない前提だが、userinfo などは落として host と port だけを返す。
        /// </summary>
        public static string ToDisplayAddress(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host)) return "";
            return uri.Host + ":" + uri.Port;
        }

        /// <summary>
        /// 画面の配信の口（同じ host の <c>port + 1</c>。→ <c>docs/protocol.md</c>）。
        /// <paramref name="host"/> は IPv6 でも角括弧なし（Java の <c>InetSocketAddress</c> 向け）。
        /// ポート省略は <see cref="Uri"/> の既定（ws=80、wss=443）に従う。
        /// </summary>
        public static bool ToScreenEndpoint(string url, out string host, out int port)
        {
            host = null;
            port = 0;
            if (!IsValid(url)) return false;
            var uri = new Uri(url);
            if (uri.Port >= 65535) return false;
            host = uri.DnsSafeHost;
            port = uri.Port + 1;
            return true;
        }

        /// <summary>
        /// 探索で得た <paramref name="host"/> と <paramref name="port"/> から <c>ws://host:port</c> を組む。
        /// 組めない（ホストが空・ポートが範囲外・URL として不正）ときは <c>null</c>。
        /// IPv6 リテラルは角括弧で包む。
        /// </summary>
        public static string FromHostPort(string host, int port)
        {
            if (string.IsNullOrEmpty(host) || port < 1 || port > 65535) return null;
            var authority = host.Contains(":") && !host.StartsWith("[") ? "[" + host + "]" : host;
            var url = "ws://" + authority + ":" + port;
            return IsValid(url) ? url : null;
        }

        /// <summary>
        /// <c>ws://</c> / <c>wss://</c> の絶対 URL か。
        ///
        /// ★ スキームまで見ること。<c>Uri.TryCreate</c> は <c>http://…</c> も
        ///   <c>file:///…</c> も通すが、<c>ClientWebSocket</c> は <c>ws</c> / <c>wss</c> しか繋げない。
        /// </summary>
        public static bool IsValid(string url)
        {
            Uri parsed;
            if (!Uri.TryCreate(url, UriKind.Absolute, out parsed)) return false;
            return parsed.Scheme == "ws" || parsed.Scheme == "wss";
        }

        /// <summary>
        /// 100.64.0.0/10（Tailscale が割り当てる範囲）の IPv4 リテラルか。
        /// ★ 4 つの 10 進数を厳密に読む。<c>IPAddress.TryParse</c> は <c>100.64.1</c> のような省略形や
        ///   先頭 0 の八進表記を通しうる。
        /// </summary>
        public static bool IsTailscaleHost(string host)
        {
            byte[] b;
            return TryParseIPv4(host, out b) && b[0] == 100 && b[1] >= 64 && b[1] <= 127;
        }

        /// <summary>
        /// 覚えてよい Tailscale のアドレスか。<c>ws://</c> かつホストが <see cref="IsTailscaleHost"/>。
        /// ★ 範囲が決まっているので <c>wss://</c> は採らない（Tailscale の IP に証明書は付かない）。
        /// </summary>
        public static bool IsTailscaleUrl(string url)
        {
            Uri parsed;
            if (!Uri.TryCreate(url, UriKind.Absolute, out parsed)) return false;
            return parsed.Scheme == "ws" && IsTailscaleHost(parsed.Host);
        }

        /// <summary>パネルで入力した「指定」の接続先の検査結果。</summary>
        public enum CustomCheck
        {
            Ok,

            /// <summary><c>ws://</c> / <c>wss://</c> の絶対 URL ではない</summary>
            Malformed,

            /// <summary>平文（<c>ws://</c>）で、行き先が手元のネットワークと言えない</summary>
            InsecureRemote,
        }

        /// <summary>
        /// 入力した接続先を受け付けてよいか。
        ///
        /// ★★ <b>パネルでの入力にだけ掛けること。</b> ファイルや <c>-serverUrl</c> から読む値に掛けると、
        ///   既存の端末の接続先が変わる。
        /// ★ <c>wss://</c> はいつでも可。<c>ws://</c> は、ホストがプライベート・ループバック・リンクローカル・
        ///   Tailscale・<c>.local</c> / <c>.ts.net</c> のときだけ可。それ以外へ平文で繋ぐと、
        ///   トークンが平文のままインターネットを流れる。
        /// </summary>
        public static CustomCheck CheckCustom(string url)
        {
            Uri parsed;
            if (!Uri.TryCreate(url, UriKind.Absolute, out parsed)) return CustomCheck.Malformed;
            if (parsed.Scheme == "wss") return string.IsNullOrEmpty(parsed.Host) ? CustomCheck.Malformed : CustomCheck.Ok;
            if (parsed.Scheme != "ws" || string.IsNullOrEmpty(parsed.Host)) return CustomCheck.Malformed;
            return IsLocalHost(parsed) ? CustomCheck.Ok : CustomCheck.InsecureRemote;
        }

        private static bool IsLocalHost(Uri uri)
        {
            var host = uri.DnsSafeHost.ToLowerInvariant();

            byte[] b;
            if (TryParseIPv4(host, out b)) return IsLocalIPv4(b);

            IPAddress ip;
            if (uri.HostNameType == UriHostNameType.IPv6)
            {
                var literal = host;
                var scope = literal.IndexOf('%');
                if (scope >= 0) literal = literal.Substring(0, scope);
                if (!IPAddress.TryParse(literal, out ip)) return false;
                if (ip.IsIPv6LinkLocal || IPAddress.IsLoopback(ip)) return true;
                var v6 = ip.GetAddressBytes();
                if (ip.IsIPv4MappedToIPv6) return IsLocalIPv4(new[] { v6[12], v6[13], v6[14], v6[15] });
                // fc00::/7（ULA）
                return (v6[0] & 0xFE) == 0xFC;
            }

            return host == "localhost"
                || host.EndsWith(".local", StringComparison.Ordinal)
                || host.EndsWith(".ts.net", StringComparison.Ordinal);
        }

        private static bool IsLocalIPv4(byte[] b)
        {
            if (b[0] == 10 || b[0] == 127) return true;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            if (b[0] == 192 && b[1] == 168) return true;
            if (b[0] == 169 && b[1] == 254) return true;
            return b[0] == 100 && b[1] >= 64 && b[1] <= 127;
        }

        private static bool TryParseIPv4(string host, out byte[] bytes)
        {
            bytes = null;
            if (string.IsNullOrEmpty(host)) return false;
            var parts = host.Split('.');
            if (parts.Length != 4) return false;

            var result = new byte[4];
            for (var i = 0; i < 4; i++)
            {
                var part = parts[i];
                if (part.Length == 0 || part.Length > 3) return false;
                var value = 0;
                foreach (var ch in part)
                {
                    if (ch < '0' || ch > '9') return false;
                    value = value * 10 + (ch - '0');
                }
                if (value > 255) return false;
                result[i] = (byte)value;
            }
            bytes = result;
            return true;
        }
    }
}
