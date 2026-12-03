# syntax=docker/dockerfile:1
# One image per commit for api, worker and migrate; APP_ROLE selects the mode (INFRASTRUCTURE §1).

# --- 1. Front end: React + Vite build -------------------------------------------------------------
FROM node:26.13.1-bookworm-slim AS web
WORKDIR /web
COPY web/package.json web/package-lock.json web/.npmrc ./
RUN npm ci --no-audit
COPY web/ ./
# Source maps are built `hidden` (no sourceMappingURL) and are never shipped in the image.
RUN npm run build && find dist -name '*.map' -delete

# --- 2. Back end: restore and publish the Host ----------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:10.0.401 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY tools/ tools/
COPY infra/database/ infra/database/
COPY src/ src/
# BO-MKT-07: the Market module embeds the web i18n JSON as the UI message bundle.
COPY web/src/ web/src/
RUN dotnet restore src/CoreIns.Host/CoreIns.Host.csproj
RUN dotnet publish src/CoreIns.Host/CoreIns.Host.csproj --configuration Release --no-restore --output /app \
    -p:ContinuousIntegrationBuild=true

# --- 3. Runtime: ASP.NET Core, non-root -----------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0.13 AS runtime
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_RUNNING_IN_CONTAINER=true \
    TZ=UTC
# NX-EC-03: the business time zone (Europe/Athens) must exist; the app also refuses to start without it, never falling back to UTC.
RUN test -f /usr/share/zoneinfo/Europe/Athens     || (apt-get update && apt-get install -y --no-install-recommends tzdata && rm -rf /var/lib/apt/lists/*)     && test -f /usr/share/zoneinfo/Europe/Athens
COPY --from=build /app ./
COPY --from=web /web/dist ./wwwroot
# The base image's built-in unprivileged user (UID 1654).
USER $APP_UID
EXPOSE 8080
# NX-OT-13: the image has no curl/wget, so probe /health/live with bash's /dev/tcp (exit 0 only on an HTTP 200).
HEALTHCHECK --interval=30s --timeout=5s --start-period=60s --retries=3     CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8080 && printf 'GET /health/live HTTP/1.0\r\nHost: localhost\r\n\r\n' >&3 && head -n1 <&3 | grep -q ' 200'"]
ENTRYPOINT ["dotnet", "CoreIns.Host.dll"]
