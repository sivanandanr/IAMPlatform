#!/usr/bin/env bash
# DL-125 (ADR-0032, P0-015): builds the seven host images from backend/Dockerfile, tagged iam/<name>:<tag>.
# Usage: scripts/container-build.sh [tag]   (default tag: local). Run from anywhere; the build context is the repository root.
set -euo pipefail

tag="${1:-local}"
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

# name=project (relative to backend/src)
images=(
  "api=Host/IAM.Api/IAM.Api.csproj"
  "bff=Host/IAM.Bff/IAM.Bff.csproj"
  "worker-lifecycle=Workers/IAM.Workers.Lifecycle/IAM.Workers.Lifecycle.csproj"
  "worker-notification=Workers/IAM.Workers.Notification/IAM.Workers.Notification.csproj"
  "worker-provisioning=Workers/IAM.Workers.Provisioning/IAM.Workers.Provisioning.csproj"
  "worker-request=Workers/IAM.Workers.Request/IAM.Workers.Request.csproj"
  "worker-workflow=Workers/IAM.Workers.Workflow/IAM.Workers.Workflow.csproj"
)

revision="$(git -C "$root" rev-parse --short=12 HEAD 2>/dev/null || echo unknown)"
for entry in "${images[@]}"; do
  name="${entry%%=*}"
  project="${entry#*=}"
  echo "::group::Build iam/${name}:${tag}"
  docker build --pull=false -f "$root/backend/Dockerfile" \
    --build-arg "PROJECT=${project}" \
    --label "org.opencontainers.image.revision=${revision}" \
    -t "iam/${name}:${tag}" "$root"
  echo "::endgroup::"
done

docker image ls --filter "reference=iam/*:${tag}" --format '{{.Repository}}:{{.Tag}}  {{.Size}}'
