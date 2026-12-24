using System.Collections.Generic;
using UnityEngine;

namespace ChatterMascot.Xr
{
    /// <summary>板 1 枚の置き場所（中心・向き・大きさ m）。</summary>
    public readonly struct BoardFootprint
    {
        public readonly Vector3 Position;
        public readonly Quaternion Rotation;
        public readonly Vector2 Size;

        public BoardFootprint(Vector3 position, Quaternion rotation, Vector2 size)
        {
            Position = position;
            Rotation = rotation;
            Size = size;
        }
    }

    /// <summary>複数の板の置き方（枠への配置・隣への配置・前後の順位）。<b>純粋関数。</b></summary>
    public static class XrBoardLayout
    {
        /// <summary>同時に出せる板の数。ホストの上限と同じ。</summary>
        public const int MaxBoards = 5;

        /// <summary>板どうしの隙間（m）。並べた直後の帯が隣の板の中身に掛からないよう、帯の幅にそろえる。</summary>
        public const float BoardGap = XrBoardRules.BandWidth;

        private const float Epsilon = 1e-4f;

        /// <summary>
        /// 見ている人を中心にした円の上で、<paramref name="source"/> の右隣に置く新しい板の姿勢。
        /// 距離と高さは元の板と同じで、水平のまま見ている人の方を向く。
        /// 重なる板があれば、その右へ回す（角度の範囲と高さの範囲の両方が重なる板だけを見る）。
        /// </summary>
        public static (Vector3 position, Quaternion rotation) NextTo(
            Vector3 viewer, BoardFootprint source, Vector2 size, IReadOnlyList<BoardFootprint> others)
        {
            var distance = Mathf.Max(Flat(source.Position - viewer).magnitude, Epsilon);
            var sourceYaw = YawOf(source.Position - viewer);
            var gap = Mathf.Atan(BoardGap / distance);
            var half = Mathf.Atan(size.x * 0.5f / distance);

            // 元の板の向きを 0 とした、新しい板の中心の角度（右が正）
            var yaw = Mathf.Atan(source.Size.x * 0.5f / distance) + gap + half;

            // 1 回回すたびに 1 枚ぶん必ず右へ抜けるので、板の数 + 1 回で収まる
            for (var pass = 0; pass <= others.Count; pass++)
            {
                var moved = false;
                foreach (var other in others)
                {
                    if (Mathf.Abs(other.Position.y - source.Position.y) >= (size.y + other.Size.y) * 0.5f) continue;

                    var otherDistance = Mathf.Max(Flat(other.Position - viewer).magnitude, Epsilon);
                    var otherYaw = Mathf.DeltaAngle(sourceYaw * Mathf.Rad2Deg, YawOf(other.Position - viewer) * Mathf.Rad2Deg) * Mathf.Deg2Rad;
                    var otherHalf = Mathf.Atan(other.Size.x * 0.5f / otherDistance);
                    if (yaw - half >= otherYaw + otherHalf + gap - Epsilon) continue;
                    if (yaw + half <= otherYaw - otherHalf - gap + Epsilon) continue;
                    yaw = otherYaw + otherHalf + gap + half;
                    moved = true;
                }
                if (!moved) break;
            }

            var direction = new Vector3(Mathf.Sin(sourceYaw + yaw), 0f, Mathf.Cos(sourceYaw + yaw));
            var position = new Vector3(viewer.x, source.Position.y, viewer.z) + direction * distance;
            return (position, Quaternion.LookRotation(direction, Vector3.up));
        }

        /// <summary>
        /// 全部の板を、視線の正面を中心に、見ている人から同じ距離で並べ直した姿勢。
        /// 入力は並びの順の板の大きさで、出力はその先頭から <see cref="MaxBoards"/> 枚までの姿勢（同じ並び）。
        /// 正面の基準と目の高さは <see cref="XrBoardRules.InitialPose"/> と同じ。枠の置き方は <see cref="Slot"/>。
        /// 2 枚のときは境目が正面に来る。
        /// </summary>
        public static (Vector3 position, Quaternion rotation)[] Row(
            Vector3 viewer, Vector3 viewerForward, IReadOnlyList<Vector2> sizes)
        {
            var count = Mathf.Min(sizes.Count, MaxBoards);
            var result = new (Vector3, Quaternion)[count];
            if (count == 0) return result;

            var (_, facing) = XrBoardRules.InitialPose(viewer, viewerForward);
            var forward = facing * Vector3.forward;
            var yaw = Mathf.Atan2(forward.x, forward.z);
            return Fill(viewer, yaw, 0f, XrBoardRules.DefaultDistance, sizes);
        }

