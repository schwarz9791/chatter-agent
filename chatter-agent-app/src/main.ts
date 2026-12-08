import type { ConfigKey } from "../../core/src/core/config.ts";
import { engineKeys } from "../../core/src/core/engineKeys.ts";
import {
  HOTKEY_KEYS,
  SERVER_RESET_KEYS,
  checkHotKey,
  envNote,
  errorMessage,
  formatHotKey,
  mascotGet,
  motionPreviewState,
  parseHotKey,
  screenPeerLine,
  type ConfigSnapshot,
  type HotKey,
  type MascotKey,
  type PanelKey,
  type ScreenPeer,
} from "./model.ts";
import {
  asServerError,
  about,
  confirmDialog,
  lang,
  mascotRequest,
  mascotReset,
  mascotSettingsGet,
  mascotSettingsSet,
  mascotState,
  mascotVersion,
  openBlackholePage,
  openPrivacyPane,
  permissions,
  pickVrm,
  screenAudio,
  screenAudioSet,
  screenControl,
  screenControlSet,
  screenDim,
  screenDimSet,
  screenMic,
  screenMicSet,
  screenStandby,
  screenStandbySet,
  screenPeers,
  screenViewer,
  screenRevoke,
  updateInfo,
  updateSetAuto,
  type PermissionPane,
  type Permissions,
  type ScreenAudio,
  type UpdateInfo,
  serverJson,
  serverRequest,
} from "./tauri.ts";
import { EN, JA, type Text } from "./text.ts";

const RETRY_MS = 3000;
/** 再生の終わりが通知されないときにボタンを戻す上限 */
const PREVIEW_MAX_MS = 60_000;

let t: Text = JA;
let snap: ConfigSnapshot | null = null;
let serverErr: { status: number; body: string } | null = null;
let speakers: { id: string; label: string }[] | null = null;
let speakersEngine: string | null = null;
let speakersUnavailable = false;
let mascot: unknown = {};
let mascotErr = "";
let busyPreview = false;
let mascotRunning = false;
let motions: string[] | null = null;
let selectedMotion = "";
let peers: ScreenPeer[] = [];
let viewer: string | null = null;
let perms: Permissions | null = null;
let audioMode: ScreenAudio = "remote";
let micOn = false;
let controlOn = false;
let dimOn = false;
let standbyOn = false;

/** 行ごとの一時的な注記（失敗理由など）。成功すると消える */
const flash: Record<string, string> = {};
const warn = new Set<string>();

let cfgTimer: ReturnType<typeof setTimeout> | undefined;
let spkTimer: ReturnType<typeof setTimeout> | undefined;
let spkGen = 0;

// ── DOM 部品 ──

interface Row {
  note: HTMLElement;
  staticNote: () => string;
  envKey?: () => PanelKey | null;
  server: boolean;
  controls: HTMLElement[];
}
const rows: Record<string, Row> = {};
const updaters: (() => void)[] = [];

function el<K extends keyof HTMLElementTagNameMap>(tag: K, cls = "", text = ""): HTMLElementTagNameMap[K] {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  if (text) e.textContent = text;
  return e;
}

function section(parent: HTMLElement, title: () => string): HTMLElement {
  const h = el("h2");
  const s = el("section");
  updaters.push(() => (h.textContent = title()));
  parent.append(h, s);
  return s;
}

function row(
  parent: HTMLElement,
  id: string,
  label: () => string,
  controls: HTMLElement[],
  opts: { server?: boolean; staticNote?: () => string; envKey?: () => PanelKey | null } = {},
): void {
  const r = el("div", "row");
  const line = el("div", "line");
  const lab = el("span");
  const ctl = el("div", "ctl");
  ctl.append(...controls);
  line.append(lab, ctl);
  const note = el("div", "note");
  r.append(line, note);
  parent.append(r);
  rows[id] = {
    note,
    staticNote: opts.staticNote ?? (() => ""),
    envKey: opts.envKey,
    server: opts.server ?? false,
    controls,
  };
  updaters.push(() => {
    lab.textContent = label();
    for (const c of controls) {
      if (c instanceof HTMLInputElement || c instanceof HTMLSelectElement) c.setAttribute("aria-label", label());
    }
  });
}

function select(onChange: (v: string) => void) {
  const s = el("select");
  s.addEventListener("change", () => onChange(s.value));
  return s;
}

function fillSelect(s: HTMLSelectElement, options: { value: string; label: string }[], value: string) {
  const sig = JSON.stringify(options);
  if (s.dataset.sig !== sig) {
    s.replaceChildren(...options.map((o) => Object.assign(el("option"), { value: o.value, textContent: o.label })));
    s.dataset.sig = sig;
  }
  s.value = value;
}

function checkbox(onChange: (v: boolean) => void) {
  const c = el("input");
  c.type = "checkbox";
  c.addEventListener("change", () => onChange(c.checked));
  return c;
}

