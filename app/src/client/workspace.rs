use super::*;
use slint::Model;

impl Client {
    pub(super) fn options(&self, id: &str) -> &Value {
        &self.desk.options["accounts"][key(id)]
    }
    pub(super) fn options_mut(&mut self, id: &str) -> &mut Value {
        &mut self.desk.options["accounts"][key(id)]
    }
    pub(super) fn opt(&self, name: &str) -> bool {
        flag(&self.desk.options, name)
    }
    pub(super) fn account_at(&self, i: usize) -> &str {
        self.accounts.get(i).map_or("", |a| s(a, "id"))
    }
    pub(super) fn active_index(&self) -> usize {
        self.accounts
            .iter()
            .position(|a| s(a, "id") == self.id)
            .unwrap_or(0)
    }
    pub(super) fn managed(&self) -> String {
        self.account_at(self.desk.managed).to_string()
    }
    pub(super) fn name(&self, id: &str) -> String {
        let alias = s(self.options(id), "alias");
        if alias.trim().is_empty() {
            self.accounts
                .iter()
                .find(|a| s(a, "id") == id)
                .map_or("Accounts", |a| s(a, "name"))
                .to_string()
        } else {
            alias.to_string()
        }
    }
    pub(super) fn address(&self, id: &str) -> &str {
        self.accounts
            .iter()
            .find(|a| s(a, "id") == id)
            .map_or("", |a| s(a, "address"))
    }
    pub(super) fn folder_name(&self, id: &str, f: &Value) -> String {
        self.options(id)["folderNames"][key(s(f, "id"))]
            .as_str()
            .filter(|x| !x.trim().is_empty())
            .unwrap_or(s(f, "name"))
            .to_string()
    }
    pub(super) fn prefs(&mut self) {
        if self.ui.get_loading() {
            return;
        }
        self.request(
            json!({"op":"prefs","dark":self.ui.global::<Theme>().get_night(),
            "compact":self.ui.get_compact(),"options":self.desk.options}),
        );
        self.queue_preferences(false);
    }
    pub(super) fn apply_prefs(&self) {
        let p = &self.desk.options;
        let theme = s(p, "theme");
        self.ui
            .global::<Theme>()
            .set_night(theme == "dark" || (theme == "system" && self.desk.system_dark));
        let colors = self.ui.global::<Theme>();
        let palette = colors.get_schemes().iter()
            .position(|scheme| scheme.key.as_str() == s(p, "palette")).unwrap_or_default();
        colors.set_palette_index(palette as i32);
        self.ui.set_theme_choice(theme.into());
        self.ui.set_layout_choice(s(p, "layout").into());
        self.apply_toolbar();
        self.ui.set_compact(self.opt("singleLine"));
        self.ui.set_show_counts(self.opt("showCounts"));
        self.ui.set_addresses(self.opt("addresses"));
        self.ui.set_private_pictures(self.opt("privatePictures"));
        self.ui.set_mark_read(self.opt("markRead"));
        self.ui.set_serif(self.opt("serif"));
        self.ui
            .set_font_size_pref(num(p, "size").clamp(16, 29) as i32);
        self.ui
            .set_list_fraction(p["listFraction"].as_f64().unwrap_or_default() as f32);
    }
    pub(super) fn preference(&mut self, name: &str, value: Value) {
        let redraw = matches!(name, "size" | "theme" | "palette" | "serif" | "privatePictures");
        self.desk.options[name] = value;
        self.apply_prefs();
        self.prefs();
        if name == "layout" {
            self.ui.set_hide_list(false);
        }
        if matches!(name, "showCounts" | "addresses") {
            self.profile();
            self.folders();
        }
        if redraw && !self.selected.is_empty() {
            self.load(true);
        }
        if name == "singleLine" {
            self.selection(true);
        }
    }
    pub(super) fn profile(&self) {
        self.ui.set_accounts(model(self.accounts.iter().map(|a| {
            let id = s(a, "id");
            let title = self.name(id);
            let short = title
                .split_whitespace()
                .filter_map(|word| word.chars().next())
                .take(2)
                .collect::<String>()
                .to_uppercase();
            IdentityRow {
                name: title.into(),
                address: s(a, "address").into(),
                initials: short.into(),
                selected: id == self.id,
                count: count(if self.ui.get_show_counts() {
                    *self.counts.get(id).unwrap_or(&0)
                } else {
                    0
                }),
            }
        })));
        let title = self.name(&self.id);
        self.ui.set_has_account(!self.id.is_empty());
        self.ui.set_email(self.address(&self.id).into());
        self.ui.set_initials(if self.id.is_empty() {
            "+".into()
        } else {
            title
                .split_whitespace()
                .filter_map(|word| word.chars().next())
                .take(2)
                .collect::<String>()
                .to_uppercase()
                .into()
        });
        self.ui.set_user(title.into());
    }
    pub(super) fn seed(&mut self, id: &str, tree: &[Value]) {
        if flag(self.options(id), "seeded") {
            return;
        }
        let options = self.options_mut(id);
        options["seeded"] = json!(true);
        options["expanded"] = json!(true);
        if !self.desk.options["pins"].is_array() {
            self.desk.options["pins"] = json!([]);
        }
        // Folder calls finish out of order. Keep first-run defaults in account order.
        let owner = self
            .accounts
            .iter()
            .position(|a| s(a, "id") == id)
            .unwrap_or_default();
        if let Some(pins) = self.desk.options["pins"].as_array_mut() {
            for f in tree {
                if matches!(s(f, "role"), "inbox" | "archive")
                    && !pins
                        .iter()
                        .any(|p| s(p, "account") == id && p["folder"] == f["id"])
                {
                    let at = pins
                        .iter()
                        .position(|p| {
                            self.accounts
                                .iter()
                                .position(|a| s(a, "id") == s(p, "account"))
                                .is_some_and(|n| n > owner)
                        })
                        .unwrap_or(pins.len());
                    pins.insert(at, json!({"account":id,"folder":f["id"]}));
                }
            }
        }
        self.prefs();
    }
    pub(super) fn row_entry(&self, owner: usize, index: usize, f: &Value) -> BoxEntry {
        let id = self.account_at(owner);
        let folder = s(f, "id");
        let icon = glyph(s(f, "role"));
        let order = list(&self.desk.options["pins"])
            .iter()
            .position(|p| s(p, "account") == id && s(p, "folder") == folder);
        BoxEntry {
            idx: index as i32,
            owner: owner as i32,
            title: self.folder_name(id, f).into(),
            glyph: icon.unwrap_or("folder").into(),
            order: order.map_or(-1, |i| i as i32),
            pinned: order.is_some(),
            count: count(if self.ui.get_show_counts() {
                num(f, "unread")
            } else {
                0
            }),
            depth: if icon.is_none() {
                num(f, "depth") as i32 + 1
            } else {
                0
            },
            active: id == self.id && folder == self.folder,
            account: self.name(id).into(),
            ..Default::default()
        }
    }
    pub(super) fn grouped(&self, owner: usize) -> Vec<BoxEntry> {
        let id = self.account_at(owner);
        let Some(tree) = self.desk.trees.get(id) else {
            return vec![];
        };
        let (mut standard, extra): (Vec<_>, Vec<_>) = tree
            .iter()
            .enumerate()
            .map(|(i, f)| self.row_entry(owner, i, f))
            .partition(|row| row.depth == 0);
        if !extra.is_empty() {
            let opened = flag(self.options(id), "customOpen");
            standard.push(BoxEntry {
                idx: -1,
                owner: owner as i32,
                title: "Custom Folders".into(),
                glyph: "folder".into(),
                section: true,
                opened,
                ..Default::default()
            });
            if opened {
                standard.extend(extra);
            }
        }
        standard
    }
    pub(super) fn folders(&self) {
        let mut sidebar = vec![];
        let mut pinned = vec![];
        for (pos, account) in self.accounts.iter().enumerate() {
            let id = s(account, "id");
            let opened = flag(self.options(id), "expanded");
            let broken = self.desk.failures.contains(id);
            let title = self.name(id);
            sidebar.push(BoxEntry {
                owner: pos as i32,
                idx: -1,
                kind: "account".into(),
                title: if broken {
                    format!("{title} · Retry").into()
                } else {
                    title.into()
                },
                opened,
                glyph: "folder".into(),
                ..Default::default()
            });
            if opened {
                sidebar.extend(self.grouped(pos));
            }
        }
        let mut managed_pins = vec![];
        for (order, pin) in list(&self.desk.options["pins"]).iter().enumerate() {
            let id = s(pin, "account");
            if let Some(owner) = self.accounts.iter().position(|a| s(a, "id") == id)
                && let Some((idx, f)) = self.desk.trees.get(id).and_then(|tree| {
                    tree.iter()
                        .enumerate()
                        .find(|(_, f)| s(f, "id") == s(pin, "folder"))
                })
            {
                let mut entry = self.row_entry(owner, idx, f);
                entry.kind = "favorite".into();
                entry.depth = 0;
                if self.ui.get_addresses() {
                    entry.account = format!("{}  ·  {}", entry.account, self.address(id)).into();
                }
                managed_pins.push(entry.clone());
                pinned.push(entry);
            } else if self.desk.trees.contains_key(id)
                && self.accounts.iter().any(|a| s(a, "id") == id)
            {
                managed_pins.push(BoxEntry {
                    idx: -1,
                    owner: -1,
                    title: "Folder unavailable".into(),
                    glyph: "folder".into(),
                    account: self.name(id).into(),
                    pinned: true,
                    kind: "favorite".into(),
                    order: order as i32,
                    ..Default::default()
                });
            }
        }
        let index = self
            .tree
            .iter()
            .position(|f| s(f, "id") == self.folder)
            .map_or(-1, |n| n as i32);
        if let Some(f) = self.tree.get(index as usize) {
            self.ui.set_box_title(self.folder_name(&self.id, f).into());
        }
        self.ui.set_folder_favorite(
            index >= 0
                && self.tree.get(index as usize).is_some_and(|f| {
                    self.row_entry(self.active_index(), index as usize, f)
                        .pinned
                }),
        );
        self.ui.set_sidebar_items(model(sidebar.into_iter()));
        self.ui.set_favorites(model(pinned.into_iter()));
        self.ui.set_managed_pins(model(managed_pins.into_iter()));
        self.ui.set_manage_folders(model(
            self.grouped(self.desk.managed)
                .into_iter()
                .filter(|f| !f.pinned),
        ));
        let active = self.grouped(self.active_index());
        self.ui.set_destinations(model(
            active
                .iter()
                .filter(|f| {
                    f.section
                        || self
                            .tree
                            .get(f.idx as usize)
                            .is_some_and(|folder| self.can_move_to(s(folder, "id")))
                })
                .cloned(),
        ));
        self.ui.set_folder(index);
        self.ui.set_folders(model(active.into_iter()));
        self.ui
            .set_expanded(flag(self.options(&self.id), "customOpen"));
    }

