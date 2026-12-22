# Implementation log

## 2026-12-22 - Pin Microsoft base images for reproducible CI

Prompt: direct user request; no numbered prompt was assigned.

Summary:

- Kept the requested Microsoft Container Registry references `mcr.microsoft.com/dotnet/sdk:11.0` and
  `mcr.microsoft.com/dotnet/aspnet:11.0`, and pinned both by their multi-architecture index digests.
- The SDK digest resolves to SDK `11.0.101`; the runtime digest resolves to ASP.NET Core `11.0.1` on Ubuntu 26.04.
- Documented that GitHub Actions uses the same public MCR references without a third-party registry or credentials.

Decision deviations:

- Retained the `11.0` tags requested by the user while making them immutable with digest pins; no tag floating remains
  in the Dockerfile.

Verification performed:

- `docker buildx imagetools inspect mcr.microsoft.com/dotnet/sdk:11.0` and the equivalent ASP.NET command -
  succeeded; both index manifests include `linux/amd64`, `linux/arm64`, and `linux/arm/v7`.
- `docker build --no-cache --pull=false --build-arg SHRINKFRAME_VERSION=v9.8.7` - succeeded with the pinned references.
- `docker build --platform linux/amd64 --pull=false --build-arg SHRINKFRAME_VERSION=v9.8.7` - succeeded, including
  locked restore, publish, FFmpeg/ffprobe, libx264/libx265, ImageMagick, and WebP checks for the GitHub Actions
  architecture.
- No image was pushed to a registry.

## 2026-12-22 - Fix FFmpeg metadata mapping and .NET 11 container build

Prompt: direct user request; no numbered prompt was assigned.

Summary:

- Corrected FFmpeg per-stream metadata mapping from the invalid `0:<index>` form to `0:s:<index>` for both video
  and audio. The previous form caused `Invalid metadata type 0` and made compression exit before cancellation.
- Updated the argument-builder regression assertions and verified real video+audio encoding with the corrected
  arguments on the host and inside the container.
- Changed both container stages to public MCR images: `mcr.microsoft.com/dotnet/sdk:11.0` and
  `mcr.microsoft.com/dotnet/aspnet:11.0`. The runtime is Ubuntu 26.04 (resolute), with the existing `app`
  UID/GID `1654` preserved.
- Pinned the available Ubuntu packages `ffmpeg=7:8.0.1-3ubuntu2` and `imagemagick-7.q16=8:7.1.2.18+dfsg1-1`;
  retained build-time checks for ffprobe, libx264, libx265, ImageMagick, and WebP.
- Updated deployment and media documentation. No DHI runtime or DHI credentials remain required.

Decision deviations:

- Aligned the documented runtime with the existing `net11.0` target and the user-requested MCR .NET 11 SDK.
- Kept the MCR runtime rather than a DHI `dev` variant because the public MCR ASP.NET Core `11.0` image provides
  the required `apt`, bash, media packages, and `app` user.

Package and framework verification (accessed 2026-12-22):

- Ubuntu package candidates were inspected with `apt-cache policy` in the MCR runtime: FFmpeg
  `7:8.0.1-3ubuntu2` and ImageMagick `8:7.1.2.18+dfsg1-1`.
- <https://github.com/dotnet/dotnet-docker>
- <https://packages.ubuntu.com/resolute/ffmpeg>
- <https://packages.ubuntu.com/resolute/imagemagick>

Verification performed:

- `dotnet test ShrinkFrame.sln --configuration Release --no-restore` - passed all 233 tests (180 Domain and 53
  Infrastructure), including the FFmpeg cancellation regression.
- Host FFmpeg 9.1 and container FFmpeg 8.0.1 video+audio metadata-mapping smoke tests - succeeded.
- `docker build --pull=false --build-arg SHRINKFRAME_VERSION=v9.8.7 --tag shrinkframe:ffmpeg-fix-smoke .` -
  succeeded, including locked restore, publish, FFmpeg/ffprobe, both encoders, ImageMagick, and WebP checks.
- Image contract checks - UID/GID `1654:1654`, FFmpeg/ffprobe `8.0.1-3ubuntu2`, libx264/libx265, ImageMagick
  `7.1.2-18`, and WebP all passed.
- Container startup smoke test with a temporary named volume - readiness returned 200, password login succeeded,
  anonymous API returned 401, and the UI displayed `Version v9.8.7`. The temporary container and volume were removed.
- No image was pushed to a registry.

## 2026-12-22 - Direct user request: password authentication and build version

Prompt: direct user request; no numbered prompt was assigned.

Summary:

- Added single-password cookie authentication with a Razor Pages sign-in form, antiforgery validation, constant-time
  password comparison, safe local return URLs, and a 12-hour sliding HttpOnly/SameSite=Strict session cookie.
- Compose now passes the required `SHRINKFRAME_PASSWORD` value from the ignored `.env` file to
  `PasswordAuthentication:Password`; startup fails closed when it is missing or whitespace-only. No password is
  rendered in browser code, logs, health responses, or API responses.
- Added global fallback authorization for application pages, APIs, and Blazor negotiation. Sign-in/error pages,
  static assets, and health endpoints remain anonymous for login and container orchestration.
- Added the `SHRINKFRAME_VERSION` Docker build argument and embedded it as the assembly informational version.
  The layout, navigation, and Settings/About page now read that value; tag publication passes `GITHUB_REF_NAME`.
- Updated the product, security, deployment, testing, and contributor documentation for the new behavior.

Decision deviations:

- The earlier no-authentication decision is superseded at the user's explicit request. Authentication remains a
  single password without accounts, roles, or permissions.
- The existing .NET 11 SDK/runtime pins were not changed. The Docker build remains blocked by unavailable base
  image tags, independently of these changes.

Framework guidance consulted (accessed 2026-12-22):

- Blazor authentication and global fallback authorization:
  <https://learn.microsoft.com/aspnet/core/blazor/security/?view=aspnetcore-11.0>
- Server-side Blazor authorization patterns:
  <https://learn.microsoft.com/aspnet/core/blazor/security/additional-scenarios?view=aspnetcore-11.0>
- Cookie authentication without ASP.NET Core Identity:
  <https://learn.microsoft.com/aspnet/core/security/authentication/cookie?view=aspnetcore-11.0>

Verification performed:

- `dotnet restore ShrinkFrame.sln --locked-mode` - succeeded.
- `dotnet build ShrinkFrame.sln --configuration Release --no-restore` - succeeded with zero warnings and errors.
- `dotnet test ShrinkFrame.sln --configuration Release --no-build --no-restore` - 232 passed, 1 failed, 0 skipped.
  The unchanged `Compressor_cancellation_awaits_exit_and_removes_partial_output` test expected
  `OperationCanceledException` but the fixture completed before the 50 ms cancellation with the installed FFmpeg
  9.1; it also failed in isolation. The remaining 232 tests passed when that test was excluded.
- `dotnet publish src/ShrinkFrame.Web/ShrinkFrame.Web.csproj --configuration Release --no-restore
  /p:InformationalVersion=v9.8.7 /p:IncludeSourceRevisionInInformationalVersion=false` - succeeded.
- Production HTTP smoke test - incorrect password returned the generic error; correct password returned 302 to `/`
  with an HttpOnly/SameSite=Strict cookie; an external return URL was reduced to `/`; authenticated `/` returned
  200 and displayed `Version v9.8.7`; anonymous `/api` returned 401; anonymous Blazor negotiation was rejected
  with 400 antiforgery validation and authenticated negotiation returned 200; health and static assets returned
  200.
- Missing-password startup - failed with `OptionsValidationException` and exit code 134 as intended.
- `docker compose --env-file .env.example config --quiet` and `git diff --check` - succeeded.
- `docker build --build-arg SHRINKFRAME_VERSION=v9.8.7` - blocked before compilation because
  `mcr.microsoft.com/dotnet/sdk:11.0.101-noble` and `mcr.microsoft.com/dotnet/aspnet:11.0-noble` were not found.
  No image was published. `actionlint` was not installed and was skipped.

## 2026-08-11 - Publish tagged containers to GHCR

Summary:

- Extended the existing GitHub Actions workflow with a publication job that runs only for Git tag pushes and
  only after the full verification job succeeds.
- The job publishes `ghcr.io/<owner>/<repository>:<git-tag>`, lowercases the GHCR repository path, normalizes
  unsupported container-tag characters to `-`, and adds OCI source, revision, and version labels.