function range(min: number, max: number, step: number, onInput: (v: number) => void, onCommit: (v: number) => void) {
  const r = el("input");
  r.type = "range";
  r.min = String(min);
  r.max = String(max);
  r.step = String(step);
  r.addEventListener("input", () => onInput(Number(r.value)));
  r.addEventListener("change", () => onCommit(Number(r.value)));
  return r;
}

// ── 通信 ──

function failText(e: unknown, key: string): string {
  return errorMessage(asServerError(e), e, key, t);
}

function cfgValue<K extends ConfigKey>(key: K) {
  return snap?.values[key];
}

async function loadConfig(): Promise<void> {
  clearTimeout(cfgTimer);
  try {
    snap = await serverJson<ConfigSnapshot>("GET", "/v1/config");
    serverErr = null;
  } catch (e) {
    serverErr = asServerError(e) ?? { status: -1, body: String(e) };
  }
  if (serverErr?.status === 0) {
    cfgTimer = setTimeout(() => void loadConfig().then(render), RETRY_MS);
  } else if (serverErr === null && (speakers === null || speakersEngine !== String(snap?.values.ttsEngine))) {
    void loadSpeakers();
  }
}

async function loadSpeakers(): Promise<void> {
  clearTimeout(spkTimer);
  const gen = ++spkGen;
  const engine = String(cfgValue("ttsEngine"));
  try {
    const r = await serverJson<{ speakers: { id: string; label: string }[] }>("GET", "/v1/speakers");
    if (gen !== spkGen) return;
    speakers = r.speakers;
    speakersEngine = engine;
    delete flash.voice;
    speakersUnavailable = false;
  } catch (e) {
    if (gen !== spkGen) return;
    speakers = null;
    speakersUnavailable = true;
    const err = asServerError(e);
    if (err && err.status !== 503 && err.status !== 0) flash.voice = failText(e, "speakers");
    spkTimer = setTimeout(() => void loadSpeakers(), RETRY_MS);
  }
  render();
}

async function loadMascot(): Promise<void> {
  try {
    mascot = await mascotSettingsGet();
    mascotErr = "";
  } catch (e) {
    mascotErr = t.settingsUnreadable(String(e));
  }
}

async function loadMascotState(): Promise<void> {
  try {
    ({ running: mascotRunning, motions } = await mascotState());
  } catch {
    mascotRunning = false;
    motions = null;
  }
}

// 窓にフォーカスが残ったままでも、マスコットの起動・一覧の書き出しに追従する。
// 変わっていないときは描き直さない（操作中の入力を壊さないため）。
function watchMascotState(): void {
  setTimeout(async () => {
    if (!document.hidden) {
      const before = JSON.stringify([mascotRunning, motions]);
      await loadMascotState();
      if (JSON.stringify([mascotRunning, motions]) !== before) render();
    }
    watchMascotState();
  }, RETRY_MS);
}

async function loadMascotVersion(): Promise<void> {
  ui.mascotVer.textContent = (await mascotVersion().catch(() => null)) ?? "—";
}

// 見つかった新しい版。読めなければ出さない。
let updates: UpdateInfo = { agent: null, mascot: null, auto: true };

async function loadUpdateInfo(): Promise<void> {
  updates = await updateInfo().catch(() => updates);
}

async function loadPeers(): Promise<void> {
  peers = await screenPeers().catch(() => peers);
  viewer = await screenViewer().catch(() => viewer);
}

async function revokePeer(fingerprint: string): Promise<void> {
  try {
    await screenRevoke(fingerprint);
    delete flash.screenPeers;
    warn.delete("screenPeers");
  } catch (e) {
    flash.screenPeers = String(e);
    warn.add("screenPeers");
  }
  await loadPeers();
  render();
}

async function loadAudioMode(): Promise<void> {
  audioMode = await screenAudio().catch(() => audioMode);
}

async function setAudioMode(mode: ScreenAudio): Promise<void> {
  try {
    await screenAudioSet(mode);
    delete flash.screenAudio;
    warn.delete("screenAudio");
  } catch (e) {
    flash.screenAudio = String(e);
    warn.add("screenAudio");
  }
  await Promise.all([loadAudioMode(), loadPerms()]);
  render();
}

async function loadMic(): Promise<void> {
  micOn = await screenMic().catch(() => micOn);
}

async function setMic(enabled: boolean): Promise<void> {
  try {
    await screenMicSet(enabled);
    delete flash.screenMic;
    warn.delete("screenMic");
  } catch (e) {
    flash.screenMic = String(e);
    warn.add("screenMic");
  }
  await loadMic();
  render();
}

async function loadStandby(): Promise<void> {
  standbyOn = await screenStandby().catch(() => standbyOn);
}

