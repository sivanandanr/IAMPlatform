using System.Text.Json;
using IAM.BuildingBlocks.Persistence;
using IAM.Persistence.PostgreSql;
using IAM.Persistence.SqlServer;
using IAM.Persistence.Tests.Parity;
using IAM.Tools.LocalSeed;
using Microsoft.Extensions.Configuration;
using Shouldly;

namespace IAM.Persistence.Tests;

/// <summary>The local setup tool's guards, host settings and files, without a database (P0-014, DL-127).</summary>
public sealed class LocalSetupToolTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("iam-setup-test-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static IConfiguration Settings(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    private static IConfiguration SqlServer(string? admin = null) => Settings(
        (DatabaseProviderSetting.Key, "SqlServer"), ("MSSQL_SA_PASSWORD", "not-a-real-password-1A!"), (LocalSetupTool.AdminConnectionKey, admin));

    private LocalSetupTool.Arguments Out => new(false, _directory);

    [Fact]
    public void LocalDatabasesOfBothEnginesAreAccepted()
    {
        LocalSetupTool.Resolve(Out, SqlServer(), "Development").Refusal.ShouldBeNull();
        LocalSetupTool.Resolve(Out, SqlServer("Server=127.0.0.1,14330;Database=iam;User ID=sa;TrustServerCertificate=True"), "Development").Refusal.ShouldBeNull();
        var postgres = Settings((DatabaseProviderSetting.Key, "PostgreSql"), ("POSTGRES_PASSWORD", "not-a-real-password-1A!"));
        var (target, refusal) = LocalSetupTool.Resolve(Out, postgres, "Development");
        refusal.ShouldBeNull();
        target!.Migrator.Provider.ShouldBe(DatabaseProvider.PostgreSql);
        target.AdminWithoutPassword.ShouldNotContain("not-a-real-password");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("development")]
    public void AnythingButDevelopmentIsRefused(string? environment) =>
        LocalSetupTool.Resolve(Out, SqlServer(), environment).Refusal.ShouldNotBeNull().ShouldContain("Development");

    [Theory]
    [InlineData("Server=db.example.com,1433;Database=iam;User ID=sa")]
    [InlineData("Server=tcp:10.1.2.3;Database=iam;User ID=sa")]
    [InlineData("Server=localhost;Server=prod-sql;Database=iam;User ID=sa")]
    public void ARemoteAdministratorConnectionIsRefused(string admin) =>
        LocalSetupTool.Resolve(Out, SqlServer(admin), "Development").Refusal.ShouldNotBeNull().ShouldContain("isn't this machine");

    [Fact]
    public void ARemotePostgreSqlHostIsRefused()
    {
        var postgres = Settings(
            (DatabaseProviderSetting.Key, "PostgreSql"), ("POSTGRES_PASSWORD", "x-not-a-real-password-1A"), (LocalSetupTool.AdminConnectionKey, "Host=localhost,pg.example.com;Database=iam;Username=iam_owner"));
        LocalSetupTool.Resolve(Out, postgres, "Development").Refusal.ShouldNotBeNull().ShouldContain("isn't this machine");
    }

    [Fact]
    public void AnAdministratorConnectionCarryingAPasswordIsRefusedWithoutEchoingIt()
    {
        var refusal = LocalSetupTool.Resolve(Out, SqlServer("Server=localhost;Database=iam;User ID=sa;Password=Secret-Value-9"), "Development").Refusal;
        refusal.ShouldNotBeNull().ShouldNotContain("Secret-Value-9");
    }

    [Fact]
    public void AMissingAdministratorPasswordNamesTheSettingOnly()
    {
        var refusal = LocalSetupTool.Resolve(Out, Settings((DatabaseProviderSetting.Key, "SqlServer")), "Development").Refusal;
        refusal.ShouldNotBeNull().ShouldContain("MSSQL_SA_PASSWORD");
        LocalSetupTool.Resolve(Out, Settings(("MSSQL_SA_PASSWORD", "x-not-a-real-password-1A")), "Development").Refusal.ShouldNotBeNull();
    }

    [Theory]
    [InlineData("relative/dir")]
    [InlineData(@"\\server\share\seed")]
    public void AnOutputDirectoryMustBeLocalAbsoluteAndExist(string directory) =>
        LocalSetupTool.Resolve(new LocalSetupTool.Arguments(false, directory), SqlServer(), "Development").Refusal.ShouldNotBeNull().ShouldContain("--out");

    [Fact]
    public void AMissingOutputDirectoryIsRefusedButCheckNeedsNone()
    {
        LocalSetupTool.Resolve(new LocalSetupTool.Arguments(false, Path.Combine(_directory, "missing")), SqlServer(), "Development").Refusal.ShouldNotBeNull();
        LocalSetupTool.Resolve(new LocalSetupTool.Arguments(true, null), SqlServer(), "Development").Refusal.ShouldBeNull();
    }

    [Theory]
    [InlineData]
    [InlineData("--out")]
    [InlineData("--check", "x")]
    [InlineData("--out", "a", "--check")]
    [InlineData("--force")]
    public void UnexpectedArgumentsAreRefused(params string[] args) => LocalSetupTool.Parse(args).ShouldBeNull();

    [Fact]
    public async Task ARefusedRunWritesNoSecrets()
    {
        var secrets = Path.Combine(_directory, "secrets");
        using var output = new StringWriter();
        var exit = await LocalSetupTool.RunAsync(
            ["--out", _directory], SqlServer(), "Production", output, TimeProvider.System, id => Path.Combine(secrets, id, "secrets.json"), TestContext.Current.CancellationToken);
        exit.ShouldBe(LocalSetupTool.Refused);
        output.ToString().ShouldContain("Nothing was changed.");
        Directory.Exists(secrets).ShouldBeFalse();
    }

    [Fact]
    public void EachHostGetsTheLeastLoginItsModulesNeed()
    {
        LocalHosts.Named("IAM.Workers.Lifecycle").Logins["identity"].ShouldBe(IamDatabaseSetup.IdentityHrLogin);
        LocalHosts.Named("IAM.Api").Logins["lifecycle"].ShouldBe(IamDatabaseSetup.LifecycleReaderLogin);
        LocalHosts.Named("IAM.Workers.Provisioning").Logins["lifecycle"].ShouldBe(IamDatabaseSetup.LifecycleReaderLogin);
        LocalHosts.Named("IAM.Workers.Notification").Logins.Keys.ShouldBe(["notification"]);
        foreach (var host in LocalHosts.All)
        {
            host.Logins.Values.ShouldNotContain(IamDatabaseSetup.MigratorLogin);
            host.Logins.Values.ShouldAllBe(l => IamDatabaseSetup.Logins.Contains(l));
            if (host.Logins.ContainsKey("audit"))
            {
                host.Audit.ShouldBeTrue();
            }
        }

        LocalHosts.All.Select(h => h.UserSecretsId).ShouldBeUnique();
        LocalHosts.All.Select(h => h.UserSecretsId).ShouldNotContain(LocalSetupTool.SetupSecretsId);
    }

    [Fact]
    public void TheDevUsersMatchTheLocalRealmAndNobodyGrantsThemselves()
    {
        var realm = Path.Combine(RepositoryRoot(), "infra", "docker", "keycloak", "import", "iam-dev-realm.json");
        using var document = JsonDocument.Parse(File.ReadAllText(realm));
        var users = document.RootElement.GetProperty("users").EnumerateArray()
            .ToDictionary(u => u.GetProperty("username").GetString()!, u => u.GetProperty("id").GetString()!, StringComparer.Ordinal);
        foreach (var (username, id) in DevUsers.ByUsername)
        {
            users[username].ShouldBe(id);
        }

        // The administrator proposes and the manager approves every role change, so neither may be given one by the setup.
        DevUsers.Roles.Select(r => r.Subject).ShouldNotContain(DevUsers.Admin);
        DevUsers.Roles.Select(r => r.Subject).ShouldNotContain(DevUsers.Approver);
        DevUsers.ByUsername.Values.ShouldBeUnique();
    }

    [Fact]
    public void TheSetupListMatchesBothEnginesAndTheParityLogins()
    {
        new SqlServerDatabaseMigrator().Schemas.Order(StringComparer.Ordinal).ShouldBe(IamDatabaseSetup.MigrationOrder.Order(StringComparer.Ordinal));
        new PostgreSqlDatabaseMigrator().Schemas.Order(StringComparer.Ordinal).ShouldBe(IamDatabaseSetup.MigrationOrder.Order(StringComparer.Ordinal));
        IamDatabaseSetup.Modules.Select(m => m.Schema).Order(StringComparer.Ordinal).ShouldBe(IamDatabaseSetup.MigrationOrder.Order(StringComparer.Ordinal));
        IamDatabaseSetup.Login("identity").ShouldBe(ParityDatabase.IdentityAppLogin);
        IamDatabaseSetup.Login("configuration").ShouldBe(ParityDatabase.AdministrationAppLogin);
        IamDatabaseSetup.Login("lifecycle").ShouldBe(ParityDatabase.LifecycleAppLogin);
        IamDatabaseSetup.MigratorLogin.ShouldBe(ParityDatabase.MigratorLogin);
        IamDatabaseSetup.IdentityHrLogin.ShouldBe(ParityDatabase.IdentityHrLogin);
        IamDatabaseSetup.LifecycleReaderLogin.ShouldBe(ParityDatabase.LifecycleReaderLogin);
    }

    [Fact]
    public void HostConnectionStringsCarryTheLoginButNoPassword()
    {
        var sql = new SqlServerDatabaseMigrator().LoginOnly("Server=localhost,1433;Database=iam;User ID=sa;Password=Secret-Value-9;TrustServerCertificate=True", "iam_app_catalog");
        sql.ShouldContain("iam_app_catalog");
        sql.ShouldNotContain("Secret-Value-9");
        var pg = new PostgreSqlDatabaseMigrator().LoginOnly("Host=localhost;Database=iam;Username=iam_owner;Password=Secret-Value-9", "iam_app_catalog");
        pg.ShouldContain("iam_app_catalog");
        pg.ShouldNotContain("Secret-Value-9");
    }

    [Theory]
    [InlineData("Server=localhost;Database=iam;User ID=sa")]
    [InlineData("Server=localhost;Database=iam;User ID=sa;Encrypt=False")]
    [InlineData("Server=localhost;Database=iam;User ID=sa;Encrypt=Optional;TrustServerCertificate=True")]
    public void EverySqlServerConnectionTheSetupMakesIsEncrypted(string connectionString)
    {
        var migrator = new SqlServerDatabaseMigrator();
        foreach (var made in new[] { migrator.LoginOnly(connectionString, "iam_app_catalog"), migrator.WithLogin(connectionString, "iam_app_catalog", "not-a-real-password-1A!") })
        {
            new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(made).Encrypt.ShouldBe(Microsoft.Data.SqlClient.SqlConnectionEncryptOption.Mandatory);
        }

        new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(migrator.LoginOnly(connectionString + ";Encrypt=Strict", "iam_app_catalog"))
            .Encrypt.ShouldBe(Microsoft.Data.SqlClient.SqlConnectionEncryptOption.Strict);
    }

    [Theory]
    [InlineData("C:/Projects/IAMPlatform/.local/seed")]
    [InlineData(@"C:\Projects\IAMPlatform\.local\seed\")]
    [InlineData(@"C:\Projects\IAMPlatform\.local\seed")]
    public void TheHrFileSettingIsOneTheLifecycleWorkerAccepts(string directory)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var path = LocalSetupTool.HrFilePath(directory);

        path.ShouldBe(@"C:\Projects\IAMPlatform\.local\seed\hr-joiners.json");
        IAM.Modules.Lifecycle.Infrastructure.HrEvents.MockHrSettings.Create("local_seed", path).Path.ShouldBe(path);
    }

    [Fact]
    public void ASecretsFileKeepsOtherKeysAndNeverEchoesBadContent()
    {
        var path = Path.Combine(_directory, "host", "secrets.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{ "Oidc:ClientSecret": "kept", "ConnectionStrings:identity": "old" }""");
        var file = UserSecretsFile.Open(path);
        file.Set("ConnectionStrings:identity", "new");
        file.Save();
        var reread = UserSecretsFile.Open(path);
        reread.Get("Oidc:ClientSecret").ShouldBe("kept");
        reread.Get("ConnectionStrings:identity").ShouldBe("new");
        Directory.GetFiles(Path.GetDirectoryName(path)!).Length.ShouldBe(1);

        File.WriteAllText(path, "{ \"x\": \"Secret-Value-9\" ");
        Should.Throw<InvalidOperationException>(() => UserSecretsFile.Open(path)).Message.ShouldNotContain("Secret-Value-9");
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "infra", "docker")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Could not find the repository root.");
    }
}
