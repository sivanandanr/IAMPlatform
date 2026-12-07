using System.Security.Cryptography;
using System.Text;
using IAM.BuildingBlocks.Persistence;
using IAM.Modules.Administration.Contracts;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Audit.Infrastructure;
using IAM.Modules.Identity.Application.Attributes;
using IAM.Modules.Identity.Domain.People;
using IAM.Modules.Identity.Infrastructure.People;
using IAM.Modules.Identity.Infrastructure.Persistence;
using IAM.Modules.Lifecycle.Domain.HrEvents;
using IAM.Modules.Lifecycle.Infrastructure.HrEvents;
using Microsoft.EntityFrameworkCore;
using Shouldly;

namespace IAM.Persistence.Tests.Parity;

/// <summary>
/// DL-113 (the DL-111 re-review's M1, M4 and M5, before slice 10.3): keyed HR hashes that survive a key rotation, the HR worker's
/// narrow Identity login, stale values flagged on read, and anonymisation approved by a second person that erases the HR id from both
/// modules and refuses later events.
/// </summary>
public sealed partial class LifecycleParityTests
{
    private const string Proposer = "anonymise-proposer";
    private const string Approver = "anonymise-approver";

    [Fact]
    public async Task TheHashIsKeyedARotationKeepsMatchingAndAMissingKeyHoldsTheEvent()
    {
        var source = NewSource();
        var company = await PublishAsync(source, "company_code", "Code", "Internal", 8);
        await WriteAsync(source, Joiner("r-1", "6001", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0Q10Z")), Joiner("r-2", "6002", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0Q10Z")));

