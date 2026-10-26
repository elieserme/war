# syntax=docker/dockerfile:1
# Built natively for the platform of the image (the CI runner and the server are ARM64)
FROM rust:1.98.1-slim-trixie AS build
WORKDIR /source
# The dependencies first, in their own layer: rebuilt only when Cargo.toml or Cargo.lock change
COPY Cargo.toml Cargo.lock ./
RUN mkdir src && echo 'fn main() {}' > src/main.rs && touch src/lib.rs \
    && cargo build --release --locked && rm -rf src
COPY migrations/ migrations/
COPY src/ src/
# The stubs above are older than the sources, so cargo rebuilds the crate itself
RUN touch src/main.rs src/lib.rs && cargo build --release --locked

FROM debian:trixie-slim
# ca-certificates for S3, SMTP and the lookups over TLS; curl for the health check
RUN apt-get update && apt-get install -y --no-install-recommends ca-certificates curl \
    && rm -rf /var/lib/apt/lists/* \
    && useradd --system --uid 1654 --no-create-home app
COPY --from=build /source/target/release/decisao /usr/local/bin/decisao
ENV PORT=8080 \
    TZ=America/Sao_Paulo \
    RUST_LOG=info
EXPOSE 8080
USER app
HEALTHCHECK --interval=10s --timeout=3s --start-period=10s CMD curl -fs http://localhost:8080/q/health/live || exit 1
ENTRYPOINT ["decisao"]
