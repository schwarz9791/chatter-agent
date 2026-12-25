using System.Collections.Generic;
using ChatterMascot.Settings;
using ChatterMascot.Vrm;
using Unity.Collections;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.Android;
using UnityEngine.InputSystem;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace ChatterMascot.Xr
{
    /// <summary>
    /// 手でつまんで動かし、離したら平面へ置き直す。すぐ離したつまみはタップとして、歯車と歩行範囲を
    /// 出すだけにする。掴む対象はモデル本体・置いたウィジェットとその回す円のハンドル（<see cref="XrWidgets"/>）・歩行範囲の円のハンドル（<see cref="XrWalk"/>）・
    /// Mac の画面の板（<see cref="XrScreenBoard"/>。映像ごとに 1 枚、集まりは <see cref="XrScreenLink"/>）のフチと角
    /// （板の下のツールバーのボタンは掴まず、押すだけ。「整列」だけは掴んで全部の板を動かせ、
    /// 動かさずに離すと押したことになる）—— aim レイ・pinchValue のヒステリシス・
    /// 掴みの排他はここに一本化したまま、先に設定パネル・歯車、次にハンドル、最後にモデル・ウィジェット・板の
    /// うち手前のものを見る。板の中身より奥の歯車とハンドルは見えないので飛ばす。
    /// 板の中身への操作（指す・つまむ・マウスのボタンとホイール）は、Mac の操作として板が送る。
    /// つまみが中身で始まったら、板を動かす掴みとは別に、離すまでその手（マウス）が Mac の操作を担う。
    /// どれにも当たらなかったつまみは、歩行範囲の中を指した「行き先の指示」として扱う。
    ///
    /// ★ <b>手の入力を増やすのではなく、掴む対象を増やす。</b> 設定パネル・歯車の当たり判定も
    ///   ここが読んだレイを <see cref="XrSettingsBridge"/> へ渡すだけで、別の入力経路は作らない。
    ///
    /// ★ <b>シーンに置かない。</b> <see cref="XrStage"/> が配置（<see cref="XrPlacement"/>）の
    ///   直後に <c>AddComponent</c> で生やす —— 配置前のアンカーを掴ませないため。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class XrGrab : MonoBehaviour
    {
        /// <summary>internal: <see cref="XrHandTracking"/> も手のひらメニュー用の subsystem を
        /// 起動してよいかの判定にこの権限を読む——権限の要求自体はここが起動時にまとめて行う。</summary>
        internal const string HandTrackingPermission = "android.permission.HAND_TRACKING";
        private const string SceneUnderstandingCoarsePermission = "android.permission.SCENE_UNDERSTANDING_COARSE";

        /// <summary>追跡を短く見失っても、つまみを離したと判定しない猶予（秒）。</summary>
        private const float TrackingGraceSeconds = 0.2f;

        /// <summary>足元からこの割合（当たり判定の高さに対して）までは、体ではなく床を指したとみなす。</summary>
        private const float FeetHeightFraction = 0.1f;

        /// <summary>つまんでいる間、アンカーを行き先へ寄せる速さ（1/秒）。大きいほど遅れが小さい。</summary>
        private const float HeldFollowRate = 20f;

        /// <summary>
        /// つまんでからこれだけ経つまではドラッグとみなさない。その前に離したらタップ。既定値。
        ///
        /// ★ 判定は時間だけで見る。手の移動量は見ない —— つまんだ瞬間に aim が飛ぶ環境
        ///   （<c>XR_Glasses</c> エミュレータ）では、移動量で判定すると触っただけでドラッグに入る。
        /// </summary>
        private const float TapMaxSeconds = 0.3f;

        /// <summary>手の前後の位置（<see cref="XrGrabRules.Reach"/>）を追う速さ（1/秒）。手の揺れで奥行きが震えないようにする。</summary>
        private const float ReachFollowRate = 12f;

        private XROrigin _origin;
        private VrmStage _stage;
        private XrWalk _walk;
        private XrSettingsBridge _settings;
        private XrScreenLink _screens;
        private XrWidgets _widgets;
        private XrCursorView _cursor;
        private XrLandingGuide _landingGuide;
        private XrPlaneOffsetSlider _planeSlider;

        /// <summary>
        /// 検知した面の高さに足す補正（cm。正で上がる）。使う面の高さ = 検知した面の高さ + この値。
        /// 着地・つまんでいる間の足元・平面の表示（<see cref="XrPlaneWires"/>）が同じ値で動く。
        /// </summary>
        private float _planeOffsetCm = SettingsMapping.XrDefaultPlaneOffset;

        public float PlaneOffsetCm => _planeOffsetCm;
        public float PlaneOffsetMeters => _planeOffsetCm * 0.01f;

        private bool _scenePermissionGranted;

        private ARPlaneManager _planeManager;

        /// <summary>
        /// 代表の入力は、最近触ったマウス、なければ追跡されている右手＞左手の順に選ぶ
        /// （<see cref="AimHand"/>）。手のひらのボタンを出している間は、その手を最後に回して
        /// もう片方の手でボタンを指せるようにする。<see cref="TryGetAimRay"/> が読む代表レイと、<see cref="Update"/>
        /// が手を回す順（＝設定パネルのホバーの先勝ち）は、どちらも代表を先頭にして揃える。
        ///
        /// ★ <b>触っていないマウスを手より先にしない。</b> 端末のタッチパッドがマウスとして、触っていなくても
        ///   追跡中と報告されることがある。最近触ったかを <see cref="XrMouseActivity"/> で見て、
        ///   触っていない間は手を代表にする。キーボードに手を置いたまま手が追跡されても、
        ///   トラックパッドを動かせばマウスが効く。
        /// </summary>
        private readonly Hand[] _hands =
        {
            // ★ Android Mouse Interaction Profile（OpenXR）。click を pinchValue と同じ 0/1 として読み、
            //   ヒステリシス（XrGrabRules.IsPinching）をそのまま流用する
            new Hand("Mouse", "<AndroidMouseInteraction>", "aim/position", "aim/rotation", "click", "aim/isTracked",
                "secondaryClick", "scroll"),
            new Hand("LeftHand", "<HandInteraction>{LeftHand}", "pointerPosition", "pointerRotation", "pinchValue", "isTracked"),
            new Hand("RightHand", "<HandInteraction>{RightHand}", "pointerPosition", "pointerRotation", "pinchValue", "isTracked"),
        };

        /// <summary>掴んでいる手。掴んでいなければ null。</summary>
        private Hand _grabbedHand;

        /// <summary>マウスを最近触ったか（→ <see cref="XrMouseActivity"/>）。</summary>
        private readonly XrMouseActivity _mouseActivity = new XrMouseActivity();

        private enum Grabbed
        {
            Model,
            WalkHandle,

            /// <summary>平面の高さの補正の縦スライダー。つまんでいる間、値を動かし続ける。</summary>
            PlaneOffset,
            Board,

            /// <summary>設定パネルのスライダー。つまんでいる間、値を動かし続ける。</summary>
            SettingsSlider,

            /// <summary>板の中身。Mac の操作を担っていて、板も他の対象も動かさない。</summary>
            BoardBody,

            /// <summary>置いたウィジェット（<see cref="_heldWidget"/>）。運び方はモデルと同じ。</summary>
            Widget,

            /// <summary>ウィジェットを回す円のハンドル。</summary>
            WidgetHandle,
        }

        /// <summary>掴んでいる対象。<see cref="_grabbedHand"/> が null でない間だけ意味を持つ。</summary>
        private Grabbed _grabbed;

        /// <summary>板を掴んでいるとき、どの部分か。</summary>
        private BoardPart _grabbedBoardPart;

        /// <summary>掴んでいる板（<see cref="Grabbed.Board"/> と <see cref="Grabbed.BoardBody"/>）。掴んだ板に固定する。</summary>
        private XrScreenBoard _heldBoard;

        /// <summary>Mac に「中身を指している」と送ってある板。</summary>
        private XrScreenBoard _pointerBoard;

        /// <summary>掴んでいるウィジェット（<see cref="Grabbed.Widget"/>）。しまわれると null になる。</summary>
        private XrWidget _heldWidget;

        /// <summary>掴んだモデルや板をドラッグとして動かしているか。<see cref="TapMaxSeconds"/> が経つまでは false。</summary>
        private bool _dragging;

        /// <summary>モデル・ウィジェット・板を掴んだ時刻（<c>Time.unscaledTime</c>）。</summary>
        private float _grabbedAt;

        /// <summary>つまみが中身で始まったとき、Mac の操作に直す（手だけ）。</summary>
        private readonly XrBoardPinch _boardPinch = new XrBoardPinch();

        private readonly List<BoardPointerEvent> _boardEvents = new List<BoardPointerEvent>();

        /// <summary>中身を掴んでいる間の、最後に板の平面と交わった位置。交わらないフレームはこれを保つ。</summary>
        private Vector2 _boardUv;

        /// <summary>マウスで中身を掴んでいる間に、最後に送ったボタン。</summary>
        private int _boardButtons;

        /// <summary>最後に Mac へ送ったポインタの位置。</summary>
        private Vector2 _lastPointerUv;

        /// <summary>Mac に「中身を指している」と送ってあるか。</summary>
        private bool _boardPointing;

        /// <summary>ドラッグに入った時点の、手の前後の位置（<see cref="XrGrabRules.Reach"/>）。</summary>
        private float _reachAtDrag;

        /// <summary>手の前後の位置をなめらかに追った値。</summary>
        private float _reach;

        /// <summary>手の前後の動きから決めた奥行きの変化量（m）。マウスでは常に 0。</summary>
        private float _depthOffset;

        /// <summary>掴んだ瞬間の、レイに沿ったヒット距離。つまんでいる間の距離の基準。</summary>
        private float _heldDistance;

        /// <summary>つまんでいる間の、掴んでいる対象（<see cref="HeldTransform"/>）の行き先。ここへ寄せて追う。</summary>
        private Vector3 _heldTarget;

        /// <summary>ドラッグに入った瞬間の、レイ上の点から掴んでいる対象へのオフセット。</summary>
        private Vector3 _grabOffset;

        /// <summary>起動時に配置した直後の <c>ModelAnchor</c> の位置・向き。<see cref="ResetPosition"/> の行き先。</summary>
        private Vector3 _initialAnchorPosition;
        private Quaternion _initialAnchorRotation;

        internal void Begin(
            XROrigin origin, VrmStage stage, XrWalk walk, XrSettingsBridge settings, XrScreenLink screens, XrWidgets widgets)
        {
            _origin = origin;
            _stage = stage;
            _walk = walk;
            _settings = settings;
            _screens = screens;
            _widgets = widgets;
            _cursor = new GameObject("Aim Cursor").AddComponent<XrCursorView>();
            _landingGuide = new GameObject("Landing Guide").AddComponent<XrLandingGuide>();
            _planeSlider = new GameObject("Plane Offset Slider").AddComponent<XrPlaneOffsetSlider>();
            _planeSlider.Begin(origin, stage, walk, this);
            var host = MascotSettingsHost.Instance;
            _planeOffsetCm = host != null ? host.Current.XrPlaneOffset : SettingsMapping.XrDefaultPlaneOffset;
            // ★ ここまで ModelAnchor を動かすものは無い（起動時の配置は XR Origin 側を動かすだけ）
            //   ので、いまの位置・向きがそのまま「起動時の位置」になる
            _initialAnchorPosition = stage.ModelAnchor.position;
            _initialAnchorRotation = stage.ModelAnchor.rotation;
            foreach (var hand in _hands) hand.Enable();
        }

        /// <summary>
        /// 「位置をリセット」。<c>ModelAnchor</c> を起動時と同じ位置・向きへ戻し、歩行範囲も
        /// 未配置・既定半径に戻す。つまんでいる最中なら、着地の判定はせずそのまま外す。置いたウィジェットは動かさない。
        /// </summary>
        public void ResetPosition()
        {
            if (_grabbedHand != null)
            {
                // ★ 掴んでいた対象に応じて外す。歩行範囲のハンドルを外し損ねると、
                //   「掴んでいる間は円を消さない」判定が真のまま残ってしまう。板は歩行に関わらない
                if (_grabbed == Grabbed.Board)
                {
                    _heldBoard?.EndDrag();
                    CancelDragAll();
                }
                else if (_grabbed == Grabbed.SettingsSlider) _settings?.EndDrag();
                else if (_grabbed == Grabbed.BoardBody) CancelBoardBody();
                else if (_grabbed == Grabbed.WalkHandle) _walk?.ReleaseHandle();
                else if (_grabbed == Grabbed.PlaneOffset) EndPlaneOffsetDrag();
                else if (_grabbed == Grabbed.WidgetHandle) _widgets.ReleaseHandle();
                else if (_grabbed == Grabbed.Model) _walk?.SetModelGrabbed(false);
                _grabbedHand = null;
            }

            _landingGuide?.Hide();
            _planeSlider?.Hide();
            var anchor = _stage.ModelAnchor;
            anchor.SetPositionAndRotation(_initialAnchorPosition, _initialAnchorRotation);
            // ★ 瞬間移動なので、揺れものが移動を慣性として拾わないよう戻す（Release と同じ理由）
            _stage.ResetSpringBones();
            _walk?.ResetArea();

            Debug.Log("[Mascot] XR grab: position reset");
        }

        /// <summary>
        /// 平面の高さの補正を変える。面に乗っているキャラは、変えた差だけその場で上下する。
        /// 保存はしない（設定への書き込みは呼び出し側）。
        /// </summary>
        public void SetPlaneOffset(float cm)
        {
            cm = Mathf.Clamp(cm, SettingsMapping.XrPlaneOffsetMin, SettingsMapping.XrPlaneOffsetMax);
            if (cm == _planeOffsetCm) return;

            var deltaMeters = (cm - _planeOffsetCm) * 0.01f;
            _planeOffsetCm = cm;
            _walk?.ShiftFloor(deltaMeters);
        }

        /// <summary>スライダーを離した（追跡が外れた・位置のリセットを含む）。いまの値を設定へ保存する。</summary>
        private void EndPlaneOffsetDrag()
        {
            _planeSlider?.EndHold();
            var host = MascotSettingsHost.Instance;
            if (host != null && host.Current.XrPlaneOffset != _planeOffsetCm)
            {
                host.Apply(host.Current.WithXrPlaneOffset(_planeOffsetCm));
            }

            Debug.Log($"[Mascot] XR grab: plane offset set to {SettingsMapping.FormatPlaneOffset(_planeOffsetCm)}");
        }

        private void ApplyPlaneOffset(Ray ray)
        {
            if (_planeSlider != null && _planeSlider.TryValueFromRay(ray, out var cm)) SetPlaneOffset(cm);
        }

        private void OnDestroy()
        {
            foreach (var hand in _hands) hand.Dispose();
            if (_cursor != null) Destroy(_cursor.gameObject);
            if (_landingGuide != null) Destroy(_landingGuide.gameObject);
            if (_planeSlider != null) Destroy(_planeSlider.gameObject);
        }

        /// <summary>
        /// 追跡されている手の aim レイ。<see cref="ChatterMascot.Xr.XrCursorGazeSource"/> が
        /// 「目で追う」の入力に使う——<b>入力の読み取りはここに一本化したまま</b>、新しく
        /// Input System のバインドを増やさない。
        ///
        /// ★ 優先順は <see cref="_hands"/> の doc 参照。どれも追跡されていなければ <c>false</c>。
        /// </summary>
        public bool TryGetAimRay(out Ray ray)
        {
            ray = default;
            if (_origin == null) return false;

            var hand = AimHand();
            if (hand == null) return false;

            ray = ReadAimRay(hand, _origin.CameraFloorOffsetObject.transform);
            return true;
        }

        /// <summary>
        /// 代表の手。最近触ったマウスが追跡されていればそれ、なければ追跡されている右手＞左手。
        /// 手のひらのボタンを出している間は、その手を最後にする（他に追跡されている手が無いときだけ選ぶ）。
        /// どれも追跡されていなければ null。マウスは、しばらく動かしも押しも回しもしていなければ
        /// 追跡されていないものとして扱う（→ <see cref="XrMouseActivity"/>）。
        /// </summary>
        private Hand AimHand()
        {
            if (Mouse.IsTracked.IsPressed() && !_mouseActivity.IsIdle(Time.unscaledTimeAsDouble)) return Mouse;

            // _hands[1] = 左手、_hands[2] = 右手
            var palm = _settings != null ? _settings.PalmMenuHand : -1;
            var palmIndex = palm < 0 ? -1 : palm + 1;
            for (var i = _hands.Length - 1; i > 0; i--)
            {
                if (i != palmIndex && _hands[i].IsTracked.IsPressed()) return _hands[i];
            }

            return palmIndex > 0 && _hands[palmIndex].IsTracked.IsPressed() ? _hands[palmIndex] : null;
        }

        /// <summary>マウス（<see cref="_hands"/> の先頭）。</summary>
        private Hand Mouse => _hands[0];

        /// <summary>
        /// マウスを動かした・押したかを <see cref="_mouseActivity"/> へ渡す。
        /// </summary>
        private void TrackMouseActivity(Transform offset)
        {
            var mouse = Mouse;
            var tracked = mouse.IsTracked.IsPressed();
            var world = tracked ? ReadAimRay(mouse, offset).direction : Vector3.zero;
            var head = Quaternion.Inverse(_origin.Camera.transform.rotation) * world;
            var pressing = mouse.Down || (tracked && mouse.Scroll.ReadValue<Vector2>() != Vector2.zero);
            _mouseActivity.Update(tracked, world, head, pressing, Time.unscaledTimeAsDouble);
        }

        private void Start()
        {
            if (Application.platform != RuntimePlatform.Android) return;

            _scenePermissionGranted = Permission.HasUserAuthorizedPermission(SceneUnderstandingCoarsePermission);

            // ★ 許可済みのものまで RequestUserPermissions に含めると、権限 Activity が一瞬起動して
            //   アプリが pause/resume する。未許可のものだけまとめて要求する。
            var missing = new List<string>(2);
            if (!Permission.HasUserAuthorizedPermission(HandTrackingPermission)) missing.Add(HandTrackingPermission);
            if (!_scenePermissionGranted) missing.Add(SceneUnderstandingCoarsePermission);
            if (missing.Count == 0) return;

            var callbacks = new PermissionCallbacks();
            callbacks.PermissionGranted += OnPermissionGranted;
            callbacks.PermissionDenied += OnPermissionDenied;
            Permission.RequestUserPermissions(missing.ToArray(), callbacks);
        }

        // ★ コールバックがどのスレッドで来るか保証が無いので、フラグを立てるだけにする。
        //   ARPlaneManager の生成は Update から行う。手の入力は、権限が無ければ値が来ないだけ
        //   なので、許可を待って何かを始める必要は無い。
        private void OnPermissionGranted(string permission)
        {
            if (permission == SceneUnderstandingCoarsePermission) _scenePermissionGranted = true;
        }

        private void OnPermissionDenied(string permission)
        {
            Debug.LogWarning($"[Mascot] XR grab: {permission} was denied");
        }

        // ★ 設定アプリで後から許可されることがある。戻ってきたら読み直し、次の Update で平面検知を始める
        private void OnApplicationFocus(bool hasFocus)
        {
            if (!hasFocus || _scenePermissionGranted || Application.platform != RuntimePlatform.Android) return;
            _scenePermissionGranted = Permission.HasUserAuthorizedPermission(SceneUnderstandingCoarsePermission);
        }

        private void Update()
        {
            EnsurePlaneManager();

            if (_origin == null || _stage == null || _stage.Model == null)
            {
                if (_cursor != null) _cursor.Hide();
                if (_landingGuide != null) _landingGuide.Hide();
                return;
            }

            // ★ 優先順は _hands の doc 参照。先勝ちのホバー（XrSettingsBridge.UpdateHover）が
            //   同じ順になるよう、代表から回し、残りは右手＞左手＞マウスの順に回す
            var offset = _origin.CameraFloorOffsetObject.transform;
            var representative = AimHand();
            if (representative != null) UpdateHand(representative, offset);
            for (var i = _hands.Length - 1; i >= 0; i--)
            {
                if (_hands[i] != representative) UpdateHand(_hands[i], offset);
            }

            TrackMouseActivity(offset);
            UpdateCursor(offset);
        }

        /// <summary>
        /// 代表の手のレイが指す先にカーソルを出す。位置と「つかめるか」は、つまみが作用する対象を決める
        /// <see cref="Pick"/> と同じ結果から取る——表示と実際の挙動がずれないように。
        /// </summary>
        private void UpdateCursor(Transform offset)
        {
            if (_cursor == null) return;

            // ★ 掴んでいる間は、掴んでいる入力に追従する。代表が入れ替わってもカーソルが別の手へ飛ばない
            var hand = _grabbedHand ?? AimHand();
            if (hand == null || !hand.IsTracked.IsPressed())
            {
                _cursor.Hide();
                if (_grabbedHand == null) LeaveBoard();
                return;
            }

            var ray = ReadAimRay(hand, offset);
            var aim = Pick(ray);
            if (_grabbedHand == null && _settings != null)
            {
                _settings.HoverInvoker(aim.Target == AimTarget.Settings ? aim.SettingsTarget : XrSettingsBridge.Target.None);
            }
            if (aim.Target == AimTarget.PlaneOffset) _planeSlider.Extend();
            if (_grabbedHand == null) UpdateBoardHover(hand, ray, aim);
            // ★ 構えた間だけ見た目を変える（右クリックかドラッグに入れる合図）
            var armed = _grabbedHand != null && _grabbed == Grabbed.BoardBody && _boardPinch.Armed;

            // ★ 板の光とハンドルは、カーソルが板を指している間と掴んでいる間だけ。手ごとではなく
            //   カーソルのレイで、1 フレーム 1 回だけ呼ぶ
            var holdingBoard = _grabbedHand != null && _grabbed == Grabbed.Board;
            // ★ スライダーを動かしている間は、レイがパネルの外の板やキャラに当たっても、それを掴めるようには見せない
            var holdingSlider = _grabbedHand != null && (_grabbed == Grabbed.SettingsSlider || _grabbed == Grabbed.PlaneOffset);
            var hoverBoard = holdingBoard ? _heldBoard : !holdingSlider && aim.Target == AimTarget.Board ? aim.Board : null;
            if (hoverBoard != null) hoverBoard.Hover(ray);

            var camera = _origin.Camera.transform.position;
            if (aim.Target == AimTarget.None)
            {
                // ★ 何にも当たっていなくても、指している向きは見せる。奥行きはキャラに揃える
                //   （→ XrCursorGazeSource.PointNearModel）
                _cursor.Show(XrCursorGazeSource.PointNearModel(ray, _stage), camera,
                    XrCursorView.Look.Miss, hand.Down);
                return;
            }

            // ツールバーのボタンは押すだけで掴まない。「整列」だけは、つまんだまま全部の板を動かせる
            var grabbable = !holdingSlider &&
                            ((aim.Target == AimTarget.Board && aim.BoardPart != BoardPart.Body &&
                              (!XrToolbarRules.IsToolbar(aim.BoardPart) || aim.BoardPart == BoardPart.ToolbarArrange)) ||
                             aim.Target == AimTarget.WalkHandle ||
                             aim.Target == AimTarget.PlaneOffset ||
                             aim.Target == AimTarget.Widget ||
                             aim.Target == AimTarget.WidgetHandle ||
                             (aim.Target == AimTarget.Model && !aim.WalksInstead));
            // ★ 板の中身で Mac を操作している間は、円ではなく先端が指す先に来る矢印を出す（映像の Mac のカーソルは
            //   消えているので、指す先は矢印だけが示す）。
            //   Mac が操作を受け付けているかは分からないので見ない。板やスライダーを動かしている間は円
            var operatingMac = !holdingSlider &&
                               aim.Target == AimTarget.Board && aim.BoardPart == BoardPart.Body &&
                               (_grabbedHand == null || (_grabbed == Grabbed.BoardBody && aim.Board == _heldBoard)) && MayControlScreen(hand);
            if (operatingMac)
            {
                aim.Board.TryGetPose(out _, out var boardRotation);
                _cursor.ShowArrow(aim.Point, camera, boardRotation, armed, hand.Down);
                return;
            }
            var look = grabbable ? XrCursorView.Look.Grab : XrCursorView.Look.Point;
            _cursor.Show(aim.Point, camera, look, hand.Down);
        }

        /// <summary>
        /// カーソルが中身を指している間、位置が変わったときだけポインタを送る（1 フレーム 1 回）。
        /// 指さなくなったら離れたを 1 回送る。つまみ・ボタンを押している間は <see cref="UpdateBoardBody"/> が送る。
        /// </summary>
        private void UpdateBoardHover(Hand hand, Ray ray, AimHit aim)
        {
            if (_screens == null) return;
            if (aim.Target != AimTarget.Board || aim.BoardPart != BoardPart.Body || !MayControlScreen(hand) ||
                !aim.Board.TryPointUv(ray, out var uv))
            {
                LeaveBoard();
                return;
            }

            // 指す板が替わったら、前の板には離れたを送る
            if (_boardPointing && _pointerBoard != aim.Board) LeaveBoard();
            if (!_boardPointing || uv != _lastPointerUv) SendBoard(aim.Board, BoardPointerEvent.Pointer(uv, 0));
            ForwardWheel(aim.Board, hand, uv);
        }

        /// <summary>設定で手での操作を切っていても、マウスは Mac を操作できる。</summary>
        private bool MayControlScreen(Hand hand)
        {
            if (hand == Mouse) return true;
            var host = MascotSettingsHost.Instance;
            return host == null || host.Current.XrHandControl;
        }

        private void SendBoard(XrScreenBoard board, BoardPointerEvent e)
        {
            if (board == null) return;
            // ★ ポインタの状態は 1 つなので、別の板へ送る前に前の板を離す
            if (_boardPointing && _pointerBoard != board) LeaveBoard();
            if (e.Kind == BoardPointerEvent.Type.Scroll)
            {
                board.SendScroll(e.Uv, e.Delta);
            }
            else
            {
                board.SendPointer(e.Uv, e.Buttons);
                _lastPointerUv = e.Uv;
            }

            _boardPointing = true;
            _pointerBoard = board;
        }

        private void FlushBoardEvents(XrScreenBoard board)
        {
            foreach (var e in _boardEvents) SendBoard(board, e);
            _boardEvents.Clear();
        }

        private void LeaveBoard()
        {
            if (!_boardPointing) return;
            _boardPointing = false;
            var board = _pointerBoard;
            _pointerBoard = null;
            if (board != null) board.SendLeave();
        }

        /// <summary>マウスのホイールを、位置 <paramref name="uv"/> でのスクロールとして送る。</summary>
        private void ForwardWheel(XrScreenBoard board, Hand hand, Vector2 uv)
        {
            if (hand.Scroll == null || board == null) return;
            var notches = hand.Scroll.ReadValue<Vector2>();
            if (notches != Vector2.zero) board.SendWheel(uv, notches);
        }

        private void EnsurePlaneManager()
        {
            if (!_scenePermissionGranted || _planeManager != null || _origin == null) return;

            // ★ ARPlaneManager は RequireComponent(XROrigin) なので、必ず XR Origin の
            //   GameObject に付ける（別の GO に付けると XROrigin が勝手に生える）
            _planeManager = _origin.gameObject.AddComponent<ARPlaneManager>();
            _planeManager.requestedDetectionMode = PlaneDetectionMode.Horizontal;
            Debug.Log("[Mascot] XR grab: plane detection started");
        }

        private void UpdateHand(Hand hand, Transform offset)
        {
            if (!hand.IsTracked.IsPressed())
            {
                if (_grabbedHand == hand && Time.unscaledTime - hand.LastTrackedAt > TrackingGraceSeconds)
                {
                    Release(trackingLost: true);
                }

                // ★ 追跡が外れている間のつまみは分からないので、戻ったときのつまみを入りとして
                //   扱う。掴んでいる手は猶予の間だけ状態を保つ（抜けの閾値のまま戻れるように）。
                if (_grabbedHand != hand)
                {
                    hand.Pinching = false;
                    hand.Secondary = false;
                }
                return;
            }

            hand.LastTrackedAt = Time.unscaledTime;

            // ★ つまんでいなくても毎フレーム渡す。設定パネルが開いていればホバーの表示に、
            //   閉じていれば歯車を出し続けるかの判定に使う（追跡されている手だけ）
            var aim = ReadAimRay(hand, offset);
            // ★ マウスは、代表の入力のときだけホバーとクリックを効かせる。代表でない（手が追跡されている、
            //   または触っていない）マウスのレイは、カーソルも出ない —— 見えない入力で押させない。
            //   触っていないマウスへの最初のタップは、カーソルを戻すだけで何も押さない（次のタップから効く）。
            //   すでに掴んでいるマウスのドラッグと離しは、代表でなくなっても続ける。
            var inactiveMouse = hand == Mouse && AimHand() != hand;
            if (!inactiveMouse && _settings != null) _settings.UpdateHover(aim);

            var wasDown = hand.Down;
            hand.Pinching = XrGrabRules.IsPinching(hand.Pinching, hand.PinchValue.ReadValue<float>());
            hand.Secondary = hand.SecondaryClick != null && hand.SecondaryClick.IsPressed();

            if (_grabbedHand == null)
            {
                // ★ つまみ（マウスはどれかのボタン）に「入った瞬間」だけを契機にする。つまんだままレイを動かして
                //   キャラに当てても掴まない（意図しない掴みを防ぐ）。
                if (!wasDown && hand.Down && !inactiveMouse) TryGrab(hand, aim);
                return;
            }

            if (_grabbedHand != hand) return;

            // ★ 右ボタンだけで掴みは始まらない（中身の外では何もしない）。中身以外の掴みは左ボタン（つまみ）で続く
            var down = _grabbed == Grabbed.BoardBody ? hand.Down : hand.Pinching;
            if (down) UpdateHeld(aim);
            else Release();
        }

        /// <summary>
        /// <see cref="Pick"/> が返す対象。<see cref="WalkTo"/> は歩行範囲の中の床（つまむと歩き出す）、
        /// <see cref="Plane"/> は歩き出さない検知済みの平面、<see cref="None"/> は何も無い。
        /// </summary>
        private enum AimTarget
        {
            None,
            Settings,
            WalkHandle,
            PlaneOffset,
            Board,
            Model,
            Widget,
            WidgetHandle,
            WalkTo,
            Plane,
        }

        /// <summary><see cref="Pick"/> の結果。つまみが作用する対象と、カーソルを描く点。</summary>
        private struct AimHit
        {
            public AimTarget Target;

            /// <summary>レイが指している点（ワールド）。</summary>
            public Vector3 Point;

            public XrSettingsBridge.Target SettingsTarget;
            public BoardPart BoardPart;

            /// <summary>当たった板。<see cref="AimTarget.Board"/> のとき。</summary>
            public XrScreenBoard Board;

            /// <summary>モデルかウィジェットに当たった所。</summary>
            public RaycastHit BodyHit;

            /// <summary>当たったウィジェット。<see cref="AimTarget.Widget"/> のとき。</summary>
            public XrWidget Widget;

            /// <summary>モデルの足元を指していて、掴まずに行き先の指示として扱う。</summary>
            public bool WalksInstead;
        }

        /// <summary>
        /// aim レイが何を指しているか（副作用なし）。<see cref="TryGrab"/> が作用する対象とカーソルの
        /// 位置は、どちらもこの結果から決める。
        ///
        /// ★ 板の中身は深度を書くので、奥の歯車・ハンドル・キャラクターは隠れて見えない。見えないものにつまみを吸わせない。
        ///   角も中身と同じに扱う（指せば L 字が出る）。外周の帯（角以外）は普段は見えない当たり判定なので
        ///   奥を隠さず、キャラクターに譲る（床の行き先の指示よりは先）。
        /// ★ 補正の縦スライダーは、歩行範囲のハンドルの次・キャラクターより前に見る（出ている間だけ）。
        /// ★ 設定パネル・歯車を先に見る。当たっていればそちらを押して、キャラ・歩行範囲の掴みには進まない。
        /// ★ ウィジェットは、キャラクターより手前のときだけキャラクターに勝つ。板の外周の帯はキャラクターと同じく譲る。
        ///   回す円のハンドルは、歩行範囲のハンドルと同じくキャラクターより前に見る（出ている間だけ）。
        /// ★ 板の中身・角とキャラクターは手前の方を見る。板の中身へのつまみは Mac の操作になり、
        ///   板に当たったら「行き先の指示」には進まない。
        /// ★ どれにも当たらなくても、歩行範囲の中の床を指していれば <see cref="AimTarget.WalkTo"/>
        ///   （行き先の指示）。それも無ければ、検知した平面か、何も無い。
        /// </summary>
        private AimHit Pick(Ray ray)
        {
            var aim = new AimHit();

            // ★ 板が複数あれば、手前のものを 1 枚だけ見る（→ XrBoardPick）
            XrScreenBoard board = null;
            BoardHit boardHit = default;
            var transientHit = false;
            // ★ 見えている範囲は、選んだ板ではなく全部の板で決める。手前の板の帯を選んでも、
            //   奥の板の中身がその先を隠している
            var visibleReach = float.PositiveInfinity;
            if (_screens != null)
            {
                var viewer = _origin.Camera.transform.position;
                foreach (var candidate in _screens.Boards)
                {
                    var hitOnBoard = candidate.Pick(ray);
                    // ★ 外周の帯は普段は見えない当たり判定なので、奥のものを隠さない
                    if (XrBoardPick.HidesBehind(hitOnBoard.Part)) visibleReach = Mathf.Min(visibleReach, hitOnBoard.Distance);
                    // ★ 一時的な板は距離に関わらずほかの板より手前に描かれるので、当たればほかの板より先に取る
                    var hitsTransient = candidate.IsTransient && hitOnBoard.Part != BoardPart.None;
                    if (!hitsTransient && (transientHit || !XrBoardPick.IsFront(viewer, hitOnBoard, boardHit))) continue;
                    board = candidate;
                    boardHit = hitOnBoard;
                    transientHit = hitsTransient;
                }
            }

            if (_settings != null)
            {
                var settingsTarget = _settings.Pick(ray, visibleReach, out var settingsPoint);
                if (settingsTarget != XrSettingsBridge.Target.None)
                {
                    aim.Target = AimTarget.Settings;
                    aim.SettingsTarget = settingsTarget;
                    aim.Point = settingsPoint;
                    return aim;
                }
            }

            if (_walk != null && _walk.HitsHandle(ray, visibleReach, out var handlePoint))
            {
                aim.Target = AimTarget.WalkHandle;
                aim.Point = handlePoint;
                return aim;
            }

            if (_planeSlider != null && _planeSlider.Hits(ray, visibleReach, out var sliderPoint))
            {
                aim.Target = AimTarget.PlaneOffset;
                aim.Point = sliderPoint;
                return aim;
            }

            if (_widgets != null && _widgets.HitsHandle(ray, visibleReach, out var widgetHandlePoint))
            {
                aim.Target = AimTarget.WidgetHandle;
                aim.Point = widgetHandlePoint;
                return aim;
            }

            var collider = SyncedModelCollider();
            RaycastHit hit = default;
            var modelHit = collider != null && collider.Raycast(ray, out hit, visibleReach);

            if (_widgets != null && _widgets.Pick(ray, modelHit ? hit.distance : visibleReach, out var widgetHit, out var widget))
            {
                aim.Target = AimTarget.Widget;
                aim.Widget = widget;
                aim.BodyHit = widgetHit;
                aim.Point = widgetHit.point;
                return aim;
            }

            // 板に隠れていないキャラに当たっていれば譲る（帯は手前にあっても譲る）。当たっていなければ床の行き先の指示より先に取る
            if (boardHit.Part != BoardPart.None && !modelHit)
            {
                aim.Target = AimTarget.Board;
                aim.BoardPart = boardHit.Part;
                aim.Board = board;
                // ★ 手前に描かれた板でも、指している所では奥の板の方が近いことがある。カーソルがその深度に隠れないよう、
                //   近い方の面に出す
                aim.Point = ray.GetPoint(Mathf.Min(boardHit.Distance, visibleReach));
                return aim;
            }

            if (modelHit)
            {
                aim.Target = AimTarget.Model;
                aim.BodyHit = hit;
                aim.Point = hit.point;

                // ★ 足元に当たったつまみは、歩ける範囲の中なら行き先の指示を優先する。当たり判定は
                //   足先まで包むので、そのままだと足元の近くを指しても体を掴んで置き直しになる
                aim.WalksInstead =
                    hit.point.y < _stage.ModelAnchor.position.y + collider.bounds.size.y * FeetHeightFraction &&
                    _walk != null && _walk.WouldWalkTo(ray, out _);
                return aim;
            }

            // ★ 歩ける行き先は検知した平面より先に見る。TryGrab は歩行の判定に床の無限平面を使うので、
            //   平面に当たらなくても歩き出す —— カーソルが「何も無い」を示したまま歩かせない
            if (_walk != null && _walk.WouldWalkTo(ray, out var floorPoint))
            {
                aim.Target = AimTarget.WalkTo;
                aim.Point = floorPoint;
                return aim;
            }

            if (TryRaycastHorizontalPlane(ray, XrGrabRules.MaxHeldDistance, out var planePoint))
            {
                aim.Target = AimTarget.Plane;
                aim.Point = planePoint;
            }

            return aim;
        }

        private void TryGrab(Hand hand, Ray ray)
        {
            var aim = Pick(ray);

            // ★ マウスの右ボタンは、板の中身でだけ意味を持つ
            if (!hand.Pinching && !(aim.Target == AimTarget.Board && aim.BoardPart == BoardPart.Body)) return;

            switch (aim.Target)
            {
                case AimTarget.Settings:
                    // ★ スライダーは掴み続けて値を動かす。ほかの行は押すだけ
                    if (_settings.Press(aim.SettingsTarget, ray))
                    {
                        _grabbedHand = hand;
                        _grabbed = Grabbed.SettingsSlider;
                    }
                    return;

                case AimTarget.WalkHandle:
                    _walk.GrabHandle();
                    _grabbedHand = hand;
                    _grabbed = Grabbed.WalkHandle;
                    Debug.Log($"[Mascot] XR grab: grabbed the walk area handle hand={hand.Name}");
                    return;

                case AimTarget.PlaneOffset:
                    _planeSlider.BeginHold();
                    _grabbedHand = hand;
                    _grabbed = Grabbed.PlaneOffset;
                    // ★ 溝のどこをつまんでも、その段へ飛ぶ
                    ApplyPlaneOffset(ray);
                    Debug.Log($"[Mascot] XR grab: grabbed the plane offset slider hand={hand.Name}");
                    return;

                case AimTarget.Board:
                    // ツールバーのボタンは、設定のボタンと同じく入った瞬間に押すだけで、掴まない。
                    // 「整列」は全部の板のドラッグを兼ねるので、動かさずに離したときに押す
                    if (XrToolbarRules.IsToolbar(aim.BoardPart) && aim.BoardPart != BoardPart.ToolbarArrange)
                    {
                        PressToolbar(aim.Board, aim.BoardPart);
                        return;
                    }

                    // 中身へのつまみは Mac の操作になる。奥のキャラや床の歩行へは進めない
                    if (aim.BoardPart == BoardPart.Body)
                    {
                        if (!MayControlScreen(hand)) return;
                        BeginBoardBody(hand, ray, aim.Board);
                        return;
                    }
                    // ツールバーは、キーの送り先を変えない
                    if (aim.BoardPart != BoardPart.ToolbarArrange) aim.Board.Operate();
                    _heldBoard = aim.Board;
                    _grabbedHand = hand;
                    _grabbed = Grabbed.Board;
                    _grabbedBoardPart = aim.BoardPart;
                    _depthOffset = 0f;
                    _dragging = false;
                    _grabbedAt = Time.unscaledTime;
                    Debug.Log($"[Mascot] XR grab: grabbed the screen board part={aim.BoardPart} hand={hand.Name}");
                    return;

                case AimTarget.WidgetHandle:
                    _widgets.GrabHandle(ray);
                    _grabbedHand = hand;
                    _grabbed = Grabbed.WidgetHandle;
                    Debug.Log($"[Mascot] XR grab: grabbed the widget handle hand={hand.Name}");
                    return;

                case AimTarget.Model:
                case AimTarget.Widget:
                    break;

                default:
                    // ★ ハンドルにも板にもキャラクターにも当たらないつまみは、歩行範囲の中を指した「行き先の指示」。
                    //   円を出すのは検知した平面を指したときだけ。床の無限平面はわずかに下向きの
                    //   レイもほとんど「範囲外」にするので、判定にだけ使い円は出さない。
                    if (_walk != null && _walk.TryWalkTo(ray) == WalkToResult.OutOfRange && aim.Target == AimTarget.Plane)
                    {
                        _walk.ShowAreaBriefly();
                    }

                    return;
            }

            if (aim.WalksInstead && _walk.TryWalkTo(ray) == WalkToResult.Started) return;

            _grabbedHand = hand;
            _grabbed = aim.Target == AimTarget.Widget ? Grabbed.Widget : Grabbed.Model;
            _heldWidget = aim.Widget;
            _heldDistance = aim.BodyHit.distance;
            _depthOffset = 0f;
            _heldTarget = HeldTransform.position;
            _dragging = false;
            _grabbedAt = Time.unscaledTime;
            if (_grabbed == Grabbed.Model && _settings != null) _settings.ShowGearForAWhile();
            Debug.Log($"[Mascot] XR grab: grabbed {(_grabbed == Grabbed.Widget ? _heldWidget.Spec.Id : "the model")} hand={hand.Name}");
        }

        /// <summary>掴んで運んでいる対象。<see cref="Grabbed.Model"/> と <see cref="Grabbed.Widget"/> のとき。</summary>
        private Transform HeldTransform => _grabbed == Grabbed.Widget ? _heldWidget.transform : _stage.ModelAnchor;

        /// <summary>
        /// 掴んでいるものを <paramref name="feet"/> から離したときに降りる高さ。頭に乗せられるものは、
        /// 平面より先に頭を見る —— 頭の近くにある平面に取られないように。
        /// </summary>
        private bool TryFindHeldLanding(Vector3 feet, float previousFeetY, out float groundY, out bool onHead)
        {
            groundY = 0f;
            onHead = _grabbed == Grabbed.Widget && _widgets.TryHeadLanding(_heldWidget, feet, out groundY);
            if (onHead) return true;
            var collider = SyncedHeldCollider();
            return collider != null &&
                   TryFindLanding(feet, collider.bounds.max.y - HeldTransform.position.y, previousFeetY, out groundY);
        }

        /// <summary><see cref="HeldTransform"/> の当たり判定（→ <see cref="SyncedModelCollider"/>）。</summary>
        private Collider SyncedHeldCollider()
        {
            if (_grabbed != Grabbed.Widget) return SyncedModelCollider();
            Physics.SyncTransforms();
            return _heldWidget.Collider;
        }

        private void PressToolbar(XrScreenBoard board, BoardPart part)
        {
            if (part == BoardPart.ToolbarApps) _settings?.OpenSharePanel();
            else if (part == BoardPart.ToolbarArrange) _screens?.BringToCenter(board);
            else _screens?.StopShare(board.Stream);
            Debug.Log($"[Mascot] XR grab: pressed the screen toolbar button={part} stream={board.Stream}");
        }

        /// <summary>
        /// キャラクターの当たり判定を取り直す。
        ///
        /// ★ 直前のフレームでキャラを動かしていると、Raycast / bounds がそれを見ない
        ///   （autoSyncTransforms はオフ）。
        /// </summary>
        private Collider SyncedModelCollider()
        {
            Physics.SyncTransforms();
            return _stage.Model.GetComponentInChildren<Collider>();
        }

        private void UpdateHeld(Ray ray)
        {
            if (_grabbed == Grabbed.Widget && _heldWidget == null)
            {
                // 掴んでいる間にしまわれた
                Release();
                return;
            }

            if (_grabbed == Grabbed.WalkHandle)
            {
                _walk.DragHandle(ray);
                return;
            }

            if (_grabbed == Grabbed.WidgetHandle)
            {
                _widgets.DragHandle(ray);
                return;
            }

            if (_grabbed == Grabbed.PlaneOffset)
            {
                ApplyPlaneOffset(ray);
                return;
            }

            if (_grabbed == Grabbed.SettingsSlider)
            {
                _settings.Drag(ray);
                return;
            }

            if (_grabbed == Grabbed.BoardBody)
            {
                UpdateBoardBody(ray);
                return;
            }

            if (_grabbed == Grabbed.Board)
            {
                if (_heldBoard == null || !_heldBoard.Shown)
                {
                    // 共有が止まって板が消えた。掴み続けても動かすものが無い
                    CancelDragAll();
                    _grabbedHand = null;
                    _dragging = false;
                    return;
                }
                if (!_dragging)
                {
                    if (Time.unscaledTime - _grabbedAt < TapMaxSeconds) return;
                    _dragging = true;
                    BeginDepth(ray);
                    if (_grabbedBoardPart == BoardPart.ToolbarArrange) _screens.BeginDragAll();
                    else _heldBoard.BeginDrag(_grabbedBoardPart);
                }
                if (_grabbedBoardPart == BoardPart.ToolbarArrange)
                {
                    _screens.DragAll(_heldBoard, ray, UpdateDepth(ray));
                    return;
                }
                // ★ 奥行きはフチで動かすときだけ。角と辺の拡縮には使わない
                _heldBoard.Drag(ray, _grabbedBoardPart == BoardPart.Edge ? UpdateDepth(ray) : 0f);
                return;
            }

            // ★ ドラッグと決まるまで歩行を止めない。SetModelGrabbed を呼ぶと、歩いている最中なら
            //   向き直りへ倒れて向きが変わる —— タップが位置・向き・歩行に触らないようにする。
            //   つまんだ瞬間の狙いのずれと、タップの間に歩いたぶんをドラッグへ持ち込まないよう、
            //   オフセットはドラッグに入ったいまのレイで取り直す。
            if (!_dragging)
            {
                if (Time.unscaledTime - _grabbedAt < TapMaxSeconds) return;
                _dragging = true;
                BeginDepth(ray);
                if (_grabbed == Grabbed.Model)
                {
                    _walk?.SetModelGrabbed(true);
                    _planeSlider?.Hide();
                }
                else
                {
                    _widgets.HideRing();
                    _widgets.StopRiding(_heldWidget);
                }
                _grabOffset = HeldTransform.position - ray.GetPoint(_heldDistance);
            }

            // ★ 手の前後の動きで決めた奥行きの点（マウスは奥行きの入力が無いので掴んだ距離）に浮かせて
            //   運ぶ。指した面へは吸わせず、面へ降りるのは離したとき。
            var held = HeldTransform;
            var distance = XrGrabRules.HeldDistance(_heldDistance, UpdateDepth(ray));
            var previousY = _heldTarget.y;
            _heldTarget = ray.GetPoint(distance) + _grabOffset;

            // ★ 離したときに降りる面は行き先の xz で探す（離すと行き先へ置くため）。面より下へ潜った
            //   行き先は面の高さまで持ち上げ、案内も行き先に引く。
            // ★ 面が無い間は高さを縛らない。ランタイムが面を全部見失うことがあり、仮の床で縛ると、
            //   それより低い机へ下ろせなくなる。
            if (TryFindHeldLanding(_heldTarget, previousY, out var groundY, out _))
            {
                if (_heldTarget.y < groundY) _heldTarget.y = groundY;
                _landingGuide?.Show(_heldTarget, groundY, _origin.Camera.transform.position);
            }
            else
            {
                _landingGuide?.Hide();
            }

            // ★ 目標は面の持ち上げや手の跳びで跳ぶので、寄せて追う
            held.position = Vector3.Lerp(held.position, _heldTarget,
                1f - Mathf.Exp(-HeldFollowRate * Time.unscaledDeltaTime));
        }

        /// <summary>手の前後の基準を、ドラッグに入ったいまの手の位置に取る。</summary>
        /// <remarks>★ つまんだ瞬間には取らない。つまんだ瞬間は aim が跳ぶことがある。</remarks>
        private void BeginDepth(Ray ray)
        {
            _reachAtDrag = _reach = XrGrabRules.Reach(_origin.Camera.transform.position, ray.origin);
            _depthOffset = 0f;
            Debug.Log($"[Mascot] XR grab: drag started hand={_grabbedHand.Name} reach={_reach:F2}");
        }

        /// <summary>手の前後の動きから、奥行きの変化量（m）を求める。マウスは 0。</summary>
        private float UpdateDepth(Ray ray)
        {
            if (_grabbedHand == Mouse) return 0f;

            var reach = XrGrabRules.Reach(_origin.Camera.transform.position, ray.origin);
            _reach = Mathf.Lerp(_reach, reach, 1f - Mathf.Exp(-ReachFollowRate * Time.unscaledDeltaTime));
            _depthOffset = XrGrabRules.DepthOffset(_reachAtDrag, _reach);
            return _depthOffset;
        }

        private void BeginBoardBody(Hand hand, Ray ray, XrScreenBoard board)
        {
            if (!board.TryPointUv(ray, out _boardUv)) return;

            board.Operate();
            board.HoldBody();
            _heldBoard = board;
            _grabbedHand = hand;
            _grabbed = Grabbed.BoardBody;
            if (hand == Mouse)
            {
                _boardButtons = hand.Buttons;
                SendBoard(board, BoardPointerEvent.Pointer(_boardUv, _boardButtons));
            }
            else
            {
                // ★ ホバーしていなかった手でつまんでも、まず「指している」状態から始める（Mac が映像のカーソルを消す）
                SendBoard(board, BoardPointerEvent.Pointer(_boardUv, 0));
                _boardPinch.Begin(_boardUv, ray.direction, Time.unscaledTime);
            }

            Debug.Log($"[Mascot] XR grab: started a screen operation hand={hand.Name}");
        }

        /// <summary>まとめて動かしている途中でつまみが外れた。残すと、板を足しても並べ直さなくなる。</summary>
        private void CancelDragAll()
        {
            if (_dragging && _grabbedBoardPart == BoardPart.ToolbarArrange) _screens?.EndDragAll();
        }

        private void UpdateBoardBody(Ray ray)
        {
            var hand = _grabbedHand;
            var board = _heldBoard;
            if (board == null || !board.Shown)
            {
                // 共有が止まって板が消えた。送る先が無い
                CancelBoardBody(hand);
                _grabbedHand = null;
                return;
            }

            board.HoldBody();
            // ★ 板の平面と交わらないフレームは最後の位置を保つ
            if (board.TryPointUv(ray, out var uv)) _boardUv = uv;

            if (hand == Mouse)
            {
                var buttons = hand.Buttons;
                if (buttons != _boardButtons || _boardUv != _lastPointerUv)
                {
                    SendBoard(board, BoardPointerEvent.Pointer(_boardUv, buttons));
                    _boardButtons = buttons;
                }

                ForwardWheel(board, hand, _boardUv);
                return;
            }

            _boardPinch.Step(_boardUv, ray.direction, true, Time.unscaledTime, _boardEvents);
            FlushBoardEvents(board);
        }

        private void EndBoardBody(Hand hand)
        {
            if (hand == Mouse) SendBoard(_heldBoard, BoardPointerEvent.Pointer(_boardUv, 0));
            else _boardPinch.Step(_boardUv, Vector3.zero, false, Time.unscaledTime, _boardEvents);
            FlushBoardEvents(_heldBoard);
            Debug.Log($"[Mascot] XR grab: ended the screen operation hand={hand.Name}");
        }

        /// <summary>クリックにせず、押している最中のボタンだけ離す。</summary>
        private void CancelBoardBody(Hand hand = null)
        {
            hand ??= _grabbedHand;
            if (hand == Mouse) SendBoard(_heldBoard, BoardPointerEvent.Pointer(_boardUv, 0));
            else _boardPinch.Cancel(_boardUv, _boardEvents);
            FlushBoardEvents(_heldBoard);
        }

        private static Ray ReadAimRay(Hand hand, Transform offset)
        {
            var position = offset.TransformPoint(hand.PointerPosition.ReadValue<Vector3>());
            var rotation = hand.PointerRotation.ReadValue<Quaternion>();
            return new Ray(position, offset.TransformDirection(rotation * Vector3.forward));
        }

        private void Release(bool trackingLost = false)
        {
            var releasedHand = _grabbedHand;
            _grabbedHand = null;
            _landingGuide?.Hide();

            if (_grabbed == Grabbed.BoardBody)
            {
                // ★ 追跡が外れたつまみはクリックにしない
                if (trackingLost) CancelBoardBody(releasedHand);
                else EndBoardBody(releasedHand);
                return;
            }

            if (_grabbed == Grabbed.SettingsSlider)
            {
                _settings?.EndDrag();
                return;
            }

            if (_grabbed == Grabbed.PlaneOffset)
            {
                EndPlaneOffsetDrag();
                return;
            }

            if (_grabbed == Grabbed.WalkHandle)
            {
                _walk?.ReleaseHandle();
                Debug.Log("[Mascot] XR grab: released the walk area handle");
                return;
            }

            if (_grabbed == Grabbed.WidgetHandle)
            {
                _widgets.ReleaseHandle();
                Debug.Log("[Mascot] XR grab: released the widget handle");
                return;
            }

            if (_grabbed == Grabbed.Board)
            {
                if (_grabbedBoardPart == BoardPart.ToolbarArrange)
                {
                    var pressed = !_dragging || _screens.EndDragAll();
                    // ★ 追跡が外れたつまみは、押したことにしない
                    if (pressed && !trackingLost) PressToolbar(_heldBoard, _grabbedBoardPart);
                }
                else
                {
                    _heldBoard?.EndDrag();
                }
                _dragging = false;
                Debug.Log($"[Mascot] XR grab: released the screen board depth={_depthOffset.ToString("+0.00;-0.00;+0.00")}");
                return;
            }

            var isWidget = _grabbed == Grabbed.Widget;
            // 掴んでいる間にしまわれた
            if (isWidget && _heldWidget == null) return;

            if (!_dragging)
            {
                if (isWidget)
                {
                    _widgets.ShowRing(_heldWidget);
                    return;
                }

                // ★ タップ。歯車と歩行範囲を出すだけで、位置・向き・歩行範囲の中心は変えない
                _walk?.ShowArea();
                _planeSlider?.ShowForAWhile();
                if (_settings != null) _settings.ShowGearForAWhile();
                Debug.Log("[Mascot] XR grab: tapped");
                return;
            }

            if (!isWidget) _walk?.SetModelGrabbed(false);

            // ★ 寄せている途中で離したら、追いつき先に置く。指した所に着かせるため
            var anchor = HeldTransform;
            anchor.position = _heldTarget;
            var landed = "none";
            float? groundY = null;
            var lands = TryFindHeldLanding(anchor.position, anchor.position.y, out var foundGroundY, out var onHead);
            if (onHead)
            {
                _widgets.Ride(_heldWidget);
                Debug.Log($"[Mascot] XR grab: released {_heldWidget.Spec.Id} on the head");
                return;
            }
            if (lands)
            {
                groundY = foundGroundY;
                anchor.position = new Vector3(anchor.position.x, foundGroundY, anchor.position.z);
                landed = foundGroundY.ToString("F3");
            }

            // ★ 手で回せるものは、決めた向きを運んでも保つ
            var yaw = 0f;
            var faced = !(isWidget && _heldWidget.CanTurn) &&
                        XrGrabRules.TryYawToFace(anchor.position, _origin.Camera.transform.position, out yaw);
            if (faced) anchor.rotation = Quaternion.Euler(0f, yaw, 0f);

            if (isWidget)
            {
                _widgets.ShowRing(_heldWidget);
                Debug.Log($"[Mascot] XR grab: released {_heldWidget.Spec.Id} plane={landed}");
                return;
            }

            // ★ 平面への落下と向け直しは瞬間移動なので、揺れものが移動を慣性として拾わないよう戻す。
            _stage.ResetSpringBones();

            // ★ 平面が見つかったときだけ歩行範囲を出す。無ければ Unplace で歩行を止め、
            //   円を消す —— 次の XrWalk.Update が古い中心へアンカーを引き戻すのを防ぐ。
            if (groundY.HasValue)
            {
                _walk?.PlaceAt(anchor.position, groundY.Value, faced ? yaw : anchor.rotation.eulerAngles.y);
                _planeSlider?.ShowForAWhile();
            }
            else
            {
                _walk?.Unplace();
            }

            if (_settings != null) _settings.ShowGearForAWhile();
            Debug.Log($"[Mascot] XR grab: released plane={landed} yaw={(faced ? yaw.ToString("F1") : "unchanged")} " +
                      $"depth={_depthOffset.ToString("+0.00;-0.00;+0.00")}");
        }

        /// <summary>頭の高さの探索で、直前の足元が面の上にあったとみなす高さの許容（m）。面の高さの揺らぎ用。</summary>
        private const float LandingPlaneTolerance = 0.03f;

        /// <summary>
        /// 足元 <paramref name="feet"/> から離したときに降りる面の高さ。つまんでいる間の案内と、離したときの
        /// 着地が同じ結果になるよう、探索はここ 1 か所に置く。
        ///
        /// ★ まず体の上端から真下へ探す。無ければ頭の高さから探す —— 直前の足元が面の上にあったのに
        ///   一度で体ごと面の下へ潜ったときだけ、その面の上へ持ち上げる（無いと床の下に残る）。
        ///   面の上にいなかった足元（天板の下を運んでいる）は持ち上げない。
        /// </summary>
        private bool TryFindLanding(Vector3 feet, float bodyHeight, float previousFeetY, out float groundY)
        {
            groundY = 0f;
            if (_planeManager == null) return false;
            var top = feet.y + bodyHeight;
            if (TryFindGroundHeight(feet, top, out groundY)) return true;
            var headY = _origin.Camera.transform.position.y;
            return headY > top
                && TryFindGroundHeight(feet, headY, out groundY)
                && previousFeetY >= groundY - LandingPlaneTolerance;
        }

        /// <summary>
        /// <paramref name="feetWorld"/> の xz・<paramref name="searchFromYWorld"/> の高さから
        /// 真下へ探し、足元の高さに最も近い水平面の高さ（ワールド）を返す。無ければ false。
        ///
        /// ★ <b>足元の高さから探さない。</b> 足元は下ろすと天板に潜り、掴んだ点も足元の近くだと
        ///   天板より下になる。当たり判定の上端から探せば、どこをつまんでいても体の下にある面が取れる。
        /// ★ <b>上端から最初に当たる面を選ばない。</b> 天板の上に浮いた誤検知の面が体の途中を
        ///   横切っていると、指した天板ではなくそちらに乗る。
        /// </summary>
        private bool TryFindGroundHeight(Vector3 feetWorld, float searchFromYWorld, out float groundY)
        {
            var worldOrigin = new Vector3(feetWorld.x, searchFromYWorld, feetWorld.z);
            var found = TryRaycastHorizontalPlane(new Ray(worldOrigin, Vector3.down), float.PositiveInfinity, out var point, feetWorld.y);
            groundY = point.y;
            return found;
        }

        /// <summary>
        /// ワールドのレイが最初に当たる上向きの水平面上の点（ワールド）。<paramref name="maxDistance"/>
        /// （ワールド距離）より遠い当たりは無視する。平面検知が動いていない・当たらなければ false。
        /// <paramref name="nearestToY"/> を渡すと、最初の当たりではなく、その高さに最も近い当たりを返す。
        ///
        /// ★ <c>InverseTransformRay</c> は使わない。core-utils と ARFoundation の拡張が
        ///   衝突する（CS0121）ので、<c>InverseTransformPoint</c> / <c>InverseTransformDirection</c>
        ///   で組む。
        /// ★ <c>ARPlaneManager.Raycast</c> は面を下からも当てる。<c>HorizontalUp</c> は上から見た
        ///   面が前提なので、上向き・水平のレイは無効として弾く。
        /// ★ <c>hit.distance</c> はトラッカブル空間のローカル距離。<paramref name="maxDistance"/> は
        ///   ワールド距離なので、当たった点をワールドへ戻してから比べる。
        /// ★ 多角形（<c>boundary</c>）ではなく矩形（<c>extents</c>）で当てる。多角形は端末によって
        ///   形が崩れたり、頂点が空のまま返ったりして、見えている面に着地できない。
        /// ★ 補正（<see cref="PlaneOffsetMeters"/>）を足した面に当てる。レイを同じだけ逆向きにずらして当て、
        ///   当たった点を補正の分だけ戻す —— 返す点がレイの上に乗り、描いた矩形と着地できる範囲も揃う。
        /// </summary>
        private bool TryRaycastHorizontalPlane(Ray worldRay, float maxDistance, out Vector3 point, float? nearestToY = null)
        {
            point = default;
            if (_planeManager == null) return false;
            if (worldRay.direction.y >= 0f) return false;

            var trackablesParent = _origin.TrackablesParent;
            var localRay = new Ray(
                trackablesParent.InverseTransformPoint(worldRay.origin - Vector3.up * PlaneOffsetMeters),
                trackablesParent.InverseTransformDirection(worldRay.direction));

            using var hits = _planeManager.Raycast(localRay, TrackableType.PlaneWithinBounds, Allocator.Temp);
            var found = false;
            var bestScore = float.MaxValue;
            foreach (var hit in hits)
            {
                var plane = _planeManager.GetPlane(hit.trackableId);
                if (plane == null || !CanLandOn(plane)) continue;

                var worldPoint = trackablesParent.TransformPoint(hit.pose.position) + Vector3.up * PlaneOffsetMeters;
                var worldDistance = Vector3.Distance(worldRay.origin, worldPoint);
                var score = nearestToY.HasValue ? Mathf.Abs(worldPoint.y - nearestToY.Value) : worldDistance;
                if (worldDistance > maxDistance || score >= bestScore) continue;

                bestScore = score;
                point = worldPoint;
                found = true;
            }

            return found;
        }

        /// <summary>
        /// 着地できる面か。<see cref="XrPlaneWires"/> も同じ条件で描く面を絞り、描いた矩形と着地の判定をそろえる。
        /// </summary>
        internal static bool CanLandOn(ARPlane plane) => plane.alignment == PlaneAlignment.HorizontalUp;

        /// <summary>
        /// 片手（またはマウス）ぶんの入力と、つまみの状態。
        ///
        /// ★ Hand Interaction Profile / Android Mouse Interaction Profile（OpenXR）のバインド。
        ///   手の関節ではなく、aim レイとつまみ相当の値だけを読む —— Mac のドラッグに相当する
        ///   操作にするため（つまんだレイの先に追従、離したら平面へ）。マウスは click を
        ///   pinchValue と同じ 0/1 として読み、つまみのヒステリシスをそのまま流用する。
        ///   奥行きは、手では手の前後の動き（<see cref="XrGrabRules.DepthOffset"/>）から決める。
        ///   マウスは奥行きの入力が無いので、掴んだ距離のまま運ぶ。
        /// ★ バインドが解決していない（デバイスが無い）ときは、どのアクションも既定値を返し
        ///   <c>IsPressed()</c> は false になるので、追跡していない手として扱われる。
        /// </summary>
        private sealed class Hand
        {
            /// <summary>ログに出す名前（<c>LeftHand</c> / <c>RightHand</c> / <c>Mouse</c>）。</summary>
            public readonly string Name;

            public readonly InputAction PointerPosition;
            public readonly InputAction PointerRotation;
            public readonly InputAction PinchValue;
            public readonly InputAction IsTracked;

            /// <summary>右ボタン。マウスだけ。</summary>
            public readonly InputAction SecondaryClick;

            /// <summary>ホイール。マウスだけ。</summary>
            public readonly InputAction Scroll;

            public bool Pinching;

            /// <summary>右ボタンを押しているか（マウスだけ）。</summary>
            public bool Secondary;

            /// <summary>つまんでいる、またはどれかのボタンを押している。</summary>
            public bool Down => Pinching || Secondary;

            /// <summary>押しているボタンのビットの和（左 1、右 2）。</summary>
            public int Buttons => (Pinching ? XrBoardPinch.ButtonLeft : 0) | (Secondary ? XrBoardPinch.ButtonRight : 0);

            public float LastTrackedAt;

            /// <param name="devicePath">バインドのデバイス部分（<c>&lt;HandInteraction&gt;{LeftHand}</c> など）。</param>
            /// <param name="positionControl">aim 位置のコントロール名。</param>
            /// <param name="rotationControl">aim 向きのコントロール名。</param>
            /// <param name="pinchControl">つまみ相当（0..1）のコントロール名。</param>
            /// <param name="isTrackedControl">追跡状態のコントロール名。</param>
            /// <param name="secondaryControl">右ボタンのコントロール名。マウスだけ。</param>
            /// <param name="scrollControl">ホイールのコントロール名。マウスだけ。</param>
            public Hand(string name, string devicePath, string positionControl, string rotationControl,
                string pinchControl, string isTrackedControl, string secondaryControl = null, string scrollControl = null)
            {
                Name = name;
                PointerPosition = Bind(devicePath, positionControl);
                PointerRotation = Bind(devicePath, rotationControl);
                PinchValue = Bind(devicePath, pinchControl);
                IsTracked = Bind(devicePath, isTrackedControl);
                if (secondaryControl != null) SecondaryClick = Bind(devicePath, secondaryControl);
                if (scrollControl != null) Scroll = Bind(devicePath, scrollControl);
            }

            private static InputAction Bind(string devicePath, string control) =>
                new InputAction(binding: $"{devicePath}/{control}");

            public void Enable()
            {
                PointerPosition.Enable();
                PointerRotation.Enable();
                PinchValue.Enable();
                IsTracked.Enable();
                SecondaryClick?.Enable();
                Scroll?.Enable();
            }

            public void Dispose()
            {
                PointerPosition.Dispose();
                PointerRotation.Dispose();
                PinchValue.Dispose();
                IsTracked.Dispose();
                SecondaryClick?.Dispose();
                Scroll?.Dispose();
            }
        }
    }
}
