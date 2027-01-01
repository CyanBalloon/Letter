//! Only built with the in-memory Graph fixture. Drive the same pointer and
//! keyboard paths as real rows, including the buttons that appear on hover.
use super::*;
use slint::platform::{Key, WindowEvent::*};

fn modified_click(ui: &LetterWindow, x: f32, y: f32, ctrl: bool, shift: bool) {
    let win = ui.window();
    if ctrl {
        win.dispatch_event(KeyPressed {
            text: Key::Control.into(),
        });
    }
    if shift {
        win.dispatch_event(KeyPressed {
            text: Key::Shift.into(),
        });
    }
    tap(ui, x, y);
    if shift {
        win.dispatch_event(KeyReleased {
            text: Key::Shift.into(),
        });
    }
    if ctrl {
        win.dispatch_event(KeyReleased {
            text: Key::Control.into(),
        });
    }
}

pub(super) fn run(
    i: usize,
    app: &mut client::Client,
    out: &std::path::Path,
    rail: f32,
    paper: f32,
    baseline: &RefCell<Vec<u8>>,
) -> bool {
    let ui = app.ui.clone_strong();
    if ui.get_busy() || ui.get_changing() || ui.get_opening() || ui.get_waiting() {
        return false;
    }
    let shot = |name: &str| write_snapshot(&ui, &out.join(format!("{name}.png"))).unwrap();
    let rows = ui.get_rows();
    let check = |expected: &[usize]| {
        let marked: Vec<_> = rows
            .iter()
            .enumerate()
            .filter(|(_, m)| m.marked)
            .map(|(j, _)| j)
            .collect();
        assert_eq!(marked, expected, "step {i}: {}", ui.get_notice());
        assert_eq!(ui.get_picks().count as usize, expected.len());
        assert!(ui.get_batch_progress().is_empty());
        if !expected.is_empty() {
            assert_eq!(ui.get_position(), 0);
        }
    };
    let metrics = ui.global::<Metrics>();
    let row_y = |pos: usize| {
        let groups = rows
            .iter()
            .take(pos + 1)
            .filter(|m| !m.heading.is_empty())
            .count();
        metrics.get_list_y()
            + groups as f32 * metrics.get_section()
            + pos as f32 * if ui.get_compact() { 46. } else { 98. }
            + 21.
    };
    // Compare the same text with the same highlight on either side of a
    // modifier click. Leave the checkbox, unread dot and hover tools outside.
    let text_pixels = |row| {
        let frame = ui.window().take_snapshot().unwrap();
        let scale = ui.window().scale_factor();
        let y = ui.get_content_top() + row_y(row) - 21.;
        let px = |n: f32| (n * scale).round() as usize;
        let left = 4 * px(rail + metrics.get_inset() + 30.);
        let right = 4 * px(rail + 175.);
        frame
            .as_bytes()
            .chunks_exact(4 * frame.width() as usize)
            .take(px(y + if ui.get_compact() { 38. } else { 87. }))
            .skip(px(y + 6.))
            .flat_map(|scan| scan[left..right].iter().copied())
            .collect::<Vec<_>>()
    };
    let check_position = |row| {
        assert!(
            *baseline.borrow() == text_pixels(row),
            "Message text shifted at step {i}"
        );
    };
    let click = |pos, ctrl, shift| modified_click(&ui, rail + 96., row_y(pos), ctrl, shift);
    let esc = || press(&ui, Key::Escape, false, false);
    let undo = || {
        assert!(ui.get_can_undo(), "step {i}: {}", ui.get_notice());
        press(&ui, "z", true, false);
    };
    match i {
        300 => {
            assert_eq!(ui.get_position(), 1);
            let mut m = ui.get_mail();
            m.subject = "Invitation".into();
            ui.set_mail(m.clone());
            let top = ui.get_message_top();
            m.subject = "W".repeat(200).into();
            ui.set_mail(m.clone());
            assert_eq!(
                ui.get_message_top(),
                top,
                "Unbroken subject took extra space"
            );
            m.subject = format!(
                "An invitation to the winter exhibition — {}End of subject",
                "Morning light and a weekend of photography along the coast. ".repeat(7)
            )
            .into();
            ui.set_mail(m);
            let g = ui.get_reading();
            assert_eq!(ui.get_message_top(), top, "Long subject took extra space");
            shot("one-line");
            hover(&ui, paper + 84., g.subject_y + 16.);
        }
        301 => *baseline.borrow_mut() = ui.window().take_snapshot().unwrap().as_bytes().to_vec(),
        302..=305 => {}
        306 => {
            assert!(ui.get_mail().subject.ends_with("End of subject"));
            let frame = ui.window().take_snapshot().unwrap();
            let before = baseline.borrow();
            let changed = frame
                .as_bytes()
                .chunks_exact(4)
                .zip(before.chunks_exact(4))
                .filter(|(a, b)| a != b)
                .count();
            shot("full-title");
            assert!(changed > 1000, "Subject hover never appeared");
            drop(before);
            *baseline.borrow_mut() = text_pixels(0);
            click(2, true, false);
        }
        307 => {
            check(&[0, 2]);
            check_position(0);
            click(0, true, false);
        }
        308 => {
            check(&[2]);
            click(4, false, true);
        }
        309 => {
            check(&[0, 1, 2, 3, 4]);
            assert_eq!(rows.iter().filter(|r| r.unread).count(), 3);
            check_position(0);
            shot("selection");
            click(6, true, false);
        }
        310 => {
            check(&[0, 1, 2, 3, 4, 6]);
            click(5, true, true);
        }
        311 => {
            check(&[0, 1, 2, 3, 4, 5, 6]);
            click(3, false, true);
        }
        312 => {
            check(&[3, 4, 5, 6]);
            press(&ui, Key::DownArrow, false, true);
        }
        313 => {
            check(&[4, 5, 6]);
            esc();
        }
        314 => {
            check(&[]);
            // Ctrl over the row's Archive icon must only select the message.
            modified_click(
                &ui,
                rail + ui.get_list_pixels() as f32 - 32.,
                row_y(1),
                true,
                false,
            );
        }
        315 => {
            check(&[1]);
            click(3, true, false);
        }
        316 => {
            check(&[1, 3]);
            press(&ui, "p", false, false);
        }
        317 => {
            check(&[0, 1]);
            assert!(rows.iter().take(2).all(|r| r.pinned));
            assert_eq!(rows.row_data(0).unwrap().sender, "Maya Chen");
            click(4, false, true);
        }
        318 => {
            check(&[1, 2, 3, 4]);
            esc();
        }
        319 => {
            check(&[]);
            click(0, true, false);
        }
        320 => {
            check(&[0]);
            tap(&ui, rail + 21., row_y(1));
        }
        321 => {
            check(&[0, 1]);
            press(&ui, "u", false, false);
        }
        322 => {
            check(&[0, 1]);
            assert!(rows.iter().take(2).all(|r| !r.unread));
            assert_eq!(rows.iter().filter(|r| r.unread).count(), 2);
            press(&ui, "f", false, false);
        }
        323 => {
            check(&[0, 1]);
            assert!(rows.iter().take(2).all(|r| r.starred));
            assert_eq!(rows.iter().filter(|r| r.starred).count(), 3);
            let width = ui.get_list_pixels() as f32;
            tap(
                &ui,
                rail + width
                    - metrics.get_inset()
                    - 5. * metrics.get_step()
                    - metrics.get_tool() / 2.,
                metrics.get_header() / 2.,
            );
        }
        324 => {
            check(&[]);
            assert_eq!(rows.row_count(), 6, "{}", ui.get_notice());
            assert!(rows.iter().all(|r| !r.pinned));
            assert!(ui.get_notice().contains("Archive"));
            shot("archived");
            undo();
        }
        325 => {
            check(&[]);
            assert_eq!(rows.row_count(), 8);
            assert!(
                rows.iter()
                    .take(2)
                    .all(|r| r.pinned && r.starred && !r.unread)
            );
            assert!(!ui.get_can_undo());
            app.action("filter:Unread");
            press(&ui, "a", true, false);
        }
        326 => {
            check(&[0, 1]);
            assert!(rows.iter().all(|r| r.unread));
            app.action("filter:All");
            assert_eq!(ui.get_picks().count, 0);
            app.action("compact");
        }
        327 => {
            assert!(!ui.get_compact());
            *baseline.borrow_mut() = text_pixels(1);
            click(0, true, false);
        }
        328 => {
            check(&[0]);
            check_position(1);
            *baseline.borrow_mut() = text_pixels(0);
            click(2, false, true);
        }
        329 => {
            check(&[0, 1, 2]);
            check_position(0);
            shot("previews");
            press(&ui, Key::Delete, false, false);
        }
        330 => {
            check(&[]);
            assert_eq!(rows.row_count(), 5);
            assert!(ui.get_notice().contains("Deleted Items"));
            undo();
        }
        331 => {
            assert_eq!(rows.row_count(), 8);
            app.action("compact");
            app.action("select-all");
            app.action("archive");
            // Stop while the first request is in flight. Only that move can
            // succeed and only that move should participate in Undo.
            app.action("clear-picks");
        }
        332 => {
            assert_eq!(rows.row_count(), 7);
            assert_eq!(ui.get_picks().count, 7);
            assert!(ui.get_notice().contains("1 of 8"));
            undo();
        }
        333 => {
            check(&[]);
            assert_eq!(rows.row_count(), 8);
            app.action("search-options");
            ui.set_search_sender("person1@example.invalid".into());
            app.action("search-files");
            app.action("apply-search");
        }
        334 => {
            assert_eq!(rows.row_count(), 2);
            assert!(rows.iter().any(|r| r.archived));
            app.action("select-all");
            app.action("move-to");
            assert_eq!(ui.get_panel(), "move-to");
            let folder = ui
                .get_destinations()
                .iter()
                .find(|f| f.title == "Deleted Items")
                .unwrap();
            app.action(&format!("move-folder:{}:{}", folder.owner, folder.idx));
        }
        335 => {
            assert!(ui.get_notice().contains("Moved 2"), "{}", ui.get_notice());
            undo();
        }
        336 => {
            check(&[]);
            assert_eq!(rows.row_count(), 2);
            assert_eq!(rows.iter().filter(|r| r.archived).count(), 1);
            assert!(
                rows.iter()
                    .any(|r| !r.archived && !r.deleted && !r.folder_title.is_empty())
            );
            app.action("clear-search");
        }
        337 => {
            app.action("layout-set:full");
            click(1, true, false);
        }
        338 => {
            check(&[1]);
            click(4, false, true);
        }
        339 => {
            check(&[1, 2, 3, 4]);
            click(1, false, false);
        }
        340 => {
            check(&[]);
            assert_eq!(ui.get_position(), 2);
            app.action("unselect");
            app.action("select-all");
            app.action("account:1");
        }
        341 => {
            check(&[]);
            assert_eq!(ui.get_user(), "Studio");
            app.action("select-all");
            app.action("more");
        }
        342 => {
            // Loading older messages and refreshing must never enroll new
            // arrivals in a selection, even when the indexes move.
            assert_eq!(rows.row_count(), 12);
            check(&[0, 1, 2, 3, 4, 5, 6, 7]);
            app.action("refresh");
        }
        343 => {
            assert!(rows.row_count() >= 12);
            assert_eq!(ui.get_picks().count, 8);
            assert!(
                rows.iter()
                    .filter(|m| m.marked)
                    .all(|m| (1..=8).any(|n| m.sender == format!("Studio {n}")))
            );
            app.action("clear-picks");
            for name in ["Studio 1", "Studio 2", "Studio 3"] {
                let m = rows.iter().find(|m| m.sender == name).unwrap();
                app.action(&format!("toggle-row:{}", m.idx));
            }
            app.action("archive");
        }
        344 => {
            // The fixture rejects the second move. Keep failed and unsent
            // items selected, and restore only the one confirmed success.
            assert!(ui.get_notice().contains("1 of 3"), "{}", ui.get_notice());
            assert_eq!(ui.get_picks().count, 2);
            assert!(rows.iter().all(|m| m.sender != "Studio 1"));
            assert!(
                rows.iter()
                    .filter(|m| m.marked)
                    .all(|m| m.sender == "Studio 2" || m.sender == "Studio 3")
            );
            undo();
        }
        345 => {
            check(&[]);
            assert!(rows.iter().any(|m| m.sender == "Studio 1"));
            assert!(ui.get_notice().contains("Restored 1 message."));
            fs::write(out.join("passed"),"Subject hover, compact and preview selection, modifier clicks, keyboard ranges, batch actions, cancellation, cross-folder undo, partial failures, paging and account isolation passed with simulated mail").unwrap();
            let _ = slint::quit_event_loop();
        }
        _ => unreachable!(),
    }
    true
}
