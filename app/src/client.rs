use super::{
    BoxEntry, FileRow, IdentityRow, LetterWindow, Message, NamedOption, SelectionState, Theme, model,
    render::Queue,
    transport::{self, Transport},
};
use serde_json::{Value, json};
use slint::{ComponentHandle, SharedString, Timer, TimerMode};
use std::{
    collections::{HashMap, HashSet},
    rc::Rc,
    time::Duration,
};

mod actions;
mod batch;
mod changes;
mod compose;
mod messages;
mod reader;
mod search;
mod selection;
mod settings;
mod sync;
mod toolbar;
mod workspace;

fn s<'a>(value: &'a Value, field: &str) -> &'a str {
    value[field].as_str().unwrap_or_default()
}
fn flag(value: &Value, field: &str) -> bool {
    value[field].as_bool().unwrap_or(false)
}
fn num(value: &Value, field: &str) -> u64 {
    value[field].as_u64().unwrap_or(0)
}
fn take_list(value: &mut Value, field: &str) -> Vec<Value> {
    if let Value::Array(list) = value[field].take() {
        list
    } else {
        Vec::new()
    }
}
fn count(value: u64) -> SharedString {
    match value {
        0 => SharedString::new(),
        1..=999 => value.to_string().into(),
        _ => "999+".into(),
    }
}
fn size(bytes: u64) -> SharedString {
    if bytes >= 1_000_000 {
        format!("{:.1} MB", bytes as f64 / 1_000_000.).into()
    } else if bytes >= 1000 {
        format!("{} KB", bytes.div_ceil(1000)).into()
    } else {
        format!("{bytes} B").into()
    }
}
fn glyph(role: &str) -> Option<&'static str> {
    match role {
        "inbox" => Some("inbox"),
        "archive" => Some("archive"),
        "sentitems" => Some("sent"),
        "drafts" => Some("draft"),
        "junkemail" => Some("shield"),
        "deleteditems" => Some("trash"),
        _ => None,
    }
}
fn message(v: &Value, idx: usize, heading: &str) -> Message {
    Message {
        idx: idx as i32,
        attached: flag(v, "hasFiles"),
        pinned: flag(v, "pinned"),
        draft: flag(v, "isDraft"),
        sender: s(v, "sender").into(),
        from: s(v, "address").into(),
        subject: s(v, "subject").into(),
        preview: s(v, "preview").into(),
        stamp: s(v, "stamp").into(),
        date: s(v, "date").into(),
        unread: !flag(v, "read"),
        starred: flag(v, "flagged"),
        heading: heading.to_uppercase().into(),
        initials: s(v, "initials").into(),
        ..Default::default()
    }
}

/// All mutable presentation state lives on the Slint thread. Server IDs
/// stay here and never appear in widget commands or attachment filenames.
fn list(v: &Value) -> &[Value] {
    v.as_array().map(Vec::as_slice).unwrap_or_default()
}
fn key(id: &str) -> String {
    format!("id:{id}")
}
fn index(arg: &str) -> usize {
    arg.parse().unwrap_or(usize::MAX)
}

#[derive(Default)]
struct Desk {
    devices: sync::Devices,
    options: Value,
    trees: HashMap<String, Vec<Value>>,
    target: String,
    managed: usize,
    rename: Option<(String, String)>,
    sign_index: Option<usize>,
    system_dark: bool,
    reconnect: String,
    failures: HashSet<String>,
    restore_editor: bool,
    dismissed_release: String,
    pending_search: Option<(String, search::Criteria, String)>,
}
struct Advance {
    known: HashSet<String>,
    previous: Vec<String>,
    may_fetch_more: bool,
}
#[derive(Default)]
struct Browse {
    depth: u64,
    filter: String,
    criteria: search::Criteria,
    previews: HashMap<String, String>,
    pins: HashSet<String>,
    pin_retry: HashMap<String, std::time::Instant>,
    seen: HashSet<String>,
    queued: bool,
    advance: Option<Advance>,
    focused: String,
    picks: selection::Picks,
    batch: Option<batch::Batch>,
    undo: Option<batch::Undo>,
    rebuild: bool,
    retry: String,
    auto_read: String,
    relocated: String,
    pending_action: String,
    patches: HashMap<String, Value>,
    hidden: HashSet<String>,
}
#[derive(Default)]
struct Editor {
    sender: String,
    mode: String,
    subject_id: String,
    folder: String,
    signature: String,
    queue: std::collections::VecDeque<String>,
    destination: String,
    after: String,
    previous: String,
    pending: bool,
    local: Vec<Value>,
    target: Value,
    send_archive: bool,
    stopping: bool,
    loading: bool,
    mailto: Value,
}

