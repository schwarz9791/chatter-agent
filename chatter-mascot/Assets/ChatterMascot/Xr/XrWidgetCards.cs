using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace ChatterMascot.Xr
{
    /// <summary>
    /// 平面のウィジェット（world-space <c>Canvas</c> + uGUI。入力は受けない）。色は白で、背景は持たない。
    /// ★ 近づいても文字がぼけないように、デザインの 2 倍のピクセルで組んで縮尺で戻す。
    /// </summary>
    internal abstract class XrWidgetCard : MonoBehaviour
    {
        private readonly List<Sprite> _sprites = new List<Sprite>();

        /// <returns>根の座標でのカードの範囲（m）。ローカル −Z が正面。</returns>
        public static Rect Build(WidgetType type, float hover, Transform root)
        {
            var size = type == WidgetType.Clock
                ? Create<XrClockCard>(root, 0.16f, hover)
                : Create<XrBatteryCard>(root, 0.105f, hover);
            return new Rect(-size.x / 2f, hover, size.x, size.y);
        }

        /// <summary>
        /// 手のひらの輪の中央に出す、時刻と電池。原点は輪の中心で、当たり判定は持たない。
        /// ★ 輪のボタンと、指したときの背の円に重ならない大きさにする（<see cref="XrMenuRules.PalmSlotOffset"/>）。
        /// </summary>
        public static GameObject BuildPalmStatus()
        {
            var root = new GameObject("XR Palm Status");
            Create<XrPalmClockCard>(root.transform, 0.096f, -0.005f);
            Create<XrBatteryCard>(root.transform, 0.025f, -0.0148f);
            return root;
        }

        /// <param name="bottom">親の原点から下端までの高さ（m）。</param>
        /// <returns>カードの大きさ（m）。</returns>
        private static Vector2 Create<T>(Transform parent, float width, float bottom) where T : XrWidgetCard
        {
            var go = new GameObject("Card", typeof(RectTransform), typeof(Canvas));
            go.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);

            var card = go.AddComponent<T>();
            var scale = width / card.Pixels.x;
            rect.pivot = new Vector2(0.5f, 0f);
            rect.sizeDelta = card.Pixels;
            rect.localPosition = Vector3.up * bottom;
            rect.localScale = Vector3.one * scale;
            card.Compose();
            return card.Pixels * scale;
        }

        /// <summary>デザインの大きさ（px）。</summary>
        protected abstract Vector2 Pixels { get; }

        protected abstract void Compose();

        /// <summary>カードの左上を原点にした矩形（px）。</summary>
        protected RectTransform Part(string name, float x, float top, float width, float height)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rect = (RectTransform)go.transform;
            rect.SetParent(transform, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            rect.sizeDelta = new Vector2(width, height);
            rect.anchoredPosition = new Vector2(x, -top);
            return rect;
        }

        protected Image Box(float x, float top, float width, float height, int radius, int border = 0)
        {
            var sprite = XrRoundedSprite.Build(radius, border);
            _sprites.Add(sprite);
            var image = Part("Box", x, top, width, height).gameObject.AddComponent<Image>();
            image.sprite = sprite;
            image.type = Image.Type.Sliced;
            image.raycastTarget = false;
            return image;
        }

        private void OnDestroy()
        {
            foreach (var sprite in _sprites)
            {
                if (sprite == null) continue;
                var texture = sprite.texture;
                Destroy(sprite);
                Destroy(texture);
            }
        }
    }

    internal class XrClockCard : XrWidgetCard
    {
        private Text _time;
        private Text _date;
        private float _nextCheckAt;
        private long _shownMinute = -1;

        protected override Vector2 Pixels => new Vector2(640f, 320f);

        protected override void Compose()
        {
            Box(0f, 0f, 640f, 320f, 80, 20);
            _time = Label(128, 36f, 174f);
            _date = Label(64, 194f, 88f);
        }

        /// <summary>時刻だけ。枠も日付も出さない。</summary>
        protected void ComposeTimeOnly() => _time = Label(128, 0f, Pixels.y);

        private Text Label(int size, float top, float height)
        {
            var font = Resources.Load<Font>("Nunito-SemiBold");
            if (font == null) font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var text = Part("Text", 0f, top, 640f, height).gameObject.AddComponent<Text>();
            text.font = font;
            text.fontSize = size;
            text.alignment = TextAnchor.MiddleCenter;
            text.color = Color.white;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.resizeTextForBestFit = false;
            text.raycastTarget = false;
            return text;
        }

        private void Update()
        {
            if (Time.unscaledTime < _nextCheckAt) return;
            _nextCheckAt = Time.unscaledTime + 1f;

            var now = DateTime.Now;
            var minute = now.Ticks / TimeSpan.TicksPerMinute;
            if (minute == _shownMinute) return;
            _shownMinute = minute;
            _time.text = WidgetRules.Time(now);
            if (_date != null) _date.text = WidgetRules.Date(now);
        }
    }

    internal sealed class XrPalmClockCard : XrClockCard
    {
        protected override Vector2 Pixels => new Vector2(640f, 174f);

        protected override void Compose() => ComposeTimeOnly();
    }

    internal sealed class XrBatteryCard : XrWidgetCard
    {
        private const float ReadIntervalSeconds = 5f;
        private const float LevelWidth = 164f;
        private const float LevelMinWidth = 8f;

        private static readonly Color ChargingColor = new Color(0.30f, 0.85f, 0.39f);

        private Image _levelBar;
        private Image _bolt;
        private float _nextReadAt;
        private float _level = float.NaN;
        private BatteryStatus _status;

        protected override Vector2 Pixels => new Vector2(210f, 96f);

        protected override void Compose()
        {
            // 端子の左の角は外枠に隠れる
            Box(190f, 32f, 20f, 32f, 8);
            Box(0f, 0f, 200f, 96f, 20, 10);
            _levelBar = Box(18f, 18f, LevelWidth, 60f, 4);
            _levelBar.enabled = false;

            _bolt = Part("Bolt", 64f, 12f, 72f, 72f).gameObject.AddComponent<Image>();
            _bolt.sprite = Resources.Load<Sprite>("BoltIcon");
            _bolt.raycastTarget = false;
            _bolt.enabled = false;
        }

        private void Update()
        {
            if (Time.unscaledTime < _nextReadAt) return;
            _nextReadAt = Time.unscaledTime + ReadIntervalSeconds;

            var level = SystemInfo.batteryLevel;
            var status = SystemInfo.batteryStatus;
            var first = float.IsNaN(_level);
            if (level == _level && status == _status) return;
            // 端末が何を返すかは機種によるので、組み立てるたびに 1 回だけ出す
            if (first) Debug.Log($"[Mascot] XR widgets: battery level={level:F2} status={status}");
            _level = level;
            _status = status;

            // ★ 稲妻は白いので、充電中は残量を緑にして見分けられるようにする
            var charging = status == BatteryStatus.Charging;
            _bolt.enabled = charging;
            _levelBar.color = charging ? ChargingColor : Color.white;
            _levelBar.enabled = level > 0f;
            if (level > 0f)
            {
                _levelBar.rectTransform.sizeDelta =
                    new Vector2(Mathf.Max(LevelMinWidth, LevelWidth * Mathf.Clamp01(level)), 60f);
            }
        }
    }
}
