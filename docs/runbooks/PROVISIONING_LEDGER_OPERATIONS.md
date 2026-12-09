# Provisioning ledger operations runbook

Owner: Platform Operations with the Security Architect. Status: **Proposed** (DL-108, amended by DL-109 and DL-110). Pending independent review and a person's approval.

This runbook covers the connector operation ledger (`[provisioning].[OperationLedger]` on SQL Server, `provisioning.operation_ledger` on PostgreSQL). Each connector records there the outcome of every operation it finished, so that a repeat of the same operation id changes nothing twice. The table is append-only: a trigger refuses every update and delete (`TR_OperationLedger_AppendOnly`; on PostgreSQL `tr_operation_ledger_append_only` and `tr_operation_ledger_no_truncate`, both `ENABLE ALWAYS`).

> **Not tested.** The scripts below have been reviewed but are not run by any automated test. The local gate runs SQL Server only, and nothing exercises this procedure. Rehearse it on both engines, on a copy of a database built by the repository's own bootstrap scripts (`infra/db/*/bootstrap-module.sql`), before using it in production.

## Production prerequisite: database audit of the ledger (DL-108)

The append-only trigger does not stop the schema owner. The migrator login can disable the trigger and delete rows whenever it likes, and on SQL Server it can empty the table with `TRUNCATE TABLE`, which fires no trigger at all (PostgreSQL refuses it with `tr_operation_ledger_no_truncate`). If a ledger row is gone, the same operation id can be sent to the target again. The application login can also insert a row. Since DL-110 a row the worker did not sign is damage, and a replay is taken only for a step an earlier run marked sent, so an inserted row can no longer be taken as a change; it still stops its item for a person. The IAM audit trail does not see any of this. So before a production go-live, the database itself must record and alert on it:

- **SQL Server:** a server audit with a database audit specification covering `SCHEMA_OBJECT_CHANGE_GROUP` (this records `DISABLE TRIGGER` and `ENABLE TRIGGER`) and `DELETE`, `UPDATE`, `INSERT` on `[provisioning].[OperationLedger]` by `public`. Which audit action group records `TRUNCATE TABLE` on the ledger is **not confirmed**: the rehearsal must show that the chosen specification records it. The audit writes to a target the database administrators can't clear.
- **PostgreSQL:** `pgaudit` with `pgaudit.log = 'ddl, write'` for the migrator role (the `write` class includes `TRUNCATE`), or object auditing on `provisioning.operation_ledger`. The log is shipped to a store the database administrators can't clear.
- **Alert:** any delete, truncate or trigger change not covered by an approved change record raises a security alert. Audit records carry no change-record id: they are matched to a change record by login and time.

This is a deployment control. It is not built or checked in this repository (R-040).

## What `LedgerDamaged` means (DL-107, DL-108)

An item that fails with the problem `LedgerDamaged` has a step with the same code, and an error log names the item. It means a connector's ledger handed the SDK a record the SDK never writes, so nobody can tell whether that step changed the target. Records the SDK never writes are:

