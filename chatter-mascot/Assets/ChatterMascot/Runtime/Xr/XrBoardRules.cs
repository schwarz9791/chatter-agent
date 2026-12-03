using System;
using System.Collections.Generic;
using UnityEngine;

namespace ChatterMascot.Xr
{
    /// <summary>レイが板のどこに当たったか。</summary>
    public enum BoardPart
    {
        None,

        /// <summary>板の中身。</summary>
        Body,

        /// <summary>板の外周の帯。つまんで動かす。</summary>
        Edge,

        /// <summary>帯のうち角の近く。つまんで拡縮する。</summary>
        Corner,
    }

    /// <summary>hello の <c>window</c>（→ docs/protocol.md「ウインドウの大きさ」）。大きさはポイント。</summary>
    [Serializable]
    public sealed class ShareWindowInfo
    {
        public int width;
        public int height;
        public bool resizable;
        public bool held;
        public string app;
        public string title;
    }

    /// <summary>画面を映す板の初期配置・当たり判定・ドラッグ、部屋の減光が届いたかの判定。<b>純粋関数。</b> Physics は使わない。</summary>
    public static class XrBoardRules
    {
        /// <summary>板の長辺の既定（m）。</summary>
        public const float DefaultLongSide = 1.2f;

        /// <summary>最初に置くときの、視点から板の中心までの距離（m）。</summary>
        public const float DefaultDistance = 1.5f;

        public const float MinLongSide = 0.3f;
        public const float MaxLongSide = 3f;

        /// <summary>真上・真下で <c>LookRotation</c> が定まらなくなるため、板を上げ下げできる範囲を絞る。</summary>
        public const float MaxElevationDegrees = 60f;

        /// <summary>真上・真下に近い点ではヨーが定まらず、少し動いただけで板が大きく飛ぶ。これより上下を指している間は動かさない。</summary>
        public const float MaxPointElevationDegrees = 75f;

        /// <summary>帯の幅（m）。板の大きさによらず固定。</summary>
        public const float BandWidth = 0.08f;

        /// <summary>角とみなす範囲を、角から各辺に沿って何 m までにするか。L 字のハンドルの端（丸みを含む）もここにそろえる。</summary>
        public const float CornerReach = 0.05f;

        /// <summary>カーソルの周りを光らせる半径（m）。L を出す角を選ぶのにも使う。</summary>
        public const float GlowRadius = 0.3f;

        /// <summary>ウインドウの共有で、板 1m に対応する Mac のポイント数（1.2m が 1280pt）。</summary>
        public const float PointsPerMeter = 1280f / 1.2f;

        /// <summary>ホストが受け付けるウインドウの上限（ポイント）。</summary>
        public const int MaxWindowWidthPoints = 3200;
        public const int MaxWindowHeightPoints = 2130;

        /// <summary>減光の読み返しと丸め先の差がこれ以内なら一致とみなす。</summary>
        private const float DimmingTolerance = 0.01f;

        private const float Epsilon = 1e-4f;

        /// <summary>
        /// 顔の向きの水平な正面、目の高さに置き、水平のまま視点へ正対させる。
        /// 真上・真下などで水平方向が定まらないときは +Z を使う。
        /// </summary>
        public static (Vector3 position, Quaternion rotation) InitialPose(Vector3 viewer, Vector3 viewerForward)
        {
            var forward = Flatten(viewerForward);
            if (forward == Vector3.zero) forward = Vector3.forward;
            return (viewer + forward * DefaultDistance, Quaternion.LookRotation(forward, Vector3.up));
        }

