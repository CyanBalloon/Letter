use super::*;

impl Client {
    pub(super) fn reset_page(&mut self) {
        self.search.stop();
        self.query.clear();
        self.ui.set_query("".into());
        self.ui.set_unread_only(false);
        self.items.clear();
        self.visible.clear();
        self.cursor.clear();
        self.next_after_page = None;
        self.latest.remove("page");
        self.latest.remove("pins");
        let prior = std::mem::take(&mut self.browse.pin_retry);
        self.browse = Browse {
            depth: 1,
            filter: "All".into(),
            pin_retry: prior,
            ..Default::default()
        };
        self.latest.retain(|k, _| !k.starts_with("preview-"));
        self.criteria_ui();
        self.ui.set_search_results(Default::default());
        self.ui.set_filter("All".into());
        self.ui.set_focus_index(-1);
        self.ui.set_picks(SelectionState::default());
        self.ui.set_batch_progress("".into());
        self.ui.set_can_undo(false);
        self.ui.set_retry_page(false);
        self.ui.set_rows(Default::default());
        self.ui.set_has_more(false);
        self.ui.set_changing(false);
        self.ui.invoke_reset_list();
    }
    pub(super) fn choose_folder(&mut self, id: String) {
        if id.is_empty() {
            return;
        }
        let Some(folder) = self.tree.iter().find(|x| s(x, "id") == id) else {
            return;
        };
        self.role = s(folder, "role").into();
        self.ui.set_folder_role(self.role.clone().into());
        self.unselect();
        self.reset_page();
        self.folder = id;
        self.restore_search();
        self.folders();
        let last = json!({"account":self.id,"folder":self.folder});
        if self.desk.options["last"] != last {
            self.desk.options["last"] = last;
            self.prefs();
        }
        self.page("list");
        if self.role == "drafts" {
            self.request(json!({"op":"drafts"}));
        }
    }
    pub(super) fn page(&mut self, op: &str) {
        if self.id.is_empty() || self.folder.is_empty() {
            return;
        }
        if op == "more" {
            if self.ui.get_busy() {
                self.browse.queued = true;
                return;
            }
            if !self.browse.retry.is_empty() && self.browse.retry != "more" {
                self.browse.retry.clear();
                self.page("list");
                return;
            }
            if self.cursor.is_empty() {
                return;
            }
        }
        self.ui.set_busy(true);
        self.ui.set_retry_page(false);
        self.ui.set_status(
            match op {
                "more" => "Loading more…",
                "poll" => "Checking for mail…",
                _ if self.searching() => "Searching…",
                _ => "Syncing…",
            }
            .into(),
        );
        if self.items.is_empty() {
            self.ui.set_placeholder("Loading messages…".into());
        }
        self.browse.patches.clear();
        self.browse.hidden.clear();
        let ids = if op == "more" {
            self.items.iter().map(|m| s(m, "id")).collect::<Vec<_>>()
        } else {
            vec![]
        };
        self.request(json!({"op":op,"key":self.role,"anchor":self.selected,"anchorPinned":self.pinned(&self.selected),"query":self.query,"criteria":self.browse.criteria.wire(),"sentFolder":self.destination("sentitems"),"draftFolder":self.destination("drafts"),"filter":self.browse.filter,"ids":ids,"depth":self.browse.depth,"next":if op=="more"{&self.cursor}else{""}}));
        if op == "list" {
            self.preview_accounts();
        }
    }
    pub(super) fn ready_page(&mut self, op: &str, mut value: Value) {
        self.last_check = std::time::Instant::now();
        self.ui.set_busy(false);
        self.ui.set_auth_error(false);
        self.browse.retry.clear();
        let next = s(&value, "next").to_owned();
        let append = op == "more" && !flag(&value, "rebuilt");
        if !append {
            self.browse.seen.clear();
        }
        if !next.is_empty() && !self.browse.seen.insert(next.clone()) {
            self.browse.retry = "list".into();
            self.ui.set_retry_page(true);
            self.ui.set_has_more(true);
            self.ui.set_status("Repeated page".into());
            self.browse.advance = None;
            return;
        }
        let mut incoming = take_list(&mut value, "items");
        let mut seen = HashSet::new();
        if append {
            seen.extend(self.items.iter().map(|v| s(v, "id").to_owned()));
        }
        incoming.retain(|m| {
            (s(m, "folder") == self.folder || self.wide_search() && !s(m, "folder").is_empty())
                && !s(m, "id").is_empty()
                && !self.browse.hidden.contains(s(m, "id"))
                && seen.insert(s(m, "id").to_owned())
        });
        for item in &mut incoming {
            if let Some(patch) = self.browse.patches.get(s(item, "id")) {
                for k in ["read", "flagged"] {
                    if let Some(v) = patch.get(k) {
                        item[k] = v.clone();
                    }
                }
            }
        }
        let high = self
            .items
            .iter()
            .map(|m| num(m, "sort"))
            .max()
            .unwrap_or_default();
        let arrived = if op == "poll" && !self.searching() {
            incoming
                .iter()
                .filter(|m| {
                    num(m, "sort") >= high && !self.items.iter().any(|v| s(v, "id") == s(m, "id"))
                })
                .count()
        } else {
            0
        };
        let arrived = if op == "poll"
            && !self.searching()
            && arrived == 0
            && incoming.len() > self.items.len()
        {
            incoming.len() - self.items.len()
        } else {
            arrived
        };
        let moved = value["relocated"].is_string()
            && s(&value, "anchor") == self.selected
            && !self.selected.is_empty();
        let old_count = self.visible.len();
        self.cursor = next;
        self.browse.depth = num(&value, "depth").max(1);
        if moved {
            self.moved_elsewhere(s(&value, "relocated"));
        }
        if !append
            && self.wide_search()
            && !self.selected.is_empty()
            && let Some(found) = incoming.iter().find(|m| s(m, "id") == self.selected)
            && s(found, "folder") != self.active_folder()
        {
            self.moved_elsewhere(s(found, "folder"));
        }
        if append {
            self.items.extend(incoming);
        } else {
            // Leave any visible saved pins anchored while membership is verified.
            if !self.searching() {
                for old in &self.items {
                    if self.pinned(s(old, "id")) && seen.insert(s(old, "id").to_string()) {
                        let mut extra = old.clone();
                        extra["supplement"] = json!(true);
                        incoming.push(extra);
                    }
                }
            }
            self.items = incoming;
        }
        self.ui.set_last_sync(
            format!(
                "Synced {} page{}",
                self.browse.depth,
                if self.browse.depth == 1 { "" } else { "s" }
            )
            .into(),
        );
        self.rows();
        if !append && !self.searching() && !self.ui.get_demo() {
            self.check_pins();
        }
        if append && self.visible.len() == old_count && !self.cursor.is_empty() {
            self.ui.set_status("No new matches in this batch".into());
        }
        if arrived > 0 && !moved && !self.ui.get_can_undo() {
            self.notice(&format!(
                "{arrived} new {}",
                if arrived == 1 { "message" } else { "messages" }
            ));
        }
        if let Some(plan) = self.browse.advance.take() {
            self.advance(plan);
        } else if op == "more"
            && let Some(wanted) = self.next_after_page.take()
            && let Some(anchor) = self.target(None)
            && s(&self.items[anchor], "id") == wanted
            && let Some(position) = self.visible.iter().position(|&i| i == anchor)
            && position + 1 < self.visible.len()
        {
            // A keyboard cursor in a full-page list must stay in the list.
            self.navigate(true, false);
        }
        if std::mem::take(&mut self.browse.queued) && !self.cursor.is_empty() {
            self.page("more");
        }
    }
    pub(super) fn moved_elsewhere(&mut self, destination: &str) {
        let id = self.selected.clone();
        if id.is_empty() {
            return;
        }
        if self.local_pin(&id).is_some() {
            self.pin_set(&id, None);
            self.prefs();
        }
        if self.ui.get_quick() {
            self.expand_editor();
        }
        self.unselect();
        self.items.retain(|item| s(item, "id") != id);
        self.rows();
        if self.drafting() && self.writing.mode == "new" {
            return;
        }
        if let Some(f) = self.tree.iter().find(|f| s(f, "id") == destination) {
            self.browse.relocated = destination.to_string();
            self.notice(&format!(
                "Moved in Outlook to {}.",
                self.folder_name(&self.id, f)
            ));
            self.ui.set_view_folder(true);
        } else {
            self.notice(if destination.is_empty() {
                "This message is no longer in Outlook."
            } else {
                "This message moved in Outlook."
            });
        }
    }
    pub(super) fn local_pin(&self, id: &str) -> Option<bool> {
        self.options(&self.id)["messagePins"][key(self.item_folder(id))][key(id)].as_bool()
    }
    pub(super) fn pinned(&self, id: &str) -> bool {
        self.local_pin(id)
            .unwrap_or_else(|| self.browse.pins.contains(id))
    }
    pub(super) fn item_pinned(&self, item: &Value) -> bool {
        let id = s(item, "id");
        self.options(&self.id)["messagePins"][key(s(item, "folder"))][key(id)]
            .as_bool()
            .unwrap_or_else(|| self.browse.pins.contains(id))
    }
    pub(super) fn check_pins(&mut self) {
        let discover = self
            .browse
            .pin_retry
            .get(&self.id)
            .is_none_or(|stamp| stamp.elapsed() > Duration::from_secs(300));
        let mut ids = vec![];
        if let Some(pins) = self.options(&self.id)["messagePins"][key(&self.folder)].as_object() {
            for (k, value) in pins {
                if let Some(id) = k.strip_prefix("id:")
                    && value == true
                    && !self
                        .items
                        .iter()
                        .any(|m| s(m, "id") == id && !flag(m, "supplement"))
                {
                    ids.push(id.to_owned());
                }
            }
        }
        if discover || !ids.is_empty() {
            self.request(json!({"op":"pins","key":self.role,"ids":ids,"discover":discover}));
        }
    }
    pub(super) fn pin_set(&mut self, id: &str, value: Option<bool>) {
        let source = self.item_folder(id).to_owned();
        self.pin_in(&source, id, value);
    }
    pub(super) fn pin_in(&mut self, source: &str, id: &str, value: Option<bool>) {
        let account = self.id.clone();
        let folder = key(source);
        let pins = &mut self.options_mut(&account)["messagePins"][folder];
        if let Some(pin) = value {
            pins[key(id)] = json!(pin);
        } else if let Some(all) = pins.as_object_mut() {
            all.remove(&key(id));
        }
    }
    pub(super) fn pin_results(&mut self, v: Value) {
        if self.searching() {
            return;
        }
        if v["outlook"].is_array() {
            self.browse.pins = list(&v["outlook"])
                .iter()
                .map(|m| s(m, "id").to_owned())
                .collect();
        } else {
            self.browse
                .pin_retry
                .insert(self.id.clone(), std::time::Instant::now());
        }
        let missing = list(&v["missing"]);
        for id in missing.iter().filter_map(Value::as_str) {
            self.pin_set(id, None);
        }
        if !missing.is_empty() {
            self.prefs();
        }
        let mut found = HashSet::new();
        for item in list(&v["saved"]).iter().chain(list(&v["outlook"])) {
            let id = s(item, "id");
            if s(item, "folder") == self.folder
                && !self.browse.hidden.contains(id)
                && self.pinned(id)
            {
                found.insert(id.to_owned());
                let mut extra = item.clone();
                extra["supplement"] = json!(true);
                if let Some(existing) = self.items.iter_mut().find(|m| s(m, "id") == id) {
                    if flag(existing, "supplement") {
                        *existing = extra;
                    }
                } else {
                    self.items.push(extra);
                }
            }
        }
        if !flag(&v, "partial") {
            self.items
                .retain(|m| !flag(m, "supplement") || found.contains(s(m, "id")));
        } else {
            self.notice("Some pins could not be verified. Refresh to retry.");
        }
        self.rows();
    }
    pub(super) fn toggle_pin(&mut self, index: Option<usize>) {
        if let Some(idx) = self.target(index) {
            let id = s(&self.items[idx], "id").to_string();
            let pin = !self.pinned(&id);
            self.pin_set(&id, Some(pin));
            self.prefs();
            self.rows();
            self.selection(true);
            if !self.ui.get_can_undo() {
                self.notice(if pin {
                    "Pinned in Letter."
                } else {
                    "Unpinned in Letter."
                });
            }
        }
    }

