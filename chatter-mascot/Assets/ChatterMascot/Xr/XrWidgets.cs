using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ChatterMascot.Ui;
using ChatterMascot.Vrm;
using Unity.XR.CoreUtils;
using UnityEngine;

namespace ChatterMascot.Xr
{
    /// <summary>置いたウィジェットの根。原点は底面の中心、ローカル −Z が正面。当たりは <see cref="Collider"/>。</summary>
    internal sealed class XrWidget : MonoBehaviour
    {
        public WidgetSpec Spec;
        public BoxCollider Collider;

        /// <summary>手で回して向きを決められるか。平面のものは、いつもこちらへ向ける。</summary>
        public bool CanTurn => Spec.Type == WidgetType.Model;

        /// <summary>根から上端までの高さ（ワールドの m）。</summary>
        public float TopMeters => (Collider.center.y + Collider.size.y / 2f) * transform.localScale.y;

        /// <summary>頭に乗っている間の、<c>ModelAnchor</c> から根までのずれ。頭の揺れをならすために持つ。</summary>
        public Vector3 RideOffset;
    }

    /// <summary>
    /// 時計・電池・3D モデルを空間に置く・しまう。定義は <see cref="WidgetSpec"/>。
    /// 1 つの定義につき置けるのは 1 つで、保存しない。置いたものは、つまんで動かす・回す（<see cref="XrGrab"/>）以外では動かない。
    /// 頭に乗せたもの（<see cref="Ride"/>）だけは、キャラクターについて動く。
    /// </summary>
    [DisallowMultipleComponent]
    internal sealed class XrWidgets : MonoBehaviour
    {
        /// <summary>置く距離（m）。視線の先の、手前の面まで。</summary>
        private const float PlaceDistanceMeters = 0.6f;

        private const float CardDepthMeters = 0.02f;

        /// <summary>回す円の、モデルの外側の余白（m）。ハンドルがモデルに重ならないだけ取る。</summary>
        private const float RingMarginMeters = 0.025f;

        /// <summary>乗せたものが頭の動きを追う速さ（1/秒）。小さいほど揺れが伝わらない。</summary>
        private const float RideFollowRate = 6f;

        private XROrigin _origin;
        private VrmStage _stage;
        private readonly List<WidgetSpec> _specs = new List<WidgetSpec>();

        /// <summary>置いたもの。読み込み中は値が null。</summary>
        private readonly Dictionary<string, XrWidget> _placed = new Dictionary<string, XrWidget>();

        /// <summary>頭に乗っているもの。下から積んだ順。</summary>
        private readonly List<XrWidget> _riders = new List<XrWidget>();

        private XrWalkAreaView _ring;
        private XrWidget _ringTarget;
        private double _hideRingAt;
        private bool _ringHeld;

        /// <summary>つまんだ瞬間の、指した方角から今の向きまでの差（度）。ハンドルの端をつまんでも向きが跳ばない。</summary>
        private float _ringGrabOffset;
        private Vector3 _ringCenter;
        private float _ringRadius;
        private float _ringYaw;

        public IReadOnlyList<WidgetSpec> Specs => _specs;

        public bool IsPlaced(string id) => _placed.ContainsKey(id);

        public void Begin(XROrigin origin, VrmStage stage)
        {
            _origin = origin;
            _stage = stage;
            _ring = new GameObject("Widget Turn Ring").AddComponent<XrWalkAreaView>();
            _ = LoadSpecsAsync();
        }

