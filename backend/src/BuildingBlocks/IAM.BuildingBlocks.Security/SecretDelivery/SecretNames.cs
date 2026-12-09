using System.Text.RegularExpressions;

namespace IAM.BuildingBlocks.Security.SecretDelivery;

/// <summary>
/// The settings that are secrets (DL-124): they reach a host only from its secret files (or from code, in tests), never from
/// appsettings, environment variables or the command line outside Development. A secret file's name is its setting with <c>:</c>
/// written as <c>__</c>, for example <c>Audit__Integrity__Keys__k1</c>. Only these names are loaded; any other file stops the host, so a
/// file dropped into the directory can never override an ordinary setting.
/// </summary>
public static partial class SecretNames
{
    /// <summary>The settings that are secrets, as patterns over the setting's name (matched ignoring case, like configuration).</summary>
    public static readonly IReadOnlyList<string> Patterns =
    [
        "DatabasePasswords:<schema>",
        "Messaging:RabbitMq:Password",
        "Oidc:ClientSecret",
        "Audit:Integrity:Keys:<id>",
        "Provisioning:Ledger:Keys:<id>",
        "Lifecycle:HrHash:Keys:<id>",
    ];

    /// <summary>True if <paramref name="key"/> names a secret setting.</summary>
    public static bool IsSecret(string key) => key is not null && SecretKey().IsMatch(key);

    /// <summary>The setting a secret file stands for, or null when the name is not a secret's.</summary>
    public static string? KeyForFile(string fileName)
    {
        if (string.IsNullOrEmpty(fileName) || fileName.Contains(':', StringComparison.Ordinal))
        {
            return null;
        }

        var key = fileName.Replace("__", ":", StringComparison.Ordinal);
        return IsSecret(key) ? key : null;
    }

    /// <summary>The secret file name for <paramref name="key"/>.</summary>
    public static string FileFor(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return IsSecret(key) ? key.Replace(":", "__", StringComparison.Ordinal) : throw new ArgumentException("Not a secret setting.", nameof(key));
    }

    [GeneratedRegex(
        @"^(DatabasePasswords:[a-z]{1,32}|Messaging:RabbitMq:Password|Oidc:ClientSecret|(Audit:Integrity|Provisioning:Ledger|Lifecycle:HrHash):Keys:[a-z0-9-]{1,32})$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        matchTimeoutMilliseconds: 100)]
    private static partial Regex SecretKey();
}
