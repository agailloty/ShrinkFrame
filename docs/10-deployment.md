# Deployment and operations

## Container topology

> **Password required / LAN only:** set a unique `SHRINKFRAME_PASSWORD` in the ignored `.env` file before startup.
> The application refuses to start without it. Bind and firewall ShrinkFrame to a trusted LAN or Tailscale network;
> direct public Internet exposure remains unsupported.

The Docker Compose file defines one ShrinkFrame service using its configured immutable full image reference,
one persistent named volume mounted at `/data`, HTTP exposure, restart policy, and health check. It pulls the
published release rather than building a local image. No reverse proxy is bundled.

The final runtime image:

- uses a pinned ASP.NET Core 11 MCR runtime base;
- includes pinned ffmpeg/ffprobe versions;
- runs non-root;
- supports a documented host UID/GID volume-permission strategy;
- writes only to `/data` and necessary temporary paths;
- exposes a health endpoint;
- uses an init or correct process behavior so FFmpeg children receive termination.

## Audited image and FFmpeg policy

Audit date: 2026-12-22.

The build and runtime stages use these public MCR images, pinned by multi-architecture index digest so the same
Dockerfile resolves identically on GitHub Actions:

- SDK: `mcr.microsoft.com/dotnet/sdk:11.0@sha256:d50f6bd1a60bcc7a16eb0ea542e5663a7ddba5308a35f106c53e5c4465873831`;
- runtime: `mcr.microsoft.com/dotnet/aspnet:11.0@sha256:7307feb1b08419ff3d001b9f0280fbc090f5ec31f8de3caddac5b460e9e284a9`.

The runtime is Ubuntu 26.04 (resolute), includes `apt` and bash, and provides the non-root `app` user (UID/GID 1654).

Ubuntu 26.04 provides the following fail-closed package versions:

- `ffmpeg=7:8.0.1-3ubuntu2`, including `ffprobe`, `libx264`, and `libx265`;
- `imagemagick-7.q16=8:7.1.2.18+dfsg1-1`, including the WebP coder.

The Dockerfile verifies FFmpeg/ffprobe versions, both encoders, ImageMagick versions, and WebP support during
the build, then removes apt lists. The MCR runtime is retained because FFmpeg and ImageMagick are installed with
`apt` and the healthcheck uses bash. `/data`, `/data/keys`, and `/data/work` are owned by `1654:1654`. For a bind
mount, create the host directory and `chown 1654:1654` it before startup.

References accessed 2026-12-22:

- .NET container images: <https://github.com/dotnet/dotnet-docker>
- Ubuntu FFmpeg package: <https://packages.ubuntu.com/resolute/ffmpeg>
- Ubuntu ImageMagick package: <https://packages.ubuntu.com/resolute/imagemagick>

## Configuration

Configuration uses ASP.NET Core environment-variable names (double underscore means a configuration colon):

```text
ConnectionStrings__ShrinkFrame=Data Source=/data/shrinkframe.db;Default Timeout=5;Pooling=True
DataProtection__KeyRingPath=/data/keys
Storage__WorkRoot=/data/work
Storage__ReserveBytes=5368709120
BrowserUploads__MaximumFileSizeBytes=21474836480
BrowserUploads__AllowedOrigins__0=http://localhost:5080
Worker__CompressionConcurrency=1
Worker__AcquisitionConcurrency=2
Worker__ShutdownTimeoutSeconds=30
AllowedHosts=localhost;127.0.0.1
```

`PasswordAuthentication__Password` is populated by Compose from `SHRINKFRAME_PASSWORD`; it intentionally has no
checked-in value. The application validates that it is non-empty and non-whitespace at startup.

Do not configure Immich API keys through ordinary checked-in Compose values. Connections are added in the UI and encrypted using the persisted Data Protection key ring.

Compose exposes the required `SHRINKFRAME_PASSWORD` and convenience variables `SHRINKFRAME_HTTP_PORT`,
`SHRINKFRAME_ALLOWED_HOSTS`, `SHRINKFRAME_ORIGIN`, `SHRINKFRAME_RESERVE_BYTES`, `SHRINKFRAME_MAX_INPUT_BYTES`,
`SHRINKFRAME_COMPRESSION_CONCURRENCY`, and `SHRINKFRAME_ACQUISITION_CONCURRENCY`. The checked-in values are
secret-free. Copy `.env.example` to the ignored `.env` file and adjust the public hostname or IP before
startup. Set host/origin values to the browser-visible address; origins include scheme and port. Never put
Immich API keys in `.env`.

## Build version

The Dockerfile accepts `SHRINKFRAME_VERSION` (default `1.0.0`) and passes it to `dotnet publish` as the
assembly informational version, with source-revision suffixes disabled. The Blazor layout, navigation, and
Settings/About page read that assembly metadata. The tag publication workflow passes `GITHUB_REF_NAME` as the
same build argument and OCI version label, so the displayed value matches the delivered image tag.

