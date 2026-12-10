# ChatterAgent（Tauri）

**メニューバーに常駐して `chatter-agent-server` を起動・停止・再起動するアプリ。** 端末で
`npm run start:server` を叩く代わりに、server の面倒を見る親になる。**設定パネル**（サーバーの設定と
マスコットの設定）を持ち、**マスコットの表示・非表示とミュートを操作する**（非表示でミュートしていないときは `chatter-agent-player` で声だけ鳴らす）。
マスコット（Chatter Mascot）は描画と再生だけを担い、設定の UI・メニューバー・ショートカットはすべてここにある。発話の契約は [`protocol.md`](./protocol.md) が正。

実体は `chatter-agent-app/`（Tauri v2。Rust は `src-tauri/src/`）。

| ファイル | 内容 |
|---|---|
| `src-tauri/src/main.rs` | トレイ・メニュー・設定窓・設定（`settings.json`）の読み書き・終了時の後始末 |
| `src-tauri/src/server.rs` | 環境の解決・事前チェック・起動・停止・監視・ロックの確認・ログの退避 |
| `src-tauri/src/control.rs` | server の制御 API を Rust から叩く。接続先の解決・HTTP/1.0・許可リスト |
| `src-tauri/src/clients.rs` | 繋ぐクライアント（マスコット / player）を表示とミュートから1つに決める。切り替え・player の起動と停止・監視・ショートカット |
| `src-tauri/src/mascot_app.rs` | Chatter Mascot（Unity アプリ）の探索・起動・終了要求・実行中の pid（macOS 依存部） |
| `src-tauri/src/mascot.rs` | `mascot/settings.json`・VRM・マスコットへの依頼（`mascot/requests/`）・モーション一覧（`mascot/motions.json`）の読み取り |
| `src-tauri/src/update.rs` | 新しい版の検知（GitHub Releases）・署名の検証・ChatterAgent（updater）とマスコット（自前）の入れ替え・自動確認の監視 |
| `src-tauri/src/screen/` | Mac の画面を XR の板へ送る。`capture.rs`（取得とエンコード）・`audio.rs`（音の取得と AAC エンコード）・`tls.rs`（TLS と端末の承認）・`wire.rs`（線上の形と定数）・`mod.rs`（待ち受けと流れ） |
| `src-tauri/src/text.rs` | 日英の文言（OS のロケールが `ja` で始まれば日本語、それ以外は英語）と、画面へ渡す言語 |
| `index.html` | 設定窓（CSS も中に持つ） |
| `pairing.html` | ペアリング窓（Android とペアリング…。CSS も中に持つ） |
| `src/main.ts` | 設定窓の DOM の組み立てとイベント |
| `src/pairing.ts` | ペアリング窓の DOM とポーリング |
| `src/model.ts` | DOM に触らない純粋な判定（声のキーの選択・環境変数の注記・ショートカットの組み立てと分解・エラー文言の選択） |
| `src/text.ts` | 設定窓の日英の文言 |
| `src/tauri.ts` | Rust のコマンドの型付きラッパ |

## ビルドと起動

server と player は、core を1本にした実行ファイル `chatter-agent` を `.app` に同梱して使う
（`Contents/MacOS/chatter-agent`。サブコマンド `server` / `player`。→ [`core.md`](./core.md)「バンドル」）。
`npm run build` は先に core の `build:bin` でそれを作るので、core の依存と bun（ルートの `mise.toml` で固定）が要る。
Rust は `chatter-agent-app/mise.toml` で固定している。

```bash
cd core && npm install

cd ../chatter-agent-app
npm install
npm run build      # core の build:bin → build/ChatterAgent.app
npm run dev        # 開発時（同梱の実行ファイルは無い。→「開発用の上書き」）
npm test           # 設定窓の純粋な判定（node --test）
```

- `npm run build` は ad-hoc 署名（`signingIdentity: "-"`）。画面収録・アクセシビリティなど macOS の許可を使う機能を作るときは、release と同じ証明書で署名する:
  `APPLE_SIGNING_IDENTITY=ChatterAgent npm run build`（証明書がキーチェーンに要る。→ [`release.md`](./release.md)「コード署名の証明書」）。
  ad-hoc だとビルドのたびに許可が外れる。照合の条件が release と同じになるので、開発ビルドは入れてある release と許可を共有する。
  環境変数は `tauri.conf.json` より優先される。
  ★ **ad-hoc のビルドで許可したことがあると、その行がオンのまま残って照合が通らない**（一覧ではオンに見え、確認も出ない）。
  `tccutil reset <サービス> tech.sukima.chatter-agent` で消してから許可し直す（→ [`knowledge/agent.md`](./knowledge/agent.md)「自己署名の証明書で署名すれば、許可は更新の後も残る」）
- `npm run dev` は Vite（`dev:web`、ポート 1420）も起こす。`npm run build` は先に `build:web`
  （`tsc --noEmit && vite build`）を走らせ、`dist/` を `.app` に取り込む
- ★ **同梱は `src-tauri/tauri.bundle.conf.json` を `--config` で渡したときだけ**（`npm run build` と `build:release`）。
  `externalBin` を `tauri.conf.json` に書くと、`cargo test` / `cargo clippy` / `tauri dev` でも実行ファイルの実在が要るため。
  同じ設定で `Contents/Resources/` に `LICENSE` と `NOTICE` も入れる（同梱物に cc-mascot 由来のコードとサードパーティのコードが入るため）
- ★ **`src-tauri/THIRD_PARTY_LICENSES.txt`** は本体に静的リンクした Rust クレートのライセンス表記で、同じく `Contents/Resources/` に入る。
  `Cargo.lock` から cargo-about（`mise.toml` で固定。設定は `src-tauri/about.toml`、体裁は `about.hbs`）で生成してコミットする。
  依存を変えたら `npm run licenses` で生成し直す（CI が差分を見る）
- Tauri は `.app` を `src-tauri/target/release/bundle/macos/` に作る。`npm run build` はそれを `build/` へ
  写す（マスコットの `chatter-mascot/Build/` と同じく、成果物の場所を1段で分かるようにするため）。
  `.app` は macOS でしかできないので、Windows に持っていくときは写す元と写し方を書き直す
- 配る版は `npm run build:release`（版は `agent-v*` タグから決まる）。手順は [`release.md`](./release.md)
- `devUrl` を持つので、`cargo clippy` / `cargo test` は `dist/` が無くても通る

Dock にも ⌘Tab にも出ない。操作はメニューバーのアイコンから行う。

アプリを起動すると、同梱の `chatter-agent` で server を起こす。初回の設定は要らない。

起動のたびに、ランタイムルートの `bin-path` へ同梱の実行ファイルの絶対パスを1行で書く（hook がこれを読んで `speak` を起こす）。
外部の server が動いていても書く。`devCoreDir` のときは消す。書けなくても server の起動は止めない（ログに残す）。

### 開発用の上書き（`devCoreDir`）

ブランチの core を動かすときは、`~/Library/Application Support/tech.sukima.chatter-agent/settings.json` に
`"devCoreDir": "<core の絶対パス>"` を書いて ChatterAgent を起動し直す。あれば同梱より優先し、
`node dist/chatter-agent-{server,player}.mjs`（cwd は core）で起こす。消せば同梱に戻る。メニューからは変えられない。

- 効いている間は、状態欄の末尾に「（devCoreDir）」が付く。release 版を確かめるときに、開発用の core が動いていることに気づけるように
- `dist/chatter-agent-server.mjs`・`dist/chatter-agent-player.mjs`・`node_modules` のどれかが無ければ起動しない（状態欄に理由）
- `tauri dev` には同梱の実行ファイルが無いので、`devCoreDir` が要る
- 以前の版のキー `coreDir` は読まない。以前の版で core を選んだ利用者を、更新だけで同梱へ移すため
- ★ **`settings.json` が JSON として読めないときは、既定値で動かし、ファイルは書き換えない**（`[Agent]` ログに出す）。
  手で書いた内容を、表示状態の保存などで上書きして消さないため

### 開発用の上書き（`devUpdateRepo`）

同じ `settings.json` に `"devUpdateRepo": "<owner>/<repo>"` を書くと、更新の取得元の Releases をそのリポジトリに差し替える
（検証用。メニューからは変えられない）。

検証用リポジトリの Release に置く `latest.json` は、`build-release.sh` が作るものをそのまま使えない
（`url` が本番のリポジトリを指す）。`url` をその検証用リポジトリの `ChatterAgent.app.tar.gz` へ向けて手で作る。

## メニューと状態

状態欄は「サーバー: …」の形で、次のどれかが入る。

| 状態 | 意味 |
|---|---|
| 起動中… / 停止中… | 起動・停止の処理中 |
| 起動中（pid N） | 自分が起こした server が動いている |
| 停止 | 動いていない。自分が起こした server が外から止められて、正常に終わったときも |
| 異常終了（終了コード N / シグナル N） | 自分が起こした server が予期せず終わった（終了コード 0 以外） |
| 外で動いている（pid N） | 別の手段で起こされた server がいる（次節） |
| 起動できません: 理由 | 同梱の実行ファイルも `devCoreDir` も無い・（`devCoreDir` のとき）`dist` か `node_modules` が無い／node が見つからない・環境を取得できない・spawn の失敗 |

