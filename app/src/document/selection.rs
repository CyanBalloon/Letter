//! Immutable, logical-coordinate snapshots of Qt's shaped text. The UI never
//! borrows the painter or a QTextLayout, even when the next strip is in flight.
use super::{Document, Strip};
use crate::HitBox;
use std::{ffi::c_void, ops::Range, sync::Arc};

#[repr(C)]
#[derive(Clone, Copy)]
struct Span {
    start: f32,
    stop: f32,
    end: i32, // Offset in UTF-16 code units from the beginning of this line.
}

struct Line {
    top: f32,
    bottom: f32,
    left: f32,
    right: f32,
    offset: usize,
    spans: Box<[Span]>,
}

#[derive(Default)]
pub struct TextMap {
    text: Vec<u16>,
    lines: Vec<Line>,
}

type Sink =
    unsafe extern "C" fn(*mut c_void, *const u16, i32, *const Span, i32, f32, f32, bool) -> bool;
unsafe extern "C" {
    fn letter_text(layout: *mut c_void, out: *mut c_void, add: Sink) -> bool;
}

// The C++ traversal calls this synchronously for each non-empty shaped line.
unsafe extern "C" fn add_line(
    out: *mut c_void,
    words: *const u16,
    len: i32,
    spans: *const Span,
    count: i32,
    top: f32,
    bottom: f32,
    paragraph: bool,
) -> bool {
    if out.is_null()
        || words.is_null()
        || spans.is_null()
        || !(1..=32768).contains(&len)
        || !(1..=len).contains(&count)
        || !top.is_finite()
        || !bottom.is_finite()
        || bottom < top
    {
        return false;
    }
    // SAFETY: letter_text supplies exclusive access to the same map passed to
    // it below, and both borrowed buffers are valid until this call returns.
    let (map, words, spans) = unsafe {
        (
            &mut *out.cast::<TextMap>(),
            std::slice::from_raw_parts(words, len as usize),
            std::slice::from_raw_parts(spans, count as usize),
        )
    };
    if map.text.len() + words.len() > 2_000_000 || map.lines.len() >= 8192 {
        return false;
    }
    let (mut left, mut right, mut prev) = (f32::INFINITY, f32::NEG_INFINITY, 0);
    for span in spans {
        if !span.start.is_finite() || !span.stop.is_finite() || span.end <= prev || span.end > len {
            return false;
        }
        left = left.min(span.start).min(span.stop);
        right = right.max(span.start).max(span.stop);
        prev = span.end;
    }
    if prev != len {
        return false;
    }
    // Soft wraps share a paragraph. Do not turn these into line breaks when
    // copying. Adjacent cells on one row get a tab, other blocks a newline.
    if paragraph && let Some(last) = map.lines.last() {
        let overlap = last.bottom.min(bottom) - last.top.max(top);
        let same_row = overlap > (bottom - top).min(last.bottom - last.top) * 0.5
            && (left >= last.right - 1. || right <= last.left + 1.);
        map.text.push(if same_row { 9 } else { 10 });
    }
    let offset = map.text.len();
    map.text.extend(words.iter().map(|c| match c {
        0x2028 | 0x2029 => 10,
        _ => *c,
    }));
    map.lines.push(Line {
        top,
        bottom,
        left,
        right,
        offset,
        spans: spans.into(),
    });
    true
}

impl TextMap {
    pub(super) fn extract(doc: &Document) -> Arc<Self> {
        let mut map = Self::default();
        // SAFETY: doc is live on its rendering thread for the whole traversal.
        if !unsafe { letter_text(doc.0.as_ptr(), (&raw mut map).cast(), add_line) } {
            // Never expose partial text as "Select all" on an invalid layout.
            map = Self::default();
        }
        Arc::new(map)
    }

    fn nearest(&self, x: f32, y: f32) -> Option<(&Line, usize, bool)> {
        // Dragging through the empty space at the end of a short line must
        // stay on that line. Use x to distinguish columns on the same row.
        let dy = |line: &Line| (y - y.clamp(line.top, line.bottom)).abs();
        let dx = |line: &Line| (x - x.clamp(line.left, line.right)).abs();
        let line = self.lines.iter().min_by(|a, b| {
            dy(a)
                .total_cmp(&dy(b))
                .then_with(|| dx(a).total_cmp(&dx(b)))
        })?;
        let mut best = f32::INFINITY;
        let mut hit = (0, false);
        for (i, span) in line.spans.iter().enumerate() {
            let leading = (x - span.start).abs();
            let trailing = (x - span.stop).abs();
            if x >= span.start.min(span.stop) && x < span.start.max(span.stop) {
                return Some((line, i, trailing < leading));
            }
            let dist = leading.min(trailing);
            if dist < best || (dist == best && leading < trailing) {
                best = dist;
                hit = (i, trailing < leading);
            }
        }
        Some((line, hit.0, hit.1))
    }
}