        /// <summary>
        /// 中心の板（枠 0）の位置を基準に、全部の板を並べ直した姿勢。基準は <see cref="Around"/> と同じ
        /// （見ている人から見た水平の角度・仰角・距離）で、枠 0 は中心の板のその場に残り、ほかの枠は同じ距離で周りに並ぶ。
        /// 2 枚のときは、中心の点を境目にして左右に分ける（枠 0 をその場に残すなら、中心に <see cref="SeamOf"/> を渡す）。
        /// 入力は並びの順の板の大きさで、出力はその先頭から <see cref="MaxBoards"/> 枚までの姿勢（同じ並び）。
        /// </summary>
        public static (Vector3 position, Quaternion rotation)[] Arrange(
            Vector3 viewer, Vector3 centerPosition, IReadOnlyList<Vector2> sizes)
        {
            if (sizes.Count == 0) return new (Vector3, Quaternion)[0];
            var (yaw, elevation, distance) = ReferenceOf(viewer, centerPosition);
            return Fill(viewer, yaw, elevation, distance, sizes);
        }

        /// <summary>2 枚の並びで、枠 0 の板が <paramref name="position"/> に来る境目の点。</summary>
        public static Vector3 SeamOf(Vector3 viewer, Vector3 position, Vector2 size)
        {
            var (yaw, elevation, distance) = ReferenceOf(viewer, position);
            return viewer + DirectionOf(yaw - FromSeam(distance, elevation, size * 0.5f), elevation) * distance;
        }

        private static (Vector3 position, Quaternion rotation)[] Fill(
            Vector3 viewer, float yaw, float elevation, float distance, IReadOnlyList<Vector2> sizes)
        {
            var result = new (Vector3, Quaternion)[Mathf.Min(sizes.Count, MaxBoards)];
            for (var i = 0; i < result.Length; i++) result[i] = Slot(viewer, yaw, elevation, distance, i, sizes);
            return result;
        }

        /// <summary>中心の板を見ている人から見た、水平の角度・仰角・距離。枠の並びの基準。</summary>
        private static (float yaw, float elevation, float distance) ReferenceOf(Vector3 viewer, Vector3 centerPosition)
        {
            var offset = centerPosition - viewer;
            return (YawOf(offset), Mathf.Atan2(offset.y, Flat(offset).magnitude), Mathf.Max(offset.magnitude, Epsilon));
        }