| 項目 | 動き |
|---|---|
| ミュート | チェックで `audio.mute` を書く（→「マスコットの表示と player」） |
| マスコットを表示 / マスコットを隠す | 表示状態を反転して保存し、繋ぐクライアントを切り替える |
| Android とペアリング… | ペアリング窓を前面に出す。無ければ作る（→「ペアリング窓」） |
| 設定… | 設定窓を前面に出す。無ければ作る（次節）。マスコットの右クリックや Finder からの開き直しでも同じ（→「マスコットとのやり取り」） |
| 端末: 未接続 / 端末: {ip} と接続中 / 端末: {ip} が表示中 | 画面共有の端末との接続の状態（押せない）。共有していない間に繋がっていれば「接続中」、共有中なら「表示中」。共有の項目のすぐ上に出す。macOS 14 未満では出さない |
| 画面を共有… / 画面の共有を止める | Mac の画面を XR の板に映す（→「画面共有」）。macOS 14 未満では項目を出さない |
| サーバーを再起動 / サーバーを起動 | 自分の server が動いていれば再起動、そうでなければ起動。外で動いている間と処理中は無効 |
| アップデートを確認… / アップデートがあります… / 更新中… | 下記「更新」。手元ビルド（版に `-dev` が付く）では無効 |
| ログを開く | `server.log` を開く。無ければディレクトリを開く |
| ログイン時に起動 | 下記 |
| 終了 | player → マスコット → server の順に止めてから終わる |

## マスコットの表示と player

表示とミュートから、Mac から繋ぐクライアントを1つに決める。

| 表示 | ミュート | 繋ぐもの |
|---|---|---|
| 表示 | しない / する | Chatter Mascot（ミュートはマスコット自身が `audio.mute` を1秒ごとに読んで無音にする） |
| 非表示 | しない | `chatter-agent player`（`devCoreDir` のときは `node dist/chatter-agent-player.mjs`。cwd は「server に渡す環境」と同じ） |
| 非表示 | する | 何も繋がない |

★ **マスコットと player を同時に繋がない。** server はフレームを全員に配り、誰か1台が ack すればキューを
消すので、両方繋ぐと二重に鳴る（→ [`protocol.md`](./protocol.md)）。Unity はロックを取らないので、順序の
保証は ChatterAgent の責任。**片方が止まったのを確かめてから、もう片方を起こす。** マスコットの終了は
pid が消えたことで判定し（10秒まで待つ。消えなければその回は打ち切り、player を起こさない）、
player は SIGTERM を1回だけ送って待つ（停止の仕組みと同じ）。マスコットには通常の quit を要求し、
**強制終了はしない**（Unity は未送信の ack を投げ切ってから自分で終わる）。

- **`.app` の探す順**: `/Applications/ChatterMascot.app` → `~/Applications/ChatterMascot.app` →
  （`devCoreDir` のときだけ）`<devCoreDir>/../chatter-mascot/Build/ChatterMascot.app` →
  （ChatterAgent が `<repo>/chatter-agent-app/build/` から動いているときだけ）`<repo>/chatter-mascot/Build/ChatterMascot.app`。見つからない・`open` が失敗する・pid が現れない
  ときは、探した場所を警告ダイアログとログに出し、**非表示に寄せて player に切り替える**。見つからないときだけ
  非表示を保存する（置くまで直らないので、次の起動でダイアログを繰り返さない。置いたらメニューから表示する）
- マスコットは `open -a` で、server に渡している環境を引き継いで起こす（同じ設定の場所を見る）。
  別のワークツリーのビルドも同じ bundle id なので、動いているものは全部「動いているマスコット」として扱う
- 単体で起動したマスコットには終了の UI が無い（Dock にも出ない）。終わらせるのは ChatterAgent の
  「マスコットを隠す」と「終了」だけ
- **古い発話を飛ばすのは、ChatterAgent の起動直後と、何も繋がない状態（非表示＋ミュート、player が自分で終わった後）から繋ぐときだけ。**
  マスコットには起動引数 `-speechBacklogMaxAgeMs 60000`、player には環境変数
  `CHATTER_AGENT_SPEECH_BACKLOG_MAX_AGE_MS=60000` を渡す。音量による player の起こし直しと、
  マスコット ⇄ player の切り替えでは渡さず、未再生の文を引き継いで鳴らす
- マスコットには、起動のたびに自分の `.app` のパスを `-chatterAgentApp <path>` で渡す（右クリックで開き直す相手に使う。
  `.app` の中で動いていない `tauri dev` のときは付けない）
- **player の音量**は `audio.volume`。1.0 でないときだけ `CHATTER_AGENT_PLAYER_ARGS=-v,<音量>,{file}`
  （`afplay` の引数列）を足す。1.0 のときは足さないので、`config.json` の `playerArgs` が生きる。
  音量が変わると player を起こし直す。player の出力は `server.log` に追記する
- ★ **`playerCommand` を `afplay` 以外にしているときは、音量を 1.0 にする。** `-v` は `afplay` の
  引数なので、ほかのコマンドは受け付けず、無音のまま ack されて消えうる
- **XR だけで使うときは「隠す＋ミュート」にする。** 既定は表示で、`.app` が無ければ player が繋ぐので、
  XR と ack を取り合う（→ [`protocol.md`](./protocol.md)「同じルートに対して繋ぐクライアントは1台」）
- ★ **player は自動で起こし直さない。** 終わったら `[Agent]` ログに終了状態を残して捨てるだけ。
  主因は外で動いている player の `player.lock` で、起こし直すと再起動を繰り返すだけになる。
  次の切り替え（表示・ミュートの操作）で、必要なら起こし直す。終わっていた間は誰も繋いでいないので、
  そのときは古い発話を飛ばす
- 環境（server に渡す環境）が解決するまでは何も起こさない。解決したあとに決め直す

**表示状態は `settings.json`（ChatterAgent 自身のもの）の `mascotVisible`**（既定は表示）に保存する。
**保存するのはメニューとショートカットの操作と、`.app` が見つからないときだけ。** クラッシュなどで外から終わった、Finder などで外から起動された、`open` が失敗した・起動待ちを打ち切った、という変化は、
監視（2秒ごと）が**最後に実現できた状態と実態を比べて**拾い（マスコットの一覧は動いているマスコットを一瞬取りこぼすことがあるので、一覧が空でも直前に見えていた pid が生きていれば動いているとみなす。`running_pids()`）、メモリ上の表示状態を実態に寄せるが、
保存しない（外での終了を保存すると、ログアウトで macOS がマスコットと ChatterAgent の両方へ quit を送ったとき、
マスコットが先に終わって非表示が保存され、次のログインでマスコットが出なくなる）。
外で起動されたら player を止める。`mascot/settings.json` の変化（`mtime:size`）も同じ監視で拾い、
`audio.mute` の変更をメニューのチェックに反映する。

**終了のときは `mascotVisible` を書き換えない**（次の起動で元の状態に戻すため）。

### ショートカット

**グローバルショートカットを登録するのは ChatterAgent だけ**（マスコットは登録しないので、押しても二重には届かない）。
`audio.muteHotKey`（既定 `ctrl+opt+m`）がミュート、`ui.hideHotKey`（既定 `ctrl+opt+h`）が表示切替。
値は `mascot/settings.json` から読む（書くのも ChatterAgent の設定窓。マスコットはこのキーを読み飛ばし、警告も出さない）。設定窓の書式（`ctrl+opt+shift+cmd+<key>`）と同じ規則で解釈する。
不正な値は既定に倒す。2つが同じ組み合わせなら、表示切替は登録しない。**押したときだけ反応する。**
登録は環境が解決してから行い、失敗したら `[Agent]` ログに出す。Rust 側からだけ登録するので、capabilities は要らない。

## マスコットとのやり取り

マスコットと ChatterAgent は **ファイル**でやり取りする（server は経由しない。OS に依存しない経路）。
例外は右クリックでの設定窓の呼び出しで、これだけは macOS の再オープンを使う。

| 方向 | 経路 | 内容 |
|---|---|---|
| ChatterAgent → マスコット | `mascot/settings.json` | 設定。マスコットは1秒ごとに `mtime:size` を見て反映する。**マスコットは書かない** |
| ChatterAgent → マスコット | `mascot/requests/*.json`（依頼箱） | 一度きりの操作 |
| マスコット → ChatterAgent | `mascot/motions.json` | 再生できるモーションの一覧 |
| マスコット → ChatterAgent | `open "<起動元の .app>"`（単体起動なら `open -b tech.sukima.chatter-agent`） | 右クリックでの設定窓の呼び出し |

**書き手は ChatterAgent だけ。** マスコットは `settings.json` を読むだけなので、保存の競合（後勝ち）は起きない。

### 右クリック → 設定窓

マスコットのキャラクターを右クリックすると、マスコットが `/usr/bin/open` で ChatterAgent を開く。
ChatterAgent が起動したマスコットは、起動引数 `-chatterAgentApp` で渡された起動元の `.app` を**パスで**開く。
単体起動のマスコット（引数なし）だけが `open -b tech.sukima.chatter-agent` に頼る。
ChatterAgent は macOS の再オープン（Tauri の `RunEvent::Reopen`）で設定窓を前面に出す。Finder などから
ChatterAgent を開き直しても同じ。**ChatterAgent が起動していなければ起動するだけで、設定窓は出ない。**
macOS 限定。Windows は single-instance プラグインで同じ口にできる見込み。

### 依頼箱

`<ランタイムルート>/mascot/requests/<13桁のミリ秒>-<4桁の連番>.json`。中身は次のどちらか。

