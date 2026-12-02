using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using DotNet.Testcontainers.Containers;
using IAM.BuildingBlocks.Persistence;
using IAM.Modules.Account.Infrastructure.Persistence;
using IAM.Modules.Administration.Infrastructure.Persistence;
using IAM.Modules.Audit.Infrastructure.Persistence;
using IAM.Modules.Catalog.Infrastructure.Persistence;
using IAM.Modules.Identity.Infrastructure.Persistence;
using IAM.Modules.Lifecycle.Infrastructure.Persistence;
using IAM.Modules.Notification.Infrastructure.Persistence;
using IAM.Modules.Organization.Infrastructure.Persistence;
using IAM.Modules.Policy.Infrastructure.Persistence;
using IAM.Modules.Provisioning.Infrastructure.Persistence;
using IAM.Modules.Request.Infrastructure.Persistence;
using IAM.Modules.Workflow.Infrastructure.Persistence;
using IAM.Persistence.Tests.Probe;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Testcontainers.MsSql;
using Testcontainers.PostgreSql;

namespace IAM.Persistence.Tests.Parity;

[CollectionDefinition(Name)]
public sealed class ParityDatabaseGroup : ICollectionFixture<ParityDatabase>
{
    public const string Name = "Database parity";
}

/// <summary>
/// One throwaway database engine per test run (<c>IAM_PARITY_PROVIDER</c>), set up exactly as a deployment would be:
/// bootstrap script as administrator, product migrations as the migrator login, data access as per-module app logins.
/// Images are the same pinned digests as compose.yaml (ADR-0023).
/// </summary>
public sealed class ParityDatabase : IAsyncLifetime
{
    public const string ProviderVariable = "IAM_PARITY_PROVIDER";
    public const string MigratorLogin = "iam_migrator";
    public const string IdentityAppLogin = "iam_app_identity";
    public const string ProbeAppLogin = "iam_app_parity_probe";
    public const string AuditAppLogin = "iam_app_audit";
    public const string AdministrationAppLogin = "iam_app_administration";
    public const string CatalogAppLogin = "iam_app_catalog";
    public const string OrganizationAppLogin = "iam_app_organization";
    public const string WorkflowAppLogin = "iam_app_workflow";
    public const string NotificationAppLogin = "iam_app_notification";
    public const string AccountAppLogin = "iam_app_account";
    public const string PolicyAppLogin = "iam_app_policy";
    public const string RequestAppLogin = "iam_app_request";
    public const string ProvisioningAppLogin = "iam_app_provisioning";
    public const string LifecycleAppLogin = "iam_app_lifecycle";

    /// <summary>The HR sync worker's narrow Identity login (DL-113, M4), granted by infra/db/*/grant-identity-hr.sql.</summary>
    public const string IdentityHrLogin = "iam_app_identity_hr";

    /// <summary>The API's read-only Lifecycle login (DL-116), granted by infra/db/*/grant-lifecycle-reader.sql.</summary>
    public const string LifecycleReaderLogin = "iam_app_lifecycle_reader";

    private const string SqlServerImage = "mcr.microsoft.com/mssql/server:2022-CU27-GDR1-ubuntu-22.04@sha256:cf8f0ab2ebe61feec2eed2629061a07d247f791c2a8ddda74a4ac9f06a291718";
    private const string PostgreSqlImage = "postgres:17.11-alpine3.24@sha256:3540c0362c809df084ffac0ae69fe794515f9de92692f02178bcdce0ef0302ac";
    private const string DatabaseName = "iam";

    private readonly string _migratorPassword = NewPassword();
    private readonly string _identityAppPassword = NewPassword();
    private readonly string _probeAppPassword = NewPassword();
    private readonly string _auditAppPassword = NewPassword();
    private readonly string _administrationAppPassword = NewPassword();
    private readonly string _catalogAppPassword = NewPassword();
    private readonly string _organizationAppPassword = NewPassword();
    private readonly string _workflowAppPassword = NewPassword();
    private readonly string _notificationAppPassword = NewPassword();
    private readonly string _accountAppPassword = NewPassword();
    private readonly string _policyAppPassword = NewPassword();
    private readonly string _requestAppPassword = NewPassword();
    private readonly string _provisioningAppPassword = NewPassword();
    private readonly string _lifecycleAppPassword = NewPassword();
    private readonly string _identityHrPassword = NewPassword();
    private readonly string _lifecycleReaderPassword = NewPassword();
    private IDatabaseContainer? _container;
    private string _adminConnectionString = string.Empty;

