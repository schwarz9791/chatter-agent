using UnityEngine;

namespace ChatterMascot.Xr
{
    /// <summary>角丸の 9 分割スプライト。破棄は使う側が行う（Sprite と Texture の両方）。</summary>
    internal static class XrRoundedSprite
    {
        /// <param name="radius">外周の角の半径（px）。9 分割の境界にもなる。</param>
        /// <param name="border">0 は塗り。正の値なら、外周からこの幅の枠だけ。</param>
        internal static Sprite Build(int radius, int border = 0)
        {
            var size = radius * 2 + 2;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color[size * size];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    // 角の円の中心からの距離で縁を滑らかにする
                    var cx = Mathf.Clamp(x + 0.5f, radius, size - radius);
                    var cy = Mathf.Clamp(y + 0.5f, radius, size - radius);
                    var distance = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(cx, cy));
                    var alpha = Mathf.Clamp01(radius - distance + 0.5f);
                    // 内側の角は外周と中心が同じなので、同じ距離で抜ける
                    if (border > 0) alpha *= 1f - Mathf.Clamp01(radius - border - distance + 0.5f);
                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }
            texture.SetPixels(pixels);
            texture.Apply();

            return Sprite.Create(
                texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect,
                new Vector4(radius, radius, radius, radius));
        }
    }
}
