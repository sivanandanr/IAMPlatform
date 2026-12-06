using System.Net;
using System.Net.Http.Headers;
using System.Text;
using IAM.BuildingBlocks.Security;
using IAM.Modules.Identity.Application.People;
using IAM.Modules.Identity.Domain.People;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;

namespace IAM.Api.Tests;

/// <summary>
/// DL-120 c and d over HTTP: proposing a link needs an evidence note, shape-checked before the service runs; the evidence endpoint needs
/// the approve permission and answers 404 for an unknown request; the same-person refusal comes back as 403.
/// </summary>
public sealed class PersonLinkApiTests
{
    private const string People = "/api/identity/people";
    private const string Requests = "/api/identity/person-link-requests";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> BadProposals() => new()
    {
        """{"signInId":"jdoe","reason":"New joiner"}""",
        """{"signInId":"jdoe","reason":"New joiner","evidenceNote":""}""",
        """{"signInId":"jdoe","reason":"New joiner","evidenceNote":"  padded"}""",
        $$"""{"signInId":"jdoe","reason":"New joiner","evidenceNote":"{{new string('n', PersonLinkEvidence.MaxLength + 1)}}"}""",
        """{"signInId":"jdoe","reason":"New joiner","evidenceNote":"bell\u0007"}""",
        """{"signInId":"jdoe","reason":"New joiner","evidenceNote":"ok","checker":"x"}""",
    };

    [Theory]
    [MemberData(nameof(BadProposals))]
    public async Task AProposalWithoutGoodEvidenceIsRefusedBeforeTheServiceRuns(string json)
    {
        var links = new FakeLinks();
        using var host = Host(allow: true, links);
        using var response = await SendAsync(host, HttpMethod.Post, $"{People}/{Guid.CreateVersion7()}/link-requests", json);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        links.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task AProposalWithEvidenceReachesTheService()
    {
        var links = new FakeLinks();
        using var host = Host(allow: true, links);
        using var response = await SendAsync(host, HttpMethod.Post, $"{People}/{Guid.CreateVersion7()}/link-requests",
            """{"signInId":"jdoe","reason":"New joiner","evidenceNote":"Checked the start date with the manager"}""");
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        links.Calls.ShouldBe(["propose:Checked the start date with the manager"]);
    }

    [Fact]
    public async Task TheEvidenceNeedsTheApprovePermissionAndAnUnknownRequestIs404()
    {
        var links = new FakeLinks();
        using (var denied = Host(allow: false, links))
        using (var response = await SendAsync(denied, HttpMethod.Post, $"{Requests}/{Guid.CreateVersion7()}/evidence", null))
        {
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        links.Calls.ShouldBeEmpty();
        using var host = Host(allow: true, links);
        using (var missing = await SendAsync(host, HttpMethod.Post, $"{Requests}/{Guid.CreateVersion7()}/evidence", null))
        {
            missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        using var client = host.CreateClient();
        using var anonymous = await client.PostAsync(new Uri($"{Requests}/{Guid.CreateVersion7()}/evidence", UriKind.Relative), null, Ct);
        anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        links.Calls.ShouldBe(["evidence"]);
    }

    [Theory]
    [InlineData(PersonLinkRefusal.SamePerson, HttpStatusCode.Forbidden)]
    [InlineData(PersonLinkRefusal.MakerCannotDecide, HttpStatusCode.Forbidden)]
    [InlineData(PersonLinkRefusal.NotProposed, HttpStatusCode.Conflict)]
    [InlineData(PersonLinkRefusal.InvalidEvidence, HttpStatusCode.UnprocessableEntity)]
    public async Task TheServicesRefusalsComeBackWithTheirStatus(PersonLinkRefusal refusal, HttpStatusCode status)
    {
        var links = new FakeLinks { Refusal = refusal };
        using var host = Host(allow: true, links);
        using var response = await SendAsync(host, HttpMethod.Post, $"{Requests}/{Guid.CreateVersion7()}/evidence", null);
        response.StatusCode.ShouldBe(status);
        (await response.Content.ReadAsStringAsync(Ct)).ShouldContain(refusal.ToString());
    }

    private static ApiTestHost Host(bool allow, FakeLinks links) => new(configureServices: services =>
    {
        services.RemoveAll<IPermissionEvaluator>();
        services.AddSingleton<IPermissionEvaluator>(new Evaluator(allow));
        services.RemoveAll<IPersonLinkAdministration>();
        services.AddSingleton<IPersonLinkAdministration>(links);
    });

    private static async Task<HttpResponseMessage> SendAsync(ApiTestHost host, HttpMethod method, string path, string? json)
    {
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.CreateValidToken("link-checker"));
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
    private sealed class FakeLinks : IPersonLinkAdministration
    {
        private readonly List<string> _calls = [];

        public PersonLinkRefusal? Refusal { get; init; }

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

        public Task<PersonLinkView> ProposeAsync(Guid personId, string signInId, string reason, string evidenceNote, CancellationToken cancellationToken) =>
            Reached($"propose:{evidenceNote}", View(personId, signInId));

        public Task<PersonLinkView?> FindAsync(Guid requestId, CancellationToken cancellationToken) => Reached("find", (PersonLinkView?)null);

        public Task<PersonLinkEvidenceView?> EvidenceAsync(Guid requestId, CancellationToken cancellationToken) => Reached("evidence", (PersonLinkEvidenceView?)null);

        public Task<PersonLinkView> ApproveAsync(Guid requestId, string? reason, CancellationToken cancellationToken) => Reached("approve", View(Guid.Empty, "jdoe"));

        public Task<PersonLinkView> RejectAsync(Guid requestId, string reason, CancellationToken cancellationToken) => Reached("reject", View(Guid.Empty, "jdoe"));

        public Task<PersonLinkView> WithdrawAsync(Guid requestId, string? reason, CancellationToken cancellationToken) => Reached("withdraw", View(Guid.Empty, "jdoe"));

        public Task<PersonLinkEndView> ProposeEndAsync(Guid linkId, string reason, CancellationToken cancellationToken) => Reached("end-propose", EndView());

        public Task<PersonLinkEndView?> FindEndAsync(Guid endRequestId, CancellationToken cancellationToken) => Reached("end-find", (PersonLinkEndView?)null);

        public Task<PersonLinkEndView> ApproveEndAsync(Guid endRequestId, string? reason, CancellationToken cancellationToken) => Reached("end-approve", EndView());

        public Task<PersonLinkEndView> RejectEndAsync(Guid endRequestId, string reason, CancellationToken cancellationToken) => Reached("end-reject", EndView());

        public Task<PersonLinkEndView> WithdrawEndAsync(Guid endRequestId, string? reason, CancellationToken cancellationToken) => Reached("end-withdraw", EndView());

        private static PersonLinkView View(Guid personId, string signInId) =>
            new(Guid.CreateVersion7(), personId, signInId, "maker", "r", DateTimeOffset.UtcNow, "Proposed", null, null, null, HasEvidence: true);

        private static PersonLinkEndView EndView() =>
            new(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), "jdoe", "maker", "r", DateTimeOffset.UtcNow, "Proposed", null, null, null);

        private Task<T> Reached<T>(string call, T result)
        {
            lock (_calls)
            {
                _calls.Add(call);
            }

            return Refusal is { } refusal ? Task.FromException<T>(new PersonLinkRefusedException(refusal)) : Task.FromResult(result);
        }
    }
}