pub struct Client {
    desk: Desk,
    browse: Browse,
    changes: changes::Changes,
    listing_id: u64,
    syncing_folders: HashSet<String>,
    writing: Editor,
    pub ui: LetterWindow,
    pub transport: Transport,
    renderer: Rc<Queue>,
    accounts: Vec<Value>,
    id: String,
    counts: HashMap<String, u64>,
    tree: Vec<Value>,
    folder: String,
    role: String,
    items: Vec<Value>,
    query: String,
    cursor: String,

    next_after_page: Option<String>,
    visible: Vec<usize>,
    selected: String,
    view: Value,
    latest: HashMap<String, u64>,
    search: Timer,
    autosave: Timer,
    reflow: Timer,
    scene_width: i32,
    notification: Timer,
    draft: Value,
    reply_to: String,
    uploads: Vec<Value>,
    dirty: bool,
    link: String,
    closing: bool,
    local_save: bool,
    download: bool,
    pending_compose: bool,
    ticks: u32,
    last_update_check: Option<std::time::Instant>,
    last_check: std::time::Instant,
    last_folders: std::time::Instant,
}
impl Client {
    pub fn new(ui: LetterWindow, renderer: Rc<Queue>, transport: Transport) -> Self {
        ui.global::<Theme>().set_night(true);
        ui.on_arrange_toolbar(toolbar::arrange);
        ui.set_mail(Message {
            idx: -1,
            ..Default::default()
        });
        Self {
            ui,
            transport,
            renderer,
            desk: Default::default(),
            browse: Default::default(),
            changes: Default::default(),
            listing_id: 0,
            syncing_folders: HashSet::new(),
            writing: Default::default(),
            accounts: vec![],
            id: String::new(),
            counts: HashMap::new(),
            tree: vec![],
            folder: String::new(),
            role: String::new(),
            items: vec![],
            query: String::new(),
            cursor: String::new(),

            next_after_page: None,
            visible: vec![],
            selected: String::new(),
            view: Value::Null,
            latest: HashMap::new(),
            search: Timer::default(),
            autosave: Timer::default(),
            reflow: Timer::default(),
            scene_width: 0,
            notification: Timer::default(),
            draft: Value::Null,
            reply_to: String::new(),
            uploads: vec![],
            dirty: false,
            link: String::new(),
            closing: false,
            local_save: false,
            download: false,
            pending_compose: false,
            ticks: 0,
            last_update_check: None,
            last_check: std::time::Instant::now(),
            last_folders: std::time::Instant::now(),
        }
    }
    fn scope(job: &Value) -> String {
        match s(job, "op") {
            "searchPreview" => format!("preview-{}", s(job, "account")),
            "folders" => format!("folders-{}", s(job, "account")),
            "imageRule" => format!("imageRule-{}", s(job, "account")),
            "poll" | "list" | "more" => "page".into(),
            "read" | "pictures" | "progress" | "resetReader" => "reader".into(),
            "update" | "move" | "report" => "change".into(),
            "draft" | "discard" | "saveDraft" | "send" | "uploadProgress" => "compose".into(),
            other => other.into(),
        }
    }
    fn request(&mut self, mut job: Value) {
        if job.get("account").is_none() {
            job["account"] = json!(self.id);
        }
        if s(&job, "op") == "folders" && !self.syncing_folders.insert(s(&job, "account").into()) {
            return;
        }
        if job.get("folder").is_none() {
            job["folder"] = json!(if matches!(s(&job, "op"), "read" | "imageRule") {
                self.active_folder()
            } else {
                &self.folder
            });
        }
        let scope = Self::scope(&job);
        let seq = self.transport.issue(job);
        self.latest.insert(scope, seq);
    }
    pub fn start(&mut self) {
        self.request(json!({"op":"boot"}));
    }