    pub(super) fn status(&self) {
        self.ui
            .set_has_more(!self.cursor.is_empty() || !self.browse.retry.is_empty());
        let n = self.visible.len();
        let detail = match self.browse.filter.as_str() {
            "Unread" => "unread",
            "Flagged" => "flagged",
            "Pinned" => "pinned",
            _ if self.searching() => {
                if n == 1 {
                    "result"
                } else {
                    "results"
                }
            }
            _ => {
                if n == 1 {
                    "message"
                } else {
                    "messages"
                }
            }
        };
        if !self.ui.get_busy() && self.browse.retry.is_empty() {
            self.ui.set_status(format!("{n} {detail}").into());
        }
        self.ui.set_placeholder(if self.ui.get_busy() {
            "Loading messages…".into()
        } else if self.browse.filter != "All" {
            format!(
                "No {detail} messages{}",
                if self.cursor.is_empty() {
                    ""
                } else {
                    " loaded yet"
                }
            )
            .into()
        } else if self.searching() {
            if self.wide_search() {
                "No results in this account".into()
            } else {
                "No results in this folder".into()
            }
        } else {
            "No messages".into()
        });
    }
    pub(super) fn group(&self, idx: usize) -> &str {
        let item = &self.items[idx];
        if self.item_pinned(item) {
            "Pinned"
        } else {
            s(item, "group")
        }
    }
    pub(super) fn matches(&self, item: &Value) -> bool {
        let id = s(item, "id");
        match self.browse.filter.as_str() {
            "Unread" => {
                !flag(item, "read")
                    || (!self.selected.is_empty()
                        && self.browse.auto_read == id
                        && id == self.selected)
            }
            "Flagged" => flag(item, "flagged"),
            "Pinned" => self.item_pinned(item),
            _ => true,
        }
    }
    pub(super) fn rows(&mut self) {
        let mut order: Vec<_> = self
            .items
            .iter()
            .enumerate()
            .filter(|(_, item)| self.matches(item))
            .map(|(i, _)| i)
            .collect();
        order.sort_by_key(|&i| {
            (
                !self.item_pinned(&self.items[i]),
                std::cmp::Reverse(num(&self.items[i], "sort")),
            )
        });
        self.visible = order;
        self.reconcile_picks();
        let mut heading = "";
        let mut entries = Vec::with_capacity(self.visible.len());
        for &idx in &self.visible {
            let group = self.group(idx);
            let mut m = message(
                &self.items[idx],
                idx,
                if group == heading { "" } else { group },
            );
            m.pinned = self.item_pinned(&self.items[idx]);
            m.marked = self.picked(idx);
            self.locate(&mut m, &self.items[idx]);
            entries.push(m);
            heading = group;
        }
        self.ui.set_rows(model(entries.into_iter()));
        self.ui
            .set_focus_index(self.focused().map_or(-1, |v| v as i32));
        self.status();
        if self.browse.criteria.scope == 2 {
            self.result_accounts();
        }
        if !self.selected.is_empty() && !self.selection(false) {
            self.unselect();
        }
    }
    pub(super) fn filter_by(&mut self, filter: &str) {
        if !matches!(filter, "All" | "Unread" | "Flagged" | "Pinned") {
            return;
        }
        self.clear_picks();
        self.popup("");
        self.ui.set_filter(filter.into());
        self.ui.set_unread_only(filter == "Unread");
        self.browse.filter = filter.into();
        self.browse.advance = None;
        self.next_after_page = None;
        self.browse.focused.clear();
        self.rows();
        self.ui.invoke_reset_list();
        if self.visible.is_empty() && !self.cursor.is_empty() && filter != "Pinned" {
            self.page("more");
        }
        if filter == "Pinned" && !self.searching() && !self.ui.get_demo() {
            self.check_pins();
        }
    }
    pub(super) fn focused(&self) -> Option<usize> {
        self.visible
            .iter()
            .copied()
            .find(|&idx| s(&self.items[idx], "id") == self.browse.focused)
    }
    pub(super) fn target(&self, index: Option<usize>) -> Option<usize> {
        if let Some(idx) = index {
            return self.visible.contains(&idx).then_some(idx);
        }
        self.current_index().or_else(|| self.focused())
    }
    pub(super) fn reveal(&self, idx: usize) {
        let mut prev = "";
        let mut top = 0;
        for &i in &self.visible {
            let group = self.group(i);
            let height =
                if self.ui.get_compact() { 46 } else { 98 } + if group == prev { 0 } else { 36 };
            if i == idx {
                self.ui.invoke_reveal(top as f32, (top + height) as f32);
                break;
            }
            prev = group;
            top += height;
        }
    }
    pub(super) fn navigate(&mut self, forward: bool, arrow: bool) {
        if arrow && !self.ui.get_showing_list() {
            self.ui.invoke_scroll_body(if forward { 54. } else { -54. });
            return;
        }
        let was = self
            .target(None)
            .and_then(|idx| self.visible.iter().position(|&i| i == idx));
        let next = match was {
            Some(i) if forward => i + 1,
            Some(0) => return,
            Some(i) => i - 1,
            None => 0,
        };
        if let Some(&idx) = self.visible.get(next) {
            self.next_after_page = None;
            self.clear_picks();
            if self.ui.get_split() || !self.selected.is_empty() {
                self.open(idx, true);
            } else {
                self.browse.focused = s(&self.items[idx], "id").to_string();
                self.ui.set_focus_index(idx as i32);
                self.reveal(idx);
            }
        } else if forward && !self.cursor.is_empty() {
            self.next_after_page = self
                .target(None)
                .map(|idx| s(&self.items[idx], "id").to_string());
            self.page("more");
        }
    }
    #[cfg(feature = "qa")]
    pub fn attach_large_fixture(&mut self, path: String) {
        self.stage_file(path);
    }
    #[cfg(feature = "qa")]
    pub fn attach_fixture(&mut self) {
        let dir = std::env::current_exe().unwrap();
        self.stage_file(
            dir.parent()
                .unwrap()
                .join("mail")
                .join("fixture.jpg")
                .to_string_lossy()
                .into_owned(),
        );
    }
    pub(super) fn current_index(&self) -> Option<usize> {
        if self.selected.is_empty() {
            return None;
        }
        self.items.iter().position(|v| s(v, "id") == self.selected)
    }
    pub(super) fn selection(&self, reveal: bool) -> bool {
        let Some(idx) = self.current_index() else {
            return false;
        };
        let Some(pos) = self.visible.iter().position(|&i| i == idx) else {
            return false;
        };
        self.ui.set_position(pos as i32 + 1);
        let item = &self.items[idx];
        let mut selected = if self.view["item"].is_object() {
            message(&self.view["item"], idx, "")
        } else {
            message(item, idx, "")
        };
        selected.unread = !flag(item, "read");
        selected.starred = flag(item, "flagged");
        selected.pinned = self.pinned(&self.selected);
        self.locate(&mut selected, item);
        let folder = s(item, "folder");
        selected.junk = !folder.is_empty() && folder == self.destination("junkemail");
        selected.can_report = !folder.is_empty()
            && !selected.draft
            && folder != self.destination("sentitems")
            && folder != self.destination("drafts")
            && !self
                .destination(if selected.junk { "inbox" } else { "junkemail" })
                .is_empty();
        self.ui.set_mail(selected);
        if reveal {
            self.reveal(idx);
        }
        true
    }

