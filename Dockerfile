# syntax=docker/dockerfile:1

# See "Container image" in AGENTS.md.

# Keep the Node.js version equal to src/CretFlow.Web/.nvmrc.
FROM --platform=$BUILDPLATFORM node:24.22.0-trixie-slim@sha256:a6155384446670e9719bdc4fd0ebe4d4b29fb32a8d6aa523da3547a6cfbcf22c AS frontend
WORKDIR /src/src/CretFlow.Web
COPY src/CretFlow.Web/package.json src/CretFlow.Web/package-lock.json ./
RUN npm ci
COPY src/CretFlow.Web/ ./
RUN npm run build

# The SDK band follows global.json.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0.405-noble@sha256:aff8e56307cc2389d1b07d60a2d9512402361d445be6e24630e1edf89ae50bcd AS build
ARG TARGETARCH
# The version is passed by every build: CI derives it from .release-please-manifest.json
# (scripts/image-version.mjs); a local build names its own, as in AGENTS.md.
ARG VERSION
RUN test -n "$VERSION" || { echo "Pass the version: --build-arg VERSION=<version>" >&2; exit 1; }
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/ src/
COPY --from=frontend /src/src/CretFlow.Api/wwwroot/ src/CretFlow.Api/wwwroot/
# One platform at a time holds the package cache: two restores that unpack into it together lose each other's files.
RUN --mount=type=cache,id=cretflow-nuget,target=/root/.nuget/packages,sharing=locked \
    dotnet publish src/CretFlow.Api/CretFlow.Api.csproj \
        --configuration Release \
        --arch "$TARGETARCH" \
        --no-self-contained \
        -p:UseAppHost=false \
        -p:Version="$VERSION" \
        --output /app
# Readable by the non-root user whatever the file modes of the checkout were.
RUN chmod -R u=rwX,go=rX /app \
    && mkdir -p /volumes/data /volumes/keys

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16-noble-chiseled@sha256:2721816bf06e13da5a162a9e3ee759ae475697f75730e25cca647976034896e0
ARG VERSION
LABEL org.opencontainers.image.title="CretFlow" \
      org.opencontainers.image.description="Personal automations between the systems you work in, on your own server." \
      org.opencontainers.image.source="https://github.com/yveslaurentcreton/CretFlow" \
      org.opencontainers.image.licenses="MIT" \
      org.opencontainers.image.version="$VERSION"
# The data and key ring directories belong to the non-root user, so new volumes mounted there do too.
COPY --from=build --chown=$APP_UID:$APP_UID /volumes/ /
WORKDIR /app
COPY --from=build /app/ ./
USER $APP_UID
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=10s --start-period=60s --retries=3 \
    CMD ["dotnet", "CretFlow.Api.dll", "healthcheck"]
ENTRYPOINT ["dotnet", "CretFlow.Api.dll"]
