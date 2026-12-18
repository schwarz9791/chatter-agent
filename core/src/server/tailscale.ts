import * as os from "os";

type NetworkInterfaces = NodeJS.Dict<os.NetworkInterfaceInfo[]>;

/** `100.64.0.0/10`（CGNAT。Tailscale が端末へ割り当てる範囲） */
function isCgnatIPv4(address: string): boolean {
  const m = /^(\d{1,3})\.(\d{1,3})\.\d{1,3}\.\d{1,3}$/.exec(address);
  if (!m) return false;
  const a = Number(m[1]);
  const b = Number(m[2]);
  return a === 100 && b >= 64 && b <= 127;
}

/**
 * 端末が外出先から繋ぐための `ws://<Tailscale の IPv4>:<port>` を返す。**純粋関数。**
 *
 * 待ち受けがワイルドカードのときだけ返す。特定の IP やループバックに bind していれば、
 * Tailscale のアドレスには届かない。IPv6 は返さない（`0.0.0.0` は IPv4 でしか待たない）。
 * Tailscale の CLI には頼らない（入っていないことがある）。
 *
 * ponytail: インターフェース名では絞らない（macOS 以外でも同じ関数で動かすため）。
 * Tailscale 以外の CGNAT アドレスを拾う誤検出はあり得るが、端末側は繋げなかっただけで害は無い。
 */
export function tailscaleUrl(host: string, port: number, interfaces: NetworkInterfaces): string | null {
  if (host !== "0.0.0.0" && host !== "::") return null;
  for (const addresses of Object.values(interfaces)) {
    for (const addr of addresses ?? []) {
      if (addr.family === "IPv4" && !addr.internal && isCgnatIPv4(addr.address)) {
        return `ws://${addr.address}:${port}`;
      }
    }
  }
  return null;
}
