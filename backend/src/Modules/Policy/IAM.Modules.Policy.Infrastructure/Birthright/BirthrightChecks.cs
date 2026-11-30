using IAM.Modules.Catalog.Contracts;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Organization.Contracts;
using IAM.Modules.Policy.Application.Rules;
using IAM.Modules.Policy.Domain.Birthright;
using IAM.Modules.Policy.Domain.Changes;
using IAM.Modules.Policy.Domain.Rules;
using IAM.Modules.Policy.Domain.Sod;
using IAM.Modules.Policy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IAM.Modules.Policy.Infrastructure.Birthright;

/// <summary>Audit action codes of birthright policies and SoD rules (registered with the audit writer by the Policy module).</summary>
public static class PolicyChangeAuditActions
{
    public const string BirthrightDraftSet = "policy.birthright.draft_set";
    public const string BirthrightProposed = "policy.birthright.proposed";
    public const string BirthrightApproved = "policy.birthright.approved";
    public const string BirthrightRejected = "policy.birthright.rejected";
    public const string BirthrightWithdrawn = "policy.birthright.withdrawn";
    public const string BirthrightRefused = "policy.birthright.refused";
    public const string BirthrightTarget = "policy.birthright_policy";

    public const string SodProposed = "policy.sod.proposed";
    public const string SodApproved = "policy.sod.approved";
    public const string SodRejected = "policy.sod.rejected";
    public const string SodWithdrawn = "policy.sod.withdrawn";
    public const string SodRefused = "policy.sod.refused";
    public const string SodTarget = "policy.sod_rule";

    public static IReadOnlyList<string> All { get; } =
    [
        BirthrightDraftSet, BirthrightProposed, BirthrightApproved, BirthrightRejected, BirthrightWithdrawn, BirthrightRefused,
        SodProposed, SodApproved, SodRejected, SodWithdrawn, SodRefused,
    ];
}

/// <summary>
/// Compiles a birthright document's condition against the catalog: only published attributes, read through Identity's
/// contract (built-in facts are about requests, entitlements and applications, never a person, so none are allowed).
/// </summary>
public sealed class BirthrightCompiler(IAttributeCatalog catalog)
{
    /// <summary>The version id compiled into the stored hash, so the compiled hash describes content only (as for the matrix).</summary>
    public static readonly Guid HashVersion = Guid.Empty;

    public async Task<CompiledBirthright> CompileAsync(Guid versionId, BirthrightDocument document, CancellationToken cancellationToken)
    {
        var specs = new Dictionary<Guid, AttributeSpec>();
        foreach (var id in BirthrightDocuments.AttributeIds(document))
        {
            var published = await catalog.FindPublishedByIdAsync(id, cancellationToken).ConfigureAwait(false)
                ?? throw new PolicyChangeRefusedException(PolicyChangeRefusal.UnknownAttribute);
            try
            {
                specs[id] = AttributeSpecMapper.Map(published);
            }
            catch (RuleRejectedException ex)
            {
                throw new PolicyChangeRefusedException(PolicyChangeRefusal.UnknownAttribute, ex);
            }
        }

        return BirthrightDocuments.Compile(versionId, document, specs);
    }
}

/// <summary>
/// The catalog and SoD checks a birthright policy must pass when saved, proposed and approved (DL-112): every grant names an
/// entitlement's current active version, which is neither privileged nor High or Critical risk (IAM-FR-001E, FR-BR-103); no two
/// grants conflict under an active SoD rule; and a workgroup owner exists.
/// </summary>
public sealed class BirthrightChecks(IEntitlementDirectory entitlements, IWorkgroupDirectory workgroups, PolicyDbContext db)
{
    public async Task RequireValidAsync(BirthrightDocument document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.OwnerKind == BirthrightOwnerKind.Workgroup && !await workgroups.ExistsAsync(document.OwnerId, cancellationToken).ConfigureAwait(false))
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.UnknownOwner);
        }

        foreach (var grant in document.Grants)
        {
            var current = await entitlements.FindRequestableAsync(grant.EntitlementId, cancellationToken).ConfigureAwait(false)
                ?? throw new PolicyChangeRefusedException(PolicyChangeRefusal.EntitlementUnavailable);
            if (current.VersionNumber != grant.EntitlementVersion || !string.Equals(current.ContentHash, grant.EntitlementContentHash, StringComparison.Ordinal))
            {
                throw new PolicyChangeRefusedException(PolicyChangeRefusal.EntitlementChanged);
            }

            if (current.Privileged)
            {
                throw new PolicyChangeRefusedException(PolicyChangeRefusal.EntitlementPrivileged);
            }

            // Only Low and Medium are allowed: an unknown risk name is treated as high, never as low (IAM-FR-019).
            if (current.Risk is not ("Low" or "Medium"))
            {
                throw new PolicyChangeRefusedException(PolicyChangeRefusal.EntitlementHighRisk);
            }
        }

        if ((await ConflictsAsync(document.Grants.Select(g => g.EntitlementId).ToList(), cancellationToken).ConfigureAwait(false)).Count > 0)
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.GrantsConflict);
        }
    }

    /// <summary>Active SoD rules both of whose entitlements are in <paramref name="entitlementIds"/>.</summary>
    public async Task<IReadOnlyList<SodRule>> ConflictsAsync(IReadOnlyCollection<Guid> entitlementIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entitlementIds);
        if (entitlementIds.Count < 2)
        {
            return [];
        }

        var ids = entitlementIds.Distinct().ToList();
        return await db.SodRules.AsNoTracking()
            .Where(r => r.State == SodRuleState.Active && ids.Contains(r.FirstEntitlementId) && ids.Contains(r.SecondEntitlementId))
            .OrderBy(r => r.Key)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
