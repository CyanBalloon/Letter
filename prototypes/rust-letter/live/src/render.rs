use super::{HitBox, LetterWindow, model};
use crate::document::{Job, Output, Renderer, Selection, Strip};
use slint::{ComponentHandle, Image, Model};
use std::cell::Cell;
use std::sync::{
    Arc, Mutex,
    atomic::{AtomicU64, Ordering},
    mpsc,
};
use std::thread;
use std::{cell::RefCell, rc::Rc};

#[derive(Clone, Copy, PartialEq)]
struct Key {
    width: i32,
    scale: f32,
}

pub struct Queue {
    sender: mpsc::Sender<Option<Job>>,
    generation: Arc<AtomicU64>,
    last: Cell<Option<(Key, Strip)>>,
    layout: Cell<u64>,
    source: RefCell<Arc<str>>,
    selection: Arc<Mutex<Selection>>,
}
impl Queue {
    pub fn new(
        ui: &LetterWindow,
        root: std::ffi::CString,
        system: bool,
    ) -> (Rc<Self>, thread::JoinHandle<()>) {
        let (sender, receiver) = mpsc::channel::<Option<Job>>();
        let generation = Arc::new(AtomicU64::new(0));
        let current = generation.clone();
        // Only GUI callbacks touch the selection. The worker passes a handle
        // through the event loop alongside the corresponding finished frame.
        let selection = Arc::new(Mutex::new(Selection::default()));
        let snapshot = selection.clone();
        let weak = ui.as_weak();
        ui.on_text_gesture(move |action, x, y, shift| {
            let Some(ui) = weak.upgrade() else { return };
            let mut state = snapshot.lock().unwrap();
            if matches!(action.as_str(), "copy" | "copy-all") {
                let selected = if action == "copy-all" {
                    state.all_text()
                } else {
                    state.selected()
                };
                drop(state);
                if !selected.is_empty() {
                    ui.invoke_copy_fragment(selected.into());
                }
                return;
            }
            state.gesture(&action, x, y, shift);
            Self::update_selection(&ui, &state);
        });
        let weak = ui.as_weak();
        ui.on_link_at(move |x, y| {
            let Some(ui) = weak.upgrade() else { return -1 };
            ui.get_links()
                .iter()
                .find(|a| x >= a.left && x < a.left + a.w && y >= a.top && y < a.top + a.h)
                .map_or(-1, |a| a.id)
        });
        let shared = selection.clone();
        let weak = ui.as_weak();
        let worker = thread::spawn(move || {
            let mut renderer = Renderer::new(root, system);
            while let Ok(Some(job)) = receiver.recv() {
                let version = job.generation;
                // Discard obsolete work both before layout and at presentation.
                if current.load(Ordering::Acquire) != version {
                    continue;
                }
                if job.body.is_empty() {
                    renderer.clear();
                    continue;
                }
                let result = renderer.draw(&job);
                let check = current.clone();
                let snapshot = shared.clone();
                let _ = weak.upgrade_in_event_loop(move |ui| {
                    if check.load(Ordering::Acquire) == version {
                        Self::present(&ui, result, &snapshot);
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
                selection,
            }),
            worker,
        )
    }

    fn update_selection(ui: &LetterWindow, state: &Selection) {
        ui.set_has_body_selection(state.active());
        ui.set_highlights(model(state.highlights().into_iter()));
    }

    fn reset_selection(ui: &LetterWindow, selection: &Mutex<Selection>) {
        *selection.lock().unwrap() = Selection::default();
        ui.set_has_body_selection(false);
        ui.set_highlights(Default::default());
    }

    fn present(ui: &LetterWindow, result: Option<Output>, selection: &Mutex<Selection>) {
        if let Some(Output {
            pixels,
            size,
            strip,
            links,
            text,
        }) = result
        {
            {
                let mut state = selection.lock().unwrap();
                state.show(text, strip);
                Self::update_selection(ui, &state);
            }
            ui.set_document(Image::from_rgba8_premultiplied(pixels));
            ui.set_document_height(size.logical_height);
            ui.set_document_width(size.logical_width);
            ui.set_strip_top(strip.top);
            ui.set_strip_height(strip.height);
            ui.set_links(model(links.into_iter().map(|a| HitBox {
                left: a.x,
                top: a.y,
                w: a.w,
                h: a.h,
                id: a.id,
            })));
            ui.set_failed(false);
        } else {
            Self::reset_selection(ui, selection);
            ui.set_failed(true);
            ui.set_document_height(0);
            ui.set_links(Default::default());
        }
        ui.set_waiting(false);
        ui.window().request_redraw();
    }
    pub fn clear(&self, ui: &LetterWindow) {
        Self::reset_selection(ui, &self.selection);
        self.last.set(None);
        *self.source.borrow_mut() = Arc::from("");
        let generation = self.generation.fetch_add(1, Ordering::AcqRel) + 1;
        let _ = self.sender.send(Some(Job {
            generation,
            strip: Strip::around(0, 1),
            layout_id: 0,
            width: 1,
            scale: 1.,
            body: Arc::from(""),
        }));
        ui.set_links(Default::default());
        ui.set_document(Image::default());
        ui.set_document_width(0);
        ui.set_document_height(0);
        ui.set_waiting(false);
        ui.set_failed(false);
        ui.invoke_reset_reader();
    }
    pub fn replace(&self, ui: &LetterWindow, data: String) {
        *self.source.borrow_mut() = Arc::from(data);
        self.last.set(None);
        self.request(ui);
    }
    pub fn request(&self, ui: &LetterWindow) {
        if self.source.borrow().is_empty() {
            return;
        }
        let width = ui.get_reader_width();
        let (mut strip, scale) = Strip::for_view(
            ui.get_scroll_top(),
            ui.get_reader_height(),
            width,
            ui.window().scale_factor(),
        );
        let key = Key { width, scale };
        strip.left = ui.get_document_x();
        if self.last.get() == Some((key, strip)) || key.width <= 0 {
            return;
        }
        let generation = self.generation.fetch_add(1, Ordering::AcqRel) + 1;
        let previous = self.last.replace(Some((key, strip)));
        if previous.is_none_or(|(old, _)| old != key) {
            self.layout.set(generation);
            ui.set_failed(false);
            ui.set_links(Default::default());
            // Replace the previous paint only when the new one is ready.
            // Picture completion never reopens the message or resets scroll.
            ui.set_waiting(ui.get_document_height() == 0);
        }
        let next = Job {
            strip,
            layout_id: self.layout.get(),
            generation,
            width: key.width,
            scale: f64::from(key.scale),
            body: self.source.borrow().clone(),
        };
        if self.sender.send(Some(next)).is_err() {
            Self::present(ui, None, &self.selection);
        }
    }
    pub fn stop(&self) {
        self.generation.fetch_add(1, Ordering::AcqRel);
        let _ = self.sender.send(None);
    }
}