    fn notice(&self, line: &str) {
        self.notification.stop();
        self.ui.set_can_undo(false);
        self.ui.set_view_folder(false);
        self.ui.set_notice(line.into());
        if !line.is_empty() {
            let weak = self.ui.as_weak();
            self.notification
                .start(TimerMode::SingleShot, Duration::from_secs(11), move || {
                    if let Some(ui) = weak.upgrade() {
                        ui.set_notice("".into());
                        ui.set_can_undo(false);
                        ui.set_view_folder(false);
                    }
                });
        }
    }
    fn popup(&mut self, panel: &str) {
        self.ui.invoke_end_input();
        self.ui.set_error("".into());
        self.ui.set_panel(panel.into());
        self.ui.set_overlay("".into());
        self.ui.set_drawer(false);
        self.ui.set_settings_visible(matches!(
            panel,
            "settings"
                | "signatures"
                | "appearance"
                | "favorites"
                | "shortcuts"
                | "updates"
                | "images"
                | "device-sync"
        ));
        if panel != "link" {
            self.link.clear();
            self.ui.set_link_preview("".into());
            self.ui.set_link_warning("".into());
            self.ui.set_link_host("".into());
        }
        if panel != "copy" {
            self.ui.set_copy_text("".into());
        }
    }
    fn boot(&mut self, mut value: Value) {
        self.ui.set_loading(false);
        self.ui.set_signing(false);
        self.ui.set_tunnel(flag(&value, "vpn"));
        self.ui.set_version(s(&value, "version").into());
        self.ui.set_demo(flag(&value, "demo"));
        self.desk.system_dark = flag(&value, "systemDark");
        self.desk.devices = sync::Devices::default();
        self.desk.options = value["options"].take();
        self.accounts = take_list(&mut value, "accounts");
        self.desk
            .trees
            .retain(|id, _| self.accounts.iter().any(|a| s(a, "id") == id));
        let id = s(&value, "preferred").to_string();
        let last = &self.desk.options["last"];
        let folder = if s(last, "account") == id {
            s(last, "folder").to_string()
        } else {
            String::new()
        };
        self.apply_prefs();
        self.switch(id, folder);
        self.sync_others();
        self.queue_preferences(true);
        if !s(&value, "updated").is_empty() {
            self.notice(s(&value, "updated"));
        }
        #[cfg(not(feature = "qa"))]
        if !cfg!(feature = "live") && !self.ui.get_demo() && !self.id.is_empty() && self.last_update_check.is_none() {
            self.check_for_updates("startup");
        }
        if std::mem::take(&mut self.pending_compose) {
            self.tray_command(2);
        }
    }
    fn switch(&mut self, id: String, target: String) {
        self.desk.pending_search = None;
        self.open_account(id, target);
    }
    fn open_account(&mut self, id: String, target: String) {
        self.popup("");
        self.unselect();
        self.notice("");
        self.id = id;
        self.change_status();
        self.desk.target = target;
        self.desk.restore_editor = false;
        self.writing = Editor::default();
        self.ui.set_draft_ready(!self.id.is_empty());
        self.ui.set_draft_count(0);
        self.ui.set_saved_draft(false);
        self.ui.set_auth_error(false);
        self.ui.set_signing(false);
        self.ui.set_display_mode("formatted".into());
        self.ui.set_raw_paper(false);
        self.ui.set_quotes(false);
        self.draft = Value::Null;
        self.uploads.clear();
        self.set_uploads();
        self.tree.clear();
        self.reset_page();
        self.folder.clear();
        self.role.clear();
        self.ui.set_box_title("Inbox".into());
        self.profile();
        self.folders();
        if !self.id.is_empty() {
            self.request(json!({"op":"drafts"}));
            if let Some(tree) = self.desk.trees.get(&self.id).cloned() {
                self.select_tree(tree);
            } else {
                self.sync_tree();
            }
        } else {
            self.ui
                .set_placeholder("Connect a Microsoft account".into());
            self.ui.set_status("".into());
            self.ui.set_busy(false);
        }
    }
    fn sync_others(&mut self) {
        self.last_folders = std::time::Instant::now();
        let ids: Vec<_> = self
            .accounts
            .iter()
            .filter(|a| s(a, "id") != self.id)
            .map(|a| s(a, "id").to_string())
            .collect();
        for id in ids {
            self.request(json!({"op":"folders","account":id}));
        }
    }
    fn sync_tree(&mut self) {
        if self.id.is_empty() {
            return;
        }
        if self.folder.is_empty() {
            self.ui.set_busy(true);
            self.ui.set_status("Syncing folders…".into());
            self.ui.set_placeholder("Loading mailboxes…".into());
        }
        self.request(json!({"op":"folders"}));
    }
    fn tree_ready(&mut self, account: &str, mut v: Value) {
        let tree = take_list(&mut v, "folders");
        let inbox = tree.iter().find(|x| s(x, "role") == "inbox");
        let Some(fallback) = inbox else {
            return;
        };
        self.counts
            .insert(account.to_owned(), num(fallback, "unread"));
        self.desk.failures.remove(account);
        self.desk.trees.insert(account.to_owned(), tree.clone());
        self.seed(account, &tree);
        self.profile();
        self.ui.set_tunnel(flag(&v, "vpn"));
        if account == self.id {
            self.ui.set_auth_error(false);
            self.select_tree(tree);
        } else {
            self.folders();
        }
    }
    fn select_tree(&mut self, tree: Vec<Value>) {
        let redirect = self.folder.is_empty() || !tree.iter().any(|x| s(x, "id") == self.folder);
        self.tree = tree;
        if redirect {
            let wanted = std::mem::take(&mut self.desk.target);
            let dest = self
                .tree
                .iter()
                .find(|x| s(x, "id") == wanted)
                .or_else(|| self.tree.iter().find(|x| s(x, "role") == "inbox"));
            if let Some(item) = dest {
                self.choose_folder(s(item, "id").to_owned());
            }
        } else {
            self.folders();
        }
    }
    fn check_for_updates(&mut self, trigger: &str) {
        self.last_update_check = Some(std::time::Instant::now());
        self.ui.set_update_checking(true);
        self.ui
            .set_update_text("Checking the master branch…".into());
        self.request(json!({"op":"checkUpdate","key":trigger}));
    }
    pub fn tick(&mut self) {
        self.ticks = self.ticks.wrapping_add(1);
        if self.ui.get_loading() {
            return;
        }
        if self.ticks.is_multiple_of(3) {
            self.request(json!({"op":"health"}));
        }
        if self.ui.get_signing()
            || self.ui.get_auth_error()
            || self.ui.get_changing()
            || self.ui.get_sending()
            || self.writing.loading
            || self.ui.get_deleting()
            || self.id.is_empty()
            || self.ui.get_demo()
            || self.ui.get_updating()
        {
            return;
        }
        #[cfg(not(feature = "qa"))]
        if !cfg!(feature = "live")
            && self.ticks.is_multiple_of(12)
            && !self.ui.get_update_checking()
            && !self.ui.get_ready_update()
        {
            // Letter can stay in the tray for days. Keep the minute poll
            // local except when another background check is due.
            if self
                .last_update_check
                .is_none_or(|t| t.elapsed() >= Duration::from_secs(6 * 3600))
            {
                self.check_for_updates("startup");
            } else {
                self.request(json!({"op":"localUpdate"}));
            }
        }
        if self.ticks.is_multiple_of(24) {
            self.queue_preferences(true);
        }
        let interval = if transport::in_tray() { 12 } else { 5 };
        if self.ticks.is_multiple_of(interval)
            && !self.ui.get_busy()
            && !self.search.running()
            && !self.changes.filing(&self.id)
        {
            if !self.folder.is_empty() {
                self.page("poll");
            }
            if self.folder.is_empty() || self.last_folders.elapsed().as_secs() >= 120 {
                self.sync_tree();
                self.sync_others();
            }
        }
    }
    fn problem(&mut self, event: &Value) {
        let op = s(event, "op");
        let error = s(event, "message");
        if s(event, "code") == "throttled" {
            // The next scheduled poll retries quietly. Keep usable mail and
            // any Undo notice on screen while the service cools down.
            if op == "folders" && self.desk.trees.contains_key(s(event, "account")) {
                return;
            }
            if op == "poll" && !self.items.is_empty() {
                self.ui.set_busy(false);
                self.ui.set_status("Sync delayed · Retrying automatically".into());
                return;
            }
        }
        if op == "folders" {
            let id = s(event, "account");
            self.desk.failures.insert(id.to_string());
            self.folders();
            if id != self.id {
                return;
            }
        }
        if s(event, "code") == "auth" && op != "connect" && s(event, "account") == self.id {
            self.ui.set_auth_error(true);
        }
        match op {
            "boot" => {
                self.ui.set_loading(false);
                self.ui.set_placeholder("Mail unavailable".into());
            }
            "connect" => {
                self.ui.set_signing(false);
                if self.ui.get_panel() == "connect" {
                    self.ui.set_error(error.into());
                    return;
                }
            }
            "folders" if self.folder.is_empty() => {
                self.ui.set_busy(false);
                self.ui.set_status("Sync paused".into());
                self.ui.set_placeholder("Could not load folders".into());
            }
            "list" | "poll" | "more" => {
                self.ui.set_busy(false);
                self.next_after_page = None;
                if self.items.is_empty() {
                    self.ui.set_placeholder("Unable to load mail".into());
                }
                if self.searching() {
                    self.ui.set_status("Search failed".into());
                    self.ui.set_placeholder(s(event, "message").into());
                } else {
                    self.ui.set_status("Sync paused".into());
                }
                self.browse.retry = if s(event, "code") == "pageExpired" {
                    "list"
                } else {
                    op
                }
                .into();
                self.browse.queued = false;
                if let Some(mut plan) = self.browse.advance.take() {
                    plan.may_fetch_more = false;
                    self.advance(plan);
                }
                self.ui.set_retry_page(true);
                self.ui.set_has_more(true);
            }
            "read" | "pictures" | "progress" => {
                self.browse.pending_action.clear();
                self.ui.set_opening(false);
                self.ui.set_waiting(false);
                if self.ui.get_document_height() == 0 {
                    self.ui.set_failed(true);
                }
            }
            "download" => self.download = false,
            "disconnect" => {
                self.ui.set_deleting(false);
                self.ui.set_error(error.into());
                return;
            }
            "attach" => {
                self.writing.queue.clear();
                self.ui.set_attaching(false);
                self.ui.set_error(error.into());
                return;
            }
            "loadDraft" => {
                self.ui.set_draft_ready(true);
                self.writing.loading = false;
                self.ui.set_quick_busy(false);
            }
            "pins" => {
                self.browse
                    .pin_retry
                    .insert(self.id.clone(), std::time::Instant::now());
                return;
            }
            "localUpdate" => return,
            "checkUpdate" | "stageUpdate" | "installUpdate" => {
                self.ui.set_update_checking(false);
                self.ui.set_updating(false);
                self.ui.set_update_text(error.into());
                return;
            }
            "send" | "draft" | "discard" | "saveDraft" => {
                self.closing = false;
                self.local_save = false;
                self.ui.set_filing(false);
                self.ui.set_sending(false);
                self.reset_upload();
                self.ui.set_sending_archive(false);
                self.writing.after.clear();
                self.desk.restore_editor = false;
                self.writer_error(error);
                if self.ui.get_panel() == "drafts" {
                    self.notice(error);
                }
                return;
            }
            "imageRule" if self.ui.get_panel() == "image-menu" => self.popup(""),
            "imageRule" if matches!(self.ui.get_panel().as_str(), "images" | "privacy") => {
                self.ui.set_error(error.into());
                return;
            }
            "health" => {
                self.ui.set_tunnel(false);
                return;
            }
            _ => {}
        }
        self.notice(error);
    }

