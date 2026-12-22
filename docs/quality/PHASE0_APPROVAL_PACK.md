# Phase 0 approval pack

Status: Draft for human sign-off | Date: 2026-12-07 (DL-117 to DL-122 and the backlog status added; stage 10 added 2026-12-02; first written 2026-11-29) | Prepared by: Claude Code (author, not an approver) | Source: `docs/quality/REVIEW_POLICY.md`, `docs/adr/README.md`, `docs/architecture/DECISION_LOG.md`, `docs/architecture/RISK_REGISTER.md`, `docs/requirements/TRACEABILITY_TEMPLATE.md`

This pack lists what is waiting for a named person's approval before the Phase 0 exit review (Blueprint P0-020). Agent reviews (the security-architect and code-reviewer agents) are inputs, never approvals (REVIEW_POLICY §1 and §5). Nothing here is approved until a named person records their name, date and decision in the table at the end and in the ADR or decision itself.

## 1. Prerequisites: owner actions on GitHub (checked 2026-11-29; re-checked 2026-12-02 and 2026-12-07)

Approvals mean little while these are open: a merge needs no review today. On 2026-12-02, PR #66 (the P0-018 pilot) was merged before its independent review had finished, which O-2 would have prevented. Re-checked on 2026-12-02: `main` is still not protected (GitHub API: "Branch not protected") and the repository is still public; O-3 and O-5 were checked in the working copy. Re-checked on 2026-12-07: nothing has changed; PRs #69 to #81 (DL-117 to DL-122) were each merged with **no human review**, after all nine CI checks passed.

| # | Action | Current state (checked) | Reference |
|---|---|---|---|
| O-1 | Name a person for each approver role: Lead Solution Architect, Security Architect, Database Architect / DBA lead, workflow/domain reviewer, Frontend Architect, QA lead, DevOps lead, operations, BA | Every role says "named approvers TBD" | REVIEW_POLICY §7, ADR README |
| O-2 | Protect `main`: pull request required, at least one approving review by someone other than the author (two on security paths), stale approvals dismissed, the CI checks required, no force push or deletion | `main` is **not protected** (GitHub API: "Branch not protected", 2026-12-07); PR 59 and PRs #69 to #81 merged with **0 reviews** | REVIEW_POLICY §4, R-005 |
| O-3 | Add CODEOWNERS for `docs/adr/`, `docs/security/`, `.claude/`, `CLAUDE.md`, migrations, `infra/db/` grant scripts, authorization code and the shared UI library | No CODEOWNERS file (checked 2026-12-07) | REVIEW_POLICY §4 |
| O-4 | Decide repository visibility | Repository is **public** (checked 2026-12-07); requirements, threat models and security findings (this pack, the risk register) are readable by anyone | DL-024, R-004 |
| O-5 | Remove the executables from `docs/requirements/` (`Claude Setup.exe`, .NET installers and zip) from the working copy | Present, untracked (checked 2026-12-07) | R-008 |
| O-6 | Name a person for the portal owner role (decided as "the CISO") | No name | DL-049 |

## 2. What each approver is asked to sign

### 2.1 Security Architect