```json
{"version":1,"type":"resetWindow"}
{"version":1,"type":"playMotion","id":"<カテゴリ>/<ファイル名>"}
```

- ChatterAgent は `.json.tmp` に書いてから rename する（マスコットが書きかけを読まないため）
- マスコット（デスクトップのみ。Android ビルドには入らない）は 0.5 秒ごとに `*.json` を名前順に
  「読む → 消す → 実行」する。**起動時に残っている依頼は実行せずに捨てる**。壊れたもの・版違い・未知の
  `type` は警告して消す
- ★ **ChatterAgent はマスコットが動いていないときは依頼を置かない。** 動いていないまま置くと、
  次の起動で捨てられる依頼が溜まるだけになる
- 依頼は fire-and-forget で、結果は返さない。`playMotion` は感情モーションの再生中などで始まらないことがある

### モーション一覧

マスコットは起動時に `mascot/motions.json` を消し、モーションの読み込みが終わったら書く。

```json
{"version":1,"motions":["<カテゴリ>/<ファイル名>", ...]}
```

ファイルが無ければ読み込み中、`[]` なら空。設定窓の「モーション」節はこれを select に出し、「再生」で
`playMotion` を置く。無効にする理由の優先順は「マスコットが未起動 → 待機モーションが OFF → 読み込み中 → 空」。

## server に渡す環境

**ログインシェルの環境を丸ごと渡す。** `$SHELL`（無ければ `/bin/zsh`）に `-ilc` を渡し、cwd を
`devCoreDir`（無ければ HOME）にして `env` を取り出す。だから端末で `npm run start:server` したときと同じになる
（`XDG_CONFIG_HOME`、`CHATTER_AGENT_*`、`claude` や合成エンジンを探す PATH、`devCoreDir` のときは mise が選ぶ node）。
Finder から起動したアプリは薄い環境しか持たないので、同梱の実行ファイルで起こすときもこれが要る。

- server と player も同じ cwd で起こす。ログインシェルの `PWD` と実際の cwd を揃え、相対パスの設定（`kokoroDir` など）の基準をぶらさないため
- ★ **ログインシェルが10秒で終わらなければ起動しない。** 状態欄に理由を出し、シェルの stderr の末尾を
  ログへ書く。既知のディレクトリへのフォールバックはしない
- `devCoreDir` のときの node は、解決した環境の PATH で探す。版は確かめない

## 外で動いている server

起動の前に `${XDG_CONFIG_HOME:-$HOME/.config}/chatter-agent/server.lock` の所有者 pid を見る。
**生きていれば起動せず「外で動いている」と出す。** 止める・再起動するのは自分が起こしたものだけ。

- 手動の server が止まれば（2秒ごとの監視で気づく）「停止」に戻り、「サーバーを起動」できる
- `npm run start:server` の手動起動はこれまでどおり使える
- 起動した子がすぐ終わり、ロックの所有者が別の pid だったときは、「異常終了」ではなく「外で動いている」にする

## 停止の仕組み

- **更新後の再起動も「終了」と同じ順（player → マスコット → server）で止めてから** `request_restart()` する。先に止めないと、新しいプロセスが古いマスコットの終了を「外で終了された」と見て非表示にする（→「更新」）
- **server の pid へ SIGTERM を1回だけ送る。** 2回目を送ると server が後始末を飛ばして終わる
  ので、送るのは1回に限る
- 合成エンジンは server が**別のプロセスグループ**で起こしている。ChatterAgent が止めるのは server
  だけで、エンジンを止めるのは server の後始末
- **10秒待っても終わらなければ SIGKILL する。** このときエンジンが残りうる（ログの `[Agent]` 行に
  警告が出る）。残ったエンジンは次の起動の疎通確認で見つかって再利用される
  （→ [`knowledge/core.md`](./knowledge/core.md)「エンジンを起こす」）

## 更新

メニューで選んだときだけ、その場でダウンロード・検証・入れ替え・再起動まで進める。裏で落としておくことはしない。

- **検知:** `GET /repos/<repo>/releases?per_page=100` を1回引き、`agent-v*` と `mascot-v*` の最新をタグの接頭辞ごとに取る
  （draft・prerelease・版を読めないタグは数えない）。`releases/latest` は後から publish した系統に移るので使わない。
  未認証の回数制限（403 / 429）に当たったら、ログに残して次の周期に回す
- **自動確認:** 設定窓の「Chatter Agent について」のスイッチ（`settings.json` の `checkUpdates`。既定 ON）。
  起動時と、その後は30分ごとに起きて、最後に成功してから6時間たっていれば確認する（壁時計で測る。失敗は数えない）。
  OFF でもメニューの手動確認は使える。見つかった新しい版は、メニュー項目の文言と設定窓の「バージョン」「マスコット」の行に出る
- **手元ビルドは対象外:** 今の版に pre-release 部（`0.0.0-dev`）があれば、検知も更新もしない。ChatterAgent が手元ビルドならメニュー項目ごと無効、
  マスコットが手元ビルドならマスコットだけ対象外にする
- **マスコットの比べ先:** `/Applications` → `~/Applications` の `ChatterMascot.app` の `Info.plist`。リポジトリの `Build/` は触らない
- **流れ:** 確認 → 一覧のダイアログ → マスコットを落として署名を確かめる → ChatterAgent を入れ替える → 止めて再起動。
  両方を更新するときは、再起動のために止めたところでマスコットを入れ替え、マスコットを止めるのを1回にする。
  **マスコットの更新に失敗しても警告を出して ChatterAgent の更新へ進む**
  （`/Applications` のマスコットが書けなくても ChatterAgent は更新できるように）。失敗はどちらも理由付きのダイアログで見せる。
  確認からダウンロード・入れ替えまで全体に処理中の印を掛け、その間はメニューを無効にして自動と手動が重ならないようにする
- **ChatterAgent:** `tauri-plugin-updater`。エンドポイントは検知した Release の `latest.json` を実行時に渡す。
  終わったら「終了」と同じ順（player → マスコット → server）で止めてから `request_restart()` で再起動する
  （`ExitRequested` の code が `Some` なので `prevent_exit` には掛からない）。
  ★ `download_and_install` はメインスレッドで呼ばない（管理者の認証を AppleScript で待つ）。
  AppTranslocation の下から動いているときは自己更新を断り、quarantine を外して開き直すよう案内する（`/Applications` に置いてあっても、
  quarantine が残っていると translocate されることがある。→ [`knowledge/agent.md`](./knowledge/agent.md)「配った zip は Gatekeeper の「このまま開く」で開ける」）
- **マスコット（macOS）:** `ChatterMascot-macOS.zip` と `.sig` を落とし、`tauri.conf.json` の `plugins.updater.pubkey`
  （updater と同じ鍵。Rust には持たない）で minisign を検証してから、マスコットを止めて入れ替える。
  検証は止める前に行い、落ちたら何も止めず何も触らない。入れ替えは `target` の隣に隠しディレクトリを作って `ditto` で展開し、版を確かめて
  `renamex_np(RENAME_SWAP)` で1回で行う（途中で失敗しても元の `.app` が残る）。
  マスコットだけを更新するときは、表示中だったなら起こし直す
  （`Clients::with_mascot_stopped`。処理中の印を持ったまま起こすので、監視が「外で終了された」と取り違えない）
- 添付するもの（`latest.json`、`ChatterAgent.app.tar.gz`、`ChatterMascot-macOS.zip`、`.sig`）と鍵は [`release.md`](./release.md)

## 設定パネル

メニューの「設定…」で開く窓。**閉じても ChatterAgent は終わらない**（終了要求を止めている。
メニューの「終了」だけが終わらせる）。窓がフォーカスを得るたびに、server の設定と `settings.json` を読み直す。
画面の言語は Rust の `lang()` が決める（OS のロケールが `ja` で始まれば日本語）。

### タブ

「一般」と「画面共有」の 2 タブ。起動時は「一般」で、選んだタブは覚えない。切り替えは `hidden` の付け替えだけ（読み直しで描き直さないので、フォーカスで戻らない）。
「画面共有」は上から「macOS の許可」「接続」「オーディオ」「操作」「許可した端末」。「接続」には待機の行（チェック）が入る。「オーディオ」にはホストから再生される音の選択に続けて、マイクの行（チェックと BlackHole の有無）が並ぶ。「操作」は「端末からホストを操作」の行（チェックと、オンで未許可のときだけ警告の注記と「システム設定を開く」）に続けて「端末の接続時にホストの画面を暗くする」の行（チェック）。

- **macOS の許可:** 「画面収録とシステムオーディオ録音」は `CGPreflightScreenCaptureAccess()`、「デバイスの制御とデータへのアクセス」は `AXIsProcessTrusted()` で確かめる（Rust の `permissions`。ダイアログは出さない）。読めなければ「—」
- **システムオーディオ録音:** 「システムオーディオ録音のみ」の行。公開された確認手段が無いので、非公開の TCC（`TCCAccessPreflight`。`screen/audio.rs`）を実行時に引いて確かめる。引けない・未決のときは「—」で、未許可のときだけ注記を出す
- **開く先:** 「システム設定を開く」が `Privacy_ScreenCapture` / `Privacy_Accessibility` / `Privacy_AudioCapture` のページを開く（Rust の `open_privacy_pane`。URL は Rust で固定）
- **未許可の注記:** 「+」で足してオンにする案内と、オンに見えるのに未許可のときは「−」で外して足し直す案内。画面収録は、オンにしたら ChatterAgent を開き直す案内を先に置く
- **読み直し:** 窓のフォーカスで他の項目と一緒に確かめ直す。アクセシビリティはシステム設定から戻れば変わるが、★ **画面収録は ChatterAgent を開き直すまで変わらない**（→ [`knowledge/agent.md`](./knowledge/agent.md)「画面収録の許可は、開き直すまで反映されない」）

