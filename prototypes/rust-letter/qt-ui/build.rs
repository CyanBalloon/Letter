include!("../windows_icon.rs");
use cxx_qt_build::{CxxQtBuilder, QmlModule};
fn main() {
    add_icon();
    CxxQtBuilder::new_qml_module(QmlModule::new("Letter.Preview").qml_file("Main.qml"))
        .qt_module("Gui")
        .qt_module("Quick")
        .cpp_file("src/maildocument.h")
        .include_dir("src")
        .file("src/agent.rs")
        .build();
}