impl Line {
    fn boundary(&self, i: usize) -> usize {
        self.offset
            + if i == 0 {
                0
            } else {
                self.spans[i - 1].end as usize
            }
    }
    fn word(&self, text: &[u16], idx: usize) -> Range<usize> {
        // Select whole grapheme clusters, including combining marks and emoji.
        let kind = |i: usize| {
            let unit = text[self.boundary(i)];
            match char::from_u32(unit.into()) {
                Some(c) if c.is_alphanumeric() || c == '_' => 1,
                Some(c) if c.is_whitespace() => 2,
                _ => 0,
            }
        };
        let mut first = idx;
        let mut last = idx + 1;
        let class = kind(idx);
        if class != 0 {
            while first > 0 && kind(first - 1) == class {
                first -= 1;
            }
            while last < self.spans.len() && kind(last) == class {
                last += 1;
            }
        }
        self.boundary(first)..self.boundary(last)
    }
}

#[derive(Default)]
pub struct Selection {
    map: Arc<TextMap>,
    strip: Option<Strip>,
    anchor: usize,
    focus: usize,
}

impl Selection {
    pub fn show(&mut self, map: Arc<TextMap>, strip: Strip) {
        // Preserve selection through scrolling, resizing and image completion.
        if !Arc::ptr_eq(&self.map, &map) && self.map.text != map.text {
            self.anchor = 0;
            self.focus = 0;
        }
        self.map = map;
        self.strip = Some(strip);
    }

    pub fn gesture(&mut self, action: &str, x: f32, y: f32, shift: bool) {
        match action {
            "clear" => {
                self.anchor = 0;
                self.focus = 0;
            }
            "all" => {
                self.anchor = 0;
                self.focus = self.map.text.len();
            }
            "start" | "drag" | "word" => {
                let Some(strip) = self.strip else { return };
                let Some((line, i, after)) = self.map.nearest(x + strip.left as f32, y) else {
                    return;
                };
                if action == "word" {
                    let range = line.word(&self.map.text, i);
                    self.anchor = range.start;
                    self.focus = range.end;
                } else {
                    self.focus = line.boundary(i + usize::from(after));
                    if action == "start" && !shift {
                        self.anchor = self.focus;
                    }
                }
            }
            _ => {}
        }
    }

    pub fn active(&self) -> bool {
        self.anchor != self.focus
    }

    fn range(&self) -> Range<usize> {
        self.anchor.min(self.focus)..self.anchor.max(self.focus)
    }

    pub fn selected(&self) -> String {
        Self::plain_text(&self.map.text[self.range()])
    }

    pub fn all_text(&self) -> String {
        Self::plain_text(&self.map.text)
    }

    fn plain_text(text: &[u16]) -> String {
        // Drop only layout hints. Keep ZWJ, accented text and emoji intact.
        String::from_utf16_lossy(text).replace(['\u{200b}', '\u{2060}'], "")
    }

    pub fn highlights(&self) -> Vec<HitBox> {
        let mut boxes = Vec::new();
        let range = self.range();
        let Some(strip) = self.strip else {
            return boxes;
        };
        if range.is_empty() {
            return boxes;
        }
        let mut runs = Vec::new();
        for line in &self.map.lines {
            if line.bottom <= strip.top as f32
                || line.top >= (strip.top + strip.height) as f32
                || line.offset >= range.end
                || line.boundary(line.spans.len()) <= range.start
            {
                continue;
            }
            runs.clear();
            for (i, span) in line.spans.iter().enumerate() {
                if line.boundary(i) >= range.end {
                    break;
                }
                if line.boundary(i + 1) > range.start && span.start != span.stop {
                    runs.push((span.start.min(span.stop), span.start.max(span.stop)));
                }
            }
            // A logical selection can have disjoint visual fragments on a
            // mixed RTL/LTR line. Merge only edges that actually touch.
            runs.sort_unstable_by(|a, b| a.0.total_cmp(&b.0));
            let mut pieces = runs.iter().copied().peekable();
            while let Some((left, mut right)) = pieces.next() {
                while let Some((_, end)) = pieces.next_if(|(start, _)| *start <= right + 0.5) {
                    right = right.max(end);
                }
                boxes.push(HitBox {
                    left: left - strip.left as f32,
                    top: line.top,
                    w: right - left,
                    h: line.bottom - line.top,
                    id: 0,
                });
            }
        }
        boxes
    }
}
