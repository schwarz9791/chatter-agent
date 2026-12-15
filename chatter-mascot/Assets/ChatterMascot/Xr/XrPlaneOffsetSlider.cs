using ChatterMascot.Settings;
using ChatterMascot.Vrm;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.UI;

namespace ChatterMascot.Xr
{
    /// <summary>
    /// 平面の高さの補正（<c>xr.planeOffset</c>）を変える縦のスライダー。キャラクターの足元の横に出す。
    /// 見た目と当たり判定と位置だけを持ち、値の反映と保存は <see cref="XrGrab"/> が行う。
    ///
    /// ★ <b>縦位置は足元ではなく、検知した面の高さ（足元の高さ − 今の補正）に固定する。</b>
    ///   足元に付けると、値を変えるたびに溝ごと上下して、つまんでいる手と段の対応がずれて値が震える。
    ///   溝の下端を検知した面に置き、面の上に立てる（面より下へ伸ばすと天板に刺さって見える）。
    /// ★ 面に乗っているときだけ出す。歩行の設定が OFF でも出す（補正は歩行と無関係）。
    /// ★ 水平位置はキャラに追従するが、つまんでいる間は動かさない。
    /// ★ 自前のシェーダーは使わない。溝とつまみは <see cref="XrWalkAreaView"/> と同じ
    ///   <c>WalkArea</c> マテリアルで描く。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class XrPlaneOffsetSlider : MonoBehaviour
    {
        // 以下の長さは既定の大きさ（歯車と同じ倍率 XrMenuRules.GearScale が 1 のとき）での値
        private const float GrooveLengthMeters = 0.16f;
        private const float GrooveWidthMeters = 0.008f;
        private const float ThumbRadiusMeters = 0.014f;
        private const float ThumbLiftMeters = 0.001f;

        /// <summary>当たり判定の幅。見た目より広く取る（<see cref="XrWalkAreaView"/> のハンドルと同じ理由）。</summary>
        private const float HitWidthMeters = 0.06f;

        /// <summary>キャラの当たり判定の半径から、溝までの余白。</summary>
        private const float SideMarginMeters = 0.04f;

        private const float LabelHeightMeters = 0.03f;
        private const float LabelGapMeters = 0.012f;
        private const float LabelCanvasWidthPixels = 200f;
        private const float LabelCanvasHeightPixels = 64f;

        private static readonly Color GrooveColor = new Color(
            XrWalkAreaView.RimColor.r, XrWalkAreaView.RimColor.g, XrWalkAreaView.RimColor.b, 0.45f);

        private XROrigin _origin;
        private VrmStage _stage;
        private XrWalk _walk;
        private XrGrab _grab;

        private GameObject _body;
        private Transform _groove;
        private Transform _thumb;
        private RectTransform _label;
        private Text _labelText;
        private BoxCollider _collider;
        private Material _grooveMaterial;
        private Material _thumbMaterial;
        private Mesh _quad;
        private Mesh _disc;

        private bool _built;
        private bool _buildFailed;

        private double _shownUntil;
        private bool _held;
        private Vector3 _heldPosition;
        private float _lengthMeters = GrooveLengthMeters;
        private float _shownCm = float.NaN;

        public void Begin(XROrigin origin, VrmStage stage, XrWalk walk, XrGrab grab)
        {
            _origin = origin;
            _stage = stage;
            _walk = walk;
            _grab = grab;
        }

        /// <summary>出している間か。<see cref="XrGrab"/> が、見えていないものを掴ませないために見る。</summary>
        private bool IsShown =>
            _built && !_buildFailed && _stage != null && _stage.Model != null && _walk != null && _walk.Placed &&
            (_held || Time.realtimeSinceStartupAsDouble < _shownUntil);

        /// <summary>歯車と同じ秒数だけ出す。出ている間の残り時間は縮めない。</summary>
        public void ShowForAWhile() => Extend();

        /// <summary>レイが当たっている間とつまんでいる間、出し続ける。離したらそこから数え直す。</summary>
        public void Extend()
        {
            _shownUntil = System.Math.Max(_shownUntil, Time.realtimeSinceStartupAsDouble + XrMenuRules.GearVisibleSeconds);
        }

        public void Hide()
        {
            _shownUntil = 0;
            _held = false;
        }

        /// <summary>レイがスライダーに当たっているか（副作用なし）。出ていなければ当たらない。</summary>
        public bool Hits(Ray ray, float maxDistance, out Vector3 point)
        {
            point = default;
            if (!IsShown || _collider == null) return false;

            // ★ 毎フレーム動かしているので、Raycast の前に当たり判定を取り直す（XrWalk.HitsHandle と同じ）
            Physics.SyncTransforms();
            // ★ 始点が箱の中だと Raycast は当たらない。手を伸ばしてつまむと、奥のキャラや床に取られてしまう
            if (Inside(_collider, ray.origin))
            {
                point = _collider.bounds.center;
                return true;
            }

            if (!_collider.Raycast(ray, out var hit, maxDistance)) return false;

            point = hit.point;
            return true;
        }

        private static bool Inside(BoxCollider box, Vector3 origin)
        {
            var local = box.transform.InverseTransformPoint(origin) - box.center;
            var half = box.size * 0.5f;
            return Mathf.Abs(local.x) <= half.x && Mathf.Abs(local.y) <= half.y && Mathf.Abs(local.z) <= half.z;
        }

        public void BeginHold()
        {
            _held = true;
            _heldPosition = transform.position;
            Extend();
        }

        public void EndHold()
        {
            _held = false;
            Extend();
        }

        /// <summary>
        /// レイとスライダーの面（カメラを向いた鉛直の面）の交点の高さから、一番近い段の値（cm）を求める。
        /// 始点が面の奥にあるときは始点の高さを使う。面と交わらないときは false。溝の外は両端の段に寄る。
        /// </summary>
        public bool TryValueFromRay(Ray ray, out float cm)
        {
            cm = 0f;
            if (!IsShown) return false;

            var plane = new Plane(-transform.forward, transform.position);
            float worldY;
            // ★ 手元からつまんだ手が面の奥へ入ると、レイは面と交わらない。面は鉛直なので始点の高さで足りる
            if (!plane.GetSide(ray.origin)) worldY = ray.origin.y;
            else if (plane.Raycast(ray, out var enter) && enter >= 0f) worldY = ray.GetPoint(enter).y;
            else return false;

            var y = worldY - transform.position.y;
            var count = StepCount;
            var index = XrSliderRules.NearestStep(y, -_lengthMeters * 0.5f, _lengthMeters * 0.5f, count);
            if (index < 0) return false;

            cm = SettingsMapping.XrPlaneOffsetMin + index * SettingsMapping.XrPlaneOffsetStep;
            return true;
        }

        private static int StepCount =>
            Mathf.RoundToInt((SettingsMapping.XrPlaneOffsetMax - SettingsMapping.XrPlaneOffsetMin) /
                             SettingsMapping.XrPlaneOffsetStep) + 1;

        private void LateUpdate()
        {
            if (_stage == null) return;
            if (!_built) Build();
            if (_buildFailed) return;

            // ★ つまんでいる間も出し続ける（離したところから数え直す）
            if (_held) Extend();

            var shown = IsShown;
            if (_body.activeSelf != shown) _body.SetActive(shown);
            if (!shown) return;

            Place();
        }

        private void Place()
        {
            var anchor = _stage.ModelAnchor.position;
            var collider = _stage.Model.GetComponentInChildren<Collider>();
            var height = collider != null ? collider.bounds.size.y : 0f;
            var k = XrMenuRules.GearScale(height);
            var cm = _grab.PlaneOffsetCm;

            var camera = _origin.Camera.transform.position;
            var toward = new Vector3(anchor.x - camera.x, 0f, anchor.z - camera.z);
            if (toward.sqrMagnitude < 1e-6f)
            {
                toward = _origin.Camera.transform.forward;
                toward.y = 0f;
            }
            toward.Normalize();

            // ★ 検知した面の高さ。補正が変わるとキャラも同じだけ動くので、この高さは動かない
            var detectedY = anchor.y - _grab.PlaneOffsetMeters;
            _lengthMeters = GrooveLengthMeters * k;

            Vector3 position;
            if (_held)
            {
                position = _heldPosition;
            }
            else
            {
                var radius = collider != null ? Mathf.Max(collider.bounds.extents.x, collider.bounds.extents.z) : 0f;
                // ★ 歩行範囲のハンドルはカメラから見て左手前に出るので、反対の右側へ置く
                var right = Vector3.Cross(Vector3.up, toward);
                position = anchor + right * (radius + SideMarginMeters * k);
                // ★ ルートは溝の中央。下端のつまみが面に埋まらないよう、つまみの半径ぶん浮かせる
                position.y = detectedY + _lengthMeters * 0.5f + ThumbRadiusMeters * k;
            }

            transform.SetPositionAndRotation(position, Quaternion.LookRotation(toward));

            _groove.localScale = new Vector3(GrooveWidthMeters * k, _lengthMeters, 1f);
            _collider.size = new Vector3(HitWidthMeters * k, _lengthMeters + ThumbRadiusMeters * 2f * k, 0.05f * k);

            // ★ 位置 → 値（TryValueFromRay）と同じ段の規則で、値 → 位置を出す
            var index = Mathf.RoundToInt((cm - SettingsMapping.XrPlaneOffsetMin) / SettingsMapping.XrPlaneOffsetStep);
            var thumbY = XrSliderRules.StepX(index, -_lengthMeters * 0.5f, _lengthMeters * 0.5f, StepCount);
            // ★ 溝よりわずかにカメラ側へ出す（同じ面だと食い合う）
            _thumb.localPosition = new Vector3(0f, thumbY, -ThumbLiftMeters);
            _thumb.localScale = new Vector3(ThumbRadiusMeters * k, 1f, ThumbRadiusMeters * k);

            var labelScale = LabelHeightMeters * k / LabelCanvasHeightPixels;
            _label.localScale = Vector3.one * labelScale;
            _label.localPosition = new Vector3((ThumbRadiusMeters + LabelGapMeters) * k, thumbY, 0f);

            if (cm != _shownCm)
            {
                _shownCm = cm;
                _labelText.text = SettingsMapping.FormatPlaneOffset(cm);
            }
        }

        private void Build()
        {
            _built = true;

            var source = Resources.Load<Material>("WalkArea");
            if (source == null)
            {
                Debug.LogWarning("[Mascot] XR grab: could not load the WalkArea material, not drawing the plane offset slider");
                _buildFailed = true;
                return;
            }

            _grooveMaterial = new Material(source);
            _grooveMaterial.SetColor("_BaseColor", GrooveColor);
            _thumbMaterial = new Material(source);
            _thumbMaterial.SetColor("_BaseColor", XrWalkAreaView.RimColor);
            // ★ つまみは不透明にし、溝より後に描く（XrWalkAreaView のフチと同じ）
            _thumbMaterial.renderQueue = _grooveMaterial.renderQueue + 1;

            _body = new GameObject("Body");
            _body.transform.SetParent(transform, false);

            // ★ 前面はカメラ側（ローカル −Z）。ルートはカメラから遠ざかる向き（+Z）を向く
            _quad = new Mesh
            {
                name = "PlaneOffsetGroove",
                vertices = new[]
                {
                    new Vector3(-0.5f, -0.5f, 0f), new Vector3(0.5f, -0.5f, 0f),
                    new Vector3(-0.5f, 0.5f, 0f), new Vector3(0.5f, 0.5f, 0f),
                },
                normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back },
                triangles = new[] { 0, 2, 1, 2, 3, 1 },
            };
            _groove = XrWalkAreaView.BuildFlat("Groove", _quad, _grooveMaterial).transform;
            _groove.SetParent(_body.transform, false);

            // ★ 円盤は XZ 平面で上向きなので、カメラ側（−Z）を向くよう立てる
            _disc = XrWalkAreaView.BuildRingMesh(0f, 1f);
            _thumb = XrWalkAreaView.BuildFlat("Thumb", _disc, _thumbMaterial).transform;
            _thumb.SetParent(_body.transform, false);
            _thumb.localRotation = Quaternion.Euler(-90f, 0f, 0f);

            _collider = _body.AddComponent<BoxCollider>();

            var labelGo = new GameObject("Label", typeof(RectTransform));
            _label = (RectTransform)labelGo.transform;
            _label.SetParent(_body.transform, false);
            _label.sizeDelta = new Vector2(LabelCanvasWidthPixels, LabelCanvasHeightPixels);
            _label.pivot = new Vector2(0f, 0.5f);
            labelGo.AddComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            _labelText = labelGo.AddComponent<Text>();
            // ★ TMP は使わない（日本語フォントアセットが要る）
            _labelText.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            _labelText.alignment = TextAnchor.MiddleLeft;
            _labelText.fontSize = 48;
            _labelText.horizontalOverflow = HorizontalWrapMode.Overflow;
            _labelText.color = Color.white;

            _body.SetActive(false);
        }

        private void OnDestroy()
        {
            if (_grooveMaterial != null) Destroy(_grooveMaterial);
            if (_thumbMaterial != null) Destroy(_thumbMaterial);
            if (_quad != null) Destroy(_quad);
            if (_disc != null) Destroy(_disc);
        }
    }
}
