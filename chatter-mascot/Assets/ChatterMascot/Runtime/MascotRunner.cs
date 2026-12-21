using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using ChatterMascot.Audio;
using ChatterMascot.Net;
using ChatterMascot.Playback;
using ChatterMascot.Protocol;
using ChatterMascot.Settings;
using ChatterMascot.Ui;
using ChatterMascot.Vrm;
using UnityEngine;

namespace ChatterMascot
{
    /// <summary>
    /// 配信された発話を音にする常駐コンポーネント。<c>core/src/player/index.ts</c> にあたる。
    ///
    /// <b>判断ロジックを持たない。</b> 何をいつ取りに行き、いつ鳴らし、いつ ack するかは
    /// <see cref="PlaybackQueue"/> に出してある。ここはコマンドを実行して結果をイベントとして
    /// 戻すだけのドライバと、起動・終了の配線。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MascotRunner : MonoBehaviour
    {
        [Header("接続先")]
        [Tooltip("chatter-agent-server の WebSocket。音声は同じ authority から HTTP で取る")]
        [SerializeField] private string serverUrl = "ws://127.0.0.1:8570";

        /// <summary>
        /// フレームレートの上限。
        ///
        /// ★ <b>Unity の既定は無制限。</b> テンプレートの <c>vSyncCount: 0</c> と
        ///   <c>Application.targetFrameRate = -1</c> の組み合わせで、Cube 1個のシーンでも
        ///   <b>CPU 261% / GPU 93.5%</b> まで行った（実測）。常駐アプリなので電力に直接効く。
        ///
        /// ★ <b><c>vSyncCount</c> ではなくこちらで絞ること。</b>
        ///   <c>targetFrameRate</c> は VSync が有効だと<b>無視される</b>ので、
        ///   <c>vSyncCount: 0</c> のままの方が確実に効く（透過ウィンドウで VSync が効くかも不明）。
        ///
        /// ★ <b>この 30 はデスクトップ限定の値。</b> Android XR ではヘッドセットの
        ///   リフレッシュレートに合わせる必要がある（→ #99）。VRM のリップシンクと
        ///   spring bone が入ったら見直す（→ #17）。
        ///
        /// ★ <b>デスクトップでは設定ファイルの <c>display.frameRate</c>（#88）がこの値を上書きする</b>
        ///   —— <see cref="SetTargetFrameRate"/> 経由で、<c>Awake</c> の後（設定を読み終えたところ）
        ///   から効く。<b>Android では反映しない</b>（→
        ///   <c>Settings.SettingsMapping.AppliesFrameRate</c>）—— <c>settings.json</c> に値が
        ///   書かれていても、この <c>[SerializeField]</c> の既定がそのまま権威になる。
        ///   ヘッドセットのリフレッシュレートに合わせる話（#99）が入るまではここが権威。
        /// </summary>
        [Header("表示")]
        [Tooltip("フレームレートの上限。常駐アプリなので電力に直接効く。0 以下なら制限しない。" +
                 "デスクトップでは設定ファイルの display.frameRate（SetTargetFrameRate）がこれを上書きする")]
        [SerializeField] private int targetFrameRate = 30;

        [Header("再生")]
        [Tooltip("音を出す AudioSource。未設定なら自分に付いているものを使う")]
        [SerializeField] private AudioSource audioSource;

        /// <summary>
        /// 無音がこれだけ続いたらオーディオ出力デバイスを手放す。
        ///
        /// ★ <b>効き方はプラットフォームで違う</b>（→ <c>SpeechPlayerFactory</c>）。
        ///   <b>macOS では何もしない</b> —— 1発話 = 1プロセスなので、鳴り終われば
        ///   OS がデバイスを解放する。手放すものが残っていない。
        ///   <b>Android / iOS でだけ</b> <c>AudioSettings.Mobile.StopAudioOutput()</c> が走る。
        ///
        /// ★ <b>短くしすぎないこと。</b> 文と文の間で往復すると、Bluetooth では
        ///   A2DP の張り直しが毎文入って<b>かえって悪化する</b>。長すぎる害は
        ///   省電力が薄れるだけ（無害側）。
        /// </summary>
        [Tooltip("無音がこれだけ続いたら出力デバイスを手放す（ミリ秒）。0 以下で無効")]
        [SerializeField] private int audioIdleSuspendMs = 5000;

        /// <summary>
        /// 再生の開始が実際に音になるまでのラグ。エンベロープの索引をこのぶん戻す。
        ///
        /// ★ <b>これは macOS（<c>afplay</c>）用の値。</b> <c>Process.Start</c> は音が出るより前に
        ///   返るので、補正しないと<b>口が音より先に動く</b>。Unity 内蔵オーディオの実装
        ///   （<c>AudioClipPlayer</c>）では 0 が正しい —— 原理的には発話ごとに持つべきだが、
        ///   <c>MascotRunner</c> は <see cref="ISpeechPlayer"/> 型しか持たない。
        ///   Android を入れるとき（#97）に <c>ILipSyncSource</c> へ移す。
        ///
        /// ★ <b>負の側へ倒さないこと。</b> 口が音より先に動くより、遅れるほうが自然に見える。
        ///
        /// ★ <b>既定 120 は実測値</b>（2026-08-29 / macOS 26.6.2 / 内蔵スピーカー）。
        ///   CoreAudio の <c>kAudioDevicePropertyDeviceIsRunningSomewhere</c> を 2ms 間隔で
        ///   ポーリングして、<c>Process.Start</c> から出力デバイスが動き出すまでを直接測ると
        ///   <b>中央値 116ms</b>（n=5、100〜134ms）だった。
        /// ★★ <b><c>PlayAsync</c> の較正ログ（実時間 − WAV の長さ）をそのまま入れないこと。</b>
        ///   あれは <b>約 470ms</b> を示すが、内訳は<b>起動ラグ 116ms + 終了処理 357ms</b>で、
        ///   欲しいのは前者だけ。後者を足すと口が音より 0.35 秒**遅れる**。
        /// ★ <b>Bluetooth ではもっと大きい。</b> 上の実測は内蔵スピーカー。A2DP の遅延は
        ///   デバイス側で更に乗るので、そこが気になったら Inspector で上げる。
        ///   <b>秒数を仕様として扱わないこと。</b>
        /// </summary>
        [Tooltip("再生開始から実際に音が出るまでのラグ（ミリ秒）。macOS の afplay 用。0 で補正しない")]
        [SerializeField] private int lipSyncOffsetMs = 120;

        /// <summary>
        /// 発話中だけフレームレートを上げる逃げ道。<b>既定 0（変えない）。</b>
        ///
        /// ★ <b>常時上げないこと。</b> 常駐アプリの電力設計（#55）を壊す。エンベロープの刻み
        ///   （20ms）は表示（30fps = 33.3ms）と割り切れないが、<c>SpeakingSet.Mouth</c> が
        ///   <b>区間の最大</b>を取るので 30fps でも立ち上がりは落ちない。ここを開けるのは
        ///   「それでも口が階段状に見える」と実機で判断したときだけ。
        /// </summary>
        [Tooltip("発話中だけのフレームレート上限。0 以下なら変えない（常駐アプリの電力設計に直接効く）")]
        [SerializeField] private int speakingFrameRate = 0;

        [Header("キュー")]
        [Tooltip("再生中の1件を含めて、いくつ先まで音声を取りに行くか")]
        [SerializeField] private int lookahead = 3;

        [Tooltip("これより古い発話は音を出さずに飛ばす（ミリ秒）。0 なら無効")]
        [SerializeField] private int speechMaxAgeMs = 0;

        [Tooltip("音声の取得1回あたりの上限（ミリ秒）。サーバーの合成タイムアウトと揃える必要は無い")]
        [SerializeField] private int audioFetchTimeoutMs = 60000;

        /// <summary>
        /// 時間で進む判断（古さ・stall watchdog・503 のバックオフ）を進める間隔。
        ///
        /// ★ <c>PlaybackOptions.AudioRetryMs</c>（既定1秒）と揃えること。503 からの取り直しは
        ///   「バックオフが明けた後の最初の Tick」で起きるので、ここが長いとその分だけ復帰が遅れる。
        /// </summary>
        private const float TickIntervalSeconds = 1f;

        private PlaybackState _state;

        /// <summary>
        /// いま鳴っている発話の <c>kind</c> / <c>emotion</c>。<b>読むだけ</b>。
        /// <see cref="_speaking"/> はフィールド初期化子で作るので、<c>Start</c> 前でも
        /// <c>null</c> にならない（そのまま <c>false</c> が返る）。
        ///
        /// ★ <b><c>false</c> のとき <c>Assistant</c> / <c>Neutral</c> に倒すのは
        ///   <see cref="SpeakingSet.TryGetFace"/> 側の契約</b>で、<c>VrmCharacter.LateUpdate</c> が
        ///   それに乗っている（呼び出し側で <c>Speaking ? kind : 既定</c> と書き直していない）。
        ///
        /// ★ <b><see cref="PlaybackState"/> を丸ごと公開しないこと。</b> 以前は
        ///   <c>public PlaybackState State</c> で公開していたが、<c>PlaybackState</c> のフィールドは
        ///   すべて <c>public</c> で、<c>Items</c> は可変 <c>Dictionary</c>、<c>Seen</c> /
        ///   <c>SeenOrder</c> は二重読み上げ防止の要 —— 将来の消費者が1行書き換えるだけで
        ///   <c>CLAUDE.md</c>「絶対に守ること」6（<c>seq</c> / <c>epoch</c> の契約）を静かに破れる。
        ///   必要な情報だけを返すメソッドにして、書き込む口を作らない。
        /// ★ <b>書き込むと <see cref="PlaybackQueue"/> の状態機械が壊れる。</b>
        ///   コマンドを増やす口ではない。
        ///
        /// ★★ <b>#58 で <c>SpeakingView</c> から移した。</b> あちらは <c>PlaybackState.Items</c> を
        ///   走査していたが、<c>Orphans</c> は音声ハンドルしか持たず <c>Record</c> を持たないので、
        ///   <b>孤児が鳴っている間は常に <c>false</c></b> だった。<see cref="SpeakingSet"/> は
        ///   再生開始時に写し取るので、その穴が閉じている。
        /// </summary>
        public bool TryGetSpeaking(out SpeechKind kind, out Emotion emotion)
        {
            long order;
            return TryGetSpeaking(out kind, out emotion, out order);
        }

        /// <summary>
        /// <see cref="TryGetSpeaking(out SpeechKind, out Emotion)"/> に、鳴っている文の
        /// 開始順（<c>order</c>）を足したもの（#70。<c>EmotionMotionTrigger.Update</c> に渡す）。
        ///
        /// ★★ <b>なぜ <c>order</c> が要るか。</b> 先読みが効いていると、文の切れ目で
        ///   <c>Speaking</c> は <c>false</c> に落ちない——<c>AfplaySpeechPlayer.PlayAsync → End →
        ///   Dispatch(Played) → 次の Play → BeginSpeaking</c> が<b>同じ継続で同期に走る</b>ため、
        ///   1文が終わって次の文が始まる境目でも <see cref="SpeakingSet"/> の <c>Count</c> は
        ///   0 に落ちる隙が無い。だから「新しい文が鳴り始めた」を <c>Speaking</c> の立ち上がりでは
        ///   検出できず、<c>SpeakingSet.Entry.Order</c>（<c>Begin</c> するたび進む通し番号）の
        ///   変化でしか取れない。無ければ <c>-1</c>。
        /// </summary>
        public bool TryGetSpeaking(out SpeechKind kind, out Emotion emotion, out long order)
        {
            // ★ 引数の順が逆（TryGetFace は emotion が先）。呼び出し側の並びは
            //   VrmCharacter が使っているものなので、こちらで受け替える
            return _speaking.TryGetFace(out emotion, out kind, out order);
        }

        /// <summary>
        /// 再生音量（<b>0.0〜1.0</b>。既定 1.0）。ChatterAgent が設定ファイルへ書き、次の発話から効く。
        /// 画面には 0〜100% で出る（→ <c>Settings.SettingsMapping.VolumeChoices</c>）。
        ///
        /// ★★ <b>ミュートの代わりにしないこと。</b> <c>0</c> にしても
        ///   <c>afplay</c> のプロセスは起動し、実時間ぶん走る。ミュートは
        ///   <see cref="Audio.MutedSpeechPlayer"/> が「声だけ消す」形で担う
        ///   （ack は通常経路のまま出す）。
        ///
        /// ★ <b>効かせ方がプラットフォームで違う。</b> macOS は <c>afplay -v</c>
        ///   （getter を再生側へ渡してある）、Android は<b>テンプレートの
        ///   <see cref="AudioSource.volume"/></b>（ふだんはテンプレート自身が鳴らすので、
        ///   ここを書けば鳴っている最中の音にも効く。発話が重なったときだけ使う 2 本目以降の voice は、
        ///   作ったときにテンプレートの設定を写す）。
        ///
        /// ★★ <b>上限が 1.0 なのは、その違いを設定に持ち込まないため</b>
        ///   （→ <c>Settings.SettingsMapping.VolumeMax</c>）。<see cref="AudioSource.volume"/> は
        ///   Unity 側で 0〜1 にクランプされるので、1.0 超えは Android で黙って no-op になる。
        /// </summary>
        public float Volume
        {
            get { return _volume; }
            set
            {
                _volume = SettingsMapping.Normalize(
                    value, SettingsMapping.VolumeMin, SettingsMapping.VolumeMax, SettingsMapping.VolumeStep);
                // ★ Android 側はテンプレートに書く。macOS 側は getter 越しに読まれるので何もしない
                if (audioSource != null) audioSource.volume = _volume;
            }
        }

        /// <summary>
        /// 接続先（<c>ws://host:port</c>）。
        ///
        /// ★ 起動引数（<c>-serverUrl</c>）で上書きされた後の<b>実際の値</b>を返すこと。
        ///   <c>[SerializeField]</c> をそのまま読むと、引数で別のサーバーを指したときに
        ///   読み手だけ元のサーバーを見に行く。
        /// ★★ <b>その約束は <c>Awake</c> で上書きすることで守られている</b>
        ///   （→ <see cref="ResolveServerUrl"/>）。他コンポーネントの <c>Start</c> が読みうるので、
        ///   上書きを <c>Start</c> でやると<b>順序が未規定になる</b>。
        /// ★ <b>LAN から探すとき（→ <see cref="ResolveServerUrl"/>）は、見つかるまで既定値のまま。</b>
        ///   決まる前に読んでも既定値を焼くだけなので、読み手を足すときはセッションの開始後に読むこと。
        /// ★ <b>ペアリングと繋ぎ方の切り替え（<see cref="Reconnect"/> / <see cref="ApplyConnection"/>）で
        ///   変わりうる。</b> 値を持ち越さず、使う時点で読むこと。
        /// </summary>
        public string ServerUrl
        {
            get { return serverUrl; }
        }

        /// <summary>今のクライアントがサーバーに繋がっているか。設定パネルの表示用。</summary>
        public bool ServerConnected { get; private set; }

        /// <summary>繋がっておらず、繋がらない旨の案内を出した後か。設定パネルの表示用。</summary>
        public bool ServerUnreachable =>
            !ServerConnected && (_warnedUnreachable || (_discovering && _warnedDiscoveryNotFound));

        /// <summary>LAN から接続先を探している最中か。設定パネルの表示用。</summary>
        public bool ServerDiscovering => _discovering;

        /// <summary>
        /// 今の接続先に送る共有トークン。空なら未指定。繋ぎ方（<c>connection.mode</c>）で元の値が変わる
        /// （<c>custom</c> は <c>customToken</c>、それ以外は <c>token</c>。→ <see cref="ConnectionTarget"/>）。
        ///
        /// ★ <see cref="ServerUrl"/> と同じ <c>settings.json</c> から <c>Awake</c> で読む
        ///   （→ <see cref="ResolveServerUrl"/>）。以後はペアリングと繋ぎ方の切り替え
        ///   （<see cref="Reconnect"/> / <see cref="ApplyConnection"/>）のときだけ変わる。
        ///   <b>値そのものをログに出さないこと</b> ——
        ///   出してよいのは「あるかどうか」だけ。
        /// ★★ <b>トークンは接続先と対になる値。</b> 指定した接続先へ Mac のトークンを送ると、
        ///   別のホストへ資格情報を渡すことになる。
        ///   <b>起動引数（<c>-serverUrl</c>）で接続先を上書きしたときも空にする</b>——URL だけ差し替えて
        ///   トークンを残すと、別ホストへ元のサーバーの資格情報を平文で送る。トークンを渡す
        ///   起動引数は無い（<c>ps</c> に値が見えるため）——トークンが要る接続先は
        ///   <c>settings.json</c> の <c>connection</c> で指定する。
        /// </summary>
        public string ServerToken { get; private set; } = "";

        /// <summary>
        /// <c>connection.assetSync</c>（<c>"auto"</c> / <c>"off"</c>）。<c>Awake</c> で読み、
        /// 設定パネルで繋ぎ方を替えたとき（<see cref="ApplyConnection"/>）に読み直す。★ 接続先を <c>-serverUrl</c> で上書きしたかどうかとは無関係
        /// ——同期の可否は接続先そのものとは別の設定なので、<see cref="ResolveServerUrl"/> は
        /// 上書きの分岐に入る前にこれを読む。
        /// </summary>
        private string _assetSyncMode = SettingsMapping.DefaultAssetSync;

        /// <summary>
        /// 接続先が固定か（<c>custom</c> / <c>tailscale</c> の接続先、または <c>-serverUrl</c>）。
        /// <c>lan</c>（探索か既定）なら <c>false</c>。繋がらないときの案内の選び方が変わる
        /// （→ <see cref="UnreachableNotices.Decide"/>）。<see cref="Reconnect"/> では変えない。
        /// </summary>
        private bool _fixedTarget;

        /// <summary>
        /// <c>[SerializeField]</c> の接続先（<c>adb reverse</c> の経路）。<see cref="ResolveServerUrl"/> が
        /// <see cref="serverUrl"/> を上書きする前に覚え、LAN に戻すときの行き先にする。
        /// </summary>
        private string _defaultServerUrl;

        /// <summary>
        /// synced/ の1リクエストあたりの上限（ミリ秒）。★ モデルは数十 MB になりうるので、
        /// 音声（<see cref="audioFetchTimeoutMs"/>）より長く取る。
        /// </summary>
        private const int AssetSyncTimeoutMs = 120000;

        /// <summary>
        /// 一時ミュートの状態。<b>読み書きの両方に使う</b>。
        /// </summary>
        public MuteState Mute
        {
            get { return _mute; }
        }

        /// <summary>
        /// 区間 <c>[from, to]</c>（<c>Time.realtimeSinceStartupAsDouble</c> の秒）における
        /// 口の開きの元になる値（<b>生の RMS。ゲイン前</b>）。
        ///
        /// ★ <b>点ではなく区間で問い合わせること。</b> エンベロープの刻み（20ms）は
        ///   表示（30fps = 33.3ms）と割り切れないので、点サンプリングすると
        ///   <b>4割のフレームを読み飛ばす</b>。<c>from</c> を持つのは呼び出し側
        ///   （<c>MouthTracker</c>）—— ここに持たせると<b>このメソッドが冪等でなくなる</b>。
        /// </summary>
        public float Mouth(double from, double to)
        {
            return _speaking.Mouth(from, to, lipSyncOffsetMs);
        }

        private SpeechClient _client;
        private AudioFetcher _fetcher;
        private ISpeechPlayer _player;
        private AudioIdleGate _idleGate;

        /// <summary>LAN から接続先を探している間は <c>true</c>。セッション（<see cref="BeginSession"/>）はまだ始まっていない。</summary>
        private bool _discovering;
        private float _nextDiscoveryPollAt;
        private float _discoveryStartedAt;
        private float _discoveryRestartedAt;
        private bool _warnedUnreachable;
        private bool _connectedOnce;

        /// <summary>設定パネルで接続先を替えた直後は <c>true</c>。最初の失敗で案内を出す。繋がれば戻る。</summary>
        private bool _switchedByUser;
        private bool _warnedDiscoveryNotFound;

        /// <summary>探索結果を見に行く間隔。</summary>
        private const float DiscoveryPollIntervalSeconds = 0.5f;

        /// <summary>
        /// 見つかるまでこの間隔で探索を張り直す。NsdManager は広告を1つの探索につき1回しか通知しないので、
        /// 解決に失敗した・後から起動した server はこうしないと拾えない。
        /// </summary>
        private const float DiscoveryRestartSeconds = 10f;

        /// <summary>接続の確立にこの回数続けて失敗したら、確認すべきことを1回だけ知らせる。</summary>
        private const int ConnectFailureNoticeCount = 5;

        /// <summary>トークン無しで接続先の応答を確かめる待ち時間（ミリ秒）。</summary>
        private const int ProbeTimeoutMs = 5000;

        /// <summary>この間見つからなければ、確認すべきことを1回だけ知らせる。</summary>
        private const float DiscoveryNotFoundNoticeSeconds = 10f;

        /// <summary>
        /// いま鳴っている発話。<b>フィールド初期化子で作ること</b> —— <c>VrmCharacter</c> は
        /// フレーム1から <see cref="TryGetSpeaking"/> / <see cref="Mouth"/> を呼ぶので、
        /// <c>Start()</c> を待つと呼び出し側に null チェックが要る。
        /// </summary>
        private readonly SpeakingSet _speaking = new SpeakingSet();

        /// <summary>
        /// 一時ミュート。<b>ここが所有者</b>で、他は <see cref="Mute"/> 越しに触る。
        ///
        /// ★ <b>フィールド初期化子で作ること。</b> <c>Start</c> の前に
        ///   他コンポーネントが読みに来うる（実行順は保証されない）。
        /// </summary>
        private readonly MuteState _mute = new MuteState();
        private float _volume = 1f;

        /// <summary>
        /// <see cref="speakingFrameRate"/> の借用。<b>1本だけ取り回す。</b>
        ///
        /// ★ <b>発話ごとに借りて返す形にしないこと。</b> <c>FrameRateBudget</c> は深さで
        ///   数えるので動きはするが、返し忘れが1回でもあると<b>恒久的に上げたままになり、
        ///   常駐アプリの電力設計（#55）が黙って死ぬ</b>。
        /// </summary>
        private IDisposable _speakingBoost;

        /// <summary>
        /// 取得済みの音声。キーは <c>"{epoch}:{seq}"</c>。
        ///
        /// ★ <b>中身は再生の実体ごとに違う</b>（<c>ISpeechPlayer.Prepare</c> が作る不透明なハンドル）。
        ///   解放は <c>_player.Discard</c> に任せ、ここでは寿命だけを見る。
        /// ★ <b><c>seq</c> だけをキーにしないこと。</b> 採番のやり直しを跨いだ瞬間に別の文と衝突する。
        /// ★ <b>サーバーの epoch をそのままキーに使わないこと</b>（外部由来の文字列）。
        ///   状態機械が読み替えた<b>プロセス内の連番</b>を使う。
        /// </summary>
        private readonly Dictionary<string, object> _handles = new Dictionary<string, object>();

        /// <summary>
        /// 終了を待たせるのに使える予算。
        ///
        /// ★ 切ること。応答しない相手を掴むと<b>アプリが終了しなくなる</b>。
        ///   参照実装（<c>core/src/player/index.ts</c>）の <c>step()</c> も予算付きで待っている。
        /// </summary>
        private const int ShutdownBudgetMs = 3000;

        /// <summary>
        /// <c>Application.Quit()</c> を呼び直す上限と間隔。
        ///
        /// ★ <b>「効かないこと」を観測するための仕組み。</b>
        ///   <a href="https://github.com/schwarz9791/chatter-agent/issues/68">#68</a> の仮説
        ///   （<c>wantsToQuit</c> で <c>false</c> を返した後の <c>Quit()</c> が macOS で
        ///   無視されている）が当たっているかは、<b>再試行のログが出るかどうかでしか分からない</b>。
        ///   当たっていれば手当てはネイティブ側
        ///   （<a href="https://github.com/schwarz9791/chatter-agent/issues/75">#75</a> の
        ///   <c>replyToApplicationShouldTerminate:</c>）になるが、
        ///   <b>原因が確定する前にネイティブを足すと、効いた理由が分からなくなる</b>。
        /// </summary>
        private const int QuitMaxAttempts = 3;
        private const double QuitRetryIntervalSeconds = 2;

        private float _nextTickAt;
        private bool _shuttingDown;
        private bool _quitRequested;

        /// <summary>後始末が終わり、あとは <c>Application.Quit()</c> を呼ぶだけの状態。</summary>
        private bool _quitPending;

        /// <summary>
        /// <b>実機確認専用。</b> 最初の終了要求を1回だけ強制的に保留する（<c>-quitProbe</c>）。
        ///
        /// ★ <b>この経路は、これが無いと確かめられない。</b> 保留が起きるのは未 ack が
        ///   残っている数十 ms の窓（<c>AckFlushMs</c> 20ms + <c>Tick</c> の1フレーム）だけで、
        ///   <b>サーバーと実際の発話が無いと再現できない</b>。
        ///   <a href="https://github.com/schwarz9791/chatter-agent/issues/68">#68</a> の仮説
        ///   （<c>wantsToQuit</c> で <c>false</c> を返した後の <c>Quit()</c> が効かない）が
        ///   <b>長いあいだ未検証のまま残っていたのはこのため</b>。
        ///
        /// ★ <b>既定では絶対に立てないこと。</b> 立てると未 ack が無くても終了が1フレーム遅れる。
        /// </summary>
        private bool _quitProbe;
        private int _quitAttempts;
        private double _lastQuitAttemptAt;
        private bool _quitGaveUp;

        /// <summary>
        /// 接続ごとに1回で足りる警告のラッチ。
        ///
        /// ★ 読めないフレームは<b>壊れたプロデューサーが同じ形を送り続ける</b>ので、
        ///   毎フレーム出すとログが洪水になる。
        /// </summary>
        private bool _warnedBadFrame;
        private bool _audioDeclarationChecked;

        private void Awake()
        {
            // ★ 何より先に上限を入れる。無制限のままだと Update / コルーチンが毎秒数千回回り、
            //   メインスレッドが飽和して**サーバーの ping に pong を返せなくなる**
            //   （症状は「アプリが重い」より先に「接続が繰り返し切れる」として出る）
            // ★ **Application.targetFrameRate を直接書かないこと。** VRM の読み込み中だけ
            //   上限を上げる借り手が居る（VrmStage）ので、「戻す先」の宣言をここ1箇所に集める。
            //   直接書くと、借り手が Awake より先に走ったときに Unity 既定の -1 を
            //   保存して復元し、**上限が恒久的に消える**（→ FrameRateBudget）
            FrameRateBudget.SetBaseline(targetFrameRate);

            // 報告がどのビルドのものか分かるように
            Debug.Log($"[Mascot] version: {Application.version}");

            if (audioSource == null) audioSource = GetComponent<AudioSource>();
            if (audioSource == null) audioSource = gameObject.AddComponent<AudioSource>();
            audioSource.playOnAwake = false;

            Application.wantsToQuit += OnWantsToQuit;

            // ★ Awake で読むこと。Start は serverUrl が不正だと最後まで走らない
            _quitProbe = CommandLine.Flag("-quitProbe");
            if (_quitProbe) Debug.Log("[Mascot] -quitProbe: forcibly deferring the first quit request, once only");

            ResolveServerUrl();
            StartAssetSyncIfNeeded();
            StartReleaseCheckIfNeeded();
        }

        /// <summary>起動のたびに1回だけ新版を確かめる。失敗しても <c>Awake</c> は止めない。</summary>
        private void StartReleaseCheckIfNeeded()
        {
            try
            {
                if (!ReleaseCheck.ShouldCheck(Application.platform, Application.installerName)) return;
                _ = ReleaseCheck.CheckAsync(Application.version);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Mascot] Failed to start release check: " + e.Message);
            }
        }

