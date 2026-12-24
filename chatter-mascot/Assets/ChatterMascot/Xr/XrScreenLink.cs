using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;
#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using System.Collections;
using System.Linq;
using ChatterMascot.Net;
using ChatterMascot.Ui;
using Unity.Collections;
using UnityEngine.Android;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features.Android;
#endif

namespace ChatterMascot.Xr
{
    /// <summary>
    /// Mac の画面の配信への接続と、映像ごとの板（<see cref="XrScreenBoard"/>）の集まり。origin に 1 つ置く。
    /// 接続・承認・マイク・減光・共有の選択・物理キーボードの送り先を持ち、板の作成と破棄を受信側の番号に合わせる。
    /// 受信・復号は <c>ScreenReceiver.java</c>、契約は <c>docs/protocol.md</c>「画面の配信」。
    ///
    /// ★ アプリが前面を離れたら受信と板を必ず畳む（Surface は戻ると作り直されるので、
    ///   復帰は新しい接続として組み直す）。
    /// </summary>
    public sealed class XrScreenLink : MonoBehaviour
    {
        private const float PollSeconds = 0.1f;
        private const float RetrySeconds = 5f;
        private const float ApprovalToastSeconds = 5f;

        /// <summary>
        /// 最初の板のレイヤーの重なり順。キャラクターより奥。以後、板に割り当てる値はここから減らし続け、
        /// 使った値を二度と使わない（レイヤーは、ほかのレイヤーが使っている値には変えられないため）。
        /// </summary>
        private const int FirstBoardOrder = -1;

        /// <summary>部屋を透かしたまま要求した値が届くのを待つ秒数。</summary>
        private const float DimmingDirectSeconds = 0.25f;

        /// <summary>OPAQUE にして値が届くのを待つ上限の秒数。</summary>
        private const float DimmingHoldSeconds = 0.5f;

        /// <summary>OPAQUE から戻した後、値が落ち着くのを待つ秒数。</summary>
        private const float DimmingSettleSeconds = 0.5f;

        private const string MicPermission = "android.permission.RECORD_AUDIO";

        private XROrigin _origin;

        private readonly List<XrScreenBoard> _boards = new List<XrScreenBoard>();

        // まとめて動かしている板（_groupDrag の姿勢と同じ並び）
        private readonly List<XrScreenBoard> _groupBoards = new List<XrScreenBoard>();
        private BoardGroupDrag _groupDrag;
        private readonly XrKeyTarget _keyTarget = new XrKeyTarget();

        // 板が 1 枚も無くなったとき、並びの正面（手で動かした板があれば最後の板）の姿勢を覚えて、次に出す板へ引き継ぐ。
        // 起動している間だけ保つ
        private bool _hasRememberedPose;
        private Vector3 _rememberedPosition;
        private Quaternion _rememberedRotation;

        // 接続ごと畳んだ板の姿勢と長辺を番号ごとに覚え、繋ぎ直して同じ番号が戻ったときに元の位置と大きさで出す。
        // 共有が終わって畳んだ板は覚えない
        private readonly Dictionary<int, SavedBoard> _savedBoards = new Dictionary<int, SavedBoard>();

        // 接続ごと畳む前の並びの順（番号）。繋ぎ直して板が戻ったとき、この順に並べ直す
        private List<int> _savedOrder = new List<int>();

        private readonly struct SavedBoard
        {
            public readonly Vector3 Position;
            public readonly Quaternion Rotation;
            public readonly float LongSide;

            public SavedBoard(Vector3 position, Quaternion rotation, float longSide)
            {
                Position = position;
                Rotation = rotation;
                LongSide = longSide;
            }
        }

        // ウインドウ ID ごとの長辺・大きさ。起動している間だけ保つ。ChatterAgent を起動し直しても ID は変わらないので、接続ごとには捨てない。
        // ID は Mac を起動し直すと振り直されるので、アプリ名が同じときだけ使う。共有が終わった板も、接続ごと畳んだ板も書き込む
        private readonly Dictionary<long, WindowMemory> _windowMemory = new Dictionary<long, WindowMemory>();

        // アプリごとに保存する大きさ。アプリを終了しても残す
        private const string AppSizesKey = "chatterMascot.xrAppWindowSizes";
        private Dictionary<string, Vector2Int> _appSizes;

        // 前回の共有の板のウインドウ ID とアプリ名（並びの順）。アプリを終了しても残す。null は未読み込み
        private const string LastSharesKey = "chatterMascot.xrLastShares";
        private IReadOnlyList<(long Id, string App)> _lastShares;

        // 手のひらで全部やめた後は、板が減っていく途中の状態で控えを上書きしない
        private bool _stoppedByPalm;

        // 自動の並びの正面の点（世界座標）。null なら手で動かした板があり、自動では並べ直さない
        private Vector3? _front;

        // ディスプレイの共有の板が最後に持っていた長辺。hello はディスプレイを名乗らないので、映像の大きさで引く。起動している間だけ保つ
        private readonly Dictionary<Vector2Int, float> _displayLongSides = new Dictionary<Vector2Int, float>();

        internal sealed class WindowMemory
        {
            public string App = "";
            public float LongSide;

