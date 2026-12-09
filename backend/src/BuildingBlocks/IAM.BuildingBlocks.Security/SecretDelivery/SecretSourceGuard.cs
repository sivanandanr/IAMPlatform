using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.Hosting;

namespace IAM.BuildingBlocks.Security.SecretDelivery;

/// <summary>
/// Outside Development, every secret must come from the secret files (DL-124). A value counts as coming from where configuration took
/// it: the last source that has it. Secret files and values set in code (tests; a deployment can't add those) are accepted; appsettings,
/// user secrets, environment variables, the command line or any other source stop the host. Messages name the setting and the kind of
/// source, never the value.
/// <list type="bullet">
/// <item>DL-124(k): no database driver may find a credential on its own. The variables drivers read (<see cref="DriverCredentialVariables"/>)
/// must be unset; a connection string may not name a password file, a client key or an authentication mode other than a password; and
/// every connection string needs its password file (<c>DatabasePasswords__&lt;name&gt;</c>) unless it uses Integrated Security.</item>
/// <item>Development turns these checks off, so it must not be claimed where a deployment runs: inside a container, or with a secret
/// directory set, a host that says Development stops.</item>
/// </list>
/// </summary>
public static class SecretSourceGuard
{
    /// <summary>Environment variables a database driver reads a credential from when its connection string has none.</summary>
    public static readonly IReadOnlyList<string> DriverCredentialVariables =
    [
        "PGPASSWORD",
        "PGPASSFILE",
        "PGSSLKEY",
        "AZURE_CLIENT_SECRET",
        "AZURE_CLIENT_CERTIFICATE_PATH",
        "AZURE_CLIENT_CERTIFICATE_PASSWORD",
        "AZURE_PASSWORD",
    ];

    private const string ConnectionStringsPrefix = "ConnectionStrings:";

    public static void Ensure(IConfigurationRoot configuration, IHostEnvironment environment) =>
        Ensure(configuration, environment, Environment.GetEnvironmentVariable);

    /// <summary>As <see cref="Ensure(IConfigurationRoot, IHostEnvironment)"/>, reading process variables through <paramref name="variables"/>.</summary>
    internal static void Ensure(IConfigurationRoot configuration, IHostEnvironment environment, Func<string, string?> variables)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(variables);
        if (environment.IsDevelopment())
        {
            EnsureDevelopmentIsLocal(configuration, variables);
            return;
        }

        foreach (var name in DriverCredentialVariables)
        {
            if (!string.IsNullOrEmpty(variables(name)))
            {
                throw new InvalidOperationException(
                    $"The environment variable {name} is set. A database driver reads a credential from it; outside Development credentials come only from the secret files ({SecretSettings.DirectoryKey}).");
            }
        }

        foreach (var (key, value) in configuration.AsEnumerable())
        {
            if (value is null)
            {
                continue;
            }

            if (SecretNames.IsSecret(key))
            {
                var source = SourceOf(configuration, key);
                if (!Accepted(source))
                {
                    throw new InvalidOperationException(
                        $"The secret {key} comes from {Describe(source)}. Outside Development secrets come only from the secret files ({SecretSettings.DirectoryKey}).");
                }
            }
            else if (key.StartsWith(ConnectionStringsPrefix, StringComparison.OrdinalIgnoreCase) && key.Count(c => c == ':') == 1)
            {
                EnsureConnectionString(configuration, key, value);
            }
        }
    }

    /// <summary>The source configuration took <paramref name="key"/> from: the last one that has it, looking inside chained configuration.</summary>
    internal static IConfigurationProvider? SourceOf(IConfigurationRoot configuration, string key)
    {
        foreach (var provider in configuration.Providers.Reverse())
        {
            if (provider is ChainedConfigurationProvider { Configuration: IConfigurationRoot inner })
            {
                if (SourceOf(inner, key) is { } found)
                {
                    return found;
                }

                continue;
            }

            if (provider.TryGet(key, out _))
            {
                return provider;
            }
        }

        return null;
    }

    private static void EnsureConnectionString(IConfigurationRoot configuration, string key, string value)
    {
        var name = key[ConnectionStringsPrefix.Length..];
        var passwordFile = $"{SecretSettings.DatabasePasswordsSection}__{name}";
        var credentials = SecretSettings.Inspect(value);
        if (credentials.RefusedKeyword is { } keyword)
        {
            throw new InvalidOperationException(
                $"{key} uses '{keyword}', which takes a credential from outside the secret files. Outside Development a login's password comes only from the secret file {passwordFile}.");
        }

        if (credentials.CarriesPassword)
        {
            if (!Accepted(SourceOf(configuration, key)))
            {
                throw new InvalidOperationException(
                    $"{key} carries a password. Outside Development put the password in the secret file {passwordFile} and leave it out of the connection string.");
            }

            return;
        }

        if (!credentials.IntegratedSecurity && string.IsNullOrEmpty(configuration[$"{SecretSettings.DatabasePasswordsSection}:{name}"]))
        {
            throw new InvalidOperationException(
                $"{key} has no password. Outside Development put it in the secret file {passwordFile} (or use Integrated Security); without one a database driver looks for a password elsewhere.");
        }
    }

    private static void EnsureDevelopmentIsLocal(IConfigurationRoot configuration, Func<string, string?> variables)
    {
        if (string.Equals(variables("DOTNET_RUNNING_IN_CONTAINER"), "true", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "The host runs as Development inside a container. Development turns the secret checks off and is for a developer's machine only; set the environment to the deployment's (for example Production).");
        }

        if (!string.IsNullOrWhiteSpace(configuration[SecretSettings.DirectoryKey]))
        {
            throw new InvalidOperationException(
                $"{SecretSettings.DirectoryKey} is set but the host runs as Development, which turns the secret checks off. A secret directory means a deployment: run it as Production or Staging.");
        }
    }

    // Exact types only: a subclass of the in-memory provider could load anything.
    private static bool Accepted(IConfigurationProvider? source) =>
        source is SecretFiles.Provider || source?.GetType() == typeof(MemoryConfigurationProvider);

    private static string Describe(IConfigurationProvider? source) => source switch
    {
        null => "an unknown source",
        Microsoft.Extensions.Configuration.EnvironmentVariables.EnvironmentVariablesConfigurationProvider => "an environment variable",
        Microsoft.Extensions.Configuration.CommandLine.CommandLineConfigurationProvider => "the command line",
        FileConfigurationProvider => "a configuration file",
        _ => "a source that is not the secret files",
    };
}
