namespace ChatterMascot.Xr
{
    /// <summary>
    /// レイが複数の板に当たったとき、どの板を指しているとするか。描画に依存しない判断。
    /// 外周の帯も含めて、手前の板を取る（奥の板に譲ると、重ねた手前の板を動かせない）。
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
            return best == BoardPart.None || candidateDistance < bestDistance;
        }
    }
}
