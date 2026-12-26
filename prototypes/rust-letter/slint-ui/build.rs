include!("../windows_icon.rs");
fn main() {
    add_icon();
    slint_build::compile("ui/letter.slint").expect("compile Letter UI");
}
