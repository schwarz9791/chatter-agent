using System;
using System.Threading.Tasks;
using UnityEngine.Networking;

namespace ChatterMascot.Net
{
    /// <summary>接続先で何かが応答するかを、トークン無しで1回だけ確かめる。</summary>
    public static class ServerProbe
    {
        /// <summary>
        /// ★ 401 も応答として数える。ここで知りたいのは認証の成否ではなく、接続先に server が居るか。
        ///   タイムアウト・名前解決の失敗・接続拒否は <c>false</c>。例外は投げない。
        /// </summary>
        public static async Task<bool> RespondsAsync(string httpBase, int timeoutMs)
        {
            try
            {
                using (var request = UnityWebRequest.Get(httpBase + "/v1/health"))
                {
                    request.downloadHandler = new DownloadHandlerBuffer();
                    // UnityWebRequest.timeout は秒単位の int。0 は「無制限」なので必ず 1 以上にする
                    request.timeout = Math.Max(1, (int)Math.Ceiling(timeoutMs / 1000.0));
                    await AudioFetcher.SendAsync(request);
                    return request.responseCode > 0;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
