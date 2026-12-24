ChatterMascot for macOS, Android and Android XR (aimed at XREAL Aura and similar). The XR build runs on XREAL Aura, but few people have tried it yet. If you try it on any device, please report with the [XREAL Aura test report](https://github.com/schwarz9791/chatter-agent/issues/new?template=xr-test-report.yml) form, even if it didn't work.

## Install (Android)

```sh
adb install ChatterMascot.apk
```

To update, use `adb install -r ChatterMascot.apk`.

If you have an APK you built yourself (signed with a debug key) installed, the signature differs. Remove it first, then pair again:

```sh
adb uninstall tech.sukima.chattermascot
```

On every launch the app shows a toast when a newer version exists (not when installed from Google Play). Updating is still `adb install -r`.

To check the version, look at the end of the settings panel on XR, or the `[Mascot] version:` line in the startup log.

## Install (macOS)

1. Download `ChatterMascot-macOS.dmg` and open it. (`ChatterMascot-macOS.zip` is for updates through ChatterAgent. You don't need to download it.)
2. Drag `ChatterMascot.app` to Applications. ChatterAgent looks there, and in `~/Applications`.
3. The app is ad-hoc signed and not notarized, so Gatekeeper blocks it the first time it opens. Do one of the following:
   - Run `xattr -dr com.apple.quarantine /Applications/ChatterMascot.app`
   - Double-click it (or choose "Show Mascot" in the ChatterAgent menu), then go to System Settings → Privacy & Security and click "Open Anyway". Click "Open Anyway" again in the dialog that follows, then authenticate with Touch ID or an administrator password
4. If the mascot isn't showing, choose "Show Mascot" in the ChatterAgent menu.

To check the version, look at the About section of the ChatterAgent settings window. To update, choose "Check for Updates…" in the ChatterAgent menu.

## Requirements

You need ChatterAgent on a Mac. Get it from the `agent-v*` releases on the [Releases page](https://github.com/schwarz9791/chatter-agent/releases). Setup is in the [README](https://github.com/schwarz9791/chatter-agent#readme).

## Connect (Android / XR)

1. On the Mac, expose the server to the LAN: set `"host": "0.0.0.0"` in `~/.config/chatter-agent/config.json`, then choose "Restart Server" in the ChatterAgent menu. When macOS asks for Local Network access, allow it and choose "Restart Server" once more.
2. Turn on "Mute" in the ChatterAgent menu (and choose "Hide Mascot" if the macOS mascot is showing). Only one client can be connected at a time; otherwise the Mac and the device take sentences from each other, and the device skips some.
3. Put the Mac and the device on the same Wi-Fi.
4. Choose "Pair with Android…" in the ChatterAgent menu to show a 4-digit PIN.
5. Enter the PIN on the device. On XR, open "Connection" in the settings panel and choose "Pair…". Without XR, a dialog asks for the PIN when the app can't reach the server.
6. (XR) To use the device away from home, turn on Tailscale on both the Mac and the device. After the device has connected once on the same Wi-Fi, choose "Tailscale" under "Connect via" in the settings panel. To reach another server, choose "Custom address" and enter its URL with "Enter address…" (`wss://` unless the server is on your own network).
