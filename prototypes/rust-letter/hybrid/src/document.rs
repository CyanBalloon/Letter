//! The application belongs to the main thread. Each text document and its
//! painter live entirely on a single worker. Only completed pixels cross back.
use slint::{Rgba8Pixel, SharedPixelBuffer};
use std::ffi::{CString, c_char, c_void};
use std::ptr::NonNull;

#[repr(C)]
#[derive(Default, Clone, Copy)]
pub struct Geometry {
    width: i32,
    height: i32,
    pub logical_height: i32,
    pub x: f32,
    pub y: f32,
    pub w: f32,
    pub h: f32,
}
pub struct Output {
    pub pixels: SharedPixelBuffer<Rgba8Pixel>,
    pub size: Geometry,
    pub strip: Strip,
}

unsafe extern "C" {
    fn letter_create_app(assets: *const c_char, system: bool) -> *mut c_void;
    fn letter_drop_app(app: *mut c_void);
    fn letter_more_fonts(emoji: bool);
    fn letter_layout(
        assets: *const c_char,
        html: *const c_char,
        width: i32,
        scale: f64,
        geometry: *mut Geometry,
    ) -> *mut c_void;
    fn letter_drop_layout(layout: *mut c_void);
    fn letter_draw(
        layout: *mut c_void,
        bytes: *mut u8,
        width: i32,
        height: i32,
        len: i32,
        top: i32,
    ) -> bool;
}

pub struct Application(NonNull<c_void>);
impl Application {
    pub fn create(assets: &CString, system: bool) -> Result<Self, &'static str> {
        // SAFETY: only called once on the main thread. C++ copies assets.
        let ptr = unsafe { letter_create_app(assets.as_ptr(), system) };
        NonNull::new(ptr).map(Self).ok_or("Failed to start QtGui")
    }
}
impl Drop for Application {
    fn drop(&mut self) {
        // SAFETY: the worker has joined before the sole owner is dropped.
        unsafe { letter_drop_app(self.0.as_ptr()) }
    }
}
struct Document(NonNull<c_void>);
impl Drop for Document {
    fn drop(&mut self) {
        // SAFETY: RAII for the document created and used on this thread.
        unsafe { letter_drop_layout(self.0.as_ptr()) }
    }
}

/// One contiguous strip covers the viewport with room to scroll in either
/// direction while the worker paints the next strip. The stride is a multiple
/// of 32 logical pixels, so fractional monitor scales preserve the pixel grid.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Strip {
    pub top: i32,
    pub height: i32,
}

impl Strip {
    pub fn around(scroll: i32, visible: i32) -> Self {
        let visible = visible.clamp(1, 8192);
        let step = ((visible + 63) / 64 * 32).max(256);
        let top = (scroll.max(0) / step - 1).max(0) * step;
        Self {
            top,
            height: visible + 3 * step,
        }
    }

    fn within(self, full_height: i32) -> Self {
        let top = if full_height <= self.height || self.top >= full_height {
            0
        } else {
            self.top
        };
        Self {
            top,
            height: (full_height - top).min(self.height),
        }
    }
}

pub struct Job {
    pub strip: Strip,
    pub layout_id: u64,
    pub generation: u64,
    pub width: i32,
    pub scale: f64,
    pub body: std::sync::Arc<str>,
    pub dark: bool,
}

fn html(job: &Job) -> String {
    let w = job.width;
    let photo = w.min(560);
    let height = (photo * 9 + 8) / 16;
    let ring = (w / 7 - 8).min(54);
    let heading = if w < 470 { 31 } else { 37 };
    let (ink, accent, dim) = if job.dark {
        ("#f2efe7", "#b4d6ae", "#afb8ae")
    } else {
        ("#222720", "#25553c", "#68716a")
    };
    let body = job
        .body
        .replace(
            "width=\"560\" height=\"315\"",
            &format!("width=\"{photo}\" height=\"{height}\""),
        )
        .replace(
            "width=\"54\" height=\"54\"",
            &format!("width=\"{ring}\" height=\"{ring}\""),
        )
        .replace("<h1>", "<p class=\"headline\">")
        .replace("</h1>", "</p>");
    // These are the same reader styles as qt-ui/Main.qml's letterHtml().
    format!(
        r#"<html><head><style>
body{{color:{ink};font-family:'Letter Sans';font-size:16px}}
p{{margin:0 0 16px 0;line-height:132%}}
p.kicker{{font-family:'Letter Medium';font-size:11px;line-height:150%;letter-spacing:1.3px;color:{accent};margin:0 0 12px 0}}
p.headline{{font-family:'Letter Serif';font-weight:normal;line-height:110%;font-size:{heading}px;margin:0 0 15px 0}}
p.photo{{line-height:100%;margin:0 0 20px 0}}
a{{font-family:'Letter Medium';font-size:14px;text-decoration:none;color:{accent}}}
td[align=center]{{font-size:13px;color:{dim};line-height:108%;padding:0}}
table{{margin-top:14px;margin-bottom:27px}}
p.stat{{font-family:'Letter Serif';font-size:38px;line-height:115%;margin:0}}
p.caption{{font-size:14px;color:{dim};margin:0 0 22px 0}}
</style></head>{body}</html>"#
    )
}

