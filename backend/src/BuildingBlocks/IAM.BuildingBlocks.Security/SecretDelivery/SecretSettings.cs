using System.Data.Common;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Primitives;

namespace IAM.BuildingBlocks.Security.SecretDelivery;

/// <summary>
/// Adds a host's secret files to its configuration and checks where every secret came from (DL-124). Hosts call
/// <see cref="AddIamSecrets"/> once every other configuration source is in and before anything reads a setting.
/// <list type="bullet">
/// <item><c>Secrets:Directory</c> names the directory (an absolute, local path; it must exist). There is no default (DL-124(k)): a
/// deployment names it, so a platform folder such as Kubernetes' <c>/run/secrets</c> is never read by accident.</item>
/// <item>Outside Development a host stops if a secret (<see cref="SecretNames"/>) comes from anywhere but its secret files or code, if a
/// connection string from ordinary configuration carries a password, or if a connection string would let the database driver find a
/// credential elsewhere (<see cref="SecretSourceGuard"/>).</item>
/// <item>The check runs again whenever configuration changes (a reloaded file, a source added later); a violation then stops the process.</item>
/// </list>
/// </summary>
public static class SecretSettings
{
    /// <summary>The setting naming the secret directory.</summary>
    public const string DirectoryKey = "Secrets:Directory";

    /// <summary>The section holding each module login's password (secret files only outside Development).</summary>
    public const string DatabasePasswordsSection = "DatabasePasswords";

    private static readonly string[] PasswordKeywords = ["password", "pwd", "psw"];

    // Keywords by which a driver takes a credential from a file or a store outside the secret files (DL-124(k)).
    private static readonly string[] CredentialFileKeywords = ["passfile", "ssl password", "sslpassword", "ssl key", "sslkey"];

    private static readonly string[] IntegratedKeywords = ["integrated security", "trusted_connection"];

    // Keeps each recheck registration as long as its configuration lives.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ConfigurationManager, IDisposable> Registrations = new();

    public static ConfigurationManager AddIamSecrets(this ConfigurationManager configuration, IHostEnvironment environment) =>
        AddIamSecrets(configuration, environment, Environment.GetEnvironmentVariable, StopTheProcess);

    /// <summary>What a connection string says about credentials, read without keeping or echoing any value.</summary>
    public static ConnectionStringCredentials Inspect(string connectionString)
    {
        var builder = new DbConnectionStringBuilder();
        try
        {
            builder.ConnectionString = connectionString;
        }
        catch (ArgumentException)
        {
            throw new InvalidOperationException("A connection string could not be read.");
        }

        var refused = CredentialFileKeywords.FirstOrDefault(builder.ContainsKey);
        if (refused is null && builder.TryGetValue("authentication", out var authentication)
            && !string.Equals(Normalise(authentication), "sqlpassword", StringComparison.Ordinal))
        {
            refused = "authentication";
        }

        var integrated = IntegratedKeywords.Any(k => builder.TryGetValue(k, out var v) && Normalise(v) is "true" or "yes" or "sspi");
        return new ConnectionStringCredentials(PasswordKeywords.Any(builder.ContainsKey), integrated, refused);
    }

    /// <summary>True if <paramref name="connectionString"/> names a password (any driver's spelling); throws without echoing it if it can't be read.</summary>
    public static bool CarriesPassword(string connectionString) => Inspect(connectionString).CarriesPassword;

    internal static ConfigurationManager AddIamSecrets(
        ConfigurationManager configuration,
        IHostEnvironment environment,
        Func<string, string?> variables,
        Action<string> onLaterViolation)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        var directory = configuration[DirectoryKey];
        if (!string.IsNullOrWhiteSpace(directory))
        {
            ((IConfigurationBuilder)configuration).Add(SecretFiles.Read(directory.Trim()));
        }

        SecretSourceGuard.Ensure(configuration, environment, variables);

        // DL-124(k): a file that reloads or a source added after this point is checked again. The host already started, so a violation
        // can't be refused politely: the process stops, naming the setting but never its value.
        var recheck = ChangeToken.OnChange(((IConfigurationRoot)configuration).GetReloadToken, () =>
        {
            try
            {
                SecretSourceGuard.Ensure(configuration, environment, variables);
            }
            catch (InvalidOperationException ex)
            {
                onLaterViolation(ex.Message);
            }
        });
        Registrations.Add(configuration, recheck);
        return configuration;
    }

    private static string Normalise(object? value) =>
        (value?.ToString() ?? string.Empty).Replace(" ", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

    private static void StopTheProcess(string message) => Environment.FailFast($"DL-124: {message}");
}

/// <summary>What a connection string says about credentials (DL-124(k)).</summary>
/// <param name="CarriesPassword">It names a password (<c>Password</c>, <c>Pwd</c> or <c>Psw</c>).</param>
/// <param name="IntegratedSecurity">It signs in as the process's own operating-system identity, with no password.</param>
/// <param name="RefusedKeyword">A keyword that takes a credential from outside the secret files, or null.</param>
public sealed record ConnectionStringCredentials(bool CarriesPassword, bool IntegratedSecurity, string? RefusedKeyword);
