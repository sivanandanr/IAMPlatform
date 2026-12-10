using IAM.Connectors.ActiveDirectory.Mock;
using IAM.Connectors.Sdk;
using IAM.Modules.Provisioning.Domain.Items;
using Microsoft.Extensions.Configuration;

namespace IAM.Workers.Provisioning;

/// <summary>
/// What the in-memory mock AD connector holds when the worker starts (DL-129): its base DN, the OUs and the groups an
/// administrator would have made outside IAM. <c>Provisioning:Targets:mock-ad:BaseDn</c>, <c>Containers:N</c> (an OU's
/// full name) and <c>Groups:N</c> (a group's full name, directly in a listed OU). Every name must sit inside the base DN,
/// each list is bounded and has no repeats, and every binding to <c>mock-ad</c> must name listed OUs; anything else stops
/// the worker, so a mismatch shows at start, not as a failed grant. The mock is never production-ready (rule 10).
/// </summary>
public sealed class MockDirectorySettings
{
    public const string ConnectorKey = "mock-ad";

    public const string Section = "Provisioning:Targets:" + ConnectorKey;

    public const int MaxContainers = 50;

    public const int MaxGroups = 1000;

    private MockDirectorySettings(string baseDn, IReadOnlyList<string> containers, IReadOnlyList<string> groups)
    {
        BaseDn = baseDn;
        Containers = containers;
        Groups = groups;
    }

    public string BaseDn { get; }

    public IReadOnlyList<string> Containers { get; }

    public IReadOnlyList<string> Groups { get; }

    /// <summary>Reads and checks the settings against the bindings. Throws <see cref="InvalidOperationException"/> naming the setting at fault, never its value.</summary>
    public static MockDirectorySettings From(IConfiguration configuration, IReadOnlyList<ConnectorBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(bindings);
        var section = configuration.GetSection(Section);
        var baseDn = section["BaseDn"] ?? MockActiveDirectoryConnector.DefaultBaseDn;
        if (DistinguishedName.Parse(baseDn) is not { Count: > 0 } bases || bases.Any(p => p.Type != "DC"))
        {
            throw new InvalidOperationException($"{Section}:BaseDn must be DC components only.");
        }

        var containers = Values(section, "Containers", MaxContainers);
        for (var i = 0; i < containers.Count; i++)
        {
            if (!DistinguishedName.IsValid(containers[i], baseDn)
                || DistinguishedName.Parse(containers[i]) is not { } parts
                || parts.Take(parts.Count - bases.Count).Any(p => p.Type != "OU"))
            {
                throw new InvalidOperationException($"{Section}:Containers:{i} must be an OU inside the base DN.");
            }
        }

        var groups = Values(section, "Groups", MaxGroups);
        for (var i = 0; i < groups.Count; i++)
        {
            if (!DistinguishedName.IsValid(groups[i], baseDn)
                || DistinguishedName.Parse(groups[i]) is not { Count: > 1 } parts
                || parts[0].Type != "CN"
                || !containers.Any(c => DistinguishedName.SameName(c, Parent(groups[i]))))
            {
                throw new InvalidOperationException($"{Section}:Groups:{i} must be a group directly in one of the listed containers.");
            }
        }

        foreach (var binding in bindings.Where(b => string.Equals(b.ConnectorKey, ConnectorKey, StringComparison.Ordinal)))
        {
            if (!containers.Any(c => DistinguishedName.SameName(c, binding.AccountContainer))
                || !containers.Any(c => DistinguishedName.SameName(c, binding.GroupContainer)))
            {
                throw new InvalidOperationException($"A {ConnectorKey} binding names a container that {Section}:Containers doesn't list.");
            }
        }

        return new MockDirectorySettings(baseDn, containers, groups);
    }

    /// <summary>Puts the listed OUs and groups into the mock, outer OUs first.</summary>
    public void Fill(MockActiveDirectoryConnector directory)
    {
        ArgumentNullException.ThrowIfNull(directory);
        foreach (var container in Containers.OrderBy(c => DistinguishedName.Parse(c)!.Count))
        {
            directory.AddContainerAt(container);
        }

        foreach (var group in Groups)
        {
            var name = DistinguishedName.Parse(group)![0].Value;
            directory.AddGroup(name, new ObjectRef(ObjectTypes.Container, Parent(group)!));
        }
    }

    private static List<string> Values(IConfigurationSection section, string key, int max)
    {
        var entries = section.GetSection(key).GetChildren().ToList();
        if (entries.Count > max)
        {
            throw new InvalidOperationException($"{Section}:{key} lists more than {max}.");
        }

        var values = new List<string>(entries.Count);
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Value) || entry.Value.Trim() != entry.Value)
            {
                throw new InvalidOperationException($"{Section}:{key}:{entry.Key} is empty or padded.");
            }

            values.Add(entry.Value);
        }

        return values.Distinct(StringComparer.OrdinalIgnoreCase).Count() == values.Count
            ? values
            : throw new InvalidOperationException($"{Section}:{key} names something more than once.");
    }

    private static string? Parent(string dn) => DistinguishedName.Parent(dn);
}
