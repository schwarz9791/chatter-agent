// 設定パネルの文言。
// `Text` に足したら JA / EN の両方を直さないとコンパイルが通らない。

export type Text = {
  title: string;
  coreUnreachable: string;
  unsupportedHost: string;
  panelEmpty: string;

  sectionCharacter: string;
  chooseVrm: string;
  bundledModelNote: string;
  appliesFromNextLaunch: string;
  characterSize: string;
  resetWindow: string;
  mascotNotRunning: string;
  notVrm: string;
  copyFailed(reason: string): string;

  sectionAudio: string;
  ttsEngine: string;
  voiceStyle: string;
  volume: string;
  speakingSpeed: string;
  playTestVoice: string;
  speakerListUnavailable: string;
  appliesFromNextSentence: string;
  mutedNoSound: string;
  envOverridden(envName: string): string;

  sectionMotion: string;
  idleMotion: string;
  cursorGaze: string;
  blink: string;
  frameRate: string;
  frameRateNote: string;
  previewMotion: string;
  playMotion: string;
  previewIdleOff: string;
  previewLoading: string;
  previewEmpty: string;
  previewNote: string;

  sectionAiSummary: string;
  summarizeLongMessages: string;
  summarizeNote: string;
  summaryEngine: string;
  summaryEngineNote: string;
  summaryClaude: string;

  sectionEmotion: string;
  emotionEngine: string;
  emotionEngineNote: string;
  emotionDictionary: string;

  sectionShortcuts: string;
  hotKeyMute: string;
  hotKeyHide: string;
  hotKeyNeedsModifier: string;
  hotKeyClashRejected(label: string): string;

  tabGeneral: string;
  tabScreen: string;
  sectionPermissions: string;
  sectionPeers: string;
  permScreenLabel: string;
  permAxLabel: string;
  permAllowed: string;
  permNotAllowed: string;
  openSystemSettings: string;
  permScreenNote: string;
  permAxNote: string;
  permAudioLabel: string;
  permAudioNote: string;
  sectionConnection: string;
  screenStandbyLabel: string;
  screenStandbyNote: string;
  screenAudioLabel: string;
  screenAudioOff: string;
  screenAudioRemote: string;
  screenAudioBoth: string;
  screenAudioNote: string;
  screenMicLabel: string;
  screenMicNote: string;
  sectionControl: string;
  screenControlLabel: string;
  screenControlNote: string;
  screenControlNeedsPermission: string;
  screenDimLabel: string;
  screenDimNote: string;
  blackholeLabel: string;
  blackholeFound: string;
  blackholeMissing: string;
  blackholeGet: string;
  screenPeersEmpty: string;
  screenPeersNote: string;
  screenPeerConnected: string;
  screenRevoke: string;

  sectionReset: string;
  resetAll: string;
  resetAllNote: string;
  confirmResetTitle: string;
  confirmResetMessage: string;
  confirmResetOk: string;
  confirmResetCancel: string;
  resetDone(removedModels: number): string;
  resetMascotFailed(reason: string): string;
  resetCoreDefaultsUnavailable: string;
  resetKeyFailed(key: string, reason: string): string;

  sectionAbout: string;
  aboutVersion: string;
  aboutMascot: string;
  aboutLicense: string;
  aboutNewVersion(version: string): string;
  autoCheckUpdates: string;
  autoCheckUpdatesNote: string;

  settingsUnreadable(reason: string): string;

  errorResponseUnreadable(reason: string): string;
  errorHttp(status: number): string;
  errorEnvOverride(key: string): string;
  errorReadonlyKey(key: string): string;
  errorInvalidValue(key: string): string;
  errorEngineUnreachable: string;
  errorSynthesisUnavailable: string;
  errorTtsDisabled: string;
  errorConfigUnreadable: string;
  errorConfigUnwritable: string;
  errorTooManyRequests: string;

  pairingTitle: string;
  pairingGuide: string;
  pairingRemaining(time: string): string;
  pairingPaired: string;
  pairingExpired: string;
  pairingLocked: string;
  pairingReissue: string;
  pairingNotLan: string;
  errorUnknown(error: string, key: string): string;
};

