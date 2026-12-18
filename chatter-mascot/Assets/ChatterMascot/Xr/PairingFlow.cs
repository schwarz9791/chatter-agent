using System;
using System.Threading.Tasks;
using ChatterMascot.Net;
using ChatterMascot.Settings;
using ChatterMascot.Ui;
using ChatterMascot.Vrm;
using UnityEngine;

namespace ChatterMascot.Xr
{
    /// <summary>
    /// ペアリングの本体。XR の設定パネル（<see cref="XrSettingsBridge"/>）と、設定パネルの無い
    /// 端末のダイアログ（<see cref="PromptAsync"/>）が共有する。UI は呼び手が持つ。
    /// </summary>
    public static class PairingFlow
    {
        /// <summary>サーバーを LAN から探す待ち時間（秒）。</summary>
        private const float PairingDiscoverySeconds = 10f;

        /// <summary>ペアリングの要求 1 回の上限（ミリ秒）。</summary>
        private const int PairingTimeoutMs = 10000;

        /// <summary>
        /// PIN をサーバーへ送り、受け取ったトークンを保存してその場で繋ぎ直す。
        ///
        /// ★ <b>送り先と保存先は繋ぎ方で決まる</b>（→ <see cref="ConnectionTarget"/>）。<c>custom</c> は指定した接続先へ送り
        ///   <c>customToken</c> に保存する。<c>tailscale</c> は覚えた Tailscale のアドレスへ送り、<c>lan</c> は探して送る
        ///   （どちらも <c>token</c> に保存する）。<c>lan</c> は <c>serverUrl</c> を見ない。
        /// ★ <b>接続先（<c>serverUrl</c> など）は保存しない。</b> <c>lan</c> は次回の起動も探索で見つける。
        /// ★ await のたびに <paramref name="runner"/> / <paramref name="host"/> の破棄を見る。
        ///   破棄された後に進めない。
        /// </summary>
        public static async Task<PairingResult> RunAsync(MascotSettingsHost host, MascotRunner runner, string pin)
        {
            var settings = host.Current;
            var target = ConnectionTarget.Resolve(settings);
            var url = target.Url;
            // ★ 接続先が空の custom は lan と同じに動く（→ ConnectionTarget）ので、保存先も token
            var custom = !target.IsLan && settings.Mode == SettingsMapping.ModeCustom;
            if (target.IsLan)
            {
                url = await runner.FindServerForPairingAsync(PairingDiscoverySeconds);
                if (runner == null || host == null) return PairingResult.Of(PairingKind.Unreachable);
            }
            if (string.IsNullOrEmpty(url)) return PairingResult.Of(PairingKind.NotFound);

            var result = await PairingClient.ClaimAsync(ServerUrl.ToHttpBase(url), pin, PairingTimeoutMs);
            if (runner == null || host == null) return PairingResult.Of(PairingKind.Unreachable);
            if (result.Kind != PairingKind.Paired) return result;

            // ★ トークンだけ保存する。値そのものはログに出さない
            host.Apply(custom ? host.Current.WithCustomToken(result.Token) : host.Current.WithToken(result.Token));
            if (!runner.Reconnect(url, result.Token)) return PairingResult.Of(PairingKind.BadResponse);
            if (host.Current.AssetSync != SettingsMapping.AssetSyncOff) runner.TryStartAssetSync(requested: false);

            return result;
        }

        /// <summary>
        /// 設定パネルの無い端末で、ダイアログから PIN を受けてペアリングする。
        /// 取り消されるまで、失敗の理由を添えて出し直す。
        /// 開いている間に繋がったら閉じて終える（一度繋がれば接続先は合っているので、ペアリングは要らない）。
        /// </summary>
        public static async Task PromptAsync(MascotRunner runner)
        {
            try
            {
                var text = UiText.For(Application.systemLanguage);
                var reason = text.XrPairUnreachable;

                while (true)
                {
                    if (runner == null || runner.ConnectedOnce) return;

                    var typed = await PinDialog.AskAsync(
                        text.XrPair, reason + "\n\n" + text.PairingDialogMessage, text.XrPairingPin, text.XrPair,
                        text.Cancel, () => runner == null || runner.ConnectedOnce);
                    if (typed == null) return;

                    var pin = SettingsSchema.ParseTypedPin(typed);
                    if (pin == null)
                    {
                        reason = text.XrPairKeyboardInvalid;
                        continue;
                    }

                    var host = MascotSettingsHost.Instance;
                    if (runner == null || host == null) return;

                    DeviceToast.Show(text.XrPairing);
                    var result = await RunAsync(host, runner, pin);
                    if (result.Kind == PairingKind.Paired)
                    {
                        Debug.Log("[Mascot] Paired and reconnected");
                        DeviceToast.Show(PairingClient.Describe(result, text));
                        return;
                    }
                    if (runner == null || host == null) return;

                    reason = PairingClient.Describe(result, text);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Mascot] Exception in the pairing dialog: " + e);
            }
        }
    }
}
