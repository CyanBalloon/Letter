use super::{HitBox, LetterWindow, model};
use crate::document::{Job, Output, Renderer, Strip};
use slint::{ComponentHandle, Image};
use std::cell::Cell;
use std::sync::{
    Arc,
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
            links,
        }) = result
        {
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
            ui.set_failed(true);
            ui.set_document_height(0);
            ui.set_links(Default::default());
        }
        ui.set_waiting(false);
        ui.window().request_redraw();
    }
    pub fn clear(&self, ui: &LetterWindow) {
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
            Self::present(ui, None);
        }
    }
    pub fn stop(&self) {
        self.generation.fetch_add(1, Ordering::AcqRel);
        let _ = self.sender.send(None);
    }
}