            /// <summary>大きさを変えられるウインドウの大きさ（ポイント）。無ければ 0。</summary>
            public Vector2Int Points;
        }

        // 板の世界での大きさに掛ける倍率。板が持つ大きさ・覚えた大きさは倍率 1 の単位のまま保つ
        private float _screenScale = 1f;

        internal float ScreenScale => _screenScale;

        private readonly WaitForSeconds _poll = new WaitForSeconds(PollSeconds);

        /// <summary>出ている板。並びの順で、先頭が中心の板。</summary>
        public IReadOnlyList<XrScreenBoard> Boards => _boards;

        /// <summary>配置・数・記憶の対象になる板の数。一時的な板は数えない。</summary>
        internal int PlacedCount => _boards.FindAll(b => !b.IsTransient).Count;

        /// <summary>一時的でない板のうち、視点に最も近い板までの距離。姿勢の決まった板が無ければ無限大。</summary>
        internal float NearestPlacedDistance(Vector3 viewer)
        {
            var nearest = float.PositiveInfinity;
            foreach (var board in _boards)
            {
                if (board.IsTransient || !board.TryGetPose(out var position, out _)) continue;
                nearest = Mathf.Min(nearest, Vector3.Distance(viewer, position));
            }
            return nearest;
        }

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

        /// <summary>板の表示の倍率。今出ている板にもすぐ効かせる。0 以下と NaN は 1 とみなす。</summary>
        public void SetScreenScale(float scale)
        {
            if (!(scale > 0f) || float.IsInfinity(scale)) scale = 1f;
            if (Mathf.Approximately(scale, _screenScale)) return;
            Debug.Log($"[Mascot] XR screen: scale {_screenScale:F2} -> {scale:F2}");
            _screenScale = scale;
            foreach (var board in _boards) board.ApplyScale();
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

        /// <summary>
        /// 設定の減光（0〜1）を覚える。掛けるのは、0 より大きく、出ている板が 1 枚以上の間だけで、
        /// 握っている間は次のフレームで目標を決め直す。0 のときはグラス本体の減光に任せる。
        /// </summary>
        public void SetDimming(float level)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            _dimmingSetting = level;
#endif
        }

        private bool _typing;

        /// <summary>入力欄が開いている間は、物理キーボードのキーを Mac へ送らない。</summary>
        public void SetTyping(bool typing)
        {
            if (_typing == typing) return;
            _typing = typing;
#if UNITY_ANDROID && !UNITY_EDITOR
            XrScreenJava.Send("setTyping", typing);
#endif
        }

        // ── 共有するウインドウを選ぶ（→ docs/protocol.md「共有するウインドウを選ぶ」）。エディタでは何もしない ──

        /// <summary>ホストの画面を暗くする設定の現在値。ホストが伝えてくるまでは <c>null</c>。毎フレーム呼んでよい。</summary>
        public bool? HostDim
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                var value = XrScreenJava.Query<int>("hostDim");
                return value < 0 ? (bool?)null : value != 0;
#else
                return null;
#endif
            }
        }

        /// <summary>ホストに設定の変更を頼む。反映は <see cref="HostDim"/> が追いかける。</summary>
        public void SetHostDim(bool on)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            XrScreenJava.Send("setHostDim", on);
#endif
        }

        /// <summary>ホストとの繋がり。毎フレーム呼んでよい。</summary>
        public ShareLink Link
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return XrShareRules.LinkOf(XrScreenJava.Query<int>("state"));
#else
                return ShareLink.Disconnected;
#endif
            }
        }

        /// <summary>ホストが送ったアプリ・ウインドウ・ディスプレイの一覧（JSON）。届いていなければ null。</summary>
        public string WindowList
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return XrScreenJava.Query<string>("windowList");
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
                return XrScreenJava.Query<int>("windowListVersion");
#else
                return 0;
#endif
            }
        }

        /// <summary>一覧を求める・求めるのをやめる。繋ぎ直しても、求めている間は求め直される。</summary>
        public void RequestWindowList(bool open)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            XrScreenJava.Send("requestList", open);
#endif
        }

        public void ShareWindow(long id)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            XrScreenJava.Send("shareWindow", id);
