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

    /// <summary>複数の板の置き方（隣への配置・横一列・前後の順位）。<b>純粋関数。</b></summary>
    public static class XrBoardLayout
    {
        /// <summary>同時に出せる板の数。ホストの上限と同じ。</summary>
        public const int MaxBoards = 4;

        /// <summary>板どうしの隙間（m）。既定値。</summary>
        public const float BoardGap = 0.1f;

        private const float Epsilon = 1e-4f;

        /// <summary>
        /// <paramref name="source"/> の右隣に、同じ向きで置く新しい板の中心。重なる板があれば、その右へずらす。
        /// 重なりは、板の平面へ射影した範囲で見る（奥行きは見ない）。
        /// </summary>
        public static Vector3 NextTo(BoardFootprint source, Vector2 size, IReadOnlyList<BoardFootprint> others)
        {
            var right = source.Rotation * Vector3.right;
            var up = source.Rotation * Vector3.up;
            var x = source.Size.x * 0.5f + BoardGap + size.x * 0.5f;

            // 1 回ずらすたびに 1 枚ぶん必ず右へ抜けるので、板の数 + 1 回で収まる
            for (var pass = 0; pass <= others.Count; pass++)
            {
                var moved = false;
                foreach (var other in others)
                {
                    var offset = other.Position - source.Position;
                    var otherRight = other.Rotation * Vector3.right;
                    var otherUp = other.Rotation * Vector3.up;
                    var halfX = Mathf.Abs(Vector3.Dot(otherRight, right)) * other.Size.x * 0.5f
                                + Mathf.Abs(Vector3.Dot(otherUp, right)) * other.Size.y * 0.5f;
                    var halfY = Mathf.Abs(Vector3.Dot(otherRight, up)) * other.Size.x * 0.5f
                                + Mathf.Abs(Vector3.Dot(otherUp, up)) * other.Size.y * 0.5f;
                    var dx = Vector3.Dot(offset, right);
                    var dy = Vector3.Dot(offset, up);

                    if (Mathf.Abs(dy) >= size.y * 0.5f + halfY) continue;
                    if (Mathf.Abs(x - dx) >= size.x * 0.5f + halfX + BoardGap - Epsilon) continue;
                    x = dx + halfX + BoardGap + size.x * 0.5f;
                    moved = true;
                }
                if (!moved) break;
            }
            return source.Position + right * x;
        }

        /// <summary>
        /// 全部の板を、視線の正面に横一列に並べ直した姿勢。入力と同じ並びで返す。
        /// 左右の並びは今の位置の順を保ち、列の真ん中が視線の正面。各板は水平のまま視点の方を向く。
        /// 距離と高さは <see cref="XrBoardRules.InitialPose"/> と同じ。
        /// </summary>
        public static (Vector3 position, Quaternion rotation)[] Row(
            Vector3 viewer, Vector3 viewerForward, IReadOnlyList<Vector3> positions, IReadOnlyList<Vector2> sizes)
        {
            var count = positions.Count;
            var result = new (Vector3, Quaternion)[count];
            if (count == 0) return result;

            var (center, facing) = XrBoardRules.InitialPose(viewer, viewerForward);
            var right = facing * Vector3.right;

            var lateral = new float[count];
            var order = new List<int>(count);
            var total = BoardGap * (count - 1);
            for (var i = 0; i < count; i++)
            {
                lateral[i] = Vector3.Dot(positions[i] - viewer, right);
                order.Add(i);
                total += sizes[i].x;
            }
            order.Sort((a, b) => lateral[a] != lateral[b] ? lateral[a].CompareTo(lateral[b]) : a.CompareTo(b));

            var x = -total * 0.5f;
            foreach (var i in order)
            {
                x += sizes[i].x * 0.5f;
                var position = center + right * x;
                result[i] = (position, Quaternion.LookRotation(position - viewer, Vector3.up));
                x += sizes[i].x * 0.5f + BoardGap;
            }
            return result;
        }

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

        /// <summary>レイヤーの <c>Order</c> が表す今の前後の順位（<c>Order</c> が最も大きい板が 0 = 最も手前）。</summary>
        public static int[] RanksOf(IReadOnlyList<int> orders)
        {
            var ranks = new int[orders.Count];
            for (var i = 0; i < ranks.Length; i++)
            {
                for (var j = 0; j < ranks.Length; j++)
                {
                    if (orders[j] > orders[i] || (orders[j] == orders[i] && j < i)) ranks[i]++;
                }
            }
            return ranks;
        }
    }
}
