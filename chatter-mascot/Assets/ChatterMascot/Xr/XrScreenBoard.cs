using Unity.XR.CoreUtils;
using UnityEngine;
#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using ChatterMascot.Net;
using ChatterMascot.Ui;
using Unity.Collections;
using Unity.XR.CompositionLayers;
using Unity.XR.CompositionLayers.Extensions;
using Unity.XR.CompositionLayers.Layers;
using Unity.XR.CompositionLayers.Services;
using UnityEngine.Android;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.CompositionLayers;
using UnityEngine.XR.OpenXR.Features.Android;
using UnityEngine.UI;
#endif

namespace ChatterMascot.Xr
{
    /// <summary>
    /// Mac の画面を、部屋に固定した板（Composition Layer）へ映す。外周の帯をつまんで動かし、角で拡縮できる。
    /// 中身への操作（指す・押す・スクロール）は、板が Mac の操作として送る。
    /// 受信・復号は <c>ScreenReceiver.java</c>、契約は <c>docs/protocol.md</c>「画面の配信」。
    ///
    /// ★ 板は映像が届いている間だけ在る。アプリが前面を離れたら受信とレイヤーを必ず畳む
    ///   （Surface は戻ると作り直されるので、復帰は新しい接続として組み直す）。
    /// ★ 板とキャラクターの前後は、レイヤーの順序と穴あけの quad で合わせる。
    /// </summary>
    public sealed class XrScreenBoard : MonoBehaviour
    {
        private const string JavaClass = "tech.sukima.chattermascot.ScreenReceiver";
        private const string JniClass = "tech/sukima/chattermascot/ScreenReceiver";

        private const float PollSeconds = 0.1f;
        private const float SurfacePollSeconds = 0.5f;
        private const float RetrySeconds = 5f;
        private const float ApprovalToastSeconds = 5f;

        /// <summary>部屋を透かしたまま要求した値が届くのを待つ秒数。</summary>
        private const float DimmingDirectSeconds = 0.25f;

        /// <summary>OPAQUE にして値が届くのを待つ上限の秒数。</summary>
        private const float DimmingHoldSeconds = 0.5f;

        /// <summary>OPAQUE から戻した後、値が落ち着くのを待つ秒数。</summary>
        private const float DimmingSettleSeconds = 0.5f;

        /// <summary>光とハンドルが、指された・外れたに追いつく秒数。</summary>
        private const float GlowFadeSeconds = 0.15f;

        /// <summary>帯を穴あけの板より手前へ浮かせる（同じ深さだと競る）。</summary>
        private const float HandleLiftMeters = 0.005f;

        private const float MicDotRadiusMeters = 0.01f;

        /// <summary>大きさの返事の後、新しい映像を待って灰色を続ける上限の秒数。映像が来なくても灰色のまま残さない。</summary>
        private const float FrameWaitSeconds = 2f;

        /// <summary>マイクの印を、右上の角から斜め外へ離す距離。角の L 字に掛からない位置。</summary>
        private const float MicDotOffsetMeters = 0.04f;

        private const string MicPermission = "android.permission.RECORD_AUDIO";

        /// <summary>灰色の板の canvas の 1 px が何 m か。文字は 1.5m の距離で読める大きさ。</summary>
        private const float GreyPixelMeters = 0.001f;

        private const float GreyAppFontSize = 56f;
        private const float GreyTitleFontSize = 36f;

        private static readonly Color GreyColor = new Color(0.2f, 0.2f, 0.2f, 1f);
        private static readonly Color GreyTitleColor = new Color(0.8f, 0.8f, 0.8f, 1f);

        private static readonly Color MicDotColor = new Color(0.9f, 0.1f, 0.1f, 1f);

        private XROrigin _origin;
        private MascotRunner _runner;

        // 板の位置は最初に出すときに決め、以後のセッションでも保つ。長辺は位置を決め直しても保つ
        private Vector3 _position;
        private Quaternion _rotation;
        private float _longSide = XrBoardRules.DefaultLongSide;

        // 映像の縦横比（高さ / 幅）。繋ぎ直しで変わりうる
        private float _aspect = 1f;

