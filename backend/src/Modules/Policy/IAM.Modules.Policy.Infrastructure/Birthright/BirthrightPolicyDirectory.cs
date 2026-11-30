using IAM.Modules.Policy.Contracts;
using IAM.Modules.Policy.Domain.Birthright;
using IAM.Modules.Policy.Domain.Changes;
using IAM.Modules.Policy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IAM.Modules.Policy.Infrastructure.Birthright;

/// <summary>
/// The published birthright policies for other modules (DL-112). Fails closed: a stored version that no longer reads, or
/// whose condition no longer compiles to the hash it was approved with, is returned with a hold and nothing may be granted
/// under it.
/// </summary>
public sealed class BirthrightPolicyDirectory(PolicyDbContext db, BirthrightCompiler compiler) : IBirthrightPolicies
{
    public async Task<IReadOnlyList<EffectiveBirthrightPolicy>> ListEffectiveAsync(string lifecycleEvent, DateTimeOffset asOfUtc, CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<BirthrightLifecycleEvent>(lifecycleEvent, ignoreCase: false, out var wanted) || !Enum.IsDefined(wanted) || !string.Equals(wanted.ToString(), lifecycleEvent, StringComparison.Ordinal))
        {
            return [];
        }

        var active = await db.BirthrightVersions.AsNoTracking()
            .Where(v => v.State == BirthrightVersionState.Active)
            .Join(db.BirthrightPolicies.AsNoTracking(), v => v.PolicyId, p => p.Id, (v, p) => new { p.Key, Version = v })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var result = new List<EffectiveBirthrightPolicy>();
        foreach (var item in active.OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            var version = item.Version;
            BirthrightDocument document;
            try
            {
                document = version.ToDocument();
            }
            catch (PolicyChangeRefusedException)
            {
                result.Add(new(version.PolicyId, item.Key, version.Id, version.VersionNumber, version.ContentHash, version.CompiledHash, lifecycleEvent, null, null, [], EffectiveBirthrightPolicy.HoldDamaged));
                continue;
            }

            if (document.LifecycleEvent != wanted
                || (document.EffectiveFromUtc is { } from && asOfUtc < from)
                || (document.EffectiveToUtc is { } to && asOfUtc >= to))
            {
                continue;
            }

            string? hold = null;
            try
            {
                var compiled = await compiler.CompileAsync(BirthrightCompiler.HashVersion, document, cancellationToken).ConfigureAwait(false);
                if (!string.Equals(compiled.Policy.ContentHash, version.CompiledHash, StringComparison.Ordinal))
                {
                    hold = EffectiveBirthrightPolicy.HoldAttributesChanged;
                }
            }
            catch (Exception ex) when (ex is PolicyChangeRefusedException or PolicyDocumentRejectedException)
            {
                hold = EffectiveBirthrightPolicy.HoldAttributesChanged;
            }

            result.Add(new EffectiveBirthrightPolicy(
                version.PolicyId, item.Key, version.Id, version.VersionNumber, version.ContentHash, version.CompiledHash, document.LifecycleEvent.ToString(),
                document.EffectiveFromUtc, document.EffectiveToUtc,
                hold is null ? [.. document.Grants.Select(g => new BirthrightPolicyGrant(g.EntitlementId, g.EntitlementVersion, g.EntitlementContentHash))] : [],
                hold));
        }

        return result;
    }
}
