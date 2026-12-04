using UnityEngine;
using UnityEngine.UI;

namespace ChatterMascot.Xr
{
    /// <summary>
    /// 板の下のツールバーの見た目（アプリ一覧・整列・閉じる）。板が出ている間、板ごとに 1 つ持つ。
    /// 配置と当たり判定は <see cref="XrToolbarRules"/>。絵はテクスチャを持たず、角丸の矩形だけで描く。
    /// 色は白だけで、強さで見せる（グラスの加算表示で暗い色は消える）。
    /// </summary>
    internal sealed class XrBoardToolbar
    {
        private const float PixelMeters = 0.001f;
        private const int RoundedRadiusPixels = 5;

        /// <summary>ボタンの背景の濃さ。指している間は <see cref="BackgroundHover"/> まで上がる。既定値。</summary>
        private const float BackgroundRest = 0.15f;

        private const float BackgroundHover = 0.45f;

        private const float AppsSquarePixels = 15f;
        private const float AppsSquareGapPixels = 6f;
        private const float ArrangeCenterWidthPixels = 20f;
        private const float ArrangeCenterHeightPixels = 22f;
        private const float ArrangeBarWidthPixels = 5f;
        private const float ArrangeBarHeightPixels = 38f;
        private const float ArrangeBarOffsetPixels = 22f;
        private const float CloseBarLengthPixels = 38f;
        private const float CloseBarThicknessPixels = 6f;

        private sealed class ButtonView
        {
            public RectTransform Rect;
            public Image Background;
            public float Strength;
        }

        private readonly GameObject _root;
        private readonly CanvasGroup _group;
        private readonly ButtonView _apps;
        private readonly ButtonView _arrange;
        private readonly ButtonView _close;
        private readonly Texture2D _texture;
        private readonly Sprite _sprite;

        public XrBoardToolbar()
        {
            _texture = BuildRoundedTexture();
            _sprite = Sprite.Create(
                _texture, new Rect(0f, 0f, _texture.width, _texture.height), new Vector2(0.5f, 0.5f), 100f, 0,
                SpriteMeshType.FullRect,
                new Vector4(RoundedRadiusPixels, RoundedRadiusPixels, RoundedRadiusPixels, RoundedRadiusPixels));

            _root = new GameObject("ScreenBoardToolbar", typeof(RectTransform), typeof(Canvas), typeof(CanvasGroup));
            _root.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            _group = _root.GetComponent<CanvasGroup>();
            var rect = (RectTransform)_root.transform;
            rect.sizeDelta = new Vector2(100f, 100f);
            rect.localScale = Vector3.one * PixelMeters;

            _apps = BuildButton("Apps");
            for (var i = 0; i < 4; i++)
            {
                var offset = (AppsSquarePixels + AppsSquareGapPixels) * 0.5f;
                var square = BuildPart(_apps.Rect, new Vector2(AppsSquarePixels, AppsSquarePixels));
                square.rectTransform.anchoredPosition = new Vector2((i & 1) == 0 ? -offset : offset, (i & 2) == 0 ? -offset : offset);
            }

            _arrange = BuildButton("Arrange");
            BuildPart(_arrange.Rect, new Vector2(ArrangeCenterWidthPixels, ArrangeCenterHeightPixels));
            foreach (var sign in new[] { -1f, 1f })
            {
                var bar = BuildPart(_arrange.Rect, new Vector2(ArrangeBarWidthPixels, ArrangeBarHeightPixels));
                bar.rectTransform.anchoredPosition = new Vector2(sign * ArrangeBarOffsetPixels, 0f);
            }

            _close = BuildButton("Close");
            foreach (var angle in new[] { 45f, -45f })
            {
                var bar = BuildPart(_close.Rect, new Vector2(CloseBarLengthPixels, CloseBarThicknessPixels));
                bar.rectTransform.localRotation = Quaternion.Euler(0f, 0f, angle);
            }

            _root.SetActive(false);
        }

        /// <summary>
        /// 姿勢・出し入れ・強調を進める。<paramref name="visibility"/> が 0 の間は何も描かない。
        /// <paramref name="step"/> は強調の 1 フレームぶんの変化量（0..1）。
        /// </summary>
        public void Update(
            Vector3 position, Quaternion rotation, Vector2 boardSize, bool showApps, bool showArrange, float visibility, BoardPart hovered, float step)
        {
            var visible = visibility > 0f;
            if (visible != _root.activeSelf) _root.SetActive(visible);
            if (!visible)
            {
                _apps.Strength = 0f;
                _arrange.Strength = 0f;
                _close.Strength = 0f;
                return;
            }

            _group.alpha = visibility;
            _root.transform.SetPositionAndRotation(position, rotation);

            _apps.Rect.gameObject.SetActive(showApps);
            _arrange.Rect.gameObject.SetActive(showArrange);
            Place(_apps, boardSize, BoardPart.ToolbarApps, showApps, showArrange, hovered, step);
            Place(_arrange, boardSize, BoardPart.ToolbarArrange, showApps, showArrange, hovered, step);
            Place(_close, boardSize, BoardPart.ToolbarClose, showApps, showArrange, hovered, step);
        }

        public void Destroy()
        {
            Object.Destroy(_root);
            Object.Destroy(_sprite);
            Object.Destroy(_texture);
        }

        private static void Place(
            ButtonView button, Vector2 boardSize, BoardPart part, bool showApps, bool showArrange, BoardPart hovered, float step)
        {
            button.Strength = Mathf.MoveTowards(button.Strength, hovered == part ? 1f : 0f, step);
            button.Rect.anchoredPosition = XrToolbarRules.ButtonCenter(boardSize, part, showApps, showArrange) / PixelMeters;
            button.Background.color = new Color(1f, 1f, 1f, Mathf.Lerp(BackgroundRest, BackgroundHover, button.Strength));
        }

        private ButtonView BuildButton(string name)
        {
            var size = XrToolbarRules.ButtonSize / PixelMeters;
            var go = new GameObject(name, typeof(RectTransform));
            var rect = (RectTransform)go.transform;
            rect.SetParent(_root.transform, false);
            rect.sizeDelta = new Vector2(size, size);

            var background = go.AddComponent<Image>();
            background.sprite = _sprite;
            background.type = Image.Type.Sliced;
            return new ButtonView { Rect = rect, Background = background };
        }

        private Image BuildPart(RectTransform parent, Vector2 size)
        {
            var go = new GameObject("Part", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var image = go.AddComponent<Image>();
            image.sprite = _sprite;
            image.type = Image.Type.Sliced;
            image.rectTransform.sizeDelta = size;
            return image;
        }

        private static Texture2D BuildRoundedTexture()
        {
            var size = RoundedRadiusPixels * 2 + 2;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color[size * size];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var cx = Mathf.Clamp(x + 0.5f, RoundedRadiusPixels, size - RoundedRadiusPixels);
                    var cy = Mathf.Clamp(y + 0.5f, RoundedRadiusPixels, size - RoundedRadiusPixels);
                    var distance = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(cx, cy));
                    pixels[y * size + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(RoundedRadiusPixels - distance + 0.5f));
                }
            }
            texture.SetPixels(pixels);
            texture.Apply();
            return texture;
        }
    }
}