- a failure;
- the SDK's own `RateLimited` code;
- a status it doesn't know;
- a record for another operation;
- a `TargetNotFound` or `RelatedNotFound` code;
- a fingerprint that isn't 64 lower-case hex digits;
- since DL-109, the runner (not the SDK) also refuses a well-formed outcome for a step that can't have run before: not interrupted, not unsettled, and not the first step a later run reaches after the item waited. Its error log says the step was never sent; the audit shows `LedgerDamaged` either way.
- since the DL-109 re-review, an operation id the SDK recorded for another change (`OperationIdReused`: the runner's ids are fixed for their step), and a recorded answer that carries the damage code.
- since DL-110, a row without the worker's signature over exactly what it says: unsigned (inserted by a login, or from before DL-110), changed after signing, or signed with a key the worker no longer holds (see "Ledger signing keys"). Since DL-110 the runner's own check asks whether an earlier run marked the step sent, instead of guessing from attempts.

The step is never retried.

- **Earlier steps are undone first,** as for a rejected step. On an account this item created, the undo removes the approved group membership and disables the account; the account object stays on the target, and anything else the damaged step did is not reversed. On an existing account, the damaged step's own change, if it was made, is left for the person.
- **A damaged create** has no undo. An account the create may have made on the target is left as it is (in AD, possibly enabled). Reconcile it by hand.
- **A damaged undo step** leaves the item `UndoFailed`.

Only the SDK's own refusal is reported this way. A connector that reports the code itself, that is not on the SDK and throws the SDK's exception, or whose own code or ledger throws it (DL-109), has an ordinary connector fault.

Find out how the record got there (treat it as possible tampering, and check the database audit above), read the target, and reconcile the access by hand. The person's work queue must cover `LedgerDamaged` items as well as `OutcomeUnknown`.

## Ledger signing keys (DL-110)

The worker signs every ledger row it records (HMAC-SHA256) and trusts a row only with a valid signature from a key it holds. The keys are never in the database.

- **Where they live:** `Provisioning:Ledger:ActiveKeyId` and `Provisioning:Ledger:Keys:<id>` (base64, 32 to 64 random bytes; ids of lower-case letters, digits and `-`, up to 32, so a secret file can carry the same name and no source can change its case). Outside Development the keys come only from the worker's secret files, `Provisioning__Ledger__Keys__<id>` (DL-124); in production that directory belongs readable only by the provisioning worker's identity; that loading is a deployment control not built yet, and today the worker reads them from any configuration source it has (environment variables and command-line arguments included, which other processes may see), so give it the keys through user-secrets or a secret store only. Use a different key in every environment. Locally, `dotnet user-secrets` (see `LOCAL_ENVIRONMENT.md`). Never in `appsettings*.json`, git, a ticket or a log. The worker does not start without a valid active key.
- **Who can forge a row:** anyone who can read these keys. Treat them like the worker's other credentials.
- **Rotation (two people):**
  1. Generate a new key (for example `[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))`) straight into the source secret that every provisioning worker's secret set is built from (a Kubernetes Secret, a compose secret file or the vault path), as `Provisioning__Ledger__Keys__<new id>` (never through a shell history or a log). The mounted directory itself is read-only; editing a file in one pod changes nothing for the others (R-047).
  2. **Phase 1, check only:** add the new key beside the old one and leave `ActiveKeyId` on the old id. Replace every provisioning worker (on Kubernetes a rollout restart: `SECRET_FILES_OPERATIONS.md`) and confirm each one is running the new configuration. Nothing changes yet: rows are still signed with the old key.
  3. **Phase 2, sign:** only then set `ActiveKeyId` to the new id and restart the workers again. During this restart some workers sign with the new key and some with the old; every worker can check both, so a takeover between them is never damage. (Switching the active key in the same change as adding it would let a worker still on the old configuration take over an item whose row the new key signed, fail to check it and stop the item `LedgerDamaged`.)
  4. Retire the old key only when no item that may still replay one of its rows is planned or running (every item that used it has succeeded or failed and been reconciled). Count them first; the result must be 0:
     ```sql
     -- SQL Server (PostgreSQL: provisioning.operation_ledger / provisioning_operation / provisioning_item, snake_case columns)
     SELECT COUNT(*) FROM provisioning.OperationLedger l
       JOIN provisioning.ProvisioningOperation o ON o.Id = l.OperationId
       JOIN provisioning.ProvisioningItem i ON i.Id = o.ItemId
      WHERE l.KeyId = '<old id>' AND i.State IN ('Planned', 'Running');
     ```
     Retiring is again two restarts in the other order: nothing signs with the old key once phase 2 is done, so remove it from every worker and restart. A row whose key is gone is damage: its item stops `LedgerDamaged`.
- **A key that leaked:** treat every row signed with it as untrusted. Stop every worker (so the two phases can be one change), add the new key as the active key, remove the leaked key at once, start the workers, and reconcile every item that then stops `LedgerDamaged`. Check the database audit for rows inserted outside the worker.
- **Rows from before DL-110** carry no signature and are damage. Nothing is in production; in a development or test database, finish or fail the items that would replay them before upgrading, or reconcile the items that stop.

Not tested: these steps are reviewed, not rehearsed.

## Blocked upgrade: removing a stored `Failed` row (`LedgerNoFailed`)

Migration `LedgerNoFailed` (DL-106) stops the upgrade if the ledger holds a `Failed` row. On SQL Server this is error `51002`; on PostgreSQL it is error `P0001`, with a message naming DL-106. Nothing is deleted. The SDK never records failures, so such a row should not exist: treat it as possible tampering.

### Once per database (before any change)

The database administrator creates an evidence schema. It is owned by the administrator, and the provisioning, migrator and application logins get no rights to it.

```sql
-- SQL Server
CREATE SCHEMA [ledger_evidence] AUTHORIZATION [dbo];
CREATE TABLE [ledger_evidence].[OperationLedgerRemoved] (
    [OperationId] uniqueidentifier NOT NULL, [Fingerprint] nchar(64) NOT NULL, [Status] nvarchar(32) NOT NULL,
    [Code] nvarchar(64) NULL, [RecordedAtUtc] datetimeoffset NOT NULL,
    [ChangeRecord] nvarchar(64) NOT NULL, [RemovedAtUtc] datetimeoffset NOT NULL);
GRANT INSERT ON [ledger_evidence].[OperationLedgerRemoved] TO <migrator login user>;  -- insert only: no select, update or delete
```

```sql
-- PostgreSQL
CREATE SCHEMA ledger_evidence;
CREATE TABLE ledger_evidence.operation_ledger_removed (
    operation_id uuid NOT NULL, fingerprint char(64) NOT NULL, status varchar(32) NOT NULL, code varchar(64) NULL,
    recorded_at_utc timestamptz NOT NULL, change_record varchar(64) NOT NULL, removed_at_utc timestamptz NOT NULL);
GRANT USAGE ON SCHEMA ledger_evidence TO <migrator role>;
GRANT INSERT ON ledger_evidence.operation_ledger_removed TO <migrator role>;
```

### Procedure

1. **Stop and approve.** Stop every provisioning worker. Open a change record. A second person, not the operator, approves it before step 4.
2. **Export.** Export the failed rows and attach them to the change record, together with a SHA-256 hash of the export file:
   - SQL Server: `SELECT * FROM [provisioning].[OperationLedger] WHERE [Status] = N'Failed' ORDER BY [OperationId];`
   - PostgreSQL: `SELECT * FROM provisioning.operation_ledger WHERE status = 'Failed' ORDER BY operation_id;`
3. **Find the affected items.** Attach the result to the change record. Every item listed here has an unknown outcome for that step.
   - SQL Server: `SELECT o.[ItemId], o.[Step], o.[Action], i.[State], i.[Problem] FROM [provisioning].[ProvisioningOperation] o JOIN [provisioning].[ProvisioningItem] i ON i.[Id] = o.[ItemId] WHERE o.[Id] IN (<exported operation ids>);`
   - PostgreSQL: `SELECT o.item_id, o.step, o.action, i.state, i.problem FROM provisioning.provisioning_operation o JOIN provisioning.provisioning_item i ON i.id = o.item_id WHERE o.id IN (<exported operation ids>);`
4. **Move the rows.** As the migrator login, run the script for your engine. Use exactly the exported ids. It moves only `Failed` rows, and it rolls everything back unless both the evidence copy and the delete touch exactly as many rows as were exported.

   SQL Server:

   ```sql
   SET XACT_ABORT ON;
   IF OBJECT_ID(N'[ledger_evidence].[OperationLedgerRemoved]', N'U') IS NULL
       THROW 51899, N'The evidence table is missing; nothing removed.', 1;

   BEGIN TRY
       BEGIN TRANSACTION;
       DECLARE @ids TABLE ([OperationId] uniqueidentifier PRIMARY KEY);
       INSERT INTO @ids ([OperationId]) VALUES ('<id 1>'), ('<id 2>');
       DECLARE @expected int = (SELECT COUNT(*) FROM @ids);

       INSERT INTO [ledger_evidence].[OperationLedgerRemoved] ([OperationId], [Fingerprint], [Status], [Code], [RecordedAtUtc], [ChangeRecord], [RemovedAtUtc])
       SELECT l.[OperationId], l.[Fingerprint], l.[Status], l.[Code], l.[RecordedAtUtc], N'<change record id>', SYSDATETIMEOFFSET()
       FROM [provisioning].[OperationLedger] l JOIN @ids i ON i.[OperationId] = l.[OperationId] WHERE l.[Status] = N'Failed';
       IF @@ROWCOUNT <> @expected THROW 51900, N'Evidence rows differ from the export; nothing removed.', 1;

       DISABLE TRIGGER [provisioning].[TR_OperationLedger_AppendOnly] ON [provisioning].[OperationLedger];
       DELETE l FROM [provisioning].[OperationLedger] l JOIN @ids i ON i.[OperationId] = l.[OperationId] WHERE l.[Status] = N'Failed';
       IF @@ROWCOUNT <> @expected THROW 51901, N'Deleted rows differ from the export; rolled back.', 1;
       ENABLE TRIGGER [provisioning].[TR_OperationLedger_AppendOnly] ON [provisioning].[OperationLedger];
       COMMIT TRANSACTION;
   END TRY
   BEGIN CATCH
       IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
       THROW;
   END CATCH;
   ```

   Then run `SELECT @@TRANCOUNT;` in the same session. It must be `0`; if it isn't (an error that `TRY` can't catch, such as a name that no longer resolves, can leave the transaction open), run `ROLLBACK TRANSACTION;` and start again from step 4.

   PostgreSQL (in `psql` with `\set ON_ERROR_STOP on`):

   ```sql
   BEGIN;
   DO $$
   DECLARE
     ids uuid[] := ARRAY['<id 1>', '<id 2>']::uuid[];
     expected int := cardinality(ids);
     moved int; deleted int;
   BEGIN
     IF (SELECT count(DISTINCT x) FROM unnest(ids) AS x) <> expected THEN RAISE EXCEPTION 'The id list repeats an id; nothing removed.'; END IF;
     INSERT INTO ledger_evidence.operation_ledger_removed (operation_id, fingerprint, status, code, recorded_at_utc, change_record, removed_at_utc)
     SELECT l.operation_id, l.fingerprint, l.status, l.code, l.recorded_at_utc, '<change record id>', now()
     FROM provisioning.operation_ledger l WHERE l.operation_id = ANY (ids) AND l.status = 'Failed';
     GET DIAGNOSTICS moved = ROW_COUNT;
     IF moved <> expected THEN RAISE EXCEPTION 'Evidence rows differ from the export; nothing removed.'; END IF;
     ALTER TABLE provisioning.operation_ledger DISABLE TRIGGER tr_operation_ledger_append_only;
     DELETE FROM provisioning.operation_ledger l WHERE l.operation_id = ANY (ids) AND l.status = 'Failed';
     GET DIAGNOSTICS deleted = ROW_COUNT;
     IF deleted <> expected THEN RAISE EXCEPTION 'Deleted rows differ from the export; rolled back.'; END IF;
     ALTER TABLE provisioning.operation_ledger ENABLE ALWAYS TRIGGER tr_operation_ledger_append_only;
   END $$;
   COMMIT;
   ```

   No temporary table (DL-109): the repository's bootstrap takes every database right from `PUBLIC`, so the migrator can't create one.

   On both engines, the trigger change is part of the transaction: a rollback leaves the trigger on.
