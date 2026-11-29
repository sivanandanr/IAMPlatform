using System.Text;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Identity.Domain.People;
using IAM.Modules.Identity.Infrastructure.People;
using IAM.Modules.Lifecycle.Application.HrEvents;
using IAM.Modules.Lifecycle.Domain.HrEvents;
using IAM.Modules.Lifecycle.Infrastructure.HrEvents;
using IAM.Workers.Lifecycle;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;

namespace IAM.Persistence.Tests.Lifecycle;

/// <summary>
/// Stage 10 slice 1 (DL-111) rules that need no database: the mock HR file's format and limits, the event's state rules, the person's
/// ordering and key rules, Identity's attribute checks, the content hash, and the worker's start-up checks.
/// </summary>
public sealed class LifecycleRulesTests
{
    private const string Source = "mock_hr";

    private static readonly DateTimeOffset Now = new(2026, 11, 29, 8, 0, 0, TimeSpan.Zero);

    // ---- The mock HR file --------------------------------------------------------------------------------------------

    [Fact]
    public void TheMockFileGivesEventsExactlyAsSent()
    {
        var batch = Parse("""{ "events": [ { "eventId": "e-1", "kind": "Joiner", "employeeId": "00123", "startDate": "2026-12-01", "effectiveAtUtc": "2026-11-29T08:00:00.5Z", "attributes": { "company_code": "0100", "gone": null } } ] }""");
        batch.ShouldSatisfyAllConditions(b => b.Source.ShouldBe(Source), b => b.Skipped.ShouldBe(0));
        var hrEvent = batch.Events.ShouldHaveSingleItem();
        hrEvent.ShouldSatisfyAllConditions(
            e => e.SourceEventId.ShouldBe("e-1"), e => e.Kind.ShouldBe("Joiner"), e => e.EmployeeId.ShouldBe("00123", "leading zeros stay"),
            e => e.StartDate.ShouldBe(new DateOnly(2026, 12, 1)), e => e.EffectiveAtUtc.ShouldBe(new DateTimeOffset(2026, 11, 29, 8, 0, 0, 500, TimeSpan.Zero)),
            e => e.ShapeError.ShouldBeNull());
        hrEvent.Attributes.ShouldBe(new Dictionary<string, string?> { ["company_code"] = "0100", ["gone"] = null });
    }

    [Fact]
    public void AByteOrderMarkIsNotContent() =>
        MockHrSource.Parse(Source, (byte[])[0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("""{ "events": [ { "eventId": "e-1" } ] }""")]).Events.ShouldHaveSingleItem();

    [Theory]
    [InlineData("not json", "MockHrFormat")]
    [InlineData("""[ ]""", "MockHrFormat")]
    [InlineData("""{ "events": {} }""", "MockHrFormat")]
    [InlineData("""{ "events": [], "extra": 1 }""", "MockHrFormat")]
    [InlineData("""{ "events": [ { "eventId": "e-1", "attributes": { "a": { "b": { "c": "too deep" } } } } ] }""", "MockHrFormat")]
    [InlineData("""{ "events": [], } """, "MockHrFormat")]
    [InlineData("""{ /* no comments */ "events": [] }""", "MockHrFormat")]
    public void AFileThatIsNotTheFormatIsReadAsNothing(string json, string code) =>
        Should.Throw<HrSourceUnavailableException>(() => Parse(json)).Message.ShouldBe(code);

    [Fact]
    public void AFileOverTheLimitsIsReadAsNothing()
    {
        Should.Throw<HrSourceUnavailableException>(() => MockHrSource.Parse(Source, new byte[MockHrSource.MaxBytes + 1])).Message.ShouldBe("MockHrTooLarge");
        var many = string.Join(", ", Enumerable.Range(0, MockHrSource.MaxEvents + 1).Select(i => $"{{ \"eventId\": \"e-{i}\" }}"));
        Should.Throw<HrSourceUnavailableException>(() => Parse($"{{ \"events\": [ {many} ] }}")).Message.ShouldBe("MockHrTooManyEvents");
    }

