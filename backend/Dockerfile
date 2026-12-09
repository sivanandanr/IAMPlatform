# syntax=docker/dockerfile:1
# DL-125 (ADR-0032, P0-015): one image per long-running .NET host (API, BFF and the five workers), built from this file with
#   docker build -f backend/Dockerfile --build-arg PROJECT=Host/IAM.Api/IAM.Api.csproj -t iam/api:local .
# The build context is the repository root (shared props, NuGet.config, global.json); backend/Dockerfile.dockerignore lets in only
# what the build needs, so .env and other local files never reach it.
# - Base images pinned by tag and digest (SECURITY_BASELINE §6). The SDK matches global.json; the runtime is the newest .NET 10 patch.
# - Runtime: ASP.NET Core "chiseled" Ubuntu: no shell, no package manager, non-root user app (uid 1654). Even the workers need the
#   ASP.NET Core runtime (they use the Security building block).
# - No secret is ever in the image. Secrets are mounted at /run/iam-secrets at run time (DL-124, ADR-0031); without the mount the
#   host stops at startup.

ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0.403-noble@sha256:212fe4cb74627d5adf9817a4088906ae3edff1bd853bb27565d4b46731efe61e
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0.16-noble-chiseled@sha256:2721816bf06e13da5a162a9e3ee759ae475697f75730e25cca647976034896e0

FROM ${SDK_IMAGE} AS build
# The host project, relative to backend/src, for example Workers/IAM.Workers.Provisioning/IAM.Workers.Provisioning.csproj.
ARG PROJECT
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
WORKDIR /src
COPY .editorconfig global.json Directory.Build.props Directory.Packages.props NuGet.config ./
COPY backend/src/ backend/src/
# Locked restore (ContinuousIntegrationBuild turns on RestoreLockedMode), Release build with warnings as errors, as in CI.
RUN test -n "${PROJECT}" \
 && dotnet restore "backend/src/${PROJECT}" -p:ContinuousIntegrationBuild=true \
 && dotnet publish "backend/src/${PROJECT}" -c Release --no-restore -p:ContinuousIntegrationBuild=true -o /app \
 && name="$(basename "${PROJECT}" .csproj)" \
 && mv "/app/${name}" /app/iam-host \
 && rm -f /app/*.pdb /app/appsettings.Development.json

FROM ${RUNTIME_IMAGE} AS runtime
ARG PROJECT
LABEL org.opencontainers.image.title="IAM Platform host" \
      org.opencontainers.image.description="${PROJECT}" \
      org.opencontainers.image.source="https://github.com/sivanandanr/IAMPlatform" \
      org.opencontainers.image.licenses="NOASSERTION"
WORKDIR /app
# Owned by root and not writable by the app user: the process can't change its own code.
COPY --from=build --chown=0:0 --chmod=0555 /app/ ./
ENV Secrets__Directory=/run/iam-secrets
USER 1654:1654
EXPOSE 8080
ENTRYPOINT ["/app/iam-host"]