        // Received under k1, then Identity fails: both stay received.
        await RunAsync(source, registry: new FailingRegistry());
        var stored = await EventAsync(source, "r-1");
        stored.ShouldSatisfyAllConditions(e => e.State.ShouldBe(HrEventState.Received), e => e.ContentKeyId.ShouldBe("k1"));
        var plain = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(HrEventProcessor.Canonical(source, MockHrSource.Parse(source, await File.ReadAllBytesAsync(PathFor(source), Ct)).Events.First(e => e.SourceEventId == "r-1")))));
        stored.ContentHash.ShouldNotBe(plain, "a reader without the key can't confirm a guess (M1)");

        // Rotated to k2 with k1 still held: the same content still matches what was stored, and is recorded.
        var rotated = new HrHashKeyring("k2", new Dictionary<string, byte[]> { ["k1"] = Enumerable.Repeat((byte)1, 32).ToArray(), ["k2"] = Enumerable.Repeat((byte)2, 32).ToArray() });
        var onlyR1 = new HrHashKeyring("k2", new Dictionary<string, byte[]> { ["k2"] = Enumerable.Repeat((byte)2, 32).ToArray() });
        await WriteAsync(source, Joiner("r-1", "6001", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0Q10Z")));
        (await RunAsync(source, keys: rotated)).Recorded.ShouldBe(1);
        (await EventAsync(source, "r-1")).State.ShouldBe(HrEventState.Recorded);

        // k1 retired: the event stored under it is never matched; the pass counts it and it stays received.
        await WriteAsync(source, Joiner("r-2", "6002", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0Q10Z")));
        (await RunAsync(source, keys: onlyR1)).Failures.ShouldContainKey(nameof(HrHashKeyUnavailableException));
        (await EventAsync(source, "r-2")).State.ShouldBe(HrEventState.Received);

        // A new event takes the active key.
        await WriteAsync(source, Joiner("r-3", "6003", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0Q10Z")));
        await RunAsync(source, keys: rotated);
        (await EventAsync(source, "r-3")).ContentKeyId.ShouldBe("k2");
    }

    [Fact]
    public async Task AValueStoredUnderAnOlderAttributeVersionIsStaleUntilTheNextEvent()
    {
        var source = NewSource();
        var company = await PublishAsync(source, "company_code", "Code", "Internal", 8);
        await WriteAsync(source, Joiner("s-1", "6101", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0Q10Z")));
        await RunAsync(source);
        var personId = (await EventAsync(source, "s-1")).PersonId!.Value;
        (await PersonAsync(personId))!.Values.ShouldHaveSingleItem().Current.ShouldBeTrue();

        // A new version of the attribute is published: the stored value no longer counts (M5).
        await RepublishAsync(company, source, maxLength: 6);
        (await PersonAsync(personId))!.Values.ShouldHaveSingleItem().Current.ShouldBeFalse("stored under the older version, though it still fits the new one");

        // The next event stores it again under the current version.
        await WriteAsync(source, Joiner("s-2", "6101", "2026-12-01", "2026-11-30T08:00:00Z", (company, "0Q1Z")));
        await RunAsync(source);
        (await PersonAsync(personId))!.Values.ShouldHaveSingleItem().ShouldSatisfyAllConditions(v => v.Current.ShouldBeTrue(), v => v.Value.ShouldBe("0Q1Z"));
    }

    [Fact]
    public async Task AnonymisationIsApprovedByASecondPersonErasesTheHrIdEverywhereAndRefusesLaterEvents()
    {
        var source = NewSource();
        var company = await PublishAsync(source, "company_code", "Code", "Internal", 8);
        await WriteAsync(source, Joiner("a-1", "7001", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0Q10Z")), Joiner("a-2", "7002", "2026-12-01", "2026-11-29T08:00:00Z", (company, "0Q20Z")));
        await RunAsync(source);
        var personId = (await EventAsync(source, "a-1")).PersonId!.Value;
        var other = (await EventAsync(source, "a-2")).PersonId!.Value;

        Guid requestId;
        await using (var scope = Anonymisation(Proposer))
        {
            requestId = (await scope.Service.ProposeAsync(personId, "Erasure request from the data subject", Ct)).Id;
            (await Should.ThrowAsync<AnonymisationRefusedException>(() => scope.Service.ProposeAsync(personId, "Again", Ct))).Refusal.ShouldBe(AnonymisationRefusal.AlreadyPending);
        }

        await using (var scope = Anonymisation(Proposer, both: true))
        {
            (await Should.ThrowAsync<AnonymisationRefusedException>(() => scope.Service.ApproveAsync(requestId, true, null, Ct))).Refusal.ShouldBe(AnonymisationRefusal.MakerCannotDecide);
        }

        await using (var scope = Anonymisation(Approver))
        {
            (await Should.ThrowAsync<AnonymisationRefusedException>(() => scope.Service.ApproveAsync(requestId, false, null, Ct))).Refusal.ShouldBe(AnonymisationRefusal.LegalHoldNotCleared);
            (await scope.Service.ApproveAsync(requestId, true, "No legal hold", Ct)).ShouldSatisfyAllConditions(r => r.State.ShouldBe("Approved"), r => r.LegalHoldCleared.ShouldBeTrue());
        }

        // Identity: no values, history values blanked, the HR id replaced by a token.
        var person = (await PersonAsync(personId)).ShouldNotBeNull();
        person.ShouldSatisfyAllConditions(p => p.Anonymised.ShouldBeTrue(), p => p.Values.ShouldBeEmpty(), p => p.EmployeeId.ShouldStartWith("anon:"), p => p.EmployeeId.ShouldNotContain("7001"));
        (await CountAsync($"SELECT COUNT(*) FROM {Identity("PersonAttributeHistory")} WHERE {Col("PersonId")} = '{personId}' AND {Col("Value")} IS NOT NULL")).ShouldBe(0);
        (await CountAsync($"SELECT COUNT(*) FROM {Identity("PersonAttributeHistory")} WHERE {Col("PersonId")} = '{personId}' AND {Col("AnonymisedByRequestId")} = '{requestId}'")).ShouldBeGreaterThan(0);
        (await PersonAsync(other))!.Anonymised.ShouldBeFalse("only the named person");

        // Lifecycle: the next pass erases the HR id from the event log and keeps only a keyed marker; a later event is refused.
        await WriteAsync(source, Joiner("a-3", "7001", "2026-12-01", "2026-11-30T08:00:00Z", (company, "0Q30Z")));
        var pass = await RunAsync(source);
        pass.ShouldSatisfyAllConditions(p => p.Erased.ShouldBe(1), p => p.Rejected.ShouldBe(1));
        (await EventAsync(source, "a-1")).ShouldSatisfyAllConditions(e => e.EmployeeId.ShouldBeNull(), e => e.ErasedAtUtc.ShouldNotBeNull(), e => e.State.ShouldBe(HrEventState.Recorded));
        (await EventAsync(source, "a-3")).ShouldSatisfyAllConditions(e => e.Code.ShouldBe(HrEventRules.PersonAnonymised), e => e.EmployeeId.ShouldBeNull());
        (await EventAsync(source, "a-2")).EmployeeId.ShouldBe("7002");
        (await CountAsync($"SELECT COUNT(*) FROM {Lifecycle("HrEvent")} WHERE {Col("Source")} = '{source}' AND {Col("EmployeeId")} = '7001'")).ShouldBe(0);
        (await CountAsync($"SELECT COUNT(*) FROM {Identity("Person")} WHERE {Col("Source")} = '{source}' AND {Col("EmployeeId")} = '7001'")).ShouldBe(0, "no new person for them");
        (await ScalarAsync($"SELECT {Col("Marker")} FROM {Lifecycle("AnonymisedEmployee")} WHERE {Col("PersonId")} = '{personId}'")).ShouldNotBeNull().ShouldNotContain("7001");
        (await RunAsync(source)).Erased.ShouldBe(0, "done once");

        await TheDatabaseGuardsAnonymisationAsync(source, personId, other, requestId);
    }

    [Fact]
    public async Task TheHrLoginRecordsPeopleButCanNotTouchTheCatalogHistoryOrAnonymisation()
    {
        // M4: what the HR worker can do is only what recording people needs.
        foreach (var sql in new[]
        {
            $"UPDATE {Identity("AttributeDefinition")} SET {Col("ModifiedBy")} = 'hr'",
            $"DELETE FROM {Identity("AttributePublishRequest")}",
            $"UPDATE {Identity("AttributeDefinitionVersion")} SET {Col("ModifiedBy")} = 'hr'",
            $"UPDATE {Identity("PersonAttributeHistory")} SET {Col("Value")} = NULL",
            $"DELETE FROM {Identity("PersonAttributeHistory")}",
            $"DELETE FROM {Identity("PersonEvent")}",
            $"DELETE FROM {Identity("Person")}",
            $"SELECT COUNT(*) FROM {Identity("PersonAnonymisationRequest")}",
            $"SELECT COUNT(*) FROM {Identity("AttributePublishRequest")}",
        })
        {
            (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.IdentityHrConnectionString, sql, Ct), sql)).Message.ShouldMatch("(?i)permission (was )?denied", sql);
        }

        (await db.ScalarAsync(db.IdentityHrConnectionString, $"SELECT COUNT(*) FROM {Identity("Person")}", Ct)).ShouldNotBeNull();
    }

    private async Task TheDatabaseGuardsAnonymisationAsync(string source, Guid personId, Guid other, Guid requestId)
    {
        // A request for the other person, still proposed: it can't anonymise them.
        Guid pending;
        await using (var scope = Anonymisation(Proposer))
        {
            pending = (await scope.Service.ProposeAsync(other, "Pending", Ct)).Id;
        }

        foreach (var (login, sql) in new[]
        {
            (db.IdentityAppConnectionString, $"UPDATE {Identity("Person")} SET {Col("EmployeeId")} = 'anon:{new string('a', 32)}', {Col("AnonymisedByRequestId")} = '{pending}' WHERE {Col("Id")} = '{other}'"),
            (db.IdentityAppConnectionString, $"UPDATE {Identity("Person")} SET {Col("EmployeeId")} = 'anon:{new string('b', 32)}' WHERE {Col("Id")} = '{personId}'"),
            (db.IdentityAppConnectionString, $"UPDATE {Identity("Person")} SET {Col("EmployeeId")} = '9999' WHERE {Col("Id")} = '{other}'"),
            (db.IdentityAppConnectionString, $"UPDATE {Identity("PersonAttributeHistory")} SET {Col("Value")} = NULL, {Col("AnonymisedByRequestId")} = '{requestId}' WHERE {Col("PersonId")} = '{other}'"),
            (db.IdentityAppConnectionString, $"UPDATE {Identity("PersonAttributeHistory")} SET {Col("AnonymisedByRequestId")} = NULL WHERE {Col("PersonId")} = '{personId}'"),
            (db.IdentityAppConnectionString, $"UPDATE {Identity("PersonAnonymisationRequest")} SET {Col("Checker")} = 'x' WHERE {Col("Id")} = '{requestId}'"),
            (db.IdentityAppConnectionString, $"DELETE FROM {Identity("PersonAnonymisationRequest")} WHERE {Col("Id")} = '{requestId}'"),
            (db.LifecycleAppConnectionString, $"UPDATE {Lifecycle("AnonymisedEmployee")} SET {Col("ErasedEvents")} = 0 WHERE {Col("PersonId")} = '{personId}'"),
            (db.LifecycleAppConnectionString, $"DELETE FROM {Lifecycle("AnonymisedEmployee")} WHERE {Col("PersonId")} = '{personId}'"),
            (db.LifecycleAppConnectionString, $"UPDATE {Lifecycle("HrEvent")} SET {Col("EmployeeId")} = '7001' WHERE {Col("Source")} = '{source}' AND {Col("SourceEventId")} = 'a-1'"),
            (db.LifecycleAppConnectionString, $"UPDATE {Lifecycle("HrEvent")} SET {Col("State")} = 'Superseded', {Col("ErasedAtUtc")} = {(IsSqlServer ? "SYSDATETIMEOFFSET()" : "now()")}, {Col("EmployeeId")} = NULL WHERE {Col("Source")} = '{source}' AND {Col("SourceEventId")} = 'a-2'"),
            (db.LifecycleAppConnectionString, $"UPDATE {Lifecycle("HrEvent")} SET {Col("ContentKeyId")} = 'k9' WHERE {Col("Source")} = '{source}' AND {Col("SourceEventId")} = 'a-2'"),
        })
        {
            // A delete may meet a foreign key first (SQL Server checks constraints before its AFTER triggers); either refuses it.
            (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(login, sql, Ct), sql)).Message.ShouldMatch(
                sql.StartsWith("DELETE", StringComparison.Ordinal) ? "(?i)(DL-111|DL-113|REFERENCE constraint|foreign key)" : "(DL-111|DL-113|CK_|ck_)", sql);
        }
    }

    /// <summary>Publishes a new version of an attribute registered by <c>PublishAsync(source, "company_code", "Code", "Internal", ...)</c>.</summary>
    private async Task RepublishAsync(string key, string source, int maxLength)
    {
        var definition = await DefinitionIdAsync(key);
        Guid requestId;
        string hash;
        await using (var author = Catalog(Author))
        {
            await author.Service.StartNewDraftAsync(definition, new AttributeDraftRequest(
                "company_code", "Code", "Beneficiary", source, "Internal", "None", 1440, maxLength, ["Equals"]), Ct);
            var proposed = await author.Service.ProposePublishAsync(definition, "Shorter codes", Ct);
            (requestId, hash) = (proposed.Id, proposed.ContentHash);
        }

        await using var checker = Catalog(Checker);
        await checker.Service.ApprovePublishAsync(requestId, hash, null, Ct);
    }

    private AnonymisationScope Anonymisation(string actor, bool both = false)
    {
        var context = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor(actor)));
        var writer = new AuditWriter(TestAudit.Keyring, TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor(actor),
            new AuditActionCatalog(PersonAnonymisationAuditActions.All.Select(a => new AuditActionRegistration(a))));
        var permissions = both
            ? new Grants((actor, AccessActions.PeopleAnonymise), (actor, AccessActions.PeopleApproveAnonymisation))
            : new Grants((Proposer, AccessActions.PeopleAnonymise), (Approver, AccessActions.PeopleApproveAnonymisation));
        return new AnonymisationScope(context, new PersonAnonymisationService(context, writer, TimeProvider.System, TestSupport.ProviderFor(db.Provider), new FixedActor(actor), permissions, TestAudit.Trail(db)));
    }

    private sealed class AnonymisationScope(IdentityDbContext context, PersonAnonymisationService service) : IAsyncDisposable
    {
        public PersonAnonymisationService Service { get; } = service;

        public ValueTask DisposeAsync() => context.DisposeAsync();
    }
}