- Authentication uses the automatic repository-scoped `GITHUB_TOKEN`. The `packages: write` permission is
  limited to the publication job; pull-request and branch verification retain read-only contents access.
- Documented the published image coordinates, tag normalization, package visibility, and pull command. No
  mutable `latest` alias is created automatically.

Official contract verification (accessed 2026-08-11):

- GitHub's current container-publishing documentation confirms GHCR login at `ghcr.io` using
  `github.actor` and `GITHUB_TOKEN`, with `packages: write` and `contents: read` job permissions:
  <https://docs.github.com/en/actions/tutorials/publish-packages/publish-docker-images>.
- GitHub's Container registry documentation confirms that workflow publication with `GITHUB_TOKEN` links the
  package to its repository and recommends the `org.opencontainers.image.source` label:
  <https://docs.github.com/en/packages/working-with-a-github-packages-registry/working-with-the-container-registry>.

Verification performed:

- `actionlint 1.7.7 .github/workflows/ci.yml` - succeeded with no findings.
- `docker compose config --quiet` - succeeded; Docker emitted only a sandbox-local warning that the user-level
  Docker configuration file could not be read.
- `git diff --check` - succeeded with no whitespace errors.
- The actual GHCR push requires a Git tag pushed to GitHub and therefore was not performed from the local
  checkout.

## 2026-08-10 - .NET SDK alignment for CI and container builds

Summary:

- Updated `global.json` from SDK `10.0.102` to the latest stable .NET 10 SDK, `10.0.302`, matching the digest-pinned `10.0.302-noble` Docker build image.
- Disabled SDK roll-forward and prereleases so local solution commands, `actions/setup-dotnet`, and the Docker build require exactly the same stable SDK version.
- Updated the developer guidance in `README.md` to reflect the common SDK version.

Framework contract verification:

- Verified on 2026-08-10 against the official Microsoft .NET 10 download page that SDK `10.0.302`, released 2026-07-14, is the latest stable .NET 10 SDK: <https://dotnet.microsoft.com/en-us/download/dotnet/10.0>.

Lock-file and build-pipeline audit:

- Found that `Microsoft.AspNetCore.App.Internal.Assets` is an SDK-managed ASP.NET Core static-framework-assets pack whose implicit NuGet presence differed between the GitHub `setup-dotnet` installation and the SDK container distribution. Alternately adding and removing it from the lock file therefore made one environment pass and the other fail with `NU1004`.
- Made the assets package an explicit private Web-project dependency, centrally pinned to the runtime-aligned version `10.0.10`. The dependency graph is now identical even when an SDK distribution already contains the pack locally.
- Added a CI lock-file freshness gate that performs an intentional `--force-evaluate` restore and fails on any resulting `packages.lock.json` diff before performing the normal locked restore.
- Audited all six project lock files with SDK `10.0.302`; a second force-evaluated restore was byte-for-byte idempotent, followed by a successful locked restore.

Verification performed:

- `dotnet restore ShrinkFrame.sln --force-evaluate` with SDK `10.0.302` - succeeded and stabilized all lock files.
- Repeated force-evaluated restore - succeeded with byte-for-byte identical lock files.
- `dotnet restore ShrinkFrame.sln --locked-mode` - succeeded for all six projects.
- `dotnet build ShrinkFrame.sln --configuration Release --no-restore` - succeeded with zero warnings and zero errors.
- `dotnet test ShrinkFrame.sln --configuration Release --no-build --no-restore` - passed 209 tests: 167 Domain and 42 Infrastructure, zero failed/skipped.
- `docker compose config --quiet` - succeeded.

## 2026-08-10 — Version 1.0 interface refresh

- Reworked the application shell, responsive navigation, typography, color system, cards, tables, forms,
  upload surface, dashboard hero, and About presentation using only the existing Bootstrap and native CSS.
- Added version 1.0.0 product and assembly metadata and removed prototype wording from the current product UI
  and primary reference documentation. The trusted-network/no-authentication security boundary remains explicit.

## 2026-08-10 — Prompt 12: Immich publication

Summary:

- Re-verified the official Immich 3.1 stable contracts for multipart `POST /api/assets`, SHA-1
  `POST /api/assets/bulk-upload-check`, album membership lookup, and `PUT /api/albums/{id}/assets`.
  Confirmed that generic stable metadata keys do not define EXIF description/coordinates and that the direct
  asset DTO endpoints exposing those fields are deprecated. ShrinkFrame does not call deprecated update APIs;
  it persists and displays `publication.metadata.not_guaranteed` when those fields exist in the source snapshot.
- Added grouped manual publication with per-result `NotBeneficial` force confirmation. Immich batches are
  hard-locked to their source connection; browser batches can select only enabled, compatible, publish-capable
  connections. API keys remain decrypted only inside Infrastructure and are sent only in `x-api-key` headers.
- Added bounded streaming SHA-1 calculation and multipart upload. A durable checkpoint stores destination,
  client attempt ID, checksum, ambiguity flag, warnings, and pending album IDs. Every attempt checks the checksum
  first; an ambiguous timeout/transport failure is never blindly replayed. Existing non-trashed matches are
  adopted, while trashed matches require operator action.
- Persisted the returned asset ID on the job before any album operation. Album success removes and persists one
  pending ID at a time; failure retains the new asset as `PartiallyPublished`, and retry skips upload and attempts
  only pending albums. Publication state/warnings/pending albums restore after UI reconnect.
- After complete Immich-source publication, deletes only the server-owned local source artifact and clears that
  artifact reference; the output remains. Cleanup failure is retained as an explicit warning. Corrected startup
  recovery so interrupted publication becomes `Failed` without incorrectly changing the completed media state
  to `Interrupted`.
- Added the `AddImmichPublication` migration and automated scenarios for partial album retry without re-upload,
  ambiguous upload checksum adoption without replay, cross-instance rejection before network access, forced
  `NotBeneficial`, metadata warnings, source-only cleanup, and output retention.

Official contracts verified 2026-08-10:

- Upload: <https://api.immich.app/endpoints/assets/uploadAsset>
- Bulk upload check: <https://api.immich.app/endpoints/assets/checkBulkUpload>
- Bulk check item/result: <https://api.immich.app/models/AssetBulkUploadCheckItem> and
  <https://api.immich.app/models/AssetBulkUploadCheckResult>
- Add to album: <https://api.immich.app/endpoints/albums/addAssetsToAlbum>
- Stable generic metadata: <https://api.immich.app/endpoints/assets/updateAssetMetadata>
- Deprecated direct asset update: <https://api.immich.app/endpoints/assets/updateAsset>

Decision clarification:

- Stable Immich 3.1 APIs cannot guarantee post-upload description/coordinate mutation. The implementation does
  not hide deprecated API usage; it uses none, relies only on metadata embedded in the validated MP4 where
  Immich extracts it, and explicitly warns rather than claiming guaranteed preservation.

Verification performed:

- `dotnet restore ShrinkFrame.sln --locked-mode` — succeeded.
- `dotnet build ShrinkFrame.sln --configuration Release --no-restore` — succeeded with zero warnings/errors.
- `dotnet test ShrinkFrame.sln --configuration Release --no-build --no-restore` — passed 209 tests
  (167 Domain, 42 Infrastructure), zero failed/skipped.
- Fresh production startup applied `AddImmichPublication`; `/health/ready` returned HTTP 200 `Healthy`, then
  the exact smoke process was stopped.
- Immich adapter source scan for `HttpMethod.Delete`, trash, `deleteAssets`, and `removeAsset` — no matches.
- Live dedicated Immich 3.1 publication remains blocked because no server/test key was supplied. No original
  Immich asset was modified or deleted during this milestone.

## 2026-08-10 — Prompt 15: container, CI and POC release candidate

Summary:

- Added a digest-pinned, multi-stage Ubuntu Noble .NET 10 Dockerfile. The runtime installs the fail-closed
  Ubuntu package `ffmpeg=7:6.1.1-3ubuntu5`, checks ffmpeg/ffprobe and `libx264` during build, runs as the
  official non-root UID/GID `1654:1654`, makes `dotnet` PID 1, and readiness-checks the application.
- Added a single-service Compose deployment with a stable named volume, HTTP port, restart policy, 35-second
  stop grace period, validated secret-free defaults, and no privileged startup or runtime UID remapping.
- Adopted NuGet lock files for every project and locked restore in Docker and CI. Added a least-privilege
  GitHub Actions workflow with commit-pinned official actions, Release build, domain tests, Compose validation,
  image build, non-root inspection, media-tool version output, and `libx264` verification. It needs no Immich
  secrets or server.
