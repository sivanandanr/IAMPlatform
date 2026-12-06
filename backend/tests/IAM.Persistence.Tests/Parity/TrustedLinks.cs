using IAM.Modules.Identity.Contracts;

namespace IAM.Persistence.Tests.Parity;

/// <summary>Trusts every link (DL-120): for tests whose links are fakes with no rows or audit records behind them.</summary>
internal sealed class TrustedLinks : IPersonLinkIntegrity
{
    public static TrustedLinks Instance { get; } = new();

    public Task<string?> ProblemAsync(Guid linkId, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
}
