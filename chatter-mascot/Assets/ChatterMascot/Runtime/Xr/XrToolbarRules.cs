using UnityEngine;

namespace ChatterMascot.Xr
{
    /// <summary>
    /// 板の下のツールバー（アプリ一覧・整列・閉じる）の配置と当たり判定。板と同じ向きで、下の辺の帯のさらに外側の
    /// 真ん中に置く。座標は板のローカル（m）。<b>純粋関数。</b>
    /// </summary>
    public static class XrToolbarRules
    {
        /// <summary>ボタンの見た目の一辺（m）。板の大きさによらず固定。既定値。</summary>
        public const float ButtonSize = 0.07f;

        /// <summary>ボタンの間の隙間（m）。当たりの区画はボタンにこの隙間を足した正方形で、隙間なく並べる。既定値。</summary>
        public const float ButtonGap = 0.02f;

        private const float Tile = ButtonSize + ButtonGap;

        /// <summary>板の下端からツールバーの下端までの張り出し（m）。帯とボタンの区画の分。</summary>
        public const float Overhang = XrBoardRules.BandWidth + Tile;

        private static readonly BoardPart[] Order = { BoardPart.ToolbarApps, BoardPart.ToolbarArrange, BoardPart.ToolbarClose };

        public static bool IsToolbar(BoardPart part) =>
            part == BoardPart.ToolbarApps || part == BoardPart.ToolbarArrange || part == BoardPart.ToolbarClose;

        /// <summary>
        /// ボタンの中心。出すボタンだけが左から「アプリ一覧」「整列」「閉じる」の順に、真ん中に寄って並ぶ
        /// （「閉じる」は常に出す）。出さないボタン・ボタンでない部位なら原点。
        /// </summary>
        public static Vector2 ButtonCenter(Vector2 boardSize, BoardPart button, bool showApps, bool showArrange)
        {
            var index = 0;
            var count = 0;
            var found = false;
            foreach (var part in Order)
            {
                if (part == BoardPart.ToolbarApps && !showApps) continue;
                if (part == BoardPart.ToolbarArrange && !showArrange) continue;
                if (part == button)
                {
                    index = count;
                    found = true;
                }
                count++;
            }
            if (!found) return Vector2.zero;

            var y = -(boardSize.y * 0.5f + XrBoardRules.BandWidth + Tile * 0.5f);
            return new Vector2((index - (count - 1) * 0.5f) * Tile, y);
        }

        /// <summary>板のローカル座標の点が、どのボタンの区画か。区画は帯のすぐ外側から始まる。</summary>
        public static BoardPart ButtonAt(Vector2 local, Vector2 boardSize, bool showApps, bool showArrange)
        {
            foreach (var part in Order)
            {
                if (part == BoardPart.ToolbarApps && !showApps) continue;
                if (part == BoardPart.ToolbarArrange && !showArrange) continue;
                if (InTile(local, ButtonCenter(boardSize, part, showApps, showArrange))) return part;
            }
            return BoardPart.None;
        }

        /// <summary>レイが板の平面のどのボタンに当たるか。ボタンでなければ <see cref="BoardPart.None"/>。</summary>
        public static BoardPart Pick(
            Ray ray, Vector3 center, Quaternion rotation, Vector2 boardSize, bool showApps, bool showArrange, out float distance)
        {
            distance = 0f;
            if (!XrBoardRules.TryPlanePoint(ray, center, rotation, out var point)) return BoardPart.None;
            var local = Quaternion.Inverse(rotation) * (point - center);
            var part = ButtonAt(new Vector2(local.x, local.y), boardSize, showApps, showArrange);
            if (part != BoardPart.None) distance = Vector3.Distance(ray.origin, point);
            return part;
        }

        private static bool InTile(Vector2 local, Vector2 center) =>
            Mathf.Abs(local.x - center.x) <= Tile * 0.5f && Mathf.Abs(local.y - center.y) <= Tile * 0.5f;
    }
}
