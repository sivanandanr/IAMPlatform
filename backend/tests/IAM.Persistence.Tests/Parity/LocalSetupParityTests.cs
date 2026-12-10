using DotNet.Testcontainers.Containers;
using IAM.BuildingBlocks.Persistence;
using IAM.Persistence.PostgreSql;
using IAM.Persistence.SqlServer;
using IAM.Tools.LocalSeed;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Shouldly;
using Testcontainers.MsSql;
using Testcontainers.PostgreSql;

namespace IAM.Persistence.Tests.Parity;

/// <summary>An empty server of the run's engine, with no database, login or schema: what a fresh compose volume gives.</summary>
public sealed class EmptyServer : IAsyncLifetime
{
    private IDatabaseContainer? _container;

    public DatabaseProvider Provider { get; private set; }

    /// <summary>The administrator's connection string for database <c>iam</c>, without its password.</summary>
    public string Admin { get; private set; } = string.Empty;

    public string AdminPassword { get; } = ParityDatabase.NewPassword();

    public async ValueTask InitializeAsync()
    {
        Provider = DatabaseProviderSetting.Parse(Environment.GetEnvironmentVariable(ParityDatabase.ProviderVariable)
            ?? throw new InvalidOperationException($"{ParityDatabase.ProviderVariable} is not set."));
        var ct = TestContext.Current.CancellationToken;
        if (Provider == DatabaseProvider.SqlServer)
        {
            if (Environment.GetEnvironmentVariable("MSSQL_ACCEPT_EULA") != "Y")
            {
                throw new InvalidOperationException("SQL Server parity tests need MSSQL_ACCEPT_EULA=Y, set by whoever accepts the SQL Server Developer licence for this run.");
            }

            var container = new MsSqlBuilder(ParityDatabase.SqlServerImage).WithEnvironment("ACCEPT_EULA", "Y").WithPassword(AdminPassword).Build();
            _container = container;
            await container.StartAsync(ct);
            var builder = new SqlConnectionStringBuilder(container.GetConnectionString()) { InitialCatalog = "iam" };
            builder.Remove("Password");
            Admin = builder.ConnectionString;
        }
        else
        {
            var container = new PostgreSqlBuilder(ParityDatabase.PostgreSqlImage).WithDatabase("iam").WithUsername("iam_owner").WithPassword(AdminPassword).Build();
            _container = container;
            await container.StartAsync(ct);
            var builder = new NpgsqlConnectionStringBuilder(container.GetConnectionString());
            builder.Remove("Password");
            Admin = builder.ConnectionString;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}

[CollectionDefinition(Name)]
public sealed class EmptyServerGroup : ICollectionFixture<EmptyServer>
{
    public const string Name = "Local setup parity";
}

/// <summary>
/// The one-command local setup end to end on an empty server (P0-014, DL-127): logins, migrations, host settings, the access bootstrap,
/// the two-person role changes and the seed; a second run changes nothing; the health check passes; a database set up another way stops it.
/// </summary>
[Collection(EmptyServerGroup.Name)]
[Trait("Category", "DatabaseParity")]
public sealed class LocalSetupParityTests(EmptyServer server) : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _root = Directory.CreateTempSubdirectory("iam-setup-parity-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string SecretsPath(string id) => Path.Combine(_root, "secrets", id, "secrets.json");

    private IConfiguration Settings() => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        [DatabaseProviderSetting.Key] = server.Provider.ToString(),
        [server.Provider == DatabaseProvider.SqlServer ? "MSSQL_SA_PASSWORD" : "POSTGRES_PASSWORD"] = server.AdminPassword,
        [LocalSetupTool.AdminConnectionKey] = server.Admin,
    }).Build();

