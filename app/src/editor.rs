//! One native rich-text document per Letter window. The editor lives entirely
//! on the UI thread. Only its bounded viewport is rasterized at display scale.
use crate::{ComposeTools, LetterWindow, Theme};
use serde_json::{Value, json};
use slint::{Color, ComponentHandle, Image, Rgba8Pixel, SharedPixelBuffer};
use std::ffi::{CStr, CString, c_char, c_void};
use std::ptr::NonNull;

unsafe extern "C" {
    fn letter_editor_create() -> *mut c_void;
    fn letter_editor_drop(value: *mut c_void);
    fn letter_editor_command(
        value: *mut c_void,
        json: *const c_char,
        pixels: *mut u8,
        width: i32,
        height: i32,
        bytes: i32,
        scale: f32,
    ) -> *const c_char;
}
struct Editor(NonNull<c_void>);
impl Drop for Editor {
    fn drop(&mut self) {
        unsafe { letter_editor_drop(self.0.as_ptr()) }
    }
}
fn hex(c: Color) -> String {
    format!("#{:02x}{:02x}{:02x}", c.red(), c.green(), c.blue())
}
impl Editor {
    fn create() -> Option<Self> {
        NonNull::new(unsafe { letter_editor_create() }).map(Self)
    }
    fn run(
        &self,
        input: Value,
        buffer: &mut SharedPixelBuffer<Rgba8Pixel>,
        scale: f32,
    ) -> Option<Value> {
        let request = CString::new(serde_json::to_vec(&input).ok()?).ok()?;
        let (w, h) = (buffer.width(), buffer.height());
        let bytes = buffer.make_mut_bytes();
        // The response belongs to the C++ editor up to the next command.
        // Parse an owned copy before invoking any UI callback.
        let output = unsafe {
            letter_editor_command(
                self.0.as_ptr(),
                request.as_ptr(),
                bytes.as_mut_ptr(),
                w as i32,
                h as i32,
                bytes.len().try_into().ok()?,
                scale,
            )
        };
        if output.is_null() {
            return None;
        }
        serde_json::from_slice(unsafe { CStr::from_ptr(output) }.to_bytes()).ok()
    }
    fn command(
        &self,
        ui: &LetterWindow,
        cmd: &str,
        text: &str,
        x: f32,
        y: f32,
        extend: bool,
    ) -> bool {
        if ui.get_sending()
            && !matches!(
                cmd,
                "load" | "paint" | "resize" | "scroll" | "wheel" | "copy"
            )
        {
            return false;
        }
        let tools = ui.global::<ComposeTools>();
        let theme = ui.global::<Theme>();
        // Qt paints and hit-tests in the same logical coordinates Slint uses
        // for the caret. Limit only the raster resolution, never the layout.
        let width = ui.get_editor_width().max(1);
        let height = ui.get_editor_height().max(1);
        let scale = ui
            .window()
            .scale_factor()
            .clamp(0.5, 8.)
            .min(8192. / width.max(height) as f32);
        let mut input = json!({"cmd":cmd,"text":text,"x":x,"y":y,"extend":extend,
            "width":width,"height":height,"ink":hex(theme.get_ink()),
            "accent":hex(theme.get_accent()),"contrast":hex(theme.get_paper())});
        if cmd == "load" {
            input["formatting"] =
                serde_json::from_str(ui.get_formatting().as_str()).unwrap_or(Value::Null);
        } else if cmd == "link" {
            input["caption"] = json!(tools.get_caption().as_str());
        }
        let (pw, ph) = if cmd == "load" && ui.get_panel() != "compose" && !ui.get_quick() {
            (0, 0)
        } else {
            (
                (width as f32 * scale).ceil() as u32,
                (height as f32 * scale).ceil() as u32,
            )
        };
        let mut buffer = SharedPixelBuffer::new(pw, ph);
        let Some(result) = self.run(input, &mut buffer, scale) else {
            ui.set_error("Couldn’t update the editor. Try reopening this draft.".into());
            return false;
        };
        let state = |key: &str| result[key].as_bool().unwrap_or(false);
        let value = |key: &str| result[key].as_f64().unwrap_or_default() as f32;
        let string =
            |key: &str| slint::SharedString::from(result[key].as_str().unwrap_or_default());
        if cmd == "load" || state("changed") {
            ui.set_prose(string("text"));
            ui.set_formatting(result["formatting"].to_string().into());
        }
        if pw > 0 && ph > 0 {
            tools.set_page(Image::from_rgba8_premultiplied(buffer));
        } else {
            tools.set_page(Image::default());
        }
        tools.set_caret_x(value("x"));
        tools.set_caret_y(value("y"));
        tools.set_caret_height(value("height"));
        tools.set_extent(value("extent"));
        tools.set_offset(value("offset"));
        let style = result["style"].as_u64().unwrap_or_default();
        tools.set_bold(style & 1 != 0);
        tools.set_italic(style & 2 != 0);
        tools.set_underline(style & 4 != 0);
        tools.set_strike(style & 8 != 0);
        tools.set_list_kind(string("list"));
        tools.set_linked(state("linked"));
        tools.set_has_selection(state("selected"));
        tools.set_can_undo(state("undo"));
        tools.set_can_redo(state("redo"));
        if result["error"].is_string() {
            ui.set_error(string("error"));
        }
        if cmd == "link-dialog" {
            tools.set_link_error("".into());
            tools.set_caption(string("caption"));
            tools.set_href(string("href"));
            tools.set_existing(state("existing"));
            ui.set_overlay("insert-link".into());
        } else if matches!(cmd, "link" | "unlink") {
            tools.set_link_error(string("linkError"));
            if result["linkError"].is_null() {
                ui.set_overlay("".into());
                ui.invoke_focus_editor();
            }
        }
        state("changed")
    }
}

pub fn connect(ui: &LetterWindow) -> Result<(), &'static str> {
    let editor = Editor::create().ok_or("Failed to create the native editor")?;
    let weak = ui.as_weak();
    ui.global::<ComposeTools>()
        .on_command(move |cmd, text, x, y, extend| {
            weak.upgrade()
                .is_some_and(|ui| editor.command(&ui, &cmd, &text, x, y, extend))
        });
    Ok(())
}
