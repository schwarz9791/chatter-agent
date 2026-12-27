using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ChatterMascot.Net;
using ChatterMascot.Settings;
using ChatterMascot.Ui;
using ChatterMascot.Vrm;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.UI;

namespace ChatterMascot.Xr
{
    /// <summary>
    /// XR の設定パネルで、<b>キーの意味を知る唯一の場所</b>。
    /// <see cref="SettingsSchema.BuildXr"/> で並びを組み、
    /// <see cref="XrSettingsPanel"/> へ渡す。パネルからのイベントは <c>key</c> の
    /// <c>switch</c> で振り分ける。
    ///
    /// ★ <b>呼び出し口（頭上の歯車 / 手のひらのボタン）もここが持つ。</b> 手のひらのボタンは
    ///   <see cref="XrHandTracking"/>（唯一の関節読み取り口）が 3 つの判定（向き・視野の中央・指の開き、
    ///   <see cref="XrHandTracking.PalmRaised"/>）を通した間だけ、歯車はキャラクターをつまんだ・離した後の一定時間だけ出す（<see cref="XrMenuRules"/>）。
    ///   何に当たっているかは <see cref="Pick"/>、押すのは <see cref="Press"/>（pinch の入りだけを見る）——入力そのものの
    ///   読み取りは <see cref="XrGrab"/> に一本化したまま、ここはレイと関節姿勢を受け取って判定するだけ。
    ///   レイが指しているボタンの背には、灰色の円を出す（<see cref="HoverInvoker"/>）。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class XrSettingsBridge : MonoBehaviour
    {
        /// <summary>呼び出し口のどちらを出しているか。切り替わったときだけログを出す。</summary>
        private enum InvokerMode { None, Gear, Palm }

        /// <summary>aim レイが指している設定まわりの対象。</summary>
        /// <remarks>手のひらのボタンの並びは <see cref="XrMenuRules.PalmSlot"/> と揃える（<see cref="PalmTarget"/>）。</remarks>
        internal enum Target { None, Panel, SharePanel, Gear, PalmSettings, PalmMute, PalmHostDim, PalmHandControl, PalmShare, PalmWidgets }

        private static Target PalmTarget(XrMenuRules.PalmSlot slot) => Target.PalmSettings + (int)slot;

        /// <summary>手のひらの 1 つのボタン。</summary>
        private sealed class PalmButton
        {
            public GameObject Go;
            public SphereCollider Collider;
            public Image Image;
            public Image Hover;
        }

        // ── 見た目の既定値（実測値ではない） ─────────────────────
        private const float InvokerCanvasPixels = 96f;

        /// <summary>確認を 1 段挟む行（すべての設定をリセット・アプリを終了）の確認待ちの猶予（秒）。既定値。</summary>
        private const float ConfirmSeconds = 4f;

        private VrmStage _stage;
        private XROrigin _origin;
        private XrGrab _grab;
        private XrWalk _walk;
        private XrScreenLink _screens;
        private XrPlaneWires _planeWires;
        private XrWidgets _widgets;

        private XrSettingsPanel _panel;
        private GameObject _gear;
        private SphereCollider _gearCollider;
        private readonly PalmButton[] _palm = new PalmButton[XrMenuRules.PalmSlotCount];

        /// <summary>輪の中央の時刻と電池。押せない。</summary>
        private GameObject _palmStatus;

        private Image _gearHover;

        /// <summary>カーソルが指している呼び出し口と、それを記録したフレーム。</summary>
        private Target _hoverTarget;
        private int _hoverTargetFrame = -1;

        /// <summary>いま円を出している呼び出し口。</summary>
        private Target _hoverShown;

        /// <summary>
        /// 指している呼び出し口の背の円の色（灰の明るさ）と不透明度。既定値。
        ///
        /// ★ 白を薄く重ねるのではなく、暗い灰を濃く重ねる。何も無い所では暗い灰に見え、明るい板の手前では
        ///   背を暗くして、白いアイコンを読みやすくする。
        /// </summary>
        private const float HoverGray = 0.3f;
        private const float HoverAlpha = 0.6f;

        /// <summary>円の大きさ（アイコンに対する倍率）。既定値。</summary>
        private const float HoverScale = 1.4f;

        private const int HoverTexturePixels = 64;
        private static Sprite _hoverSprite;

        private XrSharePanel _sharePanel;
        private Sprite _settingsIcon, _muteIcon, _unmuteIcon, _shareIcon, _stopShareIcon, _widgetsIcon;
        private Sprite _hostDimOnIcon, _hostDimOffIcon, _handControlOnIcon, _handControlOffIcon;

        /// <summary>関節姿勢を読む唯一の場所（<see cref="XrHandTracking"/> の doc 参照）。</summary>
        private readonly XrHandTracking _hands = new XrHandTracking();

        private InvokerMode _invokerMode = InvokerMode.None;

        private readonly SettingsContext _context = new SettingsContext();
        private readonly Dictionary<string, string> _notices = new Dictionary<string, string>();

        /// <summary>歯車を出し直した時刻——キャラをつまんだ・離した・歯車にレイが当たっている（<see cref="XrMenuRules"/> が見る）。</summary>
        private double _gearShownAt = double.NegativeInfinity;

        /// <summary>この時刻までは、この行がもう一押しで確定する。</summary>
        private string _armedKey;
        private double _armedUntil = double.NegativeInfinity;

        /// <summary>パネルの行にレイが当たったフレーム。</summary>
        private int _hoverHitFrame = -1;

        /// <summary>
        /// 直近に <see cref="RebuildContext"/> で見たモーション本数。<c>null</c> なら読み込み中
        /// （<see cref="Update"/> が開いている間だけ監視する）。
        /// </summary>
        private int? _lastMotionClipCount;

        /// <summary>直近に <see cref="RebuildContext"/> で見た同期の実行状態（<see cref="WatchAssetSync"/> が見る）。</summary>
        private bool _lastAssetSyncRunning;

        /// <summary>直近に <see cref="RebuildContext"/> で見たホストの値（<see cref="WatchHostDim"/> が見る）。</summary>
        private bool? _lastHostDim;

        /// <summary>直近に <see cref="RebuildContext"/> で見た接続と共有の状態（<see cref="WatchConnection"/> が見る）。</summary>
        private string _lastServerAddress;
        private string _lastTailscaleUrl;
        private bool _lastServerConnected;
        private bool _lastServerUnreachable;
        private ShareLink _lastShareLink;

        private MascotRunner _runner;

        internal void Begin(
            VrmStage stage, XROrigin origin, XrGrab grab, XrWalk walk, XrScreenLink screens, XrPlaneWires planeWires,
            XrWidgets widgets)
        {
            _stage = stage;
            _origin = origin;
            _grab = grab;
            _walk = walk;
            _screens = screens;
            _planeWires = planeWires;
            _widgets = widgets;
            // ★ XR で端末の言語を読むのはここだけ（→ UiText.For）
            _context.Text = UiText.For(Application.systemLanguage);
            _context.AppVersion = Application.version;

            var panelGo = new GameObject("XR Settings Panel");
            // ★ Canvas は RequireComponent で即座に付くので、組み上がるまで（EnsureBuilt/Open の
            //   前）は非表示にしておく——既定の ScreenSpaceOverlay のまま一瞬でも有効化させない
            panelGo.SetActive(false);
            _panel = panelGo.AddComponent<XrSettingsPanel>();
            _panel.SettingChanged += HandleSetting;
            _panel.Closed += OnPanelClosed;

            var shareGo = new GameObject("XR Share Panel");
            shareGo.SetActive(false);
            _sharePanel = shareGo.AddComponent<XrSharePanel>();
            _sharePanel.WindowChosen += _screens.ShareWindow;
            _sharePanel.DisplayChosen += _screens.ShareDisplay;
            _sharePanel.AppOpenRequested += _screens.OpenApp;
            _sharePanel.ResumeRequested += _screens.ResumeShares;
            _sharePanel.Closed += OnSharePanelClosed;
            _sharePanel.OpenCancelled += () => _screens.RequestWindowList(true);

            _gear = BuildIconButton("XR Settings Gear", "SettingsIcon", "⚙", XrMenuRules.InvokerWorldSizeMeters, XrMenuRules.InvokerHitRadiusMeters, out _gearCollider);
            _gearHover = _gear.transform.Find("Hover").GetComponent<Image>();
            BuildPalmButton(XrMenuRules.PalmSlot.Settings, "SettingsIcon", "⚙");
            BuildPalmButton(XrMenuRules.PalmSlot.Mute, "VolumeOnIcon", "♪");
            BuildPalmButton(XrMenuRules.PalmSlot.HostDim, "HostDimOffIcon", "☀");
            BuildPalmButton(XrMenuRules.PalmSlot.HandControl, "HandControlOnIcon", "✋");
            BuildPalmButton(XrMenuRules.PalmSlot.Share, "ScreenShareIcon", "⇪");
            BuildPalmButton(XrMenuRules.PalmSlot.Widgets, "WidgetsIcon", "▦");
            _palmStatus = XrWidgetCard.BuildPalmStatus();
            _palmStatus.SetActive(false);
            _settingsIcon = Resources.Load<Sprite>("SettingsIcon");
            _muteIcon = Resources.Load<Sprite>("VolumeOffIcon");
            _unmuteIcon = Resources.Load<Sprite>("VolumeOnIcon");
            _shareIcon = Resources.Load<Sprite>("ScreenShareIcon");
            _stopShareIcon = Resources.Load<Sprite>("ScreenShareStopIcon");
            _widgetsIcon = Resources.Load<Sprite>("WidgetsIcon");
            _hostDimOnIcon = Resources.Load<Sprite>("HostDimOnIcon");
            _hostDimOffIcon = Resources.Load<Sprite>("HostDimOffIcon");
            _handControlOnIcon = Resources.Load<Sprite>("HandControlOnIcon");
            _handControlOffIcon = Resources.Load<Sprite>("HandControlOffIcon");

            var host = MascotSettingsHost.Instance;
            if (host != null) host.ChangedExternally += OnSettingsChangedExternally;
            // ★ Apply 経由の自分起点の変更は ChangedExternally が来ないので、起動時の値は
            //   ここで一度だけ直接伝える（→ HandleSetting の Walk の case も同様に直接伝える）
            var startSettings = host != null ? host.Current : MascotSettings.Defaults;
            _walk.SetEnabled(startSettings.Walk);
            _screens.SetDimming(startSettings.XrDimming);
            _screens.SetScreenScale(startSettings.XrScreenScale);
            _planeWires.SetVisible(startSettings.XrShowPlanes);
        }

        private void OnDestroy()
        {
            CloseKeyboard();
            var host = MascotSettingsHost.Instance;
            if (host != null) host.ChangedExternally -= OnSettingsChangedExternally;
        }

        private void Update()
        {
            var now = Time.unscaledTimeAsDouble;
            _hands.Tick(_origin, now);
            UpdateInvokers(now);
            WatchConfirmExpiry(now);
            WatchMotionClips();
            WatchAssetSync();
            WatchHostDim();
            WatchConnection();
            WatchKeyboard();
            if (_screens != null) _screens.SetTyping(_keyboard != null);
            if (_sharePanel.IsOpen) _sharePanel.Refresh(_screens.Link, _screens.WindowListVersion, _screens.BoardsAppeared, Time.unscaledTime, () => _screens.WindowList, _screens.LastShares);
        }

        private bool AnyPanelOpen => _panel.IsOpen || _sharePanel.IsOpen;

        // ★ このフレームに誰もパネルへ当てなかったら、ハイライトを消す。UpdateHover を呼ばなくなった入力
        //   （追跡を失った手、代表でなくなったマウス）が、最後に点けた行を残したままにしないため。
        private void LateUpdate()
        {
            UpdateInvokerHover();
            if (_hoverHitFrame == Time.frameCount) return;
            if (_panel.IsOpen) _panel.ClearHover();
            if (_sharePanel.IsOpen) _sharePanel.ClearHover();
        }

        /// <summary>
        /// カーソルが指している呼び出し口を伝える。毎フレーム呼ぶこと——呼ばれなかったフレームは
        /// 何も指していないものとして円が消える。
        /// </summary>
        internal void HoverInvoker(Target target)
        {
            _hoverTarget = target;
            _hoverTargetFrame = Time.frameCount;
        }

        private Image HoverImage(Target target)
        {
            if (target == Target.Gear) return _gearHover;
            if (target < Target.PalmSettings || target > Target.PalmWidgets) return null;
            return _palm[target - Target.PalmSettings]?.Hover;
        }

        private void UpdateInvokerHover()
        {
            var wanted = _hoverTargetFrame == Time.frameCount ? _hoverTarget : Target.None;
            if (wanted == _hoverShown) return;

            var previous = HoverImage(_hoverShown);
            if (previous != null) previous.gameObject.SetActive(false);
            var next = HoverImage(wanted);
            if (next != null) next.gameObject.SetActive(true);
            _hoverShown = wanted;
        }

        private TouchScreenKeyboard _keyboard;

        /// <summary>開いているキーボードの用途。確定したときの行き先を決める。</summary>
        private enum KeyboardPurpose
        {
            Pin,
            Url,
        }

        private KeyboardPurpose _keyboardPurpose;

        private void OpenKeyboard(KeyboardPurpose purpose)
        {
            if (_keyboard != null) return;

            var noticeKey = purpose == KeyboardPurpose.Url ? SettingKeys.ConnectionUrl : SettingKeys.PairingClaim;
            if (!TouchScreenKeyboard.isSupported)
            {
                Notice(noticeKey, purpose == KeyboardPurpose.Url
                    ? _context.Text.XrConnectionUrlKeyboardUnavailable
                    : _context.Text.XrPairKeyboardUnavailable);
                Refresh();
                return;
            }
            Notice(noticeKey, null);
            _keyboardPurpose = purpose;

            if (purpose == KeyboardPurpose.Url)
            {
                var host = MascotSettingsHost.Instance;
                var current = host != null ? host.Current.ServerUrl : "";
                _keyboard = TouchScreenKeyboard.Open(
                    string.IsNullOrEmpty(current) ? "ws://" : current, TouchScreenKeyboardType.URL,
                    false, false, false, false, "ws://", 0);
                return;
            }
            _keyboard = TouchScreenKeyboard.Open("", TouchScreenKeyboardType.NumberPad, false, false, false, false, "PIN", 4);
        }

        private void CloseUrlKeyboard()
        {
            if (_keyboard != null && _keyboardPurpose == KeyboardPurpose.Url) CloseKeyboard();
        }

        private void CloseKeyboard()
        {
            if (_keyboard == null) return;
            _keyboard.active = false;
            _keyboard = null;
        }

        /// <summary>
        /// 確定（Done）のときだけ使う。取り消しやフォーカス喪失は捨てる。
        /// Android では、キーボードを引っ込めただけでも確定として届く。
        ///
        /// ★ <b>どう終わっても <see cref="CloseKeyboard"/> で終える。</b> キーボードが引っ込んだだけでは Android の文字入力は
        ///   続いていて、パネルを閉じた後も入力欄が出直す。
        /// </summary>
        private void WatchKeyboard()
        {
            if (_keyboard == null) return;
            var status = _keyboard.status;
            if (status == TouchScreenKeyboard.Status.Visible) return;

            var typed = status == TouchScreenKeyboard.Status.Done ? _keyboard.text : null;
            CloseKeyboard();
            if (status != TouchScreenKeyboard.Status.Done) return;

            if (_keyboardPurpose == KeyboardPurpose.Url)
            {
                CommitConnectionUrl(typed);
                return;
            }

            var pin = SettingsSchema.ParseTypedPin(typed);
            if (pin == null)
            {
                Notice(SettingKeys.PairingClaim, _context.Text.XrPairKeyboardInvalid);
                Refresh();
                return;
            }
            _context.PairingPin = pin;
            Refresh();
            _ = PairAsync();
        }

        /// <summary>
        /// 入力した接続先を検査し、受け付けたら保存してその場で繋ぎ直す。拒否したら理由を行の note に出す。
        ///
        /// ★ <b>前と違う接続先なら <c>customToken</c> を空にする。</b> 別のサーバーへ古いトークンを送らない。
        /// </summary>
        private void CommitConnectionUrl(string typed)
        {
            var host = MascotSettingsHost.Instance;
            if (host == null) return;

            var url = (typed ?? "").Trim();
            var text = _context.Text;
            switch (ServerUrl.CheckCustom(url))
            {
                case ServerUrl.CustomCheck.Malformed:
                    Notice(SettingKeys.ConnectionUrl, text.XrConnectionUrlMalformed);
                    Refresh();
                    return;
                case ServerUrl.CustomCheck.InsecureRemote:
                    Notice(SettingKeys.ConnectionUrl, text.XrConnectionUrlInsecure);
                    Refresh();
                    return;
            }

            var current = host.Current;
            var next = current.WithServerUrl(url);
            if (!string.Equals(current.ServerUrl, url, StringComparison.Ordinal)) next = next.WithCustomToken("");

            Notice(SettingKeys.ConnectionUrl, null);
            ApplyConnection(host, next);
            Debug.Log("[Mascot] XR settings: connection address changed");
            Refresh();
        }

        /// <summary>保存して、その場で繋ぎ直す。設定ファイルを書くのはここ（<c>MascotRunner</c> は書かない）。</summary>
        private void ApplyConnection(MascotSettingsHost host, MascotSettings next)
        {
            host.Apply(next);

            // ★ アドレスを入れる前は保存だけにして、今の接続を保つ
            if (ConnectionTarget.AwaitingAddress(next)) return;

            var runner = ResolveRunner();
            if (runner == null) return;
            if (!runner.ApplyConnection(next))
            {
                Debug.LogWarning("[Mascot] XR settings: could not switch the connection");
                return;
            }
            // ★ トークンの無い custom は同期が失敗するだけで、トーストが重なる。ペアリングの成功後に同期が始まる
            var noToken = next.Mode == SettingsMapping.ModeCustom && string.IsNullOrEmpty(ConnectionTarget.Resolve(next).Token);
            if (next.AssetSync != SettingsMapping.AssetSyncOff && !noToken) runner.TryStartAssetSync(requested: false);
        }

        /// <summary>
        /// 確認待ちが切れたら note を引っ込める。
        ///
        /// ★ <see cref="ApplyConfirmState"/> は <see cref="Refresh"/> が呼ばれたときにしか
        ///   評価されない。確認待ちの間に何も操作しなければ <see cref="Refresh"/> 自体が来ないので、
        ///   ここで時刻を見て切れたことに気づき、1回だけ作り直す。
        /// </summary>
        private void WatchConfirmExpiry(double now)
        {
            if (_armedKey == null || now < _armedUntil) return;

            Disarm();
            Refresh();
        }

        /// <summary>
        /// 確認を 1 段挟む行。1 回目は確認待ちにするだけで、<see cref="ConfirmSeconds"/> 以内に
        /// 同じ行をもう一度押したら true（パネル側にキーを書かずに <see cref="ApplyConfirmState"/> が note を差し替える）。
        /// </summary>
        private bool Confirm(string key)
        {
            var now = Time.unscaledTimeAsDouble;
            if (_armedKey != key || now >= _armedUntil)
            {
                _armedKey = key;
                _armedUntil = now + ConfirmSeconds;
                Refresh();
                return false;
            }
            Disarm();
            return true;
        }

        private void Disarm()
        {
            _armedKey = null;
            _armedUntil = double.NegativeInfinity;
        }

        /// <summary>
        /// モーションの読み込みが、パネルを開いている間に終わったら選択肢を埋め直す。
        /// </summary>
        private void WatchMotionClips()
        {
            if (!_panel.IsOpen) return;

            var character = CharacterComponent();
            var count = character != null ? character.MotionClips?.Count : null;
            if (count == _lastMotionClipCount) return;

            Refresh();
        }

        /// <summary>
        /// 同期がパネルを開いている間に始まった・終わったら、ボタンの状態を追いつかせる
        /// （<see cref="WatchMotionClips"/> と同じ形）。
        /// </summary>
        private void WatchAssetSync()
        {
            if (!_panel.IsOpen) return;

            var runner = ResolveRunner();
            if ((runner != null && runner.AssetSyncRunning) == _lastAssetSyncRunning) return;

            Refresh();
        }

        /// <summary>
        /// ホストの値が変わったら（接続・切断を含む）、パネルを開いている間だけ追いつかせる。
        /// </summary>
        private void WatchHostDim()
        {
            if (!_panel.IsOpen) return;
            if (CurrentHostDim() == _lastHostDim) return;

            Refresh();
        }

        /// <summary>
        /// 接続先・接続の状態・共有の状態が変わったら、パネルを開いている間だけ追いつかせる
        /// （<see cref="WatchHostDim"/> と同じ形）。
        /// </summary>
        private void WatchConnection()
        {
            if (!_panel.IsOpen) return;

            var runner = ResolveRunner();
            if (CurrentTailscaleUrl() == _lastTailscaleUrl
                && CurrentServerAddress(runner) == _lastServerAddress
                && CurrentServerConnected(runner) == _lastServerConnected
                && CurrentServerUnreachable(runner) == _lastServerUnreachable
                && CurrentShareLink() == _lastShareLink) return;

            Refresh();
        }

        /// <summary>表示用の <c>host:port</c>。探している最中は <c>null</c>、読めないときは空文字。</summary>
        private static string CurrentServerAddress(MascotRunner runner)
        {
            if (runner == null) return "";
            return runner.ServerDiscovering ? null : ServerUrl.ToDisplayAddress(runner.ServerUrl);
        }

        /// <summary>★ <see cref="MascotSettingsHost.Apply"/> は <c>ChangedExternally</c> を起こさないので、ここで見る。</summary>
        private static string CurrentTailscaleUrl() => MascotSettingsHost.Instance?.Current.TailscaleUrl ?? "";

        private static bool CurrentServerConnected(MascotRunner runner) => runner != null && runner.ServerConnected;

        private static bool CurrentServerUnreachable(MascotRunner runner) => runner != null && runner.ServerUnreachable;

        private ShareLink CurrentShareLink() => _screens != null && _screens.enabled ? _screens.Link : ShareLink.Disconnected;

        private bool? CurrentHostDim() => _screens != null && _screens.enabled ? _screens.HostDim : null;

        /// <summary>★ 1回引いたら使い回す（毎フレーム走査しない）。</summary>
        private MascotRunner ResolveRunner()
        {
            if (_runner == null) _runner = FindFirstObjectByType<MascotRunner>();
            return _runner;
        }

        // ── XrGrab から毎フレーム渡される入力 ───────────────────────

        /// <summary>
        /// つまんでいなくても毎フレーム渡す。パネルが開いていれば行のホバーを、
        /// 閉じていれば歯車に当たっているか（当たっている間は歯車を出し続ける）を判定する。
        /// </summary>
        public void UpdateHover(Ray ray)
        {
            if (_sharePanel.IsOpen)
            {
                if (_hoverHitFrame == Time.frameCount) return;
                if (_sharePanel.TryHover(ray)) _hoverHitFrame = Time.frameCount;
                return;
            }

            if (_panel.IsOpen)
            {
                // ★ 手ごとに呼ばれるので、先の手が当てたハイライトを後の手の空振りで消さない
                if (_hoverHitFrame == Time.frameCount) return;
                if (_panel.TryHover(ray)) _hoverHitFrame = Time.frameCount;
                return;
            }

            if (HitsGear(ray)) _gearShownAt = Time.unscaledTimeAsDouble;
        }

        /// <summary>
        /// キャラクターをつまんだ・離したときに呼ぶ（<c>XrGrab</c>）。頭上の歯車を一定時間出す。
        ///
        /// ★ <b>手のひらモードでも出す。</b> つまむのは明示的な操作なので邪魔にならず、手のひらを
        ///   自分へ向けられない環境（エミュレータなど）でもパネルを開ける。
        /// ★ aim レイのホバーでは出さない。つまんでいない間 aim が動かない環境がある。
        /// </summary>
        public void ShowGearForAWhile()
        {
            _gearShownAt = Time.unscaledTimeAsDouble;
        }

        /// <summary>
        /// aim レイが指している設定まわりの対象（副作用なし）。<see cref="Press"/> が押すものと
        /// カーソルを描く位置は、どちらもこの結果から決める。
        ///
        /// ★ <b>パネルが開いている間は、パネルの外を指していても手のひらボタンと歯車は見ない。</b>
        /// ★ <b>手のひらボタンを出している手自身でも区別しない。</b> レイの始点がボタンの近くにあれば
        ///   当たり判定に含める（<see cref="HitsButton"/>）が、ボタンを載せた手のレイの始点が
        ///   ボタンの当たり球に入ることはまずないので、手の区別はしない。
        ///
        /// <paramref name="gearMaxDistance"/> より奥の歯車は対象にしない。手前の板に隠れて見えないものを
        /// 押させないための上限で、パネルと手のひらのボタンには効かせない。
        /// </summary>
        internal Target Pick(Ray ray, float gearMaxDistance, out Vector3 point)
        {
            if (_sharePanel.IsOpen) return _sharePanel.TryHit(ray, out point) ? Target.SharePanel : Target.None;
            if (_panel.IsOpen) return _panel.TryHit(ray, out point) ? Target.Panel : Target.None;

            // ★ 隣り合うボタンの球は重ならない（XrMenuRules.PalmHitRadius）が、始点が球の中にある扱いは
            //   複数に当たりうるので、近いものを取る。出していないボタンは HitsButton が除く
            var palmTarget = Target.None;
            var palmPoint = default(Vector3);
            var palmSqr = float.PositiveInfinity;
            for (var i = 0; i < _palm.Length; i++)
            {
                if (_palm[i] == null) continue;
                if (!HitsButton(_palm[i].Go, _palm[i].Collider, ray, float.PositiveInfinity, out var hitPoint)) continue;
                var sqr = (hitPoint - ray.origin).sqrMagnitude;
                if (palmTarget != Target.None && sqr >= palmSqr) continue;
                palmTarget = PalmTarget((XrMenuRules.PalmSlot)i);
                palmPoint = hitPoint;
                palmSqr = sqr;
            }
            if (palmTarget != Target.None)
            {
                point = palmPoint;
                return palmTarget;
            }
            if (HitsButton(_gear, _gearCollider, ray, gearMaxDistance, out point)) return Target.Gear;
            return Target.None;
        }

        /// <summary>
        /// pinch に入った瞬間に <see cref="Pick"/> の結果を渡して押す（<c>XrGrab.TryGrab</c>）。
        /// </summary>
        /// <returns>スライダーのドラッグを始めたか。true の間、<c>XrGrab</c> は離すまで <see cref="Drag"/> を渡し、
        /// 離したら <see cref="EndDrag"/> を呼ぶ。</returns>
        internal bool Press(Target target, Ray ray)
        {
            switch (target)
            {
                case Target.Panel:
                    _panel.TryPress(ray, out var dragStarted);
                    return dragStarted;
                case Target.SharePanel:
                    _sharePanel.TryPress(ray);
                    break;
                case Target.Gear:
                    OpenPanel();
                    break;
                case Target.PalmSettings:
                case Target.PalmMute:
                case Target.PalmHostDim:
                case Target.PalmHandControl:
                case Target.PalmShare:
                case Target.PalmWidgets:
                    PressPalm((XrMenuRules.PalmSlot)(target - Target.PalmSettings));
                    break;
            }
            return false;
        }

        /// <summary>
        /// 手のひらのボタンを押す。pinch はここを通る。
        ///
        /// ★ 切り替えは <see cref="HandleSetting"/> に通し、設定パネルの行と同じ結果にする。
        /// </summary>
        private void PressPalm(XrMenuRules.PalmSlot slot)
        {
            var host = MascotSettingsHost.Instance;
            switch (slot)
            {
                case XrMenuRules.PalmSlot.Settings:
                    OpenPanel();
                    break;
                case XrMenuRules.PalmSlot.Mute:
                    if (host != null) HandleSetting(SettingKeys.Mute, BoolValue(!host.Current.Muted));
                    break;
                case XrMenuRules.PalmSlot.HandControl:
                    if (host != null) HandleSetting(SettingKeys.XrHandControl, BoolValue(!host.Current.XrHandControl));
                    break;
                case XrMenuRules.PalmSlot.HostDim:
                    HandleSetting(SettingKeys.XrHostDim, BoolValue(!(CurrentHostDim() ?? false)));
                    break;
                case XrMenuRules.PalmSlot.Share:
                    ToggleShare("palm share button");
                    break;
                case XrMenuRules.PalmSlot.Widgets:
                    // ★ 先にタブのページを組んでから替える。タブの無いページの縮尺は、タブのページの高さで決まる
                    OpenPanel();
                    _context.WidgetsOpen = true;
                    Refresh();
                    break;
            }
        }

        private static string BoolValue(bool on) => on ? "true" : "false";

        /// <summary>スライダーをつまんでいる間、毎フレーム渡す（<c>XrGrab</c>）。パネルへ渡すだけ。</summary>
        internal void Drag(Ray ray) => _panel.Drag(ray);

        /// <summary>スライダーを離した・追跡が外れた・掴みを外された。</summary>
        internal void EndDrag() => _panel.EndDrag();

        private static bool HitsButton(GameObject button, SphereCollider collider, Ray ray, float maxDistance, out Vector3 point)
        {
            point = default;
            if (button == null || !button.activeSelf || collider == null) return false;

            // ★ 直前のフレームで動かしていると古い当たり判定を見る（autoSyncTransforms オフ）
            Physics.SyncTransforms();
            // ★ レイの始点がコライダーの中にあると Raycast は当たらない扱いになる。
            //   押しに来る手はボタンへ近づくので、その状態も当たり判定に含める（点はボタンの中心）。
            //   SphereCollider 前提で球として判定する（bounds は AABB なので Contains だと
            //   角が半径の√3倍まで伸びてしまう）
            if (RayOriginInsideCollider(collider, ray.origin))
            {
                point = collider.bounds.center;
                return true;
            }

            if (!collider.Raycast(ray, out var hit, maxDistance)) return false;
            point = hit.point;
            return true;
        }

        private bool HitsGear(Ray ray) => HitsButton(_gear, _gearCollider, ray, float.PositiveInfinity, out _);

        /// <summary>レイの始点がコライダーの球（半径 = <c>bounds.extents.x</c>）の中にあるか。</summary>
        private static bool RayOriginInsideCollider(Collider collider, Vector3 origin)
        {
            var b = collider.bounds;
            return (origin - b.center).sqrMagnitude <= b.extents.x * b.extents.x;
        }

        // ── パネルの開閉 ───────────────────────────────────────

        /// <summary>
        /// 共有中ならすべて止め（前回の共有として再開できるよう覚える）、そうでなければ共有パネルを開く。
        /// ★ 手のひらの共有ボタンと設定パネルの行は、同じ振る舞いにする（片方だけ変わらないよう、ここ 1 か所に置く）。
        /// </summary>
        private void ToggleShare(string via)
        {
            if (_screens.Link == ShareLink.Sharing)
            {
                Debug.Log($"[Mascot] XR: {via} stopped all shares");
                _screens.StopAllSharesRemembering();
                Refresh();
            }
            else
            {
                Debug.Log($"[Mascot] XR: {via} opened the share panel");
                OpenSharePanel();
            }
        }

        /// <summary>共有パネルを開く。</summary>
        internal void OpenSharePanel()
        {
            _panel.Close();
            _screens.RequestWindowList(true);
            _sharePanel.Open(_origin.Camera.transform, _context.Text);
        }

        private void OnSharePanelClosed()
        {
            _screens.RequestWindowList(false);
        }

        private void OpenPanel()
        {
            _sharePanel.Close();
            _notices.Clear();
            Disarm();
            RebuildContext();
            _panel.Open(_origin.Camera.transform, _context.Text.XrClose, BuildItems());
        }

        private void OnPanelClosed()
        {
            CloseKeyboard();
            _context.PairingOpen = false;
            _context.WidgetsOpen = false;
            _notices.Clear();
            Disarm();
        }

        private void OnSettingsChangedExternally(MascotSettings previous, MascotSettings next)
        {
            _walk.SetEnabled(next.Walk);
            if (previous.XrDimming != next.XrDimming) _screens.SetDimming(next.XrDimming);
            if (previous.XrScreenScale != next.XrScreenScale) _screens.SetScreenScale(next.XrScreenScale);
            if (previous.XrShowPlanes != next.XrShowPlanes) _planeWires.SetVisible(next.XrShowPlanes);
            if (previous.XrPlaneOffset != next.XrPlaneOffset) _grab.SetPlaneOffset(next.XrPlaneOffset);
            // ★ 大きさが外から変わったら実際の縮尺も追いつかせる。保存は不要（既に next が確定値）
            if (previous.XrHeight != next.XrHeight) RescaleTo(next.XrHeight);
            Refresh();
        }

        private void Refresh()
        {
            if (!_panel.IsOpen) return;
            RebuildContext();
            _panel.Refresh(BuildItems());
        }

        private void RebuildContext()
        {
            var host = MascotSettingsHost.Instance;
            _context.Settings = host != null ? host.Current : MascotSettings.Defaults;
            _context.XrDimmingSupported = _screens.DimmingSupported;
            _context.XrScreenAvailable = _screens.enabled;
            _context.XrPlanesAvailable = _planeWires.Available;
            _context.XrHostDim = CurrentHostDim();
            _lastHostDim = _context.XrHostDim;

            var realCm = _stage.RealHeightCm;
            _context.XrHeightChoices = realCm.HasValue
                ? SettingsMapping.XrHeightChoices(SettingsMapping.XrHeightSteps(realCm.Value), _context.Text)
                : null;

            var character = CharacterComponent();
            _context.MotionClips = SettingsSchema.MotionPreviewChoices(character != null ? character.MotionClips : null);
            _lastMotionClipCount = character != null ? character.MotionClips?.Count : null;

            var runner = ResolveRunner();
            _context.AssetSyncRunning = runner != null && runner.AssetSyncRunning;
            _lastAssetSyncRunning = _context.AssetSyncRunning;

            _context.ServerAddress = CurrentServerAddress(runner);
            _context.ServerConnected = CurrentServerConnected(runner);
            _context.ServerUnreachable = CurrentServerUnreachable(runner);
            _context.ShareLink = CurrentShareLink();
            _context.Widgets = _widgets.Specs.Select(s => (s.Id, s.Name(_context.Text), _widgets.IsPlaced(s.Id))).ToList();
            _lastServerAddress = _context.ServerAddress;
            _lastTailscaleUrl = CurrentTailscaleUrl();
            _lastServerConnected = _context.ServerConnected;
            _lastServerUnreachable = _context.ServerUnreachable;
            _lastShareLink = _context.ShareLink;
        }

        private IReadOnlyList<SettingSpec> BuildItems()
        {
            var items = SettingsSchema.BuildXr(_context);
            items = ApplyConfirmState(items);
            items = ApplyNotices(items);
            return items;
        }

        /// <summary>
        /// 確認待ちを note へ差し込む。<b>パネルにキーを書かずに実現する</b>——ここ（キーの意味を知る側）が、
        /// 出来上がった並びの該当行だけ差し替える。
        /// </summary>
        private IReadOnlyList<SettingSpec> ApplyConfirmState(IReadOnlyList<SettingSpec> items)
        {
            if (_armedKey == null || Time.unscaledTimeAsDouble >= _armedUntil) return items;

            var note = _armedKey == SettingKeys.Quit ? _context.Text.XrQuitConfirmNote : _context.Text.XrResetAllConfirmNote;
            var result = new List<SettingSpec>(items.Count);
            foreach (var spec in items)
            {
                result.Add(spec.Key == _armedKey ? SettingSpec.WithNote(spec, note) : spec);
            }
            return result;
        }

        private IReadOnlyList<SettingSpec> ApplyNotices(IReadOnlyList<SettingSpec> items)
        {
            if (_notices.Count == 0) return items;

            var result = new List<SettingSpec>(items.Count);
            foreach (var spec in items)
            {
                if (spec.Key != null && _notices.TryGetValue(spec.Key, out var notice) && !string.IsNullOrEmpty(notice))
                {
                    result.Add(SettingSpec.WithNote(spec, notice));
                    continue;
                }
                result.Add(spec);
            }
            return result;
        }

        private void Notice(string key, string message)
        {
            if (string.IsNullOrEmpty(key)) return;
            if (string.IsNullOrEmpty(message)) _notices.Remove(key);
            else _notices[key] = message;
        }

        // ── 変更の振り分け ─────────────────────────────────────

        private void HandleSetting(string key, string value)
        {
            var host = MascotSettingsHost.Instance;
            if (host == null) return;

            switch (key)
            {
                case SettingKeys.PairingPin:
                    _context.PairingPin = SettingsSchema.NormalizePin(value);
                    Refresh();
                    return;

                case SettingKeys.PairingOpen:
                case SettingKeys.PairingBack:
                    // ★ ペアリング中にアドレスが変わると、受け取ったトークンが別の接続先のものとして保存される
                    if (key == SettingKeys.PairingOpen) CloseUrlKeyboard();
                    _context.PairingOpen = key == SettingKeys.PairingOpen;
                    Refresh();
                    return;

                case SettingKeys.WidgetsOpen:
                case SettingKeys.WidgetsBack:
                    _context.WidgetsOpen = key == SettingKeys.WidgetsOpen;
                    Refresh();
                    return;

                case SettingKeys.PairingKeyboard:
                    OpenKeyboard(KeyboardPurpose.Pin);
                    return;

                case SettingKeys.ConnectionMode:
                {
                    var current = host.Current;
                    if (!SettingsMapping.IsKnownMode(value) || value == current.Mode) return;

                    // ★ 開いている URL のキーボードは、確定されても行き先が無くなる
                    CloseUrlKeyboard();
                    Notice(SettingKeys.ConnectionUrl, null);
                    ApplyConnection(host, current.WithMode(value));
                    Debug.Log($"[Mascot] XR settings: connection mode changed to {value}");
                    Refresh();
                    return;
                }

                case SettingKeys.ConnectionUrl:
                    OpenKeyboard(KeyboardPurpose.Url);
                    return;

                case SettingKeys.PairingClaim:
                    _ = PairAsync();
                    return;

                case SettingKeys.Mute:
                    host.Apply(host.Current.WithMuted(SettingsPanelJson.ParseBool(value, host.Current.Muted)));
                    Refresh();
                    return;

                case SettingKeys.Volume:
                    host.Apply(host.Current.WithVolume(SettingsMapping.Parse(value, host.Current.Volume)));
                    Refresh();
                    return;

                case SettingKeys.XrScreenScale:
                {
                    var next = host.Current.WithXrScreenScale(SettingsMapping.Parse(value, host.Current.XrScreenScale));
                    host.Apply(next);
                    // ★ Apply は自分起点の変更なので ChangedExternally が来ない。ここで直接伝える
                    _screens.SetScreenScale(next.XrScreenScale);
                    Refresh();
                    return;
                }

                case SettingKeys.XrShareToggle:
                    ToggleShare("settings share row");
                    return;

                case SettingKeys.XrHeight:
                    SetHeightCm(SettingsMapping.Parse(value, host.Current.XrHeight));
                    Refresh();
                    return;

                case SettingKeys.AssetSync:
                {
                    var on = SettingsPanelJson.ParseBool(value, host.Current.AssetSync != SettingsMapping.AssetSyncOff);
                    host.Apply(host.Current.WithAssetSync(on ? SettingsMapping.AssetSyncAuto : SettingsMapping.AssetSyncOff));
                    Refresh();
                    return;
                }

                case SettingKeys.AssetSyncNow:
                {
                    // 同期が OFF なら何もしない（行は無効化してあるが念のため）
                    if (host.Current.AssetSync == SettingsMapping.AssetSyncOff) return;
                    var runner = ResolveRunner();
                    var started = runner != null && runner.TryStartAssetSync(requested: true);
                    // ★ 始められたら前回の失敗の note を消す。残すと「同期しています…」を覆ってしまう
                    Notice(SettingKeys.AssetSyncNow, started ? null : _context.Text.XrSyncNotStarted);
                    Refresh();
                    return;
                }

                case SettingKeys.Walk:
                {
                    var on = SettingsPanelJson.ParseBool(value, host.Current.Walk);
                    host.Apply(host.Current.WithWalk(on));
                    // ★ Apply は自分起点の変更なので ChangedExternally が来ない。ここで直接伝える
                    _walk.SetEnabled(on);
                    Refresh();
                    return;
                }

                case SettingKeys.XrDimming:
                {
                    var current = host.Current;
                    var next = current.WithXrDimming(SettingsMapping.Parse(value, current.XrDimming));
                    host.Apply(next);
                    // ★ Apply は自分起点の変更なので ChangedExternally が来ない。ここで直接伝える
                    _screens.SetDimming(next.XrDimming);
                    Refresh();
                    return;
                }

                case SettingKeys.XrHandControl:
                {
                    var on = SettingsPanelJson.ParseBool(value, host.Current.XrHandControl);
                    host.Apply(host.Current.WithXrHandControl(on));
                    Refresh();
                    return;
                }

                case SettingKeys.XrHostDim:
                {
                    // ★ 手元の値は変えない。ホストが伝え直してきた値に行が従う
                    var on = SettingsPanelJson.ParseBool(value, _context.XrHostDim ?? false);
                    _screens.SetHostDim(on);
                    Refresh();
                    return;
                }

                case SettingKeys.XrShowPlanes:
                {
                    var on = SettingsPanelJson.ParseBool(value, host.Current.XrShowPlanes);
                    host.Apply(host.Current.WithXrShowPlanes(on));
                    // ★ Apply は自分起点の変更なので ChangedExternally が来ない。ここで直接伝える
                    _planeWires.SetVisible(on);
                    Refresh();
                    return;
                }

                case SettingKeys.CursorGaze:
                    host.Apply(host.Current.WithCursorGaze(SettingsPanelJson.ParseBool(value, host.Current.CursorGaze)));
                    Refresh();
                    return;

                case SettingKeys.Blink:
                    host.Apply(host.Current.WithBlink(SettingsPanelJson.ParseBool(value, host.Current.Blink)));
                    Refresh();
                    return;

                // ★ #70 派生。保存しない一時的な選択（→ SettingsContext.MotionPreview の doc）
                case SettingKeys.MotionPreview:
                    _context.MotionPreview = value;
                    Refresh();
                    return;

                case SettingKeys.MotionPreviewPlay:
                    PlayMotionPreview();
                    return;

                case SettingKeys.ResetPosition:
                    _grab.ResetPosition();
                    Refresh();
                    return;

                case SettingKeys.ResetScreenPosition:
                    _screens.ResetPosition();
                    Refresh();
                    return;

                case SettingKeys.ResetAll:
                    HandleResetAll();
                    return;

                case SettingKeys.Quit:
                    HandleQuit();
                    return;

                default:
                    if (key.StartsWith(SettingKeys.WidgetPrefix, StringComparison.Ordinal))
                    {
                        ToggleWidget(key.Substring(SettingKeys.WidgetPrefix.Length), value);
                        return;
                    }
                    Debug.LogWarning($"[Mascot] XR settings: unknown settings key: \"{key}\"");
                    return;
            }
        }

        /// <summary>置いたらパネルを閉じる（目の前に出たものをつまめるように）。しまうときは開いたまま。</summary>
        private void ToggleWidget(string id, string value)
        {
            if (SettingsPanelJson.ParseBool(value, _widgets.IsPlaced(id)))
            {
                _widgets.Place(id);
                _panel.Close();
                return;
            }
            _widgets.Remove(id);
            Refresh();
        }

        /// <summary>
        /// 「ペアリング」。本体は <see cref="PairingFlow.RunAsync"/>。
        ///
        /// ★ await のたびに <c>this == null</c> を見る。パネルごと破棄された後に進めない。
        /// </summary>
        private async Task PairAsync()
        {
            if (_context.PairingRunning) return;

            try
            {
                await PairCoreAsync();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Mascot] XR settings: exception while pairing: " + e);
                if (this == null) return;
                Notice(SettingKeys.PairingClaim, _context.Text.XrPairUnreachable);
            }
            finally
            {
                if (this != null)
                {
                    _context.PairingRunning = false;
                    Refresh();
                }
            }
        }

