//! Filter middle clicks before Slint routes them to text, links or attachments.
use crate::{AutoScroll, LetterWindow};
use slint::ComponentHandle;
use slint::winit_030::{
    EventResult::{self, PreventDefault, Propagate},
    winit::{
        dpi::LogicalPosition,
        event::{ElementState, MouseButton, WindowEvent},
        keyboard::{Key, NamedKey},
    },
};

#[derive(Default)]
pub struct Gesture {
    pointer: Option<LogicalPosition<f32>>,
    consumed: Option<MouseButton>,
    dragging: bool,
    held: bool,
}

impl Gesture {
    pub fn handle(&mut self, ui: &LetterWindow, event: &WindowEvent) -> EventResult {
        use WindowEvent::*;
        match event {
            CursorMoved { position, .. } => {
                let mut p = position.to_logical::<f32>(ui.window().scale_factor().into());
                p.y -= ui.get_content_top();
                self.pointer = Some(p);
                let mut scroll = ui.get_auto_scroll();
                if scroll.active {
                    // Logical pixels per frame. A quiet center lets a click latch even
                    // when the mouse moves slightly as the wheel is released.
                    let dy = p.y - scroll.y;
                    let distance = (dy.abs() - 8.).max(0.);
                    self.dragging |= distance > 0.;
                    scroll.step = dy.signum() * (distance * (0.055 + distance * 0.001)).min(36.);
                    ui.set_auto_scroll(scroll);
                }
            }
            MouseInput {
                state: ElementState::Pressed,
                button,
                ..
            } => {
                if ui.get_auto_scroll().active {
                    ui.set_auto_scroll(AutoScroll::default());
                } else if *button == MouseButton::Middle
                    && !self.held
                    && let Some(p) = self.pointer
                    && ui.invoke_can_autoscroll(p.x, p.y)
                {
                    self.dragging = false;
                    ui.set_auto_scroll(AutoScroll {
                        active: true,
                        x: p.x,
                        y: p.y,
                        step: 0.,
                    });
                } else {
                    self.held = true;
                    return Propagate;
                }
                // Swallow both halves of a cancel click, including over a link.
                self.consumed = Some(*button);
                return PreventDefault;
            }
            MouseInput {
                state: ElementState::Released,
                button,
                ..
            } => {
                if self.consumed == Some(*button) {
                    self.consumed = None;
                    if *button == MouseButton::Middle && self.dragging {
                        ui.set_auto_scroll(AutoScroll::default());
                    }
                    return PreventDefault;
                }
                self.held = false;
            }
            KeyboardInput { event, .. }
                if event.state.is_pressed() && ui.get_auto_scroll().active =>
            {
                ui.set_auto_scroll(AutoScroll::default());
                if event.logical_key == Key::Named(NamedKey::Escape) {
                    return PreventDefault;
                }
            }
            Focused(false) | Occluded(true) | CursorLeft { .. } => {
                *self = Self::default();
                ui.set_auto_scroll(AutoScroll::default());
            }
            MouseWheel { .. } | Resized(_) | ScaleFactorChanged { .. } => {
                if ui.get_auto_scroll().active {
                    ui.set_auto_scroll(AutoScroll::default());
                }
            }
            _ => {}
        }
        Propagate
    }
}