        // ウインドウの共有で大きさを変えられるときの板の大きさ。ポイントから決まり、映像の縦横比には依らない
        private Vector2? _windowBoard;
        private bool _resizingWindow;

        private Vector2 _sizeAtGrab;

        private Vector2 Size => _windowBoard ?? XrBoardRules.Size(_longSide, _aspect);

        // カーソルが最後に指した板上の点（ローカル xy）と、そのフレーム
        private Vector2 _hoverLocal;
        private int _hoveredFrame = -1;

        private BoardPart _dragPart;
        private bool _hasDragBase;
        private BoardDrag _drag;
        private Vector3 _grabPoint;
        private Vector2 _sideAtGrab;
        private float _longSideAtGrab;

        private readonly WaitForSeconds _poll = new WaitForSeconds(PollSeconds);

        public void Begin(XROrigin origin)
        {
            _origin = origin;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!OpenXRRuntime.IsExtensionEnabled("XR_KHR_android_surface_swapchain"))
            {
                Debug.Log("[Mascot] XR screen: XR_KHR_android_surface_swapchain is not enabled, screen board disabled");
                enabled = false;
                return;
            }
            _focused = Application.isFocused;
            _micGranted = Permission.HasUserAuthorizedPermission(MicPermission);
            StartCoroutine(Run());
#else
            enabled = false;
#endif
        }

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

        /// <summary>この端末で部屋を暗くできるか。板が使える状態かには依らない。エディタでは常に false。</summary>
        public bool DimmingSupported
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                if (!_dimmingSupported.HasValue) _dimmingSupported = ProbeDimming();
                return _dimmingSupported.Value;
#else
                return false;
#endif
            }
        }

        /// <summary>減光（0〜1）。板が出ていない間は <paramref name="normal"/>、出ている間は <paramref name="sharing"/> を、その場で効かせる。</summary>
        public void SetDimming(float normal, float sharing)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            _normalDimming = normal;
            _sharingDimming = sharing;
            ApplyDimming(Shown ? sharing : normal);
#endif
        }

        /// <summary>レイが板のどこに当たるか。</summary>
        public BoardPart Pick(Ray ray, out float distance)
        {
            distance = 0f;
            if (!Shown) return BoardPart.None;
            return XrBoardRules.Pick(ray, _position, _rotation, Size, out distance, _windowBoard.HasValue);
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

        /// <summary>
        /// Mac への操作。板が出ている間だけ送り、それ以外は何もしない（受け付けるかは Mac が決める）。
        /// 毎フレーム呼んでよい。
        /// </summary>
        public void SendPointer(Vector2 uv, int buttons)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (Shown) SendJava("pointer", uv.x, uv.y, buttons);
#endif
        }

        public void SendScroll(Vector2 uv, Vector2 delta)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (Shown) SendJava("scroll", uv.x, uv.y, delta.x, delta.y);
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

        private bool _typing;

        /// <summary>入力欄が開いている間は、物理キーボードのキーを Mac へ送らない。</summary>
        public void SetTyping(bool typing)
        {
            if (_typing == typing) return;
            _typing = typing;
#if UNITY_ANDROID && !UNITY_EDITOR
            SendJava("setTyping", typing);
#endif
        }

        public void SendLeave()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (Shown) SendJava("leave");
#endif
        }

        // ── 共有するウインドウを選ぶ（→ docs/protocol.md「共有するウインドウを選ぶ」）。エディタでは何もしない ──

        /// <summary>ホストとの繋がり。毎フレーム呼んでよい。</summary>
        public ShareLink Link
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return XrShareRules.LinkOf(QueryJava<int>("state"));
#else
                return ShareLink.Disconnected;
#endif
            }
        }

        /// <summary>ホストが送ったアプリとウインドウの一覧（JSON）。届いていなければ null。</summary>
        public string WindowList
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return QueryJava<string>("windowList");
#else
                return null;
#endif
            }
        }

        /// <summary>一覧が届くたびに変わる。一覧が無ければ 0。</summary>
        public int WindowListVersion
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return QueryJava<int>("windowListVersion");
#else
                return 0;
#endif
            }
        }

        /// <summary>一覧を求める・求めるのをやめる。繋ぎ直しても、求めている間は求め直される。</summary>
        public void RequestWindowList(bool open)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            SendJava("requestList", open);
