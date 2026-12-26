#![cfg_attr(target_os = "windows", windows_subsystem = "windows")]

use letter_core::{BOXES, Controller, Mail, Snapshot};
use slint::winit_030::{EventResult, WinitWindowAccessor, winit::event::WindowEvent};
use slint::{ComponentHandle, Image, ModelRc, SharedString, VecModel};
use std::{cell::RefCell, collections::HashMap, rc::Rc, time::Duration};

slint::include_modules!();
mod document;

use document::{Job, Output, Renderer, Strip};
use std::cell::Cell;
use std::sync::{
    Arc,
    atomic::{AtomicU64, Ordering},
    mpsc,
};
use std::thread;

#[derive(Clone, Copy, PartialEq)]
struct Key {
    id: i32,
    width: i32,
    scale: f32,
    dark: bool,
}

struct Queue {
    sender: mpsc::Sender<Option<Job>>,
    generation: Arc<AtomicU64>,
    last: Cell<Option<(Key, Strip)>>,
    layout: Cell<u64>,
    source: RefCell<Arc<str>>,
}
impl Queue {
    fn new(
        ui: &LetterWindow,
        root: std::ffi::CString,
        system: bool,
    ) -> (Rc<Self>, thread::JoinHandle<()>) {
        let (sender, receiver) = mpsc::channel::<Option<Job>>();
        let generation = Arc::new(AtomicU64::new(0));
        let current = generation.clone();
        let weak = ui.as_weak();
        let worker = thread::spawn(move || {
            let mut renderer = Renderer::new(root, system);
            while let Ok(Some(job)) = receiver.recv() {
                let version = job.generation;
                // Discard obsolete work both before layout and at presentation.
                if current.load(Ordering::Acquire) != version {
                    continue;
                }
                let result = renderer.draw(&job);
                let check = current.clone();
                let _ = weak.upgrade_in_event_loop(move |ui| {
                    if check.load(Ordering::Acquire) == version {
                        Self::present(&ui, result);
                    }
                });
            }
        });
        (
            Rc::new(Self {
                sender,
                generation,
                last: Cell::new(None),
                layout: Cell::new(0),
                source: Default::default(),
            }),
            worker,
        )
    }

    fn present(ui: &LetterWindow, result: Option<Output>) {
        if let Some(Output {
            pixels,
            size,
            strip,
        }) = result
        {
            ui.set_document(Image::from_rgba8_premultiplied(pixels));
            ui.set_document_height(size.logical_height);
            ui.set_strip_top(strip.top);
            ui.set_strip_height(strip.height);
            ui.set_preview_link(HitBox {
                left: size.x,
                top: size.y,
                w: size.w,
                h: size.h,
            });
            ui.set_failed(false);
        } else {
            ui.set_failed(true);
            ui.set_document_height(0);
            ui.set_preview_link(Default::default());
            eprintln!("Qt could not paint the local message");
        }
        ui.set_waiting(false);
        ui.window().request_redraw();
    }

    fn request(&self, ui: &LetterWindow) {
        let key = Key {
            id: ui.get_mail().idx,
            width: ui.get_reader_width(),
            scale: ui.window().scale_factor(),
            dark: ui.global::<Theme>().get_night(),
        };
        let strip = Strip::around(ui.get_scroll_top(), ui.get_reader_height());
        if self.last.get() == Some((key, strip)) || key.width <= 0 {
            return;
        }
        let generation = self.generation.fetch_add(1, Ordering::AcqRel) + 1;
        let previous = self.last.replace(Some((key, strip)));
        if previous.is_none_or(|(old, _)| old != key) {
            // On a scroll the existing strip remains on screen. A different
            // message invalidates both its pixels and the cached Qt layout.
            self.layout.set(generation);
            ui.set_failed(false);
            ui.set_preview_link(Default::default());
            ui.set_document_height(0);
            ui.set_document(Image::default());
            ui.set_waiting(key.id >= 0);
        }
        if key.id < 0 {
            return;
        }
        let next = Job {
            strip,
            layout_id: self.layout.get(),
            generation,
            width: key.width,
            scale: f64::from(key.scale),
            dark: key.dark,
            body: self.source.borrow().clone(),
        };
        if self.sender.send(Some(next)).is_err() {
            Self::present(ui, None);
        }
    }
}

