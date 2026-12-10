using System.Data.Common;
using System.Security.Cryptography;
using IAM.BuildingBlocks.Persistence;
using IAM.Modules.Administration.Application.Access;
using IAM.Modules.Administration.Endpoints;
using IAM.Modules.Audit.Endpoints;
using IAM.Persistence.PostgreSql;
using IAM.Persistence.SqlServer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace IAM.Tools.LocalSeed;

/// <summary>
/// The tool's <c>setup</c> command: makes an empty local database ready in one command (P0-014, DL-127), or checks that it is (<c>--check</c>). Refused unless
/// <c>DOTNET_ENVIRONMENT=Development</c> and the database is on this machine. Run through <c>scripts/local-up</c> and
/// <c>scripts/local-health</c>, which start compose and pass the administrator password from <c>.env</c>.
/// </summary>
internal static class LocalSetupTool
{
    public const int Done = 0;
    public const int Failed = 1;
    public const int Refused = 2;

    public const string EnvironmentVariable = "DOTNET_ENVIRONMENT";

    /// <summary>The setup's own user secrets: the passwords it gave each login and the local keys, so a second run keeps them.</summary>
    public const string SetupSecretsId = "iam-platform-local-setup";

    /// <summary>Optional: another local administrator connection string (no password), for a non-default port.</summary>
    public const string AdminConnectionKey = "LocalSetup:AdminConnectionString";

    public const string BootstrapLogin = "iam_bootstrap_local";

    public const string Usage =
        """
        Usage: IAM.Tools.LocalSeed setup --out <existing absolute local directory>
               IAM.Tools.LocalSeed setup --check
          Needs DOTNET_ENVIRONMENT=Development, IAM_DB_PROVIDER, and the compose administrator password (MSSQL_SA_PASSWORD or
          POSTGRES_PASSWORD); scripts/local-up and scripts/local-health set them. See docs/runbooks/LOCAL_ENVIRONMENT.md.
        """;

    private const string Reason = "Local setup (DL-127)";

    internal sealed record Arguments(bool Check, string? Directory);

    internal sealed record Target(IIamDatabaseMigrator Migrator, IIamDatabaseProvider Provider, string AdminWithoutPassword, string Admin);

    public static async Task<int> RunAsync(
        string[] args, IConfiguration configuration, string? environmentName, TextWriter output, TimeProvider clock, Func<string, string> secretsPath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(secretsPath);
        var parsed = Parse(args);
        if (parsed is null)
        {
            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return Refused;
        }

        var (target, refusal) = Resolve(parsed, configuration, environmentName);
        if (target is null)
        {
            await output.WriteLineAsync($"Refused: {refusal} Nothing was changed.").ConfigureAwait(false);
            return Refused;
        }

        var run = new LocalSetupRun(target, output, secretsPath);
        try
        {
            return parsed.Check
                ? await run.CheckAsync(cancellationToken).ConfigureAwait(false)
                : await run.SetupAsync(Path.GetFullPath(parsed.Directory!), clock, cancellationToken).ConfigureAwait(false);
        }
        catch (SetupStoppedException ex)
        {
            await output.WriteLineAsync($"Stopped: {ex.Message}").ConfigureAwait(false);
            return Failed;
        }
        catch (SeedStoppedException ex)
        {
            await output.WriteLineAsync($"Stopped: {ex.Message}").ConfigureAwait(false);
            return Failed;
        }
        catch (DbException ex)
        {
            // The driver's message names the step's object or login, never a password: every password is a bound parameter.
            await output.WriteLineAsync($"Stopped: the database refused a step ({ex.GetType().Name}: {ex.Message}). Nothing after it was attempted.").ConfigureAwait(false);
            return Failed;
        }
    }

    internal static Arguments? Parse(string[] args) => args switch
    {
        ["--check"] => new Arguments(true, null),
        ["--out", var directory] when !string.IsNullOrWhiteSpace(directory) => new Arguments(false, directory),
        _ => null,
    };