For a local image build, use:

```bash
docker build --build-arg SHRINKFRAME_VERSION=v1.3.0 --tag shrinkframe:local .
```

## Health

- `/health/live`: process liveness only.
- `/health/ready`: database reachable/migrated, work path writable, ffmpeg and ffprobe executable.
- `/health/details`: the same readiness decision with component details and disk byte counts.
- Low disk is degraded readiness/detail, not necessarily liveness failure.
- Immich connection outages do not make ShrinkFrame itself unhealthy.

Health endpoints are intentionally anonymous for container orchestration. They do not expose Immich API keys or
application data; application pages other than sign-in/error, Blazor negotiation, and `/api` endpoints require
authentication.

`AllowedHosts` must list the deployment hostnames/IP addresses. `BrowserUploads:AllowedOrigins` must list
their complete HTTP(S) origins, including non-default ports. The checked-in defaults accept loopback only.

## Shutdown

Stop accepting new work, signal running media processes, wait up to the configured 30 seconds, kill remaining process trees, clean partial outputs when safe, and persist active work as Interrupted. Never claim graceful completion when the process was killed.

`dotnet` is the container entrypoint and PID 1, so SIGTERM reaches the host directly. Compose allows 35 seconds,
five seconds longer than the application timeout. ShrinkFrame owns and terminates FFmpeg process trees. Use
`docker compose stop`; do not use `docker kill` for routine operation.

## Backup and restore

The named volume is the complete durable unit: SQLite database plus `-wal`/`-shm` sidecars when present,
Data Protection keys, and job artifacts. For a consistent backup, stop the service, archive the entire volume,
then restart it. Never copy only `shrinkframe.db` while the application is running and never omit `/data/keys`;
without the original keys, saved Immich credentials cannot be decrypted.

Restore only while the service is stopped, into an empty volume owned by UID/GID 1654. Restore the whole
archive together, verify ownership, start the same application version, and wait for readiness. Keep backups
access-controlled because the database contains encrypted credentials and the key ring needed to decrypt them.

## Upgrade and rollback

1. Stop ShrinkFrame and take a complete volume backup.
2. Record the current image ID and Compose file, then build/pull the reviewed pinned image.
3. Run `docker compose up -d`, wait for readiness, and inspect migration/startup logs.
4. Exercise one non-personal test asset before resuming normal use.

Database migrations are forward-only. Rollback means stopping the new container, restoring the pre-upgrade
volume backup, restoring the earlier Compose/image version, and starting it. Do not run an older binary against
a database already migrated by a newer release.

## Disk pressure and logs

`/health/details` reports available and reserve bytes. `Degraded` means the configured reserve is breached;
stop adding work, delete completed jobs through the Storage UI, or enlarge/move the volume. Do not manually
remove files below `/data/work`, because SQLite owns artifact references. If the filesystem is full, stop the
service before remediation and make a backup when space permits.

Application logs are structured JSON on stdout/stderr. Use `docker compose logs --since 1h shrinkframe` and
configure Docker daemon log rotation appropriate to the host. Job summaries are intentionally bounded. Logs
must not contain API keys; treat any accidental credential output as a rotation incident.

## Reverse proxy guidance

Version 1.0 is HTTP-only. Documentation must show generic reverse-proxy requirements: WebSockets, large request bodies, long upload/download timeouts, response streaming, forwarded headers, and HTTPS. Do not ship insecure universal proxy snippets without explaining their limits.

## CI

GitHub Actions on pull request, branch push, and tag push:

1. restore with locked dependencies when lock files are adopted;
2. build Release;
3. run domain tests;
4. build Docker image;
5. validate Compose configuration;
6. never require Immich secrets.

The Dockerfile pins both Microsoft Container Registry base images by multi-architecture digest. GitHub Actions
uses the same references without any additional registry login; the `linux/amd64` manifest is available for the
`ubuntu-24.04` runner.

After the verification job succeeds for a tag push, a separate least-privilege job builds the same Dockerfile
and publishes `ghcr.io/<owner>/<repository>:<git-tag>`. The publication build passes the Git tag as
`SHRINKFRAME_VERSION`, matching both the OCI version label and the version rendered by the application. The GHCR
path is lowercased and `/` in the Git tag is
normalized with other unsupported characters to `-`. Publication authenticates with the automatic,
repository-scoped `GITHUB_TOKEN`; only that job receives `packages: write`. The image includes OCI source,
revision, and version labels. No mutable `latest` tag is produced implicitly.

The workflow pins third-party action commits, uses the stable SDK selected by `global.json`, validates Compose,
builds the digest-pinned image, checks UID/GID, prints FFmpeg/ffprobe versions, and verifies `libx264` and `libx265`. No Immich
server or credential is required.
