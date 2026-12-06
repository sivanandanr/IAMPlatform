using IAM.Modules.Identity.Contracts;
using IAM.Modules.Workflow.Infrastructure.Approvals;

namespace IAM.Persistence.Tests;

/// <summary>
/// The DL-122 same-person rule for tests that don't exercise person links: nobody is linked to anyone, so only the engine's own exclusions
/// by sign-in id apply. Tests of the rule itself use Identity's real <c>PersonLinks</c>.
/// </summary>
internal static class TestPeople
{
    public static SamePersonRule NoLinks { get; } = new(new Unlinked());

    /// <summary>A rule over these links, each a sign-in id and the HR person it was linked to (in force or ended alike).</summary>
    public static SamePersonRule Linked(params (string SignIn, Guid Person)[] links) => new(new Unlinked(links));

    private sealed class Unlinked(params (string SignIn, Guid Person)[] links) : IPersonLinks
    {
        public Task<Guid?> FindPersonAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<string?> FindSignInAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

        public Task<IReadOnlyList<PersonLinkWindow>> LinkHistoryAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<PersonLinkWindow>>([]);

        public Task<Guid?> FindLinkIdAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<bool> HasEndedAsync(Guid linkId, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<DateTimeOffset?> LastEndedAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<DateTimeOffset?>(null);

        public Task<IReadOnlyList<EndedPersonLink>> EndedLinksAsync(string signInId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<EndedPersonLink>>([]);

        public Task<IReadOnlyList<string>> EndedSignInIdsAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<Guid?> LinkPersonAsync(Guid linkId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<Guid?> FindLinkOfPersonAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<IReadOnlyList<Guid>> PeopleOfSignInAsync(string signInId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>([.. links.Where(l => l.SignIn == signInId).Select(l => l.Person).Distinct()]);

        public Task<IReadOnlyList<string>> SignInIdsOfPersonAsync(Guid personId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>([.. links.Where(l => l.Person == personId).Select(l => l.SignIn).Distinct()]);
    }
}
