use super::*;

#[derive(Default)]
pub(super) struct Devices {
    observed: HashMap<String, Value>,
    queue: std::collections::VecDeque<String>,
    running: Option<(String, Value)>,
    status: HashMap<String, String>,
    debounce: Timer,
}

impl Client {
    fn sync_enabled(&self, id: &str) -> bool {
        !self.ui.get_demo() && !id.is_empty() && flag(self.options(id), "syncEnabled")
    }

    pub(super) fn show_sync(&self) {
        let id = self.managed();
        let running = self
            .desk
            .devices
            .running
            .as_ref()
            .is_some_and(|(owner, _)| *owner == id);
        let waiting = self.desk.devices.queue.contains(&id);
        let enabled = self.sync_enabled(&id);
        self.ui.set_sync_enabled(enabled);
        self.ui.set_sync_working(running || waiting);
        self.ui
            .set_sync_appearance(enabled && s(&self.desk.options, "syncAppearanceWith") == id);
        self.ui.set_sync_feedback(if !enabled {
            "Off on this computer".into()
        } else if running {
            "Syncing…".into()
        } else if waiting {
            "Changes waiting to sync".into()
        } else {
            self.desk
                .devices
                .status
                .get(&id)
                .map_or("Ready to sync", String::as_str)
                .into()
        });
    }

    // Only a setting or pin change schedules a write. Opening mail, searching
    // and navigating folders do not initiate a preference sync.
    fn watched_settings(&self, id: &str) -> Value {
        let options = self.options(id);
        let appearance = s(&self.desk.options, "syncAppearanceWith") == id;
        let prefs = &self.desk.options;
        let folders: Vec<_> = list(&prefs["pins"])
            .iter()
            .filter(|p| s(p, "account") == id)
            .map(|p| s(p, "folder"))
            .collect();
        json!([
            options["alias"],
            options["folderNames"],
            options["messagePins"],
            folders,
            appearance.then(|| json!([
                prefs["theme"],
                prefs["palette"],
                prefs["layout"],
                prefs["singleLine"],
                prefs["size"],
                prefs["serif"],
                prefs["showCounts"]
            ]))
        ])
    }

    pub(super) fn queue_preferences(&mut self, force: bool) {
        if self.ui.get_demo() {
            return;
        }
        for a in &self.accounts {
            let id = s(a, "id");
            if !self.sync_enabled(id) {
                self.desk.devices.observed.remove(id);
                self.desk.devices.queue.retain(|queued| queued != id);
                continue;
            }
            let value = self.watched_settings(id);
            if force || self.desk.devices.observed.get(id) != Some(&value) {
                self.desk.devices.observed.insert(id.to_string(), value);
                if !self.desk.devices.queue.iter().any(|q| q == id) {
                    self.desk.devices.queue.push_back(id.to_string());
                }
            }
        }
        if !self.desk.devices.queue.is_empty() {
            self.desk.devices.debounce.start(
                TimerMode::SingleShot,
                Duration::from_millis(1300),
                || crate::with_client(Client::next_sync),
            );
        }
        self.show_sync();
    }

    pub(super) fn sync_command(&mut self, kind: &str) {
        let id = self.managed();
        if id.is_empty() || self.ui.get_demo() || self.ui.get_panel() != "device-sync" {
            return;
        }
        let enabled = self.sync_enabled(&id);
        match kind {
            "toggle-sync" => {
                let first = !self.accounts.iter().any(|a| self.sync_enabled(s(a, "id")));
                self.options_mut(&id)["syncEnabled"] = json!(!enabled);
                if enabled {
                    if let Some(o) = self.options_mut(&id).as_object_mut() {
                        o.remove("syncBase");
                        o.remove("syncedAppearance");
                    }
                    if s(&self.desk.options, "syncAppearanceWith") == id {
                        self.desk.options["syncAppearanceWith"] = Value::Null;
                    }
                    self.desk.devices.status.remove(&id);
                } else if first {
                    self.desk.options["syncAppearanceWith"] = json!(id);
                }
                self.prefs();
            }
            "toggle-sync-appearance" if enabled => {
                self.desk.options["syncAppearanceWith"] =
                    if s(&self.desk.options, "syncAppearanceWith") == id {
                        Value::Null
                    } else {
                        json!(id)
                    };
                self.prefs();
            }
            "sync-now" if enabled && !self.ui.get_sync_working() => {
                self.desk.devices.queue.push_front(id);
            }
            _ => return,
        }
        self.next_sync();
    }

    fn next_sync(&mut self) {
        if self.desk.devices.running.is_some()
            || self.ui.get_deleting()
            || self.ui.get_signing()
            || self.ui.get_demo()
            || self.ui.get_loading()
        {
            return;
        }
        while let Some(id) = self.desk.devices.queue.pop_front() {
            if !self.sync_enabled(&id) || !self.accounts.iter().any(|a| s(a, "id") == id) {
                continue;
            }
            self.desk.devices.running = Some((id.clone(), self.desk.options.clone()));
            self.request(json!({"op":"syncSettings","account":id,"folder":""}));
            break;
        }
        self.show_sync();
    }

    pub(super) fn preferences_ready(&mut self, account: &str, event: &Value, mut v: Value) {
        let Some((id, before)) = self.desk.devices.running.take() else {
            return;
        };
        if id == account && self.sync_enabled(account) && !self.ui.get_deleting() {
            if !flag(event, "ok") || !v["options"].is_object() {
                let feedback = match s(event, "code") {
                    "sync" => s(event, "message"),
                    "auth" => "Reconnect this account to sync. Your changes are saved locally.",
                    "network" => "Offline. Changes are local and will sync when connected.",
                    _ => "Sync paused. Settings are local. Try again or check mailbox permissions.",
                };
                self.desk.devices.status.insert(id, feedback.to_string());
            } else if before != self.desk.options {
                // The user changed something during the round trip. Merge a
                // fresh local snapshot instead of replacing their newer edits.
                if !self.desk.devices.queue.contains(&id) {
                    self.desk.devices.queue.push_back(id);
                }
            } else {
                let old_alias = s(self.options(&id), "alias").to_owned();
                self.desk
                    .devices
                    .status
                    .insert(id.clone(), format!("Last synced at {}", s(&v, "time")));
                let next = v["options"].take();
                if next != self.desk.options {
                    let reflow = ["size", "theme", "palette", "serif"]
                        .iter()
                        .any(|key| before[*key] != next[*key]);
                    let pins_changed = before["accounts"][key(&id)]["messagePins"]
                        != next["accounts"][key(&id)]["messagePins"];
                    self.desk.options = next;
                    let watched = self.watched_settings(&id);
                    self.desk.devices.observed.insert(id.clone(), watched);
                    self.apply_prefs();
                    self.profile();
                    self.folders();
                    self.rows();
                    if self.managed() == id {
                        self.ui.set_account_caption(
                            format!("{}  ·  {}", self.name(&id), self.address(&id)).into(),
                        );
                        if self.ui.get_alias_value().as_str() == old_alias {
                            self.ui
                                .set_alias_value(s(self.options(&id), "alias").into());
                        }
                    }
                    self.prefs();
                    if reflow && !self.selected.is_empty() {
                        self.load(true);
                    }
                    if pins_changed && self.id == id && !self.searching() && !self.folder.is_empty()
                    {
                        self.check_pins();
                    }
                }
            }
        }
        self.next_sync();
    }
}