    private async Task<(int Exit, string[] Lines)> RunAsync(Func<string, string> secrets, params string[] args)
    {
        using var output = new StringWriter();
        var exit = await LocalSetupTool.RunAsync(args, Settings(), "Development", output, TimeProvider.System, secrets, Ct);
        return (exit, output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task OneRunMakesAnEmptyServerReadyAndSeededAndASecondChangesNothing()
    {
        var seed = Directory.CreateDirectory(Path.Combine(_root, "seed")).FullName;

        var (exit, lines) = await RunAsync(SecretsPath, "--out", seed);
        exit.ShouldBe(LocalSetupTool.Done, string.Join(Environment.NewLine, lines));
        lines.Count(l => l.StartsWith("created  schema ", StringComparison.Ordinal)).ShouldBe(IamDatabaseSetup.MigrationOrder.Count);
        lines.ShouldContain(l => l.StartsWith("created  access control", StringComparison.Ordinal));
        lines.Count(l => l.StartsWith("created  role ", StringComparison.Ordinal)).ShouldBe(DevUsers.Roles.Count);
        lines.Count(l => l.StartsWith("created  ", StringComparison.Ordinal) && !l.Contains("schema ", StringComparison.Ordinal)
            && !l.Contains("role ", StringComparison.Ordinal) && !l.Contains("access control", StringComparison.Ordinal)
            && !l.Contains(SeedFiles.HrFileName, StringComparison.Ordinal)).ShouldBe(33, "the seed's items, with its naming rule (DL-129)");
        File.Exists(Path.Combine(seed, SeedFiles.HrFileName)).ShouldBeTrue();

        // The bootstrap's own login is gone again.
        IIamDatabaseMigrator migrator = server.Provider == DatabaseProvider.SqlServer ? new SqlServerDatabaseMigrator() : new PostgreSqlDatabaseMigrator();
        IIamDatabaseProvider provider = server.Provider == DatabaseProvider.SqlServer ? new SqlServerDatabaseProvider() : new PostgreSqlDatabaseProvider();
        var admin = provider.WithPassword(server.Admin, server.AdminPassword);
        (await migrator.LoginExistsAsync(admin, LocalSetupTool.BootstrapLogin, Ct)).ShouldBeFalse();

        // Each host's settings: the least login, the password apart from the connection string, the shared audit key.
        var api = Secrets("iam-platform-api-local");
        provider.LoginOf(api["ConnectionStrings:lifecycle"]).ShouldBe(IamDatabaseSetup.LifecycleReaderLogin);
        provider.LoginOf(api["ConnectionStrings:catalog"]).ShouldBe("iam_app_catalog");
        api["ConnectionStrings:catalog"].ShouldNotContain(api["DatabasePasswords:catalog"]);
        var lifecycle = Secrets("iam-platform-lifecycle-worker-local");
        provider.LoginOf(lifecycle["ConnectionStrings:identity"]).ShouldBe(IamDatabaseSetup.IdentityHrLogin);
        lifecycle["Lifecycle:MockHr:Source"].ShouldBe(SeedPlan.HrSource);
        lifecycle["Lifecycle:MockHr:Path"].ShouldBe(Path.Combine(seed, SeedFiles.HrFileName));
        lifecycle["Audit:Integrity:Keys:local-1"].ShouldBe(api["Audit:Integrity:Keys:local-1"]);
        var provisioningWorker = Secrets("iam-platform-provisioning-worker-local");
        provisioningWorker["Provisioning:Connectors:0:ConnectorKey"].ShouldBe("mock-ad");

        // DL-129: the mock directory the worker starts with is the seed's, from the one list the seed file also has.
        foreach (var (key, value) in SeedPlan.ProvisioningSettings(Guid.Parse(provisioningWorker["Provisioning:Connectors:0:ApplicationId"])))
        {
            provisioningWorker[key].ShouldBe(value, key);
        }

        // Every stored password connects as its login.
        foreach (var schema in IamDatabaseSetup.MigrationOrder)
        {
            var connection = await migrator.OpenAsync(provider.WithPassword(api[$"ConnectionStrings:{schema}"], api[$"DatabasePasswords:{schema}"]), Ct);
            await connection.DisposeAsync();
        }

        var (again, secondLines) = await RunAsync(SecretsPath, "--out", seed);
        again.ShouldBe(LocalSetupTool.Done, string.Join(Environment.NewLine, secondLines));
        secondLines.ShouldNotContain(l => l.StartsWith("created", StringComparison.Ordinal));
        Secrets("iam-platform-api-local")["DatabasePasswords:catalog"].ShouldBe(api["DatabasePasswords:catalog"]);

        var (check, checkLines) = await RunAsync(SecretsPath, "--check");
        check.ShouldBe(LocalSetupTool.Done, string.Join(Environment.NewLine, checkLines));
        checkLines[^1].ShouldStartWith("Healthy");

        // A database set up another way (here: without this setup's stored passwords) stops before anything changes.
        var (other, otherLines) = await RunAsync(id => Path.Combine(_root, "other", id, "secrets.json"), "--out", seed);
        other.ShouldBe(LocalSetupTool.Failed);
        otherLines[^1].ShouldContain("exists, but this setup has no password");
        Directory.Exists(Path.Combine(_root, "other", "iam-platform-api-local")).ShouldBeFalse();

        var (unhealthy, unhealthyLines) = await RunAsync(id => Path.Combine(_root, "other", id, "secrets.json"), "--check");
        unhealthy.ShouldBe(LocalSetupTool.Failed);
        unhealthyLines[^1].ShouldStartWith("Not healthy");
    }

    private Dictionary<string, string> Secrets(string id)
    {
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(SecretsPath(id)));
        return document.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);
    }
}
