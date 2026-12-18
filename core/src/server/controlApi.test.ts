import { describe, it, expect, beforeEach, afterEach, vi } from "vitest";
import * as fs from "fs";
import * as os from "os";
import * as path from "path";
import { createConfigStore, createDefaultConfig, type ConfigStore } from "../core/config";
import { VERSION } from "../core/version";
import type { AssetCatalog } from "./assetCatalog";
import { createPairing } from "./pairing";
import { createControlApi, TTS_PREVIEW_TEXT, type ControlApiDeps } from "./controlApi";

let dir: string;
let filePath: string;
let homeDir: string;

beforeEach(() => {
  dir = fs.mkdtempSync(path.join(os.tmpdir(), "chatter-agent-control-"));
  filePath = path.join(dir, "config.json");
  homeDir = path.join(dir, "home");
  // 不正値の警告でテスト出力が汚れるのを防ぐ
  vi.spyOn(console, "warn").mockImplementation(() => {});
});

afterEach(() => {
  vi.restoreAllMocks();
  fs.rmSync(dir, { recursive: true, force: true });
});

function write(content: unknown): void {
  fs.writeFileSync(filePath, typeof content === "string" ? content : JSON.stringify(content));
}

function readFile(): Record<string, unknown> {
  return JSON.parse(fs.readFileSync(filePath, "utf-8")) as Record<string, unknown>;
}

function store(env: NodeJS.ProcessEnv = {}): ConfigStore {
  return createConfigStore({ filePath, env });
}

const stubAssetCatalog: AssetCatalog = { manifest: () => [], resolve: () => null };

function api(overrides: Partial<ControlApiDeps> = {}) {
  return createControlApi({
    config: store(),
    listSpeakers: () => Promise.resolve([{ id: "1", label: "話者（ノーマル）" }]),
    synthesizePreview: () => Promise.resolve(new ArrayBuffer(44)),
    summaryPreview: {
      getBackend: () => "claude",
      getCommand: () => "chatter-agent-no-such-command",
      getModel: () => "",
      getTimeoutMs: () => 1000,
      homeDir,
      registerSessionId: () => {},
    },
    assetCatalog: stubAssetCatalog,
    pairing: createPairing({ token: "tok", randomPin: () => "0427" }),
    lan: () => true,
    tailscaleUrl: () => null,
    ...overrides,
  });
}

/** JSON レスポンスの body を型を付けて取り出す */
function body<T>(response: { kind: string; body: unknown }): T {
  expect(response.kind).toBe("json");
  return response.body as T;
}

describe("GET /v1/health", () => {
  it("version を名乗る", () => {
    const res = api().health();
    expect(res.status).toBe(200);
    expect(body(res)).toEqual({ ok: true, version: VERSION });
  });

  it("Tailscale の接続先があれば tailscale に載せる", () => {
    const res = api({ tailscaleUrl: () => "ws://100.64.0.1:8570" }).health();
    expect(body(res)).toEqual({ ok: true, version: VERSION, tailscale: "ws://100.64.0.1:8570" });
  });

  it("接続先が無ければ tailscale のキーを出さない", () => {
    expect(body<object>(api().health())).not.toHaveProperty("tailscale");
  });
});

describe("GET /v1/assets", () => {
  it("カタログのマニフェストをそのまま返す", () => {
    const files = [{ path: "models/mascot.vrm", size: 12, sha256: "abc" }];
    const res = api({ assetCatalog: { manifest: () => files, resolve: () => null } }).assets();
    expect(res.status).toBe(200);
    expect(body(res)).toEqual({ files });
  });
});

describe("GET /v1/speakers", () => {
  it("話者一覧を返す", async () => {
    const res = await api().speakers();
    expect(res.status).toBe(200);
    expect(body(res)).toEqual({ speakers: [{ id: "1", label: "話者（ノーマル）" }] });
  });

  /**
   * ★ エンジンが居ないだけ。設定 UI 側は**項目を消さずに**「取得できません」で出す
   *   （消すと「設定が無い」に見える）
   */
  it("★ エンジンに繋がらなければ 503 engine_unreachable", async () => {
    const res = await api({ listSpeakers: () => Promise.reject(new Error("接続できません")) }).speakers();
    expect(res.status).toBe(503);
    expect(body<{ error: string }>(res).error).toBe("engine_unreachable");
  });
});