    public DatabaseProvider Provider { get; private set; }

    public IReadOnlyList<string> FirstRunApplied { get; private set; } = [];

    public IReadOnlyList<string> SecondRunPending { get; private set; } = [];

    public string MigratorConnectionString => WithLogin(MigratorLogin, _migratorPassword);

    public string IdentityAppConnectionString => WithLogin(IdentityAppLogin, _identityAppPassword);

    public string ProbeAppConnectionString => WithLogin(ProbeAppLogin, _probeAppPassword);

    public string AuditAppConnectionString => WithLogin(AuditAppLogin, _auditAppPassword);

    public string AdministrationAppConnectionString => WithLogin(AdministrationAppLogin, _administrationAppPassword);

    public string CatalogAppConnectionString => WithLogin(CatalogAppLogin, _catalogAppPassword);

    public IReadOnlyList<string> CatalogFirstRunApplied { get; private set; } = [];

    public string OrganizationAppConnectionString => WithLogin(OrganizationAppLogin, _organizationAppPassword);

    public IReadOnlyList<string> OrganizationFirstRunApplied { get; private set; } = [];

    public IReadOnlyList<string> OrganizationSecondRunPending { get; private set; } = [];

    public string WorkflowAppConnectionString => WithLogin(WorkflowAppLogin, _workflowAppPassword);

    public IReadOnlyList<string> WorkflowFirstRunApplied { get; private set; } = [];

    public IReadOnlyList<string> WorkflowSecondRunPending { get; private set; } = [];

    public string NotificationAppConnectionString => WithLogin(NotificationAppLogin, _notificationAppPassword);

    public IReadOnlyList<string> NotificationFirstRunApplied { get; private set; } = [];

    public IReadOnlyList<string> NotificationSecondRunPending { get; private set; } = [];

    public string AccountAppConnectionString => WithLogin(AccountAppLogin, _accountAppPassword);

    public IReadOnlyList<string> AccountFirstRunApplied { get; private set; } = [];

    public IReadOnlyList<string> AccountSecondRunPending { get; private set; } = [];

    public string PolicyAppConnectionString => WithLogin(PolicyAppLogin, _policyAppPassword);

    public IReadOnlyList<string> PolicyFirstRunApplied { get; private set; } = [];

    public IReadOnlyList<string> PolicySecondRunPending { get; private set; } = [];

    public string RequestAppConnectionString => WithLogin(RequestAppLogin, _requestAppPassword);

    public string ProvisioningAppConnectionString => WithLogin(ProvisioningAppLogin, _provisioningAppPassword);

    public string LifecycleAppConnectionString => WithLogin(LifecycleAppLogin, _lifecycleAppPassword);

    public string IdentityHrConnectionString => WithLogin(IdentityHrLogin, _identityHrPassword);

    public string LifecycleReaderConnectionString => WithLogin(LifecycleReaderLogin, _lifecycleReaderPassword);

    public IReadOnlyList<string> RequestFirstRunApplied { get; private set; } = [];

    public IReadOnlyList<string> RequestSecondRunPending { get; private set; } = [];

    public IReadOnlyList<string> ProvisioningFirstRunApplied { get; private set; } = [];

    public IReadOnlyList<string> LifecycleFirstRunApplied { get; private set; } = [];

    public IReadOnlyList<string> LifecycleSecondRunPending { get; private set; } = [];

    public IReadOnlyList<string> ProvisioningSecondRunPending { get; private set; } = [];

    public IReadOnlyList<string> CatalogSecondRunPending { get; private set; } = [];

    public IReadOnlyList<string> AdministrationFirstRunApplied { get; private set; } = [];

