using Unity.XR.CoreUtils;
using UnityEngine;
#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using System.Collections.Generic;
using Unity.XR.CompositionLayers;
using Unity.XR.CompositionLayers.Extensions;
using Unity.XR.CompositionLayers.Layers;
using Unity.XR.CompositionLayers.Services;
using UnityEngine.XR.OpenXR.CompositionLayers;
using UnityEngine.UI;
#endif

namespace ChatterMascot.Xr
{
    /// <summary>
    /// Mac の映像 1 本（番号 = stream）を映す、部屋に固定した板（Composition Layer）。外周の帯をつまんで動かし、角で拡縮できる。
    /// 中身への操作（指す・押す・スクロール）は、板がその番号への Mac の操作として送る。
    /// 板の集まりと接続は <see cref="XrScreenLink"/>、受信・復号は <c>ScreenReceiver.java</c>、契約は <c>docs/protocol.md</c>「画面の配信」。
    ///
    /// ★ 板は映像（番号）が届いている間だけ在る。<see cref="XrScreenLink"/> が、番号が現れたら作り、消えたら
    ///   <see cref="Remove"/> で畳む。解像度が変わっても板は残し、レイヤーだけを作り直す。
    /// ★ 板同士・板とキャラクターの前後は、レイヤーの順序（<see cref="Order"/>）と穴あけの quad で合わせる。
    /// </summary>
    public sealed class XrScreenBoard
    {
        /// <summary>光とハンドルが、指された・外れたに追いつく秒数。</summary>
        private const float GlowFadeSeconds = 0.15f;

        /// <summary>帯を穴あけの板より手前へ浮かせる（同じ深さだと競る）。</summary>
        private const float HandleLiftMeters = 0.005f;

        private const float MicDotRadiusMeters = 0.01f;

        /// <summary>大きさの返事の後、新しい映像を待って灰色を続ける上限の秒数。映像が来なくても灰色のまま残さない。</summary>
        private const float FrameWaitSeconds = 2f;

        /// <summary>マイクの印を、右上の角から斜め外へ離す距離。角の L 字に掛からない位置。</summary>
        private const float MicDotOffsetMeters = 0.04f;

        /// <summary>灰色の板の canvas の 1 px が何 m か。文字は 1.5m の距離で読める大きさ。</summary>
        private const float GreyPixelMeters = 0.001f;

        private const float GreyAppFontSize = 56f;
        private const float GreyTitleFontSize = 36f;

        private static readonly Color GreyColor = new Color(0.2f, 0.2f, 0.2f, 1f);
        private static readonly Color GreyTitleColor = new Color(0.8f, 0.8f, 0.8f, 1f);

        private static readonly Color MicDotColor = new Color(0.9f, 0.1f, 0.1f, 1f);

        private readonly XROrigin _origin;
        private readonly XrScreenLink _owner;

        // 板の位置は最初に出すときに決め、板が在る間は保つ。長辺は位置を決め直しても保つ
        private Vector3 _position;
        private Quaternion _rotation;
        private float _longSide;
        private bool _hasPose;

        // 映像の縦横比（高さ / 幅）。解像度が変わると変わる
        private float _aspect = 1f;

        // ウインドウの共有で大きさを変えられるときの板の大きさ。ポイントから決まり、映像の縦横比には依らない
        private Vector2? _windowBoard;
        private bool _resizingWindow;

        // 倍率 1 のときの大きさ（m）。つまむ前の大きさとして、拡縮の基準にする
        private Vector2 _sizeAtGrab;

        // ★ 板が内部に持つ大きさ（_longSide・_windowBoard・つまむ前の値）は、すべて倍率 1 の単位。
        //   世界での大きさは Size だけが倍率を掛けて返す。ウインドウの pt との換算と、覚えた大きさは倍率に依らない
        private Vector2 UnscaledSize => _windowBoard ?? XrBoardRules.Size(_longSide, _aspect);

        private Vector2 Size => UnscaledSize * _owner.ScreenScale;

        // カーソルが最後に指した板上の点（ローカル xy）と、そのフレーム
        private Vector2 _hoverLocal;
        private int _hoveredFrame = -1;

        // 中身を最後に操作していたフレーム
        private int _bodyHeldFrame = -1;

        private BoardPart _dragPart;
        private bool _hasDragBase;
        private BoardDrag _drag;
        private Vector3 _grabPoint;
        private Vector3 _positionAtGrab;
        private Vector2 _sideAtGrab;
        private float _longSideAtGrab;

        private int _order;

        internal XrScreenBoard(int stream, XROrigin origin, XrScreenLink owner, int order, float longSide,
            bool hasPose, Vector3 position, Quaternion rotation, bool reconnected)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            _reconnected = reconnected;
#endif
            Stream = stream;
            _origin = origin;
            _owner = owner;
            _order = order;
            _longSide = longSide;
            _hasPose = hasPose;
            _position = position;
            _rotation = rotation;
        }

