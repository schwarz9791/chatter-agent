# 表示側アプリ（Unity + UniVRM）

**Unity + UniVRM で1プロジェクト。** macOS デスクトップ（透過ウィンドウで常駐）と Android XR
グラス（XREAL Aura）の両方をここからビルドする。発話の契約は [`protocol.md`](./protocol.md) が正。
実装で踏んだ罠・なぜその形にしたか・実測値は [`docs/knowledge/`](./knowledge/)（`mascot-unity.md` /
`mascot-desktop.md` / `mascot-settings.md` / `mascot-vrm.md` / `mascot-speech.md` /
`mascot-android-xr.md`）にある。索引は末尾の表。

## 環境

| | |
|---|---|
| Unity | **6**（6000.3.27f2 以上。固定版は `ProjectSettings/ProjectVersion.txt`） |
| レンダーパイプライン | **URP** |
| VRM | [UniVRM](https://github.com/vrm-c/UniVRM) |
| ウィンドウ制御（macOS） | [UniWindowController](https://github.com/kirurobo/UniWindowController) `com.kirurobo.uniwinc`（MIT） |
| JSON | `com.unity.nuget.newtonsoft-json` |
| XR（Android のみ） | `com.unity.xr.androidxr-openxr`（Android XR Extensions for Unity は入れない → [#119](https://github.com/schwarz9791/chatter-agent/issues/119)） |
| グラフィックス API | Metal（macOS）/ Android は **Vulkan 単独**（URP で Android XR を使うときの必須設定） |

### Git LFS

`chatter-mascot/.gitattributes` が `*.vrm` / `*.vrma` / `*.png` などを LFS 追跡にしている。
同梱モデル（`StreamingAssets/vita.vrm`）・待機モーション（`StreamingAssets/idle_loop.vrma`）・
アイコンがこれに当たる（一覧は `git lfs ls-files`）。

★ **`git lfs` 無しで clone すると、これらが LFS のポインタ（小さなテキスト）になる。** そのまま
ビルドすると、探索順の 1〜6 にモデルが無ければ（＝同梱モデルに頼っていれば）**同梱モデルが読めず
Cube だけが出る**（→「モデルとアニメーションの探索順」）。clone 済みなら `git lfs install` のあと
`git lfs pull` で実体を取ってきて、**ビルドし直す**。ビルド済みの `.app` はコピー済みのポインタを
読み続ける（→ [`knowledge/mascot-unity.md`](./knowledge/mascot-unity.md)「Git-LFS 依存は #56 で復活した」）。

### 必要な Unity モジュール

- **Mac Build Support (IL2CPP)** — macOS Standalone のビルドに要る
- **Android Build Support**（OpenJDK / SDK & NDK 込み）— Android ビルドに要る。同梱の SDK / NDK / JDK だけで足り、外部の SDK 設定は要らない

★ **これ以外のプラットフォームを入れないこと。** OpenXR の設定アセットには、Editor に入っている
Build Support の枠がそのまま生える。要らないものを入れておくと、**Unity を回すだけで追跡ファイルが
汚れる**（→ [`docs/knowledge/mascot-android-xr.md`](./knowledge/mascot-android-xr.md)）。

### パッケージの導入

git 参照のパッケージは `Packages/manifest.json` に入れてある（Package Manager の GUI でも同じ）。

```json
"com.kirurobo.uniwinc": "https://github.com/kirurobo/UniWindowController.git#upm",
"com.vrmc.gltf": "https://github.com/vrm-c/UniVRM.git?path=/Packages/UniGLTF#v0.131.2",
"com.vrmc.vrm": "https://github.com/vrm-c/UniVRM.git?path=/Packages/VRM10#v0.131.2"
```

★ **旧版（ネイティブプラグインがあった版）から上げたら `rm -rf chatter-mascot/Assets/Plugins/macOS` で
残った実体を消す。** 残すと Unity が `.meta` を既定（全プラットフォーム）で作り直し、Android ビルドに
macOS のバンドルが混ざって落ちる。

## 構成

```
Assets/StreamingAssets/
  vita.vrm                          同梱モデル（CC0。→ ../NOTICE）
  idle_loop.vrma                    同梱アイドル
  animations/<category>/*.vrma      同梱モーション（自作。CC0。→ 同梱モーションを作り直す）
  widgets/<id>/                     同梱のウィジェット（widget.json と、3D モデルなら model.glb。椅子は自作で CC0。→「ウィジェット」）

motions/                            同梱モーションの生成スクリプト（Blender）

Assets/ChatterMascot/
  Runtime/                          ChatterMascot.Runtime — 描画に依存しない層
    Protocol/   SpeechFrame.cs      フレームのパースと検証
                SpeechEpoch.cs      epoch / audio path の charset
    Playback/   PlaybackQueue.cs    状態機械。何をいつ取り、いつ鳴らし、いつ ack するか
                PlaybackState.cs / PlaybackOptions.cs / PlaybackEvent.cs
    Net/        SpeechClient.cs     WebSocket。繋ぐ・繋ぎ直す・ack を送る
                AudioFetcher.cs     GET /audio/<epoch>-<seq>.wav
                ReleaseCheck.cs     release タグの版の規則と、起動時の新版確認（Play 以外の Android だけ）
    Audio/      WavDecoder.cs       WAV → AudioClip
                AudioClipPlayer.cs  AudioSource で1件ずつ鳴らす
                MuteState.cs        一時ミュートの状態
                MutedSpeechPlayer.cs 「声だけ消す」デコレータ。ack は通常経路のまま出す
    Ui/         UiText.cs           画面の文言の表（言語ごとのサブクラス。→「画面の言語」）
    Settings/   SettingsStore.cs    ~/.config/chatter-agent/mascot/settings.json（読むだけ。書くのは XR だけ）
                SettingsJson.cs / MascotSettings.cs
                MascotRequest.cs    依頼箱の1通（resetWindow / playMotion）のパースと検証
    Vrm/        AssetPath.cs        .vrm / .vrma の探索順（純粋。下の表）
                VrmFraming.cs       画面に収まるカメラ距離（純粋）
    Xr/         XrPlacement.cs      起動時の頭の姿勢 → XR Origin の配置（純粋）
                XrGrabRules.cs      つまみのヒステリシスと、離したときの向き（純粋）
                XrMenuRules.cs      設定パネルの呼び出し口（歯車／手のひらボタン）を出すかの判定、手のひらの 6 つのボタンの輪の配置（手のひらの少し上）・視野の楕円の判定、歯車の位置・当たり判定（純粋）
                WidgetSpec.cs       widget.json の解釈と、定義を探す順（純粋）
                WidgetRules.cs      時計の表示の文字列、モデルの縮尺、頭に乗せる範囲、歩くときに避ける範囲（純粋）
                WalkPath.cs         置いたものを回り込む経路（純粋）
                XrShareRules.cs     共有パネルの一覧（種別 11）の読み取り・ウインドウの表示名・棚の並びと当たり判定（純粋）
    CommandLine.cs                  起動引数（-serverUrl / -vrm / -buildScene が共有）
    FrameRateBudget.cs              フレームレート上限の「戻す先」と「一時的に借りる」
    MascotRunner.cs                 ドライバ。コマンドを実行して結果をイベントで戻す
  Vrm/                              ChatterMascot.Vrm — UniVRM に依存する層（全プラットフォーム）
    VrmStage.cs                     読み込み・フォールバック・Collider・画角合わせ
    VrmAssetLoader.cs               候補を順に読む（UnityWebRequest。自前の期限つき）
    VrmMaterialCheck.cs             シェーダーストリッピングの自己診断
    AssetEnvFactory.cs              Application を触る唯一の場所
  Xr/                               ChatterMascot.Xr — Editor + Android のみ
    XrStage.cs                      XR が起動したときだけ XR Origin を組んで空間固定する（シーンに置かない）
    XrGrab.cs                       手でつまんで置き直す。配置の直後に生やす（シーンに置かない）
    XrSettingsPanel.cs              設定パネルのレンダラ（world-space uGUI）。キーを1つも書かない
    XrSettingsBridge.cs             設定パネルのキーの意味を知る唯一の場所。呼び出し口（歯車／手のひらの 6 つのボタン）も持つ。手のひらのボタンはレイを向けてつまんで押し、指しているボタンの背に灰色の円を出す（歯車も同じ）
    XrWidgets.cs                    ウィジェット（時計・電池・3D モデル）を置く・しまう・レイで拾う
    XrWidgetCards.cs                時計と電池のカード（world-space uGUI）。手のひらの輪の中央の時刻と電池も同じ部品で描く
    XrRoundedSprite.cs              角丸の 9 分割スプライト
    XrSharePanel.cs                 共有するアプリとウインドウを選ぶパネルのレンダラ（world-space uGUI）。ホストとの通信は持たない
    XrPanelPlacement.cs             2 つのパネルが共有する、視線の正面への置き方・追従・レイとの当たり判定
    XrPlaneWires.cs                 着地できる面（上向きの水平面）を矩形で描く（設定パネルから ON/OFF）
    XrCursorView.cs                 指している先のカーソルを描くだけ（位置と見た目は XrGrab がつまみと同じ判定から渡す）
    XrHandTracking.cs               XRHandSubsystem から、手のひらメニューを出すかを決める手のひらの向き・視野の中での位置・指の開き具合だけを読む唯一の場所（つまみ判定には使わない）
    XrCursorGazeSource.cs           aim レイ → 「目で追う」の入力（XrGrab のレイを流用）
  Desktop/                          ChatterMascot.Desktop — Editor + macOS/Windows のみ
    DragHandles.cs                  「Collider を持つものに UniWindowMoveHandle」
    VrmDragHandleBinder.cs          MonoBehaviour にしない
    CursorGazeSource.cs             OS カーソル座標 → 視線（すべてポイントで閉じる）
    WindowGeometry.cs               位置と大きさをポイントで復元・永続化
    DragStateGuard.cs               ドラッグ終了の取りこぼしでクリック透過が死ぬのを救う
    WindowProbe.cs                  座標系の実測（`-windowProbe` のときだけ動く）
    MascotInbox.cs                  依頼箱（mascot/requests/）を0.5秒ごとに読んで実行する
    ContextClickHandles.cs          キャラクターの右クリック → ChatterAgent を開く（`MascotContextClick` と `ChatterAgentLauncher`）
  Editor/
    SceneFixups.cs                  シーンとプロジェクトの修繕・検査
    MacPostBuild.cs                 Info.plist に LSUIElement を書く（Dock に出さない唯一の手段）
    IconSettings.cs                 AppIcon.png と Android の Adaptive 層を Player Settings の Icon に登録する
    BuildScript.cs / VrmProbe.cs
  Tests/Editor/                     EditMode テスト（状態機械が主）
```

依存の向きは `Editor → Desktop → Vrm → Runtime`。`ChatterMascot.Runtime` は描画に依存しない層
として保つ（→ [`mascot-unity.md`](./knowledge/mascot-unity.md)）。`ChatterMascot.Xr` / `ChatterMascot.Desktop`
はそれぞれ Android / macOS・Windows 限定のアセンブリで、Android ビルドでは `ChatterMascot.Desktop`
系のコンポーネントがビルド時に剥がれる（→ [`mascot-android-xr.md`](./knowledge/mascot-android-xr.md)）。

`./scripts/test.sh` の `total=` が現在のテスト件数を示す。

### モデルとアニメーションの探索順

`.vrm` と `.vrma` で同じ形。**最初に読めたものを採る。**

| 順 | 出どころ | `.vrm` | `.vrma` | 対象 |
|---|---|---|---|---|
| 1 | 起動引数 | `-vrm <path>` | `-vrma <path>` | 全 |
| 2 | 環境変数 | `CHATTER_MASCOT_VRM` | `CHATTER_MASCOT_VRMA` | 全 |
| 3 | ChatterAgent の設定パネルで選んだモデル | `models/mascot.vrm`（固定名） | —— | デスクトップのみ |
| 4 | `Application.persistentDataPath/`（手置き） | `models/mascot.vrm` | `animations/idle.vrma` | 全 |
| 5 | `Application.persistentDataPath/synced/`（サーバーから自動取得。[#117](https://github.com/schwarz9791/chatter-agent/issues/117)） | `models/mascot.vrm` | `animations/idle.vrma` | 全 |
| 6 | `${XDG_CONFIG_HOME:-~/.config}/chatter-agent/` | `models/*.vrm` | `animations/*.vrma`（直下のみ） | デスクトップのみ |
| 7 | 同梱（`StreamingAssets/`） | `vita.vrm` | `idle_loop.vrma` | 全 |

5 は手置き（4）の**直後**に置いてある——手置きは常に勝つので、同期したファイルが手置きを
黙って上書きすることが無い。デスクトップは同期を起こさない（サーバーと同じファイルシステムを
直接読んでいるので意味が無い）が、この段自体はプラットフォームを問わず探索順に載っている。

6 は `core/src/core/paths.ts` の `getRuntimeDir` と**同じ規則**（ユーザーから見て「chatter-agent
の設定はここ1箇所」を保つため）。辞書順の先頭を採る。`animations/<category>/*.vrma`
（`idle` / `happy` / `angry` / `sad` / `relaxed` / `surprised` / `walk`。感情モーション・小ネタ・歩行の置き場）
は候補には入らない——探索順は下の「感情モーションと小ネタの素材」を見ること。全部読めないか、
読み込みで例外が出れば Cube が出る（起動中は隠してあり、モデルを採れなかったときだけ出す）。
無地の Cube は「異常事態」の可視のシグナル。

## Player Settings（macOS Standalone）

UniWindowController の Inspector にある「Player Settings を直す」ボタンが見るのと同じ項目。
コードからも同じものを設定してある。

| 項目 | 値 |
|---|---|
| `Fullscreen Mode` | Windowed |
| `Resizable Window` | オン |
| `Default Is Full Screen` | オフ |
| `Allow Fullscreen Switch` | オフ |
| `Default Is Native Resolution` | オフ |
| `Default Screen Width` | 540 |
| `Default Screen Height` | 540 |
| `Mac Retina Support` | オン。★ **切らないこと** —— 表示がぼやけるうえ、`UniWindowMoveHandle` の Retina 座標系の手当てが前提にしている |
| `Run In Background` | オン |
| `Use Mac App Store Validation` | オフ |
| `Mac App Sandbox` | オフ |
| `API Compatibility Level` | .NET Standard 2.1 |
| `Disable Unity Audio` | ビルド時だけオン（コミットされた値はオフ） |

数値を変えたら実測すること:

```bash
defaults delete tech.sukima.chatter-mascot   # 前回終了時の大きさの焼き付きを消す
./scripts/build.sh
open Build/ChatterMascot.app --args -serverUrl ws://127.0.0.1:9
grep RecreateSurface "$HOME/Library/Logs/schwarz9791/Chatter Mascot/Player.log"
```

窓の位置は `~/.config/chatter-agent/mascot/window.json` にポイントで永続化される（**位置だけの権威**。
幅と高さは大きさとして読まない）。大きさは `mascot/settings.json` の `character.scale`（0.5〜2.0、
キーが無ければ 1.0）が権威で、窓の大きさは「既定 540×540pt × scale」。マスコットは値の変化をその場で
窓へ反映し（位置は保つ）、`VrmStage` が `Screen.width/height` の変化を見てフレーミングし直すので、
ウィンドウさえ変えればモデルは勝手に収まる。透過窓は枠なしで、端を掴んでリサイズはできない。
理由と実測は [`mascot-desktop.md`](./knowledge/mascot-desktop.md) / [`mascot-settings.md`](./knowledge/mascot-settings.md)。

### 音の出し方（プラットフォームで違う）

| | 再生の実体 | 無音時にデバイスを手放す方法 |
|---|---|---|
| **macOS** | `AfplaySpeechPlayer`（1発話 = 1プロセスで `afplay`） | プロセスが消えれば OS が解放する |
| **Android / iOS** | `AudioClipPlayer`（Unity 内蔵オーディオ） | `AudioSettings.Mobile.StopAudioOutput()` |

`Disable Unity Audio` は `scripts/build.sh` の `BuildScript.BuildMacOS` が**ビルド時だけ**
切り替え、ビルド後に戻す。プロジェクト設定はプラットフォーム別に持てないため
（コミットされている値は Android 側の要求に合わせたオフ）。理由と実測は
[`mascot-speech.md`](./knowledge/mascot-speech.md)「無音時にオーディオ出力デバイスを掴まない」。

### URP 側

| 項目 | 値 |
|---|---|
| `Supports HDR` | オフ |
| `Allow Post Process Alpha Output` | オン |
| Camera の `Background Type` | Solid Color、alpha 0 |
| Renderer の `Rendering Path` | Forward |
| Renderer の `MToon Outline Render Feature` | 追加する（PC / Mobile とも。Editor の GUI から） |
| Renderer の `Screen Space Ambient Occlusion` | オフ |
| Always Included Shaders | `VRM10/Universal Render Pipeline/MToon10`、`UniGLTF/UniUnlit` |

シーン側にも2つ要る。どちらも透過ではなくクリック透過（Raycast ヒットテスト）のため。

| | |
|---|---|
| `UniWindowController.currentCamera` | 空欄にしない |
| シーンに `EventSystem` | `RaycastAll` が要求する |

`./scripts/run.sh ChatterMascot.EditorTools.SceneFixups.FixAll` が後者を保証する。
**Editor 上では透過しない**（ビルドしないと確認できない。UniWindowController の制限事項）。
なぜ各値がこの形かは [`mascot-desktop.md`](./knowledge/mascot-desktop.md) /
[`mascot-vrm.md`](./knowledge/mascot-vrm.md) を参照。

## 実装の決めごと

判断は `PlaybackQueue` に集めてある（`core/src/player/playbackQueue.ts` と同じ形）。イベントを入れるとコマンドの配列が返る**純粋な関数**で、
副作用（取得・再生・ack）は `MascotRunner` が実行して結果をイベントとして戻す。こうしてあるのは、
完了コールバックが状態機械に再入する（「ループの途中で状態が変わる」）バグをテストで捕まえる
ため——テストは「このイベント列でこのコマンド列が出る」を配列比較で固定できる。契約の危険な
箇所はほぼ全部この中にあるので、触るときは [`protocol.md`](./protocol.md) の「クライアント側の
責務」8項目と突き合わせること。`core/src/player/`（Node の発話 CLI）が**同じ契約の参照実装**
なので、挙動に迷ったらそちらと突き合わせる。

[`protocol.md`](./protocol.md) のクライアント責務6は「同じルートに対して繋ぐクライアントは1台にすること」。
ack は累積で、サーバーは `seq <= N` をキューから物理削除する（誰が受け取ったかは見ない）ので、
速いクライアントの ack が遅いクライアントのまだ喋っていない entry を消す。`ProjectSettings.asset`
の `forceSingleInstance: 1` を立ててあるが、**これで防げるのは同じ `.app` の二重起動だけ**——
`npm run start:player` や Android 版との併走は防げない。完全な排他は参照実装と同じ
`player.lock`（`core/src/core/paths.ts` の `getPlayerLockDir`）を Unity 側からも取ることになるが、ランタイムルートの発見が要るうえ Android XR
にはサーバーと共有するファイルシステムが無いので、今は立てていない。

ChatterAgent から起動したときは、マスコットと `chatter-agent-player` のどちらか一方だけを動かす順序を
ChatterAgent が守る（→ [`agent.md`](./agent.md)）。誰も繋がない間に溜まった発話は、起動引数
`-speechBacklogMaxAgeMs <ms>` で飛ばす。起動時点で既にこれより古かった発話を音を出さずに ack し、
起動後に積まれた発話には効かない。

WebSocket クライアントには `ClientWebSocket` を選んだ。`Origin` を送らないのでサーバーの
`allowedOrigins`（既定 `[]` = Origin 付きは全拒否）の設定が要らず（Origin が付くのは WebView から
張ったとき。→ [`protocol.md`](./protocol.md) の表）、追加依存も無いまま
macOS と Android を同じコードで通せる。引き換えは ping watchdog が同等品を作れないこと。

### 画面の言語

XR の設定パネルの文言は端末の言語に従う。日本語なら日本語、それ以外は英語。
言語を手で選ぶ設定は無い。文言は `Runtime/Ui/UiText.cs` の言語ごとのサブクラス（`UiText.Ja.cs` /
`UiText.En.cs`）が持ち、言語を足すときはサブクラスを1つ足して `UiText.For` に分岐を足す。
端末の言語（`Application.systemLanguage`）を読むのは `XrSettingsBridge` だけで、`ChatterMascot.Runtime` は言語を引数で受け取る——英語の並びも
EditMode テストで固定するため。ログと XR の同期結果の通知は言語で切り替えない。

### 感情モーションと小ネタの素材

`animations/<category>/*.vrma` の探索は「ファイル1本」ではなく「ルートディレクトリ」単位。
各ルート × 7カテゴリ（`idle`/`happy`/`angry`/`sad`/`relaxed`/`surprised`/`walk`）を走査し、任意名を
辞書順で全部拾う。

| 順 | 出どころ | 対象 |
|---|---|---|
| 1 | `persistentDataPath/animations/`（手置き） | 全 |
| 2 | `persistentDataPath/synced/animations/`（サーバーから自動取得。[#117](https://github.com/schwarz9791/chatter-agent/issues/117)） | 全 |
| 3 | `${XDG_CONFIG_HOME:-~/.config}/chatter-agent/animations/` | デスクトップのみ |

同梱のモーションはこの走査に載らない。固定の一覧 `AssetPath.BundledMotions` から読み、
**上の3つのルートに1本も無いカテゴリだけ**を埋める（`AnimationManifest.Build` の `bundled` 引数）。
一覧が固定なのは、Android が APK の中のディレクトリを列挙できないため。カテゴリ単位で埋めるのは、
自分で置いたクリップが同梱のものに薄められないようにするため。

VRoid Studio の AnimationClip を `.vrma` にしたものは再配布できないので同梱せず、
`~/.config/chatter-agent/animations/<category>/` にだけ置く。同梱しているのは別物の自作で、
作り方は下の「同梱モーションを作り直す」。VRoid 由来の抽出と変換の道具は、抽出そのものが
グレーゾーンなので、このリポジトリには置かず private の `vroid-motion-exporter` に切り出してある。

起動時に `animations/<category>/*.vrma` を全部プリロードして寝かせておき、文の emotion で
1本ワンショット再生してから 0.5 秒のクロスフェードで待機へ戻す。発火は cc-mascot と同じく
**文ごと**で、再生中の感情モーションには割り込まない代わりにクールダウンで連発を抑える
（`CooldownSeconds` 既定1秒がカテゴリを問わない最短間隔、`SameCategoryCooldownSeconds` 既定
15秒が同じカテゴリの間隔）。`neutral` と `kind: prompt` は感情モーションを出さない。待機の
小ネタ（`idle/`）は発話が止まってから 30〜60 秒の乱数間隔で発火する。

歩行（`walk/`）だけは XR で使い、**止めるまでループする**（→ [`knowledge/mascot-vrm.md`](./knowledge/mascot-vrm.md)）。
発火は平面に置き直した後の徘徊だけで、macOS では使わない（→ 下「Android / XR」）。

### 同梱モーションを作り直す

同梱の7本（`StreamingAssets/animations/<category>/`）は Blender で組んだ自作で、CC0。
道具は `chatter-mascot/motions/`（`vrmalib.py` が共通部品、カテゴリごとに1本のスクリプト）。

- **要るもの**: Blender（5.2 LTS で確認）と VRM Add-on for Blender（4.7 で確認）
- **作り直し**: `cd chatter-mascot/motions && ./build.sh`（カテゴリを指定すれば一部だけ。Blender の場所は
  `BLENDER=/path/to/blender ./build.sh [category...]`）。出力は
  `StreamingAssets/animations/<category>/`、確認用のプレビューは `motions/out/`（git 管理外）
- **一覧の同期**: 本数やファイル名を変えたら `AssetPath.BundledMotions` も揃える
  （フォルダとの不一致は `BundledMotionsTests` が落とす。一覧に無いファイルは CI の「Bundled motions are listed」でも落ちる）
- **他のモデルで見る**: `on_model.py` が別の VRM にモーションを当てて描画する。再取り込みした
  アクションはフレーム 1 から始まるので、指定するフレームは +1 する。`inspect_vrma.py` は `.vrma` の要約
- **アプリで見る**: `-motionProbe <category>`（→ [`knowledge/mascot-vrm.md`](./knowledge/mascot-vrm.md)）
  と、ChatterAgent の設定パネルの「モーションを確認」
- **作り直したらアプリもビルドし直す。** ビルド済みの `.app` は自分の `StreamingAssets` の
  コピーを読み続ける

踏んだこと（手の位置のモデル差・補間の行き過ぎ・歩行の滑りなど）は
[`knowledge/mascot-motion-authoring.md`](./knowledge/mascot-motion-authoring.md)。

## 動かす

**Unity CLI（`unity` コマンド）が要る。** `scripts/test.sh` / `build.sh` / `run.sh` /
`build-android.sh` はどれも内部で `unity` を呼ぶ
（→ [`knowledge/mascot-unity.md`](./knowledge/mascot-unity.md)「★ Unity CLI」）。

```bash
cd core && npm run start:server            # 合成エンジンはサーバーが起こす

cd chatter-mascot
./scripts/test.sh                          # EditMode テスト
./scripts/build.sh                         # 本番シーン → Build/ChatterMascot.app
./scripts/build.sh Assets/Scenes/TransparencyProbe.unity Build/TransparencyProbe.app
./scripts/run.sh <Editor のメソッド>        # シーンの修繕など
```

どのスクリプトも Editor を閉じてから実行する（Unity はプロジェクトを排他ロックする）。
環境の診断には `unity doctor` が使える。

シーンの `MascotRunner` に接続先（既定 `ws://127.0.0.1:8570`）を入れて Play。クライアント側に
合成エンジンは要らない——音声は同じ authority から HTTP で取る。

踏みやすいところ（詳細は [`protocol.md`](./protocol.md)「クライアント側の責務」）:

- 数十秒の無音は正常。`final` はメッセージが閉じる瞬間に届き、`AskUserQuestion` の直前では数十秒に達する
- `503` を「失敗」に数えない。数えると、エンジンを起動し忘れているだけで、溜まっていた発話が全部 ack されて消える
- `seq` の飛びは欠落。埋める手段は無いのでそのまま進む
- `epoch` が変わったら覚えていることを全部捨てる（重複排除の記憶、取得中の item、溜めている ack）

### macOS: 描画と再生だけ

**マスコット（Chatter Mascot）は描画と再生だけ。** 設定パネル・メニューバー・グローバルショートカット・
「について」は持たない。Dock にも出ない（`LSUIElement`）ので、単体で起動したマスコットには終了の UI が無い
——終わらせるのは ChatterAgent の「マスコットを隠す」と「終了」（→ [`agent.md`](./agent.md)）。

**キャラクターを右クリック**すると、マスコットが `/usr/bin/open` で ChatterAgent を開き、
設定窓が前面に出る（ChatterAgent が起動したマスコットは起動引数 `-chatterAgentApp` のパス、単体起動は `open -b tech.sukima.chatter-agent`）（ChatterAgent が起動していなければ起動するだけ。macOS 限定）。
設定・ショートカット（ミュートと表示切替）・大きさ・位置のリセット・モーションの確認はすべて
ChatterAgent の設定パネルで行う。やり取りの仕組み（依頼箱・`motions.json`）は [`agent.md`](./agent.md)
「マスコットとのやり取り」。

マスコットの側は次の2つだけを受け持つ。

- **`mascot/settings.json` を読む**（1秒ごとに `mtime` + `size` を見て反映する。**書かない**。書き手は ChatterAgent だけ）。
  ショートカットのキー（`audio.muteHotKey` / `ui.hideHotKey`）は ChatterAgent が書くが、マスコットは使わず、
  警告も出さずに読み飛ばす
- **依頼箱 `mascot/requests/` を読んで実行する**（デスクトップのみ。0.5秒ごとに名前順に「読む → 消す → 実行」。
  起動時に残っていた依頼は実行せずに捨てる）。`resetWindow` は依頼の直前に設定を読み直してから既定の大きさ・
  位置（`window.json` を消す）へ戻し、`playMotion` は指定のモーションを1本再生する。
  起動時に `mascot/motions.json`（再生できるモーションの一覧）を消し、読み込みが終わったら書く

設定は `~/.config/chatter-agent/mascot/settings.json`（`window.json` と同じディレクトリ）。

```json
{
  "version": 1,
  "audio": { "mute": false, "muteHotKey": "ctrl+opt+m", "volume": 1.0 },
  "ui": { "hideHotKey": "ctrl+opt+h" },
  "character": { "idleMotion": true, "cursorGaze": true, "blink": true, "vrm": "", "walk": true, "scale": 1.0 },
  "display": { "frameRate": 30 },
  "connection": { "mode": "lan", "serverUrl": "", "token": "", "customToken": "", "tailscaleUrl": "", "assetSync": "auto" },
  "xr": { "height": 25, "distance": 0.6, "azimuth": 20, "feetBelowEye": 0.2, "normalDimming": 0, "showPlanes": false, "planeOffset": -1.0, "handControl": true, "screenScale": 1.0 }
}
```

`connection.assetSync` は `"auto"`（既定）か `"off"`。**デスクトップでは値を持っていても何もしない**
——サーバーと同じファイルシステムを直接読んでいるので同期の意味が無い。効くのは Android / XR
だけ（→ 下の「Android / XR」の「モデルとモーションを入れる」）。

`character.walk`（既定 `true`）も**デスクトップでは何もしない**——歩くのは Android XR だけ。
XR の設定パネルの「歩く」からその場で切り替えられる（→ 下の「設定パネル」）。

`character.scale` はデスクトップの大きさ（0.5〜2.0、刻み 0.1、既定 1.0）。Android は読まない。

`xr.height` は Android XR でのキャラクターの大きさ（cm。既定 `25`）。15cm〜読み込んだモデルの
実寸を**等比で6段**に刻み、途中の段は5cm単位に丸める（実寸を超える値は実寸へ寄る）。
`xr.scale`（倍率）しか持たない古いファイルは、モデルを読み込んで実寸が分かった時点で cm へ
換算し、一番近い段を `height` として書き直す（`scale` は消える）。

`xr.normalDimming` は、Mac の画面の板を見ている間に部屋の光を遮る割合（0〜1、刻み 0.25、既定 `0`）。板が出ていて、
そのどれかを見ている間だけ掛け、全部の板から目を離すと（下を向いて手元を見るときは早めに）0% にする。板が無い間と `0` のときは、
アプリは減光に触らず、グラス本体の減光のままにする。共有を始めたときの本体の値を覚えておき、板が無くなったら戻す
（その間に本体で変えていれば戻さない）。本体の値が分からないとき（起動して前回の共有が再開したときなど）は、最小の段に戻す。
アプリを終えると、本体が最小の段に戻す。値の変更は、板を見ている間ならその場で反映される。XR の設定パネルには、部屋を暗くできる端末でだけ「減光」の行を出す。
部屋を透かすモードの間は要求を無視する端末があり、その場合は値を届ける間だけ一瞬 OPAQUE にするので、背景が暗くなることがある。
戻した後に値がずれていれば、1 回だけ掛け直す
（→ [`knowledge/mascot-android-xr.md`](./knowledge/mascot-android-xr.md)「Mac の画面を XR 側に出す」）。

`xr.screenScale` は、Mac の画面の板の表示倍率（0.5〜2.0、刻み 0.25、既定 `1`）。ディスプレイの共有では板の大きさに、
ウインドウの共有では 1pt あたりの大きさに掛かり、今出ている板にもその場で反映される。範囲外の値は丸めて警告する。
XR の設定パネルの「表示の倍率」から切り替える。

`xr.handControl`（既定 `true`）は、手で Mac の画面を操作するか（→ 「Mac を操作する」）。その場で反映される。

`xr.showPlanes`（既定 `false`）は、着地できる面（上向きの水平面）を矩形の塗りと輪郭で描くか。矩形の中がそのまま着地できる範囲。その場で反映される。表示している間は、平面の値を毎秒ログへ出す（`XR planes:`）。
XR の設定パネルには、平面検知を始めている間だけ行を出す。

`xr.planeOffset`（cm。**-5.0〜+5.0、刻み 0.5、既定 -1.0**）は、検知した面の高さに足す補正。**正でキャラが上がる**
（使う面の高さ = 検知した面の高さ + この値）。着地・つまんでいる間の案内・平面の表示が同じ値で動き、その場で反映される。
設定パネルには出さず、**キャラをタップすると足元の横に出る縦のスライダー**で変える（→ 下の「つまんで置き直す／歩く範囲を決める」）。
範囲外の値は端へ寄せて警告し、刻み外の値は近い段へ寄せる。「すべての設定をリセット」で既定（-1.0）へ戻る。

`display.frameRate` は `30` か `60` のみ（既定 `30`。それ以外は既定へフォールバック）。反映は
デスクトップ限定——Android はこのキーを読むだけで反映しない（XR ではランタイムがフレームペーシングを握る）。
音量（`audio.volume`、0.0〜1.0）は**再生側のつまみ**で合成し直さなくても効き、話す速さは core の
`config.json` が持つ**合成のパラメータ**（`audio_query` を変えない限り WAV が変わらない）。
このため速さ・音声スタイル・AI要約の書き込みは ChatterAgent が `PATCH /v1/config` 経由で行う
（→ [`protocol.md`](./protocol.md)「制御 API」）。

```bash
$EDITOR ~/.config/chatter-agent/mascot/settings.json   # 直すか、消して既定に戻す
```

なぜこの形か・踏んだ症状は [`mascot-desktop.md`](./knowledge/mascot-desktop.md) /
[`mascot-settings.md`](./knowledge/mascot-settings.md)。

## Android / XR

接続 → 音声取得 → 再生 → ack と VRM の表示までが通る。OpenXR が起動すれば Full Space で
キャラクターを空間に固定して立たせ、起動しなければ通常の Android アプリ（平面表示）のまま
動く。前提は **Android Build Support**（OpenJDK / SDK & NDK 込み）だけ。

```bash
cd chatter-mascot
./scripts/build-android.sh                     # → Build/ChatterMascot.apk（.gitignore 済み）

~/Library/Android/sdk/emulator/emulator -avd XR_Glasses &   # 実機なら USB で繋ぐ
./scripts/run-android.sh [APK] [--no-logcat]                # 順不同。APK の既定は Build/ChatterMascot.apk
```

`run-android.sh` は `adb reverse tcp:8570 tcp:${CHATTER_AGENT_PORT:-8570}` → `install -r` →
`am start` → `adb logcat -s Unity ChatterMascot` の順に行う。`adb` は
`$HOME/Library/Android/sdk/platform-tools/adb`（`ADB` 環境変数で上書き可）。この経路が効くのは
端末の `settings.json` に `connection` が無いときだけ（サーバーから見るとループバック接続。
LAN 越しの接続やトークンの検証は下の「接続」の C を使う）。

logcat に出るはずの行:

```
[Mascot] version: 1.2.3                                                              ← 起動直後。macOS では `Player.log` にも出る。報告がどのビルドのものかを見る
[Mascot] server: ws://127.0.0.1:8570 / audio: http://127.0.0.1:8570/audio/
[Mascot] Read 19,259,304 bytes from …: jar:file:///…/base.apk!/assets/vita.vrm       ← 同梱モデル
[Mascot] XR: spatial anchor headLocalPosition=… → originPosition=… originYaw=…       ← XR 未起動なら「XR: not running, staying in flat display」
[Mascot] XR grab: plane detection started                                            ← SCENE_UNDERSTANDING_COARSE が許可されていれば出る
[Mascot] XR plane watch: total=… sized=… tracking=… landable=… …                     ← 面の数が変わったとき。rebuild attempt が続けば平面トラッカーを作り直した
[Mascot] XR grab: grabbed the model hand=RightHand
[Mascot] XR grab: released plane=… yaw=…                                             ← plane=none は面が見つからなかった場合
[Mascot] Stopped audio output because silence continued                              ← 発話が来れば「Reacquired audio output」が続く
```

起動時のダイアログで拒否しても、後から設定アプリで許可すれば、アプリに戻ったときに平面検知が始まる（起動し直さなくてよい）。
権限（`HAND_TRACKING` / `SCENE_UNDERSTANDING_COARSE`）を試し直すときは:

```bash
adb shell pm grant|revoke tech.sukima.chattermascot android.permission.HAND_TRACKING
```

### 起動時の新版トースト

Play 以外（adb など）から入れた Android は、起動のたびに1回だけ GitHub の release 一覧を取得し、
今の版より新しい `mascot-v*` があれば端末のトーストで知らせる（draft / prerelease / `agent-v*` は数えない）。
APK（`ChatterMascot.apk`）が付いている release だけを数える —— 付いていない release を案内しても、利用者に打てる手が無い。
取得に失敗してもログだけで、端末には出さない。`0.0.0-dev` の手元ビルドは比べない。Play から入れたときは
出さない —— Play は審査を経て反映されるので、GitHub を見るとまだ Play に無い版を案内してしまう。

### モデルとモーションを入れる

**`adb push` は要らない。** 接続の設定（`connection`。→ 下の「接続」の C）が
入っていれば、起動のたびに `chatter-agent-server` の `GET /v1/assets` からモデル・モーションを
自動で取りに行く（`connection.assetSync`。既定 `"auto"`、`"off"` で止められる。→ 上の「macOS: 描画と再生だけ」）。
Mac 側にファイルを置く場所はデスクトップと同じ `~/.config/chatter-agent/models/` /
`~/.config/chatter-agent/animations/`（→ [`chatter-mascot/README-ja.md`](../chatter-mascot/README-ja.md)「モデルとモーション」）。

```bash
cd chatter-mascot
ADB=~/Library/Android/sdk/platform-tools/adb
APP=tech.sukima.chattermascot

./scripts/configure-android.sh   # 引数なしならトークンだけ書いて（接続先は端末が LAN で探す）、アプリを起動し直す
                                 # → この起動で同期が走る（まだ見た目は変わらない）
                                 # XR 端末でペアリング済みなら不要（→ 下の「接続」の C）。
                                 # ペアリングで繋ぎ直したときも、同期は走る

# 同期が終わったら、もう一度起動し直すと反映される
$ADB shell am force-stop $APP
$ADB shell am start -n $APP/tech.sukima.chattermascot.ChatterMascotGameActivity
```

★ **反映は次回の起動から。** 同期はバックグラウンドで走るが、モデル・モーションを読むのは
起動時の1回きりなので、取得したその場のセッションには出ない——**取得した回の次に起動したとき**
に反映される。初回は数十 MB を取りに行くので、2回目の起動は同期の完了を待ってから。
進み具合は `adb logcat -s Unity` の `[AssetSync]` で見る。

**起動したまま Mac 側の素材を差し替えたときは、設定パネルの「今すぐ同期」で取りに行く。**
起動時と同じ同期をその場で走らせるので、終わったら（端末に通知が出る）1回起動し直せば反映される。
同期が走っている間（起動時の同期を含む）は押せない。何も変わっていなければ「最新です」と出る。

取得先は `persistentDataPath/synced/`（→ 上の「モデルとアニメーションの探索順」の5段目）。
サーバーのマニフェストとの差分（ハッシュが違うファイル）だけを取り直し、サーバー側から消えた
ファイルは削除する。

★ **Mac 側の素材を「全部」消しても、端末は前回のまま**（1本でも残っていれば、消えた分の削除は効く）。
「素材が無い」と「サーバーの設定ミス」は区別できないので、消さない側に倒してある —— 取り違えると
細い経路で数十 MB を取り直すことになり、割に合わない。ただし**黙って前回のまま動かさず**、端末には
「サーバーにモデルとモーションがありません」と出す（置き忘れに気づけるように）。端末側も空に
したいなら `synced/` を手で消す。

端末の `files/` 配下へ直接置く**手置き**の経路もこれまでどおり使え、探索順では同期より優先される
（→ 上の探索順の表の4段目）。**ディレクトリはデスクトップの `~/.config/chatter-agent/` と同じ**
（`models/` と `animations/`）。ただし**直下の2本は固定名**で、デスクトップのような任意名の走査は
効かない（端末に共有のファイルシステムが無いので、その段ごと落ちる）。

```bash
ADB=~/Library/Android/sdk/platform-tools/adb
D=/sdcard/Android/data/tech.sukima.chattermascot/files
$ADB push mascot.vrm  $D/models/mascot.vrm        # 固定名。これ以外は読まない
$ADB push idle.vrma   $D/animations/idle.vrma     # 固定名。待機ループの差し替え
$ADB shell am force-stop tech.sukima.chattermascot
```

感情モーションは `animations/<カテゴリ>/*.vrma`（`idle` / `happy` / `angry` / `sad` / `relaxed` /
`surprised` / `walk`）。**こちらは任意名のままで効く** —— 同期・手置きのどちらでも、カテゴリの走査は
`persistentDataPath` 系を無条件に積むので、固定名に縛られるのは直下の1本だけ。

★ **`adb push` に無いディレクトリを作らせたら `chmod` が要る。** `push` が作るディレクトリは
`shell` 所有になり、アプリから辿れない（置いたファイルが走査に出てこない。エラーは出ない）。

```bash
$ADB shell chmod -R 777 $D/animations
```

★ **`files/` の直下に置く旧レイアウト（`model.vrm` / `idle.vrma`）はもう読まない。** 残っていても
警告は出ず、同梱のモデルとモーションで起動する。

### 設定パネル

視線の正面に**空間に浮かぶ設定パネル**を出せる。呼び出し方は2通り。

- **キャラクターをつまむ（離す）**: 頭上に歯車が少しの間（既定 10 秒。歩行範囲の円と同じ長さ）出る。
  歯車をつまむと開く。いつでも使える。すぐ離せば置き直しにはならない（→ 下「つまんで置き直す」）
- **開いた手のひらを自分（頭）の方へ向け、視野の中央へ持ってくる**: 手の関節が取れていれば、その手のひらの少し上に 6 つのボタンが輪の形で出る
  （向きだけでなく、手のひらが視野の中央にあることと、手を開いていることの 3 つが揃った間だけ。握った手や、視野の中央から外れた手には出ない。上下は左右より厳しい）。
  関節が取れるかは機種名ではなく、毎フレームの状態で見る。
  - 設定（左上）: 設定パネルを開く
  - ミュート（右上）: 設定パネルの「ミュート」と同じスイッチ（マスコットの声を消す・戻す）
  - 画面共有（左）: 共有パネルを開く。共有中は停止の絵になり、押すと全部の共有を止める（→「Mac の画面を板に映す（XR）」）
  - ホストの画面を暗くする（右）: 設定パネルの同名の行と同じ。接続している間、ホストの画面を暗くする・戻す
  - 画面操作に手を使用する（右下）: ホストの画面を手で操作するかを切り替える
  - ウィジェット（左下）: ウィジェットの一覧を開く（→「ウィジェット」）。接続によらず出る

  画面共有・ホストの画面を暗くする・画面操作に手を使用するの 3 つは、ホストと繋がっている間だけ出る（ホストの画面を暗くするは、ホストがその値を伝えてきているときだけ）。
  出ないボタンの場所は空いたままで、ほかのボタンは動かない。輪の中央には、時刻と端末の電池の残量が出る（押せない。電池の見方はウィジェットと同じ）。押すには、**レイをボタンへ向けてつまむ**。
  レイが指しているボタンの背には灰色の円が出る（頭上の歯車も同じ）。
  設定パネルと共有パネルは同時には開かない

パネルはレイを向けた行をハイライトし、つまんで操作する（EventSystem や XR Interaction Toolkit は
使わない）。Bool は ON/OFF を切り替え、Choice は ‹ › で隣の値へ送り、Button はその場で実行する。
スライダー（音量・大きさ・減光・表示の倍率）は、溝のどこをつまんでもその位置の段へ飛び、つまんだまま
左右へ動かすと段に吸い付きながら値がその場で変わる。レイがパネルの外へ外れても、離すまで続く。
当たり判定は溝の見た目より広い（溝を含む下の段の全体）が、ラベルの段をつまんでも値は変わらない。
目盛りは値の間隔によらず等間隔に並ぶ（大きさの段は等比）。
一番上の「閉じる」で閉じる。視線から外れると正面へ戻ってくる。

出す項目は ChatterAgent の設定パネルより絞ってある（Mac とは同期しない）。

**項目は 3 つのタブに分けて出す**（マスコット／接続・環境／画面共有）。パネルは高さの上限で全体を縮めるので、
1 画面に載せる行を絞って文字を小さくしないための分け方。画面共有のタブは、板を出せない端末では出さない。
閉じて開き直しても、選んでいたタブのまま開く。パネルの高さは一番高いタブにそろえる（切り替えても位置と縮尺が動かない）。
ペアリングのサブページにはタブが無く、タブのページと同じ縮尺で描く。
ビルドの版（`Application.version`）は、どのタブでもパネルの下端に小さく出す。

| 項目 | 備考 |
|---|---|
| **マスコット** | |
| 音声 / ミュート | ON/OFF。**その場で反映**される |
| 音声 / 音量 | スライダー。0〜100%（10% 刻み）。**その場で反映**される |
| モデル / 大きさ | スライダー（段は等比で、目盛りは等間隔）。下の「置き場所と大きさ」。**その場で反映**される |
| モデル / ウィジェット… | ウィジェットの一覧のサブページへ移る（下の「ウィジェット」） |
| モーション / モーションを確認・再生 | 保存しない一時的な選択 |
| モーション / 歩く | ON/OFF。**その場で反映**される。OFF の間は歩行範囲の円を出さず、歩いている最中なら止める。ON に戻すとその場から歩く。キャラクターの置き直し自体はできる |
| モーション / 指している先を目で追う | ON = aim レイの指す先 / OFF = ユーザーの頭（今までの挙動） |
| モーション / まばたき | |
| 同期 / モデルとモーションを同期 | ON/OFF。**次回の起動から反映**（→ 上「モデルとモーションを入れる」） |
| 同期 / 今すぐ同期 | 起動時と同じ同期をその場で走らせる。反映は次回の起動から。同期が OFF の間と、同期が走っている間は押せない |
| **接続・環境** | |
| 接続 / 接続先 | 表示だけの行。`host:port`（LAN で探している間は「探しています…」、接続先を読めないときは「—」）と、接続中かどうか。トークンは出さない |
| 接続 / 繋ぎ方 | 「ローカルネットワーク」（`lan`）/「Tailscale」（`tailscale`）/「接続先を指定」（`custom`）。**替えたら保存して、その場で繋ぎ直す**。覚えた Tailscale のアドレスが無い間は「Tailscale」を選択肢に入れない（note で、ホストが Tailscale を使っていれば LAN で一度繋いだ後に選べることを案内する）。ペアリングの間は替えられない。「接続先を指定」を選んでもアドレスが空の間は、保存だけして今の接続を保つ。note は常に出す |
| 接続 / 接続先を入力… | **`custom` のときだけ出る。** 端末のキーボード（URL）を開く。確定したら前後の空白を落として検査し、拒否したら理由を行の note に出す（形式が違う / インターネット越しは `wss://`）。受け付けたら `serverUrl` を保存し、**前と違う接続先なら `customToken` を空にして**その場で繋ぎ直す。note は今の接続先か「未設定」 |
| 接続 / ペアリング… | server とペアリングしてトークンを受け取る。押すとサブページへ移る（下の「ペアリング」）。**繋ぎ直しはその場で反映**される |
| 環境 / 減光 | スライダー。0 / 25 / 50 / 75 / 100%。Mac の画面の板を見ている間の部屋の暗さ。板が無い間と 0% のときはグラス本体の減光のまま。**その場で反映**される。部屋を暗くできない端末では出さない |
| 環境 / 検知した平面を表示 | ON/OFF。着地できる面（上向きの水平面）を矩形の塗りと輪郭で描く。**その場で反映**される。平面検知を始めていない間は行を出さない |
| リセット / 位置をリセット | `ModelAnchor` を起動時の位置・向きへ戻し、歩行範囲の半径も既定（身長 25cm のとき 20cm）へ戻す |
| リセット / 画面の位置をリセット | 板を今の顔の正面・目の高さへ戻す。大きさは変えない。キャラクターは動かさない。「すべての設定をリセット」でも板には触らない |
| リセット / すべての設定をリセット | 接続先は残し、同期済みのモデルファイルも消さない（`ResetKeepingConnection`）。位置と大きさも既定へ戻る。**もう一度押すと確定**——XR にはネイティブの確認ダイアログが無いため |
| アプリ / アプリを終了 | アプリを閉じる（共有中の画面も閉じる）。OS で閉じたときと同じくタスクごと閉じる。**もう一度押すと確定**——手のひらには置かない（触れただけで閉じうる） |
| **画面共有** | |
| 共有の開始・停止 | 共有中は「共有をやめる」（手のひらの共有ボタンと同じく、すべての共有を止める）、それ以外は「画面を共有…」（設定パネルを閉じて共有パネルを開く）。ホストと繋がっていない間は押せない |
| 表示の倍率 | スライダー。50〜200%（25% 刻み。`xr.screenScale`）。**その場で反映**され、今出ている板にも効く |
| 画面操作に手を使用する | ON/OFF（既定 ON）。OFF の間は、手で板の中身を指しても Mac へポインタを送らず、つまんでも Mac の操作を始めない。マウスは効く。板のフチと角は手でも動かせる。**その場で反映**される（つまんでいる最中の操作は離すまで続く）。板を出せない端末では「画面共有」のタブごと出さない |
| ホストの画面を暗くする | ON/OFF。値はホストが持ち、パネルはホストが伝えてきた値を映す（押すとホストへ変更を頼み、行は返ってきた値に従う）。ホストと繋がっていない間は押せない。板を出せない端末では「画面共有」のタブごと出さない |

出さない項目: 音声スタイル・話す速さ・AI要約（core の書き込み口はループバック限定なので XR からは
変えられない）、トークン（手入力しない。ペアリングで受け取る）。接続先の入力は
繋ぎ方が「接続先を指定」のときだけ出る。

接続先として受け付けるのは、`wss://` ならいつでも、`ws://` ならホストが手元のネットワークと言えるとき
（プライベート IPv4・ループバック・リンクローカル・`100.64.0.0/10`・IPv6 ULA・`.local` / `.ts.net`）だけ
（`ServerUrl.CheckCustom`）。それ以外の `ws://` は、トークンが平文でインターネットを流れるので拒否する。
**この検査はパネルでの入力にだけ掛ける**——`settings.json` や `-serverUrl` から読む値には掛けない
（既存の端末の接続先を変えない）。

#### ペアリング（サブページ）

「接続」節の「ペアリング…」でサブページへ移る。**サブページにしたのは、パネルが高さの上限で
全体を縮めるため**（本体に桁の入力を足すと全部の行が小さくなる）。

| 行 | 動き |
|---|---|
| PIN | 4 列のダイヤル（各列は上から ▲・数字・▼）。箱の上半分を指すと +1、下半分で −1（0〜9 を巡回）。箱の外は押しても何も起きない。ChatterAgent の「Android とペアリング…」窓に出ている PIN を入れる。実行中は無効 |
| キーボードで入力 | 端末のキーボード（数字）を開く。確定して 4 桁の数字が入ったら、そのままペアリングへ進む。Bluetooth やエミュレータのホストの物理キーボードも同じ入力欄に入る |
| ペアリング | 送る。接続先は繋ぎ方で決まる——`custom` は `connection.serverUrl`、`tailscale` は `connection.tailscaleUrl`、`lan` は mDNS で探して**最初に解決した1台**（`lan` は `serverUrl` を見ない） |
| 戻る | 本体へ戻る |

- 成功したら**トークンだけ**を `settings.json` に保存する（接続先は書かない。`lan` は次回も mDNS で探す）。
  保存先は繋ぎ方で変わる——`custom`（接続先あり）は `connection.customToken`、それ以外は `connection.token`。
  `lan` でトークンが替わったときは別の Mac なので、覚えていた `connection.tailscaleUrl` を空にする（同じトークンなら残す）。
  **アプリを再起動せず、その場で繋ぎ直す**（`MascotRunner.Reconnect`。モデル同期も起こす。見た目への
  反映は従来どおり次回の起動から）
- 失敗は端末に文言で出る: PIN 違い（あと N 回）/ 出し直しを促す（期限切れ・ロック・未発行）/
  サーバーが見つからない / 繋がらない / ペアリング非対応の古い server（401・404）/ 応答を読めない
- トークン無しで繋がらないときの通知は、ペアリングを案内する（一度繋がった後は、接続先は合っているので server の停止を案内する）
- ★ **`ServerDiscovery` を呼ぶのは `MascotRunner` だけ。** ペアリングの探索もここを通す
- 設定パネルの無い Android（XR なし）は、ペアリングの案内の代わりにネイティブのダイアログ（`PinDialog`）が開き、4桁の PIN を受けて同じペアリング（`PairingFlow`）を行う。
  取り消すとアプリを起動し直すまで出ない。失敗すると理由を添えて出し直す。開いている間に繋がったら閉じる

### 置き場所と大きさ（`xr`）

起動時の配置（`distance` / `azimuth` / `feetBelowEye`）はパネルに項目が無く、変えるには端末の
`settings.json` を直接書き換える。

```bash
ADB=~/Library/Android/sdk/platform-tools/adb
F=/sdcard/Android/data/tech.sukima.chattermascot/files/settings.json
$ADB pull $F settings.json        # 無ければ {} から書く。ほかのキー（connection など）は残す
# "xr": { "height": 25, "distance": 2.0, "azimuth": 20, "feetBelowEye": 1.2 }
$ADB push settings.json $F
$ADB shell am force-stop tech.sukima.chattermascot   # 起動時に1回だけ読むので起動し直す
```

`distance` は目からの水平距離（m）、`azimuth` は起動時の正面から右回りの角度（度）、
`feetBelowEye` は足元が目より何 m 下か。範囲外は警告して既定に戻る。頭を水平にして起動した
場合の値で、上下を向いて起動すると目から足元へのずれをその傾きぶん回した位置に出る。この3つは
起動時の配置だけに効き、手でつまんで置き直した位置は再起動で戻る（パネルの「位置をリセット」は
再起動せずに同じ状態へ戻す）。

`height`（大きさ、cm）もここで書けるが、通常はパネルの「大きさ」で足りる——大きさの上限は
読み込んだモデルの実寸で、モデルを差し替えても破綻しない。

### ウィジェット

XR で、時計・電池・椅子などを空間に置ける。一覧は、手のひらの「ウィジェット」か、設定パネルの「ウィジェット…」で開く。
行を ON にすると目の前に出てパネルが閉じ、OFF にするとしまう。1 つの定義につき置けるのは 1 つで、再起動すると消える。
置いたものは、つまんで動かす・回すとき以外は動かない（頭に乗せたものを除き、キャラクターの移動や「位置をリセット」には連動しない）。
つまんで離すと、キャラクターと同じく真下の水平面に降りる。
キャラクターは、置いたものを回り込んで歩く（頭に乗せたもの・高さの重ならない別の面にあるものは避けない）。
置いたもののすぐそばの床を指しても、体が重なる所へは歩かない。

- **時計・電池**: 離すたびにこちらを向く
- **3D モデル**: 動かしても向きは変わらない。動かして離すか、つまんですぐ離すと、足元に円が少しの間出る。
  円のハンドル（モデルの正面）をつまんで動かすと、上下の軸を中心に回る。大きさはキャラクターの大きさに合わせて変わる

**1 フォルダ = 1 ウィジェット。** `widgets/<id>/widget.json`（3D モデルなら同じフォルダに `model.glb`）。
`<id>` は英数字で始まり、英数字・`.`・`_`・`-` だけの 128 文字まで。探す順は `persistentDataPath/widgets/`（手置き）→
同梱（`StreamingAssets/widgets/`）。`widget.json` と `model.glb` はそれぞれ別に探し、無いか読めなければ次へ進む。
片方だけを置いて、同梱の設定やモデルだけを差し替えることもできる。一覧は同梱の順の後に、手置きだけのものが名前順で並ぶ。

| キー | 内容 |
|---|---|
| `type` | `clock` / `battery` / `model`。必須 |
| `name` | 一覧に出す名前。文字列か `{ "ja": …, "en": … }`。無ければ `<id>` |
| `fitHeight` | 正の数（m）。この身長のキャラクターで原寸になる。無ければ常に原寸（`model` のみ） |
| `hover` | 0 以上の数（m）。置いた面から浮かせる高さ。無ければ 0。`model` では原寸での値で、`fitHeight` の縮尺が一緒に掛かる |
| `onHead` | `true` なら、キャラクターの頭の上あたりで離すと頭に乗り、一緒に動く。いくつか乗せると上に積む。向きは、時計・電池はこちら、3D モデルはキャラクターと同じ。無ければ乗らない |
| `seat` | 今は使われない（座る動き [#353](https://github.com/schwarz9791/chatter-agent/issues/353) 用） |

`model.glb` は、**正面が +Z、原点は床に接する中心、単位はメートル**。材質は専用のシェーダーで描き、部屋の明るさは反映しない。

同梱を足すときは `WidgetSpec.Bundled` にも書く（Android は APK の中を列挙できない）。

### 指している先のカーソル

手（またはマウス）で指している先にカーソルが出る。つまんだときに押す・掴む対象と同じ判定から描くので、
カーソルが乗っているものが、そのままつまむ対象になる。

- **白い円（縁はグレー）**: 押す・指す対象（設定パネル・共有パネル・歯車・手のひらのボタン・Mac の画面の中身・検知した平面）。
  歩行範囲の中の床を指しているときは、つまむとそこへ歩く
- **縁が水色の一回り大きい円**: つまめば掴む対象（キャラクター・Mac の画面の板のフチと角・板の下の「整列」・歩行範囲のハンドル・
  平面の高さの補正のスライダー・置いたウィジェットと、それを回す円のハンドル）。
  歩行範囲の中でキャラクターの足元を指しているときは、つまむと歩くので白い円のまま
- **塗りのないリング**: 何にも当たっていない。キャラクターと同じくらいの奥行きに出る
- **矢印**: Mac の画面の中身を指して操作している（下を参照）
- つまんでいる間は少し縮む

Mac の画面の中身を指して操作している間は、円の代わりに**矢印のカーソル**を出す（角の丸い、尾のない矢じり型。先端が指している点で、
板の面に沿わせて置く。手の動きにそのまま付いてくる）。映像に映る Mac のカーソルは取得・転送のぶん遅れて動くので、ChatterAgent が映像から消し、
この矢印が指す先を示す。暗い塗りに白い縁で、押している間（つまんでいる・マウスのボタンを押している）は少し縮み、長押しで構えたら縮みが解けて塗りが青になる
（グラスは加算合成なので暗い塗りは透けるが、白い縁で見える）。
Mac のカーソルの形（I ビーム・大きさを変える矢印など）は映さず、矢印だけ。Mac が操作を受け付けていない（ChatterAgent の設定で切っている・許可が無い）ときも
矢印を出す（XR はそれを知らない）。板やスライダーを動かしている間は円。設定で手での操作を切っている間の手は、Mac を操作しないので円のまま。

カーソルは1つだけ。最近触ったマウスがあればマウス、なければ右手＞左手の順に、追跡されているものから描く。手のひらのボタンを出している間は、その手を最後にして、もう片方の手でボタンを指せるようにする。
掴んでいる間は、掴んでいる手（マウス）のレイに出る。平面のカーソルは、端末が検知できた面にだけ出る。

マウス（Aura ではパックのタッチパッド）は、カーソルが出ているときだけ効く。

- しばらく（既定 3 秒）動かしも押しもホイールを回しもしなければカーソルが消える。消えている間のタップはカーソルを
  出すだけで、押す・掴むのは次のタップから
- 触っていない間は、手が追跡されていればそちらが代表になる。触った（動かす・押す・回す）とたんにマウスが
  代表に戻るので、キーボードに手を置いたままトラックパッドを使える

### つまんで置き直す／歩く範囲を決める

手でつまむとキャラクターを動かせる。マウス（Android XR に繋いだマウス／トラックパッド）の
クリック・ドラッグでも、つまむのと同じ操作ができる。**つまんだまま少し（既定 0.3 秒）経つと
掴みに入り**、離すと真下の水平面（机・床）に足元が乗り、こちらを向く。
**キャラクターは、手でもマウスでもレイの先に浮かんだまま動き**、足元から真下へ引いた線と点が、
離したときに降りる面を示す。面の中へは押し込まれない。手を前後に動かすと奥行きが変わる
（レイに沿って 0.3〜3m）。マウスは掴んだときの距離のまま動く。**すぐ離したつまみ（タップ）は
置き直さない** —— 頭上の歯車と歩行範囲の円（と、面に乗っていれば下の補正のスライダー）を出すだけで、
位置・向き・円の中心は変わらない。
**平面に乗せた直後とタップしたときに、足元に歩行範囲の円が 10 秒出る。** フチのハンドルを
つまんで前後に動かすと半径が変わる（身長 25cm のとき 10〜60cm、既定 20cm。実際の広さは
キャラクターの大きさに比例して伸び縮みする）。キャラクターは発話が止まってからしばらくすると
この円の中をたまに歩き、**円の外へは出ない**。

- **円の中をつまむと、そこへ歩いて行く**（ハンドルにも体にも当たらないつまみ。足元に当たったつまみも床として扱う）
- 体をタップすると、中心を動かさずに円を出し直す
- 歩くときは `walk/` のモーションを使う。自分の `.vrma` が無ければ同梱の `model-walk.vrma` で歩く（→ 上「感情モーションと小ネタの素材」）
- **平面に置き直すまでは歩かない**（起動直後は床が分からないため）。平面の無い所で離したときも、次に平面へ置くまで歩かない
- 発話中・掴んでいる間は歩かない
- **つまんで置き直しても、変えた半径は保たれる。** 既定（身長 25cm のとき 20cm）へ戻すのはパネルの「位置をリセット」だけ
- 半径と置いた位置は保存されない。再起動すると起動時の配置と既定半径に戻る

**キャラが浮いて見える・めり込んで見えるときは、足元の横の縦のスライダーで合わせる**（`xr.planeOffset`）。
面に乗せた直後とタップしたときに、カメラから見てキャラの右側に 10 秒出る（面に乗っているときだけ。歩行が OFF でも出る）。
溝のどこをつまんでもその段へ飛び、そのままドラッグで 0.5cm ずつ動かせる。キャラ・歩行範囲の円・平面の線が
一緒に上下するので、天板に接して見える段を目で選べる。値は横に `+1.5cm` の形で出て、離したときに保存される。
つまんでいる間とレイが当たっている間は出し続け、キャラを掴んでドラッグしている間は隠す。

### 接続

サーバーとクライアントの組み合わせは4ケースある。

| ケース | サーバーの起動 | クライアント側 |
|---|---|---|
| A. Mac だけ | `npm run start:server` | macOS アプリ / CLI プレーヤー |
| B. エミュレータ・USB 接続の実機を Mac のサーバーへ | 既定のまま（127.0.0.1 で listen） | `./scripts/run-android.sh`。`adb reverse` 経由 |
| C. LAN 越し（Wi-Fi の実機） | `CHATTER_AGENT_HOST=0.0.0.0 npm run start:server` | XR: 設定パネルの「ペアリング…」、XR なし: 繋がらないときに開くダイアログ（どちらも ChatterAgent の PIN）。mDNS が届かないとき: `./scripts/configure-android.sh` → `./scripts/run-android.sh` |
| D. Mac と Android を同時に動かす | 別のランタイムルート・別ポートでもう1本 | B か C をそのポートで |

#### B: ループバック（`adb reverse`）

`run-android.sh` が `adb reverse tcp:8570 tcp:${CHATTER_AGENT_PORT:-8570}` を張るので、端末の
`settings.json` に `connection` が無ければ `MascotRunner` の既定 `ws://127.0.0.1:8570` のまま
Mac のサーバーに届く。サーバーから見るとループバック接続なので、トークンも LAN への公開も要らない。
`adb reverse` を張っていても server より先にアプリを起動すると（トークンが無ければ）PIN のダイアログが開くが、server が上がって繋がれば閉じる。

#### C: LAN 越し

ビルドし直さず、Android から Mac の `chatter-agent-server` に繋がる。接続先とトークンは
`settings.json` の `connection` セクションに持つ。

```json
{ "connection": { "mode": "custom", "serverUrl": "ws://192.168.1.10:8570", "token": "…", "customToken": "…" } }
```

`connection.mode`（繋ぎ方）が、どの接続先とトークンを使うかを決める。

| `mode` | 接続先 | トークン |
|---|---|---|
| `lan` | 探索（Android かつ `token` あり）、無ければ `[SerializeField]` の既定。`serverUrl` は見ない | `token` |
| `tailscale` | `tailscaleUrl`（サーバーが教えた Tailscale のアドレスを覚えたもの） | `token`（同じ Mac なので共用） |
| `custom` | `serverUrl` | `customToken` |

`custom` で `serverUrl` が空、`tailscale` で `tailscaleUrl` が空のときは `lan` と同じに動く。
`mode` が無い（以前のファイル）・知らない値のときは、`serverUrl` が空なら `lan`、入っていれば `custom`
と読み、`custom` と読んだときに `customToken` のキーが無ければ `token` の値を写す
（以前の `configure-android.sh ws://…` のファイルが、同じ先へ同じトークンで繋ぎ続ける）。

**既定の手順はペアリング。** 前提は、server が `0.0.0.0` で LAN に出ていることと、端末と Mac が
同じ Wi-Fi にいること。

1. ChatterAgent のメニュー「Android とペアリング…」を開く（4桁の PIN が出る。有効 5 分）
2. 端末の設定パネルで「ペアリング…」を開き、PIN を入れて「ペアリング」（XR なしの端末は、繋がらないときに開くダイアログに PIN を入れる）
3. 成功するとトークンが `settings.json` に入り、その場で繋ぎ直す（再起動は要らない）

**繋ぎ方の切り替え（XR）。** 設定パネルの「繋ぎ方」で替える。替えたら保存して、再起動せずにその場で繋ぎ直す
（`MascotRunner.ApplyConnection`）。

- **Tailscale**: 送っているトークンが Mac のトークン（`connection.token`）と同じとき（繋ぎ方は問わない。`custom` で
  Mac を指していても同じ）、サーバーに繋がるたびに `GET /v1/health` の
  `tailscale` を読み、`connection.tailscaleUrl` へ覚える（`TailscaleMemo`）。覚えると「Tailscale」が選べる。
  前提は、Mac と端末の両方に Tailscale を入れて同じ tailnet でオンにしていることと、server が `0.0.0.0` で
  待ち受けていること。Mac を LAN で一度ペアリングしておけば、LAN の外から Tailscale 越しで繋げる
- **接続先を指定**: 「接続先を入力…」で `ws://` / `wss://` の URL を入れ、「ペアリング…」でその接続先からトークンを受け取る。
  adb は要らない。公開のデモサーバーなどへ繋ぐときに使う

ペアリングの口の契約と守りは [`protocol.md`](./protocol.md)「ペアリング」。

**`configure-android.sh` は代替。** mDNS が届かなくて接続先を明示したいときや、adb で済ませたいときに使う。
adb の手順に戻すなら、ペアリングで入ったトークンを `./scripts/configure-android.sh --clear` で消してから書き直す
（`connection` ごと消える）。

**自動検出。** `configure-android.sh` を引数なしで実行すると `mode` を `lan`、`serverUrl` を空にしてトークンだけを書き、
端末は LAN の DNS-SD（`_chatter-agent._tcp`、`NsdManager`）で Mac のサーバーを探して繋ぐ。
接続先の優先順位は `-serverUrl`（起動引数）＞ `connection.mode` の接続先（`custom` は `serverUrl`、
`tailscale` は `tailscaleUrl`）＞ **探索（`lan`、Android かつ `connection.token` あり）** ＞
`[SerializeField]` の既定（`ws://127.0.0.1:8570`）。明示した値は上書きしない。
トークンが空のときは探さず既定のまま（B の `adb reverse` は `connection` が空であることに頼る）。
見つかるまで探索を一定間隔で張り直し続け（解決の失敗や後から起動したサーバーも拾う）、既定の
ループバックへは倒さない。一定時間見つからなければログと端末の通知で確認事項を1回だけ知らせる。
接続先は起動中固定なので、繋がらない状態が続いたときも端末の通知で知らせる（Mac のアドレスが変わったときは
ペアリングし直すかアプリを起動し直す。**ペアリングと設定パネルの繋ぎ方の切り替えは例外で、起動中に繋ぎ直す**）。複数の Mac が見つかったときは最初に解決できた1台を使う。

mDNS が通らない環境（ルーターがマルチキャストを通さない、別のサブネット・VLAN）では、ペアリングも探索で止まる。
`configure-android.sh ws://<ip>:<port>` で明示する。AP のクライアント分離は端末どうしの通信をすべて止めるので、
明示しても繋がらない（分離の無いネットワークを使う）。

Mac 側はサーバーを LAN に公開してから使う。

```bash
CHATTER_AGENT_HOST=0.0.0.0 npm run start:server
```

```bash
./scripts/configure-android.sh                          # mode = lan、接続先を空にして端末に探させる（mDNS）
./scripts/configure-android.sh --clear                   # connection を消す（B へ戻す・ペアリングをやり直す）
./scripts/configure-android.sh ws://192.168.1.10:8570    # 接続先を明示（mode = custom。customToken と token の両方へ書く）
./scripts/configure-android.sh --no-restart              # 端末側のアプリを再起動しない
```

なぜこの形か・繋がらないときの切り分けは
[`mascot-android-xr.md`](./knowledge/mascot-android-xr.md)「LAN 接続（#98）」。

#### D: Mac と Android を同時に動かす

1つのランタイムルートに繋ぐクライアントは1台にすること（→ [`protocol.md`](./protocol.md)
「クライアント側の責務」6）。デスクトップの常用サーバーと Android を同時に確かめるなら、
別のランタイムルートで別のサーバーを立てる。

```bash
cd core
XDG_CONFIG_HOME=/tmp/cm-android CHATTER_AGENT_PORT=8571 \
  CHATTER_AGENT_TTS_URL=http://127.0.0.1:10101 npm run start:server
cd ../chatter-mascot
CHATTER_AGENT_PORT=8571 ./scripts/run-android.sh
```

B・C どちらの経路でもこのポートへ向ける。C（`configure-android.sh`）を使うときは、
サーバーに渡したのと同じ `XDG_CONFIG_HOME` を `configure-android.sh` にも渡すこと（トークンの
場所を揃える。下の「落とし穴」）。接続先を明示するときはポートを URL に書く。

#### 落とし穴

- ★ **`connection` が入っていると B（`adb reverse`）の経路は使われない。** C から B へ戻すときは
  `./scripts/configure-android.sh --clear` で `connection` だけ消す（ペアリングで入ったトークンも消える）
- ★ **`CHATTER_AGENT_HOST=0.0.0.0` を忘れると Android から繋がらない。** logcat には
  `[Mascot] Connection error: Unable to connect to the remote server → mono-io-layer-error (111)`
  が出る（サーバーのポートが開いていない＝ECONNREFUSED）
- トークンはサーバーの起動時に生成される。`configure-android.sh` は先に `chatter-agent-server`
  を起動してから使うこと。ペアリングも、server が動いていて LAN に出ていないと発行できない
- `settings.json` は起動時にしか読まれない。書き換えても反映は次回の起動から
  （`--no-restart` を使ったときも同じ）。**例外はペアリングと設定パネルの繋ぎ方の切り替えだけ**で、その場で繋ぎ直す
  （端末が自分で書いた `connection.token` は、読み直しではなく受け取った値を直接使う）
- 別ルートのサーバー（D）を使うときは、`configure-android.sh` にも同じ `XDG_CONFIG_HOME` を
  渡す。渡さないと常用サーバーのトークンを書き込んでしまう（`CHATTER_AGENT_PORT` は読まない。
  接続先を明示するならポートは URL に書く）。自動検出は最初に見つかった1台に繋ぐので、サーバーを複数立てているときは
  接続先を明示する

### 署名と版

環境変数なしのビルドは Unity 既定の debug keystore で署名する。手元の確認用で、debug 鍵は
マシンごとに違うので、別のマシンでビルドした APK は上書きインストールできない。同じ端末で debug と
release を行き来するときも同じで、どちらもアンインストールが要り、端末の `settings.json` = ペアリングの
トークンごと消える。**配る APK は release keystore で署名する。**

```bash
git tag mascot-v0.2.0        # 配るコミットで。版はこのタグから決まる（下の「版」）
CHATTER_MASCOT_KEYSTORE=<keystore の絶対パス> ./scripts/build-android.sh
```

パスワードは `CHATTER_MASCOT_KEYSTORE_PASS`、無ければキーチェーン（サービス名
`chatter-mascot-keystore`）から読む。キーチェーンなら平文がシェルの履歴や rc に残らない。
`CHATTER_MASCOT_KEYSTORE` を指定したのにパスワードが無い／ファイルが無いときは、debug 鍵には
落とさずビルドを止める。keystore のパスは相対でもよい（スクリプトが絶対パスにする）。alias は
`chattermascot` 固定。

ビルドの間は、Unity と Gradle がパスワードを平文で書き残す。書く先はビルドのキャッシュ（`Library/Bee`）と、
Gradle がビルドスクリプトをコンパイルしたキャッシュ（`GRADLE_USER_HOME`。既定は `~/.gradle`）。
`build-android.sh` は release のとき、`Library/Bee` をビルドの前後で丸ごと消し、Gradle には使い捨ての
`GRADLE_USER_HOME` を使わせて後で消すので、ビルドの後には残らない。引き換えに、release とその次のビルドは
キャッシュ無しになり、release のたびに Gradle の依存をダウンロードし直す（ネットワークが要る）。
同梱の JDK が eMudhra の対策を欠く間は、信頼できるネットワークで組む（→ [`mascot-unity.md`](./knowledge/mascot-unity.md)「Unity の版を上げたときに変わったこと」）。

**鍵の作り方（一度だけ）。** keytool は Unity 同梱のもの
（`/Applications/Unity/Hub/Editor/<版>/PlaybackEngines/AndroidPlayer/OpenJDK/bin/keytool`）。
パスワードを argv に出さないため `-storepass:env` / `-keypass:env` を使う。

```bash
read -rs CHATTER_MASCOT_KEYSTORE_PASS && export CHATTER_MASCOT_KEYSTORE_PASS
keytool -genkeypair -keystore <path> -storetype PKCS12 -alias chattermascot \
  -keyalg RSA -keysize 4096 -validity 10000 -dname "CN=ChatterMascot" \
  -storepass:env CHATTER_MASCOT_KEYSTORE_PASS -keypass:env CHATTER_MASCOT_KEYSTORE_PASS

# キーチェーンへ登録（security -i は標準入力からコマンドを読むので、値が argv に出ない。
# 値を " で括って渡すので、パスワードに " と \ を使わない。Unity が Gradle の単一引用符の
# 文字列に埋め込むので ' も使わない）
echo "add-generic-password -a \"$USER\" -s chatter-mascot-keystore -w \"$CHATTER_MASCOT_KEYSTORE_PASS\" -U" | security -i
unset CHATTER_MASCOT_KEYSTORE_PASS
```

★ **keystore とパスワードの両方をバックアップする。どちらか一方を失っても、同じアプリとして更新を
配れなくなる**（以後は全員アンインストール → 再ペアリング）。keystore はリポジトリの外に置き、
パスワードは keystore と同じ場所に置かない。

**版はタグから決める。** タグは `mascot-v<MAJOR>.<MINOR>.<PATCH>`（各数は 0〜99・先頭ゼロ不可、
プレリリース接尾辞は不可）。`bundleVersion`（Android の「アプリ情報」に出る、人が読む版）は
`MAJOR.MINOR.PATCH`、versionCode は `MAJOR*10000 + MINOR*100 + PATCH`（下がると上書きインストールが
拒まれるので、版は単調に上げる。`mascot-v0.0.0` は versionCode が 0 になるので不可）。規則は
`ReleaseCheck.TryParseReleaseTag`（`Runtime/Net/`）にある。ビルドと起動時の新版確認が共有する。`mascot-` を付けるのは、コンポーネントごとに版が別で、
素の `v` ではリポジトリ全体の版に見えるため。

release ビルドは、作業ツリーがきれいで HEAD に `mascot-v*` タグがちょうど1つ付いているときだけ通る。
タグは `mascot-v*` の中で最大でなければならない。版はビルドの間だけ `PlayerSettings` に入れ、
終わると（中断しても）`build-android.sh` / `build.sh` が `ProjectSettings.asset` を git から戻す。コミットされている
`bundleVersion: 0.0.0-dev` / versionCode `1` は手元ビルドの印なので、**`ProjectSettings.asset` の版を
手で書き換えない**（CI が止める）。版の付け方と、タグを付けて配るまでの手順は
[`release.md`](./release.md)。

macOS 版も同じ規則で、`CHATTER_MASCOT_RELEASE=1 ./scripts/build.sh` が同じタグから `bundleVersion`
（`CFBundleShortVersionString`）を決める。条件の確かめは `unity.sh` の `require_release_tag` で、
`build-android.sh` と共有する。署名は ad-hoc（鍵は要らない）で、`codesign --verify --deep --strict` が通らないとき、
`.app` の `Info.plist` の版（`CFBundleShortVersionString`）がタグと合わないとき、`LSUIElement` が無いときは止まり、
通れば `Build/ChatterMascot-macOS.dmg`（手で入れる人向け）と `Build/ChatterMascot-macOS.zip`（ChatterAgent からの更新用）を作る。
dmg は `chatter-agent-app/scripts/make-dmg.sh`、zip は `ditto -c -k --norsrc --keepParent` で、どちらも拡張属性を含めない。

タグ駆動にしたのは、版を上げるためだけのコミットが要らず上げ忘れが起きないこと、APK・コミット・
タグが1対1になること、CI のチェックアウトでもそのまま動くことのため。

**確かめ方。** Unity 同梱 SDK の `build-tools/<版>/apksigner verify --print-certs <apk>` で証明書の
DN を見る。release 鍵なら `CN=ChatterMascot`、debug 鍵なら `CN=Android Debug`。版は同じ
build-tools の `aapt2 dump badging <apk>` が出す `versionName` / `versionCode` で見る。版は起動ログの
`[Mascot] version:` と、XR の設定パネルの末尾でも確かめられる。

### Mac の画面を板に映す（XR）

Mac の ChatterAgent で「画面を共有…」を選ぶと、XR に板（Composition Layer）が出る。XR 側の操作は要らない。
XR の手のひらの「画面共有」ボタンから、ウインドウかディスプレイを選んで始めることもできる（下の「XR から共有を始める」）。
**板は映像がある間だけ出る。** 接続（承認と音とマイク）は映像と独立していて、共有をやめても ChatterAgent の設定「共有していない間も端末と繋ぐ」がオンなら接続は保たれ、板だけが畳まれる。
板の中身は、手のつまみ・マウス・物理キーボードで Mac を操作できる（下の「Mac を操作する」）。

1. ChatterAgent のメニューで「画面を共有…」を選び、画面かウインドウを選ぶ（待機がオンなら、共有する前に繋がっていることもある）
2. 初めての端末なら、ホストにダイアログ、端末に確認コードが出る。同じコードなら「許可」を押す
3. 止めるのは Mac のメニューの「画面の共有を止める」

#### XR から共有を始める

ChatterAgent の設定「共有していない間も端末と繋ぐ」がオンで、繋がっている間に使える。ホストには画面収録の許可が要る（ピッカーからの共有とは違う。→ [`agent.md`](./agent.md)「画面共有」）。

1. 手のひらを自分へ向けて見て、左の「画面共有」のボタンをつまむと、共有パネルが開く
2. ホストの Dock に並ぶアプリ（固定しているものと、起動しているもの）のアイコンが、Dock と同じ順で棚に並ぶ。ウインドウが 1 つのアプリはつまむとすぐ共有が始まり（そのウインドウがもう板になっていれば始まらず、押せない行の一覧になる）、複数あるアプリはウインドウのタイトルの一覧に変わる（タイトルの無いウインドウは「アプリ名 2」のように番号で出す）。ウインドウの無いアプリ（起動していない・閉じている）は、つまむとホストで開き、ウインドウが出たら共有が始まる（「開いています…」と出て、20 秒たっても始まらなければ「開けませんでした」。待っている間に「戻る」か「閉じる」を押すと、ホストは開いたアプリの共有を始めない。待っている間に今の共有のウインドウの大きさが変わると、始まったとみなしてパネルが閉じることがある。その場合、開いたアプリの共有は始まらない）
3. 共有している間は、同じボタンが停止の絵になる。つまむと**全部の共有**をやめる（Mac のメニューから始めた共有も）。このとき出ていた板のウインドウ ID を並びの順に控える。ディスプレイの共有を選んだとき（ウインドウの板は閉じる）と、アプリを離れる・終了するなどで接続ごと板を畳むときも控える（手のひらで止めた後は、次の板が出るまで控えない）。控えるたびに前の控えを置き換え、控えるウインドウが 1 つも無ければ前の控えを保つ。共有している間に 1 枚ずつ足すのは、板の下のツールバーから（下の「複数の板を並べる」）
4. 板が 1 枚も無いときと、ディスプレイの板が出ているとき、共有パネルの先頭に「前回の共有を再開」の行が出る（2 枚以上は枚数を添える）。ディスプレイの共有は再開の対象にしない（棚の先頭から選び直す）。その下の棚が新しい共有。控えたうち、一覧に残っている（控えたときと同じアプリの下に同じ ID がある）、まだ板になっていないウインドウが 1 つも無ければ出さない。つまむと、そのウインドウを控えた並びで 1 つの依頼（種別 13 の `windows`）にして送り、パネルが閉じる。閉じたウインドウは飛ばされる。戻った板は、覚えた大きさで、今の視線の正面（ディスプレイの板が出ていたときは、その板の所）に控えた並びで並ぶ（下の「複数の板を並べる」）

- **ディスプレイ:** 棚の先頭の「画面全体」は、ホストのディスプレイのまとまり。アプリと同じ流れで、1 つならすぐ共有し、複数ならディスプレイの名前の一覧に変わる（共有しているディスプレイは薄く出し、選べない）。メニューバーのメニューや、一覧に出ないウインドウを触りたいときに使う。ホストがディスプレイを送ってこない（古い ChatterAgent）ときは出さない
- **ウインドウの板とディスプレイの板は同時に出ない。** ディスプレイを選ぶとウインドウの板が全部閉じ、ウインドウを選ぶとディスプレイの板が全部閉じる（切り替えるのはホスト。→ [`protocol.md`](./protocol.md)「ストリーム」）。ディスプレイどうしは並べて出せる。ディスプレイの板からウインドウの並びへは「前回の共有を再開」で戻れる
- もう板になっているウインドウは、一覧に薄く出すが選べない（ホストが一覧の各ウインドウに「板になっているか」を載せる）。ウインドウが全部板になっているアプリも棚に出し、選ぶと押せない行の一覧になる
- パネルを開いている間だけ一覧を求め、届くたびに組み直す。ホストでアプリの起動・終了やウインドウの開閉があれば、数秒で反映される
- 棚の代わりに出るもの: 繋がっていない（ChatterAgent の設定を案内する）、ホストに画面収録の許可が無い（許可して ChatterAgent を開き直すよう案内する）、一覧を待っている、共有できるアプリが無い
- 棚は 1 行に 8 個。パネルは設定パネルより幅が広く（文字の大きさは同じ）、より奥（1.5 倍の距離）に出る。高さの上限は、見込む角度が設定パネルと同じになるよう距離に合わせて伸ばす。アプリが多くてそれを超えると、全体が縮む

板は最初に出すとき、顔の向きの正面・目の高さ・2m に、水平のまま視点へ正対して出る。キャラとの位置関係は見ない
（前後は穴あけの板で合わせている）。受信は `ScreenReceiver.java`。
映像は番号（stream）ごとに運ばれ、板は番号ごとに 1 枚（`Xr/XrScreenBoard.cs`）。接続・承認・マイク・減光・共有の選択・板の集まり・キーの送り先は `Xr/XrScreenLink.cs`（origin に 1 つ）が持つ。
`XrScreenLink` は 0.1 秒ごとに受信側の番号の一覧を読み、現れた番号の板を作り、消えた番号の板を畳む（終わりかけの番号が残っている間は、新しい板を作らずに待つ）。板が 1 枚も無くなったとき、並びの正面（手で動かした板があれば最後の板の姿勢）を覚え、次に出す板が使う（永続化はしない。板が無いところからの「前回の共有を再開」では使わない）。大きさは引き継がない。
レイヤーの重なり順は `XrScreenLink` が板に渡す（下の「複数の板を並べる」）。Surface は板を作ったときの映像の大きさと一緒に受信側へ渡し、大きさが今の映像と違えば板を作り直す。
アプリを離れると受信を止めて板を消し、戻ると繋ぎ直す。位置と大きさは、繋ぎ直しても起動している間は保つ。接続ごと畳むときに番号ごとの姿勢と長辺を覚え、同じ番号の板が戻ったら、ほかの置き方より優先してそれで出す。共有が終わって畳んだ板は、この番号ごとの表には残さない。並びの順（番号）も覚え、番号が戻った最初の同期で板の並びをその順に戻す（覚えた並びに無い番号は今の順のまま後ろ。「整列」で決めた中心が保たれる）。覚えた表と並びは、接続ごとに、番号が届いた最初の同期の後で捨てる（ホストを起動し直すと番号は 1 から振り直されるので、終わった共有の姿勢を別の共有に渡さないため）。
映像の始まりと解像度の変化は、接続を切らずに追う。同じ大きさの hello ならデコーダーを保ち、違う大きさならデコーダーと Surface を手放し、新しい解像度で板を作り直す（位置と大きさは保つ。板は一瞬消えて出直す。デコーダーが受け付けない大きさは、受け付ける範囲に寄せて作る）。映像の終わりでデコーダーと Surface を手放して板を畳み、次の映像で新しく作る。承認の前（承認待ち）と、承認の後で映像が無い間（`CONNECTED`）は別の状態。
デコーダーを作るときの失敗（Surface を待ち切れない・デコーダーを作れない）は、その番号だけ畳む。ログを書き、ホストへその番号の共有をやめるよう頼み（種別 14）、接続とほかの番号は保つ。映像が動いている途中の失敗は、接続ごと畳んで繋ぎ直す。
ウインドウの共有の hello には `window`（ID・大きさ・`resizable`・`held`・アプリ名・タイトル・`standard`）が付く。大きさを変えられて、まだ決まっていない（`held` でない）hello を受けたら、
下の「板の位置と大きさの記憶」の順で大きさを決め、板を即座にその大きさにして、ホストへ大きさを送る（灰色にはしない）。決まっている（`held`）hello は、その大きさに板を合わせる。
`window` は同じ大きさの hello でも読み、映像の始まりのたびに、その番号の `window` が読める。

**見ていない板は、ホストが送る量を減らす。** 板ごとに視界に入っている割合を測り（`XrScreenBoard.MeasureView`。受信側の状態を見るのと同じ間隔。減光の判定も同じ値を使う）、
見ている・端に少しだけ・視界の外の 3 段に分けて、段が変わったときだけホストへ知らせる（種別 19。判断は `Runtime/Xr/XrViewRules.cs`、契約は [`protocol.md`](./protocol.md)「板の見え方」）。
変わるのはフレームレートとビットレートだけで、板は作り直さない。上げるのはすぐ、下げるのは `BoardViewing.SettleSeconds` 続いてから（首を振るたびに揺れないように）。最後に操作した板も特別扱いしない。

Mac の音（システム全体）も同じ接続で届き、繋がっている間（共有していなくても）端末で鳴る。送るかどうかは ChatterAgent の設定で決まり、XR 側に設定は無い。
遅れを溜めない方を優先するので、追いつけない分は捨てる（音が途切れることがある）。音の再生に失敗しても映像は続く。
マスコットのミュートは Mac の音には効かない（会議中にマスコットだけを黙らせ、会議の音は聞けるようにするため）。Mac の音を止めたいときは、Mac で再生を止めるか、ChatterAgent の「ホストから再生される音」を「送らない」にする。

- **動かす:** 板のフチ（外周の幅 10cm の帯）をつまんで動かす。帯は普段は見えず、板を指している間だけ、カーソルの周りの帯が光る
  （中身の端の近くを指せば、すぐ外の帯が光る）。動かしている間は頭へ向く。手でつまんでいるときは、手を前後に動かすと奥行きが変わる（頭から 0.7〜5m）。マウスは距離が変わらない。
  仰角は ±60° まで。真上や真下に近い方を指している間は板が止まる。離したらその場に固定される
- **拡縮:** 角の近くを指すと、その角の外に白い L 字のハンドルが出る。つまんで動かすと、中心を固定したまま縦横比を保って大きさが変わる
  （長辺 0.3〜3m。縦長の窓でも長辺をそろえるので大きくなりすぎない）。ハンドルは板の外にだけあり、中身の隅には掛からない。ハンドルの端は角から辺に沿って 4cm。L 字が出る所は、カーソルの無い手でつまんでも拡縮になる。
  **大きさを変えられるウインドウの共有**でも角は縦横比を保ち（中心は固定。長辺 0.3m からホストの上限まで）、板の大きさがそのまま Mac のウインドウの大きさになる（板 1m が 1280/1.2 ポイント）。
  加えて、**この共有に限り辺の中ほど**（中点から辺に沿って 4cm 以内）を指すと、その辺の外に白い棒のハンドルが出る。つまむと、その辺の向きの幅（左右）か高さ（上下）だけが変わる（中心は固定、もう一方は変わらない。0.3m より短い辺は、つまんだときより縮まないだけで跳ねない）。角のハンドルが優先で、近いほうだけが出る。
  つまんでいる間は映像を出さず、灰色の板の中央にアプリ名とウインドウのタイトルを出す（文字の大きさは固定で、長いときだけ縮む。タイトルが無ければアプリ名だけ）。
  離すと大きさを 1 回だけホストへ送り（種別 16）、次の hello が届くまで灰色のまま待ち、届いたら、その hello の大きさに板を合わせる。解像度が変わって板を作り直すときは、新しい映像が描かれるまで（長くても 2 秒）灰色を続けてから映像へ戻す。
  大きさを変えられないウインドウとディスプレイの共有は、映像の縦横比を保つ拡縮のまま
- **中身をつまんでも板は動かない。** 奥のキャラも掴まず、歩き出しもしない（中身へのつまみは Mac の操作になる。→ 下）
- 板に前後があるときは、フチも含めて手前の板を掴む（`XrBoardPick`）。中身どうしが重なっていれば、手前に見えている板（描画の `Order` が大きい方）。重なっていなくても、板の中心と指している所の両方で、距離が 1 割（`XrBoardPick.FrontRatio`）を超えて近ければ手前の板
- 同じくらいの距離に並んだ板どうしでは、フチは隣の中身・角・辺のハンドル・ボタンに譲る。ハンドルどうし・フチどうしは、中身に近い方の板のものになる
- 板の中身・角・辺のハンドル・ツールバーのボタンとキャラを同時に指しているときは、手前のものを掴む。フチはキャラに譲る（普段は見えないので、キャラを指したつもりで板を掴まないように）。
  中身より奥の歯車・ハンドル・キャラは見えないので掴めない（手前の板のフチ越しに、奥の板の中身を指しているときも同じ）。フチだけの奥のものは掴める
- 設定パネルの「画面の位置をリセット」で、全部の板を顔の正面を中心に同じ距離で並べ直す（大きさは保つ。下の「複数の板を並べる」）。板が出ていないときは、次に出すときに決め直す

##### 板の位置と大きさの記憶

ウインドウの共有は、番号とは別に、hello の `window.id`（Mac のウインドウ ID）で覚える。ChatterAgent を起動し直しても ID は振り直されないので、表は捨てない。ID は Mac を起動し直すと振り直され、別の Mac では別のウインドウを指すので、覚えたものはアプリ名（hello の `window.app`）が今のものと同じときだけ使う（違うときは書き換える）。

- **起動している間（ウインドウ ID ごと）**: アプリ名・長辺・大きさ（ポイント。大きさを変えられるウインドウだけ）。長辺は、共有が終わったときも接続ごと畳んだときも書く。大きさは、つまんで決めた返事の hello で書く（つまんでいない大きさは覚えない。Mac 側で縦横比を変えたウインドウが、古い大きさで押し戻される）
- **保存（アプリごと）**: アプリ名ごとの大きさ（ポイント）を `PlayerPrefs` に保存し、起動し直しても残す。姿勢は起動ごとに座標の原点が変わるので保存しない。ウインドウ ID は Mac を起動し直すと別のウインドウに当たるので、保存の単位にしない。XR でつまんで決めた大きさ（離した後の返事の hello）が決まるたびに書く。覚える操作は置かない。つまんでいない板は既定の大きさから決まるので、保存しなくても同じ大きさで出る。保存も適用も通常のウインドウ（`window.standard`）だけ。ダイアログやパネルは、同じアプリの本体の大きさを持ち込まず、持ち出しもしない（設定ウインドウは通常のウインドウなので対象）
- **保存（前回の共有の控え）**: ウインドウ ID とアプリ名を並びの順に `PlayerPrefs` に保存し、起動し直しても「前回の共有を再開」を出せるようにする。Mac を起動し直すと ID が振り直されるので、控えは働かない
- **決める順**: `held:false` の hello（繋ぎ直し・新しい共有・再開）で、ウインドウ ID で覚えた大きさ → アプリで保存した大きさ → 既定の長辺（`XrBoardRules.DefaultLongSide`）でウインドウの縦横比、の順に引く（上限に収める）。ウインドウの板は、ほかの板の大きさを引き継がない。ディスプレイの共有の板は、最初の hello で、映像の大きさに比例した長辺（`XrBoardRules.DefaultDisplayLongSide`。広いディスプレイほど大きく出す）か、同じディスプレイの板を前に畳んだときの長辺を取る（映像の大きさで同じとみなす。共有の途中で別のディスプレイへ替わったときも、替わった先の長辺にする。引き継ぐのは起動している間だけ。繋ぎ直しで戻った板は、番号ごとに覚えた長辺のまま）。前に板で見ていたウインドウを新しく共有したときも、覚えた大きさで出る。大きさを変えられないウインドウは、覚えた長辺で出す
- 設定パネルの「すべての設定をリセット」は、アプリごとに保存した大きさ、ウインドウ ID の記憶、前回の共有の控え、ディスプレイの板の長辺を消す
- ホストが `window.id`・`standard` を送らない（古いホスト）ときは、ウインドウ ID ごとの記憶・再開・アプリごとの保存のどれも働かない

#### 一時的な板

ホットキーで出るパネル（Raycast・Spotlight など）は、hello の `window.transient` が true の共有として届く。XR では、出た時点の視線の正面・目の高さに、ほかの板より手前（`XrBoardRules.TransientPose`）で、こちらを向けて出す。ほかの板と重なっても常に手前に描く。大きさは hello のポイントを板 1m = 1280/1.2 ポイントで換算し、hello が来るたびに追う（XR から大きさは変えない）。パネルが閉じて映像が終われば、ほかの板と同じく畳まれる。

- レイは、距離に関わらず、重なったほかの板より先にこの板に当たる（描く順と同じ。外周の帯も）
- 角の L 字ハンドルは出さない。角も辺と同じく動かす
- 共有パネルの「開いたアプリの板が現れた」待ちには数えない（`BoardsAppeared`）
- ツールバーは出さない。板の数・枠への配置・「整列」・並びの先頭（中心）には入れない
- 位置・大きさ・ウインドウ ID の記憶、前回の共有の控え、アプリごとの大きさの保存には入れない
- 指す・押す・スクロール・キーはほかの板と同じ（新しい板がキーの送り先になり、消えたら前の板へ戻る）

#### 複数の板を並べる

共有は同時に 5 つまで持てる（`XrBoardLayout.MaxBoards`。ホストの上限と同じ。ホストは上限を超えた依頼を捨てる）。一覧で選んだ・開いたウインドウは今のウインドウの共有を置き換えず、新しい番号の板として足される（ディスプレイどうしも同じ。ウインドウとディスプレイは入れ替わる。→「XR から共有を始める」）。
キーボードの送り先・マイクの赤い点・指す先の選び方は板ごとに決まる（下の「Mac を操作する」）。

**ツールバー:** 板の下に、横に最大 3 つのボタンが出る。左から「アプリ一覧」「整列」「閉じる」。出すボタンだけが、同じ間隔で真ん中に寄って並ぶ。
- 場所は下の辺の帯のさらに外側の真ん中で、板と同じ向き。板を動かす・拡縮すると付いてくる。ボタンの大きさは板の大きさに依らず固定（`XrToolbarRules`）。絵は手続きで描く（アプリ一覧は角丸の四角 2×2、整列は真ん中の角丸の四角とその左右の細い縦棒、閉じるは ×。`XrBoardToolbar`）。
  当たりの区画は帯のすぐ外側から始まり、帯の当たり判定とは重ならない
- 板のどこか（中身・帯・角・辺）かツールバーを指している間だけ、フチの光と同じ速さでふわっと出る。ツールバーを指している間は出たままで、指しているボタンはフチの光と同じ白で強まる。見えていない間は当たらない
- ボタンは見えている間、奥のものを隠す。押し方は手のひらのボタン・設定パネルと同じ（つまみに入った瞬間に押す。掴まない）。「整列」だけは、下のまとめて動かす操作を兼ねるので、動かさずに離したときに押す。ボタンを押しても、キーの送り先は変わらない
- 「アプリ一覧」は共有パネルを開く。板が上限の 5 枚あるときはこのボタンを出さず、「閉じる」だけが真ん中に出る
- 「整列」は、板が 1 枚だけのときは出さない。押すと、その板を並びの先頭（中心）へ移し（ほかの板の並びはそのまま）、その板の今の向き・仰角・距離を基準に並べ直す（その板はその場に残って向きだけ直り、ほかの板は同じ距離で周りに並ぶ。大きさは表示の倍率を掛けた板の大きさで見る）。並びの正面は、2 枚なら 2 枚の境目、それ以外は押した板の位置になる。並べ替えた順は残り、その後のリセットと板を足すときの枠もこの順に従う
- **まとめて動かす:** 「整列」をつまんだまま動かすと、一時的な板を除く全部の板が、今の並びのまま付いてくる（`BoardGroupDrag`）。つまんだ板はフチで動かすときと同じ所へ行き、ほかの板は水平の回転と平行移動だけで追うので、板どうしの間隔と高さの差は変わらない。向きは 1 枚ずつ頭へ向け直す。
  手を前後に動かすと全体の奥行きが変わる。どれか 1 枚が仰角（±60°）か距離（0.7〜5m）の限界に来たら、上下と奥行きは全体で止まり、左右だけ動く。離しても並べ直さず、並びの順も変わらない（手で動かした扱いにもならない）。つまんでも動かしていなければ（レイの向きの変化が `XrBoardPinch.SlopDegrees` 以内で、手の前後もわずか）、離したときに整列する。真下に近くて動かし始められなかったときは、整列もしない
- 「閉じる」はその板の番号だけ共有をやめるよう頼む（種別 14）。板は、ホストが映像を終えて（種別 10）番号が消えたときに畳まれる。ホストはそのウインドウを元の位置と大きさへ戻す

**並び（枠）:** 板の並びは枠で決まる。`XrScreenLink` の板の並び（先頭が中心の板）が枠の順になる。枠 0 が中心、枠 1 が中心の左隣、枠 2 が右隣。上の段は、4 枚なら枠 3 が中央の真上、5 枚なら枠 3 が左上・枠 4 が右上で境目が中央の上。2 枚のときは、枠 0 が右・枠 1 が左で、2 枚の隙間の真ん中が正面になる。どの板も見ている人から同じ距離で、水平のまま見ている人の方を向く（`XrBoardLayout.Slot`）。
左右の隣は、両方の板の幅の半分の角度と隙間の角度（`atan(BoardGap / 距離)`）だけ中心から回した所。隙間は `XrBoardLayout.BoardGap`。
横の角度（枠 1・2 の隙間を含む）は、中心の仰角で縮んだ水平の距離で出す。重なりの判定も、横の範囲は水平の距離で見る。
境目で分ける 2 枚（左右の 2 枚と、5 枚のときの上の段）は、境目から隙間の半分の角度と板の幅の半分の角度だけ回した所。幅の角度は、頭の軸に近い側の辺の距離で出す（上や下を向いた板の内側の角が重ならないように）。
上の段は、枠 0〜2 の板の上端の仰角の最大に、隙間とツールバーの張り出し（`XrToolbarRules.Overhang`。ツールバーが板の下端から張り出す長さ）と自分の高さの半分を足した仰角（中心に仰角があるときは、その上に足す）。
その仰角が板を上げ下げできる上限（`XrBoardRules.MaxElevationDegrees`）を越えるときは、上ではなく同じ間隔で下に置く（上の段の 2 枚は、高い方で判断してまとめて下げる）（越えたまま積むと、天頂を回り込んで頭の後ろで逆さになる）。

**新しい板の置き場所:** 手で動かした板が無ければ、板を足すたび・閉じるたびに、ほかの板も含めて枚数どおりの並びへ置き直す（`XrBoardLayout.Arrange`。手のひらで全部やめるときは動かさない）。並びの正面は、最初の板を出した視線の正面（「整列」・リセットで決め直し、「整列」をつまんで全部の板を動かすと一緒に動く）。板が全部無くなっても覚えていて、次に出す板はその正面に出る。
接続が切れている間に閉じたウインドウの分は、繋ぎ直しても並べ直さない（次に板を足すか閉じたとき、または「整列」かリセットで直る）。
フチをつまんで板を動かしていれば（角・辺の拡縮と、手の揺れ程度の動き、一時的な板は数えない）、既存の板は動かさず、新しい板は中心の板（並びの先頭）の周りの空いている枠に、枠 1 → 2 → 中央の真上 → 右上 → 左上の順で出る（`XrBoardLayout.Around`）。板を閉じても、残りの板は動かさない。中心の板の見ている人からの向きと距離に従う（視線の正面へは寄せない）。「整列」かリセットで自動の並びに戻る。板をつまんでいる最中や、中身を操作している（つまんでいる・ボタンを押している）最中に足す・閉じるときも、ほかの板は動かさない（次に足す・閉じるときに並び直る）。
`Around` の枠は、ほかの板（中心の板を含む、姿勢の決まっている板）と重ならない最初のものを使う。重なりは、見ている人から見た水平の角度の範囲と仰角の範囲（どちらも隙間を含む）の両方が重なるかで見る。枠 1・2 の板の大きさは分からないので、上の段の仰角では 0 として扱う（重なれば弾かれる）。
全部の枠が埋まっていれば、中心の板の右隣に出し、そこに別の板があればさらに右へ回す（`XrBoardLayout.NextTo`）。新しい板の大きさは、中心の板に揃えない（上の「板の位置と大きさの記憶」）。
ほかに姿勢の決まった板が無いときは、視線の正面に出す（前の並びの正面、または手で動かした板があったときの最後の板の姿勢を引き継ぐときは除く。板が無いところからの「前回の共有を再開」では引き継がない。ディスプレイの板からの再開では、その板の所に並べるために引き継ぐ）。番号ごとに覚えた姿勢（繋ぎ直し）は、これらより優先する。

**リセット:** 全部の板を、見ている人から同じ距離（`XrBoardRules.DefaultDistance`）に、視線の正面を中心にして、並びの順に枠へ並べる（`XrBoardLayout.Row`）。大きさは保ち、どの板も水平のまま見ている人の方を向く（上の段は少し下を向く）。
枠の並びは上の「並び（枠）」のとおりで、番号（並びの順）の 1 枚目が枠 0。上の段は横に並んだ板の上端より上に、隙間を空けて置く。正面の基準と目の高さは初めて出すときと同じ。枠を超える 6 枚目以降は動かさない。

**前後:** 板のレイヤーごとに別の負の `Order` を持つ。見ている人に近い板ほど 0 に近い（手前に合成される）。板を作ったときとつまんで動かし終えたとき、リセットしたときに、`XrScreenLink.ArrangeLayers` が並べ直す。今の前後が距離の差と食い違うときだけ行い（`XrBoardLayout.NeedsRearrange`。手前の板の方が、奥の板より `DepthTolerance` を超えて遠い組があるとき。同じ距離の板はそのまま）、並べ直したときは `layers rearranged` を 1 行ログに残す。
Composition Layers は、ほかのレイヤーが使っている `Order` には変えられず、壊したレイヤーの値もフレームの終わりまで空かない。入れ替えで衝突しないよう、割り当てる値は減る一方のカウンターから取り、使った値を二度と使わない。変えられたかは `layer.Order` を読み直して確かめ、違えば警告ログを出す。

#### Mac を操作する

板の中身を指す・つまむ・押す・回すと Mac のマウスの操作として、物理キーボードを打つと Mac のキーボードの操作として送る（契約は [`protocol.md`](./protocol.md)「画面の配信」の「操作」）。
**ChatterAgent の設定「端末からホストを操作」がオン（既定はオフ）で、Mac にアクセシビリティ（デバイスの制御とデータへのアクセス）の許可があるときだけ効く。**
受け付けない間（ロック中も）は何も起きない（XR には知らされない）。

手（Android XR のネイティブの窓と同じ作法）:

| 操作 | Mac では |
|---|---|
| 中身を指す | Mac のカーソルがそこへ動き、端末では指している先に矢印が出る。指さなくなったら離れた状態になる |
| つまんで、動かさず（遊びの内）すぐ離す | 左クリック（つまんだ位置） |
| つまんで、長押しの前に遊びを超えて動かす | スクロール。中身が手に付いてくる向きで、Mac のカーソルはつまんだ位置に留まる |
| つまんだまま動かさず 0.5 秒 | 「構えた」。カーソル（矢印）の縮みが解けて塗りが青になる |
| 構えてから動かして離す | 左ドラッグ |
| 構えてから動かさずに離す | 右クリック（つまんだ位置） |

- 設定「画面操作に手を使用する」を OFF にすると、手の指す・つまむは Mac へ届かない（マウスは今までどおり）。板のフチでの移動と角での拡縮は手でも効く
- 遊びは、つまんだ瞬間のレイと今のレイの角度（`XrBoardPinch.SlopDegrees`）で決める。板の大きさや距離に依らない
- 押している間に板の外へ出ても、位置は板の端に寄せて送り続け、離れたは離してから送る。レイが板の平面と交わらないフレームは最後の位置を保つ
- 追跡が外れたつまみはクリックにしない。ドラッグ中だったボタンだけ離す

マウス（Aura に繋いだトラックパッド付きキーボードなど）:

- 遊びも長押しも無い。左ボタン・右ボタンをそのまま送り、押したまま動かせばドラッグ
- 中身の上でどれかのボタンを押したら、全部離すまで操作を担う（板も他の対象も動かさない）。右ボタンは中身の外では何もしない
- ホイールは、中身を指している間のスクロールになる。ノッチをピクセルに直す量と向きの符号は `XrBoardWheel` の定数

送信は `ScreenReceiver.java` の専用スレッドが書く（Unity のメインスレッドではソケットに書かない）。位置だけの更新は最新へ畳み、
ボタンの変わり目（押した・離した位置）と離れたとキーは落とさず、スクロールは同じ位置なら足し合わせる。

キーボード:

- 物理キーボードのキーを、Activity の `dispatchKeyEvent` で読み、スキャンコード（Linux のキーコード）のまま送る（Input System は通らない）。
  Mac が物理的な位置で変換する。送り先は、最後に操作した板（新しく出た板を含む。中身の押下・スクロール・フチや角や辺のつまみ）のウインドウ。その板が消えたら、残った板のうち最後に送り先だったもの
- **送って Android に渡さないのは、映像がある間・入力欄が開いていない・物理の英字キーボード（仮想でない）・システムのキー（音量・Back・Home など）でない・スキャンコードが 0 でない、の押下。**
  それ以外は今までどおり Unity / Android に渡る。押下を送ったキーの解放は、入力欄が開いた後でも必ず送る
- リピートは Android が作るものを、そのまま押下として送る
- PIN と接続先の入力欄（`TouchScreenKeyboard`）が開いている間は、物理キーボードのキーも入力欄へ入り、Mac へは送らない。
  キーボードを引っ込めたら、その時点の文字で確定して入力を終える（入力欄は残さない）
- Activity のフォーカスが外れたら、押しているキーを全部離す（メニューを開いたときなど、解放が届かないことがある）
- 修飾キーの押下・解放と、フォーカスが外れてまとめて離したことは logcat に書く（押されたまま残る原因を追うため。修飾キー以外は書かない）
- **Mac の ⌘ は、端末のキーボードの左 Alt（⌥ の位置）で打つ。⌥ は右 Alt だけになる。** Aura では Meta（アクションキー。⌘ の位置）をシステムが取り、
  押すとホームが開いてアプリには届かないため。左 Alt+Tab（⌘Tab）も Android のアプリの切り替えに取られる。
  Android の設定「物理キーボード → 修飾キー」でアクションキーを Ctrl にすると、⌘ の位置のキーもアプリへ届き、Mac では ⌘ として入る（⌘Tab も届く）
- Mac が受け付けるかどうか（設定・許可・ロック）はマウスと同じ。Mac に変換表の無いキー（Fn など）は送られたうえで Mac で捨てられる

端末のマイクも、繋がっている間は共有していなくても Mac へ送れる（Mac の会議アプリのマイクとして使える）。送るかどうかは Mac が決め、XR 側に設定は無い。

- Mac が初めてマイクを求めたとき、マイクの許可（`RECORD_AUDIO`）のダイアログが出る。**ダイアログがフォーカスを奪うので接続はいったん切れ、繋ぎ直す。**
  許可を求めるのは起動ごとに 1 回で、拒否したらトーストで知らせ、その起動の間は求め直さない
- 送っている間は、板の右上の角の外に赤い点が出る。Mac で使っているアプリが共有中の画面の上にないとき、または板が無い間は点を出さず、トーストだけ出す
- 送り始めたときと止めたときにトーストが出る。アプリを離れて接続が畳まれたときも止まる
- 録音は通話向け（`VOICE_COMMUNICATION`）で、端末のノイズ抑制とエコー除去が掛かる。この経路は小さく録れるので、符号化の前に一定の倍率で持ち上げ、上限の手前はなめらかに抑える（`ScreenReceiver.java` の `MIC_GAIN`）
- 遅れを溜めないので、詰まった分は捨てる。マイクの失敗は映像を止めず、そのセッションのマイクだけ止める

★ Mac の証明書が変わると「すべての設定をリセット」するまで繋がらない（端末は最初の接続で覚えた証明書以外を拒否する）。

なぜこの形か・検証の結果は [`mascot-android-xr.md`](./knowledge/mascot-android-xr.md)「Mac の画面を XR 側に出す」、
契約は [`protocol.md`](./protocol.md)「画面の配信」。

### Android 側の必須設定

`AndroidManifest.xml` に最終的に要るもの（`INTERNET` / `RECORD_AUDIO` / `usesCleartextTraffic` 以外はビルド時に
`com.unity.xr.androidxr-openxr` が注入し、手で書かない）:

- `<uses-permission android:name="android.permission.INTERNET" />`
- `<uses-permission android:name="android.permission.RECORD_AUDIO" />`（Mac へマイクの音を送るため。`AndroidManifestPostProcessor` が足す）
- `<application android:usesCleartextTraffic="true">`（`ws://` と `http://` のため）
- `<property android:name="android.window.PROPERTY_XR_ACTIVITY_START_MODE" android:value="XR_ACTIVITY_START_MODE_FULL_SPACE_UNMANAGED" />`
- `<uses-feature android:name="android.software.xr.api.openxr" android:required="true" android:version="0x00010001" />`

接続先の手動入力（`settings.json` の `connection.serverUrl` / `configure-android.sh`）と、
ペアリング（4桁 PIN。XR は設定パネル、XR なしはダイアログ）はすでに入っている。mDNS によるサーバー自動検出（`NsdManager`）は接続先が空でトークンがあるときに働き、
追加のパーミッションは要らない。

[公式のプロジェクトセットアップ手順](https://developer.android.com/develop/xr/unity/setup)に従うこと。

### エミュレータでの検証

実機がなくても Android XR Emulator で Full Space・空間固定・発話まで確認できる。

1. **Android Studio Canary** を入れる（必須） — [Install and configure Android Studio for XR](https://developer.android.com/develop/xr/jetpack-xr-sdk/get-studio)
2. SDK Manager から `Android XR ARM 64 v8a` イメージを入れる
3. Device Manager で **XR Glasses** フォームファクタの AVD を作る

起動は `~/Library/Android/sdk/emulator/emulator -avd XR_Glasses`。`XR_Glasses`（光学シースルーの
模擬）を使うこと（→ [`mascot-android-xr.md`](./knowledge/mascot-android-xr.md)）。
ヘッドセット（ビデオパススルー）で確かめるときは、**XR Headset** フォームファクタの AVD を
**Google Play XR API v3** のイメージで作る（v1 は systemui が ANR する）。

### 実機（XREAL Aura）で確かめた前提

| 項目 | 結果 |
|---|---|
| Android XR の対応 | Full Space で動く。部屋を透かす blend mode（ADDITIVE / ALPHA_BLEND）があり、ALPHA_BLEND を使う |
| Full Space の間、レンズ越しに Mac の実画面が読めるか | 読める |
| Aura を Mac の外部ディスプレイとして**同時に**使えるか | **使えない。** 外部ディスプレイの機能は別のアプリで、開くとマスコットが隠れる。Mac の画面は自前の配信で板に映す（→ [`mascot-android-xr.md`](./knowledge/mascot-android-xr.md)「Mac の画面を XR 側に出す」） |
| クライアント側にエンジンを置かずに音が出るか | 出る（サーバー合成） |
| MToon の描画 | 確かめていない。Android では UniUnlit に差し替えている（→ 同「Android では MToon10 を UniUnlit に差し替える」） |
| spring bone / expression の負荷 | 測っていない |

詳細と測定条件は [`mascot-android-xr.md`](./knowledge/mascot-android-xr.md)「XREAL Aura 実機で確かめた前提」。

## 踏んだことの索引

| 症状・調べたいこと | ファイル |
|---|---|
| ビルドが落ちる / 通ったのに反映されない / テストが嘘をつく / シェーダーが真っ黒・ピンク / asmdef が解決しない / Unity の版を変えたい / CPU が張り付く | [`mascot-unity.md`](./knowledge/mascot-unity.md) |
| 透過しない / 窓の位置と大きさがおかしい / クリックが透けない・透けたまま / ドラッグで壊れる / Dock に出てしまう / ミュートが効かない | [`mascot-desktop.md`](./knowledge/mascot-desktop.md) |
| 右クリックが取れない / 大きさが反映されない・戻る / 設定ファイルの読み直し / XR の設定パネルの挙動 / 設定窓（ChatterAgent）のスライダーやファイル選択 | [`mascot-settings.md`](./knowledge/mascot-settings.md) |
| モデルが映らない・背中が映る・小さい / 表情が変わらない / まばたき / 視線が合わない / モーションが T ポーズになる・固まる / 髪が流れる | [`mascot-vrm.md`](./knowledge/mascot-vrm.md) |
| 音が出ない・途切れる / 口が合わない / オーディオデバイスを掴んだまま / 接続が切れる / ack が届かない / 終了時に取りこぼす / JSON のパースがおかしい | [`mascot-speech.md`](./knowledge/mascot-speech.md) |
| Android でビルドが通らない / 白飛びする / LAN で繋がらない / XR で何も映らない・位置がおかしい / 背景が黒い / つまめない / 歩かない・歩行範囲の円が出ない / 設定パネルが開かない・行が見えない・呼び出し口が出ない・消えない / 手のひらメニューが向きを拾わない / 髪が固まる（大きさの変更） | [`mascot-android-xr.md`](./knowledge/mascot-android-xr.md) |
