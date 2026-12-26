use serde::Serialize;
use std::path::PathBuf;
use std::sync::OnceLock;
use std::time::Instant;
static START: OnceLock<Instant> = OnceLock::new();
pub fn begin() {
    START.get_or_init(Instant::now);
}
pub fn millis() -> f64 {
    START.get_or_init(Instant::now).elapsed().as_secs_f64() * 1000.
}
pub fn args(key: &str) -> Option<String> {
    std::env::args().find_map(|arg| arg.strip_prefix(&format!("--{key}=")).map(String::from))
}
pub fn has(key: &str) -> bool {
    std::env::args().any(|a| a == format!("--{key}"))
}
pub fn assets() -> PathBuf {
    let local = std::env::current_exe()
        .unwrap()
        .parent()
        .unwrap()
        .join("assets");
    if local.join("valley.jpg").is_file() {
        local
    } else {
        PathBuf::from(env!("CARGO_MANIFEST_DIR"))
            .parent()
            .unwrap()
            .join("assets")
    }
}
pub fn base_url() -> String {
    let path = assets()
        .display()
        .to_string()
        .replace('\\', "/")
        .replace('%', "%25")
        .replace('#', "%23")
        .replace('?', "%3F");
    let prefix = if cfg!(windows) { "file:///" } else { "file://" };
    format!("{prefix}{path}/")
}
// A single-threaded mark is queued during dispatch and consumed only after a frame.
// QPC is shared between this process and the Windows launch harness.
#[cfg(windows)]
fn counter() -> i64 {
    #[link(name = "kernel32")]
    unsafe extern "system" {
        fn QueryPerformanceCounter(value: *mut i64) -> i32;
    }
    let mut value = 0;
    // SAFETY: one valid, aligned i64 output buffer for this call.
    unsafe {
        QueryPerformanceCounter(&mut value);
    }
    value
}
#[cfg(not(windows))]
fn counter() -> i64 {
    0
}

struct Frame {
    path: PathBuf,
    started: Instant,
    record: serde_json::Value,
}
thread_local! {static NEXT:std::cell::RefCell<Option<Frame>>=const{std::cell::RefCell::new(None)};}

pub fn has_pending_frame() -> bool {
    NEXT.with_borrow(|state| state.is_some())
}
pub fn painted() {
    use std::io::Write;
    let tick = counter();
    let now = Instant::now();
    NEXT.with_borrow_mut(|state| {
        if let Some(mut f) = state.take() {
            f.record["tick"] = tick.into();
            f.record["dispatch_ms"] = (now.duration_since(f.started).as_secs_f64() * 1000.).into();
            f.record["main_ms"] = millis().into();
            if let Ok(mut file) = std::fs::OpenOptions::new()
                .append(true)
                .create(true)
                .open(&f.path)
            {
                let _ = writeln!(file, "{}", f.record);
            }
        }
    });
}

fn mark(s: &Snapshot, started: Instant, action: &str) {
    if s.config.folder.is_empty() {
        return;
    }
    let record = serde_json::json!({
        "action":action,"selected":s.current.id,"position":s.position,"total":s.total,
        "folder":s.folder,"starred":s.current.starred,"unread":s.current.unread,
        "dark":s.dark,"compact":s.compact,"editor":s.editor,"reply":s.reply,
        "zoom":s.zoom,"focus":s.focus,"unread_only":s.unread_only
    });
    NEXT.with_borrow_mut(|state| {
        *state = Some(Frame {
            path: PathBuf::from(&s.config.folder).join("frames.jsonl"),
            record,
            started,
        })
    });
}

#[derive(Serialize, Clone, Debug)]
pub struct Config {
    pub width: i32,
    pub height: i32,
    pub capture: String,
    pub bench: bool,
    pub folder: String,
    pub url: String,
}
impl Config {
    pub fn read() -> Self {
        let (width, height) = args("size")
            .and_then(|size| {
                let (w, h) = size.split_once('x')?;
                Some((
                    w.parse::<i32>().ok()?.clamp(840, 4096),
                    h.parse::<i32>().ok()?.clamp(632, 2880),
                ))
            })
            .unwrap_or((1440, 900));
        let capture = args("capture").unwrap_or_default().replace('\\', "/");
        let bench = has("bench");
        let folder = args("report").unwrap_or_default();
        Self {
            width,
            height,
            capture,
            bench,
            folder,
            url: base_url(),
        }
    }
}

