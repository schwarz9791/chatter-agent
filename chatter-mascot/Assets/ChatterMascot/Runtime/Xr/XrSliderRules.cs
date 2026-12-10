using UnityEngine;

namespace ChatterMascot.Xr
{
    /// <summary>
    /// 段のあるスライダー（<c>SettingSpec.Slider</c>）の、溝の上の位置と段の番号の対応。<b>純粋関数。</b>
    ///
    /// ★ 段は溝の上に等間隔で並べる。段が表す値の間隔（大きさの段は等比）は、ここでは見ない。
    /// </summary>
    public static class XrSliderRules
    {
        /// <summary>
        /// 溝の上の x に一番近い段の番号。溝の外は両端の段に寄せる。
        /// 段が 1 つなら 0、無ければ -1。
        /// </summary>
        public static int NearestStep(float x, float left, float right, int count)
        {
            if (count <= 0) return -1;
            if (count == 1 || right <= left) return 0;

            var t = Mathf.Clamp01((x - left) / (right - left));
            return Mathf.Clamp(Mathf.RoundToInt(t * (count - 1)), 0, count - 1);
        }

        /// <summary>段 <paramref name="index"/> の、溝の上の x。段が 1 つなら左端。</summary>
        public static float StepX(int index, float left, float right, int count)
        {
            if (count <= 1) return left;
            return Mathf.Lerp(left, right, Mathf.Clamp(index, 0, count - 1) / (float)(count - 1));
        }
    }
}
