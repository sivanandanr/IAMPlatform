using IAM.BuildingBlocks.Persistence;
using IAM.BuildingBlocks.Security.SecretDelivery;
using IAM.Persistence.PostgreSql;
using IAM.Persistence.SqlServer;
using IAM.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Shouldly;

namespace IAM.Api.Tests;

/// <summary>
/// DL-124: secrets reach hosts only as secret files outside Development. Abuse cases first: a planted file, an oversized or malformed
/// file, a secret from the environment, the command line or a configuration file, and a password hidden in a connection string are all
/// refused, without echoing the value.
/// </summary>
public sealed class SecretFilesTests : IDisposable
{
    private const string Value = "s3cret-value-never-echoed";

    private readonly TestSecretFiles _files = new();

    public void Dispose() => _files.Dispose();

    [Theory]
    [InlineData("Oidc:ClientSecret")]
    [InlineData("Messaging:RabbitMq:Password")]
    [InlineData("DatabasePasswords:audit")]
    [InlineData("Audit:Integrity:Keys:k-2026")]
    [InlineData("Provisioning:Ledger:Keys:l1")]
    [InlineData("Lifecycle:HrHash:Keys:h1")]
    [InlineData("audit:integrity:keys:K1")]
    public void TheSecretSettingsAreKnown(string key) => SecretNames.IsSecret(key).ShouldBeTrue();

    [Theory]
    [InlineData("Telemetry:OtlpEndpoint")]
    [InlineData("Audit:Integrity:ActiveKeyId")]
    [InlineData("ConnectionStrings:audit")]
    [InlineData("DatabasePasswords:audit:extra")]
    [InlineData("DatabasePasswords:Audit1")]
    [InlineData("Audit:Integrity:Keys:has_underscore")]
    [InlineData("Audit:Integrity:Keys:")]
    public void OtherSettingsAreNotSecrets(string key) => SecretNames.IsSecret(key).ShouldBeFalse();

    [Fact]
    public void SecretFilesAreReadOneSettingPerFileWithoutTheirLineBreak()
    {
        _files.Add("Oidc:ClientSecret", Value + "\n").Add("DatabasePasswords:audit", Value + "\r\n");
        File.WriteAllText(Path.Combine(_files.Directory, ".bookkeeping"), "ignored");

        var configuration = Build(Environments.Production);

        configuration["Oidc:ClientSecret"].ShouldBe(Value);
        configuration["DatabasePasswords:audit"].ShouldBe(Value);
    }

    [Fact]
    public void AFileThatIsNotASecretStopsTheHostSoItCanNeverOverrideASetting()
    {
        File.WriteAllText(Path.Combine(_files.Directory, "Telemetry__OtlpEndpoint"), "http://attacker.example:4317");

        var refused = Should.Throw<InvalidOperationException>(() => Build(Environments.Production));
        refused.Message.ShouldContain("Telemetry__OtlpEndpoint");
        refused.Message.ShouldNotContain("attacker.example");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(SecretFiles.MaxFileBytes + 1)]
    public void AnEmptyOrOversizedFileStopsTheHost(int bytes)
    {
        File.WriteAllBytes(Path.Combine(_files.Directory, "Oidc__ClientSecret"), [.. Enumerable.Repeat((byte)'a', bytes)]);
        Should.Throw<InvalidOperationException>(() => Build(Environments.Production)).Message.ShouldContain("Oidc__ClientSecret");
    }

    [Theory]
    [InlineData("two\nlines")]
    [InlineData("tab\there")]
    [InlineData("\n")]
    public void AFileWithControlCharactersStopsTheHostWithoutEchoingIt(string content)
    {
        _files.Add("Oidc:ClientSecret", content);
        var refused = Should.Throw<InvalidOperationException>(() => Build(Environments.Production));
        refused.Message.ShouldContain("Oidc__ClientSecret");
        foreach (var part in content.Split([(char)10, (char)9]).Where(p => p.Length > 0))
        {
            refused.Message.ShouldNotContain(part);
        }
    }

    [Fact]
    public void AFileThatIsNotUtf8StopsTheHost()
    {
        File.WriteAllBytes(Path.Combine(_files.Directory, "Oidc__ClientSecret"), [0xC3, 0x28, 0x41]);
        Should.Throw<InvalidOperationException>(() => Build(Environments.Production)).Message.ShouldContain("UTF-8");
    }

