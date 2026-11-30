using System.Text.Json.Serialization;
using FluentValidation;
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

/// <summary>Approving an anonymisation: the approver must say that no legal hold applies (spec v3.2, DL-023 still open).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApproveAnonymisationBody(bool? LegalHoldCleared, string? Reason);

public sealed class ApproveAnonymisationBodyValidator : AbstractValidator<ApproveAnonymisationBody>
{
    public ApproveAnonymisationBodyValidator()
    {
        RuleFor(b => b.LegalHoldCleared).NotNull();
        RuleFor(b => b.Reason).MaximumLength(AttributeApiLimits.ReasonLength);
    }
}

/// <summary>Anonymisation failures as ProblemDetails: a refusal code at most; never a person, value or reason.</summary>
internal sealed class PersonAnonymisationExceptionHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (PersonAnonymisationApi.Status(exception, out var code) is not { } status)
        {
            return false;
        }

        httpContext.Response.StatusCode = status;
        var details = new ProblemDetails { Status = status, Title = status == StatusCodes.Status404NotFound ? "Not found." : "The anonymisation step was refused." };
        if (code is not null)
        {
            details.Extensions["code"] = code;
        }

        await problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = httpContext, ProblemDetails = details, Exception = null }).ConfigureAwait(false);
        return true;
    }
}

/// <summary>Anonymising a person (DL-113): proposed by one person, approved by another.</summary>
internal static class PersonAnonymisationEndpoints
{
    public const string RequestsPrefix = IdentityModule.RoutePrefix + "/person-anonymisation-requests";

    public static void Map(IEndpointRouteBuilder endpoints, RouteGroupBuilder group)
    {
        var people = group.MapGroup("/people")
            .RequireBodyLimit(AttributeApiLimits.MaxBodyBytes)
            .RequireRateLimiting(IamRateLimits.AdministrationWrites);
        people.MapPost("/{id:guid}/anonymisation-requests", ProposeAsync)
            .AddEndpointFilterFactory(ReasonRequired)
            .RequirePermission(AccessActions.PeopleAnonymise)
            .WithName("Identity.ProposeAnonymisation");

        var requests = endpoints.MapGroup(RequestsPrefix).RequireAuthorization();
        requests.MapGet("/{id:guid}", GetAsync).RequirePermission(AccessActions.PeopleApproveAnonymisation).WithName("Identity.GetAnonymisation");
        var decisions = requests.MapGroup(string.Empty)
            .RequireBodyLimit(AttributeApiLimits.MaxBodyBytes)
            .RequireRateLimiting(IamRateLimits.AdministrationWrites);
        decisions.MapPost("/{id:guid}/approve", ApproveAsync)
            .AddEndpointFilter<AttributeValidationFilter<ApproveAnonymisationBody>>()
            .RequirePermission(AccessActions.PeopleApproveAnonymisation)
            .WithName("Identity.ApproveAnonymisation");
        decisions.MapPost("/{id:guid}/reject", RejectAsync)
            .AddEndpointFilterFactory(ReasonRequired)
            .RequirePermission(AccessActions.PeopleApproveAnonymisation)
            .WithName("Identity.RejectAnonymisation");
        decisions.MapPost("/{id:guid}/withdraw", WithdrawAsync)
            .AddEndpointFilter<AttributeValidationFilter<PublishReasonBody>>()
            .RequirePermission(AccessActions.PeopleAnonymise)
            .WithName("Identity.WithdrawAnonymisation");
    }

    private static readonly Func<EndpointFilterFactoryContext, EndpointFilterDelegate, EndpointFilterDelegate> ReasonRequired = (factory, next) =>
    {
        var filter = new AttributeValidationFilter<PublishReasonBody>(new PublishReasonBodyValidator(), reasonRequired: true);
        return context => filter.InvokeAsync(context, next);
    };

    private static async Task<Created<PersonAnonymisationView>> ProposeAsync(Guid id, PublishReasonBody body, IPersonAnonymisationAdministration anonymisation, CancellationToken cancellationToken)
    {
        var request = await anonymisation.ProposeAsync(id, body.Reason!, cancellationToken).ConfigureAwait(false);
        return TypedResults.Created($"{RequestsPrefix}/{request.Id}", request);
    }

    private static async Task<Results<Ok<PersonAnonymisationView>, NotFound>> GetAsync(Guid id, IPersonAnonymisationAdministration anonymisation, CancellationToken cancellationToken) =>
        await anonymisation.FindAsync(id, cancellationToken).ConfigureAwait(false) is { } view ? TypedResults.Ok(view) : TypedResults.NotFound();

    private static async Task<Ok<PersonAnonymisationView>> ApproveAsync(Guid id, ApproveAnonymisationBody body, IPersonAnonymisationAdministration anonymisation, CancellationToken cancellationToken) =>
        TypedResults.Ok(await anonymisation.ApproveAsync(id, body.LegalHoldCleared!.Value, body.Reason, cancellationToken).ConfigureAwait(false));

    private static async Task<Ok<PersonAnonymisationView>> RejectAsync(Guid id, PublishReasonBody body, IPersonAnonymisationAdministration anonymisation, CancellationToken cancellationToken) =>
        TypedResults.Ok(await anonymisation.RejectAsync(id, body.Reason!, cancellationToken).ConfigureAwait(false));

    private static async Task<Ok<PersonAnonymisationView>> WithdrawAsync(Guid id, PublishReasonBody body, IPersonAnonymisationAdministration anonymisation, CancellationToken cancellationToken) =>
        TypedResults.Ok(await anonymisation.WithdrawAsync(id, body.Reason, cancellationToken).ConfigureAwait(false));
}