    [Fact]
    public void ARecordWithoutAUsableEventIdIsSkippedAndCounted()
    {
        var batch = Parse("""{ "events": [ { "kind": "Joiner" }, { "eventId": 7 }, { "eventId": "bad id" }, { "eventId": "e-1" }, { "eventId": "e-1" }, "text" ] }""");
        batch.Events.ShouldHaveSingleItem().SourceEventId.ShouldBe("e-1");
        batch.Skipped.ShouldBe(5, "no id, a number, a space, a repeat in the file, and not an object");
    }

    [Theory]
    [InlineData(""" "isAdmin": "true" """)]
    [InlineData(""" "kind": 1 """)]
    [InlineData(""" "startDate": "01/12/2026" """)]
    [InlineData(""" "effectiveAtUtc": "2026-11-29T08:00:00+01:00" """)]
    [InlineData(""" "effectiveAtUtc": "2026-11-29" """)]
    [InlineData(""" "attributes": [] """)]
    [InlineData(""" "attributes": { "grade": 7 } """)]
    [InlineData(""" "attributes": { "grade": "7", "grade": "8" } """)]
    [InlineData(""" "employeeId": "1", "employeeId": "2" """)]
    public void ARecordThatBreaksTheFormatIsRefusedAndKeepsNoValue(string field)
    {
        var hrEvent = Parse($$"""{ "events": [ { "eventId": "e-1", {{field}} } ] }""").Events.ShouldHaveSingleItem();
        hrEvent.ShapeError.ShouldBe(HrEventRules.MalformedEvent);
        hrEvent.Attributes.ShouldBeEmpty("a refused record carries no value");
    }

    [Fact]
    public void TheMockSettingsAreCheckedAtStart()
    {
        MockHrSettings.Create("mock_hr", @"C:\hr\joiners.json").Source.ShouldBe("mock_hr");
        foreach (var (source, path) in new (string?, string?)[]
        {
            (null, @"C:\hr\joiners.json"), ("Mock-HR", @"C:\hr\joiners.json"), ("mock_hr", null), ("mock_hr", "joiners.json"),
            ("mock_hr", @"C:\hr\joiners.txt"), ("mock_hr", @"C:\hr\..\secrets\joiners.json"),
        })
        {
            Should.Throw<InvalidOperationException>(() => MockHrSettings.Create(source, path), $"{source} {path}").Message.ShouldContain("DL-111");
        }

        HrSyncSettings.Create(null, null).ShouldBe(new HrSyncSettings(TimeSpan.FromSeconds(60), 100));
        foreach (var (interval, batch) in new (int?, int?)[] { (4, null), (3601, null), (null, 0), (null, 1001) })
        {
            Should.Throw<InvalidOperationException>(() => HrSyncSettings.Create(interval, batch));
        }
    }

    [Fact]
    public async Task AMissingFileIsReadAsNothing()
    {
        var source = new MockHrSource(MockHrSettings.Create(Source, Path.Combine(Path.GetTempPath(), $"absent-{Guid.NewGuid():N}.json")));
        (await Should.ThrowAsync<HrSourceUnavailableException>(() => source.ReadAsync(TestContext.Current.CancellationToken))).Message.ShouldBe("MockHrMissing");
    }

    // ---- The event and the person ------------------------------------------------------------------------------------