        /// <summary>映像の番号。</summary>
        public int Stream { get; }

        /// <summary>レイヤーの重なり順。小さいほど奥。</summary>
        public int Order => _order;

        /// <summary>
        /// 重なり順を変える。レイヤーは、ほかのレイヤーが使っている値には変えられないので、
        /// 呼び出し側は使ったことのない値を渡す。変わらなかったときは、実際の値を保つ。
        /// </summary>
        internal void TrySetOrder(int value)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (_layer != null)
            {
                _layer.Order = value;
                if (_layer.Order != value)
                {
                    Debug.LogWarning($"[Mascot] XR screen: layer order could not be changed stream={Stream} wanted={value} actual={_layer.Order}");
                }
                _order = _layer.Order;
                return;
            }
#endif
            _order = value;
        }

        /// <summary>板の世界での大きさ（m）。表示の倍率を掛けた後。</summary>
        internal Vector2 BoardSize => Size;

        /// <summary>表示の倍率が変わったので、板の見た目を作り直す。</summary>
        internal void ApplyScale() => Apply();

        /// <summary>つまんでいる最中か。中身を操作している間も含む（動かすと、押したままの指す先が飛ぶ）。</summary>
        internal bool Held => _dragPart != BoardPart.None || _bodyHeldFrame == Time.frameCount;

        /// <summary>中身をつまんでいる・ボタンを押している間、毎フレーム呼ぶ。</summary>
        internal void HoldBody() => _bodyHeldFrame = Time.frameCount;

        /// <summary>板の長辺（m）。</summary>
        public float LongSide => _longSide;

        /// <summary>共有しているウインドウの ID。ウインドウでない・古いホストなら 0。</summary>
        internal long WindowId
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return _window != null ? _window.id : 0;
#else
                return 0;
#endif
            }
        }

        /// <summary>
        /// 一時的な共有の板か。位置・大きさを覚えず、板の数にも並びにも入れず、ツールバーも出さない。
        /// 最初の hello を受けるまでは false。
        /// </summary>
        internal bool IsTransient =>
#if UNITY_ANDROID && !UNITY_EDITOR
            _window != null && _window.transient;
#else
            false;
#endif

        /// <summary>大きさを変えられるウインドウの板か（一時的な板の大きさはパネルが決める）。</summary>
        private bool Resizable => _windowBoard.HasValue && !IsTransient;

        /// <summary>共有しているウインドウのアプリ名。</summary>
        internal string WindowApp =>
#if UNITY_ANDROID && !UNITY_EDITOR
            _window != null ? _window.app : "";
#else
            "";
#endif

        /// <summary>hello を受けて、それがウインドウの共有でなかった（ディスプレイの共有）か。</summary>
        internal bool IsDisplayShare =>
#if UNITY_ANDROID && !UNITY_EDITOR
            _helloSeen && _window == null;
#else
            false;
#endif

        internal Vector2Int VideoSize =>
#if UNITY_ANDROID && !UNITY_EDITOR
            new Vector2Int(_videoWidth, _videoHeight);
#else
            default;
#endif

        /// <summary>姿勢が決まっているときだけ true。</summary>
        public bool TryGetPose(out Vector3 position, out Quaternion rotation)
        {
            position = _position;
            rotation = _rotation;
            return _hasPose;
        }

        /// <summary>最後に測った見え方。測る前は、見ている扱い。</summary>
        internal BoardView View { get; private set; } = new BoardView(1f, false);

        /// <summary>板が出ているか。エディタでは常に false。</summary>
        public bool Shown
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return _layer != null;
#else
                return false;
