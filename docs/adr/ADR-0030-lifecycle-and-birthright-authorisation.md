# ADR-0030: Lifecycle events and birthright authorisation
Status: Proposed (decisions taken by the owner as DL-111, 2026-11-29, and DL-112, 2026-11-30) — part 1 (HR source boundary and person record) implemented in stage 10 slice 1; part 2 (birthright policies and SoD rules) in slice 2; part 3 (joiner impact plan, DL-114) in slice 3; part 4 (birthright into provisioning, DL-115) in slice 4; human sign-off pending | Date: 2026-11-30 | Decision owners: IAM Domain lead, Security Architect, Lead Solution Architect (named approvers TBD)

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
- Audit records hold ids, keys, codes and hashes, never an employee id or a value.
- **Amended by DL-113 (2026-11-30)**: the content hash is HMAC-SHA256 under an HR hash key held only in the worker's secret configuration, stored with its key id and always checked with that key (M1); the worker uses its own narrow Identity login, `iam_app_identity_hr` (M4); `IPersonDirectory` marks each value current only under the attribute's current published version (M5); and a person can be anonymised through a second person's approval, which replaces the employee id, removes values, blanks history and, on the HR worker's next pass, erases the employee id from the HR event log, keeping a keyed marker so later events are refused (M5).

**Part 2 (built, stage 10 slice 2, DL-112): birthright policies and SoD rules.**
- A birthright policy (`policy.BirthrightPolicy`) has a stable key and numbered versions, at most one draft and one active. A version holds the spec's minimum fields that apply to joiners: name, owner (a person or an existing workgroup), lifecycle event (`Joiner`), effective period, an eligibility condition and 1 to 50 grants. The condition is the rules engine's typed tree (ADR-0004), compiled against published attributes about the person only, with no wildcard, so a policy always says who is eligible; it is never executed. Each grant pins an entitlement to the active catalog version and content hash the author saw.
- Privileged entitlements and those rated High or Critical risk can never be birthright (IAM-FR-001E, FR-BR-103); nor can an entitlement whose version changed or that isn't available, and no two grants may break an active SoD rule. These are checked on save, proposal and approval.
- A second person publishes a version and retires the active one (rule 4, DEC-003): the request names the exact version and hashes, the checker sends the hash they reviewed, and neither the maker nor anyone who wrote the version can approve. Published versions never change.
- SoD rules (`policy.SodRule`) are pairs of entitlements one person must not hold together, stored in a fixed order. A rule exists only once a second person approves the request carrying it, never changes, and is retired by another approved request. A new rule that conflicts with an active policy is allowed and its approval names the affected policies: the rule wins and part 3 blocks those grants.
- Slice 10.3 reads them through `IBirthrightPolicies` (active, effective policies with ids and hashes; a policy whose condition no longer compiles to its approved hash is returned held, with no grants) and `ISodRules` (conflicts within a set of entitlements).
- SoD is minimal (R-043): no roles, pending requests, existing access, exceptions or compensating controls yet; there is no simulation before publication yet (IAM-FR-001G, part 3).