        /// <summary>
        /// 枠 <paramref name="slot"/> の姿勢。枠 0 が中心（水平の角度 <paramref name="yaw"/>・仰角 <paramref name="elevation"/>）、
        /// 枠 1 がその左隣、枠 2 が右隣。上の段は、5 枚未満なら枠 3 が中央の真上、5 枚以上なら枠 3 が左上・枠 4 が右上で境目が中央の上。
        /// 2 枚のときは、境目が <paramref name="yaw"/> になるよう枠 0 を右、枠 1 を左に置く。
        /// どの板も見ている人から <paramref name="distance"/> の距離で、こちらを向く。
        /// <paramref name="sizes"/> は枠の順の板の大きさ。自分の枠と、並びに関わる枠の分だけ読む（無い枠は 0 として扱う）。
        /// 上の段は、枠 0〜2 の板の上端の仰角の最大に、隙間とツールバーの張り出しと自分の高さの半分を足した仰角に置く。
        /// その仰角が <see cref="XrBoardRules.MaxElevationDegrees"/> を越えるときは、同じ間隔で真下に置く。
        /// 横の角度は、中心の仰角で縮んだ水平の距離で出す。
        /// </summary>
        public static (Vector3 position, Quaternion rotation) Slot(
            Vector3 viewer, float yaw, float elevation, float distance, int slot, IReadOnlyList<Vector2> sizes)
        {
            // 横は中心の仰角で縮んだ水平の円の上に並ぶので、水平の距離で角度を出す
            var flat = Mathf.Max(distance * Mathf.Cos(elevation), Epsilon);
            var gap = Mathf.Atan(BoardGap / flat);
            var side = Mathf.Atan(HalfOf(sizes, 0).x / flat);
            var own = Mathf.Atan(HalfOf(sizes, slot).x / flat);
            if (sizes.Count == 2)
            {
                var fromSeam = FromSeam(distance, elevation, HalfOf(sizes, slot));
                yaw += slot == 0 ? fromSeam : -fromSeam;
            }
            else if (slot == 1) yaw -= side + gap + own;
            else if (slot == 2) yaw += side + gap + own;
            else if (slot >= 3)
            {
                var top = 0f;
                for (var i = 0; i < 3; i++) top = Mathf.Max(top, Mathf.Atan(HalfOf(sizes, i).y / distance));
                // ツールバーが板の下へ張り出すぶんも隙間にする
                var below = top + Mathf.Atan((BoardGap + XrToolbarRules.Overhang) / distance);
                var rise = below + Mathf.Atan(HalfOf(sizes, slot).y / distance);
                // 上の段が片方だけ下へ行かないよう、高い方で決める
                var tallest = below + Mathf.Atan(Mathf.Max(HalfOf(sizes, 3).y, HalfOf(sizes, 4).y) / distance);
                // ★ 上限を越えて積むと天頂を回り込み、頭の後ろで逆さになる。越えるときは同じ間隔で真下に置く
                elevation += elevation + tallest <= XrBoardRules.MaxElevationDegrees * Mathf.Deg2Rad ? rise : -rise;
                if (sizes.Count > 4)
                {
                    var fromSeam = FromSeam(distance, elevation, HalfOf(sizes, slot));
                    yaw += slot == 3 ? -fromSeam : fromSeam;
                }
            }

            var direction = DirectionOf(yaw, elevation);
            return (viewer + direction * distance, Quaternion.LookRotation(direction, Vector3.up));
        }

        private static Vector3 DirectionOf(float yaw, float elevation) =>
            Quaternion.Euler(-elevation * Mathf.Rad2Deg, yaw * Mathf.Rad2Deg, 0f) * Vector3.forward;

        /// <summary>
        /// 左右に並ぶ 2 枚の境目から、板の中心までの水平の角度。
        /// ★ 上や下を向いた板は、頭の軸に近い側の辺がより大きな角度を占める。中心の距離だけで出すと内側の角が重なる。
        /// </summary>
        private static float FromSeam(float distance, float elevation, Vector2 half)
        {
            var tilt = Mathf.Abs(elevation);
            var flat = Mathf.Max(distance * Mathf.Cos(tilt), Epsilon);
            var flatEdge = Mathf.Max(distance * Mathf.Cos(tilt) - half.y * Mathf.Sin(tilt), Epsilon);
            return Mathf.Atan(BoardGap * 0.5f / flat) + Mathf.Atan(half.x / flatEdge);
        }

        private static Vector2 HalfOf(IReadOnlyList<Vector2> sizes, int index) =>
            index < sizes.Count ? sizes[index] * 0.5f : Vector2.zero;

        /// <summary>
        /// 新しい板の置き場所。<paramref name="center"/>（枠 0）の周りの枠 1 → 2 → 中央の真上 → 右上 → 左上のうち、
        /// <paramref name="others"/>（<paramref name="center"/> を含む、姿勢の決まっている板）と重ならない最初の枠。
        /// 中心の板の見ている人からの向きと距離に従い、中心の板は動かさない。全部の枠が埋まっていれば <see cref="NextTo"/> に回す。
        /// 重なりは、見ている人から見た水平の角度の範囲と仰角の範囲（どちらも隙間を含む）の両方が重なるかで見る。
        /// </summary>
        public static (Vector3 position, Quaternion rotation) Around(
            Vector3 viewer, BoardFootprint center, Vector2 size, IReadOnlyList<BoardFootprint> others)
        {
            var (yaw, elevation, distance) = ReferenceOf(viewer, center.Position);

            // 上の段は、4 枚の並び（中央の真上）が塞がっていれば、5 枚の並び（右上・左上）を試す
            foreach (var (count, slot) in new[] { (4, 1), (4, 2), (4, 3), (5, 4), (5, 3) })
            {
                // 大きさの分からない枠は 0 のまま（重なれば、下の判定で弾かれる）
                var sizes = new Vector2[count];
                sizes[0] = center.Size;
                sizes[slot] = size;
                var pose = Slot(viewer, yaw, elevation, distance, slot, sizes);
                if (!Overlaps(viewer, pose.position, size, others)) return pose;
            }
            return NextTo(viewer, center, size, others);
        }

