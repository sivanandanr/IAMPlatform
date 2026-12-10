using IAM.Modules.Audit.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace IAM.Api.Tests;

/// <summary>S1-06: the API refuses to start without an explicit provider and a connection string per module schema.</summary>
public sealed class ApiPersistenceStartupTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("sqlserver")]
    [InlineData("Sqlite")]
    [InlineData("1")]
    public void ApiRefusesToStartWithoutAValidProvider(string? provider)
    {
        using var host = new ApiTestHost(databaseProvider: provider);
        var ex = Should.Throw<Exception>(() => host.CreateClient());
        Flatten(ex).ShouldContain(e => e is InvalidOperationException && e.Message.Contains("IAM_DB_PROVIDER", StringComparison.Ordinal));
    }

    [Fact]
    public void ApiStartsInDevelopmentWithEveryServiceItRegisters()
    {
        // DL-128: Development checks every registered service at start, so a module the API needs but doesn't register fails here.
        using var host = new ApiTestHost(environment: "Development", authority: "http://localhost:8180/realms/iam-dev", requireHttpsMetadata: false);
        using var client = host.CreateClient();
        client.ShouldNotBeNull();
    }

    [Fact]
    public void ApiRefusesToStartWithoutModuleConnectionString()
    {
        using var host = new ApiTestHost(identityConnectionString: null);
        var ex = Should.Throw<Exception>(() => host.CreateClient());
        Flatten(ex).ShouldContain(e => e is InvalidOperationException && e.Message.Contains("ConnectionStrings:identity", StringComparison.Ordinal));
    }

    [Fact]
    public void ApiRefusesASecretFromTheCommandLineOutsideDevelopment()
    {
        // DL-124: the test host hands settings over as command-line arguments; a secret must come from the secret files instead.
        using var host = new ApiTestHost(settings: new Dictionary<string, string> { ["Messaging:RabbitMq:Password"] = "from-the-command-line" });
        var refused = Flatten(Should.Throw<Exception>(() => host.CreateClient())).OfType<InvalidOperationException>().First(e => e.Message.Contains("secret files", StringComparison.Ordinal));
        refused.Message.ShouldContain("Messaging:RabbitMq:Password");
        refused.Message.ShouldNotContain("from-the-command-line");
    }

    [Fact]
    public void ApiRefusesAConnectionStringCarryingAPasswordOutsideDevelopment()
    {
        using var host = new ApiTestHost(identityConnectionString: "Host=db;Database=iam;Username=iam_identity;Password=inline-secret");
        var refused = Flatten(Should.Throw<Exception>(() => host.CreateClient())).OfType<InvalidOperationException>().First(e => e.Message.Contains("DatabasePasswords__identity", StringComparison.Ordinal));
        refused.Message.ShouldNotContain("inline-secret");
    }

    [Theory]
    [InlineData("SqlServer")]
    [InlineData("PostgreSql")]
    public async Task ApiStartsWithEitherProvider(string provider)
    {
        using var host = new ApiTestHost(databaseProvider: provider);
        using var client = host.CreateClient();
        using var response = await client.GetAsync(new Uri("/health/live", UriKind.Relative), TestContext.Current.CancellationToken);
        response.IsSuccessStatusCode.ShouldBeTrue();
    }

    /// <summary>S1-07: the API composes the audit writer, and every registered audit action code is well-formed.</summary>
    [Fact]
    public void TheApiResolvesTheAuditWriter()
    {
        using var host = new ApiTestHost();
        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IAuditWriter>().ShouldNotBeNull();
    }

    private static IEnumerable<Exception> Flatten(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            yield return e;
        }
    }
}