        private async Task PairCoreAsync()
        {
            var host = MascotSettingsHost.Instance;
            var runner = ResolveRunner();
            if (host == null || runner == null) return;

            var text = _context.Text;
            Notice(SettingKeys.PairingClaim, null);
            _context.PairingRunning = true;
            Refresh();

            var result = await PairingFlow.RunAsync(host, runner, _context.PairingPin);
            if (this == null) return;

            var done = PairingClient.Describe(result, text);
            Notice(SettingKeys.PairingClaim, done);
            if (result.Kind != PairingKind.Paired) return;

            Debug.Log("[Mascot] XR settings: paired and reconnected");
            DeviceToast.Show(done);
        }

        /// <summary>
        /// 大きさをその場で変える。段に寄せて縮尺を合わせ、設定へ保存する。
        /// </summary>
        private void SetHeightCm(float cm)
        {
            var targetCm = RescaleTo(cm);
            if (!targetCm.HasValue) return;

            var host = MascotSettingsHost.Instance;
            if (host != null) host.Apply(host.Current.WithXrHeight(targetCm.Value));

            Debug.Log($"[Mascot] XR settings: size changed to {targetCm.Value:F0}cm");
        }

        /// <summary>
        /// 目標 cm に一番近い段（<see cref="SettingsMapping.XrHeightSteps"/>）へ実際の縮尺を合わせる。
        /// <b>設定への保存はしない</b>——呼び出し側が要るときだけ保存する。
        /// </summary>
        /// <returns>実際に合わせた cm。実寸が取れていなければ <c>null</c>。</returns>
        private float? RescaleTo(float cm)
        {
            var realCm = _stage.RealHeightCm;
            if (!realCm.HasValue || !(realCm.Value > 0f)) return null;

            var targetCm = SettingsMapping.NearestXrHeight(cm, SettingsMapping.XrHeightSteps(realCm.Value));
            _stage.Rescale(targetCm / realCm.Value);
            return targetCm;
        }

