# chatter-agent-app/ で踏んだこと・決めた理由

基本設計・制約・コマンドは [`../agent.md`](../agent.md)。ここは**理由と実測だけ**を残す。

## `LSUIElement` だけでは Dock に出る

`Info.plist` に `LSUIElement` を入れても、起動すると Dock に出る（`lsappinfo` の `ApplicationType` が
`Foreground`）。tao（Tauri の窓まわり）は起動を終えたときに自分の activation policy を `NSApp` に
適用し、その既定が `Regular` だから（tao 0.37 の `platform_impl/macos/app_state.rs` の
`apply_activation_policy`）。

→ `setup` で `set_activation_policy(ActivationPolicy::Accessory)` を呼ぶ（`main.rs`）。これで
`ApplicationType` が `UIElement` になり、Dock にも ⌘Tab にも出ない。`LSUIElement` は外していない
（外したときの挙動は確かめていない）。

## `kill` で終わらせると server が残る

| 終わり方 | `RunEvent::Exit` | server |
|---|---|---|
| メニューの「終了」 | 走る（止めた後なので何もしない） | 止めてから終わる |
| quit の Apple Event（ログアウト、`osascript -e 'tell application id "tech.sukima.chatter-agent" to quit'`） | 走る | 止めてから終わる |
| SIGTERM（`kill`） | 走らない | **ppid=1 で残る** |
| SIGKILL（強制終了） | 走らない | **残る** |

quit の Apple Event が届くのは、tao の `applicationWillTerminate:` が `LoopDestroyed` を出し、Tauri が
それを `RunEvent::Exit` にするから。SIGTERM は既定の動作のままプロセスが死ぬので、この経路に乗らない。

残った server は、次に起動した ChatterAgent からは「外で動いている」に見える（止める・再起動するのは
自分が起こしたものだけなので、メニューからは止められない）。**手当てはしていない。** 日常の終わり方
（メニューの「終了」とログアウト）はどちらも server を止めてから終わる。SIGTERM も拾うなら、
シグナルハンドラから `app.exit` に繋ぐ。

## 設定窓を閉じても終わらないようにする

窓を全部閉じると、Tauri は終了要求（`RunEvent::ExitRequested { code: None }`）を出す。止めないと
ChatterAgent ごと終わり、server も止まる。→ `api.prevent_exit()` で止める（`main.rs`）。

メニューの「終了」は `app.exit(0)` で、code が `Some` なので止まらない。終了要求を止めても、終わらせる
経路は塞がない。

## 設定窓から server への HTTP は Rust の std で書く

- **WebView の `fetch` は使えない。** `Origin` が付き、server が 403 にする。この絞りは緩めず、
  Origin を持たない Rust から送る
- **server への HTTP は std の `TcpStream` のまま。** HTTP/1.0 の要求を送り、`read_to_end` で読み切る。
  reqwest は `tauri-plugin-updater` が持ち込むので入っている。GitHub への HTTPS（更新の検知とマスコットの取得）はそれを使う。
  ★ updater と reqwest は `default-features = false` + `native-tls` に絞ること。既定のままだと rustls + aws-lc
  （C のビルドと、`about.toml` の `accepted` に無いライセンス）が入る。macOS の信頼ストアも使わなくなる
- server の応答は `content-length` 付きで、HTTP/1.0 の要求には chunked で返さない。だから本文の切り出しは
  ヘッダの終わりまでで済む。keep-alive / chunked が要るなら入っている reqwest を使う

## 同期の `#[tauri::command]` は使わない

同期のコマンドはメインスレッドで走る。HTTP やファイル操作で待つと、トレイも窓も固まる。
→ HTTP・ファイル操作・ダイアログは `async` にして `spawn_blocking` へ逃がす。

★ **`blocking_*` のダイアログをメインスレッドで呼ぶとデッドロックする。** ファイル選択も確認も
`spawn_blocking` の中で呼ぶ。

## 確認はネイティブダイアログで出す

JS の `confirm()` は wry で効かない。確認は `tauri-plugin-dialog` のネイティブダイアログ（`confirm`
コマンド）で出す。

## 画面の言語は Rust から取る

`navigator.language` は使わず、Rust の `lang()`（メニューと同じ `sys_locale`）から取る。WKWebView の
`navigator.language` はアプリのローカライズに引かれて、OS の言語と食い違いうる。

## `@tauri-apps/api` を入れない

`tauri.conf.json` の `app.withGlobalTauri` を立て、`window.__TAURI__.core.invoke` を使う。アプリ定義の
コマンドだけなら capabilities のファイルは要らない（event 系を使うと要る）。

## core の型は `import type` で引く

設定窓は core の `config.ts` の型（`ChatterAgentConfig` / `ConfigKey` / `ConfigOrigin` /
`ConfigEnvNames`）を `import type` で引く。

★ **`import { type X }` で書かないこと。** `verbatimModuleSyntax` の下では、型だけの import でも
モジュールの import が残る。Vite が `config.ts` とその先の `fs` をバンドルしに行く。

環境変数名の表（`model.ts` の `ENV_NAMES`）は、`ConfigEnvNames`（core の `SPECS` から導く型）と
`satisfies` で突き合わせる。core の名前が変わるとコンパイルが落ちる。

## `devUrl` があれば `cargo` は `dist/` を要求しない

`tauri.conf.json` の `build.devUrl` があると、`cargo clippy` / `cargo test` は `frontendDist`
（`dist/`）の存在を要求しない。CI の Rust のジョブが、フロントの事前ビルド無しで通る理由。

## マスコットの終了は `NSRunningApplication.terminate()` で頼む

`terminate()` は通常の quit の Apple Event を送るだけで、Unity はそれを `wantsToQuit` で受ける
（`Player.log` に `[Mascot] Quit request: unacked=… → allowing/deferring` が出る）。保留した回の戻りは
「拒否」になるので、終わったかは pid が消えたことで見る（`clients.rs` の `quit_mascot`）。

pid で引くので、別のワークツリーのビルドを名前で取り違えない。bundle id で列挙する
（`runningApplicationsWithBundleIdentifier`）ので、どのワークツリーのビルドも「動いているマスコット」に入る。

## マスコットがたまに勝手に消える — 一覧が空でも pid で確かめ直す

- 症状: マスコットがたまに勝手に消える。`server.log` で `Mascot was quit outside ChatterAgent` の直後、同じ秒に生きている pid へ `Requested the mascot to quit` が出る。この並びなら誤判定。終了の要求が続かず player の起動に進むなら、本当に外で終わったもの
- 観測: `running_pids()` が `NSRunningApplication` を使う形になって以降（#173）、2026-10-04〜10-07 に5回。マスコット側は通常の終了要求で閉じていた（クラッシュではない）
- `running_pids()` が動いているマスコットを一瞬だけ空で返すことがある。理由は未特定（監視スレッドから `NSRunningApplication` を引いていることとの関係は確かめていない）。空と読んだ直後に非表示への切り替えの中の `quit_mascot()` がもう一度読むと見つかり、生きているマスコットに自分で終了を要求して畳んでしまう
- 手当て: `running_pids()`（`mascot_app.rs`）で、一覧が空のときだけ直前に見えていた pid を `pid_alive` で確かめ直す。監視・reconcile の起動判定・`quit_mascot` の入口と終了待ち・終了処理・設定パネルのどれも同じ関数を1回読んで決めているので、守る場所はここ1か所にする（監視だけで「2回続けて」を見る形では、ほかの経路が残る）
- 確かめ直して生きていたときは、監視が `server.log` に `[Agent] … Mascot was missing from the process list but its pid was alive: N times` を出す。取りこぼしがまだ起きているか・どのくらいの頻度かはこの行で見る

## 終わらないスレッドから AppKit を呼ぶなら autoreleasepool で包む

AppKit の内部で autorelease されたオブジェクトは、呼んだスレッドの暗黙のプールに積まれる。
監視スレッドは終わらないので、そのプールが掃除されず、常駐中にメモリが増え続ける。`Serial` のスレッドは
ジョブのたびに終わるので掃除される。`mascot_app.rs` の `running_pids` / `request_quit` は
`objc2::rc::autoreleasepool` で包んでいる。

実測（新しいスレッドで `running_pids()` を 20 万回呼び、マスコットが動いている状態で 2 万回ごとに RSS を見た）:

- 包まない: 1 回あたり約 310 バイトずつ一定の傾きで増え、9.5MB → 72MB になった
- `objc_autoreleasePoolPush` / `Pop` で包む: 最初に約 1.4MB 増えたあとは横ばい
- 2 秒ごとの監視なら、包まないと 1 日で約 13MB 増える計算になる

## 画面のロック中は GUI の操作を自動化できない

- Orca の computer-use はメニューバーとメニューを扱えない（`capabilities` の `surfaces.menubar` /
  `menus` が false）
- System Events から状態メニューの項目に `AXPress` は送れるが、ロック中はメニューが開かない
  （`menus` が 0 個のまま）。ショートカットも同じ理由で届かない

→ メニューとショートカットの確認は、ロックを外した画面で行う。

メニューバーのアイコンは、`System Events` から `menu bar 2`（`menu bar 1` はアプリのメインメニュー）として見え、
名前でクリックできる（ターミナルにアクセシビリティ権限が要る。権限が無いと項目そのものが見えない）。
`orca computer click` は使えない（`LSUIElement` のアプリは「フォーカスされた最前面のウィンドウ」を
持てず `window_not_focused` で拒否される）。表示状態の切り替えのうち、外での
終了・起動、`audio.mute` / `audio.volume` の書き換え、ChatterAgent の起動時の決め直しは GUI を通らないので、
ロック中でも確かめられる。

## 実機確認

- 2026-10-02（macOS。AivisSpeech と Ollaya を server が spawn する構成）: `open` での起動、メニューからの
  再起動（6回）と「終了」、quit の Apple Event、外で動いている server、ログイン時に起動の ON/OFF。
  全部通った
- 2026-10-02（Android XR エミュレータ）: `host: 0.0.0.0` で起こした server に、LAN のアドレス
  （`ws://<Mac の IP>:8570`）で繋がり、口パクと感情モーションまで動いた。★ **エミュレータの接続は
  `netsimd` が Mac 自身の IP から張るので Mac の外に出ず、「ローカルネットワーク」の許可は求められない
  （システム設定の一覧にも載らない）。** 許可が ChatterAgent に付くかは、実機のヘッドセットでないと
  確かめられない
