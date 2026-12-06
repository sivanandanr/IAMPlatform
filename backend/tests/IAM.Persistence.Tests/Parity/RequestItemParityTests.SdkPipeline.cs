using System.Diagnostics.CodeAnalysis;
using IAM.BuildingBlocks.Persistence;
using IAM.Connectors.ActiveDirectory.Mock;
using IAM.Connectors.Sdk;
using IAM.Modules.Audit.Infrastructure;
using IAM.Modules.Provisioning.Application.Items;
using IAM.Modules.Provisioning.Domain.Items;
using IAM.Modules.Provisioning.Infrastructure.Items;
using IAM.Modules.Provisioning.Infrastructure.Persistence;
using IAM.Workers.Provisioning;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;

namespace IAM.Persistence.Tests.Parity;

/// <summary>
/// Stage 9 slices 11 to 13 (DL-106 to DL-108), the re-reviews' findings: a damaged stored record of a step, from the durable
/// ledger through the SDK and the connector target, stops the item for a person, never retried or settled by a read; on a new
/// account, what the item did is undone first; under a clock that doesn't move, a lock taken by another run still stops this
/// run before its next call and before its undo removes anything; and the upgrade stops when a failed operation is stored.
/// </summary>
public sealed partial class RequestItemParityTests
{
    [Fact]
    public async Task ADamagedLedgerRecordStopsTheItemForAPersonThroughTheWholeChain()
    {
        // The real chain (DL-107): the durable ledger reads a stored failure and refuses it, the SDK passes the refusal on, the
        // connector target names it, and the runner stops the item. Nothing is written: the ledger is read before the target.
        var (item, name, _, group) = await PlannedNewAccountAsync();
        var services = new ServiceCollection().AddSingleton<IProvisioningLedger>(new DamagedLedger()).BuildServiceProvider();
        await using var _ = services;
        var mock = new MockActiveDirectoryConnector(
            ConnectorSettings.Default, new DurableOperationLedger(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, TestLedgerKeys.Keyring), "DC=corp,DC=test");
        mock.AddContainer("Users");
        mock.AddGroup(group["CN=".Length..group.IndexOf(',', StringComparison.Ordinal)], mock.AddContainer("Groups"));

        (await RunAsync(item, new ConnectorTarget(mock))).ShouldBeTrue();

        var (failed, steps) = await PlannedAsync(item);
        failed.ShouldSatisfyAllConditions(i => i.State.ShouldBe(ProvisioningState.Failed), i => i.Problem.ShouldBe(ProvisioningRunner.LedgerDamaged));
        steps.Single(s => s.Step == 1).ShouldSatisfyAllConditions(
            s => s.State.ShouldBe(ProvisioningState.Failed),
            s => s.ResultCode.ShouldBe(ProvisioningRunner.LedgerDamaged));
        (await mock.ReadAsync(new ObjectRef(ObjectTypes.Account, $"CN={name},{AccountContainer}"), Ct)).ShouldBeNull("nothing was written");
        await using var audit = TestSupport.CreateAudit(db.Provider, db.AuditAppConnectionString);
        (await TestAudit.Trail(audit).ForTargetAsync(ProvisioningAuditActions.Target, item.ToString(), 100, Ct))
            .ShouldSatisfyAllConditions(
                e => e.ShouldContain(a => a.Action == ProvisioningAuditActions.Failed),
                e => e.ShouldNotContain(a => a.Action == ProvisioningAuditActions.StepRetry, "never retried"));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task ADamagedRecordOfALaterStepOnANewAccountUndoesTheAccountThroughTheWholeChain(int damaged)
    {
        // DL-108: the create ran; the stored record of the add (step 2) or the enable (step 3) is damaged. Everything on the
        // account is this item's, so the undo removes the membership and disables the account, and the item fails for a person.
        var (item, name, _, group) = await PlannedNewAccountAsync();
        var (_, planned) = await PlannedAsync(item);
        var mock = DurableMock(group, planned.Single(s => s.Step == damaged).Id, out var services);
        await using var __ = services;

        (await RunAsync(item, new ConnectorTarget(mock))).ShouldBeTrue();

        var (failed, steps) = await PlannedAsync(item);
        failed.ShouldSatisfyAllConditions(i => i.State.ShouldBe(ProvisioningState.Failed), i => i.Problem.ShouldBe(ProvisioningRunner.LedgerDamaged));
        steps.Single(s => s.Step == damaged).ShouldSatisfyAllConditions(
            s => s.State.ShouldBe(ProvisioningState.Failed),
            s => s.ResultCode.ShouldBe(ProvisioningRunner.LedgerDamaged));
        steps.Where(s => s.Step > ProvisioningPlanner.MaxPlanSteps).Select(s => (s.Action, s.State))
            .ShouldBe([(ProvisioningPlanner.EntitlementRemove, ProvisioningState.Succeeded), (ProvisioningPlanner.AccountDisable, ProvisioningState.Succeeded)]);
        var account = (await mock.ReadAsync(new ObjectRef(ObjectTypes.Account, $"CN={name},{AccountContainer}"), Ct)).ShouldNotBeNull("the create ran");
        account.Enabled.ShouldBe(false);
        account.Links.ShouldNotContain(l => string.Equals(l.Id, group, StringComparison.OrdinalIgnoreCase));
        (await FinalAuditAsync(item)).ShouldSatisfyAllConditions(
            p => p["step"].ShouldBe(damaged.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            p => p["code"].ShouldBe(ProvisioningRunner.LedgerDamaged));
    }

    [Fact]
    public async Task AnUndoAfterDamageThatHasToWaitStillNamesTheDamagedStepWhenItEnds()
    {
        // DL-108: the enable's record is damaged and the undo's removal breaks off, so the undo waits for a later run. That run
        // finishes it; the item fails LedgerDamaged and its final audit still names the damaged step.
        var (item, name, _, group) = await PlannedNewAccountAsync();
        var (_, planned) = await PlannedAsync(item);
        var mock = DurableMock(group, planned.Single(s => s.Step == 3).Id, out var services);
        await using var __ = services;
        var clock = new MovingClock(DateTimeOffset.UtcNow);
        var broke = false;
        var breaking = new HookedTarget(new ConnectorTarget(mock), step =>
        {
            if (step.Action == ProvisioningPlanner.EntitlementRemove && !broke)
            {
                broke = true;
                throw new TimeoutException("The call broke off.");
            }

            return Task.CompletedTask;
        });

        (await RunAsync(item, breaking, clock)).ShouldBeTrue();
        (await PlannedAsync(item)).Item.ShouldSatisfyAllConditions(
            i => i.State.ShouldBe(ProvisioningState.Planned, "the undo waits"),
            i => i.UndoReason.ShouldBe(ProvisioningRunner.LedgerDamaged));

        clock.Advance(TimeSpan.FromHours(1));
        (await RunAsync(item, breaking, clock)).ShouldBeTrue();
        (await PlannedAsync(item)).Item.ShouldSatisfyAllConditions(
            i => i.State.ShouldBe(ProvisioningState.Failed), i => i.Problem.ShouldBe(ProvisioningRunner.LedgerDamaged));
        var account = (await mock.ReadAsync(new ObjectRef(ObjectTypes.Account, $"CN={name},{AccountContainer}"), Ct)).ShouldNotBeNull();
        account.Enabled.ShouldBe(false);
        account.Links.ShouldNotContain(l => string.Equals(l.Id, group, StringComparison.OrdinalIgnoreCase));
        (await FinalAuditAsync(item)).ShouldSatisfyAllConditions(
            p => p["step"].ShouldBe("3", "the resumed undo names the damaged step"),
            p => p["code"].ShouldBe(ProvisioningRunner.LedgerDamaged));
    }

    [Fact]
    public async Task ADamagedRecordOfAnAddIsNeverSettledByAReadOrRetried()
    {
        // The target says the add's stored record is damaged: no read settles it and it is not tried again. It is the only step
        // on an existing account, so nothing is undone and a person reconciles it. The grant lock is released (DL-108).
        var item = await PlannedExistingAsync();
        var (planned, _) = await PlannedAsync(item);
        var clock = new MovingClock(DateTimeOffset.UtcNow);
        var probe = new StepProbeTarget(onRun: step => Task.FromResult(step.Action == ProvisioningPlanner.EntitlementAdd
            ? new StepResult(StepStatus.Unknown, StepCodes.LedgerDamaged)
            : new StepResult(StepStatus.Done, ProvisioningPlanner.Applied)));
        (await RunAsync(item, probe, clock)).ShouldBeTrue();
        await using (var context = ProvisioningContext())
        {
            var row = await context.GrantLocks.AsNoTracking().SingleAsync(l => l.AccountId == planned.AccountId && l.EntitlementId == planned.EntitlementId, Ct);
            row.UntilUtc.ShouldBeLessThan(clock.GetUtcNow(), "the lock was released");
        }

        probe.Reads.ShouldBe(0, "no read settles a damaged record");
        probe.Removes.ShouldBe(0, "the damaged step itself is never undone");
        var (failed, steps) = await PlannedAsync(item);
        failed.ShouldSatisfyAllConditions(i => i.State.ShouldBe(ProvisioningState.Failed), i => i.Problem.ShouldBe(ProvisioningRunner.LedgerDamaged));
        steps.Single(s => s.Action == ProvisioningPlanner.EntitlementAdd).ResultCode.ShouldBe(ProvisioningRunner.LedgerDamaged);
    }

    [Fact]
    public async Task ADamagedRecordOfAnUndoStepFailsTheUndoForAPerson()
    {
        // The add applies but the final read doesn't match, so the undo removes it; the removal's stored record is damaged. It
        // is not retried or settled by a read (which would match here): the undo fails for a person.
        var item = await PlannedExistingAsync();
        var probe = new StepProbeTarget(
            onRun: step => Task.FromResult(step.Action == ProvisioningPlanner.EntitlementRemove
                ? new StepResult(StepStatus.Unknown, StepCodes.LedgerDamaged)
                : new StepResult(StepStatus.Done, ProvisioningPlanner.Applied)),
            onRead: step => Task.FromResult<bool?>(step.Action == ProvisioningPlanner.EntitlementRemove));
        (await RunAsync(item, probe)).ShouldBeTrue();

        probe.Removes.ShouldBe(1);
        var (failed, steps) = await PlannedAsync(item);
        failed.ShouldSatisfyAllConditions(i => i.State.ShouldBe(ProvisioningState.Failed), i => i.Problem.ShouldBe("UndoFailed"));
        steps.Single(s => s.Action == ProvisioningPlanner.EntitlementRemove).ShouldSatisfyAllConditions(
            s => s.State.ShouldBe(ProvisioningState.Failed),
            s => s.ResultCode.ShouldBe(ProvisioningRunner.LedgerDamaged));
    }

    [Fact]
    public async Task UnderAStoppedClockALockTakenDuringAStepStopsTheRunBeforeItsNextCall()
    {
        // The runner's clock doesn't move. While the add runs, another run takes the lock: renewing it before the final read
        // still checks its version, so the run stops there and never reads the target or records anything.
        var item = await PlannedExistingAsync();
        var (planned, _) = await PlannedAsync(item);
        var clock = new MovingClock(DateTimeOffset.UtcNow);
        var probe = new StepProbeTarget(onRun: async step =>
        {
            await TakeOverLockAsync(planned, clock.GetUtcNow().AddMinutes(1));
            return new StepResult(StepStatus.Done, ProvisioningPlanner.Applied);
        });
        (await RunAsync(item, probe, clock)).ShouldBeTrue();
        probe.Reads.ShouldBe(0, "the final read never ran");
        (await PlannedAsync(item)).Item.State.ShouldNotBe(ProvisioningState.Succeeded);

        // It stopped at the renewal, after the add was recorded as done, not earlier for some other reason; the other run still
        // holds the lock.
        await using var audit = TestSupport.CreateAudit(db.Provider, db.AuditAppConnectionString);
        (await TestAudit.Trail(audit).ForTargetAsync(ProvisioningAuditActions.Target, item.ToString(), 100, Ct))
            .ShouldContain(e => e.Action == ProvisioningAuditActions.StepDone);
        await using var context = ProvisioningContext();
        var row = await context.GrantLocks.AsNoTracking().SingleAsync(l => l.AccountId == planned.AccountId && l.EntitlementId == planned.EntitlementId, Ct);
        row.HeldBy.ShouldNotBe(item, "the other run still holds the lock");
    }

    [Fact]
    public async Task UnderAStoppedClockAnUndoWaitsWhenAnotherRunTookItsLock()
    {
        // The add applies; while the final read runs (it doesn't match), another run takes the lock. The undo inside this run
        // takes the lock again: its version is checked though nothing in the row changed, so the undo waits; nothing is removed.
        var item = await PlannedExistingAsync();
        var (planned, _) = await PlannedAsync(item);
        var clock = new MovingClock(DateTimeOffset.UtcNow);
        var probe = new StepProbeTarget(onRead: async step =>
        {
            if (step.Action == ProvisioningPlanner.EntitlementAdd)
            {
                await TakeOverLockAsync(planned, clock.GetUtcNow().AddMinutes(1));
            }

            return false;
        });
        (await RunAsync(item, probe, clock)).ShouldBeTrue();
        probe.Removes.ShouldBe(0, "nothing was removed under another run's lock");
        (await PlannedAsync(item)).Item.ShouldSatisfyAllConditions(
            i => i.State.ShouldBe(ProvisioningState.Planned, "the undo waits for the lock"),
            i => i.UndoAttempts.ShouldBe(1));
    }

    [Fact]
    [SuppressMessage("Security", "CA2100", Justification = "Test: SQL text is constant; no user input.")]
    public async Task TheUpgradeStopsWhenAFailedOperationIsStored()
    {
        // DL-106's upgrade check, run exactly as the migration runs it, against a stored failure. The row can only be put there
        // with the check turned off, inside a transaction that is never committed: nothing is left behind.
        await using var connection = db.OpenConnection(db.MigratorConnectionString);
        await using var transaction = await connection.BeginTransactionAsync(Ct);

        async Task ExecuteAsync(string sql)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(Ct);
        }

        if (IsSqlServer)
        {
            await ExecuteAsync("ALTER TABLE [provisioning].[OperationLedger] NOCHECK CONSTRAINT [CK_OperationLedger_Values];");
            await ExecuteAsync("INSERT INTO [provisioning].[OperationLedger] ([OperationId], [Fingerprint], [Status], [Code], [RecordedAtUtc]) VALUES ('0190a3f0-0000-7000-8000-00000000d107', REPLICATE(N'c', 64), N'Failed', N'RateLimited', SYSDATETIMEOFFSET());");
            var stopped = await Should.ThrowAsync<SqlException>(() => ExecuteAsync(IAM.Persistence.SqlServer.Migrations.Provisioning.LedgerNoFailed.Check));
            stopped.Number.ShouldBe(51002);
        }
        else
        {
            await ExecuteAsync("ALTER TABLE provisioning.operation_ledger DROP CONSTRAINT ck_operation_ledger_values;");
            await ExecuteAsync("INSERT INTO provisioning.operation_ledger (operation_id, fingerprint, status, code, recorded_at_utc) VALUES ('0190a3f0-0000-7000-8000-00000000d107', repeat('c', 64), 'Failed', 'RateLimited', now());");
            var stopped = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(IAM.Persistence.PostgreSql.Migrations.Provisioning.LedgerNoFailed.Check));
            stopped.ShouldSatisfyAllConditions(e => e.SqlState.ShouldBe("P0001"), e => e.MessageText.ShouldContain("DL-106"));
        }
    }