#[cfg(windows)]
fn clock_tick() -> i64 {
    #[link(name = "kernel32")]
    unsafe extern "system" {
        fn QueryPerformanceCounter(out: *mut i64) -> i32;
    }
    let mut tick = 0;
    // SAFETY: the OS fills a single aligned i64 with the system-wide counter.
    unsafe {
        QueryPerformanceCounter(&mut tick);
    }
    tick
}
#[cfg(not(windows))]
fn clock_tick() -> i64 {
    0
}

fn model<T: Clone + 'static>(items: impl Iterator<Item = T>) -> ModelRc<T> {
    ModelRc::from(Rc::new(VecModel::from(items.collect::<Vec<_>>())))
}

fn msg(mail: &Mail, heading: &str) -> Message {
    Message {
        idx: mail.id,
        sender: mail.sender.as_str().into(),
        from: mail.from.as_str().into(),
        subject: mail.subject.as_str().into(),
        preview: mail.preview.as_str().into(),
        stamp: mail.stamp.as_str().into(),
        date: mail.date.as_str().into(),
        unread: mail.unread,
        starred: mail.starred,
        heading: heading.to_uppercase().into(),
        initials: mail.initials.as_str().into(),
    }
}
fn apply(ui: &LetterWindow, queue: &Queue, s: Snapshot, action: &str) {
    let changed = ui.get_mail().idx != s.current.id || action == "init";
    ui.global::<Theme>().set_night(s.dark);
    ui.set_mail(msg(&s.current, ""));
    ui.set_folders(model(BOXES.iter().enumerate().map(|(i, (name, glyph))| {
        BoxEntry {
            title: (*name).into(),
            glyph: (*glyph).into(),
            count: if s.counts[i] == 0 {
                SharedString::default()
            } else {
                s.counts[i].to_string().into()
            },
        }
    })));
    ui.set_rows(model(s.rows.iter().map(|r| msg(&r.mail, &r.heading))));
    ui.set_position(s.position);
    ui.set_folder(s.folder);
    ui.set_box_title(s.title.into());
    ui.set_compact(s.compact);
    ui.set_unread_only(s.unread_only);
    ui.set_hide_list(s.focus);
    ui.set_editor(s.editor);
    ui.set_reply(s.reply);
    ui.set_zoom(s.zoom);
    if ui.get_query() != s.query.as_str() {
        ui.set_query(s.query.into());
    }
    if changed {
        ui.invoke_reset_reader();
        queue.source.replace(s.current.body.into());
    }
    queue.request(ui);
    if matches!(action, "compose" | "reply") {
        ui.set_recipient(if s.reply {
            s.current.from.into()
        } else {
            SharedString::default()
        });
        ui.set_subject(if s.reply {
            format!("Re: {}", s.current.subject).into()
        } else {
            SharedString::default()
        });
        ui.set_prose(SharedString::default());
        ui.invoke_begin_input();
    }
    if action == "cancel" || action.starts_with("save:") || action.starts_with("folder:") {
        ui.invoke_end_input();
    }
    if action.starts_with("folder:")
        || action.starts_with("search:")
        || action.starts_with("save:")
        || matches!(action, "unread" | "reset")
    {
        ui.invoke_reset_list();
    }
    if matches!(action, "prev" | "next" | "compact") || action == "init" && s.position > 1 {
        let mut top = 0;
        for row in s.rows {
            let h =
                (if s.compact { 46 } else { 98 }) + (if row.heading.is_empty() { 0 } else { 36 });
            if row.mail.id == s.current.id {
                ui.invoke_reveal(top as f32, (top + h) as f32);
                break;
            }
            top += h;
        }
    }
}

fn write_snapshot(ui: &LetterWindow, path: &str) -> Result<(), Box<dyn std::error::Error>> {
    let frame = ui.window().take_snapshot()?;
    let mut enc = png::Encoder::new(std::fs::File::create(path)?, frame.width(), frame.height());
    enc.set_color(png::ColorType::Rgba);
    enc.set_depth(png::BitDepth::Eight);
    enc.write_header()?.write_image_data(frame.as_bytes())?;
    Ok(())
}

