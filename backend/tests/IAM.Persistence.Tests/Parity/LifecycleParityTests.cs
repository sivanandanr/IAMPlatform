using System.Globalization;
using System.Text;
using IAM.BuildingBlocks.Persistence;
using IAM.BuildingBlocks.Security;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Audit.Infrastructure;
using IAM.Modules.Identity.Application.Attributes;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Identity.Infrastructure;
using IAM.Modules.Identity.Infrastructure.Attributes;
using IAM.Modules.Identity.Infrastructure.People;
using IAM.Modules.Identity.Infrastructure.Persistence;
using IAM.Modules.Lifecycle.Application.HrEvents;
using IAM.Modules.Lifecycle.Contracts;
using IAM.Modules.Lifecycle.Domain.HrEvents;
using IAM.Modules.Lifecycle.Infrastructure;
using IAM.Modules.Lifecycle.Infrastructure.HrEvents;
using IAM.Modules.Lifecycle.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;

namespace IAM.Persistence.Tests.Parity;

/// <summary>
/// Stage 10 slice 1 (DL-111 and its re-review) on a real database: a joiner from the mock HR source becomes a person with their
/// attributes, through Identity's contract, with the event, its audit trail and its outbox message under one correlation id; repeats,
/// older events and every refusal change nothing; a crash between Identity's save and Lifecycle's decision never splits the two; and
/// the database guards the event log, the person key, the history and Identity's answers. Values and ids in these tests use letters
/// that can't appear in a hex hash or GUID, so "not found in the audit" never passes or fails by chance.
/// </summary>
[Collection(ParityDatabaseGroup.Name)]
[Trait("Category", "DatabaseParity")]
public sealed partial class LifecycleParityTests(ParityDatabase db) : IDisposable
{
    private const string Author = "catalog-admin";
    private const string Checker = "catalog-checker";

