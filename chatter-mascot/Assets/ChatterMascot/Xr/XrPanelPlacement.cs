using UnityEngine;

namespace ChatterMascot.Xr
{
    /// <summary>
    /// world-space のパネル（<see cref="XrSettingsPanel"/> / <see cref="XrSharePanel"/>）が共有する、
    /// 視線の正面への置き方・追従・レイとの当たり判定。
    ///
    /// ★ パネルは pivot が左上の <c>RectTransform</c> を持つこと（子の anchoredPosition がそのまま
    ///   ローカル座標になる）。
    /// </summary>
    internal sealed class XrPanelPlacement
    {
        private const float DistanceMeters = 0.5f;

        /// <summary>
        /// パネルの高さの上限（メートル）。項目が増えて超えるときは、パネル全体を縮めて収める。
        /// ★ グラスの表示視野は狭く、下へ伸ばすと視野から外れるうえ、机などの面にめり込む。
        /// </summary>
        private const float MaxHeightMeters = 0.3f;

        /// <summary>正面へ戻すときの寄せの速さ（1/秒）。既定値。</summary>
        private const float FollowRate = 6f;

        private readonly Transform _transform;
        private readonly RectTransform _rect;
        private readonly float _pixelsToMeters;
        private readonly float _distance;
        private readonly float _maxHeight;

        /// <summary>パネルの中心を置く位置。</summary>
        private Vector3 _center;

        private Transform _userCamera;

        /// <summary>視線の正面へ戻している最中か（→ <see cref="XrMenuRules.ShouldFollowPanel"/>）。</summary>
        private bool _following;

        /// <param name="distanceScale">既定の距離に対する倍率。大きさは変えないので、奥に置くほど小さく見える。高さの上限は同じ見込み角になるよう倍率を掛ける。</param>
        public XrPanelPlacement(RectTransform rect, float pixelsToMeters, float distanceScale = 1f)
        {
            _transform = rect;
            _rect = rect;
            _pixelsToMeters = pixelsToMeters;
            _distance = DistanceMeters * distanceScale;
            _maxHeight = MaxHeightMeters * distanceScale;
        }

        /// <summary>視線の正面に、中心を合わせてカメラの方へ向けて置く。</summary>
        public void Place(Transform userCamera)
        {
            _userCamera = userCamera;
            _following = false;
            if (userCamera == null) return;

            _center = GazeTarget(userCamera);
            Face(userCamera);
            Fit();
        }

        /// <summary>
        /// 視線から大きく外れたら、正面へ寄せて戻す（→ <see cref="XrMenuRules.ShouldFollowPanel"/>）。
        /// ★ グラスの表示視野は狭く、固定したままだと少し視線を動かしただけで見失う。
        /// 開いている間、毎フレーム呼ぶ。
        /// </summary>
        public void Follow()
        {
            if (_userCamera == null) return;

            var degrees = Vector3.Angle(_userCamera.forward, _center - _userCamera.position);
            _following = XrMenuRules.ShouldFollowPanel(_following, degrees);
            if (!_following) return;

            var t = 1f - Mathf.Exp(-FollowRate * Time.unscaledDeltaTime);
            _center = Vector3.Lerp(_center, GazeTarget(_userCamera), t);
            Face(_userCamera);
            Fit();
        }

        private Vector3 GazeTarget(Transform userCamera) =>
            userCamera.position + userCamera.forward * _distance;

        /// <summary>カメラから見て正対させる。傾き（ロール）は持ち込まず、上は常にワールドの上。</summary>
        private void Face(Transform userCamera)
        {
            var toPanel = _center - userCamera.position;
            if (toPanel.sqrMagnitude > 0f) _transform.rotation = Quaternion.LookRotation(toPanel, Vector3.up);
        }

        /// <summary>
        /// 縮尺を決めるときの高さ（ピクセル）。パネル自身より高ければこちらで縮尺を決める。
        /// ★ 行の少ないページだけが大きく描かれないよう、ページをまたいで縮尺をそろえるために使う。
        /// </summary>
        public float ScaleHeight { get; set; }

        /// <summary>
        /// 高さが上限（<see cref="MaxHeightMeters"/> に距離の倍率を掛けたもの）に収まる縮尺にして、中心を合わせる。
        /// ★ pivot が左上なので、中心から半幅・半高ぶんずらした所に置く。
        /// </summary>
        public void Fit()
        {
            var size = _rect.sizeDelta;
            var scale = Mathf.Min(_pixelsToMeters, _maxHeight / Mathf.Max(size.y, ScaleHeight));
            _transform.localScale = Vector3.one * scale;
            _transform.position = _center - _transform.right * (size.x * scale / 2f) + _transform.up * (size.y * scale / 2f);
        }

        // ★ レイとの交点はワールド座標の往復（TransformPoint / InverseTransformPoint）で求める。
        //   pivot・anchor の解釈を自分で追わなくても、実際の Transform 階層がそのまま答えになる。

        /// <summary>
        /// レイとパネル平面の交点を、矩形の内外を問わずパネル自身のローカル座標とワールド座標で返す。
        /// 平面と交わらない（平行・背面）なら false。
        /// ★ つまんだまま矩形の外へ外れても続ける操作（スライダーのドラッグ）が使う。
        /// </summary>
        public bool TryPlanePoint(Ray ray, out Vector2 local, out Vector3 worldPoint)
        {
            local = default;
            worldPoint = default;

            var plane = new Plane(_transform.forward, _transform.position);
            if (!plane.Raycast(ray, out var enter)) return false;

            worldPoint = ray.GetPoint(enter);
            var localPoint = _transform.InverseTransformPoint(worldPoint);
            local = new Vector2(localPoint.x, localPoint.y);
            return true;
        }

        /// <summary>
        /// レイとパネル平面の交点（→ <see cref="TryPlanePoint"/>）が矩形の中のときだけ true。
        /// </summary>
        public bool TryLocalPoint(Ray ray, out Vector2 local, out Vector3 worldPoint)
        {
            return TryPlanePoint(ray, out local, out worldPoint) && _rect.rect.Contains(local);
        }
    }
}
