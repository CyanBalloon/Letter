//! Native keyboard and pointer tests. Fixture mail, no system clipboard.
use super::*;
use slint::platform::Key;

// At the end of a line ending in punctuation, the last painted pixel should
// sit just behind the caret. Include any scaling applied by the Slint Image.
fn check_caret(ui: &LetterWindow) {
    let editor = ui.global::<ComposeTools>();
    let pixels = editor.get_page().to_rgba8_premultiplied().unwrap();
    let width = pixels.width() as usize;
    let scale_y = pixels.height() as f32 / ui.get_editor_height() as f32;
    let top = (editor.get_caret_y() * scale_y).round() as usize;
    let bottom = ((editor.get_caret_y() + editor.get_caret_height()) * scale_y).round() as usize;
    let right = pixels
        .as_slice()
        .chunks_exact(width)
        .take(bottom)
        .skip(top)
        .filter_map(|row| row.iter().rposition(|p| p.a > 64))
        .max()
        .expect("No text on the caret line");
    let edge = (right + 1) as f32 * ui.get_editor_width() as f32 / width as f32;
    let gap = editor.get_caret_x() - edge;
    assert!(
        (-0.75..=4.).contains(&gap),
        "Caret and painted text differ by {gap} px"
    );
}

pub(super) fn run(
    i: usize,
    app: &mut client::Client,
    out: &std::path::Path,
    width: f32,
    height: f32,
) -> bool {
    let ui = app.ui.clone_strong();
    let edit = ui.global::<ComposeTools>();
    let theme = ui.global::<Theme>();
    let shoot = |name: &str| write_snapshot(&ui, &out.join(format!("{name}.png"))).unwrap();
    let key = |k: Key| press(&ui, k, false, false);
    let ctrl = |k: &str| press(&ui, k, true, false);
    let type_text = |s: &str| {
        for ch in s.chars() {
            if ch == '\n' {
                key(Key::Return);
            } else {
                press(&ui, ch.to_string(), false, false);
            }
        }
    };
    let call = |op: &str, text: &str| edit.invoke_command(op.into(), text.into(), 0., 0., false);
    let fmt = || serde_json::from_str::<serde_json::Value>(ui.get_formatting().as_str()).unwrap();
    let editing = ui.get_panel() == "compose" && !ui.get_sending();
    let closed = ui.get_panel().is_empty() && !ui.get_sending() && ui.get_draft_ready();
    let left = (width - (width - 34.).min(752.)) / 2.;
    let top = ui.invoke_dialog_top((width - 34.).min(752.), (height - 34.).min(720.));
    match i {
        240 if ui.get_quick() && closed => {
            assert_eq!(ui.get_signature_name(), "Personal");
            ui.invoke_start_quick();
            type_text("Hi there,\n\nSure thing, thanks!");
            shoot("caret");
            check_caret(&ui);
            // Click just before the painted exclamation mark and insert there.
            let x = edit.get_caret_x() - 4.;
            let y = edit.get_caret_y() + edit.get_caret_height() * 0.5;
            edit.invoke_command("click".into(), "".into(), x, y, false);
            type_text(" again");
            assert_eq!(ui.get_prose(), "Hi there,\n\nSure thing, thanks again!");
            ctrl("a");
            type_text("Hi Maya,\n\n");
            ctrl("b");
            assert!(edit.get_bold());
            type_text("Great news!");
            ctrl("b");
            type_text(" We have a date.");
            assert_eq!(ui.get_prose(), "Hi Maya,\n\nGreat news! We have a date.");
            assert_eq!(fmt()["runs"][0]["start"], 10);
            assert_eq!(fmt()["runs"][0]["length"], 11);
            check_caret(&ui);
            shoot("quick");
            app.action("expand-editor");
        }
        241 if editing => {
            assert!(ui.get_reply() && !ui.get_recipient_hint());
            assert!(ui.get_prose().starts_with("Hi Maya,"));
            check_caret(&ui);
            assert_eq!(fmt()["runs"][0]["style"], 1);
            tap(&ui, left + 416., top + 113.);
            assert!(ui.get_recipient_hint());
            assert!(ui.get_extra_recipient().is_empty());
            shoot("to-hint");
            type_text("a");
            assert!(!ui.get_recipient_hint() && ui.get_extra_recipient() == "a");
            key(Key::Backspace);
            assert!(ui.get_recipient_hint());
            key(Key::Return);
            assert!(!ui.get_recipient_hint());
            type_text("\n\n");
            press(&ui, "8", true, true);
            type_text("Friday at 10 AM\n");
            ctrl("i");
            type_text("Design review");
            ctrl("i");
            type_text(" at the studio\n\n");
            assert!(edit.get_list_kind().is_empty());
            assert_eq!(fmt()["lists"].as_array().unwrap().len(), 2);
            ctrl("k");
        }
        242 if ui.get_overlay() == "insert-link" => {
            edit.set_href("javascript:alert(1)".into());
            key(Key::Return);
            assert!(!edit.get_link_error().is_empty());
            assert!(!ui.get_prose().contains("javascript:"));
            edit.set_caption("View the project notes".into());
            ctrl("a");
            type_text("https://example.invalid/notes?lang=en&week=2");
            assert!(edit.get_link_error().is_empty());
            shoot("link-dialog");
            key(Key::Return);
        }
        243 if editing && ui.get_overlay().is_empty() => {
            assert!(ui.get_prose().ends_with("View the project notes"));
            type_text("\n\nSee you there!\nThanks,");
            assert!(ui.get_prose().ends_with("notes\n\nSee you there!\nThanks,"));
            assert_eq!(
                fmt()["runs"][2]["link"],
                "https://example.invalid/notes?lang=en&week=2"
            );
            shoot("rich");
            // Format a keyboard selection with a real toolbar click.
            press(&ui, Key::Home, false, true);
            assert!(edit.get_has_selection());
            tap(&ui, left + 40., top + 198.);
            assert!(edit.get_bold() && edit.get_has_selection());
            ctrl("u");
            assert!(edit.get_underline());
            press(&ui, "x", true, true);
            assert!(edit.get_strike());
            ctrl("z");
            assert!(!edit.get_strike());
            ctrl("y");
            assert!(edit.get_strike());
            ctrl("z");
            ctrl("z");
            assert_eq!(fmt()["runs"][3]["style"], 1);
            app.action("save");
        }
        244 if closed && !ui.get_quick() && ui.get_draft_count() == 1 => {
            app.action("reply");
        }
        245 if editing => {
            assert!(ui.get_prose().ends_with("notes\n\nSee you there!\nThanks,"));
            assert_eq!(fmt()["lists"].as_array().unwrap().len(), 2);
            assert_eq!(fmt()["runs"][3]["style"], 1);
            assert!(!edit.get_can_undo());
            assert!(ui.get_extra_recipient().is_empty());
            shoot("reopened");
            ctrl("a");
            assert!(!edit.get_bold());
            ctrl("b");
            assert!(edit.get_bold());
            ctrl("z");
            ctrl("a");
            ctrl("\\");
            assert!(fmt()["runs"].as_array().unwrap().is_empty());
            assert!(fmt()["lists"].as_array().unwrap().is_empty());
            ctrl("z");
            assert_eq!(fmt()["runs"].as_array().unwrap().len(), 4);
            app.action("send");
        }
        246 if closed && ui.get_draft_count() == 0 => app.action("compose"),
        247 if editing => {
            assert!(ui.get_recipient().is_empty() && ui.get_recipient_hint());
            assert!(ui.get_prose().is_empty() && !edit.get_can_undo());
            shoot("new-hint");
            type_text("m");
            assert!(!ui.get_recipient_hint());
            ui.set_recipient("maya@example.invalid".into());
            key(Key::Return);
            ui.set_subject("Later this week".into());
            key(Key::Return);
            assert!(call(
                "test-paste",
                r#"<p>🚀 <b>Résumé</b> &amp; <i>notes</i></p><ol><li>One</li><li>Two</li></ol><p><img src="https://example.invalid/x"><a href="javascript:alert(1)">Plain</a></p>"#
            ));
            let data = fmt();
            assert!(ui.get_prose().contains("Résumé"));
            assert_eq!(data["runs"][0]["start"], 3);
            assert_eq!(data["runs"][0]["style"], 1);
            assert_eq!(data["lists"][1]["kind"], "ol");
            assert!(
                !ui.get_formatting().contains("javascript") && !ui.get_prose().contains("https://")
            );
            hover(&ui, left + 157., top + 125.);
            shoot("paste");
            ctrl("a");
            ctrl("c");
            let pasted = ui.get_prose();
            ctrl("x");
            assert!(ui.get_prose().is_empty());
            ctrl("v");
            assert_eq!(ui.get_prose(), pasted);
            assert_eq!(fmt()["runs"][0]["style"], 1);
            ctrl("a");
            press(&ui, "v", true, true);
            assert_eq!(ui.get_prose(), pasted);
            assert!(!ui.get_formatting().contains("javascript"));
            ctrl("a");
            ctrl("\\");
            key(Key::End);
            drag(&ui, left + 29., top + 232., left + 110., top + 232.);
            assert!(edit.get_has_selection());
            ctrl("u");
            assert!(edit.get_underline());
            ctrl("a");
            type_text("One\nTwo");
            ctrl("a");
            press(&ui, "7", true, true);
            assert_eq!(fmt()["lists"][1]["kind"], "ol");
            ctrl("\\");
            ctrl("a");
            assert!(call("insert", &"A line of text\n".repeat(75)));
            assert!(edit.get_offset() > 0.);
            press(&ui, Key::Home, true, false);
            assert_eq!(edit.get_offset(), 0.);
            app.action("discard");
            app.action("confirm");
        }
        248 if closed && ui.get_draft_count() == 0 => {
            app.action("dismiss");
            app.action("settings");
            app.action("tab:appearance");
        }
        249 if ui.get_panel() == "appearance" => {
            assert_eq!(theme.get_schemes().row_count(), 11);
            let mut unique = std::collections::HashSet::new();
            for dark in [true, false] {
                app.action(if dark { "theme:dark" } else { "theme:light" });
                for (idx, item) in theme.get_schemes().iter().enumerate() {
                    app.action(&format!("palette:{}", item.key));
                    assert_eq!(theme.get_palette_index(), idx as i32);
                    assert_eq!(theme.get_night(), dark);
                    assert!(unique.insert((
                        theme.get_paper().as_argb_encoded(),
                        theme.get_accent().as_argb_encoded()
                    )));
                }
            }
            assert_eq!(unique.len(), 22);
            app.action("theme:dark");
            app.action("palette:harbor");
        }
        250 if ui.get_panel() == "appearance" => {
            shoot("themes-dark");
            let w = (width - 38.).min(810.);
            let x = (width - w) / 2. + (if w < 730. { 143. } else { 174. }) + 24.;
            let step = (w - (if w < 730. { 143. } else { 174. }) - 48. + 6.) / 5.;
            tap(
                &ui,
                x + step * 1.5,
                ui.invoke_dialog_top((width - 38.).min(810.), (height - 32.).min(644.)) + 91. + 84. + 56.,
            );
        }
        251 if ui.get_panel() == "appearance" => {
            assert_eq!(theme.get_palette_index(), 2);
            app.action("theme:light");
            assert_eq!(theme.get_palette_index(), 2);
            shoot("themes-light");
            app.action("cancel");
        }
        252 if closed => {
            assert_eq!(theme.get_palette_index(), 2);
            shoot("themed-reader");
            let sent = ui
                .get_folders()
                .iter()
                .find(|f| f.title == "Sent Items")
                .unwrap();
            app.action(&format!("go:{}:{}", sent.owner, sent.idx));
        }
        253 if closed
            && ui.get_folder_role() == "sentitems"
            && ui.get_rows().row_count() > 0
            && !ui.get_busy() =>
        {
            app.action("open:0");
        }
        254 if closed
            && ui.get_ready()
            && !ui.get_waiting()
            && !ui.get_opening()
            && ui.get_document_height() > 0 =>
        {
            assert_eq!(ui.get_display_mode(), "formatted");
            assert_eq!(ui.get_links().row_count(), 1);
            assert!(ui.get_document_height() >= 135, "Reply lines collapsed");
            shoot("sent-copy");
            app.action("copy-body");
        }
        255 if ui.get_panel() == "copy" => {
            assert!(
                ui.get_copy_text().contains("Hi Maya,")
                    && ui.get_copy_text().contains("Thanks,")
                    && ui.get_copy_text().contains("Alex Reed")
                    && ui.get_copy_text().contains("Field Notes & Photography")
            );
            fs::write(out.join("passed"),"Native editing, quick reply, draft, selection, lists, link validation, paste, address hints and 22 palette variants passed").unwrap();
            let _ = slint::quit_event_loop();
        }
        _ => return false,
    }
    true
}
