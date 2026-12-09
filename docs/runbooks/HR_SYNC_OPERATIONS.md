# HR sync operations (DL-111, DL-113)

Status: Draft, stage 10 slice 1 and DL-113 | Date: 2026-11-30 | Owner: IAM operations (named owner TBD) | Not rehearsed on either engine.

The HR sync worker (`IAM.Workers.Lifecycle`) reads joiners from the HR source, records each event in `lifecycle.HrEvent`, has Identity record the person (`identity.Person`, `PersonAttributeValue`, `PersonAttributeHistory`) and publishes `lifecycle.joiner.recorded`. In Phase 0 the only source is the **mock**, which reads a reviewed file of synthetic people. It is **not production-ready** (CLAUDE.md rule 10) and grants nothing.

## Settings
| Setting | Meaning |
|---|---|
| `IAM_DB_PROVIDER` | `SqlServer` or `PostgreSql` |
| `ConnectionStrings:lifecycle` | the `iam_app_lifecycle` login (bootstrapped like the other modules, granted `iam_audit_writer`) |
| `ConnectionStrings:identity` | the HR worker's own login `iam_app_identity_hr` (DL-113): read the published catalog, write people, their values and answers, add history rows; nothing else. Created by `infra/db/*/grant-identity-hr.sql` after the Identity migrations; re-run it after any Identity migration that changes the people tables |
| `Lifecycle:HrHash:ActiveKeyId`, `Lifecycle:HrHash:Keys:<id>` | the HR hash keys (DL-113): ids of lower-case letters, digits and `-` (up to 32), base64 values of 32 to 64 bytes, at most 10; the keys only from secret files outside Development (`Lifecycle__HrHash__Keys__<id>`, DL-124); `ActiveKeyId` is ordinary configuration |
| `Lifecycle:MockHr:Source` | the source code, lower-case letters, digits and `_`; catalog attributes must name it as their source system |
| `Lifecycle:MockHr:Path` | absolute path to the `.json` file; not a link; at most 1 MiB and 1,000 events |
| `Lifecycle:HrSync:IntervalSeconds` | 5 to 3,600, default 60 |
| `Lifecycle:HrSync:BatchSize` | 1 to 1,000, default 100: the most events one pass decides |
| `ConnectionStrings:policy`, `ConnectionStrings:catalog` | the Policy and Catalog module logins (DL-114), to classify joiner grants; read through their contracts only (R-045) |
| `Lifecycle:JoinerPlan:LeadTimeDays` | 0 to 30, default 3: birthright grants may be provisioned from the start date less this many days |
| `Lifecycle:Consumer:*` | the joiner plan consumer's prefetch, delivery limit and reconnect delay, as for other consumers |
| `Messaging:RabbitMq:*` | the broker, user `iam-lifecycle` (may only publish `lifecycle.joiner.*` to `iam.lifecycle`, and read `iam.lifecycle.joiner_plans`) |
| `Lifecycle:Outbox:*` | relay settings, as for the other outboxes |

The worker doesn't start if any of these is missing or out of range.

## The mock file
```json
{ "events": [
  { "eventId": "e-1", "kind": "Joiner", "employeeId": "00123", "startDate": "2026-12-01",
    "effectiveAtUtc": "2026-11-29T08:00:00Z", "attributes": { "company_code": "0100" } } ] }
```
- **Synthetic data only.** Whoever can write this file is the HR authority: keep it writable by the operator only.
- `eventId` must be unique within the source. The same id twice in one file refuses every copy (`DuplicateEventId`); resending an id with other content is refused (`ContentChanged`).
- A `null` attribute value means the source cleared the field: the stored value is removed and the removal kept in the history. Leaving the key out does the same.
- The path must be a local, absolute, normalised path to a `.json` file: network (UNC) and device paths are refused, and so is a link, or a folder above the file that is a link.
- Attribute keys are catalog keys. Each must be published, about a person (`Beneficiary`), name this source, and be Public or Internal.

## What an event's state means
| State | Code | Meaning and action |
|---|---|---|
| `Recorded` | none | The person is created or up to date. |
| `Superseded` | none | The person already holds a later event from this source. Nothing to do. |
| `Rejected` | `UnknownAttribute`, `NotPersonAttribute`, `NotFromSource` | Fix the file or publish the attribute (with a second person), then send a new event id. |
| `Rejected` | `SensitiveAttribute` | A Confidential or Restricted attribute: refused until encryption is decided (DL-030). Remove it from the feed. |
| `Rejected` | `InvalidValue`, `InvalidEmployeeId`, `InvalidDates`, `InvalidAttributes`, `TooManyAttributes`, `MalformedEvent`, `UnsupportedKind`, `DuplicateEventId` | The source sent something malformed. Correct it at the source and send a new event id. |
| `Rejected` | `ContentChanged` | The same event id came back with other content before Identity applied it: investigate the source before anything else. (If Identity had already applied the first content, the event is `Recorded` with that content and the change is never taken.) |
| `Rejected` | `Withdrawn` | The event was received, Identity never applied it, and the source stopped sending it. Nothing was recorded. |
| `Rejected` | `PersonAnonymised` | The event is for a person Identity anonymised. It is never taken and its employee id isn't kept. |
| `Received` (for now) | none | Another pass holds it, or the database failed; the next pass retries, and a later event for the same person waits. The log line counts failures by exception type. If the source stops sending it, the sweep decides it after two intervals. |

