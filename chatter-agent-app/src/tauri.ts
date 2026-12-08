// Rust 側のコマンドの型付きラッパ。`withGlobalTauri` が注入する invoke を使い、`@tauri-apps/api` は入れない。
// サーバーは WebView から fetch しない（Origin が付いて拒否される）ので、必ず Rust を経由する。

import type { ScreenPeer } from "./model.ts";

declare global {
  interface Window {
    __TAURI__: { core: { invoke(cmd: string, args?: Record<string, unknown>): Promise<unknown> } };
  }
}

/** `server_request` の失敗。`status` が 0 のときは送れなかった（`body` が理由の識別子） */
export interface ServerError {
  status: number;
  body: string;
}

export function asServerError(e: unknown): ServerError | null {
  if (typeof e === "object" && e !== null && "status" in e && "body" in e) {
    const { status, body } = e as { status: unknown; body: unknown };
    if (typeof status === "number" && typeof body === "string") return { status, body };
  }
  return null;
}

function invoke<T>(cmd: string, args?: Record<string, unknown>): Promise<T> {
  return window.__TAURI__.core.invoke(cmd, args) as Promise<T>;
}

function toBuffer(v: unknown): ArrayBuffer {
  if (v instanceof ArrayBuffer) return v;
  throw { status: 0, body: "bad_response" } satisfies ServerError;
}

export type Method = "GET" | "PATCH" | "POST";

export async function serverRequest(method: Method, path: string, body?: unknown): Promise<ArrayBuffer> {
  return toBuffer(await invoke("server_request", { method, path, body }));
}

export async function serverJson<T>(method: Method, path: string, body?: unknown): Promise<T> {
  const buf = await serverRequest(method, path, body);
  try {
    return JSON.parse(new TextDecoder().decode(buf)) as T;
  } catch {
    throw { status: 0, body: "bad_response" } satisfies ServerError;
  }
}

export const mascotSettingsGet = () => invoke<unknown>("mascot_settings_get");
export const mascotSettingsSet = (path: string[], value: unknown) =>
  invoke<void>("mascot_settings_set", { path, value });
export const pickVrm = () => invoke<string | null>("pick_vrm");
export const confirmDialog = (title: string, message: string, ok: string, cancel: string) =>
  invoke<boolean>("confirm", { title, message, ok, cancel });
export const mascotReset = () => invoke<{ removed: number; error: string | null }>("mascot_reset");
export const lang = () => invoke<"ja" | "en">("lang");
export const mascotState = () => invoke<{ running: boolean; motions: string[] | null }>("mascot_state");
export const mascotVersion = () => invoke<string | null>("mascot_version");
export const mascotRequest = (kind: "resetWindow" | "playMotion", id?: string) =>
  invoke<void>("mascot_request", { kind, id });
export const screenPeers = () => invoke<ScreenPeer[]>("screen_peers");
export const screenViewer = () => invoke<string | null>("screen_viewer");
export const screenRevoke = (fingerprint: string) => invoke<void>("screen_revoke", { fingerprint });
export type ScreenAudio = "off" | "remote" | "both";
export const screenAudio = () => invoke<ScreenAudio>("screen_audio");
export const screenAudioSet = (mode: ScreenAudio) => invoke<void>("screen_audio_set", { mode });
export const screenMic = () => invoke<boolean>("screen_mic");
export const screenMicSet = (enabled: boolean) => invoke<void>("screen_mic_set", { enabled });
export const screenStandby = () => invoke<boolean>("screen_standby");
export const screenStandbySet = (enabled: boolean) => invoke<void>("screen_standby_set", { enabled });
export const screenControl = () => invoke<boolean>("screen_control");
export const screenControlSet = (enabled: boolean) => invoke<void>("screen_control_set", { enabled });
export const screenDim = () => invoke<boolean>("screen_dim");
export const screenDimSet = (enabled: boolean) => invoke<void>("screen_dim_set", { enabled });
export const openBlackholePage = () => invoke<void>("open_blackhole_page");
export interface Permissions {
  screenCapture: boolean;
  accessibility: boolean;
  /** 判定できないときは null */
  audioCapture: boolean | null;
  /** マイクの転送先にできる BlackHole が入っているか */
  blackhole: boolean;
}
export type PermissionPane = "screenCapture" | "accessibility" | "audioCapture";
export const permissions = () => invoke<Permissions>("permissions");
export const openPrivacyPane = (pane: PermissionPane) => invoke<void>("open_privacy_pane", { pane });
export const about = () => invoke<{ version: string; notice: string }>("about");
export interface UpdateInfo {
  agent: string | null;
  mascot: string | null;
  auto: boolean;
}
export const updateInfo = () => invoke<UpdateInfo>("update_info");
export const updateSetAuto = (on: boolean) => invoke<void>("update_set_auto", { on });
