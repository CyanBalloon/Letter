use super::*;

#[derive(Clone, Default, PartialEq)]
pub(super) struct Criteria {
    // 0 = current account, 1 = this folder, 2 = separate result sets by account.
    pub(super) scope: i32,
    sender: String,
    subject: String,
    since: String,
    until: String,
    files: bool,
}

impl Criteria {
    fn constrained(&self) -> bool {
        self.files
            || [&self.sender, &self.subject, &self.since, &self.until]
                .iter()
                .any(|v| !v.is_empty())
    }

    pub(super) fn wire(&self) -> Value {
        json!({
            "scope":match self.scope { 1 => "folder", 2 => "all", _ => "account" },
            "sender":self.sender, "subject":self.subject, "since":self.since,
            "until":self.until, "hasFiles":self.files
        })
    }

    fn description(&self) -> String {
        let mut parts = vec![];
        if !self.sender.is_empty() {
            parts.push(format!("From {}", self.sender));
        }
        if !self.subject.is_empty() {
            parts.push(format!("Subject “{}”", self.subject));
        }
        if !self.since.is_empty() {
            parts.push(format!("Since {}", self.since));
        }
        if !self.until.is_empty() {
            parts.push(format!("Through {}", self.until));
        }
        if self.files {
            parts.push("Attachments".into());
        }
        if parts.is_empty() {
            "Search options".into()
        } else {
            parts.join("  ·  ")
        }
    }
}

impl Client {
    pub(super) fn searching(&self) -> bool {
        !self.query.is_empty() || self.browse.criteria.constrained()
    }

    pub(super) fn wide_search(&self) -> bool {
        self.searching() && self.browse.criteria.scope != 1
    }

