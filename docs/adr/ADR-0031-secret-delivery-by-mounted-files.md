# ADR-0031: Secret delivery by mounted secret files
Status: Proposed (DL-124, built in tests; pending Security Architect and DevOps approval) | Date: 2026-12-09 | Decision owners: Security Architect, DevOps lead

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
1. **Mounted secret files** (chosen): the platform mounts one read-only file per secret into each host; the host reads them at startup. Docker/compose secrets, Kubernetes secrets, or a vault agent or CSI driver (OpenBao, HashiCorp Vault, Azure Key Vault, AWS) can all produce the same files.
2. **OpenBao server**: real leases, access audit and rotation, but a new server to run, unseal and back up, plus a client package.
3. **HashiCorp Vault**: as 2, under the Business Source Licence; needs procurement/legal.
4. **Environment variables, validated only**: nothing new, but secrets stay readable in each host's environment.

## Decision and rationale
Option 1 (owner answers, 2026-12-08):
- **Read from mounted files.**
- **Refuse outside Development.** A host started outside Development stops if any secret arrives any other way.
- **Restart to rotate.**
- **Only the password is secret.** Server, database and login stay in ordinary configuration.

**How it works**
- `Secrets:Directory` names the directory. Unset outside Development, it is `/run/secrets` when that exists.
- File names are the setting with `__` for `:`, for example `DatabasePasswords__audit` or `Audit__Integrity__Keys__k1`.
- Only the secret names in `SecretNames` are loaded. Any other file stops the host, so a planted file can never override an ordinary setting such as a telemetry endpoint or a connector address.
- Files must be 1 to 8 KB, at most 100 of them, one line of UTF-8 text.
- A host reads its files once at startup, after every other configuration source and before anything reads a setting.

**Where a secret may come from**
- A secret counts as coming from the last configuration source that has it.
- Accepted: the secret files, and values set in code (tests; a deployment can't add those).
- Refused outside Development: environment variables, the command line, configuration files including user secrets, and any other source.
- A connection string from ordinary configuration that carries a password is refused too.
- A login's password (`DatabasePasswords:<schema>`) is set into its connection string by the driver's own builder (`SqlConnectionStringBuilder`, `NpgsqlConnectionStringBuilder`), never by joining text.

**Package:** none. A small first-party configuration source replaces Microsoft's KeyPerFile provider, which had been approved, so the allowlist and the bounds are checked before any value is read.

## Security and privacy impact
- **Gains**
  - Secrets no longer travel in environment variables, which process listings, crash dumps and child processes can expose.
  - Every refusal names the setting and the kind of source, never the value.
- **Limits (residuals)**
  - There is no secret server, so no leases and no record of who read a secret.
  - Scoping secrets to one host depends on the deployment mounting only that host's files (R-047).
  - The audit key is still shared by the hosts that hold it (R-027).
  - Values set in code are accepted, which is a seam for tests only.
  - A secret in Development may still come from anywhere (user secrets).

**Access bootstrap tool (DL-124(j))**
- The one-time operator tool reads its bootstrap password (`DatabasePasswords__bootstrap`) and the audit key from secret files the same way, with the same refusals. With no host around it, `DOTNET_ENVIRONMENT` unset means Production.
- The operator writes the files into a private folder for the run and deletes it afterwards (runbook `ACCESS_CONTROL_BOOTSTRAP.md`).

## SQL Server vs PostgreSQL impact
- Password joining uses each driver's builder.
- There are tests for both.
- There are no schema changes.

## Hybrid deployment impact
Connector workers on premises receive their secrets the same way. Their secret directory must be local to the host, never a network share.

## Operational consequences and rollback
- **Rotation:** change the file, then restart the host. Key rings keep their two-step active-key switch; the runbooks are updated.
- **Rollback:** revert the change. Once a production host runs this, rolling back means putting secrets back into environment variables.

## Tests / evidence
`SecretFilesTests`, `WorkerSecretsTests`, the API and BFF refusal tests, the SQL Server parity run (the API parity host now takes its database passwords from secret files), and the PostgreSQL run in CI.

## Open questions and approvals
- Whether to add a secret server (OpenBao) or a cloud vault later. Either can write the same files, with no code change.
- Per-module audit keys (R-027).
- Security Architect and DevOps approval.
