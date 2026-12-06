using IAM.Modules.Audit.Infrastructure;
using Microsoft.Extensions.Configuration;
using Shouldly;

namespace IAM.Persistence.Tests.Audit;

/// <summary>P0-013b (DL-121) rules that need no database: the audit keyring and the proof over a row hash.</summary>
public sealed class AuditKeyringTests
{
    private static readonly string Hash = new('a', 64);

    private static readonly byte[] Other = [.. Enumerable.Range(100, 32).Select(i => (byte)i)];

    [Fact]
    public void AProofFitsOnlyTheRowHashAndKeyItWasMadeWith()
    {
        var keyring = TestAudit.Keyring;
        var mac = keyring.Sign(Hash);
        mac.ShouldMatch("^[0-9a-f]{64}$");
        keyring.Verify(TestAudit.KeyId, mac, Hash).ShouldBeTrue();

        keyring.Verify(TestAudit.KeyId, mac, new string('b', 64)).ShouldBeFalse("another row");
        keyring.Verify("test-2", mac, Hash).ShouldBeFalse("a key id the keyring doesn't hold");
        keyring.Verify(null, null, Hash).ShouldBeFalse("a row from before the proof");
        keyring.Verify(TestAudit.KeyId, null, Hash).ShouldBeFalse("no proof");
        keyring.Verify(TestAudit.KeyId, mac.ToUpperInvariant(), Hash).ShouldBeFalse("upper case");
        keyring.Verify(TestAudit.KeyId, mac[..62], Hash).ShouldBeFalse("short");
        keyring.Verify(TestAudit.KeyId, new string('0', 64), Hash).ShouldBeFalse("a guess");
        keyring.Verify(TestAudit.KeyId, mac, string.Empty).ShouldBeFalse("no hash");

        // A login without the key would have to make the proof with another key: it never fits.
        var forger = new AuditKeyring(TestAudit.KeyId, new Dictionary<string, byte[]> { [TestAudit.KeyId] = Other });
        keyring.Verify(TestAudit.KeyId, forger.Sign(Hash), Hash).ShouldBeFalse("another key");

        // The key id is in the proof: the same bytes loaded under two ids don't let a row be relabelled.
        var reused = new AuditKeyring(TestAudit.KeyId, new Dictionary<string, byte[]> { [TestAudit.KeyId] = TestAudit.Key, ["test-2"] = TestAudit.Key });
        reused.Verify("test-2", reused.Sign(Hash), Hash).ShouldBeFalse("relabelled to another key id");
    }

    [Fact]
    public void ARotatedKeyStillChecksTheRowsItSignedUntilItIsRemoved()
    {
        var before = new AuditKeyring("old-1", new Dictionary<string, byte[]> { ["old-1"] = Other });
        var mac = before.Sign(Hash);
        var rotated = new AuditKeyring(TestAudit.KeyId, new Dictionary<string, byte[]> { [TestAudit.KeyId] = TestAudit.Key, ["old-1"] = Other });
        rotated.ActiveKeyId.ShouldBe(TestAudit.KeyId, "new rows are signed with the new key");
        rotated.Verify("old-1", mac, Hash).ShouldBeTrue("the old key still checks");
        TestAudit.Keyring.Verify("old-1", mac, Hash).ShouldBeFalse("removed: its rows are no evidence");
    }

    [Fact]
    public void TheKeyringTakesOnlyLongKeysWithShortIdsAndNeverShowsThem()
    {
        static AuditKeyring From(params KeyValuePair<string, string?>[] settings) =>
            AuditKeyring.From(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        static KeyValuePair<string, string?> Active(string id) => new($"{AuditKeyring.Section}:ActiveKeyId", id);
        static KeyValuePair<string, string?> Key(string id, byte[] key) => new($"{AuditKeyring.Section}:Keys:{id}", Convert.ToBase64String(key));

        From(TestAudit.Settings).ActiveKeyId.ShouldBe(TestAudit.KeyId);

        Should.Throw<InvalidOperationException>(() => From()).Message.ShouldContain("DL-121");
        Should.Throw<InvalidOperationException>(() => From(Active("k")), "no keys");
        Should.Throw<InvalidOperationException>(() => From(Key("k", new byte[32])), "no active key");
        Should.Throw<InvalidOperationException>(() => From(Active("other"), Key("k", new byte[32])), "the active key isn't one of them");
        Should.Throw<InvalidOperationException>(() => From(Active("k"), Key("k", new byte[31])), "too short");
        Should.Throw<InvalidOperationException>(() => From(Active("k"), Key("k", new byte[65])), "too long");
        Should.Throw<InvalidOperationException>(() => From(Active("K1"), Key("K1", new byte[32])), "an upper-case id: configuration ignores case, a proof doesn't");
        Should.Throw<InvalidOperationException>(() => From(Active("k_1"), Key("k_1", new byte[32])), "a '_' Key Vault can't name");
        Should.Throw<InvalidOperationException>(() => From(Active(new string('k', 33)), Key(new string('k', 33), new byte[32])), "an id too long");
        Should.Throw<InvalidOperationException>(
            () => From([Active("k0"), .. Enumerable.Range(0, 11).Select(i => Key($"k{i}", new byte[32]))]), "more than ten keys");

        var secret = new KeyValuePair<string, string?>($"{AuditKeyring.Section}:Keys:k", "not base64 SECRET-VALUE");
        Should.Throw<InvalidOperationException>(() => From(Active("k"), secret)).Message.ShouldNotContain("SECRET-VALUE");

        var keyring = From(Active("k"), Key("k", TestAudit.Key));
        keyring.ToString().ShouldBe("AuditKeyring k (1 keys)");
        keyring.ToString().ShouldNotContain(Convert.ToBase64String(TestAudit.Key));
    }
}
