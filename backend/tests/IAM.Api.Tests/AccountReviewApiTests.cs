using System.Net;
using System.Net.Http.Headers;
using System.Text;
using IAM.BuildingBlocks.Security;
using IAM.Modules.Account.Application.Accounts;
using IAM.Modules.Account.Domain.Accounts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;

namespace IAM.Api.Tests;

/// <summary>
/// DL-119 h: the account review endpoints over HTTP. Bodies are shape-checked before the service runs (BACKEND_INPUT_VALIDATION), a
/// missing permission stops the call before the service, and the service's refusals come back as 403 or 409.
/// </summary>
public sealed class AccountReviewApiTests
{
    private const string Accounts = "/api/account/accounts";
    private const string Reviews = "/api/account/account-reviews";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string, string> BadBodies() => new()
    {
        { $"{Accounts}/{Guid.CreateVersion7()}/reviews", "{}" },
        { $"{Accounts}/{Guid.CreateVersion7()}/reviews", $$"""{"linkId":"{{Guid.Empty}}","reason":"r"}""" },
        { $"{Accounts}/{Guid.CreateVersion7()}/reviews", $$"""{"linkId":"{{Guid.CreateVersion7()}}"}""" },
        { $"{Accounts}/{Guid.CreateVersion7()}/reviews", $$"""{"linkId":"{{Guid.CreateVersion7()}}","reason":""}""" },
        { $"{Accounts}/{Guid.CreateVersion7()}/reviews", $$"""{"linkId":"{{Guid.CreateVersion7()}}","reason":"{{new string('r', 1001)}}"}""" },
        { $"{Accounts}/{Guid.CreateVersion7()}/reviews", $$"""{"linkId":"{{Guid.CreateVersion7()}}","reason":"r","owner":"someone"}""" },
        { $"{Accounts}/{Guid.CreateVersion7()}/reviews", $$"""{"linkId":"not-a-guid","reason":"r"}""" },
        { $"{Reviews}/{Guid.CreateVersion7()}/reject", "{}" },
        { $"{Reviews}/{Guid.CreateVersion7()}/reject", """{"reason":"  "}""" },
        { $"{Reviews}/{Guid.CreateVersion7()}/approve", $$"""{"reason":"{{new string('r', 1001)}}"}""" },
        { $"{Reviews}/{Guid.CreateVersion7()}/withdraw", """{"reason":"r","checker":"x"}""" },
    };