        private async Task LoadSpecsAsync()
        {
            var candidates = WidgetSpec.Candidates(UserFolderNames(), Application.persistentDataPath, Application.streamingAssetsPath);
            try
            {
                foreach (var (id, folders) in candidates)
                {
                    foreach (var folder in folders)
                    {
                        var spec = await ReadSpecAsync(id, folder, folders);
                        if (spec == null) continue;
                        _specs.Add(spec);
                        break;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            Debug.Log($"[Mascot] XR widgets: {_specs.Count} available ({string.Join(", ", _specs.Select(s => s.Id))})");
        }

        private static IEnumerable<string> UserFolderNames()
        {
            var root = Path.Combine(Application.persistentDataPath, WidgetSpec.FolderName);
            try
            {
                return Directory.Exists(root)
                    ? Directory.GetDirectories(root).Select(Path.GetFileName).ToArray()
                    : Array.Empty<string>();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Mascot] XR widgets: could not list {root}: {e.Message}");
                return Array.Empty<string>();
            }
        }

        private async Task<WidgetSpec> ReadSpecAsync(string id, string folder, IReadOnlyList<string> folders)
        {
            var loaded = await ReadAsync(folder, WidgetSpec.JsonFile);
            if (loaded.IsEmpty) return null;
            if (WidgetSpec.TryParse(id, folders, Encoding.UTF8.GetString(loaded.Bytes), out var spec, out var error)) return spec;
            Debug.LogWarning($"[Mascot] XR widgets: ignoring {loaded.Candidate.Path}: {error}");
            return null;
        }

        private Task<LoadedBytes> ReadAsync(string folder, string file)
        {
            var source = folder.StartsWith(Application.streamingAssetsPath, StringComparison.Ordinal)
                ? AssetSource.StreamingAssets
                : AssetSource.PersistentData;
            return VrmAssetLoader.ReadAsync(new AssetCandidate(source, folder + "/" + file), destroyCancellationToken);
        }

        public void Place(string id)
        {
            if (_placed.ContainsKey(id)) return;
            var spec = _specs.Find(s => s.Id == id);
            if (spec == null) return;
            _placed[id] = null;
            _ = PlaceAsync(spec);
        }

        public void Remove(string id)
        {
            if (!_placed.TryGetValue(id, out var widget)) return;
            if (widget != null)
            {
                _riders.Remove(widget);
                Destroy(widget.gameObject);
            }
            _placed.Remove(id);
            Debug.Log($"[Mascot] XR widgets: removed {id}");
        }

        /// <summary>歩くキャラが避けるもの。頭に乗っているものは含めない。</summary>
        public void CollectObstacles(float floorY, float characterHeight, List<WalkObstacle> into)
        {
            into.Clear();
            foreach (var widget in _placed.Values)
            {
                if (widget == null || _riders.Contains(widget)) continue;
                var root = widget.transform;
                if (WidgetRules.TryObstacle(
                        root.TransformPoint(widget.Collider.center), Vector3.Scale(widget.Collider.size, root.localScale),
                        root.eulerAngles.y, floorY, characterHeight, out var obstacle))
                {
                    into.Add(obstacle);
                }
            }
        }

        /// <summary>レイが当たる、いちばん近いウィジェット。</summary>
        public bool Pick(Ray ray, float maxDistance, out RaycastHit hit, out XrWidget widget)
        {
            hit = default;
            widget = null;
            if (_placed.Count == 0) return false;

            // ★ 直前のフレームで動かしていると古い当たり判定を見る（autoSyncTransforms オフ）
            Physics.SyncTransforms();
            foreach (var candidate in _placed.Values)
            {
                if (candidate == null || !candidate.Collider.Raycast(ray, out var candidateHit, maxDistance)) continue;
                hit = candidateHit;
                widget = candidate;
                maxDistance = candidateHit.distance;
            }
            return widget != null;
        }

        // ── 頭に乗せる ─────────────────────────────────────────

        /// <summary>
        /// <paramref name="feet"/> で離したら頭に乗るか。乗るなら、根が着く高さ（もう乗っているものの上）を返す。
        /// </summary>
        public bool TryHeadLanding(XrWidget widget, Vector3 feet, out float y)
        {
            y = 0f;
            if (!widget.Spec.OnHead || !_stage.TryGetHeadTop(out var top)) return false;
            if (!WidgetRules.IsOverHead(feet, top, CharacterHeightMeters())) return false;
            y = top.y + RidersHeight();
            return true;
        }

        /// <summary>頭に乗せる。いまの位置から頭の上へ寄っていく。</summary>
        public void Ride(XrWidget widget)
        {
            widget.RideOffset = widget.transform.position - _stage.ModelAnchor.position;
            _riders.Add(widget);
        }

        public void StopRiding(XrWidget widget) => _riders.Remove(widget);

        /// <summary>乗っているものの上端の高さ（ワールド）。何も乗っていなければ false。</summary>
        public bool TryGetRidersTop(out float y)
        {
            y = 0f;
            if (_riders.Count == 0 || !_stage.TryGetHeadTop(out var top)) return false;
            y = top.y + RidersHeight();
            return true;
        }

        private float RidersHeight() => _riders.Sum(r => r.TopMeters);

        /// <summary>
        /// ★ ずれは <c>ModelAnchor</c> からのものをならす。歩きには遅れずについていき、頭の揺れだけが和らぐ。
        /// </summary>
        private void FollowHead()
        {
            if (_riders.Count == 0 || !_stage.TryGetHeadTop(out var top)) return;

            var anchor = _stage.ModelAnchor;
            var follow = 1f - Mathf.Exp(-RideFollowRate * Time.unscaledDeltaTime);
            foreach (var rider in _riders)
            {
                rider.RideOffset = Vector3.Lerp(rider.RideOffset, top - anchor.position, follow);
                rider.transform.position = anchor.position + rider.RideOffset;
                // 平面のものはこちらへ、3D モデルはキャラクターと同じ方へ向ける
                if (rider.CanTurn) rider.transform.rotation = Quaternion.Euler(0f, anchor.eulerAngles.y, 0f);
                else if (XrGrabRules.TryYawToFace(rider.transform.position, _origin.Camera.transform.position, out var yaw))
                    rider.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                top.y += rider.TopMeters;
            }
        }

        // ── 回す円 ─────────────────────────────────────────────

        private bool RingVisible =>
            _ringTarget != null && (_ringHeld || Time.realtimeSinceStartupAsDouble < _hideRingAt);

        /// <summary>足元に回す円を少しの間出す。回せないもの・頭に乗っているものなら何もしない。</summary>
        public void ShowRing(XrWidget widget)
        {
            if (!widget.CanTurn || _riders.Contains(widget)) return;
            _ringTarget = widget;
            _hideRingAt = Time.realtimeSinceStartupAsDouble + XrMenuRules.GearVisibleSeconds;
        }

        public void HideRing() => _hideRingAt = 0d;

        /// <summary>レイが円のハンドルに当たっているか。円が消えている間は当てない。</summary>
        public bool HitsHandle(Ray ray, float maxDistance, out Vector3 point)
        {
            point = default;
            if (!RingVisible || _ring.HandleCollider == null) return false;

            Physics.SyncTransforms();
            if (!_ring.HandleCollider.Raycast(ray, out var hit, maxDistance)) return false;
            point = hit.point;
            return true;
        }

        public void GrabHandle(Ray ray)
        {
            _ringHeld = true;
            _ringGrabOffset = TryPointedYaw(ray, out var yaw) ? _ringTarget.transform.eulerAngles.y - yaw : 0f;
        }

        /// <summary>レイが足元の高さの水平面を指す方へ回す。面と交わらない間は変えない。</summary>
        public void DragHandle(Ray ray)
        {
            if (!_ringHeld || !TryPointedYaw(ray, out var yaw)) return;
            _ringTarget.transform.rotation = Quaternion.Euler(0f, yaw + _ringGrabOffset, 0f);
        }

        private bool TryPointedYaw(Ray ray, out float yaw)
        {
            yaw = 0f;
            if (_ringTarget == null) return false;
            var center = _ringTarget.transform.position;
            return new Plane(Vector3.up, center).Raycast(ray, out var enter) &&
                   XrGrabRules.TryYawToFace(center, ray.GetPoint(enter), out yaw);
        }

        public void ReleaseHandle()
        {
            _ringHeld = false;
            if (_ringTarget != null) ShowRing(_ringTarget);
        }

        /// <summary>★ 消える途中も呼び続ける（→ <see cref="XrWalkAreaView.Sync"/>）。しまわれたら、最後の場所で消す。</summary>
        private void SyncRing()
        {
            var handleScale = XrMenuRules.GearScale(CharacterHeightMeters());
            if (_ringTarget != null)
            {
                var size = _ringTarget.Collider.size * _ringTarget.transform.localScale.x;
                _ringCenter = _ringTarget.transform.position;
                _ringRadius = new Vector2(size.x, size.z).magnitude / 2f + RingMarginMeters * handleScale;
                _ringYaw = _ringTarget.transform.eulerAngles.y;
            }
            _ring.Sync(_ringCenter, _ringCenter.y, _ringRadius, _ringYaw, handleScale, RingVisible);
        }

        private async Task PlaceAsync(WidgetSpec spec)
        {
            GameObject model = null;
            if (spec.Type == WidgetType.Model)
            {
                try
                {
                    model = await LoadModelAsync(spec);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }

            // ★ 読み込みの間に、破棄された・しまわれた・置き直して先に出た
            if (this == null || !_placed.TryGetValue(spec.Id, out var current) || current != null)
            {
                if (model != null) Destroy(model);
                return;
            }
            if (spec.Type == WidgetType.Model && model == null)
            {
                Debug.LogWarning($"[Mascot] XR widgets: could not place {spec.Id}");
                var text = UiText.For(Application.systemLanguage);
                DeviceToast.Show(text.XrWidgetModelFailed(spec.Name(text)));
                _placed.Remove(spec.Id);
                return;
            }

            var widget = Build(spec, model);
            _placed[spec.Id] = widget;
            PutInFront(widget);
            Debug.Log($"[Mascot] XR widgets: placed {spec.Id}");
        }

        /// <summary>読めた最初のモデル。どのフォルダにも無ければ null。</summary>
        private async Task<GameObject> LoadModelAsync(WidgetSpec spec)
        {
            foreach (var folder in spec.Folders)
            {
                var loaded = await ReadAsync(folder, WidgetSpec.ModelFile);
                if (loaded.IsEmpty) continue;
                var model = await GlbLoader.LoadAsync(loaded.Bytes, loaded.Candidate.Path);
                if (model != null || this == null) return model;
            }
            return null;
        }

        private XrWidget Build(WidgetSpec spec, GameObject model)
        {
            var root = new GameObject("XR Widget " + spec.Id);
            var widget = root.AddComponent<XrWidget>();
            widget.Spec = spec;
            var box = root.AddComponent<BoxCollider>();
            widget.Collider = box;

            if (model == null)
            {
                var card = XrWidgetCard.Build(spec.Type, spec.Hover, root.transform);
                box.center = card.center;
                box.size = new Vector3(card.width, card.height, CardDepthMeters);
                return widget;
            }

            // ★ 根が原点・無回転・縮尺 1 の間に測る（ワールドの bounds がそのまま根のローカルになる）
            model.transform.SetParent(root.transform, false);
            model.transform.localPosition = Vector3.up * spec.Hover;
            var renderers = model.GetComponentsInChildren<Renderer>();
            if (renderers.Length > 0)
            {
                var bounds = renderers[0].bounds;
                foreach (var renderer in renderers) bounds.Encapsulate(renderer.bounds);
                box.center = bounds.center;
                box.size = bounds.size;
            }
            root.transform.localScale = Vector3.one * ModelScale(spec);
            return widget;
        }

        private void PutInFront(XrWidget widget)
        {
            var camera = _origin.Camera.transform;
            var scale = widget.transform.localScale.x;
            var position = camera.position
                           + camera.forward * (PlaceDistanceMeters + widget.Collider.size.z * scale / 2f)
                           - Vector3.up * (widget.Collider.center.y * scale);
            var rotation = XrGrabRules.TryYawToFace(position, camera.position, out var yaw)
                ? Quaternion.Euler(0f, yaw, 0f)
                : Quaternion.identity;
            widget.transform.SetPositionAndRotation(position, rotation);
        }

        private float CharacterHeightMeters() => (_stage.RealHeightCm ?? 0f) * _stage.ModelAnchor.localScale.y / 100f;

        private float ModelScale(WidgetSpec spec) => WidgetRules.ModelScale(CharacterHeightMeters(), spec.FitHeight);

        // キャラの大きさを変えたら、モデルも追いかける
        private void LateUpdate()
        {
            foreach (var widget in _placed.Values)
            {
                if (widget == null || widget.Spec.Type != WidgetType.Model) continue;
                var scale = ModelScale(widget.Spec);
                if (widget.transform.localScale.x != scale) widget.transform.localScale = Vector3.one * scale;
            }
            FollowHead();
            SyncRing();
        }

        private void OnDestroy()
        {
            foreach (var widget in _placed.Values)
            {
                if (widget != null) Destroy(widget.gameObject);
            }
            _placed.Clear();
            if (_ring != null) Destroy(_ring.gameObject);
        }
    }
}
