using System;
using System.Collections.Generic;
using ChatterMascot.Ui;
using UnityEngine;
using UnityEngine.UI;

namespace ChatterMascot.Xr
{
    /// <summary>
    /// 共有するディスプレイ・アプリ・ウインドウを選ぶパネル。world-space <c>Canvas</c> + legacy uGUI で、
    /// アプリのアイコンを棚（Dock のような帯）に並べ、選ぶとそのウインドウ（複数ならウインドウの一覧）へ進む。
    ///
    /// ★ <b>入力は <c>EventSystem</c> を使わない。</b> レイとパネル平面の交点（<see cref="XrPanelPlacement"/>）を
    ///   パネルのピクセル座標で受け、棚は <see cref="XrShareRules.HitIndex"/>、行は矩形で自前に当てる。
    /// ★ <b>ホストとの通信は持たない。</b> 状態は <see cref="Refresh"/> で受け、選択は <see cref="WindowChosen"/> / <see cref="DisplayChosen"/> で返す。
    /// ★ 一覧が変わったときだけ組み直す。アイコンの Texture / Sprite は作り直すたびに破棄する。
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(RectTransform))]
    [RequireComponent(typeof(Canvas))]
    public sealed class XrSharePanel : MonoBehaviour
    {
        // ── 見た目の既定値（実測値ではない） ─────────────────────
        private const float WidthMeters = 0.35f * 640f / 480f;
        private const float WidthPixels = 640f;
        private const float PixelsToMeters = WidthMeters / WidthPixels;

        /// <summary>設定パネルより奥に置く倍率（大きさは同じ）。アイコンの棚で背が高くなり、近いと圧迫感があるため。既定値。</summary>
        private const float DistanceScale = 1.5f;

        private const float PaddingPixels = 20f;
        private const float SidePaddingPixels = 16f;
        private const float HeadingHeightPixels = 36f;
        private const float RowHeightPixels = 44f;
        private const float RowSpacingPixels = 10f;
        private const float MessageHeightPixels = 120f;

        /// <summary>ホストが開くのを待つ上限（秒）。ホストの待ちより長く取る。</summary>
        private const float OpenTimeoutSeconds = 20f;

        private const float ShelfPaddingPixels = 10f;
        private const float CellWidthPixels = 72f;
        private const float CellHeightPixels = 92f;
        private const float IconPixels = 48f;
        private const float IconTopPixels = 4f;
        private const float NameTopPixels = 56f;
        private const float NameHeightPixels = 32f;

        private const float HeadingFontSize = 24f;
        private const float LabelFontSize = 22f;
        private const float MessageFontSize = 20f;
        private const float NameFontSize = 13f;

        private const int RoundedRadiusPixels = 12;
        private const int RoundedTextureSize = RoundedRadiusPixels * 2 + 2;

        private static readonly Color PanelColor = new Color(0.04f, 0.04f, 0.07f, 0.92f);
        private static readonly Color ShelfColor = new Color(1f, 1f, 1f, 0.07f);
        private static readonly Color RowColor = new Color(1f, 1f, 1f, 0.05f);
        private static readonly Color CloseRowColor = new Color(1f, 1f, 1f, 0.1f);
        private static readonly Color HoverColor = new Color(1f, 1f, 1f, 0.16f);
        private static readonly Color NoIconColor = new Color(1f, 1f, 1f, 0.18f);
        private static readonly Color HeadingColor = new Color(0.75f, 0.82f, 1f, 1f);
        private static readonly Color DimColor = new Color(1f, 1f, 1f, 0.35f);
        private static readonly Color LabelColor = Color.white;

        /// <summary>押せる行 1 つ。<see cref="Area"/> はパネルの左上を原点に右・下を正とするピクセル。</summary>
        private sealed class Row
        {
            public Rect Area;
            public Image Background;
            public Color Normal;
            public Action Press;
        }

        /// <summary>選んだウインドウの ID。この後に <see cref="Closed"/> が続く。</summary>
        public event Action<long> WindowChosen;

        /// <summary>選んだディスプレイの ID。この後に <see cref="Closed"/> が続く。</summary>
        public event Action<long> DisplayChosen;

        /// <summary>ウインドウの無いアプリを開くよう頼む（アプリの ID）。</summary>
        public event Action<string> AppOpenRequested;

        /// <summary>前回の共有の再開を頼む（ウインドウの ID を並びの順に）。この後に <see cref="Closed"/> が続く。</summary>
        public event Action<long[]> ResumeRequested;

        public event Action Closed;

        /// <summary>開くのを待っている間に「戻る」を押した。ホストの待ちを取り消すために、一覧を求め直す。</summary>
        public event Action OpenCancelled;

        public bool IsOpen { get; private set; }

        private RectTransform _panelRect;
        private XrPanelPlacement _placement;
        private bool _built;
        private Texture2D _roundTexture;
        private Sprite _roundSprite;

        private UiText _text;
        private ShareLink _link;
        private int _version = -1;
        private ShareWindowList _list;

        /// <summary>棚の並び（<see cref="XrShareRules.WithDisplays"/>）。一覧が無い・拒否なら null。</summary>
        private ShareApp[] _apps;

        private Sprite _displayIcon;
        private IReadOnlyList<(long Id, string App)> _lastShares = new (long, string)[0];
        private readonly List<Sprite> _icons = new List<Sprite>();

        /// <summary>ウインドウの一覧を出しているアプリ。アプリの一覧なら -1。</summary>
        private int _selectedApp = -1;

        private string _selectedName;

        /// <summary>アプリを開く依頼の途中・失敗後の表示。<see cref="_openName"/> が null なら出していない。</summary>
        private string _openName;

        private bool _openFailed;

        private int _appearedAtOpen;
        private float _openStartedAt;
        private int _appearedNow;
        private float _timeNow;

        private readonly List<GameObject> _parts = new List<GameObject>();
        private readonly List<Row> _rows = new List<Row>();
        private readonly List<Image> _cells = new List<Image>();
        private Vector2 _shelfOrigin;
        private int _columns;
        private float _gridWidth;

        private Row _hoverRow;
        private int _hoverCell = -1;

        public void Open(Transform userCamera, UiText text)
        {
            EnsureBuilt();
            _text = text;
            _link = ShareLink.Disconnected;
            _version = -1;

            IsOpen = true;
            gameObject.SetActive(true);
            Rebuild();
            _placement.Place(userCamera);
        }

        /// <summary>
        /// ホストとの繋がりと一覧の版を渡す。毎フレーム呼んでよい（変わったときだけ組み直す）。
        /// <paramref name="readList"/> は版が変わったときだけ呼ぶ。
        /// </summary>
        public void Refresh(
            ShareLink link, int version, int boardsAppeared, float now, Func<string> readList, IReadOnlyList<(long Id, string App)> lastShares)
        {
            if (!IsOpen) return;
            _lastShares = lastShares;
            _appearedNow = boardsAppeared;
            _timeNow = now;

            if (_openName != null && !_openFailed)
            {
                var outcome = XrShareRules.OpenProgress(_appearedAtOpen, boardsAppeared, now - _openStartedAt, OpenTimeoutSeconds);
                if (outcome == XrShareRules.OpenOutcome.Started)
                {
                    Close();
                    return;
                }
                if (outcome == XrShareRules.OpenOutcome.TimedOut)
                {
                    _openFailed = true;
                    Rebuild();
                }
            }
            if (link == _link && version == _version) return;

            _link = link;
            if (version != _version)
            {
                _version = version;
                LoadList(version == 0 ? null : readList());
            }
            Rebuild();
        }

        public void Close()
        {
            if (!IsOpen) return;

            IsOpen = false;
            ClearHover();
            FreeIcons();
            _list = null;
            _apps = null;
            _selectedApp = -1;
            _openName = null;
            gameObject.SetActive(false);

            if (Closed != null) Closed();
        }

        private void LateUpdate()
        {
            if (IsOpen) _placement.Follow();
        }

        private void OnDestroy()
        {
            FreeIcons();
            if (_roundSprite != null) Destroy(_roundSprite);
            if (_roundTexture != null) Destroy(_roundTexture);
        }

        // ── 入力 ───────────────────────────────────────────────

        /// <summary>レイの下の行・アイコンのハイライトを更新する。毎フレーム呼ぶ。</summary>
        public bool TryHover(Ray ray)
        {
            if (!IsOpen) return false;
            if (!_placement.TryLocalPoint(ray, out var local, out _))
            {
                ClearHover();
                return false;
            }
            UpdateHover(local);
            return true;
        }

        /// <summary>レイがパネルの矩形の中に入っていれば、その平面上のワールド座標を返す（カーソルの位置）。</summary>
        public bool TryHit(Ray ray, out Vector3 point)
        {
            point = default;
            return IsOpen && _placement.TryLocalPoint(ray, out _, out point);
        }

        /// <returns>レイがパネルの矩形の中に入っていたか（何も押さなくても true）。</returns>
        public bool TryPress(Ray ray)
        {
            if (!IsOpen || !_placement.TryLocalPoint(ray, out var local, out _)) return false;

            UpdateHover(local);
            if (_hoverRow != null) _hoverRow.Press();
            else if (_hoverCell >= 0) PressApp(_hoverCell);
            return true;
        }

        public void ClearHover()
        {
            if (_hoverRow != null && _hoverRow.Background != null) _hoverRow.Background.color = _hoverRow.Normal;
            if (_hoverCell >= 0 && _hoverCell < _cells.Count && _cells[_hoverCell] != null) _cells[_hoverCell].color = Color.clear;
            _hoverRow = null;
            _hoverCell = -1;
        }

        private void UpdateHover(Vector2 local)
        {
            var point = new Vector2(local.x, -local.y);

            Row row = null;
            foreach (var candidate in _rows)
            {
                if (!candidate.Area.Contains(point)) continue;
                row = candidate;
                break;
            }

            var cell = -1;
            if (row == null && _cells.Count > 0)
            {
                cell = XrShareRules.HitIndex(
                    point - _shelfOrigin, _cells.Count, _columns, _gridWidth, CellWidthPixels, CellHeightPixels);
            }

            if (row == _hoverRow && cell == _hoverCell) return;

            ClearHover();
            _hoverRow = row;
            _hoverCell = cell;
            if (row != null) row.Background.color = HoverColor;
            if (cell >= 0) _cells[cell].color = HoverColor;
        }

        private void PressApp(int index)
        {
            var app = _apps[index];
            if (app.windows.Length == 0)
            {
                if (app.app.Length == 0) return;
                _openName = app.name;
                _openFailed = false;
                _appearedAtOpen = _appearedNow;
                _openStartedAt = _timeNow;
                if (AppOpenRequested != null) AppOpenRequested(app.app);
                Rebuild();
                return;
            }
            // 1 つだけでも、もう板になっていれば選べないので、その行の一覧を見せる
            if (app.windows.Length == 1 && !app.windows[0].shared)
            {
                Choose(app, app.windows[0].id);
                return;
            }

            _selectedApp = index;
            _selectedName = app.name;
            Rebuild();
        }

        private void Resume(long[] ids)
        {
            if (ResumeRequested != null) ResumeRequested(ids);
            Close();
        }

        private void Choose(ShareApp app, long id)
        {
            var chosen = app.isDisplays ? DisplayChosen : WindowChosen;
            if (chosen != null) chosen(id);
            Close();
        }

        // ── 一覧 ───────────────────────────────────────────────

        private void LoadList(string json)
        {
            FreeIcons();
            _list = XrShareRules.Parse(json);

            _apps = _list != null && !_list.denied ? XrShareRules.WithDisplays(_list, _text.XrShareDisplay) : null;
            if (_apps != null)
            {
                foreach (var app in _apps) _icons.Add(DecodeIcon(app.icon));
            }

            // 選んでいたアプリが無くなった・入れ替わったら、アプリの一覧へ戻る
            if (_selectedApp >= 0 && (_apps == null || _selectedApp >= _apps.Length || _apps[_selectedApp].name != _selectedName))
                _selectedApp = -1;
        }

        private static Sprite DecodeIcon(string base64)
        {
            if (string.IsNullOrEmpty(base64)) return null;

            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                if (texture.LoadImage(Convert.FromBase64String(base64)))
                    return Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height), new Vector2(0.5f, 0.5f));
            }
            catch (FormatException)
            {
            }
            Destroy(texture);
            return null;
        }

        private void FreeIcons()
        {
            foreach (var sprite in _icons)
            {
                if (sprite == null) continue;
                var texture = sprite.texture;
                Destroy(sprite);
                Destroy(texture);
            }
            _icons.Clear();
        }

        // ── 組み立て ───────────────────────────────────────────

        private void EnsureBuilt()
        {
            if (_built) return;
            _built = true;

            _panelRect = (RectTransform)transform;
            // ★ pivot は左上（XrPanelPlacement の前提）。子はこの左上からの距離で置く
            _panelRect.pivot = new Vector2(0f, 1f);
            _panelRect.sizeDelta = new Vector2(WidthPixels, PaddingPixels * 2f);
            _placement = new XrPanelPlacement(_panelRect, PixelsToMeters, DistanceScale);

            GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            transform.localScale = Vector3.one * PixelsToMeters;
            gameObject.AddComponent<Image>().color = PanelColor;

            BuildRoundedSprite();
            _displayIcon = Resources.Load<Sprite>("DisplayIcon");
            gameObject.SetActive(false);
        }

        /// <summary>角丸の 9 分割スプライト。棚とアイコンのハイライトに使う。</summary>
        private void BuildRoundedSprite()
        {
            var size = RoundedTextureSize;
            _roundTexture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color[size * size];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    // 角の円の中心からの距離で縁を滑らかにする
                    var cx = Mathf.Clamp(x + 0.5f, RoundedRadiusPixels, size - RoundedRadiusPixels);
                    var cy = Mathf.Clamp(y + 0.5f, RoundedRadiusPixels, size - RoundedRadiusPixels);
                    var distance = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(cx, cy));
                    pixels[y * size + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(RoundedRadiusPixels - distance + 0.5f));
                }
            }
            _roundTexture.SetPixels(pixels);
            _roundTexture.Apply();

            _roundSprite = Sprite.Create(
                _roundTexture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect,
                new Vector4(RoundedRadiusPixels, RoundedRadiusPixels, RoundedRadiusPixels, RoundedRadiusPixels));
        }

        private void Rebuild()
        {
            ClearHover();
            foreach (var part in _parts) Destroy(part);
            _parts.Clear();
            _rows.Clear();
            _cells.Clear();

            var apps = _apps;
            var message = MessageFor(apps);
            var opening = message == null && _openName != null;
            if (opening) message = _openFailed ? _text.XrShareOpenFailed(_openName) : _text.XrShareOpening(_openName);
            var windowsOf = !opening && message == null && _selectedApp >= 0 ? apps[_selectedApp] : null;

            var y = PaddingPixels;
            var heading = opening ? _openName : windowsOf != null ? windowsOf.name : _text.XrShareHeading;
            Label(Child(SidePaddingPixels, y, WidthPixels - SidePaddingPixels * 2f, HeadingHeightPixels), heading,
                HeadingFontSize, HeadingColor, TextAnchor.MiddleCenter);
            y += HeadingHeightPixels + RowSpacingPixels;

            if (message != null) y = BuildMessage(message, y);
            else if (windowsOf != null) y = BuildWindows(windowsOf, y);
            else
            {
                // ディスプレイの共有中は、元のウインドウの並びへ戻れるように出す
                if (_link != ShareLink.Sharing || XrShareRules.SharingDisplay(_list))
                {
                    var restorable = XrShareRules.Restorable(_lastShares, _list);
                    if (restorable.Length > 0) y = BuildRow(_text.XrShareResume(restorable.Length), y, RowColor, () => Resume(restorable));
                }
                y = BuildShelf(apps, y);
            }

            if (windowsOf != null || opening) y = BuildRow(_text.XrShareBack, y, RowColor, Back);
            y = BuildRow(_text.XrClose, y, CloseRowColor, Close);

            _panelRect.sizeDelta = new Vector2(WidthPixels, y - RowSpacingPixels + PaddingPixels);
            _placement.Fit();
        }

        private void Back()
        {
            var cancelOpen = _openName != null && !_openFailed;
            _selectedApp = -1;
            _openName = null;
            Rebuild();
            if (!cancelOpen) return;
            if (OpenCancelled != null) OpenCancelled();
        }

        private string MessageFor(ShareApp[] apps)
        {
            if (_link == ShareLink.Disconnected) return _text.XrShareNotConnected;
            if (_list == null) return _text.XrShareLoading;
            if (_list.denied) return _text.XrShareDenied;
            return apps.Length == 0 ? _text.XrShareEmpty : null;
        }

        private float BuildMessage(string message, float y)
        {
            var text = Label(Child(SidePaddingPixels, y, WidthPixels - SidePaddingPixels * 2f, MessageHeightPixels), message,
                MessageFontSize, LabelColor, TextAnchor.MiddleCenter);
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            return y + MessageHeightPixels + RowSpacingPixels;
        }

        private float BuildShelf(ShareApp[] apps, float y)
        {
            var width = WidthPixels - SidePaddingPixels * 2f;
            _gridWidth = width - ShelfPaddingPixels * 2f;
            _columns = XrShareRules.Columns(_gridWidth, CellWidthPixels);
            var rows = XrShareRules.Rows(apps.Length, _columns);
            var height = rows * CellHeightPixels + ShelfPaddingPixels * 2f;

            var shelf = Child(SidePaddingPixels, y, width, height);
            var shelfImage = shelf.gameObject.AddComponent<Image>();
            shelfImage.sprite = _roundSprite;
            shelfImage.type = Image.Type.Sliced;
            shelfImage.color = ShelfColor;

            // ★ 当たり判定の原点は、セルの並びの左上（棚の余白の内側）
            _shelfOrigin = new Vector2(SidePaddingPixels + ShelfPaddingPixels, y + ShelfPaddingPixels);
            var nameWidth = CellWidthPixels - 8f;

            for (var i = 0; i < apps.Length; i++)
            {
                var origin = XrShareRules.CellOrigin(i, _columns, _gridWidth, CellWidthPixels, CellHeightPixels);
                var cell = Child(_shelfOrigin.x + origin.x, _shelfOrigin.y + origin.y, CellWidthPixels, CellHeightPixels);
                var background = cell.gameObject.AddComponent<Image>();
                background.sprite = _roundSprite;
                background.type = Image.Type.Sliced;
                background.color = Color.clear;
                _cells.Add(background);

                var icon = new GameObject("Icon", typeof(RectTransform)).AddComponent<Image>();
                var iconRect = icon.rectTransform;
                iconRect.SetParent(cell, false);
                Anchor(iconRect, (CellWidthPixels - IconPixels) / 2f, IconTopPixels, IconPixels, IconPixels);
                if (apps[i].windows.Length == 0 && apps[i].app.Length == 0) icon.color = DimColor;
                // ★ Resources のスプライトは _icons に混ぜない（FreeIcons が Texture ごと破棄する）
                var appIcon = apps[i].isDisplays ? _displayIcon : _icons[i];
                if (appIcon != null)
                {
                    icon.sprite = appIcon;
                    icon.preserveAspect = true;
                }
                else
                {
                    icon.sprite = _roundSprite;
                    icon.type = Image.Type.Sliced;
                    icon.color = NoIconColor;
                }

                var name = XrSettingsPanel.BuildText(cell, Vector2.zero, Vector2.one, TextAnchor.UpperCenter, NameFontSize, LabelColor);
                Anchor(name.rectTransform, 4f, NameTopPixels, nameWidth, NameHeightPixels);
                SetEllipsized(name, apps[i].name, nameWidth);
            }
            return y + height + RowSpacingPixels;
        }

        private float BuildWindows(ShareApp app, float y)
        {
            for (var i = 0; i < app.windows.Length; i++)
            {
                var id = app.windows[i].id;
                var label = XrShareRules.WindowLabel(app.name, app.windows[i].title, i);
                y = BuildRow(label, y, RowColor, () => Choose(app, id), TextAnchor.MiddleLeft, !app.windows[i].shared);
            }
            return y;
        }

        /// <summary>押せる行を 1 つ足し、次の行の上端を返す。</summary>
        private float BuildRow(
            string label, float y, Color normal, Action press, TextAnchor alignment = TextAnchor.MiddleCenter, bool enabled = true)
        {
            var width = WidthPixels - SidePaddingPixels * 2f;
            var rect = Child(SidePaddingPixels, y, width, RowHeightPixels);
            var background = rect.gameObject.AddComponent<Image>();
            background.color = normal;

            var text = Label(rect, label, LabelFontSize, enabled ? LabelColor : DimColor, alignment);
            text.rectTransform.offsetMin = new Vector2(SidePaddingPixels, 0f);
            text.rectTransform.offsetMax = new Vector2(-SidePaddingPixels, 0f);
            SetEllipsized(text, label, width - SidePaddingPixels * 2f);

            // 押せない行は当たりに含めない（ホバーの強調も出ない）
            if (enabled) _rows.Add(new Row
            {
                Area = new Rect(SidePaddingPixels, y, width, RowHeightPixels),
                Background = background,
                Normal = normal,
                Press = press,
            });
            return y + RowHeightPixels + RowSpacingPixels;
        }

        /// <summary>パネルの左上から (x, top) の位置に、幅 w・高さ h の矩形を作る（Rebuild で破棄される）。</summary>
        private RectTransform Child(float x, float top, float w, float h)
        {
            var go = new GameObject("Part", typeof(RectTransform));
            var rect = (RectTransform)go.transform;
            rect.SetParent(transform, false);
            Anchor(rect, x, top, w, h);
            _parts.Add(go);
            return rect;
        }

        private static void Anchor(RectTransform rect, float x, float top, float w, float h)
        {
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.sizeDelta = new Vector2(w, h);
            rect.anchoredPosition = new Vector2(x, -top);
        }

        private static Text Label(RectTransform parent, string text, float fontSize, Color color, TextAnchor alignment)
        {
            var label = XrSettingsPanel.BuildText(parent, Vector2.zero, Vector2.one, alignment, fontSize, color);
            label.text = text;
            return label;
        }

        /// <summary>1 行に収め、はみ出す分は「…」にする。</summary>
        private static void SetEllipsized(Text text, string value, float maxWidth)
        {
            text.resizeTextForBestFit = false;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            var settings = text.GetGenerationSettings(Vector2.zero);
            text.text = XrShareRules.Ellipsize(
                value, maxWidth, s => text.cachedTextGeneratorForLayout.GetPreferredWidth(s, settings) / text.pixelsPerUnit);
        }
    }
}