async function setStandby(enabled: boolean): Promise<void> {
  try {
    await screenStandbySet(enabled);
    delete flash.screenStandby;
    warn.delete("screenStandby");
  } catch (e) {
    flash.screenStandby = String(e);
    warn.add("screenStandby");
  }
  await Promise.all([loadStandby(), loadPerms()]);
  render();
}

async function loadDim(): Promise<void> {
  dimOn = await screenDim().catch(() => dimOn);
}

async function setDim(enabled: boolean): Promise<void> {
  try {
    await screenDimSet(enabled);
    delete flash.screenDim;
    warn.delete("screenDim");
  } catch (e) {
    flash.screenDim = String(e);
    warn.add("screenDim");
  }
  await loadDim();
  render();
}

async function loadControl(): Promise<void> {
  controlOn = await screenControl().catch(() => controlOn);
}

async function setControl(enabled: boolean): Promise<void> {
  try {
    await screenControlSet(enabled);
    delete flash.screenControl;
    warn.delete("screenControl");
  } catch (e) {
    flash.screenControl = String(e);
    warn.add("screenControl");
  }
  await Promise.all([loadControl(), loadPerms()]);
  render();
}

async function loadPerms(): Promise<void> {
  perms = await permissions().catch(() => null);
}

async function reloadAll(): Promise<void> {
  await Promise.all([
    loadConfig(),
    loadMascot(),
    loadMascotState(),
    loadMascotVersion(),
    loadUpdateInfo(),
    loadPeers(),
    loadPerms(),
    loadAudioMode(),
    loadMic(),
    loadControl(),
    loadDim(),
    loadStandby(),
  ]);
  render();
}

async function patch(key: PanelKey, value: unknown, rowId: string): Promise<boolean> {
  try {
    const r = await serverJson<Pick<ConfigSnapshot, "values" | "origins">>("PATCH", "/v1/config", { [key]: value });
    if (snap) {
      snap.values = r.values;
      snap.origins = r.origins;
    }
    delete flash[rowId];
    render();
    return true;
  } catch (e) {
    flash[rowId] = failText(e, key);
    warn.add(rowId);
    await loadConfig();
    render();
    return false;
  }
}

async function setMascot(key: MascotKey, value: unknown, rowId: string): Promise<boolean> {
  try {
    await mascotSettingsSet(key.split("."), value);
    delete flash[rowId];
    await loadMascot();
    render();
    return true;
  } catch (e) {
    flash[rowId] = String(e);
    warn.add(rowId);
    await loadMascot();
    render();
    return false;
  }
}

// ── 画面 ──

const ui: Record<string, HTMLInputElement | HTMLSelectElement | HTMLButtonElement | HTMLElement> = {};