#[derive(Clone, Serialize, Debug, Default)]
pub struct Mail {
    pub id: i32,
    pub sender: String,
    pub from: String,
    pub initials: String,
    pub subject: String,
    pub preview: String,
    pub date: String,
    pub stamp: String,
    pub group: String,
    pub unread: bool,
    pub starred: bool,
    pub box_id: i32,
    pub tag: i32,
    pub body: String,
}
fn initial_mails() -> Vec<Mail> {
    let entries = [
        (
            "Field Notes",
            "studio@fieldnotes.example",
            "December on film",
            "Six quiet minutes in the mountains, filmed just before sunset.",
            "9:41 AM",
            false,
            false,
            0,
            6,
            include_str!("../mail/film.html"),
        ),
        (
            "Maya Chen",
            "maya@example.invalid",
            "Saturday plans",
            "We’re meeting at the little bakery across from the station at ten.",
            "9:16 AM",
            true,
            true,
            0,
            6,
            include_str!("../mail/plain.html"),
        ),
        (
            "Stride Weekly",
            "weekly@stride.example",
            "Your weekly activity",
            "Hi Alex, here’s how the last seven days added up.",
            "8:30 AM",
            true,
            false,
            0,
            0,
            include_str!("../mail/weekly.html"),
        ),
        (
            "Noah Martin",
            "noah@example.invalid",
            "A few more photos",
            "I found a few more photos from our trip.",
            "6:54 AM",
            false,
            false,
            0,
            6,
            "<body><p>Hi Alex,</p><p>I found a few more photos from our trip. Most of them are from the morning we arrived at the cabin.</p><p>Let’s pick our favorites and make a little book together.</p><p>Noah</p></body>",
        ),
        (
            "Studio North",
            "hello@north.example",
            "The winter collection",
            "A new series of prints, available this week.",
            "Yesterday",
            false,
            true,
            0,
            0,
            "<body><p class=\"kicker\">STUDIO NORTH   /   EDITIONS</p><h1>The winter collection</h1><p>A new series of prints, available this week. Our winter edition brings together five photographers and the landscapes they call home.</p></body>",
        ),
        (
            "Harbor Rail",
            "journeys@harbor.example",
            "Your trip is confirmed",
            "You’re all set for your upcoming journey.",
            "Yesterday",
            true,
            false,
            0,
            7,
            include_str!("../mail/ticket.html"),
        ),
        (
            "Elena Brooks",
            "elena@example.invalid",
            "Book club this month",
            "Here are the greetings for our book club.",
            "Yesterday",
            false,
            false,
            0,
            0,
            include_str!("../mail/language.html"),
        ),
        (
            "The Garden",
            "plants@garden.example",
            "A guide to winter herbs",
            "Four varieties that will thrive on a windowsill.",
            "Dec 18",
            false,
            false,
            0,
            0,
            "<body><h1>Growing winter herbs</h1><p>Thyme, rosemary, parsley and chives can all thrive on a sunny windowsill. Start with a small pot and water it only when the soil feels dry.</p></body>",
        ),
        (
            "Maya Chen",
            "maya@example.invalid",
            "Re: Sunday walk",
            "Thanks for the trail map. See you soon!",
            "Dec 17",
            false,
            false,
            2,
            0,
            "<body><p>Thanks for the trail map. See you soon!</p><p>Alex</p></body>",
        ),
        (
            "Noah Martin",
            "noah@example.invalid",
            "Photo book ideas",
            "Should we add captions under the prints?",
            "Dec 16",
            false,
            false,
            3,
            0,
            "<body><p>Should we add captions under the prints?</p></body>",
        ),
        (
            "Coastal Cabin",
            "host@cabin.example",
            "Your stay at the cabin",
            "Our guide to the coast is ready.",
            "Dec 15",
            false,
            false,
            4,
            6,
            "<body><p>Our guide to the coast is ready. We hope you enjoy your time here!</p></body>",
        ),
    ];
    entries
        .into_iter()
        .enumerate()
        .map(
            |(n, (sender, from, subject, preview, date, unread, starred, box_id, tag, body))| {
                let initials = sender
                    .split_whitespace()
                    .take(2)
                    .filter_map(|s| s.chars().next())
                    .collect();
                let group = if date.contains("AM") {
                    "Today"
                } else if date == "Yesterday" {
                    "Yesterday"
                } else {
                    "Earlier"
                };
                Mail {
                    id: n as i32,
                    sender: sender.into(),
                    from: from.into(),
                    subject: subject.into(),
                    initials,
                    preview: preview.into(),
                    date: date.into(),
                    stamp: if group == "Today" {
                        format!("Today, {date}")
                    } else {
                        date.into()
                    },
                    group: group.into(),
                    unread,
                    starred,
                    box_id,
                    tag,
                    body: body.into(),
                }
            },
        )
        .collect()
}
#[derive(Serialize, Debug, Clone)]
pub struct Block {
    pub kind: String,
    pub text: String,
    pub image: String,
    pub cells: Vec<(String, String)>,
}
pub fn blocks(src: &str) -> Vec<Block> {
    // Only the bundled XHTML fixtures reach this parser. It is not a general email sanitizer.
    let xml = roxmltree::Document::parse(src).expect("well-formed local letter");
    let mut blocks = Vec::new();
    for el in xml.root_element().children().filter(|x| x.is_element()) {
        let words = |n: roxmltree::Node| {
            n.descendants()
                .filter(|d| d.is_text())
                .filter_map(|d| d.text())
                .collect::<String>()
        };
        let photo = |n: roxmltree::Node| {
            n.children()
                .find(|d| d.has_tag_name("img"))
                .and_then(|d| d.attribute("src"))
                .unwrap_or_default()
                .to_string()
        };
        if el.has_tag_name("table") && !el.descendants().any(|n| n.has_tag_name("img")) {
            // A general readable fallback for text tables. Keep row and cell order.
            for tr in el.descendants().filter(|n| n.has_tag_name("tr")) {
                let cells = tr
                    .children()
                    .filter(|n| n.has_tag_name("td") || n.has_tag_name("th"))
                    .map(|cell| {
                        let text = cell
                            .descendants()
                            .filter_map(|node| {
                                if node.has_tag_name("br") {
                                    Some("\n")
                                } else if node.is_text() {
                                    node.text()
                                } else {
                                    None
                                }
                            })
                            .collect::<String>();
                        (text.trim().to_string(), String::new())
                    })
                    .collect();
                blocks.push(Block {
                    kind: "row".into(),
                    text: String::new(),
                    image: String::new(),
                    cells,
                });
            }
            continue;
        }
        let kind = if el.attribute("dir") == Some("rtl") {
            "rtl"
        } else {
            el.attribute("class").unwrap_or(el.tag_name().name())
        }
        .to_owned();
        let cells = el
            .descendants()
            .filter(|n| n.has_tag_name("td"))
            .map(|n| (words(n), photo(n)))
            .collect();
        blocks.push(Block {
            kind,
            text: words(el).split_whitespace().collect::<Vec<_>>().join(" "),
            image: photo(el),
            cells,
        });
    }
    blocks
}
pub const BOXES: [(&str, &str); 8] = [
    ("Inbox", "inbox"),
    ("Starred", "star"),
    ("Sent", "sent"),
    ("Drafts", "draft"),
    ("Archive", "archive"),
    ("Trash", "trash"),
    ("Travel", "folder"),
    ("Receipts", "folder"),
];
#[derive(Serialize, Clone)]
pub struct Row {
    #[serde(flatten)]
    pub mail: Mail,
    pub heading: String,
}
#[derive(Serialize, Clone)]
pub struct Snapshot {
    pub config: Config,
    pub rows: Vec<Row>,
    pub current: Mail,
    pub folder: i32,
    pub title: String,
    pub total: i32,
    pub position: i32,
    pub counts: Vec<i32>,
    pub dark: bool,
    pub compact: bool,
    pub query: String,
    pub unread_only: bool,
    pub focus: bool,
    pub editor: bool,
    pub reply: bool,
    pub zoom: bool,
}
pub struct Controller {
    pub config: Config,
    mails: Vec<Mail>,
    selected: i32,
    folder: i32,
    dark: bool,
    compact: bool,
    query: String,
    unread_only: bool,
    focus: bool,
    editor: bool,
    reply: bool,
    zoom: bool,
}
impl Default for Controller {
    fn default() -> Self {
        let selected = match args("case").as_deref() {
            Some("plain") => 1,
            Some("weekly") => 2,
            Some("ticket") => 5,
            Some("language") => 6,
            _ => 0,
        };
        let mut s = Self {
            config: Config::read(),
            mails: initial_mails(),
            selected,
            folder: 0,
            dark: has("dark"),
            compact: has("compact"),
            query: String::new(),
            unread_only: false,
            focus: has("focus"),
            editor: false,
            reply: false,
            zoom: false,
        };
        s.mails[selected as usize].unread = false;
        s
    }
}