    [Fact]
    public void TooManyFilesStopTheHost()
    {
        foreach (var i in Enumerable.Range(0, SecretFiles.MaxFiles + 1))
        {
            _files.Add($"Audit:Integrity:Keys:k{i}", Value);
        }

        Should.Throw<InvalidOperationException>(() => Build(Environments.Production)).Message.ShouldContain(SecretFiles.MaxFiles.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("relative/secrets")]
    [InlineData("missing")]
    public void ASecretDirectoryThatIsRelativeOrMissingStopsTheHost(string directory)
    {
        var path = directory == "missing" ? Path.Combine(_files.Directory, "missing") : directory;
        Should.Throw<InvalidOperationException>(() => Build(Environments.Production, directory: path)).Message.ShouldContain(SecretSettings.DirectoryKey);
    }

    [Fact]
    public void OutsideDevelopmentASecretFromTheCommandLineStopsTheHost()
    {
        var refused = Should.Throw<InvalidOperationException>(() => Build(Environments.Production, b => b.AddCommandLine([$"--Oidc:ClientSecret={Value}"])));
        refused.Message.ShouldContain("Oidc:ClientSecret");
        refused.Message.ShouldContain("command line");
        refused.Message.ShouldNotContain(Value);
    }

    [Fact]
    public void OutsideDevelopmentASecretFromAnEnvironmentVariableStopsTheHost()
    {
        var prefix = "IAMTEST" + Guid.NewGuid().ToString("N")[..8] + "_";
        Environment.SetEnvironmentVariable(prefix + "Messaging__RabbitMq__Password", Value);
        try
        {
            var refused = Should.Throw<InvalidOperationException>(() => Build("Staging", b => b.AddEnvironmentVariables(prefix)));
            refused.Message.ShouldContain("environment variable");
            refused.Message.ShouldNotContain(Value);
        }
        finally
        {
            Environment.SetEnvironmentVariable(prefix + "Messaging__RabbitMq__Password", null);
        }
    }

    [Fact]
    public void OutsideDevelopmentASecretFromAConfigurationFileStopsTheHost()
    {
        var json = Path.Combine(_files.Directory, "..", "iam-test-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(json, $"{{\"Audit\":{{\"Integrity\":{{\"Keys\":{{\"k1\":\"{Value}\"}}}}}}}}");
        try
        {
            var refused = Should.Throw<InvalidOperationException>(() => Build(Environments.Production, b => b.AddJsonFile(Path.GetFullPath(json))));
            refused.Message.ShouldContain("configuration file");
            refused.Message.ShouldNotContain(Value);
        }
        finally
        {
            File.Delete(json);
        }
    }

    [Fact]
    public void InDevelopmentSecretsMayComeFromAnywhere() =>
        Build(Environments.Development, b => b.AddCommandLine([$"--Oidc:ClientSecret={Value}"]), directory: string.Empty)["Oidc:ClientSecret"].ShouldBe(Value);

    [Fact]
    public void ASecretFileWinsOverTheSameSettingElsewhere()
    {
        _files.Add("Oidc:ClientSecret", Value);
        Build(Environments.Production, b => b.AddCommandLine(["--Oidc:ClientSecret=from-the-command-line"]))["Oidc:ClientSecret"].ShouldBe(Value);
    }

    [Fact]
    public void OutsideDevelopmentAConnectionStringCarryingAPasswordStopsTheHost()
    {
        var refused = Should.Throw<InvalidOperationException>(() =>
            Build(Environments.Production, b => b.AddCommandLine([$"--ConnectionStrings:audit=Host=db;Database=iam;Username=iam_audit;Password={Value}"])));
        refused.Message.ShouldContain("DatabasePasswords__audit");
        refused.Message.ShouldNotContain(Value);

        // PWD and PSW are passwords too.
        Should.Throw<InvalidOperationException>(() => Build(Environments.Production, b => b.AddCommandLine([$"--ConnectionStrings:audit=Server=db;Uid=a;Pwd={Value}"])));
    }

    [Fact]
    public void AConnectionStringWithoutAPasswordIsOrdinaryConfigurationWhenItsPasswordFileIsThere()
    {
        _files.Add("DatabasePasswords:audit", Value);
        Build(Environments.Production, b => b.AddCommandLine(["--ConnectionStrings:audit=Host=db;Database=iam;Username=iam_audit"]))
            .GetConnectionString("audit").ShouldNotBeNull();
    }

    [Fact]
    public void ASecretFromAChainedConfigurationIsJudgedByItsRealSource()
    {
        var inner = new ConfigurationBuilder().AddCommandLine([$"--Oidc:ClientSecret={Value}"]).Build();
        Should.Throw<InvalidOperationException>(() => Build(Environments.Production, b => b.AddConfiguration(inner))).Message.ShouldContain("command line");
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void ThePasswordIsSetByTheDriversBuilderOnlyOnce(string name)
    {
        var provider = Provider(name);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
        [
            new("ConnectionStrings:audit", name == "SqlServer" ? "Server=db;Database=iam;User Id=iam_audit;TrustServerCertificate=true" : "Host=db;Database=iam;Username=iam_audit"),
            new("DatabasePasswords:audit", "pa;ss'word\"=x"),
        ]).Build();

        var joined = new SecretConnectionStrings(configuration, provider).ForSchema("audit");

        // The driver quotes the value: a ';' or '=' in a password can't add a keyword.
        var parsed = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = joined };
        parsed["password"].ShouldBe("pa;ss'word\"=x");
        parsed.Keys.Cast<string>().ShouldNotContain(k => k.Contains("ss'word", StringComparison.Ordinal));

        var both = new ConfigurationBuilder().AddInMemoryCollection(
        [
            new("ConnectionStrings:audit", name == "SqlServer" ? "Server=db;User Id=a;Password=inline" : "Host=db;Username=a;Password=inline"),
            new("DatabasePasswords:audit", Value),
        ]).Build();
        var refused = Should.Throw<InvalidOperationException>(() => new SecretConnectionStrings(both, provider).ForSchema("audit"));
        refused.Message.ShouldNotContain(Value);
        refused.Message.ShouldNotContain("inline");
    }

    public static TheoryData<string> Providers => ["SqlServer", "PostgreSql"];

    private static IIamDatabaseProvider Provider(string name) => name == "SqlServer" ? new SqlServerDatabaseProvider() : new PostgreSqlDatabaseProvider();

    private ConfigurationManager Build(string environment, Action<IConfigurationBuilder>? sources = null, string? directory = null)
    {
        var configuration = new ConfigurationManager();
        directory ??= _files.Directory;
        if (directory.Length > 0)
        {
            configuration.AddInMemoryCollection([new(SecretSettings.DirectoryKey, directory)]);
        }

        sources?.Invoke(configuration);
        configuration.AddIamSecrets(new TestEnvironment(environment));
        return configuration;
    }

    private sealed class TestEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "test";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