    [Fact]
    public async Task ALedgerRowForACreateThatWasNeverSentIsDamageNotACreatedAccount()
    {
        // DL-109: someone else's account is already at the name, as asked. A well-formed row, with the right fingerprint, that no
        // call to this directory wrote (here: the same create run on another directory that shares the ledger, as anyone who can
        // write the ledger could forge it) would make the create "applied", and the final read would match that account. The
        // SDK replays it, but the create was never sent before, so the runner takes it as damage: the account isn't taken as the
        // item's, and nothing is done to it.
        var (item, name, _, group) = await PlannedNewAccountAsync();
        var (_, planned) = await PlannedAsync(item);
        var create = StepOf(planned.Single(s => s.Step == 1));
        var ledger = new InMemoryOperationLedger();
        var elsewhere = SharedLedgerMock(group, ledger);
        (await new ConnectorTarget(elsewhere).RunAsync(create, Ct)).Status.ShouldBe(StepStatus.Done);
        var mock = SharedLedgerMock(group, ledger);
        (await new ConnectorTarget(mock).RunAsync(create with { OperationId = Guid.CreateVersion7() }, Ct)).Status.ShouldBe(StepStatus.Done, "someone else's account");
        var account = new ObjectRef(ObjectTypes.Account, $"CN={name},{AccountContainer}");
        var before = (await mock.ReadAsync(account, Ct))!;

        (await RunAsync(item, new ConnectorTarget(mock))).ShouldBeTrue();

        var (failed, steps) = await PlannedAsync(item);
        failed.ShouldSatisfyAllConditions(
            i => i.State.ShouldBe(ProvisioningState.Failed), i => i.Problem.ShouldBe(ProvisioningRunner.LedgerDamaged), i => i.RecordedAccountId.ShouldBeNull());
        steps.Single(s => s.Step == 1).ResultCode.ShouldBe(ProvisioningRunner.LedgerDamaged);
        steps.ShouldNotContain(s => s.Step == 2 && s.State != ProvisioningState.Planned, "nothing after the create ran");
        (await mock.ReadAsync(account, Ct))!.ShouldSatisfyAllConditions(
            a => a.Enabled.ShouldBe(before.Enabled, "the account was left as it was"), a => a.Links.Count.ShouldBe(before.Links.Count, "the account was left as it was"));
        (await FinalAuditAsync(item)).ShouldSatisfyAllConditions(p => p["step"].ShouldBe("1"), p => p["code"].ShouldBe(ProvisioningRunner.LedgerDamaged));
    }