    /// <summary>Every guard, before anything connects. The refusal names a setting, never its value.</summary>
    internal static (Target? Target, string? Refusal) Resolve(Arguments parsed, IConfiguration configuration, string? environmentName)
    {
        if (!string.Equals(environmentName, "Development", StringComparison.Ordinal))
        {
            return (null, "The local setup runs only with DOTNET_ENVIRONMENT=Development.");
        }

        if (!parsed.Check && (!Path.IsPathFullyQualified(parsed.Directory!) || parsed.Directory!.StartsWith(@"\\", StringComparison.Ordinal) || !Directory.Exists(parsed.Directory)))
        {
            return (null, "--out must be an existing absolute local directory.");
        }

        DatabaseProvider engine;
        try
        {
            engine = DatabaseProviderSetting.Parse(configuration[DatabaseProviderSetting.Key]);
        }
        catch (InvalidOperationException ex)
        {
            return (null, ex.Message);
        }

        var (migrator, provider, passwordKey, defaultAdmin) = engine == DatabaseProvider.SqlServer
            ? ((IIamDatabaseMigrator)new SqlServerDatabaseMigrator(), (IIamDatabaseProvider)new SqlServerDatabaseProvider(), "MSSQL_SA_PASSWORD",
                "Server=localhost,1433;Database=iam;User ID=sa;Encrypt=True;TrustServerCertificate=True")
            : (new PostgreSqlDatabaseMigrator(), new PostgreSqlDatabaseProvider(), "POSTGRES_PASSWORD",
                "Host=localhost;Port=5432;Database=iam;Username=iam_owner");
        var password = configuration[passwordKey];
        if (string.IsNullOrEmpty(password))
        {
            return (null, $"{passwordKey} is not set: run through scripts/local-up or scripts/local-health, which read it from .env.");
        }

        var admin = configuration[AdminConnectionKey] is { Length: > 0 } configured ? configured : defaultAdmin;
        try
        {
            var hosts = provider.HostsOf(admin);
            if (hosts.Count == 0 || hosts.Any(h => !LocalSeedTool.LocalHosts.Contains(h)))
            {
                return (null, $"{AdminConnectionKey} names a database host that isn't this machine. The local setup only runs against a local database.");
            }

            return (new Target(migrator, provider, admin, provider.WithPassword(admin, password)), null);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException)
        {
            return (null, $"{AdminConnectionKey} can't be read, or already carries a password.");
        }
    }

    internal static string NewPassword() =>
        "Aa1-" + RandomNumberGenerator.GetString("abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789", 32);

    /// <summary>
    /// The seed's HR file in full form, as the Lifecycle worker requires (DL-111): a directory given as <c>C:/a/b</c>, as Git Bash
    /// passes it, would otherwise give <c>C:/a/b\hr-joiners.json</c>, which the worker refuses (DL-128).
    /// </summary>
    internal static string HrFilePath(string directory) => Path.Combine(Path.GetFullPath(directory), SeedFiles.HrFileName);

    internal static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    internal static string Reasoned => Reason;
}

/// <summary>The steps themselves, for one database.</summary>
internal sealed class LocalSetupRun(LocalSetupTool.Target target, TextWriter output, Func<string, string> secretsPath)
{
    private const string PasswordPrefix = "LocalSetup:Passwords:";
    private const string KeyPrefix = "LocalSetup:Keys:";

    private static string Scripts => Path.Combine(AppContext.BaseDirectory, "db");

