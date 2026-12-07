using IAM.BuildingBlocks.Abstractions.People;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Workflow.Domain.Approvals;

namespace IAM.Modules.Workflow.Infrastructure.Approvals;

/// <summary>
/// No self-approval across sign-in ids (DL-122, CLAUDE.md rule 3). The engine excludes the requester, the person getting access and the
/// policy maker by sign-in id, and counts approvers by sign-in id. This also treats every sign-in id that was ever linked, by an approved
/// link in force or ended, anonymised or not, to the same HR person as that person: they are excluded as the people the request is
/// about, and one HR person acts on one approval under one sign-in id only (DL-122 h), so they can't fill a quorum, sign an independent
/// level as well as another, or escalate under one id and decide under another. It is read through Identity's contract only, with the
/// Identity login.
/// <para>
/// It fails closed: more links than <see cref="IPersonLinks.EndedLinksLimit"/> on a sign-in id or a person is too many to judge
/// (<see cref="ApprovalRefusal.LinksUnjudgeable"/>). A link row forged by someone holding the Identity login can only exclude more people
/// (availability, never a grant); a link row deleted with that login stops excluding (R-046).
/// </para>
/// </summary>
public sealed class SamePersonRule(IPersonLinks links)
{
    /// <summary>Everyone who acted on the instance as a person: deciders and those they decided for, completers and escalators.</summary>
    public static IReadOnlySet<PersonId> ActorsOf(ApprovalInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        HashSet<PersonId> actors = [];
        actors.UnionWith(instance.History.Where(e => e.Actor is not null).Select(e => e.Actor!.Value));
        actors.UnionWith(instance.Decisions.SelectMany(d => new[] { d.Actor, d.Principal }));
        actors.UnionWith(instance.Escalations.SelectMany(e => e.SecondActor is { } second ? new[] { e.Actor, second } : [e.Actor]));
        actors.RemoveWhere(p => !p.IsValid);
        return actors;
    }

    /// <summary>The HR people the binding's requester, person getting access and policy maker are, by every link of their sign-in ids.</summary>
    public async Task<IReadOnlySet<Guid>> BoundPeopleAsync(ApprovalBinding binding, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(binding);
        HashSet<Guid> people = [];
        foreach (var person in new[] { binding.Requester, binding.Beneficiary, binding.PolicyMaker })
        {
            people.UnionWith(await PeopleOfAsync(person, cancellationToken).ConfigureAwait(false));
        }

        return people;
    }

    /// <summary>Whether the sign-in id is one of these HR people under any link.</summary>
    public async Task<bool> IsOneOfAsync(PersonId person, IReadOnlySet<Guid> people, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(people);
        return person.IsValid && people.Count > 0 && (await PeopleOfAsync(person, cancellationToken).ConfigureAwait(false)).Any(people.Contains);
    }

    /// <summary>Whether two of these different sign-in ids are one HR person (DL-122 h).</summary>
    public async Task<bool> AnyTwoAreOnePersonAsync(IEnumerable<PersonId> signIns, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(signIns);
        HashSet<Guid> seen = [];
        foreach (var signIn in signIns.Where(p => p.IsValid).Distinct())
        {
            foreach (var person in await PeopleOfAsync(signIn, cancellationToken).ConfigureAwait(false))
            {
                if (!seen.Add(person))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The engine's own exclusions plus every sign-in id of the bound HR people: what approver resolution leaves off a level's list, so a
    /// level never waits on someone who can't decide. Throws <see cref="ApprovalRefusal.LinksUnjudgeable"/> when there are too many.
    /// </summary>
    public async Task<IReadOnlySet<PersonId>> ExcludedAsync(ApprovalBinding binding, IReadOnlySet<Guid> people, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(people);
        HashSet<PersonId> excluded = [binding.Requester, binding.Beneficiary, binding.PolicyMaker];
        foreach (var person in people)
        {
            var signIns = await links.SignInIdsOfPersonAsync(person, cancellationToken).ConfigureAwait(false);
            if (signIns.Count > IPersonLinks.EndedLinksLimit)
            {
                throw new ApprovalRefusedException(ApprovalRefusal.LinksUnjudgeable);
            }

            foreach (var signIn in signIns)
            {
                if (PersonId.TryCreate(signIn, out var id))
                {
                    excluded.Add(id);
                }
            }
        }

        return excluded;
    }

    private async Task<IReadOnlyList<Guid>> PeopleOfAsync(PersonId person, CancellationToken cancellationToken)
    {
        if (!person.IsValid)
        {
            return [];
        }

        var people = await links.PeopleOfSignInAsync(person.Value, cancellationToken).ConfigureAwait(false);
        return people.Count > IPersonLinks.EndedLinksLimit ? throw new ApprovalRefusedException(ApprovalRefusal.LinksUnjudgeable) : people;
    }
}