| Item | What to check | Evidence |
|---|---|---|
| Provisioning trust chain, DL-096 to DL-110 (stage 9 slices 1 to 15) | Replay trust, ledger signing and the sent mark, undo trust, damage handling; residual risks in R-040 accepted or sent back | DL-096 to DL-110; R-039, R-040; runbook `PROVISIONING_LEDGER_OPERATIONS.md`; PRs up to [#59](https://github.com/sivanandanr/IAMPlatform/pull/59) (all CI checks passed on both engines) |
| ADR-0007 amendment (DL-110), Proposed | Keys held only by the worker; two-phase rotation; Key Vault loading is not built | ADR-0007 "Amendment, Proposed" |
| Request to provisioning, DL-084 and DL-093 to DL-094 | Approval check against the audit store before anything is provisioned | DL-084, DL-093, DL-094; R-037 |
| Outbox and inbox (P0-010) | Pending Security Architect sign-off | ADR-0006, DL-076 to DL-079, R-038 |
| Permissions (P0-013 slices 1 to 5) | Default deny, endpoint permissions, bootstrap | DL-059 onward, R-033; runbooks `ACCESS_CONTROL_BOOTSTRAP.md`, `ACCESS_CONTROL_INTEGRITY.md` |
| Security reviews recorded as pending on owner-accepted ADRs | ADR-0012 (BFF), ADR-0018 (audit store), ADR-0023 (local IdP); ADR-0008 (zero trust and break-glass) is still Proposed | Each ADR's status line |
| Stage 10: HR joiners, birthright and the P0-018 pilot, DL-111 to DL-116 | The mock HR source is the HR authority (R-042); keyed HR hashes, the HR worker's narrow Identity login (M4), stale values and anonymisation (DL-113); birthright policies and minimal SoD (DL-112, R-043); birthright grants provisioned without per-person approval only after eligibility, policy and SoD checks, now including access already held (DL-115, DL-116h, CLAUDE.md rule 1); people linked to sign-in ids by two people (DL-116a); reserved principals `person:` and `system:` (DL-116h, i); the audit trace API (DL-116e) | DL-111 to DL-116 (items a to k); ADR-0030 parts 1 to 5; runbooks `HR_SYNC_OPERATIONS.md`, `PILOT_END_TO_END.md`; R-042 to R-046 |
| ADR-0030, Proposed | Lifecycle events and birthright authorisation, parts 1 to 5 | ADR-0030 |
| Stage 10 slices 6 to 10, DL-117 to DL-122 | Audit trace reads audited and rate-limited (DL-117); a wrong person link ended by two people, and access granted under it reviewed (DL-118, DL-119); links trusted only when they agree with their audit records, with evidence for the checker (DL-120); a keyed proof on every audit row, so a database login without the key adds no evidence (DL-121, P0-013b); no self-approval across sign-in ids, one HR person acting once per approval, account reviews and anonymisation backed by proven audit (DL-122) | DL-117 to DL-122 (with each review round, h to j); R-027, R-046; runbooks `AUDIT_INTEGRITY_KEYS.md`, `PERSON_ANONYMISATION.md`, `PILOT_END_TO_END.md`; PRs #69 to #81 (all CI checks passed on both engines) |
| ADR-0018 amendment (DL-121) | Audit keys held by each host (API, Lifecycle, Provisioning and Workflow workers, the access bootstrap tool); one key shared by all of them; rows from before the proof are no evidence; Key Vault loading not built | ADR-0018; DL-121, DL-122(h)(8); R-027 |
| Residuals recorded by owner decision on 2026-12-07 | Whether to give each module its own audit key; the Identity login can still approve an anonymisation request with two direct SQL statements; a link row deleted with the Identity login stops excluding a person | DL-122(h)(7) and (8); R-027, R-046 |
| DL-113 M4: the HR worker's narrow Identity login | Grants in `infra/db/*/grant-identity-hr.sql` | DL-113; R-042 |
| The API's read-only Lifecycle login | `infra/db/*/grant-lifecycle-reader.sql` refuses a login that can do more than read; what it can't check is in R-046 | DL-116(h) to (k); R-046 |
| Open security risks to accept or mitigate before any production use | R-004, R-005, R-012, R-013, R-024, R-026, R-027, R-030, R-034 to R-037, R-042 to R-044 (impact High); R-046 (impact Medium, but the widest residual list) | RISK_REGISTER |

### 2.2 Lead Solution Architect

| Item | What to check | Evidence |
|---|---|---|
| Blueprint baseline ADR-0001 to ADR-0005 and ADR-0010, Proposed | Cannot be Accepted while the blueprint itself is Proposed (R-017) | `docs/adr/README.md` |
| Owner-decided ADRs awaiting sign-off | ADR-0025 (catalog), ADR-0026 (workgroups), ADR-0027 (approver resolution), ADR-0028 (workflow storage), ADR-0029 (accounts and naming), ADR-0030 (lifecycle and birthright) | Each ADR; DL-066, DL-068, DL-069, DL-072 to DL-074, DL-089, DL-111 to DL-116 |
| Independent review of owner-accepted ADRs | ADR-0011, ADR-0013, ADR-0014, ADR-0015, ADR-0020, ADR-0021, ADR-0022 | Each ADR's status line |
| Module boundaries in stage 8 and 9 | The worker bridges the provisioning module and the connector SDK; no module references another's tables | DL-084; architecture tests in CI |
| Logins held by hosts in stage 10 | The HR sync worker holds the Policy and Catalog module logins (R-045); the provisioning worker reads Identity, Lifecycle and Policy; the API holds a read-only Lifecycle login and the audit reader login (DL-116) | R-045, R-046; `LOCAL_ENVIRONMENT.md` |

### 2.3 Workflow / domain reviewer (with the Security Architect)

| Item | What to check | Evidence |
|---|---|---|
| Policy engine and published versions | ADR-0004, ADR-0009; stored approval matrix | DL-090; R-031 |
| Workflow state machine and storage | ADR-0005, ADR-0028 | DL-072 to DL-074; R-032, R-036 |
| Who may choose a stage's approvers | Decided in principle; blocks real use until built | DL-048, DL-057, DL-070 |
| Policy AST limits | Provisional constants used in code | DL-008, R-011 |
| Birthright policies and SoD rules | Typed conditions only, published by a second person; SoD is pairs of entitlements only, no roles, exceptions or compensating controls | DL-112, DL-114; R-043 |
| Person links and SoD on requests | A person is linked to a sign-in id by two people, neither of them that person; since DL-118 a wrong link can be ended by two people; a link is used only when it agrees with its audit records (DL-120); requests and birthright items are refused or blocked on an SoD conflict | DL-116, DL-118, DL-120; R-043, R-046 |
| Same person under several sign-in ids | Every sign-in id ever linked to one HR person counts as that person: left off approver lists, refused when acting, one sign-in id per approval, and checked again before provisioning | DL-122, DL-122(h); R-046 |

### 2.4 Database Architect / DBA lead (each engine)

| Item | What to check | Evidence |
|---|---|---|
| ADR-0002, ADR-0003, ADR-0016, ADR-0017 | Engine per deployment, forward-only migrations (DL-020), identifiers, layout | Each ADR |
| Stage 8 and 9 provisioning migrations, SQL Server and PostgreSQL | Triggers, CHECK constraints, grants; DL-110 `LedgerSigned` | `backend/src/Persistence/*/Migrations/Provisioning/`; CI parity jobs |
| Migration history writable by app logins | Accept or fix before production | R-024 |
| Stage 10 migrations, SQL Server and PostgreSQL | Identity (person record, attribute values, anonymisation, `PersonLinkRequest` with its CHECK and triggers 51630 to 51632), Policy (birthright and SoD), Lifecycle (HR events and joiner plans), Provisioning (`SodConflictBlock`). The DL-116 migrations were changed before PR #66 merged: recreate any database that applied the earlier versions | `backend/src/Persistence/*/Migrations/`; CI parity jobs; DL-116(h) |
| Stage 10 slices 6 to 10 migrations, SQL Server and PostgreSQL | Identity (`PersonLinkEnds`, `PersonLinkEndTie`, `PersonLinkEvidence`, `PersonLinkEvidenceErasure`, `AnonymisationRequestInsertGuard`), Account (`AccountReviews`, `AccountMadeFrom`, `AccountCreatedNow`, `AccountCreatedNowWindow`), Audit (`AuditRowProof`), Provisioning (`LinkEndedBlock`, `AccountNeedsReviewBlock`, `LinkUnverifiedBlock`, `LinkProblemRecorded`, `ProvisioningGuardAlways`), Request (`RequestItemLinks`); `LinkProblemRecorded` was corrected in place (DL-120 i) | `backend/src/Persistence/*/Migrations/`; CI parity jobs; DL-118 to DL-122 |
| Stage 10 grant scripts | `grant-identity-hr.sql` (DL-113) and `grant-lifecycle-reader.sql` (DL-116h to k) on both engines | `infra/db/sqlserver/`, `infra/db/postgresql/`; R-046 |

### 2.5 Frontend Architect, QA lead and Security Architect

| Item | What to check | Evidence |
|---|---|---|
| UI foundation gate (all three must approve before any feature screen) | `projects/iam-ui` controls, tokens, AG Grid wrapper, accessibility tests | ADR-0019, `UI_FOUNDATION_FIRST.md`, `COMPONENT_INVENTORY.md`; R-029, R-030 |
| UI foundation in the blueprint plan | Open | DL-028, R-002 |

### 2.6 DevOps lead (with the Security Architect)

| Item | What to check | Evidence |
|---|---|---|
| CI on GitHub Actions in place of Azure DevOps | Independent DevOps/Security review pending | ADR-0024, DL-036 |
| Cross-provider CI matrix | Proposed | ADR-0010 |
| Package and licence approvals | Partly decided | DL-018, R-015 |

### 2.7 Business owners and BA: open decisions

These are not reviews but missing decisions; several block Phase 0 items.

| Decision | Blocks |
|---|---|
| OPEN-002, DL-029: NFR, SLO, RTO and RPO targets | P0-019 |
| OPEN-001, DL-010: owner succession and workflow thresholds | Workflow operations |
| DL-023: retention and legal hold | Audit retention |
| DL-030: encryption of sensitive attribute values | Production use of attributes |
| DL-004: production identity provider | Production |
| DL-012, DL-038, DL-041: JobGrade type, EESubgroupCode literals, operator lists | Attribute catalog and rules |
| DL-045, DL-046: behaviour during a hold, other S2-02 questions | Workflow |
| DL-085, DL-086, DL-088: non-human identities, name collisions, entitlement risk levels | Accounts and catalog |
| DL-031: does the escalation workgroup step stay in ownership succession (spec §1.5 step 2 against DEC-002)? | Ownership succession |
| Spec owner: align spec §7.2, K.1, K.4 and K.7 with the decided priority-only matrix (DL-011, DL-015, DL-090 b) | A consistent spec for UAT |
| DL-014, DL-025, DL-026, DL-037, DL-039 | Smaller open questions |
| Legal-hold record for anonymisation (with DL-023) | Anonymisation without a hand-confirmed check (R-044) |
| A real HR source and production connectors | Any non-synthetic use (CLAUDE.md rule 10; R-042) |

## 3. Known inconsistencies to fix

`docs/adr/README.md` lists ADR-0006, ADR-0007 and ADR-0021 as Proposed, while the ADR files say "Accepted and built", "Accepted in part" and "Accepted (owner decision)". The approvers should confirm which is right; the README is then corrected.

The decision log status lines of DL-111, DL-112, DL-114 and DL-115 were corrected on 2026-12-02 (re-checked 2026-12-07: no stale "planned" status remains for stage 10); the approvers should check the corrected wording. The ADR README inconsistency above was re-checked on 2026-12-07 and is still open.

Some traceability rows had fallen behind the code (IAM-WF-001, 003, 004, 005, 016 and Module 7.3 still described stage 2 proofs of concept); they were corrected on 2026-12-07, and rows were added for the blueprint backlog items that had none (P0-001 to P0-007, P0-014 to P0-017, P0-019, P0-020).

## 3a. P0-018 pilot evidence (stage 10)

What exists for the exit review, with what it is not:

| Item | Evidence | Limits |
|---|---|---|
| HR event to birthright to a discretionary request, approval and provisioning, with one audit trace | Parity test `RequestItemParityTests.AJoinerIsLinkedGetsBirthrightAccessIsRefusedAConflictAndGetsRoutedAccessAllTraceable`; runbook `PILOT_END_TO_END.md` | The HR source is a mock file and the only connector is the in-memory mock AD (rule 10); the joiner plan item and its classification are given in that test (Lifecycle and the policy evaluator have their own tests); the runbook has not been rehearsed by a person |
| CI on both engines | PRs #66 and #67: every check green, including SQL Server and PostgreSQL database parity | Local runs were SQL Server only by owner decision (2026-11-28) |
| Independent agent reviews | Security-architect and code-reviewer agents reviewed DL-116 and each fix round (h to k); verdicts "approve with conditions" for the synthetic-data pilot. DL-117 to DL-122 were each reviewed the same way, with fix rounds DL-118(i), DL-119(h), DL-120(h) to (j) and DL-122(h) | Agent reviews are inputs, never approvals (REVIEW_POLICY); PR #66 merged before its last review finished; no human review on PRs #69 to #81 |
| Hardening after the pilot (DL-117 to DL-122) | PRs #69 to #81: all nine CI checks passed, including database parity on both engines; locally, SQL Server parity 427 tests (425 passed, 1 skipped, 1 fixed and re-run) for DL-122(h) | Mutation checks are run locally per slice, not in CI |

## 3b. Phase 0 backlog status (Blueprint §14, checked 2026-12-07)

Taken from the code and `TRACEABILITY_TEMPLATE.md`; nothing below is signed off.

| Item | Status | What is missing for exit |
|---|---|---|
| P0-001 ADRs, decision log, risk register | Written and kept current | Signatures (section 4) |
| P0-002 Monorepo and conventions | Built | Sign-off |
| P0-003 Angular shell and API host | BFF with OIDC (PKCE), YARP proxy and secured API built in tests; portal shell only | Feature screens wait on the UI foundation gate (2.5) |
| P0-004 Module boundaries | Built; architecture tests in CI | Sign-off |
| P0-005, P0-006 Dual-provider persistence and schemas | Built; parity on both engines in CI | DBA sign-off; R-024 |
| P0-007 Attribute catalog slice | Built in tests | Sign-off |
| P0-008 Policy rule evaluator | Built and stored (DL-090); limits provisional (DL-008) | IAM-WF-016 overlap meaning; DL-008 limits |
| P0-009 Workflow state machine | Built and stored; sequential, parallel, quorum, escalation, deadlines, no self-approval across sign-in ids | Manager hierarchy (R-036); re-evaluation (IAM-WF-012); notifications |
| P0-010 Outbox and inbox | Built in tests | Security Architect sign-off |
| P0-011 Connector SDK and mock AD | Built in tests; mock only (rule 10) | A real connector is Phase 1 |
| P0-012 Audit and telemetry correlation | Audit trace across API, database, broker and workers built; keyed audit proof (DL-121); OpenTelemetry traces and metrics in every .NET host under the correlation id, no trace context in or out, review fixes (DL-123, DL-123(k), DL-123(l)) | Production telemetry backend not chosen; logs not exported; server spans carry no HTTP attributes yet; dropped spans not counted; not checked live: spans from a running host, the collector to dashboard leg, one trace across the API and the workers; hash chain and SIEM export (spec §12.6, R-026) |
| P0-013 Secrets and permissions | Permissions slices 1 to 5 built; secrets from mounted secret files, refused from any other source outside Development, with no driver credential fallback (DL-124, DL-124(k), ADR-0031); Security Architect and DevOps review run, its findings fixed, not yet signed off | No secret server or cloud vault (owner: not Azure for now; needs a SECURITY_BASELINE §5 exception); per-host secret mounts are a deployment control (R-047); Development and the code seam can turn checks off (R-048); audit key shared by the hosts that hold it (R-027); no container or Kubernetes test yet |
| P0-014 Local environments | `compose.yaml` with both engine profiles; local seed dataset through the module services (DL-126); one-command setup and health check, bash and PowerShell (DL-127) | PowerShell scripts run once by a person; broker users, hosts, Angular and Playwright in the one command; sign-off |
| P0-015 CI/CD | GitHub Actions (ADR-0024): secret scan, build, tests, e2e, parity on both engines, CodeQL; seven container images built, smoke-tested, with a CycloneDX SBOM and a Trivy scan gate on every PR (DL-125, ADR-0032) | Registry, signing, promotion stages; branch protection (O-2) |
| P0-016 Agents and review policy | Agent roles and REVIEW_POLICY written | Enforcement (O-2, O-3) |
| P0-017 Hybrid network diagrams | Not started (ADR-0007 only) | Diagram and traffic matrix |
| P0-018 Pilot end to end | Built in tests (3a) | Runbook rehearsal by a person; sign-off |
| P0-019 NFR and DR plan | Not started | Targets (DL-029) |
| P0-020 Exit review | Not started | Everything above |

## 4. Sign-off record

One row per decision. "Approved with conditions" lists the conditions; "Sent back" names what must change.

| Item | Approver role | Name | Date | Decision (Approved / Approved with conditions / Sent back) | Conditions or notes |
|---|---|---|---|---|---|
| O-1 to O-6 | Repository owner | | | | |
| DL-096 to DL-110, R-040 residuals | Security Architect | | | | |
| ADR-0007 amendment (DL-110) | Security Architect + Lead Solution Architect | | | | |
| P0-010 outbox and inbox | Security Architect | | | | |
| P0-013 permissions | Security Architect | | | | |
| ADR-0001 to ADR-0005, ADR-0010 | Lead Solution Architect | | | | |
| ADR-0025 to ADR-0029 | Lead Solution Architect + domain owner | | | | |
| ADR-0004, ADR-0005, ADR-0009, DL-048 | Workflow reviewer + Security Architect | | | | |
| ADR-0002, ADR-0003, ADR-0016, ADR-0017, provisioning migrations | Database Architect / DBA lead | | | | |
| UI foundation gate (ADR-0019) | Frontend Architect + QA lead + Security Architect | | | | |
| ADR-0010, ADR-0024, DL-018 | DevOps lead + Security Architect | | | | |
| DL-111 to DL-116, ADR-0030 parts 1 to 5, DL-113 M4 | Security Architect + IAM Domain lead | | | | |
| Stage 10 migrations and grant scripts | Database Architect / DBA lead | | | | |
| R-041 to R-046 residuals | Security Architect, IAM Domain lead, data protection owner (R-044) | | | | |
| DL-117 to DL-122, ADR-0018 amendment (DL-121), DL-122(h) residuals | Security Architect + IAM Domain lead | | | | |
| Stage 10 slices 6 to 10 migrations | Database Architect / DBA lead | | | | |
| DL-123, DL-123(k) and DL-123(l) (OpenTelemetry), R-046 trace-header closure | Security Architect + DevOps lead | | | | |
| DL-124 and ADR-0031 (secret files) with the DL-124(k) review fixes, R-047, R-048, and an exception to SECURITY_BASELINE §5 (no vault in Phase 0) | Security Architect + DevOps lead | | | | |
| DL-125 and ADR-0032 (container images, CI SBOM and scan gate), R-049, the `.trivy-exceptions` entry for CVE-2026-136270 (expires 2026-12-23) | DevOps lead + Security Architect | | | | |
| DL-126 (local seed dataset), the ADR-0001 amendment for tools, R-050 | Lead Solution Architect + Security Architect | | | | |
| DL-127 (one-command local setup), R-051 | Lead Solution Architect + Security Architect | | | | |
| DL-128 (workers register only what they use; provisioning runner could not be created), R-052 | Lead Solution Architect + Security Architect | | | | |
| DL-129 (local mock directory matches the seed; seed naming rule), R-053 | Lead Solution Architect + Security Architect | | | | |
| DL-130 (build SDK 10.0.405; base-image check script), R-049 update | DevOps lead + Security Architect | | | | |
| DL-130(a) (rebuilt base images pinned; CVE-2026-136270 exception removed) | DevOps lead + Security Architect | | | | |
| Open decisions in 2.7 | Business owners / BA | | | | |