    pub fn receive(&mut self, mut event: Value) {
        // Single-message writes outlive the current list and must never be
        // dropped by the latest-reader or latest-page filters below.
        if matches!(s(&event, "op"), "update" | "move" | "report")
            && self.finish_change(&event)
        {
            return;
        }
        if self.latest.get(&Self::scope(&event)).copied() != Some(num(&event, "n")) {
            return;
        }
        let mut value = event["value"].take();
        let account = s(&event, "account");
        let op = s(&event, "op");
        let key = s(&event, "key");
        if op == "folders" {
            self.syncing_folders.remove(account);
        }
        match op {
            "syncSettings" => {
                self.preferences_ready(account, &event, value);
                return;
            }
            "searchPreview" => {
                self.preview_ready(account, flag(&event, "ok"), &value);
                return;
            }
            "folders" | "imageRule" => {
                if !self.accounts.iter().any(|a| s(a, "id") == account) {
                    return;
                }
            }
            "boot" | "connect" | "disconnect" | "health" | "download" | "checkUpdate"
            | "stageUpdate" | "installUpdate" | "localUpdate" => {}
            "attach" | "draft" | "loadDraft" | "saveDraft" | "send" | "uploadProgress"
            | "discard" => {
                if self.writing.sender != account {
                    return;
                }
            }
            _ if account != self.id => return,
            _ => {}
        }
        if matches!(
            op,
            "list" | "more" | "poll" | "pins" | "update" | "move" | "report"
        ) && s(&event, "folder") != self.folder
        {
            return;
        }
        if matches!(op, "read" | "pictures" | "progress")
            && (key != self.selected || s(&event, "folder") != self.active_folder())
        {
            return;
        }
        if self.browse.batch.is_some() && matches!(op, "move" | "update") {
            self.batch_result(&event, value);
            return;
        }
        if !flag(&event, "ok") {
            self.problem(&event);
            return;
        }
        match op {
            "boot" | "connect" => {
                let alias = if op == "connect" {
                    self.ui
                        .get_nickname()
                        .trim()
                        .chars()
                        .take(60)
                        .collect::<String>()
                } else {
                    String::new()
                };
                self.boot(value);
                if op == "connect" {
                    let id = self.id.clone();
                    if !id.is_empty() && !alias.is_empty() {
                        self.options_mut(&id)["alias"] = json!(alias);
                        self.profile();
                        self.folders();
                    }
                    self.prefs();
                    self.notice("Microsoft account connected.");
                }
            }
            "folders" => self.tree_ready(account, value),
            "imageRule" => self.image_rule_changed(account, value),
            "disconnect" => {
                self.ui.set_deleting(false);
                self.boot(value["profile"].take());
                self.prefs();
                self.notice(if flag(&value, "cleared") {
                    "Account disconnected from Letter."
                } else {
                    "Disconnected. Some local drafts could not be removed."
                });
            }
            "uploadProgress" => self.transfer_progress(&value),
            "attach" => {
                self.ui.set_attaching(false);
                self.ui.set_had_files(false);
                self.uploads.push(value);
                self.set_uploads();
                self.edit("typed", "");
                self.next_file();
            }
            "health" => {
                let before = self.ui.get_tunnel();
                let vpn = flag(&value, "vpn");
                self.ui.set_tunnel(vpn);
                if flag(&value, "systemDark") != self.desk.system_dark {
                    self.desk.system_dark = flag(&value, "systemDark");
                    if self.ui.get_theme_choice() == "system" {
                        self.apply_prefs();
                        self.load(true);
                    }
                }
                if self.ui.get_ready()
                    && self.ui.get_private_pictures()
                    && !self.ui.get_opening()
                    && self.ui.get_image_route() == "vpn"
                {
                    if flag(&value, "tunnelChanged") {
                        self.load(true);
                    } else if !before && vpn && s(&self.view, "status") == "offline" {
                        self.load_images(true, "retry");
                    }
                }
            }
            "list" | "more" | "poll" => self.ready_page(op, value),
            "pins" => self.pin_results(value),
            "read" if flag(&value, "moved") => self.moved_elsewhere(s(&value, "destination")),
            "read" | "progress" | "pictures" => self.display(value),
            "download" => {
                self.download = false;
                self.notice("Attachment saved.");
            }
            "drafts" => self.drafts(value),
            "loadDraft" => self.loaded_draft(value),
            "saveDraft" | "discard" | "send" | "draft" => self.composed(op, &value),
            "checkUpdate" | "stageUpdate" | "installUpdate" | "localUpdate" => {
                if op == "localUpdate"
                    && (self.ui.get_update_checking()
                        || self.ui.get_updating()
                        || !flag(&value, "ready"))
                {
                    return;
                }
                self.ui.set_update_checking(false);
                self.ui.set_updating(false);
                self.ui.set_update_text(s(&value, "text").into());
                self.ui.set_release_version(s(&value, "version").into());
                self.ui.set_show_update(
                    !s(&value, "version").is_empty()
                        && self.desk.dismissed_release != s(&value, "version"),
                );
                self.ui.set_ready_update(flag(&value, "ready"));
                if op == "installUpdate" && flag(&value, "restart") {
                    let _ = slint::quit_event_loop();
                }
            }
            _ => {}
        }
    }
}