    [Fact]
    public void AnEventIsDecidedOnceFromReceived()
    {
        var hrEvent = Received();
        Should.Throw<ArgumentException>(() => hrEvent.Decide(HrEventState.Rejected, null, null, Now), "a refusal needs a code");
        Should.Throw<ArgumentException>(() => hrEvent.Decide(HrEventState.Recorded, null, null, Now), "a recorded event needs its person");
        Should.Throw<ArgumentException>(() => hrEvent.Decide(HrEventState.Recorded, Guid.CreateVersion7(), "Code", Now), "only a refusal has a code");
        Should.Throw<ArgumentException>(() => hrEvent.Decide(HrEventState.Rejected, null, "not a code", Now));
        Should.Throw<InvalidOperationException>(() => hrEvent.Decide(HrEventState.Received, null, null, Now));

        hrEvent.Decide(HrEventState.Rejected, null, JoinerCodes.InvalidValue, Now);
        hrEvent.ShouldSatisfyAllConditions(e => e.State.ShouldBe(HrEventState.Rejected), e => e.Code.ShouldBe(JoinerCodes.InvalidValue), e => e.DecidedAtUtc.ShouldBe(Now));
        Should.Throw<InvalidOperationException>(() => hrEvent.Decide(HrEventState.Recorded, Guid.CreateVersion7(), null, Now), "decided once");

        Should.Throw<ArgumentException>(() => HrEvent.Receive(Guid.CreateVersion7(), "Bad Source", "e-1", "Joiner", null, null, new string('a', 64), new string('b', 32), Now));
        Should.Throw<ArgumentException>(() => HrEvent.Receive(Guid.CreateVersion7(), Source, "e-1", "Joiner", "00 1", null, new string('a', 64), new string('b', 32), Now));
        Should.Throw<ArgumentException>(() => HrEvent.Receive(Guid.CreateVersion7(), Source, "e-1", "Joiner", null, null, new string('A', 64), new string('b', 32), Now));
        HrEventRules.StoredKind("Leaver").ShouldBe("Leaver");
        HrEventRules.StoredKind("not a kind").ShouldBe(HrEventRules.UnknownKind);
        JoinerCodes.All.ShouldAllBe(c => HrEventRules.IsCode(c), "every Identity code fits the event log");
    }

    [Fact]
    public void APersonTakesOnlyALaterEventAndKeepsItsKey()
    {
        var person = Person.Join(Guid.CreateVersion7(), Source, "00123", new DateOnly(2026, 12, 1), Now, "e-5");
        person.IsLater(Now.AddSeconds(1), "e-0").ShouldBeTrue("later by time");
        person.IsLater(Now, "e-6").ShouldBeTrue("same moment, later id");
        person.IsLater(Now, "e-5").ShouldBeFalse("the same event");
        person.IsLater(Now, "e-4").ShouldBeFalse("same moment, earlier id");
        person.IsLater(Now.AddSeconds(-1), "e-9").ShouldBeFalse("earlier by time");
        Should.Throw<InvalidOperationException>(() => person.Apply(new DateOnly(2026, 12, 2), Now, "e-4"));

        person.Apply(new DateOnly(2026, 12, 2), Now.AddHours(1), "e-6");
        person.ShouldSatisfyAllConditions(p => p.LastSourceEventId.ShouldBe("e-6"), p => p.StartDate.ShouldBe(new DateOnly(2026, 12, 2)), p => p.EmployeeId.ShouldBe("00123"));

        PersonRules.IsEmployeeId("00123").ShouldBeTrue();
        foreach (var id in new[] { "", " 1", "1 ", "1.2", "١٢", new string('1', 65) })
        {
            PersonRules.IsEmployeeId(id).ShouldBeFalse(id);
        }
    }

    [Fact]
    public void IdentityChecksTheEventsShapeBeforeReadingAnything()
    {
        PersonRegistry.Shape(Joiner(), Now).ShouldBeNull();
        PersonRegistry.Shape(Joiner() with { Source = "Bad" }, Now).ShouldBe(JoinerCodes.InvalidSource);
        PersonRegistry.Shape(Joiner() with { SourceEventId = "bad id" }, Now).ShouldBe(JoinerCodes.InvalidEventId);
        PersonRegistry.Shape(Joiner() with { EmployeeId = "1 2" }, Now).ShouldBe(JoinerCodes.InvalidEmployeeId);
        PersonRegistry.Shape(Joiner() with { StartDate = new DateOnly(1949, 12, 31) }, Now).ShouldBe(JoinerCodes.InvalidDates);
        PersonRegistry.Shape(Joiner() with { EffectiveAtUtc = Now.AddDays(2) }, Now).ShouldBe(JoinerCodes.InvalidDates, "far ahead of this clock");
        PersonRegistry.Shape(Joiner() with { EffectiveAtUtc = default }, Now).ShouldBe(JoinerCodes.InvalidDates);
        var many = Enumerable.Range(0, PersonRules.MaxAttributes + 1).ToDictionary(i => $"a_{i}", i => (string?)"X");
        PersonRegistry.Shape(Joiner() with { Attributes = many }, Now).ShouldBe(JoinerCodes.TooManyAttributes);
    }

