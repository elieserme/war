# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY src/Decisao.Api/Decisao.Api.csproj src/Decisao.Api/
RUN dotnet restore src/Decisao.Api/Decisao.Api.csproj -r linux-x64
COPY src/ src/
RUN dotnet publish src/Decisao.Api/Decisao.Api.csproj -c Release -r linux-x64 --self-contained false --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
# fontconfig for the PDFs of QuestPDF; tzdata and ICU (America/Sao_Paulo, pt-BR) come with the image
RUN apt-get update && apt-get install -y --no-install-recommends libfontconfig1 curl && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:8080 \
    TZ=America/Sao_Paulo \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false
EXPOSE 8080
USER app
HEALTHCHECK --interval=10s --timeout=3s --start-period=30s CMD curl -fs http://localhost:8080/q/health/live || exit 1
ENTRYPOINT ["dotnet", "Decisao.Api.dll"]
