# syntax=docker/dockerfile:1
# The ASP.NET Core API (.NET 11). Built for the platform of the image (TARGETARCH: amd64 or
# arm64; the CI runner and the server are ARM64), so the native libraries (SkiaSharp and
# QuestPDF, libsodium) are of the machine that runs it.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG TARGETARCH
WORKDIR /source
# The packages first, in their own layer: restored again only when the project changes
COPY src/Decisao.Api/Decisao.Api.csproj src/Decisao.Api/
RUN echo linux-$([ "$TARGETARCH" = arm64 ] && echo arm64 || echo x64) > /rid \
    && dotnet restore src/Decisao.Api/Decisao.Api.csproj -r $(cat /rid)
COPY src/ src/
RUN dotnet publish src/Decisao.Api/Decisao.Api.csproj -c Release -r $(cat /rid) --self-contained false \
    --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:11.0
# fontconfig for the PDFs of QuestPDF; curl for the health check. tzdata and ICU
# (America/Sao_Paulo, pt-BR) come with the image. The user app (uid 1654) is the image's.
RUN apt-get update && apt-get install -y --no-install-recommends libfontconfig1 curl \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
ENV PORT=8080 \
    TZ=America/Sao_Paulo \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false
EXPOSE 8080
USER app
# Over HTTPS when the API serves TLS (TLS_CERT_FILE); -k because the certificate names the
# domain, not localhost
HEALTHCHECK --interval=10s --timeout=3s --start-period=30s CMD \
    if [ -n "$TLS_CERT_FILE" ]; then curl -fsk "https://localhost:$PORT/health/live"; \
    else curl -fs "http://localhost:$PORT/health/live"; fi || exit 1
# The API; "seed-demo [options]" and "platform-operator ..." are its commands
ENTRYPOINT ["dotnet", "Decisao.Api.dll"]
