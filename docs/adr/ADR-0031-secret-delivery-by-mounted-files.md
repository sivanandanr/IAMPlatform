# ADR-0031: Secret delivery by mounted secret files
Status: Proposed (DL-124, amended by DL-124(k) after the Security Architect and DevOps review; built in tests; not approved) | Date: 2026-12-09 | Decision owners: Security Architect, DevOps lead

## Context and requirements
- P0-013 (secrets and permissions): the permission slices are built; secrets were still read from ordinary host configuration (environment variables, appsettings, user secrets).
- `docs/security/SECURITY_BASELINE.md` §5 asks for vault-backed secret references, rotation and least privilege per workload. §6 asks that dev, test and prod secrets and identities be isolated.
- The secrets today:
  - each module login's database password, inside `ConnectionStrings:<schema>`;
  - the broker password (`Messaging:RabbitMq:Password`);
  - the BFF's OIDC client secret (`Oidc:ClientSecret`);
  - the audit, provisioning ledger and HR hash key rings (DL-121, DL-110, DL-113).
- The owner decided against Azure for now (2026-12-08). Key Vault is not available, and no secret server is wanted yet.

## Options considered
1. **Mounted secret files** (chosen): the platform mounts one read-only file per secret into each host; the host reads them at startup. Docker/compose secrets, Kubernetes secrets, or a vault agent or CSI driver (OpenBao, HashiCorp Vault, Azure Key Vault, AWS) can produce the same files. None of these platforms is tested yet: there are no Dockerfiles or manifests (see Tests).
2. **OpenBao server**: real leases, access audit and rotation, but a new server to run, unseal and back up, plus a client package.
3. **HashiCorp Vault**: as 2, under the Business Source Licence; needs procurement/legal.
4. **Environment variables, validated only**: nothing new, but secrets stay readable in each host's environment.

## Decision and rationale
Option 1 (owner answers, 2026-12-08):
- **Read from mounted files.**
- **Refuse outside Development.** A host started outside Development stops if any secret arrives any other way.
- **Restart to rotate.**
- **Only the password is secret.** Server, database and login stay in ordinary configuration.

This departs from SECURITY_BASELINE §5 (vault-backed references, rotation): it needs a recorded Security Architect exception (open below).

