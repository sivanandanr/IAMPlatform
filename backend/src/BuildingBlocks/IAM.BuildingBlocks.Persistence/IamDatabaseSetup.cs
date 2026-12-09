using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace IAM.BuildingBlocks.Persistence;

/// <summary>
/// Creates connections and applies a module's migrations for one engine (DL-127). Implemented by IAM.Persistence.SqlServer and
/// IAM.Persistence.PostgreSql. Only setup code uses it (the parity tests and the local setup tool); no host registers it.
/// </summary>
public interface IIamDatabaseMigrator
{
    DatabaseProvider Provider { get; }

    /// <summary>The schemas this engine has migrations for.</summary>
    IReadOnlyCollection<string> Schemas { get; }

    /// <summary>Opens a connection with the driver's own type.</summary>
    Task<DbConnection> OpenAsync(string connectionString, CancellationToken cancellationToken);

    /// <summary>
    /// <paramref name="connectionString"/> with <paramref name="login"/> and <paramref name="password"/> in place of its own login, set by the
    /// driver's builder; no pooling, so a dropped or changed login is never reused from a pool.
    /// </summary>
    string WithLogin(string connectionString, string login, string password);

    /// <summary><paramref name="connectionString"/> with <paramref name="login"/> as its login and no password: the form hosts keep (DL-124).</summary>
    string LoginOnly(string connectionString, string login);

    /// <summary>The migrations of <paramref name="schema"/> not yet applied, read as the login in <paramref name="connectionString"/>.</summary>
    Task<IReadOnlyList<string>> PendingAsync(string schema, string connectionString, CancellationToken cancellationToken);

    /// <summary>Whether a server login (SQL Server) or role (PostgreSQL) named <paramref name="login"/> exists, read as administrator.</summary>
    Task<bool> LoginExistsAsync(string adminConnectionString, string login, CancellationToken cancellationToken);

    /// <summary>
    /// Creates the database <paramref name="adminConnectionString"/> names if it doesn't exist (SQL Server; on PostgreSQL the server's
    /// own setup creates it, and a missing database is reported by the first connection).
    /// </summary>
    Task EnsureDatabaseAsync(string adminConnectionString, CancellationToken cancellationToken);

    /// <summary>Applies the pending migrations of <paramref name="schema"/> as the login in <paramref name="connectionString"/>; returns what it applied.</summary>
    Task<IReadOnlyList<string>> MigrateAsync(string schema, string connectionString, CancellationToken cancellationToken);
}

/// <summary>A module schema and its runtime login.</summary>
public sealed record ModuleLogin(string Schema, string Login);

/// <summary>
/// The order in which an empty database is made ready (DL-127): module logins and schemas through the reviewed
/// <c>bootstrap-module.sql</c>, the audit roles through <c>grant-audit-role.sql</c>, each module's migrations as the migrator, the HR
/// worker's Identity login and the API's read-only Lifecycle login through their grant scripts. Every script input is a bound parameter.
/// Every step can run again: logins that exist keep their passwords, applied migrations are skipped, grants are repeated harmlessly.
/// The parity tests and the local setup tool both run it, so the tests cover the tool's path.
/// </summary>
public static class IamDatabaseSetup
{
    public const string MigratorLogin = "iam_migrator";
    public const string IdentityHrLogin = "iam_app_identity_hr";
    public const string LifecycleReaderLogin = "iam_app_lifecycle_reader";
    public const string AuditWriterRole = "iam_audit_writer";
    public const string AuditReaderRole = "iam_audit_reader";

    /// <summary>Every module schema and its own login, in bootstrap order.</summary>
    public static readonly IReadOnlyList<ModuleLogin> Modules =
    [
        new("identity", "iam_app_identity"),
        new("audit", "iam_app_audit"),
        new("configuration", "iam_app_administration"),
        new("catalog", "iam_app_catalog"),
        new("organization", "iam_app_organization"),
        new("workflow", "iam_app_workflow"),
        new("notification", "iam_app_notification"),
        new("account", "iam_app_account"),
        new("policy", "iam_app_policy"),
        new("request", "iam_app_request"),
        new("provisioning", "iam_app_provisioning"),
        new("lifecycle", "iam_app_lifecycle"),
    ];

    /// <summary>Migration order: Identity before the HR login's grant, Audit after its roles exist, Lifecycle before the reader's grant.</summary>
    public static readonly IReadOnlyList<string> MigrationOrder =
        ["identity", "audit", "configuration", "catalog", "organization", "workflow", "account", "policy", "request", "provisioning", "lifecycle", "notification"];

    /// <summary>Every login the setup makes.</summary>
    public static IReadOnlyList<string> Logins =>
        [MigratorLogin, .. Modules.Select(m => m.Login), IdentityHrLogin, LifecycleReaderLogin];

    /// <summary>
    /// Runs every step against the database <paramref name="adminConnectionString"/> names, as its administrator. <paramref name="passwordOf"/>
    /// gives each login's password; <paramref name="extraModules"/> are bootstrapped and granted the audit writer role but not migrated
    /// (the parity tests' probe schema). Returns, per schema, the migrations this run applied.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> RunAsync(
        IIamDatabaseMigrator migrator,
        string adminConnectionString,
        string scriptsDirectory,
        Func<string, string> passwordOf,
        IReadOnlyList<ModuleLogin>? extraModules,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(migrator);
        ArgumentNullException.ThrowIfNull(passwordOf);
        var missing = MigrationOrder.Except(migrator.Schemas, StringComparer.Ordinal).ToList();
        if (missing.Count > 0 || migrator.Schemas.Count != MigrationOrder.Count)
        {
            throw new InvalidOperationException("The engine's migrations and the setup's module list differ.");
        }