    [Fact]
    public void IdentityTakesOnlyPublicOrInternalPersonAttributesFromTheSourceWithValidValues()
    {
        PersonRegistry.Check(Definition(), Source, "0100").ShouldBeNull();
        PersonRegistry.Check(null, Source, "0100").ShouldBe(JoinerCodes.UnknownAttribute);
        PersonRegistry.Check(Definition() with { SubjectScope = "Organization" }, Source, "0100").ShouldBe(JoinerCodes.NotPersonAttribute);
        PersonRegistry.Check(Definition() with { SourceSystem = "other_hr" }, Source, "0100").ShouldBe(JoinerCodes.NotFromSource);
        PersonRegistry.Check(Definition() with { SourceSystem = "MOCK_HR" }, Source, "0100").ShouldBe(JoinerCodes.NotFromSource, "exact source");
        PersonRegistry.Check(Definition() with { Sensitivity = "Confidential" }, Source, "0100").ShouldBe(JoinerCodes.SensitiveAttribute);
        PersonRegistry.Check(Definition() with { Sensitivity = "Restricted" }, Source, "0100").ShouldBe(JoinerCodes.SensitiveAttribute);
        PersonRegistry.Check(Definition() with { Sensitivity = "Public" }, Source, "0100").ShouldBeNull();
        PersonRegistry.Check(Definition(), Source, null).ShouldBe(JoinerCodes.InvalidValue, "a missing value");
        PersonRegistry.Check(Definition(), Source, "012345678").ShouldBe(JoinerCodes.InvalidValue, "too long");
        PersonRegistry.Check(Definition(), Source, "01 00").ShouldBe(JoinerCodes.InvalidValue);
        PersonRegistry.Check(Definition() with { DataType = "Integer", MaxLength = null }, Source, "07").ShouldBeNull();
        PersonRegistry.Check(Definition() with { DataType = "Integer", MaxLength = null }, Source, "seven").ShouldBe(JoinerCodes.InvalidValue);
        PersonRegistry.Check(Definition() with { DataType = "NoSuchType" }, Source, "0100").ShouldBe(JoinerCodes.InvalidValue, "never guessed");
    }

    [Fact]
    public void TheContentHashCoversEverythingTheSourceSent()
    {
        var hrEvent = new HrSourceEvent("e-1", "Joiner", "00123", new DateOnly(2026, 12, 1), Now, new Dictionary<string, string?> { ["b"] = "2", ["a"] = "1" }, null);
        var hash = HrEventProcessor.ContentHash(Source, hrEvent);
        hash.ShouldMatch("^[0-9a-f]{64}$");
        HrEventProcessor.ContentHash(Source, hrEvent with { Attributes = new Dictionary<string, string?> { ["a"] = "1", ["b"] = "2" } }).ShouldBe(hash, "attribute order doesn't matter");
        foreach (var changed in new[]
        {
            hrEvent with { SourceEventId = "e-2" }, hrEvent with { Kind = "Leaver" }, hrEvent with { EmployeeId = "123" },
            hrEvent with { StartDate = new DateOnly(2026, 12, 2) }, hrEvent with { EffectiveAtUtc = Now.AddTicks(10) },
            hrEvent with { Attributes = new Dictionary<string, string?> { ["a"] = "1", ["b"] = null } }, hrEvent with { ShapeError = "MalformedEvent" },
        })
        {
            HrEventProcessor.ContentHash(Source, changed).ShouldNotBe(hash, changed.ToString());
        }

        HrEventProcessor.ContentHash("other_hr", hrEvent).ShouldNotBe(hash);
    }