#endif
            }
        }

        /// <summary>レイが板のどこに当たるか。当たらなければ、部位は <see cref="BoardPart.None"/>。</summary>
        public BoardHit Pick(Ray ray)
        {
            if (!Shown) return default;
            var part = XrBoardRules.Pick(ray, _position, _rotation, Size, out var distance, Resizable);
            // 一時的な板に角の L 字は無い。角も辺と同じく動かす
            if (IsTransient && part == BoardPart.Corner) part = BoardPart.Edge;
#if UNITY_ANDROID && !UNITY_EDITOR
            // ツールバーは見えている間だけ当たる
            if (part == BoardPart.None && _glow > 0f && !IsTransient)
                part = XrToolbarRules.Pick(ray, _position, _rotation, Size, ToolbarShowsApps, ToolbarShowsArrange, out distance);
#endif
            if (part == BoardPart.None) return default;
            var overhang = XrToolbarRules.IsToolbar(part)
                ? 0f
                : XrBoardRules.Overhang(ray.GetPoint(distance), _position, _rotation, Size);
            return new BoardHit(part, distance, overhang, _position, Size, _order);
        }

        /// <summary>
        /// カーソルが板を指している間、または板を掴んでいる間に、1 フレーム 1 回だけ呼ぶ。
        /// 光とハンドルの位置になる、板の平面上の点を覚える。
        /// </summary>
        public void Hover(Ray ray)
        {
            if (!Shown || !XrBoardRules.TryPlanePoint(ray, _position, _rotation, out var point)) return;
            var local = Quaternion.Inverse(_rotation) * (point - _position);
            _hoverLocal = new Vector2(local.x, local.y);
            _hoveredFrame = Time.frameCount;
        }

        /// <summary>
        /// レイが指す板の中身の位置（左上が 0、右下が 1）。板の外は端に寄せる。
        /// 板が出ていない、レイが板の平面と交わらないときは false。
        /// </summary>
        public bool TryPointUv(Ray ray, out Vector2 uv)
        {
            uv = default;
            if (!Shown || !XrBoardRules.TryPlanePoint(ray, _position, _rotation, out var point)) return false;
            var local = Quaternion.Inverse(_rotation) * (point - _position);
            uv = XrBoardRules.Uv(new Vector2(local.x, local.y), Size);
            return true;
        }

        /// <summary>この板を操作した（押す・つまむ）。物理キーボードの送り先になる。</summary>
        public void Operate() => _owner.NoteOperated(this);

        /// <summary>
        /// Mac への操作。板が出ている間だけ送り、それ以外は何もしない（受け付けるかは Mac が決める）。
        /// 毎フレーム呼んでよい。
        /// </summary>
        public void SendPointer(Vector2 uv, int buttons)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (Shown) XrScreenJava.Send("pointer", Stream, uv.x, uv.y, buttons);
#endif
        }

        public void SendScroll(Vector2 uv, Vector2 delta)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!Shown) return;
            Operate();
            XrScreenJava.Send("scroll", Stream, uv.x, uv.y, delta.x, delta.y);
#endif
        }

        /// <summary>マウスのホイールの値（ノッチ）を、映像の大きさに合わせてスクロールとして送る。</summary>
        public void SendWheel(Vector2 uv, Vector2 notches)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!Shown) return;
            SendScroll(uv, XrBoardWheel.Delta(notches, _videoWidth, _videoHeight));
#endif
        }

        public void SendLeave()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (Shown) XrScreenJava.Send("leave", Stream);
#endif
        }

        public void BeginDrag(BoardPart part)
        {
            _dragPart = part;
            _hasDragBase = false;
        }

        /// <summary>
        /// 基準は、レイが板や球に交わった最初のフレームで取り、そのフレームでは動かさない。
        /// 以後、交わらないフレームは最後の姿勢を保つ。
        /// </summary>
        /// <param name="depthOffset">フチで動かすときの、頭から板までの距離の変化量（m）。手の前後の動き。</param>
        public void Drag(Ray ray, float depthOffset)
        {
            if (!Shown || _dragPart == BoardPart.None || _origin.Camera == null) return;
            var head = _origin.Camera.transform.position;

            if (_dragPart == BoardPart.Edge)
            {
                if (!_hasDragBase)
                {
                    _hasDragBase = BoardDrag.TryBegin(ray, head, _position, out _drag);
                    _positionAtGrab = _position;
                    return;
                }
                if (!_drag.TryMove(ray, head, depthOffset, out var position, out var rotation)) return;
                _position = position;
                _rotation = rotation;
                // 触れただけの手の揺れでは、自動の並びを保つ。一時的な板は並びに入らないので数えない
                if (!IsTransient && Vector3.Distance(_position, _positionAtGrab) > BoardGroupDrag.DepthSlop) _owner.NoteMoved();
                // ★ 距離が変わると、板どうしが前後で入れ替わる。動かしている間も並べ直す
                //   （前後が食い違うときだけ動く）
                _owner.ArrangeLayers();
            }
            else
            {
                if (!XrBoardRules.TryPlanePoint(ray, _position, _rotation, out var point)) return;
                if (!_hasDragBase)
                {
                    _grabPoint = point;
                    _longSideAtGrab = _longSide;
                    _sizeAtGrab = UnscaledSize;
                    _resizingWindow = Resizable;
                    // 辺は世界のローカル座標で決めるので、世界での大きさと比べる
                    _sideAtGrab = XrBoardRules.SideOf(
                        Quaternion.Inverse(_rotation) * (point - _position), Size);
                    _hasDragBase = true;
                    Apply();
                    return;
                }
                if (_resizingWindow)
                {
                    var size = _dragPart == BoardPart.Side
                        ? XrBoardRules.ResizedSideSize(_sizeAtGrab, _sideAtGrab, _position, _rotation, _grabPoint, point)
                        : XrBoardRules.ResizedWindowSize(_sizeAtGrab, _position, _grabPoint, point);
                    _windowBoard = size;
                    _longSide = Mathf.Max(size.x, size.y);
                }
                else
                {
                    _longSide = XrBoardRules.ResizedLongSide(_longSideAtGrab, _position, _grabPoint, point);
                }
            }
            Apply();
        }

        public void EndDrag()
        {
            if (_dragPart == BoardPart.None) return;
            _dragPart = BoardPart.None;
            LogPose("drag ended");
            _owner.ArrangeLayers();
            if (!_resizingWindow) return;
            _resizingWindow = false;
            var points = XrBoardRules.PointsFromMeters(_windowBoard.Value);
            Debug.Log($"[Mascot] XR screen: requesting window size {points.x}x{points.y} stream={Stream}");
#if UNITY_ANDROID && !UNITY_EDITOR
            _awaitingSize = true;
            XrScreenJava.Send("windowSize", Stream, points.x, points.y);
#endif
        }

        /// <summary>姿勢を忘れて、次に出すときに決め直す。大きさは保つ。</summary>
        internal void ForgetPose()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            _dragPart = BoardPart.None;
            CancelResize();
            _hasPose = false;