    pub(super) fn location(&self, arg: &str) -> Option<(String, String)> {
        let (a, i) = arg.split_once(':')?;
        let id = self.account_at(index(a));
        let f = self.desk.trees.get(id)?.get(index(i))?;
        Some((id.to_string(), s(f, "id").to_string()))
    }
    pub(super) fn navigation(&mut self, kind: &str, arg: &str) {
        match kind {
            "expand-account" | "custom" => {
                let owner = if arg.is_empty() {
                    self.active_index()
                } else {
                    index(arg)
                };
                let id = self.account_at(owner).to_owned();
                if id.is_empty() {
                    return;
                }
                if kind == "expand-account" && self.desk.failures.contains(&id) {
                    if id == self.id && self.ui.get_auth_error() {
                        self.connect(&id);
                    } else {
                        self.request(json!({"op":"folders","account":id}));
                    }
                    return;
                }
                let field = if kind == "custom" {
                    "customOpen"
                } else {
                    "expanded"
                };
                let value = !flag(self.options(&id), field);
                self.options_mut(&id)[field] = json!(value);
            }
            "go" | "favorite" | "rename" | "move-folder" => {
                let Some((owner, folder)) = self.location(arg) else {
                    return;
                };
                if kind == "go" {
                    self.ui.set_drawer(false);
                    if owner == self.id {
                        self.choose_folder(folder);
                    } else {
                        self.switch(owner, folder);
                    }
                    return;
                }
                if kind == "move-folder" {
                    if owner == self.id {
                        self.popup("");
                        self.change("move", None, &folder);
                    }
                    return;
                }
                if kind == "rename" {
                    if let Some(f) = self
                        .desk
                        .trees
                        .get(&owner)
                        .and_then(|tree| tree.iter().find(|f| s(f, "id") == folder))
                    {
                        self.ui.set_edit_folder(s(f, "name").into());
                        self.ui.set_folder_value(self.folder_name(&owner, f).into());
                        self.desk.rename = Some((owner, folder));
                        self.ui.set_overlay("rename".into());
                    }
                    return;
                }
                let pins = &mut self.desk.options["pins"];
                if !pins.is_array() {
                    *pins = json!([]);
                }
                let all = pins.as_array_mut().unwrap();
                if let Some(i) = all
                    .iter()
                    .position(|p| s(p, "account") == owner && s(p, "folder") == folder)
                {
                    all.remove(i);
                } else {
                    all.push(json!({"account":owner,"folder":folder}));
                }
            }
            "folder-save" => {
                if let Some((account, folder)) = self.desk.rename.take() {
                    let name = self
                        .ui
                        .get_folder_value()
                        .trim()
                        .chars()
                        .take(60)
                        .collect::<String>();
                    self.options_mut(&account)["folderNames"][key(&folder)] = json!(name);
                }
                self.ui.set_overlay("".into());
            }
            "unpin-missing" => {
                let Some(pins) = self.desk.options["pins"].as_array_mut() else {
                    return;
                };
                if index(arg) < pins.len() {
                    pins.remove(index(arg));
                }
            }
            "raise" | "lower" => {
                let Some(pins) = self.desk.options["pins"].as_array_mut() else {
                    return;
                };
                let i = index(arg);
                let next = if kind == "raise" {
                    i.saturating_sub(1)
                } else {
                    i.saturating_add(1)
                };
                if i < pins.len() && next < pins.len() {
                    pins.swap(i, next);
                }
            }
            _ => return,
        }
        self.prefs();
        self.folders();
    }
}
