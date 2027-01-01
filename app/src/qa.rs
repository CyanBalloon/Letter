//! Compiled only for a fixture build. It selects the in-memory Graph
//! implementation at startup, and refuses any non-fixture identity.
use super::*;
#[path = "qa_format.rs"]
mod formatting;
#[path = "qa_multi.rs"]
mod multi;
#[path = "qa_pane.rs"]
mod pane_checks;
#[path = "qa_toolbar.rs"]
mod toolbar;
use slint::{Model, Timer, TimerMode};
use std::{cell::Cell, fs, path::PathBuf};

fn write_snapshot(
    ui: &LetterWindow,
    path: &std::path::Path,
) -> Result<(), Box<dyn std::error::Error>> {
    let frame = ui.window().take_snapshot()?;
    let mut enc = png::Encoder::new(std::fs::File::create(path)?, frame.width(), frame.height());
    enc.set_color(png::ColorType::Rgba);
    enc.set_depth(png::BitDepth::Eight);
    enc.write_header()?.write_image_data(frame.as_bytes())?;
    Ok(())
}

fn report_and_continue(app: &mut client::Client) {
    let position = app.ui.get_position();
    app.action("report-junk");
    if !app.ui.get_split() {
        // Single-pane filing returns to the list. Open the replacement row.
        assert_eq!(app.ui.get_position(), 0);
        assert!(!app.ui.get_reader_loading());
        let row = app.ui.get_rows().row_data(position as usize - 1).unwrap();
        app.action(&format!("open:{}", row.idx));
    }
}

fn press(ui: &LetterWindow, key: impl Into<slint::SharedString>, control: bool, shift: bool) {
    use slint::platform::{Key, WindowEvent::*};
    let text = key.into();
    let win = ui.window();
    if control {
        win.dispatch_event(KeyPressed {
            text: Key::Control.into(),
        });
    }
    if shift {
        win.dispatch_event(KeyPressed {
            text: Key::Shift.into(),
        });
    }
    win.dispatch_event(KeyPressed { text: text.clone() });
    win.dispatch_event(KeyReleased { text });
    if shift {
        win.dispatch_event(KeyReleased {
            text: Key::Shift.into(),
        });
    }
    if control {
        win.dispatch_event(KeyReleased {
            text: Key::Control.into(),
        });
    }
}
fn hover(ui: &LetterWindow, x: f32, y: f32) {
    ui.window()
        .dispatch_event(slint::platform::WindowEvent::PointerMoved {
            position: slint::LogicalPosition::new(x, y + ui.get_content_top()),
        });
}
fn tap(ui: &LetterWindow, x: f32, y: f32) {
    use slint::platform::{PointerEventButton, WindowEvent::*};
    let position = slint::LogicalPosition::new(x, y + ui.get_content_top());
    let button = PointerEventButton::Left;
    ui.window().dispatch_event(PointerMoved { position });
    ui.window()
        .dispatch_event(PointerPressed { position, button });
    ui.window()
        .dispatch_event(PointerReleased { position, button });
}
fn context_menu(ui:&LetterWindow,x:f32,y:f32){
    use slint::platform::{PointerEventButton,WindowEvent::*};
    let button=PointerEventButton::Right;
    let position=slint::LogicalPosition::new(x,y + ui.get_content_top());
    hover(ui,x,y);
    ui.window().dispatch_event(PointerPressed{position,button});
    ui.window().dispatch_event(PointerReleased{position,button});
}

