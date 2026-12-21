using System;
using System.Threading.Tasks;
using ChatterMascot.Net;
using ChatterMascot.Settings;
using ChatterMascot.Vrm;
using UnityEngine;

namespace ChatterMascot.Xr
{
    /// <summary>
    /// サーバーに繋がるたびに、サーバーが教える Tailscale 経由のアドレスを設定へ覚える
    /// （→ <see cref="MascotSettings.TailscaleUrl"/>）。覚えると設定パネルの繋ぎ方に <c>tailscale</c> が出る。
    ///
    /// ★ <b>今の接続先が Mac のときだけ</b>（→ <see cref="ConnectionTarget.IsMacServer"/>）。繋ぎ方ではなく、
    ///   送っているトークンが Mac のものかで決める（<c>custom</c> で Mac を指していても覚えられる）。
    ///   別のホストへは聞かず、トークンも渡さない。
    /// ★ 待っている間に接続先かトークンが替わっていたら、結果を捨てる（再ペアリング後に前の Mac のアドレスを書かない）。
    /// ★ 取れなかったときは覚えている値を消さない（Tailscale を一時的に止めているだけかもしれない）。
    /// ★ <see cref="XrSettingsBridge.WatchConnection"/> はパネルを開いている間しか動かないので、別に見張る。
    /// ★ 失敗はログだけ。端末への通知は、使う人が打てる手が無いので出さない。
    /// </summary>
    public sealed class TailscaleMemo : MonoBehaviour
    {
        private const int TimeoutMs = 5000;

        private MascotRunner _runner;
        private bool _wasConnected;

        private void Update()
        {
            if (_runner == null) _runner = FindFirstObjectByType<MascotRunner>();
            if (_runner == null) return;

            var connected = _runner.ServerConnected;
            var arrived = connected && !_wasConnected;
            _wasConnected = connected;
            if (arrived) _ = RememberAsync(_runner);
        }

        private async Task RememberAsync(MascotRunner runner)
        {
            try
            {
                var host = MascotSettingsHost.Instance;
                if (host == null) return;

                var serverUrl = runner.ServerUrl;
                var token = runner.ServerToken;
                if (!ConnectionTarget.IsMacServer(token, host.Current.Token)) return;

                var url = await TailscaleClient.FetchAsync(ServerUrl.ToHttpBase(serverUrl), token, TimeoutMs);
                if (this == null || runner == null || host == null) return;
                if (runner.ServerUrl != serverUrl || runner.ServerToken != token || host.Current.Token != token) return;
                if (url == null)
                {
                    Debug.Log("[Mascot] Server did not report a Tailscale address");
                    return;
                }

                var current = host.Current;
                if (current.TailscaleUrl == url) return;

                host.Apply(current.WithTailscaleUrl(url));
                Debug.Log("[Mascot] Remembered the Tailscale address of the server");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Mascot] Failed to read the Tailscale address: " + e.Message);
            }
        }
    }
}
