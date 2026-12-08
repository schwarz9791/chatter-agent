using UnityEngine;

namespace ChatterMascot.Xr
{
    /// <summary>
    /// つまみ操作の判定・つまんでいる間の奥行き・ヨー計算。<b>純粋関数。</b>
    ///
    /// ★ テスト asmdef が <c>ChatterMascot.Xr</c> を参照しないので、<see cref="XrPlacement"/> と
    ///   同じく Runtime に置く（アセンブリの所属はフォルダの位置で決まり、名前空間では決まらない）。
    /// </summary>
    public static class XrGrabRules
    {
        /// <summary>Hand Interaction Profile の <c>pinchValue</c>（0..1、1 がつまみ切り）がこれ以上でつまみに入る。</summary>
        public const float PinchEnterValue = 0.9f;

        /// <summary>つまみ中は、<c>pinchValue</c> がこれを下回るまで抜けたと判定しない。震え対策のヒステリシス。</summary>
        public const float PinchExitValue = 0.6f;

        /// <summary>ヒステリシス付きのつまみ判定。</summary>
        public static bool IsPinching(bool wasPinching, float pinchValue)
        {
            return wasPinching
                ? pinchValue >= PinchExitValue
                : pinchValue >= PinchEnterValue;
        }

        /// <summary>つまんで運ぶ距離と、カーソルが平面を指す距離の上限（m）。水平に近いレイで遠くへ飛ばさない。</summary>
        public const float MaxHeldDistance = 3f;

        /// <summary>手の前後の動き（m）に掛ける係数。手の可動域より遠くまで届かせる。</summary>
        // ponytail: 掴む対象で分ける必要が出たら分ける
        public const float DepthGain = 3f;

        /// <summary>手の前後を測る起点を、頭から真下へ下げる量（m）。</summary>
        public const float ReachOriginDropMeters = 0.25f;

        /// <summary>つまんでいるときの、掴んだ点までのレイに沿った距離の下限（m）。</summary>
        public const float MinHeldDistance = 0.3f;

        /// <summary>
        /// 手の前後の位置。首の付け根あたり（頭の真下）から手までの距離。
        ///
        /// ★ 腕は肩を中心に回るので、頭から測ると手を上下に動かしただけで距離が変わる。
        ///   首の付け根あたりから測れば、上下の動きが奥行きに混ざりにくい。身体は頭を下げても
        ///   傾かないので、下はワールドの真下にする。
        /// </summary>
        public static float Reach(Vector3 head, Vector3 hand) =>
            Vector3.Distance(head + Vector3.down * ReachOriginDropMeters, hand);

        /// <summary>ドラッグを始めたときの <see cref="Reach"/> からの変化を、奥行きの変化量（m）にする。</summary>
        public static float DepthOffset(float reachAtDrag, float reach) => (reach - reachAtDrag) * DepthGain;

        /// <summary>
        /// つまんでいる間の、レイに沿った距離（手でもマウスでも）。範囲は掴んだ距離を含むよう広げるので、
        /// 範囲の外で掴んでも跳ばない。
        ///
        /// ★ 距離はレイの始点（手）から測るので、手が前後に動いたぶんは始点の移動として既に乗る。
        ///   その分を引いておけば、掴んだ点は板と同じ <see cref="DepthGain"/> 倍で動く。
        /// </summary>
        public static float HeldDistance(float grabDistance, float depthOffset) =>
            Mathf.Clamp(
                grabDistance + depthOffset - depthOffset / DepthGain,
                Mathf.Min(MinHeldDistance, grabDistance),
                Mathf.Max(MaxHeldDistance, grabDistance));

        /// <summary>
        /// ローカル −Z を正面とする Transform を、<paramref name="from"/> から見て
        /// <paramref name="to"/> の水平方向へ向けるのに要る、ワールドの上軸まわりのヨー（度）。
        /// </summary>
        /// <returns><paramref name="from"/> と <paramref name="to"/> の水平距離がほぼ 0 なら false。</returns>
        public static bool TryYawToFace(Vector3 from, Vector3 to, out float yawDegrees)
        {
            var dx = to.x - from.x;
            var dz = to.z - from.z;
            if (dx * dx + dz * dz < 1e-8f)
            {
                yawDegrees = 0f;
                return false;
            }

            yawDegrees = Mathf.Atan2(-dx, -dz) * Mathf.Rad2Deg;
            return true;
        }
    }
}
