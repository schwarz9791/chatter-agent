using System.Collections.Generic;

namespace ChatterMascot.Xr
{
    /// <summary>
    /// 物理キーボードのキーの送り先になる映像の番号。新しくできた板、または操作した板が送り先になり、
    /// 送り先の板が消えたら、残っている板のうち最後に送り先だったものへ移る。<b>描画に依存しない。</b>
    /// </summary>
    public sealed class XrKeyTarget
    {
        // 古い順。末尾が今の送り先
        private readonly List<int> _recent = new List<int>();

        /// <summary>今の送り先。無ければ 0。</summary>
        public int Current => _recent.Count > 0 ? _recent[_recent.Count - 1] : 0;

        /// <returns>送り先が変わったか。</returns>
        public bool Touch(int stream)
        {
            var before = Current;
            _recent.Remove(stream);
            _recent.Add(stream);
            return Current != before;
        }

        /// <returns>送り先が変わったか。</returns>
        public bool Remove(int stream)
        {
            var before = Current;
            _recent.Remove(stream);
            return Current != before;
        }
    }
}