    pub(super) fn destination(&self, role: &str) -> &str {
        self.tree
            .iter()
            .find(|v| s(v, "role") == role)
            .map_or("", |v| s(v, "id"))
    }
    pub(super) fn change(&mut self, kind: &str, index: Option<usize>, destination: &str) {
        if self.ui.get_changing() || self.ui.get_sending() {
            return;
        }
        if self.browse.picks.active() {
            if index.is_none() {
                self.change_picks(kind, destination);
            }
            return;
        }
        let Some(idx) = self.target(index) else {
            return;
        };
        let item = &self.items[idx];
        let id = s(item, "id");
        let job = match kind {
            "report" => {
                if id != self.selected || !self.ui.get_mail().can_report || !self.ui.get_ready() {
                    return;
                }
                let in_junk = s(item, "folder") == self.destination("junkemail");
                let dest = self.destination(if in_junk { "inbox" } else { "junkemail" });
                let mode = if in_junk { "notJunk" } else { "junk" };
                json!({"op":"report","key":id,"source":s(item,"folder"),"destination":dest,"mode":mode})
            }
            "star" => json!({"op":"update","key":id,"flag":!flag(item,"flagged")}),
            "read" | "auto" => json!({"op":"update","key":id,"read":!flag(item,"read")}),
            _ => {
                let dest = match kind {
                    "move" => destination,
                    "trash" => self.destination("deleteditems"),
                    _ if s(item, "folder") == self.destination("archive") => {
                        self.destination("inbox")
                    }
                    _ => self.destination("archive"),
                };
                if dest.is_empty() || dest == s(item, "folder") {
                    self.notice("No matching destination folder.");
                    return;
                }
                json!({"op":"move","key":id,"source":s(item,"folder"),"destination":dest})
            }
        };
        self.browse.change = json!({"kind":kind,"item":item,"pinned":self.pinned(id),"destination":job["destination"],"report":job["mode"]});
        if kind == "auto" {
            self.browse.auto_read = id.to_owned();
        }
        self.ui.set_changing(true);
        self.request(job);
    }
    pub(super) fn auto_mark(&mut self) {
        if self.ui.get_mark_read()
            && !self.ui.get_changing()
            && self.ui.get_ready()
            && self.ui.get_mail().unread
            && !self.ui.get_draft_mail()
        {
            self.change("auto", None, "");
        }
    }
    pub(super) fn changed(&mut self, op: &str, id: &str, v: Value) {
        let change = self.browse.change.take();
        let kind = s(&change, "kind").to_owned();
        self.ui.set_changing(false);
        if kind == "undo" {
            let mut item = change["item"].clone();
            let new_id = if s(&v, "id").is_empty() {
                s(&item, "id").to_owned()
            } else {
                s(&v, "id").to_owned()
            };
            self.browse.undo = None;
            self.browse.hidden.remove(&new_id);
            item["id"] = json!(new_id);
            if let Some(pin) = change["localPin"].as_bool() {
                self.pin_in(s(&item, "folder"), &new_id, Some(pin));
                self.prefs();
            } else if flag(&change, "pinned") {
                self.browse.pins.insert(new_id.clone());
            }
            if !new_id.is_empty() && !self.items.iter().any(|v| s(v, "id") == new_id) {
                self.items.push(item);
            }
            self.notice(if s(&change, "report").is_empty() {
                "Move undone."
            } else if self.ui.get_demo() {
                "Sample message restored."
            } else {
                "Report corrected and message restored."
            });
            self.rows();
            self.page("list");
        } else if matches!(op, "move" | "report") {
            let prefix = match (s(&change, "report"), self.ui.get_demo()) {
                ("junk", false) => "Reported as junk. ",
                ("notJunk", false) => "Reported as not junk. ",
                _ => "",
            };
            self.removed(change, id, s(&v, "id"), s(&v, "destination"), prefix);
        } else if let Some(idx) = self.items.iter().position(|m| s(m, "id") == id) {
            if let Some(value) = v["read"].as_bool() {
                self.items[idx]["read"] = json!(value);
                if kind != "auto" && self.browse.auto_read == id {
                    self.browse.auto_read.clear();
                }
            }
            if let Some(value) = v["flag"].as_bool() {
                self.items[idx]["flagged"] = json!(value);
            }
            self.browse
                .patches
                .insert(id.to_owned(), self.items[idx].clone());
            self.rows();
        }
        if kind == "auto" && id != self.selected {
            self.auto_mark();
        }
        self.sync_tree();
    }
    pub(super) fn removed(
        &mut self,
        mut saved: Value,
        id: &str,
        moved: &str,
        dest: &str,
        prefix: &str,
    ) {
        let active = self.selected == id;
        let should_advance = (active || self.selected.is_empty())
            && self.ui.get_split()
            && !self.drafting()
            && self.ui.get_panel().is_empty()
            && (dest == self.destination("archive")
                || dest == self.destination("deleteditems")
                || !s(&saved, "report").is_empty());
        let pos = self
            .visible
            .iter()
            .position(|&i| s(&self.items[i], "id") == id);
        let mut next = None;
        let mut plan = None;
        if should_advance && let Some(at) = pos {
            next = self
                .visible
                .get(at + 1)
                .map(|&i| s(&self.items[i], "id").to_owned());
            if next.is_none() {
                let ids = self
                    .visible
                    .iter()
                    .map(|&i| s(&self.items[i], "id").to_owned())
                    .collect::<Vec<_>>();
                plan = Some(Advance {
                    previous: ids[..at].to_vec(),
                    known: ids.into_iter().collect(),
                    may_fetch_more: !self.cursor.is_empty() && self.browse.filter != "Pinned",
                });
            }
        }
        saved["localPin"] = json!(self.local_pin(id));
        if active {
            self.unselect();
        }
        if saved["localPin"].is_boolean() {
            self.pin_in(s(&saved["item"], "folder"), id, None);
            self.prefs();
        }
        self.items.retain(|m| s(m, "id") != id);
        self.browse.hidden.insert(id.to_owned());
        self.browse.pins.remove(id);
        self.rows();
        let title = self
            .tree
            .iter()
            .find(|m| s(m, "id") == dest)
            .map_or_else(|| "folder".into(), |v| self.folder_name(&self.id, v));
        self.notice(&format!("{prefix}Moved to {title}."));
        if !moved.is_empty() && !dest.is_empty() {
            saved["key"] = json!(moved);
            saved["destination"] = json!(dest);
            self.browse.undo = Some(batch::Undo::Single(saved));
            self.ui.set_can_undo(true);
        }
        // A move shifts Outlook's offsets. Refresh loaded pages before using
        // any continuation, even if the reader is closed or on a different row.
        if let Some(next) = next
            && let Some(idx) = self.items.iter().position(|v| s(v, "id") == next)
        {
            self.open(idx, true);
        }
        self.browse.advance = plan;
        self.page("list");
        self.browse.hidden.insert(id.to_owned());
    }
    pub(super) fn advance(&mut self, mut plan: Advance) {
        if !self.selected.is_empty()
            || !self.ui.get_split()
            || self.drafting()
            || !self.ui.get_panel().is_empty()
        {
            return;
        }
        let previous = plan.previous.iter().rev().find_map(|id| {
            self.visible
                .iter()
                .position(|&i| s(&self.items[i], "id") == id)
        });
        let start = previous.map_or(0, |i| i + 1);
        if let Some(&idx) = self
            .visible
            .iter()
            .skip(start)
            .find(|&&i| !plan.known.contains(s(&self.items[i], "id")))
        {
            self.open(idx, true);
        } else if plan.may_fetch_more && !self.cursor.is_empty() && self.browse.retry.is_empty() {
            // LoadPages already follows up to ten empty or filtered pages.
            // A second automatic continuation would permit an unbounded scan.
            plan.may_fetch_more = false;
            self.browse.advance = Some(plan);
            self.page("more");
        } else if let Some(i) = previous {
            self.open(self.visible[i], true);
        }
    }
    pub(super) fn undo(&mut self) {
        if !self.ui.get_can_undo() || self.ui.get_changing() {
            return;
        }
        self.browse.advance = None;
        match self.browse.undo.take() {
            Some(batch::Undo::Group(group)) => self.undo_group(group),
            Some(batch::Undo::Single(saved)) => self.undo_one(saved),
            None => {}
        }
    }

    fn undo_one(&mut self, saved: Value) {
        let mut job = json!({"op":"move","key":saved["key"],"source":saved["destination"],"destination":saved["item"]["folder"]});
        let correction = match s(&saved, "report") {
            "junk" if s(&saved["item"], "folder") == self.destination("inbox") => "notJunk",
            "junk" => "restore",
            "notJunk" => "junk",
            _ => "",
        };
        if !correction.is_empty() {
            job["op"] = json!("report");
            job["mode"] = json!(correction);
        }
        self.browse.change = saved;
        self.browse.change["kind"] = json!("undo");
        self.ui.set_changing(true);
        self.request(job);
    }
}
