using ChatterMascot.Net;
using ChatterMascot.Settings;
using NUnit.Framework;

namespace ChatterMascot.Tests
{
    /// <summary>★ トークンは接続先と対。指定した接続先へ Mac のトークンを送らない</summary>
    [TestFixture]
    public sealed class ConnectionTargetTests
    {
        private static MascotSettings Settings(string mode) => MascotSettings.Defaults
            .WithMode(mode)
            .WithServerUrl("wss://mascot.example:443")
            .WithToken("mac-token")
            .WithCustomToken("custom-token")
            .WithTailscaleUrl("ws://100.101.102.103:8570");

        [Test]
        public void CustomUsesTheServerUrlAndTheCustomToken()
        {
            var target = ConnectionTarget.Resolve(Settings(SettingsMapping.ModeCustom));

            Assert.That(target.Url, Is.EqualTo("wss://mascot.example:443"));
            Assert.That(target.Token, Is.EqualTo("custom-token"));
        }

        [Test]
        public void TailscaleUsesTheRememberedAddressAndTheMacToken()
        {
            var target = ConnectionTarget.Resolve(Settings(SettingsMapping.ModeTailscale));

            Assert.That(target.Url, Is.EqualTo("ws://100.101.102.103:8570"));
            Assert.That(target.Token, Is.EqualTo("mac-token"));
        }

        /// <summary>★ lan は serverUrl を見ない</summary>
        [Test]
        public void LanIgnoresTheServerUrl()
        {
            var target = ConnectionTarget.Resolve(Settings(SettingsMapping.ModeLan));

            Assert.That(target.IsLan, Is.True);
            Assert.That(target.Url, Is.Null);
            Assert.That(target.Token, Is.EqualTo("mac-token"));
        }

        [Test]
        public void CustomWithoutAServerUrlBehavesLikeLan()
        {
            var target = ConnectionTarget.Resolve(Settings(SettingsMapping.ModeCustom).WithServerUrl(""));

            Assert.That(target.IsLan, Is.True);
            Assert.That(target.Token, Is.EqualTo("mac-token"));
        }

        [Test]
        public void TailscaleWithoutAnAddressBehavesLikeLan()
        {
            var target = ConnectionTarget.Resolve(Settings(SettingsMapping.ModeTailscale).WithTailscaleUrl(""));

            Assert.That(target.IsLan, Is.True);
            Assert.That(target.Token, Is.EqualTo("mac-token"));
        }
    }
}
