using IAM.Workers.Provisioning;

namespace IAM.Persistence.Tests;

/// <summary>A fixed ledger keyring for tests (DL-110): test values only, never a real key.</summary>
internal static class TestLedgerKeys
{
    public const string ActiveId = "test-1";

    public const string RetiredId = "test-0";

    public static readonly byte[] Active = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];

    public static readonly byte[] Retired = [.. Enumerable.Range(101, 32).Select(i => (byte)i)];

    public static LedgerKeyring Keyring { get; } = new(ActiveId, new Dictionary<string, byte[]>(StringComparer.Ordinal) { [ActiveId] = Active });

    /// <summary>The worker's settings for the keyring.</summary>
    public static KeyValuePair<string, string?>[] Settings =>
    [
        new($"{LedgerKeyring.Section}:ActiveKeyId", ActiveId),
        new($"{LedgerKeyring.Section}:Keys:{ActiveId}", Convert.ToBase64String(Active)),
    ];

    /// <summary>A row's signature with the active test key.</summary>
    public static string Sign(Guid operationId, string fingerprint, string status, string? code) => Keyring.Sign(operationId, fingerprint, status, code);
}
