using System.Collections.Generic;
using UnityEngine;

namespace ChatterMascot.Xr
{
    /// <summary>
    /// 床の上の、向きのある長方形の障害物。<b>純粋。</b> <see cref="Vector2"/> は (x, z) で、
    /// 向きの符号は <c>Quaternion.Euler(0, yaw, 0)</c> と同じ。体の中心の点だけで判定できるよう、体の半径ぶん膨らませて持つ。
    /// </summary>
    public readonly struct WalkObstacle
    {
        /// <summary>経由点と出口を、入れない範囲より外へ離す量（体の半径に対する倍率）。</summary>
        private const float WaypointClearanceRatio = 1.3f;

        /// <summary>辺をかすめるのを中に数えないための余裕（m）。</summary>
        private const float Skin = 1e-4f;

        private readonly Vector2 _center;
        private readonly Vector2 _blocked;
        private readonly Vector2 _waypoint;
        private readonly float _cos;
        private readonly float _sin;

        public WalkObstacle(Vector2 center, Vector2 halfExtents, float yawDegrees, float bodyRadius)
        {
            _center = center;
            _blocked = halfExtents + Vector2.one * bodyRadius;
            _waypoint = halfExtents + Vector2.one * (bodyRadius * WaypointClearanceRatio);
            _cos = Mathf.Cos(yawDegrees * Mathf.Deg2Rad);
            _sin = Mathf.Sin(yawDegrees * Mathf.Deg2Rad);
        }

        public bool Contains(Vector2 point)
        {
            var local = ToLocal(point);
            return Mathf.Abs(local.x) < _blocked.x - Skin && Mathf.Abs(local.y) < _blocked.y - Skin;
        }

        /// <summary>線分が中を通るか。内側の定義は <see cref="Contains"/> と同じ。</summary>
        public bool Crosses(Vector2 from, Vector2 to)
        {
            var start = ToLocal(from);
            var delta = ToLocal(to) - start;
            float enter = 0f, exit = 1f;
            return Clip(start.x, delta.x, _blocked.x - Skin, ref enter, ref exit) &&
                   Clip(start.y, delta.y, _blocked.y - Skin, ref enter, ref exit) &&
                   enter < exit;
        }

        /// <summary>角の経由点（0〜3）。</summary>
        public Vector2 Corner(int index) =>
            ToWorld(new Vector2((index & 1) == 0 ? _waypoint.x : -_waypoint.x, (index & 2) == 0 ? _waypoint.y : -_waypoint.y));

        /// <summary>中の点から外へ出る点を、近い辺の順に 4 つ <paramref name="into"/> へ書く。</summary>
        public void Exits(Vector2 point, Vector2[] into)
        {
            var local = ToLocal(point);
            var x = local.x < 0f ? -_waypoint.x : _waypoint.x;
            var y = local.y < 0f ? -_waypoint.y : _waypoint.y;
            var xFirst = _blocked.x - Mathf.Abs(local.x) <= _blocked.y - Mathf.Abs(local.y);

            var nearX = ToWorld(new Vector2(x, local.y));
            var nearY = ToWorld(new Vector2(local.x, y));
            var farX = ToWorld(new Vector2(-x, local.y));
            var farY = ToWorld(new Vector2(local.x, -y));
            into[0] = xFirst ? nearX : nearY;
            into[1] = xFirst ? nearY : nearX;
            // 反対側の 2 辺は、向かいの辺が近いほど遠い
            into[2] = xFirst ? farY : farX;
            into[3] = xFirst ? farX : farY;
        }

        private Vector2 ToLocal(Vector2 point)
        {
            var offset = point - _center;
            return new Vector2(offset.x * _cos - offset.y * _sin, offset.x * _sin + offset.y * _cos);
        }

        private Vector2 ToWorld(Vector2 local) =>
            _center + new Vector2(local.x * _cos + local.y * _sin, -local.x * _sin + local.y * _cos);

        private static bool Clip(float start, float delta, float half, ref float enter, ref float exit)
        {
            if (delta == 0f) return Mathf.Abs(start) < half;
            var a = (-half - start) / delta;
            var b = (half - start) / delta;
            enter = Mathf.Max(enter, Mathf.Min(a, b));
            exit = Mathf.Min(exit, Mathf.Max(a, b));
            return true;
        }
    }

