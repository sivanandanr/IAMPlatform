# Phase 0 approval pack

Status: Draft for human sign-off | Date: 2026-11-29 | Prepared by: Claude Code (author, not an approver) | Source: `docs/quality/REVIEW_POLICY.md`, `docs/adr/README.md`, `docs/architecture/DECISION_LOG.md`, `docs/architecture/RISK_REGISTER.md`, `docs/requirements/TRACEABILITY_TEMPLATE.md`

This pack lists what is waiting for a named person's approval before the Phase 0 exit review (Blueprint P0-020). Agent reviews (the security-architect and code-reviewer agents) are inputs, never approvals (REVIEW_POLICY §1 and §5). Nothing here is approved until a named person records their name, date and decision in the table at the end and in the ADR or decision itself.

## 1. Prerequisites: owner actions on GitHub (checked 2026-11-29)

Approvals mean little while these are open: a merge needs no review today.

| # | Action | Current state (checked) | Reference |
|---|---|---|---|
| O-1 | Name a person for each approver role: Lead Solution Architect, Security Architect, Database Architect / DBA lead, workflow/domain reviewer, Frontend Architect, QA lead, DevOps lead, operations, BA | Every role says "named approvers TBD" | REVIEW_POLICY §7, ADR README |
| O-2 | Protect `main`: pull request required, at least one approving review by someone other than the author (two on security paths), stale approvals dismissed, the CI checks required, no force push or deletion | `main` is **not protected** (GitHub API: "Branch not protected"); PR 59 merged with **0 reviews** | REVIEW_POLICY §4, R-005 |
| O-3 | Add CODEOWNERS for `docs/adr/`, `docs/security/`, `.claude/`, `CLAUDE.md`, migrations, authorization code and the shared UI library | No CODEOWNERS file | REVIEW_POLICY §4 |
| O-4 | Decide repository visibility | Repository is **public**; requirements, threat models and security findings (this pack, the risk register) are readable by anyone | DL-024, R-004 |
| O-5 | Remove the executables from `docs/requirements/` (`Claude Setup.exe`, .NET installers and zip) from the working copy | Present, untracked | R-008 |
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
| Open security risks to accept or mitigate before any production use | R-004, R-005, R-012, R-013, R-024, R-026, R-027, R-030, R-034 to R-037 (impact High) | RISK_REGISTER |

### 2.2 Lead Solution Architect

| Item | What to check | Evidence |
|---|---|---|
| Blueprint baseline ADR-0001 to ADR-0005 and ADR-0010, Proposed | Cannot be Accepted while the blueprint itself is Proposed (R-017) | `docs/adr/README.md` |
| Owner-decided ADRs awaiting sign-off | ADR-0025 (catalog), ADR-0026 (workgroups), ADR-0027 (approver resolution), ADR-0028 (workflow storage), ADR-0029 (accounts and naming) | Each ADR; DL-066, DL-068, DL-069, DL-072 to DL-074, DL-089 |
| Independent review of owner-accepted ADRs | ADR-0011, ADR-0013, ADR-0014, ADR-0015, ADR-0020, ADR-0021, ADR-0022 | Each ADR's status line |
| Module boundaries in stage 8 and 9 | The worker bridges the provisioning module and the connector SDK; no module references another's tables | DL-084; architecture tests in CI |

### 2.3 Workflow / domain reviewer (with the Security Architect)

| Item | What to check | Evidence |
|---|---|---|
| Policy engine and published versions | ADR-0004, ADR-0009; stored approval matrix | DL-090; R-031 |
| Workflow state machine and storage | ADR-0005, ADR-0028 | DL-072 to DL-074; R-032, R-036 |
| Who may choose a stage's approvers | Decided in principle; blocks real use until built | DL-048, DL-057, DL-070 |
| Policy AST limits | Provisional constants used in code | DL-008, R-011 |

### 2.4 Database Architect / DBA lead (each engine)

| Item | What to check | Evidence |
|---|---|---|
| ADR-0002, ADR-0003, ADR-0016, ADR-0017 | Engine per deployment, forward-only migrations (DL-020), identifiers, layout | Each ADR |
| Stage 8 and 9 provisioning migrations, SQL Server and PostgreSQL | Triggers, CHECK constraints, grants; DL-110 `LedgerSigned` | `backend/src/Persistence/*/Migrations/Provisioning/`; CI parity jobs |
| Migration history writable by app logins | Accept or fix before production | R-024 |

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
| DL-014, DL-025, DL-026, DL-031, DL-037, DL-039 | Smaller open questions |
| The HR source and birthright start of the pilot (DL-084 deferred it) | P0-018 end to end |

## 3. Known inconsistency to fix

`docs/adr/README.md` lists ADR-0006, ADR-0007 and ADR-0021 as Proposed, while the ADR files say "Accepted and built", "Accepted in part" and "Accepted (owner decision)". The approvers should confirm which is right; the README is then corrected.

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
| Open decisions in 2.7 | Business owners / BA | | | | |