pub struct Renderer {
    root: CString,
    extended: bool,
    emoji: bool,
    cached: Option<(u64, Document, Geometry)>,
}
impl Renderer {
    pub fn new(root: CString, system: bool) -> Self {
        Self {
            root,
            extended: system,
            emoji: system,
            cached: None,
        }
    }
    fn layout(&mut self, job: &Job) -> Option<(Document, Geometry)> {
        if !self.extended
            && job
                .body
                .chars()
                .any(|c| matches!(c as u32,0x100..=0x1fff|0x2e80..=0xefff))
        {
            // SAFETY: only the render worker touches the Qt font database after boot.
            unsafe { letter_more_fonts(false) };
            self.extended = true;
        }
        if !self.emoji
            && job
                .body
                .chars()
                .any(|c| matches!(c as u32,0x2600..=0x27bf|0xfe0f|0x1f000..=0x1faff))
        {
            // SAFETY: the worker serializes font registration and layout.
            unsafe { letter_more_fonts(true) };
            self.emoji = true;
        }
        let src = CString::new(html(job)).ok()?;
        let mut g = Geometry::default();
        // SAFETY: NUL-terminated inputs remain alive during the call. The
        // document owns copies, and fills the repr(C) geometry out parameter.
        let raw = unsafe {
            letter_layout(
                self.root.as_ptr(),
                src.as_ptr(),
                job.width,
                job.scale,
                &mut g,
            )
        };
        let doc = Document(NonNull::new(raw)?);
        Some((doc, g))
    }

    pub fn draw(&mut self, job: &Job) -> Option<Output> {
        if !(1..=560).contains(&job.width) || !(0.25..=8.).contains(&job.scale) {
            return None;
        }
        // A long message keeps only its current Qt layout. Scrolling reuses it.
        // For short messages we can release the layout after the first paint.
        let (doc, g) = match self.cached.take() {
            Some((id, doc, g)) if id == job.layout_id => (doc, g),
            _ => self.layout(job)?,
        };
        if g.width <= 0 || g.logical_height <= 0 {
            return None;
        }
        let strip = job.strip.within(g.logical_height);
        let height = (f64::from(strip.height) * job.scale).round() as i32;
        if height <= 0 || i64::from(g.width) * i64::from(height) > 16_777_216 {
            return None;
        }
        let mut pixels = SharedPixelBuffer::<Rgba8Pixel>::new(g.width as u32, height as u32);
        let bytes = pixels.make_mut_bytes();
        // SAFETY: the adapter verifies length, draws synchronously and drops
        // its borrowed QImage before returning the Slint-owned memory.
        let ok = unsafe {
            letter_draw(
                doc.0.as_ptr(),
                bytes.as_mut_ptr(),
                g.width,
                height,
                bytes.len() as i32,
                strip.top,
            )
        };
        if ok && strip.height < g.logical_height {
            self.cached = Some((job.layout_id, doc, g));
        }
        ok.then_some(Output {
            pixels,
            size: g,
            strip,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn responsive_style() {
        let mut job = Job {
            generation: 1,
            layout_id: 1,
            strip: Strip::around(0, 834),
            width: 436,
            scale: 1.,
            body: include_str!("../../core/mail/film.html").into(),
            dark: false,
        };
        let src = html(&job);
        assert!(src.contains("width=\"436\" height=\"245\""));
        assert!(src.contains("<p class=\"headline\">"));
        job.body = include_str!("../../core/mail/weekly.html").into();
        job.dark = true;
        let src = html(&job);
        assert_eq!(src.matches("width=\"54\" height=\"54\"").count(), 7);
        assert!(src.contains("#f2efe7"));
    }

    #[test]
    fn strip_keeps_visible_rows_and_prefetches_scrolls() {
        for height in [566, 834, 1044, 2160] {
            for full in [320, 1200, 4280, 18515, 40000] {
                for offset in (0..full).step_by(19) {
                    let strip = Strip::around(offset, height).within(full);
                    assert!(strip.top <= offset);
                    assert!(strip.top + strip.height >= (offset + height).min(full));
                    assert!(strip.top + strip.height <= full);
                    assert_eq!(strip.top % 32, 0);
                    assert!(strip.height <= height * 3);
                }
            }
        }
    }

    #[test]
    fn long_reader_matches_whole_document_pixels() {
        let assets = std::path::Path::new(env!("CARGO_MANIFEST_DIR"))
            .join("../assets")
            .canonicalize()
            .unwrap();
        let root = CString::new(assets.to_string_lossy().trim_start_matches(r"\\?\")).unwrap();
        let _app = Application::create(&root, false).unwrap();
        let mut reader = Renderer::new(root, false);
        let mut job = Job {
            layout_id: 1,
            generation: 1,
            scale: 1.,
            width: 560,
            dark: false,
            body: format!(
                "<body>{}</body>",
                "<p>Take the 10:15 train to Seaside.</p>".repeat(120)
            )
            .into(),
            strip: Strip {
                top: 0,
                height: 20000,
            },
        };
        // Every overlap, including the final partial strip, must match a
        // single whole-document render. No interpolation or seams.
        for (layout, scale) in [(1, 1.), (2, 1.25), (3, 1.5), (4, 2.)] {
            job.layout_id = layout;
            job.scale = scale;
            job.strip = Strip {
                top: 0,
                height: 20000,
            };
            let whole = reader.draw(&job).unwrap();
            let full = whole.size.logical_height;
            assert!(full > 4000);
            assert!(reader.cached.is_none());
            let row = whole.pixels.width() as usize * 4;
            for offset in [0, 1000, 2000, full - 600, 1000, 0] {
                job.strip = Strip::around(offset, 600);
                let part = reader.draw(&job).unwrap();
                assert!(reader.cached.is_some());
                assert!(part.pixels.height() < whole.pixels.height());
                let start = (part.strip.top as f64 * scale).round() as usize * row;
                let expected =
                    &whole.pixels.as_bytes()[start..start + part.pixels.as_bytes().len()];
                let delta = expected
                    .iter()
                    .zip(part.pixels.as_bytes())
                    .filter(|(a, b)| a != b)
                    .count();
                assert_eq!(delta, 0, "scale {scale} offset {offset}");
            }
        }
    }
}
