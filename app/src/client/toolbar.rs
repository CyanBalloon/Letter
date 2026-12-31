use super::*;
use crate::{ReaderAction, ToolbarLayout};
use slint::{Model, ModelRc};

const DEFAULTS: &[&str] = &["archive", "trash", "report-junk", "image-menu"];

// Keep the user's choices independent of the current message and pane width.
// Unselected and overflow actions remain available through More.
pub(super) fn arrange(
    actions: ModelRc<ReaderAction>,
    selected: ModelRc<SharedString>,
    capacity: i32,
) -> ToolbarLayout {
    let mut choices = Vec::new();
    let mut buttons = Vec::new();
    let mut menu = Vec::new();
    let mut image_slot = -1;
    for mut item in actions.iter() {
        item.chosen = selected.iter().any(|id| id == item.command);
        choices.push(item.clone());
        if !item.applicable {
            continue;
        }
        if item.chosen && (buttons.len() as i32) < capacity {
            if item.command == "image-menu" {
                image_slot = buttons.len() as i32;
            }
            buttons.push(item);
        } else {
            menu.push(item);
        }
    }
    ToolbarLayout {
        has_reply: buttons.iter().any(|item| item.command == "reply"),
        has_forward: buttons.iter().any(|item| item.command == "forward"),
        choices: model(choices.into_iter()),
        buttons: model(buttons.into_iter()),
        menu: model(menu.into_iter()),
        image_slot,
    }
}

impl Client {
    pub(super) fn apply_toolbar(&self) {
        // An empty list is intentional. Only an unset preference uses the defaults.
        let tools = match self.desk.options["readerToolbar"].as_array() {
            Some(items) => model(
                items
                    .iter()
                    .filter_map(Value::as_str)
                    .map(SharedString::from),
            ),
            None => model(DEFAULTS.iter().copied().map(SharedString::from)),
        };
        self.ui.set_reader_tools(tools);
    }

    pub(super) fn change_toolbar(&mut self, id: &str) {
        if id == "defaults" {
            if let Some(prefs) = self.desk.options.as_object_mut() {
                prefs.remove("readerToolbar");
            }
        } else {
            let choices = self.ui.get_toolbar().choices;
            if !choices.iter().any(|item| item.command == id) {
                return;
            }
            let selected: Vec<String> = choices
                .iter()
                .filter(|item| item.chosen != (item.command == id))
                .map(|item| item.command.to_string())
                .collect();
            self.desk.options["readerToolbar"] = json!(selected);
        }
        self.apply_toolbar();
        self.prefs();
    }
}
