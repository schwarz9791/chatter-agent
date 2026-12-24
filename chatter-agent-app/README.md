# chatter-agent-app

**English** | [日本語](./README-ja.md)

ChatterAgent (Tauri). A menu bar app that starts and stops the server and hosts the settings panel.

For the overall picture (how it works, current state, setup), see the [root README](../README.md).

## Building

**Run every command from the repository root.**

### Prerequisites

- **Node 24.11 or later** — same as the build prerequisites in the [root README](../README.md)
- **Bun** (pinned in `mise.toml`) — to build ChatterAgent (it compiles the core into one executable and bundles it)
- **Rust** (pinned in `chatter-agent-app/mise.toml`) — to build ChatterAgent

### ChatterAgent (macOS)

```bash
(cd core && npm install)
cd chatter-agent-app
npm install
npm run build      # compiles the core with Bun → build/ChatterAgent.app
```

The menu bar app that starts and stops the server and hosts the settings panel. The server and player are bundled in the app. How to use it is under "Running" → "Server".

## Running

**Run every command from the repository root.**

### Server

On macOS, opening **ChatterAgent** (a menu bar app) starts the server (from the Releases page, or `chatter-agent-app/build/ChatterAgent.app` built as in "Building"). It starts
its bundled server with the same environment a login shell gives you, and can also stop and restart it. Its settings panel (menu → "Settings…")
edits the server settings and the mascot settings (model, size, volume, motion, and so on). Right-clicking the mascot, or reopening ChatterAgent from Finder, brings the settings window to the front too.

You can also start it by hand from a terminal. Only one server can run at a time, so first choose "Quit" in ChatterAgent's menu
(ChatterAgent shows a server running outside it as such and leaves it alone).

```bash
/Applications/ChatterAgent.app/Contents/MacOS/chatter-agent server
```

"Show Mascot / Hide Mascot" and "Mute" in the menu also switch which client is connected. While the
mascot is shown, the macOS app plays the speech; while it is hidden, the CLI player plays the voice
only; when it is hidden and muted, nothing is connected (connecting both would play everything twice,
so ChatterAgent runs only one of them). The macOS app is looked up as `ChatterMascot.app` in
`/Applications`, then `~/Applications`, then `chatter-mascot/Build`. Shortcuts work too (by default
⌃⌥M toggles mute and ⌃⌥H shows or hides the mascot; only ChatterAgent registers them). Details are in
[`docs/agent.md`](../docs/agent.md).

### Screen sharing (XR)

"Share Screen…" in the menu shows your Mac's screen or one of its windows floating in the space around you in XR (macOS 14 or later). When a new device
connects, the Mac asks for permission and the device shows a confirmation code; allow it if the codes match. You can revoke
allowed devices under "Screen Sharing" in the settings window. The screen is encrypted with TLS and sent only to allowed devices. Turn on "Stay connected to the device when not sharing" under "Screen Sharing" in the settings window to keep the device connected even when no screen is shared (off by default). While it is on, you can also start sharing from the palm menu on the device by picking an app or an entire display on the Mac (this needs Screen Recording permission, which takes effect after you reopen ChatterAgent). You can't share a display and a window at the same time: starting one ends the other. With Screen Recording permission, a shared window also shows its context menus, pop-ups, and input method candidate windows (only the parts inside the window). While sharing a window, a panel that opens with a hotkey, such as Raycast or Spotlight, appears on the device as a temporary screen in front of you for as long as it is open (this needs Screen Recording and "Device Control and Data Access" permissions). When sharing a window, resizing the shared screen on the device resizes the Mac window to match and moves it to the top-left of the screen (a Retina screen if there is one and the window fits, so that text looks sharp), and the window returns to its original size and position when sharing stops (this needs "Device Control and Data Access" permission; without it, resizing the window on the Mac is followed without reconnecting).
If the macOS firewall is on, it asks you to allow incoming connections on the first connection.

The sound playing on your Mac can be sent to the device too (macOS 14.2 or later). Under "Screen Sharing" in the settings window, "Sound played on the host" lets you choose not to send it, to play it on the device only (the default), or to play it on both. With "play on the device only", the Mac is silent while the device is connected, but plays the sound if the device disconnects. The device plays it even when your Mac is muted, at the device's volume, so muting the Mac is the safe choice.
The first time it is sent, macOS asks for System Audio Recording permission.

The device's microphone can also be used by a meeting app on your Mac (Zoom, Meet, and so on; macOS 14.2 or later). Install [BlackHole](https://github.com/ExistentialAudio/BlackHole) yourself (`brew install blackhole-2ch`, or the installer on its page); ChatterAgent does not bundle it. Restart your Mac after installing it. Turn on "Forward the device's microphone to the host" under "Screen Sharing" in the settings window, then choose BlackHole as the microphone in the meeting app. The device sends its microphone only while it is connected and a meeting app is using BlackHole.

You can also control the Mac from the device (macOS 15.2 or later). Pointing at, pinching, or scrolling the shared screen on the device acts as the Mac's mouse, and typing on a physical keyboard connected to the device acts as the Mac's keyboard (the keys go to the frontmost app on the Mac). It is off by default. Turn on "Control the host from the device" under "Screen Sharing" in the settings window, and allow "Device Control and Data Access". Input from the device is discarded until it is allowed. On the XREAL Aura, the system takes the key where ⌘ sits, so the left ⌥ on the device's keyboard acts as the Mac's ⌘ (type ⌥ with the right ⌥). If the Mac goes to sleep, streaming and control stop; when you use it away from the Mac, keep it awake with something like Caffeine.

You can also turn the Mac's displays completely black while a device is connected (off by default). Turn on "Darken the host's screen while a device is connected" under "Screen Sharing" in the settings window; it can also be switched from the device's settings panel. The device still sees the screen as usual, and the Mac's keyboard and mouse keep working. The displays return to normal when the device disconnects or ChatterAgent quits.

### Updates

ChatterAgent asks GitHub for new releases at launch and every 6 hours (you can turn this off under "About Chatter Agent" in the settings window).
When one is found the menu item becomes "Update Available…"; choosing it downloads, verifies the signature, swaps the apps in, and restarts
(the mascot in `/Applications` or `~/Applications` is replaced too). "Check for Updates…" still works with the switch off.
Local builds (`0.0.0-dev`) are not updated.

## Development

**Run every command from the repository root.**

```bash
cd chatter-agent-app/src-tauri
cargo fmt --check && cargo clippy --all-targets -- -D warnings && cargo test
cd .. && npm run build:web && npm test   # settings window (tsc + vite build, node --test)
npm run build            # → ChatterAgent.app
```
