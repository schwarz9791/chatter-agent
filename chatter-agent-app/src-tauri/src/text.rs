//! 日英の文言。言語ごとに全項目を持つ構造体にして、訳し漏れをコンパイルで検出する。

use crate::server::{ExitInfo, Fail, Status};

pub struct Text {
    status_prefix: &'static str,
    starting: &'static str,
    running: fn(u32) -> String,
    stopping: &'static str,
    stopped: &'static str,
    crashed_code: fn(i32) -> String,
    crashed_signal: fn(i32) -> String,
    crashed_unknown: &'static str,
    external: fn(u32) -> String,
    cannot_prefix: &'static str,
    no_core: &'static str,
    pub dev_core_dir: &'static str,
    no_dist: &'static str,
    no_node_modules: &'static str,
    env: &'static str,
    node_missing: &'static str,
    spawn_failed: fn(&str) -> String,
    pub restart: &'static str,
    pub start: &'static str,
    pub open_log: &'static str,
    pub settings: &'static str,
    pub settings_title: &'static str,
    pub pairing: &'static str,
    pub pairing_title: &'static str,
    pub screen_share: &'static str,
    pub screen_stop: &'static str,
    pub screen_device_none: &'static str,
    screen_device_connected: fn(&str) -> String,
    screen_device_viewing: fn(&str) -> String,
    pub screen_title: &'static str,
    pub screen_no_server: &'static str,
    screen_bind_failed: fn(&str) -> String,
    pub screen_failed: &'static str,
    pub screen_unsupported_host: &'static str,
    screen_confirm: fn(&str, &str) -> String,
    pub screen_allow: &'static str,
    pub screen_deny: &'static str,
    pub screen_control_needs_access: &'static str,
    pub screen_list_needs_permission: &'static str,
    pub screen_confirm_control: &'static str,
    pub screen_open_settings: &'static str,
    pub screen_close: &'static str,
    pub autostart: &'static str,
    pub quit: &'static str,
    pub mute: &'static str,
    pub show_mascot: &'static str,
    pub hide_mascot: &'static str,
    pub mascot_unavailable_title: &'static str,
    mascot_not_found: fn(&str) -> String,
    mascot_launch_failed: fn(&str) -> String,
    pub update_check: &'static str,
    pub update_available: &'static str,
    pub update_checking: &'static str,
    pub updating: &'static str,
    pub update_title: &'static str,
    pub update_up_to_date: &'static str,
    pub update_ok: &'static str,
    pub update_cancel: &'static str,
    update_prompt: fn(&str, bool) -> String,
    update_check_failed: fn(&str) -> String,
    update_failed: fn(&str) -> String,
    mascot_update_failed: fn(&str) -> String,
    pub update_translocated: &'static str,
}

