using UnityEngine;

namespace ChatterMascot.Xr
{
    /// <summary>レイが 1 枚の板に当たった結果と、ほかの板との前後を決めるのに要る板の姿。</summary>
    public readonly struct BoardHit
    {
        public readonly BoardPart Part;

        /// <summary>レイの始点から当たった点までの距離（m）。</summary>
        public readonly float Distance;

        /// <summary>当たった点が、板の中身から外へどれだけ出ているか（m）。中身と、ツールバーのボタンは 0。</summary>
        public readonly float Overhang;

        /// <summary>板の中心。</summary>
        public readonly Vector3 Position;

        public readonly Vector2 Size;

        /// <summary>描画の重なり順。大きいほど手前。</summary>
        public readonly int Order;

        public BoardHit(BoardPart part, float distance, float overhang, Vector3 position, Vector2 size, int order)
        {
            Part = part;
            Distance = distance;
            Overhang = overhang;
            Position = position;
            Size = size;
            Order = order;
        }
    }

    /// <summary>
    /// レイが複数の板に当たったとき、どの板を指しているとするか。描画に依存しない判断。
    /// 前後のある板どうしは、外周の帯も含めて手前の板を取る（奥の板に譲ると、手前の板を動かせない）。
    /// 同じくらいの距離に並んだ板どうしは、見えない帯が隣の中身やハンドルを奪わないよう、帯が譲る。
    /// </summary>
    public static class XrBoardPick
    {
        /// <summary>
        /// 中身どうしが重なっていない板に、前後があるとみなす距離の差（遠い方の距離に対する割合）。
        /// 差の長さで決めると、並びのまま奥へ動かした板にも前後があることになる。
        /// </summary>
        public const float FrontRatio = 0.1f;

        /// <summary>当たった先が、その奥のものを隠して見えなくするか。</summary>
        public static bool HidesBehind(BoardPart part) =>
            part == BoardPart.Body || part == BoardPart.Corner || part == BoardPart.Side || XrToolbarRules.IsToolbar(part);

        /// <summary>候補が、今の最良より優先されるか。最良が <see cref="BoardPart.None"/> なら、当たっている候補が優先される。</summary>
        /// <param name="viewer">見ている人の位置。中身どうしの重なりと、板の遠近をここから見る。</param>
        public static bool IsFront(Vector3 viewer, in BoardHit candidate, in BoardHit best)
        {
            if (candidate.Part == BoardPart.None) return false;
            if (best.Part == BoardPart.None) return true;

            // ★ 中身どうしが重なっていれば、見えている前後に合わせる。描画の前後は、同じくらいの距離では距離の順と限らない
            if (XrBoardLayout.Overlaps(viewer, candidate.Position, candidate.Size, best.Position, best.Size, 0f))
                return candidate.Order > best.Order;

            var nearer = Nearer(viewer, candidate, best);
            if (nearer > FrontRatio) return true;
            if (nearer < -FrontRatio) return false;

            var candidateHides = HidesBehind(candidate.Part);
            if (candidateHides != HidesBehind(best.Part)) return candidateHides;
            // 板の間の隙間は、近い方の板のものにする
            if (candidate.Overhang != best.Overhang) return candidate.Overhang < best.Overhang;
            return candidate.Distance < best.Distance;
        }

        /// <summary>
        /// 候補がどれだけ手前か（遠い方の距離に対する割合。奥なら負）。板の中心と、指している所の両方で手前のときだけ値を持つ。
        /// ★ 片方だけでは、横に並べた板にも前後があることになる。大きさの違う板は指している所の距離が、
        ///   並びのまま奥へ動かした板は中心の距離がずれる。
        /// </summary>
        private static float Nearer(Vector3 viewer, in BoardHit candidate, in BoardHit best)
        {
            var center = NearerRatio(Vector3.Distance(viewer, candidate.Position), Vector3.Distance(viewer, best.Position));
            var aimed = NearerRatio(candidate.Distance, best.Distance);
            if (center > 0f != aimed > 0f) return 0f;
            return center > 0f ? Mathf.Min(center, aimed) : Mathf.Max(center, aimed);
        }

        private static float NearerRatio(float distance, float other) =>
            (other - distance) / Mathf.Max(Mathf.Max(distance, other), 1e-4f);
    }
}
