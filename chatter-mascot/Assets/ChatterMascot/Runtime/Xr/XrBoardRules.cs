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

        /// <summary>帯のうち辺の中ほど。つまんで、その辺の向きの幅だけを変える（大きさを変えられる板だけ）。</summary>
        Side,

        /// <summary>板の下のツールバーの「アプリ一覧」。</summary>
        ToolbarApps,

        /// <summary>板の下のツールバーの「整列」。</summary>
        ToolbarArrange,

        /// <summary>板の下のツールバーの「閉じる」。</summary>
        ToolbarClose,
    }

    /// <summary>hello の <c>window</c>（→ docs/protocol.md「ウインドウの大きさ」）。大きさはポイント。</summary>
    [Serializable]
    public sealed class ShareWindowInfo
    {
        /// <summary>Mac のウインドウ ID。0 は不明（古いホスト）。</summary>
        public long id;
        public int width;
        public int height;
        public bool resizable;
        public bool held;

        /// <summary>通常のウインドウ（ダイアログやパネルでない）。送らない古いホストは false。</summary>
        public bool standard;

        /// <summary>ホットキーで出るパネルの一時的な共有。位置も大きさも覚えず、閉じたら消える。送らない古いホストは false。</summary>
        public bool transient;

        public string app;
        public string title;
    }

    /// <summary>画面を映す板の初期配置・当たり判定・ドラッグ、部屋の減光が届いたかの判定。<b>純粋関数。</b> Physics は使わない。</summary>
    public static class XrBoardRules
    {
        /// <summary>板の長辺の既定（m）。</summary>
        public const float DefaultLongSide = 1.2f;

        private const float DisplayPixelsPerMeter = 1400f;

        /// <summary>映像の大きさが <paramref name="video"/> のディスプレイの板の、既定の長辺（m）。広いディスプレイでも文字が小さくなりすぎないよう、広さに比例させる。</summary>
        public static float DefaultDisplayLongSide(Vector2Int video)
        {
            return Mathf.Clamp(Mathf.Max(video.x, video.y) / DisplayPixelsPerMeter, MinLongSide, MaxLongSide);
        }

        /// <summary>最初に置くときの、視点から板の中心までの距離（m）。</summary>
        public const float DefaultDistance = 2f;

        public const float MinLongSide = 0.3f;
        public const float MaxLongSide = 3f;

        /// <summary>真上・真下で <c>LookRotation</c> が定まらなくなるため、板を上げ下げできる範囲を絞る。</summary>
        public const float MaxElevationDegrees = 60f;

        /// <summary>真上・真下に近い点ではヨーが定まらず、少し動いただけで板が大きく飛ぶ。これより上下を指している間は動かさない。</summary>
        public const float MaxPointElevationDegrees = 75f;

        /// <summary>手で動かすときの、頭から板までの距離の下限（m）。腕の届く距離より近いと、手が球の外に出て板が動かなくなる。</summary>
        public const float MinDragRadius = 0.7f;

        /// <summary>手で動かすときの、頭から板までの距離の上限（m）。掴み直しを重ねて遠くへ見失わないようにする。</summary>
        public const float MaxDragRadius = 5f;

        /// <summary>帯の幅（m）。板の大きさによらず固定。</summary>
        public const float BandWidth = 0.1f;

        /// <summary>角とみなす範囲を、角から各辺に沿って何 m までにするか。辺の中ほどの当たりと、L 字・棒のハンドルの端（丸みを含む）もここにそろえる。</summary>
        public const float CornerReach = 0.04f;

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
        /// 一時的な板の姿勢。<see cref="InitialPose"/> と同じ正面・目の高さに置き、ほかの板（視点からの距離を
        /// <paramref name="nearestOther"/> に渡す。無ければ <see cref="float.PositiveInfinity"/>）より手前へ寄せる。
        /// 手前へ寄せすぎて手が届かない距離にならないよう、<see cref="MinDragRadius"/> で止める。
        /// </summary>
        public static (Vector3 position, Quaternion rotation) TransientPose(
            Vector3 viewer, Vector3 viewerForward, float nearestOther)
        {
            var forward = Flatten(viewerForward);
            if (forward == Vector3.zero) forward = Vector3.forward;
            var distance = Mathf.Max(MinDragRadius, Mathf.Min(DefaultDistance, nearestOther - TransientFrontGap));
            return (viewer + forward * distance, Quaternion.LookRotation(forward, Vector3.up));
        }

        /// <summary>一時的な板を、ほかの板より手前に置くときの距離の差（m）。</summary>
        public const float TransientFrontGap = 0.2f;

        /// <summary>
        /// レイが板のどこに当たるか。平面とは両面から交わる。板の内側は常に本体で、角の当たりは
        /// 内側へ食い込ませない（画面の隅の要素を押せるように）。帯は板の外周で、外側の角は丸い。
        /// 帯のうち角から各辺に沿って <see cref="CornerReach"/> までは、位置だけで <see cref="BoardPart.Corner"/> になる。
        /// <paramref name="sides"/> が true なら、辺の中点から辺に沿って <see cref="CornerReach"/> 以内は
        /// <see cref="BoardPart.Side"/> になる（角が優先）。
        /// </summary>
        public static BoardPart Pick(
            Ray ray, Vector3 center, Quaternion rotation, Vector2 size, out float distance, bool sides = false)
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

            if (ax >= -CornerReach && ay >= -CornerReach) return BoardPart.Corner;
            if (sides && ((ax > 0f && Mathf.Abs(local.y) <= CornerReach) || (ay > 0f && Mathf.Abs(local.x) <= CornerReach)))
                return BoardPart.Side;
            return BoardPart.Edge;
        }

        /// <summary>板の平面上の点が、板の中身から外へどれだけ出ているか（m）。中身の上なら 0。</summary>
        public static float Overhang(Vector3 point, Vector3 center, Quaternion rotation, Vector2 size)
        {
            var local = Quaternion.Inverse(rotation) * (point - center);
            return new Vector2(
                Mathf.Max(Mathf.Abs(local.x) - size.x * 0.5f, 0f),
                Mathf.Max(Mathf.Abs(local.y) - size.y * 0.5f, 0f)).magnitude;
        }

        /// <summary>番号の角の向き。各成分は左・下が -1、右・上が +1。</summary>
        public static Vector2 CornerSign(int index) =>
            new Vector2((index & 1) == 0 ? -1f : 1f, (index & 2) == 0 ? -1f : 1f);

        /// <summary>
        /// 板のローカル座標の点がどの辺の側か。(±1, 0)（左右）か (0, ±1)（上下）。
        /// 外側へのはみ出しが大きい軸の辺とし、角の近くでは決まった向きにならなくてよい。
        /// </summary>
        public static Vector2 SideOf(Vector2 local, Vector2 size)
        {
            var ax = Mathf.Abs(local.x) - size.x * 0.5f;
            var ay = Mathf.Abs(local.y) - size.y * 0.5f;
            return ax > ay
                ? new Vector2(local.x >= 0f ? 1f : -1f, 0f)
                : new Vector2(0f, local.y >= 0f ? 1f : -1f);
        }

        /// <summary>
        /// 板のローカル座標の点に最も近いハンドルの向き。角は両成分が ±1、辺（<paramref name="sides"/> のとき）は
        /// 片方の成分だけ ±1。<see cref="GlowRadius"/> より遠ければ false。
        /// </summary>
        public static bool TryNearHandle(Vector2 local, Vector2 size, bool sides, out Vector2 sign)
        {
            sign = default;
            var best = GlowRadius * GlowRadius;
            var found = false;
            var half = size * 0.5f;
            for (var i = 0; i < (sides ? 8 : 4); i++)
            {
                var candidate = i < 4
                    ? CornerSign(i)
                    : (i & 2) == 0 ? new Vector2((i & 1) == 0 ? -1f : 1f, 0f) : new Vector2(0f, (i & 1) == 0 ? -1f : 1f);
                var d = (local - Vector2.Scale(candidate, half)).sqrMagnitude;
                if (d > best) continue;
                best = d;
                sign = candidate;
                found = true;
            }
            return found;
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
        /// 大きさを変えられる板の角の拡縮。<see cref="ResizedLongSide"/> と同じ倍率で、縦横比を保ったまま中心から広げる。
        /// 倍率は、長辺の下限と、ホストの上限に対応する幅・高さで止まる。
        /// </summary>
        public static Vector2 ResizedWindowSize(Vector2 sizeAtGrab, Vector3 center, Vector3 grabPoint, Vector3 point)
        {
            var from = grabPoint - center;
            if (from.sqrMagnitude < Epsilon * Epsilon) return sizeAtGrab;
            var scale = Vector3.Dot(point - center, from) / from.sqrMagnitude;
            var min = MinLongSide / Mathf.Max(sizeAtGrab.x, sizeAtGrab.y);
            var max = Mathf.Min(
                MaxWindowWidthPoints / PointsPerMeter / sizeAtGrab.x,
                MaxWindowHeightPoints / PointsPerMeter / sizeAtGrab.y);
            return sizeAtGrab * Mathf.Clamp(scale, min, Mathf.Max(min, max));
        }

        /// <summary>
        /// 辺の拡縮。<paramref name="side"/> の向きの軸だけを、つまんだ点と今の点の中心からの距離の比で変える（中心は固定）。
        /// 下限は <see cref="MinLongSide"/>（つまんだときにそれより短ければ、その大きさ。つまんだだけで跳ねないように）、
        /// 上限はホストの上限に対応する大きさで、もう一方の軸は変わらない。
        /// </summary>
        public static Vector2 ResizedSideSize(
            Vector2 sizeAtGrab, Vector2 side, Vector3 center, Quaternion rotation, Vector3 grabPoint, Vector3 point)
        {
            var inverse = Quaternion.Inverse(rotation);
            var grab = inverse * (grabPoint - center);
            var now = inverse * (point - center);
            var size = sizeAtGrab;
            if (side.x != 0f) size.x = ResizedAxis(size.x, grab.x, now.x, MaxWindowWidthPoints);
            else size.y = ResizedAxis(size.y, grab.y, now.y, MaxWindowHeightPoints);
            return size;
        }

        private static float ResizedAxis(float size, float grab, float now, int maxPoints)
        {
            var ratio = Mathf.Abs(grab) < Epsilon ? 1f : now / grab;
            return Mathf.Clamp(size * ratio, Mathf.Min(size, MinLongSide), maxPoints / PointsPerMeter);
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

        /// <summary>
        /// 決まっていないウインドウの大きさ（ポイント）。ウインドウ ID で覚えた大きさ、アプリで保存した大きさ、
        /// 板の長辺のままウインドウの縦横比、の順に取る。覚えたものが無い（幅が 0 以下）ときは次へ進む。上限に収める。
        /// </summary>
        public static Vector2Int ChooseWindowPoints(
            Vector2Int remembered, Vector2Int saved, float longSide, int windowWidth, int windowHeight)
        {
            var points = remembered.x > 0 && remembered.y > 0 ? remembered
                : saved.x > 0 && saved.y > 0 ? saved
                : InitialWindowPoints(longSide, windowWidth, windowHeight);
            return new Vector2Int(
                Mathf.Clamp(points.x, 1, MaxWindowWidthPoints), Mathf.Clamp(points.y, 1, MaxWindowHeightPoints));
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

        /// <summary>
        /// 掴んだときの半径に手の前後の足し分を加えた半径。範囲は掴んだときの半径を含むよう広げるので、
        /// 範囲の外で掴んでも跳ばない。
        /// </summary>
        public static float DragRadius(float radiusAtGrab, float depthOffset) =>
            Mathf.Clamp(
                radiusAtGrab + depthOffset,
                Mathf.Min(MinDragRadius, radiusAtGrab),
                Mathf.Max(MaxDragRadius, radiusAtGrab));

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

    [Serializable]
    public sealed class AppSizeEntry
    {
        public string app;
        public int width;
        public int height;
    }

    [Serializable]
    public sealed class AppSizeFile
    {
        public AppSizeEntry[] sizes;
    }

    /// <summary>アプリごとに保存するウインドウの大きさ（ポイント）の読み書き。<b>純粋関数。</b></summary>
    public static class XrAppSizes
    {
        public static string Serialize(IReadOnlyDictionary<string, Vector2Int> sizes)
        {
            var entries = new List<AppSizeEntry>();
            foreach (var pair in sizes)
                entries.Add(new AppSizeEntry { app = pair.Key, width = pair.Value.x, height = pair.Value.y });
            return JsonUtility.ToJson(new AppSizeFile { sizes = entries.ToArray() });
        }

        /// <summary>壊れている・空のときは空。アプリ名が空・大きさが正でない項目は捨てる。</summary>
        public static Dictionary<string, Vector2Int> Parse(string json)
        {
            var result = new Dictionary<string, Vector2Int>();
            if (string.IsNullOrEmpty(json)) return result;
            AppSizeFile file;
            try
            {
                file = JsonUtility.FromJson<AppSizeFile>(json);
            }
            catch (ArgumentException)
            {
                return result;
            }
            if (file == null || file.sizes == null) return result;
            foreach (var entry in file.sizes)
            {
                if (entry == null || string.IsNullOrEmpty(entry.app) || entry.width <= 0 || entry.height <= 0) continue;
                result[entry.app] = new Vector2Int(entry.width, entry.height);
            }
            return result;
        }
    }

    /// <summary>
    /// 頭を中心にした球の上で板を動かす。つまんだ点の板の上での位置（m）を覚えておき、
    /// 動かしている間は、その点がレイの上に乗るように板を置く（頭へ向く）。
    /// 球の半径は、掴んだときの半径に手の前後の足し分を加えたもの（足し分が 0 なら距離は変わらない）。
    /// レイの始点が頭から離れていても、つまんだ点はレイの先に残る。
    /// </summary>
    public readonly struct BoardDrag
    {
        private readonly float _radius;
        private readonly float _x;
        private readonly float _y;

        private BoardDrag(float radius, float x, float y)
        {
            _radius = radius;
            _x = x;
            _y = y;
        }

        public static bool TryBegin(Ray ray, Vector3 head, Vector3 center, out BoardDrag drag)
        {
            drag = default;
            var toCenter = center - head;
            var radius = toCenter.magnitude;
            if (radius < 1e-3f) return false;

            var normal = toCenter / radius;
            var facing = Vector3.Dot(ray.direction, normal);
            if (facing < 1e-3f) return false;
            var t = Vector3.Dot(center - ray.origin, normal) / facing;
            if (t < 0f) return false;

            var rotation = Quaternion.LookRotation(normal, Vector3.up);
            var offset = ray.GetPoint(t) - center;
            var x = Vector3.Dot(offset, rotation * Vector3.right);
            var y = Vector3.Dot(offset, rotation * Vector3.up);
            if (!XrBoardRules.TryDragPoint(ray, head, Mathf.Sqrt(radius * radius + x * x + y * y), out _)) return false;

            drag = new BoardDrag(radius, x, y);
            return true;
        }

        /// <summary>交わらないか、真上・真下に近ければ false。呼び出し側は最後の姿勢を保つ。</summary>
        /// <param name="depthOffset">掴んだときの半径に足す、手の前後の変化量（m）。</param>
        public bool TryMove(Ray ray, Vector3 head, float depthOffset, out Vector3 position, out Quaternion rotation)
        {
            position = default;
            rotation = default;
            var radius = XrBoardRules.DragRadius(_radius, depthOffset);

            // ★ つまんだ点は板の中心から (x, y) の所にあるので、頭からの距離は R。
            //   レイが R の球を指す方角から、中心の仰角と方位を閉じた形で解く。
            var reach = Mathf.Sqrt(radius * radius + _x * _x + _y * _y);
            if (!XrBoardRules.TryDragPoint(ray, head, reach, out var toPoint)) return false;

            var elevationPoint = XrBoardRules.Elevation(toPoint) * Mathf.Deg2Rad;
            var yawPoint = XrBoardRules.Yaw(toPoint) * Mathf.Deg2Rad;
            var sinSum = reach * Mathf.Sin(elevationPoint) / Mathf.Sqrt(radius * radius + _y * _y);
            var elevation = Mathf.Clamp(
                Mathf.Asin(Mathf.Clamp(sinSum, -1f, 1f)) - Mathf.Atan2(_y, radius),
                -XrBoardRules.MaxElevationDegrees * Mathf.Deg2Rad, XrBoardRules.MaxElevationDegrees * Mathf.Deg2Rad);
            var yaw = yawPoint - Mathf.Atan2(_x, radius * Mathf.Cos(elevation) - _y * Mathf.Sin(elevation));

            var direction = XrBoardRules.Direction(yaw * Mathf.Rad2Deg, elevation * Mathf.Rad2Deg);
            position = head + direction * radius;
            rotation = Quaternion.LookRotation(direction, Vector3.up);
            return true;
        }
    }

    /// <summary>
    /// 全部の板を、並びを保ったままひとまとまりで動かす。つまんだ板は <see cref="BoardDrag"/> で動かし、ほかの板は
    /// 水平の回転と平行移動だけで付いてくるので、板どうしの間隔と高さの差は変わらない。板はそれぞれ頭へ向け直す。
    /// </summary>
    public sealed class BoardGroupDrag
    {
        /// <summary>
        /// 奥行きの変化量（<see cref="XrGrabRules.DepthOffset"/>）がこれを超えるまでは、手の前後では動かしたとみなさない（m）。
        /// 上下左右は、レイの角度（<see cref="XrBoardPinch.SlopDegrees"/>）で見る。どちらも、押しただけの手の揺れを許す遊び。
        /// </summary>
        public const float DepthSlop = 0.05f;

        private const float LimitTolerance = 1e-2f;

        // 限界を確かめながら進める刻み（度・m）
        private const float ElevationStep = 1f;
        private const float DistanceStep = 0.02f;

        private readonly BoardDrag _drag;

        // 頭からの位置。つまんだ板の水平の向きを +Z とする
        private readonly Vector3[] _offsets;
        private readonly float[] _maxElevations;
        private readonly Vector3 _heldOffset;
        private readonly Vector3 _startDirection;
        private readonly (Vector3 position, Quaternion rotation)[] _poses;

        // 最後に全部の板が限界に収まった、つまんだ板の仰角（度）と距離
        private float _elevation;
        private float _distance;

        private BoardGroupDrag(BoardDrag drag, Ray ray, Vector3 head, IReadOnlyList<Vector3> positions, int held)
        {
            _drag = drag;
            _startDirection = ray.direction;
            var toHeld = positions[held] - head;
            _elevation = XrBoardRules.Elevation(toHeld);
            _distance = toHeld.magnitude;

            var inverse = Quaternion.Inverse(Quaternion.Euler(0f, XrBoardRules.Yaw(toHeld), 0f));
            _offsets = new Vector3[positions.Count];
            _maxElevations = new float[positions.Count];
            _poses = new (Vector3, Quaternion)[positions.Count];
            for (var i = 0; i < _offsets.Length; i++)
            {
                _offsets[i] = inverse * (positions[i] - head);
                // 範囲の外にある板は、今より外へは出さない
                _maxElevations[i] = Mathf.Max(
                    XrBoardRules.MaxElevationDegrees, Mathf.Abs(XrBoardRules.Elevation(_offsets[i])));
            }
            _heldOffset = _offsets[held];
        }

        /// <summary>一度でも動かそうとしたか。false のまま離したら、押しただけとして扱う。</summary>
        public bool Moved { get; private set; }

        /// <param name="held">つまんだ板の <paramref name="positions"/> での番号。</param>
        public static bool TryBegin(
            Ray ray, Vector3 head, IReadOnlyList<Vector3> positions, int held, out BoardGroupDrag group)
        {
            group = null;
            if (!BoardDrag.TryBegin(ray, head, positions[held], out var drag)) return false;
            group = new BoardGroupDrag(drag, ray, head, positions, held);
            return true;
        }

        /// <summary>
        /// 全部の板の姿勢（始めたときの並び。配列は使い回す）。まだ動かしていないか、レイの先が定まらなければ false で、
        /// 呼び出し側は最後の姿勢を保つ。
        /// </summary>
        public bool TryMove(
            Ray ray, Vector3 head, float depthOffset, out (Vector3 position, Quaternion rotation)[] poses)
        {
            poses = _poses;
            // ★ 動かしたかは、板が動けるかより先に決める。レイの先が真下に近くて動かせない間も、動かそうとはしている
            Moved |= Vector3.Angle(_startDirection, ray.direction) > XrBoardPinch.SlopDegrees ||
                     Mathf.Abs(depthOffset) > DepthSlop;
            if (!Moved || !_drag.TryMove(ray, head, depthOffset, out var target, out _)) return false;

            // 水平の向きは限界に関わらないので、上下や奥行きが止まっている間も付いてくる
            var toTarget = target - head;
            Advance(XrBoardRules.Elevation(toTarget), toTarget.magnitude);

            var turn = Quaternion.Euler(0f, XrBoardRules.Yaw(toTarget), 0f);
            var shift = Shift(_elevation, _distance);
            for (var i = 0; i < _poses.Length; i++)
            {
                var toBoard = turn * (_offsets[i] + shift);
                _poses[i] = (head + toBoard, Quaternion.LookRotation(toBoard, Vector3.up));
            }
            return true;
        }

        /// <summary>
        /// つまんだ板の仰角と距離を、行き先まで進める。1 枚だけ止めると並びが崩れるので、どれかが限界に来たら全体で止める。
        /// ★ 限界の向こうにもまた収まる所がある（頭を通り抜けた背中側）ので、行き先だけでなく途中も確かめる。
        /// </summary>
        private void Advance(float elevation, float distance)
        {
            var steps = Mathf.CeilToInt(Mathf.Max(
                Mathf.Abs(elevation - _elevation) / ElevationStep, Mathf.Abs(distance - _distance) / DistanceStep));
            if (steps == 0) return;
            var elevationStep = (elevation - _elevation) / steps;
            var distanceStep = (distance - _distance) / steps;
            for (var i = 0; i < steps; i++)
            {
                var nextElevation = _elevation + elevationStep;
                var nextDistance = _distance + distanceStep;
                if (!Fits(nextElevation, nextDistance))
                {
                    if (Fits(nextElevation, _distance)) nextDistance = _distance;
                    else if (Fits(_elevation, nextDistance)) nextElevation = _elevation;
                    else return;
                }
                _elevation = nextElevation;
                _distance = nextDistance;
            }
        }

        private Vector3 Shift(float elevation, float distance) =>
            XrBoardRules.Direction(0f, elevation) * distance - _heldOffset;

        private bool Fits(float elevation, float distance)
        {
            var shift = Shift(elevation, distance);
            for (var i = 0; i < _offsets.Length; i++)
            {
                var toBoard = _offsets[i] + shift;
                var radius = toBoard.magnitude;
                var start = _offsets[i].magnitude;
                if (radius < Mathf.Min(XrBoardRules.MinDragRadius, start) - LimitTolerance ||
                    radius > Mathf.Max(XrBoardRules.MaxDragRadius, start) + LimitTolerance ||
                    Mathf.Abs(XrBoardRules.Elevation(toBoard)) > _maxElevations[i] + LimitTolerance) return false;
            }
            return true;
        }
    }
}