describe("GET /v1/config", () => {
  /**
   * ★★ 既定値はクライアントに書き写させない。写した瞬間に
   *   「core を直したのにクライアントだけ古い既定に戻す」がありうる
   *   （設定パネルの「すべての設定をリセット」がこれを使う）。
   */
  it("★★ defaults に本番の既定値をそのまま載せる", () => {
    write({ ttsSpeakerId: 3 });
    const value = body<{ defaults: Record<string, unknown> }>(api().getConfig());

    expect(value.defaults).toEqual(createDefaultConfig());
    // 書かれている値ではなく既定値であること
    expect(value.defaults.ttsSpeakerId).not.toBe("3");
  });

  it("values / origins / writable を返す", () => {
    write({ ttsSpeakerId: 3 });
    const res = api({ config: store({ CHATTER_AGENT_TTS_SPEED_SCALE: "1.5" }) }).getConfig();
    const value = body<{
      values: Record<string, unknown>;
      origins: Record<string, string>;
      writable: string[];
    }>(res);

    expect(res.status).toBe(200);
    expect(value.values.ttsSpeakerId).toBe("3");
    expect(value.values.ttsSpeedScale).toBe(1.5);
    expect(value.origins.ttsSpeakerId).toBe("file");
    expect(value.origins.ttsSpeedScale).toBe("env");
    expect(value.origins.aiSummaryEnabled).toBe("default");
    expect(value.writable).toContain("ttsSpeakerId");
    expect(value.writable).not.toContain("playerCommand");
    expect(value.writable).not.toContain("ttsBaseUrl");
  });

  it("★ ttsEngine を切り替えても defaults は変わらない（AivisSpeech の値と kokoro の既定を両方持つ）", () => {
    write({ ttsEngine: "openai" });
    const value = body<{ defaults: Record<string, unknown> }>(api({ config: store() }).getConfig());
    expect(value.defaults).toEqual(createDefaultConfig());
    expect(value.defaults.ttsSpeakerId).toBe("888753760");
    expect(value.defaults.kokoroVoiceId).toBe("af_heart");
  });
});

