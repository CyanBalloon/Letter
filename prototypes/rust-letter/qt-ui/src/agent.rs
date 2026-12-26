#[cxx_qt::bridge]
mod qobject {
    unsafe extern "C++" {
        include!("cxx-qt-lib/qstring.h");
        type QString = cxx_qt_lib::QString;
    }
    extern "RustQt" {
        #[qobject]
        #[qml_element]
        type MailAgent = super::Agent;
        #[qinvokable]
        fn dispatch(self: Pin<&mut MailAgent>, action: &QString) -> QString;
        #[qinvokable]
        fn stage(&self);
    }
}
use cxx_qt::CxxQtType;
use cxx_qt_lib::QString;
use std::pin::Pin;

#[derive(Default)]
pub struct Agent {
    model: letter_core::Controller,
}
impl qobject::MailAgent {
    pub fn dispatch(self: Pin<&mut Self>, action: &QString) -> QString {
        let reply = self.rust_mut().get_mut().model.command(&action.to_string());
        QString::from(reply.as_str())
    }
    pub fn stage(&self) {
        letter_core::painted();
    }
}
