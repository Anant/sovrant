# Sovrant Web, monolithic: the browser UI with the whole runtime in one container.
# See docs/docker.md. (The Server has no image yet.)

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1
WORKDIR /src
COPY . .
RUN dotnet publish src/Sovrant.Web/Sovrant.Web.csproj -c Release -o /publish

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime

# curl: health check. git: importing skills. libgomp1: voice input. fonts-dejavu-core: PDF export.
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl git libgomp1 fonts-dejavu-core \
    && rm -rf /var/lib/apt/lists/*

# Everything Sovrant keeps (database, encryption key, files, logs, settings) lives under
# the home folder, so one volume at /data holds it all.
RUN mkdir /data && chown $APP_UID:$APP_UID /data
ENV HOME=/data \
    SOVRANT_WEB_PORT=5100 \
    ASPNETCORE_HTTP_PORTS= \
    DOTNET_CLI_TELEMETRY_OPTOUT=1

WORKDIR /app
COPY --from=build /publish .
VOLUME /data
USER $APP_UID
EXPOSE 5100
HEALTHCHECK --interval=30s --timeout=5s --start-period=30s \
    CMD curl -fsS "http://localhost:${SOVRANT_WEB_PORT}/ready" || exit 1
ENTRYPOINT ["dotnet", "Sovrant.Web.dll"]
