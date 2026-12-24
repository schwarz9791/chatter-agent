package tech.sukima.chattermascot;

import android.content.Context;
import android.content.SharedPreferences;
import android.media.AudioAttributes;
import android.media.AudioFormat;
import android.media.AudioRecord;
import android.media.AudioTrack;
import android.media.MediaCodec;
import android.media.MediaCodecInfo;
import android.media.MediaFormat;
import android.media.MediaRecorder;
import android.os.Build;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.util.Log;
import android.view.InputDevice;
import android.view.KeyEvent;
import android.view.Surface;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.BufferedInputStream;
import java.io.DataInputStream;
import java.io.IOException;
import java.io.OutputStream;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.security.KeyPairGenerator;
import java.security.KeyStore;
import java.security.MessageDigest;
import java.security.cert.CertificateException;
import java.security.cert.X509Certificate;
import java.security.spec.ECGenParameterSpec;
import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.HashSet;
import java.util.Locale;
import java.util.Set;
import java.util.concurrent.ConcurrentSkipListMap;
import java.util.concurrent.atomic.AtomicInteger;

import javax.net.ssl.KeyManagerFactory;
import javax.net.ssl.SSLContext;
import javax.net.ssl.SSLSocket;
import javax.net.ssl.TrustManager;
import javax.net.ssl.X509TrustManager;
import javax.security.auth.x500.X500Principal;

/**
 * Mac の画面（ChatterAgent が配る H.264）を TLS で受け、MediaCodec で Surface へ描く。
 * 同じ接続で届く Mac の音（AAC）は MediaCodec で復号して AudioTrack で鳴らす。音は遅れを溜めず、追いつけない分は捨てる。
 * Mac が求めている間（かつ録音の許可がある間）だけ、端末のマイクを AudioRecord で録り、AAC に符号化して
 * 同じ接続で Mac へ返す。マイクの失敗はそのセッションのマイクを止めるだけで、映像と接続は巻き込まない。
 * 板の中身への操作（ポインタ・スクロール・離れた）は、呼び出しスレッドでは送信待ちに積むだけにし、
 * 専用のスレッドが書く。
 * 契約は docs/protocol.md「画面の配信」。
 *
 * C# から state() などを引いて使う。start 1 回が接続 1 回で、切れたら IDLE に戻る。
 * 繋ぎ直しは呼び出し側が決める。start / stop は呼び出しスレッドを待たせない。
 *
 * Mac は承認するまで何も送らない。承認の後の最初のフレーム（種別は問わない）を承認の合図とし、
 * ここから音とマイクの制御が映像の有無に関わらず届く。映像は hello（種別 0）で始まり、種別 10 で終わる。
 * hello は番号ごとに、映像の開始と解像度の変化のたびに何度でも届き、接続は映像が無い間も保たれる。
 *
 * 映像は番号（stream）ごとに、読み取りスレッドが入力待ちの列へ積み、番号ごとの入力スレッドが Surface を待って
 * デコーダーを作り、列を入力する。読み取りスレッドは Surface やデコーダーを待たないので、ほかの映像と音は止まらない。
 * 列が溢れたら捨て、次のキーフレームから積み直す。
 */
public final class ScreenReceiver {
    public static final int IDLE = 0;
    public static final int CONNECTING = 1;
    public static final int WAITING_APPROVAL = 2;
    public static final int READY = 3;
    public static final int STREAMING = 4;
    public static final int CERT_MISMATCH = 5;
    // 承認済みで、映像が無い
    public static final int CONNECTED = 6;

    private static final String TAG = "ChatterMascot";
    private static final String LOG = "[Mascot] XR screen: ";
    private static final String KEY_ALIAS = "chatter-mascot-screen";
    private static final String PREFS = "chatter-mascot-screen";
    private static final String PIN_KEY = "macFingerprint";
    private static final int CONNECT_TIMEOUT_MS = 2000;
    private static final int APPROVAL_TIMEOUT_MS = 120000;
    private static final int STREAM_TIMEOUT_MS = 6000;
    private static final long APPROVAL_NOTICE_MS = 1000;
    private static final long SURFACE_TIMEOUT_MS = 15000;
    private static final long OUTPUT_POLL_US = 10000;
    // 番号ごとの入力待ちの列の上限。デコーダーが動いている間だけ効かせる
    private static final int MAX_PENDING_FRAMES = 60;
    private static final int MAX_FRAME = 16 * 1024 * 1024;
    private static final int AUDIO_SAMPLE_RATE = 48000;
    private static final int AUDIO_CHANNELS = 2;
    // AudioTrack に溜めてよい長さ。超えた分は古さより追従を優先して捨てる
    private static final int AUDIO_MAX_QUEUED_MS = 150;
    // AAC の 1 フレーム。これだけ溜まれば鳴らし始める
    private static final int AUDIO_START_FRAMES = 1024;
    // 耳元のマイクを通話に使うので、端末の通話向けの処理（ノイズ抑制・エコー除去）を掛けて録る
    private static final int MIC_SOURCE = MediaRecorder.AudioSource.VOICE_COMMUNICATION;
    private static final int MIC_SAMPLE_RATE = 48000;
    private static final int MIC_BIT_RATE = 64000;
    // 通話向けの経路は小さく録れるので、符号化の前に持ち上げる。端末で聞いて合わせる値
    private static final float MIC_GAIN = 8f;
    // これより大きい音は、上限へなめらかに寄せて割れを防ぐ（振幅の比）
    private static final float MIC_LIMIT_KNEE = 0.5f;
    // AAC の 1 フレーム分のサンプル数。PCM を同じ単位で符号化器へ渡す
    private static final int MIC_FRAME_SAMPLES = 1024;
    private static final int MIC_RECORD_BUFFER_FRAMES = 8;
    private static final int KIND_MIC_CONTROL = 4;
    private static final int KIND_MIC_AUDIO = 5;
    private static final long MIC_JOIN_MS = 1000;
    private static final int KIND_POINTER = 6;
    private static final int KIND_SCROLL = 7;
    private static final int KIND_LEAVE = 8;
    private static final int KIND_KEY = 9;
    private static final int KIND_VIDEO_END = 10;
    private static final int KIND_WINDOW_LIST = 11;
    private static final int KIND_LIST_REQUEST = 12;
    private static final int KIND_SHARE = 13;
    private static final int KIND_STOP_SHARE = 14;
    private static final int KIND_OPEN_APP = 15;
    private static final int KIND_WINDOW_SIZE = 16;
    private static final int KIND_DIM = 17;
    private static final int KIND_DIM_SET = 18;
    private static final int KIND_VIEW = 19;

    private static final String[] STATE_NAMES = {"IDLE", "CONNECTING", "WAITING_APPROVAL", "READY", "STREAMING", "CERT_MISMATCH", "CONNECTED"};

    private static volatile Session current;
    private static volatile String confirmCode = "";
    private static volatile boolean micAllowed;
    // 入力欄が開いている間は、キーを Mac へ送らず入力欄に渡す
    private static volatile boolean typing;
    private static volatile int keyStream;
    // 一覧を求めている間は、繋ぎ直した接続でも承認の直後に求め直す
    private static volatile boolean listWanted;
    // 一覧の版。接続をまたいでも重ならないよう、全体で数える
    private static final AtomicInteger listVersions = new AtomicInteger();

    private ScreenReceiver() {}

    public static synchronized void start(Context ctx, String host, int port) {
        Session previous = current;
        if (previous != null) previous.halt();
        current = new Session(ctx.getApplicationContext(), host, port, previous);
        current.thread.start();
    }

    public static synchronized void stop() {
        if (current != null) current.halt();
    }

