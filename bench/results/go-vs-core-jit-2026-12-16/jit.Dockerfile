FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY api/db ./api/db
COPY core ./core
WORKDIR /src/core/src/Decisao.Core.Api
RUN dotnet publish -c Release -p:PublishAot=false -o /out/api

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
RUN apt-get update \
    && apt-get install -y --no-install-recommends fonts-dejavu-core ca-certificates tzdata \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /out/api/ ./
RUN useradd -r -u 10001 decisao
USER decisao
ENV PORT=8080 TZ=America/Sao_Paulo
EXPOSE 8080
ENTRYPOINT ["dotnet", "Decisao.Core.Api.dll"]