    private readonly string _directory = Directory.CreateTempSubdirectory("iam-mock-hr-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private bool IsSqlServer => db.Provider == DatabaseProvider.SqlServer;

    [Fact]
    public void TheLifecycleMigrationsApplyOnceAndThenFindNothingToDo()
    {
        db.LifecycleFirstRunApplied.ShouldContain(m => m.EndsWith("_HrEvents", StringComparison.Ordinal));
        db.LifecycleSecondRunPending.ShouldBeEmpty();
    }

    [Fact]
    public async Task AJoinerBecomesAPersonWithTheirAttributesUnderOneCorrelation()
    {
        var source = NewSource();
        var company = await PublishAsync(source, "company_code", "Code", "Internal", 8);
        var grade = await PublishAsync(source, "job_grade", "Integer", "Public", null);
        await WriteAsync(source, Joiner("e-1", "0012QX", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0Q10Z"), (grade, "7")));

        var pass = await RunAsync(source);
        pass.ShouldSatisfyAllConditions(p => p.Read.ShouldBe(1), p => p.Recorded.ShouldBe(1), p => p.Rejected.ShouldBe(0), p => p.Failures.ShouldBeEmpty());

        var hrEvent = await EventAsync(source, "e-1");
        hrEvent.ShouldSatisfyAllConditions(
            e => e.State.ShouldBe(HrEventState.Recorded), e => e.PersonId.ShouldNotBeNull(), e => e.Code.ShouldBeNull(),
            e => e.EmployeeId.ShouldBe("0012QX", "the employee id is kept exactly"));
        var person = (await PersonAsync(hrEvent.PersonId!.Value)).ShouldNotBeNull();
        person.ShouldSatisfyAllConditions(
            p => p.EmployeeId.ShouldBe("0012QX"), p => p.Source.ShouldBe(source), p => p.StartDate.ShouldBe(new DateOnly(2026, 12, 1)),
            p => p.LastSourceEventId.ShouldBe("e-1"));
        person.Values.Select(v => (v.Key, v.Value)).ShouldBe([(company, "0Q10Z"), (grade, "7")], "leading zeros stay; values in key order");
        person.Values.ShouldAllBe(v => v.SynchronizedAtUtc > DateTimeOffset.UtcNow.AddMinutes(-5));
        (await AppliedAsync(source, "e-1")).ShouldBe(new AppliedHrEvent(JoinerOutcomes.Recorded, person.PersonId, hrEvent.ContentHash));

        // One correlation id from the event through Identity's audit record to the outbox message, which carries ids only.
        var key = $"lifecycle.joiner.recorded:{hrEvent.Id:D}";
        (await ScalarAsync($"SELECT {Col("CorrelationId")} FROM {Lifecycle("OutboxMessage")} WHERE {Col("IdempotencyKey")} = '{key}'")).ShouldBe(hrEvent.CorrelationId);
        (await ScalarAsync($"SELECT {Col("Type")} FROM {Lifecycle("OutboxMessage")} WHERE {Col("IdempotencyKey")} = '{key}'")).ShouldBe(JoinerRecorded.MessageType);
        var payload = (await ScalarAsync($"SELECT {Col("Payload")} FROM {Lifecycle("OutboxMessage")} WHERE {Col("IdempotencyKey")} = '{key}'")).ShouldNotBeNull();
        payload.ShouldSatisfyAllConditions(p => p.ShouldNotContain("2026-12-01"), p => p.ShouldNotContain("startDate", Case.Insensitive));
        (await AuditAsync(hrEvent.CorrelationId)).ShouldBe([HrEventAuditActions.Recorded, PersonAuditActions.JoinerRecorded], ignoreOrder: true);

        // No audit record, and no outbox message, holds the employee id or a value.
        foreach (var secret in new[] { "0012QX", "0Q10Z" })
        {
            (await CountAsync($"SELECT COUNT(*) FROM {AuditTable} WHERE {Col("CorrelationId")} = '{hrEvent.CorrelationId}' AND {Col("PayloadCanonical")} LIKE '%{secret}%'")).ShouldBe(0, secret);
            payload.ShouldNotContain(secret);
        }

        // The next pass finds it decided and does nothing more.
        (await RunAsync(source)).ShouldSatisfyAllConditions(p => p.Recorded.ShouldBe(0), p => p.Rejected.ShouldBe(0), p => p.Deferred.ShouldBe(0));
        (await CountAsync($"SELECT COUNT(*) FROM {Identity("PersonAttributeHistory")} WHERE {Col("PersonId")} = '{person.PersonId}'")).ShouldBe(2);
    }

    [Fact]
    public async Task ALaterEventUpdatesThePersonKeepsTheHistoryAndAnOlderOneChangesNothing()
    {
        var source = NewSource();
        var company = await PublishAsync(source, "company_code", "Code", "Internal", 8);
        var unit = await PublishAsync(source, "org_unit", "Code", "Internal", 16);
        await WriteAsync(source, Joiner("e-1", "042", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0100"), (unit, "U-1")));
        await RunAsync(source);

        // The source moves the person and stops sending the org unit; an older event comes in late.
        await WriteAsync(
            source,
            Joiner("e-1", "042", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0100"), (unit, "U-1")),
            Joiner("e-3", "042", "2026-12-02", "2026-11-29T10:00:00Z", (company, "0200")),
            Joiner("e-2", "042", "2026-12-05", "2026-11-29T09:00:00Z", (company, "0900")));
        var pass = await RunAsync(source);
        pass.ShouldSatisfyAllConditions(p => p.Recorded.ShouldBe(2, "e-2 then e-3, oldest first"), p => p.Superseded.ShouldBe(0));

        var person = (await PersonAsync((await EventAsync(source, "e-3")).PersonId!.Value)).ShouldNotBeNull();
        person.ShouldSatisfyAllConditions(p => p.LastSourceEventId.ShouldBe("e-3"), p => p.StartDate.ShouldBe(new DateOnly(2026, 12, 2)));
        person.Values.Select(v => (v.Key, v.Value)).ShouldBe([(company, "0200")], "what the source stopped sending is removed");
        (await CountAsync($"SELECT COUNT(*) FROM {Identity("PersonAttributeHistory")} WHERE {Col("PersonId")} = '{person.PersonId}' AND {Col("Value")} IS NULL")).ShouldBe(1, "the removal is kept");
        (await CountAsync($"SELECT COUNT(*) FROM {Identity("PersonAttributeHistory")} WHERE {Col("PersonId")} = '{person.PersonId}'")).ShouldBe(5);

        // An event older than the one the person holds is superseded, changes nothing, and is answered the same way again.
        await WriteAsync(source, Joiner("e-0", "042", "2026-11-01", "2026-11-28T08:00:00Z", (company, "0001")));
        (await RunAsync(source)).Superseded.ShouldBe(1);
        (await EventAsync(source, "e-0")).ShouldSatisfyAllConditions(e => e.State.ShouldBe(HrEventState.Superseded), e => e.PersonId.ShouldBe(person.PersonId));
        (await AppliedAsync(source, "e-0"))!.Status.ShouldBe(JoinerOutcomes.Superseded);
        (await PersonAsync(person.PersonId))!.Values.Single().Value.ShouldBe("0200");
    }

    [Fact]
    public async Task ANullValueClearsTheFieldAndKeepsTheRemoval()
    {
        var source = NewSource();
        var company = await PublishAsync(source, "company_code", "Code", "Internal", 8);
        var unit = await PublishAsync(source, "org_unit", "Code", "Internal", 16);
        await WriteAsync(source, Joiner("n-1", "077", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0100"), (unit, "U-1")));
        await RunAsync(source);
        await WriteAsync(source, $$"""{ "eventId": "n-2", "kind": "Joiner", "employeeId": "077", "startDate": "2026-12-01", "effectiveAtUtc": "2026-11-29T09:00:00Z", "attributes": { "{{company}}": "0100", "{{unit}}": null } }""");

        (await RunAsync(source)).Recorded.ShouldBe(1);
        var person = (await PersonAsync((await EventAsync(source, "n-2")).PersonId!.Value)).ShouldNotBeNull();
        person.Values.Select(v => v.Key).ShouldBe([company], "the cleared field is gone");
        (await CountAsync($"SELECT COUNT(*) FROM {Identity("PersonAttributeHistory")} WHERE {Col("PersonId")} = '{person.PersonId}' AND {Col("Value")} IS NULL AND {Col("SourceEventId")} = 'n-2'")).ShouldBe(1);
    }

    [Fact]
    public async Task EveryRefusalIsAuditedWithItsCodeAndChangesNoPerson()
    {
        var source = NewSource();
        var company = await PublishAsync(source, "company_code", "Code", "Internal", 4);
        var title = await PublishAsync(source, "job_title", "Text", "Internal", 40);
        var other = await PublishAsync("other_hr", "cost_center", "Code", "Internal", 8);
        var orgOnly = await PublishAsync(source, "region_code", "Code", "Internal", 8, scope: "Organization");
        var secret = await PublishAsync(source, "home_city", "Code", "Confidential", 32);
        var draftOnly = await RegisterAsync(source, "draft_code", "Code", "Internal", 8);
        var cases = new (string EventId, string Json, string Code)[]
        {
            ("r-unknown", Joiner("r-unknown", "1001", "2026-12-01", "2026-11-29T08:00:00Z", ("no_such_attribute", "X")), JoinerCodes.UnknownAttribute),
            ("r-draft", Joiner("r-draft", "1002", "2026-12-01", "2026-11-29T08:00:00Z", (draftOnly, "X")), JoinerCodes.UnknownAttribute),
            ("r-source", Joiner("r-source", "1003", "2026-12-01", "2026-11-29T08:00:00Z", (other, "X")), JoinerCodes.NotFromSource),
            ("r-scope", Joiner("r-scope", "1004", "2026-12-01", "2026-11-29T08:00:00Z", (orgOnly, "X")), JoinerCodes.NotPersonAttribute),
            ("r-secret", Joiner("r-secret", "1005", "2026-12-01", "2026-11-29T08:00:00Z", (secret, "OSLO")), JoinerCodes.SensitiveAttribute),
            ("r-value", Joiner("r-value", "1006", "2026-12-01", "2026-11-29T08:00:00Z", (company, "TOO-LONG")), JoinerCodes.InvalidValue),
            ("r-blank", Joiner("r-blank", "1012", "2026-12-01", "2026-11-29T08:00:00Z", (title, "   ")), JoinerCodes.InvalidValue),
            ("r-employee", Joiner("r-employee", "10 07", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0100")), JoinerCodes.InvalidEmployeeId),
            ("r-date", Joiner("r-date", "1008", "1900-01-01", "2026-11-29T08:00:00Z", (company, "0100")), JoinerCodes.InvalidDates),
            ("r-field", """{ "eventId": "r-field", "kind": "Joiner", "employeeId": "1009", "startDate": "2026-12-01", "effectiveAtUtc": "2026-11-29T08:00:00Z", "isAdmin": "true" }""", HrEventRules.MalformedEvent),
            ("r-kind", """{ "eventId": "r-kind", "kind": "Leaver", "employeeId": "1010", "startDate": "2026-12-01", "effectiveAtUtc": "2026-11-29T08:00:00Z" }""", HrEventRules.UnsupportedKind),
            ("r-missing", """{ "eventId": "r-missing", "kind": "Joiner", "startDate": "2026-12-01", "effectiveAtUtc": "2026-11-29T08:00:00Z" }""", HrEventRules.MalformedEvent),
            ("r-twice", Joiner("r-twice", "1013", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0100")), HrEventRules.DuplicateEventId),
        };
        await WriteAsync(source, [.. cases.Select(c => c.Json), Joiner("r-twice", "1014", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0200"))]);

        var pass = await RunAsync(source);
        pass.ShouldSatisfyAllConditions(p => p.Rejected.ShouldBe(cases.Length), p => p.Recorded.ShouldBe(0), p => p.Failures.ShouldBeEmpty(), p => p.Deferred.ShouldBe(0));
        foreach (var (eventId, _, code) in cases)
        {
            var hrEvent = await EventAsync(source, eventId);
            hrEvent.ShouldSatisfyAllConditions(e => e.State.ShouldBe(HrEventState.Rejected, eventId), e => e.Code.ShouldBe(code, eventId), e => e.PersonId.ShouldBeNull(eventId));
            (await AuditAsync(hrEvent.CorrelationId)).ShouldBe([HrEventAuditActions.Rejected], eventId);
            (await CountAsync($"SELECT COUNT(*) FROM {AuditTable} WHERE {Col("CorrelationId")} = '{hrEvent.CorrelationId}' AND {Col("Outcome")} = 'Denied'")).ShouldBe(1, eventId);
        }

        (await EventAsync(source, "r-employee")).EmployeeId.ShouldBeNull("an employee id that isn't valid is never stored");
        (await CountAsync($"SELECT COUNT(*) FROM {Identity("Person")} WHERE {Col("Source")} = '{source}'")).ShouldBe(0, "no refusal creates a person");
        (await CountAsync($"SELECT COUNT(*) FROM {AuditTable} WHERE {Col("PayloadCanonical")} LIKE '%OSLO%'")).ShouldBe(0, "a refused value is never audited");
    }

    [Fact]
    public async Task ACrashAfterIdentitySavedIsDecidedFromWhatIdentityDid()
    {
        var source = NewSource();
        var company = await PublishAsync(source, "company_code", "Code", "Internal", 8);

        // Identity records the person, then the worker dies before Lifecycle decides: the event stays received.
        await WriteAsync(source, Joiner("k-1", "5001", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0Q10Z")));
        (await RunAsync(source, crashAfterIdentity: true)).Failures.ShouldContainKey(nameof(SimulatedCrashException));
        (await EventAsync(source, "k-1")).State.ShouldBe(HrEventState.Received);
        var applied = (await AppliedAsync(source, "k-1")).ShouldNotBeNull();

        // The next pass asks again and hears the same answer: recorded once, one outbox message, one answer kept.
        (await RunAsync(source)).Recorded.ShouldBe(1);
        var hrEvent = await EventAsync(source, "k-1");
        hrEvent.ShouldSatisfyAllConditions(e => e.State.ShouldBe(HrEventState.Recorded), e => e.PersonId.ShouldBe(applied.PersonId));
        (await CountAsync($"SELECT COUNT(*) FROM {Lifecycle("OutboxMessage")} WHERE {Col("IdempotencyKey")} = 'lifecycle.joiner.recorded:{hrEvent.Id:D}'")).ShouldBe(1);
        (await CountAsync($"SELECT COUNT(*) FROM {Identity("PersonEvent")} WHERE {Col("Source")} = '{source}' AND {Col("SourceEventId")} = 'k-1'")).ShouldBe(1);

        // The same crash, and then the source sends other content under that id: what Identity applied is what is recorded.
        await WriteAsync(source, Joiner("k-2", "5002", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0Q20Z")));
        await RunAsync(source, crashAfterIdentity: true);
        await WriteAsync(source, Joiner("k-2", "5002", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0Q99Z")));
        (await RunAsync(source)).Recorded.ShouldBe(1);
        var second = await EventAsync(source, "k-2");
        second.State.ShouldBe(HrEventState.Recorded);
        (await PersonAsync(second.PersonId!.Value))!.Values.Single().Value.ShouldBe("0Q20Z", "the content Identity applied, never the changed one");

        // Identity itself refuses an answered event id asked again with another content hash.
        await using var provider = Services(source);
        using var scope = provider.CreateScope();
        var joiner = new HrJoiner(source, "k-1", "5001", new DateOnly(2026, 12, 1), new DateTimeOffset(2026, 11, 29, 8, 0, 0, TimeSpan.Zero),
            new Dictionary<string, string?> { [company] = "0Q10Z" }, new string('e', 64), new string('c', 32));
        (await scope.ServiceProvider.GetRequiredService<IPersonRegistry>().RecordJoinerAsync(joiner, Ct)).ShouldBe(JoinerOutcome.Rejected(JoinerCodes.ContentChanged));
    }

    [Fact]
    public async Task OtherContentUnderAnIdIdentityNeverAppliedIsRefused()
    {
        var source = NewSource();
        var company = await PublishAsync(source, "company_code", "Code", "Internal", 8);

        // Received, then Identity failed before saving anything; the source then sends other content under the same id.
        await WriteAsync(source, Joiner("c-1", "8001", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0Q10Z")));
        await RunAsync(source, registry: new FailingRegistry());
        (await EventAsync(source, "c-1")).State.ShouldBe(HrEventState.Received);
        await WriteAsync(source, Joiner("c-1", "8001", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0Q99Z")));

        (await RunAsync(source)).Rejected.ShouldBe(1);
        (await EventAsync(source, "c-1")).ShouldSatisfyAllConditions(e => e.State.ShouldBe(HrEventState.Rejected), e => e.Code.ShouldBe(HrEventRules.ContentChanged));
        (await CountAsync($"SELECT COUNT(*) FROM {Identity("Person")} WHERE {Col("Source")} = '{source}'")).ShouldBe(0, "the changed content is never taken");
    }

    [Fact]
    public async Task AnEventTheSourceDropsIsSweptFromIdentitysAnswerOrWithdrawn()
    {
        var source = NewSource();
        var company = await PublishAsync(source, "company_code", "Code", "Internal", 8);

        // s-1: Identity applied it, then the worker crashed. s-2: Identity never saw it. Then both vanish from the source.
        await WriteAsync(source, Joiner("s-1", "6001", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0100")));
        await RunAsync(source, crashAfterIdentity: true);
        await WriteAsync(source, Joiner("s-2", "6002", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0100")));
        (await RunAsync(source, registry: new FailingRegistry())).Failures.ShouldContainKey(nameof(DbUpdateException), "a database error that isn't a race is a failure, never a quiet deferral");
        await WriteAsync(source);

        (await RunAsync(source)).Recorded.ShouldBe(0, "not yet stale: received less than two intervals ago");
        var pass = await RunAsync(source, clock: new ShiftedClock(TimeSpan.FromMinutes(4)));
        pass.ShouldSatisfyAllConditions(p => p.Recorded.ShouldBe(1), p => p.Rejected.ShouldBe(1));
        (await EventAsync(source, "s-1")).ShouldSatisfyAllConditions(e => e.State.ShouldBe(HrEventState.Recorded), e => e.PersonId.ShouldNotBeNull());
        (await EventAsync(source, "s-2")).ShouldSatisfyAllConditions(e => e.State.ShouldBe(HrEventState.Rejected), e => e.Code.ShouldBe(HrEventRules.Withdrawn));
    }

    [Fact]
    public async Task TwoPassesOnTheSameEventDecideItOnce()
    {
        var source = NewSource();
        var company = await PublishAsync(source, "company_code", "Code", "Internal", 8);
        var hrEvent = new HrSourceEvent("p-1", "Joiner", "7001", new DateOnly(2026, 12, 1), new DateTimeOffset(2026, 11, 29, 8, 0, 0, TimeSpan.Zero),
            new Dictionary<string, string?> { [company] = "0100" }, null);
        await using var provider = Services(source);

        async Task<HrEventResult?> ProcessAsync()
        {
            using var scope = provider.CreateScope();
            try
            {
                return await scope.ServiceProvider.GetRequiredService<IHrEventProcessor>().ProcessAsync(source, hrEvent, Ct);
            }
            catch (DbUpdateException)
            {
                // A deadlock victim on SQL Server: the pass counts the failure and the next one tries again.
                return null;
            }
        }

        var results = (await Task.WhenAll(ProcessAsync(), ProcessAsync(), ProcessAsync())).ToList();
        results.Add(await ProcessAsync());
        results.Count(r => r == HrEventResult.Recorded).ShouldBe(1, string.Join(",", results));
        results.ShouldAllBe(r => r == null || r == HrEventResult.Recorded || r == HrEventResult.Deferred || r == HrEventResult.AlreadyDecided);
        var stored = await EventAsync(source, "p-1");
        (await CountAsync($"SELECT COUNT(*) FROM {Lifecycle("OutboxMessage")} WHERE {Col("IdempotencyKey")} = 'lifecycle.joiner.recorded:{stored.Id:D}'")).ShouldBe(1);
        (await CountAsync($"SELECT COUNT(*) FROM {Identity("Person")} WHERE {Col("Source")} = '{source}'")).ShouldBe(1);
    }

    [Fact]
    public async Task TheDatabaseGuardsTheEventLogThePersonKeyTheHistoryAndIdentitysAnswers()
    {
        var source = NewSource();
        var company = await PublishAsync(source, "company_code", "Code", "Internal", 8);
        await WriteAsync(source, Joiner("g-1", "3001", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0100")));
        await RunAsync(source);
        var hrEvent = await EventAsync(source, "g-1");
        var person = hrEvent.PersonId!.Value;

        foreach (var sql in new[]
        {
            $"UPDATE {Lifecycle("HrEvent")} SET {Col("DecidedAtUtc")} = {(IsSqlServer ? "SYSDATETIMEOFFSET()" : "now()")} WHERE {Col("Id")} = '{hrEvent.Id}'",
            $"UPDATE {Lifecycle("HrEvent")} SET {Col("State")} = 'Received', {Col("PersonId")} = NULL, {Col("DecidedAtUtc")} = NULL WHERE {Col("Id")} = '{hrEvent.Id}'",
            $"DELETE FROM {Lifecycle("HrEvent")} WHERE {Col("Id")} = '{hrEvent.Id}'",
            $"UPDATE {Lifecycle("OutboxMessage")} SET {Col("Payload")} = '{{}}' WHERE {Col("IdempotencyKey")} = 'lifecycle.joiner.recorded:{hrEvent.Id:D}'",
            $"DELETE FROM {Lifecycle("OutboxMessage")} WHERE {Col("IdempotencyKey")} = 'lifecycle.joiner.recorded:{hrEvent.Id:D}'",
        })
        {
            ShouldBeGuard(await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.LifecycleAppConnectionString, sql, Ct), sql), null);
        }

        foreach (var sql in new[]
        {
            $"UPDATE {Identity("Person")} SET {Col("EmployeeId")} = '9999' WHERE {Col("Id")} = '{person}'",
            $"UPDATE {Identity("Person")} SET {Col("Source")} = 'other_hr' WHERE {Col("Id")} = '{person}'",
            $"UPDATE {Identity("Person")} SET {Col("LastEffectiveAtUtc")} = {(IsSqlServer ? "DATEADD(day, -1, [LastEffectiveAtUtc])" : "last_effective_at_utc - interval '1 day'")} WHERE {Col("Id")} = '{person}'",
            $"UPDATE {Identity("PersonAttributeHistory")} SET {Col("Value")} = '0999' WHERE {Col("PersonId")} = '{person}'",
            $"DELETE FROM {Identity("PersonAttributeHistory")} WHERE {Col("PersonId")} = '{person}'",
            $"UPDATE {Identity("PersonEvent")} SET {Col("ContentHash")} = '{new string('f', 64)}' WHERE {Col("PersonId")} = '{person}'",
            $"DELETE FROM {Identity("PersonEvent")} WHERE {Col("PersonId")} = '{person}'",
        })
        {
            ShouldBeGuard(await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.IdentityAppConnectionString, sql, Ct), sql), null);
        }

        // Deleting a person: SQL Server's foreign keys refuse it before the trigger; either way the person stays.
        await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.IdentityAppConnectionString, $"DELETE FROM {Identity("Person")} WHERE {Col("Id")} = '{person}'", Ct));
        (await CountAsync($"SELECT COUNT(*) FROM {Identity("Person")} WHERE {Col("Id")} = '{person}'")).ShouldBe(1);

        // Shape checks, and an event inserted already decided.
        var now = IsSqlServer ? "SYSDATETIMEOFFSET()" : "now()";
        var audit = $"{Col("CreatedAtUtc")}, {Col("CreatedBy")}, {Col("ModifiedAtUtc")}, {Col("ModifiedBy")}, {Col("Version")}";
        var auditValues = $"{now}, 'mallory', {now}, 'mallory', 1";
        string Event(Guid id, string employee, string state, string person = "NULL", string decided = "NULL") =>
            $"INSERT INTO {Lifecycle("HrEvent")} ({Col("Id")}, {Col("Source")}, {Col("SourceEventId")}, {Col("Kind")}, {Col("EmployeeId")}, {Col("ContentHash")}, {Col("State")}, {Col("PersonId")}, {Col("DecidedAtUtc")}, {Col("CorrelationId")}, {Col("ReceivedAtUtc")}, {audit}) "
            + $"VALUES ('{id}', '{source}', 'x-{Guid.NewGuid():N}', 'Joiner', {employee}, '{new string('a', 64)}', '{state}', {person}, {decided}, '{new string('b', 32)}', {now}, {auditValues})";

        // An event inserted already decided: the trigger refuses it (on PostgreSQL it runs before the CHECKs, on SQL Server after them).
        foreach (var (sql, check) in new[]
        {
            (Event(Guid.CreateVersion7(), "'30 02'", "Received"), "CK_HrEvent_Shape"),
            (Event(Guid.CreateVersion7(), "'3007'", "Recorded", $"'{person}'", now), null),
        })
        {
            ShouldBeGuard(await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.LifecycleAppConnectionString, sql, Ct), sql), check);
        }

        // A received event given a malformed decision: the trigger allows deciding a received event, so the CHECK refuses it on both engines.
        var received = Guid.CreateVersion7();
        await db.ExecuteAsync(db.LifecycleAppConnectionString, Event(received, "'3003'", "Received"), Ct);
        foreach (var set in new[]
        {
            $"{Col("State")} = 'Recorded', {Col("DecidedAtUtc")} = {now}",
            $"{Col("State")} = 'Forged', {Col("DecidedAtUtc")} = {now}",
            $"{Col("State")} = 'Superseded', {Col("DecidedAtUtc")} = {now}",
        })
        {
            var sql = $"UPDATE {Lifecycle("HrEvent")} SET {set} WHERE {Col("Id")} = '{received}'";
            ShouldBeGuard(await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.LifecycleAppConnectionString, sql, Ct), sql), "CK_HrEvent_Decision");
        }

        var personSql = $"INSERT INTO {Identity("Person")} ({Col("Id")}, {Col("Source")}, {Col("EmployeeId")}, {Col("StartDate")}, {Col("LastEffectiveAtUtc")}, {Col("LastSourceEventId")}, {audit}) "
            + $"VALUES ('{Guid.CreateVersion7()}', '{source}', '30 05', '2026-12-01', {now}, 'x-1', {auditValues})";
        ShouldBeGuard(await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.IdentityAppConnectionString, personSql, Ct), personSql), "CK_Person_Shape");

        var definition = await DefinitionIdAsync(company);
        var version = await ScalarAsync($"SELECT {Col("AttributeVersionId")} FROM {Identity("PersonAttributeValue")} WHERE {Col("PersonId")} = '{person}'");
        var blankSql = $"UPDATE {Identity("PersonAttributeValue")} SET {Col("Value")} = '   ' WHERE {Col("PersonId")} = '{person}' AND {Col("AttributeDefinitionId")} = '{definition}' AND {Col("AttributeVersionId")} = '{version}'";
        ShouldBeGuard(await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.IdentityAppConnectionString, blankSql, Ct), blankSql), "CK_PersonAttributeValue_Shape");
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    // ---- Helpers ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// The refusal is the guard meant for it, never some other error (a missing grant, a typo): a CHECK by name, or one of this slice's
    /// triggers (SQL Server error 51600 to 51617; PostgreSQL's raised exception naming DL-111, DL-113 or DL-076).
    /// </summary>
    private void ShouldBeGuard(Exception exception, string? check)
    {
        switch (exception.GetBaseException())
        {
            case SqlException sql when IsSqlServer && check is not null:
                sql.ShouldSatisfyAllConditions(e => e.Number.ShouldBe(547), e => e.Message.ShouldContain(check));
                break;
            case SqlException sql when IsSqlServer:
                sql.Number.ShouldBeInRange(51600, 51617, sql.Message);
                break;
            case PostgresException postgres when !IsSqlServer && check is not null:
                postgres.ShouldSatisfyAllConditions(e => e.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation), e => e.ConstraintName.ShouldBe(PostgresNames[check]));
                break;
            case PostgresException postgres when !IsSqlServer:
                postgres.ShouldSatisfyAllConditions(e => e.SqlState.ShouldBe(PostgresErrorCodes.RaiseException), e => e.MessageText.ShouldMatch(@"\(DL-(111|113|076)\)"));
                break;
            default:
                throw new ShouldAssertException($"Expected a DL-111 guard, got {exception.GetBaseException().GetType().Name}: {exception.GetBaseException().Message}");
        }
    }

    private static readonly Dictionary<string, string> PostgresNames = new(StringComparer.Ordinal)
    {
        ["CK_HrEvent_Shape"] = "ck_hr_event_shape",
        ["CK_HrEvent_Decision"] = "ck_hr_event_decision",
        ["CK_Person_Shape"] = "ck_person_shape",
        ["CK_PersonAttributeValue_Shape"] = "ck_person_attribute_value_shape",
    };

    private static string NewSource() => $"mock_hr_{Guid.NewGuid().ToString("N")[..8]}";

    private static string Joiner(string eventId, string employeeId, string startDate, string effectiveAtUtc, params (string Key, string Value)[] attributes) =>
        $$"""{ "eventId": "{{eventId}}", "kind": "Joiner", "employeeId": "{{employeeId}}", "startDate": "{{startDate}}", "effectiveAtUtc": "{{effectiveAtUtc}}", "attributes": { {{string.Join(", ", attributes.Select(a => $"\"{a.Key}\": \"{a.Value}\""))}} } }""";

    private async Task WriteAsync(string source, params string[] events) =>
        await File.WriteAllTextAsync(PathFor(source), $"{{ \"events\": [ {string.Join(", ", events)} ] }}", Encoding.UTF8, Ct);

    private string PathFor(string source) => Path.Combine(_directory, $"{source}.json");

    private async Task<HrSyncPass> RunAsync(string source, bool crashAfterIdentity = false, IPersonRegistry? registry = null, TimeProvider? clock = null, HrHashKeyring? keys = null)
    {
        await using var provider = Services(source, registry, crashAfterIdentity, clock, keys);
        return await provider.GetRequiredService<HrSync>().RunOnceAsync(Ct);
    }

    /// <summary>The worker's composition with the parity logins: lifecycle and identity, each its own.</summary>
    private ServiceProvider Services(string source, IPersonRegistry? registry = null, bool crashAfterIdentity = false, TimeProvider? clock = null, HrHashKeyring? keys = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(keys ?? Keys);
        if (clock is not null)
        {
            services.AddSingleton(clock);
        }

        services.AddSingleton<IIamDatabaseProvider>(TestSupport.ProviderFor(db.Provider));
        services.AddSingleton<IIamConnectionStrings>(new Logins(db));
        services.AddSingleton<IAuditActorAccessor>(new FixedActor("system:hr-sync"));
        services.AddSingleton<IPermissionEvaluator>(new NoPermissions());
        services.AddAuditInfrastructure(TestAudit.Configuration);
        services.AddIdentityInfrastructure();
        services.AddLifecycleInfrastructure();
        services.AddMockHrSync(MockHrSettings.Create(source, PathFor(source)), HrSyncSettings.Create(null, null));
        if (registry is not null)
        {
            services.AddScoped(_ => registry);
        }
        else if (crashAfterIdentity)
        {
            services.AddScoped<IPersonRegistry>(sp => new CrashAfterSave(sp.GetRequiredService<PersonRegistry>()));
        }

        return services.BuildServiceProvider();
    }

    private async Task<string> PublishAsync(string source, string prefix, string type, string sensitivity, int? maxLength, string scope = "Beneficiary")
    {
        var key = await RegisterAsync(source, prefix, type, sensitivity, maxLength, scope);
        var definition = await DefinitionIdAsync(key);
        AttributePublishRequestView proposed;
        await using (var author = Catalog(Author))
        {
            proposed = await author.Service.ProposePublishAsync(definition, "Publish", Ct);
        }

        await using (var checker = Catalog(Checker))
        {
            await checker.Service.ApprovePublishAsync(proposed.Id, proposed.ContentHash, null, Ct);
        }

        return key;
    }

    private async Task<string> RegisterAsync(string source, string prefix, string type, string sensitivity, int? maxLength, string scope = "Beneficiary")
    {
        var key = $"{prefix}_{Guid.NewGuid().ToString("N")[..8]}";
        await using var author = Catalog(Author);
        await author.Service.RegisterAsync(new RegisterAttributeRequest(key, new AttributeDraftRequest(
            prefix, type, scope, source, sensitivity, "None", 1440, maxLength, ["Equals"])), Ct);
        return key;
    }

    private async Task<Guid> DefinitionIdAsync(string key)
    {
        await using var context = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString);
        return await context.AttributeDefinitions.Where(d => d.Key == key).Select(d => d.Id).SingleAsync(Ct);
    }

    private CatalogScope Catalog(string actor)
    {
        var context = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor(actor)));
        var writer = new AuditWriter(TestAudit.Keyring, TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor(actor),
            new AuditActionCatalog(AttributeAuditActions.All.Select(a => new AuditActionRegistration(a))));
        var permissions = new Grants((Author, AttributeAuditActions.ManageAction), (Checker, AttributeAuditActions.ApproveAction));
        return new CatalogScope(context, new AttributeCatalogAdministrationService(context, writer, TimeProvider.System, TestSupport.ProviderFor(db.Provider), new FixedActor(actor), permissions));
    }

    private async Task<HrEvent> EventAsync(string source, string eventId)
    {
        await using var context = TestSupport.CreateLifecycle(db.Provider, db.LifecycleAppConnectionString);
        return await context.HrEvents.AsNoTracking().SingleAsync(e => e.Source == source && e.SourceEventId == eventId, Ct);
    }

    private async Task<PersonRecord?> PersonAsync(Guid personId)
    {
        await using var provider = Services("unused_source");
        using var scope = provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IPersonDirectory>().FindAsync(personId, Ct);
    }

    private async Task<AppliedHrEvent?> AppliedAsync(string source, string eventId)
    {
        await using var provider = Services("unused_source");
        using var scope = provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IPersonRegistry>().FindAppliedAsync(source, eventId, Ct);
    }

    private async Task<List<string>> AuditAsync(string correlationId)
    {
        await using var context = TestSupport.CreateAudit(db.Provider, db.AuditAppConnectionString);
        return await context.Events.AsNoTracking().Where(e => e.CorrelationId == correlationId).Select(e => e.Action).ToListAsync(Ct);
    }

    private string AuditTable => IsSqlServer ? "[audit].[AuditEvent]" : "audit.audit_event";

    private string Lifecycle(string table) => IsSqlServer ? $"[lifecycle].[{table}]" : $"lifecycle.{IamModelConventions.ToSnakeCase(table)}";

    private string Identity(string table) => IsSqlServer ? $"[identity].[{table}]" : $"identity.{IamModelConventions.ToSnakeCase(table)}";

    private string Col(string name) => IsSqlServer ? $"[{name}]" : IamModelConventions.ToSnakeCase(name);

    private async Task<string?> ScalarAsync(string sql) => (await db.ScalarAsync(db.MigratorConnectionString, sql, Ct))?.ToString();

    private async Task<long> CountAsync(string sql) => Convert.ToInt64(await db.ScalarAsync(db.MigratorConnectionString, sql, Ct), CultureInfo.InvariantCulture);

    /// <summary>The HR hash keys (DL-113): k1 makes new hashes; k2 is held for rotation tests.</summary>
    private static readonly HrHashKeyring Keys = new("k1", new Dictionary<string, byte[]> { ["k1"] = Enumerable.Repeat((byte)1, 32).ToArray(), ["k2"] = Enumerable.Repeat((byte)2, 32).ToArray() });

    private sealed class Logins(ParityDatabase db) : IIamConnectionStrings
    {
        public string ForSchema(string schema) => schema switch
        {
            LifecycleDbContext.SchemaName => db.LifecycleAppConnectionString,
            IdentityDbContext.SchemaName => db.IdentityHrConnectionString,
            _ => throw new InvalidOperationException($"The HR sync uses no {schema} login."),
        };
    }

    private sealed class NoPermissions : IPermissionEvaluator
    {
        public Task<bool> CanAsync(string subject, string action, CancellationToken cancellationToken) => Task.FromResult(false);
    }

    private sealed class Grants(params (string Person, string Action)[] grants) : IPermissionEvaluator
    {
        public Task<bool> CanAsync(string subject, string action, CancellationToken cancellationToken) => Task.FromResult(grants.Contains((subject, action)));
    }

    /// <summary>Identity that never saves anything: a database error that is not one of the expected races.</summary>
    private sealed class FailingRegistry : IPersonRegistry
    {
        public Task<JoinerOutcome> RecordJoinerAsync(HrJoiner joiner, CancellationToken cancellationToken) => throw new DbUpdateException("simulated");

        public Task<AppliedHrEvent?> FindAppliedAsync(string source, string sourceEventId, CancellationToken cancellationToken) => Task.FromResult<AppliedHrEvent?>(null);
    }

    /// <summary>The real Identity, then the worker dies before Lifecycle hears the answer.</summary>
    private sealed class CrashAfterSave(PersonRegistry inner) : IPersonRegistry
    {
        public async Task<JoinerOutcome> RecordJoinerAsync(HrJoiner joiner, CancellationToken cancellationToken)
        {
            await inner.RecordJoinerAsync(joiner, cancellationToken);
            throw new SimulatedCrashException();
        }

        public Task<AppliedHrEvent?> FindAppliedAsync(string source, string sourceEventId, CancellationToken cancellationToken) => inner.FindAppliedAsync(source, sourceEventId, cancellationToken);
    }

    private sealed class SimulatedCrashException : Exception
    {
        public SimulatedCrashException()
            : base("simulated")
        {
        }
    }

    /// <summary>A clock a few minutes ahead: within the audit's clock skew, past the sweep's two intervals.</summary>
    private sealed class ShiftedClock(TimeSpan shift) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => TimeProvider.System.GetUtcNow() + shift;
    }

    private sealed class CatalogScope(IdentityDbContext context, AttributeCatalogAdministrationService service) : IAsyncDisposable
    {
        public AttributeCatalogAdministrationService Service { get; } = service;

        public ValueTask DisposeAsync() => context.DisposeAsync();
    }
}
