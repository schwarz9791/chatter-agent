namespace ChatterMascot.Xr
{
    /// <summary>ホストへ知らせる、板の見え方の段。</summary>
    public enum ViewLevel
    {
        Hidden = 0,
        Edge = 1,
        Full = 2,
    }

    /// <summary>
    /// 板ごとの、ホストへ知らせている見え方。<b>状態だけ。</b> 時刻は呼び元が渡す。
    /// 上げるのはすぐ、下げるのは落ち着いてから（首を振るたびに質が揺れないため）。
    /// </summary>
    public sealed class BoardViewing
    {
        public const float SettleSeconds = 2f;

        private float _lowerSince = float.NaN;

        public ViewLevel Level { get; private set; } = ViewLevel.Full;

        /// <summary>板が視界に入っている割合に対する段。</summary>
        public static ViewLevel Target(ViewLevel current, float coverage)
        {
            if (coverage >= XrDimmingRules.InThreshold) return ViewLevel.Full;
            if (coverage <= 0f) return ViewLevel.Hidden;
            return current == ViewLevel.Full && coverage > XrDimmingRules.OutThreshold ? ViewLevel.Full : ViewLevel.Edge;
        }

        /// <summary>段が変わって、知らせる必要があれば true。</summary>
        public bool Update(float now, float coverage)
        {
            var target = Target(Level, coverage);
            if (target >= Level) _lowerSince = float.NaN;
            else if (float.IsNaN(_lowerSince)) _lowerSince = now;
            if (target == Level || (target < Level && now - _lowerSince < SettleSeconds)) return false;
            Level = target;
            _lowerSince = float.NaN;
            return true;
        }
    }
}
