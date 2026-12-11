#!/usr/bin/env bash
# DL-130 (ADR-0032, R-049): says whether the base images pinned in backend/Dockerfile are still what their tags point to.
# Microsoft rebuilds an image under the same tag when an Ubuntu package is fixed (for example libc6 for CVE-2026-136270); the
# Dockerfile pins tag and digest, so the fix arrives only when someone changes the digest in a reviewed PR.
# Reads the registry only (docker buildx imagetools inspect); changes nothing, pulls nothing, needs no credentials.
# Usage: scripts/base-image-check.sh
# Exit: 0 every pin matches its tag; 3 a tag now points to a newer digest (printed); 1 the check could not run.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
dockerfile="$root/backend/Dockerfile"

pins="$(sed -n 's/^ARG \(SDK_IMAGE\|RUNTIME_IMAGE\)=\(.*\)$/\1 \2/p' "$dockerfile")"
if [ "$(printf '%s\n' "$pins" | grep -c .)" -ne 2 ]; then
  echo "Could not read SDK_IMAGE and RUNTIME_IMAGE from backend/Dockerfile." >&2
  exit 1
fi

status=0
while read -r name ref; do
  image="${ref%@*}"
  pinned="${ref#*@}"
  # Only Microsoft's registry, tag and sha256 digest: nothing else is looked up.
  if ! [[ "$image" =~ ^mcr\.microsoft\.com/dotnet/[a-z]+:[0-9A-Za-z.-]+$ && "$pinned" =~ ^sha256:[0-9a-f]{64}$ ]]; then
    echo "${name}: not a pinned mcr.microsoft.com/dotnet image with a sha256 digest." >&2
    exit 1
  fi
  current="$(timeout 60 docker buildx imagetools inspect "$image" --format '{{json .Manifest.Digest}}' | tr -d '"')" || {
    echo "${name}: could not read ${image} from the registry." >&2
    exit 1
  }
  if [ "$current" = "$pinned" ]; then
    echo "${name}: ${image} up to date (${pinned})"
  else
    echo "${name}: ${image} has a newer digest: ${current} (pinned ${pinned}). Update backend/Dockerfile in a reviewed PR."
    status=3
  fi
done <<< "$pins"
exit "$status"