**Part 3 (built, stage 10 slice 3, DL-114): the joiner impact plan.**
- The HR worker consumes its own `lifecycle.joiner.recorded` through a Lifecycle inbox and builds one plan per joiner event: the Policy module classifies every grant of every active, effective Joiner policy (`IBirthrightEvaluator`) from the person's current values only.
- A policy that no longer compiles to its approved hash is held as a whole; missing or stale data holds; no match is not eligible; an entitlement unavailable, changed, privileged or high risk is blocked; grants that together break an active SoD rule need an exception; only the rest is `BIRTHRIGHT_AUTO`, provisionable from the start date less a lead time.
- Every item keeps its evidence (policy and entitlement versions and hashes, SoD rule, the rules engine's evidence without values). Nothing is granted and no workflow starts.
- A draft policy can be previewed against recorded people before approval; only counts come back.
- The HR worker holds the Policy and Catalog module logins to do this (R-045).

**Part 4 (built, stage 10 slice 4, DL-115): birthright into provisioning.**
- A provisioning item is authorised by an approval or by a birthright plan item; the basis never changes, and a birthright item is its plan item (taken once, no approval count, no request item or workflow).
- The provisioning worker takes due BIRTHRIGHT_AUTO items and checks them, when taken and again before every run, against the plan, the person (not anonymised) and the Policy module's classification now (same policy version, still automatic), then the catalog, account and connector rules as for approvals; anything else blocks or stops the item.
- The account is the person's live Primary account in the application, or a new one named by the naming rule from current HR data and owned by `person:<HR person id>` until DL-059d. The same connector, ledger, verification and undo as approved items.
- A `BirthrightBasis` row keeps the evidence (plan, HR event, person, policy and entitlement versions and hashes, re-check evidence without values).

**Part 5 (built, stage 10 slice 5, DL-116): the pilot end to end.**
- A person recorded from HR is linked to one sign-in id by two people, neither of them the person; a link never changes. Requests for a linked sign-in id read the person's current HR values; anything else still has none.
- A linked joiner's new birthright account is owned by their sign-in id, so their requested access finds it; an unlinked one stays `person:<id>`.
- A request is refused, and an approved item blocked before provisioning, when it would break an active SoD rule with what the person holds, has planned by birthright or is waiting for. A birthright item is checked the same way when it is taken and before each run, so access granted before the link, or a rule published later, stops it.
- A link made in error is ended by two people, neither of them the person (DL-118): from then on it links nothing, waiting birthright and approved items that relied on it are blocked for a person, and either side may be linked anew. Access already granted is reviewed by a person, not removed automatically.
- An account the sign-in id got while a since-ended link was in force gets nothing more, and the HR person gets no new Primary account, until two account admins, neither the account's owner, clear it for the sign-in id's real owner (DL-119); the database keeps reviews to that shape and never changes a decided one. An account is judged from when its provisioning item was received until it was recorded, so a link ended mid-run is caught; the rule against a second Primary holds for requests and approved items as well as birthright; too many accounts or links to judge counts as waiting (DL-119 h).
- `person:` and `system:` are the platform's own principals: no person link, account link, request or token subject may name them as a sign-in id. Only provisioning makes accounts owned by `person:<id>`.
- Auditors read the trace of a person or a correlation id: events in order with ids, versions, hashes and codes only. The API starts its own trace for every request and ignores the caller's `traceparent`, so nobody chooses the correlation id a trace follows. Every trace read is itself audited (DL-117), and a read whose record can't be written is refused; reads are rate-limited per person; fields that name a person, and account-name hashes, are never shown; a person's trace follows up to 50 correlation ids, ranked by their latest audit event among the newest each module gives, and says when the list was cut. The API reads Lifecycle with a read-only login.

Each part amends this ADR before it is built.

## Security and privacy impact
- The mock file is the HR authority: whoever can write it can create people. It must hold synthetic data only and be writable only by the operator (R-042). A real source needs its own threat model.
- Internal attribute values are stored in plain columns until DL-030 decides encryption; Confidential and Restricted values are refused.
- Until part 5, people weren't linked to sign-in identities (DL-059d), so request items, approval-matrix conditions and naming rules saw no person attributes. Since part 5 a link made by two people gives a sign-in id its person's current HR values; an unlinked or stale one still fails closed. A wrong link would route and name by another person's data: hence two people, neither of them the person, and no change once made.
- The worker acts as `system:hr-sync`, every permission check says no, and it holds only the `lifecycle` login, its own narrow Identity login (DL-113) and the `iam-lifecycle` broker user, which may only publish `lifecycle.joiner.*`. Anonymisation has no legal-hold record yet (DL-023): the approver confirms by hand (R-044).
- Nothing is granted in part 1 or part 2: published policies are read by nothing that grants until parts 3 and 4.
- Birthright and SoD administration need six new permissions (read, manage and approve for each); manage and approve are conflicting pairs. Every change and refusal is audited with the full stored document.

## SQL Server vs PostgreSQL impact
Separate reviewed migrations per engine (ADR-0003): Identity `People`, Lifecycle `HrEvents`, Policy `BirthrightAndSod`. Part 2's guards: published versions, rules and decided requests never change or are deleted, publication, retirement and rule creation need an approved request naming them, one draft and one active version per policy, one active rule per pair, the pair's order checked on the ids' lower-case text on both engines. Hand-written checks and triggers on both: shape checks on keys and codes, a person key that never changes and only moves to a later event, an append-only history, an event decided once and never deleted, and the module outbox guard (DL-076). PostgreSQL triggers are `ENABLE ALWAYS` with no-truncate triggers; SQL Server has no TRUNCATE trigger (as R-040 records for the ledger).

## Hybrid deployment impact
The HR sync worker runs inside the IAM deployment. A real HR source will be reached through the private connector pattern (ADR-0007) with allowlisted destinations and timeouts; the mock reads a local file only.

## Operational consequences and rollback
Migrations are forward-only (DL-020). If the HR sync worker isn't deployed or configured, nothing runs and nothing else changes. Runbook: `docs/runbooks/HR_SYNC_OPERATIONS.md`.

## Tests / evidence
Part 4: `BirthrightItemTests` and `BirthrightProvisioningParityTests` (taken once, provisioned through the mock connector into the HR person's new account, every block reason, stopped before a run, basis and evidence guards). Part 3: `JoinerPlanTests` and `JoinerPlanParityTests` (each classification and reason, processed once, provision dates, no values, anonymised and unknown people, the preview, guards). Part 2: `BirthrightAndSodTests` (strict documents, condition rules, publication, retirement, pairs, damaged records) and `BirthrightAndSodParityTests` (refusals, second-person publication, read back and held, retirement, SoD conflicts and affected policies, forged publications and changes by SQL); runbook `docs/runbooks/BIRTHRIGHT_POLICY_ADMINISTRATION.md`. Part 1: `LifecycleRulesTests` (file format and limits, event state rules, ordering, attribute checks, content hash, nothing printed, worker start-up checks) and `LifecycleParityTests` (a joiner recorded under one correlation id with no value in audit or outbox, later and older events, every refusal code, an event left received and content changed under its id, the database guards). SQL Server locally; PostgreSQL in CI (owner decision 2026-11-28).

## Open questions and approvals
- DL-025: the spec owner to issue one corrected DEC-001 register.
- DL-030: encryption of sensitive attribute values.
- DL-059d: linking people to sign-in identities.
- Which attributes a birthright policy needs and how fresh (slice 3).
- Security Architect and IAM Domain lead approval of this ADR; agent reviews are not approvals.
