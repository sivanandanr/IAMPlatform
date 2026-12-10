using System.Globalization;
using IAM.BuildingBlocks.Persistence;
using IAM.Modules.Account.Application.Accounts;
using IAM.Modules.Catalog.Application.Applications;
using IAM.Modules.Catalog.Application.Entitlements;
using IAM.Modules.Identity.Application.Attributes;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Organization.Application.Workgroups;
using IAM.Modules.Policy.Application.Changes;
using IAM.Modules.Policy.Application.Matrix;
using IAM.Modules.Policy.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace IAM.Tools.LocalSeed;

/// <summary>The three people the seed acts as (DL-126): the maker proposes, a different checker approves, the owner owns and accepts.</summary>
internal sealed record SeedActors(string Maker, string Checker, string Owner);

/// <summary>What the seed made or found, in order; ids so the caller can wire workers to them.</summary>
internal sealed class SeedReport
{
    private readonly List<string> _lines = [];

    public IReadOnlyList<string> Lines => _lines;

    public Dictionary<string, Guid> Attributes { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, Guid> Applications { get; } = new(StringComparer.Ordinal);

    public Dictionary<(string Application, string Key), PublishedEntitlement> Entitlements { get; } = [];

    public int Created { get; private set; }

    public int Existing { get; private set; }

    public void Made(string what)
    {
        Created++;
        _lines.Add($"created  {what}");
    }

    public void Found(string what)
    {
        Existing++;
        _lines.Add($"exists   {what}");
    }

    public void Note(string what) => _lines.Add($"note     {what}");
}

internal sealed record PublishedEntitlement(Guid Id, int Version, string ContentHash);

/// <summary>
/// The seed stopped: something with a seed key exists but isn't finished (a draft or a proposal waiting), or a module refused a step. The
/// message names the item and the refusal, never data values. Nothing after the failed step was attempted.
/// </summary>
internal sealed class SeedStoppedException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Seeds the catalog through the modules' own administration services (DL-126): each change is made by the maker and approved by a
/// different checker, so the services' permission, maker-checker and audit rules all apply. An item that already exists and is active is
/// kept as it is; one that exists but isn't active stops the run, so a half-made item is never overwritten or approved by the seed.
/// </summary>
internal sealed class SeedRunner(IServiceProvider services, SeedActors actors)
{
    private const string Reason = "Local seed dataset (DL-126)";

    public async Task<SeedReport> RunAsync(CancellationToken cancellationToken)
    {
        var report = new SeedReport();
        foreach (var attribute in SeedPlan.Attributes)
        {
            report.Attributes[attribute.Key] = await AttributeAsync(attribute, report, cancellationToken).ConfigureAwait(false);
        }

        await WorkgroupAsync(report, cancellationToken).ConfigureAwait(false);
        foreach (var application in SeedPlan.Applications)
        {
            report.Applications[application.Key] = await ApplicationAsync(application, report, cancellationToken).ConfigureAwait(false);
            foreach (var entitlement in application.Entitlements)
            {
                report.Entitlements[(application.Key, entitlement.Key)] = await EntitlementAsync(application, entitlement, report, cancellationToken).ConfigureAwait(false);
            }
        }

        await NamingRuleAsync(report.Applications[SeedPlan.DirectoryApplication], report, cancellationToken).ConfigureAwait(false);
        foreach (var rule in SeedPlan.SodRules)
        {
            await SodRuleAsync(rule, report, cancellationToken).ConfigureAwait(false);
        }

        await BirthrightAsync(report, cancellationToken).ConfigureAwait(false);
        await MatrixAsync(report, cancellationToken).ConfigureAwait(false);
        return report;
    }

    // ---- Attributes (Identity, DL-064) -------------------------------------------------------------------------------------

    private async Task<Guid> AttributeAsync(SeedAttribute attribute, SeedReport report, CancellationToken cancellationToken)
    {
        var what = $"attribute {attribute.Key}";
        var published = await As(actors.Maker, (IAttributeCatalog c) => c.FindPublishedByKeyAsync(attribute.Key, cancellationToken)).ConfigureAwait(false);
        if (published is not null)
        {
            report.Found(what);
            return published.AttributeDefinitionId;
        }

        var draft = await As(actors.Maker, (IAttributeCatalogAdministration a) => a.FindDraftAsync(attribute.Key, cancellationToken)).ConfigureAwait(false);
        if (draft is not null)
        {
            throw new SeedStoppedException($"{what} exists but isn't published. Publish or withdraw it in the portal, then run the seed again.");
        }

        var proposed = await Step(what, () => As(actors.Maker, async (IAttributeCatalogAdministration a) =>
        {
            var registered = await a.RegisterAsync(
                new RegisterAttributeRequest(attribute.Key, new AttributeDraftRequest(
                    attribute.DisplayName, "Code", "Beneficiary", SeedPlan.HrSource, "Internal", "None", SeedPlan.FreshnessMinutes, 8, ["Equals"])),
                cancellationToken).ConfigureAwait(false);
            return await a.ProposePublishAsync(registered.DefinitionId, Reason, cancellationToken).ConfigureAwait(false);
        })).ConfigureAwait(false);
        await Step(what, () => As(actors.Checker, (IAttributeCatalogAdministration a) => a.ApprovePublishAsync(proposed.Id, proposed.ContentHash, Reason, cancellationToken))).ConfigureAwait(false);
        report.Made(what);
        return proposed.DefinitionId;
    }

