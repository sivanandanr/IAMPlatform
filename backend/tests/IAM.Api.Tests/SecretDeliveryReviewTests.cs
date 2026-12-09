using IAM.BuildingBlocks.Persistence;
using IAM.BuildingBlocks.Security.SecretDelivery;
using IAM.Persistence.PostgreSql;
using IAM.Persistence.SqlServer;
using IAM.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Shouldly;

namespace IAM.Api.Tests;

/// <summary>
/// DL-124(k), the security and DevOps review of DL-124: links in the secret directory, no driver finding a credential on its own, every
/// connection string needing its password file, exact source types, Development refused where a deployment runs, and a source added after
/// startup checked again. Process variables are passed in, never set, so tests running side by side can't see each other's.
/// </summary>
public sealed class SecretDeliveryReviewTests : IDisposable
{
    private const string Value = "s3cret-value-never-echoed";

    private readonly TestSecretFiles _files = new();

    public void Dispose() => _files.Dispose();

    [Fact]
    public void TheKubernetesLayoutOfLinksIntoItsDataFolderIsRead()
    {
        // Kubernetes: ..<timestamp>/ holds the files, ..data -> ..<timestamp>, and each secret name -> ..data/<name>.
        var timestamped = Path.Combine(_files.Directory, "..2026_12_09_10_00_00.1");
        Directory.CreateDirectory(timestamped);
        File.WriteAllText(Path.Combine(timestamped, "Oidc__ClientSecret"), Value);
        LinkOrSkip(() => Directory.CreateSymbolicLink(Path.Combine(_files.Directory, "..data"), timestamped));
        LinkOrSkip(() => File.CreateSymbolicLink(Path.Combine(_files.Directory, "Oidc__ClientSecret"), Path.Combine("..data", "Oidc__ClientSecret")));

        Build(Environments.Production)["Oidc:ClientSecret"].ShouldBe(Value);
    }

