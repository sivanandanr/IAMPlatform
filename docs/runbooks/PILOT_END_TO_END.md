# Pilot end to end (P0-018, DL-116)

Status: Draft, stage 10 slice 5 | Date: 2026-12-01 | Owner: IAM operations (named owner TBD) | Not rehearsed on either engine; the automated test is the only run so far.

This runbook walks one synthetic joiner through the Phase 0 pilot (Blueprint §14 P0-018): an HR event, birthright access with no per-person approval, a request that SoD refuses, requested access routed by the joiner's HR data and approved, provisioning on the **mock** AD connector, and the audit trace. **Nothing here is production-ready** (CLAUDE.md rule 10): the HR source is a file of synthetic people and the only connector is the in-memory mock. Use synthetic data only.

The same path runs automatically in the database parity tests (CI runs them on SQL Server and PostgreSQL) as `RequestItemParityTests.AJoinerIsLinkedGetsBirthrightAccessIsRefusedAConflictAndGetsRoutedAccessAllTraceable` (the joiner plan item and its classification are given there; Lifecycle and the policy evaluator have their own tests).

## Before you start
Each step names the permission it needs. Maker and checker must be **different people**, and nobody approves anything about themself.

| Needed | How | Runbook |
|---|---|---|
| Administrators and roles | bootstrap, then role changes by two people | `ACCESS_CONTROL_BOOTSTRAP.md` |
| A published attribute about the person from the mock source (for example `department`, Code, Internal) | `identity.attributes.manage`, then `.approve` | `LOCAL_ENVIRONMENT.md` |
| An active application with two entitlements whose owners accepted them (one for birthright, one to request) and a third that conflicts with the first | `catalog.*` | `LOCAL_ENVIRONMENT.md` |
| The application bound to `mock-ad` (`Provisioning:Connectors:N:*`), and the mock holding those OUs and the entitlements' groups (`Provisioning:Targets:mock-ad:BaseDn`, `Containers:N`, `Groups:N`, DL-129; the worker refuses to start if a `mock-ad` binding names an OU that isn't listed). The local setup writes both for the seed | provisioning worker settings | `LOCAL_SEED_DATASET.md` |
| A naming rule for the application's new accounts (`PUT …/naming-rules/{type}/draft`, then a change request a second person approves), or a matrix rule with a naming level. Without either, a request for a new Primary or Secondary account is refused (`NoAccountName`): the requester can't name it. The seed makes one for `seed_directory` (DL-129) | `account.accounts.manage`, then `.approve` | `LOCAL_SEED_DATASET.md` |
| Two people who may link people to sign-in ids: one with `identity.people.link`, another with `identity.people.approve-link`. No built-in role has these actions: define a role for each and assign them, by two people (the two actions can't be held by one person) | `administration.changes.propose`, then `.approve` | `ACCESS_CONTROL_BOOTSTRAP.md` |
| A published birthright policy granting the first entitlement to joiners whose `department` matches | `policy.birthright.manage`, then `.approve` | `BIRTHRIGHT_POLICY_ADMINISTRATION.md` |
| An active SoD rule pairing the first and the third entitlement | `policy.sod.manage`, then `.approve` | `BIRTHRIGHT_POLICY_ADMINISTRATION.md` |
| An approval matrix that routes the second entitlement on `department` to the entitlement owner | `policy.matrix.manage`, then `.approve` | `LOCAL_ENVIRONMENT.md` |
| The API, and the Lifecycle, Request, Workflow, Notification and Provisioning workers running | | `LOCAL_ENVIRONMENT.md`, `HR_SYNC_OPERATIONS.md` |

Since DL-116 the API also needs `ConnectionStrings:lifecycle`, for reading joiner plans for the SoD check and the trace (its own **read-only** Lifecycle login, `iam_app_lifecycle_reader`, created by `infra/db/{sqlserver,postgresql}/grant-lifecycle-reader.sql` after the Lifecycle migrations; never the Lifecycle module's login, which the script refuses), and `ConnectionStrings:audit` (the audit **reader** login, `iam_audit_reader` only, for the trace).

The API ignores the caller's `traceparent`, so its traces no longer join the BFF's. The DL-116 migrations were changed before merge: recreate any local database that applied them earlier.

## Proposing and checking a link (DL-116, DL-120)
- The maker says what they checked: `POST /api/identity/people/{personId}/link-requests` with `{"signInId": "...", "reason": "...", "evidenceNote": "..."}`. The note is plain text, at most 500 characters, and never changes; its hash is audited, not its text.
- The checker reads the evidence before deciding: `POST /api/identity/person-link-requests/{id}/evidence` (`identity.people.approve-link`, no body). It shows the sign-in id, the HR start date, the maker's note and the current values of the attributes listed in `Identity:LinkEvidence:AttributeKeys` (registered catalog keys, at most 10; none by default). Only Public and Internal values are shown; any other key is named with `withheld: true`. Each read is audited as `identity.person.link_evidence_read`. The maker, the person being linked, any sign-in id ever linked to that HR person, and a checker who was ever linked to the same HR person as the maker are refused (`MakerCannotDecide`, `SelfLink`, `SamePerson`). A note may not contain format characters such as bidi overrides or zero-width spaces.
- A request refused as `LinkUnverified`, or an item blocked as `LinkUnverified`, means a link's row doesn't agree with its audit records (`identity.person.link_proposed` and `identity.person.linked` in the person's trace): treat it as a possible forgery in the identity tables. The refusal's audit record (`linkProblem`) and the blocked item (`IntegrityProblem`) say why; `AuditChanged`, `AuditMissing`, `AuditDuplicate`, `AuditMismatch`, `EvidenceMismatch` and `AuditConflict` are also logged as warnings and mean records disagree; `SignInUnreadable` means an approved link names a sign-in id that can't be read; `PersonAnonymised` means the person was anonymised, read from the person record (not tampering; a changed record is still logged): end the link with two people to free the sign-in id; `Unrecorded` marks an item blocked before problem codes were kept. Don't clear it by hand: have the Security Architect compare the link row with its audit records, then end the link with two people and link the person again if needed. A link with more than 50 decision records is not trusted: raise it with the IAM Domain lead. The check does not catch a forge made with the Identity login that also inserted matching audit records (R-046): keep that login's use reviewed.
- A new account the database refuses with `one minute ahead of the database clock (DL-120)` means the writer's clock or the record time is wrong (it may be up to five minutes behind and one minute ahead): fix the clock, never the trigger.
- Anonymising a person replaces their link notes with `(erased: person anonymised)` (the anonymisation's audit record counts `notesErased`); nothing else may change a note.

## Ending a link made in error (DL-118)
1. Find the link id: it is in the audit record of the link's approval (`identity.person.linked`, field `requestId`) in the person's trace. A person with `identity.people.link` proposes the end: `POST /api/identity/person-link-requests/{linkId}/end-requests` with a reason. A different person with `identity.people.approve-link` approves it: `POST /api/identity/person-link-end-requests/{id}/approve`. Neither may be the person whose sign-in id it is. Reject or withdraw instead if the link is right. Refusals answer with a code only: `SelfLink`, `MakerCannotDecide`, `NotMaker`, `MakerNoLongerAllowed` and `NotAllowed` (403); `AlreadyPending`, `NotProposed` and `LinkNotActive` (409); a 409 with no code means someone else changed it first. A request submission refused with `LinkChanged` (409) met a link that changed while it was routed: submit it again. The API and database clocks must agree within five minutes, or approving an end fails.
2. From the approval on, the link links nothing: the sign-in id gets no HR values, SoD stops counting the other side, and new birthright accounts are owned by `person:<id>`.
3. Review what was done under the link; nothing is removed automatically:
   - the person's trace (`GET /api/audit/trace?personId=...`, `audit.trace.read`) shows the requests and provisioning for the sign-in id made while the link was in force (at most 50 correlation ids; the page says when it cut the list);
   - the accounts of the sign-in id in each application (`GET /api/account/applications/{applicationId}/accounts?owner=<sign-in id>`, `account.accounts.read`);
   - items blocked as `LinkEnded` (`GET /api/provisioning/items?state=Blocked` and `Failed`, `provisioning.items.read`): birthright items taken for the sign-in id, and approved items whose beneficiary or requester was routed by the ended link;
   - items for the sign-in id that were already running when the link ended, which finish as usual: look for `Succeeded` items after the end time (the `occurredAtUtc` of the `identity.person.unlinked` entry in the person's trace, a moment after the end);
   - accounts a failed birthright run made before the end, which are not undone automatically;
   - requests the sign-in id made for other people while wrongly linked: they don't appear in this person's trace (traces follow the beneficiary). They were routed by this person's HR data as requester and are blocked before provisioning if still waiting; ones already provisioned need checking by requester.
   Approvals for affected items keep running until the item is blocked before provisioning; approvers may still be asked to decide.
4. Review each account the sign-in id got while the link was in force (DL-119). Until then the account gets nothing more: requests naming it are refused as `AccountNeedsReview` (409), approved and birthright items for it are blocked as `AccountNeedsReview`, and the HR person gets no new Primary account, by birthright or by request (DL-119 h). An account counts from when its provisioning item was received, so one recorded just after the end still waits. An owner with more than 100 live accounts in the application, or more than 50 ended links in the account's making time, waits and can't be cleared by a review: escalate to the IAM Domain lead, who confirms which accounts the sign-in id really owns, closes or reviews the accounts that are not its own until the owner is back under the limits, and records the decision in the audit trail. A link request for a Primary, or a provisioned Primary, for a person whose old account waits is refused as `PersonAccountNeedsReview` (409) or fails with `AccountNeedsReview` (the access is taken away on the target): clear the old account first.
   - See which ended links an account still waits for: `GET /api/account/accounts/{id}/review-needs` (`account.accounts.read`).
   - An account admin with `account.accounts.manage` proposes the review with the link id and a reason: `POST /api/account/accounts/{id}/reviews` with `{"linkId": "...", "reason": "..."}`. A different admin with `account.accounts.approve` approves it: `POST /api/account/account-reviews/{reviewId}/approve`. Neither may be the account's owner. Reject or withdraw it instead if the account is not yet understood.
   - Approving clears the account for the sign-in id's real owner. It removes nothing: first remove what belonged to the wrong person by hand in the target system. The HR person's next birthright grant then makes an account of their own.
   - Refusals: `OwnerCannotDecide`, `MakerCannotDecide`, `NotMaker`, `MakerNoLongerAllowed` and `NotAllowed` (403); `ReviewNotNeeded`, `AlreadyPending` and `NotProposed` (409).
5. Remove access that belonged to the wrong person by hand in the target system (only the mock connector exists), then link the person and the sign-in id correctly with a new two-person link if needed.

## 1. The joiner arrives from HR
Put one synthetic joiner in the mock file (`Lifecycle:MockHr:Path`), with a start date a few days ahead:
```json
{ "events": [
  { "eventId": "pilot-1", "kind": "Joiner", "employeeId": "P0001", "startDate": "2026-12-08",
    "effectiveAtUtc": "2026-12-01T08:00:00Z", "attributes": { "department": "0Q10Z" } } ] }
```
The HR worker records the event and the person, and plans their birthright grants (provision date = start date less `Lifecycle:JoinerPlan:LeadTimeDays`). Check `lifecycle.HrEvent` shows the event `Recorded` (see `HR_SYNC_OPERATIONS.md` for every other state).

There is no portal screen for people yet. To find the person's id, a database reader with read-only rights runs, with parameters, `SELECT Id FROM identity.Person WHERE Source = @source AND EmployeeId = @employeeId`. Don't copy the employee id anywhere else.

## 2. Link the joiner to their sign-in id (before the provision date)
1. Someone with `identity.people.link` proposes: `POST /api/identity/people/{personId}/link-requests` with `{ "signInId": "<the joiner's sign-in id>", "reason": "New joiner P0-018 pilot", "evidenceNote": "<what you checked>" }`. The evidence note is required (see "Proposing and checking a link"). They can't propose their own sign-in id (`SelfLink`).
2. A **different** person with `identity.people.approve-link`, who is not the joiner, reads `GET /api/identity/person-link-requests/{id}`, checks the sign-in id belongs to the person HR describes, and approves: `POST /api/identity/person-link-requests/{id}/approve` with `{ "reason": "Checked against HR" }`. Rejecting needs a reason; the maker can withdraw.

A link **never changes**: a wrong one can't be edited, so check before approving. Once linked, the joiner's current HR values reach the approval matrix and naming rules, and their birthright account is owned by their sign-in id. Link **before** the provision date: an account made earlier stays owned by `person:<id>` (it isn't moved).

Refusal codes (403 or 409, with `code`): `SelfLink`, `MakerCannotDecide`, `NotAllowed`, `AlreadyPending`, `PersonAlreadyLinked`, `SignInAlreadyLinked`, `PersonAnonymised`.

## 3. Birthright access is provisioned
On the provision date the provisioning worker takes the grant, checks it again (plan, person, classification now, entitlement, account and connector rules) and runs it on the mock. Expect a `Primary` account named by the application's naming rule, owned by the joiner's sign-in id, in the birthright group. A blocked or failed item is at `GET /api/provisioning/items?state=Blocked` (or `Failed`) with its reason (`HR_SYNC_OPERATIONS.md` lists the birthright reasons).

## 4. A conflicting request is refused
Signed in as the joiner, request the third entitlement: `POST /api/request/items`. Expect **409** with `code: SodConflict`. The refusal is audited with the rule's id; the access held isn't named. The same check runs again before an approved item is provisioned: an item that would break a rule approved in the meantime is blocked as `SodConflict`.

## 5. Requested access is routed, approved and provisioned
1. Signed in as the joiner, request the second entitlement: `POST /api/request/items` with the joiner's sign-in id as `beneficiary`, the `entitlementId`, and either an `accountId` or a `newAccountType`. For a new Primary or Secondary account leave out `newAccountName`: the naming rule makes it, or a naming level gives it later. The matrix routes it on the joiner's `department` value; an unlinked or stale value gets no route (`NoRoute`), never a guess. The SoD check counts the joiner's planned birthright grants and waiting requests too, not only access held.
2. The entitlement owner decides on `POST /api/workflow/instances/{id}/decisions` and, if the route has a naming level, gives the account name (`PUT /api/request/items/{id}/account-name`) and completes it (`POST /api/workflow/instances/{id}/completions`).
3. The provisioning worker checks the approval against the audit store, checks SoD again and runs it on the mock.

## 6. Read the trace
As an Auditor (`audit.trace.read`): `GET /api/audit/trace?personId={personId}` (or `?correlationId=<32 hex digits>`; `pageSize` 1 to 200, `after` the last `seq` for the next page). Expect, in order: `identity.person.joiner_recorded`, `identity.person.link_proposed`, `identity.person.linked`, the birthright item's `provisioning.item.planned` (`basis` Birthright) and `succeeded`, the request's `request.item.submitted`, `workflow.approval.started` to `completed`, and its `provisioning.item.planned` (`basis` Approval) and `succeeded`. Every entry should say `intact: true`; one that doesn't is a changed audit row: stop and raise a security incident.

Fields show only ids, versions, hashes and codes. A trace never contains reasons, HR values, employee ids or sign-in ids in its fields (the acting person is shown as `actorId`). Reading a trace is itself audited (DL-117): check `audit.trace.read` with you as actor, target `audit.trace` (`person` or `correlation`) and only ids and counts. If that record can't be written the read is refused. Reads have the per-person administration rate limit (`RateLimiting:AdministrationWritesPerMinute`, default 30), shared with access-control changes: paging through long traces can use up a person's allowance for those too; a 429 means wait a minute. The actor of each entry is shown as a sign-in id; account-name hashes are never shown. A person's trace follows up to 50 correlation ids and says when it cut the list; the roots are chosen again for each page, so activity between pages can add or drop a root: to be sure of a request's whole history, read its trace by correlation id. Fields that name a person, such as `signInId`, are never shown even when they hold a UUID.

## What this pilot does not show
Movers and leavers; removing birthright access; real HR sources and connectors; SoD across roles, exceptions and compensating controls (R-043); moving accounts made before a link; portal screens.