    // ---- The escalation workgroup (Organization, DL-068) ---------------------------------------------------------------------

    /// <summary>The maker is its member; the checker approves the members and, as a non-member, may (DL-068).</summary>
    private async Task WorkgroupAsync(SeedReport report, CancellationToken cancellationToken)
    {
        var what = $"workgroup {SeedPlan.EscalationWorkgroup}";
        var existing = await As(actors.Maker, (IWorkgroupAdministration a) => a.FindAsync(SeedPlan.EscalationWorkgroup, cancellationToken)).ConfigureAwait(false);
        if (existing is not null)
        {
            if (!existing.IsActive || existing.Draft is not null)
            {
                throw new SeedStoppedException($"{what} exists but isn't active, or has a draft. Finish or withdraw it in the portal, then run the seed again.");
            }

            report.Found(what);
            return;
        }

        var proposed = await Step(what, () => As(actors.Maker, async (IWorkgroupAdministration a) =>
        {
            var registered = await a.RegisterAsync(new RegisterWorkgroupRequest(SeedPlan.EscalationWorkgroup, "IAM operations (seed)", [actors.Maker]), cancellationToken).ConfigureAwait(false);
            return await a.ProposeAsync(registered.Id, Reason, cancellationToken).ConfigureAwait(false);
        })).ConfigureAwait(false);
        await Step(what, () => As(actors.Checker, (IWorkgroupAdministration a) => a.ApproveAsync(proposed.Id, proposed.ContentHash, Reason, cancellationToken))).ConfigureAwait(false);
        report.Made(what);
    }

    // ---- Applications and entitlements (Catalog, DL-066, DL-087) -----------------------------------------------------------

    private async Task<Guid> ApplicationAsync(SeedApplication application, SeedReport report, CancellationToken cancellationToken)
    {
        var what = $"application {application.Key}";
        var existing = await As(actors.Maker, (IApplicationCatalogAdministration a) => a.FindAsync(application.Key, cancellationToken)).ConfigureAwait(false);
        if (existing is not null)
        {
            if (!existing.IsActive || existing.Draft is not null)
            {
                throw new SeedStoppedException($"{what} exists but isn't active, or has a draft. Finish or withdraw it in the portal, then run the seed again.");
            }

            report.Found(what);
            return existing.Id;
        }

        var proposed = await Step(what, () => As(actors.Maker, async (IApplicationCatalogAdministration a) =>
        {
            var registered = await a.RegisterAsync(new RegisterApplicationRequest(application.Key, application.DisplayName, new ApplicationSettingsInput(actors.Owner, [])), cancellationToken).ConfigureAwait(false);
            return await a.ProposeAsync(registered.Id, Reason, cancellationToken).ConfigureAwait(false);
        })).ConfigureAwait(false);
        await Step(what, () => As(actors.Checker, (IApplicationCatalogAdministration a) => a.ApproveAsync(proposed.Id, proposed.ContentHash, Reason, cancellationToken))).ConfigureAwait(false);
        report.Made(what);
        return proposed.ApplicationId;
    }

