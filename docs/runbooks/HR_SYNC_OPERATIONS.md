# HR sync operations (DL-111)

Status: Draft, stage 10 slice 1 | Date: 2026-11-29 | Owner: IAM operations (named owner TBD) | Not rehearsed on either engine.

The HR sync worker (`IAM.Workers.Lifecycle`) reads joiners from the HR source, records each event in `lifecycle.HrEvent`, has Identity record the person (`identity.Person`, `PersonAttributeValue`, `PersonAttributeHistory`) and publishes `lifecycle.joiner.recorded`. In Phase 0 the only source is the **mock**, which reads a reviewed file of synthetic people. It is **not production-ready** (CLAUDE.md rule 10) and grants nothing.

## Settings
| Setting | Meaning |
|---|---|
| `IAM_DB_PROVIDER` | `SqlServer` or `PostgreSql` |
| `ConnectionStrings:lifecycle` | the `iam_app_lifecycle` login (bootstrapped like the other modules, granted `iam_audit_writer`) |
| `ConnectionStrings:identity` | the `iam_app_identity` login |
| `Lifecycle:MockHr:Source` | the source code, lower-case letters, digits and `_`; catalog attributes must name it as their source system |
| `Lifecycle:MockHr:Path` | absolute path to the `.json` file; not a link; at most 1 MiB and 1,000 events |
| `Lifecycle:HrSync:IntervalSeconds` | 5 to 3,600, default 60 |
| `Lifecycle:HrSync:BatchSize` | 1 to 1,000, default 100: the most events one pass decides |
| `Messaging:RabbitMq:*` | the broker, user `iam-lifecycle` (may only publish `lifecycle.joiner.*` to `iam.lifecycle`) |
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
| `Received` (for now) | none | Another pass holds it, or the database failed; the next pass retries, and a later event for the same person waits. The log line counts failures by exception type. If the source stops sending it, the sweep decides it after two intervals. |

A file that can't be read at all (`MockHrMissing`, `MockHrLink`, `MockHrTooLarge`, `MockHrTooManyEvents`, `MockHrFormat`) is logged as a warning and nothing is recorded from it.

## What is never logged or audited
Employee ids, names and attribute values. The log carries counts and codes; audit records carry ids, keys, codes and hashes.

## Not covered yet
Movers, leavers, rehires and manual events; a real HR source; linking people to sign-in identities (DL-059d); encryption of values (DL-030); reading people in the portal.