        var modules = Modules.Concat(extraModules ?? []).ToList();
        foreach (var module in modules)
        {
            await RunScriptAsync(migrator, adminConnectionString, scriptsDirectory, "bootstrap-module.sql",
                [
                    ("@Schema", "iam_bootstrap.schema", module.Schema),
                    ("@MigratorLogin", "iam_bootstrap.migrator_login", MigratorLogin),
                    ("@MigratorPassword", "iam_bootstrap.migrator_password", passwordOf(MigratorLogin)),
                    ("@AppLogin", "iam_bootstrap.app_login", module.Login),
                    ("@AppPassword", "iam_bootstrap.app_password", passwordOf(module.Login)),
                ], cancellationToken).ConfigureAwait(false);
        }

        // Every module runtime login may append audit events in its own transaction; only the audit login may read them (ADR-0018).
        // The roles must exist before the audit migration grants to them. Notification writes no audit events.
        foreach (var module in modules.Where(m => m.Schema != "notification"))
        {
            await GrantAuditRoleAsync(migrator, adminConnectionString, scriptsDirectory, module.Login, AuditWriterRole, cancellationToken).ConfigureAwait(false);
        }

        await GrantAuditRoleAsync(migrator, adminConnectionString, scriptsDirectory, Login("audit"), AuditReaderRole, cancellationToken).ConfigureAwait(false);

        var applied = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var migratorConnection = migrator.WithLogin(adminConnectionString, MigratorLogin, passwordOf(MigratorLogin));
        foreach (var schema in MigrationOrder)
        {
            applied[schema] = await migrator.MigrateAsync(schema, migratorConnection, cancellationToken).ConfigureAwait(false);
            if (schema == "identity")
            {
                // The HR worker's narrow Identity login (DL-113, M4), after the Identity migrations.
                await RunScriptAsync(migrator, adminConnectionString, scriptsDirectory, "grant-identity-hr.sql",
                    [("@HrLogin", "iam_bootstrap.hr_login", IdentityHrLogin), ("@HrPassword", "iam_bootstrap.hr_password", passwordOf(IdentityHrLogin))],
                    cancellationToken).ConfigureAwait(false);
            }
            else if (schema == "lifecycle")
            {
                // The API's read-only Lifecycle login (DL-116), after the Lifecycle migrations.
                await RunScriptAsync(migrator, adminConnectionString, scriptsDirectory, "grant-lifecycle-reader.sql",
                    [("@ReaderLogin", "iam_bootstrap.reader_login", LifecycleReaderLogin), ("@ReaderPassword", "iam_bootstrap.reader_password", passwordOf(LifecycleReaderLogin))],
                    cancellationToken).ConfigureAwait(false);
            }
        }

        return applied;
    }

    /// <summary>The runtime login of <paramref name="schema"/>.</summary>
    public static string Login(string schema) =>
        Modules.FirstOrDefault(m => m.Schema == schema)?.Login ?? throw new ArgumentException("Unknown module schema.", nameof(schema));

    /// <summary>
    /// Runs a reviewed script from <paramref name="scriptsDirectory"/>/&lt;engine&gt;/ as administrator. On SQL Server the inputs are
    /// bound as parameters; on PostgreSQL they are set as session settings through bound parameters first, as the scripts expect.
    /// </summary>
    [SuppressMessage("Security", "CA2100", Justification = "Executes a reviewed script from infra/db; every input is a bound parameter.")]
    public static async Task RunScriptAsync(
        IIamDatabaseMigrator migrator,
        string adminConnectionString,
        string scriptsDirectory,
        string file,
        IReadOnlyList<(string SqlServerName, string PostgreSqlSetting, string Value)> inputs,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(migrator);
        ArgumentNullException.ThrowIfNull(inputs);
        var dialect = migrator.Provider == DatabaseProvider.SqlServer ? "sqlserver" : "postgresql";
        var script = await File.ReadAllTextAsync(Path.Combine(scriptsDirectory, dialect, file), cancellationToken).ConfigureAwait(false);
        var connection = await migrator.OpenAsync(adminConnectionString, cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            if (migrator.Provider == DatabaseProvider.SqlServer)
            {
                var command = connection.CreateCommand();
                await using (command.ConfigureAwait(false))
                {
                    command.CommandText = script;
                    foreach (var (name, _, value) in inputs)
                    {
                        AddParameter(command, name, value);
                    }

                    await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                return;
            }

            var settings = connection.CreateCommand();
            await using (settings.ConfigureAwait(false))
            {
                settings.CommandText = "SELECT " + string.Join(", ", inputs.Select((input, i) => $"set_config('{input.PostgreSqlSetting}', @p{i}, false)"));
                for (var i = 0; i < inputs.Count; i++)
                {
                    AddParameter(settings, $"@p{i}", inputs[i].Value);
                }

                await settings.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            var run = connection.CreateCommand();
            await using (run.ConfigureAwait(false))
            {
                run.CommandText = script;
                await run.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static Task GrantAuditRoleAsync(IIamDatabaseMigrator migrator, string admin, string scripts, string login, string role, CancellationToken cancellationToken) =>
        RunScriptAsync(migrator, admin, scripts, "grant-audit-role.sql",
            [("@AppLogin", "iam_bootstrap.app_login", login), ("@Role", "iam_bootstrap.audit_role", role)], cancellationToken);

    private static void AddParameter(DbCommand command, string name, string value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
