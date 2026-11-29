namespace IAM.Modules.Provisioning.Domain.Items;

/// <summary>
/// What a connector remembers about one finished operation (DL-080, DL-093): what was asked (as the connector's fingerprint)
/// and how it ended. Durable, so a restarted connector still recognises a repeat (R-039). The first record of an operation
/// wins and is never changed or deleted. Signed by the worker with a key the database never holds (DL-110): a row without a
/// signature (written before DL-110, or by anything but the worker's ledger) is never trusted.
/// </summary>
public sealed class OperationLedgerRecord
{
    public const int FingerprintLength = 64;
    public const int StatusMaxLength = 32;
    public const int CodeMaxLength = 64;
    public const int KeyIdMaxLength = 32;
    public const int MacLength = 64;

    private OperationLedgerRecord()
    {
        Fingerprint = Status = string.Empty;
    }

    public Guid OperationId { get; private set; }

    public string Fingerprint { get; private set; }

    public string Status { get; private set; }

    public string? Code { get; private set; }

    /// <summary>The id of the key the row was signed with (DL-110); null on a row written before DL-110.</summary>
    public string? KeyId { get; private set; }

    /// <summary>The worker's signature over the row (DL-110), 64 lower-case hex digits; null on a row written before DL-110.</summary>
    public string? Mac { get; private set; }

    public DateTimeOffset RecordedAtUtc { get; private set; }

    /// <summary>A new record is always signed (DL-110).</summary>
    public static OperationLedgerRecord Create(Guid operationId, string fingerprint, string status, string? code, string keyId, string mac, DateTimeOffset now)
    {
        if (operationId == Guid.Empty
            || fingerprint is not { Length: FingerprintLength } || !fingerprint.All(char.IsAsciiHexDigitLower)
            || status is not { Length: > 0 and <= StatusMaxLength } || !status.All(char.IsAsciiLetter)
            || (code is not null && (code.Length is 0 or > CodeMaxLength || !code.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')))
            || keyId is not { Length: > 0 and <= KeyIdMaxLength } || !keyId.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-')
            || mac is not { Length: MacLength } || !mac.All(char.IsAsciiHexDigitLower))
        {
            throw new ArgumentException("A ledger record needs an operation id, a lower-case SHA-256 fingerprint, a status word, an optional code, a key id and a lower-case signature.", nameof(operationId));
        }

        return new OperationLedgerRecord { OperationId = operationId, Fingerprint = fingerprint, Status = status, Code = code, KeyId = keyId, Mac = mac, RecordedAtUtc = now };
    }
}
