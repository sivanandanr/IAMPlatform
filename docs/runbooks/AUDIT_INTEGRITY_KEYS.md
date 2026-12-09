# Audit integrity keys (P0-013b, DL-121)

Status: Phase 0. Outside Development the keys are read only from the host's secret files (DL-124, ADR-0031): one file per key, `Audit__Integrity__Keys__<id>`, in `Secrets:Directory`; from anywhere else the host does not start. `Audit:Integrity:ActiveKeyId` is ordinary configuration. In Development they may come from user secrets.

## What the keys do
Every audit row carries `MacKeyId` and `RowMac`, an HMAC-SHA256 of the row's hash under an audit key. The checks that decide read the audit trail. A row counts as evidence only if both of these hold:
- its stored hash matches its columns;
- its proof matches that hash under a key the host holds.

These checks are:
- the person-link check (DL-120);
- the workflow approval check that provisioning runs before planning (DL-093);
- the provisioning undo check.

A row without a valid proof is left out and logged (event id 4121, with the row id, `Seq` and action code only). Examples:
- a row written by SQL with a module login;
- a row changed since it was written;
- a row from before this change;
- a row signed with a key that has since been removed.

Auditor traces (`/api/audit/trace`) still show such rows, marked as not intact.

The keys protect against anyone who has a database login but not the keys: module logins, the migrator, a DBA. They do **not** protect against a compromised host that holds a key. Such a host can sign anything.

## Settings
Every host that writes or reads audit rows needs the same keys. It does not start without them:
- the API;
- `IAM.Workers.Lifecycle`;
- `IAM.Workers.Provisioning`;
- `IAM.Workers.Workflow`;
- the access bootstrap tool.

| Setting | Value |
|---|---|
| `Audit:Integrity:ActiveKeyId` | the id of the key that signs new rows |
| `Audit:Integrity:Keys:<id>` | base64 of 32 to 64 random bytes; 1 to 10 keys |

Key ids use lower-case letters, digits and `-`, up to 32 characters. Never put a key in `appsettings*.json`, `.env`, git or a log. A key value is never echoed in an error.

Locally, generate one key and set it, with the same value, for each host (user secrets):

```powershell
$key = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
foreach ($p in "backend/src/Host/IAM.Api", "backend/src/Workers/IAM.Workers.Lifecycle", "backend/src/Workers/IAM.Workers.Provisioning", "backend/src/Workers/IAM.Workers.Workflow") { dotnet user-secrets set "Audit:Integrity:Keys:local-1" $key --project $p; dotnet user-secrets set "Audit:Integrity:ActiveKeyId" "local-1" --project $p }
```

The access bootstrap tool reads the key from its secret files like the hosts (DL-124(j)): write `Audit__Integrity__Keys__<id>` into its private secret folder and set `Audit__Integrity__ActiveKeyId`, as in `ACCESS_CONTROL_BOOTSTRAP.md` step 2. Outside Development a key in an environment variable stops it.

## Rotation
1. Add the new key file `Audit__Integrity__Keys__<new id>` to every host's secret set, keeping the old one, and replace every host (on Kubernetes a rollout restart, not a container restart: `SECRET_FILES_OPERATIONS.md`).
2. Only when every host holds the new key, change `ActiveKeyId` to it on every host, and replace them again.
3. Keep the old key for as long as rows it signed must still count as evidence. In Phase 0 that means for as long as the approvals, links and undo records they back are in use.

When a key is removed, every row it signed stops being evidence. Links and approvals backed by those rows are then refused: the system fails closed, nothing is granted. Do not remove a key until retention and the evidence it backs allow it. Retention is OPEN-002 (DL-023).

## Rows written before DL-121
The audit table is append-only, so old rows are never signed afterwards. By owner decision (2026-12-06), they are no evidence. Links and approvals made in a database before this change must be made again:
- a link reads `AuditMissing`;
- an approval reads `AuditMissing` and is blocked by provisioning.
- since DL-122(h), an approved account review clears nothing, so the account it was about waits for a new review;
- since DL-122(h), an anonymisation request waiting for approval is refused (`ProposalUnproven`): withdraw it and propose it again.

Phase 0 has no production data.

## Not covered
- **Deleted rows:** a DBA or the schema owner can still delete a row; on SQL Server the owner can also truncate. That makes a link or approval fail closed. Only the keyed hash chain and SIEM/WORM export (spec §12.6) would show what was removed (R-026).
- **Too many rows on one target:** more forged rows on one target than a check reads still makes that check fail closed (an availability risk only).
- **Other module hashes:** the access-control, catalog and workgroup version hashes are still unkeyed (R-033 to R-035).
