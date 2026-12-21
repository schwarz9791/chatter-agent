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
        public void AwaitingAddressOnlyForCustomWithoutAUrl()
        {
            Assert.That(ConnectionTarget.AwaitingAddress(Settings(SettingsMapping.ModeCustom).WithServerUrl("")), Is.True);
            Assert.That(ConnectionTarget.AwaitingAddress(Settings(SettingsMapping.ModeCustom)), Is.False);
            Assert.That(ConnectionTarget.AwaitingAddress(Settings(SettingsMapping.ModeLan).WithServerUrl("")), Is.False);
            Assert.That(ConnectionTarget.AwaitingAddress(Settings(SettingsMapping.ModeTailscale).WithServerUrl("")), Is.False);
        }

        [Test]
        public void PairedTokenGoesToCustomTokenForCustom()
        {
            var paired = ConnectionTarget.WithPairedToken(Settings(SettingsMapping.ModeCustom), "new");

            Assert.That(paired.CustomToken, Is.EqualTo("new"));
            Assert.That(paired.Token, Is.EqualTo("mac-token"));
        }

        [Test]
        public void PairedTokenGoesToTokenForCustomWithoutAUrl()
        {
            var paired = ConnectionTarget.WithPairedToken(Settings(SettingsMapping.ModeCustom).WithServerUrl(""), "new");

            Assert.That(paired.Token, Is.EqualTo("new"));
            Assert.That(paired.CustomToken, Is.EqualTo("custom-token"));
        }

        [Test]
        public void PairedTokenKeepsTheTailscaleAddressForTailscale()
        {
            var paired = ConnectionTarget.WithPairedToken(Settings(SettingsMapping.ModeTailscale), "new");

            Assert.That(paired.Token, Is.EqualTo("new"));
            Assert.That(paired.TailscaleUrl, Is.EqualTo("ws://100.101.102.103:8570"));
        }

        [Test]
        public void PairedSameTokenOnLanKeepsTheTailscaleAddress()
        {
            var paired = ConnectionTarget.WithPairedToken(Settings(SettingsMapping.ModeLan), "mac-token");

            Assert.That(paired.TailscaleUrl, Is.EqualTo("ws://100.101.102.103:8570"));
        }

        [Test]
        public void PairedDifferentTokenOnLanForgetsTheTailscaleAddress()
        {
            var paired = ConnectionTarget.WithPairedToken(Settings(SettingsMapping.ModeLan), "other-mac");

            Assert.That(paired.Token, Is.EqualTo("other-mac"));
            Assert.That(paired.TailscaleUrl, Is.EqualTo(""));
        }

        [Test]
        public void MacServerIsTheOneReceivingTheMacToken()
        {
            Assert.That(ConnectionTarget.IsMacServer("", "mac-token"), Is.False);
            Assert.That(ConnectionTarget.IsMacServer("", ""), Is.False);
            Assert.That(ConnectionTarget.IsMacServer("mac-token", "mac-token"), Is.True);
            Assert.That(ConnectionTarget.IsMacServer("custom-token", "mac-token"), Is.False);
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
