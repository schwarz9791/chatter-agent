using System;
using System.Collections.Generic;
using UnityEngine;

namespace ChatterMascot.Xr
{
    /// <summary>1 枚の板の見え方。<see cref="Coverage"/> は 0〜1。</summary>
    public readonly struct BoardView
    {
        public readonly float Coverage;

        /// <summary>視界から外れた部分の過半が上にある（下を向いて手元を見ているとき）。</summary>
        public readonly bool Above;

        public BoardView(float coverage, bool above)
        {
            Coverage = coverage;
            Above = above;
        }
    }

    /// <summary>減光を手放した後の戻しの判断結果。</summary>
    public enum DimmingRestore
    {
        /// <summary>戻す先に届いている。終わり。</summary>
        Restored,

        /// <summary>戻す先を要求する。</summary>
        RequestTarget,

        /// <summary>今の値がアプリの最後の要求から動いている。本体で変えられたので戻さない。</summary>
        ChangedElsewhere,

        /// <summary>戻しを要求したが届かなかった。諦める。</summary>
        NotReached,

        /// <summary>アプリは一度も要求していない。戻さない。</summary>
        NotRequested,
    }

    /// <summary>板を見ているかの判定。<b>純粋関数。</b> Camera は使わず、投影は呼び元が関数で渡す。</summary>
    public static class XrDimmingRules
    {
        public const float OutThreshold = 0.20f;
        public const float InThreshold = 0.35f;

        /// <summary>上へ外れるとき（下を向いて手元を見るとき）は、横へ外れるより早く外す。</summary>
        public const float OutThresholdAbove = 0.35f;
        public const float InThresholdAbove = 0.50f;

        public const int BoardGridX = 12;
        public const int BoardGridY = 8;
        public const int ViewGridX = 8;
        public const int ViewGridY = 6;

        /// <summary>
        /// 板の見え方。板の格子点のうち視界に入る割合と、視界の格子のレイのうち板に当たる割合の大きい方
        /// （板が視界より大きいと前者は 0 になるため）。
        /// <paramref name="toViewport"/> はワールド座標をビューポート座標（z は前方が正）へ、
        /// <paramref name="toRay"/> はビューポート座標をレイへ変える。
        /// </summary>
        public static BoardView Measure(
            Vector3 center, Quaternion rotation, Vector2 size,
            Func<Vector3, Vector3> toViewport, Func<Vector2, Ray> toRay)
        {
            var inside = 0;
            var outside = 0;
            var above = 0;
            for (var j = 0; j < BoardGridY; j++)
            {
                for (var i = 0; i < BoardGridX; i++)
                {
                    var local = new Vector3(
                        (((i + 0.5f) / BoardGridX) - 0.5f) * size.x,
                        (((j + 0.5f) / BoardGridY) - 0.5f) * size.y, 0f);
                    var v = toViewport(center + rotation * local);
                    if (v.z > 0f && v.x >= 0f && v.x <= 1f && v.y >= 0f && v.y <= 1f)
                    {
                        inside++;
                        continue;
                    }
                    outside++;
                    if (v.z > 0f && v.y > 1f) above++;
                }
            }
            var frame = inside / (float)(BoardGridX * BoardGridY);

            var hits = 0;
            for (var j = 0; j < ViewGridY; j++)
            {
                for (var i = 0; i < ViewGridX; i++)
                {
                    var ray = toRay(new Vector2((i + 0.5f) / ViewGridX, (j + 0.5f) / ViewGridY));
                    if (!XrBoardRules.TryPlanePoint(ray, center, rotation, out var point)) continue;
                    var local = Quaternion.Inverse(rotation) * (point - center);
                    if (Mathf.Abs(local.x) <= size.x * 0.5f && Mathf.Abs(local.y) <= size.y * 0.5f) hits++;
                }
            }
            var cover = hits / (float)(ViewGridX * ViewGridY);

            return new BoardView(Mathf.Max(frame, cover), outside > 0 && above * 2 > outside);
        }

        /// <summary>
        /// 見ている状態から、全部の板が外れたら外れる。外れた状態から、どれか 1 枚が入ったら見ている。
        /// 間の値は今の状態を保つ。板が無いときも保つ。
        /// </summary>
        public static bool IsLooking(bool looking, IReadOnlyList<BoardView> views)
        {
            if (views.Count == 0) return looking;
            var allOut = true;
            for (var i = 0; i < views.Count; i++)
            {
                var view = views[i];
                var above = view.Above;
                if (view.Coverage >= (above ? InThresholdAbove : InThreshold)) return true;
                if (view.Coverage > (above ? OutThresholdAbove : OutThreshold)) allOut = false;
            }
            return looking && !allOut;
        }

        /// <summary>
        /// 手放した後の戻しの判断。戻す先は、覚えた値が分かればその値、分からなければ最小の段（0 を要求する）。
        /// 本体で変えられていたら戻さない。戻しの要求は 1 回だけ試す。
        /// </summary>
        public static DimmingRestore ResolveRestore(
            bool targetReached, bool everRequested, bool lastRequestReached, bool restoreRequested)
        {
            if (targetReached) return DimmingRestore.Restored;
            if (restoreRequested) return DimmingRestore.NotReached;
            if (!everRequested) return DimmingRestore.NotRequested;
            return lastRequestReached ? DimmingRestore.RequestTarget : DimmingRestore.ChangedElsewhere;
        }
    }
}