impl Controller {
    fn in_box(m: &Mail, id: i32) -> bool {
        match id {
            1 => m.starred && m.box_id != 5,
            6 | 7 => m.tag == id && m.box_id != 5,
            _ => m.box_id == id,
        }
    }
    pub fn visible(&self) -> Vec<i32> {
        let query = self.query.trim().to_lowercase();
        self.mails
            .iter()
            .filter(|m| {
                Self::in_box(m, self.folder)
                    && (!self.unread_only || m.unread)
                    && (query.is_empty()
                        || [&m.sender, &m.subject, &m.preview, &m.from]
                            .iter()
                            .any(|s| s.to_lowercase().contains(&query)))
            })
            .map(|m| m.id)
            .collect()
    }
    fn select(&mut self, id: i32) {
        self.selected = id;
        self.zoom = false;
        if !self.unread_only
            && let Some(m) = self.mails.iter_mut().find(|m| m.id == id)
        {
            m.unread = false;
        }
    }
    pub fn update(&mut self, input: &str) -> Snapshot {
        let started = Instant::now();
        let (action, value) = input.split_once(':').unwrap_or((input, ""));
        let id = value.parse::<i32>().unwrap_or(-1);
        let visible = self.visible();
        let index = visible
            .iter()
            .position(|x| *x == self.selected)
            .unwrap_or(0);
        let target = if id >= 0 { id } else { self.selected };
        match action {
            "open" if visible.contains(&id) => self.select(id),
            "folder" if (0..BOXES.len() as i32).contains(&id) => {
                self.folder = id;
                self.query.clear();
                self.unread_only = false;
                self.focus = false;
                self.select(*self.visible().first().unwrap_or(&-1));
            }
            "search" => {
                self.query = value.to_string();
                self.focus = false;
            }
            "star" | "read" | "trash" | "archive" if visible.contains(&target) => {
                if let Some(m) = self.mails.iter_mut().find(|m| m.id == target) {
                    match action {
                        "star" => m.starred = !m.starred,
                        "read" => m.unread = !m.unread,
                        _ => {
                            let dest = if action == "trash" { 5 } else { 4 };
                            m.box_id = if m.box_id == dest { 0 } else { dest };
                        }
                    }
                }
            }
            "next" if index + 1 < visible.len() => self.select(visible[index + 1]),
            "prev" if index > 0 => self.select(visible[index - 1]),
            "unread" => self.unread_only = !self.unread_only,
            "compact" => self.compact = !self.compact,
            "dark" => self.dark = !self.dark,
            "focus" => self.focus = !self.focus,
            "compose" | "reply" => {
                self.reply = action == "reply";
                self.editor = true;
                self.zoom = false;
            }
            "cancel" => {
                self.editor = false;
                self.zoom = false;
            }
            "save" if self.editor => {
                let mut parts = value.splitn(3, '\n');
                let recipient = parts.next().unwrap_or("").trim();
                let subject = parts.next().unwrap_or("").trim();
                let body = parts.next().unwrap_or("").trim();
                if !recipient.is_empty() || !subject.is_empty() || !body.is_empty() {
                    let plain = body
                        .chars()
                        .filter(|c| !c.is_control() || matches!(c, '\t' | '\n' | '\r'))
                        .collect::<String>();
                    let enc = plain
                        .replace('&', "&amp;")
                        .replace('<', "&lt;")
                        .replace('>', "&gt;")
                        .replace('\n', "</p><p>");
                    let id = self.mails.len() as i32;
                    self.mails.insert(
                        0,
                        Mail {
                            id,
                            sender: if recipient.is_empty() {
                                "Draft".into()
                            } else {
                                recipient.to_string()
                            },
                            from: "alex@example.invalid".into(),
                            initials: "AM".into(),
                            preview: body.to_string(),
                            subject: if subject.is_empty() {
                                "(No subject)".into()
                            } else {
                                subject.into()
                            },
                            date: "Now".into(),
                            stamp: "Just now".into(),
                            group: "Today".into(),
                            box_id: 3,
                            body: format!("<body><p>{enc}</p></body>"),
                            ..Default::default()
                        },
                    );
                    self.folder = 3;
                    self.selected = id;
                    self.query.clear();
                    self.unread_only = false;
                    self.focus = false;
                }
                self.editor = false;
            }
            "zoom" if self.selected == 0 => self.zoom = !self.zoom,
            "reset" => *self = Self::default(),
            _ => {}
        }
        let filtered = self.visible();
        if !filtered.contains(&self.selected) {
            let pos = if action == "search" || action == "unread" {
                0
            } else {
                index.min(filtered.len().saturating_sub(1))
            };
            self.selected = *filtered.get(pos).unwrap_or(&-1);
            self.zoom = false;
            if filtered.is_empty() {
                self.focus = false;
            }
        }
        let mut group = String::new();
        let rows = filtered
            .iter()
            .map(|&id| {
                let mail = self.mails.iter().find(|m| m.id == id).unwrap().clone();
                let heading = if mail.group != group {
                    group = mail.group.clone();
                    group.clone()
                } else {
                    String::new()
                };
                Row { mail, heading }
            })
            .collect::<Vec<_>>();
        let mut counts = vec![];
        for i in 0..8 {
            counts.push(
                self.mails
                    .iter()
                    .filter(|m| {
                        Self::in_box(m, i) && if i == 3 { true } else { i == 0 && m.unread }
                    })
                    .count() as i32,
            )
        }
        let current = self
            .mails
            .iter()
            .find(|m| m.id == self.selected)
            .cloned()
            .unwrap_or(Mail {
                id: -1,
                ..Default::default()
            });
        let state = Snapshot {
            config: self.config.clone(),
            current,
            folder: self.folder,
            title: BOXES[self.folder as usize].0.to_string(),
            total: rows.len() as i32,
            position: filtered
                .iter()
                .position(|i| *i == self.selected)
                .map(|i| i as i32 + 1)
                .unwrap_or(0),
            counts,
            dark: self.dark,
            compact: self.compact,
            query: self.query.clone(),
            unread_only: self.unread_only,
            rows,
            focus: self.focus,
            editor: self.editor,
            reply: self.reply,
            zoom: self.zoom,
        };
        mark(&state, started, action);
        state
    }
    pub fn command(&mut self, input: &str) -> String {
        serde_json::to_string(&self.update(input)).unwrap()
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn navigation() {
        let mut m = Controller::default();
        let s = m.update("init");
        assert_eq!(s.counts[0], 3);
        assert_eq!(m.update("next").current.sender, "Maya Chen");
        assert_eq!(m.update("init").counts[0], 2);
        assert_eq!(m.update("search:stride").total, 1);
        assert_eq!(m.update("search:<nothing>").position, 0);
        assert_eq!(m.update("search:").position, 1);
    }
    #[test]
    fn actions() {
        let mut m = Controller::default();
        m.update("star");
        assert_eq!(m.update("folder:1").total, 3);
        m.update("folder:0");
        m.update("archive");
        assert_eq!(m.update("folder:4").total, 2);
        m.update("trash");
        assert_eq!(m.update("folder:5").total, 1);
        m.update("trash");
        assert_eq!(m.update("folder:0").total, 8);
        assert!(m.update("reply").editor);
        let draft = m.update("save:noah\nIdea\n<script>x</script>\nMe & you");
        assert_eq!(draft.folder, 3);
        assert_eq!(blocks(&draft.current.body)[0].text, "<script>x</script>");
        assert!(!draft.current.body.contains("<script>"));
    }
    #[test]
    fn filter_and_view_state() {
        let mut m = Controller::default();
        assert_eq!(m.update("unread").total, 3);
        assert!(m.update("open:1").current.unread);
        assert_eq!(m.update("read").total, 2);
        assert!(m.update("compact").compact);
        assert!(m.update("dark").dark);
        assert!(m.update("focus").focus);
        assert_eq!(m.update("search:not a match").current.id, -1);
        assert!(!m.update("archive").focus);
        assert_eq!(m.update("folder:0").total, 8);
        assert!(m.update("zoom").zoom);
        assert!(!m.update("next").zoom);
    }
    #[test]
    fn fixtures() {
        let items = initial_mails();
        assert!(blocks(&items[0].body).iter().any(|b| b.kind == "photo"));
        assert_eq!(blocks(&items[1].body).len(), 5);
        assert_eq!(
            blocks(&items[2].body)
                .iter()
                .find(|b| b.kind == "table")
                .unwrap()
                .cells
                .len(),
            7
        );
        let ticket = blocks(&items[5].body);
        let rows = ticket
            .iter()
            .filter(|b| b.kind == "row")
            .collect::<Vec<_>>();
        assert_eq!(rows.len(), 3);
        assert_eq!(rows[1].cells[1].0, "Seaside\n12:05 PM");
        assert!(blocks(&items[6].body).iter().any(|b| b.kind == "rtl"));
        for m in items {
            assert!(!blocks(&m.body).is_empty());
        }
    }
}
