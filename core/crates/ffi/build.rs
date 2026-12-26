use std::env;
use std::fs;
use std::path::PathBuf;

fn main() {
    println!("cargo:rerun-if-changed=src/abi.rs");
    println!("cargo:rerun-if-changed=src/lib.rs");

    if env::var("CARGO_CFG_TARGET_OS").as_deref() == Ok("macos") {
        println!("cargo:rustc-cdylib-link-arg=-Wl,-install_name,@rpath/libctrlshiftesc_core.dylib");
    }

    let manifest_dir = PathBuf::from(
        env::var("CARGO_MANIFEST_DIR").expect("CARGO_MANIFEST_DIR must be set by Cargo"),
    );
    let out_dir = PathBuf::from(env::var("OUT_DIR").expect("OUT_DIR must be set by Cargo"));
    let temp_cs = out_dir.join("NativeMethods.g.cs");

    csbindgen::Builder::default()
        .input_extern_file("src/abi.rs")
        .input_extern_file("src/lib.rs")
        .always_included_types([
            "CseCollector",
            "CseStatus",
            "CseProcessAction",
            "CseServiceAction",
            "CseStartupAction",
            "CseSnapshotBuffer",
            "CsePlatformCapabilities",
            "CseSliceDesc",
            "CseStrRef",
            "CseSnapshotHeader",
            "CseSystemSummary",
            "CseCpuCoreRow",
            "CseDiskRow",
            "CseNetworkRow",
            "CseGpuRow",
            "CseProcessRow",
            "CseStartupAppRow",
            "CseUserSessionRow",
            "CseServiceRow",
        ])
        .csharp_dll_name("ctrlshiftesc_core")
        .csharp_namespace("CtrlShiftEsc.Managed.Interop")
        .csharp_class_name("NativeMethods")
        .csharp_class_accessibility("internal")
        .csharp_use_nint_types(true)
        .csharp_generate_const_filter(|_| true)
        .generate_csharp_file(&temp_cs)
        .expect("csbindgen failed to generate NativeMethods.g.cs");

    let generated = fs::read_to_string(&temp_cs).expect("failed to read generated csbindgen file");
    let target_cs =
        manifest_dir.join("../../../src/CtrlShiftEsc.Managed/Interop/NativeMethods.g.cs");

    if let Some(parent) = target_cs.parent() {
        fs::create_dir_all(parent).expect("failed to create Interop output directory");
    }

    let should_write = match fs::read_to_string(&target_cs) {
        Ok(existing) => existing != generated,
        Err(_) => true,
    };

    if should_write {
        fs::write(&target_cs, generated).expect("failed to write NativeMethods.g.cs");
    }
}
