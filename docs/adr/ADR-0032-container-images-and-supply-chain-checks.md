# ADR-0032: Container images and supply-chain checks in CI
Status: Proposed (DL-125; built and run locally; not approved) | Date: 2026-12-09 | Decision owners: DevOps lead, Security Architect

## Context and requirements
- P0-015 (CI/CD, Blueprint §11 and §14): CI had secret scan, build, tests, e2e, parity on both engines and CodeQL (ADR-0024). It had no images, no SBOM, no image scan and no signing.
- `docs/security/SECURITY_BASELINE.md` §6: pin base images (digest for production), generate an SBOM, scan images, sign artifacts, deploy immutable least-privilege artifacts.
- DL-124 / ADR-0031: secrets reach a host only as mounted files. Until this slice nothing proved that in a real container with a real mount (R-047, R-048).
- Owner decisions (2026-12-09): Trivy for SBOM and scan; build only, no push or signing yet; gate on HIGH and CRITICAL findings with a fix; smoke test covers startup and refusals, no database or broker.

## Options considered
1. **Trivy** (Aqua Security, Apache-2.0): one binary for CycloneDX SBOM, vulnerability and secret scan. Chosen.
2. Syft + Grype (Anchore, Apache-2.0): same result, two binaries to pin and update.
3. Publish to GHCR and sign keylessly with cosign on push to `main`: deferred until a deployment platform and registry are decided. Keyless signing writes the repository and workflow names to Sigstore's public log.

## Decision
**One Dockerfile, seven images** (`backend/Dockerfile`, build argument `PROJECT`):

| Image | Project |
|---|---|
| `iam/api` | `Host/IAM.Api` |
| `iam/bff` | `Host/IAM.Bff` |
| `iam/worker-lifecycle`, `-notification`, `-provisioning`, `-request`, `-workflow` | `Workers/IAM.Workers.*` |

- **Build stage:** `mcr.microsoft.com/dotnet/sdk:10.0.405-noble` (10.0.403 until DL-130), pinned by digest, matching `global.json`. Locked restore and Release build with warnings as errors, as in CI. The context is the repository root, cut down by `backend/Dockerfile.dockerignore` to an allowlist: shared build files and `backend/src` without `bin`, `obj` or local settings. `.env` can't reach the build.
- **Runtime stage:** `mcr.microsoft.com/dotnet/aspnet:10.0.16-noble-chiseled`, pinned by digest. Chiseled Ubuntu: no shell, no package manager. The workers use it too, because they reference ASP.NET Core through the Security building block.
- **Process:** user 1654 (non-root). The application files are owned by root, mode 0555, so the process can't change its own code. Entry point `/app/iam-host`; `.pdb` files and `appsettings.Development.json` are removed.
- **Secrets:** none in the image. `Secrets__Directory=/run/iam-secrets` is set, so a host without the mount stops at startup (DL-124). The base image sets `DOTNET_RUNNING_IN_CONTAINER=true`, so Development is refused in these images (DL-124(k)). `DOTNET_ENVIRONMENT` is not set, which means Production.
- **Globalization:** the chiseled image runs in invariant mode (`DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=true`). No code asks for a named culture or time zone today. That must be revisited before any feature formats dates for people or converts time zones (R-049).

**CI job `containers`** (`.github/workflows/pr.yml`, on every PR and push to `main`):
1. Install Trivy v0.77.0 from its GitHub release, verified by SHA-256 (as gitleaks is).
2. Build the seven images (`scripts/container-build.sh`).
3. Smoke test (`scripts/container-smoke-test.sh`):
   - A volume laid out the way Kubernetes writes a secret (timestamped folder, `..data` link, a link per name), files mode 0400, owner 1654, random values.
   - The API and BFF start as Production, hardened (read-only root, all capabilities dropped, no new privileges, memory and process limits), and `/health/live` answers.
   - Each of the seven images refuses to start with `Messaging__RabbitMq__Password` in its environment or `PGPASSWORD` set; the output must name the cause and must not contain the value.