    [Fact]
    public async Task AReplayOfAnAddThatWasNeverSentIsDamage()
    {
        // DL-109: on an existing account, the add's first attempt is answered from a ledger: no call ever sent it, so the row is
        // not this item's change. The item fails for a person and nothing is undone.
        var item = await PlannedExistingAsync();
        var probe = new StepProbeTarget(onRun: _ => Task.FromResult(new StepResult(StepStatus.Done, ProvisioningPlanner.Applied) { Replayed = true }));
        (await RunAsync(item, probe, new MovingClock(DateTimeOffset.UtcNow))).ShouldBeTrue();

        probe.Reads.ShouldBe(0);
        probe.Removes.ShouldBe(0);
        var (failed, steps) = await PlannedAsync(item);
        failed.ShouldSatisfyAllConditions(i => i.State.ShouldBe(ProvisioningState.Failed), i => i.Problem.ShouldBe(ProvisioningRunner.LedgerDamaged));
        steps.Single(s => s.Action == ProvisioningPlanner.EntitlementAdd).ResultCode.ShouldBe(ProvisioningRunner.LedgerDamaged);
    }

    [Theory]
    [InlineData(StepStatus.Retry)]
    [InlineData(StepStatus.Unknown)]
    public async Task AReplayOfTheAddThatWaitedLastTimeIsTaken(StepStatus first)
    {
        // DL-109: the add waited (failed for now, or its outcome unknown); the next run's attempt is answered from the ledger.
        // That step was sent before (DL-110: marked sent before the call), so the replay is its own earlier change and the item
        // succeeds, with Retry and with Unknown alike: only the mark decides.
        var item = await PlannedExistingAsync();
        var clock = new MovingClock(DateTimeOffset.UtcNow);
        var calls = 0;
        var probe = new StepProbeTarget(
            onRun: _ => Task.FromResult(++calls == 1
                ? new StepResult(first, ResultCodes.Throttled)
                : new StepResult(StepStatus.Done, ProvisioningPlanner.Applied) { Replayed = true }),
            onRead: _ => Task.FromResult<bool?>(calls == 1 ? null : true));
        (await RunAsync(item, probe, clock)).ShouldBeTrue();
        var waited = await PlannedAsync(item);
        waited.Item.State.ShouldBe(ProvisioningState.Planned, "the add waits");
        waited.Operations.Single(s => s.Action == ProvisioningPlanner.EntitlementAdd).SentAtUtc.ShouldNotBeNull("the mark is what lets the replay through");

        clock.Advance(TimeSpan.FromHours(1));
        (await RunAsync(item, probe, clock)).ShouldBeTrue();
        (await PlannedAsync(item)).Item.State.ShouldBe(ProvisioningState.Succeeded);
    }

