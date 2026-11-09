# syntax=docker/dockerfile:1
# Built natively for the platform of the image (the CI runner and the server are ARM64)
FROM golang:1.27.3-trixie AS build
WORKDIR /source
# The modules first, in their own layer: downloaded again only when go.mod or go.sum change
COPY go.mod go.sum ./
RUN go mod download
COPY . .
# -tags pprof adds the profiles on :6060 (benchmarks only, cmd/decisao/pprof.go)
ARG TAGS=""
RUN CGO_ENABLED=0 go build -trimpath -tags "$TAGS" -ldflags="-s -w" -o /decisao ./cmd/decisao

FROM debian:trixie-slim
# ca-certificates for S3, SMTP and the lookups over TLS; curl for the health check
RUN apt-get update && apt-get install -y --no-install-recommends ca-certificates curl \
    && rm -rf /var/lib/apt/lists/* \
    && useradd --system --uid 1654 --no-create-home app
COPY --from=build /decisao /usr/local/bin/decisao
# The migrations and Atlas, which applies them (the migrate service of the compose files,
# with decisao privileged after it): an image carries the schema it was built for
COPY --from=arigaio/atlas:1.3.5-community /atlas /usr/local/bin/atlas
COPY db/migrations /migrations
ENV PORT=8080 \
    TZ=America/Sao_Paulo
EXPOSE 8080
USER app
# Over HTTPS when the API serves TLS (TLS_CERT_FILE); -k because the certificate names the
# domain, not localhost
HEALTHCHECK --interval=10s --timeout=3s --start-period=10s CMD \
    if [ -n "$TLS_CERT_FILE" ]; then curl -fsk "https://localhost:$PORT/health/live"; \
    else curl -fs "http://localhost:$PORT/health/live"; fi || exit 1
ENTRYPOINT ["decisao"]
