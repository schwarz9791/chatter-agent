using UnityEngine;

namespace ChatterMascot.Xr
{
    /// <summary>
    /// aim レイの先に出すカーソルを描くだけの係。<b>何を指しているかは決めない。</b>
    /// 円（<see cref="Show"/>）と、Mac を操作している間の矢印（<see cref="ShowArrow"/>）の 2 種類があり、
    /// 同時には出ない。
    /// 位置と状態は <see cref="XrGrab"/> が、つまみが作用する対象と同じ判定から渡す。
    ///
    /// ★ <b>ワールドに置く。<c>ModelAnchor</c> の子にしない</b> —— 縮尺が掛かるうえキャラと一緒に
    ///   動いてしまう。
    /// ★ <b>明るい色を使う。</b> グラスは加算表示なので、暗い色は透けて見えなくなる。
    ///   例外は矢印の塗りだけで、白い縁で見せるので暗くてよい。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class XrCursorView : MonoBehaviour
    {
        /// <summary>カーソルの見た目。つまんだら何が起きるかを表す。</summary>
        public enum Look
        {
            /// <summary>何にも当たっていない。つまんでも何も起きない（塗りなしのリング）。</summary>
            Miss,

            /// <summary>押す・指す対象（設定パネル・歯車・平面など）。</summary>
            Point,

            /// <summary>つまめば掴む対象（キャラクター・板・歩行範囲のハンドル）。</summary>
            Grab,

            /// <summary>板の中身を長押しして構えた。動かせばドラッグ、動かさず離せば右クリックになる。</summary>
            Armed,

            /// <summary>板の中身を押している（構える前）。矢印の塗りがこの色になる。</summary>
            Pressed,
        }

        // ── 見た目の既定値（実測値ではない） ─────────────────

        /// <summary>カメラから見た半径（rad）。距離に比例させ、見かけの大きさを一定にする。</summary>
        private const float AngularRadius = 0.006f;

        /// <summary>つかめる対象の上にいるときの倍率。</summary>
        private const float GrabbableScale = 1.3f;

        /// <summary>つまんでいる間の倍率。</summary>
        private const float PinchingScale = 0.75f;

        /// <summary>大きさが目標へ寄る速さ（1/秒）。</summary>
        private const float ScaleFollowRate = 20f;

        /// <summary>面に埋もれないよう、カメラ側へ持ち上げる距離。</summary>
        private const float LiftMeters = 0.004f;

        private const float BorderInnerRadius = 0.78f;
        private const int FillRenderQueue = 3100;
        private const int BorderRenderQueue = 3101;

        /// <summary>カメラから見た矢印の高さ（rad）。距離に比例させ、見かけの大きさを一定にする。</summary>
        private const float ArrowAngularHeight = 0.012f;

        /// <summary>矢印の縁を、塗りより奥に見せるための持ち上げ差（メートル）。</summary>
        private const float ArrowFillLiftMeters = 0.0005f;

        private static readonly Color FillColor = new Color(0.94f, 0.94f, 0.94f, 1f);
        private static readonly Color BorderColor = new Color(0.62f, 0.62f, 0.64f, 1f);
        private static readonly Color BorderGrabbableColor = new Color(0.66f, 0.78f, 0.98f, 1f);

        /// <summary>構えた合図の色。円の縁と矢印の塗りで共通。</summary>
        private static readonly Color ArmedColor = new Color(1f, 0.6f, 0.15f, 1f);

        private static readonly Color ArrowFillPointColor = new Color(0.16f, 0.16f, 0.18f, 1f);
        private static readonly Color ArrowFillPressedColor = new Color(0.2f, 0.78f, 0.35f, 1f);

        private Transform _disc;
        private Transform _border;
        private Material _fillMaterial;
        private Material _borderMaterial;
        private Transform _arrowFill;
        private Transform _arrowBorder;
        private Material _arrowBorderMaterial;
        private Material _arrowFillMaterial;
        private Color _arrowFillColor;

        private bool _built;
        private bool _buildFailed;
        private bool _shown;
        private bool _arrowShown;
        private Look _look;
        private float _scale;

        /// <summary>カーソルを <paramref name="point"/> に出す。毎フレーム呼ぶ。</summary>
        public void Show(Vector3 point, Vector3 cameraPosition, Look look, bool pinching)
        {
            if (!_built) Build();
            if (_buildFailed) return;

            var toCamera = cameraPosition - point;
            var distance = toCamera.magnitude;
            if (distance < 1e-4f)
            {
                Hide();
                return;
            }

            HideArrow();
            var normal = toCamera / distance;
            var target = (look == Look.Grab || look == Look.Armed ? GrabbableScale : 1f) * (pinching ? PinchingScale : 1f);
            // ★ 出し直したときは目標の大きさから始める（前回の大きさから伸び縮みさせない）
            _scale = _shown
                ? Mathf.Lerp(_scale, target, 1f - Mathf.Exp(-ScaleFollowRate * Time.unscaledDeltaTime))
                : target;

            if (!_shown || look != _look)
            {
                // ★ 塗りの無いリングは縁の色だけで見えるので、塗りと同じ明るい色にする
                _borderMaterial.SetColor("_BaseColor", BorderColorFor(look));
                _disc.gameObject.SetActive(look != Look.Miss);
                _look = look;
            }

            // ★ メッシュは XZ 平面で法線が +Y。+Y をカメラへ向ける
            transform.SetPositionAndRotation(
                point + normal * LiftMeters,
                Quaternion.FromToRotation(Vector3.up, normal));
            var radius = distance * AngularRadius * _scale;
            _disc.localScale = new Vector3(radius, 1f, radius);
            _border.localScale = new Vector3(radius, 1f, radius);

            if (!_shown)
            {
                _shown = true;
                _border.gameObject.SetActive(true);
            }
        }

        /// <summary>
        /// 矢印を、先端が <paramref name="point"/> に来るように出す。毎フレーム呼ぶ。
        /// 板の面に沿わせて置き、板のどちら側から見ても手前に出す。
        /// </summary>
        public void ShowArrow(Vector3 point, Vector3 cameraPosition, Quaternion boardRotation, Look look, bool pinching)
        {
            if (!_built) Build();
            if (_buildFailed) return;

            var toCamera = cameraPosition - point;
            var distance = toCamera.magnitude;
            if (distance < 1e-4f)
            {
                Hide();
                return;
            }

            HideCircle();
            var normal = boardRotation * Vector3.forward;
            if (Vector3.Dot(normal, toCamera) < 0f) normal = -normal;
            var target = pinching ? PinchingScale : 1f;
            _scale = _arrowShown
                ? Mathf.Lerp(_scale, target, 1f - Mathf.Exp(-ScaleFollowRate * Time.unscaledDeltaTime))
                : target;

            var fillColor = ArrowFillColorFor(look);
            if (!_arrowShown || fillColor != _arrowFillColor)
            {
                _arrowFillMaterial.SetColor("_BaseColor", fillColor);
                _arrowFillColor = fillColor;
            }

            // ★ メッシュは XZ 平面で法線が +Y、矢印の上が +Z。+Z を板の上、+Y を手前向きの法線へ向ける
            transform.SetPositionAndRotation(
                point + normal * LiftMeters,
                Quaternion.LookRotation(boardRotation * Vector3.up, normal));
            var height = distance * ArrowAngularHeight * _scale;
            // ★ ホットスポットが原点なので、縮むのもそこを中心にする
            _arrowFill.localScale = new Vector3(height, 1f, height);
            _arrowBorder.localScale = new Vector3(height, 1f, height);

            if (!_arrowShown)
            {
                _arrowShown = true;
                _arrowFill.gameObject.SetActive(true);
                _arrowBorder.gameObject.SetActive(true);
            }
        }

        private static Color BorderColorFor(Look look)
        {
            switch (look)
            {
                case Look.Grab: return BorderGrabbableColor;
                case Look.Armed: return ArmedColor;
                case Look.Miss: return FillColor;
                default: return BorderColor;
            }
        }

        private static Color ArrowFillColorFor(Look look)
        {
            switch (look)
            {
                case Look.Armed: return ArmedColor;
                case Look.Pressed: return ArrowFillPressedColor;
                default: return ArrowFillPointColor;
            }
        }

        public void Hide()
        {
            HideCircle();
            HideArrow();
        }

        private void HideCircle()
        {
            if (!_shown) return;

            _shown = false;
            _disc.gameObject.SetActive(false);
            _border.gameObject.SetActive(false);
        }

        private void HideArrow()
        {
            if (!_arrowShown) return;

            _arrowShown = false;
            _arrowFill.gameObject.SetActive(false);
            _arrowBorder.gameObject.SetActive(false);
        }

        /// <summary>輪郭の頂点から、XZ 平面（法線 +Y）の平らなメッシュを作る。</summary>
        private static Mesh BuildArrowMesh(Vector2[] outline)
        {
            var count = outline.Length;
            var center = XrCursorArrow.FanCenter;
            var vertices = new Vector3[count + 1];
            var normals = new Vector3[count + 1];
            for (var i = 0; i <= count; i++)
            {
                var p = i == count ? center : outline[i];
                vertices[i] = new Vector3(p.x, 0f, -p.y);
                normals[i] = Vector3.up;
            }

            return new Mesh
            {
                name = "CursorArrow", vertices = vertices, normals = normals,
                triangles = XrCursorArrow.FanTriangles(count),
            };
        }

        private void Build()
        {
            _built = true;

            var source = Resources.Load<Material>("WalkArea");
            if (source == null)
            {
                Debug.LogWarning("[Mascot] XR cursor: could not load the WalkArea material, not drawing the cursor");
                _buildFailed = true;
                return;
            }

            _fillMaterial = new Material(source) { renderQueue = FillRenderQueue };
            _fillMaterial.SetColor("_BaseColor", FillColor);
            _borderMaterial = new Material(source) { renderQueue = BorderRenderQueue };
            _borderMaterial.SetColor("_BaseColor", BorderColor);

            _disc = BuildPart("Disc", 0f, _fillMaterial);
            _border = BuildPart("Border", BorderInnerRadius, _borderMaterial);
            _disc.gameObject.SetActive(false);
            _border.gameObject.SetActive(false);

            // ★ 矢印は縁を後ろに敷いて塗りを重ねるので、円とは描く順が逆
            _arrowBorderMaterial = new Material(source) { renderQueue = FillRenderQueue };
            _arrowBorderMaterial.SetColor("_BaseColor", FillColor);
            _arrowBorder = BuildArrowPart("ArrowBorder", XrCursorArrow.Outline(XrCursorArrow.CornerRadius + XrCursorArrow.BorderWidth), _arrowBorderMaterial);
            _arrowFillMaterial = new Material(source) { renderQueue = BorderRenderQueue };
            _arrowFillMaterial.SetColor("_BaseColor", ArrowFillPointColor);
            _arrowFillColor = ArrowFillPointColor;
            _arrowFill = BuildArrowPart("ArrowFill", XrCursorArrow.Outline(XrCursorArrow.CornerRadius), _arrowFillMaterial);
            _arrowFill.localPosition = new Vector3(0f, ArrowFillLiftMeters, 0f);
            _arrowBorder.gameObject.SetActive(false);
            _arrowFill.gameObject.SetActive(false);
        }

        private Transform BuildArrowPart(string name, Vector2[] outline, Material material)
        {
            var go = XrWalkAreaView.BuildFlat(name, BuildArrowMesh(outline), material);
            go.transform.SetParent(transform, false);
            return go.transform;
        }

        private Transform BuildPart(string name, float innerRadius, Material material)
        {
            var go = XrWalkAreaView.BuildFlat(name, XrWalkAreaView.BuildRingMesh(innerRadius, 1f), material);
            go.transform.SetParent(transform, false);
            return go.transform;
        }

        private void OnDestroy()
        {
            if (_fillMaterial != null) Destroy(_fillMaterial);
            if (_borderMaterial != null) Destroy(_borderMaterial);
            if (_arrowBorderMaterial != null) Destroy(_arrowBorderMaterial);
            if (_arrowFillMaterial != null) Destroy(_arrowFillMaterial);
        }
    }
}