function build(): void {
  const app = document.getElementById("app")!;
  const tabs = [
    { id: "general", label: () => t.tabGeneral },
    { id: "screen", label: () => t.tabScreen },
  ].map((d) => {
    const tab = el("button");
    tab.id = `tab-${d.id}`;
    tab.setAttribute("role", "tab");
    tab.setAttribute("aria-controls", `panel-${d.id}`);
    const panel = el("div");
    panel.id = `panel-${d.id}`;
    panel.setAttribute("role", "tabpanel");
    panel.setAttribute("aria-labelledby", tab.id);
    updaters.push(() => (tab.textContent = d.label()));
    return { tab, panel };
  });
  const show = (i: number) =>
    tabs.forEach((x, j) => {
      x.tab.setAttribute("aria-selected", String(i === j));
      x.tab.tabIndex = i === j ? 0 : -1;
      x.panel.hidden = i !== j;
    });
  tabs.forEach((x, i) => x.tab.addEventListener("click", () => show(i)));
  show(0);
  const tablist = el("div");
  tablist.setAttribute("role", "tablist");
  updaters.push(() => tablist.setAttribute("aria-label", t.title));
  tablist.addEventListener("keydown", (e) => {
    const step = e.key === "ArrowRight" ? 1 : e.key === "ArrowLeft" ? -1 : 0;
    if (!step) return;
    const cur = tabs.findIndex((x) => x.tab === document.activeElement);
    if (cur < 0) return;
    const next = (cur + step + tabs.length) % tabs.length;
    show(next);
    tabs[next].tab.focus();
    e.preventDefault();
  });
  tablist.append(...tabs.map((x) => x.tab));
  app.append(tablist, ...tabs.map((x) => x.panel));
  const general = tabs[0].panel;
  const screen = tabs[1].panel;

  // キャラクター
  let s = section(general, () => t.sectionCharacter);
  const vrmBtn = el("button");
  const vrmName = el("span");
  ui.vrmBtn = vrmBtn;
  ui.vrmName = vrmName;
  updaters.push(() => (vrmBtn.textContent = t.chooseVrm));
  vrmBtn.addEventListener("click", async () => {
    delete flash.vrm;
    try {
      const name = await pickVrm();
      if (name === null) return;
      await loadMascot();
      flash.vrm = t.appliesFromNextLaunch;
      warn.delete("vrm");
    } catch (e) {
      flash.vrm = String(e) === "not_vrm" ? t.notVrm : t.copyFailed(String(e));
      warn.add("vrm");
    }
    render();
  });
  row(s, "vrm", () => "VRM", [vrmName, vrmBtn]);

  const size = range(0.5, 2, 0.1, (v) => (sizeVal.textContent = v.toFixed(1)), (v) =>
    void setMascot("character.scale", Math.round(v * 10) / 10, "size"),
  );
  const sizeVal = el("span", "val");
  ui.size = size;
  ui.sizeVal = sizeVal;
  row(s, "size", () => t.characterSize, [size, sizeVal]);

  const resetWin = el("button", "danger-outline");
  ui.resetWin = resetWin;
  updaters.push(() => (resetWin.textContent = t.resetWindow));
  resetWin.addEventListener("click", () => void resetWindow());
  row(s, "resetWin", () => "", [resetWin]);

  // オーディオ
  s = section(general, () => t.sectionAudio);
  const engine = select((v) => void onEngine(v));
  ui.engine = engine;
  row(s, "engine", () => t.ttsEngine, [engine], { server: true, envKey: () => "ttsEngine" });

  const voice = select((v) => {
    const key = engineKeys(String(cfgValue("ttsEngine"))).voice;
    void patch(key, v, "voice");
  });
  ui.voice = voice;
  row(s, "voice", () => t.voiceStyle, [voice], {
    server: true,
    envKey: () => engineKeys(String(cfgValue("ttsEngine"))).voice,
    staticNote: () => (speakersUnavailable ? t.speakerListUnavailable : ""),
  });

  const vol = range(0, 1, 0.1, (v) => (volVal.textContent = `${Math.round(v * 100)}%`), (v) =>
    void setMascot("audio.volume", Math.round(v * 10) / 10, "volume"),
  );
  const volVal = el("span", "val");
  ui.vol = vol;
  ui.volVal = volVal;
  row(s, "volume", () => t.volume, [vol, volVal]);

  const speed = range(0.5, 2, 0.1, (v) => (speedVal.textContent = v.toFixed(1)), (v) =>
    void patch("ttsSpeedScale", Math.round(v * 10) / 10, "speed"),
  );
  const speedVal = el("span", "val");
  ui.speed = speed;
  ui.speedVal = speedVal;
  row(s, "speed", () => t.speakingSpeed, [speed, speedVal], {
    server: true,
    envKey: () => "ttsSpeedScale",
    staticNote: () => t.appliesFromNextSentence,
  });

  const test = el("button");
  ui.test = test;
  updaters.push(() => (test.textContent = t.playTestVoice));
  test.addEventListener("click", () => void playTest());
  row(s, "test", () => "", [test], { server: true });

  // モーション
  s = section(general, () => t.sectionMotion);
  const flags: [string, MascotKey, () => string][] = [
    ["idle", "character.idleMotion", () => t.idleMotion],
    ["gaze", "character.cursorGaze", () => t.cursorGaze],
    ["blink", "character.blink", () => t.blink],
  ];
  for (const [id, key, label] of flags) {
    const c = checkbox((v) => void setMascot(key, v, id));
    ui[id] = c;
    row(s, id, label, [c]);
  }
  const fps = select((v) => void setMascot("display.frameRate", Number(v), "fps"));
  ui.fps = fps;
  row(s, "fps", () => t.frameRate, [fps], { staticNote: () => t.frameRateNote });

  const motion = select((v) => (selectedMotion = v));
  const play = el("button");
  ui.motion = motion;
  ui.play = play;
  updaters.push(() => (play.textContent = t.playMotion));
  play.addEventListener("click", () => void playMotion());
  row(s, "motion", () => t.previewMotion, [motion, play], { staticNote: () => t.previewNote });

  // AI要約
  s = section(general, () => t.sectionAiSummary);
  const sum = checkbox((v) => void patch("aiSummaryEnabled", v, "sum"));
  ui.sum = sum;
  row(s, "sum", () => t.summarizeLongMessages, [sum], {
    server: true,
    envKey: () => "aiSummaryEnabled",
    staticNote: () => t.summarizeNote,
  });
  const sumEng = select((v) => void patch("aiSummaryBackend", v, "sumEng"));
  ui.sumEng = sumEng;
  row(s, "sumEng", () => t.summaryEngine, [sumEng], {
    server: true,
    envKey: () => "aiSummaryBackend",
    staticNote: () => t.summaryEngineNote,
  });

  // 感情判定
  s = section(general, () => t.sectionEmotion);
  const emo = select((v) => void patch("emotionClassifier", v, "emo"));
  ui.emo = emo;
  row(s, "emo", () => t.emotionEngine, [emo], {
    server: true,
    envKey: () => "emotionClassifier",
    staticNote: () => t.emotionEngineNote,
  });

  // ショートカット
  s = section(general, () => t.sectionShortcuts);
  hotKeyRow(s, "mute", "audio.muteHotKey", "ui.hideHotKey", () => t.hotKeyMute, () => t.hotKeyHide);
  hotKeyRow(s, "hide", "ui.hideHotKey", "audio.muteHotKey", () => t.hotKeyHide, () => t.hotKeyMute);

  // 画面共有タブ
  s = section(screen, () => t.sectionPermissions);
  const panes: [string, PermissionPane, () => string, () => string][] = [
    ["permScreen", "screenCapture", () => t.permScreenLabel, () => t.permScreenNote],
    ["permAx", "accessibility", () => t.permAxLabel, () => t.permAxNote],
    ["permAudio", "audioCapture", () => t.permAudioLabel, () => t.permAudioNote],
  ];
  for (const [id, pane, label, note] of panes) {
    const state = el("span", "perm-state");
    const open = el("button");
    const denied = () => perms?.[pane] === false;
    updaters.push(() => {
      const ok = perms?.[pane];
      state.textContent = ok == null ? "—" : ok ? t.permAllowed : t.permNotAllowed;
      state.classList.toggle("warn", denied());
    });
    updaters.push(() => (open.textContent = t.openSystemSettings));
    open.addEventListener("click", () => {
      delete flash[id];
      warn.delete(id);
      void openPrivacyPane(pane)
        .catch((e) => {
          flash[id] = String(e);
          warn.add(id);
        })
        .then(render);
    });
    row(s, id, label, [state, open], { staticNote: () => (denied() ? note() : "") });
  }

  s = section(screen, () => t.sectionConnection);
  const standbyCheck = checkbox((v) => void setStandby(v));
  ui.screenStandby = standbyCheck;
  row(s, "screenStandby", () => t.screenStandbyLabel, [standbyCheck], { staticNote: () => t.screenStandbyNote });

  s = section(screen, () => t.sectionAudio);
  const audioSelect = select((v) => void setAudioMode(v as ScreenAudio));
  ui.screenAudio = audioSelect;
  row(s, "screenAudio", () => t.screenAudioLabel, [audioSelect], { staticNote: () => t.screenAudioNote });

  const micCheck = checkbox((v) => void setMic(v));
  ui.screenMic = micCheck;
  row(s, "screenMic", () => t.screenMicLabel, [micCheck], { staticNote: () => t.screenMicNote });

  // BlackHole が無いと、マイクは送られても行き先が無い
  const blackholeState = el("span", "perm-state");
  const blackholeOpen = el("button");
  updaters.push(() => {
    const missing = perms?.blackhole === false;
    blackholeState.textContent = perms == null ? "—" : missing ? t.blackholeMissing : t.blackholeFound;
    blackholeState.classList.toggle("warn", missing);
    blackholeOpen.textContent = t.blackholeGet;
    blackholeOpen.hidden = !missing;
  });
  blackholeOpen.addEventListener("click", () => {
    delete flash.screenMicDevice;
    warn.delete("screenMicDevice");
    void openBlackholePage()
      .catch((e) => {
        flash.screenMicDevice = String(e);
        warn.add("screenMicDevice");
      })
      .then(render);
  });
  row(s, "screenMicDevice", () => t.blackholeLabel, [blackholeState, blackholeOpen]);

  // 操作
  s = section(screen, () => t.sectionControl);
  const controlCheck = checkbox((v) => void setControl(v));
  ui.screenControl = controlCheck;
  const controlOpen = el("button");
  const controlNeedsPermission = () => controlOn && perms?.accessibility === false;
  updaters.push(() => {
    controlOpen.textContent = t.openSystemSettings;
    controlOpen.hidden = !controlNeedsPermission();
  });
  controlOpen.addEventListener("click", () => {
    delete flash.screenControl;
    warn.delete("screenControl");
    void openPrivacyPane("accessibility")
      .catch((e) => {
        flash.screenControl = String(e);
        warn.add("screenControl");
      })
      .then(render);
  });
  row(s, "screenControl", () => t.screenControlLabel, [controlCheck, controlOpen], {
    staticNote: () => t.screenControlNote + (controlNeedsPermission() ? ` ${t.screenControlNeedsPermission}` : ""),
  });
  const dimCheck = checkbox((v) => void setDim(v));
  ui.screenDim = dimCheck;
  row(s, "screenDim", () => t.screenDimLabel, [dimCheck], { staticNote: () => t.screenDimNote });

  s = section(screen, () => t.sectionPeers);
  const peerList = el("div", "peers");
  ui.peers = peerList;
  s.append(peerList);
  row(s, "screenPeers", () => "", [], { staticNote: () => t.screenPeersNote });

  // リセット
  s = section(general, () => t.sectionReset);
  const reset = el("button", "danger");
  ui.reset = reset;
  updaters.push(() => (reset.textContent = t.resetAll));
  reset.addEventListener("click", () => void resetAll());
  row(s, "reset", () => "", [reset], { staticNote: () => t.resetAllNote });

  // について。節は常に出る。マスコットの行は .app が見つからなければ「—」。
  s = section(general, () => t.sectionAbout);
  const version = el("span", "val");
  row(s, "aboutVersion", () => t.aboutVersion, [version], {
    staticNote: () => (updates.agent ? t.aboutNewVersion(updates.agent) : ""),
  });
  const mascotVer = el("span", "val");
  ui.mascotVer = mascotVer;
  row(s, "aboutMascot", () => t.aboutMascot, [mascotVer], {
    staticNote: () => (updates.mascot ? t.aboutNewVersion(updates.mascot) : ""),
  });
  const autoCheck = checkbox((on) => {
    updates.auto = on;
    void updateSetAuto(on).then(
      () => {
        delete flash["aboutAutoCheck"];
        render();
      },
      async (e) => {
        flash["aboutAutoCheck"] = String(e);
        warn.add("aboutAutoCheck");
        await loadUpdateInfo();
        render();
      },
    );
  });
  ui.autoCheck = autoCheck;
  row(s, "aboutAutoCheck", () => t.autoCheckUpdates, [autoCheck], { staticNote: () => t.autoCheckUpdatesNote });
  // 全文は長いので、ふだんは畳んでおく
  const license = el("details", "row");
  const summary = el("summary");
  updaters.push(() => (summary.textContent = t.aboutLicense));
  const notice = el("pre", "notice");
  license.append(summary, notice);
  s.append(license);
  about()
    .then((a) => {
      version.textContent = a.version;
      notice.textContent = a.notice;
    })
    .catch(() => {});
}

