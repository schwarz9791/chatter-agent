using System;
using System.Collections.Generic;
using ChatterMascot.Settings;
using UnityEngine;
using UnityEngine.UI;

namespace ChatterMascot.Xr
{
    /// <summary>
    /// 設定パネルのレンダラ。world-space <c>Canvas</c> + legacy uGUI（<c>Image</c> / <c>Text</c>）で
    /// <see cref="SettingSpec"/> の並びを描く。<c>Kind</c> だけを見て行を組む。
    ///
    /// ★★ <b>このファイルに設定のキー定数や具体的なキー文字列・項目ラベルの日本語を
    ///   1つも書かないこと。</b> キーは <see cref="SettingSpec.Key"/> を不透明に持ち回すだけで、
    ///   意味は <c>XrSettingsBridge</c> だけが知る。パネル自体の文言（「閉じる」）は
    ///   <see cref="Open"/> の引数として外から渡す。
    ///
    /// ★ <b>入力は <c>EventSystem</c> を使わない。</b> <c>XRI</c> も <c>TrackedDeviceRaycaster</c> も
    ///   要らない —— レイとパネル平面（このオブジェクトの <c>RectTransform</c>）の交点を求め、
    ///   行の矩形と自前で当たり判定する（<see cref="TryHover"/> / <see cref="TryPress"/>）。
    ///
    /// ★ <b>同じ項目構成（キーの並び）での更新は行を作り直さない。</b> 値・有効/無効・note だけ
    ///   差し替える。構成そのもの（キー・種類の並び）が変わったときだけ作り直す。
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(RectTransform))]
    [RequireComponent(typeof(Canvas))]
    public sealed class XrSettingsPanel : MonoBehaviour
    {
        // ── 見た目の既定値（実測値ではない。読みやすさ優先の目安） ──────────────
        private const float WidthMeters = 0.35f;
        private const float WidthPixels = 480f;
        private const float PixelsToMeters = WidthMeters / WidthPixels;

        private const float PaddingPixels = 20f;
        private const float RowHeightPixels = 44f;
        private const float RowSpacingPixels = 10f;
        private const float SectionGapPixels = 18f;
        private const float NoteHeightPixels = 24f;
        private const float SidePaddingPixels = 16f;

        /// <summary>ラベルと値を分ける横位置（行の幅に対する割合）。Choice はラベルが空なら使わない。</summary>
        private const float ValueColumnStart = 0.58f;

        /// <summary>行の内寸（左右の余白を除いた幅）。Choice の ‹ › の列幅をこの割合で決める。</summary>
        private const float RowContentWidthPixels = WidthPixels - SidePaddingPixels * 2f;

        /// <summary>Choice の ‹ › 1つぶんの幅。既定値——タップしやすい大きさを優先した目安。</summary>
        private const float ChoiceArrowWidthPixels = 32f;

        /// <summary>値欄の中で ‹ › が占める割合（行の幅に対して）。</summary>
        private const float ChoiceArrowFraction = ChoiceArrowWidthPixels / RowContentWidthPixels;

        // ── PIN のダイヤル（4 列の箱。各列は上から ▲ ・数字・▼） ──────────────
        // ★ 箱の幅は行の内寸から決める（左右の余白と列の間を引いて 4 等分）。当たり判定も同じ式を使う。
        private const int PinColumns = SettingsSchema.PinLength;
        private const float PinLabelHeightPixels = 32f;
        private const float PinArrowHeightPixels = 36f;
        private const float PinDigitHeightPixels = 60f;
        private const float PinBoxHeightPixels = PinArrowHeightPixels * 2f + PinDigitHeightPixels;
        private const float PinBoxGapPixels = 12f;
        private const float PinRowBottomPixels = 8f;
        private const float PinRowHeightPixels = PinLabelHeightPixels + PinBoxHeightPixels + PinRowBottomPixels;
        private const float PinBoxWidthPixels =
            (RowContentWidthPixels - SidePaddingPixels * 2f - PinBoxGapPixels * (PinColumns - 1)) / PinColumns;
        private const float PinDigitFontSize = 44f;

        // ── 段のスライダー（上の段がラベルと値、下の段が溝） ──────────────
        // ★ 溝を含む下の段の全体（行の幅いっぱい × SliderTrackStageHeightPixels）が当たり判定の帯。
        //   溝の見た目（SliderGrooveHeightPixels）よりずっと広く、つまみやすさを優先する。
        private const float SliderLabelHeightPixels = 32f;
        private const float SliderTrackStageHeightPixels = 40f;
        private const float SliderRowHeightPixels = SliderLabelHeightPixels + SliderTrackStageHeightPixels;
        private const float SliderGrooveHeightPixels = 8f;
        private const float SliderThumbWidthPixels = 20f;
        private const float SliderThumbHeightPixels = 28f;
        private const float SliderTickWidthPixels = 3f;
        private const float SliderTickHeightPixels = 14f;

        /// <summary>段の位置の範囲（行のローカル x）。つまみが行からはみ出さないよう、両端はつまみの半幅だけ内側。</summary>
        private const float SliderTrackLeft = SidePaddingPixels + SliderThumbWidthPixels / 2f;
        private const float SliderTrackRight = RowContentWidthPixels - SliderTrackLeft;

        private const float LabelFontSize = 22f;
        private const float ValueFontSize = 22f;
        private const float NoteFontSize = 15f;
        private const float SectionFontSize = 24f;

        /// <summary>長い文字列を枠に収めるときに縮めてよい下限。既定値。</summary>
        private const int MinFontSize = 12;

        private static readonly Color PanelColor = new Color(0.04f, 0.04f, 0.07f, 0.92f);
        private static readonly Color RowColor = new Color(1f, 1f, 1f, 0.05f);
        private static readonly Color RowHoverColor = new Color(1f, 1f, 1f, 0.16f);
        private static readonly Color LabelColor = Color.white;
        private static readonly Color NoteColor = new Color(0.85f, 0.85f, 0.9f, 0.75f);
        private static readonly Color DisabledLabelColor = new Color(1f, 1f, 1f, 0.4f);
        private static readonly Color DisabledNoteColor = new Color(0.85f, 0.85f, 0.9f, 0.35f);
        private static readonly Color SectionColor = new Color(0.75f, 0.82f, 1f, 1f);
        private static readonly Color PinBoxColor = new Color(1f, 1f, 1f, 0.12f);
        private static readonly Color CloseRowColor = new Color(1f, 1f, 1f, 0.1f);
        private static readonly Color TabSelectedColor = new Color(0.75f, 0.82f, 1f, 0.3f);

        private static readonly Color SliderGrooveColor = new Color(1f, 1f, 1f, 0.18f);
        private static readonly Color SliderTickColor = new Color(1f, 1f, 1f, 0.45f);
        private static readonly Color SliderFillColor = new Color(0.75f, 0.82f, 1f, 0.55f);

        /// <summary>選べないスライダーの部品の濃さ（アルファへの係数）。</summary>
        private const float SliderDisabledAlpha = 0.4f;

        /// <summary>タブどうしの間隔。</summary>
        private const float TabGapPixels = 6f;

        /// <summary>Choice で、ホバーしている側の ‹ / › を目立たせる色。</summary>
        private static readonly Color ChoiceActiveArrowColor = new Color(0.75f, 0.82f, 1f, 1f);

        /// <summary>行1件。<b>作り直さない更新</b>のために、見た目のパーツを持ち回る。</summary>
        private sealed class Row
        {
            public SettingSpec Spec;
            public RectTransform Rect;
            public Image Background;
            public Text Label;
            public Text Value;
            public Text Note;
            public RectTransform NoteRect;

            /// <summary>Choice だけが持つ ‹ / › の表示。<c>Bool</c> / <c>Button</c> では null。</summary>
            public Text ChoicePrev;
            public Text ChoiceNext;

            /// <summary>Slider だけが持つ溝まわりの表示。それ以外では null。</summary>
            public Image SliderGroove;
            public Image SliderFill;
            public Image[] SliderTicks;
            public Image SliderThumb;

            /// <summary>Pin だけが持つ列ごとの表示。それ以外では null。</summary>
            public Text[] PinUp;
            public Text[] PinDigit;
            public Text[] PinDown;

            /// <summary>この行が操作を受け付けるか（<c>Section</c> や <c>Enabled=false</c> は不可）。</summary>
            public bool Interactive;
        }

        /// <summary>タブの列の 1 つ。</summary>
        private sealed class TabButton
        {
            public RectTransform Rect;
            public Image Background;
        }

        /// <summary>1 つのタブとその中身（次の <see cref="SettingKind.Tab"/> までの項目）。</summary>
        private sealed class TabGroup
        {
            public string Label;
            public readonly List<SettingSpec> Items = new List<SettingSpec>();
        }

        /// <summary>行が押されたときの振る舞い。<b>キーの意味はここでは持たない</b>（値の作り方だけ）。</summary>
        private enum RowAction
        {
            None,
            ToggleBool,
            Choice,
            Slider,
            Press,
            Pin,
        }

        public event Action<string, string> SettingChanged;

        /// <summary>パネル自体の「閉じる」が押された（もう閉じ終わっている）。</summary>
        public event Action Closed;

        public bool IsOpen { get; private set; }

        private RectTransform _panelRect;
        private Canvas _canvas;

        private RectTransform _closeRect;
        private Image _closeBackground;
        private Text _closeLabel;

        private readonly List<Row> _rows = new List<Row>();
        private readonly List<TabButton> _tabButtons = new List<TabButton>();

        /// <summary>
        /// 選んでいるタブのラベル。<b>ラベルで覚える</b>ので、パネルを閉じて開き直しても、
        /// タブの無いページ（ペアリング・ウィジェット）から戻っても保たれる。並びに無ければ先頭のタブを見せる。
        /// </summary>
        private string _selectedTab;

        /// <summary>最後に渡された並び。タブを押したときの描き直しに使う。</summary>
        private IReadOnlyList<SettingSpec> _lastItems;

        private int _hoveredTab = -1;
        private int _selectedTabIndex = -1;

        /// <summary>直近のタブのあるページの高さ。タブの無いページ（ペアリング・ウィジェット）も、この高さで縮尺を決める。</summary>
        private float _tabbedPanelHeight;

        /// <summary>
        /// <see cref="Rebuild"/> が <see cref="NewChild"/> で作った矩形の全部（行・note・見出し・
        /// section の note・タブ・フッター）。<b><see cref="BuildCloseRow"/> の分は含めない</b>（作り直さない）。
        /// <see cref="Rebuild"/> の作り直しで、ここに載っているものだけを破棄する。
        /// </summary>
        private readonly List<RectTransform> _builtRects = new List<RectTransform>();

        private string _layoutSignature = "";

        private Row _hoveredRow;

        /// <summary>
        /// Pin の行だけで意味を持つ、ホバー中の列（箱の外なら -1）。
        /// このとき <see cref="_hoveredIsNext"/> は「上半分（▲）か」を表す。
        /// </summary>
        private int _hoveredColumn = -1;

        private bool _hoveredIsNext;
        private bool _hoveringClose;

        private bool _built;

        /// <summary>
        /// つまんで動かしているスライダーの項目キー。動かしていなければ null。
        /// ★ <see cref="Row"/> の参照ではなくキーで持つ。ドラッグ中に行が作り直されても引き直して続けるため。
        /// </summary>
        private string _dragKey;

        /// <summary>ドラッグ中に最後に通知した値。同じ段の間は通知しない。</summary>
        private string _dragValue;

        private XrPanelPlacement _placement;

        public void Open(Transform userCamera, string closeLabel, IReadOnlyList<SettingSpec> items)
        {
            EnsureBuilt();
            _closeLabel.text = closeLabel ?? "";

            IsOpen = true;
            gameObject.SetActive(true);
            Rebuild(items);
            _placement.Place(userCamera);
        }

        /// <summary>開いている間に項目を更新する。閉じていれば何もしない。</summary>
        public void Refresh(IReadOnlyList<SettingSpec> items)
        {
            if (!IsOpen) return;
            Rebuild(items);
        }

        public void Close()
        {
            if (!IsOpen) return;

            IsOpen = false;
            EndDrag();
            ClearHover();
            gameObject.SetActive(false);

            if (Closed != null) Closed();
        }

        /// <summary>
        /// レイの下にある行のハイライトを更新する。<b>毎フレーム、つまんでいなくても呼ぶこと。</b>
        /// </summary>
        /// <returns>レイがパネルの矩形の中に入っているか。</returns>
        public bool TryHover(Ray ray)
        {
            if (!IsOpen) return false;

            // ★ ドラッグ中はハイライトをその行に保ち、ほかの行へ移さない
            if (_dragKey != null) return true;

            if (!TryLocalPoint(ray, out var local, out _))
            {
                ClearHover();
                return false;
            }

            UpdateHover(local);
            return true;
        }

        /// <summary>
        /// パネルが開いていて、レイがパネルの矩形の中に入っていれば、その平面上のワールド座標を返す。
        /// カーソルを描く位置で、<see cref="TryPress"/> の当たり判定と同じ判定を通す。
        /// </summary>
        public bool TryHit(Ray ray, out Vector3 point)
        {
            point = default;
            return IsOpen && TryLocalPoint(ray, out _, out point);
        }

        /// <summary>
        /// レイの下にある行を押す。<see cref="SettingChanged"/> か <see cref="Closed"/> が発火しうる。
        /// </summary>
        /// <returns>レイがパネルの矩形の中に入っていたか（当たっていれば、具体的な操作が無くても
        /// <b>true</b>——呼び出し側はこれでつまみをパネルへ吸わせ、キャラの掴みへ流さない）。</returns>
        /// <param name="dragStarted">スライダーのドラッグを始めたか。true の間、呼び出し側は離すまで
        /// <see cref="Drag"/> を渡し、離したら <see cref="EndDrag"/> を呼ぶ。</param>
        public bool TryPress(Ray ray, out bool dragStarted)
        {
            dragStarted = false;
            if (!IsOpen) return false;
            if (!TryLocalPoint(ray, out var local, out _)) return false;

            UpdateHover(local);

            if (_hoveringClose)
            {
                Close();
                return true;
            }

            if (_hoveredTab >= 0)
            {
                SelectTab(_hoveredTab);
                return true;
            }

            if (_hoveredRow != null && _hoveredRow.Interactive)
            {
                if (RowActionFor(_hoveredRow.Spec) == RowAction.Slider)
                {
                    dragStarted = BeginDrag(_hoveredRow, local);
                    return true;
                }
                Invoke(_hoveredRow, _hoveredIsNext, _hoveredColumn);
            }
            return true;
        }

        // ── スライダーのドラッグ ───────────────────────────────

        /// <summary>
        /// 溝の帯の中でつまんだときだけ、その x の段へ飛んでドラッグを始める。
        /// ★ 帯の外（ラベルの段）では値を変えない。ラベルをつまんだだけで値が動くのを防ぐ。
        /// </summary>
        private bool BeginDrag(Row row, Vector2 panelLocal)
        {
            TryRowLocalPoint(row.Rect, panelLocal, out var rowLocal);
            if (-rowLocal.y < SliderLabelHeightPixels) return false;

            _dragKey = row.Spec.Key;
            _dragValue = row.Spec.Value;
            Debug.Log($"[Mascot] XR settings: slider drag started key={_dragKey} value={_dragValue}");
            ApplyDragX(row, rowLocal.x);
            return true;
        }

        /// <summary>
        /// つまんでいる間、毎フレーム呼ぶ。レイをパネルの<b>平面</b>へ投影した x だけを見るので、
        /// 矩形の外（上下）へ外れても続く。溝の端で止まる。
        /// </summary>
        public void Drag(Ray ray)
        {
            if (_dragKey == null || !IsOpen) return;

            var row = FindSliderRow(_dragKey);
            if (row == null) return;
            if (!_placement.TryPlanePoint(ray, out var local, out _)) return;

            TryRowLocalPoint(row.Rect, local, out var rowLocal);
            ApplyDragX(row, rowLocal.x);
        }

        /// <summary>つまみを離した（または追跡が外れた）。ドラッグ中でなければ何もしない。</summary>
        public void EndDrag()
        {
            if (_dragKey == null) return;

            Debug.Log($"[Mascot] XR settings: slider drag ended key={_dragKey} value={_dragValue}");
            _dragKey = null;
            _dragValue = null;
        }

        private void ApplyDragX(Row row, float rowX)
        {
            var choices = row.Spec.Choices;
            var index = XrSliderRules.NearestStep(rowX, SliderTrackLeft, SliderTrackRight, choices.Count);
            if (index < 0) return;

            var value = choices[index].Value;
            if (value == _dragValue) return;

            _dragValue = value;
            Raise(row.Spec.Key, value);
        }

        private Row FindSliderRow(string key)
        {
            foreach (var row in _rows)
            {
                if (row.Spec.Kind == SettingKind.Slider && row.Spec.Key == key) return row;
            }
            return null;
        }

        // ── 置き場所 ───────────────────────────────────────────

        private void LateUpdate()
        {
            if (IsOpen) _placement.Follow();
        }

        // ── 当たり判定 ─────────────────────────────────────────

        private bool TryLocalPoint(Ray ray, out Vector2 local, out Vector3 worldPoint) =>
            _placement.TryLocalPoint(ray, out local, out worldPoint);

        /// <summary>パネルのローカル座標を、ある行のローカル座標へ変換する。行の矩形の外なら false。</summary>
        private bool TryRowLocalPoint(RectTransform rect, Vector2 panelLocal, out Vector2 rowLocal)
        {
            var worldPoint = transform.TransformPoint(new Vector3(panelLocal.x, panelLocal.y, 0f));
            var localPoint = rect.InverseTransformPoint(worldPoint);
            rowLocal = new Vector2(localPoint.x, localPoint.y);
            return rect.rect.Contains(rowLocal);
        }

        private void UpdateHover(Vector2 local)
        {
            var hoveringClose = _closeRect != null && TryRowLocalPoint(_closeRect, local, out _);

            var tabHit = -1;
            if (!hoveringClose)
            {
                for (var i = 0; i < _tabButtons.Count; i++)
                {
                    if (!TryRowLocalPoint(_tabButtons[i].Rect, local, out _)) continue;
                    tabHit = i;
                    break;
                }
            }

            Row hit = null;
            var isNext = false;
            var column = -1;
            if (!hoveringClose && tabHit < 0)
            {
                foreach (var row in _rows)
                {
                    if (!row.Interactive) continue;
                    if (!TryRowLocalPoint(row.Rect, local, out var rowLocal)) continue;

                    hit = row;
                    if (row.Spec.Kind == SettingKind.Pin) isNext = PinHit(rowLocal, out column);
                    else isNext = HoverIsNext(row, rowLocal.x);
                    break;
                }
            }

            if (hit == _hoveredRow && hoveringClose == _hoveringClose && isNext == _hoveredIsNext && column == _hoveredColumn
                && tabHit == _hoveredTab) return;

            ClearHover();
            _hoveredTab = tabHit;
            _hoveredRow = hit;
            _hoveredIsNext = isNext;
            _hoveredColumn = column;
            _hoveringClose = hoveringClose;

            if (_hoveredRow != null)
            {
                _hoveredRow.Background.color = RowHoverColor;
                SetChoiceArrowColors(_hoveredRow, _hoveredIsNext);
                SetPinArrowColors(_hoveredRow, _hoveredColumn, _hoveredIsNext);
            }
            if (_hoveringClose && _closeBackground != null) _closeBackground.color = RowHoverColor;
            if (_hoveredTab >= 0 && _hoveredTab < _tabButtons.Count) _tabButtons[_hoveredTab].Background.color = RowHoverColor;
        }

        /// <summary>
        /// Choice の押す判定: <b>値欄の左半分 = 前、右半分 = 次。ラベル欄を押したら次。</b>
        /// ラベルが空の行は値欄が行の全幅になる（→ <see cref="BuildRow"/>）ので、行全体を
        /// 左右半分に分けるのと同じになる。Choice 以外は常に false（呼び出し側で無視される）。
        /// </summary>
        private static bool HoverIsNext(Row row, float localX)
        {
            if (row.Spec.Kind != SettingKind.Choice) return false;

            var hasLabel = !string.IsNullOrEmpty(row.Spec.Label);
            var valueAreaStartX = hasLabel ? row.Rect.rect.width * ValueColumnStart : 0f;
            if (localX < valueAreaStartX) return true; // ラベル欄

            var valueAreaMidX = (valueAreaStartX + row.Rect.rect.width) / 2f;
            return localX >= valueAreaMidX;
        }

        /// <summary>
        /// Pin の押す判定: 箱の列と、箱の上半分（▲ = 上げる）か下半分（▼ = 下げる）か。
        /// 箱の外（列の間・ラベルの段・下の余白）は <paramref name="column"/> が -1 で、押しても何も起きない。
        /// </summary>
        private static bool PinHit(Vector2 rowLocal, out int column)
        {
            column = -1;
            var fromBoxTop = -rowLocal.y - PinLabelHeightPixels;
            var up = fromBoxTop < PinBoxHeightPixels / 2f;
            if (fromBoxTop < 0f || fromBoxTop >= PinBoxHeightPixels) return up;

            for (var i = 0; i < PinColumns; i++)
            {
                var left = PinBoxLeft(i);
                if (rowLocal.x >= left && rowLocal.x < left + PinBoxWidthPixels)
                {
                    column = i;
                    break;
                }
            }
            return up;
        }

        private static float PinBoxLeft(int column) => SidePaddingPixels + column * (PinBoxWidthPixels + PinBoxGapPixels);

        /// <summary>
        /// ホバーの表示を消す。どの入力もパネルに当てていないフレームに呼ぶ。
        /// ★ ドラッグ中は消さない（つまんだままレイが外れても、動かしている行を見失わせない）。
        /// </summary>
        public void ClearHover()
        {
            if (_dragKey != null) return;
            ClearHoverNow();
        }

        private void ClearHoverNow()
        {
            if (_hoveredRow != null)
            {
                _hoveredRow.Background.color = RowColor;
                ResetChoiceArrowColors(_hoveredRow);
                SetPinArrowColors(_hoveredRow, -1, false);
            }
            if (_hoveringClose && _closeBackground != null) _closeBackground.color = CloseRowColor;
            if (_hoveredTab >= 0 && _hoveredTab < _tabButtons.Count) _tabButtons[_hoveredTab].Background.color = TabColor(_hoveredTab);
            _hoveredTab = -1;
            _hoveredRow = null;
            _hoveredColumn = -1;
            _hoveringClose = false;
        }

        private static void SetChoiceArrowColors(Row row, bool isNext)
        {
            if (row.ChoicePrev == null || row.ChoiceNext == null) return;
            row.ChoicePrev.color = isNext ? LabelColor : ChoiceActiveArrowColor;
            row.ChoiceNext.color = isNext ? ChoiceActiveArrowColor : LabelColor;
        }

        private static void ResetChoiceArrowColors(Row row)
        {
            if (row.ChoicePrev == null || row.ChoiceNext == null) return;
            var color = row.Spec.Enabled ? LabelColor : DisabledLabelColor;
            row.ChoicePrev.color = color;
            row.ChoiceNext.color = color;
        }

        /// <summary>Pin の ▲ / ▼ の色。ホバー中の列の、指している側だけ目立たせる（無ければ全部ふつう）。</summary>
        private static void SetPinArrowColors(Row row, int column, bool up)
        {
            if (row.PinUp == null) return;
            var color = row.Spec.Enabled ? LabelColor : DisabledLabelColor;
            for (var i = 0; i < PinColumns; i++)
            {
                row.PinUp[i].color = i == column && up ? ChoiceActiveArrowColor : color;
                row.PinDown[i].color = i == column && !up ? ChoiceActiveArrowColor : color;
            }
        }

        private void Invoke(Row row, bool isNext, int column)
        {
            var spec = row.Spec;
            switch (RowActionFor(spec))
            {
                case RowAction.ToggleBool:
                    Raise(spec.Key, spec.Value == "true" ? "false" : "true");
                    return;

                case RowAction.Choice:
                {
                    var value = NextChoiceValue(spec, isNext);
                    if (value != null) Raise(spec.Key, value);
                    return;
                }

                case RowAction.Press:
                    Raise(spec.Key, "");
                    return;

                case RowAction.Pin:
                    if (column >= 0) Raise(spec.Key, SettingsSchema.StepPinDigit(spec.Value, column, isNext));
                    return;
            }
        }

        private void Raise(string key, string value)
        {
            if (SettingChanged != null) SettingChanged(key, value);
        }

        private static RowAction RowActionFor(SettingSpec spec)
        {
            switch (spec.Kind)
            {
                case SettingKind.Bool: return RowAction.ToggleBool;
                case SettingKind.Choice: return spec.Choices.Count > 1 ? RowAction.Choice : RowAction.None;
                case SettingKind.Slider: return spec.Choices.Count > 1 ? RowAction.Slider : RowAction.None;
                case SettingKind.Button: return RowAction.Press;
                case SettingKind.Pin: return RowAction.Pin;
                default: return RowAction.None;
            }
        }

        private static string NextChoiceValue(SettingSpec spec, bool forward)
        {
            var choices = spec.Choices;
            if (choices.Count == 0) return null;

            var index = 0;
            for (var i = 0; i < choices.Count; i++)
            {
                if (choices[i].Value == spec.Value)
                {
                    index = i;
                    break;
                }
            }

            index = forward ? (index + 1) % choices.Count : (index - 1 + choices.Count) % choices.Count;
            return choices[index].Value;
        }

        // ── 組み立て ───────────────────────────────────────────
        //
        // ★ 幅いっぱいのピクセル寸法でレイアウトを組み、Canvas 自身の localScale を
        //   PixelsToMeters まで縮める（世界空間 UI の定番のやり方）。行の当たり判定は
        //   ワールド座標の往復で求める（上記）ので、この縮尺は見た目にしか影響しない。

        private void EnsureBuilt()
        {
            if (_built) return;
            _built = true;

            _panelRect = (RectTransform)transform;
            // ★ pivot は左上。子の anchoredPosition がそのままローカル座標になり、
            //   「上から積む」レイアウトの計算が素直になる（Place で見た目だけ中央へ補正する）
            _panelRect.pivot = new Vector2(0f, 1f);
            _panelRect.sizeDelta = new Vector2(WidthPixels, RowHeightPixels + PaddingPixels * 2f);
            _placement = new XrPanelPlacement(_panelRect, PixelsToMeters);

            _canvas = GetComponent<Canvas>();
            _canvas.renderMode = RenderMode.WorldSpace;
            transform.localScale = Vector3.one * PixelsToMeters;

            var background = gameObject.AddComponent<Image>();
            background.color = PanelColor;

            BuildCloseRow();

            gameObject.SetActive(false);
        }

        private void BuildCloseRow()
        {
            _closeRect = NewChild(-PaddingPixels, RowHeightPixels);
            _closeBackground = _closeRect.gameObject.AddComponent<Image>();
            _closeBackground.color = CloseRowColor;
            _closeLabel = BuildText(_closeRect, Vector2.zero, Vector2.one, TextAnchor.MiddleCenter, LabelFontSize, LabelColor);
        }

        /// <summary>
        /// 項目を反映する。構成（見えている項目のキー・種類の並び、選んでいるタブ）が変わっていなければ
        /// 行は作り直さず、値・有効/無効・note だけ差し替える。
        ///
        /// ★ <b>パネルの高さは全タブの中で一番高いものにそろえる。</b> 中心で位置を合わせている
        ///   （<see cref="XrPanelPlacement.Fit"/>）ので、タブごとに高さが違うと切り替えるたびに
        ///   タブの列がレイの下からずれ、縮尺も変わる。
        /// </summary>
        private void Rebuild(IReadOnlyList<SettingSpec> items)
        {
            _lastItems = items;

            var tabs = SplitTabs(items);
            var hasTabs = tabs.Count > 0;
            var selected = hasTabs ? SelectedTabIndex(tabs) : -1;
            var visible = hasTabs ? tabs[selected].Items : items;
            var footers = Footers(items);

            var contentHeight = 0f;
            if (hasTabs)
            {
                foreach (var tab in tabs) contentHeight = Mathf.Max(contentHeight, ContentExtent(tab.Items));
            }
            else
            {
                contentHeight = ContentExtent(items);
            }

            var signature = Signature(tabs, selected, visible, contentHeight, footers);
            if (signature == _layoutSignature)
            {
                UpdateRows(visible);
                return;
            }

            _layoutSignature = signature;
            ClearHoverNow();
            _selectedTabIndex = selected;
            foreach (var rect in _builtRects) Destroy(rect.gameObject);
            _builtRects.Clear();
            _rows.Clear();
            _tabButtons.Clear();

            var y = -(PaddingPixels + RowHeightPixels) - RowSpacingPixels;
            if (hasTabs)
            {
                BuildTabButtons(tabs, selected, y);
                y -= RowHeightPixels + RowSpacingPixels;
            }

            var top = y;
            foreach (var spec in visible) y = BuildRow(spec, y);
            RestoreDragHover();

            // ★ フッターは一番高いタブの下に置く。低いタブでもパネルの下端に寄る
            var bottom = BuildFooters(footers, top - contentHeight);

            var height = PaddingPixels - bottom;
            _panelRect.sizeDelta = new Vector2(WidthPixels, height);
            if (hasTabs) _tabbedPanelHeight = height;
            // ★ タブの無いページは行が少なく、自分の高さだけで縮尺を決めると大きく描かれる。
            //   タブのページと同じ縮尺にそろえる
            _placement.ScaleHeight = hasTabs ? 0f : _tabbedPanelHeight;
            _placement.Fit();
        }

        /// <summary>行を作り直してもドラッグを続けるため、動かしている行のハイライトを付け直す。</summary>
        private void RestoreDragHover()
        {
            if (_dragKey == null) return;

            var row = FindSliderRow(_dragKey);
            if (row == null) return;

            _hoveredRow = row;
            _hoveredIsNext = false;
            _hoveredColumn = -1;
            row.Background.color = RowHoverColor;
        }

        private static List<SettingSpec> Footers(IReadOnlyList<SettingSpec> items)
        {
            var footers = new List<SettingSpec>();
            foreach (var spec in items)
            {
                if (spec.Kind == SettingKind.Footer) footers.Add(spec);
            }
            return footers;
        }

        /// <returns>フッターの下端の y。</returns>
        private float BuildFooters(List<SettingSpec> footers, float y)
        {
            foreach (var spec in footers)
            {
                var rect = NewChild(y, NoteHeightPixels);
                _builtRects.Add(rect);
                var text = InsetText(rect, TextAnchor.MiddleLeft, NoteFontSize, NoteColor);
                text.text = spec.Label;
                y -= NoteHeightPixels;
            }
            return y;
        }

        /// <summary>並びを <see cref="SettingKind.Tab"/> で区切る。<b>Tab が無ければ空</b>（全部を 1 ページとして描く）。</summary>
        private static List<TabGroup> SplitTabs(IReadOnlyList<SettingSpec> items)
        {
            var tabs = new List<TabGroup>();
            foreach (var spec in items)
            {
                if (spec.Kind == SettingKind.Tab) tabs.Add(new TabGroup { Label = spec.Label });
                else if (spec.Kind != SettingKind.Footer && tabs.Count > 0) tabs[tabs.Count - 1].Items.Add(spec);
            }
            return tabs;
        }

        private int SelectedTabIndex(List<TabGroup> tabs)
        {
            for (var i = 0; i < tabs.Count; i++)
            {
                if (tabs[i].Label == _selectedTab) return i;
            }
            return 0;
        }

        private void SelectTab(int index)
        {
            var tabs = SplitTabs(_lastItems);
            if (index < 0 || index >= tabs.Count) return;

            _selectedTab = tabs[index].Label;
            Rebuild(_lastItems);
        }

        private Color TabColor(int index) => index == _selectedTabIndex ? TabSelectedColor : RowColor;

        private void BuildTabButtons(List<TabGroup> tabs, int selected, float y)
        {
            var inner = WidthPixels - SidePaddingPixels * 2f;
            var width = (inner - TabGapPixels * (tabs.Count - 1)) / tabs.Count;
            for (var i = 0; i < tabs.Count; i++)
            {
                var rect = NewChild(y, RowHeightPixels);
                _builtRects.Add(rect);
                rect.sizeDelta = new Vector2(width, RowHeightPixels);
                rect.anchoredPosition = new Vector2(SidePaddingPixels + i * (width + TabGapPixels), y);

                var background = rect.gameObject.AddComponent<Image>();
                background.color = TabColor(i);
                var label = BuildText(rect, Vector2.zero, Vector2.one, TextAnchor.MiddleCenter, LabelFontSize, LabelColor);
                label.text = tabs[i].Label;
                _tabButtons.Add(new TabButton { Rect = rect, Background = background });
            }
        }

        private static string Signature(
            List<TabGroup> tabs, int selected, IReadOnlyList<SettingSpec> items, float contentHeight, List<SettingSpec> footers)
        {
            var parts = new string[items.Count];
            for (var i = 0; i < items.Count; i++)
            {
                var spec = items[i];
                // ★ Section はキーを持たないのでラベルで区別する
                // ★ note の有無も構成に含める。無→有の変化を「同じ構成」とみなすと、
                //   後から付いた note を作り直さない UpdateRows が拾えず捨てられる
                parts[i] = spec.Kind + ":" + (spec.Key ?? spec.Label) + (string.IsNullOrEmpty(spec.Note) ? "" : ":note")
                    // ★ 目盛りの数は作り直さないと変えられない（大きさの段はモデルを読んでから決まる）
                    + (spec.Kind == SettingKind.Slider ? ":steps" + spec.Choices.Count : "");
            }

            // ★ 見えていないタブの構成が変わると高さが変わるので、高さも含める
            var labels = new string[tabs.Count];
            for (var i = 0; i < labels.Length; i++) labels[i] = tabs[i].Label;
            var footerLabels = new string[footers.Count];
            for (var i = 0; i < footerLabels.Length; i++) footerLabels[i] = footers[i].Label;
            return string.Join("\u001e", labels) + "\u001d" + selected + "\u001d" + contentHeight.ToString("R")
                + "\u001d" + string.Join("\u001e", footerLabels) + "\u001d" + string.Join("\u001f", parts);
        }

        /// <summary>項目の並びが縦に取る高さ。<see cref="BuildRow"/> の積み方と同じ <see cref="RowExtent"/> の合計。</summary>
        private static float ContentExtent(IReadOnlyList<SettingSpec> items)
        {
            var total = 0f;
            foreach (var spec in items) total += RowExtent(spec);
            return total;
        }

        /// <summary>項目1件が縦に取る高さ（行・note・見出し・隙間）。<b>高さの式はここだけ</b>。</summary>
        private static float RowExtent(SettingSpec spec)
        {
            var hasNote = !string.IsNullOrEmpty(spec.Note);
            if (spec.Kind == SettingKind.Section)
            {
                return SectionGapPixels + RowHeightPixels + (hasNote ? NoteHeightPixels : 0f) + RowSpacingPixels;
            }

            if (!IsRowKind(spec)) return 0f;

            var rowHeight = RowHeightOf(spec);
            return rowHeight + (hasNote ? NoteHeightPixels : 0f) + RowSpacingPixels;
        }

        private static float RowHeightOf(SettingSpec spec)
        {
            switch (spec.Kind)
            {
                case SettingKind.Pin: return PinRowHeightPixels;
                case SettingKind.Slider: return SliderRowHeightPixels;
                default: return RowHeightPixels;
            }
        }

        /// <returns>次の行の開始 y（上端。負方向へ積む）。</returns>
        private float BuildRow(SettingSpec spec, float y)
        {
            // ★ 次の行の開始 y は、積み方を RowExtent に一本化して求める（高さの計算と食い違わせない）
            var next = y - RowExtent(spec);

            if (spec.Kind == SettingKind.Section)
            {
                y -= SectionGapPixels;
                var headingRect = NewChild(y, RowHeightPixels);
                _builtRects.Add(headingRect);
                var heading = BuildText(headingRect, Vector2.zero, Vector2.one, TextAnchor.LowerLeft, SectionFontSize, SectionColor);
                heading.text = spec.Label;
                heading.fontStyle = FontStyle.Bold;
                y -= RowHeightPixels;

                if (!string.IsNullOrEmpty(spec.Note))
                {
                    var sectionNoteRect = NewChild(y, NoteHeightPixels);
                    _builtRects.Add(sectionNoteRect);
                    var sectionNote = InsetText(sectionNoteRect, TextAnchor.UpperLeft, NoteFontSize, NoteColor);
                    sectionNote.text = spec.Note;
                }
                return next;
            }

            if (!IsRowKind(spec))
            {
                // ★★ 知らない Kind は描かない
                return next;
            }

            var rowHeight = RowHeightOf(spec);
            var rowRect = NewChild(y, rowHeight);
            _builtRects.Add(rowRect);
            // ★ Info は背景を出さない（押せる行と見分けるため）
            Image background = null;
            if (spec.Kind != SettingKind.Info)
            {
                background = rowRect.gameObject.AddComponent<Image>();
                background.color = RowColor;
            }

            Text label = null;
            Text value = null;
            Text choicePrev = null;
            Text choiceNext = null;
            Text[] pinUp = null;
            Text[] pinDigit = null;
            Text[] pinDown = null;
            Image sliderGroove = null;
            Image sliderFill = null;
            Image[] sliderTicks = null;
            Image sliderThumb = null;

            if (spec.Kind == SettingKind.Slider)
            {
                var trackFraction = SliderTrackStageHeightPixels / rowHeight;
                label = BuildText(rowRect, new Vector2(0f, trackFraction), new Vector2(ValueColumnStart, 1f),
                    TextAnchor.MiddleLeft, LabelFontSize, LabelColor);
                label.text = spec.Label;
                label.rectTransform.offsetMin = new Vector2(SidePaddingPixels, label.rectTransform.offsetMin.y);

                value = BuildText(rowRect, new Vector2(ValueColumnStart, trackFraction), Vector2.one,
                    TextAnchor.MiddleRight, ValueFontSize, LabelColor);
                value.rectTransform.offsetMax = new Vector2(-SidePaddingPixels, value.rectTransform.offsetMax.y);

                // ★ 描く順が重なり順（溝 → 塗り → 目盛り → つまみ）
                sliderGroove = NewSliderPart(rowRect, SliderTrackLeft, SliderTrackRight - SliderTrackLeft, SliderGrooveHeightPixels, 0f);
                sliderFill = NewSliderPart(rowRect, SliderTrackLeft, 0f, SliderGrooveHeightPixels, 0f);
                var count = spec.Choices.Count;
                sliderTicks = new Image[count];
                for (var i = 0; i < count; i++)
                {
                    var x = XrSliderRules.StepX(i, SliderTrackLeft, SliderTrackRight, count);
                    sliderTicks[i] = NewSliderPart(rowRect, x, SliderTickWidthPixels, SliderTickHeightPixels, 0.5f);
                }
                sliderThumb = NewSliderPart(rowRect, SliderTrackLeft, SliderThumbWidthPixels, SliderThumbHeightPixels, 0.5f);
            }
            else if (spec.Kind == SettingKind.Pin)
            {
                label = BuildText(rowRect, new Vector2(0f, 1f - PinLabelHeightPixels / rowHeight), Vector2.one,
                    TextAnchor.MiddleLeft, LabelFontSize, LabelColor);
                label.text = spec.Label;
                label.rectTransform.offsetMin = new Vector2(SidePaddingPixels, label.rectTransform.offsetMin.y);

                pinUp = new Text[PinColumns];
                pinDigit = new Text[PinColumns];
                pinDown = new Text[PinColumns];
                for (var i = 0; i < PinColumns; i++) BuildPinBox(rowRect, i, pinUp, pinDigit, pinDown);
            }
            else if (spec.Kind == SettingKind.Button)
            {
                label = BuildText(rowRect, Vector2.zero, Vector2.one, TextAnchor.MiddleCenter, LabelFontSize, LabelColor);
                label.text = spec.Label;
            }
            else if (spec.Kind == SettingKind.Choice)
            {
                // ★ ‹ を値欄の左端、› を値欄の右端に置き、値ラベルはその間に中央寄せ。
                //   ラベルが空なら値欄は行の全幅になる（→ HoverIsNext を同じ境界に揃える）。
                var hasLabel = !string.IsNullOrEmpty(spec.Label);
                if (hasLabel)
                {
                    label = BuildText(rowRect, new Vector2(0f, 0f), new Vector2(ValueColumnStart, 1f),
                        TextAnchor.MiddleLeft, LabelFontSize, LabelColor);
                    label.text = spec.Label;
                    label.rectTransform.offsetMin = new Vector2(SidePaddingPixels, 0f);
                }

                var valueAreaStart = hasLabel ? ValueColumnStart : 0f;
                var prevEnd = valueAreaStart + ChoiceArrowFraction;
                var nextStart = 1f - ChoiceArrowFraction;

                choicePrev = BuildText(rowRect, new Vector2(valueAreaStart, 0f), new Vector2(prevEnd, 1f),
                    TextAnchor.MiddleCenter, ValueFontSize, LabelColor);
                choicePrev.text = "‹";
                if (!hasLabel) choicePrev.rectTransform.offsetMin = new Vector2(SidePaddingPixels, 0f);

                choiceNext = BuildText(rowRect, new Vector2(nextStart, 0f), new Vector2(1f, 1f),
                    TextAnchor.MiddleCenter, ValueFontSize, LabelColor);
                choiceNext.text = "›";
                choiceNext.rectTransform.offsetMax = new Vector2(-SidePaddingPixels, 0f);

                value = BuildText(rowRect, new Vector2(prevEnd, 0f), new Vector2(nextStart, 1f),
                    TextAnchor.MiddleCenter, ValueFontSize, LabelColor);
            }
            else // Bool / Info
            {
                label = BuildText(rowRect, new Vector2(0f, 0f), new Vector2(ValueColumnStart, 1f),
                    TextAnchor.MiddleLeft, LabelFontSize, LabelColor);
                label.text = spec.Label;
                label.rectTransform.offsetMin = new Vector2(SidePaddingPixels, 0f);

                value = BuildText(rowRect, new Vector2(ValueColumnStart, 0f), new Vector2(1f, 1f),
                    TextAnchor.MiddleRight, ValueFontSize, LabelColor);
                value.rectTransform.offsetMax = new Vector2(-SidePaddingPixels, 0f);
            }

            y -= rowHeight;

            Text note = null;
            RectTransform noteRect = null;
            if (!string.IsNullOrEmpty(spec.Note))
            {
                noteRect = NewChild(y, NoteHeightPixels);
                _builtRects.Add(noteRect);
                note = InsetText(noteRect, TextAnchor.UpperLeft, NoteFontSize, NoteColor);
            }

            var row = new Row
            {
                Spec = spec,
                Rect = rowRect,
                Background = background,
                Label = label,
                Value = value,
                ChoicePrev = choicePrev,
                ChoiceNext = choiceNext,
                PinUp = pinUp,
                PinDigit = pinDigit,
                PinDown = pinDown,
                SliderGroove = sliderGroove,
                SliderFill = sliderFill,
                SliderTicks = sliderTicks,
                SliderThumb = sliderThumb,
                Note = note,
                NoteRect = noteRect,
                Interactive = spec.Enabled && RowActionFor(spec) != RowAction.None,
            };
            _rows.Add(row);
            ApplyRowValues(row);
            return next;
        }

        /// <summary>
        /// スライダーの溝の段に、矩形を 1 つ置く。<paramref name="x"/> は行のローカル x、
        /// <paramref name="pivotX"/> が 0 なら左端、0.5 なら中心がそこに来る。
        /// </summary>
        private static Image NewSliderPart(RectTransform rowRect, float x, float width, float height, float pivotX)
        {
            var go = new GameObject("SliderPart", typeof(RectTransform));
            var rect = (RectTransform)go.transform;
            rect.SetParent(rowRect, false);
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(pivotX, 0.5f);
            rect.sizeDelta = new Vector2(width, height);
            rect.anchoredPosition = new Vector2(x, -(SliderLabelHeightPixels + SliderTrackStageHeightPixels / 2f));
            return go.AddComponent<Image>();
        }

        /// <summary>行の矩形の中に、列 <paramref name="column"/> の箱（▲・数字・▼）を作る。</summary>
        private static void BuildPinBox(RectTransform rowRect, int column, Text[] up, Text[] digit, Text[] down)
        {
            var go = new GameObject("PinBox", typeof(RectTransform));
            var rect = (RectTransform)go.transform;
            rect.SetParent(rowRect, false);
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.sizeDelta = new Vector2(PinBoxWidthPixels, PinBoxHeightPixels);
            rect.anchoredPosition = new Vector2(PinBoxLeft(column), -PinLabelHeightPixels);
            go.AddComponent<Image>().color = PinBoxColor;

            var arrow = PinArrowHeightPixels / PinBoxHeightPixels;
            up[column] = BuildText(rect, new Vector2(0f, 1f - arrow), Vector2.one, TextAnchor.MiddleCenter, ValueFontSize, LabelColor);
            up[column].text = "▲";
            digit[column] = BuildText(rect, new Vector2(0f, arrow), new Vector2(1f, 1f - arrow), TextAnchor.MiddleCenter, PinDigitFontSize, LabelColor);
            down[column] = BuildText(rect, Vector2.zero, new Vector2(1f, arrow), TextAnchor.MiddleCenter, ValueFontSize, LabelColor);
            down[column].text = "▼";
        }

        private static bool IsRowKind(SettingSpec spec)
        {
            return spec.Kind == SettingKind.Bool || spec.Kind == SettingKind.Choice || spec.Kind == SettingKind.Slider
                || spec.Kind == SettingKind.Button || spec.Kind == SettingKind.Pin
                || spec.Kind == SettingKind.Info;
        }

        /// <summary>行を作り直さずに、値・有効/無効・note を反映する。</summary>
        private void UpdateRows(IReadOnlyList<SettingSpec> items)
        {
            var index = 0;
            foreach (var spec in items)
            {
                if (!IsRowKind(spec)) continue;
                if (index >= _rows.Count) break;

                var row = _rows[index];
                row.Spec = spec;
                row.Interactive = spec.Enabled && RowActionFor(spec) != RowAction.None;
                ApplyRowValues(row);
                index++;
            }
        }

        private void ApplyRowValues(Row row)
        {
            var spec = row.Spec;
            var labelColor = spec.Enabled ? LabelColor : DisabledLabelColor;
            var noteColor = spec.Enabled ? NoteColor : DisabledNoteColor;

            // ★ Choice でラベルが空の行は Label が無い（値欄が行の全幅）
            // ★ 状態でラベルが変わる行（共有ボタン）に追従する
            if (row.Label != null)
            {
                row.Label.text = spec.Label;
                row.Label.color = labelColor;
            }
            if (row.Background != null) row.Background.color = row == _hoveredRow ? RowHoverColor : RowColor;

            if (row.Value != null)
            {
                row.Value.text = DisplayValue(spec);
                row.Value.color = labelColor;
            }

            if (row.ChoicePrev != null && row.ChoiceNext != null)
            {
                // ★ ホバー中はそちらの色を保つ（Background と同じ、いま見ている側の表示を作り直しで崩さない）
                if (row == _hoveredRow)
                {
                    SetChoiceArrowColors(row, _hoveredIsNext);
                }
                else
                {
                    row.ChoicePrev.color = labelColor;
                    row.ChoiceNext.color = labelColor;
                }
            }

            if (row.SliderThumb != null) ApplySliderValues(row);

            if (row.PinDigit != null)
            {
                for (var i = 0; i < PinColumns; i++) row.PinDigit[i].text = SettingsSchema.PinDigitAt(spec.Value, i);
                foreach (var digit in row.PinDigit) digit.color = labelColor;
                // ★ ホバー中の列の表示を作り直しで崩さない（Choice の ‹ › と同じ）
                if (row == _hoveredRow) SetPinArrowColors(row, _hoveredColumn, _hoveredIsNext);
                else SetPinArrowColors(row, -1, false);
            }

            if (row.Note != null) row.Note.text = spec.Note;
            if (row.Note != null) row.Note.color = noteColor;
            if (row.NoteRect != null) row.NoteRect.gameObject.SetActive(!string.IsNullOrEmpty(spec.Note));
        }

        /// <summary>つまみと塗りを今の値の段へ置き、選べないときは薄くする。</summary>
        private static void ApplySliderValues(Row row)
        {
            var spec = row.Spec;
            var count = spec.Choices.Count;
            var index = 0;
            for (var i = 0; i < count; i++)
            {
                if (spec.Choices[i].Value == spec.Value)
                {
                    index = i;
                    break;
                }
            }

            var x = XrSliderRules.StepX(index, SliderTrackLeft, SliderTrackRight, count);
            var thumb = row.SliderThumb.rectTransform;
            thumb.anchoredPosition = new Vector2(x, thumb.anchoredPosition.y);
            row.SliderFill.rectTransform.sizeDelta = new Vector2(x - SliderTrackLeft, SliderGrooveHeightPixels);

            // ★ 段が無い（大きさを読み込み中）間は、つまみも塗りも出さない
            row.SliderThumb.gameObject.SetActive(count > 0);
            row.SliderFill.gameObject.SetActive(count > 0);

            var alpha = row.Spec.Enabled && count > 1 ? 1f : SliderDisabledAlpha;
            row.SliderGroove.color = Faded(SliderGrooveColor, alpha);
            row.SliderFill.color = Faded(SliderFillColor, alpha);
            row.SliderThumb.color = Faded(ChoiceActiveArrowColor, alpha);
            foreach (var tick in row.SliderTicks) tick.color = Faded(SliderTickColor, alpha);
        }

        private static Color Faded(Color color, float alpha) => new Color(color.r, color.g, color.b, color.a * alpha);

        /// <summary>Bool は ON/OFF、Choice と Slider は値ラベルだけ（‹ › は別の Text）、Info は値そのまま、Button は値を持たない。</summary>
        private static string DisplayValue(SettingSpec spec)
        {
            switch (spec.Kind)
            {
                case SettingKind.Bool:
                    return spec.Value == "true" ? "ON" : "OFF";

                case SettingKind.Choice:
                case SettingKind.Slider:
                    return LabelOf(spec);

                case SettingKind.Info:
                    return spec.Value;

                default:
                    return "";
            }
        }

        private static string LabelOf(SettingSpec spec)
        {
            foreach (var choice in spec.Choices)
            {
                if (choice.Value == spec.Value) return choice.Label;
            }
            return spec.Value ?? "";
        }

        /// <summary>パネル直下に、上端 y・高さ <paramref name="height"/> の矩形を1つ作る。</summary>
        private RectTransform NewChild(float y, float height)
        {
            var go = new GameObject("Row", typeof(RectTransform));
            var rect = (RectTransform)go.transform;
            rect.SetParent(transform, false);
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.sizeDelta = new Vector2(WidthPixels - SidePaddingPixels * 2f, height);
            rect.anchoredPosition = new Vector2(SidePaddingPixels, y);
            return rect;
        }

        internal static Text BuildText(
            RectTransform parent, Vector2 anchorMin, Vector2 anchorMax, TextAnchor alignment, float fontSize, Color color)
        {
            var go = new GameObject("Text", typeof(RectTransform));
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            var text = go.AddComponent<Text>();
            // ★ TMP は使わない（日本語フォントアセットが要る）。組み込みのフォールバックフォントで足りる
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = Mathf.RoundToInt(fontSize);
            text.alignment = alignment;
            text.color = color;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            // ★ 長いラベル・値は切らずに縮めて収める。枠の大きさは項目によらず一定なので、
            //   どの項目が長いかをレンダラが知らなくても済む
            text.resizeTextForBestFit = true;
            text.resizeTextMinSize = MinFontSize;
            text.resizeTextMaxSize = Mathf.RoundToInt(fontSize);
            return text;
        }

        /// <summary>左右に <see cref="SidePaddingPixels"/> の余白を持つ、幅いっぱいのテキスト。</summary>
        private static Text InsetText(RectTransform parent, TextAnchor alignment, float fontSize, Color color)
        {
            var text = BuildText(parent, Vector2.zero, Vector2.one, alignment, fontSize, color);
            text.rectTransform.offsetMin = new Vector2(SidePaddingPixels, 0f);
            text.rectTransform.offsetMax = new Vector2(-SidePaddingPixels, 0f);
            return text;
        }
    }
}
