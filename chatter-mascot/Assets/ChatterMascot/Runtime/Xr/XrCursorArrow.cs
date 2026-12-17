using System.Collections.Generic;
using UnityEngine;

namespace ChatterMascot.Xr
{
    /// <summary>
    /// Mac を操作している間のカーソル（矢じり型）の輪郭。描画に依存しない計算。
    /// 座標は x が右、y が下。先端が指す点を原点に置き、本体は右下へ伸びる。
    /// 塗りと縁は同じ芯を別の距離で広げたもの（角が丸くなる）。
    /// </summary>
    public static class XrCursorArrow
    {
        // ── 見た目の既定値（実測値ではない） ─────────────────

        /// <summary>塗りの角の丸み。</summary>
        public const float CornerRadius = 0.06f;

        /// <summary>縁の太さ。</summary>
        public const float BorderWidth = 0.05f;

        /// <summary>軸が下へ向かう方向から右へ傾く角度（度）。</summary>
        private const float AxisDegrees = 30f;

        private const int ArcSteps = 4;

        /// <summary>扇の中心を、先端から軸に沿って置く距離。</summary>
        private const float FanCenterAlong = 0.4f;

        // 芯（凹の四角形）。先端・右の翼・くぼみ・左の翼の順で、x 右・y 下のまま正の向きに並ぶ。
        // 要素は (軸に沿った距離, 軸に直交する距離)。
        private static readonly (float along, float across)[] Core =
        {
            (0f, 0f), (1f, 0.414f), (0.8f, 0f), (1f, -0.414f),
        };

        private const int TipIndex = 0;
        private const int NotchIndex = 2;

        /// <summary>軸の向き（先端から本体へ）。</summary>
        public static Vector2 Axis
        {
            get
            {
                var t = AxisDegrees * Mathf.Deg2Rad;
                return new Vector2(Mathf.Sin(t), Mathf.Cos(t));
            }
        }

        /// <summary>
        /// 芯を <paramref name="distance"/> だけ外へ広げた輪郭（正の向き）。先端の円弧のいちばん先が原点に来る。
        /// 原点の基準は常に縁の輪郭なので、塗りと縁で同じ点を指す。
        /// </summary>
        public static Vector2[] Outline(float distance)
        {
            var axis = Axis;
            var across = new Vector2(axis.y, -axis.x);
            var core = new Vector2[Core.Length];
            for (var i = 0; i < core.Length; i++) core[i] = Core[i].along * axis + Core[i].across * across;

            var shift = core[TipIndex] - axis * (CornerRadius + BorderWidth);
            var n = core.Length;
            var points = new List<Vector2>();
            for (var i = 0; i < n; i++)
            {
                var prev = core[(i + n - 1) % n];
                var next = core[(i + 1) % n];
                var e0 = (core[i] - prev).normalized;
                var e1 = (next - core[i]).normalized;
                // 正の向き（x 右・y 下で外積が正）の外向き法線
                var n0 = new Vector2(e0.y, -e0.x);
                var n1 = new Vector2(e1.y, -e1.x);
                if (i == NotchIndex)
                {
                    points.Add(core[i] + (n0 + n1) / (1f + Vector2.Dot(n0, n1)) * distance - shift);
                    continue;
                }

                var sweep = Mathf.Atan2(n0.x * n1.y - n0.y * n1.x, Vector2.Dot(n0, n1));
                var start = Mathf.Atan2(n0.y, n0.x);
                for (var k = 0; k <= ArcSteps; k++)
                {
                    var a = start + sweep * k / ArcSteps;
                    points.Add(core[i] + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * distance - shift);
                }
            }

            return points.ToArray();
        }

        /// <summary>輪郭の三角形の扇の中心（芯の軸上）。</summary>
        public static Vector2 FanCenter => Axis * (FanCenterAlong + CornerRadius + BorderWidth);

        /// <summary>
        /// 輪郭の頂点列を、<see cref="FanCenter"/> から張る扇の三角形にする。
        /// 頂点番号は <paramref name="outline"/> のあと 1 つ（扇の中心）を足した配列に対するもの。
        /// </summary>
        public static int[] FanTriangles(int outlineCount)
        {
            var triangles = new int[outlineCount * 3];
            for (var i = 0; i < outlineCount; i++)
            {
                triangles[i * 3] = outlineCount;
                triangles[i * 3 + 1] = i;
                triangles[i * 3 + 2] = (i + 1) % outlineCount;
            }

            return triangles;
        }
    }
}
