use super::*;

// Requests in the "change" scope supersede one another. Keep one in flight,
// and remember only confirmed moves for a single, reversible user action.
pub(super) enum Undo {
    Single(Value),
    Group(Vec<Entry>),
}

pub(super) struct Entry {
    item: Value,
    pin: Option<bool>,
    pinned: bool,
    moved_id: String,
    destination: String,
}

enum Action {
    Read(bool),
    Flag(bool),
    Move(String),
    Restore,
}

pub(super) struct Batch {
    action: Action,
    entries: Vec<Entry>,
    done: usize,
    stopping: bool,
}

impl Batch {
    fn job(&self) -> Value {
        let entry = &self.entries[self.done];
        let item = &entry.item;
        match &self.action {
            Action::Read(read) => json!({"op":"update","key":item["id"],"read":read}),
            Action::Flag(flag) => json!({"op":"update","key":item["id"],"flag":flag}),
            Action::Move(dest) => {
                json!({"op":"move","key":item["id"],"source":item["folder"],"destination":dest})
            }
            Action::Restore => {
                json!({"op":"move","key":entry.moved_id,"source":entry.destination,"destination":item["folder"]})
            }
        }
    }

    fn accept(&mut self, event: &Value, response: &Value) -> bool {
        let job = self.job();
        if !flag(event, "ok") || event["key"] != job["key"] || response["key"] != job["key"] {
            return false;
        }
        match &self.action {
            Action::Read(value) if response["read"] != *value => return false,
            Action::Flag(value) if response["flag"] != *value => return false,
            Action::Move(_) | Action::Restore => {
                let id = s(response, "id");
                if id.is_empty() || job["destination"] != response["destination"] {
                    return false;
                }
                let entry = &mut self.entries[self.done];
                entry.moved_id = id.into();
                if matches!(self.action, Action::Move(_)) {
                    entry.destination = s(response, "destination").into();
                }
            }
            _ => {}
        }
        self.done += 1;
        true
    }
}

impl Client {
    pub(super) fn change_picks(&mut self, kind: &str, folder: &str) {
        if self.ui.get_changing() || self.ui.get_sending() || !self.browse.picks.active() {
            return;
        }
        let state = self.ui.get_picks();
        let action = match kind {
            "pin" => {
                let ids: Vec<_> = self
                    .visible
                    .iter()
                    .copied()
                    .filter(|&i| self.picked(i))
                    .collect();
                for idx in ids {
                    let item = &self.items[idx];
                    let source = s(item, "folder").to_owned();
                    let id = s(item, "id").to_owned();
                    self.pin_in(&source, &id, Some(state.pin));
                }
                self.prefs();
                self.rows();
                return;
            }
            "read" => Action::Read(state.mark_read),
            "star" => Action::Flag(state.flag),
            "archive" => Action::Move(
                self.destination(if state.archived { "inbox" } else { "archive" })
                    .into(),
            ),
            "trash" => Action::Move(self.destination("deleteditems").into()),
            "move" => Action::Move(folder.into()),
            _ => return,
        };
        if let Action::Move(dest) = &action
            && (dest.is_empty() || !self.tree.iter().any(|row| s(row, "id") == dest))
        {
            self.notice("No matching destination folder.");
            return;
        }
        let mut entries = Vec::new();
        for &idx in &self.visible {
            if !self.picked(idx) {
                continue;
            }
            let item = &self.items[idx];
            let id = s(item, "id");
            let source = s(item, "folder");
            // In a mixed selection apply a single intent. Never toggle matching
            // rows the other way, or move a message into its own folder.
            let unchanged = match &action {
                Action::Read(value) => flag(item, "read") == *value,
                Action::Flag(value) => flag(item, "flagged") == *value,
                Action::Move(dest) => dest == source,
                Action::Restore => unreachable!(),
            };
            if unchanged {
                continue;
            }
            entries.push(Entry {
                item: item.clone(),
                pin: self.options(&self.id)["messagePins"][key(source)][key(id)].as_bool(),
                pinned: self.item_pinned(item),
                moved_id: String::new(),
                destination: String::new(),
            });
        }
        self.start_batch(action, entries);
    }

    pub(super) fn undo_group(&mut self, entries: Vec<Entry>) {
        self.clear_picks();
        self.start_batch(Action::Restore, entries);
    }

    fn start_batch(&mut self, action: Action, entries: Vec<Entry>) {
        if entries.is_empty() {
            return;
        }
        self.notice("");
        self.browse.undo = None;
        self.browse.advance = None;
        self.next_after_page = None;
        self.ui.set_changing(true);
        let batch = Batch {
            action,
            entries,
            done: 0,
            stopping: false,
        };
        if self.changes.pending(&self.id) {
            self.ui.set_batch_progress("Waiting for changes…".into());
            self.browse.batch = Some(batch);
        } else {
            self.next_batch_item(batch);
        }
    }

    pub(super) fn resume_batch(&mut self) {
        if let Some(batch) = self.browse.batch.take() {
            if batch.stopping {
                self.ui.set_changing(false);
                self.ui.set_batch_progress("".into());
            } else {
                self.next_batch_item(batch);
            }
        }
    }

