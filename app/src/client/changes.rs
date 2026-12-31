use super::*;
use slint::Model;
use std::collections::VecDeque;

// Keep only the row summary and the exact intent. Neither the reader nor
// the current folder is authoritative once a background reply arrives.
struct Pending {
    seq: Option<u64>,
    listing: u64,
    job: Value,
    saved: Value,
}

impl Pending {
    fn account(&self) -> &str {
        s(&self.job, "account")
    }
    fn id(&self) -> &str {
        s(&self.job, "key")
    }
    fn filing(&self) -> bool {
        matches!(s(&self.job, "op"), "report" | "move")
    }
    fn undo(&self) -> bool {
        s(&self.saved, "kind") == "undo"
    }
    fn edit(&self) -> Option<(&'static str, bool)> {
        self.job["read"]
            .as_bool()
            .map(|v| ("read", v))
            .or_else(|| self.job["flag"].as_bool().map(|v| ("flagged", v)))
    }
    fn confirmed(&self, event: &Value) -> bool {
        let reply = &event["value"];
        flag(event, "ok")
            && ["op", "account", "folder", "key"]
                .iter()
                .all(|&k| event[k] == self.job[k])
            && reply["key"] == self.job["key"]
            && if self.filing() {
                !s(reply, "id").is_empty() && reply["destination"] == self.job["destination"]
            } else {
                reply["read"] == self.job["read"] && reply["flag"] == self.job["flag"]
            }
    }
}

#[derive(Default)]
pub(super) struct Changes(VecDeque<Pending>);

impl Changes {
    pub(super) fn is_empty(&self) -> bool {
        self.0.is_empty()
    }
    pub(super) fn pending(&self, account: &str) -> bool {
        self.0.iter().any(|p| p.account() == account)
    }
    pub(super) fn filing(&self, account: &str) -> bool {
        self.0.iter().any(|p| p.account() == account && p.filing())
    }
    pub(super) fn moving(&self, account: &str, id: &str) -> bool {
        self.0
            .iter()
            .any(|p| p.account() == account && p.id() == id && p.filing())
    }
    // Lists, searches and pin lookups may predate a gesture. Overlay queued
    // intent until its receipt, including after switching away and back.
    pub(super) fn apply(&self, account: &str, item: &mut Value) -> bool {
        for p in &self.0 {
            if account != p.account() || s(item, "id") != p.id() {
                continue;
            }
            if p.filing() {
                return item["folder"] != p.job["source"];
            }
            if let Some((field, value)) = p.edit() {
                item[field] = json!(value);
            }
        }
        true
    }
}

impl Client {
    pub(super) fn change_status(&self) {
        let mut actions = self
            .changes
            .0
            .iter()
            .filter(|c| c.account() == self.id && s(&c.saved, "kind") != "auto");
        let text = match (actions.next(), actions.next()) {
            (None, _) => String::new(),
            (_, Some(_)) => format!("Saving {} changes…", 2 + actions.count()),
            (Some(p), _) if p.undo() => "Undoing…".into(),
            (Some(p), _) => match s(&p.job, "mode") {
                "junk" => "Reporting junk…",
                "notJunk" => "Reporting as not junk…",
                _ if p.filing() => "Moving message…",
                _ => "Saving change…",
            }
            .into(),
        };
        self.ui.set_change_status(text.into());
    }

    // One writer per account. A read, another account or a subsequent user
    // gesture need never wait on the report verification loop.
    fn dispatch_change(&mut self, account: &str) {
        if let Some(p) = self.changes.0.iter_mut().find(|p| p.account() == account)
            && p.seq.is_none()
        {
            p.seq = Some(self.transport.issue(p.job.clone()));
        }
    }