- 2026-10-03（macOS。画面ロック中。AivisSpeech と Ollaya を server が spawn する構成）: GUI を通らない経路だけ確認した。
  全部通った
  - 起動時に表示ならマスコットを `-speechBacklogMaxAgeMs 60000` 付きで起こす
  - 外での終了 → 非表示に寄せて player を起こす
  - ミュート → player を止めて誰も繋がない
  - ミュートを外す → 起動時点で 60 秒より古い発話を飛ばす
  - 音量の変更 → `-v` を変えて player を起こし直す
  - 非表示で起動したときに動いていたマスコットを終了させてから player を起こす（Unity は 0.5 秒以内に終了）
  - quit の Apple Event → player → マスコット → server の順に残らず止まる
  - 8570 に繋がるクライアントは常に1台
- 2026-10-03（macOS。画面のロックを外して手で操作）: メニューの表示切替・ミュート、⌃⌥H / ⌃⌥M、メニューの「終了」。
  全部通った。どの切り替えも、片方が止まってから、もう片方が起きた
- 2026-10-04（macOS 27 / Android XR エミュレータ）: ad-hoc 署名のビルド（識別子 `tech.sukima.chatter-agent`）。
  全部通った
  - Hardened Runtime 無し: 起動、ダイアログ無しで mDNS の広告が en0 に出る、⌃⌥H とメニューの表示切替（マスコット ⇄ player）を
    2往復、メニューの「終了」でマスコット → server の順に残らず止まる
  - Hardened Runtime 付き: 起動、設定窓・ペアリング窓、広告が en0 に出る、メニューの「終了」でマスコットも止まる
  - 中身の違うビルドに入れ替えても、許可はそのまま効いた
  - 手で ad-hoc 署名し直したビルドで、エミュレータが mDNS で server を見つけ、ペアリングして LAN のアドレスで繋がった

## 「ローカルネットワーク」の許可は署名の識別子とパスで引かれる

症状: システム設定の一覧では ChatterAgent がオンなのに、mDNS の広告がループバックにしか出ない
（`dns-sd -B` の `if` が `1` だけ）。server を再起動しても、ChatterAgent を起こし直しても、ダイアログは出ない。

- 規則は `/Library/Preferences/com.apple.networkextension.plist` にあり、`plutil -p` で読める（root は要らない）。
  1つの規則が `SigningIdentifier` を持ち、識別子がバンドル ID でないビルドでは `Path` も持つ
- ★ **Tauri は `signingIdentity` を指定しないとバンドルを署名しない。** 実行ファイルにリンカの ad-hoc 署名が
  付くだけで、識別子は `chatter_agent_app-<ハッシュ>`（`codesign -dv` の `Identifier`）。ハッシュは cargo が
  成果物に付けるもので、**同じツールチェーン・依存・profile なら、ワークツリーが違っても同じ値**になる
  （rustc や依存を上げたり、debug と release を切り替えたりすると変わる）
- ★★ **だから別のパスのビルドは、ダイアログも出ずに黙って拒否される。** 同じ識別子の規則がすでにあるので
  macOS は聞き直さず、その規則は最初に許可したビルドのパスに紐づいているので当てはまらない。実際に踏んだのは、
  issue のワークツリーで許可したあとに main のワークツリーでビルドしたとき
- **手当ては `signingIdentity: "-"`。** バンドルごと ad-hoc 署名され、識別子がバンドル ID になる。バンドル ID の
  規則はビルドし直しても効く
- 2026-11-27（macOS 27.2.1）: バンドル ID の規則にも `Path` が付いていた（起動した場所ごとに1つ）。初めての場所
  （`/Applications`）で起動するとダイアログが出て、その場所の規則が足された。2026-10-04（macOS 27）の時点では
  パスを持たず、置き場所を変えても効いていた。`plutil -p` の出力は NSKeyedArchiver のままなので、規則ごとの
  フィールドは `$objects` の参照をたどって読む
- **Hardened Runtime は切る（`hardenedRuntime: false`）。** Tauri の既定では ad-hoc 署名にも付く
  （`codesign -dv` の `flags` に `runtime`）。公証しない ad-hoc 署名では得が無く、lldb・`sample`・Instruments が
  attach できなくなるだけ。なお、付けたビルドでも、マスコットを止める quit の Apple Event は entitlements 無しで通った
- ★ **nehelper のログを見るときは `/usr/bin/log show` と書く。** zsh では `log` が組み込みコマンドで、
  `log show` は黙って空振りする。`--predicate 'process == "nehelper"'` で引くと、`<n> UUIDs for <識別子> are
  already in the cache` の行に、どの識別子で引かれたかが出る

## メニューバーのアイコンが出ないのに登録は成功しているとき

アイコンが画面に出ないのに、メニューもショートカットも動いていることがある。ステータス項目のウィンドウの
frame を測ると **x が負**（画面の左外）で `screen` も取れない。y は正しいまま（メニューバーの高さ）x だけが飛んでいる。

★ **これは Thaw / Bartender / Ice のようなメニューバー管理ツールの仕業。** あの種のツールは、隠したい
アイコンを画面外の負の座標へ移動させて隠す。macOS の「混雑して入り切らない」ではない。**アプリ側から
押し戻す手段は無い**（`autosaveName` を付けても変わらない）。ユーザーがツール側で表示に切り替える。

★ **アイコンを作った直後に frame を測っても意味が無い。** レイアウトは次の run loop で走るので、
作った直後は必ず高さ 0 が返る。測るなら少し待ってから。

## マスコットとのやり取りは、ファイルで済ませる

設定（`settings.json`）、依頼箱（`mascot/requests/`）、モーション一覧（`mascot/motions.json`）は、
**server を経由せず、OS 固有の IPC（ソケット・XPC）も使わない**。ファイルなら Windows にも持っていける。
例外は右クリックでの設定窓の呼び出し（`open` → `RunEvent::Reopen`）で、
これだけは macOS の再オープンに頼る。仕様は [`../agent.md`](../agent.md)「マスコットとのやり取り」。

- ★ **依頼は `.json.tmp` に書いてから rename する。** マスコットは 0.5 秒ごとに `*.json` を読むので、
  書きかけを拾わせない
- ★ **起動時に残っていた依頼は実行せずに捨てる。** 動いていない間に置かれた古い「リセット」や
  「再生」が、次の起動で突然走るのを防ぐ。マスコットが動いていないときに依頼を置かないのも同じ理由
- ★ **リセットは、依頼の前に ChatterAgent が `character.scale` を消し、マスコットが依頼の直前に
  設定を読み直す。** 1秒ごとの読み直しより先に依頼が来ても、消す前の大きさで窓を戻さないため
- ★ **`motions.json` は起動時に消す。** 前回の一覧が残っていると、読み込み前のマスコットに対して
  古い一覧から再生を頼めてしまう（ファイルが無い = 読み込み中、`[]` = 空と区別するため）

## `open -b` は動いている方に届くとは限らない

同じ bundle id のビルドが複数登録されている（ワークツリーごとのビルドなど）と、`open -b tech.sukima.chatter-agent`
で LaunchServices が選ぶのは動いている ChatterAgent とは限らない。別のコピーが2つ目として起動した
（実機では動いていない旧ビルドが起動した）。`.app` を**パスで** `open` すれば、その実体（動いていればそれ）に
再オープンが届いて設定窓が出る。

- ★ **だから起動元がパスを渡す。** ChatterAgent はマスコットを起こすとき自分の `.app` を `-chatterAgentApp` で渡し、
  マスコットはそれを `open` する。引数が無い単体起動のときだけ `-b` に頼る

## 配った zip は Gatekeeper の「このまま開く」で開ける

公証していないので、ブラウザでダウンロードした dmg や zip（quarantine が付く）から出した `.app` は
Gatekeeper に止められる。マスコットの macOS 版も同じ。開き方は Release ノート（`.github/release-notes/agent.md` /
`mascot.md`）に書いてある。

- 2026-10-15（macOS 27.0.1。ビルドした Mac の別ユーザー。`agent-v0.1.0` の draft からブラウザでダウンロード）:
  「このまま開く」の経路で開けた。`xattr` の経路は試していない
  1. `/Applications` に移してダブルクリック → 「"ChatterAgent" は開いていません」。ボタンは「ゴミ箱に入れる」と
     「完了」だけで、ここからは開けない
  2. 「完了」→ システム設定の「プライバシーとセキュリティ」に、ブロックした旨と「このまま開く」が出る
  3. 押すと「"ChatterAgent" を開きますか?」がもう一度出る。ここでも「このまま開く」
  4. Touch ID か管理者の名前とパスワードを求められ、通すと起動する
- 2026-10-16（macOS 27.0.1。同じユーザー。clone でビルドした `mascot-v0.1.1` の `ChatterMascot.app` を `ditto` で
  `/Applications` に置き、`com.apple.quarantine` を手で付けた）: ★ **ChatterAgent が `open -a` で起こしても、
  ダブルクリックと同じく Gatekeeper に止められ、黙っては失敗しない。** ChatterAgent の警告は出ない
  - ログは `Launched the mascot` の後に `Mascot was quit outside ChatterAgent`。止めたのは Gatekeeper
  - 「このまま開く」で許可すると macOS がマスコットを起こし、ChatterAgent は `Mascot was launched outside ChatterAgent` として受け入れる。
    以後の表示の切り替えでは何も聞かれない
  - マスコットは `/Applications` ではなく AppTranslocation の下（`/private/var/folders/…/AppTranslocation/…`）から
    動いた。それでも表示の切り替えと「Chatter Agent について」の版（`/Applications` の `Info.plist` を読む）は
    普段どおりだった
- 2026-10-16（macOS 27.0.1。同じユーザー。`mascot-v0.1.1` の draft からブラウザでダウンロードし、Finder で展開して
  `/Applications` へドラッグした）: 上と同じ流れで開けた。★ **Finder で移したコピーは AppTranslocation を通らず、
  `/Applications` から直接動いた。** 上との違いは、置き方（Finder か `ditto` か）と quarantine の付け方
  （ブラウザか手か）の2つで、どちらが効いたかは切り分けていない
- 2026-12-24（macOS 27.2.1。ビルドした Mac の別ユーザー。`agent-v0.5.0` と `mascot-v0.5.0` の draft から dmg をブラウザで
  ダウンロード）: ★ **dmg を開くときは警告が出ない。止められるのは、Applications へドラッグした `.app` を開くときだけ**で、
  通し方は zip と同じ。dmg は署名していない
- ★ **「両方とも残す」で入れたマスコットは、ChatterAgent からは起動されない。** ChatterAgent は `ChatterMascot.app` という名前で
  探すので、「ChatterMascot 2.app」ではなく前からある方を起こす（2026-12-24、上と同じ環境）。前の版を残して確かめるときは、
  前の版の名前を変え、新しい方を `ChatterMascot.app` にする