function hotKeyRow(
  parent: HTMLElement,
  id: string,
  key: MascotKey,
  otherKey: MascotKey,
  label: () => string,
  otherLabel: () => string,
): void {
  const mods = el("span", "mods");
  const boxes: Record<"ctrl" | "opt" | "shift" | "cmd", HTMLInputElement> = {
    ctrl: checkbox(commit),
    opt: checkbox(commit),
    shift: checkbox(commit),
    cmd: checkbox(commit),
  };
  const symbols = { ctrl: "⌃", opt: "⌥", shift: "⇧", cmd: "⌘" } as const;
  for (const m of ["ctrl", "opt", "shift", "cmd"] as const) {
    const l = el("label");
    l.append(boxes[m], symbols[m]);
    mods.append(l);
  }
  const keySel = select(commit);
  fillSelect(
    keySel,
    HOTKEY_KEYS.map((k) => ({ value: k, label: k.toUpperCase() })),
    "a",
  );
  function read(): HotKey {
    return {
      ctrl: boxes.ctrl.checked,
      opt: boxes.opt.checked,
      shift: boxes.shift.checked,
      cmd: boxes.cmd.checked,
      key: keySel.value,
    };
  }
  function commit(): void {
    const h = read();
    const verdict = checkHotKey(h, mascotGet(mascot, otherKey));
    if (verdict === "needsModifier") {
      flash[id] = t.hotKeyNeedsModifier;
      warn.add(id);
      render();
    } else if (verdict === "clash") {
      flash[id] = t.hotKeyClashRejected(otherLabel());
      warn.add(id);
      render();
    } else {
      void setMascot(key, formatHotKey(h), id);
    }
  }
  row(parent, id, label, [mods, keySel]);
  // 書かなかった入力は、保存済みの値へ戻さず選んだまま注記を見せる
  updaters.push(() => {
    if (flash[id]) return;
    const h = parseHotKey(mascotGet(mascot, key));
    for (const m of ["ctrl", "opt", "shift", "cmd"] as const) boxes[m].checked = h?.[m] ?? false;
    keySel.value = h?.key ?? "a";
  });
}

