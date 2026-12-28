//! The application belongs to the main thread. Each text document and its
//! painter live entirely on a single worker. Only owned data crosses back.
use slint::{Rgba8Pixel, SharedPixelBuffer};
use std::ffi::{CString, c_char, c_void};
use std::ptr::NonNull;
use std::sync::Arc;

mod selection;
pub use selection::{Selection, TextMap};

#[cfg(test)]
mod tests;

#[repr(C)]
#[derive(Default, Clone, Copy)]
pub struct Geometry {
    width: i32,
    height: i32,
    pub logical_height: i32,
    pub drawn: i32,
    pub logical_width: i32,
}
#[repr(C)]
#[derive(Default, Clone, Copy)]
pub struct Area {
    pub x: f32,
    pub y: f32,
    pub w: f32,
    pub h: f32,
    pub id: i32,
}
pub struct Output {
    pub links: Vec<Area>,
    pub text: Arc<TextMap>,
    pub pixels: SharedPixelBuffer<Rgba8Pixel>,
    pub size: Geometry,
    pub strip: Strip,
}

unsafe extern "C" {
    fn letter_links(layout: *mut c_void, out: *mut Area, count: i32, top: i32, height: i32) -> i32;
    fn fill_picture(image: *mut c_void, rgba: *const u8, w: i32, h: i32, bytes: i32) -> bool;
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
        left: i32,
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
    pub left: i32,
    pub height: i32,
}

const MAX_PIXELS: i64 = 16_777_216;

impl Strip {
    /// On a high-DPI monitor, reduce the scroll buffer first. Only reduce
    /// raster scale when the viewport itself would exceed the pixel budget.
    pub fn for_view(scroll: i32, visible: i32, width: i32, dpi: f32) -> (Self, f32) {
        let visible = visible.clamp(1, 8192);
        let width = width.clamp(1, 940);
        let headroom = 96;
        let limit = (MAX_PIXELS as f64 / ((width + 1) * (visible + headroom + 1)) as f64).sqrt();
        let scale = dpi.clamp(0.25, 8.).min((limit * 32.).floor() as f32 / 32.);
        let physical_width = (f64::from(width) * f64::from(scale)).round().max(1.) as i64;
        let rows = ((MAX_PIXELS / physical_width) as f64 / f64::from(scale)).floor() as i32;
        let step = ((visible + 63) / 64 * 32)
            .max(256)
            .min((rows - visible) / 96 * 32)
            .max(32);
        let strip = Self {
            top: (scroll.max(0) / step - 1).max(0) * step,
            height: visible + 3 * step,
            left: 0,
        };
        (strip, scale)
    }

    pub fn around(scroll: i32, visible: i32) -> Self {
        Self::for_view(scroll, visible, 1, 1.).0
    }

    fn within(self, full_height: i32) -> Self {
        let top = if full_height <= self.height || self.top >= full_height {
            0
        } else {
            self.top
        };
        Self {
            top,
            left: self.left,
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
}

pub struct Renderer {
    root: CString,
    extended: bool,
    emoji: bool,
    cached: Option<(u64, Document, Geometry, Arc<TextMap>)>,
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
        let src = CString::new(job.body.as_bytes()).ok()?;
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

    pub fn clear(&mut self) {
        self.cached = None;
    }
    pub fn draw(&mut self, job: &Job) -> Option<Output> {
        if !(1..=940).contains(&job.width) || !(0.25..=8.).contains(&job.scale) {
            return None;
        }
        // A long message keeps only its current Qt layout. Scrolling reuses it.
        // For short messages we can release the layout after the first paint.
        let (doc, g, text) = match self.cached.take() {
            Some((id, doc, g, text)) if id == job.layout_id => (doc, g, text),
            _ => {
                let (doc, g) = self.layout(job)?;
                let text = TextMap::extract(&doc);
                (doc, g, text)
            }
        };
        if g.width <= 0 || g.logical_height <= 0 {
            return None;
        }
        let mut strip = job.strip.within(g.logical_height);
        strip.left = strip.left.clamp(0, (g.logical_width - job.width).max(0));
        let height = (f64::from(strip.height) * job.scale).round() as i32;
        if height <= 0 || i64::from(g.width) * i64::from(height) > MAX_PIXELS {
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
                strip.left,
            )
        };
        let mut links = vec![Area::default(); 512];
        // SAFETY: the native layout is alive and count bounds the output slice.
        let count = unsafe {
            letter_links(
                doc.0.as_ptr(),
                links.as_mut_ptr(),
                links.len() as i32,
                strip.top,
                strip.height,
            )
        };
        links.truncate(count as usize);
        for a in &mut links {
            a.x -= strip.left as f32;
        }
        if ok && (strip.height < g.logical_height || g.logical_width > job.width) {
            self.cached = Some((job.layout_id, doc, g, text.clone()));
        }
        ok.then_some(Output {
            links,
            text,
            pixels,
            size: g,
            strip,
        })
    }
}

// The bundled Qt image plugins handle static PNG, JPEG and GIF. Decode
// WebP from the same bounded memory buffer with the Rust image library.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn decode_webp(
    data: *const u8,
    len: i32,
    out: *mut c_void,
    budget: i32,
) -> bool {
    if data.is_null() || out.is_null() || !(1..=6_291_456).contains(&len) || budget < 1 {
        return false;
    }
    std::panic::catch_unwind(|| -> Option<bool> {
        // SAFETY: Qt retains the encoded buffer and output for this call.
        let bytes = unsafe { std::slice::from_raw_parts(data, len as usize) };
        let open = || {
            image::ImageReader::with_format(std::io::Cursor::new(bytes), image::ImageFormat::WebP)
        };
        let (w, h) = open().into_dimensions().ok()?;
        if w > 8192 || h > 8192 || w.checked_mul(h)? > budget as u32 {
            return None;
        }
        let mut reader = open();
        let mut limits = image::Limits::default();
        limits.max_image_width = Some(w);
        limits.max_image_height = Some(h);
        limits.max_alloc = Some(64 * 1024 * 1024);
        reader.limits(limits);
        let rgba = reader.decode().ok()?.into_rgba8();
        if rgba.dimensions() != (w, h) {
            return None;
        }
        // SAFETY: fill_picture copies RGBA into a QImage before returning.
        Some(unsafe { fill_picture(out, rgba.as_ptr(), w as _, h as _, rgba.len() as _) })
    })
    .ok()
    .flatten()
    .unwrap_or(false)
}
