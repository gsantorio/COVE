# syntax=docker/dockerfile:1
# COVE application image. Base images are pinned by digest (see deploy/compose/images.lock).
# No secrets are passed as build arguments or copied into layers.
ARG NODE_IMAGE=node:22-alpine@sha256:83d923b3c7447fd998cbada9d918d67f64efc7375a104f4ce681f0e8cd496400
ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0@sha256:75e4e163eab3277548a21815b44d3ac4aef3ecfd86150ab7543ba9074555dc2e
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0@sha256:48d998547a4ababd526e52f9d11420393ca8671648025978813ec7f46feae8b4

FROM ${NODE_IMAGE} AS web
WORKDIR /web
COPY src/Cove.Web/package.json src/Cove.Web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY contracts/openapi /contracts/openapi
# The console shows the product's version on About; vite reads it from this file, two folders up as in the repository.
COPY Directory.Build.props /Directory.Build.props
COPY src/Cove.Web/ ./
RUN npm run build

FROM ${SDK_IMAGE} AS build
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
WORKDIR /src
COPY global.json Directory.Build.props Cove.sln dotnet-tools.json ./
COPY src/Cove.Domain/Cove.Domain.csproj src/Cove.Domain/packages.lock.json src/Cove.Domain/
COPY src/Cove.Connectors/Cove.Connectors.csproj src/Cove.Connectors/packages.lock.json src/Cove.Connectors/
COPY src/Cove.Connectors.Relay/Cove.Connectors.Relay.csproj src/Cove.Connectors.Relay/packages.lock.json src/Cove.Connectors.Relay/
COPY src/Cove.Data/Cove.Data.csproj src/Cove.Data/packages.lock.json src/Cove.Data/
COPY src/Cove.Reporting/Cove.Reporting.csproj src/Cove.Reporting/packages.lock.json src/Cove.Reporting/
COPY src/Cove.Offline/Cove.Offline.csproj src/Cove.Offline/packages.lock.json src/Cove.Offline/
COPY src/Cove.Api/Cove.Api.csproj src/Cove.Api/packages.lock.json src/Cove.Api/
COPY src/Cove.Worker/Cove.Worker.csproj src/Cove.Worker/packages.lock.json src/Cove.Worker/
RUN dotnet restore src/Cove.Api/Cove.Api.csproj --locked-mode && dotnet restore src/Cove.Worker/Cove.Worker.csproj --locked-mode
COPY src/Cove.Domain src/Cove.Domain
COPY src/Cove.Connectors src/Cove.Connectors
COPY src/Cove.Connectors.Relay src/Cove.Connectors.Relay
# The connectors assembly embeds the pinned CycloneDX schemas.
COPY contracts/schemas/cyclonedx contracts/schemas/cyclonedx
COPY src/Cove.Data src/Cove.Data
COPY src/Cove.Reporting src/Cove.Reporting
COPY src/Cove.Offline src/Cove.Offline
COPY src/Cove.Api src/Cove.Api
COPY src/Cove.Worker src/Cove.Worker
RUN dotnet publish src/Cove.Api/Cove.Api.csproj -c Release --no-restore -o /out/api \
 && dotnet publish src/Cove.Worker/Cove.Worker.csproj -c Release --no-restore -o /out/worker

FROM ${RUNTIME_IMAGE} AS runtime
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 ASPNETCORE_HTTP_PORTS=8080 DOTNET_gcServer=0
# Writable state lives only on mounted volumes owned by the non-root user (arbitrary UIDs in group 0 also work).
RUN mkdir -p /var/lib/cove/evidence /var/lib/cove/keys && chown -R ${APP_UID}:0 /var/lib/cove && chmod -R g=u /var/lib/cove
COPY --from=build /out/api /app/api
COPY --from=build /out/worker /app/worker
COPY --from=web /web/dist /app/api/wwwroot
USER ${APP_UID}
WORKDIR /app/api
EXPOSE 8080
ENTRYPOINT ["dotnet", "/app/api/Cove.Api.dll"]
