using IAM.Connectors.ActiveDirectory.Mock;
using IAM.Connectors.Sdk;
using IAM.Modules.Provisioning.Domain.Items;
using IAM.Workers.Provisioning;
using Microsoft.Extensions.Configuration;
using Shouldly;

namespace IAM.Persistence.Tests.Provisioning;

/// <summary>DL-129: what the mock directory holds at start, and every setting that stops the worker instead.</summary>
public sealed class MockDirectorySettingsTests
{
    private const string Base = "DC=corp,DC=test";
    private const string Users = "OU=Users,OU=Staff," + Base;
    private const string Groups = "OU=Groups," + Base;
    private const string Section = MockDirectorySettings.Section;

    private static readonly ConnectorBinding MockBinding = new(Guid.NewGuid(), MockDirectorySettings.ConnectorKey, Users, Groups);

    [Fact]
    public async Task TheListedOusAndGroupsAreInTheMock()
    {
        var settings = MockDirectorySettings.From(Config(Valid()), [MockBinding]);
        var directory = new MockActiveDirectoryConnector(ConnectorSettings.Default, new InMemoryOperationLedger(), settings.BaseDn);

        settings.Fill(directory);

        foreach (var container in new[] { Users, Groups })
        {
            (await directory.ReadAsync(new ObjectRef(ObjectTypes.Container, container), CancellationToken.None)).ShouldNotBeNull();
        }

        (await directory.ReadAsync(new ObjectRef(ObjectTypes.Entitlement, $"CN=readers,{Groups}"), CancellationToken.None)).ShouldNotBeNull();
        (await directory.ReadAsync(new ObjectRef(ObjectTypes.Entitlement, $"CN=other,{Groups}"), CancellationToken.None)).ShouldBeNull("only what is listed");
    }

    [Fact]
    public void NothingListedIsAnEmptyMockUnderTheDefaultBase()
    {
        var settings = MockDirectorySettings.From(Config([]), []);

        settings.ShouldSatisfyAllConditions(
            s => s.BaseDn.ShouldBe(MockActiveDirectoryConnector.DefaultBaseDn),
            s => s.Containers.ShouldBeEmpty(),
            s => s.Groups.ShouldBeEmpty());
    }

    public static TheoryData<string, string, string?> Refused => new()
    {
        { "a base DN that isn't DC parts", "BaseDn", "OU=x,DC=corp,DC=test" },
        { "a container outside the base", "Containers:0", "OU=Users,DC=other,DC=test" },
        { "a container that is a CN", "Containers:0", "CN=Users,DC=corp,DC=test" },
        { "a container repeated in another case", "Containers:2", "ou=groups,dc=corp,dc=test" },
        { "an empty container", "Containers:0", "" },
        { "a padded container", "Containers:0", " OU=Users,OU=Staff,DC=corp,DC=test" },
        { "a group outside the base", "Groups:0", "CN=readers,OU=Groups,DC=other,DC=test" },
        { "a group in an unlisted OU", "Groups:0", "CN=readers,OU=Admins,DC=corp,DC=test" },
        { "a group that is an OU", "Groups:0", "OU=readers,OU=Groups,DC=corp,DC=test" },
        { "a group in an OU inside a listed one", "Groups:0", "CN=readers,OU=Deep,OU=Groups,DC=corp,DC=test" },
        { "a name with an injected filter", "Groups:0", "CN=readers)(objectClass=*,OU=Groups,DC=corp,DC=test" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void ABadSettingStopsTheWorker(string because, string key, string? value)
    {
        var settings = Valid().ToDictionary();
        settings[$"{Section}:{key}"] = value;

        Should.Throw<InvalidOperationException>(() => MockDirectorySettings.From(Config(settings), [MockBinding]), because);
    }

    [Fact]
    public void AMockBindingToAnUnlistedContainerStopsTheWorker()
    {
        var elsewhere = MockBinding with { AccountContainer = "OU=Contractors," + Base };

        Should.Throw<InvalidOperationException>(() => MockDirectorySettings.From(Config(Valid()), [elsewhere]))
            .Message.ShouldNotContain("Contractors", Case.Insensitive, "names the setting, never its value");
    }

    [Fact]
    public void ABindingToAnotherConnectorIsNotTheMocks()
    {
        var other = new ConnectorBinding(Guid.NewGuid(), "real-ad", "OU=Elsewhere," + Base, "OU=Elsewhere," + Base);

        Should.NotThrow(() => MockDirectorySettings.From(Config(Valid()), [MockBinding, other]));
    }

    [Fact]
    public void TheListsAreBounded()
    {
        var containers = Enumerable.Range(0, MockDirectorySettings.MaxContainers + 1)
            .Select(i => new KeyValuePair<string, string?>($"{Section}:Containers:{i}", $"OU=c{i},{Base}"));
        var groups = Enumerable.Range(0, MockDirectorySettings.MaxGroups + 1)
            .Select(i => new KeyValuePair<string, string?>($"{Section}:Groups:{i}", $"CN=g{i},{Groups}"));

        Should.Throw<InvalidOperationException>(() => MockDirectorySettings.From(Config(containers), []));
        Should.Throw<InvalidOperationException>(() => MockDirectorySettings.From(Config([new($"{Section}:Containers:0", Groups), .. groups]), []));
    }

    private static Dictionary<string, string?> Valid() => new()
    {
        [$"{Section}:BaseDn"] = Base,
        [$"{Section}:Containers:0"] = Users,
        [$"{Section}:Containers:1"] = Groups,
        [$"{Section}:Groups:0"] = $"CN=readers,{Groups}",
    };

    private static IConfiguration Config(IEnumerable<KeyValuePair<string, string?>> settings) =>
        new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
}
