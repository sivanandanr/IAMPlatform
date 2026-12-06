using IAM.BuildingBlocks.Abstractions.People;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Workflow.Domain.Approvals;

namespace IAM.Modules.Workflow.Infrastructure.Approvals;

/// <summary>
/// No self-approval across sign-in ids (DL-122, CLAUDE.md rule 3). The engine excludes the requester, the person getting access and the
/// policy maker by sign-in id; this also excludes every other sign-in id that was ever linked, by an approved link in force or ended,
/// anonymised or not, to the same HR person as one of them. It is read through Identity's contract only, with the Identity login.
/// <para>
/// It fails closed: more links than <see cref="IPersonLinks.EndedLinksLimit"/> on a sign-in id or a person is too many to judge, and is
/// refused. A link row forged by someone holding the Identity login can only exclude more people (availability, never a grant); a link
/// row deleted with that login stops excluding (R-046).
/// </para>
/// </summary>
public sealed class SamePersonRule(IPersonLinks links)
{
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

    /// <summary>Whether the sign-in id is one of these HR people under any link; too many links to judge counts as yes.</summary>
    public async Task<bool> IsOneOfAsync(PersonId person, IReadOnlySet<Guid> people, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(people);
        if (!person.IsValid || people.Count == 0)
        {
            return false;
        }

        try
        {
            return (await PeopleOfAsync(person, cancellationToken).ConfigureAwait(false)).Any(people.Contains);
        }
        catch (ApprovalRefusedException)
        {
            return true;
        }
    }

    /// <summary>
    /// The engine's own exclusions plus every sign-in id of the bound HR people: what approver resolution leaves off a level's list, so a
    /// level never waits on someone who can't decide. Throws <see cref="ApprovalRefusal.SamePerson"/> when there are too many to judge.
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
                throw new ApprovalRefusedException(ApprovalRefusal.SamePerson);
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
        return people.Count > IPersonLinks.EndedLinksLimit ? throw new ApprovalRefusedException(ApprovalRefusal.SamePerson) : people;
    }
}