- ★ **管理者の認証が要る。** 一般ユーザーは管理者の名前とパスワードを入れる
- ★ **ビルドした Mac でも確かめられる。** 止めるかどうかは quarantine と署名で決まり、どの Mac でビルドしたかは
  関係しない。ブラウザでダウンロードし直したものは、ビルドした Mac でも止められた。開発用のビルドや設定が
  混ざらないよう、別ユーザーで試す。`spctl --status` が `assessments enabled` であること（無効なら何も止めない）

## 更新で入れ替えた `.app` は Gatekeeper にも「ローカルネットワーク」にも聞かれない

ChatterAgent（`tauri-plugin-updater`）もマスコット（reqwest で落として `ditto` で展開）も、自分で落としたファイルには
quarantine が付かない。入れ替えた `.app` は Gatekeeper の評価を通らずに起動する（`spctl --assess` 自体は
公証していないので rejected と答える）。

- 2026-10-23（macOS 27.0.1。管理者ユーザー。server は `"host": "0.0.0.0"`。`devUpdateRepo` で検証用の公開リポジトリに向け、
  手元でビルドした `0.0.1` → `0.0.2`、`0.0.3` → `0.0.4` と、版だけ書き換えて ad-hoc で署名し直したマスコット
  `0.2.0` → `0.99.0` → `0.99.1` を、メニューの「アップデート…」から入れ替えた）:
  - 入れ替えた2つとも `xattr` は `com.apple.provenance` だけで、`codesign --verify --deep --strict` は通った。
    Gatekeeper の警告は出ず、そのまま起動した
  - 「ローカルネットワーク」の許可を求められなかった（→「「ローカルネットワーク」の許可は署名の識別子とパスで引かれる」）
  - `/Applications` に書けるユーザーなので、管理者の認証は求められなかった。書けないユーザーで updater が
    AppleScript で昇格するところは試していない
  - `bin-path` は入れ替えの前後とも `/Applications/ChatterAgent.app/Contents/MacOS/chatter-agent`
  - 再起動は「終了」と同じ順に止めてから `request_restart()` で通った。マスコットは表示状態のまま起き直した
- ★ **自分で入れた ChatterAgent が AppTranslocation の下から動いていることがある。** 同じ Mac で常用していた
  `agent-v0.2.1` は `/Applications` に置いてあったのに、quarantine が残っていて
  `/private/var/folders/…/AppTranslocation/…` から動いていた。この状態では入れ替える先を取り違えるので自己更新を断り、
  quarantine を外して開き直すよう案内する。案内の画面そのものは試していない
- 2026-10-24（同じ Mac・同じ条件）: `build-release.sh` と同じく、`tauri build` の後で
  `COPYFILE_DISABLE=1 tar --no-mac-metadata` で固めて `tauri signer sign` で署名した tar.gz（`0.0.5` → `0.0.6`）も、updater が受け付けた。
  `createUpdaterArtifacts` が作るものとはパスの集合が同じで、並び順だけが違う（updater は親を作りながら展開するので並びは効かない）
- マスコットだけの更新では、「更新」を押してから zip を落として署名を確かめる間は読み上げが続き、止まるのはマスコットを閉じて
  入れ替える間だけだった（話している途中の1文は言い切ってから閉じる）。起き直したマスコットは、止まっていた間の分から続きを読んだ
- ★★ **聞かれないだけで、「ローカルネットワーク」は効いていない（→ #276）。** 2026-11-27（macOS 27.2.1。管理者ユーザー。
  `"host": "0.0.0.0"`。`devUpdateRepo` で検証用リポジトリに向け、`/Applications` の ChatterAgent をメニューの「アップデート…」で
  ad-hoc → ad-hoc、ad-hoc → 自己署名、自己署名 → 自己署名と3回入れ替えた）:
  - 3回とも、updater が再起動した ChatterAgent では mDNS の広告がループバックにしか出なかった（`dns-sd -B` の `if` が `1` だけ）
  - server の再起動でも、システム設定のスイッチのオフ → オンでも戻らなかった。メニューの「終了」から `open` で起こし直すと
    en0 に出た（スイッチに触らずに戻ることも確かめた）
  - 入れ替えた瞬間に nehelper が `Populating the cache with 0 UUID(s) for tech.sukima.chatter-agent` を出していた
  - XR のマスコットからの接続（Mac へ入ってくる側）は、その間も切れずに読み上げが続いた。止まるのは新しく探す側（mDNS）

## 画面の取得はピッカーなら許可が要らない

