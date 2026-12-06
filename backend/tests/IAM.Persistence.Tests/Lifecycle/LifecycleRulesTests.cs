using System.Text;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Identity.Domain.People;
using IAM.Modules.Identity.Infrastructure.People;
using IAM.Modules.Lifecycle.Application.HrEvents;
using IAM.Modules.Lifecycle.Domain.HrEvents;
using IAM.Modules.Lifecycle.Infrastructure.HrEvents;
using IAM.Workers.Lifecycle;
using Microsoft.Extensions.Configuration;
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
        var batch = Parse("""{ "events": [ { "kind": "Joiner" }, { "eventId": 7 }, { "eventId": "bad id" }, { "eventId": "\uD800" }, { "eventId": "e-1", "kind": "Joiner" }, "text" ] }""");
        batch.Events.ShouldHaveSingleItem().SourceEventId.ShouldBe("e-1");
        batch.Skipped.ShouldBe(5, "no id, a number, a space, a lone surrogate, and not an object");
    }

    [Fact]
    public void AnIdSentTwiceRefusesEveryCopyWhateverTheOrder()
    {
        foreach (var json in new[]
        {
            """{ "events": [ { "eventId": "e-1", "kind": "Joiner", "employeeId": "1" }, { "eventId": "e-1", "kind": "Joiner", "employeeId": "2" }, { "eventId": "e-2", "kind": "Joiner" } ] }""",
            """{ "events": [ { "eventId": "e-2", "kind": "Joiner" }, { "eventId": "e-1", "kind": "Joiner", "employeeId": "2" }, { "eventId": "e-1", "kind": "Joiner", "employeeId": "1" } ] }""",
        })
        {
            var batch = Parse(json);
            var repeated = batch.Events.Single(e => e.SourceEventId == "e-1");
            repeated.ShouldSatisfyAllConditions(e => e.ShapeError.ShouldBe(HrEventRules.DuplicateEventId), e => e.EmployeeId.ShouldBeNull(), e => e.Attributes.ShouldBeEmpty());
            Hash(Source, repeated).ShouldBe(Hash(Source, Parse("""{ "events": [ { "eventId": "e-1" }, { "eventId": "e-1" } ] }""").Events.Single()), "the same refusal whatever the copies said");
            batch.Events.Single(e => e.SourceEventId == "e-2").ShapeError.ShouldBeNull();
        }
    }

    [Fact]
    public void TextTheReaderCannotDecodeRefusesOnlyThatRecord()
    {
        var batch = Parse("""{ "events": [ { "eventId": "e-1", "kind": "Joiner", "attributes": { "name": "\uD800" } }, { "eventId": "e-2", "kind": "Joiner" } ] }""");
        batch.Events.Single(e => e.SourceEventId == "e-1").ShapeError.ShouldBe(HrEventRules.MalformedEvent);
        batch.Events.Single(e => e.SourceEventId == "e-2").ShapeError.ShouldBeNull();
        Parse("""{ "events": [ { "eventId": "e-1", "employeeId": "1" } ] }""").Events.Single().ShapeError.ShouldBe(HrEventRules.MalformedEvent, "a missing kind is malformed");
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
        // A kind is present unless the field under test is the kind, so only the field under test can make the record malformed.
        var kind = field.Contains("\"kind\"", StringComparison.Ordinal) ? string.Empty : ", \"kind\": \"Joiner\"";
        var hrEvent = Parse($$"""{ "events": [ { "eventId": "e-1", {{field}}{{kind}} } ] }""").Events.ShouldHaveSingleItem();
        hrEvent.ShapeError.ShouldBe(HrEventRules.MalformedEvent);
        hrEvent.Attributes.ShouldBeEmpty("a refused record carries no value");
    }

    [Fact]
    public void TheMockSettingsAreCheckedAtStart()
    {
        var good = Path.Combine(Path.GetTempPath(), "hr", "joiners.json");
        MockHrSettings.Create("mock_hr", good).Source.ShouldBe("mock_hr");
        foreach (var (source, path) in new (string?, string?)[]
        {
            (null, good), ("Mock-HR", good), ("mock_hr", null), ("mock_hr", "joiners.json"), ("mock_hr", Path.ChangeExtension(good, ".txt")),
            ("mock_hr", Path.Combine(Path.GetTempPath(), "hr", "..", "secrets", "joiners.json")),
            ("mock_hr", @"\\fileserver\share\joiners.json"), ("mock_hr", "//fileserver/share/joiners.json"), ("mock_hr", @"\\?\C:\hr\joiners.json"),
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
        Should.Throw<ArgumentException>(() => hrEvent.Decide(HrEventState.Superseded, null, null, Now), "a superseded event names the person who holds a later one");
        Should.Throw<ArgumentException>(() => hrEvent.Decide(HrEventState.Recorded, Guid.CreateVersion7(), "Code", Now), "only a refusal has a code");
        Should.Throw<ArgumentException>(() => hrEvent.Decide(HrEventState.Rejected, null, "not a code", Now));
        Should.Throw<InvalidOperationException>(() => hrEvent.Decide(HrEventState.Received, null, null, Now));

        hrEvent.Decide(HrEventState.Rejected, null, JoinerCodes.InvalidValue, Now);
        hrEvent.ShouldSatisfyAllConditions(e => e.State.ShouldBe(HrEventState.Rejected), e => e.Code.ShouldBe(JoinerCodes.InvalidValue), e => e.DecidedAtUtc.ShouldBe(Now));
        Should.Throw<InvalidOperationException>(() => hrEvent.Decide(HrEventState.Recorded, Guid.CreateVersion7(), null, Now), "decided once");

        Should.Throw<ArgumentException>(() => HrEvent.Receive(Guid.CreateVersion7(), "Bad Source", "e-1", "Joiner", null, null, new string('a', 64), "k1", new string('b', 32), Now));
        Should.Throw<ArgumentException>(() => HrEvent.Receive(Guid.CreateVersion7(), Source, "e-1", "Joiner", "00 1", null, new string('a', 64), "k1", new string('b', 32), Now));
        Should.Throw<ArgumentException>(() => HrEvent.Receive(Guid.CreateVersion7(), Source, "e-1", "Joiner", null, null, new string('A', 64), "k1", new string('b', 32), Now));
        Should.Throw<ArgumentException>(() => HrEvent.Receive(Guid.CreateVersion7(), Source, "e-1", "Joiner", null, null, new string('a', 64), "Key_1", new string('b', 32), Now), "a key id is lower-case");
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
        PersonRegistry.Shape(Joiner() with { Attributes = null! }, Now).ShouldBe(JoinerCodes.InvalidAttributes);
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
        PersonRegistry.Check(Definition(), Source, null).ShouldBeNull("a null value: the source cleared the field");
        PersonRegistry.Check(null, Source, null).ShouldBe(JoinerCodes.UnknownAttribute, "clearing still names a known attribute");
        PersonRegistry.Check(Definition() with { Sensitivity = "Confidential" }, Source, null).ShouldBe(JoinerCodes.SensitiveAttribute);
        PersonRegistry.Check(Definition() with { DataType = "Text", MaxLength = 20 }, Source, "   ").ShouldBe(JoinerCodes.InvalidValue, "spaces only are no value");
        PersonRegistry.Check(Definition() with { DataType = "Text", MaxLength = 20 }, Source, " a b ").ShouldBeNull();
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
        var hash = Hash(Source, hrEvent);
        hash.ShouldMatch("^[0-9a-f]{64}$");
        Hash(Source, hrEvent with { Attributes = new Dictionary<string, string?> { ["a"] = "1", ["b"] = "2" } }).ShouldBe(hash, "attribute order doesn't matter");
        foreach (var changed in new[]
        {
            hrEvent with { SourceEventId = "e-2" }, hrEvent with { Kind = "Leaver" }, hrEvent with { EmployeeId = "123" },
            hrEvent with { StartDate = new DateOnly(2026, 12, 2) }, hrEvent with { EffectiveAtUtc = Now.AddTicks(10) },
            hrEvent with { Attributes = new Dictionary<string, string?> { ["a"] = "1", ["b"] = null } }, hrEvent with { ShapeError = "MalformedEvent" },
        })
        {
            Hash(Source, changed).ShouldNotBe(hash, changed.ToString());
        }

        Hash("other_hr", hrEvent).ShouldNotBe(hash);
        Hash(Source, hrEvent, "k2").ShouldNotBe(hash, "each key makes its own hash");
    }

    [Fact]
    public void TheHashIsKeyedAndTheKeysComeOnlyFromConfiguration()
    {
        // DL-113 (M1): without the key, a reader can't recompute the hash from a guess at the values.
        var hrEvent = new HrSourceEvent("e-1", "Joiner", "00123", new DateOnly(2026, 12, 1), Now, new Dictionary<string, string?> { ["a"] = "1" }, null);
        var plain = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(HrEventProcessor.Canonical(Source, hrEvent))));
        Hash(Source, hrEvent).ShouldNotBe(plain);
        new HrHashKeyring("k1", new Dictionary<string, byte[]> { ["k1"] = Key(9) }).ContentHash("k1", "x").ShouldNotBe(Keys.ContentHash("k1", "x"), "another key value, another hash");
        Keys.EmployeeMarker("k1", Source, "00123").ShouldNotBe(Keys.ContentHash("k1", System.Text.Json.JsonSerializer.Serialize(new[] { Source, "00123" })), "a marker never fits a content hash");
        Should.Throw<HrHashKeyUnavailableException>(() => Keys.ContentHash("gone", "x"));
        Keys.ToString().ShouldNotContain(Convert.ToBase64String(Key(1)));

        Should.Throw<ArgumentException>(() => new HrHashKeyring("k1", new Dictionary<string, byte[]> { ["k1"] = new byte[16] }), "too short");
        Should.Throw<ArgumentException>(() => new HrHashKeyring("K1", new Dictionary<string, byte[]> { ["K1"] = Key(1) }), "upper-case id");
        Should.Throw<ArgumentException>(() => new HrHashKeyring("k3", new Dictionary<string, byte[]> { ["k1"] = Key(1) }), "the active key must be held");
        HrHashKeyring.From(Config(("Lifecycle:HrHash:ActiveKeyId", "k1"), ("Lifecycle:HrHash:Keys:k1", Convert.ToBase64String(Key(1))))).ActiveKeyId.ShouldBe("k1");
        Should.Throw<InvalidOperationException>(() => HrHashKeyring.From(Config(("Lifecycle:HrHash:ActiveKeyId", "k1"))));
        Should.Throw<InvalidOperationException>(() => HrHashKeyring.From(Config(("Lifecycle:HrHash:ActiveKeyId", "k1"), ("Lifecycle:HrHash:Keys:k1", "not base64!"))))
            .Message.ShouldNotContain("not base64!");
        Should.Throw<InvalidOperationException>(() => HrHashKeyring.From(Config(("Lifecycle:HrHash:ActiveKeyId", "k2"), ("Lifecycle:HrHash:Keys:k1", Convert.ToBase64String(Key(1))))));
    }

    private static readonly HrHashKeyring Keys = new("k1", new Dictionary<string, byte[]> { ["k1"] = Key(1), ["k2"] = Key(2) });

    private static byte[] Key(byte fill) => Enumerable.Repeat(fill, 32).ToArray();

    private static string Hash(string source, HrSourceEvent hrEvent, string keyId = "k1") => Keys.ContentHash(keyId, HrEventProcessor.Canonical(source, hrEvent));

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    [Fact]
    public void NothingPrintsAnEmployeeIdOrAValue()
    {
        Joiner().ToString().ShouldSatisfyAllConditions(s => s.ShouldNotContain("00123"), s => s.ShouldNotContain("0100"));
        new PersonRecord(Guid.CreateVersion7(), Source, "00123", new DateOnly(2026, 12, 1), "e-1", [new(Guid.CreateVersion7(), "company_code", "0100", Now) { Current = true }])
            .ToString().ShouldSatisfyAllConditions(s => s.ShouldNotContain("00123"), s => s.ShouldNotContain("0100"));
        new HrSourceEvent("e-1", "Joiner", "00123", null, null, new Dictionary<string, string?> { ["company_code"] = "0100" }, null)
            .ToString().ShouldSatisfyAllConditions(s => s.ShouldNotContain("00123"), s => s.ShouldNotContain("0100"));
        Received().ToString().ShouldNotContain("00123");
    }

    [Fact]
    public async Task AnUndecidedEventHoldsThatPersonsLaterEventsAndTheSweepGetsTheRest()
    {
        // e-1 is deferred; e-2 is the same person's later event and must wait; e-3 is someone else's.
        var events = new[]
        {
            new HrSourceEvent("e-1", "Joiner", "A1", new DateOnly(2026, 12, 1), Now, new Dictionary<string, string?>(), null),
            new HrSourceEvent("e-2", "Joiner", "A1", new DateOnly(2026, 12, 1), Now.AddHours(1), new Dictionary<string, string?>(), null),
            new HrSourceEvent("e-3", "Joiner", "B2", new DateOnly(2026, 12, 1), Now.AddHours(2), new Dictionary<string, string?>(), null),
        };
        var processor = new ScriptedProcessor(new Dictionary<string, HrEventResult> { ["e-1"] = HrEventResult.Deferred });
        var services = new ServiceCollection().AddScoped<IHrEventProcessor>(_ => processor).BuildServiceProvider();
        await using var _ = services;
        var sync = new HrSync(new FixedSource(new HrSourceBatch(Source, events, 0)), services.GetRequiredService<IServiceScopeFactory>(), HrSyncSettings.Create(null, null), TimeProvider.System);

        var pass = await sync.RunOnceAsync(TestContext.Current.CancellationToken);
        processor.Processed.ShouldBe(["e-1", "e-3"], "e-2 waits for e-1");
        pass.ShouldSatisfyAllConditions(p => p.Recorded.ShouldBe(1), p => p.Deferred.ShouldBe(2));
        processor.Swept.ShouldBe(1, "the batch had room left, so the sweep ran");
        processor.StillSent!.ShouldBe(["e-1", "e-2", "e-3"], ignoreOrder: true);
    }

    private sealed class FixedSource(HrSourceBatch batch) : IHrSource
    {
        public string Source => batch.Source;

        public Task<HrSourceBatch> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(batch);
    }

    private sealed class ScriptedProcessor(Dictionary<string, HrEventResult> script) : IHrEventProcessor
    {
        public List<string> Processed { get; } = [];

        public int Swept { get; private set; }

        public IReadOnlySet<string>? StillSent { get; private set; }

        public Task<HrEventResult> ProcessAsync(string source, HrSourceEvent hrEvent, CancellationToken cancellationToken)
        {
            Processed.Add(hrEvent.SourceEventId);
            return Task.FromResult(script.GetValueOrDefault(hrEvent.SourceEventId, HrEventResult.Recorded));
        }

        public int Erasures { get; private set; }

        public Task<int> EraseAnonymisedAsync(string source, CancellationToken cancellationToken)
        {
            Erasures++;
            return Task.FromResult(0);
        }

        public Task<IReadOnlyList<HrEventResult>> SweepAsync(string source, IReadOnlySet<string> stillSent, DateTimeOffset receivedBefore, int limit, CancellationToken cancellationToken)
        {
            Swept++;
            StillSent = stillSent;
            return Task.FromResult<IReadOnlyList<HrEventResult>>([]);
        }
    }

    // ---- The worker ----------------------------------------------------------------------------------------------------

    [Fact]
    public void TheWorkerStartsOnlyWithItsLoginsSourceAndBroker()
    {
        using (var host = LifecycleWorkerHost.Build([], Complete))
        {
            host.Services.GetServices<IHostedService>().Count().ShouldBe(3, "the HR sync, the outbox relay and the joiner plan consumer (DL-114)");
            host.Services.GetRequiredService<IHrSource>().ShouldBeOfType<MockHrSource>().Source.ShouldBe(Source);
        }

        foreach (var schema in new[] { "lifecycle", "identity", "policy", "catalog" })
        {
            Should.Throw<InvalidOperationException>(() => LifecycleWorkerHost.Build([], Complete.Where(s => s.Key != $"ConnectionStrings:{schema}")), schema)
                .Message.ShouldContain(schema);
        }

        Should.Throw<InvalidOperationException>(() => LifecycleWorkerHost.Build([], Complete.Where(s => s.Key != "Lifecycle:MockHr:Path")));
        Should.Throw<InvalidOperationException>(() => LifecycleWorkerHost.Build([], Complete.Where(s => s.Key != "Lifecycle:MockHr:Source")));
        Should.Throw<InvalidOperationException>(() => LifecycleWorkerHost.Build([], Complete.Where(s => !s.Key.StartsWith("Lifecycle:HrHash", StringComparison.Ordinal))), "no HR hash key, no worker (DL-113)");
        Should.Throw<InvalidOperationException>(() => LifecycleWorkerHost.Build([], Complete.Where(s => !s.Key.StartsWith(IAM.Modules.Audit.Infrastructure.AuditKeyring.Section, StringComparison.Ordinal))), "no audit key, no worker (DL-121)")
            .Message.ShouldContain(IAM.Modules.Audit.Infrastructure.AuditKeyring.Section);
        Should.Throw<InvalidOperationException>(() => LifecycleWorkerHost.Build([], [.. Complete, new("Lifecycle:JoinerPlan:LeadTimeDays", "31")]), "lead time 0 to 30 (DL-114)");
        Should.Throw<InvalidOperationException>(() => LifecycleWorkerHost.Build([], [.. Complete, new("Lifecycle:HrSync:IntervalSeconds", "1")]));
        Should.Throw<InvalidOperationException>(() => LifecycleWorkerHost.Build([], Complete.Where(s => s.Key != "Messaging:RabbitMq:UserName")));
    }

    private static readonly KeyValuePair<string, string?>[] Complete =
    [
        new("IAM_DB_PROVIDER", "PostgreSql"),
        new("ConnectionStrings:lifecycle", "Host=localhost;Database=iam;Username=u;Password=p"),
        new("ConnectionStrings:identity", "Host=localhost;Database=iam;Username=u;Password=p"),
        new("ConnectionStrings:policy", "Host=localhost;Database=iam;Username=u;Password=p"),
        new("ConnectionStrings:catalog", "Host=localhost;Database=iam;Username=u;Password=p"),
        new("Lifecycle:MockHr:Source", Source),
        new("Lifecycle:HrHash:ActiveKeyId", "k1"),
        new("Lifecycle:HrHash:Keys:k1", Convert.ToBase64String(Enumerable.Repeat((byte)1, 32).ToArray())),
        new("Lifecycle:MockHr:Path", Path.Combine(Path.GetTempPath(), "iam-mock-hr.json")),
        new("Messaging:RabbitMq:Host", "localhost"),
        new("Messaging:RabbitMq:VirtualHost", "iam"),
        new("Messaging:RabbitMq:UserName", "iam-lifecycle"),
        new("Messaging:RabbitMq:Password", "p"),
        new("Messaging:RabbitMq:UseTls", "false"),
        .. TestAudit.Settings,
    ];

    private static HrSourceBatch Parse(string json) => MockHrSource.Parse(Source, Encoding.UTF8.GetBytes(json));

    private static HrEvent Received() =>
        HrEvent.Receive(Guid.CreateVersion7(), Source, "e-1", "Joiner", "00123", Now, new string('a', 64), "k1", new string('b', 32), Now);

    private static HrJoiner Joiner() =>
        new(Source, "e-1", "00123", new DateOnly(2026, 12, 1), Now, new Dictionary<string, string?> { ["company_code"] = "0100" }, new string('a', 64), new string('b', 32));

    private static PublishedAttributeDefinition Definition() =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), 1, "company_code", "Company code", "Code", "Beneficiary", Source, "Internal", "None", 1440, 8, ["Equals"], new string('c', 64));
}
