using System.Data.Common;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace IAM.BuildingBlocks.Security.Secrets;

/// <summary>
/// Adds a host's secret files to its configuration and checks where every secret came from (DL-124). Hosts call
/// <see cref="AddIamSecrets"/> once every other configuration source is in and before anything reads a setting.
/// <list type="bullet">
/// <item><c>Secrets:Directory</c> names the directory (an absolute path; it must exist). Unset, it is <c>/run/secrets</c> when that
/// exists outside Development, and nothing in Development (user secrets there).</item>
/// <item>Outside Development a host stops if a secret (<see cref="SecretNames"/>) comes from anywhere but its secret files or code, or
/// if a connection string from ordinary configuration carries a password: the password belongs in <c>DatabasePasswords__&lt;schema&gt;</c>.</item>
/// </list>
/// </summary>
public static class SecretSettings
{
    /// <summary>The setting naming the secret directory.</summary>
    public const string DirectoryKey = "Secrets:Directory";

    /// <summary>Where container platforms mount secrets by default.</summary>
    public const string DefaultDirectory = "/run/secrets";

    /// <summary>The section holding each module login's password (secret files only outside Development).</summary>
    public const string DatabasePasswordsSection = "DatabasePasswords";

    private static readonly string[] PasswordKeywords = ["password", "pwd", "psw"];

    public static ConfigurationManager AddIamSecrets(this ConfigurationManager configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        var directory = configuration[DirectoryKey];
        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = !environment.IsDevelopment() && Directory.Exists(DefaultDirectory) ? DefaultDirectory : null;
        }

        if (directory is not null)
        {
            ((IConfigurationBuilder)configuration).Add(SecretFiles.Read(directory.Trim()));
        }

        SecretSourceGuard.Ensure(configuration, environment);
        return configuration;
    }

    /// <summary>True if <paramref name="connectionString"/> names a password (any driver's spelling); throws without echoing it if it can't be read.</summary>
    public static bool CarriesPassword(string connectionString)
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

        return PasswordKeywords.Any(builder.ContainsKey);
    }
}
