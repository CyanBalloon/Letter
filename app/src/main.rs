#![cfg_attr(all(windows, not(feature = "qa")), windows_subsystem = "windows")]

#[cfg(all(feature = "live", feature = "qa"))]
compile_error!("Letter Live requires the production mail host. Build fixtures separately.");

use letter_ui::*;
use slint::winit_030::{EventResult, WinitWindowAccessor, winit::event::WindowEvent};
use slint::{CloseRequestResponse, ComponentHandle, Image, ModelRc, VecModel};
use std::{cell::RefCell, collections::HashMap, rc::Rc, time::Duration};

mod autoscroll;
mod client;
mod document;
mod editor;
#[cfg(feature = "qa")]
mod qa;
mod render;
mod transport;

fn model<T: Clone + 'static>(items: impl Iterator<Item = T>) -> ModelRc<T> {
    ModelRc::from(Rc::new(VecModel::from(items.collect::<Vec<_>>())))
}
thread_local! {static APP:RefCell<Option<client::Client>>=const{RefCell::new(None)};}
fn with_client(f: impl FnOnce(&mut client::Client) + 'static) {
    APP.with(|cell| {
        if let Ok(mut app) = cell.try_borrow_mut() {
            if let Some(app) = app.as_mut() {
                f(app);
            }
        } else {
            // Windows may pump a nested event loop during a file dialog.
            slint::Timer::single_shot(Duration::from_millis(40), move || with_client(f));
        }
    });
}

// Wrap plain text for the native tooltip, including long unbroken words.
// Use plain text so punctuation and markup in mail stay literal.
fn tooltip(caption: slint::SharedString, columns: usize, max_lines: usize) -> slint::StyledText {
    let mut text = String::new();
    let (mut column, mut lines) = (0, 1);
    'wrap: for line in caption.lines() {
        // Mail fields already have tabs and line breaks cleaned. Splitting on
        // regular spaces keeps deliberate spacing and non-breaking spaces.
        for (index, word) in line.split(' ').enumerate() {
            let newline = index == 0 || column + 1 + word.chars().take(columns).count() > columns;
            if column > 0 && !newline {
                text.push(' ');
                column += 1;
            }
            for (i, c) in word.chars().enumerate() {
                if column == columns || (i == 0 && newline && column > 0) {
                    if lines == max_lines {
                        text.push('…');
                        break 'wrap;
                    }
                    text.push('\n');
                    column = 0;
                    lines += 1;
                }
                text.push(c);
                column += 1;
            }
        }
    }
    slint::StyledText::from_plain_text(&text)
}

fn main() -> Result<(), Box<dyn std::error::Error>> {
    #[cfg(feature = "preview")]
    if std::env::var_os("LETTER_READONLY_UI").is_some() {
        return Err("Live preview only supports sample mail. Unset LETTER_READONLY_UI.".into());
    }
    if !transport::primary() {
        return Ok(());
    }
    let exe = std::env::current_exe()?;
    let base = exe.parent().ok_or("Installation folder missing")?;
    let assets = base.join("assets");
    let root = std::ffi::CString::new(assets.to_string_lossy().as_bytes())?;
    let _qt = document::Application::create(&root, true)?;
    slint::BackendSelector::new()
        .backend_name("winit".into())
        .renderer_name("software".into())
        .select()?;
    let ui = LetterWindow::new()?;
    #[cfg(feature = "live")]
    ui.set_live_build(true);
    editor::connect(&ui)?;
    ui.window().set_size(transport::size());
    let cache = RefCell::new(HashMap::<String, Image>::new());
    ui.global::<Theme>().on_tip(|text| tooltip(text, 52, 5));
    // The reader subject is already bounded by the mail component. Show all of it.
    ui.global::<Theme>().on_subject_tip(|text| tooltip(text, 68, usize::MAX));
    ui.global::<Theme>().on_asset(move |name| {
        if !name.starts_with("icons/")
            || !name.ends_with(".svg")
            || name.contains("..")
            || name.contains([':', '\\'])
        {
            return Image::default();
        }
        cache
            .borrow_mut()
            .entry(name.to_string())
            .or_insert_with(|| {
                Image::load_from_path(&assets.join(name.as_str())).unwrap_or_else(|_| {
                    #[cfg(feature = "qa")]
                    eprintln!("Icon not found {name}");
                    Image::default()
                })
            })
            .clone()
    });
    let (queue, renderer) = render::Queue::new(&ui, root, true);
    let (mail, worker) = transport::Transport::start(base.join("mail"));
    let mut app = client::Client::new(ui.clone_strong(), queue.clone(), mail);
    app.start();
    APP.with(|cell| cell.replace(Some(app)));
    ui.global::<Theme>()
        .on_action(move |cmd| with_client(move |app| app.action(&cmd)));
    let layout = queue.clone();
    let weak = ui.as_weak();
    ui.on_reflow(move || {
        if let Some(ui) = weak.upgrade() {
            layout.request(&ui);
        }
    });
    let weak = ui.as_weak();
    let observe = queue.clone();
    ui.on_reader_resized(|| with_client(client::Client::resize_reader));
    let mut scroll = autoscroll::Gesture::default();
    // Winit creates the HWND lazily, after entering the event loop.
    let mut update_caption = true;
    ui.on_window_command(transport::window_command);
    ui.window().on_winit_window_event(move |_, ev| {
        if matches!(ev, WindowEvent::Focused(true)) {
            with_client(client::Client::focus_sync);
        }
        let Some(view) = weak.upgrade() else {
            return EventResult::Propagate;
        };
        if matches!(ev, WindowEvent::RedrawRequested) {
            if update_caption {
                update_caption = false;
                transport::install_caption(&view);
            }
            transport::update_header(&view);
            observe.request(&view);
        }
        // Windows posts a leave immediately after every synthetic mouse move on
        // the fixture's non-interactive desktop. No hardware pointer lives there.
        #[cfg(feature = "qa")]
        if matches!(ev, WindowEvent::CursorLeft { .. })
            && std::env::var_os("LETTER_PANE_CHECK").is_some()
            && std::env::var_os("LETTER_TEST_DIR").is_some()
        {
            return EventResult::Propagate;
        }
        scroll.handle(&view, ev)
    });
    ui.window().on_close_requested(move || {
        if APP.with(|cell| {
            cell.try_borrow_mut()
                .is_ok_and(|mut a| a.as_mut().is_none_or(|c| c.close()))
        }) {
            CloseRequestResponse::HideWindow
        } else {
            CloseRequestResponse::KeepWindowShown
        }
    });
    let pulse = slint::Timer::default();
    pulse.start(slint::TimerMode::Repeated, Duration::from_secs(5), || {
        with_client(client::Client::tick)
    });
    #[cfg(feature = "qa")]
    let _test = qa::prepare(&ui);
    slint::Timer::single_shot(Duration::from_millis(80), transport::install_tray);
    let result = ui.run();
    transport::release_tray();
    pulse.stop();
    if let Some(app) = APP.with(|cell| cell.take()) {
        app.transport.stop();
    }
    queue.stop();
    worker.join().map_err(|_| "Mail thread failed")?;
    renderer.join().map_err(|_| "Reader thread failed")?;
    result?;
    Ok(())
}
