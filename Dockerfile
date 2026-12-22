# syntax=docker/dockerfile:1.7
FROM mcr.microsoft.com/dotnet/sdk:11.0@sha256:d50f6bd1a60bcc7a16eb0ea542e5663a7ddba5308a35f106c53e5c4465873831 AS build
WORKDIR /src
ARG SHRINKFRAME_VERSION=1.0.0

COPY Directory.Build.props Directory.Packages.props global.json ShrinkFrame.sln ./
COPY src/ShrinkFrame.Domain/ShrinkFrame.Domain.csproj src/ShrinkFrame.Domain/
COPY src/ShrinkFrame.Domain/packages.lock.json src/ShrinkFrame.Domain/
COPY src/ShrinkFrame.Application/ShrinkFrame.Application.csproj src/ShrinkFrame.Application/
COPY src/ShrinkFrame.Application/packages.lock.json src/ShrinkFrame.Application/
COPY src/ShrinkFrame.Infrastructure/ShrinkFrame.Infrastructure.csproj src/ShrinkFrame.Infrastructure/
COPY src/ShrinkFrame.Infrastructure/packages.lock.json src/ShrinkFrame.Infrastructure/
COPY src/ShrinkFrame.Web/ShrinkFrame.Web.csproj src/ShrinkFrame.Web/
COPY src/ShrinkFrame.Web/packages.lock.json src/ShrinkFrame.Web/
COPY tests/ShrinkFrame.Domain.Tests/ShrinkFrame.Domain.Tests.csproj tests/ShrinkFrame.Domain.Tests/
COPY tests/ShrinkFrame.Domain.Tests/packages.lock.json tests/ShrinkFrame.Domain.Tests/
COPY tests/ShrinkFrame.Infrastructure.Tests/ShrinkFrame.Infrastructure.Tests.csproj tests/ShrinkFrame.Infrastructure.Tests/
COPY tests/ShrinkFrame.Infrastructure.Tests/packages.lock.json tests/ShrinkFrame.Infrastructure.Tests/
RUN dotnet restore ShrinkFrame.sln --locked-mode

COPY src/ src/
RUN dotnet publish src/ShrinkFrame.Web/ShrinkFrame.Web.csproj \
    --configuration Release \
    --no-restore \
    --output /app/publish \
    /p:UseAppHost=false \
    /p:InformationalVersion="${SHRINKFRAME_VERSION}" \
    /p:IncludeSourceRevisionInInformationalVersion=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0@sha256:7307feb1b08419ff3d001b9f0280fbc090f5ec31f8de3caddac5b460e9e284a9 AS runtime

# Ubuntu 26.04 (resolute) packages. The MCR runtime provides apt and a shell for media-tool installation.
# ImageMagick 7 binaries are exposed under the names used by the application and CI.
ARG FFMPEG_VERSION=7:8.0.1-3ubuntu2
ARG IMAGEMAGICK_VERSION=8:7.1.2.18+dfsg1-1
RUN apt-get update \
    && apt-get install --yes --no-install-recommends \
        "ffmpeg=${FFMPEG_VERSION}" \
        "imagemagick-7.q16=${IMAGEMAGICK_VERSION}" \
    && install -d /usr/local/bin \
    && ln -sf /usr/bin/magick-im7.q16 /usr/local/bin/magick \
    && ln -sf /usr/bin/identify-im7.q16 /usr/bin/identify \
    && ln -sf /usr/bin/convert-im7.q16 /usr/bin/convert \
    && ffmpeg -hide_banner -version \
    && ffprobe -hide_banner -version \
    && ffmpeg -hide_banner -encoders 2>/dev/null | grep -q 'libx264' \
    && ffmpeg -hide_banner -encoders 2>/dev/null | grep -q 'libx265' \
    && magick -version \
    && identify -version \
    && magick -list format 2>/dev/null | grep -qi 'WEBP' \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app
COPY --from=build --chown=1654:1654 /app/publish/ ./
RUN install -d -o 1654 -g 1654 -m 0750 /data /data/keys /data/work

ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_EnableDiagnostics=0 \
    DOTNET_RUNNING_IN_CONTAINER=true
EXPOSE 8080
VOLUME ["/data"]

# The MCR image's non-root app user is UID/GID 1654. dotnet remains PID 1 and receives
# SIGTERM directly; ShrinkFrame kills/awaits its own FFmpeg process trees.
USER 1654:1654
HEALTHCHECK --interval=30s --timeout=5s --start-period=30s --retries=3 \
  CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8080; printf 'GET /health/ready HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n' >&3; head -n 1 <&3 | grep -q ' 200 '"]
ENTRYPOINT ["dotnet", "ShrinkFrame.Web.dll"]
