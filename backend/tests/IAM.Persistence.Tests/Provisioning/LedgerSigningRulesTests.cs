using IAM.Connectors.ActiveDirectory.Mock;
using IAM.Connectors.Sdk;
using IAM.Modules.Provisioning.Application.Items;
using IAM.Modules.Provisioning.Domain.Items;
using IAM.Modules.Provisioning.Infrastructure.Items;
using IAM.Workers.Provisioning;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace IAM.Persistence.Tests.Provisioning;

/// <summary>
/// Stage 9 slice 15 (DL-110) rules that need no database: the ledger keyring, the signature over a row, the durable ledger's
/// refusal of a row it can't verify, and the per-step sent mark.
/// </summary>
public sealed class LedgerSigningRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 8, 0, 0, TimeSpan.Zero);

    private static readonly string Fingerprint = new('a', 64);

    [Fact]
    public void ASignatureFitsOnlyTheRowItWasMadeFor()
    {
        var keyring = TestLedgerKeys.Keyring;
        var id = Guid.CreateVersion7();
        var mac = keyring.Sign(id, Fingerprint, "Applied", null);
        mac.ShouldMatch("^[0-9a-f]{64}$");
        keyring.Verify(TestLedgerKeys.ActiveId, mac, id, Fingerprint, "Applied", null).ShouldBeTrue();

        // Every field is covered: another operation, fingerprint, status or code, or another key id, never fits.
        keyring.Verify(TestLedgerKeys.ActiveId, mac, Guid.CreateVersion7(), Fingerprint, "Applied", null).ShouldBeFalse("another operation");
        keyring.Verify(TestLedgerKeys.ActiveId, mac, id, new string('b', 64), "Applied", null).ShouldBeFalse("another fingerprint");
        keyring.Verify(TestLedgerKeys.ActiveId, mac, id, Fingerprint, "AlreadyInState", null).ShouldBeFalse("another status");
        keyring.Verify(TestLedgerKeys.ActiveId, mac, id, Fingerprint, "Applied", "Applied").ShouldBeFalse("a code where there was none");
        keyring.Verify("test-2", mac, id, Fingerprint, "Applied", null).ShouldBeFalse("a key id the keyring doesn't hold");

        // A row from before DL-110, or a signature not in the stored form, never fits.
        keyring.Verify(null, null, id, Fingerprint, "Applied", null).ShouldBeFalse("unsigned");
        keyring.Verify(TestLedgerKeys.ActiveId, null, id, Fingerprint, "Applied", null).ShouldBeFalse("no signature");
        keyring.Verify(TestLedgerKeys.ActiveId, mac.ToUpperInvariant(), id, Fingerprint, "Applied", null).ShouldBeFalse("upper case");
        keyring.Verify(TestLedgerKeys.ActiveId, mac[..62], id, Fingerprint, "Applied", null).ShouldBeFalse("short");
        keyring.Verify(TestLedgerKeys.ActiveId, new string('0', 64), id, Fingerprint, "Applied", null).ShouldBeFalse("a guess");

        // The same row under another key, as a login without the key would have to make it, never fits.
        var other = new LedgerKeyring(TestLedgerKeys.ActiveId, new Dictionary<string, byte[]> { [TestLedgerKeys.ActiveId] = TestLedgerKeys.Retired });
        keyring.Verify(TestLedgerKeys.ActiveId, other.Sign(id, Fingerprint, "Applied", null), id, Fingerprint, "Applied", null).ShouldBeFalse("another key");

        // The key id is signed too: even where an operator loaded the same bytes under two ids, a row relabelled to the other
        // id never fits.
        var reused = new LedgerKeyring(TestLedgerKeys.ActiveId, new Dictionary<string, byte[]>
        {
            [TestLedgerKeys.ActiveId] = TestLedgerKeys.Active,
            [TestLedgerKeys.RetiredId] = TestLedgerKeys.Active,
        });
        var signed = reused.Sign(id, Fingerprint, "Applied", null);
        reused.Verify(TestLedgerKeys.ActiveId, signed, id, Fingerprint, "Applied", null).ShouldBeTrue();
        reused.Verify(TestLedgerKeys.RetiredId, signed, id, Fingerprint, "Applied", null).ShouldBeFalse("relabelled to another key id");
    }

    [Fact]
    public void ARotatedKeyStillChecksTheRowsItSignedUntilItIsRetired()
    {
        var id = Guid.CreateVersion7();
        var before = new LedgerKeyring(TestLedgerKeys.RetiredId, new Dictionary<string, byte[]> { [TestLedgerKeys.RetiredId] = TestLedgerKeys.Retired });
        var mac = before.Sign(id, Fingerprint, "Applied", null);

        var rotated = new LedgerKeyring(TestLedgerKeys.ActiveId, new Dictionary<string, byte[]>
        {
            [TestLedgerKeys.ActiveId] = TestLedgerKeys.Active,
            [TestLedgerKeys.RetiredId] = TestLedgerKeys.Retired,
        });
        rotated.ActiveKeyId.ShouldBe(TestLedgerKeys.ActiveId, "new rows are signed with the new key");
        rotated.Verify(TestLedgerKeys.RetiredId, mac, id, Fingerprint, "Applied", null).ShouldBeTrue("the old key still checks");
        TestLedgerKeys.Keyring.Verify(TestLedgerKeys.RetiredId, mac, id, Fingerprint, "Applied", null).ShouldBeFalse("retired: its rows are damage");
    }

    [Fact]
    public void TheKeyringTakesOnlyLongKeysWithShortIdsAndNeverShowsThem()
    {
        LedgerKeyring From(params KeyValuePair<string, string?>[] settings) =>
            LedgerKeyring.From(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        KeyValuePair<string, string?> Active(string id) => new($"{LedgerKeyring.Section}:ActiveKeyId", id);
        KeyValuePair<string, string?> Key(string id, byte[] key) => new($"{LedgerKeyring.Section}:Keys:{id}", Convert.ToBase64String(key));

        From(TestLedgerKeys.Settings).ActiveKeyId.ShouldBe(TestLedgerKeys.ActiveId);
        From([.. TestLedgerKeys.Settings, Key(TestLedgerKeys.RetiredId, TestLedgerKeys.Retired)]).ActiveKeyId.ShouldBe(TestLedgerKeys.ActiveId);

        Should.Throw<InvalidOperationException>(() => From()).Message.ShouldContain("DL-110");
        Should.Throw<InvalidOperationException>(() => From(Active("k")), "no keys");
        Should.Throw<InvalidOperationException>(() => From(Key("k", new byte[32])), "no active key");
        Should.Throw<InvalidOperationException>(() => From(Active("other"), Key("k", new byte[32])), "the active key isn't one of them");
        Should.Throw<InvalidOperationException>(() => From(Active("k"), Key("k", new byte[31])), "too short");
        Should.Throw<InvalidOperationException>(() => From(Active("k"), Key("k", new byte[65])), "too long");
        Should.Throw<InvalidOperationException>(() => From(Active("k k"), Key("k k", new byte[32])), "an id with a space");
        Should.Throw<InvalidOperationException>(() => From(Active("K1"), Key("K1", new byte[32])), "an upper-case id: configuration ignores case, a signature doesn't");
        Should.Throw<InvalidOperationException>(() => From(Active("K1"), Key("k1", new byte[32])), "an active id in another case");
        Should.Throw<InvalidOperationException>(() => From(Active("k.1"), Key("k.1", new byte[32])), "a '.' Key Vault can't name");
        Should.Throw<InvalidOperationException>(() => From(Active("k_1"), Key("k_1", new byte[32])), "a '_' Key Vault can't name");
        Should.Throw<InvalidOperationException>(() => From(Active("k"), Key(new string('k', 33), new byte[32]), Key("k", new byte[32])), "an id too long");
        Should.Throw<InvalidOperationException>(() => From([Active("k0"), .. Enumerable.Range(0, 11).Select(i => Key($"k{i}", new byte[32]))]), "too many");

        // A value that isn't base64 is never echoed: it is a secret.
        const string secret = "not base64 but secret!";
        Should.Throw<InvalidOperationException>(() => From(Active("k"), new($"{LedgerKeyring.Section}:Keys:k", secret))).Message.ShouldNotContain(secret);

        var keyring = From(TestLedgerKeys.Settings);
        keyring.ToString().ShouldNotContain(Convert.ToBase64String(TestLedgerKeys.Active));
        keyring.ToString().ShouldNotContain(Convert.ToHexString(TestLedgerKeys.Active), Case.Insensitive);

        Should.Throw<ArgumentException>(() => new LedgerKeyring("k", new Dictionary<string, byte[]>()));
        Should.Throw<ArgumentException>(() => new LedgerKeyring("k", new Dictionary<string, byte[]> { ["k"] = new byte[16] }));
        Should.Throw<ArgumentException>(() => new LedgerKeyring("other", new Dictionary<string, byte[]> { ["k"] = new byte[32] }));
        Should.Throw<ArgumentException>(() => new LedgerKeyring("K", new Dictionary<string, byte[]> { ["K"] = new byte[32] }));
    }

    [Theory]
    [InlineData(null, "0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("", "0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("k k", "0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("kkkkkkkkkkkkkkkkkkkkkkkkkkkkkkkkk", "0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("K", "0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("k.1", "0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("k_1", "0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("k", null)]
    [InlineData("k", "000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("k", "000000000000000000000000000000000000000000000000000000000000000A")]
    public void ANewLedgerRecordIsAlwaysSigned(string? keyId, string? mac) =>
        Should.Throw<ArgumentException>(() => OperationLedgerRecord.Create(Guid.CreateVersion7(), Fingerprint, "Applied", null, keyId!, mac!, Now));

    [Fact]
    public async Task TheDurableLedgerSignsWhatItRecordsAndHandsOverOnlyWhatItCanVerify()
    {
        var store = new MemoryStore();
        var services = new ServiceCollection().AddSingleton<IProvisioningLedger>(store).BuildServiceProvider();
        await using var _ = services;
        var ledger = new DurableOperationLedger(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, TestLedgerKeys.Keyring);

        var id = Guid.CreateVersion7();
        await ledger.RecordAsync(new LedgerEntry(id, Fingerprint, new OperationResult(id, OperationStatus.Applied, "Applied")), CancellationToken.None);
        var stored = store.Records[id];
        stored.ShouldSatisfyAllConditions(
            r => r.KeyId.ShouldBe(TestLedgerKeys.ActiveId),
            r => TestLedgerKeys.Keyring.Verify(r.KeyId, r.Mac, id, Fingerprint, "Applied", "Applied").ShouldBeTrue());
        (await ledger.FindAsync(id, CancellationToken.None))!.Result.Status.ShouldBe(OperationStatus.Applied, "its own row is trusted");

        // A row it didn't sign, one changed after signing, or one under a key it no longer holds: handed over as a status no
        // member has, which the SDK refuses as damage.
        foreach (var (name, record) in new[]
        {
            ("signed with a guess", Record(id, "Applied", TestLedgerKeys.ActiveId, new string('0', 64))),
            ("a refusal turned into a success", Record(id, "Applied", TestLedgerKeys.ActiveId, TestLedgerKeys.Sign(id, Fingerprint, "Rejected", "Applied"))),
            ("a retired key", Record(id, "Applied", TestLedgerKeys.RetiredId, new LedgerKeyring(TestLedgerKeys.RetiredId, new Dictionary<string, byte[]> { [TestLedgerKeys.RetiredId] = TestLedgerKeys.Retired }).Sign(id, Fingerprint, "Applied", "Applied"))),
        })
        {
            store.Records[id] = record;
            (await ledger.FindAsync(id, CancellationToken.None))!.Result.Status.ShouldBe(DurableOperationLedger.UnknownStatus, name);
        }

        store.Records[id] = MemoryStore.Unsigned(id, Fingerprint, "Applied", "Applied");
        (await ledger.FindAsync(id, CancellationToken.None))!.Result.Status.ShouldBe(DurableOperationLedger.UnknownStatus, "unsigned, as before DL-110");
    }

    [Fact]
    public async Task AnUnsignedRowSlippedInBeforeTheRecordIsReportedNotPassedOver()
    {
        var store = new MemoryStore();
        var services = new ServiceCollection().AddSingleton<IProvisioningLedger>(store).BuildServiceProvider();
        await using var _ = services;
        var ledger = new DurableOperationLedger(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, TestLedgerKeys.Keyring);
        LedgerEntry Entry(Guid id) => new(id, Fingerprint, new OperationResult(id, OperationStatus.Applied, "Applied"));

        // A login got there first with a copy that says the same but carries no signature: the store lets it stand, the ledger
        // doesn't pass it over.
        var forged = Guid.CreateVersion7();
        store.Records[forged] = MemoryStore.Unsigned(forged, Fingerprint, "Applied", "Applied");
        await Should.ThrowAsync<LedgerConflictException>(() => ledger.RecordAsync(Entry(forged), CancellationToken.None));

        // A takeover's own record, signed with another key this worker still holds, stands.
        var takeover = Guid.CreateVersion7();
        var older = new LedgerKeyring(TestLedgerKeys.RetiredId, new Dictionary<string, byte[]> { [TestLedgerKeys.RetiredId] = TestLedgerKeys.Retired });
        store.Records[takeover] = OperationLedgerRecord.Create(takeover, Fingerprint, "Applied", "Applied", TestLedgerKeys.RetiredId,
            older.Sign(takeover, Fingerprint, "Applied", "Applied"), Now);
        var rotated = new DurableOperationLedger(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, new LedgerKeyring(TestLedgerKeys.ActiveId,
            new Dictionary<string, byte[]> { [TestLedgerKeys.ActiveId] = TestLedgerKeys.Active, [TestLedgerKeys.RetiredId] = TestLedgerKeys.Retired }));
        await rotated.RecordAsync(Entry(takeover), CancellationToken.None);
        store.Records[takeover].KeyId.ShouldBe(TestLedgerKeys.RetiredId, "the first record stands");
    }

    [Fact]
    public async Task AnUnsignedRowForACreateIsDamageAndNothingIsWritten()
    {
        // The row a login could insert (DL-109 re-review): well formed, the right fingerprint, Applied. Unsigned, the SDK refuses
        // it and the target names it damage; the connector is never called.
        var mock = new MockActiveDirectoryConnector(ConnectorSettings.Default, new InMemoryOperationLedger(), "DC=corp,DC=test");
        var users = mock.AddContainer("Users");
        var step = new TargetStep(Guid.CreateVersion7(), ActionCatalog.AccountCreate, ObjectTypes.Account, $"CN=ben,{users.Id}", ObjectTypes.Container, users.Id,
            new Dictionary<string, string?> { ["sAMAccountName"] = "ben" });

        // The SDK's own fingerprint of the step, taken from a ledger that records it.
        var probe = new InMemoryOperationLedger();
        var probeMock = new MockActiveDirectoryConnector(ConnectorSettings.Default, probe, "DC=corp,DC=test");
        probeMock.AddContainer("Users");
        await new ConnectorTarget(probeMock).RunAsync(step, CancellationToken.None);
        var fingerprint = (await probe.FindAsync(step.OperationId, CancellationToken.None))!.Fingerprint;

        var store = new MemoryStore();
        store.Records[step.OperationId] = MemoryStore.Unsigned(step.OperationId, fingerprint, "Applied", "Applied");
        var services = new ServiceCollection().AddSingleton<IProvisioningLedger>(store).BuildServiceProvider();
        await using var _ = services;
        var ledger = new DurableOperationLedger(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, TestLedgerKeys.Keyring);
        var target = new MockActiveDirectoryConnector(ConnectorSettings.Default, ledger, "DC=corp,DC=test");
        target.AddContainer("Users");

        (await new ConnectorTarget(target).RunAsync(step, CancellationToken.None)).ShouldBe(new StepResult(StepStatus.Unknown, StepCodes.LedgerDamaged));
        (await target.ReadAsync(new ObjectRef(ObjectTypes.Account, step.TargetId), CancellationToken.None)).ShouldBeNull("nothing was written");

        // The same row, signed by this worker's ledger, is a replay (the runner then asks whether the step was ever sent).
        store.Records[step.OperationId] = OperationLedgerRecord.Create(step.OperationId, fingerprint, "Applied", "Applied", TestLedgerKeys.ActiveId,
            TestLedgerKeys.Sign(step.OperationId, fingerprint, "Applied", "Applied"), Now);
        (await new ConnectorTarget(target).RunAsync(step, CancellationToken.None)).ShouldSatisfyAllConditions(
            r => r.Status.ShouldBe(StepStatus.Done), r => r.Replayed.ShouldBeTrue());
    }

    [Fact]
    public void AStepIsMarkedSentOnceAndOnlyWhileRunning()
    {
        const string container = "OU=Users,OU=App,DC=example,DC=test";
        var app = Guid.CreateVersion7();
        var operation = ProvisioningPlanner.ForExistingAccount(
            Guid.CreateVersion7(), 2, new ItemDetails("ben", app, Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), null, null), $"CN=ben,{container}",
            "CN=App-Readers,OU=Groups,DC=example,DC=test", ConnectorBinding.Create(app, "mock-ad", container, "OU=Groups,DC=example,DC=test"), Now).Operations.Single();
        operation.SentAtUtc.ShouldBeNull();
        Should.Throw<InvalidOperationException>(() => operation.MarkSent(Now), "a planned step isn't being sent");

        operation.Start();
        operation.MarkSent(Now);
        operation.MarkSent(Now.AddMinutes(1));
        operation.SentAtUtc.ShouldBe(Now, "the first time is kept");
        operation.ReleaseUnsettled();
        operation.SentAtUtc.ShouldBe(Now, "kept while it waits");
    }

    private static OperationLedgerRecord Record(Guid id, string status, string keyId, string mac) =>
        OperationLedgerRecord.Create(id, Fingerprint, status, "Applied", keyId, mac, Now);

    /// <summary>A ledger store in memory: what a login with write access to the table could put there.</summary>
    private sealed class MemoryStore : IProvisioningLedger
    {
        public Dictionary<Guid, OperationLedgerRecord> Records { get; } = [];

        public Task<OperationLedgerRecord?> FindAsync(Guid operationId, CancellationToken cancellationToken) =>
            Task.FromResult(Records.GetValueOrDefault(operationId));

        public Task RecordAsync(OperationLedgerRecord record, CancellationToken cancellationToken)
        {
            Records.TryAdd(record.OperationId, record);
            return Task.CompletedTask;
        }

        /// <summary>A row with no signature, as one written before DL-110 or by SQL: built the way EF materialises it.</summary>
        public static OperationLedgerRecord Unsigned(Guid id, string fingerprint, string status, string? code)
        {
            var record = OperationLedgerRecord.Create(id, fingerprint, status, code, "x", new string('0', 64), Now);
            typeof(OperationLedgerRecord).GetProperty(nameof(OperationLedgerRecord.KeyId))!.SetValue(record, null);
            typeof(OperationLedgerRecord).GetProperty(nameof(OperationLedgerRecord.Mac))!.SetValue(record, null);
            return record;
        }
    }
}