    [Fact]
    public void NothingPrintsAnEmployeeIdOrAValue()
    {
        Joiner().ToString().ShouldSatisfyAllConditions(s => s.ShouldNotContain("00123"), s => s.ShouldNotContain("0100"));
        new PersonRecord(Guid.CreateVersion7(), Source, "00123", new DateOnly(2026, 12, 1), "e-1", [new(Guid.CreateVersion7(), "company_code", "0100", Now)])
            .ToString().ShouldSatisfyAllConditions(s => s.ShouldNotContain("00123"), s => s.ShouldNotContain("0100"));
        new HrSourceEvent("e-1", "Joiner", "00123", null, null, new Dictionary<string, string?> { ["company_code"] = "0100" }, null)
            .ToString().ShouldSatisfyAllConditions(s => s.ShouldNotContain("00123"), s => s.ShouldNotContain("0100"));
        Received().ToString().ShouldNotContain("00123");
    }

    // ---- The worker ----------------------------------------------------------------------------------------------------

    [Fact]
    public void TheWorkerStartsOnlyWithItsLoginsSourceAndBroker()
    {
        using (var host = LifecycleWorkerHost.Build([], Complete))
        {
            host.Services.GetServices<IHostedService>().Count().ShouldBe(2, "the HR sync and the outbox relay");
            host.Services.GetRequiredService<IHrSource>().ShouldBeOfType<MockHrSource>().Source.ShouldBe(Source);
        }

        foreach (var schema in new[] { "lifecycle", "identity" })
        {
            Should.Throw<InvalidOperationException>(() => LifecycleWorkerHost.Build([], Complete.Where(s => s.Key != $"ConnectionStrings:{schema}")), schema)
                .Message.ShouldContain(schema);
        }

        Should.Throw<InvalidOperationException>(() => LifecycleWorkerHost.Build([], Complete.Where(s => s.Key != "Lifecycle:MockHr:Path")));
        Should.Throw<InvalidOperationException>(() => LifecycleWorkerHost.Build([], Complete.Where(s => s.Key != "Lifecycle:MockHr:Source")));
        Should.Throw<InvalidOperationException>(() => LifecycleWorkerHost.Build([], [.. Complete, new("Lifecycle:HrSync:IntervalSeconds", "1")]));
        Should.Throw<InvalidOperationException>(() => LifecycleWorkerHost.Build([], Complete.Where(s => s.Key != "Messaging:RabbitMq:UserName")));
    }

    private static readonly KeyValuePair<string, string?>[] Complete =
    [
        new("IAM_DB_PROVIDER", "PostgreSql"),
        new("ConnectionStrings:lifecycle", "Host=localhost;Database=iam;Username=u;Password=p"),
        new("ConnectionStrings:identity", "Host=localhost;Database=iam;Username=u;Password=p"),
        new("Lifecycle:MockHr:Source", Source),
        new("Lifecycle:MockHr:Path", Path.Combine(Path.GetTempPath(), "iam-mock-hr.json")),
        new("Messaging:RabbitMq:Host", "localhost"),
        new("Messaging:RabbitMq:VirtualHost", "iam"),
        new("Messaging:RabbitMq:UserName", "iam-lifecycle"),
        new("Messaging:RabbitMq:Password", "p"),
        new("Messaging:RabbitMq:UseTls", "false"),
    ];

    private static HrSourceBatch Parse(string json) => MockHrSource.Parse(Source, Encoding.UTF8.GetBytes(json));

    private static HrEvent Received() =>
        HrEvent.Receive(Guid.CreateVersion7(), Source, "e-1", "Joiner", "00123", Now, new string('a', 64), new string('b', 32), Now);

    private static HrJoiner Joiner() =>
        new(Source, "e-1", "00123", new DateOnly(2026, 12, 1), Now, new Dictionary<string, string?> { ["company_code"] = "0100" }, new string('b', 32));

    private static PublishedAttributeDefinition Definition() =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), 1, "company_code", "Company code", "Code", "Beneficiary", Source, "Internal", "None", 1440, 8, ["Equals"], new string('c', 64));
}
