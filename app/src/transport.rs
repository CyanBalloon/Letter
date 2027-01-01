//! The native queue owns the .NET host. All network completions are copied
//! into Rust-owned data before crossing back onto the Slint event loop.
use serde_json::{Value, json};
use std::sync::mpsc::Sender;
use std::{
    os::windows::ffi::OsStrExt,
    path::PathBuf,
    sync::{
        atomic::{AtomicBool, Ordering},
        mpsc,
    },
    thread,
};

static ALIVE: AtomicBool = AtomicBool::new(true);
unsafe extern "C" {
    fn mail_initialize(folder: *const u16, test: i32) -> i32;
    fn mail_post(bytes: *const u8, length: i32, output: extern "C" fn(*const u8, i32)) -> i32;
    fn letter_work_area(width: *mut i32, height: *mut i32) -> i32;
    fn letter_file(name: *mut u16, capacity: u32, save: bool) -> bool;
    fn letter_open(url: *const u16) -> bool;
    #[cfg(not(feature = "qa"))]
    fn letter_instance() -> i32;
}
pub fn size() -> slint::LogicalSize {
    let (mut w, mut h) = (1496, 980);
    // SAFETY: writes two logical dimensions on success and leaves defaults otherwise.
    unsafe {
        letter_work_area(&mut w, &mut h);
    }
    slint::LogicalSize::new(
        (w - 56).clamp(680, 1440) as f32,
        (h - 48).clamp(576, 932) as f32,
    )
}
pub fn primary() -> bool {
    #[cfg(not(feature = "qa"))]
    // SAFETY: the owned mutex is process-lifetime and local to this user session.
    unsafe {
        letter_instance() == 1
    }
    #[cfg(feature = "qa")]
    {
        true
    }
}
fn selection(initial: Option<&str>) -> Option<Vec<String>> {
    let mut name = vec![0u16; 32768];
    if let Some(f) = initial {
        let clean: String = f
            .chars()
            .filter(|c| {
                !c.is_control()
                    && !"\\/:*?\"<>|".contains(*c)
                    && !matches!(*c,'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}')
            })
            .take(160)
            .collect();
        let clean = clean.trim_matches(['.', ' ']);
        if !clean.is_empty() {
            for (to, from) in name.iter_mut().zip(clean.encode_utf16()) {
                *to = from;
            }
        }
    }
    // SAFETY: synchronous Windows file dialog writes at most capacity units.
    if !unsafe { letter_file(name.as_mut_ptr(), name.len() as u32, initial.is_some()) } {
        return None;
    }
    let mut entries = name.split(|&u| u == 0).take_while(|v| !v.is_empty());
    let first = String::from_utf16(entries.next()?).ok()?;
    let mut paths = Vec::new();
    if initial.is_none() {
        let parent = std::path::Path::new(&first);
        for value in entries {
            let file = String::from_utf16(value).ok()?;
            if file.contains(['\\', '/', ':']) || file == "." || file == ".." {
                return None;
            }
            paths.push(parent.join(file).to_str()?.to_owned());
        }
    }
    if paths.is_empty() {
        paths.push(first);
    }
    Some(paths)
}
pub fn save_path(filename: &str) -> Option<String> {
    // The in-memory Graph fixture must never open a system file picker.
    #[cfg(feature = "qa")]
    if let Some(dir) = std::env::var_os("LETTER_TEST_DIR") {
        return std::path::PathBuf::from(dir)
            .join("fixture-attachment.bin")
            .to_str()
            .map(str::to_owned);
    }
    selection(Some(filename))?.pop()
}
pub fn attachments() -> Vec<String> {
    selection(None).unwrap_or_default()
}
pub fn web_link(raw: &str) -> Option<url::Url> {
    if raw.len() > 4096
        || !(raw.starts_with("https://") || raw.starts_with("http://"))
        || raw
            .chars()
            .any(|c| c.is_control() || matches!(c, '"' | '\\' | '<' | '>'))
    {
        return None;
    }
    let link = url::Url::parse(raw).ok()?;
    if !matches!(link.scheme(), "https" | "http")
        || !link.username().is_empty()
        || link.password().is_some()
        || link.port().is_some()
        || !link.domain()?.contains('.')
    {
        return None;
    }
    Some(link)
}
pub fn visit(raw: &str) -> bool {
    let Some(link) = web_link(raw) else {
        return false;
    };
    let wide: Vec<_> = link.as_str().encode_utf16().chain([0]).collect();
    // SAFETY: no command line is constructed. The URL is null-terminated,
    // canonicalized and restricted to web links, after explicit user confirmation.
    unsafe { letter_open(wide.as_ptr()) }
}
fn deliver(event: Value) {
    if ALIVE.load(Ordering::Acquire) {
        let _ = slint::invoke_from_event_loop(move || {
            super::with_client(|client| client.receive(event))
        });
    }
}
extern "C" fn sink(bytes: *const u8, length: i32) {
    if bytes.is_null()
        || !(1..=96 * 1024 * 1024).contains(&length)
        || !ALIVE.load(Ordering::Acquire)
    {
        return;
    }
    // SAFETY: MailHost pins its array until this callback returns. All
    // successful deserializations below are completely owned.
    let data = unsafe { std::slice::from_raw_parts(bytes, length as usize) };
    if let Ok(event) = serde_json::from_slice(data) {
        deliver(event);
    }
}
pub struct Transport {
    sender: Sender<Option<Value>>,
    next: u64,
}
impl Transport {
    pub fn start(folder: PathBuf) -> (Self, thread::JoinHandle<()>) {
        let (sender, receiver) = mpsc::channel::<Option<Value>>();
        let worker = thread::spawn(move || {
            let path: Vec<u16> = folder.as_os_str().encode_wide().chain([0]).collect();
            // SAFETY: host initialization happens once, on this worker,
            // with an absolute path derived from the program directory.
            let ready = unsafe { mail_initialize(path.as_ptr(), i32::from(cfg!(feature = "qa"))) };
            while let Ok(Some(job)) = receiver.recv() {
                let input = serde_json::to_vec(&job).unwrap_or_default();
                // SAFETY: the bridge copies this buffer during the call and
                // retains only the process-lifetime function pointer.
                let status = if ready == 0 && !input.is_empty() && input.len() <= 6 * 1024 * 1024 {
                    unsafe { mail_post(input.as_ptr(), input.len() as i32, sink) }
                } else {
                    -1
                };
                if status != 0 {
                    let message = if ready != 0 {
                        "Unable to start the mail component. Check the .NET 10 runtime and restart Letter."
                    } else if input.len() > 6 * 1024 * 1024 {
                        "This message is too large. Shorten the text before saving."
                    } else {
                        "Unable to access local mail data. Restart Letter and try again."
                    };
                    deliver(
                        json!({"n":job["n"],"op":job["op"],"account":job["account"],"folder":job["folder"],"key":job["key"],"ok":false,"code":"local","message":message}),
                    );
                }
            }
            if ready == 0 {
                // SAFETY: zero length is the bridge's cancellation sentinel.
                unsafe {
                    mail_post(std::ptr::null(), 0, sink);
                }
            }
        });
        (Self { sender, next: 0 }, worker)
    }
    pub fn issue(&mut self, mut job: Value) -> u64 {
        self.next += 1;
        job["n"] = Value::from(self.next);
        let _ = self.sender.send(Some(job));
        self.next
    }
    pub fn stop(&self) {
        ALIVE.store(false, Ordering::Release);
        let _ = self.sender.send(None);
    }
}
unsafe extern "C" {
    fn letter_caption(changed: extern "C" fn(bool)) -> bool;
    fn letter_header(height: i32, button: i32, inset: i32, top: i32, logo: i32,
        list_left: i32, list_right: i32, reader_left: i32, reader_right: i32);
    fn letter_window_command(button: i32);
    fn letter_tray(callback: extern "C" fn(i32), hidden: bool, simulate: bool) -> bool;
    fn letter_release_tray();
    fn letter_in_tray() -> bool;
    #[cfg(feature = "qa")]
    fn letter_tray_test(command: i32) -> i32;
}
extern "C" fn snap_hover(active: bool) {
    let _ = slint::invoke_from_event_loop(move || {
        super::with_client(move |app| app.ui.set_snap_hover(active))
    });
}
pub fn install_caption(ui: &super::LetterWindow) {
    // SAFETY: runs on the owning UI thread. The callback only queues UI work.
    let installed = unsafe { letter_caption(snap_hover) };
    ui.set_integrated_caption(installed);
    ui.set_custom_caption(installed);
}
pub fn update_header(ui: &super::LetterWindow) {
    use slint::ComponentHandle;
    let scale = ui.window().scale_factor();
    let px = |n: f32| (n * scale).round() as i32;
    let drag = ui.get_header_drag();
    // SAFETY: copy the on-screen geometry on the owning thread. Hit testing
    // never needs to call back into Slint while Windows is dispatching input.
    unsafe {
        letter_header(px(ui.get_caption_height()), px(ui.get_caption_button()),
            px(ui.get_caption_inset()), px(ui.global::<super::Metrics>().get_tool_y()),
            px(drag.logo), px(drag.list_left), px(drag.list_right),
            px(drag.reader_left), px(drag.reader_right));
    }
}
pub fn window_command(button: i32) {
    // SAFETY: only posts a system command to our own window.
    unsafe { letter_window_command(button) }
}
extern "C" fn tray_message(id: i32) {
    let _ = slint::invoke_from_event_loop(move || {
        super::with_client(move |app| {
            app.tray_command(id);
        })
    });
}
pub fn install_tray() {
    let hidden = std::env::args_os().any(|v| v == "--tray");
    let simulate = cfg!(feature = "qa") && std::env::var_os("LETTER_TEST_DIR").is_some();
    // SAFETY: a process-lifetime callback only queues work on the Slint event loop.
    unsafe {
        letter_tray(tray_message, hidden, simulate);
    }
}
pub fn in_tray() -> bool {
    // SAFETY: read only on the UI thread that owns the window.
    unsafe { letter_in_tray() }
}
pub fn release_tray() {
    // SAFETY: called on the same UI thread as install_tray, before destroying the window.
    unsafe {
        letter_release_tray();
    }
}
#[cfg(feature = "qa")]
pub fn test_tray(command: i32) -> i32 {
    // SAFETY: the isolated desktop stub never changes the user's taskbar.
    unsafe { letter_tray_test(command) }
}
