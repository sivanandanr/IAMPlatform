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

/// <summary>Proposing a link: the sign-in id and a reason; nothing else is taken.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProposePersonLinkBody(string? SignInId, string? Reason);

public sealed class ProposePersonLinkBodyValidator : AbstractValidator<ProposePersonLinkBody>
{
    public ProposePersonLinkBodyValidator()
    {
        RuleFor(b => b.SignInId).NotEmpty().Must(SignInIds.IsSignInId).WithMessage("must be one person's sign-in id");
        RuleFor(b => b.Reason).NotEmpty().MaximumLength(AttributeApiLimits.ReasonLength);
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
    }

    private static readonly Func<EndpointFilterFactoryContext, EndpointFilterDelegate, EndpointFilterDelegate> ReasonRequired = (factory, next) =>
    {
        var filter = new AttributeValidationFilter<PublishReasonBody>(new PublishReasonBodyValidator(), reasonRequired: true);
        return context => filter.InvokeAsync(context, next);
    };

    private static async Task<Created<PersonLinkView>> ProposeAsync(Guid id, ProposePersonLinkBody body, IPersonLinkAdministration links, CancellationToken cancellationToken)
    {
        var request = await links.ProposeAsync(id, body.SignInId!, body.Reason!, cancellationToken).ConfigureAwait(false);
        return TypedResults.Created($"{RequestsPrefix}/{request.Id}", request);
    }

    private static async Task<Results<Ok<PersonLinkView>, NotFound>> GetAsync(Guid id, IPersonLinkAdministration links, CancellationToken cancellationToken) =>
        await links.FindAsync(id, cancellationToken).ConfigureAwait(false) is { } view ? TypedResults.Ok(view) : TypedResults.NotFound();

    private static async Task<Ok<PersonLinkView>> ApproveAsync(Guid id, PublishReasonBody body, IPersonLinkAdministration links, CancellationToken cancellationToken) =>
        TypedResults.Ok(await links.ApproveAsync(id, body.Reason, cancellationToken).ConfigureAwait(false));

    private static async Task<Ok<PersonLinkView>> RejectAsync(Guid id, PublishReasonBody body, IPersonLinkAdministration links, CancellationToken cancellationToken) =>
        TypedResults.Ok(await links.RejectAsync(id, body.Reason!, cancellationToken).ConfigureAwait(false));

    private static async Task<Ok<PersonLinkView>> WithdrawAsync(Guid id, PublishReasonBody body, IPersonLinkAdministration links, CancellationToken cancellationToken) =>
        TypedResults.Ok(await links.WithdrawAsync(id, body.Reason, cancellationToken).ConfigureAwait(false));
}