- Added the MIT license, rewrote README as an operator/developer guide, expanded deployment documentation with
  ownership, configuration, backup/restore, upgrade/rollback, disk pressure, logs, signal handling, and reverse
  proxy requirements, and added a criterion-by-criterion release evidence ledger/manual acceptance protocol.
- Reconciliation found a release-blocking predecessor gap: Prompt 12 Immich publication transport and UI are
  absent from this checkout. Domain publication guards and persistence scaffolding are present, but the POC
  success criterion for actual publication and metadata/album preservation is not implemented. This checkout
  is therefore documented as a release candidate, not a validated POC release.

Pinned versions resolved/selected on 2026-08-10:

- SDK image `10.0.302-noble`: manifest digest
  `sha256:72dd743782f2ae7e5476fd64f6a460045e3998dc862218b80e6944cba79a01b0`.
- ASP.NET image `10.0.10-noble`: manifest digest
  `sha256:f1126d438ccc359f51cc6d4701a8deae513856cf10f5fe645d29ea6403dcac6b`.
- Project SDK policy: stable `10.0.102`, latest-patch roll-forward, prerelease disabled.
- Ubuntu Noble FFmpeg/ffprobe package policy: `7:6.1.1-3ubuntu5`.
- Local clients: Docker `29.6.1`; Docker Compose `v5.3.0`; VSTest `18.0.1`.

Verification performed:

- `dotnet restore ShrinkFrame.sln --locked-mode` — succeeded.
- `dotnet build ShrinkFrame.sln --configuration Release --no-restore` — succeeded with zero warnings/errors.
- `dotnet test ShrinkFrame.sln --configuration Release --no-build --no-restore` — passed 205 tests:
  167 Domain and 38 Infrastructure, zero failed/skipped.
- `docker compose config --quiet` — succeeded with the default, secret-free configuration.
- Microsoft Container Registry manifest inspection — resolved both multi-architecture digests recorded above.
- Clean `docker build --no-cache --tag shrinkframe:prompt15 .` — blocked before build because no Docker Engine
  API exists at `npipe:////./pipe/docker_engine`; this is an environment blocker, not a successful image build.

Unresolved release blockers:

- Docker Engine is unavailable. Clean image build, in-image FFmpeg/ffprobe/libx264 execution, non-root runtime
  inspection, fresh healthy deployment, named-volume persistence across recreation, and shutdown-under-load
  could not be executed.
- No browser/manual media corpus was supplied, so browser end-to-end upload, NotBeneficial confirmation,
  download, and deletion were not manually repeated against the container.
- No dedicated Immich 3.1.x test server/non-admin key was supplied. Live acquisition and original-asset
  before/after comparison remain blocked; no original Immich asset was modified or deleted in this work.
- Prompt 12 implementation is absent, blocking publication, partial-publication retry, and preservation of
  published description/location/album membership. See `docs/11-version-1-release-evidence.md` for the exact closure
  protocol.

## 2026-08-10 — Prompt 14: hardening, health and resilience

Summary:

- Added request correlation IDs to structured JSON log scopes and responses, rejected unsafe supplied IDs,
  and applied CSP, frame, MIME-sniffing, and referrer security headers to all application responses.
- Kept production exception handling generic and simplified the error page to show only a correlation ID.
  Tightened checked-in host filtering from wildcard to loopback; deployments must explicitly configure both
  `AllowedHosts` and exact browser-upload origins. Existing raw-body antiforgery, matching Origin/Host,
  streamed byte limits, and Kestrel per-request limits remain enforced.
- Re-audited Immich URL normalization and clients: only HTTP(S) site roots are accepted, URL credentials are
  rejected, automatic redirects are disabled, manual redirects remain same-origin and bounded, requests have
  timeouts, JSON/thumbnails are size-bounded, originals remain streamed, and API keys stay in server-only
  headers. Per-operation clients are disposed; original-download clients remain owned by and disposed with
  their returned streams so no response is prematurely closed.
- Added separate `/health/live`, `/health/ready`, and `/health/details` endpoints. Readiness checks SQLite,
  work-root writability, ffmpeg/ffprobe, and disk reserve; low disk is `Degraded` without killing liveness,
  while missing required tools is `Unhealthy`/503. Immich outages remain per-connection status.
- Configured the host's validated shutdown timeout at 30 seconds. Worker cancellation stops new passes/claims,
  propagates through streamed transfers and media processes, uses existing process-tree termination and partial
  cleanup, waits through `BackgroundService.StopAsync`, and then durably marks any remaining active work
  `Interrupted`. Fixed polling-delay cancellation so normal host shutdown does not fault the worker.
- Confirmed bounded 100-entry, 1,000-character per-job summaries; bounded media diagnostic tails; async stream
  disposal; pooled EF contexts; bounded transfer buffers; and no whole-video browser/Immich buffering.
- Replaced the About text with a prominent no-auth/LAN-only warning and added the same operational warning plus
  host/origin and health endpoint guidance to deployment documentation.

Secret-leak audit:

- Browser/application views expose only `HasApiKey`; encrypted envelopes remain Infrastructure-only and the
  database stores them solely in the `EncryptedApiKey` BLOB. API keys are not placed in URLs, DTOs, job logs,
  exceptions, health output, or response bodies. Authenticated request bodies/headers are never application-logged.
- Source search found no checked-in key/password/secret values. Production runtime output and health/browser
  responses contained no credential material or stack traces. EF structured logging parameterized values as `?`.

Decision deviations:

- None. Low disk deliberately returns HTTP 200 with `Degraded`; it blocks admission through the existing
  capacity policy but does not imply process or dependency death.

Verification performed:

- `dotnet build ShrinkFrame.sln --configuration Release --no-restore` — zero warnings and zero errors.
- `dotnet test ShrinkFrame.sln --configuration Release --no-build --no-restore` — passed 205 tests
  (167 Domain, 38 Infrastructure), 0 failed and 0 skipped.
- `dotnet list ShrinkFrame.sln package --vulnerable --include-transitive --no-restore` — NuGet reported no
  vulnerable direct or transitive package in any project (online advisory check).
- Production workspace-local startup: readiness returned `Healthy`/200; response included a correlation ID,
  CSP and other security headers; a request with `Host: evil.example` returned 400.
- A 2 TB simulated reserve returned `Degraded`/200 with actual available/reserve byte details. Missing ffmpeg
  and ffprobe paths returned `Unhealthy`/503 while database and work-path components remained healthy.
- Process shutdown left no observed `ffmpeg` process. Existing media cancellation tests verify process-tree kill
  and partial-output deletion; SQLite recovery tests verify durable, idempotent `Interrupted` persistence.
- The earlier browser-upload integration check remains applicable: a foreign Origin with a valid antiforgery
  token returned 403 and made no database change; oversized and invalid uploads left no artifact.
- `git diff --check` — completed without whitespace errors.

## 2026-08-10 — Prompt 13: dashboard, history and storage

Summary:

- Replaced the operational placeholders with an empty/offline-safe dashboard, searchable batch history,
  batch/job detail, and storage inventory pages. Status and progress are always rendered as text rather
  than conveyed by color alone.
- Added Application-owned operational query/deletion contracts and an Infrastructure implementation for
  recent work, queue and connection health, source/output reduction accounting, findings, the latest 50
  bounded log entries, artifact ownership, ages, retry eligibility, and disk capacity.
- Added full work-root inventory for reconciliation. Durable job ownership is compared with exact
  server-generated source, output, probe, and log final/partial keys; unreferenced files are reported as
  orphans and never deleted automatically.
- Added explicitly confirmed job deletion. Active and publishing jobs are rejected; known artifacts are
  deleted individually through `IWorkStorage`; deletion stops on the first filesystem error and retains
  history with a stable retryable diagnostic. Database history is removed only after all file operations
  succeed.

Decision deviations:

- None.

Verification performed:

- `dotnet build ShrinkFrame.sln --configuration Release --no-restore` — completed with zero warnings and
  zero errors.
- `dotnet test ShrinkFrame.sln --configuration Release --no-build --no-restore` — passed: 205 tests,
  0 failed, 0 skipped (167 Domain and 38 Infrastructure).
- Added integration coverage for active and referenced-artifact deletion rejection, missing-confirmation
  rejection, successful exact artifact/history deletion while preserving another job, and orphan accounting
  without deletion.
