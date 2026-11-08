// mimalloc: glibc malloc was a large share of the CPU of the earlier Rust API
#[global_allocator]
static GLOBAL: mimalloc::MiMalloc = mimalloc::MiMalloc;

fn main() {
    api::main();
}
