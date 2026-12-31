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

fn pending_icon(renderer: &mut Renderer) {
    // Many newsletter mastheads specify only the height of the logo.
    let table = json!({"t":"table","a":{"width":"100%"},"c":[
        {"t":"tr","c":[
            {"t":"td","c":[{"t":"img","ref":0,"a":{"height":"26"}}]},
            {"t":"td","c":["Week in review"]}
        ]},
        {"t":"tr","c":[{"t":"td","a":{"colspan":"2"},"c":[linked(1,json!("Weekly activity"))]}]}
    ]});
    let before = draw(renderer, 600, table.clone(), false);
    let after = draw(renderer, 600, table, true);
    assert_eq!((before.size.drawn, after.size.drawn), (0, 1));
    assert_eq!(link(&before, 1).y, link(&after, 1).y);
    assert_eq!(before.size.logical_height, after.size.logical_height);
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

fn reports(renderer: &mut Renderer) {
    // Seven days should stay in order, including the last day in a split view.
    let days: Vec<_> = (0..7)
        .map(|i| json!({"t":"td","c":[photo(i,"76px")]}))
        .collect();
    let report = json!({"t":"table","a":{"width":"738","align":"center"},
        "c":[{"t":"tbody","c":[{"t":"tr","c":days}]}]});
    for width in [340, 420, 740, 940] {
        let page = draw(renderer, width, report.clone(), true);
        assert_eq!(page.size.logical_width, width);
        assert_eq!(page.size.drawn, 7);
        let mut end = 0.;
        for i in 0..7 {
            let a = link(&page, i);
            assert!(a.x + 0.1 >= end && a.w > 25.);
            end = a.x + a.w;
        }
        assert!(end <= width as f32 + 0.1);
    }

    // The final row has no third or fourth field. It shares the grid.
    let heading = json!({"t":"tr","c":[
        {"t":"th","a":{"width":"35%"},"c":[photo(1,"10px")]},
        {"t":"th","a":{"width":"20%"},"c":[photo(2,"10px")]},
        {"t":"th","a":{"width":"25%"},"c":[photo(3,"10px")]},
        {"t":"th","a":{"width":"25%"},"c":[photo(4,"10px")]}
    ]});
    let details = json!({"t":"tr","c":[
        {"t":"td","s":{"background-color":"#fc0123"},"c":[photo(5,"10px")]},
        {"t":"td","c":[photo(6,"60px")]},
        {"t":"td","c":[photo(7,"10px")]},
        {"t":"td","c":[photo(8,"10px")]}
    ]});
    let summary = json!({"t":"tr","c":[
        {"t":"td","c":[photo(9,"10px")]},{"t":"td","c":[photo(10,"20px")]}
    ]});
    let table = json!({"t":"table","s":{"width":"100%"},"c":[heading,details,summary]});
    let page = draw(renderer, 420, table, true);
    assert_eq!(link(&page, 2).x, link(&page, 6).x);
    assert_eq!(link(&page, 2).x, link(&page, 10).x);
    assert_eq!(link(&page, 5).y, 35.);
    for y in [11, 68] {
        let pixel = page.pixels.as_slice()[y * 420 + 20];
        assert_eq!((pixel.r, pixel.g, pixel.b), (252, 1, 35));
    }
}

fn inline_layout(renderer: &mut Renderer) {
    let body = json!({"t":"body","c":[
        {"t":"div","s":{"display":"inline-block","width":"25%"},"c":[photo(1,"36px")]},
        {"t":"div","s":{"display":"inline-block","width":"75%"},"c":[photo(2,"36px")]},
        {"t":"div","a":{"align":"center"},"c":[photo(3,"24px")," ",linked(4,json!("Report"))]},
        {"t":"div","a":{"align":"right"},"c":[{"t":"table","a":{"cellpadding":"4"},"c":[
            {"t":"tr","c":[{"t":"td","c":[photo(5,"20px")]}]}
        ]}]},
        {"t":"div","c":[linked(6,json!({"t":"img","ref":0,"s":{"width":"6in","height":"72pt"}}))]}
    ]});
    let page = draw(renderer, 800, body, true);
    assert_eq!(link(&page, 1).y, link(&page, 2).y);
    assert_eq!(link(&page, 2).x, 200.);
    let icon = link(&page, 3);
    let label = link(&page, 4);
    assert!(icon.x + icon.w <= label.x && label.y >= icon.y && label.y < icon.y + icon.h);
    assert_eq!(link(&page, 5).x, 776.);
    assert_eq!((link(&page, 6).w, link(&page, 6).h), (576., 96.));
    let mut quote = linked(7, json!("Readable after multiple replies"));
    for _ in 0..12 {
        quote =
            json!({"t":"blockquote","s":{"margin-left":".8ex","padding-left":"1ex"},"c":[quote]});
    }
    let page = draw(renderer, 260, quote, false);
    let content = link(&page, 7);
    assert!(content.x > 0. && content.x < 55. && content.w > 80.);
    for a in page.links {
        assert!(a.x >= 0. && a.x + a.w <= 260.1);
    }
}

fn long_thread(renderer: &mut Renderer) {
    // More fragments than the UI can hold at once. Only the last section
    // should be hit-testable once the viewport has scrolled there.
    let mut items = vec![];
    for _ in 0..530 {
        items.push(json!({"t":"div","c":[photo(1,"12px")]}));
    }
    items.push(json!({"t":"div","c":[photo(2,"12px")]}));
    let page = json!({"root":{"t":"body","c":items},"images":[PNG]});
    let mut job = Job {
        strip: Strip::around(0, 300),
        scale: 1.,
        layout_id: 530,
        generation: 8,
        width: 420,
        body: page.to_string().into(),
    };
    let first = renderer.draw(&job).unwrap();
    assert!(first.links.iter().all(|l| l.id == 1));
    job.strip = Strip::around(first.size.logical_height - 300, 300);
    let last = renderer.draw(&job).unwrap();
    assert_eq!(link(&last, 2).y, 6360.);
    assert!(last.links.iter().all(|l| l.y + l.h > job.strip.top as f32));
    renderer.clear();
}

fn legacy_rows(renderer: &mut Renderer) {
    let wrapper = json!({"t":"p","s":{"width":"1px","height":"1px"},"c":[
    {"t":"table","a":{"width":"100%"},"c":[
        {"t":"tr","a":{"width":"10"},"s":{"display":"block","padding-left":"20px","margin-top":"30px"},
         "c":[{"t":"td","a":{"width":"20"},"c":[photo(1,"90px")]}]},
        {"t":"tr","c":[{"t":"td","c":[photo(2,"90px")]}]}
    ]}]});
    let page = draw(renderer, 420, wrapper, true);
    let first = link(&page, 1);
    assert_eq!((first.x, first.y, first.w), (20., 30., 90.));
    assert_eq!(link(&page, 2).y, 120.);
    let discount = json!({"t":"table","a":{"width":"100%"},"c":[
        {"t":"tr","c":[
            {"t":"td","a":{"width":"99%"},"c":["Plan"]},
            {"t":"td","a":{"width":"1%"},"c":[photo(3,"32px")]}
        ]}
    ]});
    let page = draw(renderer, 420, discount, true);
    assert_eq!(link(&page, 3).w, 32.);
    let mail = json!({"t":"body","c":[
        {"t":"div","s":{"padding-left":"120px","padding-right":"120px"},"c":[
            {"t":"div","s":{"padding-left":"120px","padding-right":"120px"},"c":[linked(4,json!("Footer navigation"))]}
        ]}
    ]});
    let page = draw(renderer, 260, mail, false);
    let label = link(&page, 4);
    assert!(label.w > 30. && label.x + label.w <= 260.);
}

// Single-row tables, percentages and small charts all occur inside mail
// that has already gone through the markup and image filters.
fn narrow_labels(renderer: &mut Renderer) {
    let footer: Vec<_> = (1..=3)
        .map(|id| {
            json!({
                "t":"table","s":{"display":"inline-block"},
                "c":[{"t":"tr","c":[{"t":"td","a":{"width":"1"},"c":[
                    {"t":"table","a":{"width":"100%"},"c":[{"t":"tr","c":[
                        {"t":"td","c":[linked(id,json!("Details"))]}
                    ]}]}
                ]}]}]
            })
        })
        .collect();
    let page = draw(renderer, 420, json!({"t":"body","c":footer}), false);
    assert_eq!(page.links.len(), 3);
    for id in 1..=2 {
        let a = link(&page, id);
        let b = link(&page, id + 1);
        assert!(a.w > 30. && a.x + a.w <= b.x && a.y == b.y);
    }

    let panel = |id| {
        json!({"t":"td","a":{"width":"165"},"c":[
            {"t":"table","a":{"width":"100%"},"c":[{"t":"tr","c":[
                {"t":"td","c":[linked(id,json!("One full label"))]}
            ]}]}
        ]})
    };
    let cards = json!({"t":"table","a":{"width":"100%"},"c":[{"t":"tr","c":[
        panel(1),{"t":"td","a":{"width":"12"}},panel(2),panel(3),panel(4)
    ]}]});
    let page = draw(renderer, 360, cards, false);
    assert_eq!(page.links.len(), 4);
    assert_eq!(link(&page, 1).y, link(&page, 2).y);
    assert!(link(&page, 3).y > link(&page, 2).y);
    assert_eq!(link(&page, 3).x, link(&page, 1).x);

    let chart = json!({"t":"div","s":{"width":"2%","overflow":"visible","height":"30px","background-color":"#ce10a9"},
        "c":[linked(5,json!("This month"))]});
    let page = draw(renderer, 420, chart, false);
    assert_eq!(page.links.len(), 1);
    assert!(link(&page, 5).w > 45.);
    assert_eq!(page.pixels.as_slice()[27 * 420 + 2].r, 206);
    assert_eq!(page.pixels.as_slice()[27 * 420 + 40].a, 0);

    let alt = json!({"t":"body","c":[
        {"t":"div","s":{"width":"25px","height":"24px"},"c":[
            " ",linked(6,json!({"t":"img","ref":0,"alt":"A very long name for a tiny icon","s":{"width":"100%"}}))," "
        ]},
        linked(7,json!("Continues here"))
    ]});
    let page = draw(renderer, 420, alt.clone(), false);
    assert!(page.links.iter().all(|a| a.id != 6));
    assert!(link(&page, 7).y <= 25.);
    let page = draw(renderer, 420, alt, true);
    assert_eq!(link(&page, 6).w, 25.);

    // Keep short badge labels intact between oversized spacer columns.
    let badge = json!({"t":"table","a":{"width":"100%"},"c":[{"t":"tr","c":[
        {"t":"td","a":{"width":"50"}},
        {"t":"td","a":{"width":"156"},"c":["Details"]},
        {"t":"td","a":{"width":"188"}},
        {"t":"td","c":[{"t":"img","ref":0,"alt":"Membership level"}]},
        {"t":"td","a":{"width":"51"},"c":[linked(8,json!({
            "t":"img","ref":0,"a":{"width":"51","height":"70"},"alt":"GOLD",
            "s":{"display":"block","font-size":"16px"}
        }))]},
        {"t":"td","a":{"width":"52"}}
    ]}]});
    for width in [399, 420] {
        let page = draw(renderer, width, badge.clone(), false);
        assert_eq!(page.links.len(), 1);
        assert!(link(&page, 8).w > 36.);
    }
}

fn css_tables(renderer: &mut Renderer) {
    let row = |display: &str, a, b| {
        json!({"t":"div","s":{"display":display,"width":"100%"},"c":[
            {"t":"div","s":{"display":"table-cell","width":"50%"},"c":[linked(a,json!("One"))]},
            " ",
            {"t":"span","s":{"display":"table-cell","width":"50%"},"c":[linked(b,json!("Two"))]}
        ]})
    };
    let root = json!({"t":"body","c":[
        row("table",1,2),
        {"t":"div","s":{"display":"table","width":"100%"},"c":[row("table-row",3,4),row("table-row",5,6)]},
        {"t":"div","c":[linked(7,json!("Same")),{"t":"wbr"},linked(8,json!("line"))]}
    ]});
    let page = draw(renderer, 600, root, false);
    for id in [1, 3, 5] {
        let a = link(&page, id);
        let b = link(&page, id + 1);
        assert_eq!(a.y, b.y);
        assert!((b.x - a.x - 300.).abs() <= 1.);
        assert!(link(&page, id + 2).y > a.y);
    }
    assert_eq!(link(&page, 7).y, link(&page, 8).y);
    let cell = |id| {
        json!({"t":"div","s":{"display":"table-cell","width":"50%"},"c":[
            {"t":"table","s":{"width":"100%"},"c":[{"t":"tr","c":[
                {"t":"td","a":{"width":"600"},"c":[linked(id,json!({"t":"img","a":{"width":"600"},"ref":0,"s":{"width":"100%"}}))]}
            ]}]}
        ]})
    };
    let photos = json!({"t":"div","s":{"display":"table","width":"100%"},"c":[cell(1),cell(2)]});
    for w in [420, 600] {
        let page = draw(renderer, w, photos.clone(), true);
        assert_eq!(link(&page, 1).y, link(&page, 2).y);
        assert_eq!(link(&page, 2).x, (w / 2) as f32);
        assert_eq!(link(&page, 1).w, link(&page, 2).w);
    }
    let compact = json!({"t":"div","s":{"display":"block"},"c":[
        {"t":"div","s":{"display":"block"},"c":[linked(1,json!("First"))]},
        {"t":"div","s":{"display":"block"},"c":[linked(2,json!("Second"))]}
    ]});
    let page = draw(renderer, 399, compact, false);
    assert!(link(&page, 2).y > link(&page, 1).y);
}

fn responsive_text(renderer: &mut Renderer) {
    let text = json!({"t":"body","c":[
        {"t":"div","s":{"width":"66px","font-size":"14px"},"c":[linked(1,json!("\u{a0}\u{a0}\u{a0}\u{a0}Choice\u{a0}\u{a0}\u{a0}\u{a0}"))]},
        {"t":"div","s":{"width":"190px","font-size":"48px"},"c":[linked(2,json!("WEEKLY"))]},
        {"t":"div","c":[linked(3,json!("Before ")),
            {"t":"a","link":4,"s":{"border-bottom-style":"solid","border-bottom-width":"1px"},"c":[{"t":"em","c":["PDF"]}]},
            linked(5,json!(" after"))]},
        {"t":"div","c":[
            {"t":"div","s":{"float":"left","width":"240px"},"c":[linked(6,json!("Address"))]},
            " ",
            {"t":"div","s":{"float":"right","width":"240px"},"c":[linked(7,json!("Delivery"))]}
        ]},
        {"t":"div","c":[
            {"t":"div","s":{"float":"left","width":"60%"},"c":[linked(8,json!("Subtotal"))]},
            {"t":"div","s":{"float":"right","width":"35%","text-align":"right"},"c":[linked(9,json!("$12.49"))]}
        ]}
    ]});
    let page = draw(renderer, 420, text, false);
    assert_eq!(page.links.len(), 9);
    assert!(link(&page, 1).w > 30. && link(&page, 1).w <= 66.);
    assert!(link(&page, 2).w > 110. && link(&page, 2).w <= 190.);
    assert_eq!(link(&page, 3).y, link(&page, 4).y);
    assert_eq!(link(&page, 4).y, link(&page, 5).y);
    assert_eq!(link(&page, 6).y, link(&page, 7).y);
    assert!(link(&page, 7).x > 210.);
    assert_eq!(link(&page, 8).y, link(&page, 9).y);
    assert!((link(&page, 9).x + link(&page, 9).w - 420.).abs() <= 1.);
}

fn transparent_icons(renderer: &mut Renderer) {
    // Two local 8x8 masks, each transparent on the right half. A dark
    // background should affect the black glyph but never the blue one.
    const BLACK: &str = "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAYAAADED76LAAAAE0lEQVR4nGNgYGD4j4YxwAhQAABAtx/h8yrPhAAAAABJRU5ErkJggg==";
    const BLUE: &str = "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAYAAADED76LAAAAE0lEQVR4nGNgYGj4j4oxwEhQAAD5Ly/hr8hfMwAAAABJRU5ErkJggg==";
    // A green pixel, a black pixel, and two transparent pixels.
    const MIXED: &str = "iVBORw0KGgoAAAANSUhEUgAAAAQAAAABCAYAAAD5PA/NAAAAHElEQVR4AQERAO7/AAD/AP8AAAD/AAAAAAAAAAAk7AL+CrsadwAAAABJRU5ErkJggg==";
    for dark in [false, true] {
        renderer.clear();
        let scene = json!({"root":{"t":"body","c":[
            {"t":"img","ref":0,"a":{"width":"32","height":"32"}},
            {"t":"img","ref":1,"a":{"width":"32","height":"32"}},
            {"t":"img","ref":0,"a":{"width":"32","height":"32"}},
            {"t":"img","ref":2,"a":{"width":"128","height":"32"}}
        ]},"paper":dark.then_some("#202421"),"images":[BLACK,BLUE,MIXED]});
        let page = renderer
            .draw(&Job {
                strip: Strip::around(0, 100),
                scale: 1.,
                layout_id: 1,
                generation: 1,
                width: 420,
                body: scene.to_string().into(),
            })
            .unwrap();
        let pixels = &page.pixels.as_slice()[16 * 420..];
        assert_eq!(pixels[8].r, if dark { 230 } else { 0 });
        assert_eq!(pixels[24].a, 0);
        assert_eq!((pixels[40].r, pixels[40].b), (0, 128));
        assert_eq!(pixels[72].r, pixels[8].r);
        assert_eq!(pixels[104].g, 255);
        // Bilinear scaling blends a little of the next transparent pixel.
        assert!(pixels[144].r < 6 && pixels[144].g < 6 && pixels[144].b < 6);
        assert_eq!(pixels[208].a, if dark { 255 } else { 0 });
    }
}

fn single_record(renderer: &mut Renderer) {
    let row = |tag: &str, offset, label: &str| {
        let fields: Vec<_> = (1..=10)
            .map(|i| {
                json!({"t":tag,
                    "s":{"text-align":"left","padding-left":"3px","padding-right":"3px"},
                    "c":[linked(offset+i,json!(label))]
                })
            })
            .collect();
        json!({"t":"tr","c":fields})
    };
    let record = json!({"t":"table","a":{"width":"100%"},"s":{"font-size":"17px"},"c":[
        {"t":"thead","c":[row("th",0,"Quantity")]},
        {"t":"tbody","c":[row("td",10,"1234.56")]}
    ]});
    for width in [399, 940] {
        let page = draw(renderer, width, record.clone(), false);
        assert_eq!(page.links.len(), 20);
        for i in 1..=10 {
            let (label, value) = (link(&page, i), link(&page, i + 10));
            assert!((label.x - value.x).abs() < 0.1 && label.y < value.y);
        }
        if width == 399 {
            assert!(link(&page, 10).y > link(&page, 11).y);
        } else {
            assert_eq!(link(&page, 1).y, link(&page, 10).y);
        }
    }
}

fn large_reading_font(renderer: &mut Renderer) {
    // More than 64K logical pixels, with a link at the very bottom.
    let mut lines = Vec::new();
    for _ in 0..1650 {
        lines.push(json!("Transcript"));
        lines.push(json!({"t":"br"}));
    }
    lines.push(linked(1, json!("Last page")));
    let root = json!({"t":"body","plainText":true,"s":{"font-size":"29px","line-height":"45px"},"c":lines});
    renderer.clear();
    let mut job = Job {
        strip: Strip::around(0, 600),
        scale: 1.25,
        layout_id: 171,
        generation: 1,
        width: 399,
        body: json!({"root":root}).to_string().into(),
    };
    let page = renderer.draw(&job).unwrap();
    assert!(page.size.logical_height > 65536 && page.links.is_empty());
    job.strip = Strip::around(page.size.logical_height - 600, 600);
    let bottom = renderer.draw(&job).unwrap();
    let end = link(&bottom, 1);
    assert!(Arc::ptr_eq(&page.text, &bottom.text));
    let mut selection = Selection::default();
    selection.show(page.text, page.strip);
    selection.gesture("all", 0., 0., false);
    selection.show(bottom.text, bottom.strip);
    assert!(selection.selected().ends_with("Transcript\nLast page"));
    let boxes = selection.highlights();
    assert!(boxes.iter().all(|b| b.top + b.h >= bottom.strip.top as f32));
    assert!(boxes.last().is_some_and(|b| b.top > 65536.));
    assert!(end.y >= 65536. && end.y + end.h <= bottom.size.logical_height as f32);
    assert!(
        bottom
            .pixels
            .as_slice()
            .iter()
            .rev()
            .take(50 * 500)
            .any(|p| p.a > 0)
    );
    renderer.clear();
}

fn adaptive_raster() {
    for width in [260, 420, 740, 940] {
        for height in [530, 1000, 1440, 2160, 4320, 8192] {
            for dpi in [1., 1.25, 1.5, 2., 2.5, 3., 4., 8.] {
                let (s, scale) = Strip::for_view(6300, height, width, dpi);
                assert!(s.top <= 6300 && s.top + s.height >= 6300 + height);
                assert!(scale <= dpi && scale >= 0.25);
                let w = (f64::from(scale) * f64::from(width)).round() as i64;
                let h = (f64::from(scale) * f64::from(s.height)).round() as i64;
                assert!(w * h <= MAX_PIXELS);
            }
        }
    }
}

fn select_text(renderer: &mut Renderer) {
    let sentence = "A long line of text that must wrap onto several lines in this narrow view.";
    let root = json!({"t":"body","c":[
        {"t":"div","c":[linked(12,json!("Café"))," 👋 e\u{301}",{"t":"br"},sentence]},
        {"t":"div","c":["Second paragraph"]},
    ]});
    let page = draw(renderer, 185, root.clone(), false);
    let area = link(&page, 12);
    let mut selection = Selection::default();
    selection.show(page.text.clone(), page.strip);
    let y = area.y + area.h / 2.;
    selection.gesture("start", area.x + area.w, y, false);
    selection.gesture("drag", area.x, y, false);
    assert_eq!(selection.selected(), "Café");
    let boxes = selection.highlights();
    assert_eq!(boxes.len(), 1);
    assert!((boxes[0].w - area.w).abs() < 1.);
    selection.gesture("start", area.x, y, false);
    selection.gesture("drag", 900., y, false);
    assert_eq!(selection.selected().trim_end(), "Café 👋 e\u{301}");
    assert!(!selection.all_text().ends_with(' '));
    selection.gesture("word", area.x + 4., y, false);
    assert_eq!(selection.selected(), "Café");
    selection.gesture("all", 0., 0., false);
    let text = format!("Café 👋 e\u{301}\n{sentence}\nSecond paragraph");
    assert_eq!(selection.selected(), text);
    assert!(selection.highlights().len() >= 5);
    let wide = draw(renderer, 780, root, false);
    selection.show(wide.text, wide.strip);
    assert_eq!(selection.selected(), text);
    let table = json!({"t":"table","c":[{"t":"tr","c":[
        {"t":"td","c":["Code"]},{"t":"td","c":[linked(8,json!("ABC-123"))]}
    ]}]});
    let cells = draw(renderer, 450, table, false);
    let cell = link(&cells, 8);
    let mut strip = cells.strip;
    strip.left = 17;
    selection.show(cells.text, strip);
    assert!(!selection.active());
    selection.gesture("all", 0., 0., false);
    assert_eq!(selection.selected(), "Code\tABC-123");
    selection.gesture("start", cell.x - 17., cell.y + cell.h / 2., false);
    selection.gesture("start", cell.x + cell.w - 17., cell.y + cell.h / 2., true);
    assert_eq!(selection.selected(), "ABC-123");
    assert_eq!(selection.all_text(), "Code\tABC-123");
    assert_eq!(selection.selected(), "ABC-123");
    selection.gesture("clear", 0., 0., false);
    assert!(selection.highlights().is_empty());
}

// Qt owns one application per process. Run all cases on its creating thread.
#[test]
fn headless_mail_layout() {
    let assets = CString::new(concat!(env!("CARGO_MANIFEST_DIR"), "/../assets")).unwrap();
    let _qt = Application::create(&assets, false).unwrap();
    let mut renderer = Renderer::new(assets, false);
    select_text(&mut renderer);
    profiles(&mut renderer);
    spanning_cells(&mut renderer);
    cell_alignment(&mut renderer);
    pending_icon(&mut renderer);
    delivery_dividers(&mut renderer);
    reports(&mut renderer);
    inline_layout(&mut renderer);
    long_thread(&mut renderer);
    legacy_rows(&mut renderer);
    narrow_labels(&mut renderer);
    css_tables(&mut renderer);
    responsive_text(&mut renderer);
    transparent_icons(&mut renderer);
    single_record(&mut renderer);
    large_reading_font(&mut renderer);
    adaptive_raster();
}
