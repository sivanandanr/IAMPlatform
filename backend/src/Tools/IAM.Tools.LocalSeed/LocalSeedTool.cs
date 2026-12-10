using IAM.BuildingBlocks.Abstractions.People;
using IAM.BuildingBlocks.Persistence;
using IAM.BuildingBlocks.Security.SecretDelivery;
using IAM.Modules.Account.Endpoints;
using IAM.Modules.Administration.Endpoints;
using IAM.Modules.Audit.Endpoints;
using IAM.Modules.Catalog.Endpoints;
using IAM.Modules.Identity.Endpoints;
using IAM.Modules.Organization.Endpoints;
using IAM.Modules.Policy.Endpoints;
using IAM.Persistence.PostgreSql;
using IAM.Persistence.SqlServer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace IAM.Tools.LocalSeed;

/// <summary>
/// The local seed command (P0-014, DL-126). It refuses, before connecting, unless: the environment is Development; every module database
/// it would use is on this machine; the maker, checker and owner are three sign-in ids where the checker is neither of the others; and
/// the output directory is an existing absolute path. It grants no permission: the maker and checker must already hold their roles.
/// </summary>
internal static class LocalSeedTool
{
    public const int Done = 0;
    public const int Failed = 1;
    public const int Refused = 2;

    public const string EnvironmentVariable = "DOTNET_ENVIRONMENT";

    public const string Usage =
        "Usage: IAM.Tools.LocalSeed --maker <sign-in id> --checker <sign-in id> --owner <sign-in id> --out <absolute directory>\n"
        + "Local only (Development, a database on this machine). The maker needs the Policy author and Application administrator roles, the\n"
        + "checker the Policy checker and Application checker roles. See docs/runbooks/LOCAL_SEED_DATASET.md.";

    /// <summary>Host names that are this machine. Anything else, including a host name that resolves here, is refused.</summary>
    internal static readonly HashSet<string> LocalHosts = new(StringComparer.OrdinalIgnoreCase) { "localhost", "127.0.0.1", "::1", "(local)", "." };

    /// <summary>Module schemas whose services the seed composes; each needs its own connection string, as in the API.</summary>
    internal static readonly string[] Schemas = ["identity", "organization", "catalog", "policy", "configuration", "audit", "account"];

    public static async Task<int> RunAsync(string[] args, IConfiguration configuration, string? environmentName, TextWriter output, TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(output);
        var parsed = Parse(args);
        if (parsed is null)
        {
            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return Refused;
        }

        var refusal = Refusal(parsed, configuration, environmentName);
        if (refusal is not null)
        {
            await output.WriteLineAsync($"Refused: {refusal} Nothing was changed.").ConfigureAwait(false);
            return Refused;
        }

        await using var services = Compose(configuration);
        SeedReport report;
        try
        {
            report = await new SeedRunner(services, parsed.Actors).RunAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SeedStoppedException ex)
        {
            await output.WriteLineAsync($"Stopped: {ex.Message}").ConfigureAwait(false);
            return Failed;
        }

        var wroteHr = SeedFiles.WriteHrFile(parsed.Directory, clock);
        SeedFiles.WriteLifecycleSettings(parsed.Directory);
        SeedFiles.WriteProvisioningSettings(parsed.Directory, report.Applications[SeedPlan.DirectoryApplication]);
        foreach (var line in report.Lines)
        {
            await output.WriteLineAsync(line).ConfigureAwait(false);
        }

        await output.WriteLineAsync(wroteHr
            ? $"created  {SeedPlan.PersonCount} joiners in {SeedFiles.HrFileName}"
            : $"exists   {SeedFiles.HrFileName} (kept: an HR event is never resent with other content)").ConfigureAwait(false);
        await output.WriteLineAsync($"Done: {report.Created} created, {report.Existing} already there. Start the Lifecycle worker with {SeedFiles.LifecycleSettingsName} to record the people.").ConfigureAwait(false);
        return Done;
    }

    internal sealed record Arguments(SeedActors Actors, string Directory);

    internal static Arguments? Parse(string[] args)
    {
        if (args is null || args.Length != 8)
        {
            return null;
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i += 2)
        {
            if (args[i] is not ("--maker" or "--checker" or "--owner" or "--out") || !values.TryAdd(args[i], args[i + 1]))
            {
                return null;
            }
        }

        return new Arguments(new SeedActors(values["--maker"], values["--checker"], values["--owner"]), values["--out"]);
    }