export const JA: Text = {
  title: "Chatter Agent 設定",
  coreUnreachable: "サーバーに繋がりません",
  unsupportedHost: "host が LAN の特定アドレスのため設定できません",
  panelEmpty: "（取得できません）",

  sectionCharacter: "キャラクター",
  chooseVrm: "VRM モデルを選ぶ…",
  bundledModelNote: "同梱のモデルを使っています",
  appliesFromNextLaunch: "次回の起動から反映されます",
  characterSize: "大きさ",
  resetWindow: "位置と大きさをリセット",
  mascotNotRunning: "Chatter Mascot が起動していません",
  notVrm: "VRM ファイル（.vrm）を選んでください",
  copyFailed: (reason) => `コピーできませんでした: ${reason}`,

  sectionAudio: "オーディオ",
  ttsEngine: "合成エンジン",
  voiceStyle: "音声スタイル",
  volume: "音量",
  speakingSpeed: "話す速さ",
  playTestVoice: "テスト音声を再生",
  speakerListUnavailable: "話者の一覧を取得できませんでした",
  appliesFromNextSentence: "次に喋る文から変わります",
  mutedNoSound: "ミュート中なので鳴りません",
  envOverridden: (envName) => `環境変数（${envName}）で固定されています`,

  sectionMotion: "モーション",
  idleMotion: "待機モーション",
  cursorGaze: "カーソルを目で追う",
  blink: "まばたき",
  frameRate: "フレームレート",
  frameRateNote: "60 fps は CPU 使用率が上がります",
  previewMotion: "モーションを確認",
  playMotion: "再生",
  previewIdleOff: "待機モーションが OFF の間は再生できません",
  previewLoading: "モーションを読み込み中です",
  previewEmpty:
    "モーションがありません。~/.config/chatter-agent/animations/<カテゴリ>/ に .vrma を置いてください",
  previewNote: "感情のモーションを再生中は始まらないことがあります",

  sectionAiSummary: "AI要約",
  summarizeLongMessages: "長いメッセージを要約してから読み上げる",
  summarizeNote: "要約には時間がかかります（間に合わなければ原文を読み上げます）",
  summaryEngine: "要約エンジン",
  summaryEngineNote: "fm は macOS 27 以降で使えます。使えないときは原文を読み上げます",
  summaryClaude: "Claude Haiku",

  sectionEmotion: "感情判定",
  emotionEngine: "感情判定エンジン",
  emotionEngineNote: "fm は macOS 27 以降で使えます。使えないときは辞書式に戻ります",
  emotionDictionary: "辞書式",

  sectionShortcuts: "ショートカット",
  hotKeyMute: "ミュートの切り替え",
  hotKeyHide: "キャラクターの表示切り替え",
  hotKeyNeedsModifier: "修飾キー（⌃ ⌥ ⇧ ⌘）を1つ以上選んでください",
  hotKeyClashRejected: (label) => `「${label}」と同じ組み合わせです`,

  tabGeneral: "一般",
  tabScreen: "画面共有",
  sectionPermissions: "macOS の許可",
  sectionPeers: "許可した端末",
  permScreenLabel: "画面収録とシステムオーディオ録音",
  permAxLabel: "デバイスの制御とデータへのアクセス",
  permAllowed: "許可済み",
  permNotAllowed: "未許可",
  openSystemSettings: "システム設定を開く",
  permScreenNote:
    "システム設定の一覧の「+」で ChatterAgent を足してオンにし、ChatterAgent を開き直してください。開き直してもオンに見えるのに未許可のときは、その行を「−」で外してから足し直してください",
  permAxNote:
    "システム設定の一覧の「+」で ChatterAgent を足し、オンにしてください。オンに見えるのに未許可のときは、その行を「−」で外してから足し直してください",
  permAudioLabel: "システムオーディオ録音のみ",
  permAudioNote:
    "システム設定の「画面収録とシステムオーディオ録音」にある「システムオーディオ録音のみ」の一覧で、ChatterAgent をオンにしてください",
  sectionConnection: "接続",
  screenStandbyLabel: "共有していない間も端末と繋ぐ",
  screenStandbyNote:
    "オンの間は、画面を共有していなくても端末と繋がったままになり、ホストから再生される音とマイクの転送が使えます。初めての端末は、繋いだときに許可を求めます。",
  screenAudioLabel: "ホストから再生される音",
  screenAudioOff: "送らない",
  screenAudioRemote: "端末だけで鳴らす",
  screenAudioBoth: "端末とホストの両方で鳴らす",
  screenAudioNote:
    "「端末だけで鳴らす」では、端末が繋がっている間はホストから音が出ません。切れるとホストで鳴るので、ホストをミュートしておくと確実です",
  screenMicLabel: "端末のマイクをホストに転送",
  screenMicNote:
    "端末のマイクの音を BlackHole へ流します。会議アプリなどが BlackHole を入力に選んでいる間だけ送られます",
  sectionControl: "操作",
  screenControlLabel: "端末からホストを操作",
  screenControlNote:
    "端末で映っている画面を指す・つまむとホストのマウスとして、物理キーボードを打つとホストのキーボードとして入ります。共有している間だけ働き、許可した端末のどれからでも操作できます。",
  screenControlNeedsPermission:
    "操作を入れるには「デバイスの制御とデータへのアクセス」の許可が必要です。許可するまで、端末からの操作は捨てられます。",
  screenDimLabel: "端末の接続時にホストの画面を暗くする",
  screenDimNote:
    "端末が接続している間、ホストのディスプレイを真っ黒にします。端末には普段どおり映り、ホストのキーボードとマウスもそのまま使えます。端末の設定からも切り替えられます。端末が切れる・終了すると元に戻ります。",
  blackholeLabel: "BlackHole",
  blackholeFound: "インストール済み",
  blackholeMissing: "未インストール",
  blackholeGet: "入手ページを開く",
  screenPeersEmpty: "許可している端末はありません",
  screenPeersNote:
    "許可した端末は確認なしで繋がり、共有している画面とホストから再生される音が届きます。端末のマイクもホストに転送でき、「端末からホストを操作」がオンならホストを操作することもできます",
  screenPeerConnected: "接続中",
  screenRevoke: "解除",

  sectionReset: "リセット",
  resetAll: "すべての設定をリセット…",
  resetAllNote: "選んだモデルファイルも削除します。合成エンジンとキャラクターの位置・大きさはそのままです",
  confirmResetTitle: "すべての設定をリセットしますか？",
  confirmResetMessage:
    "音量・モーション・ショートカット・音声スタイル・話す速さ・要約・要約エンジン・感情判定の設定が既定に戻り、選んだ VRM モデルのファイルも削除されます。この操作は取り消せません。",
  confirmResetOk: "リセットする",
  confirmResetCancel: "やめる",
  resetDone: (n) => (n > 0 ? `既定に戻しました（モデル ${n} 件を削除）` : "既定に戻しました"),
  resetMascotFailed: (reason) => `マスコットの設定を戻せませんでした: ${reason}`,
  resetCoreDefaultsUnavailable: "既定値を取れません",
  resetKeyFailed: (key, reason) => `${key} を戻せませんでした（${reason}）`,

  sectionAbout: "Chatter Agent について",
  aboutVersion: "バージョン",
  aboutMascot: "マスコット",
  aboutLicense: "ライセンス",
  aboutNewVersion: (version) => `新しい版 ${version} があります（メニューの「アップデートがあります…」から）`,
  autoCheckUpdates: "アップデートを自動で確認",
  autoCheckUpdatesNote: "起動時と6時間ごとに GitHub へ問い合わせます。切ってもメニューの「アップデートを確認…」は使えます",

  settingsUnreadable: (reason) => `settings.json を読めません（${reason}）`,

  errorResponseUnreadable: (reason) => `応答を読めませんでした: ${reason}`,
  errorHttp: (status) => `エラーが返りました（HTTP ${status}）`,
  errorEnvOverride: (key) => `環境変数で固定されているので変えられません（${key}）`,
  errorReadonlyKey: (key) => `この設定は変更できません（${key}）`,
  errorInvalidValue: (key) => `値が範囲外です（${key}）`,
  errorEngineUnreachable: "音声合成エンジンに繋がりません",
  errorSynthesisUnavailable: "音声を合成できませんでした",
  errorTtsDisabled: "サーバー側で音声が無効になっています（ttsEnabled）",
  errorConfigUnreadable: "config.json を読めないので書き込みませんでした",
  errorConfigUnwritable: "config.json に書けませんでした",
  errorTooManyRequests: "続けて押しすぎです。少し待ってください",

  pairingTitle: "Android とペアリング",
  pairingGuide: "この数字を端末に入力してください（XR: 設定パネル →「ペアリング…」／XR なし: 繋がらないときに開く入力欄）",
  pairingRemaining: (time) => `残り ${time}`,
  pairingPaired: "ペアリングしました",
  pairingExpired: "有効期限が切れました",
  pairingLocked: "入力の失敗が続いたので、この PIN は使えなくなりました",
  pairingReissue: "発行し直す",
  pairingNotLan:
    "サーバーが LAN に公開されていません。config.json の host か環境変数 CHATTER_AGENT_HOST を 0.0.0.0 にして、サーバーを再起動してください",
  errorUnknown: (error, key) => `${error}（${key}）`,
};