    pub(super) fn queue_change(&mut self, mut job: Value, saved: Value) {
        let account = self.id.clone();
        let id = s(&job, "key").to_owned();
        if self.changes.moving(&account, &id) {
            return;
        }
        job["account"] = json!(account);
        job["folder"] = json!(self.folder);
        let p = Pending {
            seq: None,
            listing: self.listing_id,
            job,
            saved,
        };
        let edit = p.edit();
        let undo = p.undo();
        let dest = s(&p.job, "destination").to_owned();
        let report = s(&p.job, "op") == "report";
        self.changes.0.push_back(p);
        self.dispatch_change(&account);
        self.change_status();
        if let Some((field, value)) = edit {
            self.set_row_mark(&id, field, value);
        } else {
            self.browse.undo = None;
            self.notice("");
            if !undo {
                self.hide_filed_row(&id, &dest, report);
            }
        }
    }

    fn set_row_mark(&mut self, id: &str, field: &str, value: bool) {
        if let Some(item) = self.items.iter_mut().find(|m| s(m, "id") == id) {
            let changed = flag(item, field) != value;
            item[field] = json!(value);
            self.browse.patches.insert(id.into(), item.clone());
            if changed {
                // Keep the existing list model and scroll position when an
                // automatic read or flag only changes one visible row.
                let rows = self.ui.get_rows();
                if !matches!(self.browse.filter.as_str(), "Unread" | "Flagged")
                    && let Some(pos) = self
                        .visible
                        .iter()
                        .position(|&i| s(&self.items[i], "id") == id)
                    && let Some(mut row) = rows.row_data(pos)
                {
                    if field == "read" {
                        row.unread = !value;
                    } else {
                        row.starred = value;
                    }
                    rows.set_row_data(pos, row);
                    if self.selected == id {
                        self.selection(false);
                    }
                } else {
                    self.rows();
                }
            }
        }
    }

    // Update the two local count displays from confirmed changes. Periodic
    // folder sync still corrects changes made in Outlook or on other devices.
    pub(super) fn unread_delta(&mut self, account: &str, folder: &str, delta: i64) {
        if delta == 0 {
            return;
        }
        let Some(row) = self
            .desk
            .trees
            .get_mut(account)
            .and_then(|tree| tree.iter_mut().find(|m| s(m, "id") == folder))
        else {
            return;
        };
        let unread = num(row, "unread").saturating_add_signed(delta);
        row["unread"] = json!(unread);
        if s(row, "role") == "inbox" {
            self.counts.insert(account.into(), unread);
        }
        if account == self.id
            && let Some(f) = self.tree.iter_mut().find(|m| s(m, "id") == folder)
        {
            f["unread"] = json!(unread);
        }
        if self.ui.get_show_counts() {
            self.profile();
            self.folders();
        }
    }

    fn finish_mark(&mut self, p: &Pending, field: &str, value: bool, ok: bool) {
        let old = flag(&p.saved["item"], field);
        if ok && field == "read" {
            self.unread_delta(
                p.account(),
                s(&p.saved["item"], "folder"),
                old as i64 - value as i64,
            );
        }
        // A later toggle or move already contains the optimistic snapshot.
        // Correct its rollback point without overwriting newer user input.
        for later in &mut self.changes.0 {
            if later.account() == p.account() && later.id() == p.id() {
                if !ok {
                    later.saved["item"][field] = json!(old);
                }
                if later.edit().is_some_and(|(f, _)| f == field) {
                    return;
                }
            }
        }
        if p.account() == self.id {
            if !ok && self.browse.auto_read == p.id() && field == "read" {
                self.browse.auto_read.clear();
            }
            self.set_row_mark(p.id(), field, if ok { value } else { old });
        }
    }

    fn restore_row(&mut self, saved: &Value, id: &str) {
        self.browse.hidden.remove(id);
        if flag(saved, "pinned") {
            self.browse.pins.insert(id.into());
        }
        if !self.items.iter().any(|row| s(row, "id") == id) {
            let mut item = saved["item"].clone();
            item["id"] = json!(id);
            let index = saved["index"]
                .as_u64()
                .map_or(self.items.len(), |n| n as usize);
            self.items.insert(index.min(self.items.len()), item);
        }
        self.rows();
    }