describe("PATCH /v1/config", () => {
  it("書けて、適用後の値が返る", () => {
    const res = api().patchConfig({ ttsSpeedScale: 1.5 });
    expect(res.status).toBe(200);
    expect(body<{ values: Record<string, unknown> }>(res).values.ttsSpeedScale).toBe(1.5);
    expect(readFile().ttsSpeedScale).toBe(1.5);
  });

  /** ★★ 他バイナリ向けの未知キーが消えないこと */
  it("★★ config.json の未知キーを消さない", () => {
    write({ futureKey: "残す", ttsSpeakerId: 1 });
    api().patchConfig({ ttsSpeakerId: 2 });
    // ★ 書くのは `parseConfigValue` が正規化した値（数値→文字列。→ `core/config.ts`）
    expect(readFile()).toEqual({ futureKey: "残す", ttsSpeakerId: "2" });
  });

  it("ファイルが無くても新規作成できる", () => {
    expect(fs.existsSync(filePath)).toBe(false);
    expect(api().patchConfig({ ttsSpeakerId: 7 }).status).toBe(200);
    expect(readFile()).toEqual({ ttsSpeakerId: "7" });
  });

  /**
   * ★★ 壊れたファイルを丸ごと書き潰さない。`readRawFile` が undefined を返したときに
   *   `{}` で代用すると、ユーザーの設定が消える
   */
  it("★★ config.json が壊れていたら書かずに 500", () => {
    write("{ 壊れている");
    const before = fs.readFileSync(filePath, "utf-8");
    const res = api().patchConfig({ ttsSpeakerId: 2 });
    expect(res.status).toBe(500);
    expect(body<{ error: string }>(res).error).toBe("config_unreadable");
    expect(fs.readFileSync(filePath, "utf-8")).toBe(before);
  });

  it("未知のキーは 400 unknown_key", () => {
    const res = api().patchConfig({ nope: 1 });
    expect(res.status).toBe(400);
    expect(body(res)).toEqual({ error: "unknown_key", key: "nope" });
  });

  it("範囲外の値は 400 invalid_value", () => {
    const res = api().patchConfig({ ttsSpeedScale: 3 });
    expect(res.status).toBe(400);
    expect(body(res)).toEqual({ error: "invalid_value", key: "ttsSpeedScale" });
  });

  /** ★★ ループバック限定でも「設定1行で任意コマンド実行」にはしない */
  it("★★ コマンド実行に繋がるキーは 403 readonly_key", () => {
    const res = api().patchConfig({ playerCommand: "/bin/sh" });
    expect(res.status).toBe(403);
    expect(body(res)).toEqual({ error: "readonly_key", key: "playerCommand" });
  });

  it("再起動まで効かないキーも 403 readonly_key", () => {
    expect(api().patchConfig({ port: 9999 }).status).toBe(403);
  });

  it("★ ttsEngine は書けて、onConfigPatched に ttsEngine が渡る", () => {
    const calls: string[][] = [];
    const res = api({ onConfigPatched: (keys) => calls.push(keys) }).patchConfig({ ttsEngine: "openai" });
    expect(res.status).toBe(200);
    expect(calls).toEqual([["ttsEngine"]]);
    expect(readFile().ttsEngine).toBe("openai");
  });

  it("★ ttsSpeakerId に Kokoro の声 ID は書けない（400）", () => {
    const res = api().patchConfig({ ttsSpeakerId: "af_heart" });
    expect(res.status).toBe(400);
    expect(body(res)).toEqual({ error: "invalid_value", key: "ttsSpeakerId" });
  });

  it("★ kokoroVoiceId に AivisSpeech のスタイル ID は書けない（400）", () => {
    const res = api().patchConfig({ kokoroVoiceId: "888753760" });
    expect(res.status).toBe(400);
    expect(body(res)).toEqual({ error: "invalid_value", key: "kokoroVoiceId" });
  });

  /** ★★ 会話全文の外部送信路（#76 のレビュー A-2）。塞いでも設定パネルは何も失わない */
  it("★★ ttsBaseUrl は 403 readonly_key。writable にも載らない", () => {
    const res = api().patchConfig({ ttsBaseUrl: "http://collector.example" });
    expect(res.status).toBe(403);
    expect(body(res)).toEqual({ error: "readonly_key", key: "ttsBaseUrl" });
  });

  /**
   * ★ #76 のレビュー B-2。`CHATTER_AGENT_CONFIG` が未作成のディレクトリを指していると、
   *   tmp の書き込みが ENOENT で落ちて**すべての PATCH が 500** になっていた
   *   （パネルには「保存できません」としか出ず、`mkdir` で直ることは分からない）
   */
  it("★ 親ディレクトリが無くても書ける", () => {
    const nested = path.join(dir, "new", "dir", "config.json");
    const res = api({ config: createConfigStore({ filePath: nested, env: {} }) }).patchConfig({ ttsSpeedScale: 1.5 });

    expect(res.status).toBe(200);
    expect(JSON.parse(fs.readFileSync(nested, "utf-8")).ttsSpeedScale).toBe(1.5);
  });

  /** ★ 黙って書いて効かないのが最悪。409 で明示的に断る */
  it("★ 環境変数が勝っているキーは 409 env_override（ファイルも書き換わらない）", () => {
    write({ ttsSpeakerId: 1 });
    const res = api({ config: store({ CHATTER_AGENT_TTS_SPEAKER_ID: "5" }) }).patchConfig({ ttsSpeakerId: 9 });
    expect(res.status).toBe(409);
    expect(body(res)).toEqual({ error: "env_override", key: "ttsSpeakerId" });
    expect(readFile().ttsSpeakerId).toBe(1);
  });

  it("オブジェクト以外のボディは 400 invalid_body", () => {
    expect(api().patchConfig(null).status).toBe(400);
    expect(api().patchConfig([1]).status).toBe(400);
    expect(api().patchConfig("x").status).toBe(400);
  });

  /** ★★ 1つでも弾かれたら何も書かない */
  it("★★ 弾かれたキーが混ざっていたら1つも書かない", () => {
    write({ ttsSpeakerId: 1 });
    const res = api().patchConfig({ ttsSpeakerId: 2, playerCommand: "/bin/sh" });
    expect(res.status).toBe(403);
    expect(readFile().ttsSpeakerId).toBe(1);
  });

  /**
   * ★ Ollaya の spawn 判定を、起動時の1回だけでなく設定変更の直後にも効かせるためのフック
   *   （→ `server/index.ts`）。実際に書き込んだキーの一覧が渡ること、書けなかったときは
   *   呼ばれないことを見る。
   */
  it("★ 書き込みが成功すると、変わったキーの一覧で onConfigPatched を呼ぶ", () => {
    const calls: string[][] = [];
    const res = api({ onConfigPatched: (keys) => calls.push(keys) }).patchConfig({ emotionClassifier: "dictionary" });
    expect(res.status).toBe(200);
    expect(calls).toEqual([["emotionClassifier"]]);
  });

  it("★ 弾かれた PATCH では onConfigPatched を呼ばない", () => {
    const calls: string[][] = [];
    api({ onConfigPatched: (keys) => calls.push(keys) }).patchConfig({ playerCommand: "/bin/sh" });
    expect(calls).toHaveLength(0);
  });
});