fn main() -> Result<(), Box<dyn std::error::Error>> {
    letter_core::begin();
    let root = std::ffi::CString::new(letter_core::assets().to_string_lossy().as_bytes())?;
    let system = letter_core::has("system-fonts");
    let _qt = document::Application::create(&root, system)?;
    slint::BackendSelector::new()
        .backend_name("winit".into())
        .renderer_name("software".into())
        .select()?;
    let ui = LetterWindow::new()?;
    let mut controller = Controller::default();
    let cfg = controller.config.clone();
    let assets = letter_core::assets();
    let cache = RefCell::new(HashMap::<String, Image>::new());
    ui.global::<Theme>().on_asset(move |name| {
        if name.is_empty() {
            return Image::default();
        }
        let mut images = cache.borrow_mut();
        images
            .entry(name.to_string())
            .or_insert_with(|| {
                let path = assets.join(name.as_str());
                Image::load_from_path(&path).unwrap_or_else(|e| {
                    eprintln!("Cannot load {path:?}: {e}");
                    Image::default()
                })
            })
            .clone()
    });
    ui.window()
        .set_size(slint::LogicalSize::new(cfg.width as f32, cfg.height as f32));
    let (queue, worker) = Queue::new(&ui, root, system);
    apply(&ui, &queue, controller.update("init"), "init");
    let actions = queue.clone();
    let weak = ui.as_weak();
    ui.global::<Theme>().on_action(move |action| {
        if let Some(ui) = weak.upgrade() {
            apply(&ui, &actions, controller.update(&action), &action);
        }
    });
    let layout = queue.clone();
    let weak = ui.as_weak();
    ui.on_reflow(move || {
        if let Some(ui) = weak.upgrade() {
            layout.request(&ui);
        }
    });

    let mut first = true;
    let dir = cfg.folder.clone();
    let weak = ui.as_weak();
    let observe = queue.clone();
    let capture = cfg.capture.clone();
    let delay = letter_core::args("capture-delay")
        .and_then(|v| v.parse::<u64>().ok())
        .unwrap_or(100);
    let captured = Arc::new(std::sync::atomic::AtomicBool::new(false));
    ui.window().on_winit_window_event(move |_, ev| {
        if matches!(ev, WindowEvent::RedrawRequested)
            && let Some(view) = weak.upgrade()
        {
            observe.request(&view);
            let loaded = !view.get_waiting();
            if first
                || loaded
                    && (letter_core::has_pending_frame()
                        || !capture.is_empty() && !captured.load(Ordering::Relaxed))
            {
                let initial = first;
                first = false;
                let weak = weak.clone();
                let dir = dir.clone();
                let capture = capture.clone();
                let captured = captured.clone();
                let generation = observe.generation.clone();
                let version = generation.load(Ordering::Acquire);
                // Capture only the events that were complete when this redraw
                // began. A pending upload must not count as a rendered email.
                let _ = slint::invoke_from_event_loop(move || {
                    let tick = clock_tick();
                    let complete = loaded && generation.load(Ordering::Acquire) == version;
                    if complete && letter_core::has_pending_frame() {
                        letter_core::painted();
                    }
                    if initial && !dir.is_empty() {
                        let _ = std::fs::write(
                            std::path::Path::new(&dir).join("shell.tick"),
                            format!("{tick} {}", u8::from(complete)),
                        );
                    }
                    if !complete {
                        return;
                    }
                    if !capture.is_empty() && !captured.swap(true, Ordering::Relaxed) {
                        slint::Timer::single_shot(Duration::from_millis(delay), move || {
                            if let Some(view) = weak.upgrade()
                                && let Err(e) = write_snapshot(&view, &capture)
                            {
                                eprintln!("Snapshot failed: {e}");
                            }
                            let _ = slint::quit_event_loop();
                        });
                    }
                });
            }
        }
        EventResult::Propagate
    });
    if cfg.bench {
        slint::Timer::single_shot(Duration::from_secs(120), || {
            let _ = slint::quit_event_loop();
        });
    }
    let result = ui.run();
    queue.generation.fetch_add(1, Ordering::AcqRel);
    let _ = queue.sender.send(None);
    worker.join().map_err(|_| "Qt rendering thread failed")?;
    result?;
    Ok(())
}
