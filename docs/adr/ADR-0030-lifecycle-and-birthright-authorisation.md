# ADR-0030: Lifecycle events and birthright authorisation
Status: Proposed (decisions taken by the owner as DL-111, 2026-11-29) — part 1 (HR source boundary and person record) implemented in stage 10 slice 1; parts 2 to 4 not built; human sign-off pending | Date: 2026-11-29 | Decision owners: IAM Domain lead, Security Architect, Lead Solution Architect (named approvers TBD)

Source: Spec v3.2 §1.2 (identity attributes and history), §1.3 (employee events), §1.4 (HR event policy), IAM-FR-001 and IAM-FR-001A to G (birthright and mover policy), IAM-FR-006 (authoritative attribute mapping), IAM-FR-007 (identity correlation), IAM-FR-008 (extended JML events), FR-BR-101 to 105, DEC-001 (sections H, J, K, L.6); Blueprint §14 P0-018; CLAUDE.md rules 1, 3, 9, 10 and 11; DL-025, DL-030, DL-059d, DL-084a, DL-111.

## Context and requirements
The P0-018 pilot starts with an HR event: a joiner gets default access from an approved birthright policy without per-person approval, and any other access goes through the approval workflow. Stage 8 built the path from an approved request to provisioning; DL-084a left the HR-driven start to a Lifecycle stage. Before stage 10 nothing recorded a person: `IPersonAttributeSource` returned nothing on purpose (DL-090g), so every rule that needed a person's attributes failed closed.

The spec contradicts itself on DEC-001 (DL-025): its Appendix A register says birthright grants keep human approval, while sections H, J, K and L.6 say approved birthright policies grant default access without per-person approval and supersede the older text. The owner decided (DL-111a) to follow H/J/K/L.6; the spec owner still corrects the register.

## Options considered
1. **HR delivery:** an HR sync worker that pulls from a source adapter (chosen); an inbound signed webhook; both.
2. **Matching a person:** by source and employee id only (chosen); employee id then unique work email, with a resolution queue.
3. **An attribute the catalog doesn't allow:** refuse the whole event (chosen); keep the valid ones and flag the rest.
4. **Confidential and Restricted values:** refuse them until DL-030 decides encryption (chosen); store all in plain columns; decide DL-030 first.

## Decision and rationale
**Part 1 (built, stage 10 slice 1): the HR source boundary and the person record.**
- A separate HR sync worker (`IAM.Workers.Lifecycle`, ADR-0001) reads an HR source through `IHrSource`. Phase 0 has only `MockHrSource`, which reads a reviewed file of synthetic people with fixed limits (1 MiB, 1,000 events, depth 4; network, device and non-normalised paths and a linked file or folder above it are refused; it never opens a socket). It is **not production-ready** (rule 10). A real SuccessFactors adapter implements the same interface later.
- Lifecycle keeps the HR event log (`lifecycle.HrEvent`): source and event id unique together, the kind, the employee id when valid, when it took effect, a SHA-256 of exactly what the source sent, and how it ended (`Recorded`, `Rejected` with a code, or `Superseded`). An event is decided once; the same event id with other content is refused (`ContentChanged`), unless Identity already applied the first content, which is then what is recorded. Received events the source stops sending are swept after two intervals, from Identity's answer or as `Withdrawn`. Attribute values are not kept in Lifecycle.
- Identity records the person, only through its contract `IPersonRegistry`: Lifecycle never writes Identity's tables. A person is keyed by (source, employee id), exact strings, never matched by name or email (IAM-FR-007). Every attribute must be a published catalog attribute about a person, sourced from this HR system, Public or Internal, with a value the catalog's type and normalisation accept; anything else refuses the whole event and nothing changes. The event's attributes are the person's whole set, and a null value clears a field; a change or removal is kept in an append-only history. The latest event by effective time (then event id) wins; an older one is `Superseded`. Identity keeps every answer it gave with the content hash (`identity.PersonEvent`), so the same event is always answered the same way, whatever happens between its save and Lifecycle's decision.
- A recorded joiner writes `lifecycle.joiner.recorded` to the Lifecycle outbox in the same transaction as the decision and its audit record, under the event's correlation id. The message carries ids only; a consumer reads the person from `IPersonDirectory`.
- Audit records hold ids, keys, codes and hashes, never an employee id or a value. The content hash is unkeyed for now: a reader of the event log or audit can confirm a guess at what was sent. A keyed hash comes before slice 10.3 (DL-111 re-review, M1).

**Parts 2 to 4 (planned, not built):** birthright policies and SoD rules as versioned, maker-checker data (stage 10 slice 2); the joiner impact plan that classifies each grant as `BIRTHRIGHT_AUTO`, `REQUEST_APPROVAL`, `EXCEPTION_APPROVAL` or `BLOCKED` after the preventive checks (slice 3); a second authorisation basis for provisioning, a birthright decision checked against the audit trail and the published policy version as approvals are today (slice 4). Each part amends this ADR before it is built.

## Security and privacy impact
- The mock file is the HR authority: whoever can write it can create people. It must hold synthetic data only and be writable only by the operator (R-042). A real source needs its own threat model.
- Internal attribute values are stored in plain columns until DL-030 decides encryption; Confidential and Restricted values are refused.
- People aren't linked to sign-in identities yet (DL-059d), so request items, approval-matrix conditions and naming rules still see no person attributes: `IPersonAttributeSource` is unchanged and fails closed.
- The worker acts as `system:hr-sync`, every permission check says no, and it holds only the `lifecycle` and `identity` logins and the `iam-lifecycle` broker user, which may only publish `lifecycle.joiner.*`.
- Nothing is granted in part 1.

## SQL Server vs PostgreSQL impact
Separate reviewed migrations per engine (ADR-0003): Identity `People`, Lifecycle `HrEvents`. Hand-written checks and triggers on both: shape checks on keys and codes, a person key that never changes and only moves to a later event, an append-only history, an event decided once and never deleted, and the module outbox guard (DL-076). PostgreSQL triggers are `ENABLE ALWAYS` with no-truncate triggers; SQL Server has no TRUNCATE trigger (as R-040 records for the ledger).

## Hybrid deployment impact
The HR sync worker runs inside the IAM deployment. A real HR source will be reached through the private connector pattern (ADR-0007) with allowlisted destinations and timeouts; the mock reads a local file only.

## Operational consequences and rollback
Migrations are forward-only (DL-020). If the HR sync worker isn't deployed or configured, nothing runs and nothing else changes. Runbook: `docs/runbooks/HR_SYNC_OPERATIONS.md`.

## Tests / evidence
`LifecycleRulesTests` (file format and limits, event state rules, ordering, attribute checks, content hash, nothing printed, worker start-up checks) and `LifecycleParityTests` (a joiner recorded under one correlation id with no value in audit or outbox, later and older events, every refusal code, an event left received and content changed under its id, the database guards). SQL Server locally; PostgreSQL in CI (owner decision 2026-11-28).

## Open questions and approvals
- DL-025: the spec owner to issue one corrected DEC-001 register.
- DL-030: encryption of sensitive attribute values.
- DL-059d: linking people to sign-in identities.
- Which attributes a birthright policy needs and how fresh (slice 3).
- Security Architect and IAM Domain lead approval of this ADR; agent reviews are not approvals.
