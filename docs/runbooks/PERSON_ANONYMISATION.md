# Anonymising a person (DL-113)

Status: Draft | Date: 2026-11-30 | Owner: IAM operations with the data protection owner (named owners TBD) | Not rehearsed on either engine.

The spec (v3.2) says personal data can be anonymised when required, unless a legal hold applies. This removes what IAM holds about a person recorded from HR. **It can't be undone.** Retention periods and legal-hold authority are still undecided (DL-023): there is no legal-hold record, so the approver confirms by hand that none applies.

## Who can do it
| Permission | Allows |
|---|---|
| `identity.people.anonymise` | Propose anonymising a person, and withdraw your own proposal |
| `identity.people.approve-anonymisation` | See a proposal, approve it (confirming no legal hold applies) or reject it with a reason |

No default role holds either permission: assign them through an access change request. One person can't hold both, and nobody approves their own proposal.

## Steps
1. Find the person's internal id (the HR event log or the audit trail shows it; the employee id is never in the audit trail).
2. `POST /api/identity/people/{personId}/anonymisation-requests` with `{ "reason": "..." }`.
3. A second person checks the request, and that no legal hold applies, then sends `POST /api/identity/person-anonymisation-requests/{id}/approve` with `{ "legalHoldCleared": true, "reason": "..." }`. `false` is refused (`LegalHoldNotCleared`). To refuse, `reject` with a reason.
4. On approval, in one transaction, Identity:
   - removes the person's current values;
   - blanks every history value (keeping ids, attribute versions, dates and event ids);
   - replaces the HR employee id with a random token (`anon:` and 32 hex digits), so nothing links back;
   - replaces the makers' evidence notes on the person's link requests with `(erased: person anonymised)` (the approval's audit record counts `notesErased`, DL-120 h). Their links are never trusted again; end a link still in force, and reject or withdraw a pending request, with two people as usual, so the sign-in id is free (DL-120 i).
5. On its next pass the HR sync worker erases that employee id from the HR event log (every event with it) and keeps only a keyed marker. Later HR events for them are refused (`PersonAnonymised`). Check the worker log for `erased` and the audit action `lifecycle.hr_event.erased`.

## What stays
Ids, dates, event ids, codes, keyed hashes, and audit records (which never held an employee id or value). Link and end-request reasons, the audit reason and the unkeyed hash of the erased note stay: an open question for the data protection officer (DL-120 i). Access already provisioned in target systems is **not** removed by this; that is a leaver or reconciliation task.

## What the database refuses
Changing the person's employee id, or blanking history, without an approved request that names them; changing an anonymised person ever again; changing or deleting a decided request; changing a marker; any other change to an erased event. SQL Server errors 51601, 51603, 51605 to 51609, 51611, 51612, 51618; PostgreSQL triggers naming DL-113. A link note changes only to the erasure marker and only once the person is anonymised (SQL Server 51632 and 51640, PostgreSQL triggers naming DL-120). A request is always written as Proposed; one inserted already decided is refused (SQL Server 51641, PostgreSQL trigger naming DL-120).

## Not covered yet
A legal-hold record and its check (DL-023); retention-driven purges; removing provisioned access; anonymising people from a real HR source (only the mock exists).
