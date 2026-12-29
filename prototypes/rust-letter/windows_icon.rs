// Shared build helper. Include Letter's existing icon in both Windows executables.
use std::{env, path::PathBuf, process::Command};

fn add_icon() {
    if env::var("CARGO_CFG_TARGET_ENV").as_deref() != Ok("msvc") {
        return;
    }
    let assets = PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("../assets");
    let out = PathBuf::from(env::var_os("OUT_DIR").unwrap()).join("Letter.res");
    println!("cargo:rerun-if-changed=../assets/Letter.ico");
    println!("cargo:rerun-if-changed=../assets/Letter.rc");
    let sdk = env::var_os("ProgramFiles(x86)")
        .map(PathBuf::from)
        .unwrap_or_default()
        .join("Windows Kits/10/bin");
    let rc = sdk
        .read_dir()
        .ok()
        .into_iter()
        .flatten()
        .flatten()
        .map(|entry| entry.path().join("x64/rc.exe"))
        .filter(|path| path.is_file())
        .max()
        .unwrap_or_else(|| "rc.exe".into());
    let mut compiler = Command::new(rc);
    if env!("CARGO_PKG_NAME") == "letter-live" {
        compiler.args([
            "/d",
            concat!("LETTER_MAJOR=", env!("CARGO_PKG_VERSION_MAJOR")),
            "/d",
            concat!("LETTER_MINOR=", env!("CARGO_PKG_VERSION_MINOR")),
            "/d",
            concat!("LETTER_PATCH=", env!("CARGO_PKG_VERSION_PATCH")),
            "/d",
            concat!("LETTER_VERSION=\"", env!("CARGO_PKG_VERSION"), "\""),
        ]);
    }
    let res = compiler
        .current_dir(assets)
        .args(["/nologo", "/fo"])
        .arg(&out)
        .arg("Letter.rc")
        .status();
    if res.is_ok_and(|status| status.success()) {
        println!("cargo:rustc-link-arg-bins={}", out.display());
    } else {
        println!("cargo:warning=Windows SDK rc.exe unavailable. Skipping the optional icon.");
    }
}
