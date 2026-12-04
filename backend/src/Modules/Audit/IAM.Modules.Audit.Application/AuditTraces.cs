using System.Text.RegularExpressions;
using IAM.Modules.Audit.Contracts;

namespace IAM.Modules.Audit.Application;

/// <summary>
/// The audit trace of one correlation id or one person (DL-116), for auditors (<c>audit.trace.read</c>, checked again here). Read with
/// the audit module's reader login; nothing is written.
/// </summary>
public interface IAuditTraces
{
    /// <summary>The most events one page returns.</summary>
    const int MaxPageSize = 200;

    /// <summary>The most correlation ids one person's trace follows.</summary>
    const int MaxRoots = 50;

    Task<AuditTracePage> ForCorrelationAsync(string correlationId, long? after, int pageSize, CancellationToken cancellationToken);

    Task<AuditTracePage> ForPersonAsync(Guid personId, long? after, int pageSize, CancellationToken cancellationToken);
}

/// <summary>The caller may not read audit traces: a plain refusal with no detail.</summary>
public sealed class AuditTraceAccessDeniedException : Exception
{
    public AuditTraceAccessDeniedException()
        : base("Not allowed to read audit traces.")
    {
    }

    public AuditTraceAccessDeniedException(string message)
        : base(message)
    {
    }

    public AuditTraceAccessDeniedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Which payload fields a trace shows (DL-116): a field whose name says it is an id, a version, a hash or a code, and whose value has
/// that shape (a GUID, a lower-case hex hash, a number, or a short code). Anything else, such as a reason, a name or a value that
/// doesn't fit, is left out, so a trace never carries more than ids, versions, hashes and codes. A field that names a person is never
/// shown, even when its value looks like an id (DL-117).
/// </summary>
public static partial class AuditTraceFields
{
    /// <summary>
    /// Fields that name a person (DL-117): never shown, whatever their value looks like. A sign-in id from the identity provider is often
    /// a UUID, which the id rule below would otherwise show.
    /// </summary>
    public static IReadOnlySet<string> PersonFields { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "signInId", "employeeId", "beneficiary", "beneficiaryId", "requester", "requesterId", "maker", "makerId", "checker", "checkerId",
        "owner", "ownerId", "subject", "subjectId", "actor", "actorId", "approver", "approverId", "decidedBy",
    };

    private static readonly HashSet<string> CodeFields = new(StringComparer.Ordinal)
    {
        "basis", "state", "refusal", "step", "outcome", "classification", "connector", "operations", "problem", "code", "kind", "status", "sodRules",
    };

    /// <summary>A correlation id as messages carry it: 32 lower-case hex digits, or a GUID's 32 digits.</summary>
    public static bool IsCorrelationId(string? value) => value is { Length: 32 } && value.All(char.IsAsciiHexDigitLower);

    public static IReadOnlyDictionary<string, string> Select(IReadOnlyDictionary<string, string?> payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var shown = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in payload)
        {
            if (value is not null && Shows(name, value))
            {
                shown[name] = value;
            }
        }

        return shown;
    }

    public static bool Shows(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        // An account name's hash is a plain SHA-256 (DL-099): anyone can test guesses against it, so it is never shown (DL-117).
        if (PersonFields.Contains(name) || name.EndsWith("NameHash", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (name.EndsWith("Id", StringComparison.Ordinal) || name.EndsWith("Ids", StringComparison.Ordinal))
        {
            return IsGuidList(value);
        }

        if (name.EndsWith("Hash", StringComparison.Ordinal))
        {
            return value == "none" || (value.Length is 64 && value.All(char.IsAsciiHexDigitLower));
        }

        if (name.EndsWith("Version", StringComparison.Ordinal) || name.EndsWith("VersionNumber", StringComparison.Ordinal) || name.EndsWith("Count", StringComparison.Ordinal))
        {
            return value.Length <= 10 && value.All(char.IsAsciiDigit);
        }

        if (name == "sodRules")
        {
            return value == "too-much-to-judge" || IsGuidList(value);
        }

        return CodeFields.Contains(name) && CodePattern().IsMatch(value);
    }

    private static bool IsGuidList(string value) =>
        value == "none" || (value.Length <= 37 * 20 && value.Split(',').All(part => Guid.TryParseExact(part, "D", out _)));

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.:-]{0,63}\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex CodePattern();
}
