# syntax=docker/dockerfile:1
# Só x86-64: o ACBr ainda não compila para ARM64 (em Mac/ARM, o Docker emula amd64).
#
#   docker build --platform linux/amd64 -t dfe .

FROM --platform=linux/amd64 ubuntu:24.04 AS build
ENV DEBIAN_FRONTEND=noninteractive
# FPC 3.2.2, as fontes do Lazarus 3.0 (LazUtils e LCL nogui, que o ACBr usa) e as
# bibliotecas de desenvolvimento a que o binário se liga
RUN apt-get update && apt-get install -y --no-install-recommends \
      fpc lazarus-src subversion curl ca-certificates libssl-dev libsqlite3-dev \
    && rm -rf /var/lib/apt/lists/*

# O ACBr em camada própria: só é baixado de novo quando a revisão muda
ARG ACBR_REV=49770
COPY scripts/fetch-acbr.sh /usr/local/bin/fetch-acbr.sh
RUN ACBR_DIR=/opt/acbr ACBR_REV=$ACBR_REV fetch-acbr.sh

WORKDIR /src
# O Scalar da página /docs e as fontes dele (npm, sha512 conferido), em camada própria
COPY scripts/fetch-scalar.sh scripts/fetch-scalar.sh
RUN SCALAR_DIR=/src/build/scalar ./scripts/fetch-scalar.sh
COPY scripts/build.sh scripts/build.sh
COPY docs docs
COPY src src
RUN ACBR_DIR=/opt/acbr BUILD_DIR=/src/build ./scripts/build.sh \
    || (tail -50 /src/build/build.log; exit 1)

FROM --platform=linux/amd64 ubuntu:24.04
ENV DEBIAN_FRONTEND=noninteractive
# OpenSSL 3 (TLS do servidor, assinatura e comunicação com SEFAZ/prefeituras/bancos),
# libxml2 (assinatura e validação de schema do ACBr), SQLite, fuso horário e curl
# para o health check. O ACBr carrega libxml2/libssl/libcrypto pelo nome sem
# versão (".so"), que no Ubuntu só vem nos pacotes -dev: os links resolvem isso.
RUN apt-get update && apt-get install -y --no-install-recommends \
      libssl3t64 libxml2 libsqlite3-0 ca-certificates tzdata curl \
    && rm -rf /var/lib/apt/lists/* \
    && cd /usr/lib/x86_64-linux-gnu \
    && ln -sf libxml2.so.2 libxml2.so \
    && ln -sf libssl.so.3 libssl.so \
    && ln -sf libcrypto.so.3 libcrypto.so \
    && useradd --system --uid 1654 --no-create-home app \
    && mkdir -p /data /certs && chown app /data

COPY --from=build /src/build/dfe /usr/local/bin/dfe
COPY --from=build /opt/acbr/Schemas /opt/dfe/schemas
COPY --from=build /opt/acbr/REVISION /opt/dfe/ACBR_REVISION
# logotipos dos bancos (NNN.png) usados no PDF dos boletos
COPY --from=build /opt/acbr/Fontes/ACBrBoleto/Logos/Colorido/png /opt/dfe/boleto-logos

ENV TZ=America/Sao_Paulo \
    DFE_DATA_DIR=/data \
    DFE_SCHEMAS_DIR=/opt/dfe/schemas \
    DFE_BOLETO_LOGOS_DIR=/opt/dfe/boleto-logos \
    DFE_HTTP_PORT=8080 \
    DFE_HTTP_BIND=0.0.0.0
VOLUME /data
EXPOSE 8080 8443
USER app
HEALTHCHECK --interval=15s --timeout=3s --start-period=10s CMD \
    curl -fs "http://127.0.0.1:${DFE_HTTP_PORT}/health" || exit 1
ENTRYPOINT ["dfe"]
CMD ["serve"]