    /// <summary>Why the seed must not run, or null. Names settings, never their values.</summary>
    internal static string? Refusal(Arguments parsed, IConfiguration configuration, string? environmentName)
    {
        if (!string.Equals(environmentName, Environments.Development, StringComparison.Ordinal))
        {
            return $"the seed runs only with {EnvironmentVariable}=Development.";
        }

        var (maker, checker, owner) = (parsed.Actors.Maker, parsed.Actors.Checker, parsed.Actors.Owner);
        if (!SignInIds.IsSignInId(maker) || !SignInIds.IsSignInId(checker) || !SignInIds.IsSignInId(owner))
        {
            return "--maker, --checker and --owner must be sign-in ids, never a platform principal.";
        }

        if (string.Equals(maker, checker, StringComparison.Ordinal) || string.Equals(owner, checker, StringComparison.Ordinal))
        {
            return "the checker must be a different person from the maker and from the owner.";
        }

        if (!Path.IsPathFullyQualified(parsed.Directory) || parsed.Directory.StartsWith(@"\\", StringComparison.Ordinal) || !Directory.Exists(parsed.Directory))
        {
            return "--out must be an existing absolute local directory.";
        }

        IIamDatabaseProvider provider;
        try
        {
            provider = Provider(configuration);
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }

        foreach (var schema in Schemas)
        {
            var connectionString = configuration.GetConnectionString(schema);
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                return $"ConnectionStrings:{schema} is not set.";
            }

            IReadOnlyList<string> hosts;
            try
            {
                hosts = provider.HostsOf(connectionString);
            }
            catch (InvalidOperationException ex)
            {
                return $"ConnectionStrings:{schema}: {ex.Message}";
            }

            if (hosts.Count == 0 || hosts.Any(h => !LocalHosts.Contains(h)))
            {
                return $"ConnectionStrings:{schema} names a database host that isn't this machine; the seed writes only to a local database.";
            }
        }

        return null;
    }

    /// <summary>The same modules and settings as the API, with the seed's own actor in place of the signed-in user.</summary>
    internal static ServiceProvider Compose(IConfiguration configuration, Action<IServiceCollection>? replace = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(configuration);
        services.AddSingleton(Provider(configuration));
        services.AddSingleton<IIamConnectionStrings>(sp => new SecretConnectionStrings(configuration, sp.GetRequiredService<IIamDatabaseProvider>()));
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<SeedActor>();
        services.AddScoped<IAuditActorAccessor>(sp => sp.GetRequiredService<SeedActor>());
        services.AddLogging();
        services.AddSingleton(IAM.Modules.Identity.Application.People.PersonLinkEvidenceSettings.Create(null));
        services.AddIdentityModule();
        services.AddOrganizationModule();
        services.AddCatalogModule();

        // DL-129: the Account module for the naming rule only. The seed makes and requests no accounts, so the account review
        // gate (which reads provisioning items) is one that always says "needs review": it fails closed if anything asks.
        services.AddScoped<IAM.Modules.Account.Contracts.IAccountReviewGate, ClosedAccountReviewGate>();
        services.AddAccountModule();
        services.AddPolicyModule();
        services.AddAuditModule(configuration);
        services.AddAdministrationModule();
        replace?.Invoke(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private static IIamDatabaseProvider Provider(IConfiguration configuration) =>
        DatabaseProviderSetting.Parse(configuration[DatabaseProviderSetting.Key]) switch
        {
            DatabaseProvider.SqlServer => new SqlServerDatabaseProvider(),
            DatabaseProvider.PostgreSql => new PostgreSqlDatabaseProvider(),
            _ => throw new InvalidOperationException("Unsupported database provider."),
        };

    /// <summary>The tool's settings, read like the API's in Development: environment variables and the API's user secrets, then secret files.</summary>
    public static IConfiguration Configure(string? environmentName)
    {
        var configuration = new ConfigurationManager();
        try
        {
            configuration.AddUserSecrets(typeof(LocalSeedTool).Assembly, optional: true);
            configuration.AddEnvironmentVariables();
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

        public string ApplicationName { get; set; } = "IAM.Tools.LocalSeed";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

/// <summary>
/// The seed's account review gate (DL-129): every account needs a review and every owner waits, so nothing the seed could
/// ever be asked to do with an account goes ahead. The seed itself only defines a naming rule, which never asks.
/// </summary>
internal sealed class ClosedAccountReviewGate : IAM.Modules.Account.Contracts.IAccountReviewGate
{
    public Task<bool> NeedsReviewAsync(Guid accountId, CancellationToken cancellationToken) => Task.FromResult(true);

    public Task<bool> AnyNeedsReviewAsync(Guid applicationId, string owner, CancellationToken cancellationToken) => Task.FromResult(true);

    public Task<bool> PersonAccountWaitsAsync(Guid applicationId, Guid personId, CancellationToken cancellationToken) => Task.FromResult(true);

    public Task<bool> LinkedAccountWaitsAsync(Guid applicationId, string signInId, CancellationToken cancellationToken) => Task.FromResult(true);
}
