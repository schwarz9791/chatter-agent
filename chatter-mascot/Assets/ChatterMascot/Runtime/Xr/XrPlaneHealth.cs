namespace ChatterMascot.Xr
{
    /// <summary>
    /// 平面検知が死んでいるかの判定と、立て直しの間隔・回数の管理。<b>純粋ロジック。</b>
    ///
    /// ★ 死んでいる＝面は届いているのに、大きさのある面が1枚も無い。面が0枚なのは単に何も見えていない
    ///   だけなので、死んでいるとはみなさない。ただし立て直した後は、届いていた面を捨てているので、
    ///   大きさのある面が見えるまでは、<see cref="Reset"/> を挟んでも、0枚を死んでいるとみなし続ける。
    /// ★ 試行の回数を戻すのは、大きさのある面が見えたときと、<see cref="Reset"/> されたときだけなので、
    ///   試行が無限に繰り返されない（<see cref="Reset"/> は一時停止からの復帰で呼ばれ、それはユーザーの
    ///   操作でしか起きない）。
    /// ★ テスト asmdef が <c>ChatterMascot.Xr</c> を参照しないので、<see cref="XrMouseActivity"/> と同じく
    ///   Runtime に置く。
    /// </summary>
    public sealed class XrPlaneHealth
    {
        /// <summary>死んでいる状態がこれだけ続いたら立て直す（秒）。既定値。</summary>
        public const double DeadSeconds = 10;

        /// <summary>
        /// 試行と試行の間隔（秒）。既定値。作り直したトラッカーも死んだ状態で始まることがあるので、長く空けない。
        /// </summary>
        public const double RetrySeconds = 10;

        /// <summary>健全に戻るか <see cref="Reset"/> されるまでの、試行回数の上限。既定値。</summary>
        public const int MaxAttempts = 3;

        private double _deadSince = double.NaN;
        private double _lastAttemptAt = double.NegativeInfinity;
        private int _attempts;
        private bool _gaveUp;
        private bool _rebuilt;

        /// <summary>これまでの試行回数（健全に戻ると 0）。</summary>
        public int Attempts => _attempts;

        /// <summary>
        /// 一時停止から戻ったときに呼ぶ。眠っている間の経過を数えないよう、時間と回数を最初から数え直す。
        /// ★ 立て直したこと（<c>_rebuilt</c>）は忘れない。忘れると、0枚のまま戻らない検知を見逃す。
        /// </summary>
        public void Reset()
        {
            _deadSince = double.NaN;
            _lastAttemptAt = double.NegativeInfinity;
            _attempts = 0;
            _gaveUp = false;
        }

        /// <param name="total">全体の枚数。</param>
        /// <param name="sized">大きさのある枚数。</param>
        /// <param name="now">現在時刻（秒）。</param>
        /// <returns>いま立て直すなら true（試行として数える）。</returns>
        public bool ShouldRebuild(int total, int sized, double now)
        {
            if (sized > 0)
            {
                _attempts = 0;
                _gaveUp = false;
                _rebuilt = false;
            }

            if (sized > 0 || (total <= 0 && !_rebuilt))
            {
                _deadSince = double.NaN;
                return false;
            }

            if (double.IsNaN(_deadSince)) _deadSince = now;
            if (now - _deadSince < DeadSeconds) return false;
            if (_attempts >= MaxAttempts) return false;
            if (now - _lastAttemptAt < RetrySeconds) return false;

            _attempts++;
            _lastAttemptAt = now;
            _rebuilt = true;
            return true;
        }

        /// <summary>
        /// 上限まで立て直しても戻らなかったか。利用者に知らせるのは1回でよいので、true を返すのは
        /// 健全に戻るか <see cref="Reset"/> されるまでに1回だけ。<see cref="ShouldRebuild"/> の後に呼ぶ。
        /// </summary>
        public bool TakeGaveUp(double now)
        {
            if (_gaveUp || _attempts < MaxAttempts || now - _lastAttemptAt < RetrySeconds) return false;

            _gaveUp = true;
            return true;
        }
    }
}