    [Fact]
    public void ALinkOutOfTheSecretDirectoryStopsTheHost()
    {
        var outside = Path.Combine(Path.GetTempPath(), "iam-outside-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(outside, Value);
        try
        {
            LinkOrSkip(() => File.CreateSymbolicLink(Path.Combine(_files.Directory, "Oidc__ClientSecret"), outside));
            var refused = Should.Throw<InvalidOperationException>(() => Build(Environments.Production));
            refused.Message.ShouldContain("out of the secret directory");
            refused.Message.ShouldNotContain(Value);
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Fact]
    public void ALinkThatLeadsNowhereStopsTheHost()
    {
        LinkOrSkip(() => File.CreateSymbolicLink(Path.Combine(_files.Directory, "Oidc__ClientSecret"), Path.Combine(_files.Directory, "gone")));
        Should.Throw<InvalidOperationException>(() => Build(Environments.Production)).Message.ShouldContain("leads to no file");
    }

    [Fact]
    public void SubfoldersAreSkipped()
    {
        // Kubernetes mounts its service-account token under <secrets>/kubernetes.io/serviceaccount.
        var token = Path.Combine(_files.Directory, "kubernetes.io", "serviceaccount");
        Directory.CreateDirectory(token);
        File.WriteAllText(Path.Combine(token, "token"), "not-ours");
        _files.Add("Oidc:ClientSecret", Value);

        Build(Environments.Production)["Oidc:ClientSecret"].ShouldBe(Value);
    }

    [Theory]
    [InlineData(@"\\fileserver\secrets")]
    [InlineData("//fileserver/secrets")]
    public void ANetworkSecretDirectoryStopsTheHost(string directory) =>
        Should.Throw<InvalidOperationException>(() => Build(Environments.Production, directory: directory)).Message.ShouldContain("network share");

    [Fact]
    public void AFileOthersCanWriteStopsTheHost()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes only.");
        _files.Add("Oidc:ClientSecret", Value);
#pragma warning disable CA1416 // Guarded by the skip above.
        File.SetUnixFileMode(Path.Combine(_files.Directory, "Oidc__ClientSecret"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherWrite);
#pragma warning restore CA1416
        Should.Throw<InvalidOperationException>(() => Build(Environments.Production)).Message.ShouldContain("read-only");
    }

    [Fact]
    public void TwoFilesForOneSecretStopTheHost()
    {
        _files.Add("Oidc:ClientSecret", Value);
        File.WriteAllText(Path.Combine(_files.Directory, "oidc__clientsecret"), "other");
        Assert.SkipWhen(Directory.GetFiles(_files.Directory).Length < 2, "This file system ignores case: the two names are one file.");

        Should.Throw<InvalidOperationException>(() => Build(Environments.Production)).Message.ShouldContain("given twice");
    }

    [Fact]
    public void WithoutASecretDirectoryNothingIsReadFromAnyDefaultFolder() =>
        Build(Environments.Production, directory: string.Empty).AsEnumerable().ShouldNotContain(kv => SecretNames.IsSecret(kv.Key));

    [Theory]
    [MemberData(nameof(DriverVariables))]
    public void AVariableADriverReadsACredentialFromStopsTheHost(string name)
    {
        var refused = Should.Throw<InvalidOperationException>(() => Build(Environments.Production, variables: v => v == name ? Value : null));
        refused.Message.ShouldContain(name);
        refused.Message.ShouldNotContain(Value);
    }

    public static TheoryData<string> DriverVariables => [.. SecretSourceGuard.DriverCredentialVariables];

    [Theory]
    [InlineData("Host=db;Username=iam_audit;Passfile=/home/app/.pgpass", "passfile")]
    [InlineData("Host=db;Username=iam_audit;SSL Password=x", "ssl password")]
    [InlineData("Host=db;Username=iam_audit;SSL Key=/keys/client.key", "ssl key")]
    [InlineData("Server=db;User ID=iam_audit;Authentication=Active Directory Default", "authentication")]
    [InlineData("Server=db;Authentication=ActiveDirectoryManagedIdentity", "authentication")]
    public void AConnectionStringThatTakesACredentialFromElsewhereStopsTheHost(string connectionString, string keyword)
    {
        _files.Add("DatabasePasswords:audit", Value);
        var refused = Should.Throw<InvalidOperationException>(() => Build(Environments.Production, b => Memory(b, ("ConnectionStrings:audit", connectionString))));
        refused.Message.ShouldContain($"'{keyword}'");
        refused.Message.ShouldNotContain(Value);
    }

    [Fact]
    public void AConnectionStringWithoutItsPasswordFileStopsTheHost()
    {
        var refused = Should.Throw<InvalidOperationException>(() =>
            Build(Environments.Production, b => Memory(b, ("ConnectionStrings:audit", "Host=db;Database=iam;Username=iam_audit"))));
        refused.Message.ShouldContain("DatabasePasswords__audit");
    }

    [Theory]
    [InlineData("Server=db;Database=iam;Integrated Security=true")]
    [InlineData("Server=db;Database=iam;Trusted_Connection=yes")]
    [InlineData("Server=db;Database=iam;Integrated Security=SSPI")]
    [InlineData("Server=db;Database=iam;User ID=iam_audit;Authentication=SqlPassword")]
    public void IntegratedSecurityNeedsNoPasswordFileAndSqlPasswordIsAccepted(string connectionString)
    {
        if (connectionString.Contains("SqlPassword", StringComparison.Ordinal))
        {
            _files.Add("DatabasePasswords:audit", Value);
        }

        Build(Environments.Production, b => Memory(b, ("ConnectionStrings:audit", connectionString))).GetConnectionString("audit").ShouldNotBeNull();
    }

    [Fact]
    public void OnlyTheExactInMemoryProviderCountsAsCode()
    {
        var refused = Should.Throw<InvalidOperationException>(() =>
            Build(Environments.Production, b => b.Add(new LookalikeSource(new Dictionary<string, string?> { ["Oidc:ClientSecret"] = Value }))));
        refused.Message.ShouldContain("not the secret files");
        refused.Message.ShouldNotContain(Value);
    }

    [Fact]
    public void DevelopmentInsideAContainerStopsTheHost() =>
        Should.Throw<InvalidOperationException>(() =>
            Build(Environments.Development, directory: string.Empty, variables: v => v == "DOTNET_RUNNING_IN_CONTAINER" ? "true" : null))
            .Message.ShouldContain("container");

    [Fact]
    public void DevelopmentWithASecretDirectoryStopsTheHost() =>
        Should.Throw<InvalidOperationException>(() => Build(Environments.Development)).Message.ShouldContain(SecretSettings.DirectoryKey);

    [Fact]
    public void DevelopmentOnADevelopersMachineStillAcceptsSecretsFromAnywhere() =>
        Build(Environments.Development, b => b.AddCommandLine([$"--Oidc:ClientSecret={Value}"]), directory: string.Empty, variables: v => v == "PGPASSWORD" ? "x" : null)
            ["Oidc:ClientSecret"].ShouldBe(Value);

    [Fact]
    public void ASourceAddedAfterStartupIsCheckedAgain()
    {
        string? violation = null;
        var configuration = Build(Environments.Production, onLaterViolation: m => violation = m);
        violation.ShouldBeNull();

        configuration.AddCommandLine([$"--Oidc:ClientSecret={Value}"]);

        violation.ShouldNotBeNull();
        violation.ShouldContain("command line");
        violation.ShouldNotContain(Value);
    }

    [Theory]
    [InlineData("SqlServer", "Server=db;User ID=iam_bootstrap_x;UID=iam_api", "iam_api")]
    [InlineData("PostgreSql", "Host=db;Username=iam_bootstrap_x;User ID=iam_api", "iam_api")]
    [InlineData("SqlServer", "Server=db;User ID=iam_bootstrap_x", "iam_bootstrap_x")]
    [InlineData("PostgreSql", "Host=db", "")]
    public void TheLoginIsReadByTheDriversOwnParser(string name, string connectionString, string login) =>
        Provider(name).LoginOf(connectionString).ShouldBe(login);

    [Theory]
    [InlineData("SqlServer", "Server=db;User ID=a;Connect Timeout=not-a-number-zq")]
    [InlineData("PostgreSql", "Host=db;Username=a;Port=not-a-number-zq")]
    [InlineData("PostgreSql", "Host=db;Username=a;No Such Keyword-zq=1")]
    public void AnUnreadableConnectionStringIsRefusedWithoutEchoingIt(string name, string connectionString)
    {
        var provider = Provider(name);
        foreach (var refused in new[]
        {
            Should.Throw<InvalidOperationException>(() => provider.WithPassword(connectionString, Value)),
            Should.Throw<InvalidOperationException>(() => provider.LoginOf(connectionString)),
        })
        {
            refused.Message.ShouldNotContain("-zq");
            refused.Message.ShouldNotContain(Value);
        }
    }

    private static IIamDatabaseProvider Provider(string name) => name == "SqlServer" ? new SqlServerDatabaseProvider() : new PostgreSqlDatabaseProvider();

    private static void Memory(IConfigurationBuilder builder, params (string Key, string Value)[] values) =>
        builder.AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)));

    private static void LinkOrSkip(Action create)
    {
        try
        {
            create();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Windows creates links only with Developer Mode or the right privilege; CI (Linux) always runs these.
            Assert.Skip("This machine may not create symbolic links.");
        }
    }

    private ConfigurationManager Build(
        string environment,
        Action<IConfigurationBuilder>? sources = null,
        string? directory = null,
        Func<string, string?>? variables = null,
        Action<string>? onLaterViolation = null)
    {
        var configuration = new ConfigurationManager();
        directory ??= _files.Directory;
        if (directory.Length > 0)
        {
            configuration.AddInMemoryCollection([new(SecretSettings.DirectoryKey, directory)]);
        }

        sources?.Invoke(configuration);
        SecretSettings.AddIamSecrets(
            configuration,
            new TestEnvironment(environment),
            variables ?? (_ => null),
            onLaterViolation ?? (m => throw new InvalidOperationException("Unexpected later violation: " + m)));
        return configuration;
    }

    private sealed class LookalikeSource(Dictionary<string, string?> values) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => new LookalikeProvider(new MemoryConfigurationSource { InitialData = values });
    }

    private sealed class LookalikeProvider(MemoryConfigurationSource source) : MemoryConfigurationProvider(source);

    private sealed class TestEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "test";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