#endif
        }

        /// <summary>ディスプレイの共有を依頼する。ホストがウインドウの板を閉じるので、先に控える。</summary>
        public void ShareDisplay(long id)
        {
            RememberShares();
#if UNITY_ANDROID && !UNITY_EDITOR
            XrScreenJava.Send("shareDisplay", id);
#endif
        }

        /// <summary>前回の共有の板のウインドウ ID とアプリ名。並びの順。毎フレーム呼んでよい。</summary>
        public IReadOnlyList<(long Id, string App)> LastShares =>
            _lastShares ??= XrShareRules.ParseLastShares(PlayerPrefs.GetString(LastSharesKey, ""));

        /// <summary>映像の大きさが <paramref name="video"/> のディスプレイの共有の板が、最初に取る長辺。</summary>
        internal float DisplayLongSide(Vector2Int video) =>
            _displayLongSides.TryGetValue(video, out var longSide) ? longSide : XrBoardRules.DefaultDisplayLongSide(video);

        internal void RememberDisplay(Vector2Int video, float longSide) => _displayLongSides[video] = longSide;

        /// <summary>保存した大きさ、ウインドウ ID で覚えたもの、ディスプレイの長辺を全部忘れる。</summary>
        public void ForgetSizes()
        {
            PlayerPrefs.DeleteKey(AppSizesKey);
            PlayerPrefs.DeleteKey(LastSharesKey);
            PlayerPrefs.Save();
            _appSizes = null;
            _windowMemory.Clear();
            _displayLongSides.Clear();
            _lastShares = new (long, string)[0];
        }

        /// <summary>出ている板のウインドウ ID を控えてから、共有を全部やめる。</summary>
        public void StopAllSharesRemembering()
        {
            RememberShares();
            _stoppedByPalm = true;
            StopAllShares();
        }

        /// <summary>出ている板のウインドウを前回の共有として控える。1 つも無ければ前の控えを保つ。</summary>
        private void RememberShares()
        {
            var windows = new List<(long, string)>();
            foreach (var board in _boards)
            {
                if (board.WindowId > 0 && !board.IsTransient) windows.Add((board.WindowId, board.WindowApp));
            }
            if (windows.Count == 0) return;

            _lastShares = windows;
            PlayerPrefs.SetString(LastSharesKey, XrShareRules.SerializeLastShares(windows));
            PlayerPrefs.Save();
        }

        /// <summary>
        /// ウインドウをまとめて共有する依頼を 1 回送る。戻る板は、畳んだ板の姿勢を引き継がず今の正面に出る。
        /// ディスプレイの共有からの切り替えでは、閉じる板の並びの正面を引き継ぐ。
        /// </summary>
        public void ResumeShares(long[] ids)
        {
            ForgetPlaces();
#if UNITY_ANDROID && !UNITY_EDITOR
            XrScreenJava.Send("shareWindows", ids);
#endif
        }

        /// <summary>畳んだ板の姿勢と並びの順を忘れる。次に出す板は今の正面に出る。</summary>
        private void ForgetPlaces()
        {
            _hasRememberedPose = false;
            _savedBoards.Clear();
            _savedOrder.Clear();
        }

        /// <summary>ID で覚えたもの。アプリ名が違うときは、別のウインドウに当たっているので無いものとする。</summary>
        internal bool TryRecall(ShareWindowInfo info, out WindowMemory memory) =>
            _windowMemory.TryGetValue(info.id, out memory) && memory.App == info.app;

        /// <summary>覚えた大きさ → アプリで保存した大きさ（通常のウインドウだけ）→ 板の長辺のままウインドウの縦横比、の順に決める。</summary>
        internal Vector2Int ChooseWindowPoints(ShareWindowInfo info, float longSide)
        {
            var remembered = TryRecall(info, out var memory) ? memory.Points : default;
            Vector2Int saved = default;
            if (info.standard && info.app.Length > 0) AppSizes().TryGetValue(info.app, out saved);
            return XrBoardRules.ChooseWindowPoints(remembered, saved, longSide, info.width, info.height);
        }

        /// <summary>XR でつまんで決めた大きさが返事で確定した。ウインドウ ID とアプリごとに覚える。</summary>
        internal void NoteWindowSize(ShareWindowInfo info)
        {
            var points = new Vector2Int(info.width, info.height);
            if (info.id > 0) Memory(info.id, info.app).Points = points;
            if (!info.standard || info.app.Length == 0) return;
            var sizes = AppSizes();
            if (sizes.TryGetValue(info.app, out var current) && current == points) return;
            sizes[info.app] = points;
            PlayerPrefs.SetString(AppSizesKey, XrAppSizes.Serialize(sizes));
            PlayerPrefs.Save();
        }

        private Dictionary<string, Vector2Int> AppSizes() =>
            _appSizes ??= XrAppSizes.Parse(PlayerPrefs.GetString(AppSizesKey, ""));

        private WindowMemory Memory(long id, string app)
        {
            if (!_windowMemory.TryGetValue(id, out var memory) || memory.App != app)
            {
                _windowMemory[id] = memory = new WindowMemory { App = app };
            }
            return memory;
        }

        /// <summary>ホストにアプリを開かせ、現れたウインドウの共有を始めさせる。結果は <see cref="BoardsAppeared"/> の変化で知る。</summary>
        public void OpenApp(string app)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            XrScreenJava.Send("openApp", app);
#endif
        }

        /// <summary>新しく現れた板の数。繋ぎ直しで戻った板と一時的な板は数えない（最初の hello で数える）。アプリを開いた結果はこの変化で知る。</summary>
        public int BoardsAppeared { get; private set; }

        internal void CountAppeared() => BoardsAppeared++;

        /// <summary>その番号の共有だけやめる。板は、ホストが映像を終えたときに畳まれる。</summary>
        public void StopShare(int stream)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            XrScreenJava.Send("stopShare", stream);
#endif
        }

        /// <summary>共有を全部やめる。</summary>
        public void StopAllShares()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            XrScreenJava.Send("stopAllShares");