    public static int state() {
        Session s = current;
        return s == null ? IDLE : s.currentState();
    }

    // 映像がある番号（hello を受け、映像の終わりがまだ）を小さい順に。無ければ空
    public static int[] streams() {
        Session s = current;
        if (s == null) return new int[0];
        ArrayList<Integer> ids = new ArrayList<Integer>(s.streams.keySet());
        int[] out = new int[ids.size()];
        for (int i = 0; i < out.length; i++) out[i] = ids.get(i);
        return out;
    }

    // 映像の終わりを受けて、畳んでいる途中か畳み終えた番号か
    public static boolean ending(int stream) {
        Session.Stream st = stream(stream);
        return st == null || st.closed;
    }

    private static Session.Stream stream(int id) {
        Session s = current;
        return s == null ? null : s.streams.get(id);
    }

    public static int width(int stream) {
        Session.Stream st = stream(stream);
        return st == null ? 0 : st.width;
    }

    public static int height(int stream) {
        Session.Stream st = stream(stream);
        return st == null ? 0 : st.height;
    }

    // 板の Surface を渡す必要があるか。新しい映像が Surface を待っている間だけ true
    public static boolean wantsSurface(int stream) {
        Session s = current;
        return s != null && s.wantsSurface(stream);
    }

    public static boolean micRequested() {
        Session s = current;
        return s != null && !s.stopped && s.micRequested;
    }

    public static boolean micIndicator(int stream) {
        Session s = current;
        return s != null && s.micIndicators.contains(stream);
    }

    public static boolean micActive() {
        Session s = current;
        return s != null && !s.stopped && s.micRunning;
    }

    // 録音の許可が下りたら C# が呼ぶ。値はセッションをまたいで残る
    public static void setMicAllowed(boolean value) {
        micAllowed = value;
        Session s = current;
        if (s != null) s.updateMic();
    }

    public static String confirmCode() {
        return confirmCode;
    }

    // 板の中身への操作。位置は映像の上の比（左上が 0、右下が 1）。映像が無い間は捨てる
    public static void pointer(int stream, float x, float y, int buttons) {
        Session s = current;
        if (s != null) s.enqueuePointer(stream, x, y, buttons);
    }

    public static void scroll(int stream, float x, float y, float dx, float dy) {
        Session s = current;
        if (s != null) s.enqueueScroll(stream, x, y, dx, dy);
    }

    public static void leave(int stream) {
        Session s = current;
        if (s != null) s.enqueueLeave(stream);
    }

    // Mac のアプリとウインドウの一覧（JSON）。まだ届いていなければ null。接続が変われば無くなる
    public static String windowList() {
        Session s = current;
        return s != null ? s.windowList : null;
    }

    // 一覧が届くたびに変わる。一覧が無ければ 0
    public static int windowListVersion() {
        Session s = current;
        return s != null ? s.listVersion : 0;
    }

    public static void requestList(boolean open) {
        listWanted = open;
        Session s = current;
        if (s != null) s.enqueueCommand(KIND_LIST_REQUEST, "{\"open\":" + open + "}");
    }

    public static void shareWindow(long id) {
        Session s = current;
        if (s != null) s.enqueueCommand(KIND_SHARE, "{\"window\":" + id + "}");
    }

    public static void shareDisplay(long id) {
        Session s = current;
        if (s != null) s.enqueueCommand(KIND_SHARE, "{\"display\":" + id + "}");
    }

    // 並びの順に、まとめて 1 つの依頼で共有する
    public static void shareWindows(long[] ids) {
        Session s = current;
        if (s == null) return;
        StringBuilder sb = new StringBuilder("{\"windows\":[");
        for (int i = 0; i < ids.length; i++) {
            if (i > 0) sb.append(',');
            sb.append(ids[i]);
        }
        s.enqueueCommand(KIND_SHARE, sb.append("]}").toString());
    }

    // ホストの画面を暗くする設定の現在値。1 が ON、0 が OFF、まだ分からなければ -1
    public static int hostDim() {
        Session s = current;
        return s != null && !s.stopped && s.approved ? s.hostDim : -1;
    }

    public static void setHostDim(boolean on) {
        Session s = current;
        if (s != null) s.enqueueCommand(KIND_DIM_SET, "{\"on\":" + on + "}");
    }

    public static void openApp(String app) {
        Session s = current;
        if (s != null) s.enqueueCommand(KIND_OPEN_APP, "{\"app\":" + JSONObject.quote(app) + "}");
    }

    // その番号の hello の数。無い番号は 0
    public static int streamHelloCount(int stream) {
        Session.Stream st = stream(stream);
        return st == null ? 0 : st.helloCount;
    }

    // 共有しているウインドウの大きさ（ポイント）を Mac へ頼む
    public static void windowSize(int stream, int w, int h) {
        Session s = current;
        if (s != null) s.enqueueCommand(KIND_WINDOW_SIZE, "{\"stream\":" + stream + ",\"width\":" + w + ",\"height\":" + h + "}");
    }

    // 板の見え方をホストへ知らせる。level は 0 = hidden / 1 = edge / 2 = full
    public static void boardView(int stream, int level) {
        Session s = current;
        String view = level <= 0 ? "hidden" : level == 1 ? "edge" : "full";
        if (s != null) s.enqueueCommand(KIND_VIEW, "{\"stream\":" + stream + ",\"view\":\"" + view + "\"}");
    }

    // 最後の hello の window（JSON）。無い番号・ディスプレイの共有は null
    public static String windowInfo(int stream) {
        Session.Stream st = stream(stream);
        return st == null ? null : st.windowInfo;
    }

    // 今のデコーダーが 1 枚でも描いたか。解像度の変わる hello を受けてから、新しいデコーダーが描くまでは false
    public static boolean frameShown(int stream) {
        Session.Stream st = stream(stream);
        return st != null && st.frameShown;
    }

    // その共有だけをやめる
    public static void stopShare(int stream) {
        Session s = current;
        if (s != null) s.enqueueCommand(KIND_STOP_SHARE, "{\"stream\":" + stream + "}");
    }

    // 全部の共有をやめる（本文なし）
    public static void stopAllShares() {
        Session s = current;
        if (s != null) s.enqueueCommand(KIND_STOP_SHARE, "");
    }

    // キーの送り先の板の番号。0 は無し
    public static void setKeyStream(int stream) {
        keyStream = stream;
    }

    public static void setTyping(boolean value) {
        typing = value;
    }

    // 物理キーボードのキーを Mac へ送る。送って消費したら true。システムのキーと仮想キーボードは Android に残す
    public static boolean key(KeyEvent e) {
        Session s = current;
        if (s == null) return false;
        int code = e.getScanCode();
        if (e.getAction() == KeyEvent.ACTION_UP) {
            boolean held = s.releaseKey(code);
            if (isModifier(code)) {
                Log.i(TAG, LOG + "modifier up: code=" + code + " held=" + held + " live=" + s.live()
                        + (e.isCanceled() ? " canceled" : ""));
            }
            return held;
        }
        // リピートは押し始めの判断に従う（押し始めを Android に渡したキーのリピートを Mac へ送らない）
        if (e.getAction() == KeyEvent.ACTION_DOWN && e.getRepeatCount() > 0) return s.repeatKey(code);
        if (e.getAction() != KeyEvent.ACTION_DOWN) return false;
        if (typing || code <= 0 || e.isSystem()) {
            if (isModifier(code)) {
                Log.i(TAG, LOG + "modifier down left to Android: code=" + code + " typing=" + typing
                        + " system=" + e.isSystem());
            }
            return false;
        }
        InputDevice d = e.getDevice();
        if (d == null || d.isVirtual() || d.getKeyboardType() != InputDevice.KEYBOARD_TYPE_ALPHABETIC) return false;
        boolean sent = s.pressKey(code);
        if (isModifier(code)) Log.i(TAG, LOG + "modifier down: code=" + code + " stream=" + keyStream + " sent=" + sent);
        return sent;
    }

