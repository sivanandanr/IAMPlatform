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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace IAM.Persistence.Tests.Parity;

/// <summary>
/// Stage 10 slice 1 (DL-111) on a real database: a joiner from the mock HR source becomes a person with their attributes, through
/// Identity's contract, with the event, its audit trail and its outbox message under one correlation id; repeats, older events and
/// every refusal change nothing; and the database guards the event log, the person key and the history.
/// </summary>
[Collection(ParityDatabaseGroup.Name)]
[Trait("Category", "DatabaseParity")]
public sealed class LifecycleParityTests(ParityDatabase db) : IDisposable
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
        await WriteAsync(source, Joiner("e-1", "00123", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0100"), (grade, "7")));

        var pass = await RunAsync(source);
        pass.ShouldSatisfyAllConditions(p => p.Read.ShouldBe(1), p => p.Recorded.ShouldBe(1), p => p.Rejected.ShouldBe(0), p => p.Failures.ShouldBeEmpty());

        var hrEvent = await EventAsync(source, "e-1");
        hrEvent.ShouldSatisfyAllConditions(
            e => e.State.ShouldBe(HrEventState.Recorded), e => e.PersonId.ShouldNotBeNull(), e => e.Code.ShouldBeNull(),
            e => e.EmployeeId.ShouldBe("00123", "the employee id is kept exactly"));
        var person = (await PersonAsync(hrEvent.PersonId!.Value)).ShouldNotBeNull();
        person.ShouldSatisfyAllConditions(
            p => p.EmployeeId.ShouldBe("00123"), p => p.Source.ShouldBe(source), p => p.StartDate.ShouldBe(new DateOnly(2026, 12, 1)),
            p => p.LastSourceEventId.ShouldBe("e-1"));
        person.Values.Select(v => (v.Key, v.Value)).ShouldBe([(company, "0100"), (grade, "7")], "leading zeros stay; values in key order");
        person.Values.ShouldAllBe(v => v.SynchronizedAtUtc > DateTimeOffset.UtcNow.AddMinutes(-5));

        // One correlation id from the event through Identity's audit record to the outbox message.
        var outbox = await ScalarAsync($"SELECT {Col("CorrelationId")} FROM {Lifecycle("OutboxMessage")} WHERE {Col("IdempotencyKey")} = 'lifecycle.joiner.recorded:{hrEvent.Id:D}'");
        outbox.ShouldBe(hrEvent.CorrelationId);
        (await ScalarAsync($"SELECT {Col("Type")} FROM {Lifecycle("OutboxMessage")} WHERE {Col("IdempotencyKey")} = 'lifecycle.joiner.recorded:{hrEvent.Id:D}'")).ShouldBe(JoinerRecorded.MessageType);
        (await AuditAsync(hrEvent.CorrelationId)).ShouldBe([HrEventAuditActions.Recorded, PersonAuditActions.JoinerRecorded], ignoreOrder: true);

        // No audit record, and no outbox message, holds the employee id or a value.
        foreach (var secret in new[] { "00123", "0100" })
        {
            (await CountAsync($"SELECT COUNT(*) FROM {AuditTable} WHERE {Col("CorrelationId")} = '{hrEvent.CorrelationId}' AND {Col("PayloadCanonical")} LIKE '%{secret}%'")).ShouldBe(0, secret);
            (await CountAsync($"SELECT COUNT(*) FROM {Lifecycle("OutboxMessage")} WHERE {Col("CorrelationId")} = '{hrEvent.CorrelationId}' AND {Col("Payload")} LIKE '%{secret}%'")).ShouldBe(0, secret);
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

        // An event older than the one the person holds is superseded and changes nothing.
        await WriteAsync(source, Joiner("e-0", "042", "2026-11-01", "2026-11-28T08:00:00Z", (company, "0001")));
        (await RunAsync(source)).Superseded.ShouldBe(1);
        (await EventAsync(source, "e-0")).ShouldSatisfyAllConditions(e => e.State.ShouldBe(HrEventState.Superseded), e => e.PersonId.ShouldBe(person.PersonId));
        (await PersonAsync(person.PersonId))!.Values.Single().Value.ShouldBe("0200");
    }

    [Fact]
    public async Task EveryRefusalIsAuditedWithItsCodeAndChangesNoPerson()
    {
        var source = NewSource();
        var company = await PublishAsync(source, "company_code", "Code", "Internal", 4);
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
            ("r-employee", Joiner("r-employee", "10 07", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0100")), JoinerCodes.InvalidEmployeeId),
            ("r-date", Joiner("r-date", "1008", "1900-01-01", "2026-11-29T08:00:00Z", (company, "0100")), JoinerCodes.InvalidDates),
            ("r-field", """{ "eventId": "r-field", "kind": "Joiner", "employeeId": "1009", "startDate": "2026-12-01", "effectiveAtUtc": "2026-11-29T08:00:00Z", "isAdmin": "true" }""", HrEventRules.MalformedEvent),
            ("r-kind", """{ "eventId": "r-kind", "kind": "Leaver", "employeeId": "1010", "startDate": "2026-12-01", "effectiveAtUtc": "2026-11-29T08:00:00Z" }""", HrEventRules.UnsupportedKind),
            ("r-missing", """{ "eventId": "r-missing", "kind": "Joiner", "startDate": "2026-12-01", "effectiveAtUtc": "2026-11-29T08:00:00Z" }""", HrEventRules.MalformedEvent),
        };
        await WriteAsync(source, cases.Select(c => c.Json).ToArray());

        var pass = await RunAsync(source);
        pass.ShouldSatisfyAllConditions(p => p.Rejected.ShouldBe(cases.Length), p => p.Recorded.ShouldBe(0), p => p.Failures.ShouldBeEmpty());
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
    public async Task AnEventLeftReceivedIsDecidedNextPassAndOtherContentUnderItsIdIsRefused()
    {
        var source = NewSource();
        var company = await PublishAsync(source, "company_code", "Code", "Internal", 8);
        var hrEvent = new HrSourceEvent("c-1", "Joiner", "2001", new DateOnly(2026, 12, 1), new DateTimeOffset(2026, 11, 29, 8, 0, 0, TimeSpan.Zero),
            new Dictionary<string, string?> { [company] = "0100" }, null);

        // Identity couldn't save the first time: the event stays received.
        await using (var provider = Services(source, new FailingRegistry()))
        {
            using var scope = provider.CreateScope();
            (await scope.ServiceProvider.GetRequiredService<IHrEventProcessor>().ProcessAsync(source, hrEvent, Ct)).ShouldBe(HrEventResult.Deferred);
        }

        (await EventAsync(source, "c-1")).State.ShouldBe(HrEventState.Received);
        await using (var provider = Services(source))
        {
            using var scope = provider.CreateScope();
            (await scope.ServiceProvider.GetRequiredService<IHrEventProcessor>().ProcessAsync(source, hrEvent, Ct)).ShouldBe(HrEventResult.Recorded);
        }

        // Another event left received, then sent again with other content under the same id: refused, never taken.
        var changed = hrEvent with { SourceEventId = "c-2", EmployeeId = "2002" };
        await using (var provider = Services(source, new FailingRegistry()))
        {
            using var scope = provider.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IHrEventProcessor>().ProcessAsync(source, changed, Ct);
        }

        await using (var provider = Services(source))
        {
            using var scope = provider.CreateScope();
            var processor = scope.ServiceProvider.GetRequiredService<IHrEventProcessor>();
            (await processor.ProcessAsync(source, changed with { Attributes = new Dictionary<string, string?> { [company] = "0999" } }, Ct)).ShouldBe(HrEventResult.Rejected);
            (await processor.ProcessAsync(source, changed, Ct)).ShouldBe(HrEventResult.AlreadyDecided);
        }

        (await EventAsync(source, "c-2")).Code.ShouldBe(HrEventRules.ContentChanged);
        (await CountAsync($"SELECT COUNT(*) FROM {Identity("Person")} WHERE {Col("Source")} = '{source}' AND {Col("EmployeeId")} = '2002'")).ShouldBe(0);
    }

    [Fact]
    public async Task TheDatabaseGuardsTheEventLogThePersonKeyAndTheHistory()
    {
        var source = NewSource();
        var company = await PublishAsync(source, "company_code", "Code", "Internal", 8);
        await WriteAsync(source, Joiner("g-1", "3001", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0100")));
        await RunAsync(source);
        var hrEvent = await EventAsync(source, "g-1");
        var person = hrEvent.PersonId!.Value;

        foreach (var sql in new[]
        {
            $"UPDATE {Lifecycle("HrEvent")} SET {Col("Code")} = 'Forged' WHERE {Col("Id")} = '{hrEvent.Id}'",
            $"UPDATE {Lifecycle("HrEvent")} SET {Col("State")} = 'Received', {Col("PersonId")} = NULL, {Col("DecidedAtUtc")} = NULL WHERE {Col("Id")} = '{hrEvent.Id}'",
            $"DELETE FROM {Lifecycle("HrEvent")} WHERE {Col("Id")} = '{hrEvent.Id}'",
            $"UPDATE {Lifecycle("OutboxMessage")} SET {Col("Payload")} = '{{}}' WHERE {Col("IdempotencyKey")} = 'lifecycle.joiner.recorded:{hrEvent.Id:D}'",
            $"DELETE FROM {Lifecycle("OutboxMessage")} WHERE {Col("IdempotencyKey")} = 'lifecycle.joiner.recorded:{hrEvent.Id:D}'",
        })
        {
            await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.LifecycleAppConnectionString, sql, Ct), sql);
        }

        foreach (var sql in new[]
        {
            $"UPDATE {Identity("Person")} SET {Col("EmployeeId")} = '9999' WHERE {Col("Id")} = '{person}'",
            $"UPDATE {Identity("Person")} SET {Col("Source")} = 'other_hr' WHERE {Col("Id")} = '{person}'",
            $"UPDATE {Identity("Person")} SET {Col("LastEffectiveAtUtc")} = {(IsSqlServer ? "DATEADD(day, -1, [LastEffectiveAtUtc])" : "last_effective_at_utc - interval '1 day'")} WHERE {Col("Id")} = '{person}'",
            $"DELETE FROM {Identity("Person")} WHERE {Col("Id")} = '{person}'",
            $"UPDATE {Identity("PersonAttributeHistory")} SET {Col("Value")} = '0999' WHERE {Col("PersonId")} = '{person}'",
            $"DELETE FROM {Identity("PersonAttributeHistory")} WHERE {Col("PersonId")} = '{person}'",
        })
        {
            await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.IdentityAppConnectionString, sql, Ct), sql);
        }

        // The shape checks refuse an event or a person the code would never write.
        var now = IsSqlServer ? "SYSDATETIMEOFFSET()" : "now()";
        var audit = $"{Col("CreatedAtUtc")}, {Col("CreatedBy")}, {Col("ModifiedAtUtc")}, {Col("ModifiedBy")}, {Col("Version")}";
        var auditValues = $"{now}, 'mallory', {now}, 'mallory', 1";
        foreach (var (employee, state) in new[] { ("'30 02'", "Received"), ("'3003'", "Recorded"), ("'3004'", "Forged") })
        {
            var sql = $"INSERT INTO {Lifecycle("HrEvent")} ({Col("Id")}, {Col("Source")}, {Col("SourceEventId")}, {Col("Kind")}, {Col("EmployeeId")}, {Col("ContentHash")}, {Col("State")}, {Col("CorrelationId")}, {Col("ReceivedAtUtc")}, {audit}) "
                + $"VALUES ('{Guid.CreateVersion7()}', '{source}', 'x-{Guid.NewGuid():N}', 'Joiner', {employee}, '{new string('a', 64)}', '{state}', '{new string('b', 32)}', {now}, {auditValues})";
            await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.LifecycleAppConnectionString, sql, Ct), sql);
        }

        var personSql = $"INSERT INTO {Identity("Person")} ({Col("Id")}, {Col("Source")}, {Col("EmployeeId")}, {Col("StartDate")}, {Col("LastEffectiveAtUtc")}, {Col("LastSourceEventId")}, {audit}) "
            + $"VALUES ('{Guid.CreateVersion7()}', '{source}', '30 05', '2026-12-01', {now}, 'x-1', {auditValues})";
        await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.IdentityAppConnectionString, personSql, Ct), personSql);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    // ---- Helpers ---------------------------------------------------------------------------------------------------

    private static string NewSource() => $"mock_hr_{Guid.NewGuid().ToString("N")[..8]}";

    private static string Joiner(string eventId, string employeeId, string startDate, string effectiveAtUtc, params (string Key, string Value)[] attributes) =>
        $$"""{ "eventId": "{{eventId}}", "kind": "Joiner", "employeeId": "{{employeeId}}", "startDate": "{{startDate}}", "effectiveAtUtc": "{{effectiveAtUtc}}", "attributes": { {{string.Join(", ", attributes.Select(a => $"\"{a.Key}\": \"{a.Value}\""))}} } }""";

    private async Task WriteAsync(string source, params string[] events) =>
        await File.WriteAllTextAsync(PathFor(source), $"{{ \"events\": [ {string.Join(", ", events)} ] }}", Encoding.UTF8, Ct);

    private string PathFor(string source) => Path.Combine(_directory, $"{source}.json");

    private async Task<HrSyncPass> RunAsync(string source)
    {
        await using var provider = Services(source);
        return await provider.GetRequiredService<HrSync>().RunOnceAsync(Ct);
    }

    /// <summary>The worker's composition with the parity logins: lifecycle and identity, each its own.</summary>
    private ServiceProvider Services(string source, IPersonRegistry? registry = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IIamDatabaseProvider>(TestSupport.ProviderFor(db.Provider));
        services.AddSingleton<IIamConnectionStrings>(new Logins(db));
        services.AddSingleton<IAuditActorAccessor>(new FixedActor("system:hr-sync"));
        services.AddSingleton<IPermissionEvaluator>(new NoPermissions());
        services.AddAuditInfrastructure();
        services.AddIdentityInfrastructure();
        services.AddLifecycleInfrastructure();
        services.AddMockHrSync(MockHrSettings.Create(source, PathFor(source)), HrSyncSettings.Create(null, null));
        if (registry is not null)
        {
            services.AddScoped(_ => registry);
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
        var writer = new AuditWriter(TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor(actor),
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

    private sealed class Logins(ParityDatabase db) : IIamConnectionStrings
    {
        public string ForSchema(string schema) => schema switch
        {
            LifecycleDbContext.SchemaName => db.LifecycleAppConnectionString,
            IdentityDbContext.SchemaName => db.IdentityAppConnectionString,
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

    /// <summary>Identity that couldn't save, as when another pass created the same person at the same moment.</summary>
    private sealed class FailingRegistry : IPersonRegistry
    {
        public Task<JoinerOutcome> RecordJoinerAsync(HrJoiner joiner, CancellationToken cancellationToken) => throw new DbUpdateException("simulated");
    }

    private sealed class CatalogScope(IdentityDbContext context, AttributeCatalogAdministrationService service) : IAsyncDisposable
    {
        public AttributeCatalogAdministrationService Service { get; } = service;

        public ValueTask DisposeAsync() => context.DisposeAsync();
    }
}