#endif
        }

        public void ShareWindow(long id)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            SendJava("shareWindow", id);
#endif
        }

        /// <summary>ホストにアプリを開かせ、現れたウインドウの共有を始めさせる。結果は <see cref="HelloCount"/> の変化で知る。</summary>
        public void OpenApp(string app)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            SendJava("openApp", app);
#endif
        }

        /// <summary>映像の始まり（hello）を受けるたびに増える。同じ大きさの共有を始め直しても変わる。</summary>
        public int HelloCount
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return QueryJava<int>("helloCount");
#else
                return 0;
#endif
            }
        }

        public void StopShare()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            SendJava("stopShare");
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
        public void Drag(Ray ray)
        {
            if (!Shown || _dragPart == BoardPart.None || _origin.Camera == null) return;
            var head = _origin.Camera.transform.position;

            if (_dragPart == BoardPart.Edge)
            {
                if (!_hasDragBase)
                {
                    _hasDragBase = BoardDrag.TryBegin(ray, head, _position, out _drag);
                    return;
                }
                if (!_drag.TryMove(ray, head, out var position, out var rotation)) return;
                _position = position;
                _rotation = rotation;
            }
            else
            {
                if (!XrBoardRules.TryPlanePoint(ray, _position, _rotation, out var point)) return;
                if (!_hasDragBase)
                {
                    _grabPoint = point;
                    _longSideAtGrab = _longSide;
                    _sizeAtGrab = Size;
                    _resizingWindow = _windowBoard.HasValue;
                    _sideAtGrab = XrBoardRules.SideOf(
                        Quaternion.Inverse(_rotation) * (point - _position), _sizeAtGrab);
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
            if (!_resizingWindow) return;
            _resizingWindow = false;
            var points = XrBoardRules.PointsFromMeters(_windowBoard.Value);
            Debug.Log($"[Mascot] XR screen: requesting window size {points.x}x{points.y}");
#if UNITY_ANDROID && !UNITY_EDITOR
            _awaitingSize = true;
            SendJava("windowSize", points.x, points.y);
#endif
        }

        /// <summary>
        /// 位置を今の視点の正面へ戻す。大きさは保つ。出ていなければ、次に出すときに決め直す。
        /// </summary>
        public void ResetPosition()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            _dragPart = BoardPart.None;
            CancelResize();
            if (!Shown || _origin.Camera == null)
            {
                _hasPose = false;
                if (Shown) Apply();
                return;
            }
            var camera = _origin.Camera.transform;
            (_position, _rotation) = XrBoardRules.InitialPose(camera.position, camera.forward);
            Apply();
            LogPose("position reset");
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
            Debug.Log($"[Mascot] XR screen: {what} distance={toBoard.magnitude:F3} " +
                      $"elevation={XrBoardRules.Elevation(toBoard):F1} size={Size.x:F3}x{Size.y:F3}");
        }

        /// <summary>覚えている Mac の証明書の指紋を忘れる（Mac を入れ替えたときに繋ぎ直せるようにする）。</summary>
        public static void ForgetMac()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            _certToasted = false;
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var java = new AndroidJavaClass(JavaClass))
                {
                    java.CallStatic("forgetMac", activity);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Mascot] XR screen: could not forget the Mac: " + e.Message);
            }
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private static bool _certToasted;

        // 毎フレーム呼ぶ送信用。呼び出しのたびに作らない
        private static AndroidJavaClass _inputReceiver;

        private int _videoWidth;
        private int _videoHeight;
        private bool _hasPose;
        private float _normalDimming;
        private float _sharingDimming;
        private bool? _dimmingSupported;
        private float[] _dimmingLevels = Array.Empty<float>();
        private float _dimmingTarget;
        private bool _dimmingRunning;
        private bool _focused = true;
        private bool _retryNow;
        private CompositionLayer _layer;
        private int _layerId;
        private bool _hasLayerId;
        private GameObject _punch;
        private ShareWindowInfo _window;

        // 離して大きさを送ってから、次の hello が届くまで
        private bool _awaitingSize;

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

        // マイクの許可は、起動のたびに 1 回しか求めない。ダイアログがフォーカスを奪うと接続が畳まれ、
        // 繋ぎ直しのたびに Mac が再び求めるので、拒否を覚えておかないとダイアログが繰り返される。
        // コールバックは別スレッドから来うるので、フラグを立てるだけにする
        private volatile bool _micGranted;
        private volatile bool _micDenied;
        private bool _micAsked;
        private bool _micDeniedToasted;
        private bool _micAllowedSent;
        private bool _micActive;
        private bool _micIndicator;
        private GameObject _micDot;
        private Material _micMaterial;
        private Mesh _micMesh;

        private void OnApplicationFocus(bool hasFocus)
        {
            _focused = hasFocus;
            if (hasFocus)
            {
                // 離れている間に値が保たれる保証は無いので、戻ってきたら今の状態の値を要求し直す
                ApplyDimming(Shown ? _sharingDimming : _normalDimming);
                _retryNow = true;
                // 設定アプリで後から許可されることがあるので、戻ってきたら読み直す
                if (!_micGranted) _micGranted = Permission.HasUserAuthorizedPermission(MicPermission);
                return;
            }
            Receiver("stop");
            HideBoard();
        }

        private void OnDestroy()
        {
            Receiver("stop");
            DestroyBoard();
            DestroyGrey();
        }

        private IEnumerator Run()
        {
            while (true)
            {
                // 接続先は発見や再ペアリングで、通知なしに変わる。試行のたびに読み直す
                while (!_focused || !Connected()) yield return _poll;

                _retryNow = false;
                if (ServerUrl.ToScreenEndpoint(_runner.ServerUrl, out var host, out var port))
                    yield return Session(host, port);

                Receiver("stop");
                HideBoard();
                _micActive = false;
                _micIndicator = false;

                // ponytail: Mac が待ち受けていない間（共有していない・待機の設定が切れている）は、
                // 開始を知らせる経路が無いので一定間隔で繋ぎに行く。上げるなら mDNS の広告で開始を知らせる
                var waited = 0f;
                while (waited < RetrySeconds && !_retryNow)
                {
                    waited += Time.unscaledDeltaTime;
                    yield return null;
                }
            }
        }

        private bool Connected()
        {
            if (_runner == null) _runner = FindFirstObjectByType<MascotRunner>();
            return _runner != null && _runner.ConnectedOnce;
        }

        private IEnumerator Session(string host, int port)
        {
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var java = new AndroidJavaClass(JavaClass))
            {
                java.CallStatic("start", activity, host, port);
            }

            var nextApprovalToastAt = 0f;
            var attached = false;
            var nextSurfaceAt = 0f;
            while (_focused)
            {
                yield return _poll;

                // 終了の競合で偽の「やめた」を出さないよう、状態より先に読む（切断では先に音が止まる）
                var micNow = Receiver<bool>("micActive");
                var state = Receiver<int>("state");
                if (state == ScreenState.Idle) yield break;
                if (state == ScreenState.CertMismatch)
                {
                    if (!_certToasted)
                    {
                        _certToasted = true;
                        DeviceToast.Show(UiText.For(Application.systemLanguage).XrScreenCertChanged);
                    }
                    yield break;
                }

                UpdateMicState(micNow);
                RequestMicPermission();

                // トーストは数秒で消えるが Mac のダイアログは答えるまで残るので、いつでも比べられるように出し直す
                if (state == ScreenState.WaitingApproval && Time.unscaledTime >= nextApprovalToastAt)
                {
                    nextApprovalToastAt = Time.unscaledTime + ApprovalToastSeconds;
                    DeviceToast.Show(UiText.For(Application.systemLanguage).XrScreenApprove(Receiver<string>("confirmCode")));
                }

                // 映像が無い間は板を出さない（接続と音は保たれる）
                if (state != ScreenState.Ready && state != ScreenState.Streaming)
                {
                    if (_layer != null) HideBoard();
                    attached = false;
                    continue;
                }

                if (_awaitingFrame && (Time.unscaledTime >= _awaitingFrameUntil || Receiver<bool>("frameShown")))
                {
                    _awaitingFrame = false;
                    Apply();
                }

                var hello = Receiver<int>("helloCount");
                if (hello != _seenHello)
                {
                    _seenHello = hello;
                    _helloPending = true;
                }
                if (_layer != null && _helloPending) ApplyHello();

                // 解像度が変わったときも、受信側が Surface を手放して求め直す（→ 下で板を作り直す）
                if (!Receiver<bool>("wantsSurface")) continue;
                if (Time.unscaledTime < nextSurfaceAt) continue;

                // 受信側が手放した Surface に属する板は、作り直す（姿勢と減光は保たれる）
                // ★ 作るのは次の回にする。壊した板の重なり順はフレームの終わりまで空かず、同じフレームで作ると
                //   新しい板が手前の順に置かれて、灰色の板やキャラを覆う
                if (attached)
                {
                    DestroyBoard();
                    attached = false;
                    continue;
                }

                if (_layer == null)
                {
                    // 作った直後は Surface がまだ無く、取りに行くとエラーログが出る
                    if (BuildBoard(Receiver<int>("width"), Receiver<int>("height")))
                        nextSurfaceAt = Time.unscaledTime + SurfacePollSeconds;
                    continue;
                }
                if (!_hasLayerId) _hasLayerId = CompositionLayerManager.TryGetLayerId(_layer, out _layerId);
                if (!_hasLayerId) continue;

                // 取れるまで呼ぶとエラーログが出るので、間隔を空ける
                var surface = OpenXRLayerUtility.GetLayerAndroidSurfaceObject(_layerId);
                if (surface == IntPtr.Zero)
                {
                    nextSurfaceAt = Time.unscaledTime + SurfacePollSeconds;
                    continue;
                }
                AttachSurface(surface);
                attached = true;
            }
        }

        /// <summary>
        /// hello の <c>window</c> に板を合わせる。決まっていない（<c>held</c> でない）ときは、板の長辺のまま
        /// ウインドウの大きさを決めてホストへ頼む。つまんでいる最中は、離した後の hello に任せる。
        /// </summary>
        private void ApplyHello()
        {
            _helloPending = false;
            var info = XrBoardRules.ParseWindow(Receiver<string>("windowInfo"));
            // つまんでいる間は、離した後の返事に任せる。ただし大きさを変えられない共有に替わったら、送っても返事が来ないのでやめる
            if (_resizingWindow && info != null && info.resizable) return;
            var answered = _awaitingSize;
            _resizingWindow = false;
            _awaitingSize = false;
            _awaitingFrame = false;
            _window = info;
            if (info == null || !info.resizable)
            {
                _windowBoard = null;
                Apply();
                return;
            }

            if (info.held)
            {
                _windowBoard = XrBoardRules.MetersFromPoints(info.width, info.height);
                _awaitingFrame = answered && !Receiver<bool>("frameShown");
                _awaitingFrameUntil = Time.unscaledTime + FrameWaitSeconds;
            }
            else
            {
                var points = XrBoardRules.InitialWindowPoints(_longSide, info.width, info.height);
                _windowBoard = XrBoardRules.MetersFromPoints(points.x, points.y);
                Debug.Log($"[Mascot] XR screen: requesting window size {points.x}x{points.y}");
                SendJava("windowSize", points.x, points.y);
            }
            _longSide = Mathf.Max(_windowBoard.Value.x, _windowBoard.Value.y);
            Apply();
        }

        private bool BuildBoard(int width, int height)
        {
            if (width <= 0 || height <= 0) return false;
            _videoWidth = width;
            _videoHeight = height;
            _aspect = (float)height / width;
            if (_helloPending) ApplyHello();
            if (!_hasPose)
            {
                var camera = _origin.Camera;
                if (camera == null) return false;
                (_position, _rotation) = XrBoardRules.InitialPose(camera.transform.position, camera.transform.forward);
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
            layer.Order = -1;
            go.transform.SetPositionAndRotation(_position, _rotation);
            go.SetActive(true);
            _layer = layer;
            _hasLayerId = false;

            _punch = GameObject.CreatePrimitive(PrimitiveType.Quad);
            _punch.name = "ScreenBoardPunch";
            Destroy(_punch.GetComponent<Collider>());
            _punch.GetComponent<Renderer>().sharedMaterial = new Material(Resources.Load<Shader>("ScreenPunch"));

            BuildFrame();
            BuildMicDot();
            Apply();
            ApplyDimming(_sharingDimming);

            Debug.Log($"[Mascot] XR screen: board shown {width}x{height} order={_layer.Order}");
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

        // 印は、マイクを使っているアプリがこの板の上にあるときだけ。無いときは通知だけにする
        private void UpdateMicState(bool active)
        {
            if (active != _micActive)
            {
                _micActive = active;
                var text = UiText.For(Application.systemLanguage);
                DeviceToast.Show(active ? text.XrMicOn : text.XrMicOff);
            }
            _micIndicator = active && Receiver<bool>("micIndicator");
        }

        private void BridgeMic()
        {
            if (_micGranted && !_micAllowedSent)
            {
                _micAllowedSent = true;
                using (var java = new AndroidJavaClass(JavaClass)) java.CallStatic("setMicAllowed", true);
            }

            if (_micDenied && !_micDeniedToasted)
            {
                _micDeniedToasted = true;
                DeviceToast.Show(UiText.For(Application.systemLanguage).XrMicPermissionDenied);
            }
        }

        // 許可の確認は 1 実行につき 1 回だけ。JNI を毎フレーム呼ばないよう、セッションの監視から呼ぶ
        private void RequestMicPermission()
        {
            if (_micGranted || _micAsked || !_focused || !Receiver<bool>("micRequested")) return;
            _micAsked = true;
            var callbacks = new PermissionCallbacks();
            callbacks.PermissionGranted += _ => _micGranted = true;
            callbacks.PermissionDenied += _ =>
            {
                Debug.LogWarning("[Mascot] XR screen: microphone permission was denied");
                _micDenied = true;
            };
            Permission.RequestUserPermission(MicPermission, callbacks);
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

        // 光とハンドルは、カーソルがこのフレームで板を指していたかで、ここで一度だけ決める
        private void LateUpdate()
        {
            BridgeMic();
            if (_micDot != null)
            {
                var micVisible = _micActive && _micIndicator;
                if (micVisible != _micDot.activeSelf) _micDot.SetActive(micVisible);
            }

            var pointed = _layer != null && _hoveredFrame == Time.frameCount;
            var near = false;
            if (pointed && XrBoardRules.TryNearHandle(_hoverLocal, Size, _windowBoard.HasValue, out var handleSign))
            {
                near = true;
                _handleSign = handleSign;
            }

            var step = Time.unscaledDeltaTime / GlowFadeSeconds;
            _glow = Mathf.MoveTowards(_glow, pointed ? 1f : 0f, step);
            _handleStrength = Mathf.MoveTowards(_handleStrength, near ? 1f : 0f, step);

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

        private void HideBoard()
        {
            _windowBoard = null;
            _window = null;
            _awaitingSize = false;
            _awaitingFrame = false;
            _resizingWindow = false;
            if (_layer != null) ApplyDimming(_normalDimming);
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
            _dragPart = BoardPart.None;
            CancelResize();
            _hoveredFrame = -1;
            _glow = 0f;
            _handleStrength = 0f;
            if (_frame != null) Destroy(_frame);
            if (_frameMaterial != null) Destroy(_frameMaterial);
            if (_frameMesh != null) Destroy(_frameMesh);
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

        private bool ProbeDimming()
        {
            var supported = false;
            try
            {
                supported = OpenXRRuntime.IsExtensionEnabled(XrSeeThroughBlendFeature.DimmingExtension)
                    && !ARCameraFeature.TryGetGlobalDimmingLevel().status.IsError();
                if (supported)
                {
                    var levels = ARCameraFeature.TryGetSupportedDimmingLevels(Allocator.Temp);
                    if (!levels.status.IsError())
                    {
                        _dimmingLevels = levels.value.ToArray();
                        levels.value.Dispose();
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Mascot] XR screen: could not check dimming support: " + e.Message);
            }
            Debug.Log($"[Mascot] XR screen: dimming supported={supported} levels={string.Join(", ", Array.ConvertAll(_dimmingLevels, l => l.ToString("F4")))}");
            return supported;
        }

        private void ApplyDimming(float level)
        {
            if (!DimmingSupported) return;
            _dimmingTarget = level;
            if (_dimmingRunning) return;
            _dimmingRunning = true;
            StartCoroutine(ApplyDimmingRun());
        }

        // ランタイムによっては、部屋を透かすモードの間は減光の要求を無視する。OPAQUE の間に届けた値は、戻しても残る。
        // OPAQUE の途中で値を変えると届かないことがあるので、次の値は、今の値を届けて戻してから要求する
        private IEnumerator ApplyDimmingRun()
        {
            var level = _dimmingTarget;
            var held = false;
            var retried = false;
            RequestDimming(level);
            yield return WaitForDimming(level, DimmingDirectSeconds);

            // 戻した後にも値は変わる（システムが上書きする）。点滅を繰り返さないよう、掛け直しは 1 回だけ
            while (level == _dimmingTarget)
            {
                if (!DimmingReached(level, out _))
                {
                    held = true;
                    XrSeeThroughBlendFeature.HoldOpaque(true);
                    yield return WaitForDimming(level, DimmingHoldSeconds);
                    XrSeeThroughBlendFeature.HoldOpaque(false);
                }
                yield return new WaitForSecondsRealtime(DimmingSettleSeconds);
                if (retried || DimmingReached(level, out _)) break;
                retried = true;
            }

            DimmingReached(level, out var current);
            Debug.Log($"[Mascot] XR screen: dimming requested={level:F2} current={current:F2} heldOpaque={held} retried={retried}");
            _dimmingRunning = level != _dimmingTarget;
            if (_dimmingRunning) StartCoroutine(ApplyDimmingRun());
        }

        private IEnumerator WaitForDimming(float level, float seconds)
        {
            var deadline = Time.unscaledTime + seconds;
            while (Time.unscaledTime < deadline && !DimmingReached(level, out _)) yield return null;
        }

        private static void RequestDimming(float level)
        {
            // セッションを畳む途中では例外になりうる。減光の失敗で後始末を止めない
            try
            {
                var status = ARCameraFeature.TryRequestGlobalDimmingLevel(level);
                if (status.IsError()) Debug.LogWarning($"[Mascot] XR screen: dimming request failed: {status.statusCode}");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Mascot] XR screen: dimming request failed: " + e.Message);
            }
        }

        private bool DimmingReached(float level, out float current)
        {
            current = 0f;
            try
            {
                var result = ARCameraFeature.TryGetGlobalDimmingLevel();
                if (result.status.IsError()) return false;
                current = result.value;
                return XrBoardRules.DimmingReached(current, level, _dimmingLevels);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Mascot] XR screen: could not read the dimming level: " + e.Message);
                return false;
            }
        }

        private static void AttachSurface(IntPtr surface)
        {
            var cls = AndroidJNI.FindClass(JniClass);
            if (cls == IntPtr.Zero)
            {
                Debug.LogError("[Mascot] XR screen: ScreenReceiver class not found");
                return;
            }
            try
            {
                var method = AndroidJNI.GetStaticMethodID(cls, "attachSurface", "(Ljava/lang/Object;)V");
                var args = new jvalue[1];
                args[0].l = surface;
                AndroidJNI.CallStaticVoidMethod(cls, method, args);
            }
            finally
            {
                AndroidJNI.DeleteLocalRef(cls);
            }
        }

        private static void Receiver(string method)
        {
            using (var java = new AndroidJavaClass(JavaClass)) java.CallStatic(method);
        }

        private static void SendJava(string method, params object[] args)
        {
            if (_inputReceiver == null) _inputReceiver = new AndroidJavaClass(JavaClass);
            _inputReceiver.CallStatic(method, args);
        }

        private static T QueryJava<T>(string method)
        {
            if (_inputReceiver == null) _inputReceiver = new AndroidJavaClass(JavaClass);
            return _inputReceiver.CallStatic<T>(method);
        }

        private static T Receiver<T>(string method)
        {
            using (var java = new AndroidJavaClass(JavaClass)) return java.CallStatic<T>(method);
        }

        /// <summary><c>ScreenReceiver</c> の状態定数。</summary>
        private static class ScreenState
        {
            public const int Idle = 0;
            public const int WaitingApproval = 2;
            public const int Ready = 3;
            public const int Streaming = 4;
            public const int CertMismatch = 5;
        }
#endif
    }
}