    [Fact]
    public async Task AReplayOfALaterStepThatWaitedLastTimeIsTaken()
    {
        // DL-109: on a new account the enable (step 3, not one the ledger settles) broke off and a read couldn't confirm it, so it
        // waited. The next run reaches it first, and its answer from the ledger is its own earlier change: the item succeeds.
        var (item, _, _, _) = await PlannedNewAccountAsync();
        var clock = new MovingClock(DateTimeOffset.UtcNow);
        var enables = 0;
        var probe = new StepProbeTarget(
            onRun: step => Task.FromResult(step.Action != ProvisioningPlanner.AccountEnable
                ? new StepResult(StepStatus.Done, ProvisioningPlanner.Applied)
                : ++enables == 1
                    ? new StepResult(StepStatus.Unknown, ResultCodes.TimedOut)
                    : new StepResult(StepStatus.Done, ProvisioningPlanner.Applied) { Replayed = true }),
            onRead: step => Task.FromResult<bool?>(step.Action == ProvisioningPlanner.AccountEnable && enables == 1 ? false : true));
        (await RunAsync(item, probe, clock)).ShouldBeTrue();
        (await PlannedAsync(item)).Item.State.ShouldBe(ProvisioningState.Planned, "the enable waits");

        clock.Advance(TimeSpan.FromHours(1));
        (await RunAsync(item, probe, clock)).ShouldBeTrue();
        (await PlannedAsync(item)).Item.State.ShouldBe(ProvisioningState.Succeeded);
    }

