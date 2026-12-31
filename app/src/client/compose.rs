use super::*;

impl Client {
    pub(super) fn drafting(&self) -> bool {
        self.ui.get_panel() == "compose" || self.ui.get_quick()
    }
    pub(super) fn compose(&mut self, action: &str) {
        let mode = if action == "quick" { "reply" } else { action };
        if self.id.is_empty()
            || !self.ui.get_draft_ready()
            || self.ui.get_sending()
            || self.writing.loading
        {
            return;
        }
        if mode != "new" && (!self.ui.get_ready() || self.ui.get_draft_mail()) {
            return;
        }
        if self.ui.get_quick() && mode == "reply" {
            self.expand_editor();
            return;
        }
        let original = if mode == "new" {
            String::new()
        } else {
            self.selected.clone()
        };
        self.start_draft(self.id.clone(), mode, &original, action == "quick");
    }
    pub(super) fn start_draft(&mut self, sender: String, mode: &str, original: &str, inline: bool) {
        if sender.is_empty() || self.writing.loading || self.ui.get_sending() {
            return;
        }
        let local = std::mem::take(&mut self.writing.local);
        let mailto = self.writing.mailto.take();
        self.writing = Editor {
            sender,
            mode: mode.to_string(),
            subject_id: original.to_string(),
            pending: inline,
            local,
            loading: true,
            mailto,
            ..Default::default()
        };
        self.ui.set_draft_ready(false);
        self.ui.set_quick_busy(inline);
        self.ui.set_saved_draft(false);
        self.ui.set_overlay("".into());
        self.notice("");
        self.request(
            json!({"op":"loadDraft","account":self.writing.sender,"mode":mode,"key":original}),
        );
    }
    pub(super) fn loaded_draft(&mut self, mut v: Value) {
        self.writing.loading = false;
        self.ui.set_quick_busy(false);
        self.ui.set_draft_ready(true);
        self.uploads = take_list(&mut v, "files");
        let mode = &self.writing.mode;
        let id = &self.writing.subject_id;
        let resume = v["draft"].is_object();
        if !resume && mode != "new" && (self.selected != *id || !self.ui.get_ready()) {
            self.notice("That draft is no longer available.");
            self.request(json!({"op":"drafts"}));
            return;
        }
        let mailto = self.writing.mailto.take();
        let reply = mode == "reply" || mode == "replyAll";
        let mut d = v["draft"].take();
        if !resume {
            let title = s(&self.view["item"], "subject");
            let subject = if mode == "new" {
                s(&mailto, "subject").to_string()
            } else if mode == "forward" {
                format!("Fw: {title}")
            } else if title
                .get(..3)
                .is_some_and(|s| s.eq_ignore_ascii_case("re:"))
            {
                title.to_string()
            } else {
                format!("Re: {title}")
            };
            let to = if reply {
                s(&self.view, mode)
            } else {
                s(&mailto, "to")
            };
            let signature = s(self.options(&self.writing.sender), "defaultSignature");
            d = json!({"mode":mode,"original":id,"subject":subject,"text":"","signature":signature,"to":to,"replyAddress":if reply{to}else{""},"cc":"","bcc":"","folder":if mode=="new"{""}else{self.active_folder()}});
        }
        self.writing.folder = s(&d, "folder").to_owned();
        let mut changed = !self.writing.previous.is_empty();
        self.writing.signature = if changed {
            std::mem::take(&mut self.writing.previous)
        } else {
            s(&d, "signature").to_owned()
        };
        let lost_signature = !self.writing.signature.is_empty()
            && !list(&self.options(&self.writing.sender)["signatures"])
                .iter()
                .any(|v| s(v, "id") == self.writing.signature);
        if lost_signature {
            self.writing.signature.clear();
            changed = true;
        }
        self.reply_to = s(&d, "replyAddress").trim().into();
        self.ui
            .set_writer_account(self.address(&self.writing.sender).into());
        let sender = self.name(&self.writing.sender);
        self.ui.set_sender(if self.ui.get_addresses() {
            format!("{}  ·  {}", sender, self.address(&self.writing.sender)).into()
        } else {
            sender.into()
        });
        self.ui.set_resuming(resume);
        self.ui.set_saved_draft(resume);
        self.ui.set_reply(reply);
        self.ui.set_reply_all(mode == "replyAll");
        self.ui.set_forward(mode == "forward");
        self.ui.set_recipient(s(&d, "to").into());
        self.ui.set_extra_recipient(s(&d, "extraTo").into());
        self.ui.set_cc(s(&d, "cc").into());
        self.ui.set_bcc(s(&d, "bcc").into());
        self.ui
            .set_copies(!s(&d, "cc").is_empty() || !s(&d, "bcc").is_empty());
        self.ui.set_subject(s(&d, "subject").into());
        self.ui.invoke_load_editor(s(&d, "text").into(), d["formatting"].to_string().into());
        self.ui
            .set_had_files(flag(&d, "hadFiles") && self.uploads.is_empty());
        self.set_uploads();
        self.writing.destination = self.destination("archive").to_owned();
        self.ui.set_can_archive(
            reply
                && !self.writing.destination.is_empty()
                && !self.writing.folder.is_empty()
                && self.writing.folder != self.writing.destination,
        );
        self.draft = d;
        self.signature_menu(&self.writing.sender);
        self.dirty = false;
        self.local_save = false;
        let inline = self.writing.pending
            && !self.ui.get_had_files()
            && self.uploads.is_empty()
            && !self.ui.get_copies()
            && self.selected == self.writing.subject_id;
        self.ui.set_quick(inline);
        if inline {
            self.popup("");
            slint::Timer::single_shot(Duration::from_millis(20), || {
                crate::with_client(|app| {
                    if app.ui.get_quick() {
                        app.ui.invoke_scroll_body(1.0e7);
                        app.ui.invoke_start_quick();
                    }
                })
            });
        } else {
            self.popup("compose");
            self.ui.invoke_begin_input();
        }
        if changed {
            self.edit("typed", "");
        }
        if lost_signature {
            self.writer_error(
                "This draft’s original signature was removed. You can choose a new one.",
            );
        }
        if !mailto.is_null() {
            if resume {
                self.ui.set_error("Your saved draft was opened first. Finish or discard it before using the email link.".into());
            } else {
                self.edit("typed", "");
            }
        }
    }
    pub(super) fn expand_editor(&mut self) {
        self.ui.set_quick(false);
        self.popup("compose");
        self.ui.invoke_begin_input();
    }
    pub(super) fn writing(&self) -> Value {
        json!({"mode":self.writing.mode,"original":self.writing.subject_id,"folder":self.writing.folder,
            "to":self.ui.get_recipient().as_str(),"extraTo":self.ui.get_extra_recipient().as_str(),"replyAddress":self.reply_to,"cc":self.ui.get_cc().as_str(),
            "bcc":self.ui.get_bcc().as_str(),"subject":self.ui.get_subject().as_str(),"text":self.ui.get_prose().as_str(),
            "formatting":serde_json::from_str::<Value>(self.ui.get_formatting().as_str()).unwrap_or(Value::Null),
            "signature":self.writing.signature,"hadFiles":self.ui.get_had_files()})
    }
    pub(super) fn drafts(&mut self, mut v: Value) {
        self.writing.local = take_list(&mut v, "items");
        self.ui.set_draft_count(self.writing.local.len() as i32);
        self.ui
            .set_draft_items(model(self.writing.local.iter().map(|draft| {
                let mode = match s(draft, "mode") {
                    "reply" => "Reply",
                    "replyAll" => "Reply all",
                    "forward" => "Forward",
                    _ => "New message",
                };
                let subject = s(draft, "subject");
                let to = s(draft, "to");
                NamedOption {
                    label: format!(
                        "{mode}  ·  {}",
                        if subject.is_empty() {
                            "(No subject)"
                        } else {
                            subject
                        }
                    )
                    .into(),
                    description: format!(
                        "{}{}{}",
                        to,
                        if to.is_empty() { "" } else { "   ·   " },
                        s(draft, "preview")
                    )
                    .into(),
                    selected: false,
                    value: String::new().into(),
                }
            })));
    }
    pub(super) fn draft_action(&mut self, kind: &str, i: usize) {
        if kind == "drafts" {
            self.popup("drafts");
            self.request(json!({"op":"drafts"}));
            return;
        }
        let Some(d) = self.writing.local.get(i).cloned() else {
            return;
        };
        if kind == "resume" {
            self.start_draft(self.id.clone(), s(&d, "mode"), s(&d, "original"), false);
        } else {
            self.writing.target = d;
            self.writing.sender = self.id.clone();
            self.confirm("local");
        }
    }
    pub(super) fn confirm(&self, kind: &str) {
        self.ui.set_confirm_mode(kind.into());
        self.ui.set_overlay("confirm".into());
    }
    pub(super) fn confirmed(&mut self) {
        self.ui.set_overlay("".into());
        match self.ui.get_confirm_mode().as_str() {
            "subject" => self.store_draft("send"),
            "draft" => self.store_draft("discard"),
            "local" => {
                self.ui.set_sending(true);
                self.request(json!({"op":"discard","mode":self.writing.target["mode"],"key":self.writing.target["original"]}));
            }
            "signature" => self.save_signature("delete"),
            _ => {}
        }
    }
    pub(super) fn reset_upload(&mut self) {
        self.writing.stopping = false;
        self.ui.set_upload_status("".into());
        self.ui.set_upload_fraction(0.);
        self.ui.set_can_stop_upload(false);
    }
    pub(super) fn transfer_progress(&self, v: &Value) {
        if !self.ui.get_sending() {
            return;
        }
        let total = num(v, "total").max(1);
        let sent = num(v, "bytes").min(total);
        self.ui.set_upload_fraction(sent as f32 / total as f32);
        let can_stop = flag(v, "canCancel");
        if self.writing.stopping && can_stop {
            return;
        }
        self.ui.set_can_stop_upload(can_stop);
        self.ui.set_upload_status(if can_stop {
            format!(
                "Uploading   {}%   ·   {} of {}",
                sent * 100 / total,
                size(sent),
                size(total)
            )
            .into()
        } else {
            "Upload complete. Sending…".into()
        });
    }
    pub(super) fn set_uploads(&self) {
        let total: u64 = self.uploads.iter().map(|f| num(f, "size")).sum();
        self.ui.set_large_attachments(total > 2_621_440);
        self.ui
            .set_uploads(model(self.uploads.iter().map(|file| FileRow {
                name: s(file, "name").into(),
                size: size(num(file, "size")),
                enabled: true,
                ..Default::default()
            })));
    }
    pub(super) fn file_ids(&self) -> Vec<&str> {
        self.uploads.iter().map(|f| s(f, "id")).collect()
    }
    pub(super) fn stage_file(&mut self, path: String) {
        if self.uploads.len() >= 10 || self.ui.get_attaching() || self.ui.get_sending() {
            return;
        }
        self.ui.set_attaching(true);
        self.ui.set_error("".into());
        self.request(json!({"op":"attach","account":self.writing.sender,"files":self.file_ids(),"path":path}));
    }
    pub(super) fn attach(&mut self) {
        if self.ui.get_quick() {
            self.expand_editor();
        }
        let selected = transport::attachments();
        if self.uploads.len() + selected.len() > 10 {
            self.writer_error("Choose up to ten attachments in total.");
            return;
        }
        self.writing.queue = selected.into();
        self.next_file();
    }
    pub(super) fn next_file(&mut self) {
        if let Some(path) = self.writing.queue.pop_front() {
            self.stage_file(path);
        }
    }
    pub(super) fn clear_editor(&mut self) {
        self.autosave.stop();
        self.ui.set_quick(false);
        self.ui.set_quick_busy(false);
        self.popup("");
        self.uploads.clear();
        self.set_uploads();
        self.draft = Value::Null;
        self.ui.set_recipient("".into());
        self.ui.set_extra_recipient("".into());
        self.ui.set_cc("".into());
        self.ui.set_bcc("".into());
        self.ui.set_subject("".into());
        self.ui.invoke_load_editor("".into(), "".into());
        self.ui.set_copies(false);
        self.ui.set_reply(false);
        self.ui.set_reply_all(false);
        self.ui.set_forward(false);
        self.ui.set_had_files(false);
        self.ui.set_saved_draft(false);
        self.ui.set_sending_archive(false);
        self.reply_to.clear();
        self.dirty = false;
        self.writing.send_archive = false;
    }
    pub(super) fn finish_then(&mut self, command: &str) {
        if self.ui.get_sending() || self.ui.get_attaching() {
            return;
        }
        if self.dirty {
            self.writing.after = command.to_owned();
            self.store_draft("saveDraft");
        } else {
            self.clear_editor();
            if !command.is_empty() {
                self.action(command);
            }
        }
    }
    pub(super) fn writer_error(&self, msg: &str) {
        self.ui.set_error(msg.into());
        if self.ui.get_quick() {
            self.notice(msg);
        }
    }
    pub(super) fn store_draft(&mut self, op: &str) {
        if !self.drafting() || self.ui.get_sending() {
            return;
        }
        let d = self.writing();
        if op == "send" {
            if self.ui.get_had_files() {
                self.writer_error("Reattach the missing files or choose to continue without them.");
                return;
            }
            if s(&d, "to").trim().is_empty() {
                self.writer_error("Add a recipient before sending.");
                return;
            }
            if s(&d, "text").trim().is_empty() && !self.ui.get_forward() && self.uploads.is_empty()
            {
                self.writer_error("Write a message or attach a file.");
                return;
            }
            if self.writing.send_archive && !self.ui.get_can_archive() {
                self.writer_error("Archive is unavailable for this message.");
                return;
            }
        }
        self.autosave.stop();
        self.ui.set_error("".into());
        self.reset_upload();
        self.local_save = op != "send" && op != "draft";
        self.ui.set_filing(self.local_save);
        self.ui.set_sending(op != "draft");
        self.ui
            .set_sending_archive(op == "send" && self.writing.send_archive);
        self.request(json!({"op":op,"account":self.writing.sender,"draft":d,"files":self.file_ids(),
            "archive":op=="send"&&self.writing.send_archive,"destination":self.writing.destination}));
    }
    pub(super) fn edit(&mut self, action: &str, param: &str) {
        if self.ui.get_sending() || !self.drafting() || self.ui.get_attaching() && action != "typed"
        {
            return;
        }
        match action {
            "expand-editor" => self.expand_editor(),
            "copies" => {
                if self.ui.get_cc().is_empty() && self.ui.get_bcc().is_empty() {
                    self.ui.set_copies(!self.ui.get_copies());
                }
            }
            "attach" => self.attach(),
            "remove" => {
                if index(param) < self.uploads.len() {
                    self.uploads.remove(index(param));
                    self.set_uploads();
                    self.edit("typed", "");
                }
            }
            "no-files" => {
                self.ui.set_had_files(false);
                self.edit("typed", "");
            }
            "typed" => {
                self.ui.set_error("".into());
                self.ui.set_saved_draft(false);
                self.dirty = true;
                self.autosave
                    .start(TimerMode::SingleShot, Duration::from_millis(550), || {
                        crate::with_client(|c| c.store_draft("draft"))
                    });
            }
            "discard" => self.confirm("draft"),
            "send" | "send-archive" => {
                if action == "send-archive" && !self.ui.get_can_archive() {
                    return;
                }
                self.writing.send_archive = action == "send-archive";
                if self.writing.mode == "new"
                    && !self.ui.get_recipient().trim().is_empty()
                    && (!self.ui.get_prose().trim().is_empty() || !self.uploads.is_empty())
                    && self.ui.get_subject().trim().is_empty()
                {
                    self.confirm("subject");
                } else {
                    self.store_draft("send");
                }
            }
            "save" => self.store_draft("saveDraft"),
            "cancel" => self.finish_then(""),
            "choose-from" => self.ui.set_overlay("from".into()),
            "choose-signature" => {
                self.signature_menu(&self.writing.sender);
                self.ui.set_overlay("sign".into());
            }
            "use-sign" => {
                let selected =
                    list(&self.options(&self.writing.sender)["signatures"]).get(index(param));
                self.writing.signature =
                    selected.map_or_else(String::new, |v| s(v, "id").to_owned());
                self.ui.set_overlay("".into());
                self.signature_menu(&self.writing.sender);
                self.edit("typed", "");
            }
            "edit-signatures" | "edit-sender" => {
                self.ui.set_overlay("".into());
                self.desk.restore_editor = true;
                self.finish_then(if action == "edit-sender" {
                    "sender-settings"
                } else {
                    "manage-sender"
                });
            }
            "from" => {
                self.ui.set_overlay("".into());
                if self.writing.mode == "new"
                    && self.account_at(index(param)) != self.writing.sender
                    && !self.account_at(index(param)).is_empty()
                {
                    self.finish_then(&format!("compose-from:{param}"));
                }
            }
            _ => {}
        }
    }
    pub(super) fn composed(&mut self, op: &str, v: &Value) {
        self.local_save = false;
        self.ui.set_filing(false);
        self.ui.set_sending(false);
        self.reset_upload();
        self.ui.set_sending_archive(false);
        if op == "draft" {
            if !self.autosave.running() {
                self.draft = self.writing();
                self.ui.set_saved_draft(true);
                self.dirty = false;
                if self.id == self.writing.sender {
                    self.request(json!({"op":"drafts"}));
                }
            }
            return;
        }
        let after = std::mem::take(&mut self.writing.after);
        let local = self.ui.get_panel() == "drafts";
        if !local {
            self.clear_editor();
        }
        if self.id == self.writing.sender {
            self.request(json!({"op":"drafts"}));
        }
        if op == "send" {
            let text = if self.ui.get_demo() {
                "Sample saved in Sent Items."
            } else {
                "Microsoft accepted your message."
            };
            let source = s(v, "source");
            let id = s(v, "original");
            let moved = &v["moved"];
            if self.id == self.writing.sender
                && flag(v, "archive")
                && moved.is_object()
                && self.item_folder(id) == source
                && let Some(item) = self.items.iter().find(|m| s(m, "id") == id)
            {
                let state = json!({"item":item,"pinned":self.pinned(id)});
                if !flag(item, "read") {
                    let account = self.id.clone();
                    self.unread_delta(&account, source, -1);
                    self.unread_delta(&account, s(moved, "folder"), 1);
                }
                self.removed(
                    state,
                    id,
                    s(moved, "id"),
                    s(moved, "folder"),
                    &format!("{text} "),
                );
            } else if flag(v, "archive") && !moved.is_object() {
                self.notice(&format!("{text} The original could not be archived."));
            } else {
                self.notice(text);
            }
            if !flag(v, "cleared") {
                self.notice(&format!(
                    "{text} A draft may remain. Check Sent Items before sending again."
                ));
            }
            if self.id == self.writing.sender
                && matches!(self.role.as_str(), "sentitems" | "drafts")
            {
                self.page("list");
            }
        } else if op == "discard" {
            self.notice("Draft discarded.");
        } else if after.is_empty() {
            self.notice("Draft saved on this computer.");
        }
        if self.closing {
            let _ = slint::quit_event_loop();
        } else if !after.is_empty() {
            self.action(&after);
        }
    }
    pub fn close(&mut self) -> bool {
        if self.ui.get_sending()
            || self.ui.get_attaching()
            || self.ui.get_deleting()
            || self.ui.get_updating()
        {
            return false;
        }
        if self.download || self.ui.get_changing() || !self.changes.is_empty() {
            self.notice("Please wait for the current action to finish.");
            return false;
        }
        if self.drafting() && self.dirty {
            self.closing = true;
            self.store_draft("saveDraft");
            return false;
        }
        true
    }
}
