using System;
using System.Collections.Generic;
using UnityEngine;

namespace ChatterMascot.Xr
{
    [Serializable]
    public sealed class ShareWindow
    {
        public long id;
        public string title;

        /// <summary>もう板になっている。選べない。</summary>
        public bool shared;
    }

    [Serializable]
    public sealed class ShareApp
    {
        public string name;
        public string icon;
        /// <summary>開くためのバンドル ID。空なら開けない。</summary>
        public string app;
        public ShareWindow[] windows;

        /// <summary>ディスプレイのまとまり。<see cref="windows"/> はディスプレイを指す。</summary>
        [NonSerialized] public bool isDisplays;
    }

    [Serializable]
    public sealed class ShareDisplay
    {
        public long id;
        public string name;

        /// <summary>もう板になっている。選べない。</summary>
        public bool shared;
    }

    /// <summary>ホストが送るアプリ・ウインドウ・ディスプレイの一覧（種別 11 の本文。→ docs/protocol.md「共有するウインドウを選ぶ」）。</summary>
    [Serializable]
    public sealed class ShareWindowList
    {
        public bool denied;
        public ShareApp[] apps;
        public ShareDisplay[] displays;
    }

    /// <summary>ホストとの繋がりの、共有パネルから見た区別。</summary>
    public enum ShareLink
    {
        Disconnected,
        Connected,
        Sharing,
    }

    /// <summary>
    /// 共有するものを選ぶパネルの、描画に依存しない部分。<b>純粋関数。</b>
    /// 座標は、棚の左上を原点に右・下を正とするピクセル。
    /// </summary>
    public static class XrShareRules
    {
        // ScreenReceiver の状態定数
        private const int ReadyState = 3;
        private const int StreamingState = 4;
        private const int ConnectedState = 6;

        public static ShareLink LinkOf(int receiverState)
        {
            if (receiverState == ReadyState || receiverState == StreamingState) return ShareLink.Sharing;
            return receiverState == ConnectedState ? ShareLink.Connected : ShareLink.Disconnected;
        }

        /// <summary>
        /// 一覧を読む。壊れた本文は null。欠けたキーは空として扱う（ウインドウの無いアプリも残す）。
        /// </summary>
        public static ShareWindowList Parse(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;

            ShareWindowList list;
            try
            {
                list = JsonUtility.FromJson<ShareWindowList>(json);
            }
            catch (ArgumentException)
            {
                return null;
            }
            if (list == null) return null;

            var apps = new System.Collections.Generic.List<ShareApp>();
            foreach (var app in list.apps ?? new ShareApp[0])
            {
                if (app == null) continue;
                app.windows = app.windows ?? new ShareWindow[0];
                app.app = app.app ?? "";
                app.name = app.name ?? "";
                app.icon = app.icon ?? "";
                foreach (var window in app.windows)
                {
                    if (window != null) window.title = window.title ?? "";
                }
                apps.Add(app);
            }
            list.apps = apps.ToArray();
            list.displays = Array.FindAll(list.displays ?? new ShareDisplay[0], d => d != null);
            foreach (var display in list.displays) display.name = display.name ?? "";
            return list;
        }

        /// <summary>
        /// 棚に並べる並び。ディスプレイがあれば、まとめて 1 つのアプリ <paramref name="name"/> にして先頭に付ける。
        /// </summary>
        public static ShareApp[] WithDisplays(ShareWindowList list, string name)
        {
            if (list.displays.Length == 0) return list.apps;

            var apps = new ShareApp[list.apps.Length + 1];
            apps[0] = new ShareApp
            {
                name = name,
                icon = "",
                app = "",
                windows = Array.ConvertAll(list.displays, d => new ShareWindow { id = d.id, title = d.name, shared = d.shared }),
                isDisplays = true,
            };
            list.apps.CopyTo(apps, 1);
            return apps;
        }

        public static bool SharingDisplay(ShareWindowList list)
        {
            return list != null && Array.Exists(list.displays, d => d.shared);
        }

        /// <summary>
        /// 前回の共有のうち、一覧に残っていてまだ板になっていないウインドウの ID。控えた順のまま。
        /// ID は Mac を起動し直すと振り直されるので、控えたアプリ名と同じ名前のアプリの下にあるものだけ数える。
        /// </summary>
        public static long[] Restorable(IReadOnlyList<(long Id, string App)> lastShares, ShareWindowList list)
        {
            var result = new List<long>();
            if (lastShares == null || list == null || list.denied) return result.ToArray();
            foreach (var (id, appName) in lastShares)
            {
                if (result.Contains(id)) continue;
                foreach (var app in list.apps)
                {
                    if (app.name != appName) continue;
                    var found = false;
                    foreach (var window in app.windows)
                    {
                        if (window.id != id) continue;
                        found = !window.shared;
                        break;
                    }
                    if (found)
                    {
                        result.Add(id);
                        break;
                    }
                }
            }
            return result.ToArray();
        }