#endif
        }

        /// <summary>
        /// 出ている板を、今の視点の正面を中心に、同じ距離で並べ直す（<see cref="XrBoardLayout.Row"/>）。大きさは保つ。
        /// 板が無ければ、覚えた姿勢を忘れて、次に出すときに決め直す。
        /// </summary>
        public void ResetPosition()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            var shown = _boards.FindAll(b => !b.IsTransient && b.Shown && b.TryGetPose(out _, out _));
            foreach (var board in _boards)
            {
                if (!board.IsTransient && !shown.Contains(board)) board.ForgetPose();
            }
            if (PlacedCount == 0) ForgetPlaces();

            var camera = _origin.Camera;
            if (shown.Count == 0 || camera == null) return;

            _front = XrBoardRules.InitialPose(camera.transform.position, camera.transform.forward).position;
            var sizes = new List<Vector2>(shown.Count);
            foreach (var board in shown) sizes.Add(board.BoardSize);
            var poses = XrBoardLayout.Row(camera.transform.position, camera.transform.forward, sizes);

            // 並べる枠を超えた板は動かさない
            for (var i = 0; i < poses.Length; i++) shown[i].PlaceAt(poses[i].position, poses[i].rotation, "position reset");
            ArrangeLayers();
#endif
        }

        /// <summary>
        /// その板を並びの先頭（中心）へ移し、ほかの板の並びはそのままに、その板の今の向き・仰角・距離を基準に
        /// 並べ直す（<see cref="XrBoardLayout.Arrange"/>）。中心の板はその場に残り、ほかの板は同じ距離で周りに並ぶ。
        /// 並べ替えた順は残るので、その後のリセットと板を足すときの枠もこの順に従う。
        /// </summary>
        internal void BringToCenter(XrScreenBoard board)
        {
            if (board.IsTransient || !_boards.Remove(board)) return;
            _boards.Insert(0, board);
#if UNITY_ANDROID && !UNITY_EDITOR
            var shown = _boards.FindAll(b => !b.IsTransient && b.Shown && b.TryGetPose(out _, out _));
            var camera = _origin.Camera;
            if (shown.Count == 0 || camera == null || shown[0] != board) return;

            var viewer = camera.transform.position;
            board.TryGetPose(out var centerPosition, out _);
            var sizes = new List<Vector2>(shown.Count);
            foreach (var b in shown) sizes.Add(b.BoardSize);
            // 2 枚の並びの中心は境目。押した板の位置を中心にすると、次に足した板から並びが横へずれる
            _front = shown.Count == 2 ? XrBoardLayout.SeamOf(viewer, centerPosition, sizes[0]) : centerPosition;
            var poses = XrBoardLayout.Arrange(viewer, _front.Value, sizes);

            LogArrange($"stream={board.Stream}", _front.Value - viewer);

            // 並べる枠を超えた板は動かさない
            for (var i = 0; i < poses.Length; i++) shown[i].PlaceAt(poses[i].position, poses[i].rotation, "arranged");
            ArrangeLayers();
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private static void LogArrange(string what, Vector3 offset)
        {
            var flat = new Vector2(offset.x, offset.z).magnitude;
            Debug.Log($"[Mascot] XR arrange: {what} distance={offset.magnitude:F2} elevation={Mathf.Atan2(offset.y, flat) * Mathf.Rad2Deg:F1} yaw={Mathf.Atan2(offset.x, offset.z) * Mathf.Rad2Deg:F1}");
        }
#endif

        /// <summary>まとめて動かし始める。基準は、次の <see cref="DragAll"/> で取る。</summary>
        internal void BeginDragAll() => _groupDrag = null;

        /// <summary>
        /// 一時的な板を除く全部の板を、並びを保ったまま動かす（<see cref="BoardGroupDrag"/>）。基準は、レイの先が定まった
        /// 最初のフレームで取り、そのフレームでは動かさない。途中で増えた板は動かさない。
        /// </summary>
        /// <param name="held">つまんだ板。この板がレイに付いてくる。</param>
        internal void DragAll(XrScreenBoard held, Ray ray, float depthOffset)
        {
            var camera = _origin != null ? _origin.Camera : null;
            if (camera == null) return;
            var head = camera.transform.position;
            if (_groupDrag == null)
            {
                _groupBoards.Clear();
                var positions = new List<Vector3>(_boards.Count);
                foreach (var board in _boards)
                {
                    if (board.IsTransient || !board.TryGetPose(out var position, out _)) continue;
                    _groupBoards.Add(board);
                    positions.Add(position);
                }
                var index = _groupBoards.IndexOf(held);
                // 並びを保って動かすので、自動の並びの正面の点も一緒に運ぶ（末尾に置く）
                if (_front.HasValue) positions.Add(_front.Value);
                if (index >= 0) BoardGroupDrag.TryBegin(ray, head, positions, index, out _groupDrag);
                return;
            }
            if (!_groupDrag.TryMove(ray, head, depthOffset, out var poses)) return;
            for (var i = 0; i < _groupBoards.Count; i++) _groupBoards[i].MoveTo(poses[i].position, poses[i].rotation);
            if (_front.HasValue && poses.Length > _groupBoards.Count) _front = poses[_groupBoards.Count].position;
            ArrangeLayers();
        }

        /// <summary>
        /// まとめて動かし終える。動かさずに離した（押しただけ）なら true。
        /// 始められなかったときは、動かそうとしたかが分からないので、押したことにしない。
        /// </summary>
        internal bool EndDragAll()
        {
            var pressed = _groupDrag != null && !_groupDrag.Moved;
            if (!pressed) Debug.Log($"[Mascot] XR screen: dragged all boards count={_groupBoards.Count} started={_groupDrag != null}");
            _groupDrag = null;
            _groupBoards.Clear();
            return pressed;
        }

        /// <summary>自動の並びのままで、並びに入る板をどれもつまんでいないか。</summary>
        private bool AutoArranged => _front.HasValue && _groupDrag == null && !_boards.Exists(b => !b.IsTransient && b.Held);

        /// <summary>板を手で動かした。次に並べ直す操作まで、板を足しても閉じても、ほかの板は動かさない。</summary>
        internal void NoteMoved() => _front = null;

        /// <summary>
        /// 新しい板の置き場所。ほかに姿勢の決まった板が無ければ視線の正面。手で動かした板が無ければ、
        /// 全部の板を並びの順に枚数どおりの並びへ置き直し、あれば中心の板の周りの空いている枠（<see cref="XrBoardLayout.Around"/>）。
        /// 視点が無いときは false。
        /// </summary>
        internal bool TryPlaceNew(XrScreenBoard self, Vector2 size, out Vector3 position, out Quaternion rotation)
        {
            position = default;
            rotation = default;
            var camera = _origin != null ? _origin.Camera : null;
            if (camera == null) return false;
            var viewer = camera.transform.position;

            // 並びの順の、姿勢の決まった板と自分。作り直しの間で出ていない板も数える
            var row = _boards.FindAll(b => b == self || (!b.IsTransient && b.TryGetPose(out _, out _)));
            if (row.TrueForAll(b => b == self))
            {
                (position, rotation) = XrBoardRules.InitialPose(viewer, camera.transform.forward);
                _front = position;
                return true;
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            var index = row.IndexOf(self);
            if (AutoArranged && index < XrBoardLayout.MaxBoards)
            {
                var sizes = row.ConvertAll(b => b == self ? size : b.BoardSize);
                var poses = XrBoardLayout.Arrange(viewer, _front.Value, sizes);
                for (var i = 0; i < poses.Length; i++)
                {
                    if (i != index) row[i].PlaceAt(poses[i].position, poses[i].rotation, "auto arranged");
                }
                (position, rotation) = poses[index];
                LogArrange($"boards={poses.Length}", _front.Value - viewer);
                return true;
            }
#endif

            var others = new List<BoardFootprint>(row.Count);
            foreach (var board in row)
            {
                if (board == self) continue;
                board.TryGetPose(out var otherPosition, out var otherRotation);
                others.Add(new BoardFootprint(otherPosition, otherRotation, board.BoardSize));
            }
            (position, rotation) = XrBoardLayout.Around(viewer, others[0], size, others);
            return true;
        }

        /// <summary>
        /// 板のレイヤーの前後を、見ている人に近い板ほど手前になるよう並べ直す。今の前後が距離の差と幅を超えて食い違うときだけ行う（<see cref="XrBoardLayout.NeedsRearrange"/>）。
        /// 並べ直しはここ 1 か所だけが行う。
        /// </summary>
        internal void ArrangeLayers()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            var camera = _origin != null ? _origin.Camera : null;
            if (camera == null) return;

            var shown = _boards.FindAll(b => b.Shown && b.TryGetPose(out _, out _));
            if (shown.Count < 2) return;

            var head = camera.transform.position;
            var distances = new List<float>(shown.Count);
            var orders = new List<int>(shown.Count);
            foreach (var board in shown)
            {
                board.TryGetPose(out var position, out _);
                // 一時的な板は、ほかの板と重なっても常に手前に描く
                distances.Add(board.IsTransient ? 0f : Vector3.Distance(head, position));
                orders.Add(board.Order);
            }

            if (!XrBoardLayout.NeedsRearrange(distances, orders)) return;

            // 近い板から順に、使ったことのない値を割り当てる
            var wanted = XrBoardLayout.DepthRanks(distances);
            var byRank = new XrScreenBoard[shown.Count];
            for (var i = 0; i < shown.Count; i++) byRank[wanted[i]] = shown[i];
            foreach (var board in byRank) board.TrySetOrder(_nextOrder--);
            Debug.Log("[Mascot] XR screen: layers rearranged orders=" +
                string.Join(",", shown.Select(board => $"{board.Stream}:{board.Order}")));
#endif
        }

        /// <summary>板を操作した。その番号が物理キーボードの送り先になる。</summary>
        internal void NoteOperated(XrScreenBoard board) => SetKeyTarget(_keyTarget.Touch(board.Stream));

        private void SetKeyTarget(bool changed)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (changed) XrScreenJava.Send("setKeyStream", _keyTarget.Current);
#endif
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
                {
                    XrScreenJava.Send("forgetMac", activity);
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

        private int _nextOrder = FirstBoardOrder;
        private bool _discardSavedBoards;

        private MascotRunner _runner;
        private bool? _dimmingSupported;
        private float[] _dimmingLevels = Array.Empty<float>();
        private float _dimmingTarget;
        private bool _dimmingRunning;
        private float _dimmingSetting;

        // 減光を握っている間（設定 > 0 かつ板が出ている間）の状態
        private bool _dimmingHeld;
        private bool _looking;
        private float _lastRequested = float.NaN;

        // 握る前の値。戻したのを確かめるか、戻さないと決めるまで持つ。負は「分からない」
        private bool _savedPending;
        private float _savedLevel = -1f;
        private bool _restoreRequested;
        private float _nextRestoreCheck;
        private bool _cameraLogged;
        private readonly List<XrScreenBoard> _shownBoards = new List<XrScreenBoard>();
        private float _boardsSeenAt;
        private bool _focused = true;
        private bool _retryNow;

        // マイクの許可は、起動のたびに 1 回しか求めない。ダイアログがフォーカスを奪うと接続が畳まれ、
        // 繋ぎ直しのたびに Mac が再び求めるので、拒否を覚えておかないとダイアログが繰り返される。
        // コールバックは別スレッドから来うるので、フラグを立てるだけにする
        private volatile bool _micGranted;
        private volatile bool _micDenied;
        private bool _micAsked;
        private bool _micDeniedToasted;
        private bool _micAllowedSent;
        private bool _micActive;

        private void OnApplicationFocus(bool hasFocus)
        {
            _focused = hasFocus;
            if (hasFocus)
            {
                _retryNow = true;
                // 設定アプリで後から許可されることがあるので、戻ってきたら読み直す
                if (!_micGranted) _micGranted = Permission.HasUserAuthorizedPermission(MicPermission);
                return;
            }
            XrScreenJava.Send("stop");
            RemoveAllBoards();
        }

        private void OnDestroy()
        {
            XrScreenJava.Send("stop");
            RemoveAllBoards();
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

                XrScreenJava.Send("stop");
                RemoveAllBoards();
                _micActive = false;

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
            {
                XrScreenJava.Send("start", activity, host, port);
            }

            // ホストを起動し直すと番号は振り直されるので、覚えた姿勢は最初の同期の後で捨てる
            _discardSavedBoards = true;
            var nextApprovalToastAt = 0f;
            while (_focused)
            {
                yield return _poll;

                // 繋ぎ方を替えたら、新しい接続先で張り直す（古い経路の画面を映し続けない）
                if (!ServerUrl.ToScreenEndpoint(_runner.ServerUrl, out var nowHost, out var nowPort)
                    || nowHost != host || nowPort != port)
                {
                    _retryNow = true;
                    yield break;
                }

                // 終了の競合で偽の「やめた」を出さないよう、状態より先に読む（切断では先に音が止まる）
                var micNow = XrScreenJava.Query<bool>("micActive");
                var state = XrScreenJava.Query<int>("state");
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
                    DeviceToast.Show(UiText.For(Application.systemLanguage).XrScreenApprove(XrScreenJava.Query<string>("confirmCode")));
                }

                // 映像が無い間は板を出さない（接続と音は保たれる）
                var streams = state == ScreenState.Connected || state == ScreenState.Streaming
                    ? XrScreenJava.Query<int[]>("streams")
                    : null;
                SyncBoards(streams ?? Array.Empty<int>());

                foreach (var board in _boards)
                {
                    board.UpdateMic(_micActive);
                    board.Step();
                    board.MeasureView();
                    board.UpdateViewing();
                }
            }
        }

        // 受信側にある番号の板を作り、無くなった番号の板を畳む
        private void SyncBoards(int[] streams)
        {
            var closed = false;
            for (var i = _boards.Count - 1; i >= 0; i--)
            {
                if (Array.IndexOf(streams, _boards[i].Stream) >= 0) continue;
                closed |= !_boards[i].IsTransient;
                RemoveBoardAt(i);
            }
            // 全部やめている途中では、残った板を動かさない
            if (closed && !_stoppedByPalm) CloseRanks();

            // 終わりかけの板が残っている間に足すと、並びの正面を引き継げない。畳み終わってから足す
            if (Array.Exists(streams, stream => !_boards.Exists(b => b.Stream == stream)) &&
                _boards.Exists(b => XrScreenJava.Query<bool>("ending", b.Stream))) return;

            foreach (var stream in streams)
            {
                if (!_boards.Exists(b => b.Stream == stream)) AddBoard(stream);
            }

            if (_discardSavedBoards && streams.Length > 0)
            {
                _discardSavedBoards = false;
                _savedBoards.Clear();
                // 覚えた並びに無い番号は今の順のまま後ろへ（安定な並べ替え）
                var ordered = _boards.OrderBy(board =>
                {
                    var index = _savedOrder.IndexOf(board.Stream);
                    return index < 0 ? int.MaxValue : index;
                }).ToList();
                _boards.Clear();
                _boards.AddRange(ordered);
                _savedOrder.Clear();
            }
        }

        /// <summary>板が減ったので、手で動かした板が無ければ、残りを枚数どおりの並びへ置き直す。</summary>
        private void CloseRanks()
        {
            var camera = _origin != null ? _origin.Camera : null;
            var row = _boards.FindAll(b => !b.IsTransient && b.TryGetPose(out _, out _));
            if (camera == null || row.Count == 0 || !AutoArranged) return;
            var viewer = camera.transform.position;
            var poses = XrBoardLayout.Arrange(viewer, _front.Value, row.ConvertAll(b => b.BoardSize));
            for (var i = 0; i < poses.Length; i++) row[i].PlaceAt(poses[i].position, poses[i].rotation, "auto arranged");
            LogArrange($"boards={poses.Length} after close", _front.Value - viewer);
            ArrangeLayers();
        }

        private void AddBoard(int stream)
        {
            // 番号ごとに覚えた姿勢を最優先で使う。無ければ、出ている板が無いときだけ直前の板の姿勢を引き継ぐ
            var saved = _savedBoards.TryGetValue(stream, out var savedBoard);
            _savedBoards.Remove(stream);
            var inherit = saved || (PlacedCount == 0 && _hasRememberedPose);
            // 引き継いだ姿勢の板が、自動の並びの中心になる
            if (!saved && inherit) _front = _rememberedPosition;
            _stoppedByPalm = false;
            var position = saved ? savedBoard.Position : _rememberedPosition;
            var rotation = saved ? savedBoard.Rotation : _rememberedRotation;
            // ウインドウの板はほかの板の大きさを引き継がない（ウインドウごとの記憶を、板が hello を読んだときに引く）。
            // ディスプレイの板は最初の hello で、同じディスプレイの前の長辺を取る
            var longSide = saved ? savedBoard.LongSide : XrBoardRules.DefaultLongSide;
            var board = new XrScreenBoard(
                stream, _origin, this, _nextOrder--, longSide,
                inherit, inherit ? position : default, inherit ? rotation : default, reconnected: saved);
            _boards.Add(board);
            SetKeyTarget(_keyTarget.Touch(stream));
            Debug.Log($"[Mascot] XR screen: stream {stream} appeared boards={_boards.Count}");
        }

        private void RemoveBoardAt(int index, bool remember = false)
        {
            var board = _boards[index];
            _boards.RemoveAt(index);

            // 一時的な板は何も覚えない
            if (!board.IsTransient) Remember(board, remember);
            board.Remove();
            SetKeyTarget(_keyTarget.Remove(board.Stream));
            Debug.Log($"[Mascot] XR screen: stream {board.Stream} ended boards={_boards.Count}");
        }

        private void Remember(XrScreenBoard board, bool remember)
        {
            if (board.TryGetPose(out var position, out var rotation))
            {
                if (remember) _savedBoards[board.Stream] = new SavedBoard(position, rotation, board.LongSide);
                // 自動の並びでは、最後に残った板ではなく並びの正面を引き継ぐ。
                // 板の位置を引き継ぐと、共有し直すたびに並びが横へずれていく
                var camera = _origin != null ? _origin.Camera : null;
                if (_front.HasValue && camera != null)
                    (position, rotation) = XrBoardLayout.Arrange(camera.transform.position, _front.Value, new[] { board.BoardSize })[0];
                _rememberedPosition = position;
                _rememberedRotation = rotation;
                _hasRememberedPose = true;
            }
            if (board.WindowId > 0)
            {
                var memory = Memory(board.WindowId, board.WindowApp);
                memory.LongSide = board.LongSide;
            }
            else if (board.IsDisplayShare)
            {
                RememberDisplay(board.VideoSize, board.LongSide);
            }
        }

        private void RemoveAllBoards()
        {
            // アプリの終了では手のひらで止めないまま共有が終わるので、畳む前に控える
            if (!_stoppedByPalm) RememberShares();
            if (PlacedCount > 0) _savedOrder = _boards.FindAll(b => !b.IsTransient).ConvertAll(b => b.Stream);
            for (var i = _boards.Count - 1; i >= 0; i--) RemoveBoardAt(i, remember: true);
        }

        // 印は、マイクを使っているアプリがこの板の上にあるときだけ。無いときは通知だけにする
        private void UpdateMicState(bool active)
        {
            if (active == _micActive) return;
            _micActive = active;
            var text = UiText.For(Application.systemLanguage);
            DeviceToast.Show(active ? text.XrMicOn : text.XrMicOff);
        }

        private void BridgeMic()
        {
            if (_micGranted && !_micAllowedSent)
            {
                _micAllowedSent = true;
                XrScreenJava.Send("setMicAllowed", true);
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
            if (_micGranted || _micAsked || !_focused || !XrScreenJava.Query<bool>("micRequested")) return;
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

        private void LateUpdate()
        {
            BridgeMic();
            foreach (var board in _boards) board.Tick();
            TickDimming();
        }

        // 部屋の減光は、板を見ている間だけアプリが握る。グラス本体で変えた値を、アプリが上書きしないため
        private void TickDimming()
        {
            var shown = _shownBoards;
            shown.Clear();
            if (_dimmingSetting > 0f)
            {
                foreach (var board in _boards)
                {
                    if (board.Shown && board.TryGetPose(out _, out _)) shown.Add(board);
                }
            }
            // 板は大きさが変わると作り直され、一瞬だけ出ていない。その間に手放すと減光がちらつくので、少し待つ
            if (shown.Count > 0) _boardsSeenAt = Time.unscaledTime;
            var want = _dimmingSetting > 0f && DimmingSupported &&
                       (shown.Count > 0 || (_dimmingHeld && Time.unscaledTime - _boardsSeenAt < DimmingSettleSeconds));
            if (want && !_dimmingHeld) BeginDimming();
            else if (!want && _dimmingHeld) EndDimming();

            if (_dimmingHeld)
            {
                if (shown.Count > 0) UpdateLooking(shown);
                var target = _looking ? _dimmingSetting : 0f;
                if (target == _lastRequested) return;
                _lastRequested = target;
                ApplyDimming(target);
            }
            else if (_savedPending && !_dimmingRunning && Time.unscaledTime >= _nextRestoreCheck)
            {
                _nextRestoreCheck = Time.unscaledTime + DimmingSettleSeconds;
                ResolveSavedDimming();
            }
        }

        private void BeginDimming()
        {
            _dimmingHeld = true;
            _looking = true;
            _lastRequested = float.NaN;
            _restoreRequested = false;
            if (!_savedPending)
            {
                _savedPending = true;
                _savedLevel = -1f;
                try
                {
                    var result = ARCameraFeature.TryGetGlobalDimmingLevel();
                    var min = _dimmingLevels.Length == 0 ? 0f : _dimmingLevels.Min();
                    if (!result.status.IsError() && result.value >= min) _savedLevel = result.value;
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[Mascot] XR screen: could not read the dimming level: " + e.Message);
                }
            }
            Debug.Log($"[Mascot] XR screen: dimming taken, remembered={(_savedLevel < 0f ? "unknown" : _savedLevel.ToString("F2"))}");
        }

        private void EndDimming()
        {
            _dimmingHeld = false;
            _nextRestoreCheck = 0f;
            Debug.Log("[Mascot] XR screen: dimming released");
        }

        private void ResolveSavedDimming()
        {
            var known = _savedLevel >= 0f;
            var target = known ? _savedLevel : 0f;
            var everRequested = !float.IsNaN(_lastRequested);
            var result = XrDimmingRules.ResolveRestore(
                DimmingReached(target, out _), everRequested,
                everRequested && DimmingReached(_lastRequested, out _), _restoreRequested);
            if (result == DimmingRestore.RequestTarget)
            {
                _restoreRequested = true;
                ApplyDimming(target);
                return;
            }
            var outcome = result switch
            {
                DimmingRestore.Restored => known ? "restored" : "restored to the lowest level (unknown)",
                DimmingRestore.ChangedElsewhere => "not restored (changed elsewhere)",
                DimmingRestore.NotReached => "not restored (not reached)",
                _ => "not restored (not requested)",
            };
            Debug.Log($"[Mascot] XR screen: dimming {outcome} remembered={(known ? _savedLevel.ToString("F2") : "unknown")}");
            _savedPending = false;
            _savedLevel = -1f;
        }

        // 見え方の測定に使う射影。カメラが決まったときに一度だけ作る
        private Camera _viewCamera;
        private Func<Vector3, Vector3> _toViewport;
        private Func<Vector2, Ray> _toRay;
        private readonly List<BoardView> _views = new List<BoardView>();

        /// <summary>板の見え方を測る。カメラが無ければ null。</summary>
        internal BoardView? Measure(Vector3 position, Quaternion rotation, Vector2 size)
        {
            var camera = _origin != null ? _origin.Camera : null;
            if (camera == null) return null;
            if (camera != _viewCamera)
            {
                _viewCamera = camera;
                _toViewport = camera.WorldToViewportPoint;
                _toRay = v => camera.ViewportPointToRay(new Vector3(v.x, v.y, 0f));
            }
            return XrDimmingRules.Measure(position, rotation, size, _toViewport, _toRay);
        }

        private void UpdateLooking(List<XrScreenBoard> shown)
        {
            var camera = _origin != null ? _origin.Camera : null;
            if (camera == null) return;
            if (!_cameraLogged)
            {
                _cameraLogged = true;
                Debug.Log($"[Mascot] XR screen: camera fieldOfView={camera.fieldOfView:F1} aspect={camera.aspect:F2}");
            }
            var views = _views;
            views.Clear();
            foreach (var board in shown) views.Add(board.View);
            var looking = XrDimmingRules.IsLooking(_looking, views);
            if (looking == _looking) return;
            _looking = looking;
            var coverage = string.Join(", ", views.ConvertAll(v => v.Coverage.ToString("F2") + (v.Above ? "^" : "")));
            Debug.Log($"[Mascot] XR screen: {(looking ? "looking at" : "looking away from")} boards v=[{coverage}]");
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

        /// <summary><c>ScreenReceiver</c> の状態定数。</summary>
        private static class ScreenState
        {
            public const int Idle = 0;
            public const int WaitingApproval = 2;
            public const int Streaming = 4;
            public const int CertMismatch = 5;
            public const int Connected = 6;
        }
#endif
    }
}