        private static bool Overlaps(Vector3 viewer, Vector3 position, Vector2 size, IReadOnlyList<BoardFootprint> others)
        {
            foreach (var other in others)
            {
                if (Overlaps(viewer, position, size, other.Position, other.Size, BoardGap)) return true;
            }
            return false;
        }

        /// <summary>
        /// 2 枚の板が、見ている人から見て重なるか。水平の角度の範囲と仰角の範囲の両方が重なるかで見る。
        /// <paramref name="gap"/>（m）より近いだけのときも重なりに数える。
        /// </summary>
        public static bool Overlaps(
            Vector3 viewer, Vector3 position, Vector2 size, Vector3 otherPosition, Vector2 otherSize, float gap)
        {
            var offset = position - viewer;
            var distance = Mathf.Max(offset.magnitude, Epsilon);
            var flat = Mathf.Max(Flat(offset).magnitude, Epsilon);
            var otherOffset = otherPosition - viewer;
            var otherDistance = Mathf.Max(otherOffset.magnitude, Epsilon);
            var otherFlat = Mathf.Max(Flat(otherOffset).magnitude, Epsilon);

            var dYaw = Mathf.Abs(Mathf.DeltaAngle(YawOf(offset) * Mathf.Rad2Deg, YawOf(otherOffset) * Mathf.Rad2Deg)) * Mathf.Deg2Rad;
            var dElevation = Mathf.Abs(Mathf.Atan2(offset.y, flat) - Mathf.Atan2(otherOffset.y, otherFlat));
            var apartInYaw = dYaw >= Mathf.Atan(size.x * 0.5f / flat)
                + Mathf.Atan(otherSize.x * 0.5f / otherFlat) + Mathf.Atan(gap / flat) - Epsilon;
            var apartInElevation = dElevation >= Mathf.Atan(size.y * 0.5f / distance)
                + Mathf.Atan(otherSize.y * 0.5f / otherDistance) + Mathf.Atan(gap / distance) - Epsilon;
            return !apartInYaw && !apartInElevation;
        }

        private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

        /// <summary>水平の向きの角度（+Z が 0、+X 側が正）。</summary>
        private static float YawOf(Vector3 v) => Mathf.Atan2(v.x, v.z);

        /// <summary>距離の近い順の順位（最も近い板が 0）。同じ距離は先の板が近い。</summary>
        public static int[] DepthRanks(IReadOnlyList<float> distances)
        {
            var ranks = new int[distances.Count];
            for (var i = 0; i < ranks.Length; i++)
            {
                for (var j = 0; j < ranks.Length; j++)
                {
                    if (distances[j] < distances[i] || (distances[j] == distances[i] && j < i)) ranks[i]++;
                }
            }
            return ranks;
        }

        /// <summary>前後の入れ替えを起こす距離の差（m）。これ以内の差は同じ距離とみなす。既定値。</summary>
        public const float DepthTolerance = 0.1f;

        /// <summary>
        /// 今の前後（<paramref name="orders"/> が大きい板が手前）が、距離の差と <paramref name="tolerance"/> を超えて食い違う組があるか。
        /// 手前にある板の方が、奥の板より幅を超えて遠いとき食い違いとする。
        /// </summary>
        public static bool NeedsRearrange(IReadOnlyList<float> distances, IReadOnlyList<int> orders, float tolerance = DepthTolerance)
        {
            for (var front = 0; front < distances.Count; front++)
            {
                for (var back = 0; back < distances.Count; back++)
                {
                    if (orders[front] > orders[back] && distances[front] > distances[back] + tolerance) return true;
                }
            }
            return false;
        }
    }
}
