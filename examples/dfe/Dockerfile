# syntax=docker/dockerfile:1
# ---------------------------------------------------------------------------
# Build stage: Free Pascal 3.2.2 from Ubuntu 24.04, no ACBr dependencies.
# The resulting image runs the mock backend. See README.md for the ACBr build.
# ---------------------------------------------------------------------------
FROM ubuntu:24.04 AS build

ENV DEBIAN_FRONTEND=noninteractive
RUN apt-get update \
    && apt-get install -y --no-install-recommends fpc \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /src
COPY api ./api
COPY vendor ./vendor

RUN mkdir -p api/bin api/lib \
    && fpc -Mdelphi -O2 -Sh \
         -Fuapi/src \
         -Fuvendor/horse/src \
         -FUapi/lib \
         -FEapi/bin \
         api/dfeapi.lpr

# ---------------------------------------------------------------------------
# Runtime stage
# ---------------------------------------------------------------------------
FROM ubuntu:24.04

ENV DEBIAN_FRONTEND=noninteractive
RUN apt-get update \
    && apt-get install -y --no-install-recommends \
         libsqlite3-0 ca-certificates curl \
    && rm -rf /var/lib/apt/lists/* \
    && useradd --system --uid 10001 --home-dir /app --shell /usr/sbin/nologin dfe

WORKDIR /app

COPY --from=build /src/api/bin/dfeapi /app/dfeapi
COPY docs /app/docs
COPY vendor/swagger-ui /app/vendor/swagger-ui
COPY examples /app/examples
COPY db /app/db

RUN mkdir -p /app/data && chown -R dfe:dfe /app

USER dfe

ENV DFE_HOST=0.0.0.0 \
    DFE_PORT=8080 \
    DFE_DATA_DIR=/app/data \
    DFE_BACKEND=mock \
    DFE_LOG_LEVEL=info

EXPOSE 8080

HEALTHCHECK --interval=30s --timeout=5s --start-period=5s --retries=3 \
  CMD curl -fsS "http://127.0.0.1:${DFE_PORT}/health" || exit 1

ENTRYPOINT ["/app/dfeapi"]
