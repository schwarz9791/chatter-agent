import { describe, expect, it } from "vitest";
import type * as os from "os";
import { tailscaleUrl } from "./tailscale";

function nic(address: string, opts: { family?: "IPv4" | "IPv6"; internal?: boolean } = {}): os.NetworkInterfaceInfo {
  return { address, family: opts.family ?? "IPv4", internal: opts.internal ?? false } as os.NetworkInterfaceInfo;
}

describe("tailscaleUrl", () => {
  it("ワイルドカード bind で 100.64.0.0/10 の IPv4 があれば返す", () => {
    expect(tailscaleUrl("0.0.0.0", 8570, { utun0: [nic("100.101.102.103")] })).toBe("ws://100.101.102.103:8570");
    expect(tailscaleUrl("::", 8570, { utun0: [nic("100.101.102.103")] })).toBe("ws://100.101.102.103:8570");
  });

  it("範囲の境界", () => {
    const at = (ip: string) => tailscaleUrl("0.0.0.0", 1, { a: [nic(ip)] });
    expect(at("100.63.255.255")).toBeNull();
    expect(at("100.64.0.0")).toBe("ws://100.64.0.0:1");
    expect(at("100.127.255.255")).toBe("ws://100.127.255.255:1");
    expect(at("100.128.0.0")).toBeNull();
  });

  it("複数あれば最初の1つ", () => {
    const ifs = { a: [nic("192.168.0.2")], b: [nic("100.70.0.1")], c: [nic("100.80.0.1")] };
    expect(tailscaleUrl("0.0.0.0", 8570, ifs)).toBe("ws://100.70.0.1:8570");
  });

  it("ワイルドカードでない bind では返さない", () => {
    const ifs = { utun0: [nic("100.101.102.103")] };
    expect(tailscaleUrl("127.0.0.1", 8570, ifs)).toBeNull();
    expect(tailscaleUrl("192.168.0.2", 8570, ifs)).toBeNull();
  });

  it("IPv6 と internal は対象外", () => {
    const ifs = {
      utun0: [nic("fd7a:115c:a1e0::1", { family: "IPv6" })],
      lo: [nic("100.100.0.1", { internal: true })],
    };
    expect(tailscaleUrl("0.0.0.0", 8570, ifs)).toBeNull();
    expect(tailscaleUrl("0.0.0.0", 8570, {})).toBeNull();
  });
});