        /// <summary>
        /// 起動時の同期。ファイルの値（<see cref="_assetSyncMode"/>）が OFF なら何もしない。
        /// 手で起こすときは呼び出し側が設定の現在値を見て <see cref="TryStartAssetSync"/> を呼ぶ。
        /// </summary>
        private void StartAssetSyncIfNeeded()
        {
            if (_assetSyncMode == SettingsMapping.AssetSyncOff) return;
            TryStartAssetSync(requested: false);
        }

        private Task _assetSync;

        /// <summary>同期が走っているか。</summary>
        public bool AssetSyncRunning => _assetSync != null && !_assetSync.IsCompleted;

        /// <summary>
        /// <c>synced/</c> の更新を起こす（#117。<c>ResolveServerUrl</c> の<u>後</u>——接続先とトークンが
        /// 要る）。<paramref name="requested"/> は手で起こしたか（結果を端末に出す条件が変わる）。
        /// 起こせたら <c>true</c>。同期できない環境・例外・既に走っている間（起動時のものを含む）は <c>false</c>。
        ///
        /// ★ デスクトップでは何もしない。サーバーと同じファイルシステムを直接読んでいるので
        ///   同期の意味が無い（→ <c>Vrm.AssetPath</c> の doc）。
        /// ★ <b>反映は次回の起動から。</b> <c>VrmStage</c> / <c>VrmIdleAnimation</c> /
        ///   <c>VrmMotionPlayer</c> は起動時に1回だけ読むので、ここで取得しても今のセッションの
        ///   見た目は変わらない。
        /// ★ 発話経路と独立に走らせる。ここで例外を漏らすと <c>Awake</c> ごと止まり、
        ///   シーンの残りの初期化に道連れが出る——握りつぶしてログだけ出す。
        /// </summary>
        public bool TryStartAssetSync(bool requested)
        {
            if (AssetSyncRunning) return false;
            // ★ 接続先が決まる前は同期できない。決まったら Update が起こし直す
            if (_discovering) return false;

            try
            {
                var env = AssetEnvFactory.Current();
                if (env.HasUserConfigDirectory) return false;

                // ★ 完全修飾で呼ぶこと（→ Start() の同じ注意）。serverUrl は -serverUrl や
                //   settings.json の値をそのまま持ちうるので、ここでも検査してから使う
                if (!ChatterMascot.Net.ServerUrl.IsValid(serverUrl)) return false;

                var syncedRoot = AssetPath.Join(env.PersistentDataPath, AssetPath.SyncedDirectory);
                if (string.IsNullOrEmpty(syncedRoot)) return false;

                var client = new AssetSyncClient(
                    AudioFetcher.DeriveAudioBaseUrl(serverUrl), AssetSyncTimeoutMs, ServerToken, syncedRoot);
                client.Log += message => Debug.Log("[Mascot] " + message);
                client.Warn += message => Debug.LogWarning("[Mascot] " + message);
                // ★ 変わったときだけ端末に出す（手で起こしたときは変化なしも出す）。反映は次回の
                //   起動なので、その場で見た目が変わらないことを文面でそのまま言う（→ DescribeResult）
                client.Completed += (fetched, planned, deleted) =>
                    DeviceToast.Show(AssetSyncClient.DescribeResult(fetched, planned, deleted, requested));
                // ★ マニフェストの取得・解釈に失敗したことも端末に出す。サーバーが落ちている・
                //   端末が別の Wi-Fi にいる・トークンが古い、という一番踏む失敗が無音にならないため
                client.Failed += DeviceToast.Show;

                Debug.Log("[Mascot] Triggering synced/ update. It takes effect from the next launch");
                _assetSync = client.SyncAsync();
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Mascot] Failed to trigger synced/ update: " + e.Message);
                return false;
            }
        }

        /// <summary>
        /// 表示のフレームレート上限を変える（設定ファイル、#88）。<see cref="targetFrameRate"/> の doc。
        ///
        /// ★ <b><c>Application.targetFrameRate</c> を直接書かないこと</b>（→ <c>FrameRateBudget</c>）。
        ///   ここは「戻す先」を宣言し直すだけで、VRM 読み込み中などの一時的な引き上げ
        ///   （<see cref="FrameRateBudget.Boost"/>）が効いている間は、借用が終わってから反映される。
        /// </summary>
        public void SetTargetFrameRate(int frameRate)
        {
            targetFrameRate = frameRate;
            FrameRateBudget.SetBaseline(targetFrameRate);
        }

        /// <summary>
        /// <see cref="serverUrl"/> と <see cref="ServerToken"/> を決める。優先順位は
        /// <c>-serverUrl</c>（起動引数）＞ <c>settings.json</c> の繋ぎ方（<c>connection.mode</c>）。
        /// 繋ぎ方が <c>custom</c> なら <c>serverUrl</c>、<c>tailscale</c> なら <c>tailscaleUrl</c>
        /// （どちらも空なら <c>lan</c> と同じ）。<c>lan</c> は探索（Android でトークンがあるときだけ）＞
        /// <c>[SerializeField]</c> の既定。
        ///
        /// ★ <b>探索のときは接続先が見つかるまで決まらない</b>——<see cref="_discovering"/> の間は
        ///   <see cref="serverUrl"/> は既定のままで、<see cref="Update"/> が決めて
        ///   <see cref="BeginSession"/> を呼ぶ。見つからない間もループバックへは倒さない。
        ///
        /// ★★ <b>起動引数で上書きしたときは <see cref="ServerToken"/> の doc を見ること</b>
        ///   —— ファイルのトークンは使わない。
        ///
        /// ★★ <b><c>Start</c> ではなく <c>Awake</c> で行うこと。</b> <see cref="ServerUrl"/> を
        ///   <c>Start</c> で読む側とは<b>2つの <c>Start</c> の相対順序が保証されない</b>。
        ///   先に読まれると <c>[SerializeField]</c> の既定値が焼かれ、再生と読み手が
        ///   別のサーバーを見る状態がセッション中ずっと続く。
        ///   <c>Awake</c> に置けば、後から来る <c>Start</c> より必ず先に済む。
        ///
        /// ★ <b>検証（<c>ServerUrl.IsValid</c>）は <c>Start</c> のまま。</b> あちらは
        ///   「<c>_client</c> を作れるか」の話で、読み手の順序とは別の関心事。
        ///
        /// ★★ <b>設定ファイルは専用のストアを作らず、ここで直接・1回だけ読む。</b> 書き手は
        ///   <c>MascotSettingsHost</c> だけで、こちらは<b>読むだけで一切書かない</b>ので、
        ///   2つのストアが同じファイルへ競合して書く問題は起こらない。
        ///   外から（<c>adb</c> など）ファイルを書き換えても<b>次回の起動まで反映されない</b>。
        ///   起動中に繋ぎ直すのはペアリングと設定パネルの繋ぎ方の切り替え
        ///   （<see cref="Reconnect"/> / <see cref="ApplyConnection"/>）だけで、その値はここではなく
        ///   呼び出し側が渡す。
        /// </summary>
        private void ResolveServerUrl()
        {
            _defaultServerUrl = serverUrl;
            var settingsPath = SettingsLocation.Resolve(AssetEnvFactory.Current());
            var fromFile = ReadConnectionSettings(settingsPath);

            // ★ 上書きの分岐に入る前に読む。同期の可否は接続先そのものとは別の設定
            _assetSyncMode = fromFile.AssetSync;

            var overridden = CommandLine.Argument("-serverUrl");
            if (!string.IsNullOrEmpty(overridden))
            {
                // ★ ファイルのトークンは使わない（→ ServerToken の doc）。判定はここ1箇所で足りる
                ServerToken = "";
                Debug.Log("[Mascot] Token: not used because the launch argument overrides the server");
                Debug.Log($"[Mascot] serverUrl: using launch argument (\"{overridden}\")");
                serverUrl = overridden;
                _fixedTarget = true;
                return;
            }

            var target = ConnectionTarget.Resolve(fromFile);
            _fixedTarget = !target.IsLan;
            ServerToken = target.Token;
            // ★ 値は出さない。401 の切り分けには「持っているか」だけで足りる
            Debug.Log($"[Mascot] Connection mode: {fromFile.Mode}");
            Debug.Log(ServerToken.Length > 0 ? "[Mascot] Token: set" : "[Mascot] Token: not set");

            if (!target.IsLan)
            {
                // ★ ファイルのパスと「Inspector の値は使っていない」を添える。Editor の再生でも
                //   ここを通るので、デスクトップで connection を試したことがあると気付かないまま
                //   Inspector の serverUrl を変えても反映されない
                Debug.Log($"[Mascot] serverUrl: using \"{target.Url}\" from settings file (\"{settingsPath}\") " +
                          "(Inspector value is not used)");
                serverUrl = target.Url;
                return;
            }

            // ★ lan では serverUrl（「指定」の接続先）を見ない
            if (ServerDiscovery.ShouldDiscover(Application.platform, "", ServerToken)
                && ServerDiscovery.Start())
            {
                _discovering = true;
                _discoveryStartedAt = Time.realtimeSinceStartup;
                _discoveryRestartedAt = _discoveryStartedAt;
                Debug.Log("[Mascot] serverUrl: no server in settings file, searching the LAN (_chatter-agent._tcp)");
                return;
            }

            Debug.Log($"[Mascot] serverUrl: using default (\"{serverUrl}\")");
        }

        /// <summary>探索の結果を見て、見つかっていればセッションを始める。</summary>
        private void PollDiscovery()
        {
            var now = Time.realtimeSinceStartup;
            if (now < _nextDiscoveryPollAt) return;
            _nextDiscoveryPollAt = now + DiscoveryPollIntervalSeconds;

            string host, name;
            int port;
            if (ServerDiscovery.TryTake(out host, out port, out name))
            {
                var url = ChatterMascot.Net.ServerUrl.FromHostPort(host, port);
                if (url == null)
                {
                    Debug.LogWarning($"[Mascot] Cannot build a server URL from discovered {name} (\"{host}\":{port}). Discarding it and leaving it to the next discovery");
                    return;
                }

                Debug.Log($"[Mascot] serverUrl: using {url} of {name} found on the LAN");
                // ★ セッションが始まっていれば繋ぎ直し、始まっていなければ開始する（どちらも Reconnect が見分ける。
                //   BeginSession はセッションにつき1回）。探索の停止もここで済む
                Reconnect(url, ServerToken);
                StartAssetSyncIfNeeded();
                return;
            }

            if (now - _discoveryRestartedAt >= DiscoveryRestartSeconds)
            {
                _discoveryRestartedAt = now;
                ServerDiscovery.Stop();
                ServerDiscovery.Start();
            }

            if (!_warnedDiscoveryNotFound && now - _discoveryStartedAt >= DiscoveryNotFoundNoticeSeconds)
            {
                _warnedDiscoveryNotFound = true;
                Debug.LogWarning("[Mascot] No server found on the LAN. Still searching");
                DeviceToast.Show(UiText.For(Application.systemLanguage).ServerNotFoundToast);
            }
        }

        /// <summary>読めなければ（無い・壊れている）既定を返す。<c>SettingsJson</c> と同じ「throw しない」作法。</summary>
        private static MascotSettings ReadConnectionSettings(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return MascotSettings.Defaults;

            string raw;
            try
            {
                raw = File.ReadAllText(path);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Mascot] Failed to read settings.json: " + e.Message);
                return MascotSettings.Defaults;
            }

            MascotSettings settings;
            string error;
            // ★ キー単位の警告は渡さない。同じファイルを MascotSettingsHost も読んで警告するので、
            //   ここでも出すと起動のたびに同じ行が2回ずつ並ぶ
            if (!SettingsJson.TryParse(raw, out settings, out error, null))
            {
                return MascotSettings.Defaults;
            }
            return settings;
        }

        /// <summary>
        /// 終了を1回だけ保留して、ack を投げ切ってから閉じる。
        ///
        /// ★ <b><see cref="OnDestroy"/> では間に合わない。</b> そこから
        ///   <c>_ = client.CloseAsync()</c> を投げても、await の継続が走る前に
        ///   プロセスが消える。喋り終えた ack が落ちると、次回起動でその文がもう一度鳴る。
        ///
        /// ★ <b>Editor の Play Mode 停止では保留できない。</b> Unity のドキュメントが
        ///   「The return value of this event is ignored when exiting Play mode in the Editor」と
        ///   明記している。イベント自体は呼ばれるが <c>false</c> が効かないので、
        ///   <b>この経路の確認はビルドした <c>.app</c> で行うこと</b>。
        ///
        /// ★ 保留できない経路（強制終了 / <c>SIGKILL</c>）では ack が落ちるが、
        ///   次回起動でその文がもう一度鳴るだけ。<b>取りこぼしより二重発話の方が軽い。</b>
        /// </summary>
        private bool OnWantsToQuit()
        {
            var pending = _client != null && _client.HasPendingWork;

            // ★ **実際の未 ack と、probe による強制を混ぜないこと。** 保留経路は probe でしか
            //   通らないので、混ぜると**この経路を通る実行はすべてログが嘘**になり、
            //   後から読む人が本物の未 ack と区別できない
            var forced = _quitProbe;
            // 1回だけ。2周目まで残すと ShouldDefer の「必ず通す」が試せない
            _quitProbe = false;

            var defer = ShutdownPolicy.ShouldDefer(pending || forced, _quitRequested);

            // ★ **必ず1行残すこと。** 保留したのか素通りしたのかは、ここでしか分からない。
            //   #68 の切り分けはこの行から始まる
            Debug.Log($"[Mascot] Quit request: unacked={(pending ? "yes" : "no")}" +
                      $"{(forced ? " (forced by probe)" : "")} " +
                      $"secondRound={_quitRequested} → {(defer ? "deferring" : "allowing")}");

            _quitRequested = true;
            if (!defer) return true;

            _ = ShutdownThenQuitAsync();
            return false;
        }

        /// <summary>
        /// 後始末が終わったら <c>Application.Quit()</c> を呼ぶ。効かなければ呼び直す。
        ///
        /// ★ <b><c>wantsToQuit</c> の継続からその場で呼ばないこと。</b>
        ///   <c>applicationShouldTerminate</c> に <c>NSTerminateCancel</c> を返した直後の
        ///   AppKit の状態とぶつかりうる、というのが #68 の仮説。フレームを1つ跨ぐ。
        /// </summary>
        private void PumpQuit()
        {
            if (!_quitPending) return;

            var now = Time.realtimeSinceStartupAsDouble;
            if (_quitAttempts == 0)
            {
                CallQuit(now);
                return;
            }

            if (ShutdownPolicy.ShouldRetryQuit(
                    now, _lastQuitAttemptAt, _quitAttempts, QuitMaxAttempts, QuitRetryIntervalSeconds))
            {
                CallQuit(now);
                return;
            }

            // ★ 撃ち止め。無限に呼び直すとログが洪水になり、別の原因（そもそも Quit() に
            //   到達していない）を隠してしまう
            if (_quitAttempts >= QuitMaxAttempts && !_quitGaveUp)
            {
                _quitGaveUp = true;
                Debug.LogError($"[Mascot] Application.Quit() called {QuitMaxAttempts} times but the app did not exit. " +
                               "The OS may be ignoring the quit request (#68)");
            }
        }

        private void CallQuit(double now)
        {
            _quitAttempts++;
            _lastQuitAttemptAt = now;
            Debug.Log($"[Mascot] Called Application.Quit() (attempt {_quitAttempts})");
            Application.Quit();
        }

        private async Task ShutdownThenQuitAsync()
        {
            _shuttingDown = true;

            var client = _client;
            _client = null;
            if (client != null)
            {
                var startedAt = Time.realtimeSinceStartupAsDouble;
                // ★ **この詳細は保留した経路でしか出ない。** 通常経路は投げ切るものが無いので
                //   閉じる過程を残す意味が無い。切り分けの入口（上の「Quit request」）は
                //   **両方の経路で出る**
                Debug.Log("[Mascot] Shutdown: closing connection");
                try
                {
                    // 予算内で閉じ切る。返らない相手のためにアプリを終了させないことはしない
                    var closing = client.CloseAsync();
                    var finished = await Task.WhenAny(closing, Task.Delay(ShutdownBudgetMs));
                    var ms = (int)((Time.realtimeSinceStartupAsDouble - startedAt) * 1000);
                    if (ReferenceEquals(finished, closing))
                    {
                        Debug.Log($"[Mascot] Shutdown: connection closed ({ms}ms)");
                    }
                    else
                    {
                        Debug.LogWarning($"[Mascot] Shutdown: used up the {ShutdownBudgetMs}ms budget. " +
                                         "Continuing without finishing the close");
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[Mascot] Exception during shutdown: " + e.Message);
                }
            }

            // ★ **ここで Application.Quit() を直接呼ばない**（→ <see cref="PumpQuit"/>）
            _quitPending = true;
        }

        private void Start()
        {
            // ★ 探索中は見つかってから（→ PollDiscovery）。_client などは null のまま
            //   Update / Dispatch / OnWantsToQuit / OnDestroy を通るが、どれも null を許している
            if (_discovering) return;
            BeginSession();
        }

        /// <summary>
        /// 接続先が決まった後の本体。<see cref="Start"/>（接続先が <c>Awake</c> で決まったとき）、
        /// <see cref="PollDiscovery"/>（探索で決まったとき）、<see cref="Reconnect"/>（セッション未開始のとき）の
        /// どれかから、セッションにつき1回だけ呼ぶ。
        /// </summary>
        private void BeginSession()
        {
            // ★ **ここで検査しないと「動いて見える死体」になる。**
            //   下の DeriveAudioBaseUrl は new Uri() を呼ぶので、Inspector に
            //   `127.0.0.1:8570`（スキーム無し）や空文字を入れただけで UriFormatException が
            //   飛び、Start() が最後まで走らない。すると _client が null のまま
            //   Update() の Tick も Dispatch も何も起こさず、**ウィンドウは出て、
            //   フレームレート上限も効いて、接続先のログすら出ない**。
            //   Player.log に埋もれたスタックトレース1本以外に手がかりが残らない
            // ★ 測定や切り分けのためにコマンドラインから差し替えられる。繋がらない URL を渡せば
            //   「サーバーに一度も繋がない状態」を**本番シーンのまま**作れる（→ docs/knowledge/mascot-speech.md）。
            //   専用のシーンを複製すると、#17 で VRM が入った瞬間に本番を代表しなくなり、
            //   **しかも失敗が見えない**（変わらずビルドでき、変わらず計測でき、
            //   ただ別のアプリを測っているだけになる）。
            //
            //   open Build/ChatterMascot.app --args -serverUrl ws://127.0.0.1:9
            //
            // ★★ **上書きそのものは Awake で済ませてある**（→ ResolveServerUrl）。ここに残すと、
            //   Start で ServerUrl を読む側が**先に読みうる**。
            // ★ 完全修飾で呼ぶこと。 このクラスは同名の public string ServerUrl プロパティを持つので、
            //   using しただけの型名は解決できない
            if (!ChatterMascot.Net.ServerUrl.IsValid(serverUrl))
            {
                Debug.LogError($"[Mascot] Invalid serverUrl: \"{serverUrl}\". " +
                               "Specify an absolute URL starting with ws:// or wss:// (e.g. ws://127.0.0.1:8570)");
                enabled = false;
                return;
            }

            var options = new PlaybackOptions
            {
                Lookahead = lookahead,
                MaxAgeMs = speechMaxAgeMs,
                NotBeforeMs = ResolveNotBeforeMs(),
                // サーバーは自分のキューにある分しか再送できないので、その上限を覚えていれば足りる
                SeenCapacity = 512,
            };
            _state = new PlaybackState(options);

            // ★ ミュートは音の層で実装する（→ MutedSpeechPlayer）。PlaybackQueue には触らない。
            //   包むのはここ1箇所で、CanSuspendOutput も ActiveCount も委譲されるので
            //   下の AudioIdleGate の判定は何も変わらない
            _player = new MutedSpeechPlayer(SpeechPlayerFactory.Create(audioSource, () => _volume), _mute);
            _player.Warn += message => Debug.LogWarning("[Mascot] " + message);
            _idleGate = new AudioIdleGate(audioIdleSuspendMs)
            {
                // ★ **手放せない実装ではゲートごと止める。** 呼んでも何も起きない実装で回すと、
                //   何も手放していないのに「手放しました」とログに出続け、次のデバッグを誤誘導する
                Enabled = audioIdleSuspendMs > 0 && _player.CanSuspendOutput,
            };
            if (!_idleGate.Enabled)
            {
                Debug.Log(audioIdleSuspendMs > 0
                    ? "[Mascot] Idle detection is disabled because this platform cannot release the output device"
                    : "[Mascot] Idle detection is disabled because audioIdleSuspendMs is 0 or less");
            }
            Connect();
        }

        /// <summary>
        /// 現在の <see cref="serverUrl"/> / <see cref="ServerToken"/> でクライアントを作って繋ぎ始める。
        /// <see cref="BeginSession"/> と <see cref="Reconnect"/> の共通の入口。
        ///
        /// ★★ <b>イベントは自分のクライアント（<c>c</c>）が現役のときだけ通すこと。</b>
        ///   <see cref="SpeechClient"/> は <c>CloseAsync</c> の後でも、確立済みの接続の継続から
        ///   <c>Connected</c> を発火しうる。捨てたクライアントの通知が <see cref="PlaybackState"/> へ
        ///   入ると、新しい接続の状態を上書きする。
        /// </summary>
        private void Connect()
        {
            // 音声は WebSocket と同じ authority から取る。サーバーは自分の到達アドレスを
            // 知らないので、フレームには相対パスしか載らない
            _fetcher = new AudioFetcher(AudioFetcher.DeriveAudioBaseUrl(serverUrl), audioFetchTimeoutMs, ServerToken);

            var c = new SpeechClient(serverUrl, ServerToken);
            _client = c;
            c.FrameReceived += raw => { if (c == _client) OnFrame(raw); };
            c.Connected += () => { if (c == _client) OnConnected(); };
            c.Disconnected += () =>
            {
                if (c != _client) return;
                ServerConnected = false;
                Dispatch(PlaybackEvent.Disconnected());
            };
            c.Log += message => Debug.Log("[Mascot] " + message);
            c.Warn += message => Debug.LogWarning("[Mascot] " + message);

            Debug.Log($"[Mascot] server: {serverUrl} / audio: {_fetcher.BaseUrl}/audio/");
            c.Start();
            _nextTickAt = Time.realtimeSinceStartup + TickIntervalSeconds;
        }

        /// <summary>
        /// 接続先とトークンを差し替えて、アプリを再起動せずに繋ぎ直す（ペアリングの後・繋ぎ方の切り替え・探索の完了）。
        /// 入れられない接続先なら何もせず <c>false</c>。
        ///
        /// ★ <b><see cref="PlaybackState"/> は作り直さず引き継ぐ。</b> 重複と世代違いは epoch と Seen が
        ///   処理するので、繋ぎ直しで再生中の音を止めたり、取得済みを捨てたりしない。
        /// ★★ <b>古いクライアントを外してから <c>Disconnected</c> を流すこと</b>（→ <see cref="DetachClient"/>）。
        /// ★ セッション未開始（探索中・URL 不正で止まっていた）なら、そのまま開始する。
        /// </summary>
        public bool Reconnect(string url, string token)
        {
            if (_shuttingDown || !ChatterMascot.Net.ServerUrl.IsValid(url)) return false;

            if (_discovering)
            {
                _discovering = false;
                ServerDiscovery.Stop();
            }

            serverUrl = url;
            ServerToken = token ?? "";
            _warnedUnreachable = false;

            if (_state == null)
            {
                enabled = true;
                BeginSession();
                return _client != null;
            }

            DetachClient();
            Connect();
            return true;
        }

        /// <summary>
        /// 今のクライアントを外し、<c>Disconnected</c> を流して閉じる。
        ///
        /// ★★ <b>外してから <c>Disconnected</c> を流すこと。</b> 保留中の ack は接続が戻って最初のフレームで
        ///   世代を確かめてから流す（→ <c>PlaybackQueue</c> の Connected）ので、旧サーバー宛ての ack が
        ///   新しいクライアントへ出ない。
        /// </summary>
        private void DetachClient()
        {
            var old = _client;
            _client = null;
            ServerConnected = false;
            Dispatch(PlaybackEvent.Disconnected());
            if (old != null) _ = old.CloseAsync();
        }

        /// <summary>
        /// 設定パネルで繋ぎ方を替えたときに、<paramref name="settings"/> の繋ぎ方で繋ぎ直す。
        /// 繋ぎ直せたら <c>true</c>。
        ///
        /// ★ <c>custom</c> / <c>tailscale</c> は <see cref="Reconnect"/>。<c>lan</c> はトークンがあれば
        ///   今のクライアントを外して探索をやり直し（見つかったら <see cref="PollDiscovery"/> が繋ぐ）、
        ///   無ければ <c>[SerializeField]</c> の既定（<c>adb reverse</c> の経路）へ繋ぐ。
        /// ★ <b>設定ファイルは書かない。</b> 保存は呼び手（<c>MascotSettingsHost.Apply</c>）の仕事。
        /// </summary>
        public bool ApplyConnection(MascotSettings settings)
        {
            if (_shuttingDown) return false;

            _connectedOnce = false;
            _switchedByUser = true;

            _assetSyncMode = settings.AssetSync;

            var target = ConnectionTarget.Resolve(settings);
            _fixedTarget = !target.IsLan;
            if (!target.IsLan) return Reconnect(target.Url, target.Token);

            if (ServerDiscovery.ShouldDiscover(Application.platform, "", target.Token))
            {
                return RestartDiscovery(target.Token);
            }
            return Reconnect(_defaultServerUrl, target.Token);
        }

        /// <summary>
        /// 今のクライアントを外して LAN の探索をやり直す。見つかるまで接続先は無い（ループバックへは倒さない）。
        ///
        /// ★ ペアリングの探索（<see cref="_pairingDiscovering"/>）が走っている間は Java 側を触らない
        ///   （static で、<c>stop()</c> が相手の探索も止める）。その探索が終わるときに張り直す。
        /// </summary>
        private bool RestartDiscovery(string token)
        {
            if (!_pairingDiscovering)
            {
                ServerDiscovery.Stop();
                if (!ServerDiscovery.Start()) return Reconnect(_defaultServerUrl, token);
            }

            if (_state != null) DetachClient();
            ServerToken = token ?? "";
            _warnedUnreachable = false;
            _warnedDiscoveryNotFound = false;
            _discovering = true;
            _discoveryStartedAt = Time.realtimeSinceStartup;
            _discoveryRestartedAt = _discoveryStartedAt;
            Debug.Log("[Mascot] serverUrl: searching the LAN (_chatter-agent._tcp)");
            return true;
        }

        /// <summary>ペアリング用の探索が走っている間は <c>true</c>（<see cref="FindServerForPairingAsync"/>）</summary>
        private bool _pairingDiscovering;

        /// <summary>
        /// ペアリングの接続先を LAN から探す。見つからなければ <c>null</c>。
        ///
        /// ★★ <b><see cref="ServerDiscovery"/> を <see cref="MascotRunner"/> の外から呼ばない。</b>
        ///   Java 側は static で、<c>take()</c> が結果を消費し、<c>stop()</c> が相手の探索も止める。
        ///   起動時の探索が走っている間は自分では探さず、その結果（<see cref="PollDiscovery"/> がセッションまで
        ///   進める）を待つ。
        /// </summary>
        public async Task<string> FindServerForPairingAsync(float timeoutSeconds)
        {
            if (Application.platform != RuntimePlatform.Android || _shuttingDown) return null;

            var deadline = Time.realtimeSinceStartup + timeoutSeconds;

            if (_discovering)
            {
                while (_discovering && !_shuttingDown && Time.realtimeSinceStartup < deadline)
                {
                    await Task.Delay(TimeSpan.FromSeconds(DiscoveryPollIntervalSeconds));
                }
                return _discovering || _shuttingDown ? null : serverUrl;
            }

            if (_pairingDiscovering || !ServerDiscovery.Start()) return null;
            _pairingDiscovering = true;
            try
            {
                while (!_shuttingDown && Time.realtimeSinceStartup < deadline)
                {
                    await Task.Delay(TimeSpan.FromSeconds(DiscoveryPollIntervalSeconds));
                    if (_shuttingDown) break;

                    string host, name;
                    int port;
                    if (!ServerDiscovery.TryTake(out host, out port, out name)) continue;
                    var url = ChatterMascot.Net.ServerUrl.FromHostPort(host, port);
                    if (url != null) return url;
                }
                return null;
            }
            finally
            {
                _pairingDiscovering = false;
                ServerDiscovery.Stop();
                // ★ 探索の最中に繋ぎ方が lan へ戻っていたら、止めてしまった探索を張り直す
                if (_discovering && !_shuttingDown) ServerDiscovery.Start();
            }
        }

        /// <summary>
        /// トークンが無く、まだ一度も繋がっていないまま繋がらないときに、ペアリングを促す手段。
        /// 無ければ <see cref="UiText.PairingNeededToast"/>（設定パネルへの案内）を出す。
        /// 設定パネルの無い端末が差し込む。
        /// </summary>
        public Action PairingPrompt { get; set; }

        /// <summary>今の接続先に一度でも繋がったか。接続先を設定パネルで替えると <c>false</c> に戻る。</summary>
        public bool ConnectedOnce => _connectedOnce;

        /// <summary>
        /// ★ トークンが無いと 401 と到達不能を見分けられないので、固定の接続先では応答の有無で
        ///   ペアリングかアドレスの確認かを選ぶ。LAN は調べずにペアリングを促す。
        ///   待つ間に接続先が替わった・繋がった・終了したなら、何も出さない。
        /// </summary>
        private async Task NotifyPairingOrAddressAsync(SpeechClient client, UnreachableNotice decided)
        {
            var final = decided;
            if (UnreachableNotices.NeedsProbe(decided, _fixedTarget))
            {
                var responds = await ServerProbe.RespondsAsync(ChatterMascot.Net.ServerUrl.ToHttpBase(ServerUrl), ProbeTimeoutMs);
                Debug.Log("[Mascot] Address probe: " + (responds ? "a server answered" : "no answer"));
                if (this == null || _shuttingDown || _client != client || ServerConnected) return;
                final = UnreachableNotices.Refine(decided, responds);
            }
            ShowUnreachableNotice(final);
        }

        private void ShowUnreachableNotice(UnreachableNotice notice)
        {
            var text = UiText.For(Application.systemLanguage);
            switch (notice)
            {
                case UnreachableNotice.PairingPrompt:
                    PairingPrompt();
                    break;
                case UnreachableNotice.AddressUnreachable:
                    DeviceToast.Show(text.AddressUnreachableToast);
                    break;
                case UnreachableNotice.ServerDown:
                    DeviceToast.Show(text.ServerUnreachableToast);
                    break;
                case UnreachableNotice.TargetDown:
                    DeviceToast.Show(text.TargetUnreachableToast);
                    break;
                default:
                    DeviceToast.Show(text.PairingNeededToast);
                    break;
            }
        }

        private void Update()
        {
            // ★ **_shuttingDown の早期 return より手前に置くこと。** 後始末が終わってから
            //   Application.Quit() を呼び直す経路なので、下に置くと1回も走らない
            PumpQuit();

            if (_shuttingDown) return;

            if (_discovering) PollDiscovery();

            // ★ 接続先はペアリングと繋ぎ方の切り替え（Reconnect / ApplyConnection）以外では変わらない。Mac のアドレスが変わるとペアリングし直すか
            //   アプリを起動し直すしかなく、これが無いと端末側にはそれが伝わらない
            // ★ 端末に出すのは使う人が打てる手だけにする。トークンの不一致（401）も同じ失敗として
            //   数えられるが、Android では見分けられないので、候補としてログにだけ残す
            if (_client != null && !_warnedUnreachable
                && UnreachableNotices.ShouldNotify(_client.ConsecutiveConnectFailures, _switchedByUser, ConnectFailureNoticeCount))
            {
                _warnedUnreachable = true;
                Debug.LogWarning("[Mascot] Cannot connect to the server. Either the server is stopped, its address changed, " +
                                 "or the token is wrong (indistinguishable from 401 on Android)");
                var decided = UnreachableNotices.Decide(
                    ServerToken.Length > 0, _connectedOnce, PairingPrompt != null, _fixedTarget);
                _ = NotifyPairingOrAddressAsync(_client, decided);
            }

            // ack の間引き送出と、無受信 watchdog
            _client?.Tick();

            // ★ **下の間引き（TickIntervalSeconds）に乗せないこと。** 判定は加算と比較だけなので
            //   毎フレームで足りるし、間引きに乗せると Resume が最大1秒遅れる
            if (_idleGate != null)
            {
                ApplyIdle(_idleGate.Tick(IdleNowMs(), _player == null ? 0 : _player.ActiveCount, InFlightCount()));
            }

            // ★ アイドル判定と同じ理由で毎フレーム見る（比較1回）。ここを間引くと
            //   発話の頭で上げ損ねる
            UpdateSpeakingFrameRate();

            if (Time.realtimeSinceStartup < _nextTickAt) return;
            _nextTickAt = Time.realtimeSinceStartup + TickIntervalSeconds;
            Dispatch(PlaybackEvent.Tick());
        }

        /// <summary>
        /// 発話中だけフレームレートを上げる（<see cref="speakingFrameRate"/> が 0 以下なら何もしない）。
        ///
        /// ★ <c>FrameRateBudget.Boost</c> は「baseline 以下の上げ方」を借りたことにしないので、
        ///   既定 0 では <c>Handle.NoOp</c> が返るだけ。分岐を足す必要は無い。
        /// ★ <b><c>Application.targetFrameRate</c> を直接書かないこと</b>（→ <c>FrameRateBudget</c>）。
        /// </summary>
        private void UpdateSpeakingFrameRate()
        {
            var speaking = _speaking.Count > 0;
            if (speaking)
            {
                if (_speakingBoost == null) _speakingBoost = FrameRateBudget.Boost(speakingFrameRate);
                return;
            }

            ReleaseSpeakingFrameRate();
        }

        /// <summary>
        /// 借りているフレームレートを返す。
        ///
        /// ★★ <b>ここに <c>StopAll</c> / <c>EndAll</c> / <c>Discard</c> を降ろさないこと。</b>
        ///   <see cref="OnDisable"/> は GameObject の非アクティブ化でも走るので、<b>音を止めてしまう</b>。
        ///   後始末の本体は <see cref="OnDestroy"/> のまま。
        ///
        /// ★ <b>返却を <see cref="OnDestroy"/> だけに任せないこと</b>（<c>VrmStage.OnDisable</c> が先例）。
        ///   <c>speakingFrameRate</c> を開けた状態で発話中にコンポーネントを無効化 / GameObject を
        ///   非アクティブ化すると、<see cref="Update"/> が止まって
        ///   <see cref="UpdateSpeakingFrameRate"/> が返却できず、<see cref="OnDestroy"/> も走らない。
        ///   <c>FrameRateBudget</c> の深さが増えたままになり、<b>恒久的に上げたままで
        ///   常駐アプリの電力設計（#55）が黙って死ぬ</b>。
        /// ★ <c>Handle.Dispose</c> は冪等なので <see cref="OnDestroy"/> 側は残してよい。
        /// </summary>
        private void OnDisable()
        {
            ReleaseSpeakingFrameRate();
        }

        private void ReleaseSpeakingFrameRate()
        {
            if (_speakingBoost == null) return;
            _speakingBoost.Dispose();
            _speakingBoost = null;
        }

        /// <summary>
        /// 後始末の best-effort。
        ///
        /// ★ <b>ack を投げ切るのはここではない</b>（→ <see cref="OnWantsToQuit"/>）。
        ///   ここはシーンのアンロード、Editor のドメインリロード、
        ///   <c>wantsToQuit</c> を保留できない経路の受け皿。
        /// </summary>
        private void OnDestroy()
        {
            Application.wantsToQuit -= OnWantsToQuit;
            _shuttingDown = true;
            if (_discovering || _pairingDiscovering)
            {
                _discovering = false;
                ServerDiscovery.Stop();
            }
            _player?.StopAll();
            // ★ StopAll の直後に落とすこと。残すと VrmCharacter から「まだ喋っている」に見え、
            //   口が開いたままシーンが破棄される
            _speaking.EndAll();
            ReleaseSpeakingFrameRate();
            foreach (var handle in _handles.Values)
            {
                _player?.Discard(handle);
            }
            _handles.Clear();

            // ★ Discard の後に捨てること。 MutedSpeechPlayer は MuteState の購読を持つので、
            //   ここで外さないと Desktop 側（DontDestroyOnLoad で生き続ける）から
            //   死んだシーンのプレイヤーが掴まれたままになる
            (_player as IDisposable)?.Dispose();

            var client = _client;
            _client = null;
            if (client != null) _ = client.CloseAsync();
        }

        private void OnConnected()
        {
            ServerConnected = true;
            _connectedOnce = true;
            _switchedByUser = false;
            _warnedBadFrame = false;
            _warnedUnreachable = false;
            _audioDeclarationChecked = false;
            Dispatch(PlaybackEvent.Connected());
        }

        private void OnFrame(string raw)
        {
            SpeechFrame frame;
            bool audioDeclared;
            if (!SpeechFrameParser.TryParse(raw, out frame, out audioDeclared))
            {
                // 知らない形は捨てる。接続は切らない
                if (!_warnedBadFrame)
                {
                    _warnedBadFrame = true;
                    Debug.LogWarning("[Mascot] Dropped an unreadable frame");
                }
                return;
            }

            // ★ 読めたフレームで判定すること。最初のフレームが読めなかったら次で見る
            if (!_audioDeclarationChecked)
            {
                _audioDeclarationChecked = true;
                if (!audioDeclared)
                {
                    Debug.LogWarning("[Mascot] Server frame has no audio (server older than #29?)");
                    Debug.LogWarning("[Mascot] No audio will play and every utterance will be acked silently");
                }
            }

            Dispatch(PlaybackEvent.Received(frame));
        }

        /// <summary>
        /// ゲートの指示を実行する。
        ///
        /// ★ <b>ここから例外を出さないこと。</b> <see cref="Dispatch"/> は
        ///   <c>foreach (var command in Reduce(...)) Execute(command)</c> で、この呼び出しは
        ///   <c>FetchAudio</c> の処理の中にいる。例外が抜けると<b>そのバッチの残りのコマンド
        ///   （<c>Ack</c> / <c>Play</c> / <c>DiscardAudio</c>）が全部落ち</b>、
        ///   <c>FetchAudioAsync</c> も始まらないので head が <c>Pending</c> のまま
        ///   in-flight 無しになる —— <b>キューが恒久停止する</b>。
        /// </summary>
        private void ApplyIdle(IdleAction action)
        {
            if (_player == null) return;
            switch (action)
            {
                case IdleAction.Suspend:
                    try
                    {
                        _player.SuspendOutput();
                        Debug.Log("[Mascot] Stopped audio output because silence continued");
                    }
                    catch (Exception e)
                    {
                        // ★ 手放せなかったのに「手放した」状態が残ると実態とズレる。かといって
                        //   状態だけ戻すと**猶予のたびに失敗を繰り返してログが埋まる**ので、
                        //   一度失敗したら機能ごと止める。掴んだままになるだけで発話は無事
                        if (_idleGate != null) _idleGate.Enabled = false;
                        Debug.LogWarning("[Mascot] Failed to stop audio output. " +
                                         "Disabling this feature from now on: " + e.Message);
                    }
                    break;

                case IdleAction.Resume:
                    try
                    {
                        _player.ResumeOutput();
                        Debug.Log("[Mascot] Reacquired audio output");
                    }
                    catch (Exception e)
                    {
                        // ★ **握りつぶして続行する。** ゲートの _suspended は既に false へ
                        //   倒れている（Wake() が Resume を返す前に落としている）ので、
                        //   状態は「掴んでいる」側にある。次の発話でもう一度 resume を試す
                        Debug.LogWarning("[Mascot] Failed to reacquire audio output: " + e.Message);
                    }
                    break;
            }
        }

        /// <summary>
        /// アイドル判定の時計。
        ///
        /// ★ <b>壁時計（<c>DateTimeOffset.UtcNow</c>）を使わないこと。</b> 猶予は差分でしか
        ///   見ないので、時計が巻き戻ると<b>手放したまま戻らない</b>（無音が続く）。
        ///   <c>realtimeSinceStartup</c> は単調。
        /// </summary>
        private static long IdleNowMs()
        {
            return (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
        }

        /// <summary>
        /// キューに残っていて<b>まもなく鳴る</b>件数。孤児を含める —— 採番のやり直しで
        /// <c>Items</c> から外れた再生中の音がそこにいる（契約1）。
        ///
        /// ★★ <b>時計を取り違えないこと。</b> <c>RetryAfter</c> は <see cref="Dispatch"/> と同じ
        ///   <b>壁時計</b>（Unix epoch ミリ秒 ≈ 1.7兆）で置かれる。アイドル判定の
        ///   <see cref="IdleNowMs"/> は<b>単調時計</b>（起動からの経過 ≈ 数万）で桁が違うので、
        ///   そちらで比較すると<b>全 item が「停車中」に見えて常に手放し、1文目の頭が切れる</b>。
        ///   だからここで壁時計を取る（引数で受け取らない）。
        /// </summary>
        private int InFlightCount()
        {
            if (_state == null) return 0;

            var wallNow = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var count = _state.Orphans.Count;
            foreach (var item in _state.Items.Values)
            {
                if (IsParked(item, wallNow)) continue;
                count++;
            }
            return count;
        }

        /// <summary>
        /// 503 のバックオフで停車中か。
        ///
        /// ★ <b>503 は意図的に <c>Attempts</c> を消費しない</b>（→ <c>QueueItem.RetryAfter</c>）ので、
        ///   合成エンジンが落ちている間、item は <c>Pending</c> + <c>RetryAfter</c> のまま
        ///   <b>永久に <c>Items</c> に残る</b>。これを「まもなく鳴る」と数えると、
        ///   <b>無音がいちばん長く続く状況で出力デバイスを掴みっぱなしになる</b> ——
        ///   この機能がいちばん得をするはずの場面で効かない。
        ///
        /// ★ <c>public static</c> なのはテストで固定するため（private では固定できない）。
        /// </summary>
        public static bool IsParked(QueueItem item, long wallNowMs)
        {
            return item != null && item.Status == ItemStatus.Pending && wallNowMs < item.RetryAfter;
        }

        /// <summary>
        /// キューから、その <paramref name="seq"/> の発話の表情を読む。
        /// <b>読めなければ <c>Assistant</c> / <c>Neutral</c> に倒す。</b>
        ///
        /// ★★ <b>戻り値を <c>bool</c> にしないこと。</b> <c>void</c> なら
        ///   <b>呼び出し側が「読めなかったから登録を飛ばす」と書けない</b>（分岐材料が存在しない）。
        ///   「登録そのものを飛ばさないこと」というルールを、テストではなく<b>型で</b>固定している ——
        ///   飛ばすと <c>SpeakingSet</c> に載らず、<b>鳴っているのに喋っていない</b>状態になって
        ///   口も表情も体の動きも止まる。<see cref="IsParked"/> が <c>bool</c> を返すのは
        ///   分岐が目的だから、という対比で覚えること。<b><c>TryReadFace</c> に「改善」しないこと。</b>
        ///
        /// ★ <b>引数を <see cref="QueueItem"/> にしないこと。</b> <c>Items.TryGetValue</c> を
        ///   呼び出し側に残すと、<c>state == null</c> と「未知の <c>seq</c>」の2分岐がまた
        ///   private へ戻り、テストが届かなくなる。
        ///
        /// ★ <b><c>seq</c> だけで引けるのは「<c>Play</c> と同じ tick で読む」から。</b>
        ///   <c>PlaybackQueue.StartPlayback</c> は <c>state.Epoch</c> と <c>head.Record.Seq</c> を
        ///   同じ tick で組にして <c>Play</c> を積み、<see cref="Execute"/> は同期で回るので、
        ///   <c>Items[seq]</c> は必ずその head。<b><c>Play</c> を遅延実行に変えた瞬間に静かに壊れる</b>。
        ///
        /// ★ <c>public static</c> なのはテストで固定するため（<see cref="IsParked"/> と同じ扱い）。
        /// </summary>
        public static void ReadFace(PlaybackState state, long seq, out SpeechKind kind, out Emotion emotion)
        {
            kind = SpeechKind.Assistant;
            emotion = Emotion.Neutral;

            QueueItem item;
            if (state == null) return;
            if (!state.Items.TryGetValue(seq, out item)) return;
            if (item == null || item.Record == null) return;

            kind = item.Record.Kind;
            emotion = item.Record.Emotion;
        }

        /// <summary>
        /// 起動引数 <c>-speechBacklogMaxAgeMs</c>。起動時点で既にこれより古かった発話だけを飛ばす基準を返す。
        /// 無い・読めない値は 0（無効）。
        /// </summary>
        private static long ResolveNotBeforeMs()
        {
            long ageMs;
            if (!long.TryParse(CommandLine.Argument("-speechBacklogMaxAgeMs"), out ageMs) || ageMs <= 0) return 0;
            return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - ageMs;
        }

        private void Dispatch(PlaybackEvent ev)
        {
            if (_state == null) return;
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (var command in PlaybackQueue.Reduce(_state, ev, now)) Execute(command);
        }

        private void Execute(PlaybackCommand command)
        {
            switch (command.Kind)
            {
                case PlaybackCommandKind.FetchAudio:
                    // ★ **再生の直前ではなくここで掴み直す。** GET はサーバーに合成させるので
                    //   数百ms〜数秒かかり、先読みのぶんだけ再生よりさらに手前で走る。
                    //   デバイスの掴み直し（Bluetooth なら A2DP の張り直し）はその裏に隠れる
                    if (_idleGate != null) ApplyIdle(_idleGate.NoteWorkIncoming());
                    _ = FetchAudioAsync(command.Epoch, command.Seq, command.Path);
                    break;

                case PlaybackCommandKind.Play:
                    // ★ **PlayAsync の中ではなくここで Begin する。** PlayAsync は同期完了する
                    //   経路（「no audio handle」など）があり、そこから Dispatch が
                    //   このコマンドループへ再入する。入れ子の順序を読めなくしない
                    BeginSpeaking(command.Epoch, command.Seq, command.Audio);
                    _ = PlayAsync(command.Epoch, command.Seq, command.Audio);
                    break;

                case PlaybackCommandKind.Ack:
                    _client?.Ack(command.Seq, command.EpochId);
                    break;

                case PlaybackCommandKind.DropPendingAck:
                    _client?.DropPendingAck();
                    break;

                case PlaybackCommandKind.DiscardAudio:
                    DiscardAudio(command.Epoch, command.Seq, command.Audio);
                    break;

                case PlaybackCommandKind.Log:
                    Debug.Log("[Mascot] " + command.Message);
                    break;

                case PlaybackCommandKind.Warn:
                    Debug.LogWarning("[Mascot] " + command.Message);
                    break;
            }
        }

        private async Task FetchAudioAsync(int epoch, long seq, string path)
        {
            AudioFetchResult result;
            try
            {
                result = await _fetcher.FetchAsync(path);
            }
            catch (Exception e)
            {
                // FetchAsync は自分で握るので通常ここには来ない。来たら試行回数を消費する側に倒す
                Dispatch(PlaybackEvent.AudioFailed(epoch, seq, e.Message));
                return;
            }

            if (_shuttingDown) return;

            // ★ 503 と 404 を「失敗」に混ぜないこと。混ぜると SynthesisAttempts が数 ms で
            //   燃え尽き、エンジンが落ちているだけでバックログが全部捨てられる
            switch (result.Kind)
            {
                case AudioFetchKind.Unavailable:
                    Dispatch(PlaybackEvent.AudioUnavailable(epoch, seq, result.Reason));
                    return;
                case AudioFetchKind.Gone:
                    Dispatch(PlaybackEvent.AudioGone(epoch, seq, result.Reason));
                    return;
                case AudioFetchKind.Failed:
                    Dispatch(PlaybackEvent.AudioFailed(epoch, seq, result.Reason));
                    return;
            }

            string error;
            var handle = _player.Prepare(result.Wav, $"speech-{epoch}-{seq}", out error);
            if (handle == null)
            {
                Dispatch(PlaybackEvent.AudioFailed(epoch, seq, error ?? "failed to read WAV"));
                return;
            }

            // ★ 状態機械へ渡す前に手元にも持つこと。解放の対象を取り違えないための台帳
            _handles[Key(epoch, seq)] = handle;
            Dispatch(PlaybackEvent.AudioReady(epoch, seq, handle));
        }

        /// <summary>
        /// 「いま鳴っているもの」に登録する。<b>emotion / kind はここで写し取る。</b>
        ///
        /// ★ <b>写し取るのが要点。</b> 採番のやり直し（<c>ResetEpoch</c>）は再生中の item を
        ///   <c>Orphans</c> へ移すが、そこに残るのは<b>音声ハンドルだけで <c>Record</c> は捨てられる</b>。
        ///   参照で持つと孤児になった瞬間に表情が読めなくなる（<c>SpeakingView</c> の既知の穴）。
        /// ★ <c>Play</c> が出る時点で item は <c>Status = Playing</c> で <c>Items</c> に残っている
        ///   （<c>ConsumeHead</c> は <c>Done</c> しか消さず、<c>MarkStale</c> は <c>Playing</c> を飛ばす）。
        ///   それでも <c>Record</c> が無い場合は既定値で登録する —— <b>登録そのものを飛ばさないこと</b>。
        ///   飛ばすと「鳴っているのに喋っていない」状態になり、口も表情も体の動きも止まる。
        ///   <b>この規則は <see cref="ReadFace"/> が <c>void</c> であることで型に落としてある。</b>
        /// </summary>
        private void BeginSpeaking(int epoch, long seq, object audio)
        {
            SpeechKind kind;
            Emotion emotion;
            ReadFace(_state, seq, out kind, out emotion);

            var source = audio as ILipSyncSource;

            // ★★ ミュート中は口だけ止める。 登録そのものは飛ばさないこと ——
            //   飛ばすと表情も体の動きも止まり、「声を消した」ではなく「居なくなった」に見える
            //   （→ SpeakingSet.Begin の doc / MutedSpeechPlayer）
            if (_mute.Muted) source = null;

            _speaking.Begin(
                epoch, seq, emotion, kind,
                source == null ? null : source.Envelope,
                source == null ? LipSyncEnvelope.DefaultFrameMs : source.EnvelopeFrameMs,
                Time.realtimeSinceStartupAsDouble);
        }

        private async Task PlayAsync(int epoch, long seq, object audio)
        {
            string error;
            try
            {
                error = await _player.PlayAsync(audio);
            }
            finally
            {
                // ★ **finally で落とすこと。** _shuttingDown の早期 return より手前で落とさないと
                //   終了経路でエントリが残る。さらに PlayAsync は `_ = ` の fire-and-forget なので、
                //   実装が例外を投げたときその例外は**未観測のまま捨てられる** ——
                //   その経路で End を落とすと、**口が開きっぱなしのまま永久に固まる**
                _speaking.End(epoch, seq);
            }

            if (_shuttingDown) return;

            Dispatch(error == null
                ? PlaybackEvent.Played(epoch, seq)
                : PlaybackEvent.PlaybackFailed(epoch, seq, error));
        }

        private void DiscardAudio(int epoch, long seq, object audio)
        {
            _handles.Remove(Key(epoch, seq));
            _player?.Discard(audio);
        }

        private static string Key(int epoch, long seq)
        {
            return epoch + ":" + seq;
        }
    }
}
