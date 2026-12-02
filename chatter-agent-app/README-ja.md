# chatter-agent-app

[English](./README.md) | **日本語**

ChatterAgent（Tauri）。メニューバー常駐でサーバーを起動・停止し、設定パネルを持ちます。

全体像（仕組み・現在の状態・導入）は[ルートの README](../README-ja.md)を見てください。

## ビルド

**コマンドはリポジトリのルートから実行します。**

### 前提

- **Node 24.11 以上** —— [ルートの README](../README-ja.md) の「ビルド」の前提と同じです
- **Bun**（`mise.toml` で固定しています）—— ChatterAgent をビルドするとき（core を1本の実行ファイルにして同梱します）
- **Rust**（`chatter-agent-app/mise.toml` で固定しています）—— ChatterAgent をビルドするとき

### ChatterAgent（macOS）

```bash
(cd core && npm install)
cd chatter-agent-app
npm install
npm run build      # core を Bun で compile → build/ChatterAgent.app
```

サーバーの起動・停止と設定パネルを受け持つメニューバー常駐アプリです。サーバーとプレーヤーはアプリに同梱されます。使い方は「実行」の「サーバー」にあります。

## 実行

**コマンドはリポジトリのルートから実行します。**

### サーバー

macOS では、メニューバー常駐アプリ **ChatterAgent** を開くとサーバーが起動します（Releases のもの、または「ビルド」で作った
`chatter-agent-app/build/ChatterAgent.app`）。同梱のサーバーをログインシェルと同じ環境で起こし、起動・停止・再起動も任せられます。
メニューの「設定…」から、サーバーの設定とマスコットの設定（モデル・大きさ・音量・モーションなど）を変えられます。マスコットを右クリックするか、Finder などから ChatterAgent を開き直しても、設定窓が前面に出ます。

ターミナルから手で起こすこともできます。サーバーは同時に1つしか動かないので、先に ChatterAgent のメニュー「終了」を選びます
（ChatterAgent は「外で動いている」と表示するだけで、手を出しません）。

```bash
/Applications/ChatterAgent.app/Contents/MacOS/chatter-agent server
```

メニューの「マスコットを表示 / 隠す」と「ミュート」で、繋ぐクライアントも切り替わります。表示中は macOS アプリ、
隠している間は CLI プレーヤーで声だけを鳴らし、隠してミュートしているときは何も繋ぎません（2つを同時に繋ぐと
二重に鳴るので、ChatterAgent がどちらか一方だけを動かします）。macOS アプリは `/Applications` →
`~/Applications` → `chatter-mascot/Build` の順に `ChatterMascot.app` を探します。ショートカット
（既定は ⌃⌥M がミュート、⌃⌥H が表示切替。登録するのは ChatterAgent だけです）でも操作できます。詳細は [`docs/agent.md`](../docs/agent.md)。

### 画面共有（XR）

メニューの「画面を共有…」で、Mac の画面かウインドウを、XR の空間に浮かぶウインドウとして映します（macOS 14 以上）。初めての端末が繋ぐと、Mac に許可のダイアログ、
端末に確認コードが出るので、同じコードなら許可します。許可した端末は設定窓の「画面共有」で解除できます。画面は TLS で暗号化して、
許可した端末にだけ送ります。設定窓の「画面共有」の「共有していない間も端末と繋ぐ」をオンにすると、共有していなくても端末と繋がったままになります（既定はオフ）。オンの間は、端末の手のひらのメニューから Mac のアプリを選んで、共有を始めることもできます（画面収録の許可が要ります。許可は ChatterAgent を開き直すと反映されます）。ウインドウの共有は、ウインドウの大きさを変えても繋ぎ直さずに追います。macOS のファイアウォールを有効にしていると、最初の接続で受信の許可を求められます。

Mac で鳴っている音も端末へ送れます（macOS 14.2 以上）。設定窓の「画面共有」の「ホストから再生される音」で、送らない・端末だけで鳴らす（既定）・両方で鳴らす、を選べます。「端末だけで鳴らす」では、端末が繋がっている間は Mac から音が出ませんが、切れると Mac で鳴ります。Mac をミュートしていても端末では鳴り、大きさは端末の音量で決まるので、Mac はミュートしておくと確実です。
初めて送るときに、システムオーディオ録音の許可を求められます。

端末のマイクを Mac の会議アプリ（Zoom・Meet など）で使うこともできます（macOS 14.2 以上）。[BlackHole](https://github.com/ExistentialAudio/BlackHole) を自分で入れてください（`brew install blackhole-2ch`、または配布ページのインストーラー。ChatterAgent には同梱しません）。入れたら Mac を再起動します。設定窓の「画面共有」で「端末のマイクをホストに転送」をオンにし、会議アプリのマイクに BlackHole を選びます。端末が繋がっていて、会議アプリが BlackHole を使っている間だけ、マイクの音が届きます。

端末から Mac を操作することもできます（macOS 15.2 以上）。端末で映っている画面を指す・つまむ・スクロールすると Mac のマウスとして、端末につないだ物理キーボードを打つと Mac のキーボードとして入ります（送り先は Mac の前面のアプリです）。既定ではオフです。設定窓の「画面共有」の「端末からホストを操作」をオンにし、「デバイスの制御とデータへのアクセス」の許可を与えてください。許可が無い間は、端末からの操作は捨てられます。XREAL Aura では ⌘ の位置のキーをシステムが使うため、端末のキーボードの左 ⌥ が Mac の ⌘ になります（⌥ は右 ⌥ で打ちます）。Mac がスリープすると配信と操作が止まります。Mac の前を離れて使うときは、Caffeine などでスリープを止めてください。

### 更新

Releases の新しい版を、起動時と6時間ごとに GitHub へ問い合わせて探します（設定窓の「Chatter Agent について」で切れます）。
見つかるとメニューが「アップデートがあります…」に変わり、選ぶとダウンロード・署名の確認・入れ替え・再起動までを行います
（マスコットも `/Applications` か `~/Applications` のものを入れ替えます）。切っていても「アップデートを確認…」は使えます。
手元でビルドした版（`0.0.0-dev`）は対象外です。

## 開発

**コマンドはリポジトリのルートから実行します。**

```bash
cd chatter-agent-app/src-tauri
cargo fmt --check && cargo clippy --all-targets -- -D warnings && cargo test
cd .. && npm run build:web && npm test   # 設定窓（tsc + vite build、node --test）
npm run build            # → ChatterAgent.app
```