function render(): void {
  for (const u of updaters) u();
  const down = serverErr !== null;
  const origins = snap?.origins;

  // 値
  const v = snap?.values;
  fillSelect(
    ui.engine as HTMLSelectElement,
    [
      { value: "voicevox", label: "AivisSpeech" },
      { value: "openai", label: "Kokoro" },
    ],
    String(v?.ttsEngine ?? "voicevox"),
  );
  const cur = v ? String(v[engineKeys(String(v.ttsEngine)).voice]) : "";
  const list = (speakers ?? []).map((s) => ({ value: s.id, label: s.label }));
  if (!list.some((o) => o.value === cur)) list.unshift({ value: cur, label: cur || t.panelEmpty });
  fillSelect(ui.voice as HTMLSelectElement, list, cur);

  setRange(ui.speed as HTMLInputElement, ui.speedVal, v?.ttsSpeedScale ?? 1, (x) => x.toFixed(1));
  const volume = mascotGet(mascot, "audio.volume");
  setRange(ui.vol as HTMLInputElement, ui.volVal, volume, (x) => `${Math.round(x * 100)}%`);

  fillSelect(
    ui.screenAudio as HTMLSelectElement,
    [
      { value: "off", label: t.screenAudioOff },
      { value: "remote", label: t.screenAudioRemote },
      { value: "both", label: t.screenAudioBoth },
    ],
    audioMode,
  );
  (ui.screenMic as HTMLInputElement).checked = micOn;
  (ui.screenStandby as HTMLInputElement).checked = standbyOn;
  (ui.screenControl as HTMLInputElement).checked = controlOn;
  (ui.screenDim as HTMLInputElement).checked = dimOn;
  (ui.autoCheck as HTMLInputElement).checked = updates.auto;
  (ui.idle as HTMLInputElement).checked = mascotGet(mascot, "character.idleMotion");
  (ui.gaze as HTMLInputElement).checked = mascotGet(mascot, "character.cursorGaze");
  (ui.blink as HTMLInputElement).checked = mascotGet(mascot, "character.blink");
  fillSelect(
    ui.fps as HTMLSelectElement,
    [30, 60].map((n) => ({ value: String(n), label: `${n} fps` })),
    String(mascotGet(mascot, "display.frameRate") === 60 ? 60 : 30),
  );
  (ui.sum as HTMLInputElement).checked = v?.aiSummaryEnabled ?? true;
  fillSelect(
    ui.sumEng as HTMLSelectElement,
    [
      { value: "fm", label: "fm" },
      { value: "claude", label: t.summaryClaude },
    ],
    String(v?.aiSummaryBackend ?? "fm"),
  );
  fillSelect(
    ui.emo as HTMLSelectElement,
    [
      { value: "ollaya", label: "Ollaya(laya)" },
      { value: "fm", label: "fm" },
      { value: "dictionary", label: t.emotionDictionary },
    ],
    String(v?.emotionClassifier ?? "ollaya"),
  );

  setRange(ui.size as HTMLInputElement, ui.sizeVal, mascotGet(mascot, "character.scale"), (x) => x.toFixed(1));

  const preview = motionPreviewState({
    running: mascotRunning,
    idleMotion: mascotGet(mascot, "character.idleMotion"),
    motions,
  });
  const motionList = (motions ?? []).map((m) => ({ value: m, label: m }));
  if (!motionList.some((o) => o.value === selectedMotion)) selectedMotion = motionList[0]?.value ?? "";
  fillSelect(ui.motion as HTMLSelectElement, motionList, selectedMotion);

  const vrm = mascotGet(mascot, "character.vrm");
  ui.vrmName.textContent = vrm || t.bundledModelNote;

  renderPeers();

  // 無効化と注記
  for (const [id, r] of Object.entries(rows)) {
    const env = r.envKey?.() ?? null;
    const envText = env ? envNote(env, origins, t) : null;
    let disabled = false;
    if (r.server && down) disabled = true;
    if (envText) disabled = true;
    if (id === "voice" && speakersUnavailable) disabled = true;
    if (id === "test" && busyPreview) disabled = true;
    if (id === "resetWin" && !mascotRunning) disabled = true;
    if (id === "motion" && preview !== "ready") disabled = true;
    for (const c of r.controls) setDisabled(c, disabled);

    let text = flash[id] ?? "";
    if (!text && r.server && down) text = serverErrText();
    if (!text && envText) text = envText;
    if (!text && id === "vrm") text = mascotErr;
    if (!text && id === "resetWin" && !mascotRunning) text = t.mascotNotRunning;
    if (!text && id === "motion") text = previewText(preview) || r.staticNote();
    if (!text) text = r.staticNote();
    r.note.textContent = text;
    r.note.classList.toggle("warn", warn.has(id) && !!flash[id]);
  }
}