- `git diff --check` — completed with no whitespace errors.

## 2026-08-10 — Immich preview file sizes

Summary:

- Read the optional documented `exifInfo.fileSizeInByte` value from Immich search and detail responses.
- Displayed human-readable file sizes on preview cards and in the video details modal, while retaining an explicit unknown state when Immich omits the value.
- Kept size discovery metadata-only; no original video is downloaded or buffered to determine its length.

Contract verification:

- Verified on 2026-08-10 against Immich's official `ExifResponseDto` documentation that `fileSizeInByte` is the nullable file-size-in-bytes field.

Verification performed:

- `dotnet build ShrinkFrame.sln --configuration Release --no-restore` — completed with zero warnings and zero errors.
- `dotnet test ShrinkFrame.sln --configuration Release --no-build --no-restore` — passed: 209 tests, 0 failed, 0 skipped (167 Domain and 42 Infrastructure).
- `git diff --check` — completed with no whitespace errors.

## 2026-08-10 — Prompt 10: durable worker orchestration

Summary:

- Added an isolated `BackgroundService` that polls active batches from SQLite, atomically claims work,
  downloads all Immich originals with bounded concurrency before opening the compression phase, and runs
  configurable compression concurrency (one by default).
- Added a streaming authenticated Immich-original source adapter, immediate capacity rechecks, ffprobe and
  FFmpeg composition, output probing/basic validation, atomic output finalization, and durable terminal state
  transitions. External HTTP, filesystem, probe, and process work occurs outside database transactions.
- Added application-shutdown plus durable job/batch cancellation. Active FFmpeg cancellation uses the existing
  process-tree kill and partial-output cleanup; acquired sources remain available for explicit retry.
- Added guarded acquisition and compression claims, startup recovery compatibility, explicit durable retry,
  persisted throttled progress, smoother singleton in-memory progress notifications, batch aggregates, and
  bounded 100-entry per-job logs. Added a Blazor processing view that restores persisted state/progress/logs
  after reconnect and exposes job/batch cancellation and retry.
- Added the `AddWorkerOrchestration` migration for cancellation requests and bounded job-log storage, plus
  SQLite integration coverage for exclusive acquisition claims, reconnect readback, cancellation, and retry.

Decision deviations:

- None. Acquisition claims use the existing guarded `Acquiring -> Probing` active-state transition as the
  durable ownership marker; probing follows the streamed download inside the same claimed operation.

Verification performed:

- `dotnet build ShrinkFrame.sln --configuration Release --no-restore` — completed with zero warnings/errors.
- `dotnet test ShrinkFrame.sln --configuration Release --no-restore` — passed 164 Domain and 35 Infrastructure tests.
- `git diff --check` — completed with no whitespace errors.
- Fresh Development startup applied `AddWorkerOrchestration`, initialized recovery/storage/media/worker services,
  and returned HTTP 200 from `/health`; the smoke process was then stopped.

Manual follow-up:

- A real Immich 3.1 server is required to exercise multiple original downloads, one failed asset, and retry.
- Repeat forced process termination/restart checks during acquisition, probing, compression, and validation on
  the deployment host; startup recovery and cancellation process-tree cleanup have automated component coverage.

## 2026-08-10 — Prompt 08: Immich video browser

Summary:

- Added typed application operations and handwritten internal Immich DTO mapping for 50-item video-only
  metadata search, albums, asset details, and thumbnails. Searches explicitly send `type=VIDEO`,
  `withDeleted=false`, and `withExif=true`, and defensively discard trashed or non-video response items.
- Added global taken-period/album filters and supported capture-time ascending/descending sorts. Original
  byte size is not promised by the v3.1 metadata asset DTO, so the UI honestly omits global size filtering
  and sorting; the application model supports only a known-size, current-page refinement.
- Added a Bootstrap gallery, explicit previous/next paging, proxied lazy thumbnails, details panel without
  playback, Select current page, and Clear selection. SQLite stores source-stable asset IDs keyed by
  connection, preserving selection through paging, filters, refresh, and Blazor reconnect without a
  cross-connection selection path or Select All Results operation.
- Added a same-origin thumbnail endpoint with no credential-bearing inputs. The server authenticates to
  Immich using the decrypted saved key in the `x-api-key` header, validates an image content-type allowlist,
  caps thumbnails at 5 MiB, copies with a 64 KiB buffer, propagates cancellation, and returns a short
  browser cache policy.
- Disabled/deleted/unvalidated or version-mismatched connections, rejected request contracts, missing
  assets, key failures, timeouts, and upstream errors return stable actionable codes without key material.

Decision deviations:

- None. No live Immich instance was available; the connected 3.1.x contract probe remains a deployment
  check, while the official current-v3 contract was re-audited on 2026-08-10.

Verification performed:

- `dotnet build ShrinkFrame.sln --configuration Release --no-restore` — completed with zero warnings/errors.
- `dotnet test ShrinkFrame.sln --configuration Release --no-build --no-restore` — completed successfully.
- `git diff --check` — completed without whitespace errors.

Manual follow-up:

- Against the deployment's compatible Immich 3.1.x server, browse at least two 50-item pages, combine
  date and album filters, select on both pages, refresh/reconnect, inspect that browser requests contain
  only ShrinkFrame thumbnail URLs, and disable/delete the connection mid-flow. Record the exact patch and
  any generated OpenAPI differences.

## 2026-08-10 — Prompt 07: encrypted Immich connection management

Summary:

- Added multi-instance connection add/edit/test/enable/disable/delete/default workflows and a complete
  Interactive Server Connections UI. Saved keys are replace-only and connection views expose only a
  `HasApiKey` flag plus non-secret test metadata.
- Protected API keys with a purpose-scoped ASP.NET Core Data Protector backed by the configured persisted
  key ring. Temporary UTF-8 buffers are zeroed, decrypted values stay inside the probe call, and key-ring
  loss returns `connection.api_key.unavailable` with recovery guidance.
- Added strict site-root or `/api` URL normalization, HTTP(S)-only and no-credential validation, bounded
  timeout/response policies, disabled automatic redirects, same-origin redirect enforcement, and an
  explicit per-connection invalid-certificate override with persistent UI warnings.
- Added handwritten ping, server-version, and current-key operations; v3.1 compatibility evaluation;
  API-key identity and permission persistence; core source, optional source-feature, and publication
  permission classification.
- Added a migration for non-secret connection test details and guarded deletion when a nonterminal Immich
  batch still references the connection, returning guidance to disable it instead.

Decision deviations:

- None. A live Immich instance was not available, so no deployed patch version is claimed; the exact
  official v3.1 contracts implemented are recorded in `docs/04-immich-integration.md` and live-instance
  scenarios remain a deployment-host check.

Official contracts verified 2026-08-10:

- Immich stable v3.1 ping, version, and current API key pages already inventoried in
  `docs/04-immich-integration.md`; implemented paths and response fields match that audit exactly.

Verification performed:

- `dotnet restore ShrinkFrame.sln` — completed successfully.
- `dotnet build ShrinkFrame.sln --configuration Release --no-restore` — completed with zero warnings/errors.
- `dotnet test ShrinkFrame.sln --configuration Release --no-build --no-restore` — passed 163 Domain and
  32 Infrastructure tests.
- Automated connection checks cover accepted/malformed/credential-bearing URLs, encrypted-envelope and
  response redaction, persisted-key-ring restart, changed-key-ring recovery error, permission capability
  classification, and active-work deletion rejection.

Manual follow-up:

- Exercise valid, invalid-key, missing-permission, unreachable, invalid-certificate opt-in, and restart
  scenarios against the deployment's supported Immich 3.1.x instance. Record its exact patch version and
  generated OpenAPI differences, if any, before treating that instance as production-ready.

## 2026-08-10 — Prompt 06: browser streaming upload

Summary:

- Added raw-body ASP.NET Core endpoints for persistent browser batches and one independently streamed
  request per file, with a configurable 20 GiB default limit, a pooled bounded buffer, byte counting,
  SHA-256 tracking, create-new partial writes, and atomic finalization.
- Integrated ffprobe after upload finalization. Playable media records its metadata and opaque source
  artifact; invalid media, oversized bodies, connection aborts, and acquisition failures retain a
  stable error job while removing partial and finalized source bytes.
- Added repository batch-job listing and a server-only artifact path resolver so refresh restoration and
  process invocation do not expose physical paths through browser DTOs.