        /// <summary>
        /// レイが板のどこに当たるか。平面とは両面から交わる。板の内側は常に本体で、角の当たりは
        /// 内側へ食い込ませない（画面の隅の要素を押せるように）。帯は板の外周で、外側の角は丸い。
        /// 帯のうち角から各辺に沿って <see cref="CornerReach"/> までは、位置だけで <see cref="BoardPart.Corner"/> になる。
        /// </summary>
        public static BoardPart Pick(
            Ray ray, Vector3 center, Quaternion rotation, Vector2 size, out float distance)
        {
            distance = 0f;
            if (!TryPlanePoint(ray, center, rotation, out var point)) return BoardPart.None;
            distance = Vector3.Distance(ray.origin, point);

            var local = Quaternion.Inverse(rotation) * (point - center);
            var ax = Mathf.Abs(local.x) - size.x * 0.5f;
            var ay = Mathf.Abs(local.y) - size.y * 0.5f;
            if (ax <= 0f && ay <= 0f) return BoardPart.Body;

            var ox = Mathf.Max(ax, 0f);
            var oy = Mathf.Max(ay, 0f);
            if (ox * ox + oy * oy > BandWidth * BandWidth) return BoardPart.None;

            return ax >= -CornerReach && ay >= -CornerReach ? BoardPart.Corner : BoardPart.Edge;
        }

        /// <summary>角の番号。<c>(i &amp; 1) == 0</c> が左、<c>(i &amp; 2) == 0</c> が下。</summary>
        private static int CornerIndex(Vector2 local) => (local.x >= 0f ? 1 : 0) | (local.y >= 0f ? 2 : 0);

        /// <summary>番号の角の向き。各成分は左・下が -1、右・上が +1。</summary>
        public static Vector2 CornerSign(int index) =>
            new Vector2((index & 1) == 0 ? -1f : 1f, (index & 2) == 0 ? -1f : 1f);

        /// <summary>
        /// 板のローカル座標の点に最も近い角の番号。<see cref="GlowRadius"/> より遠ければ -1。
        /// </summary>
        public static int NearCorner(Vector2 local, Vector2 size)
        {
            var index = CornerIndex(local);
            var corner = Vector2.Scale(CornerSign(index), size * 0.5f);
            return (local - corner).sqrMagnitude <= GlowRadius * GlowRadius ? index : -1;
        }

        /// <summary>レイと板の平面の交点。平行か、平面が背後なら false。</summary>
        public static bool TryPlanePoint(Ray ray, Vector3 center, Quaternion rotation, out Vector3 point)
        {
            point = default;
            var plane = new Plane(rotation * Vector3.forward, center);
            if (!plane.Raycast(ray, out var distance)) return false;
            point = ray.GetPoint(distance);
            return true;
        }

        /// <summary>
        /// 板のローカル座標の点を、映像の上の位置（左上が 0、右下が 1）にする。板の外は端に寄せる。
        /// </summary>
        public static Vector2 Uv(Vector2 local, Vector2 size) => new Vector2(
            Mathf.Clamp01(local.x / size.x + 0.5f),
            Mathf.Clamp01(0.5f - local.y / size.y));

        /// <summary>
        /// 角をつまんだ点 <paramref name="grabPoint"/> から中心までの距離に対する、いまの点の
        /// 中心方向への進み具合を倍率にした長辺。中心の反対側へ行っても下限で止まる。
        /// </summary>
        public static float ResizedLongSide(float longSideAtGrab, Vector3 center, Vector3 grabPoint, Vector3 point)
        {
            var from = grabPoint - center;
            if (from.sqrMagnitude < Epsilon * Epsilon) return longSideAtGrab;
            var scale = Vector3.Dot(point - center, from) / from.sqrMagnitude;
            return Mathf.Clamp(longSideAtGrab * scale, MinLongSide, MaxLongSide);
        }

        /// <summary>
        /// 角をつまんだ点と今の点を、板のローカルの軸ごとに中心からの距離の比にして、幅と高さを別々に変える。
        /// 各軸は下限と、ホストの上限に対応する大きさで止まる。
        /// </summary>
        public static Vector2 ResizedBoardSize(
            Vector2 sizeAtGrab, Vector3 center, Quaternion rotation, Vector3 grabPoint, Vector3 point)
        {
            var inverse = Quaternion.Inverse(rotation);
            var grab = inverse * (grabPoint - center);
            var now = inverse * (point - center);
            return new Vector2(
                ResizedAxis(sizeAtGrab.x, grab.x, now.x, MaxWindowWidthPoints),
                ResizedAxis(sizeAtGrab.y, grab.y, now.y, MaxWindowHeightPoints));
        }

