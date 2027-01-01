//! Exercise the live reader controls on the isolated mailbox, including when
//! nothing is pinned to the toolbar and when only part of the toolbar fits.
use super::*;

pub(super) fn run(
    i: usize,
    app: &mut client::Client,
    out: &std::path::Path,
    width: f32,
    height: f32,
    start: f32,
) -> bool {
    let ui = app.ui.clone_strong();
    if ui.get_busy()
        || ui.get_changing()
        || ui.get_opening()
        || ui.get_waiting()
        || ui.get_images_pending()
    {
        return false;
    }
    let panel = ui.get_panel();
    let layout = ui.get_toolbar();
    let commands = |items: &ModelRc<ReaderAction>| {
        items
            .iter()
            .map(|a| a.command.to_string())
            .collect::<Vec<_>>()
    };
    let shown = commands(&layout.buttons);
    let metrics = ui.global::<Metrics>();
    let geometry = ui.get_reading();
    let tool_y = geometry.tools_y;
    let more = start + metrics.get_step() * shown.len() as f32;
    let menu_left = more + metrics.get_tool() - 292.;
    let menu_top = (geometry.menu_bottom - 60. - layout.menu.row_count() as f32 * 36.)
        .max(ui.get_caption_height());
    let shot = |name: &str| write_snapshot(&ui, &out.join(format!("{name}.png"))).unwrap();
    let esc = || press(&ui, slint::platform::Key::Escape, false, false);
    let done = || tap(&ui, width / 2. + 202., height / 2. + 217.);
    let toggle = |app: &mut client::Client, id: &str| app.action(&format!("toolbar-toggle:{id}"));
    let defaults = ["archive", "trash", "report-junk", "image-menu"];
    match i {
        260 if ui.get_ready() && ui.get_mail().idx == 4 => {
            assert_eq!(shown, defaults);
            shot("reader");
            tap(&ui, more + metrics.get_tool() / 2., tool_y);
        }
        261 => {
            assert_eq!(panel, "more-actions");
            shot("more");
            tap(&ui, menu_left + 80., menu_top + 25.);
        }
        262 => {
            assert_eq!(panel, "toolbar");
            assert_eq!(layout.choices.row_count(), 17);
            shot("customize");
            tap(&ui, width / 2. - 212., height / 2. - 143.);
        }
        263 => {
            assert_eq!(shown, defaults[1..]);
            for id in &defaults[1..] {
                toggle(app, id);
            }
            done();
        }
        264 => {
            assert!(panel.is_empty() && shown.is_empty());
            assert_eq!(layout.menu.row_count(), 17);
            shot("minimal");
            tap(&ui, start + metrics.get_tool() / 2., tool_y);
        }
        265 => {
            assert_eq!(panel, "more-actions");
            shot("all-in-menu");
            assert_eq!(layout.menu.row_data(3).unwrap().command, "image-menu");
            tap(
                &ui,
                menu_left + 80.,
                menu_top + 53. + 36. * 3.5,
            );
        }
        266 => {
            assert_eq!(panel, "image-menu");
            assert_eq!(ui.get_image_route(), "vpn");
            app.action("cancel");
            // Reload options from the mail bridge. An intentionally empty
            // selection must not turn back into the default tools on boot.
            ui.set_reader_tools(model(std::iter::once("archive".into())));
            app.start();
        }
        267 if ui.get_position() == 0 && ui.get_rows().row_count() == 8 => {
            assert_eq!(ui.get_reader_tools().row_count(), 0);
            app.action("settings");
            app.action("tab:appearance");
        }
        268 => {
            assert_eq!(panel, "appearance");
            shot("appearance");
            tap(
                &ui,
                (width + (width - 38.).min(810.)) / 2. - 95.,
                ui.invoke_dialog_top((width - 38.).min(810.), (height - 32.).min(644.)) + 445.,
            );
        }
        269 => {
            assert_eq!(panel, "appearance-toolbar");
            for id in ["archive", "move-to", "pin", "reply"] {
                toggle(app, id);
            }
            done();
        }
        270 => {
            assert_eq!(panel, "appearance");
            app.action("cancel");
            app.action("open:4");
        }
        271 if ui.get_ready() && ui.get_mail().idx == 4 => {
            assert_eq!(shown, ["archive", "reply", "pin", "move-to"]);
            assert!(layout.has_reply);
            assert!(
                layout
                    .menu
                    .iter()
                    .all(|item| !shown.contains(&item.command.to_string()))
            );
            shot("custom");
            tap(&ui, start + metrics.get_step() * 3.5, tool_y);
        }
        272 => {
            assert_eq!(panel, "move-to");
            app.action("cancel");
            press(&ui, "j", false, false);
        }
        273 if ui.get_ready() => {
            assert_eq!(ui.get_position(), 6);
            press(&ui, "k", false, false);
        }
        274 if ui.get_ready() => {
            assert_eq!(ui.get_position(), 5);
            app.action("toolbar");
            for item in layout.choices.iter().filter(|item| !item.chosen) {
                toggle(app, &item.command);
            }
            esc();
        }
        275 => {
            assert!(panel.is_empty());
            assert_eq!(shown.len() + layout.menu.row_count(), 17);
            assert!(layout.choices.iter().all(|a| a.chosen));
            if width == 1080. {
                assert!(layout.menu.row_count() > 0);
            }
            shot("all-selected");
            tap(&ui, more + metrics.get_tool() / 2., tool_y);
        }
        276 => {
            assert_eq!(panel, "more-actions");
            tap(&ui, menu_left + 80., menu_top + 25.);
        }
        277 => {
            assert_eq!(panel, "toolbar");
            tap(&ui, width / 2. - 196., height / 2. + 217.);
        }
        278 => {
            assert_eq!(shown, defaults);
            app.action("cancel");
            app.action("quick");
        }
        279 if ui.get_quick() => {
            ui.invoke_load_editor("Keep this reply".into(), "".into());
            app.action("typed");
            tap(&ui, more + metrics.get_tool() / 2., tool_y);
        }
        280 => {
            assert_eq!(panel, "more-actions");
            tap(&ui, menu_left + 80., menu_top + 25.);
        }
        281 => {
            assert_eq!(panel, "toolbar");
            toggle(app, "pin");
            esc();
        }
        282 => {
            assert!(panel.is_empty() && ui.get_quick());
            assert_eq!(ui.get_prose(), "Keep this reply");
            assert_eq!(shown.last().unwrap(), "pin");
            fs::write(out.join("passed"),"Toolbar selection, overflow, reset, boot preferences, image options, Move, J/K, settings and quick reply passed using synthetic mail").unwrap();
            let _ = slint::quit_event_loop();
        }
        _ => return false,
    }
    true
}