### 項目と保存先

サーバーの設定（`GET/PATCH /v1/config`。1キーずつ PATCH する）:

| 項目 | キー | 備考 |
|---|---|---|
| 合成エンジン | `ttsEngine` | AivisSpeech は `voicevox`、Kokoro は `openai`。変えると話者一覧を取り直す |
| 音声スタイル | `ttsSpeakerId` / `kokoroVoiceId` | エンジンに応じて書き先が変わる。候補は `GET /v1/speakers` |
| 話す速さ | `ttsSpeedScale` | 0.5–2.0。つまみを離したときに送る |
| テスト音声 | （`POST /v1/tts/preview`） | 下記 |
| AI要約 | `aiSummaryEnabled` | |
| 要約エンジン | `aiSummaryBackend` | |
| 感情判定 | `emotionClassifier` | |

ChatterAgent 自身の設定（`settings.json`。Rust の `screen_audio` / `screen_audio_set`）:

| 項目 | キー | 備考 |
|---|---|---|
| ホストから再生される音 | `screenAudio` | `off`（送らない）/ `remote`（端末だけで鳴らす。既定）/ `both`（端末とホストの両方）。「画面共有」タブ。→「画面共有」 |
| 共有していない間も端末と繋ぐ | `screenStandby` | 既定はオフ（Rust の `screen_standby` / `screen_standby_set`）。オンにすると共有していなくても待ち受ける。オフにすると、共有していなければ待ち受けを閉じて端末を切る。→「画面共有」 |
| 端末のマイクをホストに転送 | `screenMic` | 既定はオフ（Rust の `screen_mic` / `screen_mic_set`）。変えると繋がっている間はすぐ効く。BlackHole が無いときは、その旨と入手ページ（Rust の `open_blackhole_page`。URL は Rust で固定）を開くボタンを出す。→「画面共有」 |
| 端末からホストを操作 | `screenControl` | 既定はオフ（Rust の `screen_control` / `screen_control_set`）。値は Hub が持ち、イベントのたびにファイルは読まない。オフにすると、押されたままのボタンをすぐ離す。「デバイスの制御とデータへのアクセス」が未許可のままオンのときは、警告の注記と「システム設定を開く」を出す。→「画面共有」 |
| 端末の接続時にホストの画面を暗くする | `screenDim` | 既定はオフ（Rust の `screen_dim` / `screen_dim_set`）。値は Hub が持ち、切り替えるとその場で暗くする・戻すを合わせる。端末からも種別 18 で切り替えられ、同じ settings.json に保存する。→「画面共有」 |

マスコットの設定（`mascot/settings.json`。マスコットが1秒ごとに読み直して反映する）:

| 項目 | キー |
|---|---|
| VRM | `character.vrm`（元の名前。実体は `models/mascot.vrm`） |
| 音量 | `audio.volume` |
| 大きさ（「キャラクター」節のスライダー） | `character.scale`（0.5〜2.0、刻み 0.1、既定 1.0）。マスコットが動いていなくても書ける（次の起動で効く） |
| 待機モーション | `character.idleMotion` |
| カーソルを目で追う | `character.cursorGaze` |
| まばたき | `character.blink` |
| フレームレート | `display.frameRate`（30 / 60） |
| ショートカット（ミュート） | `audio.muteHotKey` |
| ショートカット（表示切替） | `ui.hideHotKey` |

マスコットの操作（依頼箱。マスコットが動いているときだけ押せる）:

| 項目 | 動き |
|---|---|
| 位置と大きさをリセット（「キャラクター」節） | `character.scale` を消してから依頼 `resetWindow` を置く。マスコットは依頼の直前に設定を読み直し、既定の大きさ・既定の位置（`window.json` を消す）に戻す |
| モーションを確認（「モーション」節） | select と「再生」。依頼 `playMotion`（→「マスコットとのやり取り」） |

- 窓は縦だけリサイズできる（幅は 520 で固定）
- 環境変数で固定されたキー（`origins` が `env`）は押せず、`CHATTER_AGENT_*` で固定されている旨を注記する
- server に繋がらないと、サーバーの項目は押せず注記が出る。**3秒ごとに取り直す**
- 話者一覧が 503 の間は「取得できません」を出し、**3秒ごとに取り直す**（エンジンを切り替えた直後は、
  エンジンの起動待ちで 503 になる）
- 設定の書き込みに失敗したら、項目の下に理由を出して値を読み直す
- **テスト音声は ChatterAgent が自分で鳴らす**（マスコットの再生経路は使わない）。音量は `audio.volume`、ミュート中（`audio.mute`）は鳴らさない

「Chatter Agent について」節（末尾）は server に依存せず、常に出る。

- バージョン: Tauri の `package_info()`
- マスコット: ChatterAgent が起動する ChatterMascot.app（探し方は起動と同じ）の `Info.plist` の
  `CFBundleShortVersionString`。見つからない・読めないときは「—」。窓を開いたときとフォーカスを得たときに読み直す。
  マスコットの release ビルド（Android と macOS）はタグの版を入れ、手元ビルドは `0.0.0-dev` になる
  （→ [`mascot.md`](./mascot.md)「署名と版」）。XR 版の版はここには出ない（XR の設定パネルと起動ログで確かめる）
- 自動で確認する: スイッチ（`settings.json` の `checkUpdates`）。切ると起動時と定期の確認が止まる（→「更新」）。
  新しい版が見つかっていれば、バージョンとマスコットの行の注記に出る。フォーカスを得たときに読み直す
- ライセンス: リポジトリ直下の `NOTICE` の全文。`include_str!` でビルド時に埋め込む（コピーを持たないので
  食い違わない。Rust の `about()`）。全文は長いので畳んでおく

### server とのやり取り（`control.rs`）

★ **server とは Rust から HTTP で話す。** WebView の `fetch` には `Origin` が付き、server は 403 にする。
この絞りは緩めない（→ [`protocol.md`](./protocol.md)「制御 API」）。

- **許可しているのは `GET/PATCH /v1/config`、`GET /v1/speakers`、`POST /v1/tts/preview`、`GET/POST /v1/pairing` だけ。**
  `POST /v1/pairing/claim` は送らない（端末が叩く口。ChatterAgent が PIN を使い切ってしまう）。
  要約のプレビューは課金されるので入れない
- 接続できないときの status は 0。応答待ちは設定の読み書きが10秒、話者一覧とテスト音声が70秒

接続先は毎回解決し直す。

| | 順 |
|---|---|
| port | `CHATTER_AGENT_PORT` > `config.json` の `port` > 8570 |
| host | `CHATTER_AGENT_HOST` > `config.json` の `host` > `127.0.0.1` |

- `config.json` は `CHATTER_AGENT_CONFIG` があればそれ、無ければランタイムルート直下
- 環境は、server に渡しているもの（ログインシェルから解決したもの。→「server に渡す環境」）と同じ
- `0.0.0.0` / `::` は `127.0.0.1` として扱い、ループバック（`localhost` / `127.x` / `::1`）はそのまま使う
- ★ **LAN の特定 IP は非対応で、繋がない。** server は相手がループバックでないと、書き込みを 404、GET を 401 にする

### `settings.json` の書き方（`mascot.rs`）

- **書けるキーは許可リスト（`MANAGED`）と、リセットでは消さない `character.scale`（`KEPT_ON_RESET`）だけ。** 書き込みの受け付けは両方、リセットは `MANAGED` だけを使う
- 管理キーだけを差し替える。**知らないキーと XR のキー（`xr.*`、`connection.*`）は残す**。`version` が無ければ 1 を入れる
- **壊れた JSON や、最上位が object でないファイルは書き戻さない**（エラーにする）
- 読み→差し替え→書きは直列にし、tmp（`settings.json.chatter-agent.tmp`）へ書いてから rename する
- ★ **フレームレートは JSON の整数で書く。** マスコットは `30.0` を既定へ倒す

### VRM

選んだファイルを `models/mascot.vrm` へコピーし、元の名前を `character.vrm` に書く（反映はマスコットの
**次の起動から**）。コピーは `.vrm` で終わらない tmp を経由する（core の `assetCatalog` が `*.vrm` を走査するため）。

ファイル選択にフィルタは付けない。`.vrm` は動的 UTI で、絞るとグレーアウトしうる
（→ [`knowledge/mascot-settings.md`](./knowledge/mascot-settings.md)「`.vrm` はシステムに UTI が無いので、ファイル選択を種別で絞らない」）。
拡張子は選んだあとに Rust で確かめる。

### ショートカット

修飾キー4つ（ctrl / opt / shift / cmd）のチェックとキーの選択で組み立てる。**キー入力の記録にはしない。**
登録済みのグローバルホットキーや既定メニューのキー割り当てに横取りされるため。規則は修飾キー1つ以上、
ミュートと表示切替の重複は不可。

### すべての設定をリセット

ネイティブの確認ダイアログのあと、マスコット側（`settings.json` の管理キー → `models/*.vrm`）→ server の順に戻す。**途中で失敗しても残りの段は進める**（失敗は最後にまとめて表示する）。