pub const JA: Text = Text {
    status_prefix: "サーバー: ",
    starting: "起動中…",
    running: |pid| format!("起動中（pid {pid}）"),
    stopping: "停止中…",
    stopped: "停止",
    crashed_code: |c| format!("異常終了（終了コード {c}）"),
    crashed_signal: |s| format!("異常終了（シグナル {s}）"),
    crashed_unknown: "異常終了",
    external: |pid| format!("外で動いている（pid {pid}）"),
    cannot_prefix: "起動できません: ",
    no_core: "同梱の chatter-agent が無い（開発時は devCoreDir を設定）",
    dev_core_dir: "（devCoreDir）",
    no_dist: "dist が無い（core で npm run build）",
    no_node_modules: "node_modules が無い（core で npm install）",
    env: "ログインシェルから環境を取得できません",
    node_missing: "node が見つかりません",
    spawn_failed: |e| format!("起動に失敗（{e}）"),
    restart: "サーバーを再起動",
    start: "サーバーを起動",
    open_log: "ログを開く",
    settings: "設定…",
    settings_title: "Chatter Agent 設定",
    pairing: "Android とペアリング…",
    pairing_title: "Android とペアリング",
    screen_share: "画面を共有…",
    screen_stop: "画面の共有を止める",
    screen_device_none: "端末: 未接続",
    screen_device_connected: |ip| format!("端末: {ip} と接続中"),
    screen_device_viewing: |ip| format!("端末: {ip} が表示中"),
    screen_title: "画面の共有",
    screen_no_server: "サーバーに繋がらないため、画面を共有できません。",
    screen_bind_failed: |e| format!("画面の共有を始められません。\n\n{e}"),
    screen_failed: "画面の共有が終了しました。",
    screen_unsupported_host: "host が LAN の特定アドレスのため、画面を共有できません。host を 0.0.0.0 にしてください。",
    screen_confirm: |ip, code| format!("{ip} の端末が、このホストへの接続を求めています。\n\n確認コード: {code}\n\n許可すると、共有している画面とホストから再生される音がこの端末に届き、端末のマイクをホストに転送できるようになります。端末に出ているコードと同じときだけ許可してください。"),
    screen_allow: "許可",
    screen_deny: "拒否",
    screen_control_needs_access: "端末からホストを操作しようとしましたが、ChatterAgent に「デバイスの制御とデータへのアクセス」の許可がないため、操作を入れられません。\n\nシステム設定の一覧の「+」で ChatterAgent を足し、オンにしてください。オンに見えるのに許可されていないときは、その行を「−」で外してから足し直してください。",
    screen_list_needs_permission: "端末から共有するウインドウを選ぼうとしましたが、ChatterAgent に「画面収録」の許可がないため、一覧を渡せません。\n\nシステム設定で ChatterAgent をオンにしてください。許可は、ChatterAgent を終了して開き直すと反映されます。",
    screen_confirm_control: "「端末からホストを操作」がオンなので、許可するとこの端末からホストを操作できます。",
    screen_open_settings: "システム設定を開く",
    screen_close: "閉じる",
    autostart: "ログイン時に起動",
    quit: "終了",
    mute: "ミュート",
    show_mascot: "マスコットを表示",
    hide_mascot: "マスコットを隠す",
    mascot_unavailable_title: "マスコットを表示できません",
    mascot_not_found: |places| {
        format!("ChatterMascot.app が見つかりません。探した場所:\n{places}\n\nマスコットは隠したままにします。")
    },
    mascot_launch_failed: |e| {
        format!("ChatterMascot.app を起動できません（{e}）。\n\nマスコットは隠したままにします。")
    },
    update_check: "アップデートを確認…",
    update_available: "アップデートがあります…",
    update_checking: "確認中…",
    updating: "更新中…",
    update_title: "アップデート",
    update_up_to_date: "最新の版です。",
    update_ok: "更新",
    update_cancel: "キャンセル",
    update_prompt: |lines, agent| {
        let effect = if agent {
            "ChatterAgent は再起動します"
        } else {
            "マスコットを一度閉じて開き直します"
        };
        format!("新しい版があります。\n\n{lines}\n\n入れ替えの間は読み上げが止まり、{effect}。更新しますか？")
    },
    update_check_failed: |e| format!("アップデートを確認できません。\n\n{e}"),
    update_failed: |e| format!("更新できませんでした。\n\n{e}"),
    mascot_update_failed: |e| {
        format!("マスコットを更新できませんでした。ChatterAgent の更新は続けます。\n\n{e}")
    },
    update_translocated: "ChatterAgent が隔離された一時的な場所（App Translocation）から動いているため、自分を更新できません。\n\nダウンロードしたときの印が残っています。ターミナルで次を実行してから、ChatterAgent を終了して開き直してください（別の場所に置いているなら、パスをその場所に読み替えてください）。\n\nxattr -dr com.apple.quarantine /Applications/ChatterAgent.app",
};

pub const EN: Text = Text {
    status_prefix: "Server: ",
    starting: "Starting…",
    running: |pid| format!("Running (pid {pid})"),
    stopping: "Stopping…",
    stopped: "Stopped",
    crashed_code: |c| format!("Crashed (exit code {c})"),
    crashed_signal: |s| format!("Crashed (signal {s})"),
    crashed_unknown: "Crashed",
    external: |pid| format!("Running outside Chatter Agent (pid {pid})"),
    cannot_prefix: "Cannot start: ",
    no_core: "the bundled chatter-agent is missing (set devCoreDir for development)",
    dev_core_dir: " (devCoreDir)",
    no_dist: "dist is missing (run npm run build in core)",
    no_node_modules: "node_modules is missing (run npm install in core)",
    env: "could not get the environment from the login shell",
    node_missing: "node not found",
    spawn_failed: |e| format!("failed to spawn ({e})"),
    restart: "Restart Server",
    start: "Start Server",
    open_log: "Open Log",
    settings: "Settings…",
    settings_title: "Chatter Agent Settings",
    pairing: "Pair with Android…",
    pairing_title: "Pair with Android",
    screen_share: "Share Screen…",
    screen_stop: "Stop Sharing Screen",
    screen_device_none: "Device: Not connected",
    screen_device_connected: |ip| format!("Device: {ip} connected"),
    screen_device_viewing: |ip| format!("Device: {ip} viewing"),
    screen_title: "Screen Sharing",
    screen_no_server: "Cannot share the screen because the server is not responding.",
    screen_bind_failed: |e| format!("Could not start sharing the screen.\n\n{e}"),
    screen_failed: "Screen sharing ended.",
    screen_unsupported_host: "Cannot share the screen because host is set to a specific LAN address. Set host to 0.0.0.0.",
    screen_confirm: |ip, code| format!("The device at {ip} wants to connect to this host.\n\nConfirmation code: {code}\n\nAllowing it delivers the shared screen and the sound played on the host to this device, and lets the host use the device's microphone. Allow it only if the device shows the same code."),
    screen_allow: "Allow",
    screen_deny: "Deny",
    screen_control_needs_access: "The device tried to control the host, but ChatterAgent is not allowed “Device Control and Data Access”, so the input cannot be sent.\n\nIn the list in System Settings, add ChatterAgent with “+” and turn it on. If it looks on but shows as not allowed, remove the row with “−” and add it again.",
    screen_list_needs_permission: "The device tried to choose a window to share, but ChatterAgent is not allowed “Screen Recording”, so the list cannot be sent.\n\nTurn on ChatterAgent in System Settings. The permission takes effect after you quit and reopen ChatterAgent.",
    screen_confirm_control: "“Control the host from the device” is on, so allowing it also lets this device control the host.",
    screen_open_settings: "Open System Settings",
    screen_close: "Close",
    autostart: "Launch at Login",
    quit: "Quit",
    mute: "Mute",
    show_mascot: "Show Mascot",
    hide_mascot: "Hide Mascot",
    mascot_unavailable_title: "Cannot Show the Mascot",
    mascot_not_found: |places| {
        format!("ChatterMascot.app was not found. Searched:\n{places}\n\nThe mascot stays hidden.")
    },
    mascot_launch_failed: |e| {
        format!("Could not launch ChatterMascot.app ({e}).\n\nThe mascot stays hidden.")
    },
    update_check: "Check for Updates…",
    update_available: "Update Available…",
    update_checking: "Checking…",
    updating: "Updating…",
    update_title: "Update",
    update_up_to_date: "You are up to date.",
    update_ok: "Update",
    update_cancel: "Cancel",
    update_prompt: |lines, agent| {
        let effect = if agent {
            "ChatterAgent restarts"
        } else {
            "the mascot is closed and reopened"
        };
        format!("New versions are available.\n\n{lines}\n\nSpeech stops while the apps are replaced, and {effect}. Update now?")
    },
    update_check_failed: |e| format!("Could not check for updates.\n\n{e}"),
    update_failed: |e| format!("The update failed.\n\n{e}"),
    mascot_update_failed: |e| {
        format!("Could not update the mascot. Continuing with the ChatterAgent update.\n\n{e}")
    },
    update_translocated: "ChatterAgent is running from a temporary isolated location (App Translocation) and cannot update itself.\n\nThe download mark is still on the app. Run the following in Terminal (replace the path if the app is installed elsewhere), then quit ChatterAgent and open it again.\n\nxattr -dr com.apple.quarantine /Applications/ChatterAgent.app",
};

