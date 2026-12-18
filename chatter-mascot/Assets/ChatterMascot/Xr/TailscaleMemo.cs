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
    /// ★ <b>繋ぎ方が <c>lan</c> か <c>tailscale</c> で、Mac のトークンがあるときだけ</b>。<c>custom</c> の接続先は
    ///   Mac ではないので、そこへ聞いても意味が無い（トークンも渡さない）。
    /// ★ 取れなかったときは覚えている値を消さない（Tailscale を一時的に止めているだけかもしれない）。
    /// ★ <see cref="XrSettingsBridge.WatchConnection"/> はパネルを開いている間しか動かないので、別に見張る。
    /// ★ 失敗はログだけ。端末への通知は、使う人が打てる手が無いので出さない。
    /// </summary>
    public sealed class TailscaleMemo : MonoBehaviour
    {
        private const int TimeoutMs = 5000;

        private MascotRunner _runner;
        private bool _wasConnected;
        private bool _running;

        private void Update()
        {
            if (_runner == null) _runner = FindFirstObjectByType<MascotRunner>();
            if (_runner == null) return;

            var connected = _runner.ServerConnected;
            var arrived = connected && !_wasConnected;
            _wasConnected = connected;
            if (arrived && !_running) _ = RememberAsync(_runner);
        }

        private async Task RememberAsync(MascotRunner runner)
        {
            _running = true;
            try
            {
                var host = MascotSettingsHost.Instance;
                if (host == null || !Applies(host.Current.Mode)) return;

                var token = runner.ServerToken;
                if (string.IsNullOrEmpty(token)) return;

                var url = await TailscaleClient.FetchAsync(ServerUrl.ToHttpBase(runner.ServerUrl), token, TimeoutMs);
                if (this == null || host == null) return;
                if (url == null)
                {
                    Debug.Log("[Mascot] Server did not report a Tailscale address");
                    return;
                }

                // ★ 待っている間に繋ぎ方が変わっていたら、今の設定で見直す
                var current = host.Current;
                if (!Applies(current.Mode) || current.TailscaleUrl == url) return;

                host.Apply(current.WithTailscaleUrl(url));
                Debug.Log("[Mascot] Remembered the Tailscale address of the server");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Mascot] Failed to read the Tailscale address: " + e.Message);
            }
            finally
            {
                if (this != null) _running = false;
            }
        }

        private static bool Applies(string mode)
        {
            return mode == SettingsMapping.ModeLan || mode == SettingsMapping.ModeTailscale;
        }
    }
}