| 戻す | 戻さない |
|---|---|
| server の6キー（`ttsSpeakerId` / `kokoroVoiceId` / `ttsSpeedScale` / `aiSummaryEnabled` / `aiSummaryBackend` / `emotionClassifier`）。環境変数で固定されたキーは飛ばす | `ttsEngine` |
| `settings.json` の管理キー | キャラクターの位置（`window.json`）と大きさ（`character.scale`）。戻すのは「位置と大きさをリセット」だけ |
| `models/` の `*.vrm`（同梱モデルに戻る） | ミュート（`audio.mute`）、接続先（`connection.*`）、XR のキー |

## ペアリング窓

メニューの「Android とペアリング…」で開く専用の窓（ラベル `pairing`、360×340、リサイズ不可。
設定窓とは別の vite エントリ）。LAN の Android XR 端末にトークンを渡す PIN を出す
（契約は [`protocol.md`](./protocol.md)「ペアリング」）。

- 開くと `POST /v1/pairing` で PIN を発行し、大きく表示する。1 秒ごとに残り時間と `GET /v1/pairing` を見て、
  `paired` なら「ペアリングしました」、`expired` / `locked` / `none` なら期限切れやロックの旨を出す。
  「発行し直す」は `paired` でも出す（2 台目の PIN を出す手段になる）
- 状態の取得に失敗しても PIN は隠さない（server ではまだ有効なため）。エラーを出して取り直し続ける
- ★ **窓を閉じても PIN は取り消さない。** 期限（5 分）か、成功、失敗の上限で終わる。取り消す口は無い
- ★ **`409 not_lan` は、server が LAN に出ていないということ。** `config.json` の `host` か
  `CHATTER_AGENT_HOST` を `0.0.0.0` にして server を再起動するよう案内する（→「LAN に公開するとき」）

## 画面共有

メニューの「画面を共有…」で、Mac の画面かウインドウを XR の板に映す。端末の手のひらのメニューからも、ウインドウを選んで始められる。
**server を通らず、ChatterAgent のプロセスの中で取得・エンコード・送信する。** 契約は [`protocol.md`](./protocol.md)「画面の配信」。

- **取得:** メニューからは ScreenCaptureKit の `SCContentSharingPicker`。選んだものだけを取るので、画面収録の許可は要らない
  （→ [`knowledge/agent.md`](./knowledge/agent.md)「画面の取得はピッカーなら許可が要らない」）。端末からは `SCShareableContent` で引いたウインドウ単独のフィルター（`initWithDesktopIndependentWindow`）で、画面収録の許可が要る（macOS が確認のダイアログを出すことがあるが、取得は答えを待たない。→ [`knowledge/agent.md`](./knowledge/agent.md)「端末から始めた共有では、macOS が確認のダイアログを出す」）。どちらも同じ共有で、同時に持てる共有の上限は `MAX_SHARES`。端末からは上限まで足せ、上限に達していれば何もしない。メニューからは共有が 1 つも無いときだけ始める。
  ピッカーの見張り（`capture::Picker`）は Hub が持ち、共有が 1 つでもある間だけ有効にする（`changed` で合わせる）。端末から始めた共有の項目でも、macOS の共有の項目からウインドウを足せる。`Capture::stop` はピッカーに触らない（残った共有のピッカーを無効にしないため）
- **端末から選ぶ:** 契約は `protocol.md`「共有するウインドウを選ぶ」。`screen/windows.rs`
  - **一覧:** 端末が求めている間（種別 12）だけ、`POLL` ごとに引き直して、JSON が変わったときだけ送る（ウインドウの `shared` を含むので、共有が増減すると送り直される）。視聴者が替わる・求めるのをやめると止まる
  - **並べるアプリ:** Dock と同じ順に、Finder、Dock に固定しているアプリ（`com.apple.dock` の `persistent-apps`。`CFPreferences` で読む）、起動している通常のアプリ（`activationPolicy` が `Regular`）の残り（`runningApplications` の順）。アプリはバンドル ID で突き合わせる（Dock の URL と起動しているアプリの場所は一致しないことがある。Safari は Cryptex の場所で載る）。ChatterAgent 自身と、ウインドウを出さないランチャー（`LAUNCHERS`）は除く。起動していないアプリ・ウインドウの無いアプリは、ウインドウを空で載せる
  - **入れるウインドウ:** layer 0 で `MIN_SIDE` 以上のもの。画面に出ていないウインドウは、最小化したものだけ入れる（アクセシビリティで `AXMinimized` を見る。許可が無ければ入れない）。ウインドウタブの裏・隠したウインドウ・別の Space のウインドウは、選んでも映らないので入れない（→ [`knowledge/agent.md`](./knowledge/agent.md)「macOS のウインドウタブの裏は、一覧に出るが映らない」）。ウインドウの並びは `SCShareableContent` が返した順
  - **アイコン:** 起動しているアプリは `NSRunningApplication.icon`、起動していないアプリは `NSWorkspace.iconForFile` を 128×128 の PNG にして base64 で埋める。アプリ（バンドル ID）ごとに持っておき、一覧から消えたアプリの分は捨てる
  - **アプリを開く（種別 15）:** 最後にその端末へ送った一覧にあるアプリだけを開く（ほかは捨てて、ログに書く）。`NSWorkspace.openApplicationAtURL` で開く（起動していれば開き直しになる）。`OPEN_POLL` ごとに `OPEN_TIMEOUT` まで、そのアプリに共有できるウインドウが出るのを待ち、出たら（AX のフォーカスのウインドウがあればそれを）種別 13 と同じく共有する。種別 12〜15 が届く・視聴者が替わると、待つのをやめる（端末が「戻る」で一覧を求め直す・パネルを閉じると、待ちが取り消される）
  - **画面収録の許可が無いとき:** `{"denied":true}` を送り、ログに接続ごとに 1 回書き、起動ごとに 1 回だけ Mac にダイアログ（「システム設定を開く」「閉じる」）を出す。許可は ChatterAgent を開き直すまで反映されないので、文面でそれを伝える（→ [`knowledge/agent.md`](./knowledge/agent.md)「画面収録の許可は、開き直すまで反映されない」）
  - **共有する（種別 13）:** 最後にその端末へ送った一覧にあるウインドウだけを受ける（ほかは捨てて、ログに書く）。`windows`（配列）は、1 つの依頼の中で一覧にある ID だけを残して上限まで取り、1 本のスレッドで配列の順に始める（番号がその順に振られる）。読み取りスレッドを止めないよう、別のスレッドで始める。その時点の `SCShareableContent` からウインドウを引き直す。無い・許可が無いときはログに書いて何もしない。最小化されていれば、アクセシビリティで戻してから始める（最小化の間はフレームが来ない）。新しい番号で足す。上限に達していれば何もしない（ログに書く）。もう共有しているウインドウ（`Share.window_id`。置く時点で持つ）の依頼も何もしない。音の許可は求めない（ホストの前に居るとは限らない）。開始が重なったときは、最後の依頼だけが共有を置く（`share_seq`・上限・ウインドウの重複を、共有の記録のロックの中で確かめる）
  - **取り除いた取得:** 取り除いた共有の取得から遅れて届く知らせ（選んだ・止まった・開始に失敗した）は、今の共有のものでなければ捨てる
  - **やめる（種別 14）:** メニューからやめたときと同じ。`stream` があればその共有だけ、本文が空なら全部。知らない番号は何もしない。番号つきでは `share_seq` を進めない（ほかの板を閉じただけで、アプリを開くのを待つ共有の開始を取り消さない）
- **エンコード:** VideoToolbox の H.264。解像度の上限・fps・ビットレートは `screen/wire.rs` の定数。幅と高さは 16 の倍数に切り下げる（マクロブロックに満たない寸法では、XR の板がデコーダーの詰め物まで映し、右と下に緑の線が出る）。見ている相手がいない間はエンコードしない
- ★ **フレームが来ない間がある**（ウインドウの最小化など。→ [`knowledge/agent.md`](./knowledge/agent.md)）。最後の 1 枚を持っておき、相手が繋がったときと送信待ちが溢れたときに再エンコードする
- **共有の持ち方:** `Hub.shares` は `Share` の集まりで、`Share.stream`（`u32`）が映像の番号。番号は共有を置くとき（`install_share`）に振る（`next_stream` は起動の間増える一方）。ピッカーの選び直しは同じ `Share` が `selected` を受け直すだけなので、番号は変わらない。取得（`Capture`）は番号を知っていて、エンコーダーの出力コールバックの refcon（`Refcon { hub, stream }`）に載せる。refcon は `Encoder` の `Drop` で、`invalidate` の後に手放す（セッションが refcon より長生きしない）。足せるかどうかは `MAX_SHARES`・共有しているウインドウ・`Origin` だけで決まる（`Origin::Picker` は、端末の要求の番号を見ない以外は `Device` と同じ）
  - **終わるとき:** 共有を取り外したあと（`finish_stop`）、待機がオンか別の共有が残っていれば、その番号の種別 10 を送って接続を残す。待機がオフで 1 つも無くなったときは待ち受けを閉じて端末を切る。メニューの「画面の共有を止める」と終了は全部止める。操作の後始末は、ほかの共有が残るなら、その番号で押されたままのボタンだけを離す（`control_end_stream`。キーは接続に付くので離さない）。1 つも残らないとき（クライアントは映像が無い間キーの解放を送らない）と、視聴者が替わる・居なくなるときは、ボタンもキーも全部離して状態を捨てる（`control_end`）
  - **鍵の順序:** `sizing` は `shares` より先に取る。`sizing_seq` は番号ごと（別の番号の依頼で、手前の依頼を捨てない）で、`shares` の鍵の外で読む