    [Fact]
    public async Task AReplayOfAStepAfterTheOneThatWaitedIsDamage()
    {
        // DL-109: on a new account the create waited; the next run's create succeeds, and the add after it, never sent before, is
        // answered from a ledger. Only the first step a later run reaches may be its own earlier change: this is damage.
        var (item, _, _, _) = await PlannedNewAccountAsync();
        var clock = new MovingClock(DateTimeOffset.UtcNow);
        var creates = 0;
        var probe = new StepProbeTarget(onRun: step => Task.FromResult(step.Action switch
        {
            ProvisioningPlanner.AccountCreate => ++creates == 1
                ? new StepResult(StepStatus.Retry, ResultCodes.Throttled)
                : new StepResult(StepStatus.Done, ProvisioningPlanner.Applied),
            ProvisioningPlanner.EntitlementAdd => new StepResult(StepStatus.Done, ProvisioningPlanner.Applied) { Replayed = true },
            _ => new StepResult(StepStatus.Done, ProvisioningPlanner.Applied),
        }));
        (await RunAsync(item, probe, clock)).ShouldBeTrue();
        (await PlannedAsync(item)).Item.State.ShouldBe(ProvisioningState.Planned, "the create waits");

        clock.Advance(TimeSpan.FromHours(1));
        (await RunAsync(item, probe, clock)).ShouldBeTrue();
        var (failed, steps) = await PlannedAsync(item);
        failed.ShouldSatisfyAllConditions(i => i.State.ShouldBe(ProvisioningState.Failed), i => i.Problem.ShouldBe(ProvisioningRunner.LedgerDamaged));
        steps.Single(s => s.Step == 2).ResultCode.ShouldBe(ProvisioningRunner.LedgerDamaged);
    }

    [Fact]
    public async Task AReplayAfterAWaitThatSentNothingIsDamage()
    {
        // DL-110 (closes the DL-109 gap): the existing account couldn't be read, so the item waited before any step was sent. The
        // add was never marked sent, so a replay of it on the next run is a row no call for this item wrote: damage.
        var item = await PlannedExistingAsync();
        var clock = new MovingClock(DateTimeOffset.UtcNow);
        var reads = 0;
        var probe = new StepProbeTarget(
            onRun: _ => Task.FromResult(new StepResult(StepStatus.Done, ProvisioningPlanner.Applied) { Replayed = true }),
            onExists: () => Task.FromResult<bool?>(++reads == 1 ? null : true));
        (await RunAsync(item, probe, clock)).ShouldBeTrue();
        var (waiting, before) = await PlannedAsync(item);
        waiting.ShouldSatisfyAllConditions(i => i.State.ShouldBe(ProvisioningState.Planned), i => i.Attempts.ShouldBe(1));
        before.Single(s => s.Action == ProvisioningPlanner.EntitlementAdd).SentAtUtc.ShouldBeNull("nothing was sent");

        clock.Advance(TimeSpan.FromHours(1));
        (await RunAsync(item, probe, clock)).ShouldBeTrue();
        var (failed, steps) = await PlannedAsync(item);
        failed.ShouldSatisfyAllConditions(i => i.State.ShouldBe(ProvisioningState.Failed), i => i.Problem.ShouldBe(ProvisioningRunner.LedgerDamaged));
        steps.Single(s => s.Action == ProvisioningPlanner.EntitlementAdd).ResultCode.ShouldBe(ProvisioningRunner.LedgerDamaged);
    }

