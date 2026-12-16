fn main() {
    println!("cargo:rerun-if-changed=img/gptam.ico");
    println!("cargo:rerun-if-changed=img/gptam.rc");
    embed_resource::compile_for("img/gptam.rc", ["GPTAM"], embed_resource::NONE)
        .manifest_required()
        .expect("compile GPTAM Windows icon");
}