5. **Check.** The second person checks:
   - the trigger is on again: `sys.triggers.is_disabled = 0` for `TR_OperationLedger_AppendOnly`; on PostgreSQL, `pg_trigger.tgenabled = 'A'` for both ledger triggers;
   - no `Failed` row is left in the ledger;
   - the evidence table holds exactly the exported rows;
   - the database audit recorded the trigger change and the delete, matched to this change record by login and time.
6. **Reconcile before restarting.** Each affected item from step 3 has an unknown outcome. An item that is not `Failed` or `Succeeded` runs its step again under the same operation id when the workers restart, and with the ledger row gone the connector is called again. There is no per-item hold yet (R-040), so the workers stay stopped until a person has read the target for every affected item, reconciled it by hand, and recorded it in the change record. Expected outcome on restart, for each planned action:
   - **Account create:** the SDK reads first and finds the account, so the create is rejected (`AlreadyExists`): if the step is unsettled the item fails `OutcomeUnknown`, otherwise it fails with the rejection, for a person either way. No account is taken over.
   - **Entitlement add:** the membership is found (`AlreadyInState`); because the step was unsettled, it is never taken as this item's to remove (`OutcomeUnknown`).
   - **Account enable, disable or update, and entitlement remove:** the target is read first; a target already as asked changes nothing.
   - **An action whose state can't be read** (a password set or reset): it would be sent again. The change record must confirm that no affected step is such an action before the workers restart; if one is, its item is resolved by hand first.

   Then run the upgrade again and restart the workers.

This procedure is manual and outside the IAM audit trail. Its records are the change record and the database audit.
