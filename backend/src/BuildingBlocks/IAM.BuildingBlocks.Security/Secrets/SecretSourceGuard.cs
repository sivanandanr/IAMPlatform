using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.Hosting;

namespace IAM.BuildingBlocks.Security.Secrets;

/// <summary>
/// Outside Development, every secret must come from the secret files (DL-124). A value counts as coming from where configuration took
/// it: the last source that has it. Secret files and values set in code (tests; a deployment can't add those) are accepted; appsettings,
/// user secrets, environment variables, the command line or any other source stop the host. Messages name the setting and the kind of
/// source, never the value.
/// </summary>
public static class SecretSourceGuard
{
    public static void Ensure(IConfigurationRoot configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        if (environment.IsDevelopment())
        {
            return;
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
            else if (key.StartsWith("ConnectionStrings:", StringComparison.OrdinalIgnoreCase) && key.Count(c => c == ':') == 1
                && !Accepted(SourceOf(configuration, key)) && SecretSettings.CarriesPassword(value))
            {
                var schema = key["ConnectionStrings:".Length..];
                throw new InvalidOperationException(
                    $"{key} carries a password. Outside Development put the password in the secret file {SecretSettings.DatabasePasswordsSection}__{schema} and leave it out of the connection string.");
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

    private static bool Accepted(IConfigurationProvider? source) => source is SecretFiles.Provider or MemoryConfigurationProvider;

    private static string Describe(IConfigurationProvider? source) => source switch
    {
        null => "an unknown source",
        Microsoft.Extensions.Configuration.EnvironmentVariables.EnvironmentVariablesConfigurationProvider => "an environment variable",
        Microsoft.Extensions.Configuration.CommandLine.CommandLineConfigurationProvider => "the command line",
        FileConfigurationProvider => "a configuration file",
        _ => "a source that is not the secret files",
    };
}