export const EN: Text = {
  title: "Chatter Agent Settings",
  coreUnreachable: "Can't reach the server.",
  unsupportedHost: "Can't configure: host is set to a specific LAN address.",
  panelEmpty: "(Unavailable)",

  sectionCharacter: "Character",
  chooseVrm: "Choose VRM Model…",
  bundledModelNote: "Using the bundled model.",
  appliesFromNextLaunch: "Takes effect on next launch.",
  characterSize: "Size",
  resetWindow: "Reset position and size",
  mascotNotRunning: "Chatter Mascot is not running.",
  notVrm: "Choose a VRM file (.vrm).",
  copyFailed: (reason) => `Couldn't copy the file: ${reason}`,

  sectionAudio: "Audio",
  ttsEngine: "Speech engine",
  voiceStyle: "Voice style",
  volume: "Volume",
  speakingSpeed: "Speaking speed",
  playTestVoice: "Play Test Voice",
  speakerListUnavailable: "Couldn't load the voice list.",
  appliesFromNextSentence: "Takes effect from the next sentence.",
  mutedNoSound: "Muted, so nothing will play.",
  envOverridden: (envName) => `Locked by environment variable (${envName}).`,

  sectionMotion: "Motion",
  idleMotion: "Idle motion",
  cursorGaze: "Eyes follow cursor",
  blink: "Blink",
  frameRate: "Frame rate",
  frameRateNote: "60 fps uses more CPU.",
  previewMotion: "Preview motion",
  playMotion: "Play",
  previewIdleOff: "Can't play while Idle motion is off.",
  previewLoading: "Loading motions…",
  previewEmpty: "No motions found. Put .vrma files in ~/.config/chatter-agent/animations/<category>/.",
  previewNote: "May not start while an emotion motion is playing.",

  sectionAiSummary: "AI Summary",
  summarizeLongMessages: "Summarize long messages before reading aloud",
  summarizeNote: "Summarizing takes time. If it isn't ready in time, the original is read.",
  summaryEngine: "Summary engine",
  summaryEngineNote: "fm requires macOS 27 or later. Otherwise the original is read.",
  summaryClaude: "Claude Haiku",

  sectionEmotion: "Emotion",
  emotionEngine: "Emotion engine",
  emotionEngineNote: "fm requires macOS 27 or later. Otherwise falls back to Dictionary.",
  emotionDictionary: "Dictionary",

  sectionShortcuts: "Shortcuts",
  hotKeyMute: "Toggle mute",
  hotKeyHide: "Show/hide character",
  hotKeyNeedsModifier: "Choose at least one modifier (⌃ ⌥ ⇧ ⌘).",
  hotKeyClashRejected: (label) => `Already used by "${label}".`,

  tabGeneral: "General",
  tabScreen: "Screen Sharing",
  sectionPermissions: "macOS permissions",
  sectionPeers: "Allowed devices",
  permScreenLabel: "Screen & System Audio Recording",
  permAxLabel: "Device Control and Data Access",
  permAllowed: "Allowed",
  permNotAllowed: "Not allowed",
  openSystemSettings: "Open System Settings",
  permScreenNote:
    "In the list in System Settings, add ChatterAgent with “+”, turn it on, and reopen ChatterAgent. If it still looks on but shows as not allowed after reopening, remove the row with “−” and add it again.",
  permAxNote:
    "In the list in System Settings, add ChatterAgent with “+” and turn it on. If it looks on but shows as not allowed, remove the row with “−” and add it again.",
  permAudioLabel: "System Audio Recording Only",
  permAudioNote:
    "In System Settings, under “Screen & System Audio Recording”, turn on ChatterAgent in the “System Audio Recording Only” list.",
  sectionConnection: "Connection",
  screenStandbyLabel: "Stay connected to the device when not sharing",
  screenStandbyNote:
    "While on, the device stays connected even when the screen is not shared, so the sound played on the host and the microphone forwarding keep working. A device that has not connected before asks for your permission when it connects.",
  screenAudioLabel: "Sound played on the host",
  screenAudioOff: "Don't send",
  screenAudioRemote: "Play on the device only",
  screenAudioBoth: "Play on the device and the host",
  screenAudioNote:
    "With “Play on the device only”, the host is silent while the device is connected. If it disconnects, the sound plays on the host, so mute the host to be sure.",
  screenMicLabel: "Forward the device's microphone to the host",
  screenMicNote:
    "Plays the device's microphone into BlackHole. It is sent only while an app, such as a meeting app, uses BlackHole as its input.",
  sectionControl: "Control",
  screenControlLabel: "Control the host from the device",
  screenControlNote:
    "Pointing at or pinching the shared screen on the device acts as the host's mouse, and typing on a physical keyboard acts as its keyboard. It works only while the screen is shared, from any device you have allowed.",
  screenControlNeedsPermission:
    "Sending input requires the “Device Control and Data Access” permission. Until it is allowed, input from the device is discarded.",
  screenDimLabel: "Darken the host's screen while a device is connected",
  screenDimNote:
    "While a device is connected, the host's displays turn completely black. The device still sees the screen as usual, and the host's keyboard and mouse keep working. You can also switch this from the device's settings. The displays return to normal when the device disconnects or ChatterAgent quits.",
  blackholeLabel: "BlackHole",
  blackholeFound: "Installed",
  blackholeMissing: "Not installed",
  blackholeGet: "Open the download page",
  screenPeersEmpty: "No devices are allowed",
  screenPeersNote:
    "Allowed devices connect without asking and receive the shared screen and the sound played on the host. They can also forward their microphone to the host and, while “Control the host from the device” is on, control the host.",
  screenPeerConnected: "Connected",
  screenRevoke: "Revoke",

  sectionReset: "Reset",
  resetAll: "Reset All Settings…",
  resetAllNote: "Also deletes the chosen model file. The speech engine and the character's position and size are kept.",
  confirmResetTitle: "Reset all settings?",
  confirmResetMessage:
    "Volume, motion, shortcuts, voice style, speaking speed, summary, summary engine, and emotion engine settings return to their defaults, and the chosen VRM model file is deleted. This can't be undone.",
  confirmResetOk: "Reset",
  confirmResetCancel: "Cancel",
  resetDone: (n) => (n > 0 ? `Restored defaults and deleted ${n} model file(s).` : "Restored defaults."),
  resetMascotFailed: (reason) => `Couldn't reset the mascot settings: ${reason}`,
  resetCoreDefaultsUnavailable: "Couldn't get the defaults.",
  resetKeyFailed: (key, reason) => `Couldn't reset ${key}: ${reason}`,

  sectionAbout: "About Chatter Agent",
  aboutVersion: "Version",
  aboutMascot: "Mascot",
  aboutLicense: "License",
  aboutNewVersion: (version) => `Version ${version} is available (choose "Update Available…" in the menu).`,
  autoCheckUpdates: "Check for updates automatically",
  autoCheckUpdatesNote:
    "Asks GitHub at launch and every 6 hours. \"Check for Updates…\" in the menu still works when this is off.",

  settingsUnreadable: (reason) => `Couldn't read settings.json (${reason}).`,

  errorResponseUnreadable: (reason) => `Couldn't read the response: ${reason}`,
  errorHttp: (status) => `The server returned an error (HTTP ${status}).`,
  errorEnvOverride: (key) => `Can't change: locked by an environment variable (${key}).`,
  errorReadonlyKey: (key) => `This setting can't be changed (${key}).`,
  errorInvalidValue: (key) => `Value out of range (${key}).`,
  errorEngineUnreachable: "Can't reach the speech engine.",
  errorSynthesisUnavailable: "Couldn't synthesize speech.",
  errorTtsDisabled: "Speech is disabled on the server (ttsEnabled).",
  errorConfigUnreadable: "Couldn't read config.json, so nothing was written.",
  errorConfigUnwritable: "Couldn't write to config.json.",
  errorTooManyRequests: "Too many requests. Please wait a moment.",

  pairingTitle: "Pair with Android",
  pairingGuide: 'Enter these digits on the device — in Settings → "Pair…" on XR, or in the box that opens when a device without XR can\'t connect.',
  pairingRemaining: (time) => `${time} left`,
  pairingPaired: "Paired.",
  pairingExpired: "This PIN has expired.",
  pairingLocked: "Too many failed attempts, so this PIN can no longer be used.",
  pairingReissue: "Get a new PIN",
  pairingNotLan:
    "The server isn't exposed to the LAN. Set host in config.json or the CHATTER_AGENT_HOST environment variable to 0.0.0.0, then restart the server.",
  errorUnknown: (error, key) => `${error} (${key})`,
};
