use super::*;

impl Client {
    pub(super) fn reset_document(&mut self) {
        self.renderer.clear(&self.ui);
        self.view = Value::Null;
        self.ui.set_files(Default::default());
        self.ui.set_ready(false);
        self.ui.set_draft_mail(false);
        self.ui.set_has_outlook(false);
        self.ui.set_has_html(false);
        self.ui.set_has_quotes(false);
        self.ui.set_quotes(false);
        self.ui.set_display_mode("formatted".into());
        self.ui.set_raw_paper(false);
        self.ui.invoke_reset_reader();
        self.reflow.stop();
        self.scene_width = 0;
        self.ui.set_image_note("".into());
        self.ui.set_image_route("vpn".into());
        self.ui.set_image_sender("".into());
        self.ui.set_image_alert("".into());
        self.ui.set_can_load_direct(false);
        self.ui.set_images_missing(false);
        self.ui.set_addressee("".into());
    }
    pub(super) fn unselect(&mut self) {
        if !self.selected.is_empty() {
            self.request(json!({"op":"resetReader"}));
        }
        let refresh = self.browse.filter == "Unread" && !self.browse.auto_read.is_empty();
        self.selected.clear();
        self.browse.auto_read.clear();
        self.browse.focused.clear();
        self.ui.set_focus_index(-1);
        self.browse.pending_action.clear();
        self.browse.advance = None;
        self.next_after_page = None;
        self.reset_document();
        self.ui.set_opening(false);
        self.ui.set_mail(Message {
            idx: -1,
            ..Default::default()
        });
        self.ui.set_position(0);
        self.ui.set_hide_list(false);
        if matches!(
            self.ui.get_panel().as_str(),
            "link" | "details" | "copy" | "move" | "more-actions" | "privacy"
        ) {
            self.popup("");
        }
        if refresh {
            self.rows();
        }
    }
    pub(super) fn open(&mut self, idx: usize, reveal: bool) {
        if !self.visible.contains(&idx) {
            return;
        }
        let id = s(&self.items[idx], "id").to_string();
        if id.is_empty() {
            return;
        }
        self.next_after_page = None;
        if id == self.selected && !self.ui.get_failed() {
            self.selection(reveal);
            return;
        }
        if !self.selected.is_empty() {
            self.browse.pending_action.clear();
        }
        let refresh = self.browse.filter == "Unread" && !self.browse.auto_read.is_empty();
        self.browse.auto_read.clear();
        self.browse.advance = None;
        self.next_after_page = None;
        self.selected = id;
        self.browse.focused.clear();
        self.ui.set_focus_index(-1);
        if refresh {
            self.rows();
        }
        self.reset_document();
        self.selection(reveal);
        self.load(false);
    }
    pub(super) fn load(&mut self, cached: bool) {
        self.load_images(cached, "");
    }
    pub(super) fn load_images(&mut self, cached: bool, action: &str) {
        if self.selected.is_empty() {
            return;
        }
        self.ui.set_opening(true);
        self.ui.set_failed(false);
        if self.ui.get_document_height() == 0 {
            self.ui.set_waiting(true);
        }
        self.scene_width = self.ui.get_reader_width().clamp(260, 740);
        self.request(json!({"op":"read","key":self.selected,"cached":cached,"imageAction":action,
            "width":self.scene_width,"images":self.ui.get_private_pictures(),"display":self.ui.get_display_mode().as_str(),
            "size":self.ui.get_font_size_pref(),"serif":self.ui.get_serif(),"quotes":self.ui.get_quotes(),"dark":self.ui.global::<Theme>().get_night()}));
    }
    pub fn resize_reader(&mut self) {
        let width = self.ui.get_reader_width();
        if width >= 260
            && self.scene_width != 0
            && self.scene_width != width
            && !self.selected.is_empty()
        {
            self.reflow
                .start(TimerMode::SingleShot, Duration::from_millis(350), || {
                    crate::with_client(|app| {
                        if app.ui.get_ready() && app.scene_width != app.ui.get_reader_width() {
                            app.load(true);
                        }
                    });
                });
        }
    }
    pub(super) fn display(&mut self, mut v: Value) {
        if s(&v["item"], "id") != self.selected {
            return;
        }
        let first = !self.ui.get_ready();
        let scene = match v["scene"].take() {
            Value::String(data) => data,
            _ => String::new(),
        };
        let state = s(&v, "status");
        let route = s(&v, "imageRoute");
        let via_vpn = route == "vpn";
        let can_load = flag(&v, "canLoadDirect");
        let missing = num(&v, "remote") > num(&v, "received");
        self.ui.set_image_route(route.into());
        self.ui.set_image_sender(s(&v, "imageSender").into());
        self.ui.set_can_load_direct(can_load);
        self.ui.set_images_missing(missing);
        let alert = match state {
            "offline" | "helper" => "Images paused".to_owned(),
            "none" | "disabled" | "pending" | "ok" => String::new(),
            _ if num(&v, "received") > 0 => format!(
                "{} of {} images loaded",
                num(&v, "received"),
                num(&v, "remote")
            ),
            _ => "Images unavailable".to_owned(),
        };
        let show_alert = missing && can_load && !alert.is_empty();
        self.ui.set_image_alert(if show_alert {
            alert.into()
        } else {
            SharedString::new()
        });
        let note = match state {
            "offline" => {
                self.ui.set_tunnel(false);
                "External images paused. Reconnect ExpressVPN to retry.".to_string()
            }
            "helper" => {
                self.ui.set_tunnel(false);
                "Image protection is unavailable. External images are paused.".to_string()
            }
            "disabled" => "External images are off in Settings.".into(),
            "pending" if !via_vpn => "Loading images directly…".to_string(),
            "pending" => "Loading images over VPN…".to_string(),
            "partial" => format!(
                "{} of {} external images loaded.",
                num(&v, "received"),
                num(&v, "remote")
            ),
            "none" | "ok" => String::new(),
            _ => "Some external images could not be loaded.".to_string(),
        };
        if via_vpn && matches!(state, "ok" | "partial") {
            self.ui.set_tunnel(true);
        }
        self.ui.set_image_note(if flag(&v, "truncated") {
            "This message was shortened for display.".into()
        } else if flag(&v, "missingFiles") {
            "Some attachments are unavailable.".into()
        } else if show_alert {
            SharedString::new()
        } else {
            note.into()
        });
        self.ui
            .set_files(model(v["files"].as_array().into_iter().flatten().map(
                |f| FileRow {
                    name: s(f, "name").into(),
                    size: size(num(f, "size")),
                    enabled: flag(f, "canSave"),
                },
            )));
        let cc = if s(&v, "copies").is_empty() {
            String::new()
        } else {
            format!("\n\nCc          {}", s(&v, "copies"))
        };
        self.ui.set_addressee(
            format!(
                "To          {}{}\n\nReply to     {}\n\nDate         {}\n\nSubject       {}",
                s(&v, "recipients"),
                cc,
                s(&v, "reply"),
                s(&v["item"], "fullDate"),
                s(&v["item"], "subject")
            )
            .into(),
        );
        self.ui.set_has_quotes(flag(&v, "hasQuotes"));
        self.ui.set_has_outlook(!s(&v, "webLink").is_empty());
        self.ui.set_draft_mail(flag(&v["item"], "isDraft"));
        self.ui.set_has_html(flag(&v, "formatted"));
        self.view = v;
        self.selection(false);
        self.ui.set_ready(true);
        self.ui.set_opening(false);
        if scene.is_empty() {
            self.ui.set_waiting(false);
            self.ui.set_failed(true);
        } else {
            self.renderer.replace(&self.ui, scene);
        }
        if first {
            self.auto_mark();
            let action = std::mem::take(&mut self.browse.pending_action);
            if !action.is_empty() {
                self.action(&action);
            }
        }
        self.resize_reader();
    }