    [Fact]
    public async Task AnUnsignedLedgerRowALoginWroteIsDamageThroughTheWholeChain()
    {
        // DL-110: what the DL-109 re-review found the provisioning login could do. It inserts a well-formed row for the create (the
        // SDK's own fingerprint, Applied) while someone else's account sits at the name. Unsigned, the durable ledger hands it over
        // as a status no member has, the SDK refuses it, and the item stops for a person: the account isn't taken, nothing is
        // written. The step was marked sent in the save before the call, and no login can clear or move that mark.
        var (item, name, _, group) = await PlannedNewAccountAsync();
        var (_, planned) = await PlannedAsync(item);
        var create = StepOf(planned.Single(s => s.Step == 1));
        var probe = new InMemoryOperationLedger();
        (await new ConnectorTarget(SharedLedgerMock(group, probe)).RunAsync(create, Ct)).Status.ShouldBe(StepStatus.Done);
        var fingerprint = (await probe.FindAsync(create.OperationId, Ct))!.Fingerprint;
        await db.ExecuteAsync(
            db.ProvisioningAppConnectionString,
            $"INSERT INTO {P("OperationLedger")} ({C("OperationId")}, {C("Fingerprint")}, {C("Status")}, {C("Code")}, {C("RecordedAtUtc")}) VALUES ('{create.OperationId}', '{fingerprint}', 'Applied', 'Applied', {(IsSqlServer ? "SYSDATETIMEOFFSET()" : "now()")})",
            Ct);

        var services = new ServiceCollection()
            .AddSingleton(TestSupport.ProviderFor(db.Provider))
            .AddScoped(_ => TestSupport.CreateProvisioning(db.Provider, db.ProvisioningAppConnectionString))
            .AddScoped<IProvisioningLedger>(sp => new ProvisioningLedgerStore(sp.GetRequiredService<ProvisioningDbContext>(), sp.GetRequiredService<IIamDatabaseProvider>()))
            .BuildServiceProvider();
        await using var _ = services;
        var mock = SharedLedgerMock(group, new DurableOperationLedger(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, TestLedgerKeys.Keyring));
        (await new ConnectorTarget(mock).RunAsync(create with { OperationId = Guid.CreateVersion7() }, Ct)).Status.ShouldBe(StepStatus.Done, "someone else's account");
        var account = new ObjectRef(ObjectTypes.Account, $"CN={name},{AccountContainer}");
        var before = (await mock.ReadAsync(account, Ct))!;

        (await RunAsync(item, new ConnectorTarget(mock))).ShouldBeTrue();

        var (failed, steps) = await PlannedAsync(item);
        failed.ShouldSatisfyAllConditions(
            i => i.State.ShouldBe(ProvisioningState.Failed), i => i.Problem.ShouldBe(ProvisioningRunner.LedgerDamaged), i => i.RecordedAccountId.ShouldBeNull());
        var first = steps.Single(s => s.Step == 1);
        first.ShouldSatisfyAllConditions(s => s.ResultCode.ShouldBe(ProvisioningRunner.LedgerDamaged), s => s.SentAtUtc.ShouldNotBeNull());
        (await mock.ReadAsync(account, Ct))!.ShouldSatisfyAllConditions(
            a => a.Enabled.ShouldBe(before.Enabled, "the account was left as it was"), a => a.Links.Count.ShouldBe(before.Links.Count, "the account was left as it was"));
        (await FinalAuditAsync(item)).ShouldSatisfyAllConditions(p => p["code"].ShouldBe(ProvisioningRunner.LedgerDamaged), p => p["sent"].ShouldBe("true"));

        var sent = $"UPDATE {P("ProvisioningOperation")} SET {C("SentAtUtc")} = {{0}} WHERE {C("Id")} = '{first.Id}'";
        foreach (var login in new[] { db.ProvisioningAppConnectionString, db.MigratorConnectionString })
        {
            foreach (var value in new[] { "NULL", IsSqlServer ? "DATEADD(day, 1, SYSDATETIMEOFFSET())" : "now() + interval '1 day'" })
            {
                var sql = string.Format(System.Globalization.CultureInfo.InvariantCulture, sent, value);
                (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(login, sql, Ct), sql)).Message.ShouldContain("DL-110");
            }
        }

