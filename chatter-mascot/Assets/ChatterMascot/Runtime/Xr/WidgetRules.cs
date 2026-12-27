using System;
using System.Globalization;
using UnityEngine;

namespace ChatterMascot.Xr
{
    /// <summary>ウィジェットの表示の文字列・モデルの縮尺・歩行の障害物。<b>純粋。</b></summary>
    public static class WidgetRules
    {
        // ★ 端末の言語によらず同じ表記にする
        public static string Time(DateTime now) => now.ToString("HH:mm", CultureInfo.InvariantCulture);

        public static string Date(DateTime now) => now.ToString("M/d ddd", CultureInfo.InvariantCulture);

        /// <summary>モデルの縮尺。キャラの身長と釣り合わせる。基準が無い・身長が分からなければ原寸。</summary>
        public static float ModelScale(float characterHeightMeters, float? fitHeight)
        {
            if (!fitHeight.HasValue || !float.IsFinite(characterHeightMeters) || characterHeightMeters <= 0f) return 1f;
            return characterHeightMeters / fitHeight.Value;
        }

        /// <summary>キャラの身長に対する体の半径。</summary>
        public const float BodyRadiusRatio = 0.12f;

        /// <summary>置いたものの当たり（ワールド）が歩くキャラの体の高さに掛かるなら、床の上の障害物にする。</summary>
        public static bool TryObstacle(
            Vector3 boxCenter, Vector3 boxSize, float yawDegrees, float floorY, float characterHeightMeters,
            out WalkObstacle obstacle)
        {
            obstacle = default;
            if (!float.IsFinite(characterHeightMeters) || characterHeightMeters <= 0f) return false;
            var half = boxSize / 2f;
            if (boxCenter.y + half.y <= floorY || boxCenter.y - half.y >= floorY + characterHeightMeters) return false;

            obstacle = new WalkObstacle(
                new Vector2(boxCenter.x, boxCenter.z), new Vector2(half.x, half.z), yawDegrees,
                characterHeightMeters * BodyRadiusRatio);
            return true;
        }

        /// <summary>頭に乗せる範囲の半径の下限（m）。小さいキャラクターでも狙えるように。</summary>
        public const float HeadRadiusMin = 0.06f;

        /// <summary>
        /// 離したら頭に乗る位置か。頭頂を中心にした縦の円柱で、上には限りが無い（落ちてきて頭に当たる）。
        /// 下は、頭に少し重ねて離しても乗るだけの遊びを取る。
        /// </summary>
        public static bool IsOverHead(Vector3 position, Vector3 headTop, float characterHeightMeters)
        {
            var radius = Mathf.Max(HeadRadiusMin, characterHeightMeters * 0.25f);
            var offset = new Vector2(position.x - headTop.x, position.z - headTop.z);
            return offset.magnitude <= radius && position.y >= headTop.y - radius;
        }
    }
}