A file that can't be read at all (`MockHrMissing`, `MockHrLink`, `MockHrTooLarge`, `MockHrTooManyEvents`, `MockHrFormat`) is logged as a warning and nothing is recorded from it.

## Keys (DL-113)
The content hash is HMAC-SHA256 under an HR hash key, stored with the key id, so a reader of the event log, Identity's answers or the audit trail can't confirm a guess at what HR sent.
- **Rotate (two steps, DL-124(k)):** (1) add the new key file `Lifecycle__HrHash__Keys__<new id>` beside the old one and replace every Lifecycle worker; (2) only when every worker holds it, make it `ActiveKeyId` and replace them again. Never add and activate in one step: with more than one worker, a worker still without the new key can't check an event stored under it and holds that person's later events. New events use the new key; stored events are still checked with the key they were stored under. On Kubernetes "replace" means a rollout restart (`SECRET_FILES_OPERATIONS.md`).
- **Retire a key** only when no event stored under it is still `Received` and no anonymised employee's marker uses it. An event whose key is gone is never matched: the pass counts `HrHashKeyUnavailableException` and holds that person's later events. Restore the key to clear it.
- Rows from before DL-113 have no key id and are never matched (development and test databases only).

## Anonymised people (DL-113)
When Identity anonymises a person (runbook `PERSON_ANONYMISATION.md`), each pass first erases that person's employee id from the event log (every event with that source and employee id, refused ones included) and keeps only a keyed marker in `lifecycle.AnonymisedEmployee`; later events for them are refused (`PersonAnonymised`). If this step fails, the pass stops and nothing else is processed: fix the cause (the log says which exception type). The marker uses the active key; keep that key while anonymised employees may still be sent.

## Joiner plans (DL-114)
Each recorded joiner gets one plan (`lifecycle.JoinerPlan`, items in `JoinerPlanItem`), built from `lifecycle.joiner.recorded` through the inbox. Nothing is granted yet; provisioning (slice 10.4) acts only on `BIRTHRIGHT_AUTO` items from their provision date.

| Classification | Reason | Meaning and action |
|---|---|---|
| `BIRTHRIGHT_AUTO` | none | Eligible and every check passed. |
| `NOT_ELIGIBLE` | `ConditionNotMet` | The person doesn't meet the policy's condition. Nothing to do. |
| `BLOCKED` | `MissingOrStaleData` | A value the condition needs is missing, stale or stored under an older attribute version. The next HR event for the person refreshes it. |
| `BLOCKED` | `PolicyHeld` | The policy no longer compiles to what was approved (an attribute changed). Re-publish the policy. |
| `BLOCKED` | `EntitlementUnavailable`, `EntitlementChanged`, `EntitlementPrivileged`, `EntitlementHighRisk` | The entitlement changed since the policy was approved. Update and re-publish the policy, or request the access through approval. |
| `EXCEPTION_APPROVAL` | `SodConflict` | Two grants break an active SoD rule (named on the item). Exception approval isn't built yet: change a policy or the rule. |

A message that can't be processed (an unknown person, or another source's) goes to `iam.lifecycle.joiner_plans.dlq`.

**Provisioning (DL-115):** the provisioning worker takes `BIRTHRIGHT_AUTO` items from their provision date (looking back `Provisioning:Birthright:CatchUpDays`, default 30) and checks each again first. A birthright provisioning item blocked with `PlanChanged`, `PersonAnonymised`, `NoLongerAutomatic`, `PolicyChanged` or `AccountNameUnavailable` needs a person: fix the cause (refresh HR data, re-publish the policy, add the attribute the naming rule needs) and the next HR event makes a new plan. One blocked with `SodConflict` (DL-116) would break an active SoD rule with access the person already holds or is getting: resolve the conflict through the access owners; nothing is granted meanwhile. A joiner's new account is owned by their sign-in id once a second person has linked them (DL-116), otherwise by `person:<HR person id>`; accounts made before the link keep their owner. The provisioning worker needs `ConnectionStrings:identity`, `lifecycle` and `policy` as well as its own. A plan is never redone: a later HR event for the person gets its own.

## What is never logged or audited
Employee ids, names and attribute values. The log carries counts and codes; audit records carry ids, keys, codes and hashes.

## Not covered yet
Movers, leavers, rehires and manual events; a real HR source; linking people to sign-in identities (DL-059d); encryption of values (DL-030); reading people in the portal.