        /// <summary>前回の共有の控え（<see cref="ParseLastShares"/> が読む形）。</summary>
        public static string SerializeLastShares(IReadOnlyList<(long Id, string App)> shares)
        {
            var entries = new LastShareEntry[shares.Count];
            for (var i = 0; i < entries.Length; i++) entries[i] = new LastShareEntry { id = shares[i].Id, app = shares[i].App };
            return JsonUtility.ToJson(new LastShareFile { shares = entries });
        }

        /// <summary>壊れている・空のときは空。アプリ名が無い・ID が正でない項目は捨てる。</summary>
        public static List<(long Id, string App)> ParseLastShares(string json)
        {
            var result = new List<(long Id, string App)>();
            if (string.IsNullOrEmpty(json)) return result;
            LastShareFile file;
            try
            {
                file = JsonUtility.FromJson<LastShareFile>(json);
            }
            catch (ArgumentException)
            {
                return result;
            }
            if (file == null || file.shares == null) return result;
            foreach (var entry in file.shares)
            {
                if (entry == null || entry.id <= 0 || string.IsNullOrEmpty(entry.app)) continue;
                result.Add((entry.id, entry.app));
            }
            return result;
        }

        [Serializable]
        private sealed class LastShareFile
        {
            public LastShareEntry[] shares;
        }

        [Serializable]
        private sealed class LastShareEntry
        {
            public long id;
            public string app;
        }

        /// <summary>アプリを開く依頼の、その後の成り行き。</summary>
        public enum OpenOutcome
        {
            Waiting,
            Started,
            TimedOut,
        }

        /// <summary>依頼の時点から現れた板の数が増えていれば始まり、増えないまま <paramref name="timeout"/> 秒経てば時間切れ。</summary>
        // ponytail: 依頼と結果を結びつける種別が無いので、待つ間に別の理由で板が現れても（ピッカーでの別の共有の開始など）「始まった」とみなす。きっちり分けるなら、プロトコルで依頼に応える
        public static OpenOutcome OpenProgress(int appearedAtRequest, int appearedNow, float elapsed, float timeout)
        {
            if (appearedNow != appearedAtRequest) return OpenOutcome.Started;
            return elapsed >= timeout ? OpenOutcome.TimedOut : OpenOutcome.Waiting;
        }

        /// <summary>
        /// ウインドウの行の表示名。タイトルが空ならアプリ名と通し番号（1 始まり）。
        /// </summary>
        public static string WindowLabel(string appName, string title, int index)
        {
            return string.IsNullOrWhiteSpace(title) ? appName + " " + (index + 1) : title;
        }

        /// <summary>
        /// <paramref name="measure"/>（文字列の描画幅）が <paramref name="maxWidth"/> に収まるよう、末尾を「…」に置き換える。
        /// 収まるならそのまま返す。
        /// </summary>
        public static string Ellipsize(string text, float maxWidth, Func<string, float> measure)
        {
            if (string.IsNullOrEmpty(text) || measure(text) <= maxWidth) return text;

            var low = 0;
            var high = text.Length;
            while (low < high)
            {
                var mid = (low + high + 1) / 2;
                if (measure(text.Substring(0, mid) + "…") <= maxWidth) low = mid;
                else high = mid - 1;
            }
            // サロゲートペアを割らない
            if (low > 0 && char.IsHighSurrogate(text[low - 1])) low--;
            return text.Substring(0, low) + "…";
        }

        /// <summary>棚の 1 行に並ぶ数。幅に 1 つも入らなくても 1。</summary>
        public static int Columns(float width, float cellWidth)
        {
            return Mathf.Max(1, Mathf.FloorToInt(width / cellWidth));
        }

        public static int Rows(int count, int columns)
        {
            return count <= 0 ? 0 : (count + columns - 1) / columns;
        }

        /// <summary>セル <paramref name="index"/> の左上。各行は棚の幅の中で左右中央に寄せる。</summary>
        public static Vector2 CellOrigin(int index, int columns, float width, float cellWidth, float cellHeight)
        {
            var margin = (width - columns * cellWidth) * 0.5f;
            return new Vector2(margin + index % columns * cellWidth, index / columns * cellHeight);
        }

        /// <summary>点が指すセルの番号。セルの外・個数を超えた空きは -1。</summary>
        public static int HitIndex(Vector2 point, int count, int columns, float width, float cellWidth, float cellHeight)
        {
            var margin = (width - columns * cellWidth) * 0.5f;
            var x = point.x - margin;
            if (x < 0f || point.y < 0f) return -1;

            var column = Mathf.FloorToInt(x / cellWidth);
            var row = Mathf.FloorToInt(point.y / cellHeight);
            if (column >= columns) return -1;

            var index = row * columns + column;
            return index < count ? index : -1;
        }
    }
}