    [Theory]
    [MemberData(nameof(BadBodies))]
    public async Task ABadBodyIsRefusedBeforeTheServiceRuns(string path, string json)
    {
        var reviews = new FakeReviews();
        using var host = Host(allow: true, reviews);
        using var response = await PostAsync(host, path, json);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        reviews.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task WithoutThePermissionNothingReachesTheService()
    {
        var reviews = new FakeReviews();
        using var host = Host(allow: false, reviews);
        using (var propose = await PostAsync(host, $"{Accounts}/{Guid.CreateVersion7()}/reviews", $$"""{"linkId":"{{Guid.CreateVersion7()}}","reason":"r"}"""))
        {
            propose.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        using (var approve = await PostAsync(host, $"{Reviews}/{Guid.CreateVersion7()}/approve", "{}"))
        {
            approve.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        using (var needs = await SendAsync(host, HttpMethod.Get, $"{Accounts}/{Guid.CreateVersion7()}/review-needs", null))
        {
            needs.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        using (var reject = await PostAsync(host, $"{Reviews}/{Guid.CreateVersion7()}/reject", """{"reason":"No"}"""))
        {
            reject.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        using (var withdraw = await PostAsync(host, $"{Reviews}/{Guid.CreateVersion7()}/withdraw", "{}"))
        {
            withdraw.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        using (var read = await SendAsync(host, HttpMethod.Get, $"{Reviews}/{Guid.CreateVersion7()}", null))
        {
            read.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        reviews.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task WithoutATokenEachEndpointIs401()
    {
        var reviews = new FakeReviews();
        using var host = Host(allow: true, reviews);
        using var client = host.CreateClient();
        foreach (var (method, path) in new[]
        {
            (HttpMethod.Get, $"{Accounts}/{Guid.CreateVersion7()}/review-needs"),
            (HttpMethod.Post, $"{Accounts}/{Guid.CreateVersion7()}/reviews"),
            (HttpMethod.Get, $"{Reviews}/{Guid.CreateVersion7()}"),
            (HttpMethod.Post, $"{Reviews}/{Guid.CreateVersion7()}/approve"),
            (HttpMethod.Post, $"{Reviews}/{Guid.CreateVersion7()}/reject"),
            (HttpMethod.Post, $"{Reviews}/{Guid.CreateVersion7()}/withdraw"),
        })
        {
            using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
            if (method == HttpMethod.Post)
            {
                request.Content = new StringContent("""{"reason":"r"}""", Encoding.UTF8, "application/json");
            }

            using var response = await client.SendAsync(request, Ct);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, path);
        }

        reviews.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task ProposingForAnUnknownAccountIs404()
    {
        var reviews = new FakeReviews { Missing = true };
        using var host = Host(allow: true, reviews);
        using var response = await PostAsync(host, $"{Accounts}/{Guid.CreateVersion7()}/reviews", $$"""{"linkId":"{{Guid.CreateVersion7()}}","reason":"r"}""");
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    public static TheoryData<AccountRefusal, HttpStatusCode> Refusals() => new()
    {
        { AccountRefusal.OwnerCannotDecide, HttpStatusCode.Forbidden },
        { AccountRefusal.MakerCannotDecide, HttpStatusCode.Forbidden },
        { AccountRefusal.MakerNoLongerAllowed, HttpStatusCode.Forbidden },
        { AccountRefusal.NotAllowed, HttpStatusCode.Forbidden },
        { AccountRefusal.ReviewNotNeeded, HttpStatusCode.Conflict },
        { AccountRefusal.AlreadyPending, HttpStatusCode.Conflict },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task TheServicesRefusalsComeBackAs403Or409(AccountRefusal refusal, HttpStatusCode status)
    {
        var reviews = new FakeReviews { Refusal = refusal };
        using var host = Host(allow: true, reviews);
        using var response = await PostAsync(host, $"{Reviews}/{Guid.CreateVersion7()}/approve", """{"reason":"ok"}""");
        response.StatusCode.ShouldBe(status);
        reviews.Calls.ShouldBe(["approve"]);
    }

    [Fact]
    public async Task AValidProposalIsCreatedAndAnUnknownReviewIs404()
    {
        var reviews = new FakeReviews();
        using var host = Host(allow: true, reviews);
        using (var created = await PostAsync(host, $"{Accounts}/{Guid.CreateVersion7()}/reviews", $$"""{"linkId":"{{Guid.CreateVersion7()}}","reason":"Checked with the owner"}"""))
        {
            created.StatusCode.ShouldBe(HttpStatusCode.Created);
        }

        using (var missing = await SendAsync(host, HttpMethod.Get, $"{Reviews}/{Guid.CreateVersion7()}", null))
        {
            missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        reviews.Calls.ShouldBe(["propose", "find"]);
    }

    private static ApiTestHost Host(bool allow, FakeReviews reviews) => new(configureServices: services =>
    {
        services.RemoveAll<IPermissionEvaluator>();
        services.AddSingleton<IPermissionEvaluator>(new Evaluator(allow));
        services.RemoveAll<IAccountReviews>();
        services.AddSingleton<IAccountReviews>(reviews);
    });

    private static Task<HttpResponseMessage> PostAsync(ApiTestHost host, string path, string json) => SendAsync(host, HttpMethod.Post, path, json);

    private static async Task<HttpResponseMessage> SendAsync(ApiTestHost host, HttpMethod method, string path, string? json)
    {
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.CreateValidToken("acct-admin"));
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return await client.SendAsync(request, Ct);
    }

    private sealed class Evaluator(bool allow) : IPermissionEvaluator
    {
        public Task<bool> CanAsync(string subject, string action, CancellationToken cancellationToken) => Task.FromResult(allow);
    }

    /// <summary>Records which calls reached the service; refuses each with <see cref="Refusal"/> when set.</summary>
    private sealed class FakeReviews : IAccountReviews
    {
        private readonly List<string> _calls = [];

        public AccountRefusal? Refusal { get; init; }

        /// <summary>Answers as the real service does for an account that doesn't exist.</summary>
        public bool Missing { get; init; }

        public IReadOnlyList<string> Calls
        {
            get
            {
                lock (_calls)
                {
                    return [.. _calls];
                }
            }
        }

        public Task<IReadOnlyList<Guid>> NeedsAsync(Guid accountId, CancellationToken cancellationToken) => Reached("needs", (IReadOnlyList<Guid>)[]);

        public Task<AccountReviewView> ProposeAsync(Guid accountId, Guid linkId, string reason, CancellationToken cancellationToken) => Reached("propose", View(accountId, linkId));

        public Task<AccountReviewView?> FindAsync(Guid reviewId, CancellationToken cancellationToken) => Reached("find", (AccountReviewView?)null);

        public Task<AccountReviewView> ApproveAsync(Guid reviewId, string? reason, CancellationToken cancellationToken) => Reached("approve", View(Guid.Empty, Guid.Empty));

        public Task<AccountReviewView> RejectAsync(Guid reviewId, string reason, CancellationToken cancellationToken) => Reached("reject", View(Guid.Empty, Guid.Empty));

        public Task<AccountReviewView> WithdrawAsync(Guid reviewId, string? reason, CancellationToken cancellationToken) => Reached("withdraw", View(Guid.Empty, Guid.Empty));

        private static AccountReviewView View(Guid accountId, Guid linkId) =>
            new(Guid.CreateVersion7(), accountId, linkId, "owner", "acct-admin", "r", DateTimeOffset.UtcNow, "Proposed", null, null, null);

        private Task<T> Reached<T>(string call, T result)
        {
            lock (_calls)
            {
                _calls.Add(call);
            }

            if (Missing)
            {
                return Task.FromException<T>(new AccountNotFoundException());
            }

            return Refusal is { } refusal ? Task.FromException<T>(new AccountRefusedException(refusal)) : Task.FromResult(result);
        }
    }
}
