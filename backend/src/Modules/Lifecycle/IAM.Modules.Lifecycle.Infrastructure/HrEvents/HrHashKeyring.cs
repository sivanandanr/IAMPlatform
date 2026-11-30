using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IAM.Modules.Lifecycle.Domain.HrEvents;
using Microsoft.Extensions.Configuration;

namespace IAM.Modules.Lifecycle.Infrastructure.HrEvents;

/// <summary>
/// The keys of the HR content hash and the anonymised-employee marker (DL-113, M1 and M5): HMAC-SHA256, so a reader of the event log,
/// Identity's answers or the audit trail can't test a guess at what HR sent or at who was anonymised. The keys come from the HR
/// worker's secret configuration (<c>Lifecycle:HrHash:ActiveKeyId</c>, <c>Lifecycle:HrHash:Keys:&lt;id&gt;</c>, base64), never from the
/// database, git or a log; loading them from Key Vault is a deployment control not built here. One key makes new hashes and markers;
/// the others only check rows made before a rotation. A row whose key is no longer here is never matched.
/// </summary>
public sealed class HrHashKeyring
{
    public const string Section = "Lifecycle:HrHash";

    public const int MinKeyBytes = 32;

    public const int MaxKeyBytes = 64;

    public const int MaxKeys = 10;

    private const string ContentPurpose = "iam.lifecycle.hr_event.content.v1";
    private const string MarkerPurpose = "iam.lifecycle.anonymised_employee.v1";

    private readonly Dictionary<string, byte[]> _keys;

    public HrHashKeyring(string activeKeyId, IReadOnlyDictionary<string, byte[]> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Count is 0 or > MaxKeys)
        {
            throw new ArgumentException($"The HR hash keyring holds 1 to {MaxKeys} keys.", nameof(keys));
        }

        _keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (id, key) in keys)
        {
            if (!HrEventRules.IsKeyId(id) || key is null || key.Length is < MinKeyBytes or > MaxKeyBytes)
            {
                throw new ArgumentException($"Each HR hash key needs an id of lower-case letters, digits or '-' (up to {HrEventRules.KeyIdMaxLength}) and {MinKeyBytes} to {MaxKeyBytes} bytes.", nameof(keys));
            }

            _keys.Add(id, [.. key]);
        }

        if (!_keys.ContainsKey(activeKeyId ?? string.Empty))
        {
            throw new ArgumentException("The active HR hash key must be one of the keys.", nameof(activeKeyId));
        }

        ActiveKeyId = activeKeyId!;
    }

    /// <summary>The key new hashes and markers are made with.</summary>
    public string ActiveKeyId { get; }

    public IReadOnlyCollection<string> KeyIds => _keys.Keys;

    /// <summary>The HR sync worker doesn't start without a valid active key (DL-113).</summary>
    public static HrHashKeyring From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(Section);
        var entries = section.GetSection("Keys").GetChildren().ToList();
        if (entries.Count is 0 or > MaxKeys)
        {
            throw new InvalidOperationException($"{Section}:Keys must hold 1 to {MaxKeys} keys (DL-113).");
        }

        var keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            byte[] key;
            try
            {
                key = Convert.FromBase64String(entry.Value ?? string.Empty);
            }
            catch (FormatException)
            {
                // The value is never echoed: it is a secret.
                throw new InvalidOperationException($"{Section}:Keys:{entry.Key} is not base64 (DL-113).");
            }

            if (!HrEventRules.IsKeyId(entry.Key) || key.Length is < MinKeyBytes or > MaxKeyBytes)
            {
                throw new InvalidOperationException($"{Section}:Keys:{entry.Key} needs a short lower-case id and {MinKeyBytes} to {MaxKeyBytes} bytes (DL-113).");
            }

            keys.Add(entry.Key, key);
        }

        var active = section["ActiveKeyId"];
        return active is null || !keys.ContainsKey(active)
            ? throw new InvalidOperationException($"{Section}:ActiveKeyId must name one of the keys (DL-113).")
            : new HrHashKeyring(active, keys);
    }

    public bool Has(string? keyId) => keyId is not null && _keys.ContainsKey(keyId);

    /// <summary>The keyed hash of an event's canonical content under <paramref name="keyId"/>, which must be one of the keys.</summary>
    public string ContentHash(string keyId, string canonical) => Mac(keyId, ContentPurpose, canonical);

    /// <summary>The keyed marker of an anonymised employee: the source and employee id, never stored themselves.</summary>
    public string EmployeeMarker(string keyId, string source, string employeeId) =>
        Mac(keyId, MarkerPurpose, JsonSerializer.Serialize(new[] { source, employeeId }));

    /// <summary>The key id and the key count only: never a key.</summary>
    public override string ToString() => $"{nameof(HrHashKeyring)} {ActiveKeyId} ({_keys.Count} keys)";

    private string Mac(string keyId, string purpose, string text)
    {
        if (!_keys.TryGetValue(keyId, out var key))
        {
            throw new HrHashKeyUnavailableException();
        }

        // The purpose and key id are part of what is signed: a hash made for one use or one key never fits another.
        var canonical = JsonSerializer.Serialize(new[] { purpose, keyId, text });
        return Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(canonical)));
    }
}

/// <summary>
/// A stored event was hashed with a key the worker no longer holds (DL-113): it is never matched, and the pass counts it as a failure
/// and holds that person's later events until an operator restores the key or the event is otherwise resolved.
/// </summary>
public sealed class HrHashKeyUnavailableException : Exception
{
    public HrHashKeyUnavailableException()
        : base("The HR hash key this event was stored under is not configured (DL-113).")
    {
    }

    public HrHashKeyUnavailableException(string message)
        : base(message)
    {
    }

    public HrHashKeyUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
