using System.Text.Json;
using IAM.Tools.LocalSeed;
using Microsoft.Extensions.Configuration;
using Shouldly;

namespace IAM.Persistence.Tests;

/// <summary>DL-126: the seed refuses before it connects unless it is local, and its data is the blueprint's (§12), fixed and synthetic.</summary>
public sealed class LocalSeedToolTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("iam-seed-unit-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string[] Args(string maker = "dev.admin", string checker = "dev.approver", string owner = "dev.requester", string? output = null) =>
        ["--maker", maker, "--checker", checker, "--owner", owner, "--out", output ?? _directory];

    private static IConfiguration Config(string provider = "SqlServer", string host = "localhost,14333", params string[] skip)
    {
        var values = new Dictionary<string, string?> { ["IAM_DB_PROVIDER"] = provider };
        foreach (var schema in LocalSeedTool.Schemas.Except(skip))
        {
            values[$"ConnectionStrings:{schema}"] = provider == "SqlServer"
                ? $"Server={host};Database=iam;User ID=iam_app_{schema};TrustServerCertificate=true"
                : $"Host={host};Database=iam;Username=iam_app_{schema}";
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private LocalSeedTool.Arguments Parsed(params string[] args) => LocalSeedTool.Parse(args.Length == 0 ? Args() : args).ShouldNotBeNull();

    [Theory]
    [InlineData("SqlServer", "localhost,14333")]
    [InlineData("SqlServer", "tcp:127.0.0.1,1433")]
    [InlineData("SqlServer", @"(local)\SQLEXPRESS")]
    [InlineData("PostgreSql", "localhost")]
    [InlineData("PostgreSql", "[::1]:5432")]
    public void ALocalDatabaseInDevelopmentIsAccepted(string provider, string host) =>
        LocalSeedTool.Refusal(Parsed(), Config(provider, host), "Development").ShouldBeNull();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("development")]
    public void OutsideDevelopmentTheSeedRefuses(string? environment) =>
        LocalSeedTool.Refusal(Parsed(), Config(), environment).ShouldNotBeNull().ShouldContain("Development");

    [Theory]
    [InlineData("SqlServer", "db.corp.example")]
    [InlineData("SqlServer", "tcp:sql-prod,1433")]
    [InlineData("SqlServer", "10.0.0.5")]
    [InlineData("PostgreSql", "localhost,pg-prod")]
    [InlineData("PostgreSql", "host.docker.internal")]
    public void ADatabaseThatIsNotOnThisMachineIsRefused(string provider, string host) =>
        LocalSeedTool.Refusal(Parsed(), Config(provider, host), "Development").ShouldNotBeNull().ShouldContain("isn't this machine");

    [Fact]
    public void AMissingConnectionStringIsRefusedByName() =>
        LocalSeedTool.Refusal(Parsed(), Config(skip: "policy"), "Development").ShouldBe("ConnectionStrings:policy is not set.");

    [Theory]
    [InlineData("same", "same", "owner")]
    [InlineData("maker", "same", "same")]
    [InlineData("system:seed", "checker", "owner")]
    [InlineData("maker", "checker", "system:hr")]
    [InlineData("", "checker", "owner")]
    public void TheCheckerIsAnotherPersonAndNobodyIsAPlatformPrincipal(string maker, string checker, string owner) =>
        LocalSeedTool.Refusal(Parsed(Args(maker, checker, owner)), Config(), "Development").ShouldNotBeNull();

    [Fact]
    public void TheMakerMayOwnWhatTheyProposeButNeverDecideIt() =>
        LocalSeedTool.Refusal(Parsed(Args("dev.admin", "dev.approver", "dev.admin")), Config(), "Development").ShouldBeNull();

    [Theory]
    [InlineData("relative/out")]
    [InlineData(@"\\fileserver\share")]
    public void TheOutputMustBeALocalAbsoluteDirectory(string output) =>
        LocalSeedTool.Refusal(Parsed(Args(output: output)), Config(), "Development").ShouldNotBeNull().ShouldContain("--out");

    [Fact]
    public void AMissingOutputDirectoryIsRefused() =>
        LocalSeedTool.Refusal(Parsed(Args(output: Path.Combine(_directory, "missing"))), Config(), "Development").ShouldNotBeNull();

    [Theory]
    [InlineData]
    [InlineData("--maker", "a", "--checker", "b", "--owner", "c")]
    [InlineData("--maker", "a", "--maker", "b", "--owner", "c", "--out", "d")]
    [InlineData("--maker", "a", "--checker", "b", "--owner", "c", "--grant", "d")]
    public void UnexpectedArgumentsAreRefused(params string[] args) => LocalSeedTool.Parse(args).ShouldBeNull();

    [Fact]
    public async Task ARefusedRunChangesNothingAndWritesNoFile()
    {
        var output = new StringWriter();
        (await LocalSeedTool.RunAsync(Args(), Config(host: "db.corp.example"), "Development", output, TimeProvider.System, Ct)).ShouldBe(LocalSeedTool.Refused);
        output.ToString().ShouldContain("Nothing was changed");
        Directory.EnumerateFileSystemEntries(_directory).ShouldBeEmpty();
    }

    [Fact]
    public void ThePlanIsTheBlueprintsSizeWithStringCodesAndLeadingZeros()
    {
        var people = Enumerable.Range(1, SeedPlan.PersonCount).Select(SeedPlan.Person).ToList();
        people.ShouldSatisfyAllConditions(
            p => p.Count.ShouldBe(100),
            p => p.Select(x => x.EventId).Distinct().Count().ShouldBe(100),
            p => p.Select(x => x.EmployeeId).Distinct().Count().ShouldBe(100),
            p => p.Select(x => x.Company).Distinct().Order(StringComparer.Ordinal).ShouldBe(SeedPlan.Companies),
            p => p.Select(x => x.Department).Distinct().Order(StringComparer.Ordinal).ShouldBe(SeedPlan.Departments),
            p => p.Select(x => x.Subgroup).Distinct().Order(StringComparer.Ordinal).ShouldBe(SeedPlan.Subgroups));
        SeedPlan.Companies.Length.ShouldBe(5);
        SeedPlan.Departments.Length.ShouldBe(10);
        people[0].ShouldBe(new SeedPerson("seed-joiner-001", "000001", "0010", "010", "01"));
        SeedPlan.Applications.Length.ShouldBe(4);
        SeedPlan.Applications.Sum(a => a.Entitlements.Length).ShouldBe(20);

        // The overlap the matrix shows: everyone in the pilot department is also in the overlap company.
        people.Where(p => p.Department == SeedPlan.PilotDepartment).ShouldAllBe(p => p.Company == SeedPlan.OverlapCompany);
        people.Count(p => p.Department == SeedPlan.PilotDepartment).ShouldBe(10);
    }

    [Fact]
    public void TheHrFileHasEveryJoinerOnceAndIsNeverRewritten()
    {
        SeedFiles.WriteHrFile(_directory, TimeProvider.System).ShouldBeTrue();
        var path = Path.Combine(_directory, SeedFiles.HrFileName);
        var first = File.ReadAllText(path);
        using (var json = JsonDocument.Parse(first))
        {
            var events = json.RootElement.GetProperty("events").EnumerateArray().ToList();
            events.Count.ShouldBe(100);
            events[0].GetProperty("employeeId").GetString().ShouldBe("000001");
            events[0].GetProperty("attributes").GetProperty(SeedPlan.CompanyKey).GetString().ShouldBe("0010");
        }

        SeedFiles.WriteHrFile(_directory, TimeProvider.System).ShouldBeFalse();
        File.ReadAllText(path).ShouldBe(first);
    }

    [Fact]
    public void TheWorkerSettingsNameTheSeedSourceAndTheMockConnectorOnly()
    {
        var application = Guid.CreateVersion7();
        SeedFiles.WriteLifecycleSettings(_directory);
        SeedFiles.WriteProvisioningSettings(_directory, application);
        using var lifecycle = JsonDocument.Parse(File.ReadAllText(Path.Combine(_directory, SeedFiles.LifecycleSettingsName)));
        lifecycle.RootElement.GetProperty("Lifecycle").GetProperty("MockHr").GetProperty("Source").GetString().ShouldBe(SeedPlan.HrSource);

        // Read as the worker reads settings (DL-129): the binding, and a mock directory the worker's own check accepts.
        var provisioning = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddJsonFile(Path.Combine(_directory, SeedFiles.ProvisioningSettingsName)).Build();
        provisioning["Provisioning:Connectors:0:ConnectorKey"].ShouldBe("mock-ad");
        provisioning["Provisioning:Connectors:0:ApplicationId"].ShouldBe(application.ToString("D"));
        var mock = IAM.Workers.Provisioning.MockDirectorySettings.From(provisioning, IAM.Workers.Provisioning.ProvisioningWorkerHost.Bindings(provisioning));
        mock.ShouldSatisfyAllConditions(
            m => m.BaseDn.ShouldBe(SeedPlan.DirectoryBaseDn),
            m => m.Containers.ShouldBe([SeedPlan.AccountContainer, SeedPlan.GroupContainer]),
            m => m.Groups.ShouldBe(SeedPlan.DirectoryGroups));
    }

    [Fact]
    public void TheMatrixRulesOverlapAtDifferentPrioritiesAndHaveNoCatchAll()
    {
        using var json = JsonDocument.Parse(SeedDocuments.Matrix(Guid.CreateVersion7(), Guid.CreateVersion7()));
        var rules = json.RootElement.GetProperty("rules").EnumerateArray().ToList();
        rules.Select(r => r.GetProperty("priority").GetInt32()).ShouldBe([300, 200, 100]);
        rules.ShouldAllBe(r => !r.GetProperty("allowsWildcard").GetBoolean());
    }
}
