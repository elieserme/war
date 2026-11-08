//! Prints the OpenAPI document of the API: `cargo run -p api --example openapi > openapi.json`
fn main() {
    use std::io::Write;
    std::io::stdout().write_all(&api::openapi::to_json(&api::routes::openapi())).unwrap();
}