        /// <summary>
        /// 「モーションを確認」の「再生」（<c>VrmCharacter.PreviewMotion</c>）。
        /// </summary>
        private void PlayMotionPreview()
        {
            var character = CharacterComponent();
            var id = SettingsSchema.EffectiveMotionPreview(_context.MotionClips, _context.MotionPreview);
            var clip = character != null ? FindMotionClip(character.MotionClips, id) : null;

            if (character == null || clip == null)
            {
                Notice(SettingKeys.MotionPreviewPlay, _context.Text.NoMotionToPlay);
                Refresh();
                return;
            }

            var result = character.PreviewMotion(clip);
            Notice(SettingKeys.MotionPreviewPlay, SettingsSchema.MotionPlayNotice(result, id, _context.Text));
            Refresh();
        }

        private static MotionClip FindMotionClip(IReadOnlyList<MotionClip> clips, string id)
        {
            if (clips == null || string.IsNullOrEmpty(id)) return null;
            foreach (var clip in clips)
            {
                if (SettingsSchema.MotionPreviewId(clip) == id) return clip;
            }
            return null;
        }

        /// <summary>
        /// 「アプリを終了」。<b>確認を1段挟む</b>（<see cref="Confirm"/>）。OS で閉じたときと同じく、タスクごと閉じる
        /// （Activity の破棄でプロセスも終わる）。
        /// </summary>
        private void HandleQuit()
        {
            if (!Confirm(SettingKeys.Quit)) return;
            Debug.Log("[Mascot] XR: quit from the settings panel");
            // 閉じられなかったときに確認の文言を残さない
            Refresh();
            if (Application.platform != RuntimePlatform.Android) return;
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                {
                    // ★ activity を using で包まない。runOnUiThread は後で走るので、ここで破棄すると参照が死ぬ
                    var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                    if (activity == null) return;
                    activity.Call("runOnUiThread", new AndroidJavaRunnable(() => activity.Call("finishAndRemoveTask")));
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Mascot] XR: could not quit: " + e.Message);
            }
        }

        /// <summary>「すべての設定をリセット」。<b>確認を1段挟む</b>（<see cref="Confirm"/>）。</summary>
        private void HandleResetAll()
        {
            var host = MascotSettingsHost.Instance;
            if (host == null) return;
            if (!Confirm(SettingKeys.ResetAll)) return;

            var next = host.Current.ResetKeepingConnection();
            host.Apply(next);
            // ★ Apply は自分起点の変更なので ChangedExternally が来ない。ここで直接伝える
            _walk.SetEnabled(next.Walk);
            _screens.SetDimming(next.XrDimming);
            _screens.SetScreenScale(next.XrScreenScale);
            _planeWires.SetVisible(next.XrShowPlanes);
            _grab.SetPlaneOffset(next.XrPlaneOffset);
            RescaleTo(next.XrHeight);
            _grab.ResetPosition();
            XrScreenLink.ForgetMac();
            _screens.ForgetSizes();

            Refresh();
        }

        // ── 呼び出し口（歯車 / 手のひらのボタン） ───────────────────

        /// <summary>
        /// 歯車・手のひらボタンの表示・非表示と位置を毎フレーム進める。<b>どちらを出すかの判定
        /// そのものは <see cref="XrMenuRules"/>（純粋関数）に任せる。</b>切り替わったときだけ
        /// 1行ログを出す。
        /// </summary>
        private void UpdateInvokers(double now)
        {
            if (_palm[0] == null || _gear == null) return;

            var palmVisible = _stage.Model != null &&
                               XrMenuRules.ShowPalmButton(AnyPanelOpen, _hands.TrackingAvailable, _hands.PalmRaised);
            if (palmVisible)
            {
                UpdatePalmButtons();
            }
            else
            {
                foreach (var button in _palm) button.Go.SetActive(false);
                _palmStatus.SetActive(false);
            }

            var gearVisible = _stage.Model != null &&
                               XrMenuRules.ShowInvoker(AnyPanelOpen, now, _gearShownAt);
            _gear.SetActive(gearVisible);
            if (gearVisible) PositionGear();

            var mode = palmVisible ? InvokerMode.Palm : gearVisible ? InvokerMode.Gear : InvokerMode.None;
            if (mode == _invokerMode) return;
            _invokerMode = mode;
            Debug.Log($"[Mascot] XR: invoker → {InvokerModeLabel(mode)}");
        }

        /// <summary>手のひらのボタンを載せている手（0 = 左、1 = 右）。ボタンを出していなければ -1。</summary>
        internal int PalmMenuHand => _invokerMode == InvokerMode.Palm ? _hands.PalmHand : -1;

        /// <summary>
        /// 手のひらのボタンを出す・置く・絵を合わせる。
        ///
        /// ★ 置き場所は固定（<see cref="XrMenuRules.PalmSlotOffset"/>）。出さないボタンの場所は空けておく。
        /// ★ 接続中のホストが無いと意味を持たないボタンは、接続が切れている間は出さない。
        /// </summary>
        private void UpdatePalmButtons()
        {
            // ★ Link と HostDim は端末への問い合わせ。1 フレームに 1 回だけ読む
            var link = _screens != null && _screens.enabled ? _screens.Link : ShareLink.Disconnected;
            var hostDim = link != ShareLink.Disconnected ? _screens.HostDim : null;
            var connected = link != ShareLink.Disconnected;

            var rotation = _hands.ButtonRotation;
            _palmStatus.transform.SetPositionAndRotation(
                _hands.ButtonPosition + rotation * new Vector3(0f, XrMenuRules.PalmRingLiftMeters, 0f), rotation);
            _palmStatus.SetActive(true);

            var host = MascotSettingsHost.Instance;
            var current = host != null ? host.Current : MascotSettings.Defaults;
            for (var i = 0; i < _palm.Length; i++)
            {
                var slot = (XrMenuRules.PalmSlot)i;
                var shown = slot switch
                {
                    XrMenuRules.PalmSlot.Share => connected,
                    XrMenuRules.PalmSlot.HandControl => connected,
                    XrMenuRules.PalmSlot.HostDim => hostDim.HasValue,
                    _ => true,
                };
                _palm[i].Go.SetActive(shown);
                if (!shown) continue;

                var offset = XrMenuRules.PalmSlotOffset(slot);
                var center = _hands.ButtonPosition + rotation * new Vector3(offset.x, offset.y, 0f);
                _palm[i].Go.transform.SetPositionAndRotation(center, rotation);
                SetIcon(_palm[i], PalmIcon(slot, current, link, hostDim));
            }
        }

        /// <summary>いまの状態を表す絵。</summary>
        private Sprite PalmIcon(XrMenuRules.PalmSlot slot, MascotSettings current, ShareLink link, bool? hostDim)
        {
            switch (slot)
            {
                case XrMenuRules.PalmSlot.Mute: return current.Muted ? _muteIcon : _unmuteIcon;
                case XrMenuRules.PalmSlot.Share: return link == ShareLink.Sharing ? _stopShareIcon : _shareIcon;
                case XrMenuRules.PalmSlot.HostDim: return hostDim == true ? _hostDimOnIcon : _hostDimOffIcon;
                case XrMenuRules.PalmSlot.HandControl: return current.XrHandControl ? _handControlOnIcon : _handControlOffIcon;
                case XrMenuRules.PalmSlot.Widgets: return _widgetsIcon;
                default: return _settingsIcon;
            }
        }

        private static void SetIcon(PalmButton button, Sprite icon)
        {
            if (button.Image != null && icon != null && button.Image.sprite != icon) button.Image.sprite = icon;
        }

        private static string InvokerModeLabel(InvokerMode mode)
        {
            switch (mode)
            {
                case InvokerMode.Palm: return "palm";
                case InvokerMode.Gear: return "gear";
                default: return "none";
            }
        }

        /// <summary>
        /// 歯車の位置と大きさを合わせる。<b>大きさはキャラクターの表示身長に応じて
        /// <see cref="XrMenuRules.GearScale"/> で伸ばす。</b> 当たり判定の半径は歯車の大きさとは別に
        /// <see cref="XrMenuRules.GearHitRadius"/> で決め、毎回設定し直す。
        /// </summary>
        private void PositionGear()
        {
            var collider = CharacterCollider();
            var anchorPosition = _stage.ModelAnchor.position;
            var topY = collider != null ? collider.bounds.max.y : anchorPosition.y;
            // 頭に乗せたウィジェットに重ならないよう、その上へ逃がす
            if (_widgets.TryGetRidersTop(out var ridersTopY)) topY = Mathf.Max(topY, ridersTopY);

            var h = collider != null ? collider.bounds.size.y : 0f;
            var k = XrMenuRules.GearScale(h);
            var scale = XrMenuRules.InvokerWorldSizeMeters / InvokerCanvasPixels * k;
            _gear.transform.localScale = Vector3.one * scale;
            _gearCollider.radius = XrMenuRules.GearHitRadius(h) / scale;

            var position = new Vector3(anchorPosition.x, topY + XrMenuRules.GearHeightAboveHead(h), anchorPosition.z);
            _gear.transform.SetPositionAndRotation(position, _origin.Camera.transform.rotation);
        }

        /// <summary>
        /// 呼び出し口そのもの（歯車・手のひらボタンで共用）。<c>Resources/</c> の絵を
        /// uGUI の <c>Image</c> で出す —— 読めなければ <c>Text</c> の記号で代用する。ここで作る
        /// 基本の大きさはキャラの縮尺に連動しない——世界に直接置く（<c>ModelAnchor</c> の子にしない）
        /// ので、<c>ModelAnchor.localScale</c> を変えても大きさは変わらない。
        ///
        /// ★ 歯車だけ <see cref="PositionGear"/> が <see cref="XrMenuRules.GearScale"/> でここからの
        ///   大きさに倍率をかける。手のひらボタンは <paramref name="sizeMeters"/> の大きさのまま。
        /// </summary>
        private static GameObject BuildIconButton(
            string name, string iconName, string fallbackGlyph, float sizeMeters, float hitRadiusMeters, out SphereCollider collider)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rect = (RectTransform)go.transform;
            rect.sizeDelta = new Vector2(InvokerCanvasPixels, InvokerCanvasPixels);

            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;

            var scale = sizeMeters / InvokerCanvasPixels;
            go.transform.localScale = Vector3.one * scale;

            // ★ アイコンより先に作る（背に描かれる）。指しているときだけ出す
            var hoverGo = new GameObject("Hover", typeof(RectTransform));
            var hoverRect = (RectTransform)hoverGo.transform;
            hoverRect.SetParent(rect, false);
            hoverRect.anchorMin = hoverRect.anchorMax = new Vector2(0.5f, 0.5f);
            hoverRect.sizeDelta = new Vector2(InvokerCanvasPixels, InvokerCanvasPixels) * HoverScale;
            var hover = hoverGo.AddComponent<Image>();
            hover.sprite = HoverSprite();
            hover.color = new Color(HoverGray, HoverGray, HoverGray, HoverAlpha);
            hover.raycastTarget = false;
            hoverGo.SetActive(false);

            var iconGo = new GameObject("Icon", typeof(RectTransform));
            var iconRect = (RectTransform)iconGo.transform;
            iconRect.SetParent(rect, false);
            iconRect.anchorMin = Vector2.zero;
            iconRect.anchorMax = Vector2.one;
            iconRect.offsetMin = Vector2.zero;
            iconRect.offsetMax = Vector2.zero;

            var sprite = Resources.Load<Sprite>(iconName);
            if (sprite != null)
            {
                var image = iconGo.AddComponent<Image>();
                image.sprite = sprite;
                image.preserveAspect = true;
                image.color = Color.white;
            }
            else
            {
                // ★ XrWalkAreaView が WalkArea マテリアルを読めないときと同じ扱い（画像が無くても壊さない）
                Debug.LogWarning("[Mascot] XR settings: could not load " + iconName + ", using a glyph instead");
                var text = iconGo.AddComponent<Text>();
                // ★ TMP は使わない（日本語フォントアセットが要る）
                text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                text.text = fallbackGlyph;
                text.alignment = TextAnchor.MiddleCenter;
                text.fontSize = 72;
                text.color = Color.white;
            }

            // ★ 当たり判定は見た目より大きく取る（XrWalkAreaView のハンドルと同じ理由）
            var sphereCollider = go.AddComponent<SphereCollider>();
            sphereCollider.radius = hitRadiusMeters / scale;
            collider = sphereCollider;

            go.SetActive(false);
            return go;
        }

        /// <summary>縁をなだらかにした白い円。1 度だけ作って使い回す。</summary>
        private static Sprite HoverSprite()
        {
            if (_hoverSprite != null) return _hoverSprite;

            var size = HoverTexturePixels;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color[size * size];
            var radius = size * 0.5f;
            var centre = new Vector2(radius, radius);
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var distance = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), centre);
                    pixels[y * size + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(radius - distance));
                }
            }
            texture.SetPixels(pixels);
            texture.Apply();
            _hoverSprite = Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f);
            return _hoverSprite;
        }

        private void BuildPalmButton(XrMenuRules.PalmSlot slot, string iconName, string fallbackGlyph)
        {
            var go = BuildIconButton("XR Palm Button " + slot, iconName, fallbackGlyph, XrMenuRules.PalmButtonWorldSizeMeters, XrMenuRules.PalmHitRadius, out var collider);
            _palm[(int)slot] = new PalmButton { Go = go, Collider = collider, Image = go.transform.Find("Icon").GetComponent<Image>(), Hover = go.transform.Find("Hover").GetComponent<Image>() };
        }

        private Collider CharacterCollider()
        {
            return _stage.Model != null ? _stage.Model.GetComponentInChildren<Collider>() : null;
        }

        private VrmCharacter CharacterComponent()
        {
            return _stage.ModelAnchor != null ? _stage.ModelAnchor.GetComponent<VrmCharacter>() : null;
        }
    }
}
