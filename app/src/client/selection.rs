use super::*;
use slint::Model;

/// A range follows the displayed order (including pins), never a storage index.
/// Keep the source as well as the immutable ID so a move in Outlook drops the
/// message from the selection, even if it still matches an account-wide search.
#[derive(Default)]
pub(super) struct Picks {
    ids: HashMap<String, String>,
    anchor: String,
}

impl Picks {
    pub(super) fn active(&self) -> bool {
        !self.ids.is_empty()
    }

    fn contains(&self, item: &Value) -> bool {
        self.ids
            .get(s(item, "id"))
            .is_some_and(|folder| folder == s(item, "folder"))
    }

    fn add(&mut self, item: &Value) {
        self.ids
            .insert(s(item, "id").into(), s(item, "folder").into());
    }

    fn choose(&mut self, items: &[Value], order: &[usize], idx: usize, mode: &str) {
        let Some(end) = order.iter().position(|&i| i == idx) else {
            return;
        };
        let id = s(&items[idx], "id");
        if mode == "toggle-row" {
            self.anchor = id.into();
            if self.ids.remove(id).is_none() {
                self.add(&items[idx]);
            }
        } else {
            if mode != "add-range" {
                self.ids.clear();
            }
            let start = order
                .iter()
                .position(|&i| s(&items[i], "id") == self.anchor)
                .unwrap_or_else(|| {
                    self.anchor = id.into();
                    end
                });
            for &i in &order[start.min(end)..=start.max(end)] {
                self.add(&items[i]);
            }
        }
        if self.ids.is_empty() {
            self.anchor.clear();
        }
    }
}

impl Client {
    pub(super) fn pick_rows(&mut self, mode: &str, idx: usize) {
        if !self.ui.get_showing_list()
            || self.visible.is_empty()
            || (self.ui.get_changing() && s(&self.browse.change, "kind") != "auto")
        {
            return;
        }
        let mut picks = std::mem::take(&mut self.browse.picks);
        let focus = if mode == "select-all" {
            for &i in &self.visible {
                picks.add(&self.items[i]);
            }
            picks.anchor = s(&self.items[self.visible[0]], "id").into();
            picks.anchor.clone()
        } else {
            if !self.visible.contains(&idx) {
                self.browse.picks = picks;
                return;
            }
            if !picks.active()
                && let Some(start) = self.target(None)
            {
                picks.anchor = s(&self.items[start], "id").into();
                picks.add(&self.items[start]);
            }
            picks.choose(&self.items, &self.visible, idx, mode);
            s(&self.items[idx], "id").to_string()
        };
        // Modified clicks never load the body, fetch images or mark a row read.
        if !self.selected.is_empty() {
            self.unselect();
        }
        self.browse.advance = None;
        self.next_after_page = None;
        self.browse.pending_action.clear();
        self.ui.invoke_end_input();
        self.browse.picks = picks;
        self.browse.focused = if self.browse.picks.active() {
            focus
        } else {
            String::new()
        };
        self.refresh_picks();
    }

    pub(super) fn extend_rows(&mut self, forward: bool) {
        if let Some(current) = self.target(None)
            && let Some(pos) = self.visible.iter().position(|&i| i == current)
            && let Some(&idx) = self.visible.get(if forward {
                pos + 1
            } else {
                pos.saturating_sub(1)
            })
        {
            self.pick_rows("range", idx);
            self.reveal(idx);
        }
    }

    pub(super) fn clear_picks(&mut self) {
        if self.browse.picks.active() {
            self.browse.picks = Picks::default();
            self.browse.focused.clear();
            self.refresh_picks();
        }
    }

    // Update only changed tiles. Replacing the model during a mouse click can
    // destroy the active pointer target and reset the user's scroll position.
    fn refresh_picks(&mut self) {
        self.reconcile_picks();
        let rows = self.ui.get_rows();
        for (pos, &idx) in self.visible.iter().enumerate() {
            let marked = self.picked(idx);
            if let Some(mut row) = rows.row_data(pos)
                && row.marked != marked
            {
                row.marked = marked;
                rows.set_row_data(pos, row);
            }
        }
        self.ui
            .set_focus_index(self.focused().map_or(-1, |i| i as i32));
    }

    pub(super) fn can_move_to(&self, folder: &str) -> bool {
        if self.browse.picks.active() {
            self.browse
                .picks
                .ids
                .values()
                .any(|source| source != folder)
        } else {
            self.active_folder() != folder
        }
    }

    pub(super) fn picked(&self, idx: usize) -> bool {
        self.browse.picks.contains(&self.items[idx])
    }

    pub(super) fn reconcile_picks(&mut self) {
        if self.browse.batch.is_some() {
            return;
        }
        let mut state = SelectionState::default();
        if self.browse.picks.active() {
            let mut retained = HashMap::new();
            let archive = self.destination("archive");
            let deleted = self.destination("deleteditems");
            state.archived = true;
            for &idx in &self.visible {
                let item = &self.items[idx];
                if !self.picked(idx) {
                    continue;
                }
                let source = s(item, "folder");
                retained.insert(s(item, "id").to_string(), source.to_string());
                state.count += 1;
                state.mark_read |= !flag(item, "read");
                state.flag |= !flag(item, "flagged");
                state.pin |= !self.item_pinned(item);
                state.archived &= source == archive;
                state.deletable |= source != deleted;
            }
            let picks = &mut self.browse.picks;
            picks.ids = retained;
            if !picks.active() {
                picks.anchor.clear();
                self.browse.focused.clear();
            }
        }
        self.ui.set_picks(state);
    }
}
