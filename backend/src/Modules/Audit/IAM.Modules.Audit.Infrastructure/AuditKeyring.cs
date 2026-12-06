using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace IAM.Modules.Audit.Infrastructure;

/// <summary>
/// The keys of the audit integrity proof (P0-013b, DL-121): every audit row carries an HMAC-SHA256 of its row hash under one of these
/// keys, and a row is used as evidence only if its proof checks. A database login that can insert audit rows (every module login), the
/// migrator or a DBA doesn't hold the keys, so a row they write or change is never evidence. The keys come from the host's secret
/// configuration (<c>Audit:Integrity:ActiveKeyId</c>, <c>Audit:Integrity:Keys:&lt;id&gt;</c>, base64), never from the database, git or a
/// log; loading them from Key Vault is a deployment control not built here. One key signs new rows; the others only check rows signed
/// before a rotation. A row whose key is no longer here is no evidence. Anyone who holds a key can still sign a row: the keys guard the
/// database, not a compromised host.
/// </summary>
public sealed class AuditKeyring
{
    public const string Section = "Audit:Integrity";

    /// <summary>The shortest key accepted, in bytes: HMAC-SHA256's own output length.</summary>
    public const int MinKeyBytes = 32;

    public const int MaxKeyBytes = 64;

    public const int MaxKeys = 10;

    public const int KeyIdMaxLength = 32;

    /// <summary>The length of a proof as stored: 64 lower-case hex digits.</summary>
    public const int MacLength = 64;

    private const string Purpose = "iam.audit.row.mac.v1";

    private readonly Dictionary<string, byte[]> _keys;

    public AuditKeyring(string activeKeyId, IReadOnlyDictionary<string, byte[]> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Count is 0 or > MaxKeys)
        {
            throw new ArgumentException($"The audit keyring holds 1 to {MaxKeys} keys.", nameof(keys));
        }

        _keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (id, key) in keys)
        {
            if (!IsKeyId(id) || key is null || key.Length is < MinKeyBytes or > MaxKeyBytes)
            {
                throw new ArgumentException($"Each audit key needs an id of lower-case letters, digits or '-' (up to {KeyIdMaxLength}) and {MinKeyBytes} to {MaxKeyBytes} bytes.", nameof(keys));
            }

            _keys.Add(id, [.. key]);
        }

        if (!_keys.ContainsKey(activeKeyId ?? string.Empty))
        {
            throw new ArgumentException("The active audit key must be one of the keys.", nameof(activeKeyId));
        }

        ActiveKeyId = activeKeyId!;
    }

    /// <summary>The key new rows are signed with.</summary>
    public string ActiveKeyId { get; }

    /// <summary>
    /// Reads the keys from <paramref name="configuration"/>. A host that writes or reads audit rows doesn't start without them: an unsigned
    /// row is no evidence, so every check that reads one would fail closed.
    /// </summary>
    public static AuditKeyring From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(Section);
        var entries = section.GetSection("Keys").GetChildren().ToList();
        if (entries.Count is 0 or > MaxKeys)
        {
            throw new InvalidOperationException($"{Section}:Keys must hold 1 to {MaxKeys} keys (DL-121).");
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
                throw new InvalidOperationException($"{Section}:Keys:{entry.Key} is not base64 (DL-121).");
            }

            if (!IsKeyId(entry.Key) || key.Length is < MinKeyBytes or > MaxKeyBytes)
            {
                throw new InvalidOperationException($"{Section}:Keys:{entry.Key} needs a short lower-case id and {MinKeyBytes} to {MaxKeyBytes} bytes (DL-121).");
            }

            keys.Add(entry.Key, key);
        }

        var active = section["ActiveKeyId"];
        return active is null || !keys.ContainsKey(active)
            ? throw new InvalidOperationException($"{Section}:ActiveKeyId must name one of the keys (DL-121).")
            : new AuditKeyring(active, keys);
    }

    /// <summary>The proof of a row hash with the active key.</summary>
    public string Sign(string rowHash)
    {
        ArgumentException.ThrowIfNullOrEmpty(rowHash);
        return Convert.ToHexStringLower(Mac(_keys[ActiveKeyId], ActiveKeyId, rowHash));
    }

    /// <summary>
    /// Whether <paramref name="mac"/> is a proof of <paramref name="rowHash"/> made with key <paramref name="keyId"/>, one of these keys.
    /// The row hash must be the one recomputed from the stored columns, never the stored one, so the proof covers every field.
    /// </summary>
    public bool Verify(string? keyId, string? mac, string rowHash)
    {
        if (keyId is null || mac is not { Length: MacLength } || string.IsNullOrEmpty(rowHash) || !_keys.TryGetValue(keyId, out var key)
            || !mac.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f'))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(mac), Mac(key, keyId, rowHash));
    }

    /// <summary>The key id and the key count only: never a key.</summary>
    public override string ToString() => $"{nameof(AuditKeyring)} {ActiveKeyId} ({_keys.Count} keys)";

    private static byte[] Mac(byte[] key, string keyId, string rowHash)
    {
        // Under a purpose tag and the key id: a proof made for another use or another key never fits.
        var canonical = JsonSerializer.Serialize(new[] { Purpose, keyId, rowHash });
        return HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(canonical));
    }

    /// <summary>Lower-case letters, digits and '-' only: configuration keys ignore case but a proof doesn't.</summary>
    private static bool IsKeyId(string? id) =>
        id is { Length: > 0 and <= KeyIdMaxLength } && id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');
}