画面収録の許可（TCC）は署名の designated requirement で引かれる。ad-hoc 署名には安定した DR が無いので、
更新のたびに許可が外れ、一覧ではオンに見えたまま拒否される
（[Apple Developer Forums の DTS の回答](https://developer.apple.com/forums/thread/795739)）。ad-hoc で署名したビルドでは、
`SCShareableContent` で取る形だと更新のたびに許可を取り直すことになる。`SCContentSharingPicker` なら選択そのものが同意になる。
自己署名の証明書で署名すれば、許可は更新の後も残る（→「自己署名の証明書で署名すれば、許可は更新の後も残る」）。

Apple の文書にこの扱いの明記は見つからず、開発者の報告しかなかったので確かめた。

- 2026-11-03（macOS 27.2。ad-hoc 署名の `LSUIElement` の確認用アプリ。Swift で書いた小さな `.app`）:
  - `CGPreflightScreenCaptureAccess()` は最初から最後まで `false` のまま、`SCStream` からフレームが届いた
  - ビルドし直して cdhash を変えても、確認は出ずに同じように動いた
  - `replayd` のログは `Client already accepted acknowledgement for capture or does not require alert, skipping alert presentation`
  - ピッカーは `activate` を呼ばなくても前面に出た
- ChatterAgent 本体（同じ Mac。ad-hoc、`LSUIElement`）でも、画面収録の許可を設定せずに配信できた
- ★ **未確認:** 月次の通知（macOS 15 以降）。[ピッカーでも通知が出たという投稿](https://developer.apple.com/forums/tags/screencapturekit?page=4)があり、短い確認では分からない

★ `filter.contentRect` × `pointPixelScale` は、4K ディスプレイのウインドウで 3840×4260 になった。そのまま符号化しない（`fit_size`）。

★ **中身が変わらなくても `Complete` のフレームが届く。** 2026-11-03（macOS 27.2）。Finder の窓も、フォーカスを外したターミナルの窓も約 30fps で届き続け、
ターミナルの P フレームは 40 バイトだった。止まったのはウインドウを最小化したときで、最小化した時点から来なくなり、ストリームのエラーにはならなかった。
「止まった画面ではフレームが来ない」とも「流れ続ける」とも決めつけない。他の版は確かめていない。

★ **利用者の操作で止まると、ストリームのエラーは `SCStreamErrorUserStopped`（-3817）で届く。** 2026-11-03（macOS 27.2）。macOS のメニューバーの共有の項目から止めたときも、
共有中のウインドウを閉じたときも同じ。`replayd` を止めると -3805 で、こちらは異常として扱う。

★ macOS のメニューバーの共有の項目のうち、**ウインドウの共有の項目**には、共有先を差し替える項目は無く、ウインドウの追加がある。`allowedPickerModes` を単一のウインドウに絞っていても足せて、
`didUpdateWithFilter` が届き、何もしなければ両方のウインドウが 1 本の映像にまとめて映る。分け方は次の節。

### macOS の共有の項目から足したウインドウは、作り直せば分けられる

ウインドウの共有の項目の「ウインドウを追加…」で足すと、ディスプレイの形のフィルターが 1 つ届く。画面収録の許可があれば、知らせを受けたストリームを止め、
ウインドウごとに `initWithDesktopIndependentWindow` のフィルターで新しいストリームを始めると、ウインドウごとの共有に分けられる。許可が無いと分けられない。

- 2026-12-10（macOS 27.2.1。ad-hoc 署名の確認用アプリ（Swift で書いた小さな `.app`）。許可ありの確かめは、許可を与え直して開き直した後）:
  - 「ウインドウを追加…」が出るのは、ピッカーの設定の `allowsChangingSelectedContent` が真のとき。Swift の `SCContentSharingPickerConfiguration()` は既定が偽で、ObjC の `new` は真だった
  - ディスプレイの共有の項目には「画面を切り替える…」が出る。選び直しは 1 つの対象への置き換えで、届くフィルターは、style がディスプレイでウインドウ 0 件か、style がウインドウでウインドウ 1 件
  - 足すと `didUpdateWithFilter` が `forStream` 付きで届く。形はディスプレイで、そのディスプレイと、`includedWindows` に元のウインドウと足したウインドウが入る。そのディスプレイ以外にあるウインドウは映らない。`Target::of` はこれを `Display` と判定する
  - アプリがそのストリームを約 2.5 秒以内に更新しないと、`replayd` が選んだフィルターを当てた（`timeoutApplyUserPickedFilter`）
  - 許可なし: ピッカーのフィルターから取った `SCWindow` で作ったウインドウ単独のフィルターも、一部のウインドウへの絞り直しも、`-3801` で拒否された。通ったのは、ピッカーが渡したフィルターそのものだけ。まとめた形で外すと、減った集合の `didUpdateWithFilter` で届いた
  - 許可あり: 知らせを受けたストリームを止め、ウインドウごとに新しいストリームで始め直すと、上書きされずに分かれた。Control Center にはウインドウごとの項目が並び（＜ ＞で切り替え）、それぞれに「ウインドウを追加…」と「共有を停止」が付いた。止めた項目のストリームにだけ `-3817` が届いた。アプリを終了すると、ウインドウの共有中の表示も消えた
  - 「ウインドウを追加…」は、ピッカーを通さずアプリが作ったストリームにも出た（ピッカーを有効にしていた間。無効のときは確かめていない）
  - 同じウインドウへの `updateContentFilter` は、`replayd` まで届かないことがあった（クライアント側で同じと見なされたと推測）。そのため、作り直す形にした
  - ストリームがある間に `present()` すると、上限（Control Center の設定は `maximumStreamCount: 1`）に達し、Control Center のモジュールが開いた。ChatterAgent がメニューからピッカーを出すのは、共有が 1 つも無いときだけ
- 2026-12-10（macOS 27.2.1。自己署名の証明書で署名したワークツリーの ChatterAgent。画面収録の許可あり。XREAL Aura）:
  - 端末から始めた共有の項目にも「ウインドウを追加…」が出て、足したウインドウが別の板に分かれた。メニューから始めた共有でも同じ
  - 足したウインドウの項目で「共有を停止」すると、その板だけが閉じた
  - メニューから始めた共有をやめた後も、端末から始めた共有の項目で足せた

### macOS のファイアウォール

ChatterAgent 自身が待ち受けるのは画面共有が初めて。ファイアウォールが有効な Mac で、最初の接続の TLS が
約 30 秒進まず、その後 `socketfilterfw --listapps` にこのビルドが「Allow incoming connections」で載っていた
（2026-11-03。同じ Mac）。**クライアントの TCP 接続は成功するので、クライアント側からは握手が止まって見える。**
ログには `Found known filter app by signing identifier` が出る。

更新で入れ替えたときは聞き直されなかった（2026-11-27。macOS 27.2.1。同梱の server の待ち受けで、ad-hoc → 自己署名で
server の識別子と cdhash が変わったときも。→「自己署名の証明書で署名すれば、許可は更新の後も残る」）。規則は場所で覚えていて、
ログの `bundleid:` には入れ替える前の識別子が出たままだった。画面共有の待ち受けは、更新の前後で試していない。

## macOS のウインドウタブの裏は、一覧に出るが映らない

macOS のウインドウタブ（`NSWindow` のタブ。Finder やターミナルのタブ。ブラウザのページのタブとは別）は 1 タブが 1 ウインドウで、裏のタブも layer 0・本来の大きさのウインドウとして
`SCShareableContent`（`onScreenWindowsOnly` を false）と `CGWindowList` に並ぶ。違いは画面に出ていないこと
（`SCWindow.isOnScreen` / `kCGWindowIsOnscreen` が false）だけで、選んでもフレームが来ない。
端末へ渡す一覧は、画面に出ているものと、AX で `AXMinimized` が真のものに絞っている（→ [`../agent.md`](../agent.md)「画面共有」）。

- 2026-12-02（macOS 27.2.1。XREAL Aura の共有パネルから選んだ）:
  - Fork はリポジトリごと、Ghostty はタブごと（タイトルはカレントディレクトリ）に並び、前のタブ以外は映らなかった。どれも `isOnScreen` が false で、大きさは前のタブと同じ
  - Chromium 系のブラウザ（Ardia）は、アプリ名だけのタイトルの 400×300 の隠しウインドウを持ち、これも映らなかった
  - タブの列などの細い補助ウインドウ（高さ 30〜39pt、幅は画面いっぱい）も layer 0 で並ぶ。`MIN_SIDE` で落ちる
- ★ 別の Space のウインドウも `isOnScreen` が false で、AX の `AXWindows` にも出ないので、同じく外れる（重なり順には入っているので、`CGSWindowIsOrderedIn` でなら見分けられる）。
  共有中に別の Space へ移したブラウザ（Ardia）のウインドウで動画を再生すると、板では動画の部分だけが黒くなり、ほかは描かれていた
  （2026-12-03。macOS 27.2.1。XREAL Aura）。見えていないウインドウの動画の描画を、ブラウザが省いているのかもしれない（確かめていない）。一覧に入れるのは見送った

## 共有しているウインドウを最小化すると、板に何も映らなくなる

ウインドウ単独のフィルターで共有している間に最小化すると、ストリームはエラーにならずに続き、端末の板には何も映らなくなる。
ChatterAgent は、画面から消えたウインドウを戻している（→ [`../agent.md`](../agent.md)「画面共有」の「画面から消えたとき」）。

- 2026-12-02（macOS 27.2.1。XREAL Aura の共有パネルから共有したウインドウ）:
  - 共有しているウインドウの左上の 3 つのボタン（閉じる・最小化・最大化）が、共有中を示す表示に置き換わり、板からは押せなかった。閉じる・最小化はキー（⌘W・⌘M）でしかできない
  - 端末の物理キーボードから ⌘M で最小化すると、Mac では最小化され、板には何も映らなくなった。共有パネルから同じウインドウを選び直すと（最小化を戻してから始めるので）映った
  - 端末から始めた共有で ⌘W でウインドウを閉じると、ストリームのエラーは `UserStopped` ではなく `SCStreamErrorNoCaptureSource`（-3815）で届いた
- ★ **最小化したウインドウと、隠したアプリのウインドウは `CGWindowListCopyWindowInfo` の `OptionIncludingWindow` で引けない（空の配列）。** `OptionAll` の一覧には残り、`kCGWindowIsOnscreen` のキーが無い。閉じたウインドウはどちらにも無い。「引けない＝閉じた」とすると、最小化しただけで共有を終えてしまう（2026-12-02。macOS 27.2.1。電卓のウインドウを AX で最小化・System Events で隠して確かめた）
- AX の `AXWindows` には最小化したウインドウも入り、`AXMinimized` が真になる。`AXMinimized` を偽にすれば、別のスレッドからでも戻せた
- ★ **閉じても残るウインドウは、重なり順から外れている。** 画面に出ていないウインドウを、非公開の `CGSWindowIsOrderedIn` と `CGSCopySpacesForWindows` で見た
  （2026-12-02。macOS 27.2.1。ディスプレイ 2 枚で、どちらの Space も表示中）:

| ウインドウ | `kCGWindowIsOnscreen` | AX の `AXWindows` | ordered in | 属する Space |
|---|---|---|---|---|
| 画面に出ている | 真 | 有る | 1 | 有る |
| 閉じても残る（カレンダー・Claude・Spark） | 偽 | 無い | 0 | **有る** |
| 裏に回ったタブ（Fork・Finder）、ブラウザの隠しウインドウ | 偽 | 無い | 0 | 無い |

  属する Space では、閉じて残ったウインドウと別の Space のウインドウを見分けられない。ordered in で見分ける
- 共有しているウインドウを Mission Control で別のデスクトップへ動かしても、共有は続いた（同じ日。閉じて残ったウインドウとして扱われなかった）。元のデスクトップへ戻すと、板はそのまま映り続けた
- ★ **⌘W で閉じても、ウインドウを捨てずに残すアプリがある。** カレンダーと Claude のアプリは、閉じたウインドウが `OptionAll` の一覧に同じ ID のまま残り（画面には出ていない）、ストリームも止まらなかったので、板が固まった（2026-12-02。macOS 27.2.1）。AX の `AXWindows` には載らない。裏に回ったタブ（Fork・Finder）も同じ見え方で、最小化（AX に載る）や隠したアプリ（`isHidden`）とはこれで見分けられる

## 端末から開いたアプリは、最初に出たウインドウが共有される

端末から開いたアプリ（種別 15）は、共有できるウインドウが現れた時点でそれを共有する（→ [`../agent.md`](../agent.md)「画面共有」）。
起動直後にダイアログを出すアプリでは、本体のウインドウより先にダイアログが共有される。

- 2026-12-02（macOS 27.2.1。XREAL Aura の共有パネルから、起動していないミュージックを開いた）: 新機能の案内のダイアログが出て、それが板に映った。
  閉じると共有が終わり（閉じたウインドウとして扱う）、もう一度開くと本体のウインドウが映った
- Dock に固定しているアプリ（37 件）のうち、開き直してもウインドウを出さないものは、この Mac には無かった

## Mission Control の間、`kCGWindowBounds` は縮小表示の大きさになる

Mission Control を開いている間、`CGWindowListCopyWindowInfo` の `kCGWindowBounds` は、各ウインドウの縮小表示の位置と大きさを返す
（画面に出ているものとして）。共有しているウインドウの大きさの見張りがこれを追うと、映像を縮小表示の大きさで作り直してしまう。
AX の `AXSize` は本来の大きさのままなので、見張りは `AXSize` を使う（→ [`../agent.md`](../agent.md)「画面共有」の「大きさの変化」）。

- 2026-12-02（macOS 27.2.1。XREAL Aura の共有パネルから共有した Ardia のウインドウを、Mission Control で別のデスクトップへ動かした）:
  ほかのウインドウが 1800×1069 から 614×365 前後に、共有していたウインドウが 1920×1208 から 96×61 になった。
  映像が 96×60 で作り直され、端末のデコーダー（`c2.qti.avc.decoder`）が `configure` で `IllegalArgumentException` を投げ、
  繋ぎ直すたびに同じ hello が届いて切れるのを 5 秒おきに繰り返した。元のデスクトップへ戻すと直った
- ふだんの `AXSize` は `kCGWindowBounds` の大きさと一致した（同じ日。9 枚のウインドウで確かめた）

## 自己署名の証明書で署名すれば、許可は更新の後も残る

TCC（画面収録・アクセシビリティ）は、許可した時点の designated requirement（DR）で照合する。ad-hoc 署名の DR は
`cdhash H"…"` なので、ビルドが変わるたびに外れる。自己署名のコード署名証明書で署名すると DR が
`identifier "<バンドル ID>" and certificate leaf = H"<証明書のハッシュ>"` になり、同じ証明書で署名し直したビルドにも当てはまる。

- 2026-11-27（macOS 27.2.1。管理者ユーザー。`/usr/bin/openssl`（LibreSSL）で作った v3 の自己署名証明書。用途はコード署名だけ。
  `security import -T /usr/bin/codesign` でログインキーチェーンに入れ、信頼の設定はしていない）:
  - 確認用の `.app`（`LSUIElement`。`open` で起動）で比べた。許可したあと、中身を変えて同じ場所へ入れ替えると、ad-hoc では
    `CGPreflightScreenCaptureAccess()` も `AXIsProcessTrusted()` も false に戻った。自己署名では両方 true のままで、
    `SCShareableContent` も取れた。ad-hoc で外れたときも、システム設定の一覧ではオンに見えたままだった
  - ChatterAgent 本体（`signingIdentity` を `--config` で証明書の名前にした）でも、メニューの「アップデート…」で入れ替えて
    updater が再起動した後に、両方 true のままだった
  - 証明書を信頼済みにしなくても、`codesign --verify --deep --strict` も許可の照合も通った（`security find-identity` には
    `CSSMERR_TP_NOT_TRUSTED` と出る）。Tauri も証明書について警告を出さずに署名した
  - ad-hoc から自己署名へ切り替わる更新で、ダイアログは出なかった（ファイアウォールは →「macOS のファイアウォール」、
    「ローカルネットワーク」は →「更新で入れ替えた `.app` は…」）
  - Gatekeeper の止め方は ad-hoc と同じだった。同じ Mac の別ユーザーでブラウザから落とした zip を、
    「配った zip は Gatekeeper の「このまま開く」で開ける」と同じ4段で開けた。`spctl --assess` は `rejected` で、
    `origin=` に証明書の名前が出るだけ
- ★ **以前のビルドの行が一覧に残っていると、許可したように見えて効いていない。** 同じバンドル ID の古い行がオンのまま
  並んでいて、新しいビルドの照合は通らない（tccd のログに `Failed to match existing code requirement for subject … and service
  kTCCServiceAccessibility`）。`tccutil reset <サービス> <バンドル ID>` で消してから足し直したら通った
- ★ **アクセシビリティは求めても確認が出ない。** `AXIsProcessTrustedWithOptions` に prompt を付けても何も出なかった
  （`CGRequestScreenCaptureAccess()` は出た）。macOS 27 では、項目名が「デバイスの制御とデータへのアクセス」
  （英語は Device Control and Data Access）に変わっている。`x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility`
  でそのページが開く
- ★ **同梱の server（`externalBin`）の識別子は署名で変わる。** ad-hoc では `chatter-agent-<UUID の16進>`、
  証明書で署名すると `chatter-agent`
- ★ **codesign が秘密鍵を使うたびに、キーチェーンの確認が出る。** `-T /usr/bin/codesign` を付けて取り込んでも出た。
  「常に許可」を一度選べば以後は出ない（「許可」だと、1回の署名で何度も聞かれる）
- ★ **証明書を作り直すと、利用者の許可は全部外れる。** DR が証明書のハッシュを指すため。期限が切れて作り直すときも同じ

## 画面収録の許可は、開き直すまで反映されない

`CGPreflightScreenCaptureAccess()` は、システム設定でオンにしても、ChatterAgent を開き直すまで false を返し続ける。
`AXIsProcessTrusted()` は、システム設定から戻った時点で true に変わる。設定窓の注記はこの差に合わせている。

- 2026-11-29（macOS 27.2.1。自己署名の証明書で署名したワークツリーのビルドを、パスを指定した `open` で起動）:
  - 画面収録をオンにして「後で」を選び、設定窓に戻っても「未許可」のままだった。開き直したら「許可済み」になった
  - アクセシビリティは、オンにして設定窓に戻った時点で「許可済み」になった
  - `x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture` で画面収録のページが開いた
  - システム設定の「終了して再度開く」は、動いていたワークツリーのコピーではなく、同じバンドル ID の `/Applications` のコピーを開いた
    （→「`open -b` は動いている方に届くとは限らない」）。止める側は、終了の順序どおりに server まで止まり、何も残らなかった

## 端末から始めた共有では、macOS が確認のダイアログを出す — 取得は答えを待たない

端末から始めた共有は、ピッカーを通さず `SCShareableContent` のウインドウで取る。このとき macOS が、ピッカーを通さずに画面を取ることの確認を
Mac に出すことがある（`replayd` の `SCAlert userAcknowledgementAlertWithBundleID`）。**取得は答えを待たずに始まる**ので、Mac の前にいなくても
共有は止まらない。ダイアログは Mac の画面に残る。

対応はしていない。Mac の前にいなくても出ないようにするなら、画面共有アプリとしての扱いを Apple に申請する形になる（自己署名で配っている間はできない）。

- 2026-12-03（macOS 27.2.1。自己署名の証明書で署名したワークツリーのビルド。直前まで、同じ署名・同じバンドル ID の別のワークツリーのビルドを使っていた）:
  - 端末の一覧からウインドウを選ぶと確認が出た。ストリームは答えの約 4 秒前に始まり、端末に映った
  - 同じ起動の間の、その後の端末からの共有では出なかった（`replayd` は `requirePrivacyHint` だけ）
- ★ **未確認:** どのくらいの間隔で出し直すか。ビルドし直し（cdhash の変化）や、ビルドの置き場所の変化で出るか

## 取得は中身が変わったときにしか映像を出さない — 大きさを替えた後は静止画で補う

`SCStream` は、取っている範囲の中身が変わったときにしかフレームを出さない。`updateConfiguration` で大きさを替えても、それだけでは新しいフレームは来ない。
ウインドウの大きさは設定を替える前に変わるので、そのときのフレームは前の大きさで届き、エンコーダーの大きさと合わずに捨てられる。中身の止まった窓では、その後に新しい大きさのフレームが来ず、端末の板が空のままになる。
ChatterAgent は、設定を替えた後に `SCScreenshotManager` で同じフィルターと設定の静止画を撮って補っている（→ [`../agent.md`](../agent.md)「画面共有」の「大きさの変化」）。切り抜きの共有で、窓が見えない間のフレームを捨てていた後（最小化されていた窓を戻して始めたときなど）も、同じ理由で静止画を撮る（「画面から消えたとき」）。

- 2026-12-15（macOS 27.2.1。XREAL Aura から、Orca・Slack・Ardia の 3 枚の共有を「前回の共有を再開」で戻した。窓は共有をやめると元の大きさに戻り、再開すると端末が決めた大きさへ変わる）:
  - 中身が動き続ける Orca は毎回映り、Slack と Ardia は映らないことが多かった。何かを動かすと映った
  - Mac のログでは、大きさを替えた後に届いた最初のフレームが前の大きさ（例: 1808×1264 → 1776×1280 の後に 1808×1264）で、エンコードされたログが続かなかった
  - 前の大きさのフレームを縮めて送ると板は埋まったが、Ardia の板の右と下に黒い部分が残り、Exposé で画面が動くまで戻らなかった
  - 静止画で補うと、3 回とも Slack と Ardia が映り、始めてから 0.2〜0.3 秒で最初の映像を送れた

## メニュー・変換候補・`<select>` の候補は別のウインドウ

メニュー・ポップアップ・`<select>` の候補・入力メソッドの変換候補は、共有している窓とは別のウインドウで、持ち主もアプリ自身とは限らない。
ウインドウ単独のフィルターには映らないので、ディスプレイから窓を切り抜いて取っている（→ [`../agent.md`](../agent.md)「画面共有」の「ウインドウの切り抜き」）。

- 2026-12-15（macOS 27.2.1。`CGWindowListCopyWindowInfo` を 0.25 秒ごとに引き、出入りしたウインドウを見た）:

| 出したもの | 持ち主 | layer |
|---|---|---|
| 通常のウインドウ | アプリ | 0 |
| ことえりの変換候補 | 入力しているアプリ | 20 |
| Meltype の変換候補 | Meltype（`~/Library/Input Methods/`。入力ソースと同じバンドル ID） | 20 |
| Mozc（OSS 版）の変換候補 | `MozcRenderer`（`/Library/Input Methods/Mozc.app/Contents/Resources/`。`org.mozc.inputmethod.Japanese.Renderer`） | 99・101・104 |
| 右クリックメニュー・`<select>` の候補（Ardia） | アプリ | 101 |
| `<select>` の候補（Safari） | アプリ | 101 |
| Raycast のパネル | Raycast | 8 |
| ポップアップボタンの候補（システム設定） | ページを受け持つ拡張（`/System/Library/ExtensionKit/Extensions/*.appex`） | 101 |

  - Mozc の Renderer は、最初の変換で起動した。窓は複数出る（候補の一覧のほか、枠とモードの表示らしい小さい窓）
  - 入力メソッドのプロセス（Meltype・`MozcRenderer`）は `SCShareableContent.applications` に載り、窓も引けた
  - Raycast のパネルが出ても、`NSWorkspace.frontmostApplication` は変わらなかった
  - システム設定の候補の持ち主は、本体ではなくページごとの拡張だった（2026-12-22、macOS 27.2。ディスプレイ・サウンド・キーボード・外観で確かめた）。
    拡張は親プロセスも responsible プロセスも本体を指さないので、そこからは辿れない。表示中のページの拡張だけが、本体のウインドウとぴったり同じ矩形の
    ウインドウを持っていた（本体が最前面でない間は、画面に出ていない扱いになる）。前に開いたページの拡張のウインドウは残るが、位置がずれる。
    この拡張をフィルターに足すと候補が映り、足さないと映らなかった
  - Google 日本語入力も、候補を描くのは別のプロセス（`GoogleJapaneseInput.app/Contents/Resources/GoogleJapaneseInputRenderer.app`、`com.google.inputmethod.Japanese.Renderer`）。この Mac では Converter と Renderer が BTM に起動を拒まれ（`error 0xa1 - Service cannot be launched because of BTM policy`）、変換候補は確かめていない
- 切り抜きに変えた前後の CPU（2026-12-15。macOS 27.2.1。同じ証明書で署名した、この変更の前と後のビルド。Orca・Slack・Ardia の 3 枚を共有し、Mac と端末を触らずに `top` を 5 秒おきに 12 回。前後を続けて測った）:

| | ウインドウ単独のフィルター | 切り抜き |
|---|---|---|
| ChatterAgent | 6.4% | 4.5% |
| WindowServer | 16.7% | 9.4% |
| replayd | 1.9% | 1.6% |

  各 1 回の比較で、増えていないことの確認に留まる。減った理由は確かめていない。切り抜きのビルドで、共有している窓の中をスクロールしている間は、ChatterAgent が 11〜17%、WindowServer が 33〜53% まで上がった

## どの窓にも付かずに出るパネルは、キーのフォーカスで見分ける

Raycast や Spotlight のようにホットキーで出るパネルは、最前面のアプリを変えずにキー入力を受ける。AX のシステム全体のフォーカス
（`AXFocusedApplication` → `AXFocusedWindow`）はパネルを指すので、「フォーカスのアプリが最前面でない」ことで見分けられる。
通知・音量の表示・Mission Control・⌘Tab・変換候補はフォーカスを動かさないので、この条件に掛からない。
窓の一覧だけで見ると、通知のバナー（画面全体の大きさの layer 23）や Mission Control の窓まで拾ってしまう。
一時的な板にするかの判定はこの形にしている（→ [`../agent.md`](../agent.md)「画面共有」）。

- 2026-12-16（macOS 27.2.1。`CGWindowListCopyWindowInfo`、AX のシステム全体のフォーカス（窓は `_AXUIElementGetWindow` で ID に直した）、
  `NSWorkspace.frontmostApplication` を 0.25 秒ごとに引き、手で出し入れした）:

| 出したもの | 窓の持ち主 | layer | AX のフォーカス | 最前面のアプリ |
|---|---|---|---|---|
| Raycast のパネル | Raycast | 8 | パネル（subrole `AXSystemDialog`） | 変わらない |
| Spotlight | Siri（`com.apple.campo`） | 23 | パネル（subrole `AXSystemDialog`） | 変わらない |
| メニューバーの常駐アプリのポップオーバー（Spark） | アプリ | 3 | パネル（subrole `AXStandardWindow`） | 変わらない |
| 絵文字と記号（⌃⌘Space） | `com.apple.CharacterPaletteIM` | 20 | 中をクリックするまで動かない | 変わらない |
| 変換候補（Meltype） | Meltype | 20・24 | 動かない（パネルに残る） | 変わらない |
| 通知のバナー | 通知センター | 23（画面全体の大きさ） | 動かない | 変わらない |
| 音量の表示 | `MenuBarAgent` | 101 | 動かない | 変わらない |
| Mission Control | `WindowManager`・壁紙 | 14・17・19 | 動かない | 変わらない |
| ⌘Tab | Dock（画面全体の大きさ）・DockDoor | 20・25 | 動かない | 離すと変わる |

  - Spotlight の窓は、出た直後の 0.25〜0.5 秒はディスプレイ全体の大きさ（3840×2130）で、その後 520×137 に縮んだ。閉じるときは、フォーカスが戻ってから alpha 0 のままディスプレイ全体の大きさに戻り、約 0.8 秒後に画面から消えた
  - Raycast は、Esc でもほかの窓のクリックでも、フォーカスが戻るのと同じ 0.25 秒のうちに alpha 0 で画面から消えた。窓の ID は開き直しても同じだった。3 回出したうちの 1 回は、出た直後の 1 回の読み取りでフォーカスのアプリが引けなかった（nil）
  - ほかの窓のクリックで閉じたときは、最前面のアプリがクリックした窓のアプリに替わった
  - 絵文字と記号は Esc では閉じなかった
- 2026-12-16（同じ Mac。XREAL Aura から、共有しているウインドウの板の手前に出した一時的な板を操作した）:
  - Spotlight の窓は、出ている間にも一瞬ディスプレイ全体の大きさに戻ることがあった。そのたびに映像の大きさが 512×496 と 2032×1120 を行き来し、板がちらついた
  - 一時的な板からポインタが外れてほかの板を指すと、Raycast のパネルが閉じた。ChatterAgent が、指した板のウインドウを前面に出したため（「離れた後の最初のポインタ」の前面化）
  - 最前面のアプリ（Orca）の窓の板を押したとき、その窓を前面化し直しても（`AXRaise` と `activateWithOptions`）Raycast のパネルは閉じなかった。最前面のアプリが替わらないため。ほかのアプリの窓を前面に出すか、パネルの外の窓をクリックすると閉じる
- 2026-12-22（macOS 27.2。内蔵の Retina と等倍の外部 4K。4K に出たパネルを、AX の `AXPosition` で内蔵へ移してから映した）:
  - Raycast は移しても閉じず、キーでもポインタでも操作できた。映像は 736×464 から 1488×944 になり、文字がくっきりした
  - Raycast は、移した先の位置をその画面での位置として覚えた（`com.raycast.macos` の `raycast_window_screenPositions_main`）。次に内蔵へ直接出たときも、そこに出る
  - Spotlight は移した後、1 秒ほどで倍率 1 の大きさ（1040×272 → 512×128）に変わった。自分で 4K へ戻ったと見ている。映像の作り直しが 1 回増え、細かさは変わらない
- 端末から選んだウインドウの共有は、`SCShareableContent` の取得から取得の開始まで、多くは 60〜170 ms だった（ChatterAgent のログ。2026-12-15〜16、同じ Mac で 18 回。1 回だけ 862 ms）

## ローカルで作った証明書は v3 にする

macOS の `openssl req -x509`（LibreSSL）は、拡張を指定しないと X.509 **v1** を作る。rustls の検証は v1 を
`UnsupportedCertVersion` で拒否する。動作確認に使う自作の証明書は `x509_extensions` で v3 にすること。
Android Keystore の証明書はそのまま通る。

## プロセスタップは、何かが鳴り出すまで何も返さない

Mac 全体の音を取るタップ（→ [`../agent.md`](../agent.md)「画面共有」の「音」）は、集約デバイスを作って IOProc を
始めた時点では、バッファを 1 つも返さない。どこかのプロセスが音を出し始めてから届き始める。coreaudiod のログでは、
`Starting tap after waiting for writers` の後に IO が始まる。設定を切り替えてタップを作り直すと、そのたびにまた待つ。
**「届かない＝取れていない」と決めつけないこと。** Mac で音を鳴らしてから確かめる。

- 2026-11-29（macOS 27.2.1。MacBook Pro（Apple M1 Max）の内蔵スピーカー。自己署名の証明書で署名したワークツリーのビルド。
  端末は XREAL Aura、同じ LAN の Wi-Fi）:
  - 端末が繋がって集約デバイスが有効になってから、Mac で音を鳴らすまでの約 3 分、何も届かなかった
  - システムオーディオ録音の許可は、coreaudiod が ChatterAgent の代わりに tccd へ問い合わせる
    （`function="TCCAccessRequest"`、`service="kTCCServiceAudioCapture"`、`target_token` が ChatterAgent の pid）。
    許可済みなら `AUTHREQ_RESULT` が `authValue=2`
  - 「端末だけで鳴らす」「両方で鳴らす」「送らない」の切り替え、共有を止めたときの戻り、設定窓の許可の表示と
    `Privacy_AudioCapture` のページはすべて期待どおりだった。端末で聞こえる遅れは気にならなかった
- `AudioConverter` の AAC-LC（128kbps）は VariableConstrained を受け付ける。単体テストの入力では、無音のパケットが
  6 バイト、440Hz の正弦波が 98 バイトだった

## プロセスタップの音は、Mac の音量とミュートより手前で取られる

Mac の音量を変えても、ミュートしても、タップで取れる音は変わらない。「端末だけで鳴らす」のタップのミュート
（`MutedWhenTapped`）も、出力機器のミュートの値を立てない。ChatterAgent はこれを使って、Mac をミュートしたまま端末で
聞けるようにしている（→ [`../agent.md`](../agent.md)「画面共有」の「音」）。端末でメニューを開くなどして接続が切れると
タップが外れて Mac から鳴るので、Mac の音量とミュートを端末にも効かせると、それを Mac のミュートで防げなくなる。

- 2026-11-29（macOS 27.2.1。上の節と同じ Mac・端末）: Mac の音量を変えてもミュートしても、端末で鳴る大きさは変わらなかった。
  「端末だけで鳴らす」で共有している間も、`get volume settings` は `output muted:false` だった

## 集約デバイスに出力機器を入れると、その機器の入力が混ざる

タップを読む集約デバイスに出力機器をサブデバイスとして入れると、その機器が入力も持っているときは、集約デバイスの入力に
その機器の入力が先に並び、タップは最後に来る。IO を始めれば、その入力も開く（マイク付きの機器ならマイクを開く）。
ChatterAgent は出力機器を入れず、タップだけで集約デバイスを作る。

- 2026-11-29（macOS 27.2.1。IO は始めず、集約デバイスの `kAudioDevicePropertyStreamConfiguration`（入力）を読んだ）:

| サブデバイス | 集約デバイスの入力 |
|---|---|
| 入出力を 2ch ずつ持つ仮想デバイス（AgoraALD） | `[2, 2]` |
| 内蔵スピーカー（出力だけ） | `[2]` |
| なし（タップだけ） | `[2]`。公称のサンプルレートは 48kHz |

- 2026-11-29（同じ Mac と XREAL Aura）: タップだけの集約デバイスで IO を始めても端末で鳴り、「端末だけで鳴らす」で Mac は黙った。
  既定の出力を AgoraALD にしても端末で鳴った

## 入力を使っているプロセスは、Core Audio のプロセスオブジェクトで分かる

端末のマイクを求めるかどうかは、「ChatterAgent 以外のプロセスが BlackHole を入力に使っているか」で決める
（`kAudioHardwarePropertyProcessObjectList` と、入力スコープの `kAudioProcessPropertyDevices`）。

- ★ **ChatterAgent 自身も入力を動かしているように見える。** タップを読む集約デバイスの IO で
  `kAudioProcessPropertyIsRunningInput` が 1 になる。集約デバイスは非公開なので、入力の機器の一覧には出ない（空）。
  自分の pid を数えないこと
- **自分のプロセスオブジェクトは、最初の Core Audio の呼び出しから引ける。** 何も鳴らしていない新しいプロセスでも、
  `kAudioHardwarePropertyTranslatePIDToProcessObject` で自分の pid を引けた。タップから自分を除けるのはこのため
- **ブラウザや Electron のアプリは、補助プロセスがマイクを開く。** `responsibility_get_pid_responsible_for_pid`
  （非公開。`dlsym` で引く）で、補助プロセスから利用者に見えるアプリの pid へ寄せられる（Slack・Obsidian・Claude の
  `Helper (Renderer)` で、本体の pid が返った）
- **BlackHole は入れた後に再起動が要る。** `brew install blackhole-2ch` は最後に `You must reboot` と出す
- 2026-11-29（macOS 27.2.1、BlackHole 2ch、XREAL Aura）: QuickTime Player の「新規オーディオ収録」でマイクを
  BlackHole 2ch にすると、QuickTime のプロセスが BlackHole を入力に使っているものとして見え、端末へ `on` が届いた。
  窓を閉じると `off` になり、端末の録音が止まった。録音中に設定を外して AUHAL を止めると、BlackHole の入力は
  無音（−inf dBFS）になり、直前の音は繰り返されなかった

## アクセシビリティの許可は置き場所が違っても効き、「ローカルネットワーク」は効かない

自己署名の証明書で署名したビルドを初めての場所から起動すると、アクセシビリティ（TCC）は DR で照合されるので効き、
「ローカルネットワーク」はパスで引かれるので効かない（→「「ローカルネットワーク」の許可は署名の識別子とパスで引かれる」）。

- 2026-11-30（macOS 27.2.1。証明書 `ChatterAgent` で署名したワークツリーのビルドを、パスを指定した `open` で起動）:
  - 設定窓の「デバイスの制御とデータへのアクセス」は「許可済み」で、端末からの操作（`CGEventPost`）がそのまま入った
  - mDNS の広告はループバックにしか出ず（`dns-sd -B` の `if` が `1` だけ）、XR のマスコットは server を見つけられなかった。
    nehelper は `Caching 0 UUID(s) for tech.sukima.chatter-agent` を出していた
  - 端末の `connection.serverUrl` に Mac の IP を書くと、mDNS を通らずに繋がり、画面共有と操作も確かめられた

## `CGPreflightPostEventAccess()` はシステム設定の切り替えを拾わない

操作を入れてよいかは `AXIsProcessTrusted()` で判定する。設定窓の表示と同じ関数で、システム設定の切り替えがその場で反映される。

- 2026-11-30（macOS 27.2.1。上と同じビルド。共有中に XR から操作できていた状態で、システム設定の
  「デバイスの制御とデータへのアクセス」の ChatterAgent のスイッチを切った）:
  - 設定窓は「未許可」に変わった（`AXIsProcessTrusted()` は false）
  - 判定に `CGPreflightPostEventAccess()` を使っていたビルドは、許可が無いときに書く行をログに出さず、`CGEventPost` を
    呼び続けた。入れたイベントは OS が捨て、Mac は動かなかった（同じプロセスの中では、最初の結果を持ち続けているように見える）
  - スイッチを入れ直すと、再起動せずに操作が効くようになった

## `CGEventCreateKeyboardEvent` が作った時点で付けるフラグ

`CGEvent::set_flags` で置き換えず、足す。ただし ⇧⌃⌥⌘ と左右のビットは外し、fn と NumericPad は本来持つキーにだけ残す（→「作った時点の修飾を残すと、離した修飾が押されたまま残る」）。

- 2026-12-01（macOS 27.2。`CGEventCreateKeyboardEvent(NULL, vk, down)` で作り、投げずに type と flags を読んだ）:

| キー | 作った時点の type / flags |
|---|---|
| A | KeyDown / `0x20000000` |
| ← ↑（0x7B, 0x7E） | KeyDown / `0x20a00000`（SecondaryFn + NumericPad） |
| Home・Fwd Delete・F1 | KeyDown / `0x20800000`（SecondaryFn） |
| テンキー 8・Enter | KeyDown / `0x20200000`（NumericPad） |
| 左⇧ 押下 / 解放 | FlagsChanged / `0x20020002` / `0x20000000`（Shift + 左のビット 0x2） |
| 右⇧ 押下 | FlagsChanged / `0x20020004` |
| 左⌘ 押下 | FlagsChanged / `0x20100008` |
| 右⌥ 押下 | FlagsChanged / `0x20080040` |
| Caps Lock 押下 / 解放 | FlagsChanged / `0x20010000`（AlphaShift） / `0x20000000` |

- ★ 置き換えると、矢印・Home/End・F キーの SecondaryFn / NumericPad、修飾キー自身の左右のビット、Caps Lock の押下の AlphaShift が消える
- 修飾キーは作った時点で FlagsChanged なので、`set_type` は要らない
- 左右のビット: 左⌃ `0x1`・左⇧ `0x2`・右⇧ `0x4`・左⌘ `0x8`・右⌘ `0x10`・左⌥ `0x20`・右⌥ `0x40`・右⌃ `0x2000`。
  修飾を押したままの文字キーやクリックにも付けると、左右の ⌥ を別々に扱うアプリ（ターミナルの片側の ⌥ だけをメタにする設定など）でも実キーと同じになる
- ★ **fn を持つキーを投げると、その後に作ったキーが fn を引き継ぐ。** 矢印・Home/End・Fwd Delete・F キーのように、
  作った時点で SecondaryFn を持つキーを `HIDEventTap` へ投げると、ホストの状態に fn が残り、その後 `CGEventCreateKeyboardEvent(NULL, …)` で
  作った文字キーにも SecondaryFn が付く。そのまま投げると 🌐 のショートカットになる（🌐E で絵文字と記号、🌐D で音声入力）。
  ChatterAgent は、fn と NumericPad を本来持つキーの表を持ち、それ以外のキーとマウスからは外している（→ [`../agent.md`](../agent.md)「画面共有」の「修飾」）
  - 2026-12-02（macOS 27.2.1。XREAL Aura に Clevetura（CLVX S）を繋いで操作。端末の `getevent` とホストのログを突き合わせた）:
    キーボードから届いたのは `KEY_DELETE` の押下・解放の後に `KEY_D` だけで、fn キーも矢印も無かった。外す前のビルドでは、文字キーで
    絵文字と記号・音声入力がときどき開いた。外すビルドでは、この `KEY_D` で外したログ（`vk=0x02`）が出て、どちらも開かなくなった

## 作った時点の修飾を残すと、離した修飾が押されたまま残る

作った時点のフラグは、ホストの今の修飾も引き継ぐ。投げたイベントのフラグがホストの状態になるので、残して投げるとホストの修飾を投げ直すことになり、
一度紛れ込んだ修飾は、そのキーを押して離すまで以後のイベントが引き継ぎ続ける。だから作った時点の ⇧⌃⌥⌘ と左右のビットは外し、
修飾は押されているキーだけで決める（キー・マウス・スクロールとも）。

- 2026-12-14（macOS 27.2.1。XREAL Aura に繋いだ物理キーボードで、共有した板を操作した。#324 で仕込んだ修飾キーのログ）:
  - 修飾キーの押下と解放はすべて対で Mac に届き、解放はどれも `held=true` だった（XR から Mac までの経路では落ちていない）
  - ⌘ と ⇧ を押し、同じ秒のうちに両方を離した 3 秒後のクリックで、`CGEventSourceFlagsState(CombinedSessionState)` が `0x20300108`
    （⌘ + 左⌘ `0x8` + NumericPad）、受け取ったキーから作った修飾が `0x0` だった。⇧ は消えて ⌘ だけが残り、
    押している間に投げた矢印キーの NumericPad も残っていた
  - 「Control」と打つ途中で ⇧ が残り、大文字が続いた。⇧ をもう一度押して離すと戻った
- 紛れ込む入口は、ホストがまだ反映していない解放の直後に次のイベントを作ったとき（解放の前の修飾を引き継ぐ）と推定している。
  上の ⌘ は、直後に離した ⇧ の解放に乗って戻った形と数字が合う。投げてから状態に反映されるまでの間は測っていない
- NumericPad も同じく引き継がれ、上の ⌘ と一緒に残っていた。修飾を厳密に比べるアプリ（`intersection(.deviceIndependentFlagsMask) == .command` など。
  この範囲は `.numericPad` を含む）では ⌘ のショートカットが一致しなくなるので、fn と同じく本来持つキー（矢印・テンキー）にだけ残す。
  一致しなくなるアプリは実機で確かめていない。上の表で測ったのは ← ↑・テンキー 8・Enter で、→ ↓ とほかのテンキーは同じ扱いにした

## `activateWithOptions` は依頼して戻るだけ

キーは HID タップに入るので、投げた時点の前面のアプリに届く（マウスは座標の下の窓に届くので影響しない）。
だから前面化を依頼したときだけ、そのアプリが `isActive` になるまで短く待ってから投げる（上限つき）。
待たないと、ウインドウの共有で別のアプリが前面にあるときの最初の 1 打鍵が、そのアプリに入りうる。

## キーは差分なので、受け付けない間の解放を捨てると押されたまま残る

マウスはボタンの状態を毎回まるごと送るので、次のポインタで戻る。キーは押下と解放の差分で、戻る機会が無い。
ロック中・未許可の間に届いた解放を捨てると、修飾キーなら以降のクリックやキーに修飾が付き続ける。
だから解放はゲートに依らず通し、止めるのは押下だけにする（解放は文字も操作も生まない。未許可の間は OS が捨てるだけ）。

## Android は修飾キー単独の押しっぱなしにもリピートを作る

記録は [`mascot-android-xr.md`](./mascot-android-xr.md)「Mac にキーボードを届ける」。Mac に直接繋いだキーボードは修飾をリピートしないので、
Mac 側で捨てる。入れると、同じ FlagsChanged がリピートの間隔で入り続け、修飾の押下を数える機能（⌃ を 2 回押す、など）が
押しっぱなしを連打と取り違えうる（実機では踏んでいない）。

## `if let` の条件で取った鍵は、本体の終わりまで握られる

`if let Some(x) = lock(&m).as_ref().map(…) { … }` の `lock(&m)` が返す `MutexGuard` は一時値で、`if let` の本体を抜けるまで解放されない（Rust 2021）。
本体で同じ鍵を取る関数を呼ぶと、そのスレッドが自分を待って止まる（`std::sync::Mutex` は再入できない）。値をいったん `let` で受けてから呼ぶ。`match` の腕も同じ。

- 2026-12-03（#295）: 視聴者が切れたときにウインドウを元の大きさへ戻し、`if let` の本体で映像の大きさを合わせ直したら、共有の記録の鍵を取り直しにいって止まった。
  以後の接続は承認の合図を送る手前で止まり（端末は承認待ちのまま）、メニューの終了も `RunEvent::Exit` の後始末で固まった。`sample` で、`restore_current` から呼んだ `resized` が `__psynch_mutexwait` で止まっているのが見えた

## 文字の細かさは、ウインドウが置かれた画面の倍率で決まる

同じブラウザのウインドウ（約 1097×680 ポイント）を XR の板へ映し、置く画面だけを替えて比べた
（2026-12-21、MacBook Pro M1 Max、XREAL Aura）。

| 置いた画面 | 映像の大きさ | 1 ポイントあたりの画素 |
|---|---|---|
| 外部の 4K 等倍 | 1088×672 | 0.99 |
| 内蔵の Retina（2 倍） | 1920×1184 | 1.74 |

内蔵側は全体的に文字がシャープだった。等倍の画面で描いたものは、映像を大きくしても引き伸ばしにしかならない。
だから共有の間は、頼まれた大きさが収まる画面のうち倍率の最も高いものへウインドウを移している（→ [`../agent.md`](../agent.md)「画面共有」）。

## 映しているディスプレイを外すと、そこから切り抜いている共有は終わる

外部ディスプレイを抜くと、macOS がそのディスプレイを取っているストリームを止める。ウインドウは残ったディスプレイへ移って開いたままだが、
共有は「利用者が止めた」のと同じ扱いで終わり、ログにも通知にも出ない。もう一度共有すれば映る。
残ったディスプレイから切り抜いている共有は続く（2026-12-22、macOS 27.2）。

## 広いウインドウの映像は、1 ポイントあたり 1 画素を残す

板の広さは大きさ（ポイント）に比例するので、同じ距離から見て要る細かさは、1 ポイントあたりの画素で決まり、ウインドウの広さに依らない。
広い板は一部だけが視界に入るので、板全体の画素数を端末の画面の画素数に合わせても意味が無い。
全体の画素数だけで抑えると、3200×1800 ポイントのウインドウは 2016×1136（1 ポイントあたり 0.63 画素）まで縮む（計算値）。

XREAL Aura では 3200×2048 の映像がそのまま映り、文字も読めた。この大きさで動画を流すと少しつかえた
（ウインドウを 3 枚共有した状態。家の Wi-Fi、Tailscale の直接接続、2026-12-22）。

`MAX_PIXELS` を超えて画素を増やしても効きが小さかったという比較（→ [`mascot-android-xr.md`](./mascot-android-xr.md)「解像度は、板までの距離で変えない。」）は、
1280×860 ポイントのウインドウで 1 ポイントあたり 1.2〜2.0 画素を比べたもので、1 を下回る側は含まない。

Mac の H.264 のエンコーダーは、一辺が 4096 を超えるとハードウェアから外れた（`UsingHardwareAcceleratedVideoEncoder` が引けない。エラーにはならない）:

| 大きさ | ハードウェア | level |
|---|---|---|
| 1920×1200 | ○ | 5.0 |
| 3200×2128・4096×1664・1632×4096 | ○ | 5.1 |
| 4112×1648・5120×1328・1600×4240 | × | 5.1 |

（本番と同じ設定（`RealTime`、並べ替えなし、Main の AutoLevel）で、中身の無い画を 10 枚ずつ符号化した。M1 Max、macOS 27.2、2026-12-22）

## ChatterAgent が落ちたら、大きさを変えたウインドウは戻らない

端末が決めた大きさに変える前の位置と大きさは、ChatterAgent のプロセスの中にしか持っていない（→ [`../agent.md`](../agent.md)「画面共有」）。
メニューの終了と更新の再起動は `RunEvent::Exit` で戻すが、SIGTERM・強制終了・クラッシュでは戻らない。利用者が Mac で直す。

## 画面の外の座標を渡すと、端にほとんど隠れて置かれる

`AXPosition` にどのディスプレイにも無い座標を渡すと、エラーにはならず、macOS がウインドウを画面の端へ寄せる。
横へ外れた座標では、端に 40 ポイント残るだけだった。だから、元のディスプレイが外されていたら位置は戻さない。

2026-12-22（macOS 27.2。420×292 ポイントの AppKit のウインドウ。内蔵 1800×1169 の上に 4K（x は -1041〜2799）を並べた配置）:

| 渡した位置 | 置かれた位置 |
|---|---|
| (6000, 300) | (1760, 300)（内蔵の右端に 40 ポイント） |
| (-6000, 300) | (-380, 300)（内蔵の左端に 40 ポイント） |
| (879, -6000) | (879, -2130)（4K の上端） |
| (300, 6000) | (300, 1073)（内蔵の下端） |

## ホストの画面はガンマで黒くする — 取得する画像は変わらず、落ちても OS が戻す

端末の接続中にホストの画面を暗くする（→ [`../agent.md`](../agent.md)「画面共有」）のは、`CGSetDisplayTransferByFormula` で出力の段だけを黒くする。

- **黒いウインドウで覆う形にしない。** 覆われたウインドウは隠れている扱いになり、ブラウザなどは描画を止めるので、端末の映像が固まる。`NSWindow.sharingType = .none` は macOS 15 以降の ScreenCaptureKit では効かないという報告もあり、覆いそのものが映りうる
- **輝度を下げる形にしない。** 公開 API が無く、外部ディスプレイに効かない

2026-12-08（MacBook Pro M1 Max・内蔵の Liquid Retina XDR と外部の LG HDR 4K・macOS 27.2.1。検証用の小さなプログラムで当てた）:

- 両方のディスプレイが真っ黒になり、カーソルも見えなくなった
- 暗い間に `screencapture` で撮った画像は、両方とも普段どおり
- メインスレッドの外から当てても効いた（`CGError` は 0、`CGGetDisplayTransferByTable` で読み戻すと最大値が 0）
- ★ 当てたプロセスを `kill -9` すると、直後の読み戻しで元に戻っていて、目で見ても落ちた瞬間に戻った。**ChatterAgent が落ちても黒いまま残らない**ので、戻すための仕組みは置いていない

同日、XREAL Aura から繋いだまま Aura でホームを開くと、数秒でホストの画面が戻った。マスコットはフォーカスを失うと画面の接続を閉じる（`XrScreenLink.OnApplicationFocus`）ので、ホスト側には「端末が切れた」として届く。Aura を頭から外したときも、10 秒ほどで戻った。外すとマスコットがフォーカスを失って接続を閉じ、ホストは読み取りの `Connection reset by peer` で気づいた（OS の再送の打ち切りは待たない）。ホストの側に暗いのを解く手段を置かないのは、Mac の前に戻る前に端末を外せば戻るため。

分かっている制限:

- **画面を取得して送るディスプレイは暗くならない見込み。** DisplayLink のドックなどは、仮想ディスプレイの中身を画面収録で取って送る。取得する画像はガンマの影響を受けないので、そのモニターは普段どおり映る（手元に無く、確かめていない）
- **戻すと、他のアプリのガンマ調整も消える。** `CGDisplayRestoreColorSyncSettings()` は全ディスプレイを ColorSync の値へ戻すので、f.lux や、Lunar・BetterDisplay のソフトウェア減光などの調整は、そのアプリが掛け直すまで外れる。暗くする前の表を取って戻す形にすれば避けられるが、暗い間の抜き差しを扱う必要がある

★ macOS 26.3.1 / 26.4 の M5 世代の MacBook では、この API が効かない・プロセスが終わっても戻らないことがあるという報告がある（Apple Developer Forums の thread 819331。手元では確かめられていない）。

## 映像のカーソルは `updateConfiguration` で共有ごとに切り替えられる

ScreenCaptureKit のカーソルは `SCStreamConfiguration.showsCursor` で決まり、ストリームごとに持つ。重なった窓を別々の板に映すと、
カーソルがある窓の範囲に入っていれば、手前に別の窓があってもその窓の板にも映る。動いているストリームの `updateConfiguration` で
`showsCursor` だけを替えると、XR が操作した板にだけ映るようになった（XREAL Aura、重なった窓を複数共有、2026-12-11）。

★ `updateConfiguration` には設定を丸ごと渡す。大きさの変更でも設定を作り直すので、カーソルの値はストリームの側に持ち、
開始・大きさの変更・カーソルの切り替えのどれでも同じ値から作る。そうしないと、ウインドウの大きさが変わるたびに全部の板へ戻る。

## 取得の間隔を 1 秒まで空けても、最後の変化は届く

`SCStreamConfiguration.minimumFrameInterval` を 1 秒にして、その間に何度も中身を変えると、最後に変わった中身が次の 1 枚で届いた
（ディスプレイからの切り抜きで、0.05〜0.15 秒おきに色を替えて止めると、約 0.6 秒後の 1 枚が最後の色だった。M1 Max、macOS 27.2.1、2026-12-21）。
間引いている間に中身が止まっても、板に古い画は残らない。フレームレートを戻すときに静止画を撮り直す必要もない
（段を上げたときに最後の 1 枚を送り直すのは、低いレートで送った画を見られる質に戻すため → 次の節）。

## 段を上げたときの送り直しは、キーフレームにしなくてよい

見え方の段を上げたとき、間引いている間に送った最後の 1 枚を、上げたレートでエンコードし直す。中身の止まったウインドウからは次の映像が来ないので、
これをしないと粗い画のまま残る。キーフレームを強いても普通のフレームで送っても質はほぼ同じで、普通のフレームの方が量は約 1/7 で済む。

| 送り直し方 | `hidden` で送った画（47.8 dB）から | `edge` で送った画（41.2 dB）から |
|---|---|---|
| `full` に上げてキーフレーム | 55.1 dB（1153 KB） | 47.0 dB（767 KB） |
| `full` に上げて普通のフレーム | 54.1 dB（156 KB） | 47.4 dB（152 KB） |
| 段を上げずにキーフレーム | 49.3 dB（877 KB） | 45.3 dB（669 KB） |

（1840×1232 の合成した文字の画面。本番と同じエンコーダー設定（`RealTime`、Main、キーフレーム間隔 10 秒）で 30fps で動かしてから段を下げ、
下げたまま動かしたあと別の画に替えて止め、その 1 枚を送り直して元の画との PSNR を測った。M1 Max、macOS 27.2.1、2026-12-22）

★ 1 枚あたりの予算（平均ビットレート ÷ フレームレート）では質を予測できない。`edge`（15fps）と `full`（30fps）は 1 枚あたりが同じだが、
上げて送り直すと 6 dB 上がる。エンコーダーの割り当てはそれまでの経過に引きずられる。効き目は段を上げたことから来ていて、
最後の変化から送り直すまでの間隔（0.1〜10 秒）には依らない。

## エンコーダーは `RealTime` のまま使う — 溜まる遅れより、画質とビットレートを取る

何本もの映像を同時に動かし続けると、一部のエンコーダーだけ出力が 100 ミリ秒単位で遅れたままになる。出だしに溜まった分が消えない。
直す設定を順に試したが、画面の文字を読むための映像では、どれも失うものの方が大きかった。遅れは、見えていない板を間引いて同時に動く本数を減らすことで抑える。

| 方式 | 遅れ（p50） | ビットレート | 文字の画質 |
|---|---|---|---|
| `RealTime = true`（採用） | 2176×1440 を 4 本で、半分の本数が 109〜162ms、残りは 11〜21ms | ほぼ目標どおり。途中で変えても追う | スクロール中 50dB 前後 |
| `RealTime = false` | どれも 7〜20ms | 1fps から 30fps へ戻すと、目標 10Mbps に対して最初の 1 秒が 55Mbps。間を空けて動き出しても 2 倍を超える | スクロール中 60dB 前後 |
| 同上 + `DataRateLimits` | 380〜400ms | 目標に近づくが、戻した直後は 2 倍 | – |
| 同上 + 時刻をコマ数で進める | – | ほぼ目標どおり | ページを続けてめくると 22〜28dB まで落ち、次が来ないので潰れたまま残る |
| 低遅延レート制御（`EnableLowLatencyRateControl`） | 13〜18ms | 目標どおり。戻した直後も超えない | 上と同じく 22〜29dB まで落ち、コマも捨てる（捨てた後に次が来ないと古い画が残る） |

- 段が変わるたびにエンコーダーを作り直せば、`RealTime = false` でも戻した直後の超過は消える。止まっていた後の超過は残る
- エンコーダーに入れる枚数を 1〜3 枚に絞って新しい 1 枚だけ待たせても、`RealTime = true` の遅れは 100ms 前後のまま残り、コマを失うだけだった
- `ExpectedFrameRate` を 2〜4 倍に伝えても、`PrioritizeEncodingSpeedOverQuality` でも、大きい映像の遅れは消えなかった
- 3600×2128 と 4096×1888 もハードウェアで符号化できる（`UsingHardwareAcceleratedVideoEncoder` が true）

測ったのは VideoToolbox だけの検証コード（合成した動く模様と、等幅の文字を並べたページ。30fps。ビットレートは 1920×1200 で 8Mbps、大きい映像は画素数の比の 0.75 乗で増やした。
画質は復号した輝度の PSNR。遅れは符号化に渡してから出力されるまで）。M1 Max、macOS 27.2.1、2026-12-21。
