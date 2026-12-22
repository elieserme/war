# syntax=docker/dockerfile:1
# The ASP.NET Core API (.NET 11) as a Native AOT binary: no JIT and no .NET runtime in the
# image, only the native libraries (SkiaSharp and QuestPDF, libsodium) beside it. Native AOT
# compiles for the machine of the build, so the build stage runs on the platform of the image
# (amd64 or arm64; the CI runner and the server are ARM64), not cross-compiled.
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
# The native toolchain of the ILCompiler (the linker and zlib)
RUN apt-get update && apt-get install -y --no-install-recommends clang zlib1g-dev \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /source
# The packages first, in their own layer: restored again only when the project changes
COPY src/Decisao.Api/Decisao.Api.csproj src/Decisao.Api/
RUN echo linux-$([ "$(dpkg --print-architecture)" = arm64 ] && echo arm64 || echo x64) > /rid \
    && dotnet restore src/Decisao.Api/Decisao.Api.csproj -r $(cat /rid)
COPY src/ src/
RUN dotnet publish src/Decisao.Api/Decisao.Api.csproj -c Release -r $(cat /rid) --no-restore -o /app \
    && rm -f /app/*.dbg

# runtime-deps: the libraries of a .NET binary (libc, OpenSSL, ICU, tzdata), no runtime
FROM mcr.microsoft.com/dotnet/runtime-deps:11.0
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
ENTRYPOINT ["/app/Decisao.Api"]
