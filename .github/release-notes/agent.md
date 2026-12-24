ChatterAgent is a macOS menu bar app that starts and stops chatter-agent-server and provides a settings panel. The server is bundled; it starts when you open the app.

## Requirements

- A Mac with Apple Silicon (arm64 build)
- Claude Code with the chatter-agent plugin 0.3.0 or later (see the [README](https://github.com/schwarz9791/chatter-agent#readme))
- [AivisSpeech](https://aivis-project.com/) for the voice. Installing it is enough; the server starts it when needed

## Open the app

Open `ChatterAgent.dmg` and drag `ChatterAgent.app` to Applications. The app is not notarized, so Gatekeeper blocks it after download. Do one of the following:

- Run `xattr -dr com.apple.quarantine /Applications/ChatterAgent.app`
- Open it once, then go to System Settings → Privacy & Security and click "Open Anyway". Click "Open Anyway" again in the dialog that follows, then authenticate with Touch ID or an administrator password

## Updates

Choose "Check for Updates…" in the menu to update ChatterAgent and the macOS mascot. The app also asks GitHub for new versions at startup and periodically; you can turn this off in About in the settings window. A version from before updates existed has to be replaced by hand once.

## Notes

- The Claude Code plugin runs the CLI bundled in ChatterAgent. Open ChatterAgent once after installing or updating it; until then the plugin stays silent, and what Claude Code said in the meantime is read after you open the app.
- "Share Screen…" shows your Mac's screen as a window floating in the XR headset and needs macOS 14 or later. The rest of the app works on older versions. If the macOS firewall is on, it asks you to allow incoming connections the first time a headset connects.
- You can also start sharing from the palm menu in the headset by picking an app or an entire display on your Mac (you can't share a display and a window at the same time; starting one ends the other). Turn on "Stay connected to the device when not sharing" under "Screen Sharing" in the settings window, and turn ChatterAgent on in System Settings → Privacy & Security → Screen & System Audio Recording. The permission takes effect after you quit and reopen ChatterAgent.
- When a window is shared, resizing it in the headset resizes the window on your Mac and moves it to the top-left of its screen. It goes back to its original size and position when sharing stops, the headset disconnects, or you quit ChatterAgent (but not if ChatterAgent crashes). This needs "Device Control and Data Access" permission for ChatterAgent; without it, the window keeps its size on the Mac.
- Screen sharing can send the headset's microphone to a meeting app on your Mac (macOS 14.2 or later). Install [BlackHole](https://github.com/ExistentialAudio/BlackHole) yourself (it is not bundled) and restart your Mac, then turn on "Forward the device's microphone to the host" under "Screen Sharing" in the settings window, and choose BlackHole as the microphone in the meeting app. The microphone is sent only while the meeting app is using BlackHole.
- Screen sharing can send the sound playing on your Mac to the headset (macOS 14.2 or later). Choose "Sound played on the host" under "Screen Sharing" in the settings window: don't send it, play it on the headset only (the default; the Mac is silent while the headset is connected, but plays the sound if it disconnects), or play it on both. The headset plays it even when the Mac is muted, at the headset's volume, so muting the Mac is the safe choice. The first time, macOS asks for System Audio Recording permission; if you turn it off, turn ChatterAgent on in System Settings → Privacy & Security → Screen & System Audio Recording → System Audio Recording Only.
- When the server is exposed to the LAN, macOS asks for Local Network access for ChatterAgent. Allow it, then choose "Restart Server" in the menu. Headsets can't find a server that was started before you allowed it. If you chose "Don't Allow", turn ChatterAgent on in System Settings → Privacy & Security → Local Network, then restart the server.
- The macOS mascot is a separate download from the `mascot-v*` releases on the [Releases page](https://github.com/schwarz9791/chatter-agent/releases). Put `ChatterMascot.app` in `/Applications`. Without it, ChatterAgent shows a warning and plays the voice on the Mac through the CLI player. When you use a headset, turn on "Mute" in the menu (and choose "Hide Mascot" if the macOS mascot is showing). Only one client can be connected at a time; otherwise the Mac and the headset take sentences from each other, and the headset skips some.
