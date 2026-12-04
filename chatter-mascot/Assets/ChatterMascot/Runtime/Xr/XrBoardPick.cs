namespace ChatterMascot.Xr
{
    /// <summary>
    /// レイが複数の板に当たったとき、どの板を指しているとするか。描画に依存しない判断。
    /// 中身・角・辺・ツールバーのボタンは奥を隠すので手前のものを取る。外周の帯は普段見えず奥を隠さないので、奥の板の中身に譲る。
    /// </summary>
    public static class XrBoardPick
    {
        /// <summary>当たった先が、その奥のものを隠して見えなくするか。</summary>
        public static bool HidesBehind(BoardPart part) =>
            part == BoardPart.Body || part == BoardPart.Corner || part == BoardPart.Side || XrToolbarRules.IsToolbar(part);

        /// <summary>候補が、今の最良より優先されるか。最良が <see cref="BoardPart.None"/> なら、当たっている候補が優先される。</summary>
        public static bool IsFront(BoardPart candidate, float candidateDistance, BoardPart best, float bestDistance)
        {
            if (candidate == BoardPart.None) return false;
            if (best == BoardPart.None) return true;
            var candidateHides = HidesBehind(candidate);
            if (candidateHides != HidesBehind(best)) return candidateHides;
            return candidateDistance < bestDistance;
        }
    }
}
