using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace IAM.Workers.Provisioning;

/// <summary>
/// The keys that sign the durable operation ledger (DL-110): a row is taken only if it carries a signature made with one of these
/// keys, so a login that can write the ledger table, and the migrator or a DBA, can't write a row the SDK replays. The keys come
/// from the worker's secret configuration, never from the database, git or a log. Loading them from Key Vault is a deployment
/// control not built here (R-040): the host reads them from any configuration source it has. One key signs; the
/// others only check rows signed before a rotation. A row whose key is no longer here is damage.
/// </summary>
public sealed class LedgerKeyring
{
    public const string Section = "Provisioning:Ledger";

    /// <summary>The shortest key accepted, in bytes: HMAC-SHA256's own output length.</summary>
    public const int MinKeyBytes = 32;

    public const int MaxKeyBytes = 64;

    public const int MaxKeys = 10;

    public const int KeyIdMaxLength = 32;

    /// <summary>The length of a signature as stored: 64 lower-case hex digits.</summary>
    public const int MacLength = 64;

    private const string Purpose = "iam.provisioning.ledger.v1";

    private readonly Dictionary<string, byte[]> _keys;

    public LedgerKeyring(string activeKeyId, IReadOnlyDictionary<string, byte[]> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Count is 0 or > MaxKeys)
        {
            throw new ArgumentException($"The ledger keyring holds 1 to {MaxKeys} keys.", nameof(keys));
        }

        _keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (id, key) in keys)
        {
            if (!IsKeyId(id) || key is null || key.Length is < MinKeyBytes or > MaxKeyBytes)
            {
                throw new ArgumentException($"Each ledger key needs an id of lower-case letters, digits or '-' (up to {KeyIdMaxLength}) and {MinKeyBytes} to {MaxKeyBytes} bytes.", nameof(keys));
            }

            _keys.Add(id, [.. key]);
        }

        if (!_keys.ContainsKey(activeKeyId ?? string.Empty))
        {
            throw new ArgumentException("The active ledger key must be one of the keys.", nameof(activeKeyId));
        }

        ActiveKeyId = activeKeyId!;
    }

    /// <summary>The key new rows are signed with.</summary>
    public string ActiveKeyId { get; }

    /// <summary>
    /// <c>Provisioning:Ledger:ActiveKeyId</c> and <c>Provisioning:Ledger:Keys:&lt;id&gt;</c> (base64). The worker doesn't start
    /// without them: an unsigned ledger would be trusted by nobody, so every replay would stop its item.
    /// </summary>
    public static LedgerKeyring From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(Section);
        var entries = section.GetSection("Keys").GetChildren().ToList();
        if (entries.Count is 0 or > MaxKeys)
        {
            throw new InvalidOperationException($"{Section}:Keys must hold 1 to {MaxKeys} keys (DL-110).");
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
                throw new InvalidOperationException($"{Section}:Keys:{entry.Key} is not base64 (DL-110).");
            }

            if (!IsKeyId(entry.Key) || key.Length is < MinKeyBytes or > MaxKeyBytes)
            {
                throw new InvalidOperationException($"{Section}:Keys:{entry.Key} needs a short id and {MinKeyBytes} to {MaxKeyBytes} bytes (DL-110).");
            }

            keys.Add(entry.Key, key);
        }

        var active = section["ActiveKeyId"];
        if (active is null || !keys.ContainsKey(active))
        {
            throw new InvalidOperationException($"{Section}:ActiveKeyId must name one of the keys (DL-110).");
        }

        return new LedgerKeyring(active, keys);
    }

    /// <summary>The signature of a ledger row with the active key.</summary>
    public string Sign(Guid operationId, string fingerprint, string status, string? code) =>
        Convert.ToHexStringLower(Mac(_keys[ActiveKeyId], ActiveKeyId, operationId, fingerprint, status, code));

    /// <summary>Whether a stored row carries a signature made with one of these keys over exactly what it says.</summary>
    public bool Verify(string? keyId, string? mac, Guid operationId, string fingerprint, string status, string? code)
    {
        if (keyId is null || mac is not { Length: MacLength } || !_keys.TryGetValue(keyId, out var key)
            || !mac.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f'))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(mac), Mac(key, keyId, operationId, fingerprint, status, code));
    }

    /// <summary>The key id and the key count only: never a key.</summary>
    public override string ToString() => $"{nameof(LedgerKeyring)} {ActiveKeyId} ({_keys.Count} keys)";

    private static byte[] Mac(byte[] key, string keyId, Guid operationId, string fingerprint, string status, string? code)
    {
        // Every field, in a fixed order and unambiguous form, under a purpose tag and the key id: a signature made for one row,
        // one key or another use never fits another.
        var canonical = JsonSerializer.Serialize(new object?[] { Purpose, keyId, operationId.ToString("D"), fingerprint, status, code });
        return HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(canonical));
    }

    /// <summary>
    /// Lower-case letters, digits and '-' only: configuration keys ignore case but a signature doesn't, so an id is never left to
    /// a source that might change its case, and Key Vault secret names hold nothing else.
    /// </summary>
    private static bool IsKeyId(string? id) =>
        id is { Length: > 0 and <= KeyIdMaxLength } && id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');
}
