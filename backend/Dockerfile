FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /source
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/Decisao.Api/*.csproj src/Decisao.Api/
COPY src/Decisao.Worker/*.csproj src/Decisao.Worker/
COPY src/Decisao.Infrastructure/*.csproj src/Decisao.Infrastructure/
COPY src/Decisao.Domain/*.csproj src/Decisao.Domain/
COPY src/Decisao.Nfce/*.csproj src/Decisao.Nfce/
RUN dotnet restore src/Decisao.Api && dotnet restore src/Decisao.Worker
COPY src/ src/
RUN dotnet publish src/Decisao.Api -c Release --no-restore -o /out/api -p:UseAppHost=false \
 && dotnet publish src/Decisao.Worker -c Release --no-restore -o /out/worker -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0
WORKDIR /app
COPY --from=build /out/api/ ./
COPY --from=build /out/worker/ /worker/
RUN mkdir -p /keys/auth /keys/mail /keys/fiscal && chown -R app:app /keys
ENV ASPNETCORE_HTTP_PORTS=8080 DOTNET_EnableDiagnostics=0
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet","Decisao.Api.dll"]