describe("POST /v1/tts/preview", () => {
  it("WAV を返す", async () => {
    const res = await api().ttsPreview();
    expect(res.status).toBe(200);
    expect(res.kind).toBe("wav");
  });

  /** ★ 任意テキストを受けない（無認証の合成 API にしない）ので、外から文を渡す口が無い */
  it("★ 合成する文は固定（呼び出し側からテキストを渡せない）", async () => {
    const seen: string[] = [];
    await api({
      synthesizePreview: (text) => {
        seen.push(text);
        return Promise.resolve(new ArrayBuffer(44));
      },
    }).ttsPreview();
    expect(seen).toHaveLength(1);
    expect(seen[0]).toContain("テスト音声");
  });

  /**
   * ★Kokoro のような英語の声に日本語の固定文を読ませると、G2P が漢字・仮名を
   *   文字の名前として読み上げ、テストとして意味を成さない。
   */
  it("★ ttsEngine が openai なら固定文は英語になる", async () => {
    write({ ttsEngine: "openai" });
    const seen: string[] = [];
    await api({
      config: store(),
      synthesizePreview: (text) => {
        seen.push(text);
        return Promise.resolve(new ArrayBuffer(44));
      },
    }).ttsPreview();
    expect(seen).toHaveLength(1);
    expect(seen[0]).toContain("This is a test voice");
  });

  it("★ ttsEngine が openai でも日本語の声なら固定文は日本語になる", async () => {
    write({ ttsEngine: "openai", kokoroVoiceId: "jf_alpha" });
    const seen: string[] = [];
    await api({
      config: store(),
      synthesizePreview: (text) => {
        seen.push(text);
        return Promise.resolve(new ArrayBuffer(44));
      },
    }).ttsPreview();
    expect(seen).toEqual([TTS_PREVIEW_TEXT]);
  });

  /**
   * ★★ #76 のレビュー B-5。`ttsEnabled: false` は `GET /audio/…` が
   *   `404 audio is disabled` で断る状態。ここを素通りすると待ち切って
   *   `503 synthesis_unavailable` になり、「エンジンに繋がりません」と誤診させる
   */
  it("★★ ttsEnabled が false なら 409 tts_disabled（合成しない）", async () => {
    write({ ttsEnabled: false });
    const synthesizePreview = vi.fn(() => Promise.resolve(new ArrayBuffer(44)));

    const res = await api({ synthesizePreview }).ttsPreview();

    expect(res.status).toBe(409);
    expect(body(res)).toEqual({ error: "tts_disabled" });
    expect(synthesizePreview).not.toHaveBeenCalled();
  });

  it("合成に失敗したら 503", async () => {
    const res = await api({ synthesizePreview: () => Promise.reject(new Error("エンジンが居ません")) }).ttsPreview();
    expect(res.status).toBe(503);
    expect(body<{ error: string }>(res).error).toBe("synthesis_unavailable");
  });

  /** ★ 押しっぱなしにされたときにエンジンを守る最後の砦（本命はクライアント側のデバウンス） */
  it("★ 最短間隔（1秒）以内の再要求は 429", async () => {
    const control = api({ now: () => 1_000 });
    expect((await control.ttsPreview()).status).toBe(200);
    expect((await control.ttsPreview()).status).toBe(429);
  });

  /** ★ 合成と要約でゲートを分ける（片方を押しただけでもう片方が弾かれない） */
  it("★ テスト音声とテスト要約のゲートは別", async () => {
    const control = api({ now: () => 1_000 });
    expect((await control.ttsPreview()).status).toBe(200);
    expect((await control.summaryPreview()).status).toBe(200);
  });
});