    private async Task<PublishedEntitlement> EntitlementAsync(SeedApplication application, SeedEntitlement entitlement, SeedReport report, CancellationToken cancellationToken)
    {
        var what = $"entitlement {application.Key}/{entitlement.Key}";
        var existing = await As(actors.Maker, (IEntitlementCatalogAdministration a) => a.FindAsync(application.Key, entitlement.Key, cancellationToken)).ConfigureAwait(false);
        if (existing is not null)
        {
            if (!existing.IsActive || existing.Active is null || existing.Draft is not null)
            {
                throw new SeedStoppedException($"{what} exists but isn't active, or has a draft. Finish or withdraw it in the portal, then run the seed again.");
            }

            report.Found(what);
            return new PublishedEntitlement(existing.Id, existing.Active.VersionNumber, existing.Active.ContentHash);
        }

        var settings = new EntitlementSettingsText(
            "SecurityGroup",
            SeedPlan.GroupName(entitlement.Key),
            entitlement.DisplayName,
            "Person",
            actors.Owner,
            SeedPlan.EscalationWorkgroup,
            entitlement.Privileged,
            entitlement.Privileged ? "High" : "Medium",
            entitlement.Privileged ? ["Secondary"] : ["Primary"],
            entitlement.Privileged ? "FixedDays" : "RequesterChooses",
            entitlement.Privileged ? 14 : null,
            entitlement.Privileged ? null : 30,
            entitlement.Privileged ? null : 90);
        var registered = await Step(what, () => As(actors.Maker, (IEntitlementCatalogAdministration a) =>
            a.RegisterAsync(report.Applications[application.Key], entitlement.Key, entitlement.DisplayName, settings, cancellationToken))).ConfigureAwait(false);

        // The named owner accepts this exact draft before anyone can propose it (DL-087b).
        await Step(what, () => As(actors.Owner, (IEntitlementCatalogAdministration a) => a.AcceptOwnershipAsync(registered.Id, registered.Draft!.ContentHash, cancellationToken))).ConfigureAwait(false);
        var proposed = await Step(what, () => As(actors.Maker, (IEntitlementCatalogAdministration a) => a.ProposeAsync(registered.Id, Reason, cancellationToken))).ConfigureAwait(false);
        await Step(what, () => As(actors.Checker, (IEntitlementCatalogAdministration a) => a.ApproveAsync(proposed.Id, proposed.ContentHash, Reason, cancellationToken))).ConfigureAwait(false);
        report.Made(what);
        return new PublishedEntitlement(registered.Id, proposed.VersionNumber, proposed.ContentHash);
    }

    // ---- SoD rules and the birthright policy (Policy, DL-112) --------------------------------------------------------------

    // ---- Naming rule (Account, DL-089, DL-129) -----------------------------------------------------------------------------

    /// <summary>The directory application's Primary-account naming rule: drafted and proposed by the maker, approved by the checker.</summary>
    private async Task NamingRuleAsync(Guid directoryApplication, SeedReport report, CancellationToken cancellationToken)
    {
        var what = $"naming rule {SeedPlan.DirectoryApplication}/{SeedPlan.NamedAccountType}";
        var existing = await As(actors.Maker, (IAccountAdministration a) => a.FindNamingRuleAsync(directoryApplication, SeedPlan.NamedAccountType, cancellationToken)).ConfigureAwait(false);
        if (existing is not null)
        {
            if (existing.Active is null || existing.Draft is not null)
            {
                throw new SeedStoppedException($"{what} exists but isn't active, or has a draft. Finish or withdraw it in the portal, then run the seed again.");
            }

            report.Found(what);
            return;
        }

        var parts = SeedPlan.NamingParts.Select(p => (NamePartText?)new NamePartText(p.Literal, p.Attribute, [], null)).ToList();
        var proposed = await Step(what, () => As(actors.Maker, async (IAccountAdministration a) =>
        {
            await a.SetNamingDraftAsync(directoryApplication, SeedPlan.NamedAccountType, null, parts, SeedPlan.NamingMaxLength, cancellationToken).ConfigureAwait(false);
            return await a.ProposeNamingRuleAsync(directoryApplication, SeedPlan.NamedAccountType, Reason, cancellationToken).ConfigureAwait(false);
        })).ConfigureAwait(false);
        await Step(what, () => As(actors.Checker, (IAccountAdministration a) => a.ApproveNamingRuleAsync(proposed.Id, proposed.ContentHash, Reason, cancellationToken))).ConfigureAwait(false);
        report.Made(what);
    }

    private async Task SodRuleAsync(SeedSodRule rule, SeedReport report, CancellationToken cancellationToken)
    {
        var what = $"SoD rule {rule.Key}";
        var existing = (await As(actors.Maker, (ISodRuleAdministration a) => a.ListAsync(cancellationToken)).ConfigureAwait(false))
            .FirstOrDefault(r => string.Equals(r.Key, rule.Key, StringComparison.Ordinal));
        if (existing is not null)
        {
            if (!string.Equals(existing.State, "Active", StringComparison.Ordinal))
            {
                throw new SeedStoppedException($"{what} exists but isn't active. Finish or withdraw it in the portal, then run the seed again.");
            }

            report.Found(what);
            return;
        }

        var first = report.Entitlements[(rule.First.ApplicationKey, rule.First.Key)].Id;
        var second = report.Entitlements[(rule.Second.ApplicationKey, rule.Second.Key)].Id;
        var proposed = await Step(what, () => As(actors.Maker, (ISodRuleAdministration a) => a.ProposeCreateAsync(rule.Key, rule.Name, first, second, Reason, cancellationToken))).ConfigureAwait(false);
        await Step(what, () => As(actors.Checker, (ISodRuleAdministration a) => a.ApproveAsync(proposed.Id, proposed.ContentHash, Reason, cancellationToken))).ConfigureAwait(false);
        report.Made(what);
    }

