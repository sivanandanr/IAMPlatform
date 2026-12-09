using System.Data.Common;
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
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace IAM.Persistence.SqlServer;

/// <summary>Applies each module's SqlServer migrations (DL-127). Used by setup code only: the parity tests and the local setup tool.</summary>
public sealed class SqlServerDatabaseMigrator : IIamDatabaseMigrator
{
    private static readonly Dictionary<string, Func<string, DbContext>> Contexts = new(StringComparer.Ordinal)
    {
        [IdentityDbContext.SchemaName] = cs => Create<IdentityDbContext>(cs, IdentityDbContext.SchemaName, o => new IdentityDbContext(o)),
        [AuditDbContext.SchemaName] = cs => Create<AuditDbContext>(cs, AuditDbContext.SchemaName, o => new AuditDbContext(o)),
        [AdministrationDbContext.SchemaName] = cs => Create<AdministrationDbContext>(cs, AdministrationDbContext.SchemaName, o => new AdministrationDbContext(o)),
        [CatalogDbContext.SchemaName] = cs => Create<CatalogDbContext>(cs, CatalogDbContext.SchemaName, o => new CatalogDbContext(o)),
        [OrganizationDbContext.SchemaName] = cs => Create<OrganizationDbContext>(cs, OrganizationDbContext.SchemaName, o => new OrganizationDbContext(o)),
        [WorkflowDbContext.SchemaName] = cs => Create<WorkflowDbContext>(cs, WorkflowDbContext.SchemaName, o => new WorkflowDbContext(o)),
        [NotificationDbContext.SchemaName] = cs => Create<NotificationDbContext>(cs, NotificationDbContext.SchemaName, o => new NotificationDbContext(o)),
        [AccountDbContext.SchemaName] = cs => Create<AccountDbContext>(cs, AccountDbContext.SchemaName, o => new AccountDbContext(o)),
        [PolicyDbContext.SchemaName] = cs => Create<PolicyDbContext>(cs, PolicyDbContext.SchemaName, o => new PolicyDbContext(o)),
        [RequestDbContext.SchemaName] = cs => Create<RequestDbContext>(cs, RequestDbContext.SchemaName, o => new RequestDbContext(o)),
        [ProvisioningDbContext.SchemaName] = cs => Create<ProvisioningDbContext>(cs, ProvisioningDbContext.SchemaName, o => new ProvisioningDbContext(o)),
        [LifecycleDbContext.SchemaName] = cs => Create<LifecycleDbContext>(cs, LifecycleDbContext.SchemaName, o => new LifecycleDbContext(o)),
    };

    private readonly SqlServerDatabaseProvider _provider = new();

    public DatabaseProvider Provider => _provider.Provider;

    public IReadOnlyCollection<string> Schemas => Contexts.Keys;

    public async Task<DbConnection> OpenAsync(string connectionString, CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(Encrypted(connectionString));
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public string WithLogin(string connectionString, string login, string password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(login);
        ArgumentException.ThrowIfNullOrEmpty(password);
        var builder = new SqlConnectionStringBuilder(connectionString) { UserID = login, Password = password, Pooling = false };
        return Encrypted(builder);
    }

    public async Task<IReadOnlyList<string>> MigrateAsync(string schema, string connectionString, CancellationToken cancellationToken)
    {
        if (!Contexts.TryGetValue(schema, out var create))
        {
            throw new ArgumentException("Unknown module schema.", nameof(schema));
        }

        var context = create(connectionString);
        await using (context.ConfigureAwait(false))
        {
            var pending = (await context.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false)).ToList();
            await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
            return pending;
        }
    }

    public async Task<IReadOnlyList<string>> PendingAsync(string schema, string connectionString, CancellationToken cancellationToken)
    {
        if (!Contexts.TryGetValue(schema, out var create))
        {
            throw new ArgumentException("Unknown module schema.", nameof(schema));
        }

        var context = create(connectionString);
        await using (context.ConfigureAwait(false))
        {
            return [.. await context.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false)];
        }
    }

    public async Task<bool> LoginExistsAsync(string adminConnectionString, string login, CancellationToken cancellationToken)
    {
        var connection = await OpenAsync(adminConnectionString, cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = LoginExistsSql;
                var parameter = command.CreateParameter();
                parameter.ParameterName = "@login";
                parameter.Value = login;
                command.Parameters.Add(parameter);
                return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) > 0;
            }
        }
    }

    private const string LoginExistsSql = "SELECT COUNT(*) FROM sys.server_principals WHERE name = @login";

    public string LoginOnly(string connectionString, string login)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(login);
        // Encrypt = true is what CodeQL's cs/insecure-sql-connection looks for; a caller's stricter Strict setting is kept, never weakened.
        // Read the caller's setting without building a second SQL connection string (CodeQL counts that as an unencrypted connection).
        var original = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = connectionString };
        var strict = original.TryGetValue("Encrypt", out var value)
            && SqlConnectionEncryptOption.TryParse(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture), out var parsed)
            && parsed == SqlConnectionEncryptOption.Strict;
        var builder = new SqlConnectionStringBuilder(connectionString) { UserID = login, Encrypt = true };
        if (strict)
        {
            builder.Encrypt = SqlConnectionEncryptOption.Strict;
        }

        builder.Remove("Password");
        return Encrypted(builder);
    }

    public async Task EnsureDatabaseAsync(string adminConnectionString, CancellationToken cancellationToken)
    {
        var builder = new SqlConnectionStringBuilder(adminConnectionString);
        var database = builder.InitialCatalog;
        if (string.IsNullOrEmpty(database) || !database.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_') || !char.IsAsciiLetterLower(database[0]))
        {
            throw new InvalidOperationException("The database name must be lower-case letters, digits and '_'.");
        }

        builder.InitialCatalog = "master";
        var connection = await OpenAsync(builder.ConnectionString, cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                // The name is checked against [a-z][a-z0-9_]* above and quoted by QUOTENAME; CREATE DATABASE takes no parameter.
                command.CommandText = "IF DB_ID(@name) IS NULL BEGIN DECLARE @sql nvarchar(200) = N'CREATE DATABASE ' + QUOTENAME(@name) + N';'; EXEC (@sql); END";
                var parameter = command.CreateParameter();
                parameter.ParameterName = "@name";
                parameter.Value = database;
                command.Parameters.Add(parameter);
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Every connection this migrator makes is encrypted: <c>Encrypt=Mandatory</c>, or <c>Strict</c> if the caller already asked for it.
    /// A connection string that turns encryption off is never honoured (CodeQL cs/insecure-sql-connection).
    /// </summary>
    internal static string Encrypted(string connectionString) => Encrypted(new SqlConnectionStringBuilder(connectionString));

    private static string Encrypted(SqlConnectionStringBuilder builder)
    {
        if (builder.Encrypt != SqlConnectionEncryptOption.Strict)
        {
            builder.Encrypt = SqlConnectionEncryptOption.Mandatory;
        }

        return builder.ConnectionString;
    }

    private static TContext Create<TContext>(string connectionString, string schema, Func<DbContextOptions<TContext>, TContext> create)
        where TContext : DbContext
    {
        var options = new DbContextOptionsBuilder<TContext>();
        new SqlServerDatabaseProvider().Configure(options, Encrypted(connectionString), schema);
        return create(options.Options);
    }
}
