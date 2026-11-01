//! Prints the OpenAPI document of the API, which the Go API (../../api) serves as its contract:
//! cargo run --example openapi > ../../api/internal/docs/openapi.json

fn main() {
    println!("{}", decisao::core::openapi::document());
}