**How it works**
- `Secrets:Directory` names the directory: an absolute, local path that must exist. There is **no default** (DL-124(k)): a deployment names it, so a platform folder such as Kubernetes' `/run/secrets` (which holds the service-account token) is never read by accident. A network path (`\\server\share`, `//server/share`) stops the host.
- File names are the setting with `__` for `:`, for example `DatabasePasswords__audit` or `Audit__Integrity__Keys__k1`.
- Only the secret names in `SecretNames` are loaded. Any other file stops the host, so a planted file can never override an ordinary setting such as a telemetry endpoint or a connector address. Two names that differ only in case stop it too.
- Files must be 1 to 8 KB, at most 100 of them, one line of UTF-8 text. Each file is read through one open handle, never more than 8 KB + 1 bytes, so its size can't change between the check and the read.
- Subfolders and names starting with `.` are skipped. A file may be a link only to a file inside the same directory: this is how Kubernetes writes secrets (`name -> ..data/name`). A link out of the directory, or one that leads nowhere, stops the host.
- On Linux and macOS a file its group or others can write stops the host. Readable-by-others is allowed (Kubernetes' default mode is 0644), but the runbook asks for 0400.
- A host reads its files once at startup, after every other configuration source and before anything reads a setting. The source code lives in `IAM.BuildingBlocks.Security/SecretDelivery/`.

**Where a secret may come from**
- A secret counts as coming from the last configuration source that has it.
- Accepted: the secret files, and values set in code (exactly the in-memory provider, not a subclass; tests, which a deployment can't add).
- Refused outside Development: environment variables, the command line, configuration files including user secrets, and any other source.
- A connection string from ordinary configuration that carries a password is refused too.
- A login's password (`DatabasePasswords:<schema>`) is set into its connection string by the driver's own builder (`SqlConnectionStringBuilder`, `NpgsqlConnectionStringBuilder`), never by joining text.

**No driver finds a credential on its own (DL-124(k))**
- Outside Development every connection string needs its password file `DatabasePasswords__<name>`, unless it uses Integrated Security (the process's own operating-system identity). Without one, Npgsql would fall back to `PGPASSWORD` or a `.pgpass` file.
- The variables drivers read a credential from (`PGPASSWORD`, `PGPASSFILE`, `PGSSLKEY`, `AZURE_CLIENT_SECRET`, `AZURE_CLIENT_CERTIFICATE_PATH`, `AZURE_CLIENT_CERTIFICATE_PASSWORD`, `AZURE_PASSWORD`) must be unset.
- A connection string may not use `Passfile`, `SSL Password`, `SSL Key` or an `Authentication` mode other than `SqlPassword`.
- The access bootstrap tool reads its login with the driver's own parser, so `User ID=iam_bootstrap_x;UID=iam_api` is refused as `iam_api`.

**Development is not trusted where a deployment runs (DL-124(k))**
- Development turns the checks off. A host that says Development stops if it runs in a container (`DOTNET_RUNNING_IN_CONTAINER=true`) or if `Secrets:Directory` is set.

**Checked again after startup (DL-124(k))**
- When configuration changes (a reloaded `appsettings` file, a source added after startup) the check runs again. A violation then stops the process (`Environment.FailFast`, naming the setting, never the value), because a running host can't refuse politely.

**Package:** none. A small first-party configuration source replaces Microsoft's KeyPerFile provider, which had been approved, so the allowlist and the bounds are checked before any value is read.

## Security and privacy impact
- **Gains**
  - Secrets no longer travel in environment variables, which process listings, `/proc/<pid>/environ` and child processes expose. (Values a host holds in memory still appear in its crash dumps; dumps must be handled as secret.)
  - Every refusal names the setting and the kind of source, never the value.
- **Limits (residuals)**
  - There is no secret server, so no leases and no record of who read a secret.
  - Scoping secrets to one host depends on the deployment mounting only that host's files (R-047).
  - The audit key is still shared by the hosts that hold it (R-027).
  - Values set in code are accepted, which is a seam for tests only (R-048).
  - On a developer's machine Development accepts secrets from anywhere; whoever sets the environment name can claim it. The container and directory checks narrow this, but don't close it (R-048).
  - Dynamic or leased credentials (a vault agent issuing database logins that expire) can't be followed: rotation needs a restart.

**Access bootstrap tool (DL-124(j))**
- The one-time operator tool reads its bootstrap password (`DatabasePasswords__bootstrap`) and the audit key from secret files the same way, with the same refusals. With no host around it, `DOTNET_ENVIRONMENT` unset means Production.
- The operator writes the files into a private folder for the run and deletes it afterwards (runbook `ACCESS_CONTROL_BOOTSTRAP.md`).

## SQL Server vs PostgreSQL impact
- Password joining and login reading use each driver's builder.
- There are tests for both.
- There are no schema changes.

## Hybrid deployment impact
Connector workers on premises receive their secrets the same way. Their secret directory must be local to the host, never a network share (refused), with access limited to the worker's account (Windows ACL steps in `SECRET_FILES_OPERATIONS.md`). Connector credentials (LDAP bind, SAP) are not secret names yet; each new connector adds its own to `SecretNames`.

## Operational consequences and rollback
- **Rotation:** change the source secret, then replace the hosts (on Kubernetes a rollout restart, not a container restart: mounted secrets refresh late and `subPath` mounts never do). Key rings keep their two-step active-key switch. A database password can't change in place without an outage, because each login has one password: rotate by switching between two logins (`SECRET_FILES_OPERATIONS.md`).
- **Startup failures** happen before logging starts: they show as a non-zero exit and a message on standard error (`kubectl logs --previous`). The runbook maps each message to its fix.
- **Rollback:** revert the change. Once a production host runs this, rolling back means putting secrets back into environment variables.

## Tests / evidence
`SecretFilesTests`, `SecretDeliveryReviewTests` (links, Kubernetes layout, subfolders, network paths, file modes, driver variables and keywords, missing password files, exact source types, Development refusals, rechecks), `WorkerSecretsTests`, the API and BFF refusal tests, `AccessBootstrapToolTests`, the SQL Server parity run, and both engines' parity runs in CI. The link, file-mode and case-duplicate tests run only where the machine allows them (Linux CI); on Windows without Developer Mode they are skipped. Not tested: a real container or Kubernetes mount (no Dockerfile or manifest yet).

## Open questions and approvals
- Security Architect exception to SECURITY_BASELINE §5 (vault-backed references) for Phase 0.
- Whether to add a secret server (OpenBao) or a cloud vault later. Either can write the same files, with no code change, as long as its credentials are static.
- Per-module audit keys (R-027).
- A container smoke test with the first Dockerfile, and secret names for connector credentials.
- Security Architect and DevOps approval, by named people.
