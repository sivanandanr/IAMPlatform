# Container images: build, run and check

DL-125, ADR-0032. For secret files see [SECRET_FILES_OPERATIONS.md](SECRET_FILES_OPERATIONS.md).

## 1. Build
From the repository root, with Docker running Linux containers:

```bash
scripts/container-build.sh            # tags iam/<name>:local
scripts/container-build.sh 2026-12-09 # any other tag
```

One image is built with:

```bash
docker build -f backend/Dockerfile --build-arg PROJECT=Host/IAM.Api/IAM.Api.csproj -t iam/api:local .
```

`PROJECT` is relative to `backend/src`. The images are `api`, `bff`, `worker-lifecycle`, `worker-notification`, `worker-provisioning`, `worker-request` and `worker-workflow`.

## 2. Run
Every image needs its secrets mounted read-only at `/run/iam-secrets` (one file per secret; names in SECRET_FILES_OPERATIONS.md). Without the mount the host stops at startup. Run hardened:

```bash
docker run --read-only --tmpfs /tmp:rw,noexec,nosuid,size=64m \
  --cap-drop ALL --security-opt no-new-privileges:true \
  -v iam-api-secrets:/run/iam-secrets:ro \
  -e IAM_DB_PROVIDER=SqlServer -e ConnectionStrings__identity="Server=...;Database=iam;User ID=iam_identity" \
  -p 8080:8080 iam/api:local
```

- Leave `DOTNET_ENVIRONMENT` unset (Production) or set it in the deployment manifest. Development is refused in these images.
- Settings that are not secret go in environment variables or a mounted `appsettings.Production.json`. Never put a password in a connection string or an environment variable: the host refuses it.
- The API and BFF listen on 8080 and answer `GET /health/live`. Workers have no listener.
- The images contain no shell. To look inside a running one, use `docker debug` or an ephemeral debug container, not `docker exec ... sh`.

## 3. Check locally as CI does

```bash
scripts/container-smoke-test.sh local
```

It creates and removes a volume `iam-smoke-secrets-<pid>` and containers named `iam-smoke-*`. It needs no database or broker.

Scan an image (Trivy v0.77.0, from the GitHub release, checked against the SHA-256 in `.github/workflows/pr.yml`):

```bash
trivy image --scanners vuln,secret --severity HIGH,CRITICAL --ignore-unfixed --ignorefile .trivy-exceptions --exit-code 1 iam/api:local
trivy image --format cyclonedx --output api.cdx.json iam/api:local
```

## 4. When the scan gate fails
1. Read which package and image. A finding in an Ubuntu or .NET runtime package means a newer base image is needed. A finding in a NuGet package means a package update (ask before changing versions, CLAUDE.md).
2. Base image: `scripts/base-image-check.sh` says whether either pinned tag now points to a newer digest (exit 3, the new digest printed; exit 0 up to date; DL-130). Or look up the new digest with `docker buildx imagetools inspect mcr.microsoft.com/dotnet/aspnet:<tag>` and change both the tag and the digest in `backend/Dockerfile` in a reviewed PR.
3. Don't add `--skip` options or a `.trivyignore` to get past the gate. The only way past it is an entry in `.trivy-exceptions`: one finding, with a reason, a reference, an owner decision, Security Architect approval and an `exp:` date (at most two weeks ahead). After that date the gate fails again. Remove the entry when the fix lands.

Current exceptions: CVE-2026-136270 (libc6, base image), until 2026-12-23 (R-049). On 2026-12-11 Microsoft had not rebuilt `aspnet:10.0.16-noble-chiseled`; run `scripts/base-image-check.sh` to see whether it has. If there is no rebuild by 2026-12-21, the owner and Security Architect decide what happens before the expiry (R-049).

Findings with no fixed version are listed by the "Unfixed HIGH and CRITICAL findings" step and tracked under R-049.

## 5. Startup failures in a container
A refused start prints `Unhandled exception. System.InvalidOperationException: ...` with the reason, then exits non-zero (139 in these images). The reasons are listed in SECRET_FILES_OPERATIONS.md. No secret value is ever printed.