    fn next_batch_item(&mut self, batch: Batch) {
        self.ui
            .set_batch_progress(format!("{} / {}", batch.done + 1, batch.entries.len()).into());
        let job = batch.job();
        self.browse.batch = Some(batch);
        self.request(job);
    }

    pub(super) fn stop_batch(&mut self) {
        if let Some(batch) = &mut self.browse.batch {
            batch.stopping = true;
            self.ui.set_batch_progress("Stopping…".into());
        }
    }

    pub(super) fn batch_result(&mut self, event: &Value, response: Value) {
        let Some(mut batch) = self.browse.batch.take() else {
            return;
        };
        let success = batch.accept(event, &response);
        let total = batch.entries.len();
        if success && !batch.stopping && batch.done < total {
            self.next_batch_item(batch);
            return;
        }
        self.ui.set_changing(false);
        self.ui.set_batch_progress("".into());
        let done = batch.done;
        let left = batch.entries.split_off(done);
        let noun = if done == 1 { "message" } else { "messages" };
        let mut undo = None;
        let mut save_pins = false;
        let mut reload = false;
        let mut counts = HashMap::<&str, i64>::new();
        for entry in &batch.entries {
            let folder = s(&entry.item, "folder");
            let read = flag(&entry.item, "read");
            match batch.action {
                Action::Read(value) => {
                    *counts.entry(folder).or_default() += read as i64 - value as i64;
                }
                Action::Move(_) | Action::Restore if !read => {
                    let direction = if matches!(batch.action, Action::Restore) { 1 } else { -1 };
                    *counts.entry(folder).or_default() += direction;
                    *counts.entry(&entry.destination).or_default() -= direction;
                }
                _ => {}
            }
        }
        let account = self.id.clone();
        for (folder, delta) in counts {
            self.unread_delta(&account, folder, delta);
        }
        let label = match batch.action {
            Action::Move(ref dest) => {
                if done == total {
                    self.clear_picks();
                }
                for entry in &batch.entries {
                    let id = s(&entry.item, "id");
                    if entry.pin.is_some() {
                        self.pin_in(s(&entry.item, "folder"), id, None);
                        save_pins = true;
                    }
                    self.browse.pins.remove(id);
                }
                let moved: HashSet<_> = batch.entries.iter().map(|e| s(&e.item, "id")).collect();
                self.items.retain(|m| !moved.contains(s(m, "id")));
                reload = done > 0;
                if reload {
                    undo = Some(Undo::Group(batch.entries));
                }
                let title = self
                    .tree
                    .iter()
                    .find(|row| s(row, "id") == dest)
                    .map_or_else(|| "folder".into(), |row| self.folder_name(&self.id, row));
                format!("Moved {done} {noun} to {title}.")
            }
            Action::Restore => {
                let mut existing: HashSet<_> =
                    self.items.iter().map(|v| s(v, "id").to_string()).collect();
                for entry in batch.entries {
                    let mut item = entry.item;
                    let id = entry.moved_id;
                    if entry.pin.is_some() {
                        self.pin_in(s(&item, "folder"), &id, entry.pin);
                        save_pins = true;
                    } else if entry.pinned {
                        self.browse.pins.insert(id.clone());
                    }
                    self.browse.hidden.remove(&id);
                    if existing.insert(id.clone()) {
                        item["id"] = json!(id);
                        self.items.push(item);
                    }
                }
                if !left.is_empty() {
                    undo = Some(Undo::Group(left));
                }
                reload = done > 0;
                format!("Restored {done} {noun}.")
            }
            Action::Read(value) | Action::Flag(value) => {
                let key = if matches!(batch.action, Action::Read(_)) {
                    "read"
                } else {
                    "flagged"
                };
                let updated: HashSet<_> = batch.entries.iter().map(|e| s(&e.item, "id")).collect();
                for item in &mut self.items {
                    if updated.contains(s(item, "id")) {
                        item[key] = json!(value);
                        self.browse
                            .patches
                            .insert(s(item, "id").into(), item.clone());
                    }
                }
                // The icons now reflect the new state. Keep the selection for
                // further actions unless the active filter excludes those rows.
                String::new()
            }
        };
        if save_pins {
            self.prefs();
        }
        self.rows();
        // A lost reply can leave server state ahead of the client. Refresh
        // without replaying the request or claiming an unconfirmed success.
        let reconcile = !success && s(event, "code") != "auth";
        if reload || reconcile {
            self.page("list");
            if let Some(Undo::Group(entries)) = &undo
                && matches!(batch.action, Action::Move(_))
            {
                self.browse
                    .hidden
                    .extend(entries.iter().map(|e| s(&e.item, "id").to_owned()));
            }
        }
        if reconcile && s(event, "code") != "throttled" {
            self.sync_tree();
        }
        if s(event, "code") == "auth" {
            self.ui.set_auth_error(true);
        }
        if done < total {
            let msg = match (success, s(event, "message")) {
                (true, _) => "Stopped.",
                (_, "") => "Could not confirm the last change. Refresh to check.",
                (_, reason) => reason,
            };
            self.notice(&format!("{done} of {total} completed. {msg}"));
        } else {
            self.notice(&label);
        }
        self.ui.set_can_undo(undo.is_some());
        self.browse.undo = undo;
    }
}
