use super::*;

impl Client {
    pub fn tray_command(&mut self, id: i32) {
        match id {
            2 if self.ui.get_loading() || self.writing.loading => self.pending_compose = true,
            2 if !self.ui.get_signing() && !self.ui.get_sending() => {
                if self.ui.get_quick() {
                    self.expand_editor();
                } else if !self.drafting() {
                    self.action("compose");
                }
            }
            3 if !self.drafting() && !self.ui.get_busy() => self.action("refresh"),
            4 => self.action("quit"),
            _ => {}
        }
    }
    pub fn focus_sync(&mut self) {
        if self.last_check.elapsed().as_secs() < 15
            || self.changes.filing(&self.id)
            || self.ui.get_demo()
            || self.ui.get_loading()
            || self.ui.get_busy()
            || self.ui.get_signing()
            || self.drafting()
            || self.ui.get_changing()
            || self.writing.loading
            || self.search.running()
            || self.ui.get_auth_error()
        {
            return;
        }
        self.last_check = std::time::Instant::now();
        self.request(json!({"op":"health"}));
        if self.folder.is_empty() || self.last_folders.elapsed().as_secs() >= 120 {
            self.sync_tree();
            self.sync_others();
        }
        if !self.folder.is_empty() {
            self.page("poll");
        }
    }
    fn cancel(&mut self) {
        if !self.ui.get_overlay().is_empty() {
            self.ui.set_overlay("".into());
            return;
        }
        if self.ui.get_panel() == "appearance-toolbar" {
            self.popup("appearance");
            return;
        }
        if matches!(self.ui.get_panel().as_str(), "image-menu" | "privacy" | "more-actions" | "toolbar") {
            self.popup("");
            if self.ui.get_quick() {
                self.ui.invoke_start_quick();
            }
            return;
        }
        if self.ui.get_panel() == "search-options" {
            self.ui.set_query(self.query.clone().into());
            self.criteria_ui();
        }
        if self.ui.get_signing() {
            self.request(json!({"op":"cancelLogin"}));
        }
        if self.drafting() {
            self.edit("cancel", "");
            return;
        }
        if self.desk.restore_editor {
            self.desk.restore_editor = false;
            let sender = self.writing.sender.clone();
            let mode = self.writing.mode.clone();
            let original = self.writing.subject_id.clone();
            let sign = std::mem::take(&mut self.writing.previous);
            self.start_draft(sender, &mode, &original, false);
            self.writing.previous = sign;
        } else {
            self.popup("");
        }
    }
    fn toggle_focus(&mut self) {
        if self.selected.is_empty() {
            return;
        }
        if !self.ui.get_in_split() {
            self.preference("layout", json!("side"));
        } else {
            self.ui.set_hide_list(!self.ui.get_hide_list());
        }
        self.selection(true);
    }
    fn key_command(&mut self, shift: bool, ch: &str) {
        let cmd = match (shift, ch.to_ascii_lowercase().as_str()) {
            (true, "f") => "forward",
            (true, "r") => "replyAll",
            (true, "u") => {
                if self.ui.get_showing_list() {
                    self.filter_by(if self.browse.filter == "Unread" {
                        "All"
                    } else {
                        "Unread"
                    });
                }
                return;
            }
            (false, "v") => "layout",
            (false, "c") => "compact",
            (false, "j") => "next",
            (false, "k") => "prev",
            (false, "a" | "e") => "archive",
            (false, "u") => "read",
            (false, "m") => "move-to",
            (false, "f" | "s") => "star",
            (false, "p") => "pin",
            (false, "r") => "reply",
            (_, "?") => "shortcuts",
            _ => return,
        };
        self.action(cmd);
    }
    pub fn action(&mut self, command: &str) {
        let (kind, arg) = command.split_once(':').unwrap_or((command, ""));
        let n = index(arg);
        let panel = self.ui.get_panel();
        if kind == "stop-upload" && self.ui.get_can_stop_upload() {
            if let Some(seq) = self.latest.get("compose").copied() {
                self.writing.stopping = true;
                self.ui.set_can_stop_upload(false);
                self.ui.set_upload_status("Stopping upload…".into());
                self.request(json!({"op":"cancelUpload","account":self.writing.sender,"key":seq.to_string()}));
            }
            return;
        }
        if kind == "quit" {
            if self.close() {
                let _ = slint::quit_event_loop();
            }
            return;
        }
        if self.browse.batch.is_some() && !matches!(kind, "dismiss" | "search") {
            if kind == "clear-picks" {
                self.stop_batch();
            }
            return;
        }
        if (self.ui.get_loading()
            || self.ui.get_deleting()
            || self.ui.get_updating()
            || self.ui.get_sending())
            && kind != "dismiss"
        {
            return;
        }
        if self.writing.loading && kind != "dismiss" {
            return;
        }
        if kind == "cancel" {
            self.cancel();
            return;
        }
        if kind == "cancel-overlay" {
            let link = self.ui.get_overlay() == "insert-link";
            self.ui.set_overlay("".into());
            if link { self.ui.invoke_focus_editor(); }
            return;
        }
        if kind == "confirm" && self.ui.get_overlay() == "confirm" {
            self.confirmed();
            return;
        }
        if self.ui.get_signing() {
            return;
        }
        if !self.ui.get_overlay().is_empty()
            && matches!(
                kind,
                "send" | "send-archive" | "save" | "discard" | "attach"
            )
        {
            return;
        }
        if self.drafting()
            && matches!(
                kind,
                "typed"
                    | "copies"
                    | "attach"
                    | "remove"
                    | "no-files"
                    | "discard"
                    | "send"
                    | "send-archive"
                    | "save"
                    | "expand-editor"
                    | "choose-from"
                    | "choose-signature"
                    | "use-sign"
                    | "edit-signatures"
                    | "edit-sender"
                    | "from"
            )
        {
            self.edit(kind, arg);
            return;
        }
        if panel == "compose" {
            return;
        }
        if matches!(kind, "key" | "shift") {
            self.key_command(kind == "shift", arg);
            return;
        }
        let unrelated = matches!(kind, "pin" | "read" | "star" | "archive")
            && n < self.items.len()
            && s(&self.items[n], "id") != self.selected;
        if self.ui.get_quick()
            && !unrelated
            && !matches!(
                kind,
                "dismiss"
                    | "save-width"
                    | "download"
                    | "quick"
                    | "reply"
                    | "refresh"
                    | "undo"
                    | "privacy"
                    | "more-actions"
                    | "toolbar"
                    | "toolbar-toggle"
                    | "image-menu"
                    | "load-images"
                    | "retry-images"
                    | "allow-images"
                    | "forget-images"
            )
        {
            self.finish_then(command);
            return;
        }
        if self.ui.get_changing()
            && matches!(
                kind,
                "go" | "account"
                    | "apply-search"
                    | "clear-search"
                    | "with-files"
                    | "search-tab"
                    | "confirm-disconnect"
                    | "undo"
            )
        {
            return;
        }
        if panel == "more-actions" || panel == "filters" {
            self.popup("");
        }
        match kind {
            "range" | "toggle-row" | "add-range" | "select-all" => self.pick_rows(kind, n),
            "clear-picks" => self.clear_picks(),
            "range-up" | "range-down" => self.extend_rows(kind == "range-down"),
            "reveal" if n < self.items.len() => self.reveal(n),
            "favorite-current" if self.ui.get_folder() >= 0 => {
                self.navigation(
                    "favorite",
                    &format!("{}:{}", self.active_index(), self.ui.get_folder()),
                );
            }
            "stop-advance" => {
                self.browse.advance = None;
                self.next_after_page = None;
            }
            "go" | "favorite" | "rename" | "folder-save" | "custom" | "expand-account"
            | "move-folder" | "unpin-missing" | "raise" | "lower" => self.navigation(kind, arg),
            "edit-account" if n < self.accounts.len() => self.settings("settings", n),
            "account" if n < self.accounts.len() => {
                let id = self.account_at(n).to_owned();
                if id == self.id {
                    self.popup("");
                } else {
                    self.switch(id, String::new());
                }
            }
            "dismiss" => self.notice(""),
            "view-folder" if self.ui.get_view_folder() => {
                let dest = self.browse.relocated.clone();
                self.notice("");
                self.choose_folder(dest);
            }
            "toolbar" => self.popup(if panel == "appearance" { "appearance-toolbar" } else { "toolbar" }),
            "toolbar-toggle" if matches!(panel.as_str(), "toolbar" | "appearance-toolbar") => {
                self.change_toolbar(arg);
            }
            "image-menu" if self.ui.get_ready() => self.popup(kind),
            "privacy" => {
                self.popup(kind);
                self.request(json!({"op":"health"}));
            }
            "load-images" | "retry-images"
                if self.ui.get_ready()
                    && self.ui.get_can_load_direct()
                    && (kind == "load-images" && self.ui.get_image_route() == "vpn"
                        || kind == "retry-images"
                            && !self.ui.get_images_pending()
                            && (self.ui.get_images_missing()
                                || !self.ui.get_image_alert().is_empty()))
                    && !self.ui.get_opening()
                    && matches!(panel.as_str(), "" | "privacy" | "image-menu") =>
            {
                self.popup("");
                let direct = kind == "load-images" && self.ui.get_image_route() == "vpn";
                self.load_images(true, if direct { "once" } else { "retry" });
            }
            "allow-images" => self.image_rule(true),
            "forget-images" => self.image_rule(false),
            "accounts" | "filters" | "more-actions" | "details" => self.popup(kind),
            "refresh" => {
                if !self.ui.get_busy() {
                    if !self.ui.get_can_undo() {
                        self.notice("");
                    }
                    self.last_check = std::time::Instant::now();
                    self.sync_tree();
                    self.sync_others();
                    self.page("list");
                    self.request(json!({"op":"drafts"}));
                }
            }
            "apply-search" | "search-options" | "search-scope" | "search-files"
            | "clear-search" | "with-files" | "search-accounts" | "search-tab" => {
                self.search_action(kind, arg)
            }
            "filter" => self.filter_by(arg),
            "more" => self.page("more"),
            "begin-search" => {
                if !self.ui.get_showing_list() {
                    self.unselect();
                }
                self.ui.invoke_begin_search();
            }
            "search" => {
                self.search
                    .start(TimerMode::SingleShot, Duration::from_millis(325), || {
                        crate::with_client(Client::find)
                    });
            }
            "find" => self.find(),
            "open" | "expand" => {
                self.open(n, false);
                if kind == "expand" && self.ui.get_split() {
                    self.ui.set_hide_list(true);
                }
            }
            "focus" => self.toggle_focus(),
            "enter" => {
                if !self.selected.is_empty() {
                    self.toggle_focus();
                } else if let Some(i) = self.focused().or_else(|| self.visible.first().copied()) {
                    self.open(i, true);
                }
            }
            "back" if self.ui.get_hide_list() && self.ui.get_in_split() => {
                self.ui.set_hide_list(false);
                self.selection(true);
            }
            "back" | "unselect" => self.unselect(),
            "prev" | "next" | "down-row" | "up-row" => {
                self.navigate(matches!(kind, "next" | "down-row"), kind.ends_with("-row"))
            }
            "pin" if self.browse.picks.active() => self.change_picks("pin", ""),
            "pin" => self.toggle_pin((!arg.is_empty()).then_some(n)),
            "read" | "star" | "archive" | "trash" => {
                self.change(kind, (!arg.is_empty()).then_some(n), "")
            }
            "report-junk" if self.ui.get_ready() && self.ui.get_mail().can_report => {
                self.change("report", None, "");
            }
            "undo" => self.undo(),
            "move-to" if self.browse.picks.active() => {
                self.folders();
                self.popup("move-to");
            }
            "reply" | "replyAll" | "forward" | "quick" if self.browse.picks.active() => {}
            "move-to" | "reply" | "replyAll" | "forward" | "quick" => {
                if self.selected.is_empty()
                    && let Some(i) = self.focused()
                {
                    self.browse.pending_action = kind.into();
                    self.open(i, true);
                } else if self.ui.get_ready() {
                    if kind == "move-to" {
                        self.folders();
                        self.popup("move-to");
                    } else {
                        self.compose(kind);
                    }
                }
            }
            "compose" => {
                if self.id.is_empty() {
                    self.connect("");
                } else {
                    self.compose("new");
                }
            }
            "compose-from" => self.start_draft(self.account_at(n).to_owned(), "new", "", false),
            "drafts" | "resume" | "drop" => self.draft_action(kind, n),
            "simple" | "original" | "quotes" => self.render_mode(kind),
            "copy-body" => {
                self.popup("copy");
                self.ui.set_copy_text(s(&self.view, "text").into());
            }
            "copied" => {
                self.popup("");
                self.notice("Message text copied.");
            }
            "retry" => {
                self.popup("");
                self.load(false);
            }
            "download" => self.attachment(n),
            "link" => self.follow(n),
            "outlook" => self.outlook(),
            "open-link" if panel == "link" => {
                let url = std::mem::take(&mut self.link);
                self.popup("");
                if !transport::visit(&url) {
                    self.notice("The link could not be opened.");
                }
            }
            "hide-update" => {
                self.desk.dismissed_release = self.ui.get_release_version().to_string();
                self.ui.set_show_update(false);
            }
            "check" | "download-update" | "install" if panel == "updates" => {
                if kind == "install" && !self.changes.is_empty() {
                    self.ui.set_update_text("Finish saving mailbox changes before restarting.".into());
                    return;
                }
                if self.ui.get_update_checking() || self.download || self.ui.get_changing() {
                    return;
                }
                if kind == "check" {
                    self.check_for_updates("manual");
                    return;
                }
                if kind == "download-update" {
                    self.desk.dismissed_release.clear();
                }
                let op = if kind == "install" {
                    "installUpdate"
                } else {
                    "stageUpdate"
                };
                self.ui.set_update_checking(kind != "install");
                self.ui.set_updating(kind == "install");
                self.ui.set_update_text(
                    match kind {
                        "install" => "Preparing to restart…",
                        _ => "Downloading and verifying…",
                    }
                    .into(),
                );
                self.request(json!({"op":op,"key":self.ui.get_release_version().as_str()}));
            }
            _ => self.setting(kind, arg),
        }
    }
}
