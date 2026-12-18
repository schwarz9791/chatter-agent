using System;
using System.Threading.Tasks;
using ChatterMascot.Settings;
using Newtonsoft.Json.Linq;
using UnityEngine.Networking;

namespace ChatterMascot.Net
{
    /// <summary>
    /// server の <c>GET /v1/health</c> から、Tailscale 経由のアドレス（<c>tailscale</c>）を取る。
    ///
    /// ★ 非ループバックからはトークンが要る（<c>AudioFetcher</c> と同じ <c>Authorization: Bearer</c>）。
    ///   <c>Origin</c> は付けない。
    /// ★ 載らないこともある（Tailscale を使っていない Mac）。それは失敗ではなく「教えてもらえなかった」。
    /// </summary>
    public static class TailscaleClient
    {
        /// <summary>
        /// 取れなかった（接続できない・応答が読めない・載っていない）ときは <c>null</c>。
        /// ★ トークンの値をログに出さない。呼び手は <see cref="SettingsJson.IsValidToken"/> を通した値を渡す。
        /// </summary>
        public static async Task<string> FetchAsync(string httpBase, string token, int timeoutMs)
        {
            if (!SettingsJson.IsValidToken(token)) return null;

            using (var request = UnityWebRequest.Get(httpBase + "/v1/health"))
            {
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Authorization", "Bearer " + token);
                // UnityWebRequest.timeout は秒単位の int。0 は「無制限」なので必ず 1 以上にする
                request.timeout = Math.Max(1, (int)Math.Ceiling(timeoutMs / 1000.0));

                try
                {
                    await AudioFetcher.SendAsync(request);
                }
                catch (Exception)
                {
                    return null;
                }

                if (request.result != UnityWebRequest.Result.Success || request.responseCode != 200) return null;
                return Parse(request.downloadHandler != null ? request.downloadHandler.text : null);
            }
        }

        /// <summary>
        /// 応答の本文からアドレスを取り出す<b>純粋関数</b>。
        /// 文字列で、<see cref="ServerUrl.IsTailscaleUrl"/> を満たすときだけ採る。それ以外は <c>null</c>。
        /// </summary>
        public static string Parse(string body)
        {
            JObject root;
            try
            {
                root = JObject.Parse(body ?? "");
            }
            catch (Exception)
            {
                return null;
            }

            var value = root["tailscale"];
            if (value == null || value.Type != JTokenType.String) return null;
            var url = value.Value<string>().Trim();
            return ServerUrl.IsTailscaleUrl(url) ? url : null;
        }
    }
}
