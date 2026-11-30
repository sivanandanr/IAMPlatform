# Birthright policy and SoD rule administration (DL-112)

Status: Draft, stage 10 slice 2 | Date: 2026-11-30 | Owner: IAM operations (named owner TBD) | Not rehearsed on either engine.

Birthright policies say which joiners get which default entitlements without a per-person approval (DEC-001, IAM-FR-001A). SoD rules say which two entitlements one person must never hold together (IAM-FR-018, minimal form). Both live in the Policy module. **In this slice nothing reads them to grant access**: the joiner impact plan (slice 10.3) and provisioning (slice 10.4) do that later.

## Who can do what
| Permission | Default role | Allows |
|---|---|---|
| `policy.birthright.read`, `policy.sod.read` | Auditor, Policy author, Policy checker | See policies, rules, versions and change requests |
| `policy.birthright.manage` | Policy author | Create a policy, edit its draft, propose publishing or retiring it, withdraw your own request |
| `policy.birthright.approve` | Policy checker | Approve or reject someone else's policy change |
| `policy.sod.manage` | Policy author | Propose creating or retiring a rule, withdraw your own request |
| `policy.sod.approve` | Policy checker | Approve or reject someone else's rule change |

Manage and approve are a conflicting pair: one person can't hold both. Nobody approves their own request, and nobody approves a version they wrote any part of.

## A birthright policy
```json
{ "name": "Standard joiner", "owner": { "kind": "Workgroup", "id": "iam_ops" }, "lifecycleEvent": "Joiner",
  "effectiveFromUtc": null, "effectiveToUtc": null,
  "condition": { "schemaVersion": 1, "root": { "type": "condition", "subject": "Beneficiary",
    "attributeId": "<published attribute id>", "operator": "Equals", "values": ["0100"] } },
  "grants": [ { "entitlementId": "<id>", "entitlementVersion": 3, "entitlementContentHash": "<hash>" } ] }
```
- `POST /api/policy/birthright-policies` with `{ "key": "standard_joiner", "document": { ... } }` creates the policy with draft version 1.
- `PUT /api/policy/birthright-policies/{id}/draft` with `{ "expectedConcurrencyVersion": n, "document": { ... } }` replaces the draft, or starts the next version.
- `POST .../{id}/change-requests` with a reason proposes publishing the draft; `POST .../{id}/retirement-requests` proposes retiring the active version.
- Before approving, preview the draft: `GET /api/policy/birthright-policies/{id}/draft/preview` evaluates it against up to 5,000 recorded people and returns counts by classification and reason only (DL-114).
- A second person reviews `GET /api/policy/birthright-change-requests/{id}` and sends `approve` with the content hash they reviewed, or `reject` with a reason.

**What is refused** (on save, on proposal and again on approval):

| Code | Meaning and action |
|---|---|
| `EntitlementPrivileged`, `EntitlementHighRisk` | A privileged entitlement, or one rated High or Critical risk, is never birthright. Request it through approval instead. |
| `EntitlementChanged` | The entitlement's active version isn't the one the draft names. Read the entitlement again and update the grant's version and hash. |
| `EntitlementUnavailable` | The entitlement doesn't exist, has no active version, or its application isn't active. |
| `GrantsConflict` | Two grants break an active SoD rule. Remove one. |
| `UnknownAttribute`, `NotPersonAttribute` | The condition names an attribute that isn't published, or isn't about the person. |
| `AttributesChanged` | An attribute the condition uses changed since the draft was saved. Save the draft again (that recompiles it) and propose again. |
| `UnknownOwner` | The owner workgroup doesn't exist. |
| `KeyTaken`, `AlreadyPending`, `DraftChanged`, `NotActive` | As named; reload and try again. |
| (validation, 400) | The document isn't valid: unknown or missing fields, a wildcard ("any value") condition, more than 50 grants, the same entitlement twice. |

## An SoD rule
- `POST /api/policy/sod-rules` with `{ "key", "name", "firstEntitlementId", "secondEntitlementId", "reason" }` proposes a rule; it doesn't exist until approved.
- `POST /api/policy/sod-rules/{id}/retirement-requests` proposes retiring it.
- A second person approves or rejects at `/api/policy/sod-change-requests/{id}`. The approval response lists the active birthright policies that grant both entitlements: **the rule wins**, and slice 10.3 will block those grants. Change those policies.
- Refused: `PairTaken` (an active rule already covers the pair, in either order), `KeyTaken`, `EntitlementUnavailable`, `AlreadyPending`.

## What the database refuses
Published versions, rules and decided requests never change and are never deleted; a version is published or retired, and a rule written or retired, only by an approved request that names it (SQL Server errors 51701 to 51716; PostgreSQL triggers naming DL-112, `ENABLE ALWAYS`, with no-truncate triggers). The table owner can still disable a trigger; only the database audit, not built, would show it.

## Audit
Every change, approval, rejection, withdrawal and refusal is audited with the policy key, version, content and compiled hashes, and the full stored document (policy content, not personal data). SoD approvals list the affected policy keys.

## Not covered yet
Evaluating a person against a policy (slice 10.3); attribute freshness and identity status checks (slice 10.3); SoD across roles, pending requests and existing access, exceptions and compensating controls; policy simulation before publication (IAM-FR-001G); movers and leavers; a portal screen.
