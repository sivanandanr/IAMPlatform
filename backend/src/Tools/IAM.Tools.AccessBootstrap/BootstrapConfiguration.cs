using IAM.BuildingBlocks.Security.SecretDelivery;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace IAM.Tools.AccessBootstrap;

/// <summary>
/// DL-124b: the tool's settings, read like a host's (ADR-0031). Ordinary settings (<c>IAM_DB_PROVIDER</c>, the bootstrap connection
/// string without its password, <c>Secrets__Directory</c>) come from the environment; the secrets (<c>DatabasePasswords__bootstrap</c>
/// and the audit key) only from secret files. Unless <c>DOTNET_ENVIRONMENT</c> is <c>Development</c>, a secret from anywhere else,
/// or a connection string carrying a password, stops the tool before it connects.
/// </summary>
internal static class BootstrapConfiguration
{
    public const string EnvironmentVariable = "DOTNET_ENVIRONMENT";

    /// <summary>The secret holding the bootstrap login's password (<c>DatabasePasswords__bootstrap</c>).</summary>
    public const string PasswordKey = SecretSettings.DatabasePasswordsSection + ":bootstrap";

    /// <summary>
    /// Adds <paramref name="addSources"/>, then the secret files, then checks where each secret came from. Throws
    /// <see cref="InvalidOperationException"/> (naming the setting, never its value) when a check fails. An unset or blank
    /// environment name means Production.
    /// </summary>
    public static IConfiguration Build(string? environmentName, Action<IConfigurationBuilder> addSources)
    {
        ArgumentNullException.ThrowIfNull(addSources);
        var configuration = new ConfigurationManager();
        try
        {
            addSources(configuration);
            configuration.AddIamSecrets(new ToolEnvironment(string.IsNullOrWhiteSpace(environmentName) ? Environments.Production : environmentName));
            return configuration;
        }
        catch
        {
            configuration.Dispose();
            throw;
        }
    }

    private sealed class ToolEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "IAM.Tools.AccessBootstrap";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