- **送信待ち（`wire::SendQueue`）:** 視聴者ごと。映像の列・キーフレーム待ち・キーフレームの求め直しを番号ごとに持ち、`QUEUE_LIMIT` も番号ごと。取り出しは制御 → 音 → 映像の順で、映像は番号を順に回る。書くときに本文の先頭へ `u32be` の番号を付ける。hello で `reset_video(stream)`、映像の終わりで番号ごと手放す。キーフレームを求め直す番号の一覧を `write_loop` が受け、その番号の共有の `request_keyframe()` を呼ぶ
- **待ち受けと取得は寿命が別。** 待ち受け・接続（承認・視聴者）・拒否した相手の記憶は、取得とエンコード（共有）から独立している
- **視聴者の猶予（`VIEWER_GRACE`、3 分）:** 視聴者が切れても共有は続け、`attach` の後始末（`start_viewer_grace`）が見張りを起こす。端末は「ホームを開いただけ」と「終了した」を区別できないため。`grace_seq` は視聴者が繋がる・切れるたびに進み、見張りは値が変わっていたら（猶予の間に繋がった）何もしない。`next_id` は待ち受けの張り直しでも進むので使わない。猶予が過ぎたとき、**切れた時点にあった共有が 1 つでも残っていれば全部やめる**（猶予の間に macOS の共有の項目で足した共有も含む）。やめ方は種別 14 の本文が空のときと同じ（`share_seq` を進めて `stop_all_shares`）。一度も視聴者が繋がっていない共有は対象外
- **待ち受け:** `GET /v1/config` の `host` と `port + 1` に bind する。server が答えなければ始めない。`host` が LAN の特定アドレスだと制御 API に繋げないので始めず、`0.0.0.0` を案内する
  - **待機がオフ:** メニューから共有を始めたとき（ピッカーより前）に bind し、失敗はピッカーの前に知らせる。共有をやめると閉じて端末を切る
  - **待機がオン:** 共有していなくても待ち受ける。起動時と設定を入れたときに見張りが動き、server が答えるまで `STANDBY_POLL` ごとに試し直す。答えた後も見直し続け、`host` / `port` が変われば張り直す（古い待ち受けで繋いでいた端末は切る）。`host` が LAN の特定アドレスになったら閉じて端末を切る。同じ失敗は連続してログに書かない。設定を切ると見張りが止まり、共有していなければ閉じる
- **同時接続:** 上限（`MAX_CONNECTIONS`）を超えた接続はすぐ切る。認証の前の相手にアプリ全体の記述子を食い潰されないため
- **承認:** 知らない端末が繋ぐと、共有していなくてもダイアログで IP と確認コードを出して尋ねる。文面は、共有している画面とホストから再生される音が端末へ届くこと、端末のマイクを転送できるようになることを伝える。拒否した指紋と IP は、待ち受けの間だけ覚え、共有を始めるたびに忘れる。承認した後は、映像が無くても直ちに生存（種別 2）を 1 つ送る（端末がこれを承認の合図にする）。許可した端末は `settings.json` の `screenPeers` に入り、
  設定窓の「画面共有」タブの「許可した端末」に並ぶ（高さを超えるとスクロール）。いま繋がっている端末の行には「接続中」が付く（他の項目と同じく、窓がフォーカスを得たときに読み直す）。「解除」で切れて、次の接続でまた尋ねる。端末がコードを出すのは待っている 120 秒の間だけなので、それより後にダイアログを見つけたら、拒否して共有をやり直す。端末でアプリを離れて戻ったときも、承認待ちのままなら端末はコードを出さない（同じく拒否してやり直す）
- **音:** 端末が繋がっている間（共有しているかには依らない）だけ、Mac 全体の音を Core Audio のプロセスタップで取り、AAC-LC にして同じ接続で送る（契約は `protocol.md`「音声」）。
  - **モード:** 設定の `screenAudio`。`remote` は取っている間 Mac のスピーカーが鳴らない（タップのミュート）。`both` は鳴ったまま
  - ★ **Mac の音量とミュートは端末に効かせない。** タップは出力機器の音量とミュートより手前の音を取るので、端末では Mac の操作に関わらず元の大きさで届き、大きさは端末の音量で決まる。端末でメニューを開くなどして接続が切れるとタップが外れ、Mac のスピーカーから鳴る。Mac をミュートしたまま端末で聞けるよう、この形にしている（→ [`knowledge/agent.md`](./knowledge/agent.md)「プロセスタップの音は、Mac の音量とミュートより手前で取られる」）
  - **集約デバイス:** タップだけで作る。出力機器をサブデバイスに入れると、その機器が入力も持っているとき、その入力も IO で開いて入力のストリームに混ざる（→ [`knowledge/agent.md`](./knowledge/agent.md)「集約デバイスに出力機器を入れると、その機器の入力が混ざる」）
  - **止め時:** 端末が居なくなる・設定を `off` にする、のどちらかで止める（共有を止めても、端末が居れば続く）。誰も聞いていないのにタップを残すと Mac だけが黙るので、必ず止まる側へ倒す。端末が入れ替わっても取得は続ける。設定の変更は取得中でも反映する。失敗は接続ごとに 1 回だけログに書く
  - **古い macOS:** タップは macOS 14.2 から。生成と破棄は `dlsym` で実行時に引き（静的に参照すると、それより古い macOS で起動できない）、14.2 未満では送らず映像だけ流す
  - **許可:** システムオーディオ録音（`kTCCServiceAudioCapture`）。メニューから共有を始めたときと、設定を `off` から変えたとき（待機がオンなら共有していなくても）に、未決なら非公開の TCC でダイアログを出す。**未許可と分かっているときはタップを作らず、ログに 1 回だけ書く**。失敗しても映像は止めない
  - **エンコード:** AudioToolbox の `AudioConverter`。入力の形・レートは問わず、48kHz のステレオに揃える。タップが返した分は無音も含めて止めずに符号化する（何も鳴っていない間は、タップが何も返さないことがある。→ [`knowledge/agent.md`](./knowledge/agent.md)「プロセスタップは、何かが鳴り出すまで何も返さない」）。溜まった分は古い方から捨てる（`screen/wire.rs`）
- **マイク:** 端末が繋がっている間に端末のマイクの音を受け取り、Mac の仮想オーディオ機器 BlackHole へ流す。会議アプリが BlackHole をマイクに選べば、端末のマイクが Mac のマイクになる（契約は `protocol.md`「マイク」）。**BlackHole は同梱しない**（利用者が入れる）。
  - **設定:** `screenMic`（既定はオフ）。変更は繋がっている間でも反映する
  - **機器:** 出力を持ち、名前に `BlackHole` を含む Core Audio の機器。選ぶ UI は無い
  - **求める条件:** 設定がオン・視聴者が居る（承認の後。共有しているかには依らない）・BlackHole がある・**ChatterAgent 以外の**プロセスが BlackHole を入力に使っている、の全部。使っているかは Core Audio のプロセスオブジェクト（`kAudioProcessPropertyDevices` を入力スコープで）で見て、集約デバイスはサブデバイスに BlackHole を含むものも数える。視聴者が居る間は 1 秒ごとに見直す。タップと同じ OS の条件（macOS 14.2 以上）に揃える。鳴らすのは、実際に読まれている BlackHole（最初に見つかったもの）
  - ★ **自分を数えない。** ChatterAgent 自身のタップの集約デバイスで、自分も入力を動かしているように見える
  - **印（`indicator`）:** 共有ごとに判定し、印を出す板の番号の配列を送る（小さい順。状態が変わったときだけ送る）。板が無い共有（大きさが決まっていない間）には出さない。以下の判定は共有ごと。共有しているものに、マイクを使っているアプリが含まれるか。ディスプレイなら常に出す。アプリ・ウインドウなら、含まれるアプリの pid が、マイクを使っているプロセスの pid か、その責任元（非公開の `responsibility_get_pid_responsible_for_pid`。`dlsym` で引き、無ければ自分自身）に一致するとき。ブラウザや Electron の会議アプリはヘルパープロセスがマイクを開くので、責任元へ寄せる。含むアプリの一覧が引けない古い OS では出す側に倒す（隠すより見せる）
  - **受信:** 接続を読む専用のスレッドが、フレームを取り出して種別 5 だけを復号する（AudioToolbox の `AudioConverter`。AAC-LC・48kHz・モノラル）。求めていない間に届いた分は捨てる。本文が 64 KiB を超えたら切る。知らない種別は読み捨てる。TLS の接続は `Arc<Mutex<ServerConnection>>` で読み書きが共有し、読み側はソケットを待つ間はロックしない（届いた分だけロックして復号する。書き側はロックしたまま平文を積んでレコードを送る）
  - **出力:** AUHAL（`kAudioUnitSubType_HALOutput`）で BlackHole へ。機器のチャンネル数に合わせてモノラルを全チャンネルへ複製し、レートの違いは AUHAL に任せる。復号と鳴らす側の間に列を置き、溜まりすぎたら古い方を捨てる（`MAX_QUEUED_MS`）。空になったら無音を返し、一定量が溜まるまで待ってから再開する（`START_FRAMES`。XR 側の `ScreenReceiver.java` と同じ考え方）
  - ★ **タップは ChatterAgent 自身を除く。** 全体のタップに自分の出力が入ると、BlackHole へ書いた音が端末へ戻り、さらに `remote`（タップのミュート）では会議アプリに無音が届く。自分の pid をプロセスオブジェクトへ変換して除外し、変換できなければ除外しない
  - **止め時:** 設定をオフにする・視聴者が居なくなる・BlackHole を使うアプリが居なくなる、のどれかで止める（鳴らすのをやめ、種別 4 で `on:false` を送る）。状態が変わったときだけ送る。視聴者が替わったら、伝えた状態を初期（off）へ戻す
  - **失敗:** 接続ごとに 1 回だけログに書く。映像と音の転送は止めない
