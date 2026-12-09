#!/usr/bin/env bash
# DL-125 (ADR-0032, P0-015): the images run the way a deployment runs them, with secrets mounted as files (DL-124, ADR-0031).
#  1. A secret volume laid out the way Kubernetes writes one: values in a timestamped folder, "..data" linking to it, and each secret
#     name a link into "..data"; owned by the app user (1654), files mode 0400. Values are random and exist only in that volume.
#  2. The API and the BFF start as Production from it, hardened (read-only root, no capabilities, no new privileges), and
#     /health/live answers.
#  3. Every image refuses to start when a secret comes from an environment variable, or when PGPASSWORD is set, and never prints
#     the value.
# No database or broker is needed: nothing here opens a connection. Usage: scripts/container-smoke-test.sh [tag] (default: local).
set -euo pipefail
export MSYS_NO_PATHCONV=1 # Git Bash on Windows: pass container paths through unchanged.

tag="${1:-local}"
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
# The pinned SDK image from the Dockerfile (already pulled by the build) prepares the volume: it has a shell, the runtime image doesn't.
helper="$(sed -n 's/^ARG SDK_IMAGE=//p' "$root/backend/Dockerfile")"
volume="iam-smoke-secrets-$$"
marker="smoke-env-value-$RANDOM$RANDOM" # what a refused setting carries; it must never appear in output
schemas=(identity configuration catalog organization account policy request provisioning workflow lifecycle audit)
images=(api bff worker-lifecycle worker-notification worker-provisioning worker-request worker-workflow)
failures=0

cleanup() {
  docker rm -f iam-smoke-api iam-smoke-bff iam-smoke-refusal >/dev/null 2>&1 || true
  docker volume rm -f "$volume" >/dev/null 2>&1 || true
}
trap cleanup EXIT

fail() { echo "FAIL: $*"; failures=$((failures + 1)); }

docker volume create "$volume" >/dev/null
docker run --rm --network none --user 0 -v "$volume:/s" --entrypoint bash "$helper" -c '
  set -euo pipefail
  data=..2026_01_01_00_00_00.000000001
  mkdir "/s/$data"
  random() { head -c "$1" /dev/urandom | base64 -w0; }
  random 32 > "/s/$data/Audit__Integrity__Keys__smoke-1"
  random 24 > "/s/$data/Oidc__ClientSecret"
  for schema in '"${schemas[*]}"'; do random 24 > "/s/$data/DatabasePasswords__$schema"; done
  ln -s "$data" /s/..data
  for file in "/s/$data"/*; do ln -s "..data/$(basename "$file")" "/s/$(basename "$file")"; done
  chown -R 1654:1654 /s
  chmod 0400 "/s/$data"/*
  chmod 0500 "/s/$data" /s
'

hardening=(--read-only --tmpfs /tmp:rw,noexec,nosuid,size=64m --cap-drop ALL --security-opt no-new-privileges:true
  --pids-limit 256 --memory 512m -v "$volume:/run/iam-secrets:ro")
settings=(-e IAM_DB_PROVIDER=PostgreSql -e Audit__Integrity__ActiveKeyId=smoke-1
  -e Authentication__Jwt__Authority=https://idp.invalid/realms/smoke -e Authentication__Jwt__Audience=iam-api
  -e Oidc__Authority=https://idp.invalid/realms/smoke -e Oidc__ClientId=iam-portal
  -e ReverseProxy__Clusters__iam-api__Destinations__api__Address=http://api.invalid/)
for schema in "${schemas[@]}"; do
  settings+=(-e "ConnectionStrings__${schema}=Host=db.invalid;Database=iam;Username=iam_${schema}")
done

# 2. Startup: API and BFF answer /health/live.
for name in api bff; do
  docker run -d --name "iam-smoke-${name}" "${hardening[@]}" "${settings[@]}" -p 127.0.0.1::8080 "iam/${name}:${tag}" >/dev/null
  port="$(docker port "iam-smoke-${name}" 8080/tcp | head -n1 | sed 's/.*://')"
  live=""
  for _ in $(seq 1 60); do
    if curl -fsS --max-time 2 "http://127.0.0.1:${port}/health/live" >/dev/null 2>&1; then live=yes; break; fi
    if [ "$(docker inspect -f '{{.State.Running}}' "iam-smoke-${name}")" != "true" ]; then break; fi
    sleep 1
  done
  if [ -n "$live" ]; then
    echo "ok: iam/${name} started as Production from the mounted secrets and /health/live answers"
  else
    fail "iam/${name} did not answer /health/live"
    docker logs "iam-smoke-${name}" 2>&1 | tail -n 40
  fi
  docker rm -f "iam-smoke-${name}" >/dev/null
done

# 3. Refusals: each image stops, names the cause and never prints the value.
refuse() {
  local image="$1" variable="$2" expected="$3" output code
  set +e
  output="$(timeout 90 docker run --rm --name iam-smoke-refusal "${hardening[@]}" "${settings[@]}" -e "${variable}=${marker}" "iam/${image}:${tag}" 2>&1)"
  code=$?
  set -e
  docker rm -f iam-smoke-refusal >/dev/null 2>&1 || true
  if [ "$code" -eq 0 ] || [ "$code" -eq 124 ]; then
    fail "iam/${image} started with ${variable} set (exit ${code})"
  elif ! grep -qF -- "$expected" <<<"$output"; then
    fail "iam/${image} stopped with ${variable} set, but not for that reason (exit ${code}):"
    tail -n 20 <<<"$output"
  elif grep -qF -- "$marker" <<<"$output"; then
    fail "iam/${image} printed the value of ${variable}"
  else
    echo "ok: iam/${image} refuses ${variable} (exit ${code}) without printing it"
  fi
}

for image in "${images[@]}"; do
  refuse "$image" Messaging__RabbitMq__Password "comes from an environment variable"
  refuse "$image" PGPASSWORD "The environment variable PGPASSWORD is set"
done

if [ "$failures" -ne 0 ]; then
  echo "${failures} smoke check(s) failed"
  exit 1
fi
echo "All smoke checks passed"