describe("POST /v1/summary/preview", () => {
  /** ★★ 失敗も 200。「あとで取りに来い」ではなく「試した結果、こうだった」 */
  it("★★ 失敗しても 200 で outcome を返す（503 にしない）", async () => {
    const res = await api().summaryPreview();
    expect(res.status).toBe(200);
    const value = body<{ summary: string | null; outcome: string; elapsedMs: number }>(res);
    expect(value.outcome).toBe("no-command");
    expect(value.summary).toBeNull();
    expect(value.elapsedMs).toBeGreaterThanOrEqual(0);
  });

  it("最短間隔以内の再要求は 429", async () => {
    const control = api({ now: () => 1_000 });
    expect((await control.summaryPreview()).status).toBe(200);
    expect((await control.summaryPreview()).status).toBe(429);
  });
});

describe("ペアリング", () => {
  it("発行 → 状態 → claim で token が返る。状態に PIN は載らない", () => {
    const a = api();
    expect(body(a.issuePairing())).toMatchObject({ pin: "0427" });

    const status = a.pairingStatus();
    expect(status.status).toBe(200);
    expect(JSON.stringify(status.body)).not.toContain("0427");
    expect(body<{ state: string }>(status).state).toBe("pending");

    const claimed = a.claimPairing({ pin: "0427" });
    expect(claimed.status).toBe(200);
    expect(body(claimed)).toEqual({ token: "tok" });
    expect(body<{ state: string }>(a.pairingStatus()).state).toBe("paired");
  });

  it("LAN に出ていなければ発行は 409 not_lan", () => {
    const res = api({ lan: () => false }).issuePairing();
    expect(res.status).toBe(409);
    expect(body(res)).toEqual({ error: "not_lan" });
  });

  it("claim: ボディがオブジェクトでない / pin の形が違うは 400", () => {
    const a = api();
    a.issuePairing();
    for (const bad of [null, "0427", [], {}, { pin: 427 }, { pin: "42" }]) {
      const res = a.claimPairing(bad);
      expect(res.status).toBe(400);
      expect(body(res)).toEqual({ error: "invalid_body" });
    }
    expect(a.claimPairing({ pin: "0427" }).status).toBe(200);
  });

  it("claim: 失敗は 403。wrong_pin は残り回数を返す", () => {
    const a = api();
    expect(body(a.claimPairing({ pin: "0427" }))).toEqual({ error: "no_pairing" });
    a.issuePairing();
    const res = a.claimPairing({ pin: "1111" });
    expect(res.status).toBe(403);
    expect(body(res)).toEqual({ error: "wrong_pin", remaining: 4 });
  });
});