    public IReadOnlyList<string> AdministrationSecondRunPending { get; private set; } = [];

    public IReadOnlyList<string> AuditFirstRunApplied { get; private set; } = [];

    public IReadOnlyList<string> AuditSecondRunPending { get; private set; } = [];

    public string AdminConnectionString => _adminConnectionString;

    public async ValueTask InitializeAsync()
    {
        Provider = DatabaseProviderSetting.Parse(Environment.GetEnvironmentVariable(ProviderVariable) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException(
                $"{ProviderVariable} is not set. Parity tests run against one real engine per run: set it to 'SqlServer' or 'PostgreSql'."));

        var ct = TestContext.Current.CancellationToken;
        if (Provider == DatabaseProvider.SqlServer)
        {
            // Nobody accepts the SQL Server licence on the developer's behalf (ADR-0023): the runner must set it.
            if (Environment.GetEnvironmentVariable("MSSQL_ACCEPT_EULA") != "Y")
            {
                throw new InvalidOperationException(
                    "SQL Server parity tests need MSSQL_ACCEPT_EULA=Y, set by whoever accepts the SQL Server Developer licence for this run.");
            }

            var container = new MsSqlBuilder(SqlServerImage).WithEnvironment("ACCEPT_EULA", "Y").Build();
            _container = container;
            await container.StartAsync(ct);
            await ExecuteAsync(container.GetConnectionString(), "CREATE DATABASE [iam];", ct);
            _adminConnectionString = new SqlConnectionStringBuilder(container.GetConnectionString()) { InitialCatalog = DatabaseName }.ConnectionString;
        }
        else
        {
            var container = new PostgreSqlBuilder(PostgreSqlImage)
                .WithDatabase(DatabaseName)
                .WithUsername("iam_admin")
                .WithPassword(NewPassword())
                .Build();
            _container = container;
            await container.StartAsync(ct);
            _adminConnectionString = container.GetConnectionString();
        }

        await BootstrapAsync(IdentityDbContext.SchemaName, IdentityAppLogin, _identityAppPassword, ct);
        await BootstrapAsync(ProbeDbContext.SchemaName, ProbeAppLogin, _probeAppPassword, ct);
        await BootstrapAsync(AuditDbContext.SchemaName, AuditAppLogin, _auditAppPassword, ct);
        await BootstrapAsync(AdministrationDbContext.SchemaName, AdministrationAppLogin, _administrationAppPassword, ct);
        await BootstrapAsync(CatalogDbContext.SchemaName, CatalogAppLogin, _catalogAppPassword, ct);
        await BootstrapAsync(OrganizationDbContext.SchemaName, OrganizationAppLogin, _organizationAppPassword, ct);
        await BootstrapAsync(WorkflowDbContext.SchemaName, WorkflowAppLogin, _workflowAppPassword, ct);
        await BootstrapAsync(NotificationDbContext.SchemaName, NotificationAppLogin, _notificationAppPassword, ct);
        await BootstrapAsync(AccountDbContext.SchemaName, AccountAppLogin, _accountAppPassword, ct);
        await BootstrapAsync(PolicyDbContext.SchemaName, PolicyAppLogin, _policyAppPassword, ct);
        await BootstrapAsync(RequestDbContext.SchemaName, RequestAppLogin, _requestAppPassword, ct);
        await BootstrapAsync(ProvisioningDbContext.SchemaName, ProvisioningAppLogin, _provisioningAppPassword, ct);
        await BootstrapAsync(LifecycleDbContext.SchemaName, LifecycleAppLogin, _lifecycleAppPassword, ct);

        // Every module runtime login may append audit events in its own transaction; only the audit login may read
        // them (ADR-0018). Roles must exist before the audit migration grants to them.
        foreach (var login in new[] { IdentityAppLogin, ProbeAppLogin, AuditAppLogin, AdministrationAppLogin, CatalogAppLogin, OrganizationAppLogin, WorkflowAppLogin, AccountAppLogin, PolicyAppLogin, RequestAppLogin, ProvisioningAppLogin, LifecycleAppLogin })
        {
            await GrantAuditRoleAsync(login, AuditDbContext.WriterRole, ct);
        }

        await GrantAuditRoleAsync(AuditAppLogin, AuditDbContext.ReaderRole, ct);

        // Product migrations, as the migrator, twice: the second run must find nothing to do.
        await using (var identity = TestSupport.CreateIdentity(Provider, MigratorConnectionString))
        {
            var pending = (await identity.Database.GetPendingMigrationsAsync(ct)).ToList();
            await identity.Database.MigrateAsync(ct);
            FirstRunApplied = pending;
        }

        await using (var identity = TestSupport.CreateIdentity(Provider, MigratorConnectionString))
        {
            SecondRunPending = (await identity.Database.GetPendingMigrationsAsync(ct)).ToList();
            await identity.Database.MigrateAsync(ct);
        }

        // The HR worker's narrow Identity login, after the Identity migrations and the audit role (DL-113, M4); twice, as it is idempotent.
        await GrantIdentityHrLoginAsync(ct);
        await GrantIdentityHrLoginAsync(ct);

        await using (var audit = TestSupport.CreateAudit(Provider, MigratorConnectionString))
        {
            var pending = (await audit.Database.GetPendingMigrationsAsync(ct)).ToList();
            await audit.Database.MigrateAsync(ct);
            AuditFirstRunApplied = pending;
        }

        await using (var audit = TestSupport.CreateAudit(Provider, MigratorConnectionString))
        {
            AuditSecondRunPending = (await audit.Database.GetPendingMigrationsAsync(ct)).ToList();
            await audit.Database.MigrateAsync(ct);
        }

        await using (var administration = TestSupport.CreateAdministration(Provider, MigratorConnectionString))
        {
            var pending = (await administration.Database.GetPendingMigrationsAsync(ct)).ToList();
            await administration.Database.MigrateAsync(ct);
            AdministrationFirstRunApplied = pending;
        }

        await using (var administration = TestSupport.CreateAdministration(Provider, MigratorConnectionString))
        {
            AdministrationSecondRunPending = (await administration.Database.GetPendingMigrationsAsync(ct)).ToList();
            await administration.Database.MigrateAsync(ct);
        }

        await using (var catalog = TestSupport.CreateCatalog(Provider, MigratorConnectionString))
        {
            var pending = (await catalog.Database.GetPendingMigrationsAsync(ct)).ToList();
            await catalog.Database.MigrateAsync(ct);
            CatalogFirstRunApplied = pending;
        }

        await using (var catalog = TestSupport.CreateCatalog(Provider, MigratorConnectionString))
        {
            CatalogSecondRunPending = (await catalog.Database.GetPendingMigrationsAsync(ct)).ToList();
            await catalog.Database.MigrateAsync(ct);
        }

        await using (var organization = TestSupport.CreateOrganization(Provider, MigratorConnectionString))
        {
            var pending = (await organization.Database.GetPendingMigrationsAsync(ct)).ToList();
            await organization.Database.MigrateAsync(ct);
            OrganizationFirstRunApplied = pending;
        }

        await using (var organization = TestSupport.CreateOrganization(Provider, MigratorConnectionString))
        {
            OrganizationSecondRunPending = (await organization.Database.GetPendingMigrationsAsync(ct)).ToList();
            await organization.Database.MigrateAsync(ct);
        }

        await using (var workflow = TestSupport.CreateWorkflow(Provider, MigratorConnectionString))
        {
            var pending = (await workflow.Database.GetPendingMigrationsAsync(ct)).ToList();
            await workflow.Database.MigrateAsync(ct);
            WorkflowFirstRunApplied = pending;
        }

        await using (var workflow = TestSupport.CreateWorkflow(Provider, MigratorConnectionString))
        {
            WorkflowSecondRunPending = (await workflow.Database.GetPendingMigrationsAsync(ct)).ToList();
            await workflow.Database.MigrateAsync(ct);
        }

        await using (var account = TestSupport.CreateAccount(Provider, MigratorConnectionString))
        {
            var pending = (await account.Database.GetPendingMigrationsAsync(ct)).ToList();
            await account.Database.MigrateAsync(ct);
            AccountFirstRunApplied = pending;
        }

        await using (var account = TestSupport.CreateAccount(Provider, MigratorConnectionString))
        {
            AccountSecondRunPending = (await account.Database.GetPendingMigrationsAsync(ct)).ToList();
            await account.Database.MigrateAsync(ct);
        }

        await using (var policy = TestSupport.CreatePolicy(Provider, MigratorConnectionString))
        {
            var pending = (await policy.Database.GetPendingMigrationsAsync(ct)).ToList();
            await policy.Database.MigrateAsync(ct);
            PolicyFirstRunApplied = pending;
        }

        await using (var policy = TestSupport.CreatePolicy(Provider, MigratorConnectionString))
        {
            PolicySecondRunPending = (await policy.Database.GetPendingMigrationsAsync(ct)).ToList();
            await policy.Database.MigrateAsync(ct);
        }

        await using (var request = TestSupport.CreateRequest(Provider, MigratorConnectionString))
        {
            var pending = (await request.Database.GetPendingMigrationsAsync(ct)).ToList();
            await request.Database.MigrateAsync(ct);
            RequestFirstRunApplied = pending;
        }

        await using (var request = TestSupport.CreateRequest(Provider, MigratorConnectionString))
        {
            RequestSecondRunPending = (await request.Database.GetPendingMigrationsAsync(ct)).ToList();
            await request.Database.MigrateAsync(ct);
        }

        await using (var provisioning = TestSupport.CreateProvisioning(Provider, MigratorConnectionString))
        {
            var pending = (await provisioning.Database.GetPendingMigrationsAsync(ct)).ToList();
            await provisioning.Database.MigrateAsync(ct);
            ProvisioningFirstRunApplied = pending;
        }

        await using (var provisioning = TestSupport.CreateProvisioning(Provider, MigratorConnectionString))
        {
            ProvisioningSecondRunPending = (await provisioning.Database.GetPendingMigrationsAsync(ct)).ToList();
            await provisioning.Database.MigrateAsync(ct);
        }

        await using (var lifecycle = TestSupport.CreateLifecycle(Provider, MigratorConnectionString))
        {
            var pending = (await lifecycle.Database.GetPendingMigrationsAsync(ct)).ToList();
            await lifecycle.Database.MigrateAsync(ct);
            LifecycleFirstRunApplied = pending;
        }

        await using (var lifecycle = TestSupport.CreateLifecycle(Provider, MigratorConnectionString))
        {
            LifecycleSecondRunPending = (await lifecycle.Database.GetPendingMigrationsAsync(ct)).ToList();
            await lifecycle.Database.MigrateAsync(ct);
        }

        // The API's read-only Lifecycle login, after the Lifecycle migrations (DL-116); twice, as it is idempotent.
        await GrantLifecycleReaderLoginAsync(ct);
        await GrantLifecycleReaderLoginAsync(ct);

        await using (var notification = TestSupport.CreateNotification(Provider, MigratorConnectionString))
        {
            var pending = (await notification.Database.GetPendingMigrationsAsync(ct)).ToList();
            await notification.Database.MigrateAsync(ct);
            NotificationFirstRunApplied = pending;
        }

        await using (var notification = TestSupport.CreateNotification(Provider, MigratorConnectionString))
        {
            NotificationSecondRunPending = (await notification.Database.GetPendingMigrationsAsync(ct)).ToList();
            await notification.Database.MigrateAsync(ct);
        }

        // Probe tables, created by the migrator from the model with the provider's own DDL generator.
        await using (var probe = TestSupport.CreateProbe(Provider, MigratorConnectionString))
        {
            await probe.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(ct);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    public ProbeDbContext CreateProbe(string? actor = "parity-tester", TimeProvider? clock = null) =>
        TestSupport.CreateProbe(Provider, ProbeAppConnectionString, new AuditingSaveChangesInterceptor(clock ?? TimeProvider.System, new FixedActor(actor)));

    public DbConnection OpenConnection(string connectionString)
    {
        DbConnection connection = Provider == DatabaseProvider.SqlServer
            ? new SqlConnection(connectionString)
            : new NpgsqlConnection(connectionString);
        connection.Open();
        return connection;
    }

    /// <summary>Runs constant SQL text (no user input) on a fresh connection.</summary>
    [SuppressMessage("Security", "CA2100", Justification = "Test helper: SQL text is a constant in test code; no user input.")]
    public async Task ExecuteAsync(string connectionString, string constantSql, CancellationToken ct)
    {
        await using var connection = OpenConnection(connectionString);
        await using var command = connection.CreateCommand();
        command.CommandText = constantSql;
        await command.ExecuteNonQueryAsync(ct);
    }

    [SuppressMessage("Security", "CA2100", Justification = "Test helper: SQL text is a constant in test code; no user input.")]
    public async Task<object?> ScalarAsync(string connectionString, string constantSql, CancellationToken ct)
    {
        await using var connection = OpenConnection(connectionString);
        await using var command = connection.CreateCommand();
        command.CommandText = constantSql;
        return await command.ExecuteScalarAsync(ct);
    }

    [SuppressMessage("Security", "CA2100", Justification = "Executes the reviewed bootstrap script from infra/db; every input is a bound parameter.")]
    private async Task BootstrapAsync(string schema, string appLogin, string appPassword, CancellationToken ct)
    {
        var dialect = Provider == DatabaseProvider.SqlServer ? "sqlserver" : "postgresql";
        var script = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "db", dialect, "bootstrap-module.sql"), ct);
        await using var connection = OpenConnection(_adminConnectionString);

        if (Provider == DatabaseProvider.SqlServer)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = script;
            AddParameter(command, "@Schema", schema);
            AddParameter(command, "@MigratorLogin", MigratorLogin);
            AddParameter(command, "@MigratorPassword", _migratorPassword);
            AddParameter(command, "@AppLogin", appLogin);
            AddParameter(command, "@AppPassword", appPassword);
            await command.ExecuteNonQueryAsync(ct);
        }
        else
        {
            await using (var settings = connection.CreateCommand())
            {
                settings.CommandText =
                    "SELECT set_config('iam_bootstrap.schema', @schema, false), " +
                    "set_config('iam_bootstrap.migrator_login', @migrator, false), " +
                    "set_config('iam_bootstrap.migrator_password', @migratorPassword, false), " +
                    "set_config('iam_bootstrap.app_login', @app, false), " +
                    "set_config('iam_bootstrap.app_password', @appPassword, false)";
                AddParameter(settings, "@schema", schema);
                AddParameter(settings, "@migrator", MigratorLogin);
                AddParameter(settings, "@migratorPassword", _migratorPassword);
                AddParameter(settings, "@app", appLogin);
                AddParameter(settings, "@appPassword", appPassword);
                await settings.ExecuteNonQueryAsync(ct);
            }

            await using var command = connection.CreateCommand();
            command.CommandText = script;
            await command.ExecuteNonQueryAsync(ct);
        }
    }

    [SuppressMessage("Security", "CA2100", Justification = "Executes the reviewed grant script from infra/db; the inputs are bound parameters.")]
    private async Task GrantAuditRoleAsync(string appLogin, string role, CancellationToken ct)
    {
        var dialect = Provider == DatabaseProvider.SqlServer ? "sqlserver" : "postgresql";
        var script = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "db", dialect, "grant-audit-role.sql"), ct);
        await using var connection = OpenConnection(_adminConnectionString);
        if (Provider == DatabaseProvider.SqlServer)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = script;
            AddParameter(command, "@AppLogin", appLogin);
            AddParameter(command, "@Role", role);
            await command.ExecuteNonQueryAsync(ct);
        }
        else
        {
            await using (var settings = connection.CreateCommand())
            {
                settings.CommandText = "SELECT set_config('iam_bootstrap.app_login', @app, false), set_config('iam_bootstrap.audit_role', @role, false)";
                AddParameter(settings, "@app", appLogin);
                AddParameter(settings, "@role", role);
                await settings.ExecuteNonQueryAsync(ct);
            }

            await using var command = connection.CreateCommand();
            command.CommandText = script;
            await command.ExecuteNonQueryAsync(ct);
        }
    }

    /// <summary>The connection string for <paramref name="login"/> on this database (the bootstrap login tests, slice 5).</summary>
    public string ConnectionStringFor(string login, string password) => WithLogin(login, password);

    /// <summary>Runs the reviewed grant-access-bootstrap.sql as administrator (DL-063a).</summary>
    public Task GrantAccessBootstrapLoginAsync(string login, string password, CancellationToken ct) =>
        RunAdminScriptAsync("grant-access-bootstrap.sql", [("@BootstrapLogin", "iam_bootstrap.login", login), ("@BootstrapPassword", "iam_bootstrap.password", password)], ct);

    /// <summary>Runs the reviewed grant-identity-hr.sql as administrator (DL-113, M4).</summary>
    public Task GrantIdentityHrLoginAsync(CancellationToken ct) =>
        RunAdminScriptAsync("grant-identity-hr.sql", [("@HrLogin", "iam_bootstrap.hr_login", IdentityHrLogin), ("@HrPassword", "iam_bootstrap.hr_password", _identityHrPassword)], ct);

    /// <summary>Runs the reviewed grant-lifecycle-reader.sql as administrator (DL-116).</summary>
    public Task GrantLifecycleReaderLoginAsync(CancellationToken ct) =>
        RunAdminScriptAsync("grant-lifecycle-reader.sql", [("@ReaderLogin", "iam_bootstrap.reader_login", LifecycleReaderLogin), ("@ReaderPassword", "iam_bootstrap.reader_password", _lifecycleReaderPassword)], ct);

    /// <summary>Runs grant-lifecycle-reader.sql for the Lifecycle module's own login with its own password: the script must refuse it.</summary>
    public Task GrantLifecycleReaderToModuleLoginAsync(CancellationToken ct) =>
        RunAdminScriptAsync("grant-lifecycle-reader.sql", [("@ReaderLogin", "iam_bootstrap.reader_login", LifecycleAppLogin), ("@ReaderPassword", "iam_bootstrap.reader_password", _lifecycleAppPassword)], ct);

    /// <summary>
    /// Makes a throwaway login for the reader script's negative tests (DL-116i, DL-116k): the statements run as administrator with
    /// <c>{L}</c> replaced by a generated login name, <c>{P}</c> by a generated password and <c>{D}</c> by the database name. Returns
    /// the name and a connection string with that password (null when the statements make no login), so a test can prove the script
    /// refused it and left its password alone. Drop it with <see cref="DropTestLoginAsync"/>.
    /// </summary>
    [SuppressMessage("Security", "CA2100", Justification = "Test helper: names and the password are generated here; no user input.")]
    public async Task<(string Login, string ConnectionString)> CreateTestLoginAsync(IEnumerable<string> statements, CancellationToken ct)
    {
        var login = "iam_test_login_" + RandomNumberGenerator.GetString("abcdefghijkmnopqrstuvwxyz", 8);
        var password = NewPassword();
        var database = Provider == DatabaseProvider.SqlServer
            ? new SqlConnectionStringBuilder(_adminConnectionString).InitialCatalog
            : new NpgsqlConnectionStringBuilder(_adminConnectionString).Database;
        try
        {
            foreach (var sql in statements)
            {
                await ExecuteAsync(_adminConnectionString, sql.Replace("{L}", login, StringComparison.Ordinal).Replace("{P}", password, StringComparison.Ordinal).Replace("{D}", database, StringComparison.Ordinal), ct);
            }
        }
        catch
        {
            // A setup statement failed: drop what was made so nothing leaks into the shared database, then report the failure.
            await DropTestLoginAsync(login, ct);
            throw;
        }

        return (login, WithLogin(login, password));
    }

    /// <summary>Drops a login made by <see cref="CreateTestLoginAsync"/>, its users (any name starting with it), roles it owns and its grants.</summary>
    [SuppressMessage("Security", "CA2100", Justification = "Test helper: the name was generated by CreateTestLoginAsync; no user input.")]
    public Task DropTestLoginAsync(string login, CancellationToken ct) => ExecuteAsync(_adminConnectionString, Provider == DatabaseProvider.SqlServer
        ? $"""
            DECLARE @s nvarchar(max) = N'';
            SELECT @s += N'DROP ROLE ' + QUOTENAME(name) + N';' FROM sys.database_principals WHERE type = 'R' AND name LIKE N'{login.Replace("_", "[_]", StringComparison.Ordinal)}%';
            SELECT @s += N'DROP USER ' + QUOTENAME(name) + N';' FROM sys.database_principals WHERE type IN ('S', 'U') AND name LIKE N'{login.Replace("_", "[_]", StringComparison.Ordinal)}%';
            IF SUSER_ID(N'{login}') IS NOT NULL SET @s += N'DROP LOGIN ' + QUOTENAME(N'{login}') + N';';
            EXEC (@s);
            """
        : $"""
            DO $drop$ BEGIN
                IF EXISTS (SELECT FROM pg_roles WHERE rolname = '{login}') THEN
                    ALTER DEFAULT PRIVILEGES IN SCHEMA lifecycle REVOKE ALL ON TABLES FROM {login};
                    DROP OWNED BY {login};
                    DROP ROLE {login};
                END IF;
            END $drop$;
            """, ct);

    /// <summary>Runs grant-lifecycle-reader.sql for the given login with a new (or the given) password.</summary>
    public Task GrantLifecycleReaderToAsync(string login, CancellationToken ct, string? password = null) =>
        RunAdminScriptAsync("grant-lifecycle-reader.sql", [("@ReaderLogin", "iam_bootstrap.reader_login", login), ("@ReaderPassword", "iam_bootstrap.reader_password", password ?? NewPassword())], ct);

    /// <summary>Runs the reviewed revoke-access-bootstrap.sql as administrator (DL-063a).</summary>
    public Task RevokeAccessBootstrapLoginAsync(string login, CancellationToken ct) =>
        RunAdminScriptAsync("revoke-access-bootstrap.sql", [("@BootstrapLogin", "iam_bootstrap.login", login)], ct);

    [SuppressMessage("Security", "CA2100", Justification = "Executes a reviewed script from infra/db; every input is a bound parameter.")]
    private async Task RunAdminScriptAsync(string file, (string SqlServerName, string PostgreSqlSetting, string Value)[] inputs, CancellationToken ct)
    {
        var dialect = Provider == DatabaseProvider.SqlServer ? "sqlserver" : "postgresql";
        var script = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "db", dialect, file), ct);
        await using var connection = OpenConnection(_adminConnectionString);
        if (Provider == DatabaseProvider.SqlServer)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = script;
            foreach (var (name, _, value) in inputs)
            {
                AddParameter(command, name, value);
            }

            await command.ExecuteNonQueryAsync(ct);
            return;
        }

        await using (var settings = connection.CreateCommand())
        {
            settings.CommandText = "SELECT " + string.Join(", ", inputs.Select((input, i) => $"set_config('{input.PostgreSqlSetting}', @p{i}, false)"));
            for (var i = 0; i < inputs.Length; i++)
            {
                AddParameter(settings, $"@p{i}", inputs[i].Value);
            }

            await settings.ExecuteNonQueryAsync(ct);
        }

        await using var run = connection.CreateCommand();
        run.CommandText = script;
        await run.ExecuteNonQueryAsync(ct);
    }

    private static void AddParameter(DbCommand command, string name, string value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private string WithLogin(string login, string password) => Provider == DatabaseProvider.SqlServer
        ? new SqlConnectionStringBuilder(_adminConnectionString) { UserID = login, Password = password, Pooling = false }.ConnectionString
        : new NpgsqlConnectionStringBuilder(_adminConnectionString) { Username = login, Password = password, Pooling = false }.ConnectionString;

    /// <summary>Random per-run password that satisfies SQL Server's policy; never logged or persisted.</summary>
    internal static string NewPassword() =>
        "Aa1-" + RandomNumberGenerator.GetString("abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789", 32);
}
