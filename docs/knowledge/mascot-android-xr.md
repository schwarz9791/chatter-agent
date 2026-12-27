# Android / XR で踏んだこと

基本設計・構成・コマンドは [`../mascot.md`](../mascot.md)。ここは**実装で踏んだことだけ**を残す。

## プラットフォームを絞る

★ **UniWindowController の macOS ネイティブプラグインを Android ビルドに混ぜない。** XR ローダーは
Android にだけ割り当てる（→「XR（Full Space）」）。
**Plugin Inspector で絞る手は git 参照のパッケージには効かない**（→ 下の「同梱プラグインはビルド時の
delegate で外す」）。

[#97](https://github.com/schwarz9791/chatter-agent/issues/97) で **Android（XR なし）のビルドが通っている。**
Unity 同梱の SDK / NDK / JDK だけで足りる（外部の SDK 設定は要らない）。
初回は約6分、差分ビルドは約1分、APK は約 68MB（2026-09-13 実測）。
XR 自体は [#99](https://github.com/schwarz9791/chatter-agent/issues/99)、接続先の恒久化は
[#98](https://github.com/schwarz9791/chatter-agent/issues/98)、実機で確かめた前提は
下「XREAL Aura 実機で確かめた前提」。

★★ **`-buildTarget Android` はアクティブなビルドターゲットを Library に残す。** その後
`test.sh` / `build.sh` を明示無しで開くと Android のまま動き、EditMode テストが Android の
`#if` でコンパイルされたり、`build.sh` が `BuildPlayer` の中で切り替えと再インポートを待ったりする。
`test.sh` は `--` 以降で `-buildTarget OSXUniversal` を Unity へ転送して踏まないようにしている。
`build.sh` は `unity build --target StandaloneOSX`（**`unity build` は `OSXUniversal` を
ビルドターゲットとして受け付けない**——渡すと `Invalid build target "OSXUniversal"` で弾かれる）。

### Android では MToon10 を UniUnlit に差し替える

VRM の読み込み直後、`VrmStage.Adopt` が `VrmMaterialCheck.Inspect` の後に
`UnlitFallbackPolicy.AppliesTo(Application.platform)`（Android のみの許可リスト）で判定し、
真なら `UnlitFallback.Apply`（`Assets/ChatterMascot/Vrm/`）が全マテリアルを
`UniGLTF/UniUnlit` へ差し替える。理由は MToon10 の陰影計算が Android で白飛びするため
（原因は未特定 → [#110](https://github.com/schwarz9791/chatter-agent/issues/110)）。
テクスチャと色は unlit 化前に読み直しているので正しく出るが、陰影・アウトライン・
リムライトは失う（表情には影響しない）。実機（XREAL Aura）で MToon10 が正しく出るかは
確かめていない（[#100](https://github.com/schwarz9791/chatter-agent/issues/100) は計測を省いて閉じた）。

### Player Settings は `AndroidPlayerSettings.FixAll` が書く（1回走らせてコミット）

| 項目 | 値 | なぜ |
|---|---|---|
| アプリケーション ID | `tech.sukima.chattermascot` | ★ **Android はハイフンを許さない**（Java のパッケージ名規則）。Standalone は `tech.sukima.chatter-mascot` のまま |
| minSdk | 30 | 動いている Android XR サンプルの値 |
| `ForceInternetPermission` | オン | Unity が `INTERNET` を書く根拠 |
| `insecureHttpOption` | `AlwaysAllowed` | ★ 下記 |
| targetSdk | 36（固定） | Automatic は**エディタが同梱する最新の platform** に解決される（6000.3.28f1 は platform 37 も同梱するので、Automatic のままだと 37 になる）。★ **37 から `ACCESS_LOCAL_NETWORK` がランタイム権限になる**ので、37 以上には宣言とランタイム要求が要る（→ 下の「ネットワークまわりの根拠と未着手」）。`AndroidTargetSdkCheck`（`IPreprocessBuildWithReport`）が Automatic と 37 以上でビルド前に止める。後処理で止めても APK は書き出されるため（→ 下の「マニフェストは静的に置かず…」） |

★ **`insecureHttpOption` は Unity 自身の門で、Android の `usesCleartextTraffic` とは別物。**
`UnityWebRequest` は既定で http を拒むが**ループバックだけは例外**。LAN のホストへ http で
繋ぐ経路（[#98](https://github.com/schwarz9791/chatter-agent/issues/98)。→ 下の「LAN 接続」）
があるので、`AlwaysAllowed` にしてそちらも通している。これが無いと**音声の GET だけ**が落ちる。

### マニフェストは静的に置かず、Gradle 生成後に注入する

`Assets/Plugins/Android/AndroidManifest.xml` は無い。`AndroidManifestPostProcessor`
（`IPostGenerateGradleAndroidProject`。`path` は unityLibrary のルートで、
`src/main/AndroidManifest.xml` を `XDocument` で編集する）が `INTERNET` と
`<application android:usesCleartextTraffic="true">` を保証し、起動 Activity を自前のサブクラスへ
差し替える（→ 下の「起動 Activity は…」）。冪等で、失敗したら
`BuildFailedException` でビルドを止める（注入漏れを成功扱いにしないため）。★ **Unity は後処理が
`BuildFailedException` を投げても APK を出力先へ書き出してから `Failed` を返す**（`usesCleartextTraffic` の
無い APK が残ることを確かめた）ので、`build-android.sh` は失敗したら成果物を消す。静的な1枚を置かないのは、
[#99](https://github.com/schwarz9791/chatter-agent/issues/99) の
XR パッケージも同じフックで同じマニフェストへ注入してくるので、「最終形を決める仕組み」を1つに保つため。

★★ **Unity 6000.3 は `INTERNET` を自分で書く（`ForceInternetPermission`）が、`usesCleartextTraffic` は
書かない。** Gradle がマニフェストを作り直したビルドで `[Build] AndroidManifest.xml: added usesCleartextTraffic`
が出た。後処理は保険ではなく**必須**。

確認は APK を直接読む（`aapt2` は Editor の `PlaybackEngines/AndroidPlayer/SDK/build-tools/<ver>/` にある）:

```bash
aapt2 dump xmltree Build/ChatterMascot.apk --file AndroidManifest.xml
```

★ `MacPostBuild` は plist に `XDocument` を禁じている（DOCTYPE の問題）が、`AndroidManifest.xml` に
DOCTYPE は無いので `XDocument` でよい。

### ★★ 起動 Activity は GameActivity のサブクラスにして、`onDestroy` で自分のプロセスを殺す（[#156](https://github.com/schwarz9791/chatter-agent/issues/156)）

**Unity 6 の GameActivity 入口は、destroy でプロセスを終わらせない。** `UnityPlayer.destroy()` は
`cleanupResourcesForDestroy()` → `unloadNative()` だけで、`Process.killProcess` を呼ぶ `kill()` の呼び出し元は
従来の Activity 入口（`UnityPlayerForActivityOrService`）だけ（`unity-classes.jar` を `javap` で確かめた）。
Unity は `Starting Idle Loop` に入ってネイティブのメインを抜けないので、**GameActivity の `onDestroy` は
戻ってこない**（UI スレッドごと止まる）。

普段はシステムがプロセスを殺すので表に出ない。表に出るのはタスク一覧の **Clear all** で:

1. Activity を pause → stop → destroy で畳ませ、猶予ののち `Destroy timeout of remove-task, attempt to kill Task`
   で kill しに行く
2. **このとき Activity がまだ STOPPED でなければ kill を見送る**（`Killing … remove task` が続かない）
3. 残ったプロセスは約10秒でキャッシュ済みアプリのフリーザーに凍結される（`ActivityManager: freezing <pid>`）
4. 次の起動は新しいプロセスを作らず、この抜け殻に Activity を作り直す。`dumpsys activity activities` では
   `state=RESUMED` なのに `reportedDrawn=false` で、ホーム環境の中央にスピナーが出続ける。
   **`am force-stop` で戻る**（エミュレータの再起動は要らない）

stop が猶予に間に合うかは負荷次第の競争。Android XR エミュレータ（`XR_Glasses`、API 34）での実測
（2026-09-29）: 猶予は `APP_CMD_PAUSE` から 1.3〜2.0 秒。kill された回は PAUSE → `APP_CMD_STOP` が
1.4〜1.9 秒、見送られた回は 2.4〜3.5 秒だった。モデルの同期の直後など、重い回ほど踏みやすい。

**手当て**: `ChatterMascotGameActivity`（`Assets/Plugins/Android/`）の `onDestroy` で、
`super.onDestroy()` を呼ばずに `Process.killProcess(myPid())`。`AndroidManifestPostProcessor` が
起動 Activity の `android:name` をこれへ差し替える（`UnityPlayerGameActivity` という名前で探す。Unity の目印
`unityplayer.UnityActivity` の meta-data で探すと、入口を Activity と GameActivity の両方にしたとき、先に並ぶ
`UnityPlayerActivity` を取り違える）。Unity の終了処理（OpenXR セッションの破棄、`wantsToQuit` での ack の
送り切り）は飛ぶが、システムが kill する普段の経路でも途中で切られている。`am stack remove`（終了処理を通らず即 kill）でも
再起動は正常だった。手当ての後、負荷をかけた Clear all で kill が見送られた回でも、
`ChatterMascot: onDestroy: terminating process` の直後にプロセスが消え、次の起動は正常に上がった。

★ **XR Management が同じ GameActivity 名の宣言を別に足す。** XR Management
（`AndroidManifestProcessor`）は入口の設定を見て、`com.unity3d.player.UnityPlayerGameActivity` を
直書きした子要素なしの `<activity>` を `xrmanifest.androidlib` に足す。名前を差し替えた後は
マージで1つにまとまらないので、マージ後のマニフェストに孤立した宣言として残る（exported でも
intent-filter 持ちでもないので今は無害）。`IAndroidManifestRequirementProvider` で activity の下に
要素を足す XR feature を有効にすると、その要素は起動 Activity ではなくこちらに付く。feature を
増やすときに見直す。

効かなかった手当て（同じ罠を踏まないため）:

| やり方 | 結果 |
|---|---|
| `super.onDestroy()` の**後**で kill | `super` が戻らないので実行されない |
| `onUnityPlayerUnloaded` / `onUnityPlayerQuitted` で kill | この経路では呼ばれない |
| 別スレッドで時間差の kill | プロセスごとフリーザーに凍結され、スレッドが起きられない |

#### ★ 確かめ方: `am stack remove` では再現しない

`am stack remove <taskId>` は待たずに即 kill する別経路なので、この競争が起きない。本物の Clear all は
adb から押せる:

```bash
adb shell input keyevent KEYCODE_APP_SWITCH     # タスク一覧を開く（開いているときに送ると閉じる）
adb shell input keyevent KEYCODE_TAB            # フォーカスが overview_clear_all に当たるまで
adb shell uiautomator dump /sdcard/ui.xml       # focused="true" の resource-id で確かめる
adb shell input keyevent KEYCODE_ENTER
```

- Tab でフォーカスが `Recents` から動かなくなったときは、エミュレータの入力をマウス・キーボードモードに
  切り替えたら動いた
- 見送られる側を確実に踏むには、ゲスト内で busy loop を回して負荷をかける
  （`adb shell 'nohup sh -c "while :; do :; done" >/dev/null 2>&1 & echo $!'` を6本。止めるときは控えた pid を `kill`）
- 開発者オプションの「アクティビティを保持しない」（`always_finish_activities`）は、このイメージでは
  ホームへ戻っても destroy が来ず、代わりにならない

### シーンに焼かれたデスクトップ限定コンポーネントはビルド時に剥がす

`AndroidSceneStripper`（`IProcessSceneWithReport`。Android のときだけ。`report == null` は
Play Mode なので何もしない）が、コンポーネントの型が属するアセンブリの asmdef が Android を
含まなければ外す。判定は `AsmdefPlatformFilter`（Unity の規則をそのまま写した純粋関数）:
`includePlatforms` が非空ならホワイトリスト → そうでなく `excludePlatforms` が非空ならブラックリスト →
どちらも空なら含む → **読めなければ残す**。型の決め打ちリストではないので、デスクトップ限定
パッケージが増えてもこのクラスは変えない（→ [`mascot-unity.md`](./mascot-unity.md)「デスクトップ限定アセンブリの
`MonoBehaviour` をシーンに置かない」）。

`Mascot.unity` で外れるのは `UniWindowController/UniWindowController`（空になった GameObject ごと）と
`ModelAnchor/ModelPlaceholder/UniWindowMoveHandle`。ログは
`[Build] Removed components unsupported on Android:` で始まる。

★★ **GameObject を消すのは「このパスで空にしたもの」だけ。** `Main Camera/GazeTarget` は仕様として
Transform しか持たない空オブジェクトで、初版は「空だから」と消していた（`VrmCharacter` が実行時に
作り直すので実害は無かったが、意図して置いたものを巻き込む規則は誤り）。

★ ログが出るのは Unity がシーンを実際に処理し直したときだけ。差分ビルドでは出ないことがある。

### 同梱プラグインはビルド時の delegate で外す（`PluginImporter` は書けない）

`com.kirurobo.uniwinc` は `LibUniWinC.dll` を x86 / x64 の2本同梱していて、どちらも既定で
「Any Platform」。そのまま Android をビルドすると
`Cannot include plugin '…LibUniWinC.dll'… since plugin with the same name and architecture was already added`
で落ちる。

★★ **git 参照のパッケージは読み取り専用で、`PluginImporter.SetCompatibleWithAnyPlatform` +
`SaveAndReimport` は成功したように見えて永続化されない**。`BuildScript.BuildAndroid` は
`ExcludeDesktopWindowPluginsFromBuild()` で `PluginImporter.GetAllImporters()` を舐め、
`Packages/com.kirurobo.uniwinc/` 配下の3件（`.bundle` / x64 dll / x86 dll）に
`SetIncludeInBuildDelegate(_ => false)` を掛ける。**その1回のビルド呼び出しの間だけ**効き、
メタファイルは触らない。GUID やパスは決め打ちしない（`Library/PackageCache` のパスは
リビジョンハッシュを含む）。

### アイコン

`IconSettings.FixAll` は Android にも `IconKind.Application` で登録する。★ **`IconKind.Legacy` は
存在しない** —— `Application` を渡すと Inspector の「Legacy」枠に入る。Android 側はサイズ一覧が
空でも落とさない。

★★ **Adaptive も登録する。** Legacy しか無いと、ランチャーは絵を縮めて白い下地に収める
（XR の丸いランチャーでは余白になって出る）。Adaptive は `PlatformIconKind`
（`AndroidPlatformIconKind.Adaptive`）の API で、前景・背景の2層を各枠に渡す。

- **前景**: 「アイコン全体」の構図の書き出しの四方に透明を足し、中央 72/108 に収める。層は 108dp で、
  マスクが見せるのは中央 72dp だけ。
  丸いマスクでは 72dp の正方形の四隅は削られるので、欠けると困るものは直径 66dp の円に入れる。
- **背景**: 全面に敷く。

★ **アイコンの変更は `adb install -r` では見えない。** XR のホーム（`com.android.systemui/.xr.home`）は
上書きインストールの後も古いアイコンを出し続ける。確かめるときは一度アンインストールしてから入れる
（アプリのデータ —— ペアリングのトークンや設定 —— も消える）。

### 音は Unity 内蔵オーディオのまま

`BuildAndroid` は `Disable Unity Audio` を切り替えない。コミットされている `m_DisableAudio: 0` が
Android の出荷値そのもの（→ [`mascot-speech.md`](./mascot-speech.md)「無音時にオーディオ出力デバイスを掴まない」）。
`scripts/build-android.sh` に `AudioManager.asset` の trap は無い。
IL2CPP の作業ディレクトリ `.utmp/` は `.gitignore` 済み。

### 端末に1行出す（Toast）は JNI 直呼び。`CharSequence` に C# の `string` をそのまま渡せる

`Ui/DeviceToast` が `android.widget.Toast` を `AndroidJavaClass` 経由で叩いている。リポジトリで
唯一の JNI 呼び出し。

★ **Java 側の宣言は `makeText(Context, CharSequence, int)` で、Unity が C# の `System.String` から
導出する signature は `Ljava/lang/String;`。それでも通る。** Unity の `AndroidJNIHelper.GetMethodID`
が、導出した signature で引けなかったときに**リフレクションで互換メソッドを探しに行く**ため。
世に出回る Unity の Toast 例が軒並み `new AndroidJavaObject("java.lang.String", message)` で
包んでいるが、**包まなくてよい**（エミュレータ `XR_Glasses` / API 36 で表示を確認。2026-09-21）。

★★ **ただし「静かに失敗しうる呼び出し」であることは変わらない。** メソッド解決に失敗しても
例外は `Debug.LogWarning` に落ちるので、**端末上では「何も出ない」としか見えない。** signature の
読みだけでは可否を決められないので、**実機で一度も鳴らしていない JNI 呼び出しを足さないこと。**

★ 折り返しは**文面のリテラルに `\n` を書く。** 「。」で機械的に折る形にすると、切りたくない文まで
巻き込む——切る位置は文面ごとに違う。

### 検証時の接続

`scripts/run-android.sh` が `adb reverse tcp:8570 tcp:${CHATTER_AGENT_PORT:-8570}` を張るので、
既定のまま実行すれば `MascotRunner` の既定 `ws://127.0.0.1:8570` のままで Mac のサーバーに届く。

★ **これはサーバーから見るとループバック接続。** トークンの経路を確かめたいときは使わないこと
（→ 下の「LAN 接続（#98）」）。

★★ **1つのランタイムルートに繋ぐクライアントは1台**（→ [`protocol.md`](../protocol.md) の
「クライアント側の責務」6）。デスクトップのマスコットが常用のサーバーに繋がっている間に Android を
確かめるなら、**別のランタイムルートで別のサーバー**を立て、`run-android.sh` に同じポートを渡す。
合成エンジンは共有でよい:

```bash
cd core
XDG_CONFIG_HOME=/tmp/cm-android CHATTER_AGENT_PORT=8571 \
  CHATTER_AGENT_TTS_URL=http://127.0.0.1:10101 npm run start:server
cd ../chatter-mascot
CHATTER_AGENT_PORT=8571 ./scripts/run-android.sh
```

発話を流すには hook と同じ形の payload を `<runtime>/spool/<message_id>.0.json` に置き、
同じ環境変数で `core/dist/chatter-agent-speak.mjs`（`core/` で `npm run build`）を走らせる:

```json
{"session_id":"…","hook_event_name":"MessageDisplay","turn_id":"…","message_id":"…","index":0,"final":true,"delta":"…"}
```

### LAN 接続（#98）

ビルドし直さず、`settings.json` を書き換えるだけで Android から Mac の
`chatter-agent-server` に繋がる。

#### 設定ファイルの置き場と優先順位

| 環境 | 置き場所 | 解決 |
|---|---|---|
| デスクトップ | `{RuntimeDirectory}/mascot/settings.json`（`~/.config/chatter-agent/mascot/settings.json`。`window.json` と同じディレクトリ） | `SettingsLocation.Resolve` |
| Android | `Application.persistentDataPath/settings.json` | 同上 |

繋ぎ方・接続先・トークンは `connection` セクションに持つ。

```json
{ "connection": { "mode": "custom", "serverUrl": "ws://192.168.1.10:8570", "token": "…", "customToken": "…", "tailscaleUrl": "" } }
```

優先順位は **`-serverUrl`（起動引数）＞ `connection.mode` の接続先（`custom` は `serverUrl`、`tailscale` は
`tailscaleUrl`）＞ 探索（`lan`、Android かつ `connection.token` が空でない）＞ `[SerializeField]` の既定**
（`MascotRunner.ResolveServerUrl`）。`custom` で `serverUrl` が空、`tailscale` で `tailscaleUrl` が空のときは
`lan` と同じに動く。`lan` は `serverUrl` を見ない（指定した接続先を覚えたまま、LAN へ戻せる）。
`mode` が無い・知らない値のときは、`serverUrl` が空なら `lan`、入っていれば `custom` と読み、`custom` と読んだときに
`customToken` のキーが無ければ `token` を写す。以前の `configure-android.sh ws://…` のファイルが、更新後も同じ先へ
同じトークンで繋ぎ続けるための規則。キーがあって空のときは写さない。
探索は `NsdManager` で DNS-SD の `_chatter-agent._tcp` を探す（`ServerDiscovery.java`。サーバーは
非ループバックで待ち受けているときだけ広告し、インスタンス名は Mac のホスト名）。
トークンを条件にするのは、非ループバックの接続にトークンが要るため。トークンが無ければ従来どおり既定
（`adb reverse` の経路は `connection` が空であることに頼る）。見つかるまで探索を一定間隔で張り直し続け（解決の失敗や後から起動したサーバーも拾う）、ループバックへは
倒さない。繋がらない状態が続けば端末の通知で知らせる（接続先はペアリングと繋ぎ方の切り替え以外では起動中固定。通知は使う人が打てる手——
サーバーの起動状態の確認とアプリの再起動、トークンが無いときはペアリング——だけを言い、トークンの不一致の可能性はログにだけ出す）。複数の Mac が見つかったら最初に解決できた1台に繋ぐ。パーミッションは足さない。

トークンは `connection` からしか読まない
（起動引数は無い）。**`-serverUrl` で接続先を上書きしたときは、どのトークンも使わない**
（別のホストへトークンを送らないため）。トークンが要る接続先は `connection` で指定する。

★★ **トークンは接続先と対になる値なので、`custom` だけ専用の `customToken` を持つ。** 指定した接続先へ Mac の
`token` を送ると、別のホストへ資格情報を渡すことになる（`-serverUrl` で `token` を使わないのと同じ理由）。
`tailscale` は同じ Mac へ別の道で繋ぐだけなので `token` を共用する。接続先を替えたら `customToken` を空にする
（設定パネルが前と違う URL を受け付けたとき）。`configure-android.sh ws://…` は `token` と `customToken` の両方へ
書く（`custom` で使うのは `customToken` だけ。`token` は `lan` に戻したときのために残す）。`tailscaleUrl` は空にする
（別の Mac のアドレスを残さない。次に繋がったときに端末が覚え直す）。`lan` でペアリングしてトークンが替わったときも同じ理由で捨てる
（同じトークンなら同じ Mac なので残す）。

★★ **どちらも `Awake` で**、専用のストアを作らず**起動時に1回だけ**読む（探索のときだけ、
接続先が決まるのが見つかった後になり、その時点で `BeginSession` が走る）。ファイルを
書き換えても**次回の起動まで反映されない** —— 接続を1回きり捕まえる設計（`MascotRunner.ServerUrl`
の doc）を保つため。**例外はペアリングと設定パネルの繋ぎ方の切り替え（`MascotRunner.ApplyConnection`）だけ**で、成功するとアプリを再起動せず `MascotRunner.Reconnect` で
その場で繋ぎ直す（受け取ったトークンは、ファイルの読み直しではなく呼び出し側が渡す）。採用した出どころ（起動引数 / 設定ファイル / 既定）とトークンの有無はログ（デスクトップは
Player.log、Android は `adb logcat -s Unity`）に出る。

#### Mac 側の準備

サーバーを `host: 0.0.0.0` で起動しないと、Android からは繋がらない（既定はループバックのみ。
具体的な LAN IP で bind すると、同じ Mac の player やマスコットから繋げなくなる。→
[`protocol.md`](../protocol.md) の「セキュリティ」）。

```bash
CHATTER_AGENT_HOST=0.0.0.0 npm run start:server
```

起動ログに LAN からの接続先候補（`Candidate addresses for LAN connections` の下に `ws://<LAN IP>:<port>`）とトークンファイルの**パス**が出る
（値そのものは出ない）。

#### `configure-android.sh`

```bash
./scripts/configure-android.sh                          # mode = lan・serverUrl を空・token を書く（端末が mDNS で探す）
./scripts/configure-android.sh ws://192.168.1.10:8570    # 接続先を明示（mode = custom。customToken と token の両方へ書く）
./scripts/configure-android.sh --no-restart              # 端末側のアプリを再起動しない
```

接続先を省略すると `connection.serverUrl` は空になり、IP やポートは組み立てない。
mDNS が通らない環境では接続先を明示する。

トークンは `${XDG_CONFIG_HOME:-$HOME/.config}/chatter-agent/server.token` から読む
（先にサーバーを起動しておくこと）。端末側の `settings.json` は `adb pull` → `connection` だけ
差し替え → `adb push` するので、共有キー（音量・ミュートなど）は消えない。

★ 別ルートの検証用サーバー（`XDG_CONFIG_HOME` を変えて立てたもの）に繋ぐときは、
`configure-android.sh` を呼ぶときにも**同じ** `XDG_CONFIG_HOME` を渡すこと。揃えないとトークン
ファイルの場所がずれ、常用のサーバーのトークンを書いてしまう。`CHATTER_AGENT_PORT` は読まないので、
接続先を明示するときはポートを URL に書く。

★★ **`adb reverse`（`10.0.2.2` 経由を含む）は、サーバーから見るとループバック接続になる。**
ループバックはトークンを免除されるので、トークン無し・誤りのどちらでも繋がってしまい、
トークンの経路を検証したことにならない。トークンを確かめるときは端末の実 IP から
Mac の LAN IP へ接続する経路（`configure-android.sh` が書く経路）を使うこと。

#### ペアリング（4桁 PIN）

XR の設定パネルから `configure-android.sh` なしでトークンを受け取る手順（契約は
[`protocol.md`](../protocol.md)「ペアリング」、操作は [`../mascot.md`](../mascot.md)「ペアリング（サブページ）」）。

- ★ **端末が叩くのは `POST /v1/pairing/claim` だけ。** 発行はループバック限定で、LAN の端末には見せない
- ★ **保存するのはトークンだけで、接続先は書かない。** 書くと次回から mDNS を使わなくなり、
  Mac のアドレスが変わったときに固定した古い先へ繋ぎ続ける。**保存先は繋ぎ方で変わる**——`custom`（接続先あり）は
  `customToken`、`lan` / `tailscale` は `token`。送り先も繋ぎ方で決まり（`custom` は `serverUrl`、`tailscale` は
  `tailscaleUrl`、`lan` は探索）、`lan` は `serverUrl` を見ない
- ★ **探索で見つかったとき、セッションがもう始まっていれば `BeginSession` ではなく `Reconnect` で繋ぎ直す。**
  `BeginSession` はセッションにつき1回。繋ぎ方を `lan` へ戻すと今のクライアントを外して探索をやり直すため、
  始まっているセッションへ探索の結果が届く
- ★ **ペアリングの探索（`_pairingDiscovering`）が走っている間は、繋ぎ方の切り替えから Java 側の探索を触らない。**
  `ServerDiscovery` は static で `stop()` が相手の探索も止めるので、ペアリングの探索が終わるときに張り直す
- ★ **探索は `MascotRunner` の中だけで走らせる。** `ServerDiscovery` は1つしか動かせず、ペアリング用に
  別の呼び出し口を作ると起動時の探索と取り合う
- ★ **サブページにしたのはパネルの高さ上限のため。** 本体に4桁の入力を足すと、パネル全体が縮んで他の行が読めなくなる

#### Tailscale のアドレスを覚える

サーバーは `GET /v1/health` の応答に `"tailscale":"ws://100.x.y.z:8570"` を載せる（載らないこともある）。
非ループバックからはトークンが要る（`Authorization: Bearer`。`Origin` は付けない）。

- 呼ぶ時機は、サーバーに繋がった（`ServerConnected` が false → true）とき。送っているトークンが Mac の `token` と
  一致するときだけ聞く（繋ぎ方は問わない。`configure-android.sh ws://<Mac>` のように `custom` で Mac を指していても
  覚えられ、別のホストの `customToken` とは一致しないので聞かない）。待っている間に接続先かトークンが替わったら結果を捨てる
  （再ペアリング後に前の Mac のアドレスを書かない）。見張るのは `TailscaleMemo`（Xr）。
  `XrSettingsBridge.WatchConnection` はパネルを開いている間しか動かないので、別にしてある
- 採るのは文字列で、`ws://` かつホストが `100.64.0.0/10` の IPv4 リテラルのときだけ（`TailscaleClient.Parse`。純粋関数）。
  それ以外・キーが無い・JSON が壊れている・取れなかったときは覚えている値を消さない。`settings.json` の
  `tailscaleUrl` も同じ条件で読み、外れた値は警告して捨てる
- 覚えるまでは設定パネルの繋ぎ方に「Tailscale」を入れない。ホストが Tailscale を使っていれば LAN で一度繋いだ後に
  選べることを note で案内する（使っていないホストでは、いつまでも出ない）
- 失敗はログだけ。使う人が打てる手が無いので、端末への通知は出さない

#### Android で効くキーと効かないキー

`settings.json` の読み込みと反映は `MascotSettingsHost`（`Vrm/`）に一本化されていて（デスクトップは読むだけ、
書くのは XR だけ）、「設定 → シーン」の反映経路（ミュート・音量・待機モーション・視線・瞬き）はデスクトップと
Android で共通。1秒ポーリングで外部変更も拾う。

| キー | Android で効くか |
|---|---|
| `audio.mute` / `audio.volume` | 効く。XR は設定パネルの「ミュート」（`SettingKeys.Mute`）からも切り替えられる。デスクトップは ChatterAgent のメニューとショートカットで操作する |
| `display.frameRate` | **効かない。** XR ではランタイムがフレームペーシングを握り、XR が起動しなかったときはシーンの `targetFrameRate`（`[SerializeField]`）が権威 |
| `xr.distance` / `xr.azimuth` / `xr.feetBelowEye` | 効く（XR が起動したときだけ。起動時に1回だけ読む。→「XR（Full Space）」） |
| `xr.height` | 効く（XR が起動したときだけ）。他の `xr.*` と違い**設定パネルの「大きさ」からその場で変えられる**——起動時の読み込みだけに限らない |
| `character.idleMotion` / `character.cursorGaze` / `character.blink` | 効く（視線は手を追跡できている間だけ追従し、それ以外は自律的な漂いになる） |
| `character.walk`（既定 `true`） | 効く。設定パネルの「歩く」からその場で切り替えられる。デスクトップでは何もしない（歩かないため） |
| `connection.mode` / `connection.serverUrl` / `connection.token` / `connection.customToken` / `connection.tailscaleUrl` | 効く（起動時に1回だけ。`lan` で `token` があれば LAN から探す）。設定パネルの繋ぎ方の切り替えとペアリングが書く値は、その場で繋ぎ直して使う。`tailscaleUrl` はサーバーが教えた値を `TailscaleMemo` が書く |
| `connection.assetSync` | 効く（設定パネルの「モデルとモーションを同期」からも変えられるが、**次回の起動から**——読むのは起動時の1回だけ。パネルの「今すぐ同期」は設定のいまの値を見るので、ON にしたその場で押せる） |
| `character.vrm` | **効かない。** VRM の探索は `AssetEnv.HasUserConfigDirectory` のときだけユーザー段を見るが、Android はこれが `false`（共有ファイルシステムが無い） |
| `audio.muteHotKey` / `ui.hideHotKey` | **効かない。** グローバルショートカットを登録するのは ChatterAgent（macOS）だけで、マスコットは読み飛ばす |

#### 繋がらないときの症状と切り分け

Android のログは `adb logcat -s Unity`。★★ **Android では 401 と「接続を拒否された」が同じ定型文で
始まる。** 見分けるのは内側の例外が付くかどうか —— 401 のときは `ClientWebSocket` の例外に
ステータスがどこにも載らないので、`Token missing or invalid` のヒントは付かない（デスクトップで
ステータスが内側に載る環境なら付く）。

| 症状（ログ） | 原因 | 確かめ方 |
|---|---|---|
| `[Mascot] Connection error: Unable to connect to the remote server`（**内側の例外が付かない**）。サーバー側に `[WS] Rejected unauthorized connection: <端末の IP>`。続くと端末に「サーバーに繋がりません」の通知も出る（通知はトークンに触れない） | トークンが無いか違う（`401`） | 起動ログの `[Mascot] Token: set / not set`。`connection.token` が `server.token` と一致しているか（XR ならペアリングで取り直す。`configure-android.sh` を同じ `XDG_CONFIG_HOME` で撃ち直してもよい） |
| `[Mascot] Connection error: Unable to connect to the remote server → mono-io-layer-error (111)` | 相手のポートが開いていない。サーバーが止まっている、または `host` がループバックのまま | Mac 側の起動ログに `Not reachable from the LAN (host=127.0.0.1)` が出ていないか |
| （未実測）Mac から `curl http://<LAN IP>:<port>/v1/health` は `401` が返るのに、端末からは届かない | macOS のローカルネットワーク許可が拒否されている | システム設定 → プライバシーとセキュリティ → ローカルネットワーク。**この許可は node ではなく起動元のターミナルアプリに紐づく** —— 過去に拒否していると 127.0.0.1 からは繋がるのに LAN からだけ症状が出る |
| （未実測）WS は `Connected` まで進むが、音声の取得だけ失敗する | `insecureHttpOption` が `AlwaysAllowed` になっていない（`UnityWebRequest` だけが掛かる門） | `Edit > Project Settings > Player` の `Configuration > Insecure HTTP Option`。出荷値は `AndroidPlayerSettings.FixAll` が書く |
| （未実測）targetSdk 37 以上で全部繋がらない | `ACCESS_LOCAL_NETWORK` のランタイム許可が要る | targetSdk は 36 に固定で、37 以上はビルドで止めているので、今は起きない（→ 上の `AndroidPlayerSettings.FixAll` の表） |
| `[Mascot] serverUrl: using default ("ws://127.0.0.1:8570")` | 設定が読まれていない。パス違い・JSON が壊れている・`connection.serverUrl` が不正（警告が出る） | `adb shell cat /sdcard/Android/data/tech.sukima.chattermascot/files/settings.json`。`adb reverse` が張られていると既定のままでも繋がってしまい気付かない |
| `[Mascot] serverUrl: no server in settings file, searching the LAN…` のまま `No server found on the LAN`（端末にも通知）。logcat `ChatterMascot` タグの `ServerDiscovery:` に `service found` が出ない | サーバーがループバックで待ち受けていて広告されていない／別のサブネット・VLAN／ルーターがマルチキャストを通さず mDNS が届かない | Mac 側の起動ログで host が `0.0.0.0` か。端末と Mac が同じネットワークか。届かないなら `configure-android.sh ws://<ip>:<port>` で明示する。明示しても繋がらなければ AP のクライアント分離（端末どうしの通信をすべて止める）を疑う |
| `ServerDiscovery: service found` が出るが別の Mac に繋がる／繋がった後 `401` | 複数の Mac が広告していると最初に解決できた1台を使う。トークンはその Mac のものと一致している必要がある | ログの `[Mascot] serverUrl: using <URL> of <名前> found on the LAN` を見る。意図した Mac でなければ接続先を明示する |
| `ServerDiscovery: cannot resolve: … error=…` | 見つけたが名前解決に失敗した（次の探索の張り直しで再び試す） | 同じネットワークか。Mac 側のサーバーを再起動する |
| `[Mascot] serverUrl: using launch argument (…)` | `-serverUrl` が設定より優先されている | 起動引数を外す |
| ペアリング: ChatterAgent の窓に `not_lan` の案内が出て PIN が出ない | server がループバックに bind していて、LAN に出ていない | `config.json` の `host` か `CHATTER_AGENT_HOST` を `0.0.0.0` にして server を再起動する |
| ペアリング: 端末に「サーバーが見つかりません」 | mDNS が届かない（別のサブネット・VLAN、ルーターがマルチキャストを通さない）／server が LAN に出ていない | 端末と Mac が同じネットワークか。server の host が `0.0.0.0` か。届かないなら `configure-android.sh ws://<ip>:<port>` で明示する（AP のクライアント分離なら明示しても繋がらない） |
| ペアリング: 端末に「サーバーが見つかりません」。server のログには `[mDNS] Started advertising` が出ている | ChatterAgent に「ローカルネットワーク」の許可が無い（または許可より前に起動した server のまま）。広告がループバックにしか出ていない | Mac で `dns-sd -B _chatter-agent._tcp local.` の `if` 欄が `1` だけなら届いていない。システム設定 → プライバシーとセキュリティ → ローカルネットワーク で ChatterAgent をオンにし、メニューの「サーバーを再起動」（→ [`../agent.md`](../agent.md)「LAN に公開するとき」）。一覧ですでにオンなのに `1` だけなら、`codesign -dv ChatterAgent.app` の `Identifier` が `tech.sukima.chatter-agent` かを見る（→ [`agent.md`](./agent.md)「「ローカルネットワーク」の許可は署名の識別子とパスで引かれる」） |
| ペアリング: 端末に「PIN が違います（あと N 回）」 | PIN の入れ間違い・古い PIN（発行し直すと置き換わる） | ChatterAgent の窓に出ている最新の PIN を確かめる |
| ペアリング: 端末に「PIN を出し直してください」 | 期限（5 分）切れ、失敗が 5 回に達して `locked`、または未発行 | ChatterAgent の「Android とペアリング…」で出し直す（窓を開き直すか「発行し直す」） |
| ペアリング: 端末に「このサーバーはペアリングに対応していません」 | 古い server（`401` / `404`） | server を更新して再起動する |
| ペアリング: 端末に「サーバーに繋がりません」「サーバーの応答を読めませんでした」 | server が止まっている・LAN の経路が通らない／想定外の応答 | server の起動状態と、同じネットワークか。ログに `[HTTP] Pairing failed: <端末の IP> (<status>)` が出ていれば届いている |
| トークンが無いまま繋がらず、端末に「接続先に繋がりません」が出る（トークンがあるのに固定の接続先へ繋がらないときは「接続先に繋がりません / 繋ぎ方と、サーバーの起動状態を…」） | 接続先で何も応答しない（アドレス・ポートの誤り）。トークンが無いと Android では 401 と到達不能を見分けられないので、固定の接続先（`custom` / `tailscale` / `-serverUrl`）に限り端末が `/v1/health` を1回だけトークン無しで叩き、応答があればペアリングの案内、無ければ接続先の案内に振り分ける（`lan` は既定値のループバックへ倒れているだけのことがあるので、叩かずペアリングの案内を出す）。トーストは Android 12 以降で2行までしか出ないので、文言は2行に収めてある | ログの `[Mascot] Address probe:` の行。アドレスとポートを確かめる |

#### ★★ close フレーム無しで切れた後、Android では `Abort` しないと再接続が止まる

サーバーの `terminate()` など close ハンドシェイクを伴わない切断の後、使い終えた `ClientWebSocket` を
`Dispose()` だけで捨てると、Android では**非ループバックの相手に対して次の `ConnectAsync` が返らなくなる**。
`Disconnected (no close frame: …). Reconnecting` を最後にログが止まり、`Connection error` も出ない
（アプリはフリーズしていない）。**ループバック（`adb reverse`）では起きない**ので、`run-android.sh` の
経路だけで確かめていると見えない。仕組みは特定できていない（`ServicePointManager` の接続数には余裕があった）。

`SpeechClient.AbortAndDispose` が先に `Abort()` してから破棄する。加えて `ConnectAsync` には期限
（`ConnectTimeoutMs`）を付けてあり、返らない接続は `connection was not established within N seconds` として
警告してバックオフに戻る —— 同じ種類の詰まりが別の原因で起きても、再接続ループが無言で止まる形にはならない。
切断を決定的に起こすには、検証用サーバーを `kill -9` する（close フレームが出ない）。

#### #97 の実機実測（2026-09-13 / Android XR エミュレータ `XR_Glasses` API 34 arm64 / `vita.vrm`）

★ **エミュレータであって実機ではない。** 実機（XREAL Aura）では測っていない
（[#100](https://github.com/schwarz9791/chatter-agent/issues/100) は計測を省いて閉じた）。

| 確認したこと | 結果 |
|---|---|
| 起動 | APK が入り `[Mascot] server: ws://127.0.0.1:8570` で接続する |
| VRM | `jar:file:///…/base.apk!/assets/vita.vrm`（19,259,304 バイト）を `UnityWebRequest` で約 5.3 秒で読む。`VRM10/Universal Render Pipeline/MToon10` のマテリアル 15、expression 18。`idle_loop.vrma` も APK から。"referenced script … missing" も例外も無し |
| 探索順 | `persistentDataPath` の候補（`/storage/emulated/0/Android/data/tech.sukima.chattermascot/files/` の `models/mascot.vrm` / `animations/idle.vrma`）は 404、ユーザー設定の候補は飛ばされる（想定どおり） |
| 発話 | 接続時に未読 1 件 + 追加 2 件が届き、3 件とも ack（`seq<=3`）でキューが空になる。音は Mac のスピーカーからエミュレータ経由で聞こえる |
| 無音時の解放 | `Stopped audio output because silence continued` → `Reacquired audio output` → 再び停止。`AudioSettings.Mobile.StopAudioOutput/StartAudioOutput` の経路が動き、発話は落ちない |
| fps / 音量 | 設定パネルが無いので既定（30 fps / 1.0） |

★ **キャラクターが白飛びする（未解決）。** 切り分けの経過と結果は
[#110](https://github.com/schwarz9791/chatter-agent/issues/110)。
対応は UniUnlit への差し替え（→ 上の「Android では MToon10 を UniUnlit に差し替える」）。

★ Unity 6 の Release プレイヤーは logcat にグラフィックス API 名を出さない。そのため起動時に
`XrStage.Bind` が `[Mascot] graphics: <API> / <GPU> / <版>` を出す。

★ **`XR_Glasses` AVD の Home Space パネルは、カメラを不透明の黒でクリアしても部屋が透けて見える。**
フレームバッファの alpha に関わらず**黒は見えない**（光学シースルーの模擬。黒 = 光が無い）。
XR Headset（Google Play XR API v1 のイメージ）では同じ APK が不透明の黒いパネルになる。下の「代替案: Home Space + 2Dパネル」にあった
「パネル背景を透過できるか」はエミュレータの範囲で答えが出た —— グラスでは何もしなくても透けるが、
**暗い色は実背景に負けて薄まる**。`XR_Glasses` のパネルには `_ × [] [ ]` のタイトルバーが付く。

環境: `~/Library/Android/sdk/emulator/emulator -avd XR_Glasses` で起動、`adb` は
`~/Library/Android/sdk/platform-tools/adb`。

#### 二度デコードの実測（#97）— 据え置き

`AudioClipPlayer.Prepare` は WAV を `AudioClip` 用（`WavDecoder.Decode`）と
エンベロープ用（`LipSyncEnvelope.BuildOrWarn`）で二度デコードしている。消すには
`Decode` から `float[]` を貰う形に API を変える必要があるため、先に所要時間を測って
要否を決めた。

**測り方**（2026-09-13 / `XR_Glasses` エミュレータ / AivisSpeech 24kHz・16bit・mono / n=12）:
`Prepare` に `System.Diagnostics.Stopwatch` を一時的に仕込んだ計測用ビルドを
`./scripts/build-android.sh` で作り、1回目のデコード（`AudioClip` 生成まで含む）と
2回目のエンベロープ生成をそれぞれ計測して `Debug.Log` に1行ずつ出し、logcat から拾った。

| bytes | decode(ms) | envelope(ms) |
|---|---|---|
| 107216 | 0.76 | 0.62 |
| 602382 | 12.41 | 79.38 |
| 155344 | 0.23 | 0.21 |
| 278418 | 55.74 | 5.94 |
| 531146 | 8.53 | 0.73 |
| 154320 | 0.27 | 9.14 |
| 331380 | 4.58 | 12.73 |
| 610000 | 1.70 | 8.28 |
| 689872 | 0.80 | 26.66 |
| 346832 | 4.57 | 0.53 |
| 66662 | 0.12 | 0.09 |
| 641742 | 7.89 | 4.66 |

中央値: decode ≈ 3.1ms / envelope ≈ 5.3ms。最大: decode 55.7ms / envelope 79.4ms。
**サイズとの相関は無い**（同じ 600KB 級で 79ms と 0.7ms）。

**決定: 据え置き。** 二度目のデコードは一度目と同じオーダーで、ばらつきは実行環境の
ジッタが支配する。消しても中央値で数 ms しか変わらず、`WavDecoder` の API を変える
（`Decode` から `float[]` を返す形にする）価値が無い。

★ **エミュレータであって実機ではない。** 実機（XREAL Aura）では測っていない
（[#100](https://github.com/schwarz9791/chatter-agent/issues/100) は計測を省いて閉じた）。計測コードはこの決定の後
`AudioClipPlayer.cs` から取り除いてある。

## 素材配布（#117）

### ★★ `adb push` で作らせたディレクトリはアプリから読めない

`adb push` は途中のディレクトリを `shell` 所有の `drwxrws---` で作る。**アプリの uid はそこを
辿れないので、置いたファイルは走査に一切出てこない**（エラーも警告も出ず、数が合わないだけ）。
同期（#117）が自分で作ったディレクトリへ push するぶんには起きない —— **新しいカテゴリの
ディレクトリを手で作るときだけ踏む。**

```bash
$ADB shell chmod -R 777 $D/animations   # push でディレクトリごと作ったら要る
```

### `.part` は「切れた」だけでは消さない

`AssetSyncClient.FetchOneAsync` は `synced/.parts/<sha256>.part` に書きながらモデル・モーションを
取得する。Range で続きから取れる作りにしてあるのは、この経路が細い回線を前提にしていて
**途中で切られるのが普通に起きる**ため。

消してよいのは「中身が信用できないと分かったとき」だけ——応答コードが期待（新規取得なら `200`、
続きからなら `206`）とも「応答そのものが無い」とも違うときに限る。応答が無い・期待どおりの応答
だったときは**残す**。一律に消すと、切られるたびに毎回ゼロからやり直しになり、再開できる作りに
した意味が消える。

### `File.Replace` は Android / IL2CPP でも動く

揃った `.part` を本来の場所へ移すとき、宛先が既にあれば `File.Replace` を使う。`File.Move` に
overwrite 付きの多重定義が無い（`ProjectSettings` の `apiCompatibilityLevel: 6` ＝ .NET Standard
**2.0**。2.1 ではないので3引数の `Move` はコンパイルが通らない）ためで、**消してから書く形にしては
いけない** —— 同期は `Awake`、モデルの読み込みは `Start` から走るので**両者が並走する**。隙間に
読んだ側がファイルを見失うと、同梱のモデルに落ちる。

`File.Replace` が Mono / IL2CPP の Android で動くかは資料が見つからなかったので実測した。
Android XR エミュレータ（`XR_Glasses`、API 36）で、同期済みの `.vrma` にバイトを足して
ハッシュを変えてから起動 → `fetched 1/1`、ファイルは正しいサイズへ戻り、例外も警告も出なかった
（2026-09-21）。

### 完走した `.part` を手で作って確かめる

`.part` が `entry.Size` ぶん以上あるときに HTTP を叩かない手当て（「最後の1バイトと rename の
間で落ちた」状態の救済）は、**HTTP とファイルシステムの両方が要るので EditMode では固定できない。**
手で作るなら、同期済みの本体をそのまま `.part` 名へコピーして本体を消す:

```bash
D=/sdcard/Android/data/tech.sukima.chattermascot/files/synced
SHA=$(shasum -a 256 ~/.config/chatter-agent/animations/happy/<名前>.vrma | cut -d' ' -f1)
adb shell cp $D/animations/happy/<名前>.vrma $D/.parts/$SHA.part
adb shell chmod 666 $D/.parts/$SHA.part
adb shell rm $D/animations/happy/<名前>.vrma
```

手当てが効いていれば `fetched 1/1` で本体が戻り、**`HTTP 416` のログ行が1度も出ない**
（＝ HTTP を叩いていない）。効いていなければ `fetch failed (HTTP 416)` が出て、
**完全に正しい `.part` が消える**（2026-09-21 / Android XR エミュレータ `XR_Glasses` API 36 で
前後とも再現）。

★★ **`chmod 666` を省かないこと。** `adb shell cp` / `adb push` で置いたファイルは所有者が
`shell` になり、**アプリから開けない。** そのときの症状は

```
[AssetSync] Sync ended abnormally: Failed to create file .../.parts/<sha>.part
```

で、`DownloadHandlerFile` がコンストラクタで投げている。これは `SyncAsync` のいちばん外側の
`catch` に落ちるので **`Failed` が上がらず端末に何も出ない**（ログだけ）。**手で置いたファイルの
権限を疑う前に、同期のロジックを疑って時間を溶かしやすい。**

`adb root` は素のエミュレータイメージでは通らず、`run-as` はリリースビルドが debuggable では
ないので使えない。`chmod` が一番手軽。実運用では `synced/` の中身をアプリ自身が作るので、
この権限の問題は**手で置いたときにしか起きない**。

## XR（Full Space）

Android ビルドは OpenXR（`com.unity.xr.androidxr-openxr`）で Full Space に入り、キャラクターを空間に固定して立たせる
（[#99](https://github.com/schwarz9791/chatter-agent/issues/99)）。起動後は手でつまんで置き直せる
（[#121](https://github.com/schwarz9791/chatter-agent/issues/121)。→ 下「キャラを手で置き直す」）。
背景は environment blend mode を ALPHA_BLEND（持たないグラスのエミュレータでは ADDITIVE）にして部屋を透かす（→ 下「背景に部屋を透かす」）。
Android XR Extensions for Unity（`com.google.xr.extensions`）は入れない（[#119](https://github.com/schwarz9791/chatter-agent/issues/119)。理由も同じ節）。
実機（XREAL Aura）での見え方・視野・距離感は、使えているが測ってはいない（[#100](https://github.com/schwarz9791/chatter-agent/issues/100) は計測を省いて閉じた）。

### 空間配置の決めごと

1. **空間固定。起動時に1回だけ、頭の姿勢を基準に置く。以後 XR Origin は動かさない。**
   頭の上下の傾きも使う —— 目から足元へのずれをその傾きぶん回すので、見下ろして起動しても視界の同じ位置に
   出る（`XrPlacement.TiltByHeadPitch`。足元が頭の真下に来るとキャラが頭の方を向けないので、水平距離に下限がある）。
   キャラクターの置き直し（[#121](https://github.com/schwarz9791/chatter-agent/issues/121)。→ 下）は
   手でつまんで行う操作で、頭には追従させない。頭に追従させると、
   [#71](https://github.com/schwarz9791/chatter-agent/issues/71) で歩かせたときに相対位置が二重に動く
2. **起動時の配置が動かすのは XR Origin（位置とヨーだけ）、置き直しが動かすのは `ModelAnchor`。**
   `VrmStage.FaceCamera` がモデルをワールドの −Z へ向ける処理は**読み込み時の1回だけ**なので、
   起動時の配置でそのタイミングに `ModelAnchor` を回すと打ち消されるが、読み込みが終わった後に
   `XrGrab` がつまんで動かす分は打ち消されない。起動時はキャラクターは `ModelAnchor` の位置で −Z を
   向いたまま、**頭がその正面に来るように Origin を置く**（`XrPlacement.Solve`。不変条件は
   `XrPlacementTests`）
3. **大きさは `ModelAnchor.localScale` で変える。XR Origin は拡縮しない。** Origin を拡縮したときに
   眼間距離まで拡縮されるかはランタイム任せで、されなければ実機では「机の上の小人」ではなく
   「遠くの等身大」に見える（エミュレータの画像では判別できない）。`MeasureBounds` はワールド座標で
   測るので追従する。`FitCollider` は `UniformedLossyScale()` で割ってワールド寸法のまま当たり判定を
   保つ（つまむ判定がこの Collider を読むため。等倍のデスクトップでは割っても値は変わらない）。
   spring bone は追従しないので、読み込み時に縮尺を焼き込む（→ 下）。**実寸（cm）は読み込み直後、
   モーション（VRMA）が乗る前のボーン bounds から1回だけ測る**（`VrmStage.RealHeightCm`）——ポーズで
   身長が動いて見えると「大きさ」の段がぐらつく。余白は頭頂側の分だけ数える
   （`VrmBounds.RealHeightCm`。`OfBones` の余白は上下同じだが、下側は接地面の推定で身長に当たらない
   ので、同じ余白を1回引けば頭頂側の余白＝髪の分だけが残る）
4. **設定パネルの「大きさ」（`xr.height`、cm）はその場で変わる。** `VrmStage.Rescale` が
   `localScale` の差し替えと spring bone の焼き直しを1経路にまとめている——**焼き込みは乗算で
   積み重なる**ので、渡すのは絶対値ではなく**変化の比**（新縮尺 ÷ 旧縮尺）。起動時の初期化
   （legacy scale からの見積もり、または実寸が分かってからの合わせ直し）もこの経路を通る
5. **配置（`distance` / `azimuth` / `feetBelowEye`）は `settings.json` の `xr` を直接書き換えて変える。**
   これが効くのは**起動時の配置だけ**——大きさと違い、設定パネルに項目が無い。既定は
   「机の上のミニチュアを、正面の画面を避けた右側に」。ChatterAgent の設定パネルには出さないが、往復で
   落とさない（`connection` と同じ扱い）。**手で置き直した位置は再起動で戻る**（永続化は
   [#122](https://github.com/schwarz9791/chatter-agent/issues/122)。設定パネルの「位置をリセット」は
   再起動せずに同じ状態へ戻す）
6. **視線と首はカメラ＝頭を見る。** `gazeTarget` は `Main Camera` の子で、`VrmPoseAccent` の
   基準の下向き（縦）と左右の基準（`GazeAim.NeutralYawDegrees`。
   [#121](https://github.com/schwarz9791/chatter-agent/issues/121)）は目とカメラのワールド座標の差から
   出すので、カメラ＝頭になれば「ユーザーの頭を見る」になり、横へ回り込んでも首が追う。左右の基準は
   モデルの正面（VRM ルートの forward ではなく、`FaceCamera` が −Z へ向けた時点の向き）から測る。
   デスクトップはカメラが正面にあるのでほぼ 0。Android は aim レイが追跡できている間だけ
   `CursorProvider`（`XrCursorGazeSource`）が値を返し、それ以外は漂いのまま
7. **フレームレートはコードを変えていない。** XR ではランタイムがフレームペーシングを握り、
   `Application.targetFrameRate` は効かない。XR が起動しなかったときは今までどおり `MascotRunner` の値
8. **XR かどうかは `XRGeneralSettings.Instance.Manager.activeLoader` で判定する。** `Application.platform` は
   XR でも `Android` のままなので使えない。起動していなければ `XrStage` は何もせず、#97 と同じ平面表示になる
9. **シーンは変えていない。** XR Origin と `TrackedPoseDriver` は `XrStage` が XR の起動時だけ実行時に組む。
   `ChatterMascot.Xr` は Editor と Android に限ったアセンブリで、`CursorGazeSource` と同じ「シーンに置かない注入」

★ **UniUnlit への差し替え（#110）は XR でもそのまま効く**（`UnlitFallbackPolicy` は `Application.platform` で判定する）。

### キャラを手で置き直す（[#121](https://github.com/schwarz9791/chatter-agent/issues/121)）

Hand Interaction Profile（OpenXR の `XR_EXT_hand_interaction`）の aim レイ（`pointerPosition` /
`pointerRotation`）と `pinchValue` を左右とも読む。aim レイがキャラクター（VRM の `CapsuleCollider`）に
当たった状態で**つまみに入った瞬間**だけ掴む（つまんだままレイを動かしてキャラに当てても掴まない）。
掴んでいる間はレイの先に浮かせて運び、離したら面へ降ろす（→「手の前後で奥行きを変える」）。
つまみはヒステリシス（`XrGrabRules.IsPinching`。入り 0.9 / 抜け 0.6）。追跡を短く見失っても
0.2 秒は保持する。

★ **マウスも同じ「手」として読む。** Android Mouse Interaction Profile（OpenXR）の aim レイと
`click` を、左右の手と同じ `pinchValue` のヒステリシスへそのまま流し込む——手の入力を読む経路は
増やさず、`_hands` に並べるだけ（マウス・左手・右手）。複数が同時に追跡されているときは
最近触ったマウス＞右手＞左手の順で優先する（`XrGrab.AimHand`。カーソルも「目で追う」も、設定パネルのホバー
（先に判定した手が勝つ `XrSettingsBridge.UpdateHover`）も、代表から先に手を回すことでハイライトと
つまんで押す対象を一致させる）。手のひらのボタンを出している間は、その手を最後にする——ボタンは
もう片方の手で指すので、手のひら側の手にカーソルが残ると、指している先にカーソルも灰色の円も出ない。

★★ **触っていないマウスは手より先にしない。最近触ったマウスは手より先にする。** XREAL Aura では
パックのタッチパッドがマウスとして見え、触っていなくても `aim/isTracked` が立ち続ける。触っていないマウスを
先にすると、手で指している間もカーソルと「目で追う」がタッチパッドのレイを追ってしまう。触っていない間の
aim は当てにならない（起動直後は使った覚えのない姿勢で止まり、手が視界にある間は向きがあちこちへ飛ぶ。
手が視界から外れると視界の中心へ寄る）。そのため、向きが**ワールドから見ても頭から見ても**変わったときか、
押した・回したときだけ「触った」とみなし、既定の秒数触らなければ代表レイから外す（`XrMouseActivity`）。
触っている間は、手が視界にあってもマウスを代表にする。Android XR の標準でも、触ったトラックパッドが手より
優先される。キーボードに手を置いたまま（手が追跡されたまま）トラックパッドを使えるようにするため（#265）。
片方の基準だけで見ると、頭を振っただけで「触った」になる。追跡が外れたら基準の向きを捨て、戻った最初の
フレームを「触った」にしない。タッチパッドを触るとレイは頭の近くから出て、なぞった分だけ向きが変わり、
強めのタップで掴める。

★★ **マウスのホバーとクリックは、マウスが代表（カーソルを出している）のときだけ効かせる。** 見えていない
レイの先で押す・掴むが起きるのを防ぐため。カーソルが消えている間のタップはカーソルを出すだけになる
（押すのは次のタップから）。

★ **未確認。** 手が視界にある間に、触っていないパックの向きが飛んで「触った」に数えられ、その間だけマウスが
代表になることがあるか（パックだけを繋いだ状態では確かめていない）。

★ **行き先は面の持ち上げや手の跳びで跳ぶので、アンカーは寄せて追う。** 離したときは追いつき先に
置いてから平面へ下ろす（寄せている途中の位置から真下を探すと、狙った面を外す）。

離すと、足元の xz・**当たり判定の上端**から真下へ `ARPlaneManager.Raycast` し、`HorizontalUp` の
面のうち**足元の高さに最も近い面**に足元を乗せる（無ければ離した位置のまま）。続けて `ModelAnchor` のヨーを頭の方へ向ける
（`XrGrabRules.TryYawToFace`）。動かすのは常に `ModelAnchor`（起動時の配置と同じく、XR Origin には
触らない —— Origin を動かすと部屋ごと動いて見える）。離した後は揺れもの（spring bone）を静止形に
戻す（落下と向け直しは瞬間移動なので、慣性で髪などが振り回されないように。`VrmStage.ResetSpringBones`）。

★ **足元ではなく、当たり判定の上端から探す。** 足元は下ろすと天板に潜り、掴んだ点も足元の近くだと
天板より下になる。上端からならどこをつまんでも体の下の面が取れる。

★ **上端から最初に当たる面を選ばない。** XREAL Aura は昇降デスクの途中の高さの面を消さずに残すことがある
（→「XREAL Aura 実機の平面」）。体の途中を横切るその面に、指した天板ではなく乗ってしまう。

★ **面には多角形（`boundary`）ではなく矩形（`extents`）で当てる**（`TrackableType.PlaneWithinBounds`）。
XREAL Aura はほとんどの面を頂点 0 で返すことがあり、エミュレータの image では多角形が潰れる。どちらも
`PlaneWithinPolygon` では見えている面に着地できない。

★ **XR Hands（`XRHandSubsystem`）はつまみ判定には使わない。** エミュレータの手
（Hand tracking モード）は体の前に固定でマウスへ aim を向けるだけなので「キャラの近くでつまむ」判定が
成立しない。関節の親指–人差し指の距離も、つまんでも入りの閾値ちょうどの値で判定が揺れる。
`pinchValue` はランタイムが出すつまみの値をそのまま使う——この理由は変わっていない。

**手のひらメニュー（#143）の表示判定だけには使う。** `XrHandTracking` が唯一の読み取り口で、
Palm（取れなければ Wrist）の関節姿勢から「開いた手のひらを自分が見ているか」を毎フレーム
判定する。つまみには関与しない——`XrGrab` の aim レイ・`pinchValue` はそのまま。

- **表示の判定は 3 つ全部が通ったときだけ（手ごとにヒステリシス付き）。** (a) 手のひらの法線が頭の方を向く（内積）、
  (b) 手のひらの位置が、頭から見た左右・上下の角度の楕円の内側（半軸は左右が入り 25° / 抜け 32°、上下が入り 12° / 抜け 17°）、(c) 親指を除く 4 本の
  `FullCurl` の平均が入り 0.3 / 抜け 0.4。両手が通ったら楕円の中心に近い方にボタンを載せる。ボタンの輪は手のひらの前の点より少し上に置く（一番下のボタンが手首にかからない）。ボタンは歯車より小さく、間隔も詰める（歯車と同じ大きさで輪にすると手のひらから大きくはみ出す）。
  指の曲がりが 1 本も読めない端末は開いている扱い（指の関節を返さなくても出す）
- **向きだけでは、無関係な作業中にも出る。** 追跡カメラは表示の外の手まで見ていて、手のひらが頭の方を
  向く姿勢は作業中にも頻繁に取る。**主な判別は視野の楕円（b）**。曲がり（c）は握った手・力を抜いた手を
  落とすためのもので、たまたま開いている手までは区別しない
- **視野の判定は円錐ではなく楕円にした。** ディスプレイは横に長く縦に短いので、25° の円錐のままだと、手のひらが視野の中央より上や下にあっても出た（2026-12-17、XREAL Aura の実機）。縦の半軸を狭くして、手を視野の中央へ持ってきたときだけ出す
- **手のひらのボタンを反対の手の人差し指の先で押す案は、試して外した。** 反応が良すぎて、意図しない押下を招くため。手のひらのボタンはレイを向けたつまみだけで押す（関節は、メニューを出すかどうかの判定にだけ使う）。やり直す場合のために、下の実測の最終行（重なっても反対の手の `IndexTip` は追跡され続けた）を残す
- **指しているボタンの背の灰色の円は、カーソルの `Pick` の結果から出す。** 板のホバーと同じ（カーソルは 1 つで、手ごとのハイライトは持たない）。呼ばれなかったフレームは消える。円は白を薄く重ねるのではなく、灰を濃く重ねる（白を重ねると明るい板の手前で背がさらに明るくなり、白いアイコンが埋もれる）

- **手のひらの法線はローカル `-Y` で、左右で符号を変えない。** `com.unity.xr.hands` の
  `Gestures.XRHandOrientationUtility.GetHandAxisDirection` が Palm Direction を
  `rootRotation * (0,-1,0)` として求めており（Thumb Direction と違って左右非対称の補正を
  入れていない）、プロバイダが関節姿勢もこの規約へ揃えて返すので、Palm / Wrist の姿勢にも
  そのまま使える
- **subsystem は許可が下りるまで走らせない。** `SubsystemRegistration` の時点で
  `HandTracking.automaticallyInitializeSubsystem = false` を立て、`HAND_TRACKING` の許可
  （`XrGrab` が起動時にまとめて要求する）が下りてから `EnsureSubsystemInitialized()` を呼ぶ
  （docs の既定パターン）。未許可のまま走らせるとランタイムが毎フレームエラーを出す
- **OpenXR の設定で HandTracking（Android）feature を有効にしてある。** つまみ（Hand Interaction
  Profile）はこの feature が無くても動くが、関節姿勢の読み取りには要る
- **左右を別々に判定する。** 片手の手のひらを自分へ向け、もう片方の手でつまんで押すのが本来の
  使い方なので、どちらかを優先すると向けた側を見落とす。見失い（関節が一瞬取れない）も手ごとに
  見る——もう片方の手が見えているだけで、消えた手の「向けている」が残り続けないようにする

**権限は `HAND_TRACKING` と `SCENE_UNDERSTANDING_COARSE`。** `XrGrab` が起動時に**未許可のものだけ**
まとめて要求する（許可済みまで含めて要求すると、権限 Activity が一瞬起動して pause/resume する）。
`SCENE_UNDERSTANDING_COARSE` が許可されたら XR Origin の GameObject に `ARPlaneManager`（Horizontal）を
`AddComponent` する（`RequireComponent(XROrigin)`。別の GameObject に付けると XROrigin が勝手に生える）。
拒否されたら何もしない（#99 の配置のまま。権限エラーは出続けない）。
後から設定アプリで許可されたら、アプリに戻ったとき（`OnApplicationFocus(true)`）に読み直して始める
（[#245](https://github.com/schwarz9791/chatter-agent/issues/245)）。起動時の要求とそのコールバックしか見ないと、
起動し直すまで平面検知が始まらない。`pm grant` は動いているアプリを落とさないので、adb から付け直して
ホームへ出て戻れば確かめられる（`pm revoke` はアプリを落とす）。

★ **`HAND_TRACKING` のマニフェスト宣言は自前で足す**（`AndroidManifestPostProcessor`）。Hand Interaction
Profile も同じ権限を要る（Android XR パッケージの doc）が、パッケージ側は Hand Tracking Subsystem の
feature が有効なときにしかマニフェストへ書かない。

★ `android.hardware.xr.input.hand_tracking` の `uses-feature` が **`required="true"`** で入る
（`XR_EXT_hand_interaction` からパッケージが注入。任意にする口は internal）。影響は Play ストアの
端末フィルタだけで、`adb install` は通る。

★ `SCENE_UNDERSTANDING_FINE` は入らない（`ARRaycastManager` は使わず `ARPlaneManager.Raycast` で
足りる。Raycast feature を有効にすると FINE が入る）。

★ `InverseTransformRay` は core-utils と ARFoundation の拡張が衝突する（CS0121）。
`InverseTransformPoint` / `InverseTransformDirection` で組む。

★ `Physics.autoSyncTransforms` はオフなので、掴む判定の `Collider.Raycast` の前に
`Physics.SyncTransforms()` を呼ぶ（直前のフレームでキャラを動かしていると見ない）。

★ `ARPlaneManager.Raycast` は面を下から見ても当たる。`HorizontalUp` は上から見た面が前提なので、
上向き・水平のレイ（`worldRay.direction.y >= 0f`）は無効な当たりとして弾く
（`XrGrab.TryRaycastHorizontalPlane`）。

★ 面への当たりも `MaxHeldDistance` を超えたら無視する。カーソルが平面を指す距離と、つまんで運ぶ距離
（`XrGrabRules.HeldDistance`）が、同じ上限を共有する。`ARPlaneManager.Raycast` の
`hit.distance` はトラッカブル空間のローカル距離なので、当たった点をワールドへ戻してから
`MaxHeldDistance` と比べる。

置いた位置は残らない（再起動で #99 の配置に戻る。永続化は
[#122](https://github.com/schwarz9791/chatter-agent/issues/122)）。

### 歩行範囲の円の中を歩かせる（[#71](https://github.com/schwarz9791/chatter-agent/issues/71)）

**平面へ置き直した後だけ歩く。** 起動直後（#99 の配置のまま）は床が分からないので歩かない。
`XrGrab.Release` が平面を見つけたときだけ `XrWalk.PlaceAt` を呼び、そこが円の中心になる。
歩行モーション（`animations/walk/`）が1本も読めていなければ、円は出ても歩かない。

★ **設定（`character.walk`）で歩行そのものを止められる。** OFF の間は円が出ない・歩き出さない
——キャラクターの置き直し自体（`XrGrab`）は止めない。**OFF でも歩行範囲（置いた位置・半径）は
捨てない。** 「置いたか」と「歩いてよいか」を別の状態で持ち（`XrWalk.Active`）、ON に戻したら
その場から歩き出して円を短く見せる。捨てると、ON に戻しても置き直すまで歩かず、壊れて見える。

**範囲はユーザーが目で見て決める。** 置き直した直後・キャラクターをタップしたとき
（とハンドルを操作した後）に、足元へ半透明の円とフチ・ハンドルを歯車と同じ秒数（10 秒）だけ出す。ハンドルをつまんで前後に動かすと半径が
10〜60cm で伸び縮みする（既定 20cm）。★ **これで障害物回避が要らなくなる** —— 机の縁や壁を
避けるのは「範囲を決める操作」そのもので、コードは円の外に出ないことだけを守ればよい。

★ **半径は基準の身長（`XrMenuRules.GearReferenceHeightMeters`）で覚え、ワールドに出すときだけ
キャラクターの表示身長に比例させて伸び縮みさせる**（`Wander.AreaScale`）。`Wander.Speed` の
縮尺比例と揃えることで、**「大きさ」の設定を変えても、歩き回れる範囲がキャラクターの背丈に
対して同じ広さに見える**。ハンドルをドラッグして決めた距離もこの倍率で割り戻してから
10〜60cm にクランプする。ハンドルの見た目・当たり判定だけは、歯車と同じ「押しやすさ」の倍率
（`XrMenuRules.GearScale`）で別に拡縮する（`XrWalkAreaView.Sync`）——つまみやすさは大きさに
比例させる理由が無いため。

★ **掴む対象を増やすのであって、手の入力を増やすのではない。** aim レイ・`pinchValue` の
ヒステリシス・掴みの排他は `XrGrab` に一本化したまま、`TryGrab` が先にハンドル、当たらなければ
モデルを見る。別のコンポーネントで手の入力を読むと、同じつまみで両方が反応する。

★ **見えていないハンドルは掴ませない。** 当たり判定だけ残すと、キャラクターを掴もうとした
つまみが吸われる。

★ **円はワールドに置く。`ModelAnchor` の子にしない** —— 縮尺が二重に掛かるうえ、キャラと
一緒に動いてしまう。床の平面とは 2mm 離す。

★ **フチとハンドルは不透明にし、塗りより後に描く**（`renderQueue`）。半透明どうしだと
重なりの枚数と描画順で色が変わり、**同じマテリアルでも同じ色に見えない**。ハンドルを立体に
しないのも同じ理由（裏面が重なって濃く見える）。

★ **マテリアルは `Resources/` の `.mat` から読む。** 実行時に `Shader.Find` で URP の
シェーダを引かないこと（どのマテリアルからも参照されないシェーダはビルドから落ちる）。
**自前のシェーダも書かないこと** —— single-pass instanced のステレオ描画の手当てが要り、
片目にしか出ない罠を踏む。

★ **円の外へ出さないクランプは「今より遠くならない」形にする。** 半径を縮めた直後はキャラが
円の外にいるので、単純に円へクランプすると縁へ瞬間移動する。進んだ後の中心からの距離を
`max(半径, 進む前の距離)` を超える一歩は**押し戻さずに丸ごと捨てる**。外から中へ戻る動きは通り、
外へ出る動きだけ止まる（`Wander.Advance`）。★ 縁へ押し戻すと、その動きは正面に対して横向きに
なり、**それ自体が横滑りになる**（既定設定のシミュレーションで移動の 1 割強が一度は踏んでいた）。

**歩行範囲の中を指すと、そこへ歩く。** ハンドルにもキャラクターにも当たらなかったつまみを
「行き先の指示」として扱う（`XrWalk.TryWalkTo`）。床と交わらないレイは無視する。

★ **円の外を指したら、円を数秒出す —— ただし検知した平面を指したときだけ。** `TryWalkTo` が
使う床は `y = floorY` の無限平面なので、わずかに下を向いただけのレイもほとんど「範囲外」判定に
なる。検知した平面を指したときに絞ることで、キャラを掴もうとしたつまみのたびに円が点滅しない
（`XrGrab.TryGrab` の、当たり判定を外した経路からだけ呼ぶ。円を出す判断自体は
`XrWalk.ShowAreaBriefly`）。既に出ている円の残り時間は縮めない。
★ 指された移動には**短すぎる移動の見送りを掛けない**（抽選と違って意図された移動なので）。
★ **足元に当たったつまみは、体ではなく床を指したものとして扱う**（足の位置から当たり判定の高さの
1割まで）。当たり判定は足先まで包むので、足元の近くを指すと体を掴んで置き直しになる。
キャラの背中側の足元は、斜め上から見るとレイが先に体へ当たるので指せない。

★ **bounds の余白（`boneBoundsMarginMeters`）はモデルの縮尺に合わせて縮める。** ボーンの位置は
ワールドで測るのに余白を等倍のまま足すと、小さく置いた XR のキャラでは当たり判定が体の何倍にも
膨らみ、足から離れた床を指しても体を掴んでいた。

★★ **進むのは「目的地の方向」ではなく「体の正面」。** 目的地へ直接寄せると、向き直っている
間は正面と進行方向がずれて**横へ滑って見える**。正面へ進めば、回りながら歩いてもカーブを描く
だけで滑らない（棒立ちで回る段は見た目が不自然だったので入れていない）。

★★ **ただし速さと旋回速度が一定だと、旋回半径（速さ÷旋回の角速度）の内側の目的地には原理的に
着かない。** 周りをぐるぐる回るだけになる（既定の縮尺では旋回半径が数 cm、半径を最小に絞ると
移動の 2 割以上が該当した）。一歩の速さを **`旋回の角速度 × 残りの距離` で頭打ちにし、さらに
方位差の cos を掛ける**（横〜背後なら前へ出ない）。並進で方位が変わる速さが旋回速度の半分以下に
収まるので、向きは必ず目的地に追いつく。横〜背後の目的地では歩行クリップのまま足踏みで向きを変える。

★ **`WALK00_R` / `_L` は旋回モーションではない。** クリップの中で hips のヨーは1度も変わらず
（実測: 振れ幅 0.0°、`_R` は −16.9°、`_L` は +14.9° の固定）、**同じ前進サイクルを体ごと
傾けただけ**のカーブ用の差分。回転はルートで回す前提なので、足しても旋回の問題は解決しない。

**置いたウィジェットは回り込む**（`WalkPath`）。

★ **目的地を引き直すだけでは足りない。** 自分で歩き出すときは、まっすぐ行ける目的地を引くまで待てばよいが、
床を指されたときは引き直せない。横に長い時計を歩行範囲の真ん中に置くと、行き先の半分近くが裏側になる。

★ **避ける範囲は円ではなく、向きのある長方形に体の半径を足したもの。** 時計は幅のわりに薄いので、円で囲むと
狭い歩行範囲をほとんど塞ぐ。

★ **次に向かう点は毎フレーム求め直し、経由点の一覧を覚えない。** 歩いている途中で置きものを動かされても
片付けられても、別の手当てが要らない。角の経由点は避ける範囲より少し外に取る。ぴったり角に置くと、
次の点が見えるまで角へ寄り続けて止まりかける。

★ **見えていた次の点が陰に隠れる一歩も捨てる。** 角を過ぎて次の点が見えた直後は、まだ向き直っている途中なので、
正面へ進むと弧が角の内側へ流れてまた隠れる。すると行き先が手前の角へ戻り、同じ所を回り続ける。

★ **陰に隠れる一歩を捨てるのは、向き直っている間だけにする。** 向き終わってまっすぐ進む一歩も、座標の丸めで陰に入ることがある。
捨てると位置も向きも変わらず、打ち切りまで足踏みする。丸めは原点から離れるほど大きいので、原点のまわりだけで試すと見落とす。

★ **着いた経由点を候補から外さない。** 外すと、その先がまだ見えていないときに反対回りの経路へ切り替わり、少し離れると
元へ戻って往復する。候補に残し、着いていたらその次の点へ向かう。

★ **避ける範囲へ入る一歩は、円の外へ出る一歩と同じく丸ごと捨てる。** 押し戻すと横滑りになる（上の「円の外へ出さないクランプ」）。

★ **最初から避ける範囲の中にいるときの出口も、経由点と一緒に経路探索で選ぶ。** すぐ隣に置かれると起きる。いちばん近い辺から
出るだけでは、縁との隙間の行き止まりへ出たり、別の置きものに遮られて動けなくなったりする。行き先まで道の続く出口のうち、近いものから出る。

★ 発話が始まったら歩行は打ち切るが、**向き直りは発話中も進める**（クリップを使わないので。
止めると喋っている間ずっと背を向けたまま固まる）。

**歩行速度は歩幅から決める。フットスライドの原因は速度のズレだけで、接地判定でも IK でもない。**
`Wander.Speed(歩幅, 1周期の歩数, 周期, モデルの縮尺)` が唯一の出どころ。既定値は `WALK00_F.vrma`
を測ったもの:

| 測ったもの | 値 | 測り方 |
|---|---|---|
| クリップ長 | 1.30 秒（2歩） | glTF の animation sampler の input の末尾 |
| 歩幅 | 約 0.53 m | 接地している方のつま先ボーンを FK で解き、後退量 ÷ 時間から逆算 |
| 歩行速度（等倍） | 約 0.81 m/s | 同上（接地足の後退速度の中央値） |

hips の平行移動は 1cm 未満で、**root motion は焼かれていない**（その場歩き）。末尾に重複キーが
あるので #103 の終端ガードが要る素材でもある。

★★ **平面の高さの補正（`xr.planeOffset`）の縦スライダー**（[#260](https://github.com/schwarz9791/chatter-agent/issues/260)）。
キャラをタップしたとき・面に着地したときに、足元の横へ出す。

- **面に乗っているときだけ出す。** 歩行の設定が OFF でも出す（補正は歩行と無関係）
- ★★ **縦位置は足元ではなく、検知した面の高さ（足元の高さ − 今の補正）に固定する。** 足元に付けると、値を変えるたびに
  溝ごと上下して、つまんでいる手の位置と段の対応がずれ、値が震える。溝の下端を検知した面に置いて面の上に立て、
  上端が +5cm、下端が -5cm（面より下へ伸ばすと、天板に刺さって見える）
- 水平位置はキャラに追従するが、つまんでいる間は動かさない
- 掴む対象として `XrGrab` が扱う（入力の読み取りは増やさない）。見る順は設定パネル → 歩行範囲のハンドル → スライダー → ウィジェットを回す円のハンドル → ウィジェット・板・キャラ
- ドラッグ中は段が変わるたびにその場で反映（`XrWalk.ShiftFloor` でキャラと円が動く）し、`settings.json` への保存は離したときの 1 回

### 空間に浮かぶ設定パネル（[#143](https://github.com/schwarz9791/chatter-agent/issues/143)）

**呼び出し口（頭上の歯車／手のひらのボタン）とパネルの入力は `XrGrab` に一本化する。** 掴む対象を
増やすのであって、手の入力を増やすのではない——`XrGrab.TryGrab` の先頭で aim レイをまず
`XrSettingsBridge` へ渡し、パネル・手のひらボタン・歯車のどれかに当たっていればそちらを押して、
キャラ・歩行範囲の掴みへは進まない。優先順は **パネル → 手のひらボタン → 歯車 → 歩行範囲の
ハンドル → 補正のスライダー → ウィジェットを回す円のハンドル → ウィジェット・キャラ（手前の方）**。
別のコンポーネントで pinch を読むと、同じつまみで2つが反応する
（歩行範囲のハンドルと同じ理由。→ 上「掴む対象を増やすのであって〜」）。

★ **ミュートだけはパネルの先頭に出す**（`SettingsSchema.BuildXr`）。XR にはメニューバーも
ショートカットも無く、パネル以外に切り替える手段が無いため。

★ **`MascotSettingsHost.Apply` は `ChangedExternally` を出さない**（自分起点の変更として扱うため）。
パネル以外の経路から設定を変えるなら、その呼び出し側がパネルの `Refresh` も直接呼ぶこと——
怠ると、開いたままのパネルが古い値を表示し続ける。

★ **呼び出し口（歯車・手のひらボタン）の絵は `Resources/` のスプライトを使う。** 歯車は `SettingsIcon`、
手のひらのボタンは状態ごとに `VolumeOn/Off`・`ScreenShare/ScreenShareStop`・`HostDimOn/Off`・`HandControlOn/Off`
を切り替える。共有パネルの「画面全体」は `DisplayIcon`。**白い Material Symbols（Rounded・weight 500）。** 表示が加算なので、白は映り、暗い色は消える
（暗い絵を置くと見えない）。ライセンスは `NOTICE`。
読めなければ記号の `Text`（`LegacyRuntime.ttf`）で代用する——`XrWalkAreaView` が `WalkArea`
マテリアルを読めないときと同じ扱いで、画像が無くてもビルドを壊さない。

★★ **レンダラ（`XrSettingsPanel`）に設定のキーを1つも書かない。** `SettingSpec.Kind`
だけを見て行を組み、押されたキーは不透明な文字列のまま `XrSettingsBridge` へ返す。キーの意味を
知るのは `XrSettingsBridge` だけ。レビューでは `XrSettingsPanel.cs` に `SettingKeys.` が出てこない
ことを見る。

★ **入力は `EventSystem` を使わず、レイとパネル平面の交点を自前で判定する。** world-space
`Canvas` はあるが `GraphicRaycaster` は乗せない——`XRI`（XR Interaction Toolkit）も
`TrackedDeviceRaycaster` も要らない。パネルの `Transform` を平面としてレイと交わる点を求め、
行ごとの `RectTransform.Contains` で当たりを見る（`TryHover` / `TryPress`）。ワールド座標の
往復（`TransformPoint` / `InverseTransformPoint`）で求めるので、pivot・anchor の解釈を自分で
追わなくても実際の Transform 階層がそのまま答えになる。

★ **同じ項目構成（キーの並び）での更新は行を作り直さない。** 値・有効/無効・note だけ差し替える
（作り直すと、掴んでいる最中のつまみごと消える）。構成そのもの（キーと種類の並び）が変わったときだけ作り直す。

★ **Choice の ‹ › は見た目の位置と押す判定の位置をそろえる。** ‹ を値欄の左端、› を値欄の右端に
別々の `Text` として置き、押す判定も同じ境界（値欄の左半分 / 右半分）で分ける——1つの `Text` に
「‹ 値 ›」とまとめて描き、判定だけ行の中央で分けると、見た目の記号と押した結果がずれる。ラベルが
空の Choice は値欄を行の全幅にする（レンダラはラベルの有無だけを見て、キーでは分岐しない）。

★ **「すべての設定をリセット」の確認はダイアログではなく「もう一度押す」。** XR にはネイティブの
確認ダイアログが無いので、1回目は確認待ちの note
に差し替えるだけにし、既定値の猶予以内の2回目で確定する。パネル側にキーは増やさない
（`XrSettingsBridge` が出来上がった並びの該当行だけ note を差し替える）。

**「すべての設定をリセット」は `ResetKeepingConnection`（接続先を残す）に、位置と大きさのリセットを
重ねたもの。** 同期して取得済みのモデルファイル（`persistentDataPath/synced/`）は消さない——次の
起動でまた同じものを取りに行けばよいので消す必要が無い（ChatterAgent の「すべての設定をリセット」は
`models/*.vrm` を消す。これとは別物）。位置は「位置をリセット」と同じ経路（`XrGrab.ResetPosition` + `XrWalk.ResetArea`）を
そのまま呼ぶ。

大きさ（実寸の測り方、比での焼き直し）は上「空間配置の決めごと」3・4。

★ **パネルは視線の正面に中心を合わせ、高さに上限を持たせて縮めて収める。** 目線より下へ
伸ばすと、グラスの狭い視野から外れるうえ、机などの面の奥に隠れる（エミュレータでは仮想の
部屋のテーブルに下半分が隠れ、「閉じる」しか見えなかった）。開いた後は固定し、視線から大きく
外れたときだけ正面へ寄せて戻す（`XrMenuRules.ShouldFollowPanel`。ヒステリシス付き）——常に
追従させると、読んでいる行や指そうとした行が逃げる。

★ **暗い色は透ける。** グラスは加算合成（→ 下「背景に部屋を透かす」）なので、パネルの暗い
背景はほぼ見えない。文字と明るい行の背景だけが見える前提で作る。

★ **長いラベル・値は縮めて収める**（uGUI の best fit）。枠は項目によらず一定なので、どの項目が
長いかをレンダラが知らずに済む。Choice の `‹` `›` は値欄の両端に置き、押す判定も値欄の左半分＝前・
右半分＝次にそろえる（見た目と押す位置がずれると違和感が強い）。ラベルが空の Choice は値欄を全幅にする。

**`XR_Glasses` エミュレータで分かったこと**

- **`XRHandSubsystem` は関節を返す。** ただし**手のひらを自分へ向けられない**（向きが固定）ので、
  手のひらボタンは出せない
- **つまんでいない間、aim レイは動かない**（マウスを動かしても固定のまま。つまむとその位置へ飛ぶ）
- `⚙` は `LegacyRuntime.ttf` のフォールバックで描ける

★ **歯車は「キャラクターをつまんだ・離した後の一定時間」だけ出す。aim レイのホバーでは出さない。**
つまんでいない間 aim が動かない環境があり、ホバーでは出せないことがある。つまむのは明示的な操作
なので、手のひらモードでも出して邪魔にならない——手のひらを向けられない環境でもパネルを開ける。
歯車にレイが当たっている間は出し続ける（押しに行く途中で消えない）。

★ **歯車の当たり判定は頭頂より下へ出さない**（`XrMenuRules.GearHitRadius`）。つまみは歯車を
キャラより先に判定する（`XrGrab.Pick` → `XrSettingsBridge.Pick`）ので、球が頭に
重なると、歯車が出ている間に頭をつまんだつもりでパネルが開く。歯車と頭の間隔は歯車の下端から
測り、表示身長に比例させる（下限あり）——小さく置いても歯車が頭にめり込まず、見下ろしたときに
視界から外れにくい。

★ **それでも、見下ろしてつまむと頭の上面は歯車に取られる。** 球を頭頂より下へ出さなくても、
上から頭の上面を狙ったレイは、頭に届く前に球を通る。見下ろす角度が深いほど、取られる範囲は
広い。キャラと歯車のうち近い方を優先する形にしても直らない（球の方が手前で当たる）。避けるには
間隔を広げるか当たり判定を縮めるしかないが、真上からつまみ上げることはまず無いので、歯車を頭の
近くに出す方を優先した。

★ **タップ（すぐ離したつまみ）とドラッグは、つまんでからの時間だけで分ける。** 歯車を出したい
だけのつまみで置き直しが走ると、位置・向き・歩行範囲の中心が動いてしまう。手の移動量で分けない
のは、`XR_Glasses` エミュレータではつまんだ瞬間に aim が飛ぶため（上「つまんでいない間、aim
レイは動かない」）。ドラッグと決まるまでは歩行も止めない——止めると、歩いている最中なら向き直りが
走って向きが変わる。その代わり、ドラッグに入るときは掴んでから歩いた分を足すこと。足さないと、
掴んだ瞬間の位置へ引き戻される。

★ **未確認（実機）。** パネルの読みやすさ（文字サイズ・行間・距離）。手のひらのボタンが実機で出ることは確認済み。

**手のひらメニューの判定の実測。** 2026-12-17、XREAL Aura、1 人、4 Hz でサンプリング。
- 手のひらを意図して見ているとき: 視線との角度の中央値 15〜20°、10 パーセンタイル 3〜17°。手のひらの向きの内積はおよそ 0.96〜1.00
- 同じ手のひらを視野の左右の端に置くと、ヨーは ±34〜43° でも「向いている」のまま。下の端ではおよそ 18°（見ているときと区別がつかない）
- 無関係な作業中（タイピングの姿勢）の手で、向きだけの旧判定が出ていたもの: 視線との角度の中央値 31〜57°、一時的に 17° まで下がる
- 指の曲がりの平均（人差し指〜小指）: 開いた手 0.00〜0.05、力を抜いた手 0.40〜0.55、握った手 0.90〜0.97。たまたま開いている手 0.16〜0.19、手のひらを開いたまま反対の指で押しているとき 0.10〜0.13
- 向きだけの判定では、これらの無関係なフレームの全部でメニューが出た。視線 25° / 32° の円錐のゲート（楕円にする前）を足しただけで、264 サンプル中 5（短いちらつき）に減った
- 反対の手の `IndexTip` は、ボタンに触れている間も追跡され続けた（ボタンの中心から 2.6 cm、手のひらから 2.7 cm まで近づいても）。手のひらの手も「向いている」のままで、手が重なっても追跡は切れなかった

### ウィジェット（[#346](https://github.com/schwarz9791/chatter-agent/issues/346)）

★ **`.glb` は専用のシェーダー（`Resources/WidgetLit`）で描く。** `Universal Render Pipeline/Lit` はビルドに入れていない
（→ [`mascot-unity.md`](./mascot-unity.md)）ので、UniGLTF の既定のままでは材質が作れない。プロパティ名を URP/Lit に
合わせてあり、UniGLTF の生成器のシェーダーを差し替えるだけで読める（`Vrm/GlbLoader`）。

★ **掴みの経路はキャラクターと共有する**（`XrGrab`）。運び方・着地・案内の線・離したときの向きを 2 か所に書くと、
片方だけ直って食い違う。違うのは、歩行・補正のスライダー・揺れもの・歯車に触らないことと、向きの決め方だけ。

★ **手で回せるもの（3D モデル）は、離してもこちらへ向け直さない。** 向け直すと、回した向きが動かすたびに消える。
回す円は歩行範囲の円（`XrWalkAreaView`）をそのまま使い、ハンドルをモデルの正面に置く。
当たり判定は見た目より大きいので、つまんだ瞬間の角度の差を覚え、端をつまんでも向きを跳ばせない。

★ **浮かせる（`hover`）のは根ではなく中身。** 根は面に接したままなので、着地と案内の線はキャラクターと同じ計算で済む。

★ **頭に乗せるかは、平面より先に見る。** 平面は「足元にいちばん近い面」を採るので、昇降デスクの天板を下げた後のように、
使っていない高さの平面が頭の近くに残っていると、頭の上で離してもそちらに降りる。

★ **頭の動きは `ModelAnchor` からのずれにしてならす。** ワールドの位置をならすと、歩いている間ずっと遅れてついてくる。

★ **一覧は設定パネルのサブページにする。** レイ・つまみ・行のハイライトをそのまま使え、ペアリングのサブページと同じ
作りで済む。入口のボタンはマスコットのタブに置く。

★ **手のひらから一覧を開くときも、先にタブのページを組む。** タブの無いページの縮尺は、直近のタブのページの高さに
合わせる。組まずに一覧を出すと、起動後の最初の 1 回だけ大きく描かれる。

★ **手のひらの輪の中央に出すものは、向かい合うボタンの背の円に掛からない幅に収める。** 指したときの円はボタンより
大きい。当たり判定は付けない——付けると、隣のボタンを狙ったレイを吸う。

★ **行を足すときは、全部のタブの高さを比べる。** パネルの縮尺は一番高いタブで決まり、どのタブが一番高いかは
接続の仕方で変わる。

### 指している先にカーソルを出す（[#253](https://github.com/schwarz9791/chatter-agent/issues/253)）

**カーソルは、つまみが作用する対象を決める `XrGrab.Pick` の結果から描く。** つまんだ瞬間の `TryGrab` も
同じ `Pick` を通してから押す・掴む・歩かせる。判定を1つにしたので、見えている点とつまんだ先がずれない。
そのために、当たり判定と「押す・掴む・歩き出す」を分けた（`XrSettingsBridge.Pick` / `Press`、
`XrWalk.HitsHandle` / `GrabHandle`、副作用のない `XrWalk.WouldWalkTo` と `VrmCharacter.CanStartWalking`）。

★ **キャラ・パネル・平面だけでなく、歯車・手のひらのボタン・歩行範囲のハンドル・板も `Pick` に入れる。**
これらはつまみの優先順でキャラより先に見る。カーソルに出さないと、歯車越しにキャラを指したときに
「カーソルはキャラの上なのに、つまむとパネルが開く」になる。

★ **足元は、つまむと歩くかを先に見る**（`WouldWalkTo`）。歩くなら「掴める」見た目にしない。
検知した平面に当たらなくても、歩行範囲の中の床（`y = floorY` の無限平面）を指していればつまむと歩くので、
その床の点を「歩く先」としてカーソルに出す。円は検知した平面より広くなりうるうえ、平面は見失うこともある。

★ **掴んでいる間は、掴んでいる手のレイでカーソルを描く。** 掴んでいる間はほかの手のつまみを受け付けない
ので、代表の手で描くと、つまんでも何も起きない所に「掴める」が出る。

★ **パネルのハイライトは、そのフレームにどの入力も当てていなければ消す**（`XrSettingsBridge.LateUpdate`）。
追跡が外れた手や代表から外れたマウスは `UpdateHover` を呼ばなくなり、最後の行が光ったまま残る。

★ **何にも当たっていないときも、キャラまでの距離にリングを出す。** XREAL Aura の夜の室内では床が
検知されず（#255）、キャラと呼び出し口以外を指すと何も出なかった。奥行きは「目で追う」と同じ
関数（`XrCursorGazeSource.PointNearModel`）で決め、キャラを見ている目のピントのまま追えるようにする。
距離は足元ではなく**当たり判定の手前の面まで**にする。当たり判定のカプセルは奥行きに合わせてあり、
下ろした腕はその外に出る。足元までの距離だと腕より奥に置かれ、深度で腕に隠れる。

★ **描き方。** `Resources/WalkArea` のマテリアル（URP Unlit。深度テストは切り替えられない）を使い回す。
描く順を UI（3000）より後にしてパネルの背景に塗られないようにし、面に埋もれないようカメラ側へ少し浮かせる。
大きさは距離に比例させ、見かけの大きさを一定にする。グラスは加算合成なので、明るい色だけを使う。

### Mac の画面の中身を指している間は矢印を描く（[#336](https://github.com/schwarz9791/chatter-agent/issues/336)）

**映像に映る Mac のカーソルは、取得・エンコード・転送のぶん遅れて動き、指している先がつかみにくい。** 端末が指している先に
自分で矢印を描き、ChatterAgent は端末が指している間だけ映像からカーソルを消す（→ [`../protocol.md`](../protocol.md)「操作」）。

★ **矢印は板の面に沿わせる。** 円と同じくカメラへ向けて置くと、斜めに見ている板では矢印の片側が板の面より奥へ入り、めり込んで見えた。

★ **矢印の塗りだけは暗くてよい。** 白い縁で見えるので、加算合成で塗りが透けても困らない（Android XR のマウスのカーソルと同じ作り）。

測定条件（2026-12-17）: XREAL Aura、Mac のウインドウの共有、手と Aura に繋いだトラックパッド。指している間は映像の Mac のカーソルが消え、矢印だけになった。

### 背景に部屋を透かす（environment blend mode。[#119](https://github.com/schwarz9791/chatter-agent/issues/119)）

**ALPHA_BLEND を持てばそれ、無ければランタイムの推奨順（`xrEnumerateEnvironmentBlendModes` の並び）で最初の OPAQUE 以外の
environment blend mode にする**（ALPHA_BLEND を先にする理由は下「減光を共有中と視線に合わせる」の録画）。描かなかった所（カメラの背景はアルファ 0 の黒）から部屋が見える。グラス（光学シースルー）は
加算で重ね、ヘッドセット（ビデオパススルー）はカメラ映像にアルファで重ねる。自前の OpenXR feature
（`XrSeeThroughBlendFeature`）が `OnEnvironmentBlendModeChange` で要求する（呼ばれるのはセッションの準備時だけ）。

| ランタイム | 持つモード（既定は OPAQUE） | 選ぶもの |
|---|---|---|
| グラス（`XR_Glasses`） | OPAQUE / ADDITIVE | ADDITIVE |
| ヘッドセット（`XR_Headset2`） | OPAQUE / ALPHA_BLEND | ALPHA_BLEND |
| XREAL Aura | OPAQUE / ADDITIVE / ALPHA_BLEND | ALPHA_BLEND |

ログには `Available Environment Blend Modes: (2)` に続けて持つモードが並ぶ。OPAQUE のままだと背景は黒く、
グラスのエミュレータでは減光（Environment Visibility）のスライダーも動かせない。

★★ **「要求して通らなければ次を要求する」とは書けない。** `SetEnvironmentBlendMode` は後で適用される予約
（ネイティブ側の `m_NextBlendMode`）で、直後の `GetEnvironmentBlendMode` は予約前の値を返す。`XR_Headset2` で
ADDITIVE → ALPHA_BLEND と要求した直後の Get は OPAQUE を返し、それでも ALPHA_BLEND が効いた（2026-09-28）。
Get を見て次を要求する形だと、どのランタイムでも最後の要求が予約に残り、それを持たないランタイム（グラスに
とっての ALPHA_BLEND）では OPAQUE に戻される。列挙は `xrGetInstanceProcAddr` から
`xrEnumerateEnvironmentBlendModes` を引いて呼ぶ（IL2CPP でも `Marshal.GetDelegateForFunctionPointer` で動く）。
列挙に失敗したら ADDITIVE を要求する。

★ **ログの `(Selected)` は予約が適用される前の値。** ADDITIVE / ALPHA_BLEND が効いていても
`XR_ENVIRONMENT_BLEND_MODE_OPAQUE (Selected)` と出るので、効いたかどうかは見え方で確かめる。持つモードは
`[Mascot] XR: environment blend mode … (available modes: …)` の行で見る。

★ **AR Camera（`ARCameraFeature` + `ARCameraManager`。パッケージの「パススルー」）では代わりにならない。**
`ARCameraFeature.OnEnvironmentBlendModeChange`（`com.unity.xr.androidxr-openxr`）はパススルーの有無に応じて
ALPHA_BLEND / OPAQUE を要求し、ADDITIVE は要求しない。グラスでは OPAQUE に戻される。併用すると、カメラ停止時
（`AndroidOpenXRCameraSubsystem` の `SetPassthrough(false)`）の OPAQUE の予約でこちらの要求が上書きされうる。

★ **Extensions は要らない。** Extensions の Environment Blend Mode 機能は 1.3.0 で削除され、「Unity OpenXR
Android XR の AR Camera を使え」とある。Extensions の Passthrough は「メッシュ形の穴」で、背景全体ではない。
さらに 1.3.1 はマニフェストに大文字の `android.software.xr.api.SPATIAL`（`required="true"`）を混ぜる
（`androidxr-openxr` 1.4.1 が直したのと同じバグ。1.3.2 で修正）。

★ グラスは加算合成なので、キャラクターは暗い所ほど透けて見える。光学シースルーのグラスの見え方そのもの
（実機での見え方は #100）。

★ **自前の OpenXR feature は、設定アセットに登録されるまで `GetFeature<T>()` で見つからない。** batchmode の
`FixAll` は Editor の UI を開かないので、先に `FeatureHelpers.RefreshFeatures(BuildTargetGroup.Android)` を呼ぶ。

### ★★ XR Origin のトラッキング原点が切り替わる前に、頭の姿勢を読まない

`XROrigin` に `Device` を要求しても、切り替わるのは有効化の数フレーム後。その前はランタイム既定の原点
（床基準）の値が返り、切り替わった瞬間に原点が頭へ移る。**切り替え前の値で置くと、キャラクターが
頭の上へ外れて画面に何も映らない。エラーも警告も出ない。**

実測（2026-09-17 / `XR_Glasses`）: 配置の瞬間は `CurrentTrackingOriginMode=Unknown`・頭 `(0, 1.60, 0)`、
1秒後には `Device`・頭 `(0, 0, 0)`。`XrStage` は `CurrentTrackingOriginMode` が `Device` になってから
1フレーム置いて読む。切り替えは期限なしで待ち、期限は切り替え後の頭の追跡待ちにだけかける
（期限で切り替え前に置くと同じ外れ方をする）。

### ★★ `SetParent(parent, false)` はローカル姿勢をゼロにしない

`worldPositionStays: false` は「ワールドを保たない」だけで、ローカルの値はそのまま引き継ぐ。
`Main Camera` を Camera Offset の下へ付け替えると、**シーンに置いたデスクトップ用の位置 `(0, 0, -4)` が
ローカルに残る**。付け替えたら `SetLocalPositionAndRotation(zero, identity)` で明示的に消す。

### ★ 頭の姿勢はカメラの transform ではなく、追跡状態を確かめたデバイスから読む

`TrackedPoseDriver` がカメラへ書き込むのは Update / 描画直前。追跡状態になったフレームにカメラの
transform を読むと、まだ書き込まれていない値を拾う。`XrStage` は `InputDevices.GetDeviceAtXRNode(CenterEye)`
から、追跡状態と `centerEyePosition` / `centerEyeRotation` を同じデバイスで読む。

### ★★ `ModelAnchor` を拡縮すると、髪が横に流れたまま固まる（spring bone は拡縮に追従しない）

UniVRM の spring bone は、**コライダーの半径は毎フレーム `lossyScale` を掛けるのに、骨の当たり半径
（`m_jointRadius`）・剛性・重力は掛けない。** 骨の長さは初期化時の `lossyScale` で測るが、読み込み時の
初期化は `ModelAnchor` の下に入る前（等倍）に済んでいる。0.18 倍にすると、小さくなった頭のコライダーに
等身大の太さの髪が押し出され、**左の後ろ上の髪が横に流れた形で固まった**（2026-09-17 / `XR_Glasses`）。

`VrmStage.BakeSpringBoneScale` が、`ModelAnchor` が等倍でないときだけ、全ジョイントの当たり半径・剛性・
重力に縮尺を掛けてから `ReconstructSpringBone()` で作り直す（骨の長さもここで測り直される）。
剛性と重力を掛けるのは、骨が縮尺倍に短くなっても見た目の角速度を変えないため。

★ **`BlittableModelLevel.SupportsScalingAtRuntime` は使わない。** 剛性と重力に拡縮を掛けるフラグだが、
`SetModelLevel` で渡した値は結合バッファの作り直し（spring bone の登録や作り直しのたび）で既定に戻る。
しかも骨の当たり半径には効かない。

★ **拡縮は VRM の読み込みより前に済ませること。** `XrStage` は `AfterSceneLoad` で拡縮し、読み込みは
`VrmStage.Start` から始まるので間に合う。

読み込み後に大きさを変える経路（設定パネル。→ 上「空間に浮かぶ設定パネル」）も同じ
`BakeSpringBoneScale` を通る——渡す縮尺が「等倍からいまの縮尺へ」ではなく「変化の比」になる点だけが違う。

### ★ XR Origin に `HideFlags.HideAndDontSave` を付けない

`FindFirstObjectByType` から見えなくなる（→「`HideFlags.HideAndDontSave` のオブジェクトは
`FindFirstObjectByType` から見えない」）。AR Foundation の各 Manager など、`XROrigin` を探しに来る側が
見つけられなくなる。

### ★★ グラスの表示視野は狭い — 描けているのに視野の縁で切れる

`XR_Glasses` の画面は、グラスの表示視野の外が黒く切り落とされる。**起動時の正面から右 30° に置くと、
キャラクターの右半分が視野の縁で切れ、ミニチュアだと頭の飾りしか見えなかった**（ログ上は正しく配置され、
描画もされている）。既定の方位と足元の深さは、起動時の正面を向いたまま全身が視野に収まる範囲に留めてある。
実機の視野角での調整は #100。

### ★★ エミュレータのスナップショット（Quick Boot）は使えない

**背景の濃さ（Environment Visibility のスライダー）は毎回初期値に戻る。** アプリからは変えられない
—— アプリが握っているのは environment blend mode を ADDITIVE にする要求だけで、あのスライダーは
エミュレータ側の機能。実機（光学シースルー）にはそもそも無いので、**エミュレータ限定の手間**。

スナップショットで状態ごと持ち越そうとすると、どちらに転んでも駄目だった:

| やり方 | 結果 |
|---|---|
| 既定のまま終了 | `Not saving state: … Reason: UNSUPPORTED_VK_APP` で保存を拒否。**しかも既存の `default_boot` を消す** |
| `-feature VulkanSnapshots` を付けて終了 | 保存は通る。だが**復元するとエミュレータごと落ちる**（`VkDecoder::Impl::decode` の致命ログ → `abort`） |

Android XR は Vulkan 必須なので、この機能を切って回避することもできない。**`-no-snapshot-load` で
起動して、スライダーは毎回合わせる。** 壊れたスナップショットを残してしまったら
`~/.android/avd/<AVD>.avd/snapshots/default_boot` を消す（残っていると次の起動で同じクラッシュを踏む）。

### エミュレータでの実測（2026-09-17）

★ **公式ドキュメントは「Android XR Emulator は Unity / OpenXR アプリに対応しない」と書いているが、
システムイメージには OpenXR ランタイムが入っていて、Full Space で動く**
（`/system/etc/openxr/1/active_runtime.json`、`libopenxr.google.so`）。

| AVD（システムイメージ） | 結果 |
|---|---|
| `XR_Glasses`（Google Play XR Preview API v4） | `xrDesktopMode=full-space-unmanaged` で起動し、セッションは `FOCUSED` まで進む。空間固定・縮尺（0.18。髪は spring bone への焼き込みで XR 化前と同じ形）・待機モーション・発話 → ack まで通る |
| `XR_Headset2`（Google Play XR API v3） | `full-space-unmanaged` で `FOCUSED` まで進み、ALPHA_BLEND で部屋（シミュレートされた室内）が見える（2026-09-28） |
| XR Headset（Google Play XR API v1） | アプリは `READY` まで進むが、`com.android.systemui` が `Buffer processing hung up due to stuck fence. Indicates GPU hang` で ANR する。**使わない** |

- スワップチェーンはテクスチャ配列が `XR_ERROR_FEATURE_UNSUPPORTED` で一度失敗し、配列なしに落ちて描ける
- 背景は黒く、部屋は見えなかった。原因は environment blend mode が OPAQUE のままだったこと（→「背景に部屋を透かす」。2026-09-19 に ADDITIVE にして見えるようになった）
- `adb exec-out screencap -p` で撮ると、グラスの表示視野の外は黒く切り落とされて写る
- エミュレータのウィンドウでは、視野の中央でもキャラクターがやや縦につぶれて見える。`screencap` の画像（正方形）では比率は自然で、ディスプレイ（1920×1200）と片目の推奨描画サイズ（2560×2558）の縦横比が違う。実機での比率は #100
- 新しい APK の初回起動は、Home Space のときと同じく 30 秒以上白い

つまんで置き直す確認（2026-09-19 / `XR_Glasses` /
[#121](https://github.com/schwarz9791/chatter-agent/issues/121)）:

- 権限ダイアログは Full Space でも出る。`HAND_TRACKING` と `SCENE_UNDERSTANDING_COARSE` は
  1つのダイアログ（「目・顔・体の追跡とエリアのスキャン」）にまとまり、1回の Allow で両方許可される。
  2回目の表示では「Don't allow」が「今後表示しない」になる
- 平面はエミュレータでも来る（`HorizontalUp` が4枚）。いちばん低い面（床）は目の高さからかなり下にあり、
  そこへ落とすとグラスの視野の外に出る（下を向けば見える）
- ★ Google Play XR Preview API v4 rev.4 の image では、平面の多角形（`ARPlane.boundary`）の X が `extents` の約 11 分の 1 に
  潰れていて、頂点も輪郭順に並んでいない（→ [#240](https://github.com/schwarz9791/chatter-agent/issues/240)）。
  着地と表示は `extents` の矩形で判定するので、この潰れの影響は受けない
- ★ 平面を描くのに `ARPlaneMeshVisualizer` は使わない（`XrPlaneWires` が `extents` の矩形を `LineRenderer` と塗りのメッシュで描く）。
  表示の条件に `ARSession.state` があるが、このプロジェクトは `ARSession` を置いていないので線が常に消える
- ★ `pm revoke` で権限なしの状態を作るときは、`HAND_TRACKING` と `SCENE_UNDERSTANDING_COARSE` の両方を取り消す。
  同じグループなので、片方が許可されたままだと、ダイアログを出さずに許可し直される
- Hand tracking モードでは、aim がマウスを追い、クリック／ドラッグで `pinchValue` が 0 → 1。右手のみ
- ADDITIVE にすると部屋（シミュレートされた室内）が見え、目のアイコンのスライダー（Environment Visibility）で
  濃さを変えられる。離したキャラが机（`plane=-0.39`）と床（`plane=-0.87`）のどちらにも乗ることを目視で確かめた
- 掴んで動かせる／何も無いところでは掴まない／離すと平面に乗ってこちらを向く／見下ろすと顔が
  上を向いてこちらを見る／横へドラッグすると（体は離すまで向きを変えない）首がこちらへ回る、を確認した
- 権限を拒否（今後表示しない）しても落ちず、#99 の配置のまま。権限エラーは出続けない

★ **多角形の潰れは image の違いで起きる。** パッケージの版でも、眼鏡とヘッドセットの違いでもない。机の平面の値
（2026-11-05 / エミュレータ 37.2.13）:

| パッケージ | image | 動作 | `extents` | 頂点の最大（x, y） |
|---|---|---|---|---|
| 1.4.1 | Preview API v4 rev.4 | 眼鏡（Additive） | (0.612, 0.613) | (0.055, 0.613) |
| 1.4.1 | Preview API v4 rev.4 | ヘッドセット（AlphaBlend） | (0.612, 0.613) | (0.055, 0.613) |
| 1.4.1 | XR API v3 rev.2 | ヘッドセット（AlphaBlend） | (0.306, 0.306) | (0.612, 0.613) |

- パッケージ 1.5.1 と Preview API v4 rev.4、眼鏡の組み合わせ（[#240](https://github.com/schwarz9791/chatter-agent/issues/240)）も、上の 1・2 行目と同じ値になる
- v3 rev.2 は多角形の大きさが合っている代わりに、`extents` が半分になる
- 机の 8 頂点が輪郭順でないのは、どちらの image でも同じ。床の 17 頂点は輪郭順
- v3 rev.2 は AVD の `hw.device.name` を `xr_glasses_device` にしても、ヘッドセット（AlphaBlend）として動く
- 実機（XREAL Aura）では、潰れる以前にほとんどの面の頂点が空で返ることがある（→ 次節）

### XREAL Aura 実機の平面（[#255](https://github.com/schwarz9791/chatter-agent/issues/255)）

2026-11-24 / XREAL Aura / ChatterMascot の debug ビルド / `com.unity.xr.androidxr-openxr` 1.5.1 /
夜の室内、暗めの天板の昇降デスク（座りの高さ 72cm）。`xr.showPlanes` を ON にすると、平面の値が毎秒
`XR planes:` の行でログに出る。

★★ **ランタイムが返す面には、2 つの状態があった。** 同じ日に起動し直しただけで、どちらにもなった。
何がきっかけで切り替わるのかは分かっていない。

**古い面を抱えたままの状態**（3 回の起動。起動直後に 60 枚が届き、最後まで同じ 60 個の id のまま）:

- ★★ **同じ面を別の id で何枚も返す。** 実在の面 4 枚に対して `trackables` は 60 枚あった。重複は
  位置・大きさが同じまま一緒に更新され、大半は `trackingState` が `Limited`（`Tracking` も面ごとに数枚ある）
- ★★ **多角形（`boundary`）がほぼ空。** 頂点があるのは 60 枚のうち 1 枚（`class=Table`）だけで、机の面は
  重複も含めて全部 0 頂点だった。`PlaneWithinPolygon` では机に一度も着地できない
- ★★ **昇降デスクを動かした途中の高さの面が、消えずに残る。** 机の 26.5cm 上と 38cm 上に、机とほぼ同じ
  大きさ・位置の面が残っていた（同じ日の朝に机を上げ下げし、キャラが天板について上がるのを見ている）。
  分類は机と同じ `None` で、`Tracking` のものも混ざるので、アプリ側では机と見分けられない
  - 離したときは足元の高さに最も近い面を選ぶので、体の途中を横切る古い面には乗らない（座った姿勢で確かめた）
  - ★ **既知の制約: 古い面より上で離すと、古い面に乗りうる。** 離すときは足元の高さに最も近い面を選ぶので、足元が
    古い面より上にあればそちらに乗る（つまんでいる間の線と点で、降りる先は見える）。カーソルも、立って机の奥を指すと
    レイが先に古い面の矩形を通り、そちらに出る。アプリ側では直さない —— 古い面を見分ける手がかりが無い
- 机の前で部屋をゆっくり見回しても、新しい面は増えなかった

**作り直された状態**（4 回目の起動。起動の約 2 秒後に 60 枚が消え、1 枚から増えていった）:

- 頂点が入り（18 頂点）、分類（`Table` / `Floor`）が付き、どれも `Tracking`。古い天板の面は消えた
- 歩き回ると、面がその場で増えて広がる（1 分ほどで 1 → 13 枚）
- 同じ面の重複は、こちらでも起きる（机が 6〜8 枚）

どちらの状態でも、重複は中心が同じ面を 1 枚だけ描く（`XrPlaneWires`）。重ねて塗ると不透明になり、モデルを隠した。

- ★ **面の高さどうしの差は実物どおり。** 床から机までが 72.0cm（昇降デスクの設定は 72cm）、リビングテーブル
  までが約 63cm だった。一方、1cm 下げた後の見え方は、床がぴったり・机（暗いブラウン）がまだやや浮く・
  リビングテーブル（明るい木目）がややめり込む、と面ごとに違った。高さの値には差が出ていないので、平面の
  ずれではなく見え方の違いと見ている（推測）。一律の補正では揃えきれないので、浮いて見えた分だけ
  1cm 下げるに留める（設定 `xr.planeOffset` の既定 -1cm）
- ★ **検知した面の高さは部屋の明るさで変わる**（2026-11-27 / XREAL Aura / ChatterMascot 0.4.5）。昼は実物の天板に近く、
  夜になるにつれて高くなる。夜の机では、1cm 下げた後もキャラが天板から 1〜3cm ほど浮いて見えた（目視。キャラの背丈を
  物差しにした目安）。面そのものは天板の 2〜4cm 上に出ている計算になる。同じ机でも 1 日の中で合う値が変わるので、
  すぐ触れる場所（タップで出るスライダー）で合わせ直せるようにした
- ★ **深度への Raycast は当たらない。** 「Android XR: Raycasts」を有効にして `SCENE_UNDERSTANDING_FINE` を許可し、
  `ARRaycastManager.Raycast(…, TrackableType.Depth)` を真下と視線（目 → 足元）の両方で計 14 回試して、
  当たりは 0 だった（サブシステムは作られる）。FINE の確認を出す見返りが無いので使わない
- ★ **`W operator(): Failed to get scene plane.` はフォーカス中に出る。** 古い面を抱えた状態で、マスコットの
  プロセスから毎秒約 7,400 行。重複した面の取得に失敗しているぶんと見ている（推測）。起動直後の数秒は
  `com.android.systemui` からも出る
- **Home Space へ移ると、アプリは止まる**（`APP_CMD_LOST_FOCUS` の約 3 秒後に `PAUSE` → `STOP`）。止まっている間の
  警告は 0 行で、戻った後も面は 60 枚のまま着地できた。エミュレータで見えた「フォーカスが無い間の警告の洪水」と
  「戻った後に面が返らない」（[#158](https://github.com/schwarz9791/chatter-agent/issues/158)）は、実機では起きない

**グラスを外して置いておく（スリープ）**（[#312](https://github.com/schwarz9791/chatter-agent/issues/312)）。グラスを外すと
`PowerManagerService` に `XR Doff detected` が出てスリープし、アプリは `focus=False` と `pause=True` で止まる（この 2 つの順は前後する）。

- ★★ **戻った後に面が全部「大きさ 0・頂点 0・`Limited`」のまま戻らないことがある**（2026-12-08、60 枚。アプリの
  起動し直しで戻る）。「古い面を抱えた状態」のまま眠らせたときに限らない（下の 2026-12-23 の 2 回目は、作り直しが始まった後に眠らせて起きた）
- 2026-12-14 / XREAL Aura / debug ビルドでは、10 秒と 12 分のスリープのどちらも、戻った直後は面が 0〜1 枚（大きさ 0）で、
  1〜2 秒で作り直された面が届いて着地できた。この日はスリープの前に「作り直された状態」へ移っていたので、上の症状は再現していない
- ★ **「古い面を抱えた状態」から「作り直された状態」への切り替わりは、起動直後に限らない。** 同じ日、起動の約 4 分後に
  57 枚が一度に消え、1 枚から作り直されていった
- 2026-12-14 / XREAL Aura / debug ビルドで、12 分のスリープの後、同じ机の面の高さが約 10cm 違った。空間の原点が
  ずれたと見ている（ほかのアプリでも、スリープの後は置いたものがずれる）。アプリ側では直さない
- ★ **古い面を抱えたまま眠らせても、必ず壊れるわけではない。** 2026-12-15 / XREAL Aura / debug ビルドで、検知の開始から
  約 1 秒で 39 枚が一度に届いた（古い面を抱えた状態と見ている）まま約 6 分眠らせた。戻った直後は 0 枚で、約 1 秒後から
  作り直された面が届き、着地できた
- ★★ **2026-12-23 / XREAL Aura / debug ビルドで、死んだ状態から自動の立て直しで戻った。** 約 12 分のスリープ（途中で一度、短く
  起きている）の後、23 枚が全部大きさ 0・`Limited` で届いて約 9 秒変わらず、`rebuild attempt 1/3` の約 2 秒後に 24 枚中 13 枚に
  大きさが付き、着地もできた。立て直すまで、システムが配る面の束（logcat の `[ScenePlanesFMQ] Read latest … bundle with 23 planes`）も
  毎秒 23 枚のままで、立て直した瞬間に 0 枚になってから増えた。地図の位置合わせ（`[Persistence] Localization timed out`）は
  立て直しの前後とも失敗していたので、位置合わせが済んで戻ったのではない
  - 同じ日の 1 回目（約 13 分）は、立て直しなしで戻った。戻った直後の約 10 秒は 25〜33 枚のうち大きさのある面が 1 枚だけで、
    その後 1 分ほどかけて増えた。★ 1 枚でも大きさがあれば自力で戻る途中のことがあるので、そこでは作り直さない
  - 2 回とも、グラスを外す頃（スリープの約 30 秒前と約 7 秒前）に面が一度に消え、新しい id の面が 1 枚から増え始めた。外す動きが
    切り替わりのきっかけと見ている（推測）
  - 1 回目は、戻った後にキャラクターが右へずれて見えた（上の、空間の原点のずれと見ている）
- **備え（`XrPlaneWatch`）**: 面は届いているのに大きさのある面が 1 枚も無い状態が続いたら、ランタイムの平面トラッカーを
  作り直す。上限まで試しても戻らなければ、アプリの再起動を案内するトーストを 1 回出す。`XR plane watch:` の行は、
  面の枚数などが変わったときと、フォーカス・一時停止のたびに出る。`rebuild attempt` → `recreated the plane tracker` の後に
  `sized` が 0 より大きくなれば効いた
- ★★ **トラッカーを作り直すには、セッションのサブシステムまで破棄する。** `com.unity.xr.androidxr-openxr` 1.5.1 の
  `libUnityARFoundationAndroidXR.so` を逆アセンブルして確かめた（シンボルは残っている）。パッケージを上げたら確かめ直す

  | 手 | ネイティブで起きること |
  |---|---|
  | 検知モードを `None` → `Horizontal` | 取得した面をふるい分ける変数が変わるだけ。トラッカーには触れない |
  | `ARPlaneManager` を無効 → 有効 | `Stop()` が空なので何も起きない |
  | 平面のサブシステムを破棄して作る | トラッカーは共有の `TrackersHelper` が持っていて残る。同じものを使い続ける |
  | セッションと平面のサブシステムを破棄して作る | `TrackersHelper` ごと破棄され（`xrDestroyTrackableTrackerANDROID`）、次に面を取るときに作られる |

  - ★ **破棄は平面 → セッション、作成はセッション → 平面の順。** 平面の側はトラッカーのハンドルを覚えていて、
    `TrackersHelper` が無いと null を参照する
  - ★ **`ARTrackableManager` は、サブシステムを差し替えても前の面を捨てない。** 新しいサブシステムは前の面を「消えた」と
    報告しないので、残骸が残る。先に検知モードを `None` にすると、ネイティブが全部の面を消えたと報告して片付く
  - `XRLoaderHelper.DestroySubsystem` / `CreateSubsystem` は公開なので、リフレクションは要らない
    （`OpenXRLoaderBase` が `internal new` で隠しているので、`XRLoaderHelper` として呼ぶ）
  - アンカーは `TrackersHelper` を使わないので、作り直しても巻き込まれない
  - ★★ **前のトラッカーを破棄してから次で面を取り始めるまで、間を空ける。** システム側の平面検知は、使う人が居なくなると止まる
    （logcat に `XRScenePlaneProvider: Stopped scene planes tracking`）。同じフレームで作り直すと、XREAL Aura では解除と登録が
    同じミリ秒に起き、止まらないまま使い回された（2026-12-23。`[Scene Planes] Removed … refCount=0` と `Added … refCount=1` は
    出るのに、`Stopped` / `Started` が出ない）。アプリの起動し直しでは止まって動き直すので、間を空けないと起動し直しと同じ効果にならない。
    1 秒空けると `Stopped` → 約 1 秒後に `Started` が出た（同じ日・XREAL Aura・debug ビルド・1 回）
    - ★ **エミュレータでは、間を空けなくても `Stopped` / `Started` が出ていた。** システム側が止まるかどうかは実機で見る。
      エミュレータで分かるのは、作り直しで落ちないことと、前の面が残らないことまで
  - **作り直した直後の面は、死んだ状態と同じ姿をしている。** XREAL Aura で作り直すと、最初は 60 枚が全部大きさ 0・`Limited` で
    届き、約 1 秒で 55 枚に大きさが付いた。死んだ状態は、面の一覧だけ届いて中身が届かないまま止まったものと見ている（推測）。
    面の id は作り直す前と同じだったので、システムは検知を止めても面の一覧を捨てない
  - ★ **作り直したトラッカーも、死んだ状態（面はあるのに全部が大きさ 0・`Limited`）で始まることがある。** 2026-12-23 /
    `XR_Glasses` エミュレータで、間を空けずに 16 回作り直して 2 回（どちらも起動直後で Mac の負荷が高いとき）。もう一度作り直すと
    面が 4 枚とも戻った。1 回で諦めず、間隔を空けて再試行するのはこのため。XR エミュレータで死んだ状態を見られるのも、
    今のところこの経路だけ（ホームへの移動や `KEYCODE_SLEEP` から戻っても死ななかった）

### ビルド設定（`AndroidPlayerSettings.FixAll`）

| 項目 | 値 | なぜ |
|---|---|---|
| XR Plug-in Management | **Android にだけ** OpenXR ローダー。feature は Android XR Support / Hand Interaction Profile / Android XR: Session / Android XR: Planes と、自前の Chatter Mascot: See-Through Blend の5つ | Standalone に割り当てないので macOS ビルドは変わらない。Session は Planes の Project Validation が要求するので有効化する（有効にすると、パッケージが `OpenXRLifeCycleFeature` も連動して有効にする） |
| Graphics API（Android） | **Vulkan 単独** | URP で Android XR を使うときの必須設定 |
| `Mobile_Renderer` の Post Processing | **無効**（`postProcessData` を外す） | Project Validation の error。`PC_Renderer` は触らない |
| OpenXR の Offscreen Rendering Only (Vulkan) | **無効**（`OpenXR Editor Settings.asset` の `m_vulkanOffscreenSwapchainNoMainDisplay`） | パッケージの既定は有効。有効だと XR が起動しない端末が真っ黒になる（→ 下の「OpenXR の Offscreen Rendering Only を切る」） |

★ **`Android Mouse Interaction Profile` も `FixOpenXrFeature` で有効化する**（`XrGrab` の
`AndroidMouseInteraction` バインドが要る）。無効のままだとマウスの入力が来ないだけでエラーは出ない。

★ **`Mobile_RPAsset` の `m_PrefilterXRKeywords` は、XR を有効にしたビルドで URP が `1 → 0` に書き換える。**
戻さないこと（XR 用のシェーダーバリアントを削らせないための値）。

★ **Unity を回すと追跡ファイルが汚れる。** `Assets/XR/Settings/OpenXR Package Settings.asset` は
Editor に入っているモジュール（ここでは Web）の枠が生える。
我々のものではないのでコミットしないこと。

★ **`Keys` は Editor にインストールされている Build Support モジュールと一対一で対応する。**
`01`=Standalone（macOS の Editor 本体）/ `07`=Android / `0d`=WebGL。実測したマシンの
`unity editors` は `Platforms: Android, Android SDK & NDK Tools, OpenJDK, Web` を返し、
`Keys` は `01000000070000000d000000` だった（2026-09-21 / Unity 6000.3.14f1）。

★ **全 `BuildTargetGroup` を舐めているのではない。** 舐めているなら iOS(4) や WSA(14) も
生えるはずで、生えていない。生えるのはモジュールが入っている枠だけ ——
`docs/mascot.md` が要求するのは Mac / Android Build Support だけなので、Web を
入れていない構成が正。この枠は出荷物ではなく、コミットしない理由もそこにある。

★ **切り分けた範囲では、引き金は `test.sh` × `Library/` が無いとき。** `run.sh` では出ない
（`-buildTarget OSXUniversal` を付けても出ない）。ビルド経路は確かめていない。`Library/` が
要るのは、リフレッシュが `SessionState`（実体は `Library/` の中）で「Editor を開いた最初の1回
だけ」に制限されているため。新規作成のときだけ `fileID` がランダムに振られる（実測3回とも別の値）。

★ **一度コミットすると、そのマシンでは差分が止まる。** 既存のエントリは作り直されず
再利用されるため（実測: 冷えた `Library/` で2サイクル、ファイルのハッシュが不変）。
**だからといってコミットしないこと** —— 止まるのは同じモジュール構成のマシンだけで、
構成が違う人には出所不明の差分として残る。

★ **消したければ Web モジュールを外す。** Unity Hub にも `unity` CLI にもモジュール削除の
機能は無く、`PlaybackEngines/WebGLSupport` を手で消して `modules.json` の該当エントリを
`"selected": false` にする必要がある（非公式な手順。戻すには再ダウンロード）。

★ **外すと本当に止まる（実測）。** 上の手順を踏んだうえで、再現条件そのもの（`Library/` を
退避してから `test.sh`）を走らせた。`Keys` は `0100000007000000` のままで、追跡ファイルは
1つも汚れなかった。`modules.json` の差分は `webgl` の `"selected"` の**1行だけ**で、
Android 系のエントリには触れない。`Library/` は 12G → 2.3G に減った
（2026-09-21 / Unity 6000.3.14f1 arm64 / EditMode 815 件は通過したまま）。

- **失敗したビルドは後始末をしない** —— XR Simulation の設定は `Assets/XR/Temp/` へ退避されたきり
  元の場所から消え（追跡ファイルの**削除**として出る）、`ProjectSettings.asset` の
  `preloadedAssets` には XR の項目が足されたまま残る。退避先の `Assets/XR/Temp/` は
  `.meta` ごと `.gitignore` 済みだが、**消えた側と `ProjectSettings.asset` は追跡ファイルなので
  人が戻すしかない**。★★ **戻すときは退避先を先に消すこと。** 残したまま次に Unity を回すと
  同じ GUID のアセットが2箇所にあることになり、**Unity が原本の GUID を振り直す**
  （`.meta` の差分として出る。参照している側が壊れる）。退避先は ignore 済みで `git status` に
  出ないので、忘れやすい ——
  `unity_build_player`（`scripts/unity.sh`）は失敗時に `Assets/XR/Temp/` の有無を見て
  `git checkout` の手順を画面に出すだけで、自動では戻さない
  （編集の途中でビルドが失敗したときに、その編集ごと戻してしまわないため）

★ **マニフェストの XR まわりはパッケージが注入する**（`XR_ACTIVITY_START_MODE_FULL_SPACE_UNMANAGED`、
`android.software.xr.api.openxr` / `android.software.xr.api.spatial`、`android.hardware.vulkan.version`、
Hand Interaction Profile からの `android.hardware.xr.input.hand_tracking` の `uses-feature`
[`required="true"`]）。手で書かない。`AndroidManifestPostProcessor` は **`HAND_TRACKING` 権限だけは
自前で足す**（パッケージが書くのは Hand Tracking Subsystem の feature を有効にしたときだけ。→
「キャラを手で置き直す」）。`INTERNET` / `usesCleartextTraffic` とは共存する。確かめるときは
`aapt2 dump xmltree`（→「マニフェストは静的に置かず、Gradle 生成後に注入する」）。

★ **Project Validation の残りは `FixAll` が `[Build]` で出す。** 公開 API が無いので
`BuildValidator.GetCurrentValidationIssues` を reflection で呼んでいる。

### ★★ OpenXR の Offscreen Rendering Only を切る（[#184](https://github.com/schwarz9791/chatter-agent/issues/184)）

OpenXR パッケージの Editor 設定「Offscreen Rendering Only (Vulkan)」（`Assets/XR/Settings/OpenXR Editor Settings.asset`
の `m_vulkanOffscreenSwapchainNoMainDisplay`）は**既定で有効**。有効のまま Android に OpenXR ローダーを
割り当てると、ビルド処理（パッケージの `OpenXRBuildProcessor`）が `boot.config` に
`xr-use-vulkan-offscreen-swapchain-no-main-display-buffer=1` を書き、**Unity は画面用のバッファを作らない。**
XR が起動したかどうかに関わらず効くので、XR の無い端末（平面表示）では何も映らない。パッケージ自身も
「handheld では無効にすべき」と説明している。型（`OpenXREditorSettings`）が internal なので、
`FixAll` は `SerializedObject` でフィールド名を引いて切る。

★ **Project Validation では検出されない。** パッケージの検査（`VulkanOffscreenSwapchainAndroidValidationRule`）は
有効なローダーが1つなら合格を返すので、OpenXR だけを割り当てるこのプロジェクトでは値が有効でも素通りする。
`BuildAndroid` は `FixAll` を呼ばず、アセットを作り直すと既定（有効）に戻るので、`validate.yml` の
`unity-macos-identity-settings` が grep で守っている。

- **症状**: スクリプト・音・モーション・VRM の読み込みは正常で、エラーも出ない。画面だけ黒い
- **XR エミュレータでは気づけない。** XR が起動すると OpenXR のスワップチェーンへ描くので、画面用のバッファを使わない
- 無効にしても `XR_Glasses` は従来どおり `FOCUSED` まで進み、空間固定して描ける（2026-10-05）

見分け方:

- `adb shell dumpsys SurfaceFlinger` で、アプリの `SurfaceView[…](BLAST)` レイヤーの `geomLayerBounds` を見る。
  `0×0` ならフレームが一度も届いていない（届いていれば窓の大きさになる）。`screencap` で撮れない端末でも読める
- APK の `assets/bin/Data/boot.config` を `unzip -p` で読む

効かなかった切り分け（INAIR Pod / Android 14 / Adreno 643 / 2026-10-05）:

| 変えたもの | 結果 |
|---|---|
| Graphics API を GLES3 単独にする | 黒いまま（`boot.config` には同じ値が入る） |
| XR の起動時の初期化を止める（`m_InitManagerOnStart: 0`） | 黒いまま |
| マニフェストの XR 宣言（`uses-feature` と `PROPERTY_XR_ACTIVITY_START_MODE`）を外す | 黒いまま |
| OpenXR ローダーごと外す | **映る**（ビルド処理がこの値を書かなくなるため） |

## Android の必須設定はなぜその形か

`XR_ACTIVITY_START_MODE` の値が **`XR_ACTIVITY_START_MODE_FULL_SPACE_UNMANAGED`** なのは、
Spatial Containers を使わないから。`MANAGED` は Jetpack XR 専用ではなく、Spatial Containers には
[standalone の OpenXR アプリでも `MANAGED` が要る](https://developer.android.com/develop/xr/openxr/spatial-containers)。
`MANAGED` にしても他のアプリとは並ばないので、変える理由が無い（→「Spatial Containers で既製アプリと並べる」）。

`uses-feature` は **`android.software.xr.api.openxr`**（`android.software.xr.immersive` ではない）。
どちらも Unity 側で手書きしない（→「マニフェストは静的に置かず、Gradle 生成後に注入する」）。

## なぜ Unity なのか（Jetpack XR ではなく）

Jetpack XR の SceneCore では **VRM を本来の見た目で扱えない**。

| | SceneCore 1.0.0 時点（公開 API は 1.0.0-beta02 から変わっていない） |
|---|---|
| `VRMC_vrm` / `VRMC_materials_mtoon` / `VRMC_springBone` | いずれも**非対応**（[対応 glTF 拡張の公式リスト](https://developer.android.com/develop/xr/jetpack-xr-sdk/add-3d-models#gltf-extensions)） |
| モーフターゲット操作 API | `morph` / `blendShape` / `setWeight` が**公開 API に0件** |
| ボーン操作 | `GltfModelNode.localPose` / `localScale` に setter あり |
| アニメーション制御 | `GltfAnimation.pause()` / `seekTo()` / `setSpeed()`（experimental） |
| 自前メッシュ | `MeshEntity.setBoneTransforms()` でスキニングできる。ただし VRM の読み込み・MToon・spring bone・表情はすべて自作になる |

VRM の表情（`happy` / `blink` / `aa` など）はモーフターゲット実装なので、SceneCore では直接操作できない。
**UniVRM が expressions / spring bone / lookAt をすべて備える唯一のルート**であり、UniVRM は Unity 前提。

## なぜ Full Space なのか

> **Home Space** — It does not support spatial panels, **3D models**, or an app's spatial environments.
> **Full Space** — One app runs at a time, with no space boundaries. **All other apps are hidden.**
>
> — [Design Foundations | Android XR](https://developer.android.com/design/ui/xr/guides/foundations)

Unity / OpenXR / WebXR アプリは[そもそも Full Space でしか動かない](https://developer.android.com/design/ui/xr/guides/openxr)ので選択の余地はない。

ターゲットの **XREAL Aura は光学シースルー**なので、Full Space が隠すのは「他の Android アプリ」だけで、
レンズ越しに見える物理的な Mac の画面は実光として残る。**この一点が本プロジェクトの成立根拠**。
実機でも成り立った（→ 次節）。

## XREAL Aura 実機で確かめた前提（[#25](https://github.com/schwarz9791/chatter-agent/issues/25)）

2026-11-26 / XREAL Aura（adb では `Android_XR_Puck`、Android 14）/ ChatterMascot 0.4.4。

| 項目 | 結果 |
|---|---|
| Android XR の対応 | Full Space で動く。`android.software.xr.api.spatial=4`、`android.software.xr.api.openxr=65538`。blend mode は Opaque / Additive / AlphaBlend が選べる |
| Full Space の間、レンズ越しに Mac の実画面が読めるか | 読める（目視） |
| Aura を Mac の外部ディスプレイとして同時に使えるか | 使えない。外部ディスプレイの機能は別のアプリで、開くとマスコットが隠れる（他のアプリを開いたときと同じ。→ 下「Spatial Containers で既製アプリと並べる」） |
| クライアント側にエンジンを置かずに音が出るか | 出る（サーバー合成） |
| 床の平面検知 | 使える。精度は甘い（→ 上「XREAL Aura 実機の平面」） |

★ **外部ディスプレイと Spatial Containers がどちらも排他なので、Mac の画面を XR に出す道は自前の配信だけ**（→ 下「Mac の画面を XR 側に出す」）。

性能（fps・発熱・待機の電力・発話の遅れ）は測っていない（[#100](https://github.com/schwarz9791/chatter-agent/issues/100) は計測を省いて閉じた）。

## 代替案: Home Space + 2Dパネル（優先度低）

「本当にそこにいる」感を最優先するなら Full Space 案を採る。ただし他の Android アプリと
並べたくなった場合の逃げ道として記録しておく。

Unity を **XR機能なしの通常 Android アプリ**としてビルドすれば Home Space の2Dパネルとして動き、
Android版 Claude アプリ等と並べられる。引き換えに空間的な実在感は失われる（#97 の APK がまさにこの形）。
パネルには `_ × [] [ ]` のタイトルバーが付く。実機では試していない。

## Mac の画面を XR 側に出す（[#236](https://github.com/schwarz9791/chatter-agent/issues/236)）

マスコットは unmanaged Full Space で動くので、他のアプリは隠れる。Mac の画面を XR 側へ持ってくる方法を2つ比べた。

- **Composition Layer に映す** —— Mac の画面を H.264 で流し、XR 側で `MediaCodec` から Android Surface を通して板（quad レイヤー）に出す。Full Space のまま動く
- **Spatial Containers で既製アプリと並べる** —— マスコットを managed Full Space の bounded コンテナ（箱）に入れ、Chrome リモートデスクトップなどの既製アプリを横に開く。映像も操作も既製アプリに任せられる

**Composition Layer に映す方を採る。** エミュレータで最後まで動いた。依存が増えず、キャラの歩行と置き直しが箱の中に
限られない。その代わり、映像の配信と、その認証と暗号化を自前で持つ。

Spatial Containers は XREAL Aura の実機で試した。他のアプリを開くとマスコットの箱ごと最小化されるので、並べられない
（→ 下「Spatial Containers で既製アプリと並べる」）。

本実装は [#237](https://github.com/schwarz9791/chatter-agent/issues/237)。検証のコードは main に入れず、
[`spike/issue-236-surface`](https://github.com/schwarz9791/chatter-agent/tree/spike/issue-236-surface) に残してある。

測定条件（2026-11-03。実機の代わりにしないこと）:

| 項目 | 値 |
|---|---|
| Mac | MacBook Pro（Apple M1 Max） |
| エミュレータ | 37.2.13 |
| `XR_Glasses` | Google Play XR Preview API v4 rev.4（`spatial=3`、ADDITIVE） |
| `XR_Headset_API_34` | Google Play XR API v3 rev.2（`spatial=3`、ALPHA_BLEND） |
| パッケージ | Unity 6000.3.14f1、`androidxr-openxr` 1.5.1、`openxr` 1.19.0、`compositionlayers` 2.4.0 |
| 映像 | 1920×1080、H.264、`h264_videotoolbox`、B フレームなし、30fps。デコーダーは `c2.goldfish.h264.decoder` |
| 板 | 幅 1.2m の quad。視点から奥行き 1.1m、キャラの 0.5m 奥 |

### Composition Layer に映す

| 確認項目 | 結果 |
|---|---|
| ランタイムの対応 | 両 AVD が `XR_KHR_android_surface_swapchain`（Version 4）を返す。`Composition Layers Support` を有効にしても、マニフェストの差は版番号だけ |
| 端末内の動画 | 両 AVD で出る。30fps で安定 |
| キャラとの重なり | 順序だけで決まる（下の表）。穴あけの板で前後を合わせられる |
| 背景の透過 | 両 AVD で両立する。キャラの描画と environment blend mode はそのまま |
| Mac の画面 | `XR_Glasses` で動く。遅延の中央値 433ms（5回、416〜433ms）、30fps |
| 空間固定 | 視点を動かしても板は部屋に固定されたまま（`XR_Headset_API_34`） |

重なりは順序だけで決まり、板とキャラの位置は関係ない:

| | 順序 −1（板が下） | 順序 +1（板が上） |
|---|---|---|
| 板がキャラの奥 | 正しい | キャラが板に隠れる |
| 板がキャラの手前 | キャラが板の前に出る | 正しい |

★ **順序 −1 に穴あけの板を足すと、どちらの前後でも正しくなる。** レイヤーと同じ位置に、深度とアルファ 0 だけを
書く quad を `Geometry-1` で置く。奥のキャラは深度で隠れ、手前のキャラはアルファ 1 で板を隠す。`XR_Glasses` と
`XR_Headset_API_34` の両方で、両方の前後を確認した。キャラが板を突き抜けて歩いても、板より奥の体だけが隠れる。

板を動かしたとき（`XR_Glasses`）:

- 動かしても拡縮しても映像は切れない。`QuadLayerData.Size` と transform の変更は `ModifyNativeLayer` で姿勢と大きさを更新するだけで、AndroidSurface のスワップチェーンは作り直されない。操作の間、`first frame rendered` は再び出なかった
- 幅 1.2m を 1.1m 先に置くと横に約 57° を占め、視界をほぼ覆うように見えた。1.5m（約 44°）にすると、視界に余白が残る

文字の読みやすさ:

- 上の板のサイズで、映像の中の 16px は余裕、14px はやや小さい、12px は読みたくない（`XR_Glasses`、ダークの画面、エミュレータの窓を 4K ディスプレイに約 1870×1200 で表示した目視）
- `XR_Glasses` のダークの画面は、背景が透けて文字だけが浮く。ライトの画面は白い板が部屋を覆い、文字は部屋の色で抜ける
- `XR_Headset_API_34` は板が不透明なので、ダークもライトもそのまま読める

★★ **OpenXR アプリが前面にいる間は、システムの減光が効かない。** `XR_Glasses` で Environment Visibility を動かしても
「Dimmer is disabled」が出て変わらない（`PassthroughDimmerManager: Showing dimmer disabled toast due to current state pt=Disabled, vr=AppOpenXr(enabled=true, ...)`）。
[`XR_ANDROID_global_passthrough_dimming`](https://developer.android.com/develop/xr/openxr/extensions/XR_ANDROID_global_passthrough_dimming)
によると、アプリが減光を指定しなければ、パススルー有効時の既定は 0.0（透明）。Full Space を起動するとシェードが
透明になるのは、この既定と合う。アプリからの要求は `ARCameraFeature` を有効にしなくても通る。拡張を自前の feature の `OpenxrExtensionStrings` で有効にし、static の `TryRequestGlobalDimmingLevel` を呼ぶ。ネイティブ側で頼っているのは有効な `OpenXRLifeCycleFeature` だけで、`xrEndFrame` のフックが `XrGlobalDimmingFrameEndInfoANDROID` を毎フレーム繋ぐ。

★★ **ADDITIVE の間は要求が無視される。** `XR_Glasses`（2026-11-04）で、構造体が `xrEndFrame` に繋がって戻り値も成功なのに、現在値は 0.0039 のままで、HAL にも届かなかった。

| blend mode | 要求 | `xrGetGlobalDimmingLevelANDROID` |
|---|---|---|
| ADDITIVE | なし | 0.0039 |
| OPAQUE | なし | 0.9961 |
| OPAQUE | 0.25 / 0.5 / 0.75 | そのまま（約 0.1 秒で HAL に届く） |
| ADDITIVE に戻す | 0.75 のまま | 0.75（部屋だけ暗くなる） |
| ADDITIVE | 0.25 | 0.75 のまま |

OPAQUE で値を届けて戻せば、部屋だけを暗くできる。5 段すべてで、ADDITIVE に戻して 0.5 秒後に読み直しても値は要求と一致した。値が残るのは仕様に書かれた動きではなく、仕様には「要求が今の値と違えばランタイムは honor しなければならない（must）」とあるので、実機では ADDITIVE のまま効くのかもしれない。XREAL Aura では ADDITIVE のまま効いた（→ 下「減光を共有中と視線に合わせる」）。OPAQUE の間はエミュレータだと背景が真っ黒になる。ランタイムの `oxr_session_frame_end` は blend mode を見ずに値を渡しているので、無視しているのはコンポジタ側（SurfaceFlinger の中の CPM）と見られる。バイナリを読めないので、理由までは確かめていない。

★★ **OPAQUE の途中で要求を変えると、その値が届かないことがある。** `XR_Glasses`（2026-11-04）で、0 から 0.5 を要求して OPAQUE にし、すぐ 0 を要求すると、0.5 が HAL に届いたあと 0 が届かず、部屋が暗いまま残った。そのまま OPAQUE を 0.5 秒保っても、一度戻してもう一度 OPAQUE にしても届かない。同じ値のまま約 1.7 秒後の OPAQUE では届いた。`TryRequestGlobalDimmingLevel` は値を静的変数に書くだけなので、同じ値で呼び直しても何も変わらない。

次の要求を OPAQUE の開始から 2〜6 フレーム後（5 通りを 4 回ずつ）に出して比べた。

| 次の値を要求する時機 | 20 回のうち暗いまま残った回数 |
|---|---|
| すぐ（実行中の処理を止めて要求する） | 2（どちらも 4 フレーム後） |
| 今の値を届けて ADDITIVE に戻してから | 0 |

理由はコンポジタの中なので確かめていない。仕様の「イベントに応えて値を更新すれば、次の変更がランタイムに確実に伝わる」と関係するのかもしれない。パッケージがこのイベントを購読するのは `ARCameraFeature` が有効なときだけ。

対応レベルは `TryGetSupportedDimmingLevels` で読める（`ARCameraFeature` は無効のままでよい）。`XR_Glasses` は 0.0039 / 0.25 / 0.5 / 0.75 / 0.9961 で、AVD の `config.ini` の `hw.dimmingLevels` と同じ。`XR_Headset_API_34` は同じランタイムのバイナリだが、`IsSystemExtensionEnabled` が false で非対応。

★ **丸め方は文書と違う。** パッケージの文書は「一番近いレベル」、仕様は「一番近いレベルに対応付けてもよい（may）」と書くが、`hw.dimmingLevels=0.00390625,0.4,0.99609375` で起動した `XR_Glasses` は要求以下のレベルへ切り下げた（0.25 → 0.0039、0.5 → 0.4、0.75 → 0.4、1 → 0.9961）。

★ `adb exec-out screencap` は、ときどき真っ白な画像（約 5KB）を返す（2026-11-04 に 22 枚中 2 枚。段とは関係がなく、前後の画像とログは正常）。1 枚だけで判断しない。

減光を掛けたままアプリを離れたとき（`XR_Glasses`、板が出ていて画面共有時 75%。板が消えると通常時の値を要求する）:

- ホームに出ると、部屋は元の明るさに戻る。アイコンから戻った直後に読むと、離れるときに要求した通常時の値（25%）が残っていた（2026-11-12。許可ダイアログから戻ったときも同じ）。残ることは仕様に書かれていないので、フォーカスが戻ったら設定の値を要求し直す。届いていれば OPAQUE は挟まない
- アイコンから戻るときにフォーカスが揺れ、板が 2 回作られることがある。通常時 0 のとき、要求は 0.75 → 0 → 0.75 と 0.4 秒ほどの間に変わる
- `am force-stop` で落としても、約 0.7 秒でシステムが 0.0039 に戻す。暗いまま残らない

★ **`adb shell input keyevent KEYCODE_HOME` と `am start` で戻すと、画面が映らなくなる。** セッションは FOCUSED で `first frame rendered` も出るのに、部屋だけ（減光 0% でも同じ）か真っ白のままで、`current=0.00` のまま値も届かない。そのあと `screencap` が空になり、1〜2 分で QEMU のハング検知でエミュレータが落ちた（2 回。別のセッションで Mac の負荷が高い間。`main` のビルドとは比べていない）。アイコンから戻れば、同じ負荷でも起きない。アプリを行き来する確認は手で行う。

★ **Surface はアプリに戻ると作り直される。** Chrome を開いて戻ると別のオブジェクトになるので、渡し直す
（渡し直してから 0.28 秒ほどで次のフレームが出た。`XR_Headset_API_34`）。離れている間もデコーダーは回り続けるので、
止める処理が要る。

★ **レイヤーはシーンを編集しなくても、実行時に組める。** `GameObject` を非アクティブのまま作り、`CompositionLayer`
（`ChangeLayerDataType<QuadLayerData>`）と `TexturesExtension`（`sourceTexture = AndroidSurface`、`Resolution`）を
設定してから有効にする。Surface は `CompositionLayerManager.TryGetLayerId` の後に
`OpenXRLayerUtility.GetLayerAndroidSurfaceObject` で取る。取れるまで呼ぶとエラーログが出るので、間隔を空ける。

★ **`adb exec-out screencap` にレイヤーも写る。** 見え方の確認は自動で撮れる（起動直後は黒いことがある）。

遅延の測り方と、数字に含まれていないもの:

- 検証ページのミリ秒時計とエミュレータの窓を同じ `screencapture` に写し、時計の差を読んだ
- エミュレータは同じ Mac の上なので、ffmpeg を `127.0.0.1` で待ち受けて `10.0.2.2` から繋いだ。**LAN は通っていない。** 実機の遅れは下「実機の遅れ」
- 受信側は次のフレームの先頭が届いてから今のフレームを送るので、1フレーム分の遅れを含む
- `-framerate 30` だけで計測用の PNG も同時に書き出した最初の配信は、受信が 55fps 前後で回り、44 秒遅れた。`fps=30` フィルタを足して PNG の出力を外すと解消した。同時に変えたので、どちらが原因かは切り分けていない

キーボードとマウスの中継は持たず、Mac 側のものを使う。（当時の検証の時点。キーボードは [#266](https://github.com/schwarz9791/chatter-agent/issues/266)、マウスは #265 で中継するようになった。→ 下「Mac を操作する」「Mac にキーボードを届ける」）

### 本実装で確かめたこと（[#237](https://github.com/schwarz9791/chatter-agent/issues/237)）

配信の契約は [`../protocol.md`](../protocol.md)「画面の配信」、Mac 側の許可は [`agent.md`](./agent.md)「画面の取得はピッカーなら許可が要らない」。

2026-11-03。`XR_Glasses` と `XR_Headset_API_34`（上の表と同じイメージ）。接続先は Mac の Wi-Fi の IP（エミュレータの NAT 越し。LAN は通っていない）。
Android Keystore の EC 鍵での mTLS、初回の承認と解除、拒否、証明書なしと TLS 1.2 の拒否、アプリを離れて戻る、最小化した窓、回線断、
Mac が黙ったときの 6 秒の期限（`kill -STOP`）がすべて通った。握手の完了から最初のフレームまでは約 0.9 秒（承認済みの端末）、
画面全体（2022×1138）を映している間の ChatterAgent の CPU は 4% 前後。

★ **Surface はレイヤーを作った直後には取れない。** すぐ取りに行くと `Failed to get Android Surface Object` がエラーログに出る。作ってから間を空ける。

★ **`MediaCodec` の出力は入力と同期しない。** `queueInputBuffer` の直後に `dequeueOutputBuffer(info, 0)` で取っても、まだ復号が終わっていない。
入力のたびに取る形だと、次のフレームが来るまで描かれない。映像が流れ続ける間は表に出ず、連続配信の検証では見つからない。
最小化した窓に繋ぐとフレームは 1 枚しか来ないので、届いた 1 枚・描画 0 枚のまま 25 秒待っても板に何も映らなかった。出力を専用のスレッドで取ると、届いてから約 30 ミリ秒で描かれた（`XR_Glasses`）。

★ **未確認。** 送信待ちが溢れる経路。`adb emu network speed gsm` で 24 秒絞っても動きの少ない窓では切れず、遅れも残らなかったが、絞れていたのかは確かめていない。
キューの規則は `screen/wire.rs` のテストだけで見ている（LAN と実機では確かめていない）。

★ エミュレータのマスコットも server に繋がるので、Mac のマスコットと文を取り合う。確認の間だけにして、後で片方に戻す。

### 実機の遅れ（[#254](https://github.com/schwarz9791/chatter-agent/issues/254)）

**Aura の `c2.qti.avc` は、`vendor.qti-ext-dec-picture-order.enable` を指定しないと 5 フレーム前後溜めてから出す**（1 台で測った結果）。
Mac のストリームが並べ替えなしを宣言していないので、規格上は溜めてよい（→ 下「Mac のストリームの SPS」）。picture-order は、それを無視して復号した順に出させる Qualcomm 独自の指定で、指定すると受け取ってすぐに出る。
low-latency を宣言したデコーダーを選んで `KEY_LOW_LATENCY` を渡すだけでは、縮まなかった。

測定条件（2026-11-29）:

| 項目 | 値 |
|---|---|
| 端末 | XREAL Aura（adb では `Android_XR_Puck`、Android 14） |
| Mac | MacBook Pro（Apple M1 Max）、macOS 27.2.1、ChatterAgent の開発ビルド（`screen/` は a395d5e と同じ） |
| 映像 | ブラウザの窓（ミリ秒の時計）、H.264 Main、並べ替えなし、約 30fps |
| 回線 | Wi-Fi の LAN |

Aura の H.264 デコーダー（`/vendor/etc/media_codecs_niobe*.xml`）。`createDecoderByType` は先頭の通常版を選ぶ:

| デコーダー | `low-latency` |
|---|---|
| `c2.qti.avc.decoder` | なし |
| `c2.qti.avc.decoder.low_latency` | あり |
| `c2.qti.avc.decoder.secure` | あり（`secure-playback` が必須なので `REGULAR_CODECS` に入らない） |

フレームを読み終えてから `dequeueOutputBuffer` で出てくるまでの時間（60 フレームごとの平均）:

| 構成 | 平均 |
|---|---|
| `c2.qti.avc.decoder` + `KEY_LOW_LATENCY` | 167〜174ms |
| `c2.qti.avc.decoder.low_latency` + `KEY_LOW_LATENCY` | 167〜174ms |
| `c2.qti.avc.decoder` + `KEY_LOW_LATENCY` + picture-order | 5〜10ms（ほとんどは 5〜6ms） |
| `c2.qti.avc.decoder.low_latency` + `KEY_LOW_LATENCY` + picture-order | 3〜5ms |

- `KEY_LOW_LATENCY` は「規格が求める以上には溜めない」という指定なので、並べ替えなしを宣言していないストリームには効かない。low_latency 版には `algo.low-latency.value = 1` として届いていた（`CCodecConfig` のログ）が、縮まなかった
- `vendor.qti-ext-dec-low-latency.enable` は、low_latency 版の `getSupportedVendorParameters()` に無い。渡しても反映されない
- Mac は並べ替えずに符号化する（`AllowFrameReordering` が false）ので、復号した順に出させても表示の順は崩れない
- **low_latency 版は選ばない。** 速くなるのは 2ms ほどで、フレームの間隔（約 33ms）より十分小さい。`createDecoderByType` は確保に失敗すると次の候補を試すが、`createByCodecName` で名指しすると試さない（Aura の `libstagefright.so` にも `try next one` のログがある）。low_latency 版はシステムも使う（スクリーンショットを撮ると、システムのプロセスが `c2.qti.hevc.decoder.low_latency` を確保した）
- `XR_Glasses`（`c2.goldfish.h264.decoder`）では、picture-order は設定の差分に出ず（無視される）、映像は今までどおり映る
- 測ったのは一時的なコード（main には入れていない）。PTS を受け取った時刻にして、出力の `presentationTimeUs` との差を取った
- グラスのスクリーンショットで Mac の画面と板の時計を比べると、板は通常版で 135ms、low_latency 版で 84ms 遅れていた。low_latency 版に picture-order を足すと、逆に板が 102ms 先を表示した。Mac の画面はパススルーのカメラ越しに写るので、カメラの遅れのぶん古く見える。どれも 1 枚だけなので、差の大きさは比べる根拠にしない
- low_latency 版に picture-order を足した後、ターミナルの窓を映して打鍵すると、反映の遅れは気にならなかった（目視）

Mac のストリームの SPS。ChatterAgent と同じ設定（RealTime、並べ替えなし、Main、約 30fps）で、ffmpeg の `h264_videotoolbox` から 1920×1200 を符号化し、`trace_headers` で見た:

| 入力 | `vui_parameters_present_flag` | `bitstream_restriction_flag` |
|---|---|---|
| 色の情報なし | 0 | （VUI が無い） |
| BT.709 の色の情報あり | 1 | 0 |

どちらも Main（`profile_idc` 77）、`level_idc` 50、`max_num_ref_frames` 1。ffmpeg 経由なので ChatterAgent の実ストリームそのものではないが、SPS は VideoToolbox が書く。
`AllowFrameReordering` を false にしても、`max_num_reorder_frames` は書かれない。Qualcomm 以外のデコーダーで同じ遅れが出たら、Mac 側で SPS に足す（[#284](https://github.com/schwarz9791/chatter-agent/issues/284)）。

★ `Buffer item consumer returned null buffer` は、板を作った直後（デコーダーを作る前）から、アプリのプロセスが毎秒 30〜40 回出す。
どの構成でも出て、遅れが縮んでも減らないので、遅れとは関係ない。

### Mac の音を鳴らす（[#270](https://github.com/schwarz9791/chatter-agent/issues/270)）

**Aura の `AudioTrack` は、既定ではバッファが満杯になるまで鳴り始めない。** 遅れの上限をバッファより小さく取ると、
満杯にならないまま 1 フレームも鳴らない（エラーも出ない）。`setStartThresholdInFrames`（API 31）で閾値を AAC の
1 フレーム（1024）に下げ、上限が閾値を下回らないようにして直した。

測定条件（2026-11-29）: XREAL Aura（Android 14）。音は Mac から届く AAC-LC（48kHz、ステレオ）。`AudioTrack` は
`USAGE_MEDIA`、`PERFORMANCE_MODE_LOW_LATENCY`、バッファは `getMinBufferSize` の 2 倍。遅れの上限は 150ms。

- 鳴らなかったときの `dumpsys media.audio_flinger`: `FrmCnt` 10260（約 214ms）、`FrmRdy` 8192、`Server` 0（1 フレームも
  消費していない）。作ってから約 170ms で `AT::remove`。書いた量が上限（7200 フレーム）を超えたところで、書くのをやめていた
- そのとき `dumpsys audio` の `AudioPlaybackConfiguration` は `state:started` のまま `deviceId:0`。鳴っている Unity の音は
  `deviceId:349` だった
- low-latency を指定しても FAST は付かず（`Flags 0x000`）、`XrSpatialMixer` のトラックに入った（`Low-latency mode: XR_SPATIALIZER_ULL`）
- AAC のデコーダーは、最初の入力の後に `INFO_OUTPUT_FORMAT_CHANGED` を出す（トラックはそこで作る）
- 直した後は鳴り、遅れは気にならなかった（耳で）

### マイクを Mac へ送る（[#271](https://github.com/schwarz9791/chatter-agent/issues/271)）

**Aura の `VOICE_COMMUNICATION` の録音は小さい。** 普通の声でもピークが −26 dBFS 前後で、Mac で音量を上げないと
まともに聞こえなかった。符号化の前に定数倍し（`MIC_GAIN`）、膝より上を tanh で上限へ寄せて直した。

測定条件（2026-11-29）: XREAL Aura（Android 14）。`AudioRecord` は `VOICE_COMMUNICATION`、48kHz モノラル 16bit。
AAC-LC 64kbps で Mac へ送り、QuickTime Player が BlackHole 2ch から録った音を ffmpeg（`volumedetect` と、0.5 秒ごとの
`astats`）で測った。夜の室内で、エアコンが動いていた。

- 倍率なし: 小声でピーク −26.9 dBFS、普通の声でピーク −26.1 dBFS（声の区間の RMS は −40〜−41 dBFS）。無音は約 −63 dBFS。
  声を大きくしてもピークがほとんど変わらなかった
- ×8: 普通の声でピーク −8.3 dBFS、声の区間の RMS は −23〜−27 dBFS。無音は約 −45 dBFS。Mac で音量を上げなくても聞こえた
- `MIC` から `VOICE_COMMUNICATION` に替えると、エアコンのような一定の音は気にならなくなった（耳で）。キーボードの打鍵は残る
- 許可のダイアログでフォーカスが外れて接続が切れ、繋ぎ直した後に Mac が求め直して録音が始まった
- 2026-11-30（同じ組み合わせで、実際の会議アプリでのデイリーミーティング）: 相手に聞こえやすい大きさで届き、エコーと遅れの指摘は無かった。
  マスコットはミュートせず会議中によく喋っていたが、その声は相手に聞こえなかった

### 板をフチで動かす（[#264](https://github.com/schwarz9791/chatter-agent/issues/264)）

**中身へのつまみは板の操作に使わない。** 中身は Mac のクリックとドラッグに使うので、中身で板を動かすと、同じつまみで
2つが反応する。ネイティブの窓と同じく、外周の帯で動かし、角で拡縮する（`XrBoardRules.Pick` の `Edge` / `Corner`）。

★ **角の当たりを板の内側に食い込ませない。** Mac の画面の隅には Apple メニューなどの押す対象がある。内側まで角にすると、
隅をクリックしたつもりで拡縮が始まる。

★ **帯は奥のものを隠さず、キャラクターに譲る。** 帯は指している間しか光らないので、普段は見えない当たり判定になる。
キャラより先に見ると、板の脇のキャラを掴もうとして板が動く。深度を書く中身と角は、これまでどおりキャラと比べて
手前の方を掴む（角は指せば L 字が出るので、見えない当たり判定にならない）。

★ **前後のある板どうしでは、帯は奥の板に譲らない。** 譲ると、手前の板の帯を指しても奥の板の中身に抜け、奥の板をどかさないと
動かすことも拡縮することもできない。代わりに、見えている範囲（歯車・ハンドル・キャラを掴める奥行き）は選んだ板ではなく全部の板の中身から決める
（`XrGrab.Pick`）。選んだ板だけで決めると、手前の帯越しに、奥の板に隠れて見えないものを掴む。

★ **同じくらいの距離に並んだ板どうしでは、帯は隣の中身とハンドルに譲る。** 指している所の距離だけで前後を決めると、隙間を埋めた隣の見えない帯が、
角のハンドルや中身の端を奪う（大きさの違う板を並べる、中心の板を広げる、まとめて奥へ動かす）。隙間を帯の幅にそろえても
（`XrBoardLayout.BoardGap`）、掛からないのは並べた直後だけ。

★ **前後があるかは、板の中心と指している所の両方の距離で見る**（`XrBoardPick.IsFront`）。大きさの違う板は指している所の距離が、
並びのまま奥へ動かした板は中心の距離が、横に並んでいてもずれる。差は長さではなく、距離に対する割合で見る。まとめて動かす並びは、
奥へ行くほど両方の距離の差が開く。中身どうしが重なっているときは距離ではなく `Order` で見る。
同じくらいの距離では並べ直さないので、手前に見えている板が、指している所で近いとは限らない（カーソルはその深度に隠れないよう、近い方の面に出す）。

★ **光と L 字のハンドルは、カーソルのレイ1本から出す**（`XrGrab.UpdateCursor` → `XrScreenBoard.Hover`）。
手ごとに出すと、カーソルの無い手の先でも光り、どこを掴むのかが分からなくなる。

★ **角かどうかは位置だけで決める。見た目の状態を当たりに使わない。** 「直前のフレームで L 字が見えていた角だけ」にすると、
同じ点を指しても、来た道（キャラに譲った帯から寄せたか、中身から寄せたか）、つまむ手（カーソルの無い手）、
つまむ直前の 1 フレームのレイの跳びで、拡縮と移動が入れ替わる。L 字の端（丸みを含む）は角の当たりの端にそろえ、
L 字が無いのに拡縮になる所を作らない（`XrBoardRules.CornerReach` をシェーダーへ渡す）。

★ **帯の幅は板の大きさによらず固定にする。** 比率で決めると、小さい板では狙えないほど細く、大きい板では太くなりすぎる。
帯のメッシュは板の内側に頂点を置かない（光るのは帯だけなので、板の面積ぶんを描かずに済む）。

### 全部の板をまとめて動かす

★ **つまんだ板以外は、水平の回転と平行移動だけで追わせる**（`BoardGroupDrag`）。頭を中心に上下へも回すと、端の板をつまんで持ち上げたときに、
反対の端ほど上がらず列が傾く。板ごとに同じ角度だけ動かすと、間隔が角度で決まるので、持ち上げたり手前へ寄せたりしたときに板が重なる。

★ **押したか動かしたかは、時間ではなく動いた量で分ける。** 「整列」のボタンが動かす操作を兼ねるので、時間だけで分けると、長めに押したときに何も起きない。動いた量は、板の移動ではなくレイの角度で見る。
板の移動で見ると、遠い板ほど遊びが狭くなり、レイの先が真下に近くて板が動けない間は、動かそうとしても押したことになる。

### 手の前後で奥行きを変える（[#296](https://github.com/schwarz9791/chatter-agent/issues/296)）

板（フチ）とキャラクターを手でつまんでいる間、手を前後に動かすと奥行きが変わる（`XrGrabRules.Reach` / `DepthOffset`）。

★ **基準はつまんだ瞬間ではなく、ドラッグに入ったときに取る。** つまんだ瞬間は aim が跳ぶことがあり、そのときの手の位置を基準にすると、
動かしていないのに奥行きが変わる。

★ **手の前後は、頭ではなく頭の真下（首の付け根のあたり）から測る。** 腕は肩を中心に回るので、頭から測ると手を上下に動かしただけで距離が変わる。
身体は頭を下げても傾かないので、下はワールドの真下にする。

★ **腕を横へ振る（肩は中心線から外れているので、腕は肩を中心に回る）、頭を回す（カメラは首を中心に動く）と、奥行きがわずかに変わる。**
このまま残す。身体の向きは取れていないので、起点を肩へ移すと腕だけの振りは直るが、身体ごと回ったときに同じ程度の誤差が出る。
測定条件（2026-12-08）: XREAL Aura。不自然には感じなかった。

★ **キャラクターは、手が自分で動いたぶんを引いてから奥行きに足す**（`XrGrabRules.HeldDistance`）。距離はレイの始点（手）から測るので、
手が動けば始点が同じだけ動く。引かないと、板は手の `DepthGain` 倍、キャラは `DepthGain + 1` 倍動く。引くことで両方とも `DepthGain` 倍にそろう。

★ **板は、つまんだ点の板の上での位置（m）を保ち、その点がレイに乗るように置く**（`BoardDrag`）。角度のずれを足す形だと、距離を変えたときにずれの長さが
半径に比例して変わり、押し出すと板の外を、引き寄せると板の内側を指す。位置で持てば、レイの始点が頭でなく手でも、つまんだ点はレイの先に残る。

★ **マウスは奥行きの入力を持たないので、手の前後を使わない**（板もキャラも掴んだ距離のまま動かす）。Aura のパックの
タッチパッドもマウスとして読まれる。エミュレータの手（Hand tracking モード）は手として読まれるが、体の前に固定なので奥行きは変わらない。エミュレータでは、マウスのモードでも手でも、キャラの奥行きは変えられない。

★ **つまんだキャラは（手でもマウスでも）、指した面へ吸わせず、レイの先に浮かせる。** 面に沿わせると、面を指している間は手の前後が何も効かない。
レイの向き（指した面との交点や俯角）から奥行きを推し量る形は、狙いと違う所へ寄って不自然に見えたので外した。面へ降りるのは離したとき。

★ **降りる先の案内と離したときの着地は、同じ探索（`XrGrab.TryFindLanding`）で決める。** 別々に探すと、見えている先と実際に降りる先が食い違う。
探すのは行き先（`_heldTarget`）の xz。離すと行き先へ置くので、案内もアンカー（寄せて追うので遅れる）ではなく行き先に引く。

★ **体の上端から探して見つからなければ、頭の高さから探す。ただし直前の足元が面の上にあったときだけ。** 手で押し込むと足元が面の下へ潜れる。
上端から下へ探すだけだと、全身が面より下にあるとき真下に面が無く、床の下に残る。頭の高さから探せば体の上にある面を拾って持ち上げられる。
直前の足元が面の下にあった（天板の下を運んでいる）ときは拾わない。拾うと、床を検知できていない所で天板の下へ運んだキャラが天板を突き抜けて持ち上がる。

★ **行き先を面の高さへ持ち上げるのは、案内を描く側ではなく行き先を決める側で行う。** 案内の描画が行き先を書き換えると、何が行き先を決めているのかが読めなくなる。

★ **面が見つからない間は、行き先の高さを縛らない。** 床の下まで下ろせて、離すとそこに残る（面が無いので歩行も止まる）が、
見えているので掴み直せば戻せる。仮の床で縛ると、ランタイムが面を全部見失ったときに、それより低い机へ下ろせなくなる。
起動時の高さと掴んだ高さの低い方を下限にしたところ、机の約 10cm 上で止まった。
測定条件（2026-12-08）: XREAL Aura。グラスを外して戻った後、面は 60 枚届いたが、すべて大きさ 0・頂点 0・`tracking=Limited` で、
着地に使える面が 1 枚も無かった。

★ **掴みのオフセットはドラッグに入ったときのレイで取り直す。** つまんだ瞬間の aim の跳びや、タップの間に歩いたぶんを持ち込むと、ドラッグの頭でキャラが寄る。

★ **板を動かしている間も、レイヤーの前後を並べ直す**（`XrScreenBoard.Drag` → `XrScreenLink.ArrangeLayers`）。距離を変えられるようになったので、
動かしている途中で板どうしが前後で入れ替わる。並べ直しは、前後が食い違うときだけ動く。

測定条件（2026-12-08）: XREAL Aura（Android 14）、右手、係数 `DepthGain` = 3。

- ドラッグに入ったときの手の距離（`reach`）は 0.35〜0.58m
- 1 回のドラッグで、板の奥行きは −0.92〜+0.74m 動いた。板までの距離は 1.2〜2.8m の間で、下限・上限には当たらなかった
- 板 2 枚で前後にすれ違わせると、掴んでいる間に並べ直し（`layers rearranged`）が起きた

### Mac を操作する（[#265](https://github.com/schwarz9791/chatter-agent/issues/265)）

**手の操作は、Android XR のネイティブの窓と同じ作法にした。** つまんですぐ動かせばスクロール、長押しで構えてから動かせばドラッグ、
構えたまま離せば右クリック。マウス（トラックパッド）には遊びも長押しも無く、ボタンとホイールをそのまま送る。
判定は `XrBoardPinch` / `XrBoardWheel`、契約は [`../protocol.md`](../protocol.md)「操作」。

★ **最近触ったマウスは手より優先する。** キーボードに手を置くと手が追跡されたままになるので、手を優先するとトラックパッドが効かない
（→ 上「キャラを手で置き直す」の「触っていないマウスは手より先にしない。最近触ったマウスは手より先にする。」）。

★ **送信待ちを畳むとき、ボタンの変わり目を後の位置で上書きしない**（`ScreenReceiver.java`）。押した瞬間のフレームが次の位置に置き換わると、
ドラッグの始点がずれる。

測定条件（2026-11-30）:

| 項目 | 値 |
|---|---|
| 端末 | XREAL Aura（Android 14） |
| Mac | MacBook Pro（Apple M1 Max）、macOS 27.2.1、ナチュラルスクロールは有効 |
| 共有 | 外部ディスプレイ（LG HDR 4K。メインではない）の全体と、1 つのウインドウ |
| 入力 | 手と、Aura に繋いだトラックパッド付きキーボード |
| 値 | 遊び 1.5°、長押し 0.5 秒、ダブルクリックとみなす距離 12 ポイント |

- 手: 指すと Mac のカーソルが付いてきた。タップでクリック、つまんで動かすとスクロール（中身が手に付いてくる向き）になった。
  長押しで縁が黄色になり、離すと右クリックのメニュー、構えてから動かすとテキストの範囲選択になった
- ダブルタップはできたが、2 回とも同じ所を狙うのが難しかった
- トラックパッド: クリック・ドラッグ・右クリック・二本指のスクロールが効いた。手が見えている状態でも、トラックパッドを動かすと効いた
- ウインドウの共有: カーソルを板に入れると、そのアプリが前面に出た。窓を動かしても大きさを変えても、指した所に入った。
  板を指したまま Mac で ⌘Tab して別のアプリを前に出しても、共有しているアプリがすぐ前面に戻った
- 外部ディスプレイの共有で、指した所と入った所はずれなかった
- ChatterAgent の設定をオフにすると、Mac のカーソルは XR のカーソルに付いてこなくなった
- Mac をロックしている間は、XR から指しても Mac のカーソルは動かなかった
- 「デバイスの制御とデータへのアクセス」のスイッチを切ってタップすると、操作は入らず、Mac に案内のダイアログが出た

★ **未確認。** ナチュラルスクロールを切った Mac でのスクロールの向き。

### Mac にキーボードを届ける（[#266](https://github.com/schwarz9791/chatter-agent/issues/266)）

**Input System ではなく `Activity.dispatchKeyEvent` で読む。** Input System の `Key` には JIS の ¥・ろ・かな・英数が無い。
Android のスキャンコードは Linux のキーコードそのままで、物理的な位置で Mac の仮想キーコードへ変えられる。
OS が作るリピートをそのまま押下として送れるので、自前でリピートを作らずに済む。送って消費するか Android に渡すかを、イベントごとに決められる。
契約は [`../protocol.md`](../protocol.md)「操作」。

★ **送って消費するのは、映像がある間（hello から映像の終わりまで）・入力欄が開いていない・物理の英字キーボード・システムのキーでない・スキャンコードが 0 でない押下だけ。**
それ以外は Unity / Android に渡す。**押下を送ったキーの解放は必ず送る**（`FLAG_CANCELED` の解放も、入力欄が開いた後でも）。

★ **PIN の入力欄が開いている間に打ったキーも、先に Activity の `dispatchKeyEvent` を通る**（入力欄には入る）。
だから入力欄が開いている間は Mac へ送らない。

★ **入力欄は、どう終わっても `TouchScreenKeyboard.active = false` で閉じる。** キーボードを引っ込めただけでも `status` は
`Done` になる（確定のキーを押したのと見分けられない）が、GameActivity の文字入力（`InputConnection`）は続いている。ここで参照を
捨てるだけにすると、パネルを閉じても終わらせる手段が無く、入力欄が何度も出直す。`active = false` は、キーボードがもう引っ込んでいても Android まで届く。
終わったかどうかは `adb shell dumpsys input_method` の履歴に `ORIGIN_CLIENT_HIDE_SOFT_INPUT` があるかで見分ける
（`ORIGIN_SERVER_HIDE_INPUT` だけなら、引っ込んだだけで続いている）。

★ **リピートは押し始めの判断に従わせる。** 押下ごとに決めると、押し始めを Unity に渡したキーのリピートが（入力欄が閉じた後などに）
Mac へ新しい押下として入り、解放は届かない。逆も起きる。`getRepeatCount() > 0` は、押し始めに送ったキーだけ送り、それ以外は Android に渡す。

★ **Aura では Meta（アクションキー）をシステムが取る。** 押しても 1 件もアプリに届かず、フォーカスが外れてホームが開く。
Android XR のショートカットでは、アクションキーにランチャー・ホーム（+Enter/H）・最近（+Tab）・戻る（+Backspace/←）・中心の再設定（+R）・アシスタント（+A）が付いている。
Android の設定「物理キーボード → 修飾キー」でアクションキーを Ctrl にすると、⌘ の位置のキーは `KEYCODE_CTRL_LEFT` として届く。
スキャンコードは 125（Meta）のままなので、Mac には ⌘ として入る。⌘C・⌘Tab・⌘Space も届き、ホームは開かない。
ただ、使う人に端末の設定を替えさせる手間を避けるため、Mac 側の変換で左 Alt を ⌘ にした（⌥ は右 Alt だけになる）。
Meta → ⌘ も残してあるので、設定を替えた人は ⌘ の位置でも打てる。

★ **Fn は修飾キーとして使えない。** `KEYCODE_UNKNOWN`・`scan=584`（`KEY_KBD_LAYOUT_NEXT`）として、押下と解放が数ミリ秒で続けて届く。
押したままの状態は送られず、Fn+A はただの A になる。XR はスキャンコードが 0 でなければ送るので Fn も Mac へ送られるが、Mac の変換表に無いので Mac で捨てられる。

測定条件（2026-12-01）:

| 項目 | 値 |
|---|---|
| 端末 | XREAL Aura（adb では Android_XR_Puck、Android 14、API 34） |
| キーボード | CLVX S Keyboard（Bluetooth、US 配列、トラックパッド付き、Mac 配列の修飾キー） |
| 入力デバイス | `KEYBOARD_TYPE_ALPHABETIC`、`isVirtual()==false`、`isExternal()==true`、キー配置ファイルは `Generic.kl`、source は `0x301` |

- 物理キーボードのキーは、Full Space のアプリの `dispatchKeyEvent` に届いた。`getScanCode()` は Linux のコード（A=30、Esc=1、-=12、[=26 など）
- Esc はアプリに届き、Unity が処理した（Back にはならない）
- ⌃（Ctrl）・⌥（Alt、左右）とその組み合わせ（Alt+C/V/Z/A、⌃Space、Alt+Space、⌃Tab）は届いた。⌃Space（入力言語の切り替え）などの Android のショートカットも、このアプリでは届いた
- 押しっぱなしは Android がリピートを作った（約 0.4 秒後から、約 0.05 秒ごと。修飾キー単独でも来る）。最初のリピートは `FLAG_LONG_PRESS`（0x80）付き
- アプリを離れる（設定を開くなど）とフォーカスが外れ、画面の受信は止まり、戻ると繋ぎ直した

通しの動作（2026-12-01。上と同じ端末とキーボード、Mac は macOS 27.2.1。Mac の入力ソースの切り替えは ⌥Space、Siri は ⌃Space に割り当ててある）:

- 文字・数字・記号、左 Alt+C / V（コピー・ペースト）、右 Alt との組み合わせ（`åß∂˙®†`）が Mac に入った
- 右 Alt+Space（Mac の ⌥Space）で、Mac の入力ソースが切り替わった。⌃Space は Mac の Siri が起動した（Mac 側の割り当てどおり）
- 押しっぱなしは Mac でリピートになった（日本語入力がオンでも「あ」が続けて入る。Mac に直接繋いだキーボードと同じ）
- ⇧+クリックで範囲選択になった（マウスのイベントに修飾が付いている）
- ウインドウの共有で、Mac 側で別のアプリを前面にしてから板を指さずに打つと、最初の 1 文字から共有しているアプリに入った（前面化を待ってから入れる）。矢印キーと ⇧+矢印の範囲選択も効いた
- 共有中に設定パネルの PIN 欄を開いて数字を打つと、Mac には入らず PIN 欄に入った
- **左 Alt+Tab は Android のアプリの切り替えが開く**（アプリには届かない）。フォーカスが外れて画面の受信が畳まれ、戻ると繋ぎ直した。
  Mac では接続が切れた時点で押されたままのキーが離される

★ **未確認。**

- パスワード欄への入力
- Caps Lock
- JIS キーボード（¥・ろ・かな・英数）

### 解像度が変わっても接続を切らない（[#293](https://github.com/schwarz9791/chatter-agent/issues/293)）

**解像度が変わったら、デコーダーと一緒に板（Composition Layer）と Surface も作り直す。** 板が消えない方を採って同じ Surface のまま
デコーダーだけ作り直していたが、#295 で誤りと分かった（→「板の大きさで Mac のウインドウを決める」）。
契約は [`../protocol.md`](../protocol.md)「画面の配信」。

測定条件（2026-12-01）: XREAL Aura（Android 14）、デコーダーは `c2.qti.avc.decoder`、Mac は macOS 27.2.1。

- 共有中のウインドウの大きさを Mac で変えると、1920×1082 → 2014×1142 → 1686×1364 → 1918×1110 と hello が届き、繋ぎ直さずに板の縦横比が追従した。
  どの回もデコーダーを作り直した直後に最初のフレームが描かれた
- Mac のピッカーで選び直しても、繋ぎ直さずに板が追従した
- 待機の設定がオンのとき、共有をやめると板が畳まれ、接続は保たれたまま Mac の音が鳴り続けた。共有していない間も、端末のマイクが BlackHole に届いた（板が無いので印は出ない）
- 端末のアプリを離れると、端末が接続を閉じるので、Mac はすぐにタップを外して Mac で鳴った
- 端末の Wi-Fi を adb で切る（アプリは前面のまま）と、Mac は約 18 秒後に読み取りの `Operation timed out`（OS の再送の打ち切り）で気づき、タップを外した。
  生存を 2 秒ごとに送っているので、音が鳴っていなくても送りっぱなしのデータがあり、同じように打ち切られる

### 板の大きさで Mac のウインドウを決める（[#295](https://github.com/schwarz9791/chatter-agent/issues/295)）

**角は縦横比を保ち、片方の軸だけを変えるのは辺の中ほどのハンドルにした。** 角で縦と横を別々に変える形も作ったが、
手のレイでもトラックパッドでも片方の軸だけを動かすほど細かく動かせず、縦横が一緒に変わった。ハンドルは 5cm から 4cm に縮めても掴めた。
契約は [`../protocol.md`](../protocol.md)「ウインドウの大きさ」、振る舞いは [`../mascot.md`](../mascot.md)「Mac の画面を板に映す（XR）」。

測定条件（2026-12-03）: XREAL Aura（Android 14）、MacBook Pro（M1 Max）・macOS 27.2.1。

- 共有を始めるとウインドウが画面の左上へ移って板の長辺の大きさになること、角と辺の拡縮、Mac で変えた大きさが戻ること、大きさを変えられないウインドウ（電卓）が縦横比を保つ拡縮になることは、全部通った
- 端末のアプリを離れる・Wi-Fi を切る・ChatterAgent をメニューから終了する、のどれでも、ウインドウは元の大きさと位置に戻った。
  Wi-Fi を adb で切ったときは、Mac は約 13 秒後に書き込みの期限切れ（`EAGAIN`）で気づいた（映像を流している間）
- 板をいちばん大きく広げると、4K の外部ディスプレイでは 3200×2130pt まで広がった。MacBook 本体の画面では、本体の画面の大きさで止まり、はみ出さなかった（Ardia）
- Mac の「画面全体に配置」（タイル）で広げると、端末の大きさへ戻った。フルスクリーンにすると戻せないので、板がフルスクリーンの大きさに追従した。
  共有中はウインドウの緑のボタンが無いので、フルスクリーンにはウインドウのメニューから入る
- ★ **板の Surface は、作ったときの解像度（`TexturesExtension.Resolution`）の範囲しか映さない。** 同じ Surface のままデコーダーだけを
  作り直していたので、板を作ったときより幅の広い映像は、右が切れて残りが横に引き伸ばされた（板 1968×1168 のまま映像が 2576×880 になり、
  左の 3/4 ほどが板いっぱいに映って、丸が横長の楕円になった）。フルスクリーンで板の右端が切れたのもこれで、作り直すようにして直った。
  #293 で同じ Surface のまま映ると確かめたときは、大きさの変化が小さく、はみ出しに気づけなかった。解像度が変わったら板を作り直すようにした
- ★ **板を壊したのと同じフレームで作り直すと、新しい板が手前に置かれる。** Composition Layer の重なり順（`Order`）の予約は `OnDestroy`
  （`Destroy` ならフレームの終わり）まで空かないので、`Order = -1` を取れず、空いている手前の順（1）になる。手前の映像が灰色の板とキャラを覆い、
  作り直すたびに奥と手前を交互に繰り返した（灰色の板が出たり出なかったりした）。作り直しは次の回に回す。ログの `board shown` に順を出している
- 返事の hello を受けた時点で灰色をやめると、板の作り直しと新しいデコーダーの最初の 1 枚を待つ間（この日は 1 秒弱）、古い映像と空の板が見えてチラついた。
  新しい映像が描かれるまで灰色を続け、灰色の板は作り直しを跨いで残す
- 板を大きくすると、映像の上限（`MAX_PIXELS`）まで縮めて送るので、小さい字は読めなくなった。今は、1 ポイントあたり 1 画素を残す（→ [`agent.md`](./agent.md)「広いウインドウの映像は、1 ポイントあたり 1 画素を残す」）
- ★ **映像の幅と高さが 16 の倍数でないと、板の右と下に緑の線が出た。** デコーダーはマクロブロックに満たない分を詰め物ごと出し、
  板（Composition Layer の Android Surface）は切り落としを効かせずに詰め物（YUV の 0 で緑）まで映す。端末で大きさを自由に決めるようになって出やすくなった。
  Mac 側で 16 の倍数に切り下げて消えた（→ [`../agent.md`](../agent.md)「画面共有」の「エンコード」）。縦横比が合わない分の黒い余白は、
  フチが光っている間だけ暗い線に見え、光が消えると透けて見えない
- ★ 最初のビルドでは、接続が切れてウインドウを戻した後に ChatterAgent の画面共有が止まり、端末は「ホストで接続を許可してください」のまま進めなかった
  （→ [`agent.md`](./agent.md)「`if let` の条件で取った鍵は、本体の終わりまで握られる」）

### 映像を番号で多重化する（[#304](https://github.com/schwarz9791/chatter-agent/issues/304)）

**接続は分けず、1 本の接続に番号（stream）付きで映像を多重化した。** 承認・音・マイク・一覧・キーボードは端末単位なので、接続に残る。
板ごとに接続を分けると、主と従の接続の区別と、同じ指紋の接続を共存させる規則が要り、#299 とぶつかる。
契約は [`../protocol.md`](../protocol.md)「ストリーム」、振る舞いは [`../mascot.md`](../mascot.md)「Mac の画面を板に映す（XR）」。

★ **受信の読み取りスレッドで、Surface とデコーダーを待たない。** 待つと、1 枚の板が Surface を待つ間、ほかの板の映像と音まで止まる。
番号ごとの入力スレッドが待つ。Surface を待つ間に届いた映像は捨てない（捨てると、次のキーフレームまで板が空のまま）。
デコーダーができた後の溢れの判定にも、待つ間に溜めた分は数えない。数えると、待ちが長いとき、できた直後の 1 枚で列ごと捨てる。
映像の終わり（種別 10）でもデコーダーの解放を待たない。番号は、入力スレッドがデコーダーを手放した後に消す（板が先に無くならない）。

★ **板を作ってから Surface を渡すまでの間に、同じ番号の別の大きさの hello が届く。** 読み取りスレッドが Surface を待っていた間は、
2 つ目の hello は板ができた後に処理されたので起きなかった。古い大きさで作った板の Surface を新しいデコーダーに渡すと、
板は作ったときの解像度しか映さない（→「板の大きさで Mac のウインドウを決める」）。Surface は板を作ったときの大きさと一緒に渡し、
受信側は今の大きさと違えば受けない。C# も渡す前に比べ、違えば板を作り直す。

測定条件（2026-12-03）: XREAL Aura（Android 14）、MacBook Pro（M1 Max）・macOS 27.2.1。板は 1 枚（同時に流れる映像は 1 本）。

- 共有の開始（Mac のピッカー・XR の一覧）とピッカーでの選び直し、移動・拡縮・大きさの連動、操作とキーボード、音とマイク、やめて始め直す、アプリを離れて戻る、が全部通った
- XR の一覧から大きさを変えられるウインドウの共有を始めると、板を作った直後、Surface を渡す前に、種別 16 への返事の hello（1968×1168 → 2016×1136）が届いた。
  板を作り直し、新しい大きさで映った

### 複数の板を並べる（[#305](https://github.com/schwarz9791/chatter-agent/issues/305)）

振る舞いは [`../mascot.md`](../mascot.md)「複数の板を並べる」、契約は [`../protocol.md`](../protocol.md)「共有するウインドウを選ぶ」。

★ **新しい板は、見ている人を中心にした球面の上に置く。元の板の平面のまま横へずらすと、足すたびに遠く・斜めになる。**
最初の版は元の板と同じ平面で右へずらしていて、実機で 1 枚目 1.5m → 2 枚目 2.0m → 3 枚目 3.0m → 4 枚目 3.8m と離れ、見えない位置に出た。
リセットも、直線に並べると端の板が遠く真横に近くなり、こちらを向いて見えなかった。どちらも、見ている人から同じ距離で、角度で隣へ回す形にした。

★ **繋ぎ直しは、板を全部畳んで作り直す。** アプリが前面を離れる（ホームを開くなど）と板を畳み、戻ると同じ番号の板が届き直す。
覚える姿勢が 1 つ（最後の板）だけだと、戻った 2 枚目以降が正面に重なって出た。番号ごとに覚え、ホストを起動し直すと番号が振り直されるので、繋ぎ直した最初の同期の後で捨てる。

★ **`CompositionLayer.Order` は実行中に変えられる。ただし、ほかのレイヤーが使っている値には変えられない**（`CompositionLayerUtils.TryChangeLayerOrder`）。
入れ替えで衝突しないよう、使ったことのない値だけを割り当てる。

★ **未解決: 板を足した直後のフレームに `XR_ERROR_LAYER_INVALID` が出ることがある。** `xrEndFrame` が 1 回失敗するが、見た目には分からない（ちらつかない）。
出るのは、ほかの板があるところへ 1 枚足したときの一部だけで、1 枚目・繋ぎ直しで同時に作ったとき・解像度が変わって作り直したときは出ていない。
Composition Layers（2.6.1）と OpenXR の managed 側では、作った瞬間のレイヤーが送られる道筋は見つからなかった（native の active レイヤーは `Order` をキーに持つが、実装はバイナリ）。
前後の並べ直し（`Order` の振り直し）は原因ではない。並べ直しを、前後が距離の差と幅を超えて食い違うときだけにして、並べ直したときにログを出すようにした後も、並べ直しが 1 度も起きないままエラーは出た。
追うなら、板を足す前後で `layer.Id` と、Android Surface の swapchain ができた時刻をログに出して突き合わせる。

測定条件（2026-12-04）: XREAL Aura（Android 14）、MacBook Pro（M1 Max）・macOS 27.2.1。Wi-Fi。動画を含まない普通のアプリのウインドウ。

- 4 枚を同時に流せた。デコーダー（`c2.qti.avc.decoder`）は 4 つとも作れ、入力の列の溢れ（`input queue overflow`）は出なかった
- 実行中に `Order` を並べ直しても警告は出ず、近い板が手前に見えた
- `XR_ERROR_LAYER_INVALID` は、ほかの板があるところへ 1 枚足した 12 回のうち 7 回出た（2 枚目は 4 回中 1 回、3 枚目は 4 回中 2 回、4 枚目は 4 回とも）
- 並べ直しを幅つきにした後（同じ条件）: 1 枚足した 6 回のうち 2 回出た（3 枚目と 4 枚目）。そのとき並べ直しは起きていない
- 5 枚も同時に映せた（2026-12-23、XREAL Aura。[#337](https://github.com/schwarz9791/chatter-agent/issues/337)）。見た目だけで確かめ、デコーダーと入力の列の溢れのログは取っていない
- 未確認: 4〜5 枚に動画を流したときの Mac の CPU と符号化の失敗、Wi-Fi で遅れが溜まらないか

### 見ていない板を間引く（[#331](https://github.com/schwarz9791/chatter-agent/issues/331)）

振る舞いは [`../mascot.md`](../mascot.md)「Mac の画面を板に映す（XR）」、契約は [`../protocol.md`](../protocol.md)「板の見え方」。

文字が流れ続けるウインドウ 3 枚と、ほぼ止まっている端末のウインドウ 1 枚を共有したときの、ChatterAgent の送信量と、アプリの CPU（`top`。1 コアが 100%）:

| 状態 | 送信量 | アプリの CPU |
|---|---|---|
| 間引かない | 向きによらず約 24Mbps | 71〜79% |
| 流れる 3 枚がほぼ全部見えている | 22〜24Mbps | 77〜78% |
| 流れる 3 枚が、見えている・端・視界の外に 1 枚ずつ | 約 12Mbps | 68〜71% |
| どれも見えていない | 約 2Mbps | 47〜50% |

流れる板はどれも 1840×1232（「どれも見えていない」のときだけ 1536×1024）。温度は、この短さ（それぞれ数十秒）では変わらなかった。止まっている文字のウインドウ 1 枚は、見ていても 0.7Mbps ほどしか送らない。
視界に戻った瞬間に動きが一瞬つかえて見えることはあるが、気にならない程度だった（目視）。

★ **解像度は、板までの距離で変えない。** 距離から要る画素数を決めて送る形を作って試したが、次の理由で外した。

- 1280×860 ポイントのウインドウ（Retina）を 2560×1712・2176×1456・1840×1232（`MAX_PIXELS` での大きさ）・1520×1024 で順に見せ、どれか伏せて 11〜16pt の文字を比べた。
  1〜3m のどこでも、読みやすいのは 2560×1712 と 1840×1232（差はほとんど無い）で、残りの 2 つは見分けがつかなかった。画素数の順に並ばず、この範囲では効きが小さい
- 解像度を変えると板を作り直すので、板が一瞬真っ黒になる。頭が 15cm ほど前後しただけで段の境目を跨ぎ、何度も起きた
- 送る量が多いのは中身が動いている板で、それは見ていない間の間引きで減る

★ **板を作り直すと、Surface が取れるまで真っ黒に見える。** 板（と、その奥を抜く穴）は先に出て、映像は Surface をデコーダーに渡してから映る。
その間に届いた映像は溜まり、映り始めた直後に一気に流れるので、動きが速く見える。
Surface を取りに行くまでの待ちを 0.5 秒から 0.1 秒にすると、板が出てから最初の絵までが約 0.6 秒から約 0.15 秒になった。0.1 秒でもほぼ毎回 1 回目で取れた
（板を 9 回作って、取れずにエラーログが出たのは起動直後の 1 枚目の 1 回）。

測定条件（2026-12-21）: XREAL Aura（Android 14）、MacBook Pro（M1 Max）・macOS 27.2.1。Wi-Fi（Tailscale 経由）。送信量は `nettop`、10 秒ごと。

### 板の大きさを覚えて戻す（[#315](https://github.com/schwarz9791/chatter-agent/issues/315)）

振る舞いは [`../mascot.md`](../mascot.md)「板の位置と大きさの記憶」、契約は [`../protocol.md`](../protocol.md)「ウインドウの大きさ」と「共有するウインドウを選ぶ」。

★ **繋ぎ直すと、Mac はウインドウを元の大きさへ戻してから hello を送る（`held:false`）。** その大きさの縦横比で板を決め直すと、辺のハンドルで変えた縦横比が消える。
XR 側でウインドウ ID ごとに覚えた大きさを送り返す。

★ **アプリごとの保存は、XR でつまんで決めた大きさだけにする。** 決まった大きさを毎回保存する版では、メモを開いたときに出た確認ダイアログが先に板になり、
その大きさ（475×600pt）が「メモ」として保存された。続けて共有した本体のウインドウはその大きさで頼まれ、Mac は最小の大きさ（701×600pt）で返した。
つまんでいない板は既定の長辺とウインドウの縦横比で決まるので、保存しなくても同じ大きさで出る。ウインドウ ID ごとの記憶にも、つまんでいない大きさは入れない
（入れると、Mac で変えた縦横比を、次に共有したときに古い既定の大きさで押し戻す）。

★ **アプリごとの保存は、普通のウインドウ（hello の `standard`。AX の subrole が `AXStandardWindow`）にだけ読み書きする。** 保存を「つまんだときだけ」にしても、
本体でつまんだ大きさが、後で同じアプリのダイアログやパネルに当たる向きは残る。設定ウインドウは `AXStandardWindow` なので、これでは防げない。
subrole を読めないウインドウは `false` にする。メモの「開く」（ファイルを選ぶシート）は AX のウインドウ一覧に出ず、`true` に倒していた版では本体の大きさで頼まれた。
Mac はシートの大きさを変えられず（880×448pt のまま）、板は本体の縦横比（1088×932pt）で出た。

★ **新しい板の大きさを、ほかの板から引き継がない。** 中心の板の長辺に揃えていたときは、同じウインドウでも、そのとき中心にあった板で大きさが変わった。
マスコットを起動し直して 3 枚が同時に戻ると、中心の板が保存した大きさを読む前に 2 枚目が作られ、既定の長辺を拾った（1367×1025pt → 1280×960pt）。

★ **種別 13 を続けて送ると、後の依頼が前の依頼を打ち消す**（`share_seq`）。再開は `windows` の配列で 1 つの依頼にした。
種別 12 の `open:false` は `share_seq` を進めないので、再開を送った直後にパネルを閉じても止まらない。

- 受信側の番号の表（`ConcurrentSkipListMap`）は番号の小さい順に返すので、再開した板は控えた順に並ぶ
- ウインドウ ID は WindowServer が振るので、ChatterAgent を起動し直しても変わらないが、Mac を起動し直すと振り直される。ID で引く表（記憶・前回の共有）は、アプリ名が合うときだけ使う
- ディスプレイの板だけ、前の長辺を引き継ぐ。引き継ぐのは同じディスプレイの板を前に畳んだときの長辺で、今出ている板は見ない（→「ディスプレイ全体を映す」）
- 開発ビルドの APK は debuggable でないので、`run-as` で `PlayerPrefs` を消せない。保存された大きさを直すには、XR でつまみ直す

測定条件（2026-12-09）: XREAL Aura（Android 14）、MacBook Pro（M1 Max）・macOS 27.2.1。Wi-Fi。

- 共有したまま端末をスリープ → 復帰で、3 枚とも前の大きさ（辺のハンドルで変えた縦横比を含む）で戻った
- 手のひらで止める → 「前回の共有を再開」で、3 枚が元の姿勢・大きさ・並びで戻った。止めた後に棚から同じウインドウを選ぶと、前の大きさで出た
- 共有したままマスコットを起動し直すと、つまんで決めた板はアプリごとに保存した大きさで戻った。つまんでいない板（ミュージック）は、何度共有しても同じ既定の大きさで出た

### ディスプレイ全体を映す（[#352](https://github.com/schwarz9791/chatter-agent/issues/352)）

振る舞いは [`../mascot.md`](../mascot.md)「XR から共有を始める」、契約は [`../protocol.md`](../protocol.md)「共有するウインドウを選ぶ」。

★ **ディスプレイの板は、同じ長辺ではウインドウの板より文字が小さい。** ウインドウの板の広さは大きさ（ポイント）に比例するが、ディスプレイの板は長辺が決まっていて、
広いディスプレイほど 1 ポイントが小さく映る。等倍の 4K（3840×2160 ポイント）を長辺 1.2m に出すと、文字はウインドウの板の約 1/3 になる（計算値）。
映像の細かさ（3472×1952。1 ポイントあたり 0.9 画素）は足りていて、効くのは板の広さ。1.2m で出した 4K は上限の 3m まで広げて「まあまあ読める」、内蔵（1872×1216）は 1.4m で使われた。
どちらも 1.6m で出すと、内蔵は少し大きく、4K は読むのが苦しかった。既定の長辺は決まった値にせず、映像の長辺に比例させる（内蔵で約 1.3m、4K で約 2.5m）。
映像の大きさは、等倍なら画面のポイントとほぼ同じで、Retina では上限で縮むので、文字の大きいディスプレイは小さめの板になる。

- 引き継ぐ長辺は、映像の大きさごとに覚える（hello にディスプレイの ID が無い）。1 つだけ覚えていた版では、4K を 3m にして畳むと、次に出した内蔵も 3m で出て、つまんで縮めることになった
- 端末が選んでから取得が始まるまで: ディスプレイを足すだけなら 0.1〜0.2 秒、ウインドウ 3 枚を閉じて切り替えると 0.4 秒（閉じる前にウインドウを元の大きさへ戻す分）

測定条件（2026-12-24）: XREAL Aura（Android 14）、MacBook Pro（M1 Max）・macOS 27.2、LG HDR 4K（等倍）。Wi-Fi（Tailscale 経由）。板までの距離は約 2m。

### 減光を共有中と視線に合わせる（[#324](https://github.com/schwarz9791/chatter-agent/issues/324)）

XREAL Aura（ファームウェア 16.1.04.413）、2026-12-11。アプリが要求した値と、グラス本体の減光で変えた値を、
`xrGetGlobalDimmingLevelANDROID` とシステムのログ（`CPM: [GlobalDimming] Updating target dimming level`）で読んだ。

★★ **Aura では ADDITIVE のまま要求が届く。** 0 / 0.25 / 0.5 / 0.75 / 1 を要求した 7 回すべてで、OPAQUE を挟まずに値が変わった（`heldOpaque=False`）。
システムのログには要求から約 15ms で出て、目には部屋だけが暗く・明るくなる。上「ADDITIVE の間は要求が無視される」はエミュレータ（`XR_Glasses`）の挙動。

| 要求 | 届いた値 |
|---|---|
| 0 | 0.1 |
| 0.25 | 0.3 |
| 0.5 | 0.5 |
| 0.75 | 0.7 |
| 1 | 0.9 |

対応レベルは 0.1 / 0.3 / 0.5 / 0.7 / 0.9 の 5 段で、エミュレータ（切り下げ）と違い、一番近い段に寄せる。0 を要求しても 0.1 より明るくはならない。

★★ **アプリの要求は、グラス本体の減光の設定にも書かれる。** 本体で後から変えればそちらが効き、アプリが前面にいても効く（エミュレータの「Dimmer is disabled」は出ない）。
本体のボタンは 0.1 → 0.3 → … → 0.9 → 0.1 と一巡する。

★ **本体で変えた値は `xrGetGlobalDimmingLevelANDROID` で読める。** 0.5 秒ごとに読むと、本体で変えた 5 段すべてを次の読みで返した。
ただし起動直後は、本体の値に関わらず 0.00 を返し、本体で値を変えるまでそのまま。起動して前回の共有が再開すると、
握り始めの読みは 2 回とも 0.00 だった。最小の段より小さい値は本体の値として扱わず、分からないまま手放すときは最小の段に戻す
（アプリの値を残すと、次に握ったときにそれを本体の値として読んでしまう。実際に 0.7 を覚えて「戻した」）。

★ **表示中の XR アプリが居なくなると、システムが最小の段（0.1）にする。** ログでは `CPM: Visible XR Client blend mode: 3 to 0` と同じ時刻に出る。
落ちたとき（3 回）、普通に閉じたとき（`onDestroy` の約 0.9 秒前）、プロセスのまま見えなくなったとき（同じ pid で戻った）に見た。
録画の UI やホームが手前に出ても、アプリが見えているうちは Unity のループが回り続け、板が畳まれて手放し、戻しも走った（2026-12-14）。

★ **前面に戻るたびに設定の値を要求し直すと、本体で変えた値が消える。** 画面の録画を始めると録画の UI にフォーカスを取られて戻るので、
そのたびに設定の値（既定 0%）へ戻されていた。共有していない間は、アプリから要求しない。

★ **板を見ているかは、板と視界が重なる割合で決める**（`XrDimmingRules`）。Aura の `Camera.fieldOfView` は 36.5（縦）、`aspect` は 1.60。
Orca を共有して板の下端の入力欄を見ると、上へ外れた板の割合は 0.5 前後になった。上へ外れるときに外すしきい値を 0.5 にすると、
入力欄を見るだけで部屋が透けたので、外す 0.35・戻す 0.5 にした。横へ外れるときは 0.17〜0.20 で外れ、0.35〜0.38 で戻った（外す 0.2・戻す 0.35）。
板はウインドウの大きさが変わると作り直され、約 0.1 秒出ていない。その間に手放すと戻しと掛け直しが走るので、板が消えても 0.5 秒は握ったままにする。

★ **AlphaBlend でも要求は届き、録画の見え方が良くなる。** 列挙は Opaque / Additive / AlphaBlend。AlphaBlend を要求するとシステムも
`BLEND_MODE_ALPHA_BLEND` になり、アプリの要求も OPAQUE なしで届いた（4 回）。目での見え方はほぼ変わらない。画面の録画は、ADDITIVE だと
板が白く飛んで透けるが、AlphaBlend だと板が暗い色のまま読め、キャラの色も濃く出る。どちらでも、減光の段階は録画の見え方を変えない
（録画は、減光を通らないカメラの映像に絵を重ねていると見られる）。そのため ALPHA_BLEND を持つ端末ではそれを選ぶ。

### アプリを終了する（[#324](https://github.com/schwarz9791/chatter-agent/issues/324)）

Unity のドキュメントは、Android では独自の終了を作らず OS の閉じる UI に任せるよう勧めている（[Quit a Unity Android application](https://docs.unity.com/en-us/engine/6000.3/manual/platform-specific/android/developing/quit)）。
Android XR ではその UI がたどりにくいので、設定パネルに「アプリを終了」を置く。閉じ方は `Application.Quit` ではなく
`Activity.finishAndRemoveTask`（OS で閉じたときと同じくタスクを消す。`onDestroy` でプロセスも終わる）。

### Spatial Containers で既製アプリと並べる（[#243](https://github.com/schwarz9791/chatter-agent/issues/243)）

**並べられない。他のアプリを開くと、システムがマスコットのタスクを最小化する。** managed にしても、他のアプリに対する振る舞いは
unmanaged と変わらない（ランチャーとは共存し、別のアプリを開くと消える）。違うのは、消えるときに状態が通知されることだけ。
今の Android XR の Spatial Containers は、1つのアプリの中で 3D の箱と窓を並べるためのもので、アプリをまたいで並べるものではない
（[UploadVR](https://www.uploadvr.com/android-xr-gets-spatial-container-support-to-enable-multi-engine-apps/) の言う
"multi-engine apps rather than cross-app spatial multitasking"）。拡張の仕様は他のアプリと並ぶ bounded を狙っている
（[Khronos](https://www.khronos.org/blog/openxr-spatial-containers)）ので、Android XR がそこまで対応したら試し直す。

検証のコードは main に入れず、
[`spike/issue-243-spatial-containers`](https://github.com/schwarz9791/chatter-agent/tree/spike/issue-243-spatial-containers) に残してある。

測定条件（2026-11-25）:

| 項目 | 値 |
|---|---|
| 端末 | XREAL Aura（adb では `Android_XR_Puck`、Android 14）。`android.software.xr.api.spatial=4` |
| ランタイム | システムのもの。`OpenXRRuntime` は `Android XR` 1.0.0 |
| パッケージ | Unity 6000.3.28f1、`androidxr-openxr` 1.5.1、`openxr` 1.19.0、AR Foundation 6.7.1、Android XR Extensions for Unity 1.5.0（入れると `com.unity.xr.management` が 4.7.0 に上がる） |
| 箱 | bounded。Suggested Bounds は既定の 2×2×2 m |

| 確認項目 | 結果 |
|---|---|
| 端末の対応 | ランタイムは `XR_EXT_spatial_container` と `XR_EXT_spatial_container_self_rendering` を返す。bounded（`Visible, Interactive`、2 m 立方）で起動する |
| 他のアプリと並ぶか | 並ばない。Chrome を開くと `DesktopManager` がタスクを `FULL_SPACE_MANAGED … MINIMIZED_BY_USER` にし、続いて `Visible` が落ちる |
| 喋り続けるか | 続かない。`Visible` が落ちた直後に `OnApplicationPause(true)` が来て、フレームが止まる。フォーカスが外れただけ（ランチャーを開いた）なら、フレームは回り続ける |
| 配置 | 今の `XrStage` のままだと、キャラの下半身が箱の下端で切れる。コンテナの空間では、頭が箱の中心から (−0.06, −0.84, −1.84) m にあった |
| 透過 | 選べる blend mode に AlphaBlend が加わる（Opaque / Additive / AlphaBlend）。`XrSeeThroughBlendFeature` は今までどおり Additive を要求する |
| パッケージ | 確認済みの組み合わせ（`androidxr-openxr` 1.4.1 / `openxr` 1.18.0 / AR Foundation 6.6.2）より新しい版のまま、Android ビルドと EditMode テストが通る。macOS ビルドは見ていない |
| つまみ・歩行・板 | 見ていない（並ばないと分かった時点で打ち切った） |

- ★★ **Extensions の手順どおりでは MANAGED にならない。** Extensions の `XRSessionFeatureBuildHooks` は、Unity の `androidxr-openxr` が
  入っていると（`UNITY_OPEN_XR_ANDROID_XR`）MANAGED の注入を飛ばす。`androidxr-openxr` 1.5.1 の `AndroidXRManifest`（callbackOrder 1）は
  Immersive XR のスイッチを持たず、起動 Activity に `android.window.PROPERTY_XR_ACTIVITY_START_MODE` が無ければ UNMANAGED を書く。
  `AndroidManifestPostProcessor`（callbackOrder 0）で先に MANAGED を書けば通る
- ★ 2つのパッケージがそれぞれ足すので、マニフェストに `SCENE_UNDERSTANDING_COARSE` と `uses-feature android.software.xr.api.openxr` が
  2つずつ入る。インストールは通る
- ★ `OnSpatialContainerStateChanged` は、変わったフラグ1つにつき1回届く（第2引数がそのフラグの新しい値）。隠れたときは
  `Interactive` → `Visible` の順に2回来た
- ★ 箱は開くときに 0.02 m から 2 m まで広がる。その間、bounds の変化が毎フレーム届く
- ★ **`XRSpatialContainerFeature` に `supportsBounded` は無い。** bounded かどうかは `TryGetState` の `Immersive` が立っていないことで見る

#### エミュレータでは試せない

どちらの AVD も `android.software.xr.api.spatial=3` で、`XR_EXT_spatial_container` と `XR_EXT_spatial_container_self_rendering` を返さない。

- ★ **イメージの名前と端末の版は別物。** 「Preview API v4」のイメージでも `spatial=3` を返す。`XR_ANDROID_global_passthrough_dimming` など
  v4 で入った拡張の一部は返すが、Spatial Containers は無い。rev.3 も rev.4 も同じ。`sdkmanager --channel=3` にも新しい XR イメージは無かった
- ★ **SDK で手に入る XR イメージは、どれも Level 4 に届かない。** `pm list features` の値は次のとおり（2026-11-06、エミュレータ 37.2.13）。
  v3 と v1 は一時的な AVD を起動して値を読んだだけで、マスコットは入れていない

  | イメージ | `spatial` |
  |---|---|
  | Google Play XR Preview API v4 4.0.0 | 3 |
  | Google Play XR API v3 3.0.0 | 3 |
  | Google Play XR API v1（`google-xr` canary 8.0.0） | 1 |

★ イメージを更新すると AVD に入れたアプリが消えた。素材を入れ直す手間を見込むこと。

## エミュレータでは測れないもの

Android XR Emulator で確認できるのは Full Space での表示・空間固定の配置・アニメーション・発話まで。
**確認できないもの**: 実際のフレームレート、実機の視野角での見え方、ハンドトラッキング精度、
実際の部屋（カメラ映像・光学シースルー越し）に重ねたときの見え方（エミュレータの背景はシミュレートされた室内）。

## 参考: `~/dev/android-xr-test`

Jetpack XR（Unity ではない）の動く Gradle 構成。Unity 採用なら直接の再利用はほぼないが、
**Android XR まわりのバージョン組み合わせと既知の罠**が参考になる。

- `implementation(extensions-xr)` にすると実行時クラッシュする。**`compileOnly` にすること**
- **`PlanarEmbeddedSubspace` は埋め込み領域が不透明な板として描画される**
- **glTF は非同期ロードでロード完了コールバックがない**
- glTF 本来のマテリアルは環境光に依存して暗く沈む

## ネットワークまわりの根拠と未着手（#98 / #100）

見落としやすいところ。


- **`ACCESS_LOCAL_NETWORK` はランタイム権限**で、**targetSdk 37 以降で必須**。ローカルアドレスへの
  TCP 接続・mDNS・`.local` 解決が対象で、**`UnityWebRequest` / `ClientWebSocket` のようなライブラリ経由の
  通信も含む** — [Local network permission](https://developer.android.com/privacy-and-security/local-network-permission)。
  ★ **止まるのは「端末の API が 37 以上」かつ「targetSdk が 37 以上」のときだけ。** XR エミュレータの
  イメージは API 34（`system-images/android-34/google-xr`）なので、この権限自体が存在しない。
  ★ Google は **targetSdk 36 以下ではマニフェストに宣言せず、ランタイムでも要求しないこと**としている
  （ローカルネットワークへのアクセスは `INTERNET` で暗黙に許可される）。
  ★ `NEARBY_DEVICES` 権限グループに属する。許可されていないとき TCP は**タイムアウト**として、UDP は
  `EPERM` として見えるので、「サーバーに届かない」と区別がつかない。拒否には専用のログが要る。
  ★ Unity の権限要求は `UnityPlayer.addPermissionRequest` が保留に積み、1件ずつ出す
  （`triggerNextPermissionRequest`。6000.3.14f1 の `classes.jar` で確認）。`XrGrab` の
  HAND_TRACKING / SCENE_UNDERSTANDING_COARSE の要求と同時に出しても衝突しない。
  ★ `SpeechClient` は接続のタイムアウトが 15 秒、バックオフが最大 30 秒。許可ダイアログを出している間に
  接続を試させると、許可した後も繋がるまで待たされる。**要求は接続・探索（`NsdManager` も許可が要る）・
  アセット同期の前に済ませること。**
  ★ targetSdk は 36 に固定。37 に上げるときに宣言とランタイム要求を入れる
  （[#178](https://github.com/schwarz9791/chatter-agent/issues/178)。→ 上の
  「Player Settings は `AndroidPlayerSettings.FixAll` が書く」）
- **`ws://`（非TLS）を使うなら cleartext 許可が必要**。Android 9 以降デフォルト無効 —
  [Network Security Configuration](https://developer.android.com/privacy-and-security/security-config)。
  非 XR の Android（[#97](https://github.com/schwarz9791/chatter-agent/issues/97)）はすでに
  `AndroidManifestPostProcessor` と `insecureHttpOption` で満たしている
- 接続先の手動入力は**すでに入っている**（[#98](https://github.com/schwarz9791/chatter-agent/issues/98)。
  `settings.json` の `connection.serverUrl` / `configure-android.sh` — 手順は
  [`../mascot.md`](../mascot.md)「接続」の C）。接続先が空でトークンがあるときは
  `NsdManager`（`android.net.nsd`）で mDNS 検出する。
  ★ **エミュレータにも Mac の広告は届く**（NAT の内側だから届かない、と見込んでいたが外れた）。
  `XR_Glasses`（API 34）で、トークンだけの設定から Mac の広告を見つけて `ws://<Mac の Wi-Fi の IP>:<port>`
  に繋がった。探索中に server を起こし直しても、探し続けて繋がった（2026-10-04）。
  届く仕組みは調べていない。実機（同じ Wi-Fi の端末）は未確認

★ **エンジンの `--host 0.0.0.0 --cors_policy_mode all` は不要になった**（#29）。
叩くのは同じ Mac 上の `chatter-agent-server` だけ。

[公式のプロジェクトセットアップ手順](https://developer.android.com/develop/xr/unity/setup)に従うこと。
