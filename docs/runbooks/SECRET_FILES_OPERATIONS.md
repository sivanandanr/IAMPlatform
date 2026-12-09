# Runbook — Secret files: mounting, rotation and startup failures (DL-124, ADR-0031)

Status: **draft, not reviewed.** Phase 0 has no Dockerfiles or deployment manifests, so nothing below has run on a real platform yet. Needs DevOps and Security Architect review before any shared environment uses it.

Outside Development every host (API, BFF, the five workers) and the access bootstrap tool read their secrets only from files in `Secrets:Directory`. The names, the limits and what is refused are in [ADR-0031](../adr/ADR-0031-secret-delivery-by-mounted-files.md) and [LOCAL_ENVIRONMENT.md §3d-1](LOCAL_ENVIRONMENT.md).

## 1. Mounting

**Rules for every platform**
- One secret set per host, holding only that host's files (R-047). Never one shared folder for every host.
- Read-only, owned by the host's account, mode `0400` (owner read only). A file its group or others can write stops the host.
- Local to the machine: a network share stops the host.
- Set `Secrets__Directory` to the mount's absolute path. There is no default.
- The .NET container images run as the non-root user `app` (uid and gid 1654).

**Kubernetes**
- One Secret per workload, mounted as a volume (not `subPath`: a `subPath` mount never sees a rotated value), with `defaultMode: 0400`, for example at `/run/iam-secrets`.
- Pod `securityContext`: `runAsUser: 1654`, `runAsGroup: 1654`, `fsGroup: 1654`, `runAsNonRoot: true`.
- Kubernetes writes each key as a link into its `..data` folder. That is accepted: a link may point only inside the secret directory.
- Don't point `Secrets__Directory` at `/run/secrets` or `/var/run/secrets`: Kubernetes keeps the service-account token there.
- A vault agent or CSI driver must write plain files with static values into that directory. Leased credentials that expire can't be followed (restart-only rotation).

**Docker compose**
- A top-level `secrets:` entry with `file:` is a bind mount outside swarm: the file keeps the host file's owner and mode (`uid`, `gid` and `mode` apply only in swarm). Before starting, make each host file owned by 1654 with mode `0400`, or the non-root process can't read it.
- Mount the host's secrets under one target folder, for example `target: /run/iam-secrets/DatabasePasswords__audit`, and set `Secrets__Directory=/run/iam-secrets`.

**Windows (on-premises connector workers)**
- A local folder per worker, for example `D:\iam\secrets\provisioning`. Remove inherited permissions and grant read to the worker's service account only (administrators keep full control):
  ```powershell
  icacls 'D:\iam\secrets\provisioning' /inheritance:r /grant:r 'NT SERVICE\IamProvisioning:(OI)(CI)R' 'BUILTIN\Administrators:(OI)(CI)F'
  ```
- Set `Secrets__Directory` to that absolute path.

## 2. Rotation
A host reads its secrets once, at startup. Rotation is: change the **source** secret (the Kubernetes Secret, the compose host file, the vault path), then **replace** the hosts. On Kubernetes that is a rollout restart (`kubectl rollout restart deployment/<name>`), which starts new pods with the new mount; restarting a container in an old pod may still see the old value.

| Secret | How |
|---|---|
| Audit keys | Two steps: add the new key everywhere, then activate it ([AUDIT_INTEGRITY_KEYS.md](AUDIT_INTEGRITY_KEYS.md)) |
| Provisioning ledger keys | Two steps, two people ([PROVISIONING_LEDGER_OPERATIONS.md](PROVISIONING_LEDGER_OPERATIONS.md)) |
| HR hash keys | Two steps ([HR_SYNC_OPERATIONS.md](HR_SYNC_OPERATIONS.md)) |
| A module login's database password | Two logins, below |
| Broker password | Two broker users, the same way as database logins |
| BFF client secret | At the identity provider, with an overlap period if it supports one; otherwise in a maintenance window |

**Database password: switch between two logins.** SQL Server and PostgreSQL allow one password per login, so changing it in place breaks every host using that login until it restarts. Instead, keep two logins per module (`iam_<schema>_a`, `iam_<schema>_b`) with the same grants (`bootstrap-module.sql`):
1. Give the unused login a new generated password.
2. Change the host's `ConnectionStrings__<schema>` to that login and its `DatabasePasswords__<schema>` file to its password, together.
3. Roll the hosts that use the schema, one at a time. Hosts still on the old login keep working.
4. When none uses the old login any more, disable it; give it a new password at the next rotation.

Don't retry a failed login in a loop: a login with a lockout policy (`CHECK_POLICY`) locks every host that shares it.

## 3. Startup failures
These happen before logging starts: the host exits with a non-zero code and writes the message to standard error (`kubectl logs <pod> --previous`, `docker compose logs <service>`, the Windows event log for a service). No message ever contains a secret value.

| Message contains | Cause | Fix |
|---|---|---|
| `is not a known secret` | A file in the secret directory that isn't a secret name | Remove it; only secret files belong there |
| `must hold 1 to 8192 bytes` / `one line of text` / `not UTF-8` | An empty, oversized or malformed file | Write the value again as one line of UTF-8 text |
| `can be written by its group or by others` | Mode allows group or other writes | Mount read-only, mode `0400` |
| `a link out of the secret directory` / `leads to no file` | A link pointing elsewhere or nowhere | Mount the secret itself; Kubernetes' own links are fine |
| `given twice` | Two names differing only in case | Keep one |
| `must be an absolute path` / `does not exist` / `network share` | `Secrets__Directory` is wrong | Set it to the local mount path |
| `The secret ... comes from an environment variable` (or command line, configuration file) | A secret set somewhere other than the files | Move it into its file and remove it from there |
| `carries a password` | A password inside `ConnectionStrings__<schema>` | Move it to `DatabasePasswords__<schema>` |
| `has no password` | No `DatabasePasswords__<schema>` file | Add the file (or use Integrated Security) |
| `uses 'passfile'` (or `ssl password`, `ssl key`, `authentication`) | The connection string takes a credential from elsewhere | Remove that keyword; use a password file |
| `The environment variable PGPASSWORD is set` (or another driver variable) | A credential variable in the host's environment | Unset it |
| `runs as Development inside a container` / `is set but the host runs as Development` | The environment name says Development where a deployment runs | Set `DOTNET_ENVIRONMENT` (or `ASPNETCORE_ENVIRONMENT`) to the deployment's name |
| `DL-124:` followed by one of the above, after the host had started | Configuration changed while running (a reloaded file, a source added later) | Undo the change; the process stopped on purpose |