#endif
        }

        /// <summary>姿勢だけを変える。ほかの板と一緒に動かす間、毎フレーム呼んでよい。</summary>
        internal void MoveTo(Vector3 position, Quaternion rotation)
        {
            _position = position;
            _rotation = rotation;
            Apply();
        }

        /// <summary>つまんでいても外して、決まった姿勢へ置く。大きさは保つ。</summary>
        /// <param name="reason">ログに残す、置いた理由（英語）。</param>
        internal void PlaceAt(Vector3 position, Quaternion rotation, string reason)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            _dragPart = BoardPart.None;
            CancelResize();
            _position = position;
            _rotation = rotation;
            _hasPose = true;
            Apply();
            LogPose(reason);
#endif
        }

#if !(UNITY_ANDROID && !UNITY_EDITOR)
        private static void Apply() { }
#endif

        private void LogPose(string what)
        {
            var camera = _origin.Camera;
            if (camera == null) return;
            var toBoard = _position - camera.transform.position;
            Debug.Log($"[Mascot] XR screen: {what} stream={Stream} distance={toBoard.magnitude:F3} " +
                      $"elevation={XrBoardRules.Elevation(toBoard):F1} size={Size.x:F3}x{Size.y:F3}");
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private static void Destroy(UnityEngine.Object target) => UnityEngine.Object.Destroy(target);

        private int _videoWidth;
        private int _videoHeight;
        private CompositionLayer _layer;
        private int _layerId;
        private bool _hasLayerId;
        private GameObject _punch;
        private ShareWindowInfo _window;

        // Surface を受信側へ渡した後。受信側が手放す（wantsSurface）まで、取りに行かない
        private bool _attached;

        // 離して大きさを送ってから、次の hello が届くまで
        private bool _awaitingSize;

        // ウインドウ ID で覚えた長辺の引き当ては、板の最初の hello で 1 回だけ行う（作り直しでは繰り返さない）
        private bool _memoryApplied;

        // 一時的な板の姿勢を決め直したか
        private bool _transientPlaced;

        // 最初の hello を受けたか
        private bool _helloSeen;

        // 今の長辺を取ったディスプレイの、映像の大きさ。ディスプレイの共有でなければ null
        private Vector2Int? _display;

        // 繋ぎ直しで番号ごとの表から戻った板。長辺はその表から来ている
        private readonly bool _reconnected;

        // 返事の hello で解像度が変わり、新しい映像が描かれるまで。板の作り直しの間に、古い映像や空の板を見せない
        private bool _awaitingFrame;
        private float _awaitingFrameUntil;

        // 角をつまんでから、ホストの大きさが届くまで。映像の代わりにウインドウ名を出す
        private bool Grey => _resizingWindow || _awaitingSize || _awaitingFrame;

        private GameObject _greyBoard;
        private Text _greyApp;
        private Text _greyTitle;
        private int _seenHello;
        private bool _helloPending;
        private GameObject _frame;
        private Material _frameMaterial;
        private Mesh _frameMesh;
        private float _glow;
        private float _handleStrength;
        private Vector2 _handleSign = Vector2.one;

        private bool _micOn;
        private GameObject _micDot;
        private Material _micMaterial;
        private Mesh _micMesh;

        private XrBoardToolbar _toolbar;

        // 板が上限に達していれば、アプリ一覧のボタンは出さない
        private bool ToolbarShowsApps => _owner.PlacedCount < XrBoardLayout.MaxBoards;

        // 板が 1 枚だけなら、整列のボタンは出さない
        private bool ToolbarShowsArrange => _owner.PlacedCount > 1;

        /// <summary>印は、マイクを使っているアプリがこの板の上にあるときだけ。</summary>
        internal void UpdateMic(bool micActive)
        {
            _micOn = micActive && XrScreenJava.Query<bool>("micIndicator", Stream);
        }

        /// <summary>
        /// 受信側の状態を見て、レイヤーと Surface を進める。ポーリングのたびに 1 回呼ぶ。
        /// </summary>
        internal void Step()
        {
            if (_awaitingFrame && (Time.unscaledTime >= _awaitingFrameUntil || XrScreenJava.Query<bool>("frameShown", Stream)))
            {
                _awaitingFrame = false;
                Apply();
            }

            var hello = XrScreenJava.Query<int>("streamHelloCount", Stream);
            if (hello != _seenHello)
            {
                _seenHello = hello;
                _helloPending = true;
            }
            if (_layer != null && _helloPending) ApplyHello();

            // 解像度が変わったときも、受信側が Surface を手放して求め直す（→ 下で板を作り直す）
            if (!XrScreenJava.Query<bool>("wantsSurface", Stream)) return;

            // 受信側が手放した Surface に属する板は、作り直す（姿勢は保たれる）
            // ★ 作るのは次の回にする。壊した板の重なり順はフレームの終わりまで空かず、同じフレームで作ると
            //   新しい板が手前の順に置かれて、灰色の板やキャラを覆う
            if (_attached)
            {
                DestroyBoard();
                return;
            }

            var width = XrScreenJava.Query<int>("width", Stream);
            var height = XrScreenJava.Query<int>("height", Stream);
            if (_layer == null)
            {
                // 作った直後は Surface がまだ無く、取りに行くとエラーログが出る
                if (BuildBoard(width, height)) _owner.ArrangeLayers();
                return;
            }

            // ★ 板を作ってから Surface を渡すまでの間に、同じ番号の別の大きさの hello が届くことがある。
            //   古い大きさの板の Surface を新しいデコーダーへ渡すと、板が作ったときの解像度しか映らず切れるので、作り直す
            if (width != _videoWidth || height != _videoHeight)
            {
                DestroyBoard();
                return;
            }

            if (!_hasLayerId) _hasLayerId = CompositionLayerManager.TryGetLayerId(_layer, out _layerId);
            if (!_hasLayerId) return;

            var surface = OpenXRLayerUtility.GetLayerAndroidSurfaceObject(_layerId);
            if (surface == IntPtr.Zero) return;
            XrScreenJava.AttachSurface(Stream, surface, _videoWidth, _videoHeight);
            _attached = true;
        }

        // ホストへ知らせている見え方
        private readonly BoardViewing _viewing = new BoardViewing();

        /// <summary>姿勢の決まった板の見え方を測る。それ以外は前の値を保つ。</summary>
        internal void MeasureView()
        {
            if (!Shown || !_hasPose) return;
            var view = _owner.Measure(_position, _rotation, Size);
            if (view.HasValue) View = view.Value;
        }

        /// <summary>見え方が変わっていればホストへ知らせる。</summary>
        internal void UpdateViewing()
        {
            if (!_helloSeen || !_viewing.Update(Time.unscaledTime, View.Coverage)) return;
            XrScreenJava.Send("boardView", Stream, (int)_viewing.Level);
            Debug.Log($"[Mascot] XR screen: view stream={Stream} level={_viewing.Level} coverage={View.Coverage:F2}");
        }

        /// <summary>
        /// hello の <c>window</c> に板を合わせる。決まっていない（<c>held</c> でない）ときは、板の長辺のまま
        /// ウインドウの大きさを決めてホストへ頼む。つまんでいる最中は、離した後の hello に任せる。
        /// </summary>
        private void ApplyHello()
        {
            _helloPending = false;
            var info = XrBoardRules.ParseWindow(XrScreenJava.Query<string>("windowInfo", Stream));
            // つまんでいる間は、離した後の返事に任せる。ただし大きさを変えられない共有に替わったら、送っても返事が来ないのでやめる
            if (_resizingWindow && info != null && info.resizable) return;
            var answered = _awaitingSize;
            _resizingWindow = false;
            _awaitingSize = false;
            _awaitingFrame = false;
            _window = info;
            var first = !_helloSeen;
            _helloSeen = true;
            if (first && !_reconnected && (info == null || !info.transient)) _owner.CountAppeared();
            FollowDisplay(keepLongSide: first && _reconnected);
            if (info != null && info.transient)
            {
                // 板の姿勢は最初の 1 回だけ、視線の先に決め直す（引き継ぎ・記憶は使わない）
                if (!_transientPlaced)
                {
                    _transientPlaced = true;
                    _hasPose = false;
                }
                _windowBoard = XrBoardRules.MetersFromPoints(info.width, info.height);
                _longSide = Mathf.Max(_windowBoard.Value.x, _windowBoard.Value.y);
                Apply();
                return;
            }
            if (info != null && info.id > 0 && !_memoryApplied)
            {
                _memoryApplied = true;
                if (_owner.TryRecall(info, out var memory) && memory.LongSide > 0f) _longSide = memory.LongSide;
            }
            if (info == null || !info.resizable)
            {
                _windowBoard = null;
                Apply();
                return;
            }

            if (info.held)
            {
                _windowBoard = XrBoardRules.MetersFromPoints(info.width, info.height);
                _awaitingFrame = answered && !XrScreenJava.Query<bool>("frameShown", Stream);
                _awaitingFrameUntil = Time.unscaledTime + FrameWaitSeconds;
                // つまんでいない板の大きさは既定から決まり、保存しなくても同じになる。
                // 保存すると、ダイアログなど同じアプリの別のウインドウの大きさを持ち込む
                if (answered) _owner.NoteWindowSize(info);
            }
            else
            {
                var points = _owner.ChooseWindowPoints(info, _longSide);
                _windowBoard = XrBoardRules.MetersFromPoints(points.x, points.y);
                Debug.Log($"[Mascot] XR screen: requesting window size {points.x}x{points.y} stream={Stream}");
                XrScreenJava.Send("windowSize", Stream, points.x, points.y);
            }
            _longSide = Mathf.Max(_windowBoard.Value.x, _windowBoard.Value.y);
            Apply();
        }

        /// <summary>
        /// 映しているディスプレイに長辺を合わせる。番号を変えずに別のディスプレイやウインドウへ替わることがあり、
        /// 前のディスプレイの長辺は持ち込まない。新しい映像の大きさは板を作り直すときに決まるので、hello と作り直しの両方で見る。
        /// </summary>
        private void FollowDisplay(bool keepLongSide)
        {
            var display = IsDisplayShare ? VideoSize : (Vector2Int?)null;
            if (display == _display) return;
            if (_display.HasValue) _owner.RememberDisplay(_display.Value, _longSide);
            if (!keepLongSide) _longSide = display.HasValue ? _owner.DisplayLongSide(display.Value) : XrBoardRules.DefaultLongSide;
            _display = display;
        }

        private bool BuildBoard(int width, int height)
        {
            if (width <= 0 || height <= 0) return false;
            _videoWidth = width;
            _videoHeight = height;
            _aspect = (float)height / width;
            if (_helloPending) ApplyHello();
            FollowDisplay(keepLongSide: false);
            if (!_hasPose)
            {
                var camera = _origin.Camera;
                if (camera == null) return false;
                if (IsTransient)
                {
                    (_position, _rotation) = XrBoardRules.TransientPose(
                        camera.transform.position, camera.transform.forward, _owner.NearestPlacedDistance(camera.transform.position));
                }
                else if (!_owner.TryPlaceNew(this, Size, out _position, out _rotation))
                {
                    return false;
                }
                _hasPose = true;
            }

            // 構成し終えるまで有効にしない
            var go = new GameObject("ScreenBoardLayer");
            go.SetActive(false);
            var layer = go.AddComponent<CompositionLayer>();
            layer.ChangeLayerDataType<QuadLayerData>();
            ((QuadLayerData)layer.LayerData).Size = Size;
            var textures = go.AddComponent<TexturesExtension>();
            textures.sourceTexture = TexturesExtension.SourceTextureEnum.AndroidSurface;
            textures.Resolution = new Vector2(width, height);
            textures.CropToAspect = false;
            layer.Order = _order;
            go.transform.SetPositionAndRotation(_position, _rotation);
            go.SetActive(true);
            _layer = layer;
            // 有効にしたとき、使われている値なら別の値に振り直される
            _order = layer.Order;
            _hasLayerId = false;

            _punch = GameObject.CreatePrimitive(PrimitiveType.Quad);
            _punch.name = "ScreenBoardPunch";
            Destroy(_punch.GetComponent<Collider>());
            _punch.GetComponent<Renderer>().sharedMaterial = new Material(Resources.Load<Shader>("ScreenPunch"));

            BuildFrame();
            BuildMicDot();
            _toolbar = IsTransient ? null : new XrBoardToolbar();
            Apply();
            Debug.Log($"[Mascot] XR screen: board shown stream={Stream} {width}x{height} order={_layer.Order}");
            LogPose("board placed");
            return true;
        }

        private void BuildFrame()
        {
            var shader = Resources.Load<Shader>("ScreenBoardFrame");
            if (shader == null)
            {
                Debug.LogWarning("[Mascot] XR screen: could not load the ScreenBoardFrame shader, not drawing the board frame");
                return;
            }
            _frameMaterial = new Material(shader);
            _frameMesh = new Mesh { name = "ScreenBoardFrame" };
            _frameMesh.vertices = new Vector3[8];
            // 内側の四隅 0..3、外側の四隅 4..7（番号は角の番号）。辺ごとに 1 枚の帯にする
            var triangles = new List<int>();
            foreach (var (a, b) in new[] { (0, 1), (1, 3), (3, 2), (2, 0) })
            {
                triangles.AddRange(new[] { a, b, b + 4, a, b + 4, a + 4 });
            }
            _frameMesh.triangles = triangles.ToArray();
            _frame = XrWalkAreaView.BuildFlat("ScreenBoardFrame", _frameMesh, _frameMaterial);
            _frame.SetActive(false);
            _glow = 0f;
            _handleStrength = 0f;
        }

        private void BuildMicDot()
        {
            var source = Resources.Load<Material>("WalkArea");
            if (source == null) return;
            _micMaterial = new Material(source);
            _micMaterial.SetColor("_BaseColor", MicDotColor);
            // 光る帯と重なっても隠れないよう、帯より後に描く
            _micMaterial.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent + 1;
            _micMesh = XrWalkAreaView.BuildRingMesh(0f, 1f);
            _micDot = XrWalkAreaView.BuildFlat("ScreenBoardMicDot", _micMesh, _micMaterial);
            _micDot.SetActive(false);
        }

        // 板の姿勢と大きさの反映先は、ここ一箇所にそろえる
        private void Apply()
        {
            if (_layer == null) return;
            var size = Size;
            _layer.transform.SetPositionAndRotation(_position, _rotation);
            ((QuadLayerData)_layer.LayerData).Size = size;

            if (_punch != null)
            {
                _punch.transform.SetPositionAndRotation(_position, _rotation);
                _punch.transform.localScale = new Vector3(size.x, size.y, 1f);
                // 穴を塞げば、その奥の映像（レイヤー）は見えない。レイヤーは壊さず、Surface を保つ
                _punch.SetActive(!Grey);
            }
            ApplyGrey(size);

            if (_micDot != null)
            {
                var local = new Vector3(
                    size.x * 0.5f + MicDotOffsetMeters, size.y * 0.5f + MicDotOffsetMeters, -HandleLiftMeters);
                _micDot.transform.SetPositionAndRotation(
                    _position + _rotation * local, _rotation * Quaternion.Euler(90f, 0f, 0f));
                _micDot.transform.localScale = Vector3.one * MicDotRadiusMeters;
            }

            if (_frame != null)
            {
                _frame.transform.SetPositionAndRotation(_position, _rotation);
                var hx = size.x * 0.5f;
                var hy = size.y * 0.5f;
                var vertices = new Vector3[8];
                for (var i = 0; i < 4; i++)
                {
                    var sign = XrBoardRules.CornerSign(i);
                    vertices[i] = new Vector3(sign.x * hx, sign.y * hy, -HandleLiftMeters);
                    vertices[i + 4] = new Vector3(
                        sign.x * (hx + XrBoardRules.BandWidth), sign.y * (hy + XrBoardRules.BandWidth), -HandleLiftMeters);
                }
                _frameMesh.vertices = vertices;
                _frameMesh.RecalculateBounds();
            }
        }

        // 板の姿勢に追従する。つまんでいる間の、映像の代わりの灰色の板とウインドウ名
        private void ApplyGrey(Vector2 size)
        {
            if (!Grey || _window == null)
            {
                if (_greyBoard != null) _greyBoard.SetActive(false);
                return;
            }
            if (_greyBoard == null) BuildGreyBoard();

            var hasTitle = _window.title.Length > 0;
            SetAnchors(_greyApp, hasTitle ? 0.5f : 0.3f, hasTitle ? 0.75f : 0.7f);
            SetAnchors(_greyTitle, 0.25f, 0.5f);
            _greyApp.alignment = hasTitle ? TextAnchor.LowerCenter : TextAnchor.MiddleCenter;
            _greyApp.text = _window.app;
            _greyTitle.text = _window.title;
            _greyTitle.gameObject.SetActive(hasTitle);

            var rect = (RectTransform)_greyBoard.transform;
            rect.sizeDelta = size / GreyPixelMeters;
            rect.SetPositionAndRotation(_position, _rotation);
            _greyBoard.SetActive(true);
        }

        private static void SetAnchors(Text text, float yMin, float yMax)
        {
            var rect = text.rectTransform;
            rect.anchorMin = new Vector2(0.05f, yMin);
            rect.anchorMax = new Vector2(0.95f, yMax);
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }

        // 文字の大きさは板の大きさによらず固定で、長いときだけ縮める
        private void BuildGreyBoard()
        {
            _greyBoard = new GameObject("ScreenBoardGrey", typeof(RectTransform), typeof(Canvas), typeof(Image));
            _greyBoard.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            _greyBoard.GetComponent<Image>().color = GreyColor;
            var rect = (RectTransform)_greyBoard.transform;
            rect.localScale = Vector3.one * GreyPixelMeters;
            _greyApp = XrSettingsPanel.BuildText(
                rect, Vector2.zero, Vector2.one, TextAnchor.MiddleCenter, GreyAppFontSize, Color.white);
            _greyTitle = XrSettingsPanel.BuildText(
                rect, Vector2.zero, Vector2.one, TextAnchor.UpperCenter, GreyTitleFontSize, GreyTitleColor);
        }

        /// <summary>
        /// 光とハンドルは、カーソルがこのフレームで板を指していたかで、ここで一度だけ決める。
        /// マイクの印もここで出し入れする。フレームの終わりに 1 回呼ぶ。
        /// </summary>
        internal void Tick()
        {
            if (_micDot != null && _micOn != _micDot.activeSelf) _micDot.SetActive(_micOn);

            var pointed = _layer != null && _hoveredFrame == Time.frameCount;
            var near = false;
            if (pointed && !IsTransient && XrBoardRules.TryNearHandle(_hoverLocal, Size, Resizable, out var handleSign))
            {
                near = true;
                _handleSign = handleSign;
            }

            var step = Time.unscaledDeltaTime / GlowFadeSeconds;
            // ツールバーを指している間は、板を指している扱いのまま（出たままにする）。角の L 字は出さない
            var hovered = pointed && !IsTransient ? XrToolbarRules.ButtonAt(_hoverLocal, Size, ToolbarShowsApps, ToolbarShowsArrange) : BoardPart.None;
            if (hovered != BoardPart.None) near = false;

            _glow = Mathf.MoveTowards(_glow, pointed ? 1f : 0f, step);
            _handleStrength = Mathf.MoveTowards(_handleStrength, near ? 1f : 0f, step);
            if (_toolbar != null) _toolbar.Update(_position, _rotation, Size, ToolbarShowsApps, ToolbarShowsArrange, _glow, hovered, step);

            if (_frame == null) return;
            var visible = _glow > 0f || _handleStrength > 0f;
            if (visible != _frame.activeSelf) _frame.SetActive(visible);
            if (!visible) return;

            var size = Size;
            _frameMaterial.SetVector("_HalfSize", new Vector4(size.x * 0.5f, size.y * 0.5f, 0f, 0f));
            _frameMaterial.SetFloat("_Band", XrBoardRules.BandWidth);
            _frameMaterial.SetVector("_Cursor", new Vector4(_hoverLocal.x, _hoverLocal.y, 0f, 0f));
            _frameMaterial.SetFloat("_GlowRadius", XrBoardRules.GlowRadius);
            _frameMaterial.SetFloat("_Glow", _glow);
            _frameMaterial.SetFloat("_HandleReach", XrBoardRules.CornerReach);
            _frameMaterial.SetVector("_Corner", new Vector4(_handleSign.x, _handleSign.y, 0f, 0f));
            _frameMaterial.SetFloat("_Handle", _handleStrength);
        }

        /// <summary>板を畳む。レイヤー・灰色の板・ウインドウの状態をすべて手放す。</summary>
        internal void Remove()
        {
            _windowBoard = null;
            _window = null;
            _awaitingSize = false;
            _awaitingFrame = false;
            _resizingWindow = false;
            DestroyBoard();
            DestroyGrey();
        }

        private void DestroyGrey()
        {
            if (_greyBoard != null) Destroy(_greyBoard);
            _greyBoard = null;
            _greyApp = null;
            _greyTitle = null;
        }

        // つまんだまま中断されたとき、送らずにつまむ前の大きさへ戻す
        private void CancelResize()
        {
            if (!_resizingWindow) return;
            _resizingWindow = false;
            _windowBoard = _sizeAtGrab;
        }

        private void DestroyBoard()
        {
            if (_layer != null) Destroy(_layer.gameObject);
            _layer = null;
            _hasLayerId = false;
            _attached = false;
            _dragPart = BoardPart.None;
            CancelResize();
            _hoveredFrame = -1;
            _glow = 0f;
            _handleStrength = 0f;
            if (_frame != null) Destroy(_frame);
            if (_frameMaterial != null) Destroy(_frameMaterial);
            if (_frameMesh != null) Destroy(_frameMesh);
            if (_toolbar != null) _toolbar.Destroy();
            _toolbar = null;
            if (_micDot != null) Destroy(_micDot);
            if (_micMaterial != null) Destroy(_micMaterial);
            if (_micMesh != null) Destroy(_micMesh);
            _frame = null;
            _frameMaterial = null;
            _frameMesh = null;
            _micDot = null;
            _micMaterial = null;
            _micMesh = null;
            if (_punch == null) return;
            Destroy(_punch.GetComponent<Renderer>().sharedMaterial);
            Destroy(_punch);
            _punch = null;
        }
#endif
    }
}
