using System.Text.Json.Serialization;
using FluentValidation;
using IAM.BuildingBlocks.Abstractions.People;
using IAM.BuildingBlocks.Abstractions.SecondPerson;
using IAM.BuildingBlocks.Security;
using IAM.Modules.Administration.Contracts;
using IAM.Modules.Identity.Application.People;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace IAM.Modules.Identity.Endpoints;

/// <summary>Proposing a link: the sign-in id, a reason and what the maker checked (DL-120 c); nothing else is taken.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProposePersonLinkBody(string? SignInId, string? Reason, string? EvidenceNote);

public sealed class ProposePersonLinkBodyValidator : AbstractValidator<ProposePersonLinkBody>
{
    public ProposePersonLinkBodyValidator()
    {
        RuleFor(b => b.SignInId).NotEmpty().Must(SignInIds.IsSignInId).WithMessage("must be one person's sign-in id");
        RuleFor(b => b.Reason).NotEmpty().MaximumLength(AttributeApiLimits.ReasonLength);
        RuleFor(b => b.EvidenceNote).Must(PersonLinkEvidenceRules.IsValid)
            .WithMessage($"must say what was checked: plain text, not padded, at most {PersonLinkEvidenceRules.MaxLength} characters");
    }
}

/// <summary>Person link failures as ProblemDetails: a refusal code at most; never a person, value or reason.</summary>
internal sealed class PersonLinkExceptionHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (PersonLinkApi.Status(exception, out var code) is not { } status)
        {
            return false;
        }

        httpContext.Response.StatusCode = status;
        var details = new ProblemDetails { Status = status, Title = status == StatusCodes.Status404NotFound ? "Not found." : "The person link step was refused." };
        if (code is not null)
        {
            details.Extensions["code"] = code;
        }

        await problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = httpContext, ProblemDetails = details, Exception = null }).ConfigureAwait(false);
        return true;
    }
}

/// <summary>Linking a person recorded from HR to a sign-in id (DL-116): proposed by one person, approved by another.</summary>
internal static class PersonLinkEndpoints
{
    public const string RequestsPrefix = IdentityModule.RoutePrefix + "/person-link-requests";

    /// <summary>Requests to end a link (DL-118).</summary>
    public const string EndRequestsPrefix = IdentityModule.RoutePrefix + "/person-link-end-requests";

    public static void Map(IEndpointRouteBuilder endpoints, RouteGroupBuilder group)
    {
        var people = group.MapGroup("/people")
            .RequireBodyLimit(AttributeApiLimits.MaxBodyBytes)
            .RequireRateLimiting(IamRateLimits.AdministrationWrites);
        people.MapPost("/{id:guid}/link-requests", ProposeAsync)
            .AddEndpointFilter<AttributeValidationFilter<ProposePersonLinkBody>>()
            .RequirePermission(AccessActions.PeopleLink)
            .WithName("Identity.ProposePersonLink");

        var requests = endpoints.MapGroup(RequestsPrefix).RequireAuthorization();
        requests.MapGet("/{id:guid}", GetAsync).RequirePermission(AccessActions.PeopleApproveLink).WithName("Identity.GetPersonLink");

        var decisions = requests.MapGroup(string.Empty)
            .RequireBodyLimit(AttributeApiLimits.MaxBodyBytes)
            .RequireRateLimiting(IamRateLimits.AdministrationWrites);

        // DL-120 c and h: the evidence a checker reads before deciding. Each read is audited, so it is a POST, rate limited like a write and
        // under the BFF's anti-forgery check: a cross-site link can't make a checker read it.
        decisions.MapPost("/{id:guid}/evidence", GetEvidenceAsync)
            .RequirePermission(AccessActions.PeopleApproveLink)
            .WithName("Identity.ReadPersonLinkEvidence");
        decisions.MapPost("/{id:guid}/approve", ApproveAsync)
            .AddEndpointFilter<AttributeValidationFilter<PublishReasonBody>>()
            .RequirePermission(AccessActions.PeopleApproveLink)
            .WithName("Identity.ApprovePersonLink");
        decisions.MapPost("/{id:guid}/reject", RejectAsync)
            .AddEndpointFilterFactory(ReasonRequired)
            .RequirePermission(AccessActions.PeopleApproveLink)
            .WithName("Identity.RejectPersonLink");
        decisions.MapPost("/{id:guid}/withdraw", WithdrawAsync)
            .AddEndpointFilter<AttributeValidationFilter<PublishReasonBody>>()
            .RequirePermission(AccessActions.PeopleLink)
            .WithName("Identity.WithdrawPersonLink");

        // DL-118: ending a link made in error, with the same two-person rules and permissions as making one.
        decisions.MapPost("/{id:guid}/end-requests", ProposeEndAsync)
            .AddEndpointFilterFactory(ReasonRequired)
            .RequirePermission(AccessActions.PeopleLink)
            .WithName("Identity.ProposePersonLinkEnd");
        var ends = endpoints.MapGroup(EndRequestsPrefix).RequireAuthorization();
        ends.MapGet("/{id:guid}", GetEndAsync).RequirePermission(AccessActions.PeopleApproveLink).WithName("Identity.GetPersonLinkEnd");
        var endDecisions = ends.MapGroup(string.Empty)
            .RequireBodyLimit(AttributeApiLimits.MaxBodyBytes)
            .RequireRateLimiting(IamRateLimits.AdministrationWrites);
        endDecisions.MapPost("/{id:guid}/approve", ApproveEndAsync)
            .AddEndpointFilter<AttributeValidationFilter<PublishReasonBody>>()
            .RequirePermission(AccessActions.PeopleApproveLink)
            .WithName("Identity.ApprovePersonLinkEnd");
        endDecisions.MapPost("/{id:guid}/reject", RejectEndAsync)
            .AddEndpointFilterFactory(ReasonRequired)
            .RequirePermission(AccessActions.PeopleApproveLink)
            .WithName("Identity.RejectPersonLinkEnd");
        endDecisions.MapPost("/{id:guid}/withdraw", WithdrawEndAsync)
            .AddEndpointFilter<AttributeValidationFilter<PublishReasonBody>>()
            .RequirePermission(AccessActions.PeopleLink)
            .WithName("Identity.WithdrawPersonLinkEnd");
    }