    // 押されたまま残る修飾キーを追うため、修飾キーだけをログに残す（打った文字は残さない）
    private static boolean isModifier(int code) {
        switch (code) {
            case 29: case 97: case 42: case 54: case 56: case 100: case 125: case 126:
                return true;
            default:
                return false;
        }
    }

    // フォーカスが外れると解放が届かないことがあるため、押しているキーを全部離す
    public static void releaseKeys() {
        Session s = current;
        if (s != null) s.releaseAllKeys();
    }

    // width / height は板を作ったときの映像の大きさ。今の大きさと違えば受けない（その板は作り直される）
    public static void attachSurface(int stream, Object surface, int width, int height) {
        Session s = current;
        if (s != null) s.attach(stream, (Surface) surface, width, height);
    }

    public static void forgetMac(Context ctx) {
        ctx.getApplicationContext().getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().remove(PIN_KEY).apply();
    }

    private static String hex(byte[] bytes) {
        StringBuilder sb = new StringBuilder();
        for (byte b : bytes) sb.append(String.format("%02x", b & 0xFF));
        return sb.toString();
    }

    private static String fingerprint(byte[] der) throws Exception {
        return hex(MessageDigest.getInstance("SHA-256").digest(der));
    }

    private static KeyStore clientKeyStore() throws Exception {
        KeyStore ks = KeyStore.getInstance("AndroidKeyStore");
        ks.load(null);
        if (!ks.containsAlias(KEY_ALIAS)) {
            KeyPairGenerator gen = KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC, "AndroidKeyStore");
            gen.initialize(new KeyGenParameterSpec.Builder(KEY_ALIAS, KeyProperties.PURPOSE_SIGN)
                    .setAlgorithmParameterSpec(new ECGenParameterSpec("secp256r1"))
                    .setDigests(KeyProperties.DIGEST_NONE, KeyProperties.DIGEST_SHA256)
                    .setCertificateSubject(new X500Principal("CN=chatter-mascot"))
                    .build());
            gen.generateKeyPair();
        }
        String fp = fingerprint(ks.getCertificate(KEY_ALIAS).getEncoded());
        confirmCode = (fp.substring(0, 4) + "-" + fp.substring(4, 8) + "-" + fp.substring(8, 12) + "-" + fp.substring(12, 16)).toUpperCase();
        return ks;
    }

    private static final class MicRun {
        volatile boolean stop;
    }

    private static final class InputOp {
        final int kind;
        final int stream;
        final float x;
        final float y;
        final int buttons;
        // ボタンが前のポインタから変わった。押した・離した位置を保つため、後の位置で畳まない
        final boolean transition;
        float dx;
        float dy;
        int code;
        boolean down;
        String json = "";

        InputOp(int kind, int stream, float x, float y, int buttons, boolean transition, float dx, float dy) {
            this.kind = kind;
            this.stream = stream;
            this.x = x;
            this.y = y;
            this.buttons = buttons;
            this.transition = transition;
            this.dx = dx;
            this.dy = dy;
        }

        static InputOp command(int kind, String json) {
            InputOp op = new InputOp(kind, 0, 0f, 0f, 0, false, 0f, 0f);
            op.json = json;
            return op;
        }

        static InputOp key(int stream, int code, boolean down) {
            InputOp op = new InputOp(KIND_KEY, stream, 0f, 0f, 0, false, 0f, 0f);
            op.code = code;
            op.down = down;
            return op;
        }
    }

    private static final class Session implements Runnable, X509TrustManager {
        final Context context;
        final String host;
        final int port;
        Session previous;
        final Thread thread = new Thread(this, "ScreenReceiver");
        // 全番号の Surface の受け渡しを守る
        final Object surfaceLock = new Object();

        volatile boolean stopped;
        volatile int state = CONNECTING;
        volatile long handshakeEndMs;
        // 承認済み（最初のフレームが届いた）
        volatile boolean approved;
        // 映像がある番号（hello を受け、映像の終わりをまだ受けていない）。小さい順
        final ConcurrentSkipListMap<Integer, Stream> streams = new ConcurrentSkipListMap<Integer, Stream>();
        volatile boolean mismatch;
        volatile Socket raw;
        volatile SSLSocket tls;
        volatile MediaCodec audioCodec;
        volatile boolean audioDisabled;
        volatile boolean micRequested;
        // マイクの印を出す板の番号。差し替えるだけで中身は変えない
        volatile Set<Integer> micIndicators = new HashSet<Integer>();
        volatile boolean micRunning;
        volatile boolean micDisabled;
        volatile String windowList;
        volatile int listVersion;
        // ホストの画面を暗くする設定の現在値。-1 は未受信、0 は OFF、1 は ON
        volatile int hostDim = -1;
        final Object micLock = new Object();
        final Object writeLock = new Object();
        final Object inputLock = new Object();
        final ArrayList<InputOp> inputQueue = new ArrayList<InputOp>();
        // 最後に積んだポインタのボタン。接続の始まりは何も押していない
        int queuedButtons;
        // Mac で押されたままのキー。解放を必ず送るため、積んだ押下を覚える
        final HashSet<Integer> heldKeys = new HashSet<Integer>();
        Thread micThread;
        MicRun micRun;

        String candidateFingerprint;
        Thread audioThread;
        AudioTrack audioTrack;

        // 番号ごとの映像。入力スレッドがデコーダーと Surface の寿命を持つ
        final class Stream {
            final int id;
            final Thread thread;
            // queue・backlog・configGen・builtGen・target*・configAt・dropping・overflowLogged を守る
            final Object lock = new Object();
            final ArrayDeque<byte[]> queue = new ArrayDeque<byte[]>();
            volatile int configGen = 1;
            int builtGen;
            // デコーダーができる前に溜めた分のうち、まだ入れていない数。溢れの数には入れない
            int backlog;
            int targetWidth;
            int targetHeight;
            long configAt = System.currentTimeMillis();
            boolean dropping;
            boolean overflowLogged;
            volatile boolean closed;
            // 公開する大きさ。古いデコーダーを手放した後に変わる
            volatile int width;
            volatile int height;
            volatile String windowInfo;
            volatile boolean frameShown;
            volatile int helloCount;
            // 以下 2 つは surfaceLock が守る
            Surface surface;
            boolean awaitingSurface;
            // 入力スレッドだけが書く
            volatile MediaCodec codec;
            Thread outputThread;

            Stream(int id, int w, int h) {
                this.id = id;
                this.targetWidth = w;
                this.targetHeight = h;
                this.width = w;
                this.height = h;
                this.thread = new Thread(new Runnable() {
                    @Override
                    public void run() {
                        runStream(Stream.this);
                    }
                }, "ScreenReceiverStream-" + id);
                thread.setDaemon(true);
            }
        }

        Session(Context context, String host, int port, Session previous) {
            this.context = context;
            this.host = host;
            this.port = port;
            this.previous = previous;
            thread.setDaemon(true);
        }

        int currentState() {
            if (stopped) return IDLE;
            int s = state;
            long end = handshakeEndMs;
            if (s == CONNECTING && end > 0 && !approved && System.currentTimeMillis() - end > APPROVAL_NOTICE_MS) {
                return WAITING_APPROVAL;
            }
            // 承認の後は、映像が 1 つでもあるかで決まる
            if (approved && (s == CONNECTED || s == STREAMING)) return streams.isEmpty() ? CONNECTED : STREAMING;
            return s;
        }

        void setState(int next) {
            state = next;
            Log.i(TAG, LOG + "state " + STATE_NAMES[next]);
        }

        // ★ 板を作ってから渡すまでの間に、別の大きさの hello が届くことがある。板の Surface は作ったときの解像度の範囲しか
        //   映さないので、大きさの違う板の Surface は受けない
        void attach(int id, Surface s, int w, int h) {
            synchronized (surfaceLock) {
                Stream st = streams.get(id);
                if (st != null && st.awaitingSurface && st.surface == null && st.width == w && st.height == h) st.surface = s;
                surfaceLock.notifyAll();
            }
        }

        boolean wantsSurface(int id) {
            synchronized (surfaceLock) {
                Stream st = streams.get(id);
                return !stopped && st != null && st.awaitingSurface && st.surface == null;
            }
        }

        void halt() {
            stopped = true;
            updateMic();
            // TLS の close は close_notify の書き込みで待つことがあるので、呼び出し側（Unity のメインスレッド）を止めない。
            // 生ソケットを先に閉じて、その待ちに入らないようにする
            Thread closer = new Thread(new Runnable() {
                @Override
                public void run() {
                    closeQuietly(raw);
                    closeQuietly(tls);
                }
            }, "ScreenReceiverClose");
            closer.setDaemon(true);
            closer.start();
            for (Stream st : streams.values()) wake(st);
            synchronized (surfaceLock) {
                surfaceLock.notifyAll();
            }
            wakeInput();
        }

        void wakeInput() {
            synchronized (inputLock) {
                inputLock.notifyAll();
            }
        }

        // 位置だけの更新は最新へ畳み、ボタンの変わり目・離れたは落とさない。スクロールは同じ位置なら足し合わせる
        void enqueuePointer(int id, float x, float y, int buttons) {
            if (!ready(id) || !finite(x, y)) return;
            synchronized (inputLock) {
                boolean transition = buttons != queuedButtons;
                queuedButtons = buttons;
                int n = inputQueue.size();
                if (!transition && n > 0) {
                    InputOp last = inputQueue.get(n - 1);
                    if (last.kind == KIND_POINTER && last.stream == id && !last.transition) inputQueue.remove(n - 1);
                }
                inputQueue.add(new InputOp(KIND_POINTER, id, x, y, buttons, transition, 0f, 0f));
                inputLock.notifyAll();
            }
        }

        void enqueueScroll(int id, float x, float y, float dx, float dy) {
            if (!ready(id) || !finite(x, y) || !finite(dx, dy)) return;
            synchronized (inputLock) {
                int n = inputQueue.size();
                if (n > 0) {
                    InputOp last = inputQueue.get(n - 1);
                    if (last.kind == KIND_SCROLL && last.stream == id && last.x == x && last.y == y) {
                        last.dx += dx;
                        last.dy += dy;
                        return;
                    }
                }
                inputQueue.add(new InputOp(KIND_SCROLL, id, x, y, 0, false, dx, dy));
                inputLock.notifyAll();
            }
        }

        // 共有の操作は映像の有無に関わらず、承認の後なら送る。畳まず、落とさない
        void enqueueCommand(int kind, String json) {
            if (!approved || stopped) return;
            synchronized (inputLock) {
                inputQueue.add(InputOp.command(kind, json));
                inputLock.notifyAll();
            }
        }

        void enqueueLeave(int id) {
            if (!ready(id)) return;
            synchronized (inputLock) {
                int n = inputQueue.size();
                if (n > 0) {
                    InputOp last = inputQueue.get(n - 1);
                    if (last.kind == KIND_LEAVE && last.stream == id) return;
                }
                inputQueue.add(new InputOp(KIND_LEAVE, id, 0f, 0f, 0, false, 0f, 0f));
                inputLock.notifyAll();
            }
        }

        // キーは畳まず、落とさない（押下か解放が消えると Mac でキーが押されたまま残る）
        boolean pressKey(int code) {
            int id = keyStream;
            synchronized (inputLock) {
                if (!ready(id)) return false;
                heldKeys.add(code);
                inputQueue.add(InputOp.key(id, code, true));
                inputLock.notifyAll();
                return true;
            }
        }

        boolean repeatKey(int code) {
            synchronized (inputLock) {
                if (!heldKeys.contains(code)) return false;
                if (live()) {
                    inputQueue.add(InputOp.key(keyStream, code, true));
                    inputLock.notifyAll();
                }
                return true;
            }
        }

        boolean releaseKey(int code) {
            synchronized (inputLock) {
                if (!heldKeys.remove(code)) return false;
                if (live()) {
                    inputQueue.add(InputOp.key(keyStream, code, false));
                    inputLock.notifyAll();
                }
                return true;
            }
        }

        void releaseAllKeys() {
            synchronized (inputLock) {
                if (heldKeys.isEmpty()) return;
                boolean live = live();
                if (live) {
                    for (int code : heldKeys) inputQueue.add(InputOp.key(keyStream, code, false));
                    inputLock.notifyAll();
                }
                StringBuilder modifiers = new StringBuilder();
                for (int code : heldKeys) if (isModifier(code)) modifiers.append(' ').append(code);
                Log.i(TAG, LOG + "released held keys: count=" + heldKeys.size() + " modifiers=[" + modifiers.toString().trim()
                        + "] live=" + live);
                heldKeys.clear();
            }
        }

        // 映像がある番号か
        boolean ready(int id) {
            return streams.containsKey(id) && !stopped;
        }

        // どれかの映像がある
        boolean live() {
            return !streams.isEmpty() && !stopped;
        }

        static boolean finite(float a, float b) {
            return !Float.isNaN(a) && !Float.isInfinite(a) && !Float.isNaN(b) && !Float.isInfinite(b);
        }

        void startInput() {
            Thread t = new Thread(new Runnable() {
                @Override
                public void run() {
                    sendInput();
                }
            }, "ScreenReceiverInput");
            t.setDaemon(true);
            t.start();
        }

        // 書き込みで待っても、Unity のスレッドを止めない。ソケットが閉じれば書き込みが失敗して抜ける
        void sendInput() {
            try {
                SSLSocket t = tls;
                if (t == null) throw new IOException("no socket");
                OutputStream out = t.getOutputStream();
                while (true) {
                    InputOp op;
                    synchronized (inputLock) {
                        while (inputQueue.isEmpty() && !stopped) inputLock.wait();
                        if (stopped) return;
                        op = inputQueue.remove(0);
                    }
                    byte[] frame = inputFrame(op);
                    synchronized (writeLock) {
                        out.write(frame);
                        out.flush();
                    }
                }
            } catch (Exception e) {
                if (!stopped) Log.w(TAG, LOG + "input sender stopped: " + e);
            }
        }

        // JSON の小数点は、端末のロケールに依らず '.' にする
        static byte[] inputFrame(InputOp op) {
            String json = "";
            if (op.kind == KIND_POINTER) {
                json = String.format(Locale.ROOT, "{\"stream\":%d,\"x\":%.5f,\"y\":%.5f,\"buttons\":%d}", op.stream, op.x, op.y, op.buttons);
            } else if (op.kind == KIND_SCROLL) {
                json = String.format(Locale.ROOT, "{\"stream\":%d,\"x\":%.5f,\"y\":%.5f,\"dx\":%.6f,\"dy\":%.6f}", op.stream, op.x, op.y, op.dx, op.dy);
            } else if (op.kind == KIND_LEAVE) {
                json = String.format(Locale.ROOT, "{\"stream\":%d}", op.stream);
            } else if (op.kind == KIND_KEY) {
                json = String.format(Locale.ROOT, "{\"stream\":%d,\"code\":%d,\"down\":%b}", op.stream, op.code, op.down);
            } else {
                json = op.json;
            }
            byte[] body = json.getBytes(StandardCharsets.UTF_8);
            byte[] frame = new byte[5 + body.length];
            int len = body.length;
            frame[0] = (byte) (len >>> 24);
            frame[1] = (byte) (len >>> 16);
            frame[2] = (byte) (len >>> 8);
            frame[3] = (byte) len;
            frame[4] = (byte) op.kind;
            System.arraycopy(body, 0, frame, 5, len);
            return frame;
        }

        // 16 bit リトルエンディアンの PCM に倍率を掛ける。膝より上は tanh で上限へ寄せ、折り返しも頭打ちの角も作らない
        static void amplify(byte[] pcm, int length) {
            float room = 1f - MIC_LIMIT_KNEE;
            for (int i = 0; i + 1 < length; i += 2) {
                float x = (short) ((pcm[i] & 0xFF) | (pcm[i + 1] << 8)) / 32768f * MIC_GAIN;
                float a = Math.abs(x);
                if (a > MIC_LIMIT_KNEE) {
                    a = MIC_LIMIT_KNEE + room * (float) Math.tanh((a - MIC_LIMIT_KNEE) / room);
                    x = Math.copySign(a, x);
                }
                int s = Math.round(x * 32767f);
                pcm[i] = (byte) s;
                pcm[i + 1] = (byte) (s >> 8);
            }
        }

        static void closeQuietly(Socket s) {
            try {
                if (s != null) s.close();
            } catch (Exception ignored) {
            }
        }

        @Override
        public void run() {
            try {
                // 同じ Surface に 2 つのコーデックを触れさせないため、前のセッションの後始末を待つ
                if (previous != null) previous.thread.join();
                previous = null;
                if (stopped) return;
                connectAndRead();
            } catch (Exception e) {
                if (!stopped) Log.w(TAG, LOG + "session ended: " + e);
            } finally {
                // 先に止めてから閉じる。マイクの書き込みが詰まっていても、ソケットを閉じれば抜ける
                stopped = true;
                updateMic();
                wakeInput();
                closeQuietly(raw);
                closeQuietly(tls);
                joinMic();
                releaseAudio();
                releaseStreams();
                closeQuietly(raw);
                closeQuietly(tls);
                int last = mismatch ? CERT_MISMATCH : IDLE;
                state = last;
                Log.i(TAG, LOG + "state " + STATE_NAMES[last]);
            }
        }

        void connectAndRead() throws Exception {
            KeyManagerFactory kmf = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm());
            kmf.init(clientKeyStore(), null);
            SSLContext ssl = SSLContext.getInstance("TLSv1.3");
            ssl.init(kmf.getKeyManagers(), new TrustManager[] {this}, null);

            Socket s = new Socket();
            raw = s;
            s.setTcpNoDelay(true);
            s.connect(new InetSocketAddress(host, port), CONNECT_TIMEOUT_MS);
            SSLSocket t = (SSLSocket) ssl.getSocketFactory().createSocket(s, host, port, true);
            tls = t;
            // 代入より前に止められていると halt は閉じられない。ハンドシェイクで待たずに抜ける
            if (stopped) return;
            t.setEnabledProtocols(new String[] {"TLSv1.3"});
            t.setSoTimeout(APPROVAL_TIMEOUT_MS);
            t.startHandshake();
            handshakeEndMs = System.currentTimeMillis();
            Log.i(TAG, LOG + "handshake done");

            DataInputStream in = new DataInputStream(new BufferedInputStream(t.getInputStream()));
            while (!stopped) {
                int length = in.readInt();
                if (length < 0 || length > MAX_FRAME) throw new IOException("bad frame length " + length);
                int kind = in.readByte() & 0xFF;
                byte[] body = new byte[length];
                in.readFully(body);
                if (!approved) onApproved(t);
                if (kind == 0) {
                    onHello(body);
                } else if (kind == 1) {
                    onVideo(body);
                } else if (kind == 3) {
                    onAudio(body);
                } else if (kind == KIND_MIC_CONTROL) {
                    onMicControl(body);
                } else if (kind == KIND_VIDEO_END) {
                    onVideoEnd(body);
                } else if (kind == KIND_WINDOW_LIST) {
                    windowList = new String(body, StandardCharsets.UTF_8);
                    listVersion = listVersions.incrementAndGet();
                } else if (kind == KIND_DIM) {
                    onDim(body);
                }
            }
        }

        // 読み取りスレッドは映像も運ぶので、音のために待たない。入力に空きが無ければそのフレームを捨てる
        void onAudio(byte[] data) {
            if (audioDisabled || !approved) return;
            try {
                MediaCodec c = audioCodec;
                if (c == null) c = createAudioCodec();
                int idx = c.dequeueInputBuffer(0);
                if (idx < 0) return;
                ByteBuffer b = c.getInputBuffer(idx);
                b.clear();
                b.put(data);
                c.queueInputBuffer(idx, 0, data.length, System.nanoTime() / 1000, 0);
            } catch (Exception e) {
                disableAudio(e);
            }
        }

        MediaCodec createAudioCodec() throws Exception {
            MediaFormat format = MediaFormat.createAudioFormat("audio/mp4a-latm", AUDIO_SAMPLE_RATE, AUDIO_CHANNELS);
            format.setByteBuffer("csd-0", ByteBuffer.wrap(new byte[] {0x11, (byte) 0x90}));
            format.setInteger(MediaFormat.KEY_IS_ADTS, 0);
            format.setInteger(MediaFormat.KEY_AAC_PROFILE, MediaCodecInfo.CodecProfileLevel.AACObjectLC);
            final MediaCodec c = MediaCodec.createDecoderByType("audio/mp4a-latm");
            audioCodec = c;
            c.configure(format, null, null, 0);
            c.start();
            Thread t = new Thread(new Runnable() {
                @Override
                public void run() {
                    playAudio(c);
                }
            }, "ScreenReceiverAudio");
            t.setDaemon(true);
            audioThread = t;
            t.start();
            return c;
        }

        void playAudio(MediaCodec c) {
            MediaCodec.BufferInfo info = new MediaCodec.BufferInfo();
            long written = 0;
            long maxQueued = 0;
            byte[] pcm = new byte[0];
            try {
                while (audioCodec == c && !audioDisabled) {
                    int idx = c.dequeueOutputBuffer(info, OUTPUT_POLL_US);
                    if (idx == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) {
                        MediaFormat f = c.getOutputFormat();
                        if (audioTrack != null) audioTrack.release();
                        written = 0;
                        audioTrack = createAudioTrack(f.getInteger(MediaFormat.KEY_SAMPLE_RATE), f.getInteger(MediaFormat.KEY_CHANNEL_COUNT));
                        // 上限が鳴り始める量より小さいと、溜まるのを待ったまま鳴らない
                        long start = Build.VERSION.SDK_INT >= 31 ? audioTrack.getStartThresholdInFrames() : audioTrack.getBufferSizeInFrames();
                        maxQueued = Math.max((long) f.getInteger(MediaFormat.KEY_SAMPLE_RATE) * AUDIO_MAX_QUEUED_MS / 1000, start);
                        Log.i(TAG, LOG + "audio track " + audioTrack.getSampleRate() + " Hz, start at " + start + " frames");
                        continue;
                    }
                    if (idx < 0) continue;
                    AudioTrack track = audioTrack;
                    if (track != null && info.size > 0) {
                        long queued = written - (track.getPlaybackHeadPosition() & 0xFFFFFFFFL);
                        if (queued <= maxQueued) {
                            if (pcm.length < info.size) pcm = new byte[info.size];
                            ByteBuffer out = c.getOutputBuffer(idx);
                            out.position(info.offset);
                            out.get(pcm, 0, info.size);
                            // 2 byte × チャンネル数で 1 フレーム
                            int n = track.write(pcm, 0, info.size);
                            if (n < 0) throw new IllegalStateException("AudioTrack.write " + n);
                            written += n / (2 * track.getChannelCount());
                        }
                    }
                    c.releaseOutputBuffer(idx, false);
                }
            } catch (Exception e) {
                disableAudio(e);
            }
        }

        AudioTrack createAudioTrack(int rate, int channels) {
            int mask;
            if (channels == 1) mask = AudioFormat.CHANNEL_OUT_MONO;
            else if (channels == 2) mask = AudioFormat.CHANNEL_OUT_STEREO;
            else throw new IllegalStateException("audio channels " + channels);
            int min = AudioTrack.getMinBufferSize(rate, mask, AudioFormat.ENCODING_PCM_16BIT);
            AudioTrack t = new AudioTrack.Builder()
                    .setAudioAttributes(new AudioAttributes.Builder()
                            .setUsage(AudioAttributes.USAGE_MEDIA)
                            .setContentType(AudioAttributes.CONTENT_TYPE_MOVIE)
                            .build())
                    .setAudioFormat(new AudioFormat.Builder()
                            .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                            .setSampleRate(rate)
                            .setChannelMask(mask)
                            .build())
                    .setTransferMode(AudioTrack.MODE_STREAM)
                    .setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY)
                    .setBufferSizeInBytes(min * 2)
                    .build();
            // 既定ではバッファが満ちるまで鳴り始めないので、溜めずに鳴らせるよう閾値を下げる
            if (Build.VERSION.SDK_INT >= 31) t.setStartThresholdInFrames(Math.min(AUDIO_START_FRAMES, t.getBufferSizeInFrames()));
            t.play();
            return t;
        }

        // 承認より前の種別 17 は無視する。真偽値でない本文は捨てる
        void onDim(byte[] body) {
            if (!approved) return;
            try {
                JSONObject json = new JSONObject(new String(body, "UTF-8"));
                Object on = json.opt("on");
                if (!(on instanceof Boolean)) {
                    Log.w(TAG, LOG + "bad dim state");
                    return;
                }
                hostDim = ((Boolean) on).booleanValue() ? 1 : 0;
            } catch (Exception e) {
                Log.w(TAG, LOG + "bad dim state: " + e);
            }
        }

        // 承認より前の種別 4 は無視する
        void onMicControl(byte[] body) {
            if (!approved) return;
            try {
                JSONObject json = new JSONObject(new String(body, "UTF-8"));
                HashSet<Integer> marks = new HashSet<Integer>();
                JSONArray arr = json.optJSONArray("indicator");
                if (arr != null) {
                    for (int i = 0; i < arr.length(); i++) marks.add(arr.getInt(i));
                }
                micIndicators = marks;
                micRequested = json.optBoolean("on", false);
            } catch (Exception e) {
                Log.w(TAG, LOG + "bad mic control: " + e);
                return;
            }
            updateMic();
        }

        // 録音は、セッションが生きていて、Mac が求め、許可がある間だけ走らせる
        void updateMic() {
            synchronized (micLock) {
                boolean want = !stopped && micRequested && micAllowed && !micDisabled;
                if (want && micRun == null) {
                    final MicRun run = new MicRun();
                    Thread t = new Thread(new Runnable() {
                        @Override
                        public void run() {
                            recordMic(run);
                        }
                    }, "ScreenReceiverMic");
                    t.setDaemon(true);
                    micRun = run;
                    micThread = t;
                    t.start();
                } else if (!want && micRun != null) {
                    micRun.stop = true;
                    micRun = null;
                }
            }
        }

        void joinMic() {
            Thread t = micThread;
            if (t == null) return;
            try {
                t.join(MIC_JOIN_MS);
            } catch (InterruptedException ignored) {
            }
        }

        // マイクの失敗で映像を巻き込まない。セッションの残りはマイクなしで続ける
        void disableMic(Exception e) {
            synchronized (micLock) {
                if (micDisabled) return;
                micDisabled = true;
                if (micRun != null) {
                    micRun.stop = true;
                    micRun = null;
                }
            }
            if (!stopped) Log.w(TAG, LOG + "mic disabled: " + e);
        }

        void recordMic(MicRun run) {
            AudioRecord record = null;
            MediaCodec encoder = null;
            try {
                int channels = AudioFormat.CHANNEL_IN_MONO;
                int encoding = AudioFormat.ENCODING_PCM_16BIT;
                int chunk = MIC_FRAME_SAMPLES * 2;
                int min = AudioRecord.getMinBufferSize(MIC_SAMPLE_RATE, channels, encoding);
                if (min <= 0) throw new IllegalStateException("AudioRecord.getMinBufferSize " + min);
                record = new AudioRecord(MIC_SOURCE, MIC_SAMPLE_RATE, channels, encoding,
                        Math.max(min, chunk * MIC_RECORD_BUFFER_FRAMES));
                if (record.getState() != AudioRecord.STATE_INITIALIZED) throw new IllegalStateException("AudioRecord not initialized");

                MediaFormat format = MediaFormat.createAudioFormat("audio/mp4a-latm", MIC_SAMPLE_RATE, 1);
                format.setInteger(MediaFormat.KEY_AAC_PROFILE, MediaCodecInfo.CodecProfileLevel.AACObjectLC);
                format.setInteger(MediaFormat.KEY_BIT_RATE, MIC_BIT_RATE);
                format.setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, chunk);
                encoder = MediaCodec.createEncoderByType("audio/mp4a-latm");
                encoder.configure(format, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE);
                encoder.start();
                record.startRecording();
                micRunning = true;
                Log.i(TAG, LOG + "mic started");

                SSLSocket t = tls;
                if (t == null) throw new IOException("no socket");
                OutputStream out = t.getOutputStream();
                MediaCodec.BufferInfo info = new MediaCodec.BufferInfo();
                byte[] pcm = new byte[chunk];
                long samples = 0;
                while (!run.stop && !stopped) {
                    int got = 0;
                    while (got < chunk && !run.stop) {
                        int n = record.read(pcm, got, chunk - got);
                        if (n < 0) throw new IllegalStateException("AudioRecord.read " + n);
                        got += n;
                    }
                    if (got < chunk) break;
                    amplify(pcm, chunk);
                    // 空きが無ければその分は捨てる。詰まった分の音を溜めない
                    int idx = encoder.dequeueInputBuffer(0);
                    if (idx >= 0) {
                        ByteBuffer b = encoder.getInputBuffer(idx);
                        b.clear();
                        b.put(pcm, 0, chunk);
                        encoder.queueInputBuffer(idx, 0, chunk, samples * 1000000L / MIC_SAMPLE_RATE, 0);
                    }
                    samples += MIC_FRAME_SAMPLES;
                    drainMic(encoder, info, out);
                }
            } catch (Exception e) {
                disableMic(e);
            } finally {
                synchronized (micLock) {
                    if (micRun == null || micRun == run) micRunning = false;
                }
                if (record != null) {
                    try {
                        record.stop();
                    } catch (Exception ignored) {
                    }
                    record.release();
                }
                if (encoder != null) {
                    try {
                        encoder.stop();
                    } catch (Exception ignored) {
                    }
                    try {
                        encoder.release();
                    } catch (Exception ignored) {
                    }
                }
                if (!stopped) Log.i(TAG, LOG + "mic stopped");
            }
        }

        // 設定用の出力は送らない（ASC は契約で固定）。1 フレーム 1 メッセージ
        void drainMic(MediaCodec encoder, MediaCodec.BufferInfo info, OutputStream out) throws IOException {
            while (true) {
                int idx = encoder.dequeueOutputBuffer(info, 0);
                if (idx < 0) {
                    if (idx == MediaCodec.INFO_TRY_AGAIN_LATER) return;
                    continue;
                }
                try {
                    if ((info.flags & MediaCodec.BUFFER_FLAG_CODEC_CONFIG) != 0 || info.size <= 0) continue;
                    ByteBuffer ob = encoder.getOutputBuffer(idx);
                    ob.position(info.offset);
                    byte[] frame = new byte[5 + info.size];
                    int len = info.size;
                    frame[0] = (byte) (len >>> 24);
                    frame[1] = (byte) (len >>> 16);
                    frame[2] = (byte) (len >>> 8);
                    frame[3] = (byte) len;
                    frame[4] = (byte) KIND_MIC_AUDIO;
                    ob.get(frame, 5, len);
                    synchronized (writeLock) {
                        out.write(frame);
                        out.flush();
                    }
                } finally {
                    encoder.releaseOutputBuffer(idx, false);
                }
            }
        }

        // 音の失敗で映像を巻き込まない。セッションの残りは音なしで続ける
        synchronized void disableAudio(Exception e) {
            if (audioDisabled) return;
            audioDisabled = true;
            if (!stopped) Log.w(TAG, LOG + "audio disabled: " + e);
        }

        void releaseAudio() {
            MediaCodec c = audioCodec;
            if (c == null) return;
            audioCodec = null;
            Thread t = audioThread;
            if (t != null) {
                try {
                    t.join();
                } catch (InterruptedException ignored) {
                }
            }
            try {
                c.stop();
            } catch (Exception ignored) {
            }
            try {
                c.release();
            } catch (Exception ignored) {
            }
            AudioTrack track = audioTrack;
            if (track != null) {
                try {
                    track.stop();
                } catch (Exception ignored) {
                }
                track.release();
            }
        }

        // Mac が承認した後にだけ指紋を覚える。承認は映像が無くても成り立つ
        void onApproved(SSLSocket t) throws Exception {
            SharedPreferences prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
            if (prefs.getString(PIN_KEY, null) == null && candidateFingerprint != null) {
                prefs.edit().putString(PIN_KEY, candidateFingerprint).apply();
            }
            approved = true;
            t.setSoTimeout(STREAM_TIMEOUT_MS);
            startInput();
            if (listWanted) enqueueCommand(KIND_LIST_REQUEST, "{\"open\":true}");
            setState(CONNECTED);
        }

        void onHello(byte[] body) throws Exception {
            JSONObject json = new JSONObject(new String(body, "UTF-8"));
            int id = json.getInt("stream");
            int w = json.getInt("width");
            int h = json.getInt("height");
            if (id <= 0 || w <= 0 || h <= 0) throw new IOException("bad hello");

            // 同じ大きさの hello でも window は変わるので、早い返りより先に読む。
            // 件数の変化を見た側が対応する window を読めるよう、件数は window の後に増やす
            JSONObject win = json.optJSONObject("window");
            String info = win != null ? win.toString() : null;

            Stream st = streams.get(id);
            if (st == null) {
                st = new Stream(id, w, h);
                st.windowInfo = info;
                streams.put(id, st);
                Log.i(TAG, LOG + "stream " + id + " started " + w + "x" + h);
                st.thread.start();
            } else {
                st.windowInfo = info;
                synchronized (st.lock) {
                    // 同じ大きさなら、デコーダーを保つ（直後にキーフレームが来る）
                    if (w != st.targetWidth || h != st.targetHeight) {
                        // 件数の変化を見た側が、作り直す前の描画を「描いた」と取り違えないよう、件数より先に下ろす
                        st.frameShown = false;
                        st.targetWidth = w;
                        st.targetHeight = h;
                        st.configAt = System.currentTimeMillis();
                        st.configGen++;
                        st.queue.clear();
                        st.backlog = 0;
                        st.dropping = false;
                        st.lock.notifyAll();
                    }
                }
                synchronized (surfaceLock) {
                    surfaceLock.notifyAll();
                }
            }
            st.helloCount++;
        }

        // 先頭 4 バイトが番号。入力待ちの列に積むだけで、デコーダーも Surface も待たない
        void onVideo(byte[] body) {
            if (body.length < 4) return;
            int id = ((body[0] & 0xFF) << 24) | ((body[1] & 0xFF) << 16) | ((body[2] & 0xFF) << 8) | (body[3] & 0xFF);
            Stream st = streams.get(id);
            if (st == null) return;
            byte[] au = Arrays.copyOfRange(body, 4, body.length);
            synchronized (st.lock) {
                if (st.dropping) {
                    if (!hasIdr(au)) return;
                    st.dropping = false;
                }
                // デコーダーができる前に溜めた分は溢れに数えない。捨てると次のキーフレームまで板に何も映らない
                if (st.builtGen == st.configGen && st.queue.size() - st.backlog >= MAX_PENDING_FRAMES) {
                    // ponytail: Mac にキーフレームを求める種別が無いので、次のキーフレーム（最大 KEYFRAME_INTERVAL 秒）まで板が止まる
                    st.queue.clear();
                    st.backlog = 0;
                    st.dropping = true;
                    if (!st.overflowLogged) {
                        st.overflowLogged = true;
                        Log.w(TAG, LOG + "stream " + id + " input queue overflow, waiting for a keyframe");
                    }
                    return;
                }
                st.queue.add(au);
                st.lock.notifyAll();
            }
        }

        static boolean hasIdr(byte[] d) {
            for (int i = 0; i + 3 < d.length; i++) {
                if (d[i] == 0 && d[i + 1] == 0 && d[i + 2] == 1) {
                    if ((d[i + 3] & 0x1F) == 5) return true;
                    i += 2;
                }
            }
            return false;
        }

        // その番号の映像だけを畳む。接続と音、ほかの番号は保つ。
        // 番号を消すのは入力スレッドがデコーダーを手放した後（板が先に無くならないため）。読み取りスレッドは待たない
        void onVideoEnd(byte[] body) throws Exception {
            int id = new JSONObject(new String(body, "UTF-8")).getInt("stream");
            Stream st = streams.get(id);
            if (st == null) return;
            st.closed = true;
            wake(st);
            Log.i(TAG, LOG + "stream " + id + " ended");
        }

        void wake(Stream st) {
            synchronized (st.lock) {
                st.lock.notifyAll();
            }
            synchronized (surfaceLock) {
                surfaceLock.notifyAll();
            }
        }

        // 入力スレッドの後始末（デコーダーの解放）まで待つ
        void closeStream(Stream st) {
            st.closed = true;
            wake(st);
            try {
                st.thread.join();
            } catch (InterruptedException ignored) {
            }
        }

        void releaseStreams() {
            for (Stream st : streams.values()) closeStream(st);
            streams.clear();
        }

        // 番号ごとの入力スレッド。Surface を待ってデコーダーを作り、列のフレームを入力する。
        // 読み取りスレッドを止めないため、待ちはすべてここで受ける
        void runStream(Stream st) {
            try {
                while (true) {
                    byte[] au = null;
                    int gen = 0;
                    synchronized (st.lock) {
                        while (!stopped && !st.closed && st.configGen == st.builtGen && st.queue.isEmpty()) st.lock.wait();
                        if (stopped || st.closed) return;
                        if (st.configGen != st.builtGen) gen = st.configGen;
                        else {
                            au = st.queue.poll();
                            if (st.backlog > 0) st.backlog--;
                        }
                    }
                    if (au == null) configure(st, gen);
                    else feed(st, au);
                }
            } catch (Exception e) {
                if (!stopped && !st.closed) {
                    Log.w(TAG, LOG + "stream " + st.id + " decoder failed: " + e);
                    // 映像が止まっていると読み取り側は失敗に気づけないので、畳んで繋ぎ直しに任せる
                    halt();
                }
            } finally {
                releaseDecoder(st);
                synchronized (surfaceLock) {
                    st.surface = null;
                    st.awaitingSurface = false;
                }
                streams.remove(st.id, st);
            }
        }

        // 新しい設定（hello の大きさ）に合わせてデコーダーを作り直す。大きさを公開するのは古いデコーダーを手放した後
        void configure(Stream st, int gen) throws Exception {
            int w;
            int h;
            long at;
            synchronized (st.lock) {
                w = st.targetWidth;
                h = st.targetHeight;
                at = st.configAt;
            }
            releaseDecoder(st);
            // ★ 解像度が変わったら、Surface も新しく受ける。板の Surface は作ったときの解像度の範囲しか映らず、
            //   それを超える映像は右と下が切れて、残りが引き伸ばされる。
            //   求めるのを見た側が新しい大きさで板を作れるよう、大きさを先に公開する
            synchronized (surfaceLock) {
                st.surface = null;
                st.width = w;
                st.height = h;
                st.awaitingSurface = true;
            }

            Surface s = null;
            boolean timedOut = false;
            synchronized (surfaceLock) {
                while (st.surface == null && !stopped && !st.closed && st.configGen == gen) {
                    long left = at + SURFACE_TIMEOUT_MS - System.currentTimeMillis();
                    if (left <= 0) {
                        timedOut = true;
                        break;
                    }
                    surfaceLock.wait(left);
                }
                if (st.configGen == gen && !st.closed) s = st.surface;
            }
            if (timedOut) {
                failStream(st, "no surface");
                return;
            }
            if (s == null || stopped) return;
            try {
                createCodec(st, s, w, h);
            } catch (Exception e) {
                failStream(st, "decoder could not be created: " + e);
                return;
            }
            synchronized (st.lock) {
                st.builtGen = gen;
                st.backlog = st.queue.size();
            }
            synchronized (surfaceLock) {
                st.awaitingSurface = false;
            }
        }

        // 作れなかった番号だけ、Mac にその共有をやめさせて畳む。接続とほかの番号は保つ
        void failStream(Stream st, String reason) {
            Log.w(TAG, LOG + "stream " + st.id + " failed: " + reason);
            enqueueCommand(KIND_STOP_SHARE, "{\"stream\":" + st.id + "}");
            st.closed = true;
            wake(st);
        }

        void createCodec(final Stream st, Surface s, int w, int h) throws Exception {
            final MediaCodec c = MediaCodec.createDecoderByType("video/avc");
            // デコーダーが受け付けない大きさ（極端に小さいウインドウなど）で作ると失敗して繋ぎ直しを繰り返すので、
            // 受け付ける範囲に寄せて作る。実際の大きさはストリームの SPS で決まる
            MediaCodecInfo.VideoCapabilities caps =
                    c.getCodecInfo().getCapabilitiesForType("video/avc").getVideoCapabilities();
            int cw = caps.getSupportedWidths().clamp(w);
            int ch = caps.getSupportedHeights().clamp(h);
            MediaFormat format = MediaFormat.createVideoFormat("video/avc", cw, ch);
            format.setInteger(MediaFormat.KEY_LOW_LATENCY, 1);
            format.setInteger(MediaFormat.KEY_PRIORITY, 0);
            // Mac のストリームは並べ替えなしを宣言しないので、デコーダーは規格上フレームを溜めてよい。Qualcomm には
            // 復号した順に出させる。Mac は並べ替えずに符号化するので、表示の順は崩れない。知らないデコーダーはこのキーを無視する
            format.setInteger("vendor.qti-ext-dec-picture-order.enable", 1);
            // 文字の多い画面のキーフレームは大きい。入らないと繋ぎ直しを繰り返す
            format.setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, Math.max(w * h, cw * ch));
            Log.i(TAG, LOG + "stream " + st.id + " decoder " + c.getName() + (cw != w || ch != h ? " configured " + cw + "x" + ch + " for " + w + "x" + h : ""));
            st.codec = c;
            c.configure(format, s, null, 0);
            c.start();
            // 映像は止まることがあるので、次のフレームが来なくても描けるように出力を別のスレッドで取る
            Thread t = new Thread(new Runnable() {
                @Override
                public void run() {
                    render(st, c);
                }
            }, "ScreenReceiverOutput-" + st.id);
            t.setDaemon(true);
            st.outputThread = t;
            t.start();
        }

        void render(Stream st, MediaCodec c) {
            MediaCodec.BufferInfo info = new MediaCodec.BufferInfo();
            boolean firstFrameLogged = false;
            try {
                while (st.codec == c) {
                    int idx = c.dequeueOutputBuffer(info, OUTPUT_POLL_US);
                    if (idx < 0) continue;
                    c.releaseOutputBuffer(idx, true);
                    if (!firstFrameLogged) {
                        firstFrameLogged = true;
                        st.frameShown = true;
                        Log.i(TAG, LOG + "stream " + st.id + " first frame rendered");
                    }
                }
            } catch (IllegalStateException e) {
                if (stopped || st.closed) return;
                // 映像が止まっていると入力側は失敗に気づけないので、ここで畳んで繋ぎ直しに任せる
                Log.w(TAG, LOG + "stream " + st.id + " decoder failed: " + e);
                halt();
            }
        }

        // 入力スレッドからだけ呼ぶ
        void releaseDecoder(Stream st) {
            MediaCodec c = st.codec;
            if (c == null) return;
            st.codec = null;
            Thread t = st.outputThread;
            if (t != null) {
                try {
                    t.join();
                } catch (InterruptedException ignored) {
                }
            }
            try {
                c.stop();
            } catch (Exception ignored) {
            }
            try {
                c.release();
            } catch (Exception ignored) {
            }
        }

        void feed(Stream st, byte[] data) throws Exception {
            MediaCodec c = st.codec;
            int gen = st.builtGen;
            while (!stopped && !st.closed && st.configGen == gen) {
                int idx = c.dequeueInputBuffer(10000);
                if (idx >= 0) {
                    ByteBuffer b = c.getInputBuffer(idx);
                    b.clear();
                    b.put(data);
                    c.queueInputBuffer(idx, 0, data.length, System.nanoTime() / 1000, 0);
                    return;
                }
            }
        }

        @Override
        public void checkServerTrusted(X509Certificate[] chain, String authType) throws CertificateException {
            try {
                String fp = fingerprint(chain[0].getEncoded());
                String pinned = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getString(PIN_KEY, null);
                if (pinned != null && !pinned.equals(fp)) {
                    mismatch = true;
                    Log.w(TAG, LOG + "Mac certificate changed");
                    throw new CertificateException("pinned fingerprint differs");
                }
                candidateFingerprint = fp;
            } catch (CertificateException e) {
                throw e;
            } catch (Exception e) {
                throw new CertificateException(e);
            }
        }

        @Override
        public void checkClientTrusted(X509Certificate[] chain, String authType) throws CertificateException {
            throw new CertificateException("client mode only");
        }

        @Override
        public X509Certificate[] getAcceptedIssuers() {
            return new X509Certificate[0];
        }
    }
}
