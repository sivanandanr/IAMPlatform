using IAM.Modules.Audit.Infrastructure;
using IAM.Modules.Audit.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace IAM.Persistence.Tests;

/// <summary>The audit keys the tests sign and check rows with (P0-013b, DL-121): fixed, made up and used by no deployment.</summary>
internal static class TestAudit
{
    public const string KeyId = "test-1";

    public static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];

    public static readonly AuditKeyring Keyring = new(KeyId, new Dictionary<string, byte[]> { [KeyId] = Key });

    /// <summary>
    /// What a forger with a database login but without the audit key can do at best: sign under the right key id with a key it guessed.
    /// </summary>
    public static readonly AuditKeyring Forger = new(KeyId, new Dictionary<string, byte[]> { [KeyId] = [.. Enumerable.Range(100, 32).Select(i => (byte)i)] });

    /// <summary>The same keys as host settings.</summary>
    public static readonly KeyValuePair<string, string?>[] Settings =
    [
        new($"{AuditKeyring.Section}:ActiveKeyId", KeyId),
        new($"{AuditKeyring.Section}:Keys:{KeyId}", Convert.ToBase64String(Key)),
    ];

    /// <summary>The same keys as configuration, for code that reads them from a host's settings.</summary>
    public static IConfiguration Configuration { get; } = new ConfigurationBuilder().AddInMemoryCollection(Settings).Build();

    public static AuditTrail Trail(AuditDbContext audit) => new(audit, Keyring, NullLogger<AuditTrail>.Instance);

    /// <summary>The audit trail read with the audit login of a parity database; the context lives as long as the test's objects.</summary>
    public static AuditTrail Trail(IAM.Persistence.Tests.Parity.ParityDatabase db) => Trail(TestSupport.CreateAudit(db.Provider, db.AuditAppConnectionString));
}