        private static float ResizedAxis(float size, float grab, float now, int maxPoints)
        {
            var ratio = Mathf.Abs(grab) < Epsilon ? 1f : now / grab;
            return Mathf.Clamp(size * ratio, MinLongSide, maxPoints / PointsPerMeter);
        }

        /// <summary>板の大きさ（m）に対応するウインドウの大きさ（ポイント）。丸めて、1〜上限に収める。</summary>
        public static Vector2Int PointsFromMeters(Vector2 meters) => new Vector2Int(
            Mathf.Clamp(Mathf.RoundToInt(meters.x * PointsPerMeter), 1, MaxWindowWidthPoints),
            Mathf.Clamp(Mathf.RoundToInt(meters.y * PointsPerMeter), 1, MaxWindowHeightPoints));

        public static Vector2 MetersFromPoints(float width, float height) =>
            new Vector2(width / PointsPerMeter, height / PointsPerMeter);

        /// <summary>
        /// ウインドウの縦横比を保ち、長辺を <paramref name="longSide"/>（m）に対応するポイント数にした大きさ。
        /// 上限を超えるときは縦横比を保ったまま収める。
        /// </summary>
        public static Vector2Int InitialWindowPoints(float longSide, int windowWidth, int windowHeight)
        {
            var scale = longSide * PointsPerMeter / Mathf.Max(1, Mathf.Max(windowWidth, windowHeight));
            var width = windowWidth * scale;
            var height = windowHeight * scale;
            var fit = Mathf.Min(1f, Mathf.Min(MaxWindowWidthPoints / width, MaxWindowHeightPoints / height));
            return PointsFromMeters(MetersFromPoints(width * fit, height * fit));
        }

        /// <summary>hello の <c>window</c> を読む。無い・壊れている・大きさが正でないときは null。</summary>
        public static ShareWindowInfo ParseWindow(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            ShareWindowInfo info;
            try
            {
                info = JsonUtility.FromJson<ShareWindowInfo>(json);
            }
            catch (ArgumentException)
            {
                return null;
            }
            if (info == null || info.width <= 0 || info.height <= 0) return null;
            info.app = info.app ?? "";
            info.title = info.title ?? "";
            return info;
        }

        /// <summary>長辺と縦横比（高さ / 幅）から板の大きさを求める。縦長の映像でも長辺の長さがそろう。</summary>
        public static Vector2 Size(float longSide, float aspect)
        {
            var width = longSide / Mathf.Max(1f, aspect);
            return new Vector2(width, width * aspect);
        }

        /// <summary>レイが球を指す点への、頭からのベクトル。交わらないか、真上・真下に近ければ false。</summary>
        internal static bool TryDragPoint(Ray ray, Vector3 head, float radius, out Vector3 toPoint)
        {
            toPoint = default;
            if (!TrySphereFar(ray, head, radius, out var point)) return false;
            toPoint = point - head;
            return Mathf.Abs(Elevation(toPoint)) <= MaxPointElevationDegrees;
        }

        /// <summary>レイと球の交点のうち遠い方。始点が球の内でも外でも連続する。</summary>
        internal static bool TrySphereFar(Ray ray, Vector3 center, float radius, out Vector3 point)
        {
            point = default;
            var oc = ray.origin - center;
            var b = Vector3.Dot(oc, ray.direction);
            var c = Vector3.Dot(oc, oc) - radius * radius;
            var disc = b * b - c;
            if (disc < 0f) return false;
            var t = -b + Mathf.Sqrt(disc);
            if (t < 0f) return false;
            point = ray.GetPoint(t);
            return true;
        }

