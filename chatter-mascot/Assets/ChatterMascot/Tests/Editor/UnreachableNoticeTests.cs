using ChatterMascot.Ui;
using NUnit.Framework;

namespace ChatterMascot.Tests
{
    /// <summary>
    /// 繋がらないときの案内の選び方（<see cref="UnreachableNotices.Decide"/>）。
    ///
    /// ★ トークンがある、または一度繋がっていれば、ペアリングではなく再起動を案内する。
    /// </summary>
    [TestFixture]
    public sealed class UnreachableNoticeTests
    {
        [TestCase(false, false, false, false, UnreachableNotice.PairingToast)]
        [TestCase(false, false, true, false, UnreachableNotice.PairingPrompt)]
        [TestCase(false, false, false, true, UnreachableNotice.PairingToast)]
        [TestCase(false, false, true, true, UnreachableNotice.PairingPrompt)]
        [TestCase(false, true, false, false, UnreachableNotice.ServerDown)]
        [TestCase(false, true, true, false, UnreachableNotice.ServerDown)]
        [TestCase(true, false, false, false, UnreachableNotice.ServerDown)]
        [TestCase(true, false, true, false, UnreachableNotice.ServerDown)]
        [TestCase(true, true, true, false, UnreachableNotice.ServerDown)]
        [TestCase(false, true, false, true, UnreachableNotice.TargetDown)]
        [TestCase(false, true, true, true, UnreachableNotice.TargetDown)]
        [TestCase(true, false, false, true, UnreachableNotice.TargetDown)]
        [TestCase(true, false, true, true, UnreachableNotice.TargetDown)]
        [TestCase(true, true, true, true, UnreachableNotice.TargetDown)]
        public void DecidePicksNotice(bool hasToken, bool connectedOnce, bool canPrompt, bool fixedTarget, UnreachableNotice expected)
        {
            Assert.AreEqual(expected, UnreachableNotices.Decide(hasToken, connectedOnce, canPrompt, fixedTarget));
        }

        [TestCase(UnreachableNotice.PairingToast, false, false)]
        [TestCase(UnreachableNotice.PairingPrompt, false, false)]
        [TestCase(UnreachableNotice.PairingToast, true, true)]
        [TestCase(UnreachableNotice.PairingPrompt, true, true)]
        [TestCase(UnreachableNotice.ServerDown, true, false)]
        [TestCase(UnreachableNotice.TargetDown, true, false)]
        [TestCase(UnreachableNotice.TargetDown, false, false)]
        public void ProbeOnlyForPairingNoticesOfAFixedTarget(UnreachableNotice decided, bool fixedTarget, bool expected)
        {
            Assert.AreEqual(expected, UnreachableNotices.NeedsProbe(decided, fixedTarget));
        }

        [TestCase(UnreachableNotice.PairingToast, true, UnreachableNotice.PairingToast)]
        [TestCase(UnreachableNotice.PairingToast, false, UnreachableNotice.AddressUnreachable)]
        [TestCase(UnreachableNotice.PairingPrompt, true, UnreachableNotice.PairingPrompt)]
        [TestCase(UnreachableNotice.PairingPrompt, false, UnreachableNotice.AddressUnreachable)]
        [TestCase(UnreachableNotice.ServerDown, true, UnreachableNotice.ServerDown)]
        [TestCase(UnreachableNotice.ServerDown, false, UnreachableNotice.ServerDown)]
        public void RefineChangesOnlyPairingNotices(UnreachableNotice decided, bool responds, UnreachableNotice expected)
        {
            Assert.AreEqual(expected, UnreachableNotices.Refine(decided, responds));
        }

        [Test]
        public void ToastTextsFitTwoLines()
        {
            foreach (var text in new[] { UiText.Ja, UiText.En })
            {
                var toasts = new[]
                {
                    text.PairingNeededToast, text.ServerUnreachableToast, text.ServerNotFoundToast,
                    text.AddressUnreachableToast, text.TargetUnreachableToast, text.UpdateAvailableToast("1.2.3"), text.XrScreenCertChanged,
                    text.XrScreenApprove("123456"), text.XrMicOn, text.XrMicOff, text.XrMicPermissionDenied,
                    text.XrPairing, text.XrPairDone, text.XrWidgetModelFailed("sample"),
                };
                foreach (var toast in toasts)
                {
                    Assert.LessOrEqual(toast.Split('\n').Length, 2, toast);
                }
            }
        }

        [TestCase(0, false, false)]
        [TestCase(0, true, false)]
        [TestCase(1, true, true)]
        [TestCase(1, false, false)]
        [TestCase(4, false, false)]
        [TestCase(5, false, true)]
        public void ShouldNotifyByThreshold(int failures, bool switchedByUser, bool expected)
        {
            Assert.AreEqual(expected, UnreachableNotices.ShouldNotify(failures, switchedByUser, 5));
        }
    }
}
