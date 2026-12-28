use super::*;
use slint::Model;

impl Client {
    pub(super) fn connect(&mut self, id: &str) {
        if self.ui.get_signing() || self.ui.get_loading() || self.ui.get_deleting() {
            return;
        }
        self.desk.reconnect = id.to_owned();
        self.ui.set_nickname("".into());
        self.ui.set_client_id("".into());
        self.popup("connect");
        if !id.is_empty() && self.ui.get_has_client() {
            self.sign_in();
        }
    }
    pub(super) fn sign_in(&mut self) {
        if self.ui.get_signing() {
            return;
        }
        if !self.ui.get_has_client() && self.ui.get_client_id().trim().is_empty() {
            self.ui
                .set_error("Enter your Microsoft application ID to continue.".into());
            return;
        }
        self.ui.set_error("".into());
        self.ui.set_signing(true);
        self.request(json!({"op":"connect","account":self.desk.reconnect,"client":self.ui.get_client_id().trim()}));
    }
    pub(super) fn set_image_senders(&self) {
        let Some(account) = self.accounts.get(self.desk.managed) else {
            self.ui.set_image_senders(Default::default());
            return;
        };
        let direct = list(&account["directSenders"]);
        self.ui
            .set_image_senders(model(list(&account["imageSenders"]).iter().map(|sender| {
                let mode = if direct.contains(sender) {
                    "Direct"
                } else {
                    "VPN only"
                };
                format!("{mode}  ·  {}", sender.as_str().unwrap_or("")).into()
            })));
    }
    pub(super) fn settings(&mut self, panel: &str, account: usize) {
        self.desk.managed = account.min(self.accounts.len().saturating_sub(1));
        let id = self.managed();
        self.popup(panel);
        self.ui.set_manage_index(self.desk.managed as i32);
        self.show_sync();
        self.set_image_senders();
        self.ui.set_account_caption(if id.is_empty() {
            "No account connected".into()
        } else {
            format!("{}  ·  {}", self.name(&id), self.address(&id)).into()
        });
        self.ui
            .set_alias_value(s(self.options(&id), "alias").into());
        self.ui.set_editing_signature(false);
        self.ui.set_sig_index(-1);
        self.desk.sign_index = None;
        self.signature_menu(&id);
        self.folders();
        if panel == "updates" && self.ui.get_update_text().is_empty() {
            self.ui
                .set_update_text("Check for a signed update to Letter Hybrid.".into());
        }
    }
    pub(super) fn signature_menu(&self, id: &str) {
        let options = self.options(id);
        let all = list(&options["signatures"]);
        let default = s(options, "defaultSignature");
        let actual = &self.writing.signature;
        self.ui
            .set_signature_items(model(all.iter().enumerate().map(|(i, m)| NamedOption {
                label: s(m, "name").into(),
                value: s(m, "id").into(),
                description: if s(m, "id") == default { "Default" } else { "" }.into(),
                selected: if self.ui.get_settings_visible() {
                    Some(i) == self.desk.sign_index
                } else {
                    s(m, "id") == actual
                },
            })));
        let selected = all.iter().find(|m| s(m, "id") == actual);
        self.ui
            .set_signature_name(selected.map_or("", |v| s(v, "name")).into());
        self.ui
            .set_signature_preview(selected.map_or("", |v| s(v, "text")).into());
    }
    pub(super) fn select_signature(&mut self, requested: Option<usize>) {
        let id = self.managed();
        if id.is_empty() {
            return;
        }
        self.desk.sign_index = requested;
        let options = self.options(&id);
        let all = list(&options["signatures"]);
        let entry = requested.and_then(|i| all.get(i));
        self.ui.set_sig_index(requested.map_or(-1, |n| n as i32));
        self.ui
            .set_signature_title(entry.map_or("", |v| s(v, "name")).into());
        self.ui
            .set_signature_text(entry.map_or("", |v| s(v, "text")).into());
        self.ui
            .set_signature_default(entry.map_or(all.is_empty(), |v| {
                s(v, "id") == s(options, "defaultSignature")
            }));
        self.ui.set_editing_signature(true);
        self.ui.set_error("".into());
        self.signature_menu(&id);
    }
    pub(super) fn save_signature(&mut self, op: &str) {
        let account = self.managed();
        if account.is_empty() {
            return;
        }
        let mut all = list(&self.options(&account)["signatures"]).to_vec();
        let mut default = s(self.options(&account), "defaultSignature").to_owned();
        let selected = self.desk.sign_index.filter(|&n| n < all.len());
        if op == "delete" {
            if let Some(idx) = selected {
                if default == s(&all[idx], "id") {
                    default.clear();
                }
                all.remove(idx);
            }
        } else {
            let name = self.ui.get_signature_title().trim().to_string();
            let body = self.ui.get_signature_text().trim_end().to_owned();
            if name.is_empty()
                || name.chars().count() > 60
                || body.trim().is_empty()
                || body.chars().count() > 12000
            {
                self.ui.set_error(
                    "Enter a name up to 60 characters and signature text up to 12,000 characters."
                        .into(),
                );
                return;
            }
            let id = selected
                .map(|n| s(&all[n], "id").to_owned())
                .unwrap_or_else(|| {
                    format!(
                        "sign-{}",
                        std::time::SystemTime::now()
                            .duration_since(std::time::UNIX_EPOCH)
                            .unwrap_or_default()
                            .as_nanos()
                    )
                });
            let sign = json!({"id":id,"name":name,"text":body});
            if let Some(i) = selected {
                all[i] = sign;
            } else {
                all.push(sign);
            }
            if self.ui.get_signature_default() {
                default = id.clone();
            } else if default == id {
                default.clear();
            }
            if self.desk.restore_editor && self.writing.sender == account {
                self.writing.previous = id;
            }
        }
        self.options_mut(&account)["signatures"] = json!(all);
        self.options_mut(&account)["defaultSignature"] = json!(default);
        self.prefs();
        self.settings("signatures", self.desk.managed);
    }
    pub(super) fn setting(&mut self, kind: &str, arg: &str) {
        let account = self.managed();
        let tab = self.ui.get_panel();
        match kind{
            "tab"=>self.settings(arg,self.desk.managed),
            "manage-sender"|"sender-settings"=>{
                let i=self.accounts.iter().position(|a|s(a,"id")==self.writing.sender).unwrap_or(0);
                self.settings(if kind=="sender-settings"{"settings"}else{"signatures"},i);
            }
            "settings"|"signatures"|"appearance"|"favorites"|"shortcuts"|"updates"|"images"|"device-sync"=>self.settings(kind,self.active_index()),
            "toggle-sync"|"toggle-sync-appearance"|"sync-now"=>self.sync_command(kind),
            "remove-image-sender" if tab=="images" && !account.is_empty()=>{
                if let Some(address) = self.accounts.get(self.desk.managed)
                    .and_then(|a|a["imageSenders"].get(index(arg))).and_then(Value::as_str) {
                    self.request(json!({"op":"imageRule","mode":"remove","account":account,"query":address}));
                }
            }
            "next-account"|"prev-account" if !self.accounts.is_empty()=>{
                let total=self.accounts.len();
                let offset=if kind=="next-account"{1}else{total-1};
                self.settings(&tab,(self.desk.managed+offset)%total);
            }
            "alias-save" if !account.is_empty()=>{
                let name=self.ui.get_alias_value().trim().chars().take(60).collect::<String>();
                self.options_mut(&account)["alias"]=json!(name);
                self.profile();self.prefs();self.settings("settings",self.desk.managed);
            }
            "pref" if matches!(arg,"addresses"|"showCounts"|"markRead"|"serif"|"privatePictures")=>self.preference(arg,json!(!self.opt(arg))),
            "theme" if matches!(arg,"light"|"dark"|"system")=>self.preference("theme",json!(arg)),
            "palette" if self.ui.global::<Theme>().get_schemes().iter().any(|s|s.key.as_str()==arg)=>self.preference("palette",json!(arg)),
            "density"=>self.preference("singleLine",json!(arg=="compact")),
            "compact"=>self.preference("singleLine",json!(!self.ui.get_compact())),
            "dark"=>self.preference("theme",json!(if self.ui.global::<Theme>().get_night(){"light"}else{"dark"})),
            "layout-set" if matches!(arg,"side"|"auto"|"full")=>self.preference("layout",json!(arg)),
            "layout"=>self.preference("layout",json!(if self.ui.get_split(){"full"}else{"side"})),
            "save-width"=>self.preference("listFraction",json!(self.ui.get_list_fraction().clamp(0.,0.75))),
            "size"=>if let Ok(size)=arg.parse::<u32>()&&size!=self.ui.get_font_size_pref()as u32{self.preference("size",json!(size.clamp(16,29)));},
            "sig"=>self.select_signature(Some(index(arg))),
            "sig-new"=>self.select_signature(None),
            "sig-reset"=>self.settings("signatures",self.desk.managed),
            "sig-default"=>self.ui.set_signature_default(!self.ui.get_signature_default()),
            "sig-delete"=>self.confirm("signature"),
            "sig-save"=>self.save_signature("save"),
            "add"=>self.connect(""),
            "reconnect"=>self.connect(&self.id.clone()),
            "reconnect-managed"=>self.connect(&account),
            "sign-in"=>self.sign_in(),
            "registration"=>self.confirm_link("https://entra.microsoft.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade".to_string()),
            "disconnect-managed" if !account.is_empty()&&!self.ui.get_demo()=>{
                self.ui.set_disconnect_email(self.address(&account).into());self.popup("disconnect");
            }
            "confirm-disconnect" if tab=="disconnect"&&!self.ui.get_demo()=>{
                if self.download||self.ui.get_changing(){self.ui.set_error("Please wait for the current action to finish.".into());return;}
                self.ui.set_deleting(true);self.request(json!({"op":"disconnect","account":account}));
            }
            _=>{}
        }
    }
}