        internal static float Yaw(Vector3 v) => Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg;

        public static float Elevation(Vector3 v) =>
            Mathf.Asin(Mathf.Clamp(v.y / v.magnitude, -1f, 1f)) * Mathf.Rad2Deg;

        internal static Vector3 Direction(float yawDegrees, float elevationDegrees)
        {
            var y = yawDegrees * Mathf.Deg2Rad;
            var e = elevationDegrees * Mathf.Deg2Rad;
            return new Vector3(Mathf.Cos(e) * Mathf.Sin(y), Mathf.Sin(e), Mathf.Cos(e) * Mathf.Cos(y));
        }

        private static Vector3 Flatten(Vector3 v)
        {
            v.y = 0f;
            return v.sqrMagnitude < 1e-4f ? Vector3.zero : v.normalized;
        }

        /// <summary>
        /// 減光の要求が届いたか。要求を対応レベルへどう丸めるかはランタイムしだいなので、
        /// 最も近いレベルでも、要求以下で最も近いレベルでも届いたとみなす。
        /// 対応レベルが無いときは任意の値を出せるので、要求そのものと比べる。
        /// </summary>
        public static bool DimmingReached(float current, float requested, IReadOnlyList<float> levels)
        {
            var gap = levels.Count == 0 ? 0f : float.MaxValue;
            var below = float.NegativeInfinity;
            foreach (var level in levels)
            {
                gap = Mathf.Min(gap, Mathf.Abs(level - requested));
                if (level <= requested) below = Mathf.Max(below, level);
            }
            return Mathf.Abs(current - requested) <= gap + DimmingTolerance
                || Mathf.Abs(current - below) <= DimmingTolerance;
        }
    }

    /// <summary>
    /// 頭を中心にした球の上で板を動かす。つまんだ点と中心の角度のずれを覚えておき、
    /// 動かしている間はレイと球の交点にそのずれを足した方角へ置く（距離は変わらず、頭へ向く）。
    /// </summary>
    public readonly struct BoardDrag
    {
        private readonly float _radius;
        private readonly float _yawOffset;
        private readonly float _elevationOffset;

        private BoardDrag(float radius, float yawOffset, float elevationOffset)
        {
            _radius = radius;
            _yawOffset = yawOffset;
            _elevationOffset = elevationOffset;
        }

        public static bool TryBegin(Ray ray, Vector3 head, Vector3 center, out BoardDrag drag)
        {
            drag = default;
            var toCenter = center - head;
            var radius = toCenter.magnitude;
            if (radius < 1e-3f) return false;
            if (!XrBoardRules.TryDragPoint(ray, head, radius, out var toGrab)) return false;

            drag = new BoardDrag(
                radius,
                Mathf.DeltaAngle(XrBoardRules.Yaw(toGrab), XrBoardRules.Yaw(toCenter)),
                XrBoardRules.Elevation(toCenter) - XrBoardRules.Elevation(toGrab));
            return true;
        }

        /// <summary>交わらないか、真上・真下に近ければ false。呼び出し側は最後の姿勢を保つ。</summary>
        public bool TryMove(Ray ray, Vector3 head, out Vector3 position, out Quaternion rotation)
        {
            position = default;
            rotation = default;
            if (!XrBoardRules.TryDragPoint(ray, head, _radius, out var toPoint)) return false;

            var yaw = XrBoardRules.Yaw(toPoint) + _yawOffset;
            var elevation = Mathf.Clamp(
                XrBoardRules.Elevation(toPoint) + _elevationOffset,
                -XrBoardRules.MaxElevationDegrees, XrBoardRules.MaxElevationDegrees);
            var direction = XrBoardRules.Direction(yaw, elevation);
            position = head + direction * _radius;
            rotation = Quaternion.LookRotation(direction, Vector3.up);
            return true;
        }
    }
}