    fn finish_filing(&mut self, p: &Pending, event: &Value, ok: bool) {
        let account = p.account();
        let source = s(&p.job, "source");
        let dest = s(&p.job, "destination");
        let moved = s(&event["value"], "id");
        let same = account == self.id && self.listing_id == p.listing;
        let uncertain = matches!(s(event, "code"), "report" | "conflict" | "network")
            || flag(event, "ok") != ok;
        // A complete, idle folder has no continuation to invalidate. A
        // confirmed filing or a definite rejection needs no network reload.
        if account == self.id
            && (same || self.folder == source || self.folder == dest || self.wide_search())
            && (!same
                || uncertain
                || !ok && s(&p.job, "op") == "move" && s(event, "code") == "mail"
                || self.searching()
                || self.ui.get_busy()
                || !self.browse.retry.is_empty()
                || (ok && !self.cursor.is_empty()))
        {
            self.browse.rebuild = true;
        }
        if !ok {
            // On an ambiguous reply, only the fresh server listing can say
            // where the message went. Never repeat the report or move.
            if same && !p.undo() {
                self.browse.hidden.remove(p.id());
                if !uncertain {
                    self.restore_row(&p.saved, p.id());
                }
            }
            if uncertain {
                self.request(json!({"op":"folders","account":account}));
            }
            return;
        }
        if !flag(&p.saved["item"], "read") {
            self.unread_delta(account, source, -1);
            self.unread_delta(account, dest, 1);
        }
        if let Some(pin) = p.saved["localPin"].as_bool() {
            let pins =
                &mut self.options_mut(account)["messagePins"][key(s(&p.saved["item"], "folder"))];
            if p.undo() {
                pins[key(moved)] = json!(pin);
            } else if let Some(all) = pins.as_object_mut() {
                all.remove(&key(p.id()));
            }
            self.prefs();
        }
        if !same {
            return;
        }
        if p.undo() {
            self.restore_row(&p.saved, moved);
        } else {
            self.browse.hidden.insert(p.id().into());
        }
        if self.changes.filing(account) || self.browse.batch.is_some() {
            return;
        }
        if p.undo() {
            self.notice(if s(&p.saved, "report").is_empty() {
                "Move undone."
            } else if self.ui.get_demo() {
                "Sample message restored."
            } else {
                "Report corrected and message restored."
            });
        } else {
            let prefix = match (s(&p.saved, "report"), self.ui.get_demo()) {
                ("junk", false) => "Reported as junk. ",
                ("notJunk", false) => "Reported as not junk. ",
                _ => "",
            };
            self.offer_undo(p.saved.clone(), moved, dest, prefix);
        }
    }

    pub(super) fn finish_change(&mut self, event: &Value) -> bool {
        let seq = num(event, "n");
        let Some(index) = self.changes.0.iter().position(|p| p.seq == Some(seq)) else {
            return false;
        };
        let p = self.changes.0.remove(index).unwrap();
        let ok = p.confirmed(event);
        if let Some((field, value)) = p.edit() {
            self.finish_mark(&p, field, value, ok);
        } else {
            self.finish_filing(&p, event, ok);
        }
        if !ok {
            if p.account() == self.id && s(event, "code") == "auth" {
                self.ui.set_auth_error(true);
            }
            let reason = s(event, "message");
            let action = match s(&p.job, "op") {
                "report" => "Junk report",
                "move" => "Move",
                _ => "Message update",
            };
            let detail = if reason.is_empty() {
                "Could not confirm this change."
            } else {
                reason
            };
            self.notice(&format!("{} · {action} · {detail}", self.name(p.account())));
        }
        self.dispatch_change(p.account());
        self.change_status();
        if self.id == p.account() {
            if !self.changes.filing(&self.id) {
                if std::mem::take(&mut self.browse.rebuild) {
                    // Moves shift Outlook's offsets. Coalesce a burst into one
                    // rebuild, preserving the hidden rows across the reply.
                    let hidden = std::mem::take(&mut self.browse.hidden);
                    self.page("list");
                    self.browse.hidden = hidden;
                } else if !self.ui.get_busy() && std::mem::take(&mut self.browse.queued) {
                    self.page("more");
                }
            }
            if !self.changes.pending(&self.id) {
                self.resume_batch();
            }
        }
        true
    }
}
