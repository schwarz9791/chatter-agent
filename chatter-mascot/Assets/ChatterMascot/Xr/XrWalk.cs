using System.Collections.Generic;
using ChatterMascot.Vrm;
using Unity.XR.CoreUtils;
using UnityEngine;

namespace ChatterMascot.Xr
{
    /// <summary><see cref="XrWalk.TryWalkTo"/> の結果。</summary>
    public enum WalkToResult
    {
        /// <summary>歩き出した。</summary>
        Started,

        /// <summary>指した点が歩行範囲の外だった。</summary>
        OutOfRange,

        /// <summary>範囲内かどうかによらず、歩き出さなかった（未配置・床と交わらない・発話中・他のモーション中など）。</summary>
        Rejected,
    }

    /// <summary>
    /// 歩行範囲（円）の状態を持つ唯一の場所。<see cref="Wander"/> を毎フレーム回し、
    /// 結果を <c>ModelAnchor</c> の xz とヨーへ反映する。円の描画は <see cref="XrWalkAreaView"/> に任せる。
    ///
    /// ★ <b>シーンに置かない。</b> <see cref="XrStage"/> が配置の直後に <c>AddComponent</c> で生やす
    ///   （<see cref="XrGrab"/> と同じ理由）。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class XrWalk : MonoBehaviour
    {
        /// <summary>
        /// 半径は<b>基準の身長</b>（<see cref="XrMenuRules.GearReferenceHeightMeters"/>）での
        /// もの。ワールドへ出す実際の半径は、キャラクターの表示身長に比例して伸び縮みする
        /// （<see cref="Wander.AreaScale"/>）。
        /// </summary>
        public const float MinRadius = 0.10f;
        public const float DefaultRadius = 0.20f;
        public const float MaxRadius = 0.60f;

        /// <summary>歩行範囲の円を出しておく秒数。歯車と同じ秒数。</summary>
        private const float CircleVisibleSeconds = XrMenuRules.GearVisibleSeconds;
        private const float OutOfRangeCircleSeconds = 3f;
        private const float HandleAzimuthOffsetDegrees = 45f;

        /// <summary>
        /// 歩行クリップに合わせた既定の歩幅・1周期の歩数・周期。<b>足が滑るならここを合わせる</b>
        /// —— 接地判定でも IK でもなく、速度と歩幅のズレだけがフットスライドの原因
        /// （<see cref="Wander.Speed"/>）。同梱モデルと歩行クリップに合わせた値で、
        /// 他のモデル・クリップに一般化する導出は別課題。
        /// </summary>
        private const float StrideMeters = 0.53f;
        private const int StepsPerCycle = 2;
        private const float CycleSeconds = 1.30f;

        private XROrigin _origin;
        private VrmStage _stage;
        private VrmCharacter _character;
        private XrWalkAreaView _view;

        private Vector2 _center;
        private float _floorY;
        private float _radius = DefaultRadius;
        private float _handleAngleDegrees;
        private bool _placed;
        private bool _enabled = true;

        private double _hideCircleAt;
        private bool _handleHeld;
        private bool _modelHeld;

        private Wander _wander;
        private XrWidgets _widgets;

        /// <summary>置いたもののうち避けるもの。<see cref="Update"/> で集め直す。</summary>
        private readonly List<WalkObstacle> _obstacles = new List<WalkObstacle>();

        internal void Begin(XROrigin origin, VrmStage stage, XrWidgets widgets)
        {
            _widgets = widgets;
            _origin = origin;
            _stage = stage;
            _character = stage.ModelAnchor.GetComponent<VrmCharacter>();
            if (_character == null)
            {
                Debug.LogWarning("[Mascot] XR walk: no VrmCharacter on ModelAnchor, cannot set up walking");
            }

            var viewGo = new GameObject("Walk Area");
            _view = viewGo.AddComponent<XrWalkAreaView>();
        }

        /// <summary>
        /// 設定（<c>character.walk</c>）を反映する。OFF の間は円を出さず歩き出さない。
        ///
        /// ★ <b>OFF でも歩行範囲（置いた位置・半径）は捨てない。</b> ON に戻したらその場から
        ///   歩き出せるよう、「置いたか」と「歩いてよいか」を別の状態で持つ（→ <see cref="Active"/>）。
        /// ★ キャラクターの置き直し自体は止めない。それは <c>XrGrab</c> の責務。
        /// </summary>
        public void SetEnabled(bool enabled)
        {
            if (_enabled == enabled) return;
            _enabled = enabled;
            if (!enabled)
            {
                if (_character != null && _character.IsWalking) _character.StopWalking();
                return;
            }
            // ★ 戻したことが分かるよう、歩ける範囲を少しだけ見せる
            ShowAreaBriefly();
        }

        /// <summary>歩行範囲が置かれていて、かつ設定で歩いてよい。</summary>
        private bool Active => _placed && _enabled;

        /// <summary>
        /// キャラクターを平面へ着地させた（<c>XrGrab.Release</c>）直後に呼ぶ。中心・接地高さ・
        /// ハンドルの位置を決め、円を出す。<b>これが呼ばれるまで歩行は無効。</b>
        ///
        /// ★ <b>半径は変えない。</b> つまんで置き直すたびに既定へ戻すと、広げた歩行範囲が
        ///   毎回失われる —— 半径を変えるのは <see cref="DragHandle"/> と、既定へ戻す
        ///   <see cref="ResetArea"/> だけにすること。
        /// ★ 設定（<see cref="SetEnabled"/>）が OFF の間も位置は覚える。円と歩き出しは
        ///   <see cref="Active"/> が止める。
        /// </summary>
        public void PlaceAt(Vector3 feetWorld, float groundY, float characterYawDegrees)
        {
            _center = new Vector2(feetWorld.x, feetWorld.z);
            _floorY = groundY;
            _handleAngleDegrees = characterYawDegrees + HandleAzimuthOffsetDegrees;

            if (_wander == null) _wander = new Wander(_center, characterYawDegrees);
            else _wander.Reset(_center, characterYawDegrees);

            _hideCircleAt = Time.realtimeSinceStartupAsDouble + CircleVisibleSeconds;
            _placed = true;

            var worldRadius = _radius * Wander.AreaScale(ColliderHeightMeters());
            // ★ 1回1行。実機で「円が出た／出ない」を logcat から判定する唯一の手がかり
            Debug.Log($"[Mascot] XR walk: walk area center=({_center.x:F2}, {_center.y:F2}) floor={_floorY:F2} " +
                      $"radius={worldRadius:F2} canWalk={(_character != null && _character.CanWalk ? "yes" : "no")}");
        }

        /// <summary>
        /// 平面が見つからず着地できなかった（<c>XrGrab.Release</c>）ときに呼ぶ。歩行を無効にし、
        /// 円をフェードアウトへ回す。<b>これを呼ばずに次の <see cref="Update"/> を迎えると、
        /// 古い中心へアンカーが引き戻される。</b>
        /// </summary>
        public void Unplace()
        {
            _placed = false;
            if (_character != null && _character.IsWalking) _character.StopWalking();
        }

        /// <summary>キャラクターが面に乗っている（歩行の設定が OFF でも true）。</summary>
        public bool Placed => _placed;

        /// <summary>
        /// 面の高さの補正が変わった分だけ、接地高さとモデルを上下させる。面に乗っていなければ何もしない。
        ///
        /// ★ 歩行が OFF の間は <see cref="Update"/> がモデルの位置を書かないので、ここで直接動かす。
        ///   掴まれている間は <c>XrGrab</c> が位置を握っているので触らない（離したときに着地し直す）。
        /// </summary>
        public void ShiftFloor(float deltaMeters)
        {
            if (!_placed) return;

            _floorY += deltaMeters;
            if (_modelHeld) return;

            _stage.ModelAnchor.position += Vector3.up * deltaMeters;
        }

        /// <summary>
        /// 「位置をリセット」の一部。半径を既定へ戻し、未配置にする。次に <see cref="PlaceAt"/> が
        /// 呼ばれるまで歩行は無効のまま。
        /// </summary>
        public void ResetArea()
        {
            _radius = DefaultRadius;
            Unplace();
        }

        /// <summary>
        /// aim レイがハンドルに当たっているか（副作用なし）。当たっていれば掴む操作は <see cref="GrabHandle"/>。
        /// ★ <b>円が消えている間は掴ませない。</b> 見えていないものを掴めると、キャラクターを
        ///   掴もうとしたつまみがハンドルに吸われる。
        /// </summary>
        public bool HitsHandle(Ray ray, float maxDistance, out Vector3 point)
        {
            point = default;
            if (!Active || !CircleVisible || _view == null || _view.HandleCollider == null) return false;

            // ★ ハンドルは毎フレーム動かしているので、Raycast の前に当たり判定を取り直すこと
            //   （autoSyncTransforms はオフ。XrGrab.SyncedModelCollider と同じ理由）
            Physics.SyncTransforms();
            if (!_view.HandleCollider.Raycast(ray, out var hit, maxDistance)) return false;

            point = hit.point;
            return true;
        }

        /// <summary><see cref="HitsHandle"/> が当たったハンドルを掴む。</summary>
        public void GrabHandle()
        {
            _handleHeld = true;
        }

        /// <summary>
        /// aim レイと床平面（<c>y = floorY</c>）の交点までの水平距離を、キャラクターの大きさの
        /// 倍率（<see cref="Wander.AreaScale"/>）で割り戻してから <see cref="MinRadius"/>〜
        /// <see cref="MaxRadius"/> にクランプし、基準の身長での半径にする。
        ///
        /// ★ レイが床と交わらない（上を向いた／平行、または交点がレイの後ろ）ときは半径を変えない。
        /// </summary>
        public void DragHandle(Ray ray)
        {
            if (!_handleHeld) return;
            if (!TryFloorPoint(ray, out var point)) return;

            _radius = Mathf.Clamp(Vector2.Distance(point, _center) / Wander.AreaScale(ColliderHeightMeters()), MinRadius, MaxRadius);
        }

        /// <summary>
        /// aim レイの先が歩行範囲の中なら、そこへ歩かせる。床と交わらないとき・範囲の外を指した
        /// ときは歩き出さない。円を出すかどうかは呼び出し側が結果を見て決める
        /// （<see cref="ShowAreaBriefly"/>）。つまみがハンドルにもキャラクターにも当たらなかった
        /// ときに呼ぶ。
        ///
        /// ★ <b>歩き出せる状態か、<c>Wander.GoTo</c> の前に確かめる。</b> 発話中や他のモーション
        ///   （idle の小ネタ・感情表現）が再生中なら歩き出さない —— <c>Wander</c> だけを
        ///   Walking へ進めても、モーションが始められなければ <c>Update</c> が即座に
        ///   <c>Wander.Stop()</c> で畳むだけになる。
        /// </summary>
        public WalkToResult TryWalkTo(Ray ray)
        {
            var aim = ClassifyWalkAim(ray, out var point);
            if (aim != WalkToResult.Started) return aim;

            if (_character.Speaking)
            {
                Debug.Log("[Mascot] XR walk: cannot start walking (speaking)");
                return WalkToResult.Rejected;
            }

            if (!_character.IsWalking && !_character.TryStartWalking())
            {
                Debug.Log("[Mascot] XR walk: cannot start walking (another motion is playing)");
                return WalkToResult.Rejected;
            }

            var now = Time.realtimeSinceStartupAsDouble;
            _wander.GoTo(now, point);
            _hideCircleAt = now + CircleVisibleSeconds;
            Debug.Log($"[Mascot] XR walk: walking to the pointed position ({point.x:F2}, {point.y:F2})");
            return WalkToResult.Started;
        }

        /// <summary>
        /// <see cref="TryWalkTo"/> が歩き出すかどうか（副作用なし）。<see cref="TryWalkTo"/> と
        /// 判定を共有しているので、カーソルの表示と実際の挙動がずれない。歩き出すなら、
        /// <paramref name="point"/> に行き先の床の点（ワールド）を返す。
        /// </summary>
        public bool WouldWalkTo(Ray ray, out Vector3 point)
        {
            point = default;
            if (ClassifyWalkAim(ray, out var floorXz) != WalkToResult.Started) return false;
            point = new Vector3(floorXz.x, _floorY, floorXz.y);
            return !_character.Speaking && (_character.IsWalking || _character.CanStartWalking);
        }

        /// <summary>
        /// 歩行の準備と範囲、置いたものに重ならないかだけを見る。<c>Started</c> は「ここまでは通った」の意味で、
        /// 発話中・他のモーション中かは呼び出し側が見る。
        /// </summary>
        private WalkToResult ClassifyWalkAim(Ray ray, out Vector2 point)
        {
            point = default;
            if (!Active || _wander == null || _character == null) return WalkToResult.Rejected;
            if (!TryFloorPoint(ray, out point)) return WalkToResult.Rejected;
            if (Vector2.Distance(point, _center) > _radius * Wander.AreaScale(ColliderHeightMeters())) return WalkToResult.OutOfRange;
            foreach (var obstacle in _obstacles)
            {
                if (obstacle.Contains(point)) return WalkToResult.Rejected;
            }
            return WalkToResult.Started;
        }

        /// <summary>
        /// 検知した水平面を指したのに歩行範囲の外だったときに、範囲を短く出す。反応が無いと
        /// 平面を見失ったように見えるため。既に出ている円の残り時間は縮めない。未配置なら何もしない。
        /// </summary>
        public void ShowAreaBriefly()
        {
            if (!Active) return;

            ShowAreaFor(OutOfRangeCircleSeconds);
            Debug.Log("[Mascot] XR walk: pointed outside the area, showing the walk area");
        }

        /// <summary>
        /// 中心は動かさずに、円を <see cref="CircleVisibleSeconds"/> だけ出す（キャラクターをタップしたとき）。
        /// 既に出ている円の残り時間は縮めない。未配置なら何もしない。
        /// </summary>
        public void ShowArea() => ShowAreaFor(CircleVisibleSeconds);

        private void ShowAreaFor(float seconds)
        {
            if (!Active) return;

            _hideCircleAt = System.Math.Max(_hideCircleAt, Time.realtimeSinceStartupAsDouble + seconds);
        }

        /// <summary>
        /// aim レイと床（<c>y = floorY</c>）の交点。
        /// ★ レイが床と交わらない（上を向いた／平行、または交点がレイの後ろ）ときは false。
        /// </summary>
        private bool TryFloorPoint(Ray ray, out Vector2 point)
        {
            point = default;

            var floor = new Plane(Vector3.up, new Vector3(0f, _floorY, 0f));
            if (!floor.Raycast(ray, out var enter) || enter < 0f) return false;

            var hit = ray.GetPoint(enter);
            point = new Vector2(hit.x, hit.z);
            return true;
        }

        public void ReleaseHandle()
        {
            _handleHeld = false;
            _hideCircleAt = Time.realtimeSinceStartupAsDouble + CircleVisibleSeconds;
        }

        /// <summary><c>XrGrab</c> がモデル本体を掴んでいる／離した。掴んでいる間は歩かない。</summary>
        public void SetModelGrabbed(bool grabbed)
        {
            _modelHeld = grabbed;
        }

        private void Update()
        {
            // ★ 高さは1回だけ取り、半径の倍率（AreaScale）とハンドルの倍率（GearScale）の
            //   両方をここから出す
            var height = ColliderHeightMeters();
            var areaScale = Wander.AreaScale(height);
            var handleScale = XrMenuRules.GearScale(height);

            if (!Active)
            {
                // ★ 平面が無くて置けなかった／Unplace 済み／設定で OFF。円は最後の位置のまま
                //   フェードアウトへ回す —— ここで Sync を止めると消える途中で固まって見える
                SyncCircle(false, areaScale, handleScale);
                return;
            }

            if (_wander == null || _character == null) return;

            var now = Time.realtimeSinceStartupAsDouble;

            var held = _handleHeld || _modelHeld;
            var speed = Wander.Speed(StrideMeters, StepsPerCycle, CycleSeconds, _stage.ModelAnchor.localScale.x);
            var cameraXz = CameraPositionXz();
            _widgets.CollectObstacles(_floorY, height, _obstacles);

            _wander.Update(
                now, _character.Speaking, _character.CanWalk && !held,
                _center, _radius * areaScale, speed, cameraXz, RandomDouble, _obstacles);

            // ★★ <b>状態とモーションは毎フレーム突き合わせる。遷移した瞬間だけを見ない。</b>
            //   遷移だけを見ると、外から目的地を指された回（Wander.GoTo）を取りこぼし、
            //   畳み損ねたループも残る（ループは自分からは終わらない）。
            //   始められない（感情モーションが再生中など）なら歩くのをやめる
            if (_wander.Phase == WanderPhase.Walking)
            {
                if (!_character.IsWalking && !_character.TryStartWalking()) _wander.Stop();
            }
            else if (_character.IsWalking)
            {
                _character.StopWalking();
            }

            SyncCircle(CircleVisible, areaScale, handleScale);

            // ★ XrGrab がモデルの位置を握っている間は上書きしない
            if (_modelHeld) return;

            var anchor = _stage.ModelAnchor;
            anchor.position = new Vector3(_wander.Position.x, _floorY, _wander.Position.y);
            anchor.rotation = Quaternion.Euler(0f, _wander.YawDegrees, 0f);
        }

        private Vector2 CameraPositionXz()
        {
            var position = _origin.Camera.transform.position;
            return new Vector2(position.x, position.z);
        }

        /// <summary>円が出ている間か。ハンドルをつまんでいる間は消さない。</summary>
        private bool CircleVisible => _handleHeld || Time.realtimeSinceStartupAsDouble < _hideCircleAt;

        private void SyncCircle(bool visible, float areaScale, float handleScale)
        {
            if (_view == null) return;

            _view.Sync(new Vector3(_center.x, 0f, _center.y), _floorY, _radius * areaScale, _handleAngleDegrees, handleScale, visible);
        }

        /// <summary>
        /// モデルの当たり判定の高さ（m）。半径の倍率（<see cref="Wander.AreaScale"/>）とハンドルの
        /// 倍率（<see cref="XrMenuRules.GearScale"/>。<see cref="XrSettingsBridge.PositionGear"/> と
        /// 同じ式）の両方がここから求まる——呼び出し側は1回だけ取って両方に使うこと。
        /// </summary>
        private float ColliderHeightMeters()
        {
            var collider = _stage.Model != null ? _stage.Model.GetComponentInChildren<Collider>() : null;
            return collider != null ? collider.bounds.size.y : 0f;
        }

        private static double RandomDouble() => UnityEngine.Random.value;
    }
}