/** 許可済み端末の一覧。変わっていないときは描き直さない */
function renderPeers(): void {
  const list = ui.peers;
  const sig = JSON.stringify([peers, viewer]);
  if (list.dataset.sig === sig) return;
  list.dataset.sig = sig;
  if (peers.length === 0) {
    list.replaceChildren(el("div", "note", t.screenPeersEmpty));
    return;
  }
  list.replaceChildren(
    ...peers.map((p) => {
      const revoke = el("button", "danger-outline", t.screenRevoke);
      revoke.addEventListener("click", () => void revokePeer(p.fingerprint));
      const ctl = el("div", "ctl");
      if (p.fingerprint === viewer) ctl.append(el("span", "note", t.screenPeerConnected));
      ctl.append(revoke);
      const line = el("div", "line");
      line.append(el("span", "", screenPeerLine(p)), ctl);
      const r = el("div", "row");
      r.append(line);
      return r;
    }),
  );
}

function previewText(state: ReturnType<typeof motionPreviewState>): string {
  switch (state) {
    case "notRunning":
      return t.mascotNotRunning;
    case "idleOff":
      return t.previewIdleOff;
    case "loading":
      return t.previewLoading;
    case "empty":
      return t.previewEmpty;
    default:
      return "";
  }
}

function serverErrText(): string {
  return errorMessage(serverErr, null, "config", t);
}

