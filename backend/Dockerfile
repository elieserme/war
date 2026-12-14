# syntax=docker/dockerfile:1
FROM rust:1-bookworm AS build
WORKDIR /source

# Cache dependencies in a dedicated layer
COPY Cargo.toml Cargo.lock* ./
RUN mkdir -p src && echo "fn main() {}" > src/main.rs
RUN cargo build --release && rm -rf src

# Build the real binary with embedded SQLx migrations
COPY migrations ./migrations
COPY src ./src
RUN touch src/main.rs && cargo build --release

FROM debian:bookworm-slim
RUN apt-get update && apt-get install -y --no-install-recommends ca-certificates curl \
    && rm -rf /var/lib/apt/lists/* \
    && useradd --system --uid 1654 --no-create-home app

COPY --from=build /source/target/release/decisao /usr/local/bin/decisao

ENV PORT=8080 \
    TZ=America/Sao_Paulo \
    MALLOC_ARENA_MAX=2

EXPOSE 8080
USER app

# Loopback connections are exempt from mTLS so container healthchecks succeed over HTTPS
HEALTHCHECK --interval=10s --timeout=3s --start-period=10s CMD \
    if [ -n "$TLS_CERT_FILE" ]; then curl -fsk "https://localhost:$PORT/health/live"; \
    else curl -fs "http://localhost:$PORT/health/live"; fi || exit 1

ENTRYPOINT ["decisao"]