/// OS のロケールが `ja` で始まるか。
pub fn is_ja() -> bool {
    sys_locale::get_locale().is_some_and(|l| l.starts_with("ja"))
}

pub fn current() -> &'static Text {
    if is_ja() {
        &JA
    } else {
        &EN
    }
}

/// 画面の言語。WKWebView の `navigator.language` はアプリのローカライズに引かれて OS と食い違いうる。
#[tauri::command]
pub fn lang() -> &'static str {
    if is_ja() {
        "ja"
    } else {
        "en"
    }
}

impl Text {
    /// 起動できない理由（「起動できません: …」）。
    pub fn cannot(&self, f: &Fail) -> String {
        let reason = match f {
            Fail::NoCore => self.no_core.into(),
            Fail::NoDist => self.no_dist.into(),
            Fail::NoNodeModules => self.no_node_modules.into(),
            Fail::Env => self.env.into(),
            Fail::NodeMissing => self.node_missing.into(),
            Fail::SpawnFailed(e) => (self.spawn_failed)(e),
        };
        format!("{}{reason}", self.cannot_prefix)
    }

    pub fn mascot_not_found(&self, places: &str) -> String {
        (self.mascot_not_found)(places)
    }

    pub fn screen_device_connected(&self, ip: &str) -> String {
        (self.screen_device_connected)(ip)
    }

    pub fn screen_device_viewing(&self, ip: &str) -> String {
        (self.screen_device_viewing)(ip)
    }

    pub fn screen_bind_failed(&self, e: &str) -> String {
        (self.screen_bind_failed)(e)
    }

    pub fn screen_confirm(&self, ip: &str, code: &str) -> String {
        (self.screen_confirm)(ip, code)
    }

    pub fn mascot_launch_failed(&self, e: &str) -> String {
        (self.mascot_launch_failed)(e)
    }

    /// `agent` は ChatterAgent 自身を入れ替えるか。
    pub fn update_prompt(&self, lines: &str, agent: bool) -> String {
        (self.update_prompt)(lines, agent)
    }

    pub fn update_check_failed(&self, e: &str) -> String {
        (self.update_check_failed)(e)
    }

    pub fn update_failed(&self, e: &str) -> String {
        (self.update_failed)(e)
    }

    pub fn mascot_update_failed(&self, e: &str) -> String {
        (self.mascot_update_failed)(e)
    }

    /// 状態欄の文言（「サーバー: …」）。
    pub fn status(&self, s: &Status) -> String {
        let body = match s {
            Status::Starting => self.starting.into(),
            Status::Running(pid) => (self.running)(*pid),
            Status::Stopping => self.stopping.into(),
            Status::Stopped => self.stopped.into(),
            Status::Crashed(ExitInfo::Code(c)) => (self.crashed_code)(*c),
            Status::Crashed(ExitInfo::Signal(sig)) => (self.crashed_signal)(*sig),
            Status::Crashed(ExitInfo::Unknown) => self.crashed_unknown.into(),
            Status::External(pid) => (self.external)(*pid),
            Status::Cannot(f) => self.cannot(f),
        };
        format!("{}{body}", self.status_prefix)
    }
}