function setRange(input: HTMLInputElement, label: HTMLElement, value: number, fmt: (x: number) => string) {
  // 操作中の値を読み直しで巻き戻さない
  if (document.activeElement !== input) input.value = String(value);
  label.textContent = fmt(Number(input.value));
}

function setDisabled(c: HTMLElement, disabled: boolean) {
  if (c instanceof HTMLInputElement || c instanceof HTMLSelectElement || c instanceof HTMLButtonElement) {
    c.disabled = disabled;
  } else {
    c.querySelectorAll("input,select").forEach((x) => ((x as HTMLInputElement).disabled = disabled));
  }
}

// ── 操作 ──

async function onEngine(value: string): Promise<void> {
  if (!(await patch("ttsEngine", value, "engine"))) return;
  speakers = null;
  speakersUnavailable = true;
  delete flash.voice;
  render();
  void loadSpeakers();
}

async function playTest(): Promise<void> {
  if (busyPreview) return;
  busyPreview = true;
  delete flash.test;
  warn.delete("test");
  render();
  try {
    // ミュートはメニューやショートカットからも書き換わるので、窓にフォーカスがあったままでも古くなる
    await loadMascot();
    if (mascotGet(mascot, "audio.mute")) {
      flash.test = t.mutedNoSound;
      return;
    }
    const buf = await serverRequest("POST", "/v1/tts/preview", {});
    const url = URL.createObjectURL(new Blob([buf], { type: "audio/wav" }));
    try {
      const audio = new Audio(url);
      audio.volume = Math.min(1, Math.max(0, mascotGet(mascot, "audio.volume")));
      const done = new Promise<void>((resolve) => {
        for (const ev of ["ended", "error", "pause"]) audio.addEventListener(ev, () => resolve());
        setTimeout(resolve, PREVIEW_MAX_MS);
      });
      await audio.play();
      await done;
      audio.pause();
    } finally {
      URL.revokeObjectURL(url);
    }
  } catch (e) {
    flash.test = failText(e, "preview");
    warn.add("test");
  } finally {
    busyPreview = false;
    render();
  }
}

/** 依頼の失敗。起動していなかったときは状態を読み直して注記に反映する */
async function request(kind: "resetWindow" | "playMotion", rowId: string, id?: string): Promise<boolean> {
  delete flash[rowId];
  warn.delete(rowId);
  try {
    await mascotRequest(kind, id);
    return true;
  } catch (e) {
    if (String(e) === "not_running") await loadMascotState();
    else {
      flash[rowId] = String(e);
      warn.add(rowId);
    }
    return false;
  } finally {
    render();
  }
}

async function resetWindow(): Promise<void> {
  if (await request("resetWindow", "resetWin")) await loadMascot();
  render();
}

async function playMotion(): Promise<void> {
  if (selectedMotion) await request("playMotion", "motion", selectedMotion);
}

// マスコット側 → server の順に、途中で失敗しても残りを進める
async function resetAll(): Promise<void> {
  if (!(await confirmDialog(t.confirmResetTitle, t.confirmResetMessage, t.confirmResetOk, t.confirmResetCancel))) {
    return;
  }
  // 行ごとの注記が残ると、ショートカットの行が保存値を読み直さない
  for (const k of Object.keys(flash)) delete flash[k];
  warn.clear();
  const failures: string[] = [];
  let removed = 0;
  try {
    const r = await mascotReset();
    removed = r.removed;
    if (r.error !== null) failures.push(t.resetMascotFailed(r.error));
  } catch (e) {
    failures.push(t.resetMascotFailed(String(e)));
  }
  const coreError = await resetServer();
  if (coreError !== null) failures.push(coreError);
  flash.reset = [t.resetDone(removed), ...failures].join(" / ");
  if (failures.length > 0) warn.add("reset");
  await reloadAll();
}

/** 戻せなかったときの理由。全部戻せたら null */
async function resetServer(): Promise<string | null> {
  if (!snap) return t.resetCoreDefaultsUnavailable;
  for (const key of SERVER_RESET_KEYS) {
    if (snap.origins[key] === "env") continue;
    try {
      await serverJson("PATCH", "/v1/config", { [key]: snap.defaults[key] });
    } catch (e) {
      if (asServerError(e)?.status === 409) continue;
      return t.resetKeyFailed(key, failText(e, key));
    }
  }
  return null;
}

async function main(): Promise<void> {
  try {
    t = (await lang()) === "en" ? EN : JA;
  } catch {
    t = JA;
  }
  document.documentElement.lang = t === EN ? "en" : "ja";
  document.title = t.title;
  build();
  render();
  await reloadAll();
  window.addEventListener("focus", () => void reloadAll());
  watchMascotState();
}

void main();