- **操作:** 端末が板の中身を指す・押す・スクロールするとホストのマウスの入力として、物理キーボードを打つとホストのキーボードの入力として入れる。映像が無い間（共有していない間）に届いた操作は捨てる（キーの解放は通す）（契約は `protocol.md`「操作」。`screen/control.rs`）。設定の `screenControl`（既定はオフ）が入口。
  - **受け付ける条件:** 設定がオン・今の視聴者のフレーム・共有の対象が分かっている・`AXIsProcessTrusted()` が真（設定窓の表示と同じ。`CGPreflightPostEventAccess()` はシステム設定の切り替えを拾わない。→ [`knowledge/agent.md`](./knowledge/agent.md)）・Mac がロック中でない、の全部。そろわない操作は捨てる。許可とロックの確認は 1 秒ほど覚えておく（移動のたびには呼ばない）
  - **共有の対象:** 選んだフィルターから、ディスプレイなら `displayID`、ウインドウなら `windowID` と持ち主の pid を取る（`includedDisplays` などは macOS 15.2 以上）。ちょうど 1 つのときだけ受け、0 件・2 つ以上・引けないときは操作を受けず、共有ごとにログへ 1 回書く（macOS の共有の項目で足したウインドウはディスプレイの形で届き、`Target::Display` になる。許可が無くてまとめて映すときの操作は、そのディスプレイの座標で受ける。許可があれば分けるので、ウインドウごとの対象になる）
  - **座標:** 映像の位置を、そのときのグローバル座標（ポイント、左上原点）へ直す。ディスプレイは `CGDisplayBounds`、ウインドウは `CGWindowListCopyWindowInfo` の `kCGWindowBounds`。イベントのたびに引くので、ウインドウが動いても、ディスプレイの原点が負でも合う。映像と今の中身の縦横比が違うときは、中央に縮んで置かれる前提で、余白を指した位置を中身の端へ寄せる
  - **入れ方:** ポインタは前の状態との差から、移動・ドラッグ・押下・解放を作って `CGEventPost` する。ダブルクリックは前の押下からの時間（`NSEvent.doubleClickInterval`）と距離（`DOUBLE_CLICK_RADIUS`）で数える。スクロールはその位置へ動かしてからピクセル単位で入れ、丸めた端数は持ち越す
  - **操作の番号:** 操作の本文の `stream` から、その番号の共有の対象と大きさを引く。今の共有に無い番号は捨てる（キーの解放は通す）。ポインタの状態（`Session`）は 1 つで、前のポインタと違う番号のポインタかスクロールが届いたら、前の番号では「離れた」と同じに扱い（押されたままのボタンは前の最後の点で離し、スクロールの端数は捨てる）、新しい番号では離れた後の最初のポインタとして扱う。違う番号の離れた（種別 8）は何もしない
  - **前面へ:** 離れた（種別 8）後の最初のポインタで、共有しているウインドウを前面に出す。以降も、ポインタが届くたびに（移動は `FRONT_CHECK_INTERVAL` で間引き、押下は必ず）ウインドウが前面かを確かめ、前面でなければ出し直す。ディスプレイでは何もしない。接続の始まりは離れた状態
  - **ウインドウ単位:** 前面は「アプリが前面（`isActive`）で、その AX のフォーカスのウインドウが対象」。出すときは AX でウインドウを引き、最小化を戻して `AXRaise` し、アプリを `ActivateAllWindows` なしで前面にする（同じアプリの他の窓を引き上げない）。AX の窓と CGWindowID は非公開の `_AXUIElementGetWindow`（`dlsym` で引く）で対応づける（`screen/ax.rs`）。応答しないアプリで止まらないよう、AX の問い合わせには短い期限を付ける
  - ★ AX でウインドウを引けないとき（アクセシビリティの許可が無い・シンボルが無い・窓が AX の一覧に無い）はアプリ単位（`ActivateAllWindows`）に戻る。このときは対象の窓が奥に残りうる
  - **キー:** Linux の入力イベントのキーコードを、物理的な位置で macOS の仮想キーコードへ変えて `CGEventPost` する（`mac_key`）。Meta と左 Alt は ⌘、右 Alt は ⌥、Ctrl は ⌃（Android XR は Meta をシステムのショートカットに取ってアプリへ渡さないので、その隣の左 Alt を ⌘ にする）。JIS の ¥・ろ・かな・英数のほか、PC の変換・無変換・カタカナひらがなも、かな・英数へ入れる。PrintScreen・ScrollLock・Pause は F13〜F15。変換表に無いキーは捨てる。押されたままのキーにもう一度押下が来たらリピート（自動リピートのフラグを立てる）。修飾キーだけのリピートは入れない（Mac に直接繋いだキーボードも作らない）。受け付ける条件はマウスと同じ（新しい設定は無い）
  - **修飾:** ⇧⌃⌥⌘ の状態は押されているキーから作り、キー・マウス・スクロールのイベントに付ける（⌘クリックと⇧クリックが効く）。修飾の表は仮想キーコードから引く 1 つで、左右のビット（右 ⌥ なら `0x40`）も付ける。イベントが生成時に持つフラグは消さず、足す（→ knowledge/agent.md）。ただし fn（SecondaryFn）は、本来持つキー（矢印・Help・Home/End・PgUp/PgDn・Fwd Delete・F1〜F20）にだけ残し、ほかのキーとマウス・スクロールからは外す（生成時のフラグがホストの今の状態を引き継ぐことがあり、fn が残ると文字キーが 🌐 のショートカットになる。🌐E で絵文字と記号、🌐D で音声入力）。外したときはログに接続ごとに 1 回書く
  - **キーの前面へ:** ウインドウの共有では、キーの押下（リピートを除く）の前に、毎回キーの `stream` の共有のウインドウが前面かを確かめ、前面でなければ出し直し、前面になるまで待ってから入れる（見えていないウインドウに打ち込まないため。待ちは短い上限つき）
  - **離す:** 押されたままのボタンとキーは、接続が切れる・設定をオフにする・共有をやめる・視聴者が替わる、のどれかで解放する（ボタンは最後の点で。ロック中や未許可の間は入れない）。キーの解放は、ロック中・未許可の間でも入れる（差分なので、捨てると押されたまま残る。未許可なら OS が捨てるだけ）。キーは修飾キー以外を先に離す。ポインタの離れた（種別 8）ではキーを離さない
  - **許可が無いとき:** 押下（キーを含む）かスクロールが届いたとき、ログに共有ごとに 1 回書き、起動ごとに 1 回だけ Mac にダイアログ（「システム設定を開く」「閉じる」）を出す