4. A CycloneDX SBOM per image, kept for 30 days as the `sbom-cyclonedx` artifact.
5. **Gate:** vulnerability and secret scan; fails on any HIGH or CRITICAL finding that has a fixed version.
6. Report only: HIGH and CRITICAL findings with no fix, listed in the log (R-049).
7. Exceptions: `.trivy-exceptions`, read by the gate only. Each entry is one finding with a reason, an owner decision, Security Architect approval and an expiry date, after which the gate fails again.

Nothing is pushed or signed. The images are thrown away when the job ends.

## Security and privacy impact
- Smaller attack surface: no shell, no package manager, non-root, code not writable by the process.
- Secret delivery (ADR-0031) is now tested in a real container with a real mount on every PR.
- The SBOM lists OS and NuGet packages. It holds no secrets or personal data; it is a build artifact visible to people with read access to the repository's Actions.
- Supply chain: two Microsoft images by digest and one Trivy binary by checksum. Trivy downloads its vulnerability database from `ghcr.io` (Aqua's `trivy-db`) at scan time; that database isn't pinned, so the same image can pass today and fail tomorrow. That is intended.
- Not yet covered: signing and provenance, a registry, image promotion, base-image update automation (Dependabot is not approved), runtime policy (Kubernetes Pod Security, network policies).

## SQL Server vs PostgreSQL impact
None to the images: both drivers are in every image and the provider is chosen by configuration (`IAM_DB_PROVIDER`). The smoke test uses PostgreSQL connection strings without connecting; the `PGPASSWORD` refusal is PostgreSQL-specific, and SQL Server has no equivalent driver variable.

## Hybrid deployment impact
The images are what will run on-premises next to AD, SAP and the database. They need no inbound access except port 8080 on the API and BFF. Workers have no listener.

## Operational consequences and rollback
- Local build: about 8 minutes for all seven images on the developer machine (2026-12-09, no warm cache). Sizes: about 305 MB per API or worker image, 185 MB for the BFF.
- Base image updates: change the tag and digest in `backend/Dockerfile` by hand, in a reviewed PR.
- Rollback: remove the `containers` job; the Dockerfile and scripts are not used elsewhere.

## Tests / evidence
Local, 2026-12-09 (Docker Desktop, Windows 11, Linux containers):
- `scripts/container-build.sh local`: all seven images built, warnings as errors.
- `scripts/container-smoke-test.sh local`: all smoke checks passed (2 startups, 14 refusals), 58 s.
- Trivy v0.77.0 on the seven saved images: 0 HIGH or CRITICAL findings, with or without a fix; no secrets found. SBOM for `iam/api`: CycloneDX 1.7, 127 components (8 Ubuntu packages, 115 NuGet packages).
- Refused startups exit with the runtime's unhandled-exception code (139 in these images) after printing the reason. The smoke test checks a non-zero exit that is not the 90-second timeout.
- First CI run (PR #89): build, smoke test and SBOM passed on the Linux runner; the gate failed on CVE-2026-136270 (HIGH, libc6 2.39-0ubuntu8.12, fixed in 8.13), published 2026-12-08, after the local scan. Microsoft had not published a rebuilt image. The images contain no setuid or setgid file, which the exploit needs. Owner decision 2026-12-09: an expiring exception until 2026-12-23, pending Security Architect sign-off. Checked locally: the gate fails without the entry, passes with it, and fails again with an expired entry.
- DL-130(a), 2026-12-22: Microsoft rebuilt both base images on 2026-12-15 (same .NET versions); the rebuilt digests are pinned and the CVE-2026-136270 exception is removed. Proof is the CI scan gate passing with no exception.
- Workflow YAML not linted locally (no actionlint or YAML parser installed); first evidence comes from the first PR run.

## Open questions and approvals
- Registry, signing (keyless or key-based) and promotion stages: wait for the deployment platform decision.
- Branch protection making `containers` a required check (O-2).
- Dependabot or another way to keep base-image digests and Trivy current. `scripts/base-image-check.sh` (DL-130) says when a pinned tag has moved to a newer digest; running it on a schedule is still to decide.
- Sign-off: DevOps lead and Security Architect (approval pack §4).