    pub(super) fn item_folder<'a>(&'a self, id: &str) -> &'a str {
        if self.wide_search() {
            self.items
                .iter()
                .find(|item| s(item, "id") == id)
                .map_or(&self.folder, |v| s(v, "folder"))
        } else {
            &self.folder
        }
    }

    pub(super) fn active_folder(&self) -> &str {
        self.item_folder(&self.selected)
    }

    pub(super) fn locate(&self, message: &mut Message, item: &Value) {
        let folder = s(item, "folder");
        if self.wide_search() {
            if let Some(f) = self.tree.iter().find(|v| s(v, "id") == folder) {
                message.folder_title = self.folder_name(&self.id, f).into();
                message.archived = s(f, "role") == "archive";
                message.deleted = s(f, "role") == "deleteditems";
            } else {
                message.folder_title = "Other folder".into();
            }
        } else {
            message.archived = self.role == "archive";
            message.deleted = self.role == "deleteditems";
        }
    }

    pub(super) fn criteria_ui(&self) {
        let v = &self.browse.criteria;
        self.ui.set_search_sender(v.sender.clone().into());
        self.ui.set_search_subject(v.subject.clone().into());
        self.ui.set_search_since(v.since.clone().into());
        self.ui.set_search_until(v.until.clone().into());
        self.ui.set_search_files(v.files);
        self.ui.set_search_scope(v.scope);
        self.ui.set_applied_scope(v.scope);
        self.ui.set_search_summary(v.description().into());
        self.ui.set_search_active(self.searching());
    }

    pub(super) fn search_action(&mut self, kind: &str, arg: &str) {
        match kind {
            "search-options" => {
                self.search.stop();
                if !self.ui.get_showing_list() {
                    self.unselect();
                }
                self.criteria_ui();
                self.ui.set_search_terms(self.ui.get_query());
                self.popup("search-options");
            }
            "search-scope" => self.ui.set_search_scope(index(arg).min(2) as i32),
            "search-files" => self.ui.set_search_files(!self.ui.get_search_files()),
            "with-files" => {
                let mut criteria = self.browse.criteria.clone();
                criteria.files = !criteria.files;
                self.apply_search(criteria);
            }
            "apply-search" => {
                let criteria = Criteria {
                    scope: self.ui.get_search_scope(),
                    sender: self.ui.get_search_sender().trim().to_owned(),
                    subject: self.ui.get_search_subject().trim().to_owned(),
                    since: self.ui.get_search_since().trim().to_owned(),
                    until: self.ui.get_search_until().trim().to_owned(),
                    files: self.ui.get_search_files(),
                };
                if criteria.scope == 2
                    && self.ui.get_search_terms().trim().is_empty()
                    && !criteria.constrained()
                {
                    self.ui
                        .set_error("Enter a search or choose a filter first.".into());
                    return;
                }
                for date in [&criteria.since, &criteria.until] {
                    if !date.is_empty() && !valid_day(date) {
                        self.ui
                            .set_error("Enter a valid date in YYYY-MM-DD format.".into());
                        return;
                    }
                }
                if !criteria.until.is_empty() && criteria.since > criteria.until {
                    self.ui
                        .set_error("The end date must be on or after the start date.".into());
                    return;
                }
                self.ui.set_query(self.ui.get_search_terms());
                self.popup("");
                self.apply_search(criteria);
            }
            "clear-search" => {
                self.ui.set_query("".into());
                self.popup("");
                self.apply_search(Criteria::default());
            }
            "search-accounts" => {
                self.result_accounts();
                self.popup("search-accounts");
            }
            "search-tab" if self.browse.criteria.scope == 2 && self.searching() => {
                let id = self.account_at(index(arg)).to_owned();
                self.popup("");
                if !id.is_empty() && id != self.id {
                    self.desk.pending_search = Some((
                        self.query.clone(),
                        self.browse.criteria.clone(),
                        self.browse.filter.clone(),
                    ));
                    self.open_account(id, String::new());
                }
            }
            _ => {}
        }
    }

    pub(super) fn find(&mut self) {
        if self.ui.get_changing() {
            self.search
                .start(TimerMode::SingleShot, Duration::from_millis(200), || {
                    crate::with_client(Client::find)
                });
            return;
        }
        self.apply_search(self.browse.criteria.clone());
    }

    fn apply_search(&mut self, mut criteria: Criteria) {
        self.search.stop();
        let next = self.ui.get_query().trim().to_owned();
        if next.is_empty() && !criteria.constrained() && criteria.scope == 2 {
            criteria.scope = 0;
        }
        if self.query == next && self.browse.criteria == criteria {
            self.criteria_ui();
            return;
        }
        self.unselect();
        self.listing_id = self.listing_id.wrapping_add(1);
        self.browse.rebuild = false;
        self.query = next;
        self.browse.criteria = criteria;
        self.items.clear();
        self.cursor.clear();
        self.browse.depth = 1;
        self.browse.seen.clear();
        self.browse.queued = false;
        self.browse.retry.clear();
        self.latest.remove("pins");
        self.browse.undo = None;
        self.notice("");
        self.criteria_ui();
        self.rows();
        self.ui.invoke_reset_list();
        self.page("list");
    }

    pub(super) fn restore_search(&mut self) {
        if let Some((query, criteria, filter)) = self.desk.pending_search.take() {
            self.query = query;
            self.ui.set_query(self.query.clone().into());
            self.browse.criteria = criteria;
            self.ui.set_filter(filter.clone().into());
            self.ui.set_unread_only(filter == "Unread");
            self.browse.filter = filter;
            self.criteria_ui();
        }
    }

    // Only count matches in the first page for each other account. Never send
    // their messages into the active list, including when replies arrive late.
    pub(super) fn preview_accounts(&mut self) {
        self.latest.retain(|k, _| !k.starts_with("preview-"));
        self.browse.previews.clear();
        if !self.searching() || self.browse.criteria.scope != 2 {
            return;
        }
        let others: Vec<_> = self
            .accounts
            .iter()
            .map(|a| s(a, "id").to_owned())
            .filter(|id| *id != self.id)
            .collect();
        for id in others {
            self.request(json!({"op":"searchPreview","account":id,"folder":"","query":self.query,"criteria":self.browse.criteria.wire()}));
        }
        self.result_accounts();
    }

    pub(super) fn preview_ready(&mut self, account: &str, ok: bool, value: &Value) {
        if self.browse.criteria.scope != 2 || !self.searching() || self.id == account {
            return;
        }
        let count = if ok {
            format!(
                "{}{}",
                num(value, "count"),
                if flag(value, "more") { "+" } else { "" }
            )
        } else {
            "Unavailable".into()
        };
        self.browse.previews.insert(account.to_string(), count);
        self.result_accounts();
    }

    pub(super) fn result_accounts(&self) {
        self.ui
            .set_search_results(model(self.accounts.iter().map(|a| {
                let id = s(a, "id");
                let description = if id == self.id {
                    if self.ui.get_busy() {
                        "…".into()
                    } else if !self.browse.retry.is_empty() {
                        "Unavailable".into()
                    } else {
                        format!(
                            "{}{}",
                            self.items.len(),
                            if self.cursor.is_empty() { "" } else { "+" }
                        )
                    }
                } else {
                    self.browse
                        .previews
                        .get(id)
                        .cloned()
                        .unwrap_or_else(|| "…".into())
                };
                NamedOption {
                    label: self.name(id).into(),
                    description: description.into(),
                    selected: id == self.id,
                    ..Default::default()
                }
            })));
    }
}

fn valid_day(day: &str) -> bool {
    let bytes = day.as_bytes();
    if bytes.len() != 10 || bytes[4] != b'-' || bytes[7] != b'-' || !day.is_ascii() {
        return false;
    }
    let (Ok(y), Ok(m), Ok(d)) = (
        day[..4].parse::<u32>(),
        day[5..7].parse::<u32>(),
        day[8..].parse::<u32>(),
    ) else {
        return false;
    };
    let last = match m {
        2 if y.is_multiple_of(4) && (!y.is_multiple_of(100) || y.is_multiple_of(400)) => 29,
        2 => 28,
        4 | 6 | 9 | 11 => 30,
        1 | 3 | 5 | 7 | 8 | 10 | 12 => 31,
        _ => 0,
    };
    (1900..9999).contains(&y) && (1..=last).contains(&d)
}