    /// <summary>
    /// 歩行範囲の円の中で、障害物を回り込むときに次に向かう点を返す。<b>純粋。</b>
    /// 経路は覚えず、呼ぶたびに解き直す。作業用の配列は使い回す。
    /// </summary>
    public sealed class WalkPath
    {
        /// <summary>円の外の経由点を寄せる先（半径に対する割合）。</summary>
        private const float RimInsetRatio = 0.98f;

        /// <summary>これより近い経由点は着いたものとして扱う（m）。</summary>
        private const float ReachedMeters = 0.001f;

        private const int Goal = 0;
        private const int Start = 1;

        private readonly Vector2[] _exits = new Vector2[4];
        private Vector2[] _nodes = new Vector2[2];
        private float[] _cost = new float[2];
        private int[] _towardGoal = new int[2];
        private bool[] _done = new bool[2];

        public bool TryNext(
            Vector2 from, Vector2 to, IReadOnlyList<WalkObstacle> obstacles, Vector2 center, float radius, out Vector2 next)
        {
            next = to;
            if (obstacles == null || obstacles.Count == 0) return true;
            if (Blocked(to, obstacles)) return false;

            for (var i = 0; i < obstacles.Count; i++)
            {
                if (obstacles[i].Contains(from)) return TryExit(from, obstacles[i], obstacles, center, radius, out next);
            }

            if (Clear(from, to, obstacles)) return true;

            var count = CollectNodes(from, to, obstacles, center, radius);
            // 目的地側から解き、始点に届いた時点の手前の点が次の点になる
            for (var i = 0; i < count; i++)
            {
                _cost[i] = float.PositiveInfinity;
                _done[i] = false;
            }
            _cost[Goal] = 0f;

            while (true)
            {
                var current = -1;
                var best = float.PositiveInfinity;
                for (var i = 0; i < count; i++)
                {
                    if (_done[i] || _cost[i] >= best) continue;
                    current = i;
                    best = _cost[i];
                }
                if (current < 0) return false;
                if (current == Start)
                {
                    next = _nodes[_towardGoal[Start]];
                    return true;
                }
                _done[current] = true;

                for (var i = 0; i < count; i++)
                {
                    if (_done[i]) continue;
                    var cost = best + Vector2.Distance(_nodes[current], _nodes[i]);
                    if (cost >= _cost[i] || !Clear(_nodes[current], _nodes[i], obstacles)) continue;
                    _cost[i] = cost;
                    _towardGoal[i] = current;
                }
            }
        }

        private int CollectNodes(
            Vector2 from, Vector2 to, IReadOnlyList<WalkObstacle> obstacles, Vector2 center, float radius)
        {
            var capacity = 2 + obstacles.Count * 4;
            if (_nodes.Length < capacity)
            {
                _nodes = new Vector2[capacity];
                _cost = new float[capacity];
                _towardGoal = new int[capacity];
                _done = new bool[capacity];
            }

            _nodes[Goal] = to;
            _nodes[Start] = from;
            var count = 2;
            for (var i = 0; i < obstacles.Count; i++)
            {
                for (var corner = 0; corner < 4; corner++)
                {
                    var point = obstacles[i].Corner(corner);
                    var offset = point - center;
                    if (offset.magnitude > radius) point = center + offset.normalized * (radius * RimInsetRatio);
                    if (Vector2.Distance(point, from) <= ReachedMeters || Blocked(point, obstacles)) continue;
                    _nodes[count++] = point;
                }
            }
            return count;
        }

        private bool TryExit(
            Vector2 from, WalkObstacle inside, IReadOnlyList<WalkObstacle> obstacles, Vector2 center, float radius,
            out Vector2 next)
        {
            inside.Exits(from, _exits);
            foreach (var exit in _exits)
            {
                next = exit;
                if (Vector2.Distance(exit, center) <= radius && !Blocked(exit, obstacles)) return true;
            }
            next = from;
            return false;
        }

        private static bool Blocked(Vector2 point, IReadOnlyList<WalkObstacle> obstacles)
        {
            for (var i = 0; i < obstacles.Count; i++)
            {
                if (obstacles[i].Contains(point)) return true;
            }
            return false;
        }

        private static bool Clear(Vector2 from, Vector2 to, IReadOnlyList<WalkObstacle> obstacles)
        {
            for (var i = 0; i < obstacles.Count; i++)
            {
                if (obstacles[i].Crosses(from, to)) return false;
            }
            return true;
        }
    }
}