fn drag(ui: &LetterWindow, x:f32, y:f32, to_x:f32, to_y:f32) {
    use slint::platform::{PointerEventButton, WindowEvent::*};
    let button = PointerEventButton::Left;
    hover(ui,x,y);
    ui.window().dispatch_event(PointerPressed{position:slint::LogicalPosition::new(x,y + ui.get_content_top()),button});
    hover(ui,(x+to_x)/2.,(y+to_y)/2.);
    hover(ui,to_x,to_y);
    ui.window().dispatch_event(PointerReleased{position:slint::LogicalPosition::new(to_x,to_y + ui.get_content_top()),button});
}
fn readonly() -> Timer {
    let timer = Timer::default();
    let subject = std::env::var("LETTER_TEST_SUBJECT").unwrap_or_default();
    if subject.trim().is_empty() {
        eprintln!(
            "Validation failed. Set LETTER_TEST_SUBJECT to the subject of an already-read test message."
        );
        Timer::single_shot(Duration::from_millis(1), || {
            let _ = slint::quit_event_loop();
        });
        return timer;
    }
    let stage = Cell::new(0);
    let clock = std::time::Instant::now();
    timer.start(TimerMode::Repeated,Duration::from_millis(160),move||{
        APP.with(|cell|{
            let mut guard=cell.borrow_mut();
            let Some(app)=guard.as_mut()else{return;};
            let ui=app.ui.clone_strong();
            if clock.elapsed().as_secs()>=65||ui.get_failed()||ui.get_auth_error(){
                eprintln!("Validation failed at stage {}. No message details recorded.",stage.get());
                let _=slint::quit_event_loop();return;
            }
            let rows=ui.get_rows();
            match stage.get(){
                0 if ui.get_draft_ready()&&!ui.get_busy()&&rows.row_count()>0=>{
                    app.action("custom");
                    eprintln!("Native read-only inbox. Accounts {} folders {} rows {} after {} ms",
                        ui.get_accounts().row_count(),ui.get_folders().iter().filter(|f|!f.section).count(),rows.row_count(),clock.elapsed().as_millis());
                    if let Some(known)=rows.iter().find(|m|!m.unread&&m.subject.as_str()==subject.trim()){
                        app.action(&format!("open:{}",known.idx));stage.set(1);
                    }else{
                        eprintln!("Previous test email unavailable. Stopping after folder and list validation.");
                        let _=slint::quit_event_loop();
                    }
                }
                1 if ui.get_ready()&&!ui.get_waiting()&&ui.get_document_height()>0&&ui.get_image_note().contains("paused")=>{
                    eprintln!("Qt rendered previous test email. Body height {} link regions {} after {} ms. VPN unavailable simulated. Images paused.",
                        ui.get_document_height(),ui.get_links().row_count(),clock.elapsed().as_millis());
                    app.action("unselect");
                    if ui.get_has_more(){app.action("more");}
                    stage.set(2);
                }
                2 if !ui.get_busy()&&rows.row_count()>50=>{
                    eprintln!("READ-ONLY UI PASSED. Total rows {}. No screenshot taken.",rows.row_count());
                    let _=slint::quit_event_loop();
                }
                _=>()
            }
        });
    });
    timer
}
pub fn prepare(ui: &LetterWindow) -> Timer {
    if std::env::var("LETTER_READONLY_UI").ok().as_deref() == Some("1") {
        return readonly();
    }
    let timer = Timer::default();
    let Some(path) = std::env::var_os("LETTER_TEST_DIR") else {
        return timer;
    };
    let out = PathBuf::from(path);
    fs::create_dir_all(&out).unwrap();
    let width = std::env::var("LETTER_TEST_WIDTH")
        .unwrap()
        .parse::<f32>()
        .unwrap();
    let height = std::env::var("LETTER_TEST_HEIGHT")
        .unwrap()
        .parse::<f32>()
        .unwrap();
    ui.window().set_size(slint::LogicalSize::new(width, height));
    let selection_test=std::env::var_os("LETTER_SELECTION_CHECK").is_some();
    let hint_before=RefCell::new(Vec::<u8>::new());
    let clipboard=Rc::new(RefCell::new(slint::SharedString::default()));
    if selection_test {
        // Intercept fixture copies without reading or changing the Windows clipboard.
        let captured=clipboard.clone();
        ui.on_copy_fragment(move |text| *captured.borrow_mut()=text);
    }
    let step = Cell::new(0);
    let loading_since = Cell::new(None::<std::time::Instant>);
    let clock = std::time::Instant::now();
    timer.start(TimerMode::Repeated,Duration::from_millis(136),move||{
        APP.with(|c|{
            let mut cell=c.borrow_mut();
            let Some(app)=cell.as_mut()else{return;};
            let ui=app.ui.clone_strong();
            if clock.elapsed().as_secs()>=52{
                eprintln!("Timed out at step {}. loading={} busy={} ready={} rows={} folders={} doc={} failed={} error={} notice={} status={} state={}",
                    step.get(),ui.get_loading(),ui.get_busy(),ui.get_ready(),ui.get_rows().row_count(),ui.get_folders().row_count(),
                    ui.get_document_height(),ui.get_failed(),ui.get_error(),ui.get_notice(),ui.get_status(),ui.get_image_note());
                let _=slint::quit_event_loop();return;
            }
            if !ui.get_loading()&&ui.get_has_account(){
                assert!(ui.get_email().ends_with("@example.invalid"),"Fixture identity required");
            }
            let shot=|name:&str|{
                assert!(ui.get_email().ends_with("@example.invalid"));
                write_snapshot(&ui,&out.join(format!("{name}.png"))).unwrap();
            };
            let rendered=ui.get_ready()&&!ui.get_waiting()&&!ui.get_opening()&&!ui.get_failed()&&ui.get_document_height()>0;
            let idle=!ui.get_busy()&&ui.get_draft_ready()&&!ui.get_attaching()&&!ui.get_changing()&&!ui.get_sending()
                &&ui.get_change_status().is_empty();
            let rows=ui.get_rows();
            let i=step.get();
            let panel=ui.get_panel();
            let editing=panel=="compose"&&idle;
            let closed=panel.is_empty()&&idle;
            let rail=if width>=1320.{242.}else if width>=1100.{224.}else if width>=940.{208.}else{0.};
            let pane=rail+if ui.get_split(){ui.get_list_pixels() as f32+9.}else{0.};
            let metrics=ui.global::<Metrics>();
            let span=metrics.get_step();
            let paper=pane+((width-pane-ui.get_reader_width() as f32)/2.).max(0.).round();
            let g=ui.get_reading();
            let tools=g.tools_x;
            let images=g.images_x;
            let tool_y=g.tools_y;
            let file_row=||{
                assert!(g.files_y>g.subject_y && g.files_y+metrics.get_tool()<=g.top);
                assert!(g.files_y+metrics.get_tool()<=ui.get_message_top() as f32-g.padding);
                assert!(g.files_y+metrics.get_tool()<=g.bottom);
                g.files_y+metrics.get_tool()/2.
            };
            let chosen=|label:&str|ui.get_folders().iter().find(|f|f.title==label).unwrap();
            let loc=|kind:&str,f:BoxEntry|format!("{kind}:{}:{}",f.owner,f.idx);
            match i{
                0 if idle&&ui.get_draft_ready()&&rows.row_count()==8=>{
                    assert_eq!(ui.get_folders().row_count(),7);assert!(ui.get_has_more());assert_eq!(ui.get_accounts().row_count(),2);
                    // Set the test pane width before opening the message. A later
                    // resize reloads it and replaces the subject during hover.
                    if std::env::var_os("LETTER_MULTI_CHECK").is_some(){
                        app.action("layout-set:side");
                        if width==1080.{ui.invoke_resize_list(332.);}
                    }
                    shot("inbox");
                    assert!(ui.get_integrated_caption());
                    assert_eq!(ui.get_content_top(),0.);
                    fs::write(out.join("click"),ui.get_caption_height().to_string()).unwrap();
                }
                1 if rendered&&!ui.get_images_pending()&&ui.get_image_note().is_empty()&&ui.get_links().row_count()>=2=>{
                    if std::env::var_os("LETTER_PANE_CHECK").is_some(){
                        app.action("layout-set:side");
                        if width==1080.{ui.invoke_resize_list(width);}
                        app.action("open:1");step.set(380);return;
                    }
                    if std::env::var_os("LETTER_ACTIVITY_CHECK").is_some(){
                        app.action("layout-set:side");
                        if width<1080.{app.action("theme:light");}
                        ui.set_mark_read(true);
                        step.set(360);return;
                    }
                    if std::env::var_os("LETTER_MULTI_CHECK").is_some(){step.set(300);return;}
                    if selection_test {step.set(190);return;}
                    if std::env::var_os("LETTER_FORMAT_CHECK").is_some(){
                        app.action("settings");app.action("tab:signatures");app.action("sig-new");
                        ui.set_signature_title("Personal".into());
                        ui.set_signature_text("Alex Reed\nField Notes & Photography".into());
                        app.action("sig-save");app.action("cancel");
                        app.action("quick");step.set(240);return;
                    }
                    if std::env::var_os("LETTER_TOOLBAR_CHECK").is_some(){
                        app.action("layout-set:side");
                        if width==1080.{ui.invoke_resize_list(width);}
                        app.action("open:4");
                        step.set(260);return;
                    }
                    if std::env::var_os("LETTER_READER_CHECK").is_some(){
                        app.action("layout-set:side");
                        if width==1080.{ui.invoke_resize_list(width);}
                        app.action("open:4");
                        step.set(170);return;
                    }
                    if std::env::var_os("LETTER_FEATURE_CHECK").is_some(){
                        app.action("unselect");app.action("layout-set:side");app.action("filters");app.action("search-options");
                        step.set(149);return;
                    }
                    assert_eq!(ui.get_position(),1);
                    assert!(!ui.get_caution()&&ui.get_sender_warning().is_empty()&&ui.get_reply_warning().is_empty());
                    assert!(ui.get_privacy_summary().contains("1 suspected tracker blocked"));
                    assert_eq!(ui.get_link_hints().row_data(0).unwrap(),"example.invalid");
                    shot("reader");app.action("link:0");
                }
                2 if ui.get_panel()=="link"=>{
                    assert_eq!(ui.get_link_host(),"example.invalid");shot("link");app.action("cancel");
                    app.action("open:1");
                }
                3 if rendered&&ui.get_files().row_count()==1=>{
                    assert!(ui.get_mail().unread);shot("attachment");app.action("reply");
                }
                4 if ui.get_panel()=="compose"=>{
                    assert!(ui.get_reply());assert_eq!(ui.get_recipient(),"person1@example.invalid");
                    ui.invoke_load_editor("Hi Maya,\n\nSaturday works for me. See you then!\n\nAlex".into(),"".into());
                    app.action("typed");app.action("copies");
                    ui.set_cc("operations-and-projects@example.invalid,editor@example.invalid".into());app.attach_fixture();
                }
                5 if ui.get_saved_draft()&&!ui.get_attaching()&&ui.get_uploads().row_count()==1=>{
                    shot("reply");app.action("save");
                }

                6 if closed&&ui.get_draft_count()==1=>{
                    app.action("compose");
                }
                7 if editing=>{
                    assert!(!ui.get_reply());assert!(ui.get_prose().is_empty());assert_eq!(ui.get_uploads().row_count(),0);
                    app.action("send");assert!(!ui.get_error().is_empty());
                    ui.set_recipient("maya@example.invalid".into());
                    ui.invoke_load_editor("Hi Maya,\n\nCould we meet on the 14th to plan our next trip?\n\nAlex".into(),"".into());
                    app.action("typed");app.action("send");
                    assert_eq!(ui.get_overlay(),"confirm");assert_eq!(ui.get_confirm_mode(),"subject");
                    app.action("cancel-overlay");ui.set_subject("A few dates for January".into());app.action("typed");
                    app.action("choose-from");
                }
                8 if editing=>{shot("sender");app.action("from:1");}
                9 if editing&&ui.get_writer_account()=="studio@example.invalid"=>{
                    assert!(ui.get_subject().is_empty());app.action("from:0");
                }
                10 if editing&&ui.get_writer_account()=="alex@example.invalid"=>{
                    assert!(ui.get_prose().contains("14th"));shot("compose");app.action("send");app.action("send");
                }
                11 if closed&&ui.get_draft_count()==1=>{
                    assert!(ui.get_notice().contains("accepted"));app.action("dismiss");app.action("drafts");
                }
                12 if panel=="drafts"=>{shot("drafts");app.action("resume:0");}
                13 if editing=>{
                    assert!(ui.get_reply());assert!(ui.get_prose().contains("Saturday"));assert_eq!(ui.get_uploads().row_count(),1);
                    app.action("discard");assert_eq!(ui.get_overlay(),"confirm");app.action("confirm");
                }
                14 if closed&&ui.get_draft_count()==0=>{
                    app.action("dismiss");app.action("read");
                }
                15 if idle&&!ui.get_mail().unread=>{app.action("star");}
                16 if idle&&ui.get_mail().starred=>{app.action("pin");}
                17 if ui.get_mail().pinned=>{
                    assert_eq!(ui.get_position(),1);app.action("filters");
                }
                18 if panel=="filters"=>{shot("filters");app.action("filter:Pinned");}
                19 if rows.row_count()==1=>{
                    assert!(rows.row_data(0).unwrap().pinned);app.action("filter:Flagged");
                    assert!(ui.get_rows().iter().all(|m|m.starred));app.action("filter:All");
                    app.action("pin");app.action("more");
                }
                20 if idle&&rows.row_count()==12=>{
                    assert!(!ui.get_has_more());app.action("custom");app.action("compact");app.action("dark");app.action("open:4");
                }
                21 if rendered&&!ui.get_images_pending()&&ui.get_image_note().is_empty()=>{
                    assert_eq!(ui.get_folders().row_count(),11);assert!(ui.get_mail().subject.len()>54);
                    shot("light");app.action("more-actions");
                }
                22 if panel=="more-actions"=>{shot("more-actions");app.action("simple");}
                23 if rendered&&ui.get_display_mode()=="simple"=>{shot("simple");app.action("simple");}
                24 if rendered&&ui.get_display_mode()=="formatted"=>{app.action("original");}
                25 if rendered&&ui.get_raw_paper()=>{shot("original");app.action("original");}
                26 if rendered&&!ui.get_raw_paper()=>{app.action("copy-body");}
                27 if panel=="copy"=>{assert!(ui.get_copy_text().contains("valley"));shot("copy");app.action("cancel");app.action("focus");}
                28 if rendered=>{shot("focused");if ui.get_hide_list(){app.action("focus");}app.action("accounts");}
                29 if panel=="accounts"=>{shot("accounts");app.action("account:1");}
                30 if closed&&rows.row_count()==8&&ui.get_user()=="Studio"=>{
                    assert!(rows.row_data(0).unwrap().sender.starts_with("Studio"));
                    ui.set_query("brief".into());app.action("search:brief");
                }
                31 if idle&&rows.row_count()==1=>{
                    assert!(ui.get_status().starts_with("1 result"));shot("search");
                    app.action("custom");let folder=chosen("Summer plans");
                    assert!(folder.depth>=2);app.action(&loc("go",folder));
                }
                32 if idle&&ui.get_box_title()=="Summer plans"&&rows.row_count()==2=>{
                    app.action("open:0");app.action("open:1");
                }
                33 if rendered&&ui.get_mail().idx==1=>{assert_eq!(ui.get_files().row_count(),1);app.action("forward");}
                34 if editing=>{
                    assert!(ui.get_forward());
                    ui.set_recipient("group@example.invalid".into());ui.invoke_load_editor("For review".into(),"".into());app.action("typed");app.action("send");
                }
                35 if closed=>{
                    assert!(ui.get_notice().contains("accepted"));app.action("dismiss");app.action("move-to");
                }
                36 if idle&&panel=="move-to"=>{
                    shot("move");let dest=ui.get_destinations().iter().find(|f|f.title=="Travel").unwrap();
                    app.action(&loc("move-folder",dest));
                }
                37 if idle&&rows.row_count()==1=>{
                    assert!(ui.get_can_undo());
                    assert_eq!(ui.get_position(),0);shot("undo");press(&ui,"z",true,false);
                }
                38 if idle&&rows.row_count()==2=>{app.action("dismiss");app.action("privacy");}
                39 if panel=="privacy"=>{shot("privacy");app.action("cancel");app.action("accounts");app.action("account:0");}
                40 if closed&&rows.row_count()==8&&ui.get_user()=="Personal"=>{
                    assert!(ui.get_query().is_empty());app.action("compact");app.action("dark");app.action("settings");
                }
                41 if panel=="settings"=>{
                    shot("settings");ui.set_alias_value("Travel team".into());app.action("alias-save");assert_eq!(ui.get_user(),"Travel team");
                    app.action("tab:images");app.action("next-account");assert_eq!(ui.get_manage_index(),1);
                    app.action("prev-account");assert_eq!(ui.get_manage_index(),0);app.action("tab:settings");
                    ui.set_alias_value("Personal".into());app.action("alias-save");app.action("pref:addresses");app.action("tab:favorites");
                }
                42 if panel=="favorites"=>{
                    shot("favorites");let folder=chosen("Travel");app.action(&loc("favorite",folder.clone()));
                    assert!(chosen("Travel").pinned);app.action("raise:1");app.action("lower:0");app.action(&loc("rename",folder));
                }
                43 if ui.get_overlay()=="rename"=>{
                    shot("rename");ui.set_folder_value("My holidays".into());app.action("folder-save");
                    assert!(chosen("My holidays").pinned);app.action("tab:appearance");
                }
                44 if panel=="appearance"=>{
                    shot("appearance");app.action("size:22");app.action("pref:serif");app.action("pref:showCounts");
                    app.action("layout-set:full");assert!(!ui.get_split());app.action("layout-set:side");app.action("tab:shortcuts");
                }
                45 if panel=="shortcuts"=>{shot("shortcuts");app.action("tab:updates");}
                46 if panel=="updates"=>{shot("updates");app.action("tab:signatures");app.action("sig-new");}
                47 if panel=="signatures"=>{
                    ui.set_signature_title("Work".into());ui.set_signature_text("Alex Reed\nDesign & photography".into());app.action("sig-save");
                    assert_eq!(ui.get_signature_items().row_count(),1);app.action("sig:0");
                }
                48 if ui.get_editing_signature()=>{
                    shot("signature");app.action("cancel");app.action("open:1");
                }

                49 if rendered=>{app.action("quick");}
                50 if closed&&ui.get_quick()=>{
                    assert_eq!(ui.get_signature_name(),"Work");
                    ui.invoke_load_editor("Sounds good.".into(),"".into());app.action("typed");
                }
                51 if ui.get_quick()&&ui.get_saved_draft()=>{shot("quick");app.action("expand-editor");}
                52 if editing=>{assert_eq!(ui.get_prose(),"Sounds good.");app.action("choose-signature");}
                53 if ui.get_overlay()=="sign"=>{shot("signature-list");app.action("use-sign:none");assert!(ui.get_signature_name().is_empty());app.action("send");}
                54 if closed=>{
                    assert!(ui.get_notice().contains("accepted"));app.action("dismiss");app.action("shift:R");
                }
                55 if editing=>{
                    assert!(ui.get_reply_all());assert!(ui.get_recipient().contains("bo@example.invalid"));
                    ui.invoke_load_editor("Thanks, everyone.".into(),"".into());app.action("typed");app.action("send-archive");
                }
                56 if closed&&rows.row_count()==7&&ui.get_can_undo()=>{assert!(ui.get_notice().contains("accepted"));app.action("undo");}
                57 if closed&&rows.row_count()==8=>{
                    app.action("dismiss");app.action("unselect");app.action("shift:U");
                    assert!(ui.get_rows().iter().all(|v|v.unread));app.action("shift:U");app.action("pref:markRead");
                    app.action("filter:Unread");let item=ui.get_rows().row_data(0).unwrap();
                    app.action(&format!("open:{}",item.idx));
                }
                58 if rendered&&idle&&!ui.get_mail().unread=>{
                    assert_eq!(ui.get_position(),1);app.action("unselect");assert!(ui.get_rows().iter().all(|v|v.unread));
                    app.action("filter:All");app.action("pref:markRead");app.action("refresh");
                }
                59 if closed&&rows.row_count()==8=>{
                    app.action("add");
                }
                60 if panel=="connect"=>{shot("connect");app.action("cancel");app.action("settings");app.action("disconnect-managed");}
                61 if panel=="disconnect"=>{shot("disconnect");app.action("confirm-disconnect");}
                62 if idle&&ui.get_accounts().row_count()==1&&ui.get_user()=="Studio"&&rows.row_count()==8=>{
                    for _ in 0..5{app.tick();}
                }
                63 if idle&&rows.row_count()==9=>{
                    assert_eq!(rows.row_data(0).unwrap().sender,"Studio 14");
                    assert_eq!(ui.get_notice(),"1 new message");assert_eq!(ui.get_position(),0);
                    if ui.get_small_screen(){ui.set_drawer(true);}
                }
                64=>{
                    shot("received");ui.set_drawer(false);app.action("open:3");
                }
                65 if rendered&&!ui.get_images_pending()&&ui.get_image_note().is_empty()&&ui.get_mail().idx==3=>{
                    assert_eq!(ui.get_document_width(),ui.get_reader_width());shot("report");app.action("open:7");
                }
                66 if rendered&&ui.get_mail().idx==7&&ui.get_document_width()>ui.get_reader_width()=>{
                    shot("wide-table");ui.set_pan(1.);
                }
                67 if rendered&&ui.get_links().iter().any(|l|l.left>=0.&&l.left+l.w<=ui.get_reader_width() as f32+1.)=>{
                    assert!(ui.get_document_x()>0);shot("table-end");app.action("open:4");
                }
                68 if rendered&&ui.get_has_quotes()=>{
                    assert_eq!(ui.get_document_x(),0);shot("collapsed");app.action("quotes");
                }
                69 if rendered&&ui.get_quotes()=>{
                    shot("quoted");app.action("unselect");app.action("pref:privatePictures");app.action("open:1");
                }
                70 if rendered&&ui.get_images_off()&&!ui.get_can_load_direct()=>{
                    shot("pictures-blocked");app.action("pref:privatePictures");
                }
                71 if rendered&&!ui.get_images_off()&&!ui.get_images_pending()&&ui.get_image_note().is_empty()=>{
                    app.action("unselect");app.action("key:j");
                }
                72 if !ui.get_split() || rendered=>{
                    if !ui.get_split(){assert!(ui.get_focus_index()>=0);app.action("enter");}
                }
                73 if rendered=>{
                    assert_eq!(ui.get_position(),1);app.action("key:k");app.action("unselect");
                }
                74=>{
                    assert_eq!(transport::test_tray(5),0);assert!(transport::in_tray());assert_eq!(transport::test_tray(7),1);assert!(!transport::in_tray());
                    assert_eq!(transport::test_tray(6),0);assert_eq!(transport::test_tray(8),0);
                    assert_eq!(transport::test_tray(1),1);
                    app.action("dismiss");ui.invoke_end_input();ui.invoke_reset_list();
                    let side=if width<940.{0.}else if width>=1320.{242.}else if width>=1100.{224.}else{208.};
                    hover(&ui,side+112.,173.);
                }
                75=>{shot("row-hover");press(&ui,"c",false,false);}
                76 if !ui.get_compact()=>{shot("preview-hover");press(&ui,"c",false,false);}
                77 if ui.get_compact()=>{press(&ui,"f",true,false);}
                78=>{press(&ui,"j",false,false);}
                79 if ui.get_query()=="j"=>{
                    assert_eq!(ui.get_position(),0);
                    press(&ui,slint::platform::Key::Escape,false,false);
                }
                80 if ui.get_query().is_empty()&&closed=>{
                    press(&ui,"n",true,false);
                }
                81 if editing=>{press(&ui,"a",false,false);}
                82 if editing&&ui.get_recipient()=="a"=>{
                    assert_eq!(rows.row_count(),9);app.action("discard");app.action("confirm");
                }
                83 if closed=>{ui.invoke_end_input();press(&ui,"j",false,false);}
                84 if ui.get_focus_index()>=0||rendered=>{
                    press(&ui,slint::platform::Key::Return,false,false);
                }
                85 if rendered=>{
                    assert_eq!(ui.get_position(),1);
                    if ui.get_in_split(){assert!(ui.get_hide_list());}
                    press(&ui,slint::platform::Key::Escape,false,false);
                }
                86 if !ui.get_hide_list()=>{
                    if ui.get_position()>0{press(&ui,slint::platform::Key::Escape,false,false);}
                }
                87 if closed&&ui.get_position()==0=>{
                    press(&ui,"u",false,true);
                }
                88 if ui.get_filter()=="Unread"=>{
                    assert!(rows.iter().all(|m|m.unread));
                    press(&ui,"u",false,true);
                }
                89 if ui.get_filter()=="All"=>{
                    app.action("open:2");
                }
                90 if rendered=>{
                    app.action("quick");
                }
                91 if closed&&ui.get_quick()=>{
                    ui.invoke_load_editor("Keep this with the current message.".into(),"".into());
                    app.action("typed");app.action("archive:1");
                }
                92 if idle&&rows.row_count()==8=>{
                    assert!(ui.get_quick());assert!(ui.get_prose().starts_with("Keep this"));
                    app.action("undo");
                }
                93 if idle&&rows.row_count()==9=>{
                    assert!(ui.get_quick());app.action("cancel");
                }
                94 if closed&&!ui.get_quick()&&ui.get_draft_count()==1=>{
                    app.action("reply");
                }
                95 if editing=>{
                    assert!(ui.get_prose().starts_with("Keep this"));
                    app.action("discard");app.action("confirm");
                }
                96 if closed=>{
                    app.action("unselect");app.action("dismiss");app.action("open:8");
                }
                97 if rendered&&ui.get_position()==9=>{app.action("archive");}
                98 if idle&&!ui.get_split()&&rows.row_count()==8&&ui.get_has_more()=>{
                    assert_eq!(ui.get_position(),0);
                    assert!(ui.get_can_undo());
                    app.action("more");
                    return;
                }
                98 if idle&&rows.row_count()==12=>{
                    if ui.get_split(){assert_eq!(ui.get_position(),9);}else{assert_eq!(ui.get_position(),0);}
                    app.action("undo");
                }
                99 if idle&&rows.row_count()==13=>{
                    app.action("unselect");app.action("dismiss");app.action("refresh");
                }
                100 if closed&&rows.row_count()==13=>{
                    assert!(!ui.get_has_more());app.action("refresh");app.action("more");
                }
                101 if closed&&rows.row_count()==13=>{
                    assert!(ui.get_folder_favorite());
                    app.action("favorite-current");assert!(!ui.get_folder_favorite());
                    app.action("favorite-current");assert!(ui.get_folder_favorite());
                    app.action("open:1");
                }
                102 if rendered=>{
                    let old=ui.get_list_pixels();
                    ui.invoke_resize_list(336.);
                    app.action("save-width");
                    if ui.get_split(){assert!(ui.get_list_pixels()<=old);}
                    assert!(ui.get_list_fraction()>0.);
                }
                103 if rendered=>{
                    shot("divider");
                    ui.set_list_fraction(0.);
                    app.action("save-width");app.action("unselect");
                    app.action(&loc("go",chosen("Inbox")));
                }
                104 if closed&&rows.row_count()==9=>{
                    assert!(ui.get_has_more());app.action("open:8");
                }
                105 if rendered=>{app.action("trash");}
                106 if idle&&rows.row_count()<13&&ui.get_can_undo()=>{
                    if ui.get_split(){assert_eq!(ui.get_position(),9);}
                    else{assert_eq!(ui.get_position(),0);}
                    app.action("undo");
                }
                107 if closed&&ui.get_notice().contains("undone")=>{
                    app.action("unselect");app.action("dismiss");
                    ui.invoke_end_input();press(&ui,"n",true,false);
                }
                108 if editing=>{
                    ui.set_recipient("reader@example.invalid".into());ui.invoke_load_editor("Save with Ctrl+S".into(),"".into());
                    app.action("typed");press(&ui,"s",true,false);
                }
                109 if closed&&ui.get_draft_count()==1=>{
                    app.action("compose");
                }
                110 if editing=>{
                    assert_eq!(ui.get_prose(),"Save with Ctrl+S");
                    app.action("discard");app.action("confirm");
                }
                111 if closed&&ui.get_draft_count()==0=>{
                    app.action("dismiss");app.action("compose");
                }
                112 if editing=>{
                    ui.set_recipient("team@example.invalid".into());ui.set_subject("Keep the draft".into());
                    ui.invoke_load_editor("Account editing test".into(),"".into());app.action("typed");
                    app.action("choose-from");assert_eq!(ui.get_overlay(),"from");
                    press(&ui,slint::platform::Key::Return,true,false);
                    assert!(!ui.get_sending());
                    app.action("edit-sender");
                }
                113 if panel=="settings"=>{
                    ui.set_alias_value("Studio team".into());app.action("alias-save");app.action("cancel");
                }
                114 if editing=>{
                    assert!(ui.get_sender().starts_with("Studio team"));assert_eq!(ui.get_prose(),"Account editing test");
                    app.action("discard");app.action("confirm");
                }
                115 if closed&&ui.get_draft_count()==0=>{
                    app.action("dismiss");ui.invoke_reset_list();ui.invoke_begin_search();
                    hover(&ui,width - 1.,height - 2.);
                    press(&ui,slint::platform::Key::Tab,false,false);
                }
                116=>{
                    shot("tab-pin");press(&ui,slint::platform::Key::Return,false,false);
                }
                117 if rows.row_data(0).is_some_and(|v|v.pinned)=>{
                    assert_eq!(ui.get_position(),0);let idx=rows.row_data(0).unwrap().idx;
                    app.action(&format!("pin:{idx}"));ui.invoke_end_input();
                }
                118 if closed&&rows.row_data(0).is_some_and(|v|!v.pinned)=>{
                    assert!(ui.get_folder_favorite());
                    app.action("open:1");
                }
                119 if rendered=>{
                    app.action("unselect");app.action("layout-set:full");
                    let inbox=chosen("Inbox");app.action(&loc("go",inbox));
                }
                120 if closed&&rows.row_count()==9&&ui.get_has_more()=>{
                    assert!(!ui.get_split());for _ in 0..9{app.action("next");}
                    assert_eq!(ui.get_focus_index(),rows.row_data(8).unwrap().idx);
                    app.action("refresh");app.action("next");
                }
                121 if closed&&rows.row_count()==13=>{
                    assert_eq!(ui.get_position(),0);
                    assert_eq!(ui.get_focus_index(),rows.row_data(9).unwrap().idx);
                    app.action("enter");
                }
                122 if rendered&&ui.get_position()==10=>{
                    app.action("unselect");app.action("compose");
                }
                123 if editing=>{
                    press(&ui,"t",false,false);press(&ui,slint::platform::Key::Return,false,false);
                    press(&ui,"s",false,false);press(&ui,slint::platform::Key::Return,false,false);press(&ui,"a",false,false);
                    assert_eq!(ui.get_recipient(),"t");assert_eq!(ui.get_subject(),"s");assert_eq!(ui.get_prose(),"a");
                    app.action("discard");app.action("confirm");
                }
                124 if closed&&ui.get_draft_count()==0=>{
                    fs::write(out.join("pause-vpn"),"fixture disconnected").unwrap();
                    app.action("dismiss");app.action("open:1");
                }
                125 if rendered&&ui.get_image_alert()=="Images paused"=>{
                    assert_eq!(ui.get_image_route(),"vpn");
                    assert_eq!(ui.get_image_sender(),"person0@example.invalid");
                    assert!(!ui.get_tunnel());shot("images-paused");tap(&ui,images,tool_y);
                }
                126 if panel=="image-menu"=>{
                    shot("image-options");app.action("load-images");
                }
                127 if rendered&&ui.get_image_route()=="once"&&!ui.get_images_missing()=>{
                    assert!(!ui.get_tunnel());assert!(ui.get_image_alert().is_empty());
                    shot("images-once");app.action("original");
                }
                128 if rendered&&ui.get_raw_paper()&&ui.get_image_route()=="once"=>{
                    app.action("open:9");
                }
                129 if rendered&&ui.get_image_alert()=="Images paused"&&ui.get_position()==10=>{
                    assert_eq!(ui.get_image_sender(),"person0@example.invalid");
                    assert_eq!(ui.get_image_route(),"vpn");
                    app.action("more-actions");app.action("privacy");
                }
                130 if panel=="privacy"=>{
                    app.action("allow-images");
                }
                131 if closed&&rendered&&ui.get_image_route()=="sender"&&!ui.get_images_missing()=>{
                    assert!(!ui.get_tunnel());app.action("open:1");
                }
                132 if rendered&&ui.get_position()==2&&ui.get_image_route()=="sender"&&!ui.get_images_missing()=>{
                    app.action("privacy");
                }
                133 if panel=="privacy"=>{
                    shot("images-allowed");app.action("images");
                }
                134 if panel=="images"&&ui.get_image_senders().row_count()==1=>{
                    shot("images-settings");app.action("remove-image-sender:0");
                }
                135 if panel=="images"&&ui.get_image_senders().row_count()==0=>{
                    shot("images-empty");
                }
                136 if panel=="images"&&ui.get_image_senders().row_count()==0&&ui.get_image_alert()=="Images paused"=>{
                    assert_eq!(ui.get_image_route(),"vpn");app.action("cancel");app.action("layout-set:side");
                }
                137 if rendered&&ui.get_image_alert()=="Images paused"=>{
                    shot("images-split");app.action("dark");
                }
                138 if rendered&&ui.get_image_alert()=="Images paused"=>{
                    shot("images-dark");fs::remove_file(out.join("pause-vpn")).unwrap();app.action("retry-images");
                }
                139 if rendered&&ui.get_image_route()=="vpn"&&!ui.get_images_missing()&&ui.get_tunnel()=>{
                    assert!(ui.get_image_alert().is_empty());
                    let idx=rows.iter().find(|row|row.subject=="Studio brief 7").unwrap().idx;
                    app.action(&format!("open:{idx}"));
                }
                140 if rendered&&ui.get_files().row_count()==1&&ui.get_links().row_count()>0=>{
                    assert!(ui.get_caution()&&ui.get_reply_warning().contains("outside.invalid"));
                    assert!(ui.get_files().row_data(0).unwrap().warning.contains("Double extension"));
                    assert!(ui.get_link_hints().row_data(0).unwrap().contains("outside.invalid"));
                    assert!(!ui.get_images_missing());
                    shot("message-warning");app.action("link:0");
                }
                141 if panel=="link"=>{
                    assert!(ui.get_link_warning().contains("different domain"));
                    assert_eq!(ui.get_link_host(),"outside.invalid");
                    shot("link-warning");app.action("cancel");app.action("privacy");
                }
                142 if panel=="privacy"=>{
                    assert!(ui.get_privacy_summary().contains("1 attachment to check"));
                    shot("privacy-warning");app.action("cancel");app.action("open:1");
                }
                143 if rendered&&!ui.get_caution()&&ui.get_position()==2&&!ui.get_images_pending()=>{
                    assert!(ui.get_reply_warning().is_empty()&&ui.get_link_warning().is_empty());
                    app.action("layout-set:full");
                }
                144 if rendered&&!ui.get_split()&&!ui.get_images_pending()&&!ui.get_images_missing()=>{
                    assert_eq!(ui.get_image_route(),"vpn");assert!(ui.get_can_load_direct());
                    shot("images-vpn");app.action("image-menu");app.action("load-images");
                }
                145 if rendered&&ui.get_image_route()=="once"&&!ui.get_images_pending()=>{
                    assert!(ui.get_tunnel());shot("images-direct");app.action("image-menu");app.action("allow-images");
                }
                146 if rendered&&ui.get_image_route()=="sender"&&!ui.get_images_pending()=>{
                    shot("images-remembered");app.action("image-menu");app.action("forget-images");
                }
                147 if rendered&&ui.get_image_route()=="vpn"&&!ui.get_images_pending()=>{
                    assert!(!ui.get_images_missing());app.action("images");
                }
                148 if panel=="images"&&ui.get_image_senders().row_count()==0=>{
                    fs::write(out.join("passed"),"149 mailbox UI checkpoints, simulated Graph only").unwrap();
                    let _=slint::quit_event_loop();
                }
                149 if panel=="search-options"=>{
                    ui.set_search_since("2026-02-30".into());app.action("apply-search");assert!(!ui.get_error().is_empty());
                    ui.set_search_since("".into());ui.set_search_sender("person1@example.invalid".into());app.action("search-scope:2");app.action("search-files");app.action("apply-search");
                    app.action("search-options");
                    shot("options");app.action("cancel");
                }
                150 if closed&&ui.get_search_active()&&rows.row_count()==2=>{
                    assert!(rows.iter().all(|m|m.attached&&!m.folder_title.is_empty()));
                    assert!(rows.iter().any(|m|m.archived));shot("cross-folder");
                    app.action("search-accounts");
                }
                151 if panel=="search-accounts"&&ui.get_search_results().iter().all(|r|r.description!="…")=>{
                    assert_eq!(ui.get_search_results().row_count(),2);
                    shot("search-accounts");app.action("search-tab:1");
                }
                152 if closed&&ui.get_user()=="Studio"&&rows.row_count()==2=>{
                    assert!(rows.iter().all(|m|m.sender.starts_with("Studio")));
                    let m=rows.iter().find(|m|m.archived).unwrap();
                    app.action(&format!("open:{}",m.idx));
                }
                153 if rendered&&ui.get_mail().archived=>{
                    assert!(ui.get_mail().folder_title!="");
                    app.action("move-to");
                    assert!(ui.get_destinations().iter().all(|f|f.title!="Archive"));
                    app.action("cancel");app.action("archive");
                }
                154 if closed&&ui.get_can_undo()=>{
                    assert!(ui.get_notice().contains("Inbox"));
                    ui.invoke_begin_search();press(&ui,"x",false,false);press(&ui,"z",true,false);
                    assert!(ui.get_query().is_empty() && ui.get_can_undo());
                    ui.invoke_end_input();press(&ui,"z",true,false);
                }
                155 if closed&&ui.get_notice().contains("undone")=>{
                    assert!(rows.iter().any(|m|m.archived));
                    app.action("more");
                }
                156 if closed&&rows.row_count()==3=>{
                    app.action("clear-search");
                }
                157 if closed&&!ui.get_search_active()&&!ui.get_search_files()&&ui.get_applied_scope()==0=>{
                    app.action("compose");
                }
                158 if editing=>{
                    ui.set_recipient("friend@example.invalid".into());ui.set_subject("Field notes".into());
                    ui.invoke_load_editor("An attachment for your review.".into(),"".into());app.action("typed");
                    let file=out.join("Field notes.pdf");
                    fs::write(&file,vec![b'a';5_000_001]).unwrap();
                    app.attach_large_fixture(file.to_string_lossy().into_owned());
                }
                159 if editing&&ui.get_large_attachments()&&ui.get_saved_draft()=>{
                    shot("large-local");app.action("send");
                }
                160 if ui.get_can_stop_upload()&&ui.get_upload_fraction()>0.5=>{
                    assert!(ui.get_upload_fraction()<1.);shot("large-progress");
                    app.action("stop-upload");
                }
                161 if editing&&ui.get_error().contains("stopped")=>{
                    assert!(ui.get_large_attachments()&&ui.get_uploads().row_count()==1);
                    shot("large-cancelled");app.action("save");
                }
                162 if closed&&ui.get_draft_count()==1=>{
                    app.action("compose");
                }
                163 if editing&&ui.get_large_attachments()=>{
                    assert_eq!(ui.get_uploads().row_count(),1);
                    app.action("discard");app.action("confirm");
                }
                164 if closed&&ui.get_draft_count()==0=>{
                    app.action("settings");app.action("tab:device-sync");
                }
                165 if panel=="device-sync"=>{
                    assert!(!ui.get_sync_enabled());shot("sync-off");app.action("toggle-sync");
                }
                166 if ui.get_sync_enabled()&&!ui.get_sync_working()&&ui.get_sync_feedback().contains("Last synced")=>{
                    assert!(ui.get_sync_appearance());shot("sync-on");app.action("prev-account");
                }
                167 if panel=="device-sync"&&ui.get_manage_index()==0=>{
                    assert!(!ui.get_sync_enabled());
                    app.action("toggle-sync");
                }
                168 if ui.get_sync_enabled()&&!ui.get_sync_working()&&ui.get_sync_feedback().contains("Last synced")=>{
                    assert!(!ui.get_sync_appearance());app.action("toggle-sync-appearance");
                }
                169 if ui.get_sync_appearance()&&!ui.get_sync_working()=>{
                    app.action("next-account");assert!(!ui.get_sync_appearance());
                    app.action("toggle-sync");assert!(!ui.get_sync_enabled());app.action("cancel");
                    fs::write(out.join("passed"),"Search, account isolation, keyboard undo, large attachments and preference sync passed, simulated Graph only").unwrap();
                    let _=slint::quit_event_loop();
                }
                170 if rendered && !ui.get_images_pending() && ui.get_files().row_count()==4 => {
                    assert!(!ui.get_files_expanded() && !ui.get_file_warning());
                    assert!(ui.get_file_summary().starts_with("4 attachments"));
                    assert!(ui.get_mail().can_report);
                    shot("compact");
                    if ui.get_split() && width==1080. {
                        // Hover an interior row while another message stays selected.
                        hover(&ui,336.,219.);
                        step.set(189);return;
                    }
                    tap(&ui,g.left+60.,file_row());
                }
                189 if rendered => {
                    shot("list-hover");
                    tap(&ui,g.left+60.,file_row());
                    step.set(171);return;
                }
                171 if ui.get_files_expanded() => {
                    let files_end=g.files_y+metrics.get_tool()+ui.get_files().row_count() as f32*34.;
                    assert!(files_end<=ui.get_message_top() as f32-g.padding);
                    shot("files");tap(&ui,images,tool_y);
                }
                172 if panel=="image-menu" => {
                    assert_eq!(ui.get_image_route(),"vpn");
                    shot("images");
                    // Two choices followed by the privacy row in this fixture.
                    tap(&ui,images-160.,g.menu_bottom-101.);
                }
                173 if closed && rendered && ui.get_image_route()=="once" && !ui.get_images_pending() => {
                    assert!(ui.get_files_expanded());
                    shot("direct");tap(&ui,g.left+60.,file_row());
                }
                174 if !ui.get_files_expanded() => {
                    tap(&ui,g.left+60.,file_row());
                    assert!(ui.get_files_expanded());
                    app.action("quick");step.set(185);return;
                }
                175 if rendered && ui.get_files().row_count()==1 && closed => {
                    assert!(!ui.get_files_expanded() && ui.get_file_summary().starts_with("1 attachment "));
                    file_row();shot("single");
                    tap(&ui,tools+span*2.5,tool_y);
                }
                176 if closed && ui.get_can_undo() && rows.row_count()==7 => {
                    assert!(ui.get_notice().contains("Reported as junk"));
                    if ui.get_split(){assert_eq!(ui.get_mail().idx,1);}
                    shot("reported");press(&ui,"z",true,false);
                }
                177 if closed && rows.row_count()==8 && ui.get_notice().contains("Report corrected") => {
                    app.action("dismiss");app.action("unselect");app.action("dark");app.action("open:4");
                }
                178 if closed && rendered && !ui.get_images_pending() && ui.get_files().row_count()==4 => {
                    assert!(!ui.get_files_expanded());
                    shot("alternate-theme");
                    tap(&ui,g.back_x,g.sender_y);
                    step.set(232);return;
                }
                232 if closed => {
                    assert_eq!(ui.get_position(),0,"Back arrow must clear the open message");
                    assert!(ui.get_showing_list());
                    app.action(&loc("go",chosen("Junk Email")));
                    step.set(179);return;
                }
                179 if closed && ui.get_folder_role()=="junkemail" && rows.row_count()>0 => {
                    app.action("open:0");
                }
                180 if closed && rendered && !ui.get_images_pending() => {
                    assert!(ui.get_mail().junk && ui.get_mail().can_report);
                    shot("junk");tap(&ui,tools+span*2.5,tool_y);
                }
                181 if closed && ui.get_can_undo() && ui.get_notice().contains("Reported as not junk") => {
                    press(&ui,"z",true,false);
                }
                182 if closed && rows.row_count()==2 && ui.get_notice().contains("Report corrected") => {
                    let second=rows.row_data(1).unwrap();
                    assert_eq!(second.sender,"Maya Chen");
                    assert_eq!(second.idx,1);
                    app.action("dismiss");app.action("unselect");app.action(&format!("open:{}",second.idx));
                    step.set(230);return;
                }
                // The fixture applies the second Junk message's report but drops
                // the reply. The list must reconcile without a manual refresh.
                230 if closed && rendered && ui.get_mail().idx==1 => {
                    assert_eq!(ui.get_mail().sender,"Maya Chen");
                    assert!(ui.get_mail().junk && ui.get_mail().can_report);
                    app.action("report-junk");
                }
                231 if closed && rows.row_count()==1 => {
                    assert!(!ui.get_can_undo());
                    assert!(ui.get_notice().contains("didn’t confirm the report"));
                    assert_eq!(rows.row_data(0).unwrap().sender,"Field Notes");
                    app.action("dismiss");app.action("unselect");app.action(&loc("go",chosen("Sent Items")));
                    step.set(183);return;
                }
                183 if closed && ui.get_folder_role()=="sentitems" && rows.row_count()>0 => {
                    app.action("open:0");
                }
                184 if closed && rendered => {
                    assert!(!ui.get_mail().can_report);
                    app.action("report-junk");assert!(!ui.get_changing());
                    fs::write(out.join("passed"),"Reader, attachment disclosure, image menu, junk reports, keyboard corrections and automatic refresh after a lost reply passed using synthetic mail").unwrap();
                    let _=slint::quit_event_loop();
                }
                185 if ui.get_quick() && closed => {
                    ui.invoke_load_editor("Keep writing".into(),"".into());app.action("typed");
                    tap(&ui,images,tool_y);
                }
                186 if panel=="image-menu" && ui.get_quick() => {
                    press(&ui,slint::platform::Key::Escape,false,false);
                }
                187 if closed => {
                    assert!(ui.get_quick() && ui.get_prose()=="Keep writing");
                    app.action("discard");app.action("confirm");
                }
                188 if !ui.get_quick() && closed => {
                    app.action("open:1");step.set(175);return;
                }
                190 if closed && rendered => {
                    shot("ready");
                    let subject_y=g.subject_y+16.;
                    drag(&ui,paper+2.,subject_y,paper+165.,subject_y);
                    assert!(ui.get_header_selected()&&!ui.get_has_body_selection());
                    shot("subject");
                    press(&ui,"a",true,false);
                    assert!(ui.get_header_selected()&&!ui.get_has_body_selection());
                    press(&ui,slint::platform::Key::Escape,false,false);
                    assert!(!ui.get_header_selected() && ui.get_position()==1);
                    let top=ui.get_message_top() as f32;
                    drag(&ui,paper+1.,top+8.,paper+208.,top+8.);
                    assert!(ui.get_has_body_selection()&&ui.get_highlights().row_count()==1);
                    press(&ui,"c",true,false);
                    assert!(clipboard.borrow().starts_with("FIELD NOTES"),"Unexpected selection {:?}",clipboard.borrow());
                    *clipboard.borrow_mut()=Default::default();
                    fs::write(out.join("menu"),"copy").unwrap();
                    context_menu(&ui,paper+29.,top+8.);
                }
                191 if rendered => {
                    assert!(ui.get_has_body_selection());
                    assert!(clipboard.borrow().starts_with("FIELD NOTES")&&!clipboard.borrow().contains("valley"),"Context copy failed {:?}",clipboard.borrow());
                    fs::write(out.join("menu"),"all").unwrap();
                    context_menu(&ui,paper+29.,ui.get_message_top() as f32+8.);
                }
                192 if rendered => {
                    assert!(clipboard.borrow().contains("Read the field notes"));
                    assert!(ui.get_has_body_selection() && ui.get_highlights().row_count()==1);
                    fs::write(out.join("menu"),"done").unwrap();
                }
                193 if closed && rendered => {
                    assert!(!ui.get_header_selected());
                    press(&ui,"a",true,false);
                    press(&ui,"c",true,false);
                    let selected=clipboard.borrow().clone();
                    assert!(selected.contains("A quiet evening in the valley"));
                    assert!(selected.contains("the mountains. We spent the evening following the river"));
                    assert!(selected.contains("Read the field notes")&&!selected.contains("not visible"));
                    shot("all");
                    press(&ui,slint::platform::Key::Escape,false,false);
                    assert!(!ui.get_has_body_selection() && ui.get_position()==1);
                    let top=ui.get_message_top() as f32;
                    tap(&ui,paper+11.,top+8.);
                    tap(&ui,paper+11.,top+8.);
                    press(&ui,"c",true,false);
                    assert_eq!(clipboard.borrow().as_str(),"FIELD");
                    let l=ui.get_links().iter().min_by(|a,b|a.h.total_cmp(&b.h)).unwrap();
                    let y=ui.get_message_top() as f32+l.top+l.h/2.;
                    drag(&ui,paper+l.left+1.,y,paper+l.left+l.w-1.,y);
                    press(&ui,"c",true,false);
                }
                194 if rendered => {
                    assert!(panel.is_empty(),"Dragging a link opened a panel");
                    assert_eq!(clipboard.borrow().as_str(),"Read the field notes");
                    shot("link-selection");
                    let l=ui.get_links().iter().min_by(|a,b|a.h.total_cmp(&b.h)).unwrap();
                    tap(&ui,paper+l.left+l.w/2.,ui.get_message_top() as f32+l.top+l.h/2.);
                }
                195 if panel=="link" => {
                    assert_eq!(ui.get_link_host(),"example.invalid");
                    shot("preview");app.action("cancel");
                }
                196 if closed && rendered => {
                    drag(&ui,g.details_x-100.,g.sender_y,g.details_x-36.,g.sender_y);
                    assert!(ui.get_header_selected()&&!ui.get_has_body_selection());
                    shot("sender");
                    tap(&ui,g.details_x,g.sender_y);
                }
                197 if panel=="details" => {
                    shot("details");app.action("cancel");app.action("open:1");
                }
                198 if rendered && closed && ui.get_files().row_count()==1 => {
                    assert!(!ui.get_has_body_selection()&&!ui.get_header_selected());
                    file_row();
                }
                199 if rendered && closed => {
                    // A single safe file is selectable just below the subject.
                    let y=file_row();
                    drag(&ui,g.left+32.,y,g.left+89.,y);
                    shot("filename");
                    ui.invoke_reset_reader();
                    let top=ui.get_message_top() as f32;
                    drag(&ui,paper+1.,top+8.,paper+250.,top+8.);
                    assert!(ui.get_has_body_selection());
                    press(&ui,"c",true,false);
                    assert!(!clipboard.borrow().is_empty()&&!clipboard.borrow().contains("field notes"));
                    shot("plain");
                    app.action("settings");
                }
                200 if panel=="settings" => {
                    shot("settings");
                }
                201..=228 if panel=="settings" => {
                    // Compare pixels after hover starts, and again once the
                    // tooltip delay has elapsed. A hover tint alone must fail.
                    let w=(width-38.).min(810.);
                    let left=(width-w)/2.;
                    let right=left+w;
                    let top=ui.invoke_dialog_top(w,(height-32.).min(644.));
                    let (name,x,y)=[
                        ("save-hint",right-58.,top+166.),
                        ("toggle-hint",right-47.,top+378.),
                        ("menu-hint",left+65.,top+108.),
                        ("close-hint",right-34.,top+35.),
                    ][(i-201)/7];
                    match (i-201)%7 {
                        0=>hover(&ui,x,y),
                        1=>*hint_before.borrow_mut()=ui.window().take_snapshot().unwrap().as_bytes().to_vec(),
                        6=>{
                            let frame=ui.window().take_snapshot().unwrap();
                            let before=hint_before.borrow();
                            let changed=frame.as_bytes().chunks_exact(4).zip(before.chunks_exact(4)).filter(|(a,b)|a!=b).count();
                            shot(name);
                            assert!(changed>180,"Missing {name}, only {changed} changed pixels");
                        }
                        _=>{}
                    }
                }
                229 if panel=="settings"=>{
                    fs::write(out.join("passed"),"Tooltips, subject, sender, formatted and plain mail selections, Ctrl+A/C, context menu, Esc, link preview and details passed with fixture mail").unwrap();
                    let _=slint::quit_event_loop();
                }
                // Hold the report, body and picture downloads independently.
                // The reader must appear between the last two stages.
                360 if rendered && (ui.get_split() || width<1080.) => {
                    assert_eq!(ui.get_mail().sender,"Field Notes");
                    report_and_continue(app);
                    assert_eq!(ui.get_rows().row_count(),7);
                    assert!(!ui.get_changing() && !ui.get_can_undo());
                    assert_eq!(ui.get_mail().sender,"Maya Chen");
                    assert!(ui.get_reader_loading() && ui.get_waiting() && !ui.get_ready());
                    assert_eq!(ui.get_document_height(),0);
                    assert_eq!(ui.get_links().row_count(),0);
                    assert_eq!(ui.get_files().row_count(),0);
                    assert_eq!(ui.get_image_route(),"vpn");
                }
                361 if out.join("A-0").exists() && out.join("read").exists() => {
                    assert!(ui.get_change_status().contains("Reporting"));
                    assert!(ui.get_reader_loading() && !ui.get_ready() && !ui.get_images_pending());
                    let Some(since)=loading_since.get() else {
                        shot("loading");
                        loading_since.set(Some(std::time::Instant::now()));
                        return;
                    };
                    if since.elapsed().as_millis()<350{return;}
                    shot("loading-later");
                    fs::write(out.join("hold-pictures"),"").unwrap();
                    app.action("next");
                    assert_eq!(ui.get_mail().sender,"Stride Weekly");
                    assert!(ui.get_reader_loading());
                }
                362 if rendered && ui.get_mail().sender=="Stride Weekly" && out.join("pictures").exists() => {
                    assert!(!ui.get_reader_loading());
                    if !out.join("pictures.release").exists(){
                        assert!(ui.get_images_pending());
                        shot("loading-images");
                        fs::write(out.join("pictures.release"),"").unwrap();
                        return;
                    }
                    if ui.get_images_pending(){return;}
                    assert!(!ui.get_images_missing());
                    shot("images-ready");
                    assert!(!ui.get_can_undo());
                    fs::write(out.join("read.release"),"").unwrap();
                    let old=ui.get_mail().starred;
                    app.action("star");assert_ne!(ui.get_mail().starred,old);
                    app.action("star");assert_eq!(ui.get_mail().starred,old);
                    app.action("next");
                }
                363 if rendered && ui.get_mail().sender=="Noah Martin" => {
                    assert!(!ui.get_reader_loading() && !ui.get_images_pending());
                    report_and_continue(app);
                    assert_eq!(ui.get_rows().row_count(),6);
                    assert_eq!(ui.get_mail().sender,"Studio North");
                    assert!(!ui.get_can_undo() && !ui.get_changing());
                }
                364 if rendered && ui.get_mail().sender=="Studio North" => {
                    shot("reading");
                    fs::write(out.join("A-0.release"),"").unwrap();
                }
                365 if closed && ui.get_change_status().is_empty() && rows.row_count()==7 => {
                    assert!(ui.get_notice().contains("denied access"));
                    assert!(rows.iter().any(|row|row.sender=="Noah Martin"));
                    assert!(!rows.iter().any(|row|row.sender=="Field Notes"));
                    assert!(rows.iter().any(|row|row.sender=="Stride Weekly" && row.starred));
                    assert_eq!(ui.get_mail().sender,"Studio North");
                    assert!(out.join("folders-1").exists() && !out.join("folders-2").exists());
                    app.action("dismiss");app.action("next");
                }
                366 if rendered && ui.get_mail().sender=="Harbor Rail" => {
                    report_and_continue(app);
                    assert_eq!(ui.get_mail().sender,"Elena Brooks");
                    app.action("account:1");
                }
                367 if closed && ui.get_email()=="studio@example.invalid" && out.join("A-5").exists() => {
                    assert!(rows.iter().all(|m|m.sender.starts_with("Studio ")));
                    assert!(ui.get_change_status().is_empty());
                    app.action("open:0");
                    fs::write(out.join("A-5.release"),"").unwrap();
                }
                368 if rendered && out.join("posted-A-5").exists() => {
                    assert_eq!(ui.get_mail().sender,"Studio 1");
                    assert!(!ui.get_can_undo());
                    app.action("account:0");
                }
                369 if closed && ui.get_email()=="alex@example.invalid" && rows.row_count()==6 && ui.get_change_status().is_empty() => {
                    assert!(!rows.iter().any(|row|row.sender=="Harbor Rail" || row.sender=="Field Notes"));
                    assert!(!out.join("folders-2").exists());
                    fs::write(out.join("reject-read"),"").unwrap();
                    let row=rows.iter().find(|m|m.sender=="Maya Chen").unwrap();
                    app.action(&format!("open:{}",row.idx));
                    assert!(ui.get_reader_loading());
                }
                370 if ui.get_failed() => {
                    assert!(!ui.get_reader_loading() && !ui.get_ready());
                    shot("failed-read");
                    fs::remove_file(out.join("reject-read")).unwrap();
                    app.action("dismiss");
                    app.action("retry");
                    assert!(ui.get_reader_loading());
                }
                371 if rendered && ui.get_mail().sender=="Maya Chen" => {
                    assert!(!ui.get_reader_loading() && !ui.get_images_pending());
                    shot("retried");
                    fs::write(out.join("passed"),"Loading transition, reveal before pictures, retry, canceled slow read, queued toggles, rejection rollback, account navigation and no extra folder scans passed").unwrap();
                    let _=slint::quit_event_loop();
                }
                380..=499 => {if !pane_checks::run(i,app,&out,rendered){return;}}
                260..=282 => {if !toolbar::run(i,app,&out,width,height,tools){return;}}
                300..=345 => {if !multi::run(i,app,&out,rail,paper,&hint_before){return;}}
                240..=255 => {if !formatting::run(i,app,&out,width,height){return;}}
                _=>return,
            }
            eprintln!("Step {i} ok, elapsed {} ms",clock.elapsed().as_millis());
            step.set(i+1);
        });
    });
    timer
}