        // The database takes only a row that is signed in the stored form, or not at all. Each refusal is the check meant for it
        // (a CHECK that comes out NULL passes, so half a signature is the case to watch), never some other error.
        string Insert(string keyId, string mac) =>
            $"INSERT INTO {P("OperationLedger")} ({C("OperationId")}, {C("Fingerprint")}, {C("Status")}, {C("Code")}, {C("KeyId")}, {C("Mac")}, {C("RecordedAtUtc")}) VALUES ('{Guid.CreateVersion7()}', '{fingerprint}', 'Applied', NULL, {keyId}, {mac}, {(IsSqlServer ? "SYSDATETIMEOFFSET()" : "now()")})";
        string[] signedCheck = [IsSqlServer ? "CK_OperationLedger_Signed" : "ck_operation_ledger_signed"];
        string[] macChecks = [.. signedCheck, IsSqlServer ? "CK_OperationLedger_Mac_Code" : "ck_operation_ledger_mac_code"];
        string[] tooLong = [IsSqlServer ? "truncated" : "too long"];
        var zeros = $"'{new string('0', 64)}'";
        foreach (var (keyId, mac, expected) in new[]
        {
            ("'k'", "NULL", signedCheck),
            ("NULL", zeros, signedCheck),
            ("'k k'", zeros, signedCheck),
            ("'K'", zeros, signedCheck),
            ("'k.1'", zeros, signedCheck),
            ("'k_1'", zeros, signedCheck),
            ("'k'", $"'{new string('A', 64)}'", signedCheck),
            ("'k'", $"'{new string('0', 63)}'", macChecks),
            ("'k'", $"'{new string('0', 63)} '", macChecks),
            ($"'{new string('k', 33)}'", zeros, tooLong),
        })
        {
            var sql = Insert(keyId, mac);
            var refused = await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.ProvisioningAppConnectionString, sql, Ct), sql);
            expected.Any(e => refused.Message.Contains(e, StringComparison.OrdinalIgnoreCase)).ShouldBeTrue($"{sql}: {refused.Message}");
        }

        // A row in the stored form is taken (the signature itself is the worker's to check, with a key the database never holds).
        await db.ExecuteAsync(db.ProvisioningAppConnectionString, Insert($"'{TestLedgerKeys.ActiveId}'", $"'{new string('a', 64)}'"), Ct);
    }

    [Fact]
    public async Task AnUndoThatSaysItKeptTheAccessForAnotherItemIsStillReadBack()
    {
        // DL-109: only the runner keeps a removal for another item, and it doesn't read back a removal it kept. A target that
        // answers a removal with that code is not believed: the removal is unknown, the read finds the access still there, and the
        // undo isn't done.
        var item = await PlannedExistingAsync();
        var probe = new StepProbeTarget(
            onRun: step => Task.FromResult(step.Action == ProvisioningPlanner.EntitlementRemove
                ? new StepResult(StepStatus.Done, ProvisioningRunner.KeptForOtherItem)
                : new StepResult(StepStatus.Done, ProvisioningPlanner.Applied)),
            onRead: step => Task.FromResult<bool?>(false));
        (await RunAsync(item, probe, new MovingClock(DateTimeOffset.UtcNow))).ShouldBeTrue();

        probe.Removes.ShouldBe(1);
        var (waiting, steps) = await PlannedAsync(item);
        var remove = steps.Single(s => s.Action == ProvisioningPlanner.EntitlementRemove);
        remove.ShouldSatisfyAllConditions(s => s.State.ShouldNotBe(ProvisioningState.Succeeded), s => s.ResultCode.ShouldNotBe(ProvisioningRunner.KeptForOtherItem));
        waiting.State.ShouldNotBe(ProvisioningState.Failed, "the undo isn't done while the access is there");
    }

    [Theory]
    [InlineData(StepStatus.Done, StepStatus.Unknown)]
    [InlineData(StepStatus.Rejected, StepStatus.Rejected)]
    public async Task AStepAnsweredInTheRunnersOwnCodesIsAnInvalidResponse(StepStatus answered, StepStatus taken)
    {
        // DL-109: a target can't answer a step in a code only the runner gives (here OutcomeUnknown); a success that does is
        // unknown, and the code becomes InvalidResponse.
        var item = await PlannedExistingAsync();
        var probe = new StepProbeTarget(
            onRun: _ => Task.FromResult(new StepResult(answered, ProvisioningRunner.OutcomeUnknown)),
            onRead: _ => Task.FromResult<bool?>(null));
        (await RunAsync(item, probe, new MovingClock(DateTimeOffset.UtcNow))).ShouldBeTrue();

        var (_, steps) = await PlannedAsync(item);
        var add = steps.Single(s => s.Action == ProvisioningPlanner.EntitlementAdd);
        if (taken == StepStatus.Unknown)
        {
            add.ShouldSatisfyAllConditions(s => s.Unsettled.ShouldBeTrue("a success in the runner's code is an unknown outcome"), s => s.State.ShouldBe(ProvisioningState.Planned));
        }
        else
        {
            add.ShouldSatisfyAllConditions(s => s.State.ShouldBe(ProvisioningState.Failed), s => s.ResultCode.ShouldBe(StepCodes.InvalidResponse));
        }
    }

    /// <summary>A mock directory over a ledger it shares with others (DL-109).</summary>
    private static MockActiveDirectoryConnector SharedLedgerMock(string group, IOperationLedger ledger)
    {
        var mock = new MockActiveDirectoryConnector(ConnectorSettings.Default, ledger, "DC=corp,DC=test");
        mock.AddContainer("Users");
        mock.AddGroup(group["CN=".Length..group.IndexOf(',', StringComparison.Ordinal)], mock.AddContainer("Groups"));
        return mock;
    }

    /// <summary>A stored step as the runner hands it to a target.</summary>
    private static TargetStep StepOf(ProvisioningOperation o) => new(
        o.Id, o.Action, o.TargetType, o.TargetId, o.RelatedType, o.RelatedId,
        System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string?>>(o.Attributes) ?? []);

    /// <summary>A mock directory over the durable ledger, whose stored record of one operation is damaged (DL-108).</summary>
    private static MockActiveDirectoryConnector DurableMock(string group, Guid damaged, out ServiceProvider services)
    {
        services = new ServiceCollection().AddSingleton<IProvisioningLedger>(new SelectiveLedger(damaged)).BuildServiceProvider();
        var mock = new MockActiveDirectoryConnector(
            ConnectorSettings.Default, new DurableOperationLedger(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, TestLedgerKeys.Keyring), "DC=corp,DC=test");
        mock.AddContainer("Users");
        mock.AddGroup(group["CN=".Length..group.IndexOf(',', StringComparison.Ordinal)], mock.AddContainer("Groups"));
        return mock;
    }

    /// <summary>The payload of the item's one Failed audit record; no step was retried with the damage code.</summary>
    private async Task<IReadOnlyDictionary<string, string?>> FinalAuditAsync(Guid item)
    {
        await using var audit = TestSupport.CreateAudit(db.Provider, db.AuditAppConnectionString);
        var trail = await TestAudit.Trail(audit).ForTargetAsync(ProvisioningAuditActions.Target, item.ToString(), 100, Ct);
        trail.ShouldNotContain(a => a.Action == ProvisioningAuditActions.StepRetry && a.Payload.ContainsKey("code") && a.Payload["code"] == ProvisioningRunner.LedgerDamaged,
            "a damaged step is never retried");
        return trail.Single(a => a.Action == ProvisioningAuditActions.Failed).Payload;
    }

    /// <summary>The check that refuses a failed ledger row, by its own error: not any database error (DL-107).</summary>
    private void ShouldBeLedgerValuesCheck(Exception exception)
    {
        switch (exception.GetBaseException())
        {
            case SqlException sql when IsSqlServer:
                sql.ShouldSatisfyAllConditions(e => e.Number.ShouldBe(547), e => e.Message.ShouldContain("CK_OperationLedger_Values"));
                break;
            case PostgresException postgres when !IsSqlServer:
                postgres.ShouldSatisfyAllConditions(e => e.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation), e => e.ConstraintName.ShouldBe("ck_operation_ledger_values"));
                break;
            default:
                throw new ShouldAssertException($"Expected the ledger's values check, got {exception.GetBaseException().GetType().Name}.");
        }
    }

    /// <summary>A durable ledger store that holds one stored failure for every operation: a record the SDK never writes.</summary>
    private sealed class DamagedLedger : IProvisioningLedger
    {
        public Task<OperationLedgerRecord?> FindAsync(Guid operationId, CancellationToken cancellationToken) =>
            Task.FromResult<OperationLedgerRecord?>(OperationLedgerRecord.Create(operationId, new string('c', 64), nameof(OperationStatus.Failed), ResultCodes.RateLimited, TestLedgerKeys.ActiveId, TestLedgerKeys.Sign(operationId, new string('c', 64), nameof(OperationStatus.Failed), ResultCodes.RateLimited), DateTimeOffset.UtcNow));

        public Task RecordAsync(OperationLedgerRecord record, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Nothing is recorded after a damaged record.");
    }

    /// <summary>A durable ledger store that keeps what is recorded, but holds a stored failure for one operation (DL-108).</summary>
    private sealed class SelectiveLedger(Guid damaged) : IProvisioningLedger
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, OperationLedgerRecord> _records = new();

        public Task<OperationLedgerRecord?> FindAsync(Guid operationId, CancellationToken cancellationToken) =>
            Task.FromResult(operationId == damaged
                ? OperationLedgerRecord.Create(operationId, new string('c', 64), nameof(OperationStatus.Failed), ResultCodes.RateLimited, TestLedgerKeys.ActiveId, TestLedgerKeys.Sign(operationId, new string('c', 64), nameof(OperationStatus.Failed), ResultCodes.RateLimited), DateTimeOffset.UtcNow)
                : _records.GetValueOrDefault(operationId));

        public Task RecordAsync(OperationLedgerRecord record, CancellationToken cancellationToken)
        {
            _records.TryAdd(record.OperationId, record);
            return Task.CompletedTask;
        }
    }

    /// <summary>A target whose writes and reads are answered by callbacks (by default: applied, and matching); counts them.</summary>
    private sealed class StepProbeTarget(
        Func<TargetStep, Task<StepResult>>? onRun = null, Func<TargetStep, Task<bool?>>? onRead = null, Func<Task<bool?>>? onExists = null) : IProvisioningTarget
    {
        public int Reads { get; private set; }

        public int Removes { get; private set; }

        public Task<StepResult> RunAsync(TargetStep operation, CancellationToken cancellationToken)
        {
            if (operation.Action == ProvisioningPlanner.EntitlementRemove)
            {
                Removes++;
            }

            return onRun?.Invoke(operation) ?? Task.FromResult(new StepResult(StepStatus.Done, ProvisioningPlanner.Applied));
        }

        public Task<bool?> VerifyAsync(TargetStep operation, CancellationToken cancellationToken)
        {
            Reads++;
            return onRead?.Invoke(operation) ?? Task.FromResult<bool?>(true);
        }

        public Task<bool?> ExistsAsync(string objectType, string id, CancellationToken cancellationToken) =>
            onExists?.Invoke() ?? Task.FromResult<bool?>(true);
    }
}
