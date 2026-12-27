use super::*;
use serde_json::{Value, json};

// A local PNG supplies pixels independently of the network and the host DPI.
const PNG: &str =
    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";

fn draw(renderer: &mut Renderer, width: i32, root: Value, loaded: bool) -> Output {
    renderer.clear();
    let scene = json!({"root":root,"images":[loaded.then_some(PNG)]});
    renderer
        .draw(&Job {
            strip: Strip::around(0, 600),
            scale: 1.0,
            layout_id: 1,
            generation: 1,
            width,
            body: scene.to_string().into(),
        })
        .expect("headless mail render")
}

fn link(page: &Output, id: i32) -> Area {
    *page
        .links
        .iter()
        .find(|a| a.id == id)
        .expect("visible link")
}

fn linked(id: i32, child: Value) -> Value {
    json!({"t":"a","link":id,"c":[child]})
}

fn photo(id: i32, size: &str) -> Value {
    linked(
        id,
        json!({"t":"img","ref":0,"s":{"width":size,"height":size,"border-top-left-radius":"50%"}}),
    )
}

fn profiles(renderer: &mut Renderer) {
    let row = json!({"t":"tr","c":[
        {"t":"td","c":[photo(1,"90px")]},
        {"t":"td","s":{"width":"100%","padding-left":"12px"},"c":[linked(2,json!("Profile"))]}
    ]});
    for count in [1, 3] {
        let table = json!({"t":"table","a":{"width":"394"},"c":[{"t":"tbody","c":vec![row.clone();count]}]});
        let blank = draw(renderer, 559, table.clone(), false);
        let page = draw(renderer, 559, table, true);
        assert_eq!(page.size.logical_height, 90 * count as i32);
        assert_eq!(blank.size.logical_height, page.size.logical_height);
        assert_eq!(blank.size.drawn, 0);
        assert_eq!(page.size.drawn, count as i32);
        assert_eq!(link(&page, 1).w, 90.);
        assert_eq!(link(&page, 1).h, 90.);
        assert_eq!(link(&page, 2).x, 102.);
        assert_eq!(link(&blank, 2).x, 102.);
    }

    let gutter = json!({"t":"td","s":{"width":"16px","display":"block"},"c":["\u{a0}"]});
    let content = json!({"t":"table","a":{"width":"100%"},"c":[{"t":"tr","c":[
        {"t":"td","a":{"width":"394"},"c":[photo(1,"90px")]}
    ]}]});
    let mail = json!({"t":"table","a":{"align":"center"},"c":[{"t":"tr","c":[
        gutter, {"t":"td","c":[content]}, gutter
    ]}]});
    let page = draw(renderer, 600, mail, true);
    assert_eq!(link(&page, 1).x, 103.);
    assert_eq!(page.size.logical_height, 90);
}

fn spanning_cells(renderer: &mut Renderer) {
    let table = json!({"t":"table","c":[{"t":"tbody","c":[
        {"t":"tr","c":[{"t":"td"},{"t":"td","a":{"rowspan":"2"},"c":[photo(1,"44px")]}]},
        {"t":"tr","c":[{"t":"td","a":{"valign":"top","width":"44","height":"44","colspan":"2"},
            "c":[linked(2,json!({"t":"img","ref":0,"s":{"width":"8px","height":"8px","float":"right"}}))]}]}
    ]}]});
    let page = draw(renderer, 559, table, true);
    assert_eq!(page.size.logical_height, 44);
    assert_eq!(link(&page, 1).w, 44.);
    assert_eq!((link(&page, 2).x, link(&page, 2).y), (36., 0.));

    let side = json!({"t":"table","s":{"width":"200px"},"c":[{"t":"tbody","c":[
        {"t":"tr","c":[{"t":"td","a":{"rowspan":"2","width":"80"},"c":[photo(1,"80px")]},
            {"t":"td","c":[photo(2,"40px")]}]},
        {"t":"tr","c":[{"t":"td","c":[photo(3,"40px")]}]}
    ]}]});
    let page = draw(renderer, 559, side, true);
    assert_eq!(page.size.logical_height, 80);
    assert_eq!(link(&page, 2).x, 80.);
    assert_eq!((link(&page, 3).x, link(&page, 3).y), (80., 40.));
}

fn cell_alignment(renderer: &mut Renderer) {
    let cell = json!({"t":"table","a":{"width":"394","align":"center"},"c":[
        {"t":"tr","c":[{"t":"td","s":{
            "min-width":"370px","padding-left":"16px","padding-right":"16px",
            "margin-right":"2px","display":"block","height":"32px","vertical-align":"middle"
        },"c":[photo(1,"24px")]}]}
    ]});
    // The 402px button plus its right margin needs a 404px centered table.
    // A 24px image in a 32px cell must have 4px of space on each side.
    let page = draw(renderer, 600, cell, true);
    let icon = link(&page, 1);
    assert_eq!((icon.x, icon.y, icon.w, icon.h), (114., 4., 24., 24.));

    let stack = json!({"t":"table","a":{"width":"100%"},"c":[{"t":"tr","c":[
        {"t":"td","s":{"display":"block","width":"100%"},"c":[photo(2,"40px")]},
        {"t":"td","s":{"display":"block","width":"100%"},"c":[photo(3,"40px")]}
    ]}]});
    let page = draw(renderer, 402, stack, true);
    assert!(link(&page, 3).y >= link(&page, 2).y + 40.);
}

fn delivery_dividers(renderer: &mut Renderer) {
    let divider = json!({"t":"table","a":{"height":"100%"},"s":{"display":"inline-table","width":"100%","max-width":"600px"},
        "c":[{"t":"tr","c":[{"t":"td","s":{"height":"0px","border-top-style":"solid","border-top-width":"1px"}}]}]});
    let mut body = vec![divider; 6];
    body.push(photo(1, "24px"));
    let mail = json!({"t":"body","c":body});
    for width in [320, 402, 559, 600, 700] {
        let page = draw(renderer, width, mail.clone(), true);
        assert_eq!(page.size.logical_height, 30);
        assert_eq!(link(&page, 1).y, 6.);
    }
    let fixed = json!({"t":"div","s":{"height":"80px"},"c":[
        {"t":"div","s":{"height":"50%"}},photo(1,"24px")
    ]});
    assert_eq!(link(&draw(renderer, 559, fixed, true), 1).y, 40.);
}

// Qt owns one application per process. Run all cases on its creating thread.
#[test]
fn headless_mail_layout() {
    let assets = CString::new(concat!(env!("CARGO_MANIFEST_DIR"), "/../assets")).unwrap();
    let _qt = Application::create(&assets, false).unwrap();
    let mut renderer = Renderer::new(assets, false);
    profiles(&mut renderer);
    spanning_cells(&mut renderer);
    cell_alignment(&mut renderer);
    delivery_dividers(&mut renderer);
}
