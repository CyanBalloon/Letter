//! Live reader layout and theme changes in the isolated mailbox.
use super::*;

pub(super) fn run(
    i: usize,
    app: &mut client::Client,
    out: &std::path::Path,
    rendered: bool,
) -> bool {
    let ui = app.ui.clone_strong();
    if !rendered || ui.get_images_pending() || ui.get_busy() || ui.get_changing() {
        return false;
    }
    let shot = |name: &str| {
        write_snapshot(&ui, &out.join(format!("{name}.png"))).unwrap();
    };
    let theme = ui.global::<Theme>();
    let palettes = theme.get_schemes();
    let count = palettes.row_count();
    let pass = i - 380;
    let g = ui.get_reading();
    if pass < count * 4 {
        let at = (pass / 2) % count;
        let night = pass / 2 < count;
        let key = palettes.row_data(at).unwrap().key;
        if pass % 2 == 0 {
            if theme.get_night() != night {
                app.action(if night { "theme:dark" } else { "theme:light" });
            }
            app.action(&format!("palette:{key}"));
            return true;
        }
        assert_eq!(theme.get_night(), night);
        assert_eq!(theme.get_palette_index(), at as i32);
        assert_eq!(ui.get_files().row_data(0).unwrap().name, "Entente.pdf");
        assert_eq!(
            (g.width - 2. * g.padding).round() as i32,
            ui.get_reader_width()
        );
        assert!(g.files_y > g.subject_y && g.files_y + ui.global::<Metrics>().get_tool() <= g.top);
        assert!(
            g.files_y + ui.global::<Metrics>().get_tool()
                <= ui.get_message_top() as f32 - g.padding
        );
        assert!(g.tools_y > g.bottom && g.tools_x >= g.left + 214.);
        assert!(g.top > g.subject_y && g.subject_y > g.sender_y);
        shot(&format!("{key}-{}", if night { "dark" } else { "light" }));
        return true;
    }
    // Exercise Windows input on the isolated desktop, including DPI conversion.
    let x = g.left + g.width / 2.;
    let y = (g.top + g.bottom) / 2.;
    let wheel = |action: &str| {
        let path = out.join("wheel.tmp");
        fs::write(&path, format!("{action} {x} {y}")).unwrap();
        fs::rename(path, out.join("wheel")).unwrap();
    };
    let scroll = ui.get_auto_scroll();
    let at_top = (ui.get_message_top() as f32 - g.top - g.padding).abs() < 1.;
    match pass - count * 4 {
        0 => {
            app.action("theme:dark");
            app.action("palette:letter");
            app.action("size:29");
        }
        1 => {
            shot("large");
            assert!(!ui.invoke_can_autoscroll(x, g.sender_y));
            assert!(!ui.invoke_can_autoscroll(x, g.subject_y + 12.));
            assert!(!ui.invoke_can_autoscroll(x, g.files_y + 17.));
            assert!(!ui.invoke_can_autoscroll(x, g.tools_y));
            if ui.get_split() {
                assert!(!ui.invoke_can_autoscroll(0., y));
            }
            if ui.invoke_can_autoscroll(x, y) {
                wheel("click");
            }
        }
        2..=10 if !ui.invoke_can_autoscroll(x, y) => {
            // At large window heights the entire fixture can fit on screen.
            assert!(at_top && !scroll.active);
            assert!(ui.get_message_top() as f32 + ui.get_document_height() as f32 <= g.bottom);
        }
        2 if scroll.active => {
            assert!(at_top && scroll.step == 0.);
            assert!((scroll.x - x).abs() < 1. && (scroll.y - y).abs() < 1.);
            wheel("down");
        }
        3 if scroll.step > 0. && !at_top => {
            shot("scrolling");
            wheel("up");
        }
        4 if scroll.step < 0. && at_top => wheel("escape"),
        5 if !scroll.active => {
            assert_eq!(ui.get_mail().idx, 1);
            wheel("drag");
        }
        6 if scroll.active && !at_top => wheel("release"),
        7 if !scroll.active => {
            assert!(!ui.get_has_body_selection());
            ui.invoke_scroll_body(1.0e7);
            let scrolled = ui.get_reading();
            assert!(ui.get_message_top() < g.top as i32);
            assert_eq!(scrolled.subject_y, g.subject_y);
            assert_eq!(scrolled.files_y, g.files_y);
            assert_eq!(scrolled.top, g.top);
            assert_eq!(scrolled.bottom, g.bottom);
            // This message ends at the paper edge, with no reply or quote controls.
            let paper_bottom = ui.get_message_top() as f32 + ui.get_document_height() as f32 + g.padding;
            assert!((paper_bottom - g.bottom).abs() <= 1., "Extra space below the message");
            shot("end");
            wheel("click");
        }
        8 if scroll.active => wheel("click"),
        9 if !scroll.active => ui.invoke_reset_reader(),
        10 if at_top => assert!(g.files_y < g.top),
        11 => {
            assert!(g.files_y > g.subject_y && g.files_y < g.top);
            // Click the save glyph following the name and byte count. The
            // fixture redirects Save As to its own isolated output directory.
            tap(&ui, g.left + 211., g.files_y + 17.);
        }
        12 if ui.get_notice() == "Attachment saved." => {
            assert_eq!(
                fs::metadata(out.join("fixture-attachment.bin"))
                    .unwrap()
                    .len(),
                354000
            );
            app.action("dismiss");
        }
        // The notice reserves room under the footer. Measure its new
        // position after the layout updates.
        13 if ui.get_notice().is_empty() => tap(&ui, g.left + 45., g.tools_y),
        14 if ui.get_quick() && ui.get_draft_ready() => {
            shot("inline");
            tap(&ui, g.left + 45., g.tools_y);
        }
        15 if ui.get_panel() == "compose" && ui.get_draft_ready() => {
            shot("expanded");
            app.action("discard");
            app.action("confirm");
        }
        16 if ui.get_panel().is_empty() && !ui.get_quick() && ui.get_draft_ready() => {
            tap(&ui, g.left + 160., g.tools_y);
        }
        17 if ui.get_panel() == "compose" && ui.get_draft_ready() => {
            assert!(ui.get_forward());
            app.action("discard");
            app.action("confirm");
        }
        18 if ui.get_panel().is_empty() && ui.get_draft_ready() => {
            app.action("dismiss");
            ui.invoke_reset_reader();
            let mut mail = ui.get_mail();
            mail.sender = "Communications and events • International Chamber Orchestra".into();
            mail.subject = "Concert de musique de chambre – Programme et réservations "
                .repeat(12)
                .into();
            ui.set_mail(mail);
            ui.set_sender_warning(
                "Check the sender address before replying to this message.".into(),
            );
        }
        19 => {
            assert!(ui.get_message_top() as f32 + g.padding < g.bottom);
            shot("long");
            tap(&ui, g.details_x, g.sender_y);
        }
        20 if ui.get_panel() == "details" => {
            shot("details");
            app.action("cancel");
        }
        21 if ui.get_panel().is_empty() => {
            tap(&ui, g.left + 9., g.sender_y);
        }
        22 if ui.get_panel() == "privacy" => {
            fs::write(out.join("passed"), "Verified light and dark palettes, file save, large type, middle-click scrolling, inline and full replies, forwarding, sender details and privacy").unwrap();
            let _ = slint::quit_event_loop();
        }
        _ => return false,
    }
    true
}