    private static readonly Func<EndpointFilterFactoryContext, EndpointFilterDelegate, EndpointFilterDelegate> ReasonRequired = (factory, next) =>
    {
        var filter = new AttributeValidationFilter<PublishReasonBody>(new PublishReasonBodyValidator(), reasonRequired: true);
        return context => filter.InvokeAsync(context, next);
    };

    private static async Task<Created<PersonLinkView>> ProposeAsync(Guid id, ProposePersonLinkBody body, IPersonLinkAdministration links, CancellationToken cancellationToken)
    {
        var request = await links.ProposeAsync(id, body.SignInId!, body.Reason!, body.EvidenceNote!, cancellationToken).ConfigureAwait(false);
        return TypedResults.Created($"{RequestsPrefix}/{request.Id}", request);
    }

    private static async Task<Results<Ok<PersonLinkView>, NotFound>> GetAsync(Guid id, IPersonLinkAdministration links, CancellationToken cancellationToken) =>
        await links.FindAsync(id, cancellationToken).ConfigureAwait(false) is { } view ? TypedResults.Ok(view) : TypedResults.NotFound();

    private static async Task<Results<Ok<PersonLinkEvidenceView>, NotFound>> GetEvidenceAsync(Guid id, IPersonLinkAdministration links, CancellationToken cancellationToken) =>
        await links.EvidenceAsync(id, cancellationToken).ConfigureAwait(false) is { } view ? TypedResults.Ok(view) : TypedResults.NotFound();

    private static async Task<Ok<PersonLinkView>> ApproveAsync(Guid id, PublishReasonBody body, IPersonLinkAdministration links, CancellationToken cancellationToken) =>
        TypedResults.Ok(await links.ApproveAsync(id, body.Reason, cancellationToken).ConfigureAwait(false));

    private static async Task<Ok<PersonLinkView>> RejectAsync(Guid id, PublishReasonBody body, IPersonLinkAdministration links, CancellationToken cancellationToken) =>
        TypedResults.Ok(await links.RejectAsync(id, body.Reason!, cancellationToken).ConfigureAwait(false));

    private static async Task<Ok<PersonLinkView>> WithdrawAsync(Guid id, PublishReasonBody body, IPersonLinkAdministration links, CancellationToken cancellationToken) =>
        TypedResults.Ok(await links.WithdrawAsync(id, body.Reason, cancellationToken).ConfigureAwait(false));

    private static async Task<Created<PersonLinkEndView>> ProposeEndAsync(Guid id, PublishReasonBody body, IPersonLinkAdministration links, CancellationToken cancellationToken)
    {
        var request = await links.ProposeEndAsync(id, body.Reason!, cancellationToken).ConfigureAwait(false);
        return TypedResults.Created($"{EndRequestsPrefix}/{request.Id}", request);
    }

    private static async Task<Results<Ok<PersonLinkEndView>, NotFound>> GetEndAsync(Guid id, IPersonLinkAdministration links, CancellationToken cancellationToken) =>
        await links.FindEndAsync(id, cancellationToken).ConfigureAwait(false) is { } view ? TypedResults.Ok(view) : TypedResults.NotFound();

    private static async Task<Ok<PersonLinkEndView>> ApproveEndAsync(Guid id, PublishReasonBody body, IPersonLinkAdministration links, CancellationToken cancellationToken) =>
        TypedResults.Ok(await links.ApproveEndAsync(id, body.Reason, cancellationToken).ConfigureAwait(false));

    private static async Task<Ok<PersonLinkEndView>> RejectEndAsync(Guid id, PublishReasonBody body, IPersonLinkAdministration links, CancellationToken cancellationToken) =>
        TypedResults.Ok(await links.RejectEndAsync(id, body.Reason!, cancellationToken).ConfigureAwait(false));

    private static async Task<Ok<PersonLinkEndView>> WithdrawEndAsync(Guid id, PublishReasonBody body, IPersonLinkAdministration links, CancellationToken cancellationToken) =>
        TypedResults.Ok(await links.WithdrawEndAsync(id, body.Reason, cancellationToken).ConfigureAwait(false));
}