    public async Task<int> SetupAsync(string directory, TimeProvider clock, CancellationToken cancellationToken)
    {
        var migrator = target.Migrator;
        await migrator.EnsureDatabaseAsync(target.Admin, cancellationToken).ConfigureAwait(false);

        // Passwords and keys first, saved before any login exists, so a failed run never leaves a login whose password is lost.
        var store = UserSecretsFile.Open(secretsPath(LocalSetupTool.SetupSecretsId));
        var passwords = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var login in IamDatabaseSetup.Logins)
        {
            var stored = store.Get(PasswordPrefix + login);
            if (stored is null)
            {
                if (await migrator.LoginExistsAsync(target.Admin, login, cancellationToken).ConfigureAwait(false))
                {
                    throw new SetupStoppedException(
                        $"login {login} exists, but this setup has no password for it: the local database was set up another way. Recreate the local database (LOCAL_ENVIRONMENT.md §4, \"Delete data volumes\"), then run again.");
                }

                stored = LocalSetupTool.NewPassword();
                store.Set(PasswordPrefix + login, stored);
            }

            passwords[login] = stored;
        }

        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in new[] { "Audit", "HrHash", "Ledger" })
        {
            var stored = store.Get(KeyPrefix + name) ?? LocalSetupTool.NewKey();
            store.Set(KeyPrefix + name, stored);
            keys[name] = stored;
        }

        store.Save();

        var applied = await IamDatabaseSetup.RunAsync(migrator, target.Admin, Scripts, l => passwords[l], null, cancellationToken).ConfigureAwait(false);
        foreach (var schema in IamDatabaseSetup.MigrationOrder)
        {
            await output.WriteLineAsync(applied[schema].Count > 0
                ? $"created  schema {schema}: {applied[schema].Count} migrations applied"
                : $"exists   schema {schema}: no migration pending").ConfigureAwait(false);
        }

        foreach (var host in LocalHosts.All)
        {
            WriteHost(host, passwords, keys);
            await output.WriteLineAsync($"settings {host.Name} (user secrets)").ConfigureAwait(false);
        }

        await using var services = LocalSeedTool.Compose(ModuleConfiguration(passwords, keys));
        await AccessAsync(services, passwords, keys, cancellationToken).ConfigureAwait(false);

        var report = await new SeedRunner(services, new SeedActors(DevUsers.Author, DevUsers.Checker, DevUsers.Requester)).RunAsync(cancellationToken).ConfigureAwait(false);
        foreach (var line in report.Lines)
        {
            await output.WriteLineAsync(line).ConfigureAwait(false);
        }

        var wroteHr = SeedFiles.WriteHrFile(directory, clock);
        SeedFiles.WriteLifecycleSettings(directory);
        SeedFiles.WriteProvisioningSettings(directory, report.Applications[SeedPlan.DirectoryApplication]);
        WriteSeedSettings(directory, report.Applications[SeedPlan.DirectoryApplication]);
        await output.WriteLineAsync(wroteHr
            ? $"created  {SeedPlan.PersonCount} joiners in {SeedFiles.HrFileName}"
            : $"exists   {SeedFiles.HrFileName} (kept: an HR event is never resent with other content)").ConfigureAwait(false);
        await output.WriteLineAsync("Done: the local database is ready and seeded. Start the API and workers as LOCAL_ENVIRONMENT.md describes; scripts/local-health checks it.").ConfigureAwait(false);
        return LocalSetupTool.Done;
    }

    public async Task<int> CheckAsync(CancellationToken cancellationToken)
    {
        var migrator = target.Migrator;
        var problems = 0;
        var store = UserSecretsFile.Open(secretsPath(LocalSetupTool.SetupSecretsId));
        var passwords = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var login in IamDatabaseSetup.Logins)
        {
            if (store.Get(PasswordPrefix + login) is not { } password)
            {
                problems++;
                await output.WriteLineAsync($"missing  login {login}: no password stored; run scripts/local-up").ConfigureAwait(false);
                continue;
            }

            try
            {
                var connection = await migrator.OpenAsync(migrator.WithLogin(target.Admin, login, password), cancellationToken).ConfigureAwait(false);
                await connection.DisposeAsync().ConfigureAwait(false);
                passwords[login] = password;
                await output.WriteLineAsync($"ok       login {login}").ConfigureAwait(false);
            }
            catch (DbException ex)
            {
                problems++;
                await output.WriteLineAsync($"failed   login {login} ({ex.GetType().Name})").ConfigureAwait(false);
            }
        }

        if (passwords.TryGetValue(IamDatabaseSetup.MigratorLogin, out var migratorPassword))
        {
            var connection = migrator.WithLogin(target.Admin, IamDatabaseSetup.MigratorLogin, migratorPassword);
            foreach (var schema in IamDatabaseSetup.MigrationOrder)
            {
                var pending = await migrator.PendingAsync(schema, connection, cancellationToken).ConfigureAwait(false);
                problems += pending.Count > 0 ? 1 : 0;
                await output.WriteLineAsync(pending.Count == 0 ? $"ok       schema {schema}" : $"pending  schema {schema}: {pending.Count} migrations; run scripts/local-up").ConfigureAwait(false);
            }
        }

        foreach (var host in LocalHosts.All)
        {
            var secrets = UserSecretsFile.Open(secretsPath(host.UserSecretsId));
            var missing = host.Logins.Keys.Where(s => secrets.Get($"ConnectionStrings:{s}") is null || secrets.Get($"DatabasePasswords:{s}") is null).ToList();
            problems += missing.Count > 0 ? 1 : 0;
            await output.WriteLineAsync(missing.Count == 0
                ? $"ok       settings {host.Name}"
                : $"missing  settings {host.Name}: {string.Join(", ", missing)}; run scripts/local-up").ConfigureAwait(false);
        }

        if (passwords.Count == IamDatabaseSetup.Logins.Count && KeysOf(store) is { } keys)
        {
            await using var services = LocalSeedTool.Compose(ModuleConfiguration(passwords, keys));
            var admin = await As(services, DevUsers.Admin, a => a.OwnPermissionsAsync(DevUsers.Admin, cancellationToken)).ConfigureAwait(false);
            var held = new List<string>();
            foreach (var (subject, role) in DevUsers.Roles)
            {
                var roles = await As(services, DevUsers.Admin, a => a.OwnPermissionsAsync(subject, cancellationToken)).ConfigureAwait(false);
                if (!roles.Roles.Contains(role, StringComparer.Ordinal))
                {
                    held.Add(role);
                }
            }

            var ready = admin.ModelVersion > 0 && held.Count == 0;
            problems += ready ? 0 : 1;
            await output.WriteLineAsync(ready ? "ok       access control and the seed's roles" : "missing  access control or the seed's roles; run scripts/local-up").ConfigureAwait(false);
        }

        await output.WriteLineAsync(problems == 0 ? "Healthy: the local database is ready." : $"Not healthy: {problems} problems.").ConfigureAwait(false);
        return problems == 0 ? LocalSetupTool.Done : LocalSetupTool.Failed;
    }

    /// <summary>The access bootstrap (once) and the role changes the seed needs, each proposed by one person and approved by another.</summary>
    private async Task AccessAsync(IServiceProvider services, Dictionary<string, string> passwords, Dictionary<string, string> keys, CancellationToken cancellationToken)
    {
        var admin = await As(services, DevUsers.Admin, a => a.OwnPermissionsAsync(DevUsers.Admin, cancellationToken)).ConfigureAwait(false);
        if (admin.ModelVersion == 0)
        {
            await BootstrapAsync(passwords, keys, cancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync("created  access control: dev.admin is IAM Administrator, dev.approver is IAM Manager").ConfigureAwait(false);
        }
        else
        {
            var approver = await As(services, DevUsers.Admin, a => a.OwnPermissionsAsync(DevUsers.Approver, cancellationToken)).ConfigureAwait(false);
            if (!admin.Roles.Contains("iam-administrator", StringComparer.Ordinal) || !approver.Roles.Contains("iam-manager", StringComparer.Ordinal))
            {
                throw new SetupStoppedException(
                    "access control was set up with other people than dev.admin and dev.approver. Make the role changes in the portal, or recreate the local database.");
            }

            await output.WriteLineAsync("exists   access control").ConfigureAwait(false);
        }

        foreach (var (subject, role) in DevUsers.Roles)
        {
            var username = DevUsers.ByUsername.Single(u => u.Value == subject).Key;
            var what = $"role {role} for {username}";
            var current = await As(services, DevUsers.Admin, a => a.OwnPermissionsAsync(subject, cancellationToken)).ConfigureAwait(false);
            if (current.Roles.Contains(role, StringComparer.Ordinal))
            {
                await output.WriteLineAsync($"exists   {what}").ConfigureAwait(false);
                continue;
            }

            try
            {
                var proposed = await As(services, DevUsers.Admin, a => a.ProposeChangeAsync(
                    new AccessChangeInput(AccessChangeKinds.AssignRole, Subject: subject, RoleCode: role), LocalSetupTool.Reasoned, cancellationToken)).ConfigureAwait(false);
                await As(services, DevUsers.Approver, a => a.ApproveChangeAsync(proposed.Id, LocalSetupTool.Reasoned, cancellationToken)).ConfigureAwait(false);
            }
            catch (Exception ex) when (AccessFailures.Classify(ex, out _) != AccessFailureKind.None)
            {
                AccessFailures.Classify(ex, out var code);
                throw new SetupStoppedException($"{what}: refused ({code ?? ex.GetType().Name}).", ex);
            }

            await output.WriteLineAsync($"created  {what} (proposed by dev.admin, approved by dev.approver)").ConfigureAwait(false);
        }
    }

    /// <summary>The one-time bootstrap through its own short-lived login, which is removed again however the step ends (DL-063a).</summary>
    private async Task BootstrapAsync(Dictionary<string, string> passwords, Dictionary<string, string> keys, CancellationToken cancellationToken)
    {
        var migrator = target.Migrator;
        var password = LocalSetupTool.NewPassword();
        await IamDatabaseSetup.RunScriptAsync(migrator, target.Admin, Scripts, "grant-access-bootstrap.sql",
            [("@BootstrapLogin", "iam_bootstrap.login", LocalSetupTool.BootstrapLogin), ("@BootstrapPassword", "iam_bootstrap.password", password)], cancellationToken).ConfigureAwait(false);
        try
        {
            var configuration = ModuleConfiguration(passwords, keys);
            var services = new ServiceCollection();
            services.AddSingleton(target.Provider);
            services.AddSingleton<IIamConnectionStrings>(new ConfigurationOnly(migrator.WithLogin(target.Admin, LocalSetupTool.BootstrapLogin, password)));
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton<IAuditActorAccessor>(new FixedActor("system:bootstrap:local-setup"));
            services.AddLogging();
            services.AddAuditModule(configuration);
            services.AddAdministrationModule();
            await using var root = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
            var result = await AccessBootstrap.RunAsync(root, DevUsers.Admin, DevUsers.Approver, new BootstrapEvidence("local-setup", Environment.UserName, Environment.MachineName), cancellationToken).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                throw new SetupStoppedException($"access bootstrap: refused ({result.RefusalCode ?? result.Failure.ToString()}).");
            }
        }
        finally
        {
            await IamDatabaseSetup.RunScriptAsync(migrator, target.Admin, Scripts, "revoke-access-bootstrap.sql",
                [("@BootstrapLogin", "iam_bootstrap.login", LocalSetupTool.BootstrapLogin)], CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>The settings the modules read, held in memory for this run: never written anywhere.</summary>
    private IConfiguration ModuleConfiguration(Dictionary<string, string> passwords, Dictionary<string, string> keys)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [DatabaseProviderSetting.Key] = target.Provider.Provider.ToString(),
            ["Audit:Integrity:ActiveKeyId"] = LocalHosts.KeyId,
            [$"Audit:Integrity:Keys:{LocalHosts.KeyId}"] = keys["Audit"],
        };
        foreach (var schema in LocalSeedTool.Schemas)
        {
            var login = IamDatabaseSetup.Login(schema);
            values[$"ConnectionStrings:{schema}"] = target.Migrator.LoginOnly(target.AdminWithoutPassword, login);
            values[$"DatabasePasswords:{schema}"] = passwords[login];
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private void WriteHost(LocalHost host, Dictionary<string, string> passwords, Dictionary<string, string> keys)
    {
        var secrets = UserSecretsFile.Open(secretsPath(host.UserSecretsId));
        secrets.Set(DatabaseProviderSetting.Key, target.Provider.Provider.ToString());
        foreach (var (schema, login) in host.Logins)
        {
            secrets.Set($"ConnectionStrings:{schema}", target.Migrator.LoginOnly(target.AdminWithoutPassword, login));
            secrets.Set($"DatabasePasswords:{schema}", passwords[login]);
        }

        if (host.Audit)
        {
            SetKey(secrets, "Audit:Integrity", keys["Audit"]);
        }

        if (host.HrHashKey is { } hrHash)
        {
            SetKey(secrets, hrHash, keys["HrHash"]);
        }

        if (host.LedgerKey is { } ledger)
        {
            SetKey(secrets, ledger, keys["Ledger"]);
        }

        secrets.Save();
    }

    /// <summary>Points the Lifecycle worker at the seed's HR file and binds the seed's directory application to the mock AD connector.</summary>
    private void WriteSeedSettings(string directory, Guid directoryApplication)
    {
        var lifecycle = UserSecretsFile.Open(secretsPath(LocalHosts.Named("IAM.Workers.Lifecycle").UserSecretsId));
        lifecycle.Set("Lifecycle:MockHr:Source", SeedPlan.HrSource);
        lifecycle.Set("Lifecycle:MockHr:Path", LocalSetupTool.HrFilePath(directory));
        lifecycle.Save();

        var provisioning = UserSecretsFile.Open(secretsPath(LocalHosts.Named("IAM.Workers.Provisioning").UserSecretsId));
        provisioning.Set("Provisioning:Connectors:0:ApplicationId", directoryApplication.ToString("D"));
        provisioning.Set("Provisioning:Connectors:0:ConnectorKey", "mock-ad");
        provisioning.Set("Provisioning:Connectors:0:AccountContainer", "OU=Users,DC=corp,DC=test");
        provisioning.Set("Provisioning:Connectors:0:GroupContainer", "OU=Groups,DC=corp,DC=test");
        provisioning.Save();
    }

    private static void SetKey(UserSecretsFile secrets, string prefix, string key)
    {
        secrets.Set($"{prefix}:ActiveKeyId", LocalHosts.KeyId);
        secrets.Set($"{prefix}:Keys:{LocalHosts.KeyId}", key);
    }

    private static Dictionary<string, string>? KeysOf(UserSecretsFile store) =>
        store.Get(KeyPrefix + "Audit") is { } audit ? new Dictionary<string, string>(StringComparer.Ordinal) { ["Audit"] = audit } : null;

    private static async Task<T> As<T>(IServiceProvider services, string actor, Func<IAccessAdministration, Task<T>> call)
    {
        var scope = services.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            scope.ServiceProvider.GetRequiredService<SeedActor>().Act(actor);
            return await call(scope.ServiceProvider.GetRequiredService<IAccessAdministration>()).ConfigureAwait(false);
        }
    }

    private sealed class ConfigurationOnly(string connectionString) : IIamConnectionStrings
    {
        public string ForSchema(string schema) => string.Equals(schema, "configuration", StringComparison.Ordinal)
            ? connectionString
            : throw new InvalidOperationException("The bootstrap step only connects to schema 'configuration'.");
    }

    private sealed class FixedActor(string actor) : IAuditActorAccessor
    {
        public string? CurrentActor { get; } = actor;
    }
}

/// <summary>A step found something it must not change; nothing after it was attempted.</summary>
internal sealed class SetupStoppedException(string message, Exception? inner = null) : Exception(message, inner);
