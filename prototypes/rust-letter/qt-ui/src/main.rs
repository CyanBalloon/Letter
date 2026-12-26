#![cfg_attr(target_os = "windows", windows_subsystem = "windows")]
mod agent;
use cxx_qt_lib::{QGuiApplication, QQmlApplicationEngine, QString, QUrl};
fn main() {
    letter_core::begin();
    // SAFETY: process startup, before Qt or any other threads have started.
    unsafe {
        std::env::set_var("QT_QUICK_BACKEND", "software");
        std::env::set_var("QSG_RENDER_LOOP", "basic");
    }
    let mut app = QGuiApplication::new();
    app.pin_mut()
        .set_application_name(&QString::from("Letter Qt"));
    let mut engine = QQmlApplicationEngine::new();
    engine
        .pin_mut()
        .load(&QUrl::from("qrc:/qt/qml/Letter/Preview/Main.qml"));
    app.pin_mut().exec();
}