- **スリープ:** ChatterAgent はスリープも自動ロックも止めない（画面共有は付随の機能）。Mac がスリープ・ロックすると配信も操作も止まるので、Mac を離れて使うときは利用者が Caffeine などで止める
- **暗くする:** 設定の `screenDim` がオンで、端末が繋がっている（承認済み）間、共有の有無にかかわらず、オンラインの全ディスプレイのガンマを `CGSetDisplayTransferByFormula`（最小値も最大値も 0）で真っ黒にする。ただしホストのメニューから始めた共有が、選ぶ画面を出している間（最初のフレームがまだ）は、その画面が見えるよう暗くしない。取得する画像はガンマの影響を受けないので、端末には普段どおり映り、ホストのキーボードとマウスも使える（ホストではカーソルも見えなくなる）。ChatterAgent が落ちたときは OS が戻す（→ [`knowledge/agent.md`](./knowledge/agent.md)「ホストの画面はガンマで黒くする」）。ディスプレイの抜き差し・スリープ明け・他のアプリのガンマの上書きに追従するため、暗くしている間は 1 秒ごとに掛け直す（`screen/dim.rs`）。端末が切れる・設定をオフにする（設定窓からも端末からも）・終了する（`stop_for_exit`）のどれかで `CGDisplayRestoreColorSyncSettings()` により戻す。掛け直しは解除と同じ鍵の中で行うので、解除の後に暗くし直すことはない。端末は設定の値を種別 17 で受け取り、種別 18 で切り替える（設定窓と同じく settings.json に保存し、その場で反映する。→ [`protocol.md`](./protocol.md)）
- **選び直し:** ストリームを作り直し、新しい hello を送る。接続は切らない。hello の前に溜まった映像は捨て、後の最初の映像はキーフレーム
- **macOS のメニューから足したウインドウ:** `didUpdateWithFilter` の `forStream` で宛先の共有を引く（`nil` ならメニューから対象を選んでいる最中の共有）。見つからなければ捨てる。ウインドウが 2 つ以上届いたとき、画面収録の許可があれば、知らせを受けた共有を自分のウインドウだけで作り直し（番号はそのまま。システムが選んだ内容を当てる前に行う）、残りを新しい番号の共有として足す（上限・重複はログに書いて足さない）。許可が無ければ届いたフィルターをそのまま当てて 1 枚にまとめて映す（ウインドウ単独のフィルターは作れない）。外すのは Control Center の「共有を停止」で、そのストリームに `-3817` が届き、通常の止まり方で閉じる（→ [`knowledge/agent.md`](./knowledge/agent.md)「macOS の共有の項目から足したウインドウは、作り直せば分けられる」）
- **大きさの変化:** ウインドウの共有では、ウインドウの大きさを `RESIZE_POLL` ごとに見て（アクセシビリティで引ければ `AXSize`、引けなければ `kCGWindowBounds`。Mission Control の間は `kCGWindowBounds` が縮小表示の大きさになるため）、収める大きさが今と違う値で 2 回続けて同じになったら、エンコーダーを作り直し、`SCStream` の設定（`updateConfiguration`）を新しい大きさに替え、hello を送る（ドラッグの途中の大きさを追わないため）。点から画素への倍率は選んだ時のまま固定。ディスプレイの共有はモードの変更に追従しない
- **端末が決める大きさ:** ウインドウの共有では、hello にウインドウの大きさ（ポイント）・変えられるか・決めた大きさを保っているか（`held`）・アプリ名・タイトルを載せ、端末が種別 16 で大きさを決める（契約は `protocol.md`「ウインドウの大きさ」。`screen/sizing.rs`）。
  - **変えられるか:** アクセシビリティの許可があり、AX でウインドウを引け、`AXSize` が書ける（`AXUIElementIsAttributeSettable`）とき。許可が無い・`_AXUIElementGetWindow` が引けないときは偽。AX がウインドウを引けない（別の Space・応答待ち）間は判定できないので、共有を始めたときは真に倒し、種別 16 を受けたときは前の値のままにして、今の大きさを決めた大きさにする（決めた大きさが無いまま返すと、端末が種別 16 を送り直し続ける）。「書けない」と答えたときだけ偽にして、決めた大きさを手放す（元の位置と大きさの記録は残す）。hello の値は共有の記録に持っておき、hello を作るときは AX を呼ばない（エンコーダーのロックの中でも作るため）
  - **当て方:** 種別 16 は別のスレッドで、最後の 1 つだけを当てる（`sizing_seq`）。最初に変える前の位置と大きさを覚え、上限（`MAX_WINDOW_POINTS`）に切り詰めた大きさで、ウインドウの中心がある画面の左上（`NSScreen.visibleFrame`。メニューバーと Dock を除く）へ、位置・大きさ・位置の順に置く（先に寄せないと、画面に収まるよう縮めるアプリがある）。読み直した実際の大きさを決めた大きさとし、映像の大きさが変わるならエンコーダーを作り直し、変わらなくても hello を送る。`NSScreen` はメインスレッドでしか引けないので、鍵を取る前にメインスレッドで引いて待つ
  - **Mac で変えられたら:** 決めた大きさから 1pt より外れた大きさが 2 回続けて同じなら、決めた大きさへ戻す（映像は作り直さない）。戻らなければ（全画面にされたなど）、その大きさを決めた大きさとし、映像を合わせて hello を送る
  - **戻す:** 共有をやめた・別の共有に替えた（ピッカーで別のものを選び直したときを含む）・視聴者が替わる・居なくなる・ChatterAgent を終了したときに、覚えた位置と大きさへ戻して記録を消す（`held` は偽になり、端末が決め直す）。同じ対象の選び直しでは戻さず、決めた大きさも保つ。終了（`RunEvent::Exit`。更新の再起動も通る）では共有そのものを止める（続けると、視聴者の応答でウインドウの大きさがまた変わる）。共有が続くなら映像を戻した大きさに合わせる。ウインドウの位置と大きさを書くのは、1 つの鍵（`sizing`）の下でだけ行う
  - ★ **ChatterAgent が落ちたときは戻らない。** 覚えた位置と大きさはプロセスの中にしか無い
- **画面から消えたとき:** ウインドウの共有では、大きさを見るのと同じ間隔で、ウインドウが画面に出ているか（`kCGWindowIsOnscreen`）も見る（最小化・隠したウインドウは `OptionIncludingWindow` では引けないので、全ウインドウの一覧から探す）。出ていなければ大きさは追わず、アプリが隠されていれば表に出し、最小化されていれば戻す（アクセシビリティ）。消えている間はフレームが来ず、板に何も映らなくなるため。最小化してもすぐ戻る。AX のウインドウの一覧にも無く、重なり順にも入っていない（非公開の `CGSWindowIsOrderedIn` が偽）ものは、閉じても捨てずに残すアプリのウインドウか、裏に回ったタブなので戻せない。2 回続けばやめる。別の Space のウインドウは、AX の一覧には無いが重なり順には入っているので続ける。アクセシビリティの許可が無い・シンボルが引けないときは、最小化と閉じたのを見分けられないので続ける（固まった板は手のひらのボタンで止められる）
- **止まったとき:** macOS のメニューから止めた、共有中のウインドウを閉じた、のどちらも利用者の操作なので、警告を出さずに共有をやめる。ストリームのエラーは、ピッカーから始めた共有では `UserStopped`、端末から始めた共有でウインドウを閉じたときは `NoCaptureSource` で届く。ウインドウの共有では、大きさを見るのと同じ間隔でウインドウが全ウインドウの一覧に居るかも見て、2 回続けて居ないか、画面に出ていないのに戻せない（下の「画面から消えたとき」）なら、閉じられたものとして同じく警告なしでやめる。それ以外で止まると固定の文言で知らせ、理由はログに書く。共有をやめたとき、待機がオンなら映像の終わり（種別 10）を送って接続を保ち、オフなら待ち受けを閉じて接続を切る
- **終了:** 子プロセスが無いので、終了の順序には入らない。プロセスと一緒に止まる
- ★ **macOS のファイアウォールが有効だと、最初の接続が確認の間待たされる**（→ [`knowledge/agent.md`](./knowledge/agent.md)）

## ログ

`~/Library/Logs/tech.sukima.chatter-agent/server.log`。server の stdout / stderr（ファイルへ直接
書かせるので、ChatterAgent が先に終わっても server は壊れない）と、ChatterAgent 自身の `[Agent]` 行が
入る。spawn のたびに 10MB を超えていたら `server.log.1` へ1世代退避する。**回すのは spawn 時だけ**
なので、長く動き続ける1回の実行は上限を超えうる。

## ログイン時に起動

メニューのチェックで切り替える。`~/Library/LaunchAgents/` に plist ができる。**その時点の実行ファイルの
場所を登録する**ので、`/Applications` へ置いてから有効にする。

## LAN に公開するとき

`config.json` の `host` を `0.0.0.0` にして LAN へ公開する場合、macOS の「ローカルネットワーク」の
許可は**server を起動したアプリ**に付く。ChatterAgent から起こしたときは ChatterAgent が対象になる
（→ [`knowledge/mascot-android-xr.md`](./knowledge/mascot-android-xr.md)「繋がらないときの症状と切り分け」）。

mDNS での広告（`_chatter-agent._tcp`。→ [`protocol.md`](./protocol.md)「発見（DNS-SD）」）も、同じ
「ローカルネットワーク」の許可の対象になる。**許可が無いと広告はループバックにしか出ず、端末からは見つからない。**
許可を付けたら server を再起動すること（許可より前に起動した server は、広告を LAN へ送れないまま動き続ける）。
`Started advertising` のログは許可が無くても出る（ciao は EPERM などの送信エラーを握りつぶす）ので、
広告が LAN に届いている証拠にはならない。確かめるには Mac で `dns-sd -B _chatter-agent._tcp local.` を引き、
`if` 欄に Wi-Fi のインターフェース番号（`ifconfig -v en0` の `index`）が出ているかを見る。`1`（ループバック）だけなら届いていない。

★ **「ローカルネットワーク」の許可は署名の識別子で引かれる。ChatterAgent はバンドルごと署名する**（開発ビルドは ad-hoc で `tauri.conf.json` の
`bundle.macOS.signingIdentity: "-"`、release は自己署名の証明書。→ [`release.md`](./release.md)「コード署名の証明書」）。
どちらでも識別子がバンドル ID（`tech.sukima.chatter-agent`）になり、
ビルドし直しても同じ許可が効く（置き場所を変えると、macOS によっては聞き直される）。外すと識別子はリンカが付ける `chatter_agent_app-<ハッシュ>` になり、
許可が最初に許可したビルドの**パス**に紐づく。別のパスのビルドは、一覧で「オン」に見えたまま黙って拒否され、
ダイアログも出ない（→ [`knowledge/agent.md`](./knowledge/agent.md)）。識別子は `codesign -dv ChatterAgent.app` の
`Identifier` で確かめる。

★ **一度「許可しない」を選ぶと、置き場所に関係なくどのビルドもダイアログ無しで拒否される**（一覧では「オフ」に見える）。
戻すには、システム設定 → プライバシーとセキュリティ → ローカルネットワーク で ChatterAgent を手でオンにする。

## 制約

- ★ **ChatterAgent がメニューの「終了」やログアウト（quit の Apple Event）以外で終わると server と player が残る。**
  `kill` の SIGTERM や強制終了がこれに当たる（マスコットも終了しない）。次に起動した ChatterAgent からは「外で動いている」に見える
  （→ [`knowledge/agent.md`](./knowledge/agent.md)）
- **Windows は未対応。** 停止が穏当でなく（server の後始末が走らない）、環境の解決もしない
