# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
RUN apt-get update \
    && apt-get install -y --no-install-recommends clang zlib1g-dev curl xz-utils \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /src
COPY Directory.Build.props global.json ./
COPY src/Municipal.cs src/SecretSealer.cs src/FiscalSigning.cs src/
COPY src/Decisao.Core.Api/ src/Decisao.Core.Api/

WORKDIR /src/src/Decisao.Core.Api
ARG TARGETARCH
ARG USE_QUEST_PDF=false
COPY docker/install-typst.sh /tmp/install-typst.sh
RUN sh /tmp/install-typst.sh "$TARGETARCH" /out/bin
RUN case "$TARGETARCH" in arm64) rid=linux-arm64 ;; amd64) rid=linux-x64 ;; *) exit 1 ;; esac \
    && dotnet publish -p:UseQuestPdf="$USE_QUEST_PDF" -c Release -r "$rid" -o /out/api \
    && rm -f /out/api/*.dbg

FROM mcr.microsoft.com/dotnet/runtime-deps:11.0 AS runtime
RUN apt-get update \
    && apt-get install -y --no-install-recommends fonts-dejavu-core ca-certificates tzdata \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app
COPY --from=build /out/bin/typst /usr/local/bin/typst
COPY --from=build /out/api/ ./
RUN useradd -r -u 10001 decisao
USER decisao

ENV PORT=8080 \
    TZ=America/Sao_Paulo
EXPOSE 8080
ENTRYPOINT ["./Decisao.Core.Api"]