- Replaced the New Batch placeholder with an accessible drag/drop and multi-picker UI. JavaScript sends
  `File` objects directly to HTTP, reports per-file progress to Blazor, supports remove/retry, restarts
  retries from zero, and restores the current session batch from SQLite after refresh/reconnect.
- Protected batch creation and upload with ASP.NET Core antiforgery endpoint metadata plus explicit
  configured Origin and matching Host validation. Filenames remain display metadata and never select a
  storage path.

Decision deviations:

- None. Completed browser acquisitions remain in `Probing` until the later wizard milestone performs
  the documented confirmation/queue transition; no compression worker is started by this milestone.

Official behavior verified 2026-08-10:

- ASP.NET Core 10 antiforgery middleware validates POST endpoints carrying `IAntiforgeryMetadata` with
  `RequiresValidation=true`: <https://learn.microsoft.com/en-us/aspnet/core/security/anti-request-forgery?view=aspnetcore-10.0>
- Kestrel defaults request bodies to approximately 28.6 MiB and permits a pre-read per-request override
  through `IHttpMaxRequestBodySizeFeature`: <https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/kestrel/security-considerations?view=aspnetcore-10.0>

Verification performed:

- `dotnet build ShrinkFrame.sln --configuration Release --no-restore` — completed with zero warnings/errors.
- `dotnet test ShrinkFrame.sln --configuration Release --no-restore` — passed 163 Domain and 20 Infrastructure tests.
- Valid 10,995-byte H.264 MP4 named `video & [x].mp4` — probed successfully, returned its byte count and
  SHA-256, persisted as a separate job, and left exactly one finalized artifact.
- Invalid text upload — returned HTTP 422, retained `upload.not_video`, preserved the metacharacter display
  name, and left no artifact.
- Configured 1,024-byte limit with the valid 10,995-byte MP4 — returned HTTP 413, retained
  `upload.file_too_large`, and left no artifact.
- Foreign `Origin` with a valid antiforgery token — returned HTTP 403 and created no batch.

Manual follow-up:

- Browser UI drag/drop, live progress, deliberate mid-transfer abort, reconnect rendering, and bounded
  process-memory observation require an interactive browser and should be repeated on the deployment host.

## 2026-08-10 — Prompt 04: work storage and capacity

Summary:

- Added Application storage contracts for server-generated allocation, create-new/open, bounded copy,
  atomic finalize, ownership-scoped deletion and inventory, path-free inventory DTOs, capacity reporting,
  and structured admission reasons.
- Implemented canonical-root local storage with strict key validation, partial/final distinction,
  cancellation cleanup, byte counts, symlink/reparse-point rejection, and non-recursive known-artifact deletion.
- Added configurable capacity reporting using `source * 2.2 + reserve`, an injectable reporter seam,
  non-forceable arithmetic-overflow decisions, and a durable batch capacity-admission override with migration.
- Added startup work-root creation/writability validation and Development-local storage configuration.
- Documented repeatable manual safety checks; no Storage UI was implemented.

Decision deviations:

- None. Deletion intentionally removes known files individually and stops at the first failure, avoiding
  recursive directory deletion entirely.

Verification performed:

- `dotnet build ShrinkFrame.sln --configuration Release --no-restore` — completed with zero warnings/errors.
- `dotnet test ShrinkFrame.sln --configuration Release --no-restore` — automated storage, capacity,
  persistence, and domain coverage passed.

Add newest entries at the top. Each entry must include date, prompt number, summary, verification commands, and any deviation from `decisions.md`.

## 2026-08-10 — Prompt 03: SQLite persistence and durable queue

Summary:

- Added EF-free Application ports for connection, batch, job, progress, publication-attempt, initialization, and startup-recovery persistence.
- Added EF Core SQLite entities, explicit mappings, committed initial migration, UTC-tick timestamps, string enum storage, metadata/audio/album/finding/progress/publication-attempt tables, queue/history/source indexes, and opaque artifact-key columns.
- Added invariant-checking internal domain rehydration used only by Infrastructure so repository reads cannot construct invalid successful or publication states.
- Added application-managed optimistic versions, stale-write detection, and an atomic `Queued` plus expected-version guarded update that claims a job by moving it to `Compressing`.
- Added startup migration/WAL/busy-timeout/foreign-key initialization and idempotent recovery of acquisition, probing, compression, validation, and publication work. The one-process SQLite assumption and short-transaction boundary are documented.
- Kept API-key plaintext out of the model. The only secret persistence field is an opaque encrypted byte envelope; encryption/decryption remains Prompt 07.
- Added real-file SQLite integration tests for migrations/schema safety, repository round trips, optimistic concurrency, exclusive claim, WAL, and two recovery passes.

Decision deviations:

- None. EF Core `10.0.2` is used with `SQLitePCLRaw.bundle_e_sqlite3` `3.0.5` explicitly selected because EF's default native bundle resolved a version covered by high-severity advisory `GHSA-2m69-gcr7-jv3q`.

Official behavior verified 2026-08-10:

- EF Core SQLite provider limitations and migration locking: <https://learn.microsoft.com/en-us/ef/core/providers/sqlite/limitations>
- EF Core runtime migration guidance: <https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying>
- EF Core guarded `ExecuteUpdate` concurrency pattern: <https://learn.microsoft.com/en-us/ef/core/saving/execute-insert-update-delete>
- EF Core application-managed concurrency tokens for SQLite: <https://learn.microsoft.com/en-us/ef/core/saving/concurrency>

Verification performed:

- `dotnet restore ShrinkFrame.sln` — completed successfully after approved NuGet access; no vulnerability warnings remain.
- `dotnet build ShrinkFrame.sln --configuration Release --no-restore` — completed with zero warnings and zero errors.
- `dotnet test ShrinkFrame.sln --configuration Release --no-build` — passed: 161 domain tests and 4 SQLite integration tests.
- `dotnet list ShrinkFrame.sln package --vulnerable --include-transitive --no-restore` — no vulnerable packages reported in any project.
- Fresh temporary database migration/schema inspection — migration created all expected tables and indexes; WAL and foreign-key checks passed; no video-byte or absolute-path columns exist.
- Two consecutive recovery passes — first pass interrupted the active integration-test job; second pass changed zero rows, proving idempotence.
- Two consecutive real Web startups against the same temporary database — both `/health` requests returned `Healthy`; the second startup reported the schema current and recovered zero jobs.

## 2026-08-10 — Prompt 02: domain model and tests

Summary:

- Implemented a persistence-ignorant domain containing typed connection, batch, job, and preset identifiers; connection metadata; batch and compression-job aggregates; source, media, progress, artifact, finding, publication, and option value objects; and stable machine-readable domain error codes.
- Added explicit guarded job and publication operations, including probed-input queue guards, validation-only successful completion, restart interruption and retry paths, published-asset-before-album-completion ordering, partial-publication retry, and an explicit persisted override before publishing a `NotBeneficial` result.
- Added seven immutable built-in presets and per-batch/per-job effective option copies so later preset changes cannot alter existing snapshots.
- Added pure validation and policy rules for CRF 18–36 with warnings above 30, safe suffixes and output filenames, maximum-resolution scaling on the long display dimension, even dimensions without upscaling, MP4 audio compatibility selection, duration tolerance, output benefit classification, blocking versus warning findings, and forced capacity admission.
- Replaced the placeholder test with exhaustive allowed/rejected job-transition matrix coverage and boundary tests for all mandatory Prompt 02 behaviors.

Decision deviations:

- None. Maximum-resolution labels are interpreted exactly as documented: the enum value caps the long display dimension, including portrait inputs.

Verification performed:

- `dotnet restore ShrinkFrame.sln` — completed successfully after approved NuGet network access.
- `dotnet test tests/ShrinkFrame.Domain.Tests/ShrinkFrame.Domain.Tests.csproj --configuration Release --no-restore` — passed: 161 tests, 0 failed, 0 skipped.
- `dotnet build ShrinkFrame.sln --configuration Release --no-restore` — completed with zero warnings and zero errors.

## 2026-08-10 — Prompt 01: solution bootstrap

Summary:

- Added a stable SDK policy selecting .NET SDK `10.0.102` with latest-patch roll-forward and prerelease disabled.
- Created the Domain, Application, Infrastructure, Web, and Domain.Tests projects and enforced the documented modular-monolith project-reference graph. Domain has no project dependencies; Domain.Tests references only Domain.
- Added repository-wide nullable reference types, implicit usings, deterministic builds, recommended analyzers, enforced code style, and warnings-as-errors. Central package management pins the MSTest SDK metapackage.
- Configured a Blazor Web App with global Interactive Server rendering, Bootstrap placeholder navigation, English request/localization infrastructure, JSON console logging, a persisted configurable Data Protection key ring, validated storage/worker options, and an HTTP health endpoint.
- Added placeholder pages for Dashboard, New Batch, Batches, Connections, Storage, and Settings/About. The UI and README state that the unauthenticated POC is restricted to trusted LAN/Tailscale use.
- Updated root development commands. No media, Immich, persistence, filesystem adapter, or business-domain features were implemented.

Decision deviations:

- None.

Verification performed:

- `dotnet --version` — completed with stable SDK `10.0.102` selected by `global.json`.
- `dotnet restore ShrinkFrame.sln` — completed successfully; NuGet access required an approved network-enabled retry after the sandbox blocked `api.nuget.org`.
- `dotnet build ShrinkFrame.sln --configuration Release --no-restore` — completed with zero warnings and zero errors.
- `dotnet test ShrinkFrame.sln --configuration Release --no-build` — passed: 1 test, 0 failed, 0 skipped.
- Project-reference inspection — confirmed Domain has none; Application references Domain; Infrastructure references Application and Domain; Web references all three; Domain.Tests references only Domain.
- Domain forbidden-type scan for EF, `HttpClient`, process, filesystem, ASP.NET Core, and Blazor namespaces — no matches.
- Local startup smoke check using `http://127.0.0.1:5080` with a workspace-local Data Protection key-ring override — `/health` returned `Healthy`; `/` returned HTTP 200 and contained Dashboard, New Batch, and Settings/About navigation.
- `git diff --check` — completed with no whitespace errors.
- Secret-pattern scan — no API keys, connection strings, passwords, or secrets found in added source/configuration files.

## 2026-08-10 — Prompt 00: foundation audit

Summary:

- Confirmed that the repository contains documentation and an empty solution only; no product source code, project files, global SDK pin, container files, or unrelated working-tree changes existed before this audit.
- Stable .NET SDK `10.0.102` is installed, but without `global.json` the CLI selects `10.0.400-preview.0.26322.102`. Prompt 01 must create a stable pin compatible with the installed stable feature band (initially `10.0.102`, with an appropriate roll-forward policy) before generating source. The preview SDK is not accepted for generation.
- Docker CLI `29.6.1` and Docker Compose `v5.3.0` are installed. Docker Engine was unavailable at `npipe:////./pipe/docker_engine`; its daemon state was not changed. Image pulls, digest resolution, Compose configuration, and container/FFmpeg execution remain blocked until the user starts/provides an Engine.
- Verified current .NET 10 official documentation for Blazor global Interactive Server rendering, unbuffered multipart upload streaming, hosted `BackgroundService` cancellation/scoped-service behavior, and persisted Data Protection keys in Docker. The documented architecture remains executable.
- Audited the official Immich v3 endpoint pages and recorded exact URLs, DTO facts, permissions, status, and access date in `04-immich-integration.md`. All planned inventory endpoints are stable. The old asset update endpoints are deprecated. Description/location copying through a stable v3.1 mechanism remains a Prompt 12 live-server contract gate.
- Corrected the Immich byte-size filtering promise: metadata search's `size` is page length, not bytes, and no server-global byte-size filter is documented.
- Corrected the container policy for .NET 10's Ubuntu Noble-only official images, set exact audited SDK/runtime tags and FFmpeg package version, and deferred digest capture until an Engine/registry inspection is available.

Official Microsoft references accessed 2026-08-10:

- Blazor render modes: <https://learn.microsoft.com/en-us/aspnet/core/blazor/components/render-modes?view=aspnetcore-10.0>
- Streaming uploads: <https://learn.microsoft.com/en-us/aspnet/core/mvc/models/file-uploads?view=aspnetcore-10.0>
- Hosted services: <https://learn.microsoft.com/en-us/aspnet/core/fundamentals/host/hosted-services?view=aspnetcore-10.0>
- Data Protection configuration and Docker key persistence: <https://learn.microsoft.com/en-us/aspnet/core/security/data-protection/configuration/overview?view=aspnetcore-10.0>

Decision deviations:

- Replaced the planned configurable container UID/GID strategy with the official non-root `app` user (UID 1654) plus documented host volume ownership. This avoids a privileged startup entrypoint and preserves the non-root invariant.
- Narrowed the POC Immich size-filter capability to a clearly labeled loaded-result refinement because Immich 3.1 metadata search has no byte-size predicate. This prevents misleading global filtering.

Verification performed:

- `dotnet --info` — completed; default selected SDK is preview, stable `10.0.102` is also installed.
- `docker version` — client reported `29.6.1`; server connection failed because the Engine is not running/available.
- `docker compose version` — completed: `Docker Compose version v5.3.0`.
- `docker info --format '{{json .ServerVersion}}'` — failed to connect to the Docker Engine; no daemon state was changed.
- `git diff --check` — completed with no whitespace errors after documentation edits.
- `git status --short` — only the six intended documentation files were modified: `docs/00-product-brief.md`, `docs/04-immich-integration.md`, `docs/08-user-experience.md`, `docs/10-deployment.md`, `docs/decisions.md`, and `docs/implementation-log.md`.

Unresolved blockers:

- Docker Engine availability is required for image digest resolution and all container verification.
- Prompt 12 requires a real supported Immich 3.1.x test server (or its version-matched generated contract) to prove stable description/location preservation.
## 2026-08-10 — Prompt 05: ffprobe and FFmpeg infrastructure

Summary:

- Added Application-owned probing, compression, process-result, structured-progress, stream metadata, and startup-status contracts.
- Added shell-free ffprobe JSON probing with bounded diagnostics, cancellable process-tree termination, default-stream selection, QuickTime capture-date and ISO 6709 location mapping, stream/disposition details, and display-matrix/tag rotation normalization.
- Added a typed-only FFmpeg argument builder using `ProcessStartInfo.ArgumentList`, deliberate video/audio/global metadata/chapter mapping, `libx264`, `yuv420p`, `+faststart`, machine progress, configurable AAC bitrate/thread count, compatible-audio copy, and AAC fallback.
- Applied the existing long-display-edge scaling policy with even dimensions, portrait/rotation handling, and no upscaling. PQ and HLG inputs are explicitly rejected because the POC has no validated HDR preservation or tone-mapping policy.
- Added bounded concurrent stdout/stderr readers, exit-code/output checks, process-tree cancellation, awaited exit/readers, and mandatory removal of failed or cancelled `.partial` output. Finalization remains a separate storage/validation operation.
- Added startup version validation and media-tool health details, plus synthetic-fixture manual commands and automated cancellation coverage.

Decision deviations:

- None. Resolution labels continue to cap the long display dimension exactly as established in Prompt 02; for example, a 1920×1080 input under the 720 setting becomes 720×404.

Verification performed:

- `ffmpeg -version` and `ffprobe -version` — both reported `N-117403-g496b8d7a13-20241007`; FFmpeg includes `libx264`.
- Synthetic probe — a generated 640×360 MOV with PCM audio, creation time, and filename `fixture input & safe [x].mov` mapped as H.264 video plus PCM audio without shell interpretation.
- Synthetic compression — completed with exit code 0; structured progress reported `out_time_us=2933333`, `speed=11.2x`, and `total_size=190353`; final probe reported H.264, `yuv420p`, 480×270, 3.000 seconds, and 190353 bytes. FFmpeg reported moving the `moov` atom to the file beginning for faststart.
- Cancellation test — cancelled a `veryslow` encode, awaited process termination, and confirmed no `.partial.mp4` remained.
- `dotnet build ShrinkFrame.sln --configuration Release --no-restore` — completed with zero warnings and zero errors.
- `dotnet test ShrinkFrame.sln --configuration Release --no-build` — passed: 181 tests, 0 failed, 0 skipped (162 Domain and 19 Infrastructure).
- `git diff --check` — completed with no whitespace errors.
## 2026-08-10 — Prompt 09: persistent batch wizard and settings

Summary:

- Added a shared application batch-wizard use case for browser and Immich sources, including editable generated names, immutable built-in preset catalog exposure, draft settings, per-video built-in overrides, persisted summaries, capacity admission, and explicit confirmation.
- Added aggregate guards that prevent wizard edits after confirmation and resolve each job's effective option snapshot before its state leaves the editable phase.
- Completed the Source → Selection → Compression → Summary Blazor flow. Browser upload state reconnects to the persisted batch; Immich selection is converted to application-owned selection records rather than exposing infrastructure DTOs to the page.
- Added accessible CRF validation/warning, typed x264 speed, maximum resolution, audio and suffix controls. No arbitrary FFmpeg argument field exists.
- Confirmation moves probed browser jobs to `Queued` and Immich jobs to `Acquiring`; no job is queued or acquired from wizard actions before explicit confirmation.

Decision deviations:

- None. Immich source byte sizes remain unknown when Immich does not return them, and the summary labels those values as unknown rather than inventing an estimate.
## 2026-08-10 — Prompt 11: validation and result delivery

Summary:

- Added a domain output-validation policy for MP4/H.264, the greater-of-one-second-or-0.5-percent duration tolerance, positive/even/no-upscale dimensions within the selected maximum, authoritative capture date, effective rotation, and warning-only location/audio metadata loss.
- Persisted input and output ffprobe JSON snapshots as bounded work-storage artifacts. Validation failures retain their exact blocking findings, remove the partial video, and never finalize it; warning-only valid outputs finalize atomically and classify by byte size as `Ready` or retained `NotBeneficial`.
- Added application result delivery with safe generated MP4 download names, artifact ownership/existence checks, persistent explicit `NotBeneficial` publication authorization, and recompression as a distinct queued job/options snapshot that reuses the retained source without altering the prior output or history.
- Added an individual physical-file HTTP endpoint with `video/mp4`, framework-generated content length and Content-Disposition, and range processing. Blazor renders links and controls only; it never carries video bytes. No ZIP or bulk download was added.
- Expanded processing/results UI with persisted progress refresh, findings, individual downloads, recompression, explicit later-publication force, and expandable FPS/bitrate/bounded-log details.

Decision deviations:

- None. Publication transport remains Prompt 12; this milestone only persists the explicit force prerequisite for a later `NotBeneficial` publication.

Framework contract verification:

- Verified on 2026-08-10 against Microsoft Learn for ASP.NET Core 10 (`Microsoft.AspNetCore.App.Ref v10.0.0`) that `Results.File(string path, ..., fileDownloadName, ..., enableRangeProcessing: true)` writes a physical file, uses the supplied download name for Content-Disposition, and supports satisfiable/unsatisfiable ranges with HTTP 206/416: <https://learn.microsoft.com/en-us/dotnet/api/microsoft.aspnetcore.http.results.file?view=aspnetcore-10.0>.

Verification performed:

- Added automated domain coverage for the exact duration boundary, portrait maximum dimensions, no-upscale rejection, MP4/H.264 enforcement, warning-only metadata loss, blocking capture-date/rotation loss, and equal/larger `NotBeneficial` classification.
- Added persistence/application coverage proving recompression creates a distinct queued job and option snapshot, retains the original result artifact, and reuses the retained source artifact.
- `dotnet build ShrinkFrame.sln --configuration Release --no-restore` — completed with zero warnings and zero errors.
- `dotnet test ShrinkFrame.sln --configuration Release --no-build` — passed: 203 tests, 0 failed, 0 skipped (167 Domain and 36 Infrastructure).
- `git diff --check` — completed with no whitespace errors before this log entry.
## 2026-08-10 — Immich preview playback and details modal

Summary:

- Added range-aware, bounded-buffer streaming of Immich originals through a same-origin ShrinkFrame endpoint. The browser never receives the Immich URL or API key, responses are not cached, and unsupported content types and malformed/multiple ranges are rejected.
- Moved preview details into an accessible Bootstrap modal and added native browser video controls with the existing proxied thumbnail as poster.
- Updated the Immich integration and user-experience documentation to record the post-1.0 playback decision.

Decision deviations:

- The original version 1.0 UX excluded playback. Playback is now included because it can reuse the authenticated server boundary without disclosing credentials or buffering videos in memory.

Verification performed:

- `dotnet build ShrinkFrame.sln --configuration Release --no-restore` — completed with zero warnings and zero errors.
- `dotnet test ShrinkFrame.sln --configuration Release --no-build --no-restore` — passed: 209 tests, 0 failed, 0 skipped (167 Domain and 42 Infrastructure).
- `git diff --check` — completed with no whitespace errors.
## 2026-08-10 — Immich multi-page browsing and size sorting

Summary:

- Accepted numeric and string `nextPage` values from Immich so navigation continues beyond the first 50 results.
- Added global largest/smallest file sorting by collecting all matching metadata pages server-side and repaginating the sorted result in 50-item UI pages; unknown sizes sort last.
- Added explicit page counts and automated coverage for continuation-token parsing and size ordering.

Decision deviations:

- Size sorting is now available because `exifInfo.fileSizeInByte` is already consumed when supplied. It may issue multiple bounded metadata requests, but never downloads video content.

Verification performed:

- `git diff --check` — completed with no whitespace errors.
- With the repository's `global.json` temporarily pointed at the installed stable SDK 10.0.102, `dotnet build ShrinkFrame.sln --configuration Release --no-restore` completed with zero warnings and zero errors; the required 10.0.302 pin was then restored.
- Under the same stable SDK verification, `dotnet test ShrinkFrame.sln --configuration Release --no-build --no-restore` passed 213 tests (167 Domain and 46 Infrastructure) with zero failures or skips.
## 2026-08-11 — Live processing feedback

Summary:

- Added automatic one-second synchronization of durable batch/job state while processing, so acquisition completion, probing, queueing, compression, validation, failures, and final results appear without a page reload.
- Kept the in-memory progress feed for smooth byte/FFmpeg updates while making periodic persisted state the source of truth.
- Added explicit phase labels, active spinners, per-job progress bars, a last-update timestamp, and a manual refresh fallback. Stale acquisition percentages are no longer shown during probing or later phases.
- Added the current encoded output size during compression and the final compressed size with percentage saved (or percentage larger for non-beneficial results). The worker now persists an authoritative final size and 100% completion snapshot after validation.
- Added interactive grouped publication feedback: immediate per-video publishing indicators, incremental completion updates, disabled duplicate submission, success/partial/failure badges, readable error guidance, Immich asset IDs, and a final grouped summary. The publication service now reports each completed item without waiting for the entire group.
- Added an `Open in Immich` link for published assets using the verified `/photos/{assetId}` web route. Publication results now carry their persisted destination connection ID so links remain correct for browser-upload batches after reconnect, without exposing API keys.
- Extended existing batch details with the same publication workflow: eligible result selection, browser-source destination choice, per-result `NotBeneficial` confirmation, incremental publication feedback, retryable partial/failed results, final summary, persisted Immich asset IDs, and direct `Open in Immich` links for already-published videos.
- Serialized automatic refresh with user actions and cancel the refresh loop when the component is disposed.

Decision deviations:

- None.

Verification performed:

- `dotnet build ShrinkFrame.sln --configuration Release --no-restore` — completed with zero warnings and zero errors.
- `dotnet test ShrinkFrame.sln --configuration Release --no-build --no-restore` — completed successfully.
- `git diff --check` — completed with no whitespace errors.
## 2026-08-11 — Compose GHCR image reference

Summary:

- Changed the Compose service from the local `shrinkframe:0.1.0-poc` build target to the complete immutable published image reference `ghcr.io/agailloty/shrinkframe:v1.0.0`.
- Removed the Compose `build` section and updated deployment commands to pull the GHCR release before startup.

Decision deviations:

- None.

Verification performed:

- `docker compose config --quiet` — completed successfully.
- `git diff --check` — completed with no whitespace errors.
## 2026-08-11 — Compose environment example

Summary:

- Added a secret-free `.env.example` containing every variable consumed by `compose.yaml`, safe sizing/concurrency defaults, and guidance for the required browser-visible host and origin.
- Documented copying the example to the ignored `.env` file and reiterated that Immich API keys belong in the encrypted UI-managed connection store.

Decision deviations:

- None.

Verification performed:

- `docker compose --env-file .env.example config --quiet` — completed successfully.
- `git diff --check` — completed with no whitespace errors.
# 2026-08-14 — Refresh grouped publication jobs before each upload

- Fixed intermittent optimistic-concurrency failures during grouped Immich publication. The service previously
  loaded every selected job before uploading the first video, so a later job could carry a stale SQLite version
  by the time its publication began.
- Membership is still validated against the requested batch up front, but each job is now reloaded immediately
  before its own publication. This preserves the existing concurrency guard while avoiding false “job changed”
  failures caused by a long-running earlier upload.

