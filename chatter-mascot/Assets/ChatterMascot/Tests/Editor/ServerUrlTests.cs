using ChatterMascot.Net;
using NUnit.Framework;

namespace ChatterMascot.Tests
{
    /// <summary>
    /// <c>ws://</c> / <c>wss://</c> の検証と、そこから音声 / 制御 API の <c>http(s)://</c> を導く写像。
    /// </summary>
    [TestFixture]
    public sealed class ServerUrlTests
    {
        /// <summary>★ 接続先の表示は host:port だけ。userinfo やクエリ（トークンを載せうる部分）は出さない</summary>
        [TestCase("ws://192.168.1.5:8570", "192.168.1.5:8570")]
        [TestCase("wss://mascot.example:443", "mascot.example:443")]
        [TestCase("ws://user:secret@192.168.1.5:8570/?token=abc", "192.168.1.5:8570")]
        [TestCase("", "")]
        [TestCase(null, "")]
        public void ToDisplayAddressKeepsOnlyHostAndPort(string url, string expected)
        {
            Assert.That(ServerUrl.ToDisplayAddress(url), Is.EqualTo(expected));
        }

        [TestCase("ws://127.0.0.1:8570")]
        [TestCase("wss://mascot.example:443")]
        [TestCase("ws://192.168.1.5:8570")]
        public void AcceptsWsAndWss(string url)
        {
            Assert.That(ServerUrl.IsValid(url), Is.True);
        }

        /// <summary>★ スキームまで見ること。<c>http</c> や <c>file</c> は通すが、<c>ClientWebSocket</c> は繋げない</summary>
        [TestCase("http://127.0.0.1:8570")]
        [TestCase("file:///etc/passwd")]
        [TestCase("127.0.0.1:8570")]
        [TestCase("")]
        [TestCase(null)]
        public void RejectsEverythingElse(string url)
        {
            Assert.That(ServerUrl.IsValid(url), Is.False);
        }

        [Test]
        public void DerivesHttpFromWs()
        {
            Assert.That(ServerUrl.ToHttpBase("ws://127.0.0.1:8570"), Is.EqualTo("http://127.0.0.1:8570"));
        }

        /// <summary>★ 既定ポート（443）は <c>Uri.Authority</c> が省くので、既定外のポートで確かめる</summary>
        [Test]
        public void DerivesHttpsFromWss()
        {
            Assert.That(ServerUrl.ToHttpBase("wss://mascot.example:8570"), Is.EqualTo("https://mascot.example:8570"));
        }

        [TestCase("192.168.1.5", 8570, "ws://192.168.1.5:8570")]
        [TestCase("fe80::1", 8570, "ws://[fe80::1]:8570")]
        [TestCase("[fe80::1]", 8570, "ws://[fe80::1]:8570")]
        [TestCase("", 8570, null)]
        [TestCase(null, 8570, null)]
        [TestCase("192.168.1.5", 0, null)]
        [TestCase("192.168.1.5", 70000, null)]
        [TestCase("bad host", 8570, null)]
        public void BuildsFromHostPort(string host, int port, string expected)
        {
            Assert.That(ServerUrl.FromHostPort(host, port), Is.EqualTo(expected));
        }

        [TestCase("ws://192.168.1.5:8570", "192.168.1.5", 8571)]
        [TestCase("ws://mac.local:8570", "mac.local", 8571)]
        [TestCase("ws://[::1]:8570", "::1", 8571)]
        [TestCase("wss://mascot.example:8570", "mascot.example", 8571)]
        [TestCase("ws://mac.local", "mac.local", 81)]
        [TestCase("wss://mac.local", "mac.local", 444)]
        public void DerivesScreenEndpoint(string url, string expectedHost, int expectedPort)
        {
            Assert.That(ServerUrl.ToScreenEndpoint(url, out var host, out var port), Is.True);
            Assert.That(host, Is.EqualTo(expectedHost));
            Assert.That(port, Is.EqualTo(expectedPort));
        }

        [TestCase("ws://mac.local:65535")]
        [TestCase("http://mac.local:8570")]
        [TestCase("garbage")]
        [TestCase("")]
        [TestCase(null)]
        public void RejectsScreenEndpoint(string url)
        {
            Assert.That(ServerUrl.ToScreenEndpoint(url, out _, out _), Is.False);
        }

