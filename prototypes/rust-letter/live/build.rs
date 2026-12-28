include!("../windows_icon.rs");

fn qt_path(name: &str) -> PathBuf {
    let cmd = env::var_os("QMAKE").unwrap_or_else(|| "qmake".into());
    let result = Command::new(cmd)
        .args(["-query", name])
        .output()
        .expect("Qt 6 qmake missing");
    assert!(result.status.success());
    PathBuf::from(String::from_utf8(result.stdout).unwrap().trim())
}

fn main() {
    add_icon();
    println!("cargo:rerun-if-env-changed=QMAKE");
    println!("cargo:rerun-if-changed=src/document.cpp");
    println!("cargo:rerun-if-changed=src/editor.cpp");
    println!("cargo:rerun-if-changed=../windows_icon.rs");
    println!("cargo:rerun-if-env-changed=DOTNET_NATIVE_HEADERS");
    let runtime =
        PathBuf::from(env::var_os("DOTNET_NATIVE_HEADERS").expect("Set DOTNET_NATIVE_HEADERS"));
    println!("cargo:rerun-if-changed=src/host.cpp");
    println!("cargo:rerun-if-changed=src/flow.hpp");
    println!("cargo:rustc-link-search=native={}", runtime.display());
    println!("cargo:rustc-link-lib=dylib=nethost");
    println!("cargo:rustc-link-lib=Shell32");
    println!("cargo:rustc-link-lib=Comdlg32");
    println!("cargo:rustc-link-lib=Comctl32");
    println!("cargo:rustc-link-lib=Ole32");
    println!("cargo:rustc-link-lib=Advapi32");
    let headers = qt_path("QT_INSTALL_HEADERS");
    let mut native = cc::Build::new();
    if env::var_os("CARGO_FEATURE_QA").is_some() {
        native.define("LETTER_TESTS", None);
    }
    native
        .cpp(true)
        .std("c++17")
        .flag_if_supported("/Zc:__cplusplus")
        .flag_if_supported("/permissive-")
        .flag_if_supported("/utf-8")
        .flag_if_supported("/EHsc")
        .include(&headers)
        .include(headers.join("QtCore"))
        .include(headers.join("QtGui"))
        .define("QT_NO_DEBUG", None)
        .include(runtime)
        .file("src/host.cpp")
        .file("src/document.cpp")
        .file("src/editor.cpp")
        .compile("letter_document");
    println!(
        "cargo:rustc-link-search=native={}",
        qt_path("QT_INSTALL_LIBS").display()
    );
    for lib in ["Qt6Gui", "Qt6Core"] {
        println!("cargo:rustc-link-lib=dylib={lib}");
    }
    slint_build::compile("ui/letter.slint").expect("compile the Slint mail window");
}
