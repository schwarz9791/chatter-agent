using ChatterMascot.Net;
using NUnit.Framework;

namespace ChatterMascot.Tests
{
    [TestFixture]
    public sealed class TailscaleClientTests
    {
        [Test]
        public void ReadsTheTailscaleAddress()
        {
            var url = TailscaleClient.Parse("{\"ok\":true,\"tailscale\":\"ws://100.101.102.103:8570\"}");

            Assert.That(url, Is.EqualTo("ws://100.101.102.103:8570"));
        }

        /// <summary>★ 載らないこともある。失敗ではなく null</summary>
        [Test]
        public void ReturnsNullWhenTheKeyIsMissing()
        {
            Assert.That(TailscaleClient.Parse("{\"ok\":true}"), Is.Null);
        }

        [TestCase("{\"tailscale\":\"ws://192.168.1.5:8570\"}")]
        [TestCase("{\"tailscale\":\"wss://100.101.102.103:8570\"}")]
        [TestCase("{\"tailscale\":\"ws://100.128.0.1:8570\"}")]
        [TestCase("{\"tailscale\":\"ws://mac.ts.net:8570\"}")]
        [TestCase("{\"tailscale\":\"garbage\"}")]
        [TestCase("{\"tailscale\":\"\"}")]
        [TestCase("{\"tailscale\":5}")]
        [TestCase("{\"tailscale\":null}")]
        public void ReturnsNullForAnythingButATailscaleWsAddress(string body)
        {
            Assert.That(TailscaleClient.Parse(body), Is.Null);
        }

        [TestCase("")]
        [TestCase(null)]
        [TestCase("not json")]
        [TestCase("[]")]
        [TestCase("\"ws://100.101.102.103:8570\"")]
        public void ReturnsNullForABrokenBody(string body)
        {
            Assert.That(TailscaleClient.Parse(body), Is.Null);
        }
    }
}
