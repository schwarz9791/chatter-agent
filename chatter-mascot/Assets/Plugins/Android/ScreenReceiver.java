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
import java.util.ArrayList;
import java.util.HashSet;
import java.util.Locale;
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
 * hello は映像の開始と解像度の変化のたびに何度でも届き、接続は映像が無い間も保たれる。
 *
 * 映像の最初の hello の後は Surface が渡るまでセッションのスレッドを止める。その間に届く映像はソケットに溜まり、
 * Mac 側のキューが背圧を引き受ける。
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

    private static final String[] STATE_NAMES = {"IDLE", "CONNECTING", "WAITING_APPROVAL", "READY", "STREAMING", "CERT_MISMATCH", "CONNECTED"};

    private static volatile Session current;
    private static volatile String confirmCode = "";
    private static volatile boolean micAllowed;
    // 入力欄が開いている間は、キーを Mac へ送らず入力欄に渡す
    private static volatile boolean typing;
    // 一覧を求めている間は、繋ぎ直した接続でも承認の直後に求め直す
    private static volatile boolean listWanted;
    // 一覧の版。接続をまたいでも重ならないよう、全体で数える
    private static final AtomicInteger listVersions = new AtomicInteger();
    private static final AtomicInteger helloCounter = new AtomicInteger();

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

    public static int width() {
        Session s = current;
        return s == null ? 0 : s.width;
    }

    public static int height() {
        Session s = current;
        return s == null ? 0 : s.height;
    }

    // 板の Surface を渡す必要があるか。新しい映像が Surface を待っている間だけ true
    public static boolean wantsSurface() {
        Session s = current;
        return s != null && s.wantsSurface();
    }

    public static boolean micRequested() {
        Session s = current;
        return s != null && !s.stopped && s.micRequested;
    }

    public static boolean micIndicator() {
        Session s = current;
        return s != null && s.micIndicator;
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
    public static void pointer(float x, float y, int buttons) {
        Session s = current;
        if (s != null) s.enqueuePointer(x, y, buttons);
    }

    public static void scroll(float x, float y, float dx, float dy) {
        Session s = current;
        if (s != null) s.enqueueScroll(x, y, dx, dy);
    }

    public static void leave() {
        Session s = current;
        if (s != null) s.enqueueLeave();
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

    public static void openApp(String app) {
        Session s = current;
        if (s != null) s.enqueueCommand(KIND_OPEN_APP, "{\"app\":" + JSONObject.quote(app) + "}");
    }

    /** 種別 0 を受けるたびに増える。セッションを跨いでも戻らない。 */
    public static int helloCount() {
        return helloCounter.get();
    }

    // 共有しているウインドウの大きさ（ポイント）を Mac へ頼む
    public static void windowSize(int w, int h) {
        Session s = current;
        if (s != null) s.enqueueCommand(KIND_WINDOW_SIZE, "{\"width\":" + w + ",\"height\":" + h + "}");
    }

    // 最後の hello の window（JSON）。ディスプレイの共有・映像が無い間は null
    public static String windowInfo() {
        Session s = current;
        return s != null ? s.windowInfo : null;
    }

    // 今のデコーダーが 1 枚でも描いたか。解像度の変わる hello を受けてから、新しいデコーダーが描くまでは false
    public static boolean frameShown() {
        Session s = current;
        return s != null && s.frameShown;
    }

    public static void stopShare() {
        Session s = current;
        if (s != null) s.enqueueCommand(KIND_STOP_SHARE, "");
    }

    public static void setTyping(boolean value) {
        typing = value;
    }

    // 物理キーボードのキーを Mac へ送る。送って消費したら true。システムのキーと仮想キーボードは Android に残す
    public static boolean key(KeyEvent e) {
        Session s = current;
        if (s == null) return false;
        int code = e.getScanCode();
        if (e.getAction() == KeyEvent.ACTION_UP) return s.releaseKey(code);
        // リピートは押し始めの判断に従う（押し始めを Android に渡したキーのリピートを Mac へ送らない）
        if (e.getAction() == KeyEvent.ACTION_DOWN && e.getRepeatCount() > 0) return s.repeatKey(code);
        if (e.getAction() != KeyEvent.ACTION_DOWN || typing || code <= 0 || e.isSystem()) return false;
        InputDevice d = e.getDevice();
        if (d == null || d.isVirtual() || d.getKeyboardType() != InputDevice.KEYBOARD_TYPE_ALPHABETIC) return false;
        return s.pressKey(code);
    }

    // フォーカスが外れると解放が届かないことがあるため、押しているキーを全部離す
    public static void releaseKeys() {
        Session s = current;
        if (s != null) s.releaseAllKeys();
    }

    public static void attachSurface(Object surface) {
        Session s = current;
        if (s != null) s.attach((Surface) surface);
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

        InputOp(int kind, float x, float y, int buttons, boolean transition, float dx, float dy) {
            this.kind = kind;
            this.x = x;
            this.y = y;
            this.buttons = buttons;
            this.transition = transition;
            this.dx = dx;
            this.dy = dy;
        }

        static InputOp command(int kind, String json) {
            InputOp op = new InputOp(kind, 0f, 0f, 0, false, 0f, 0f);
            op.json = json;
            return op;
        }

        static InputOp key(int code, boolean down) {
            InputOp op = new InputOp(KIND_KEY, 0f, 0f, 0, false, 0f, 0f);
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
        final Object surfaceLock = new Object();

        volatile boolean stopped;
        volatile int state = CONNECTING;
        volatile long handshakeEndMs;
        // 承認済み（最初のフレームが届いた）
        volatile boolean approved;
        // hello を受けて、映像の終わりをまだ受けていない
        volatile boolean video;
        volatile boolean mismatch;
        volatile int width;
        volatile int height;
        volatile Socket raw;
        volatile SSLSocket tls;
        volatile MediaCodec codec;
        volatile MediaCodec audioCodec;
        volatile boolean audioDisabled;
        volatile boolean micRequested;
        volatile boolean micIndicator;
        volatile boolean micRunning;
        volatile boolean micDisabled;
        volatile String windowList;
        volatile int listVersion;
        volatile String windowInfo;
        volatile boolean frameShown;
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

        Surface surface;
        String candidateFingerprint;
        Thread outputThread;
        Thread audioThread;
        AudioTrack audioTrack;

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
            return s;
        }

        void setState(int next) {
            state = next;
            Log.i(TAG, LOG + "state " + STATE_NAMES[next]);
        }

        void attach(Surface s) {
            synchronized (surfaceLock) {
                if (surface == null) surface = s;
                surfaceLock.notifyAll();
            }
        }

        boolean wantsSurface() {
            synchronized (surfaceLock) {
                return !stopped && state == READY && surface == null;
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
        void enqueuePointer(float x, float y, int buttons) {
            if (!ready() || !finite(x, y)) return;
            synchronized (inputLock) {
                boolean transition = buttons != queuedButtons;
                queuedButtons = buttons;
                int n = inputQueue.size();
                if (!transition && n > 0) {
                    InputOp last = inputQueue.get(n - 1);
                    if (last.kind == KIND_POINTER && !last.transition) inputQueue.remove(n - 1);
                }
                inputQueue.add(new InputOp(KIND_POINTER, x, y, buttons, transition, 0f, 0f));
                inputLock.notifyAll();
            }
        }

        void enqueueScroll(float x, float y, float dx, float dy) {
            if (!ready() || !finite(x, y) || !finite(dx, dy)) return;
            synchronized (inputLock) {
                int n = inputQueue.size();
                if (n > 0) {
                    InputOp last = inputQueue.get(n - 1);
                    if (last.kind == KIND_SCROLL && last.x == x && last.y == y) {
                        last.dx += dx;
                        last.dy += dy;
                        return;
                    }
                }
                inputQueue.add(new InputOp(KIND_SCROLL, x, y, 0, false, dx, dy));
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

        void enqueueLeave() {
            if (!ready()) return;
            synchronized (inputLock) {
                int n = inputQueue.size();
                if (n > 0 && inputQueue.get(n - 1).kind == KIND_LEAVE) return;
                inputQueue.add(new InputOp(KIND_LEAVE, 0f, 0f, 0, false, 0f, 0f));
                inputLock.notifyAll();
            }
        }

        // キーは畳まず、落とさない（押下か解放が消えると Mac でキーが押されたまま残る）
        boolean pressKey(int code) {
            synchronized (inputLock) {
                if (!ready()) return false;
                heldKeys.add(code);
                inputQueue.add(InputOp.key(code, true));
                inputLock.notifyAll();
                return true;
            }
        }

        boolean repeatKey(int code) {
            synchronized (inputLock) {
                if (!heldKeys.contains(code)) return false;
                if (ready()) {
                    inputQueue.add(InputOp.key(code, true));
                    inputLock.notifyAll();
                }
                return true;
            }
        }

        boolean releaseKey(int code) {
            synchronized (inputLock) {
                if (!heldKeys.remove(code)) return false;
                if (ready()) {
                    inputQueue.add(InputOp.key(code, false));
                    inputLock.notifyAll();
                }
                return true;
            }
        }

        void releaseAllKeys() {
            synchronized (inputLock) {
                if (heldKeys.isEmpty()) return;
                if (ready()) {
                    for (int code : heldKeys) inputQueue.add(InputOp.key(code, false));
                    inputLock.notifyAll();
                }
                heldKeys.clear();
            }
        }

        boolean ready() {
            return video && !stopped;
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
                json = String.format(Locale.ROOT, "{\"x\":%.5f,\"y\":%.5f,\"buttons\":%d}", op.x, op.y, op.buttons);
            } else if (op.kind == KIND_SCROLL) {
                json = String.format(Locale.ROOT, "{\"x\":%.5f,\"y\":%.5f,\"dx\":%.6f,\"dy\":%.6f}", op.x, op.y, op.dx, op.dy);
            } else if (op.kind == KIND_KEY) {
                json = String.format(Locale.ROOT, "{\"code\":%d,\"down\":%b}", op.code, op.down);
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
                releaseCodec();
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
                    // 映像の終わりの後に残った分は捨てる
                    if (codec != null) feed(body);
                } else if (kind == 3) {
                    onAudio(body);
                } else if (kind == KIND_MIC_CONTROL) {
                    onMicControl(body);
                } else if (kind == KIND_VIDEO_END) {
                    onVideoEnd();
                } else if (kind == KIND_WINDOW_LIST) {
                    windowList = new String(body, StandardCharsets.UTF_8);
                    listVersion = listVersions.incrementAndGet();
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

        // 承認より前の種別 4 は無視する
        void onMicControl(byte[] body) {
            if (!approved) return;
            try {
                JSONObject json = new JSONObject(new String(body, "UTF-8"));
                micIndicator = json.optBoolean("indicator", false);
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
            int w = json.getInt("width");
            int h = json.getInt("height");
            if (w <= 0 || h <= 0) throw new IOException("bad hello size");

            // 同じ大きさの hello でも window は変わるので、早い返りより先に読む。
            // 件数の変化を見た側が対応する window を読めるよう、件数は window の後に増やす
            JSONObject win = json.optJSONObject("window");
            windowInfo = win != null ? win.toString() : null;
            // 件数の変化を見た側が、作り直す前の描画を「描いた」と取り違えないよう、件数より先に下ろす
            if (w != width || h != height) frameShown = false;
            helloCounter.incrementAndGet();

            if (codec != null) {
                // 同じ大きさなら、デコーダーを保つ（直後にキーフレームが来る）
                if (w == width && h == height) return;
                // ★ 解像度が変わったら、Surface も新しく受ける。板の Surface は作ったときの解像度の範囲しか映らず、
                //   それを超える映像は右と下が切れて、残りが引き伸ばされる
                releaseCodec();
                synchronized (surfaceLock) {
                    surface = null;
                }
            }

            width = w;
            height = h;
            video = true;
            setState(READY);

            Surface s;
            long deadline = System.currentTimeMillis() + SURFACE_TIMEOUT_MS;
            synchronized (surfaceLock) {
                while (surface == null && !stopped) {
                    long left = deadline - System.currentTimeMillis();
                    if (left <= 0) throw new IOException("no surface");
                    surfaceLock.wait(left);
                }
                s = surface;
            }
            if (stopped) return;
            createCodec(s, w, h);
            setState(STREAMING);
        }

        // 映像だけを畳む。接続と音は保つ。Surface は板と一緒に無くなるので、次の映像で新しく受ける
        void onVideoEnd() {
            if (!video) return;
            video = false;
            windowInfo = null;
            releaseCodec();
            synchronized (surfaceLock) {
                surface = null;
            }
            width = 0;
            height = 0;
            setState(CONNECTED);
        }

        void createCodec(Surface s, int w, int h) throws Exception {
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
            Log.i(TAG, LOG + "decoder " + c.getName() + (cw != w || ch != h ? " configured " + cw + "x" + ch + " for " + w + "x" + h : ""));
            codec = c;
            c.configure(format, s, null, 0);
            c.start();
            // 映像は止まることがあるので、次のフレームが来なくても描けるように出力を別のスレッドで取る
            Thread t = new Thread(new Runnable() {
                @Override
                public void run() {
                    render(c);
                }
            }, "ScreenReceiverOutput");
            t.setDaemon(true);
            outputThread = t;
            t.start();
        }

        void render(MediaCodec c) {
            MediaCodec.BufferInfo info = new MediaCodec.BufferInfo();
            boolean firstFrameLogged = false;
            try {
                while (codec == c) {
                    int idx = c.dequeueOutputBuffer(info, OUTPUT_POLL_US);
                    if (idx < 0) continue;
                    c.releaseOutputBuffer(idx, true);
                    if (!firstFrameLogged) {
                        firstFrameLogged = true;
                        frameShown = true;
                        Log.i(TAG, LOG + "first frame rendered");
                    }
                }
            } catch (IllegalStateException e) {
                if (stopped) return;
                // 映像が止まっていると入力側は失敗に気づけないので、ここで畳んで繋ぎ直しに任せる
                Log.w(TAG, LOG + "decoder failed: " + e);
                halt();
            }
        }

        void releaseCodec() {
            MediaCodec c = codec;
            if (c == null) return;
            codec = null;
            Thread t = outputThread;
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

        void feed(byte[] data) {
            while (!stopped) {
                int idx = codec.dequeueInputBuffer(10000);
                if (idx >= 0) {
                    ByteBuffer b = codec.getInputBuffer(idx);
                    b.clear();
                    b.put(data);
                    codec.queueInputBuffer(idx, 0, data.length, System.nanoTime() / 1000, 0);
                    break;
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
