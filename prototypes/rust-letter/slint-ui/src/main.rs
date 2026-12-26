#![cfg_attr(target_os = "windows", windows_subsystem = "windows")]

use letter_core::{BOXES, Controller, Mail, Snapshot};
use slint::winit_030::{EventResult, WinitWindowAccessor, winit::event::WindowEvent};
use slint::{ComponentHandle, Image, ModelRc, SharedString, VecModel};
use std::{cell::RefCell, collections::HashMap, rc::Rc, time::Duration};

slint::include_modules!();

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
fn apply(ui: &LetterWindow, s: Snapshot, action: &str) {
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
        let blocks = if s.current.id >= 0 {
            letter_core::blocks(&s.current.body)
        } else {
            vec![]
        };
        ui.set_paragraphs(model(blocks.into_iter().map(|block| {
            Paragraph {
                kind: block.kind.into(),
                words: block.text.into(),
                asset: block.image.into(),
                lines: block
                    .cells
                    .iter()
                    .map(|(label, _)| label.lines().count())
                    .max()
                    .unwrap_or(1) as i32,
                cells: model(block.cells.into_iter().map(|(label, asset)| Cell {
                    label: label.into(),
                    asset: asset.into(),
                })),
            }
        })));
    }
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
    let weak = ui.as_weak();
    apply(&ui, controller.update("init"), "init");
    ui.global::<Theme>().on_action(move |action| {
        if let Some(ui) = weak.upgrade() {
            apply(&ui, controller.update(&action), &action);
        }
    });
    ui.window()
        .set_size(slint::LogicalSize::new(cfg.width as f32, cfg.height as f32));

    ui.window().on_winit_window_event(move |_, event| {
        if letter_core::has_pending_frame() && matches!(event, WindowEvent::RedrawRequested) {
            // Winit delivers this filter before painting. Queue the mark *after* redraw.
            let _ = slint::invoke_from_event_loop(letter_core::painted);
        }
        EventResult::Propagate
    });
    if !cfg.capture.is_empty() {
        let weak = ui.as_weak();
        slint::Timer::single_shot(Duration::from_millis(400), move || {
            if let Err(e) = write_snapshot(&weak.unwrap(), &cfg.capture) {
                eprintln!("Snapshot failed: {e}");
            }
            let _ = slint::quit_event_loop();
        });
    }
    if cfg.bench {
        slint::Timer::single_shot(Duration::from_secs(120), || {
            let _ = slint::quit_event_loop();
        });
    }
    ui.run()?;
    Ok(())
}