    private async Task BirthrightAsync(SeedReport report, CancellationToken cancellationToken)
    {
        var what = $"birthright policy {SeedPlan.BirthrightKey}";
        var existing = (await As(actors.Maker, (IBirthrightPolicyAdministration a) => a.ListAsync(cancellationToken)).ConfigureAwait(false))
            .FirstOrDefault(p => string.Equals(p.Key, SeedPlan.BirthrightKey, StringComparison.Ordinal));
        if (existing is not null)
        {
            if (existing.ActiveVersion is null || existing.DraftVersion is not null || existing.Retired)
            {
                throw new SeedStoppedException($"{what} exists but isn't active, or has a draft. Finish or withdraw it in the portal, then run the seed again.");
            }

            report.Found(what);
            return;
        }

        var grant = report.Entitlements[(SeedPlan.BirthrightGrant.ApplicationKey, SeedPlan.BirthrightGrant.Key)];
        var document = SeedDocuments.Birthright(actors.Owner, report.Attributes[SeedPlan.DepartmentKey], SeedPlan.PilotDepartment, grant);
        var proposed = await Step(what, () => As(actors.Maker, async (IBirthrightPolicyAdministration a) =>
        {
            var created = await a.CreateAsync(SeedPlan.BirthrightKey, document, cancellationToken).ConfigureAwait(false);
            return await a.ProposeAsync(created.Id, Reason, cancellationToken).ConfigureAwait(false);
        })).ConfigureAwait(false);
        await Step(what, () => As(actors.Checker, (IBirthrightPolicyAdministration a) => a.ApproveAsync(proposed.Id, proposed.ContentHash, Reason, cancellationToken))).ConfigureAwait(false);
        report.Made(what);
    }

    // ---- The approval matrix (Policy, DL-090) ------------------------------------------------------------------------------

    private async Task MatrixAsync(SeedReport report, CancellationToken cancellationToken)
    {
        const string what = "approval matrix";
        var existing = await As(actors.Maker, (IApprovalMatrixAdministration a) => a.FindAsync(cancellationToken)).ConfigureAwait(false);
        if (existing?.Draft is not null)
        {
            throw new SeedStoppedException($"The {what} has a draft. Finish or withdraw it in the portal, then run the seed again.");
        }

        if (existing?.Active is not null)
        {
            // There is one matrix per deployment: the seed never replaces one, even its own.
            report.Found(what);
            report.Note("the approval matrix already has a published version; the seed didn't change it");
            return;
        }

        var document = SeedDocuments.Matrix(report.Attributes[SeedPlan.DepartmentKey], report.Attributes[SeedPlan.CompanyKey]);
        var proposed = await Step(what, () => As(actors.Maker, async (IApprovalMatrixAdministration a) =>
        {
            await a.SetDraftAsync(null, document, cancellationToken).ConfigureAwait(false);
            return await a.ProposeAsync(Reason, cancellationToken).ConfigureAwait(false);
        })).ConfigureAwait(false);
        await Step(what, () => As(actors.Checker, (IApprovalMatrixAdministration a) => a.ApproveAsync(proposed.Id, proposed.ContentHash, Reason, cancellationToken))).ConfigureAwait(false);
        report.Made(what);
    }

    // ---- Acting as a person ------------------------------------------------------------------------------------------------

    /// <summary>One scope per call, acting as <paramref name="actor"/>: its DbContexts, audit writer and permission checks all see that person.</summary>
    private async Task<T> As<TService, T>(string actor, Func<TService, Task<T>> call)
        where TService : notnull
    {
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SeedActor>().Act(actor);
        return await call(scope.ServiceProvider.GetRequiredService<TService>()).ConfigureAwait(false);
    }

    /// <summary>Names the item a module refused; the refusal's type and code, never the data.</summary>
    private static async Task<T> Step<T>(string what, Func<Task<T>> step)
    {
        try
        {
            return await step().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not SeedStoppedException and not OperationCanceledException)
        {
            throw new SeedStoppedException($"{what}: refused ({Describe(ex)}). Nothing after this step was attempted.", ex);
        }
    }

    private static string Describe(Exception ex)
    {
        var refusal = ex.GetType().GetProperty("Refusal")?.GetValue(ex);
        return refusal is null ? ex.GetType().Name : string.Create(CultureInfo.InvariantCulture, $"{ex.GetType().Name}: {refusal}");
    }
}

/// <summary>The acting person for one scope (DL-126); the seed sets it before resolving any service.</summary>
internal sealed class SeedActor : IAuditActorAccessor
{
    public string? CurrentActor { get; private set; }

    public void Act(string actor)
    {
        if (CurrentActor is not null)
        {
            throw new InvalidOperationException("A seed scope acts as one person only.");
        }

        CurrentActor = actor;
    }
}