        // ── Tailscale ───────────────────────────────

        /// <summary>★ 100.64.0.0/10 の境界。100.63 と 100.128 は範囲外</summary>
        [TestCase("100.64.0.0", true)]
        [TestCase("100.100.1.2", true)]
        [TestCase("100.127.255.255", true)]
        [TestCase("100.63.255.255", false)]
        [TestCase("100.128.0.0", false)]
        [TestCase("101.64.0.1", false)]
        [TestCase("10.64.0.1", false)]
        [TestCase("100.64.1", false)]
        [TestCase("100.64.0.1.2", false)]
        [TestCase("100.064.0.1", true)]
        [TestCase("100.64.0.256", false)]
        [TestCase("mac.ts.net", false)]
        [TestCase("::1", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void IsTailscaleHostCoversTheCgnatRange(string host, bool expected)
        {
            Assert.That(ServerUrl.IsTailscaleHost(host), Is.EqualTo(expected));
        }

        [TestCase("ws://100.101.102.103:8570", true)]
        [TestCase("wss://100.101.102.103:8570", false)]
        [TestCase("ws://192.168.1.5:8570", false)]
        [TestCase("ws://mac.ts.net:8570", false)]
        [TestCase("http://100.101.102.103:8570", false)]
        [TestCase("garbage", false)]
        [TestCase(null, false)]
        public void IsTailscaleUrlNeedsWsAndATailscaleAddress(string url, bool expected)
        {
            Assert.That(ServerUrl.IsTailscaleUrl(url), Is.EqualTo(expected));
        }

        // ── 指定の接続先 ───────────────────────────

        [TestCase("wss://mascot.example.com")]
        [TestCase("wss://203.0.113.5:8570")]
        [TestCase("ws://10.0.0.1:8570")]
        [TestCase("ws://10.255.255.255:8570")]
        [TestCase("ws://172.16.0.1:8570")]
        [TestCase("ws://172.31.255.255:8570")]
        [TestCase("ws://192.168.1.10:8570")]
        [TestCase("ws://127.0.0.1:8570")]
        [TestCase("ws://127.1.2.3:8570")]
        [TestCase("ws://localhost:8570")]
        [TestCase("ws://[::1]:8570")]
        [TestCase("ws://169.254.10.20:8570")]
        [TestCase("ws://[fe80::1]:8570")]
        [TestCase("ws://[fd12:3456::1]:8570")]
        [TestCase("ws://[fc00::1]:8570")]
        [TestCase("ws://100.64.0.1:8570")]
        [TestCase("ws://100.127.255.255:8570")]
        [TestCase("ws://mac.local:8570")]
        [TestCase("ws://Mac.Local:8570")]
        [TestCase("ws://mac.tail1234.ts.net:8570")]
        public void CheckCustomAcceptsWhatStaysOnAKnownNetwork(string url)
        {
            Assert.That(ServerUrl.CheckCustom(url), Is.EqualTo(ServerUrl.CustomCheck.Ok));
        }

        /// <summary>★ 平文でインターネットへ出る行き先は、トークンが流れるので受け付けない</summary>
        [TestCase("ws://mascot.example.com:8570")]
        [TestCase("ws://203.0.113.5:8570")]
        [TestCase("ws://172.15.0.1:8570")]
        [TestCase("ws://172.32.0.1:8570")]
        [TestCase("ws://100.63.255.255:8570")]
        [TestCase("ws://100.128.0.1:8570")]
        [TestCase("ws://192.169.1.1:8570")]
        [TestCase("ws://[2001:db8::1]:8570")]
        [TestCase("ws://[fe00::1]:8570")]
        [TestCase("ws://notlocal:8570")]
        [TestCase("ws://example.local.evil.com:8570")]
        public void CheckCustomRejectsPlainWsToTheInternet(string url)
        {
            Assert.That(ServerUrl.CheckCustom(url), Is.EqualTo(ServerUrl.CustomCheck.InsecureRemote));
        }

        [TestCase("http://192.168.1.10:8570")]
        [TestCase("192.168.1.10:8570")]
        [TestCase("ws://")]
        [TestCase("")]
        [TestCase(null)]
        public void CheckCustomRejectsMalformedInput(string url)
        {
            Assert.That(ServerUrl.CheckCustom(url), Is.EqualTo(ServerUrl.CustomCheck.Malformed));
        }
    }
}