    pub(super) fn image_rule(&mut self, allow: bool) {
        if self.ui.get_panel() != "privacy"
            || !self.ui.get_ready()
            || !self.ui.get_can_load_direct()
            || self.ui.get_image_sender().is_empty()
            || self.ui.get_opening()
        {
            return;
        }
        self.request(json!({"op":"imageRule","key":self.selected,
            "query":self.ui.get_image_sender().as_str(),"mode":if allow {"allow"} else {"remove"}}));
    }
    pub(super) fn image_rule_changed(&mut self, account: &str, mut value: Value) {
        if let Some(a) = self.accounts.iter_mut().find(|a| s(a, "id") == account) {
            a["imageSenders"] = value["senders"].take();
        }
        if self.ui.get_panel() == "images" && self.managed() == account {
            self.set_image_senders();
        }
        if self.id == account
            && self.ui.get_ready()
            && self.ui.get_image_sender() == s(&value, "address")
        {
            if self.ui.get_panel() == "privacy" {
                self.popup("");
            }
            self.load(true);
        }
    }
    pub(super) fn render_mode(&mut self, kind: &str) {
        self.popup("");
        if kind == "quotes" {
            self.ui.set_quotes(!self.ui.get_quotes());
        } else {
            let mode = if self.ui.get_display_mode() == kind {
                "formatted"
            } else {
                kind
            };
            self.ui.set_raw_paper(mode == "original");
            self.ui.set_display_mode(mode.into());
            self.ui.invoke_reset_reader();
        }
        self.load(true);
    }
    pub(super) fn outlook(&mut self) {
        if self.ui.get_has_outlook() {
            self.confirm_link(s(&self.view, "webLink").to_owned());
        }
    }
    pub(super) fn follow(&mut self, i: usize) {
        if self.ui.get_demo() {
            self.notice("Links stay offline in sample mail.");
            return;
        }
        let raw = self.view["links"]
            .get(i)
            .and_then(Value::as_str)
            .unwrap_or("")
            .to_owned();
        if let Ok(link) = url::Url::parse(&raw)
            && link.scheme() == "mailto"
        {
            // Never accept hidden recipients or header fields from a message.
            let address = url::form_urlencoded::parse(
                format!("to={}", link.path().replace('+', "%2B")).as_bytes(),
            )
            .next()
            .map(|(_, v)| v.to_string())
            .unwrap_or_default();
            if address.contains('@')
                && !address.contains([';', ',', '<', '>'])
                && !address
                    .chars()
                    .any(|ch| ch.is_control() || ch.is_whitespace())
            {
                let subject = link
                    .query_pairs()
                    .find(|(k, _)| k == "subject")
                    .map(|(_, v)| {
                        v.chars()
                            .filter(|c| !c.is_control())
                            .take(512)
                            .collect::<String>()
                    })
                    .unwrap_or_default();
                self.writing.mailto = json!({"to":address,"subject":subject});
                self.compose("new");
            } else {
                self.notice("That email address could not be opened.");
            }
        } else {
            self.confirm_link(raw);
        }
    }
    pub(super) fn confirm_link(&mut self, raw: String) {
        if let Some(url) = transport::web_link(&raw) {
            self.popup("link");
            self.link = url.to_string();
            let caution = if url.scheme() == "http" {
                "   ·   Unencrypted HTTP"
            } else {
                ""
            };
            self.ui
                .set_link_host(format!("{}{caution}", url.domain().unwrap_or("")).into());
            self.ui.set_link_preview(self.link.clone().into());
        } else {
            self.notice("That link cannot be opened safely.");
        }
    }
    pub(super) fn attachment(&mut self, i: usize) {
        if self.download || !self.ui.get_ready() {
            return;
        }
        if self.view["files"]
            .get(i)
            .is_some_and(|f| !flag(f, "canSave"))
        {
            self.outlook();
            return;
        }
        if let Some(item) = self.view["files"].get(i)
            && flag(item, "canSave")
            && let Some(path) = transport::save_path(s(item, "name"))
        {
            if std::path::Path::new(&path).exists() {
                self.notice("Choose a new filename to avoid replacing an existing file.");
                return;
            }
            self.download = true;
            self.request(json!({"op":"download","key":self.selected,"index":i,"path":path}));
            self.notice("Saving attachment…");
        }
    }
}