## 2026-08-14 — Responsive batch wizard and visible errors

Summary:

- Replaced the single continuously stacked New Batch page with a six-step Source, Videos, Compression, Review,
  Processing, and Results flow while retaining the existing durable batch and option snapshots.
- Added an accessible progress stepper, guarded back/forward navigation, compact step guidance, and sticky action
  controls that remain reachable on small screens.
- Added a sticky assertive error banner and propagated Immich browser failures to it, so errors remain visible
  without returning to the top of a long selection page.
- Collapsed advanced compression controls behind an explicit disclosure, kept the selected Immich count visible,
  and ordered failed/interrupted processing jobs ahead of active and successful jobs.
- Converted upload, preset, review, processing, and publication tables into labelled cards below the Bootstrap
  medium breakpoint while retaining their desktop table layouts.

Decision deviations:

- None. This brings the implementation in line with the already accepted linear-wizard decision.

Verification performed:

- `dotnet build ShrinkFrame.sln --configuration Release --no-restore` — completed with zero warnings and zero errors.
- `dotnet test ShrinkFrame.sln --configuration Release --no-build --no-restore` — passed 213 tests (167 Domain and 46 Infrastructure) with zero failures or skips.

## 2026-08-21 - Add H.265/HEVC compression

Summary:

- Added a persisted H.264/H.265 codec choice to batch and job compression options, defaulting migrated data to H.264.
- Added CPU H.265 encoding through `libx265`, the MP4 `hvc1` sample entry, codec-aware output validation, and wizard controls.
- Extended container and CI encoder checks to require both `libx264` and `libx265`.

Decision deviations:

- H.265/HEVC is now supported after the original version 1.0 exclusion. CPU-only encoding, MP4 output,
  `yuv420p`, HDR rejection, typed FFmpeg arguments, and all existing validation rules remain unchanged.

Verification performed:

- `dotnet test tests/ShrinkFrame.Domain.Tests/ShrinkFrame.Domain.Tests.csproj --configuration Release --no-restore` passed 168 tests.
- `dotnet build ShrinkFrame.sln --configuration Release --no-restore` completed with zero warnings and zero errors.
- `dotnet test ShrinkFrame.sln --configuration Release --no-build --no-restore` passed 215 tests (168 Domain and 47 Infrastructure).
- The host FFmpeg encoder inventory includes both `libx264` and `libx265`; container verification remains pending Docker execution.
- A one-second 320x180 synthetic `libx265` encode completed successfully; ffprobe reported `hevc`, `hvc1`, and `yuv420p`.

## 2026-08-21 - Make Compact the default preset

Summary:

- Added the built-in `compact` preset: H.265/HEVC, CRF 30, medium encoder speed, keep resolution, and automatic audio handling.
- Made `compact` the initial preset for browser and Immich batches while retaining `balanced` for existing persisted jobs and manual selection.
- Kept the selected batch codec global when a different quality preset is assigned to an individual video.

Verification performed:

- `dotnet build ShrinkFrame.sln --configuration Release --no-restore` completed with zero warnings and zero errors.
- `dotnet test ShrinkFrame.sln --configuration Release --no-build --no-restore` passed 215 tests (168 Domain and 47 Infrastructure).

## 2026-08-14 — Recover batch wizard optimistic-concurrency conflicts

Summary:

- Cleared stale EF Core tracking state whenever a compression-job optimistic-concurrency check fails.
- Changed wizard settings and confirmation updates to reload each job immediately before mutation and retry a
  bounded three times when an upload/probe request changes the same job concurrently.
- Added regression coverage proving that a scoped repository can recover after rejecting a stale version.

Decision deviations:

- None. SQLite remains the source of truth and optimistic concurrency remains enforced.

Verification performed:

- `dotnet build ShrinkFrame.sln --configuration Release --no-restore` — completed with zero warnings and zero errors.
- `dotnet test ShrinkFrame.sln --configuration Release --no-build --no-restore` — passed 213 tests (167 Domain and 46 Infrastructure) with zero failures or skips.
## 2026-08-27 — Durable batch processing durations and active-batch navigation

- Batch history, dashboard, and details now report total video encoding time as the sum of each job's persisted FFmpeg elapsed time; batch details and the live processing table also expose the per-video value.
- Active batch links reopen the processing step through a server-resolved batch identifier, restoring durable progress instead of relying on the browser's last wizard state.
- No schema change was required because structured job progress already persists elapsed encoding time.

## 2026-08-27 — Reset consumed video selections

- A successfully confirmed Immich batch now clears its persisted cross-page asset selection after the jobs have captured that selection.
- A successfully confirmed browser-upload batch clears its tab-scoped draft identifier and local file handles. Restoration also rejects an older identifier when its batch is no longer a draft.
- Refreshing or reconnecting while preparing a draft still restores its selection; deliberately starting the next batch begins empty.

## 2026-09-07 - Keep storage deletion confirmation beside the selected job

- Moved the deletion confirmation from below the entire inventory into the selected job's table row, so long inventories no longer hide the next step below the viewport.
- Added an in-progress label, duplicate-submission protection, and recoverable generic error feedback if deletion throws. Explicit confirmation and existing server-side deletion guards remain required.
- Deletion remains per job; the existing service removes a batch when its last job is deleted.
- Verification: Release build passed with zero warnings/errors. Browser interaction was not exercised; manually check a long inventory, confirmation/cancellation, successful removal, and a failed deletion with retry.
- Automated verification: all 215 tests passed (168 Domain, 47 Infrastructure), including existing confirmation, active-job, reference-protection, and artifact/history deletion coverage.

## 2026-12-02 - Image processing with ImageMagick and full metadata preservation

- Browser-upload batches now accept images alongside videos. Jobs carry a `MediaKind` (`Video`/`Image`) and, for images, an `ImageProcessingOptions` snapshot (target format, quality, maximum resolution, suffix) persisted as JSON in SQLite (`AddImageProcessing` migration).
- Image pipeline uses ImageMagick (`magick`/`identify`, pinned Ubuntu Noble `imagemagick` package in the Docker image): `identify -verbose` probes format, geometry, EXIF properties, GPS and embedded profiles; `magick <input> -resize WxH> [-quality Q] <output>` resizes (never upscales) and converts format. No `-strip`: EXIF/XMP/IPTC/ICC metadata is preserved by default.
- Image validation (`ImageOutputValidationPolicy`) blocks on format mismatch, upscale/oversize, capture-date or orientation loss, and warns on any lost EXIF property or embedded profile.
- Video pipeline now maps stream-level metadata explicitly (`-map_metadata:s:v:0`, `-map_metadata:s:a:0` from the selected input streams) in addition to global metadata and chapters, and validation warns when any input container tag is lost or changed (excluding tags FFmpeg legitimately rewrites).
- Image presets: `image-optimized` (keep format, q85), `image-webp` (WebP q80), `image-jpeg` (JPEG q82), `image-web-small` (WebP q75, max 1080p). Image results download with the correct extension/content type and can be reprocessed or published to Immich with the image file name.
- Verification: Release build clean; 233 tests passed (180 Domain, 53 Infrastructure) including magick argument building, verbose probe parsing, image/video validation policy, and metadata mapping tests.

## 2026-12-22 - Fix Immich v4 search connection error

- Verified the configured server directly: Immich 4.0.1, with valid public ping/version endpoints. Checked the request and response contracts against the official `v4.0.1` source.
- Replaced the v4 flat/deprecated search parameters with the structured `filter` and `orderBy` contract, including video type, non-trashed assets, taken-period and album filters.
- Implemented opaque `nextCursor` pagination through the application and Blazor components, with repeated-cursor protection and an explicit error when a later v4 page has no cursor. Preserved v3 `nextPage` behavior.
- Fixed the false `connection.deleted` error caused by search responses omitting the deprecated `total` field. The total remains optional; malformed required fields produce `connection.contract.invalid`, and arbitrary `KeyNotFoundException` instances are no longer mapped to a deleted connection.
- Added regression coverage for structured v4 requests, opaque cursors, missing totals, cursor requirements, and stable contract-error mapping.
- Verification: `dotnet build ShrinkFrame.sln --configuration Release --no-restore` passed with zero warnings/errors; `dotnet test ShrinkFrame.sln --configuration Release --no-restore` passed 237 tests (180 Domain, 57 Infrastructure). Authenticated search was not run because no API key was used for this check.
