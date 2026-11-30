using System.Text.Json;
using System.Text.Json.Serialization;
using FluentValidation;
using IAM.BuildingBlocks.Security;
using IAM.Modules.Administration.Contracts;
using IAM.Modules.Policy.Application.Changes;
using IAM.Modules.Policy.Application.Matrix;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace IAM.Modules.Policy.Endpoints;

/// <summary>A new birthright policy: its key and first draft (the document is validated strictly by the domain).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateBirthrightBody(string? Key, JsonElement? Document);

/// <summary>A birthright draft with the concurrency version the caller last read.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BirthrightDraftBody(long? ExpectedConcurrencyVersion, JsonElement? Document);

/// <summary>A proposed SoD rule: one person must not hold both entitlements.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProposeSodBody(string? Key, string? Name, Guid? FirstEntitlementId, Guid? SecondEntitlementId, string? Reason);

public static class PolicyChangeApiLimits
{
    /// <summary>The domain's 256 KB document limit, plus room for the wrapper.</summary>
    public const int MaxDraftBodyBytes = (256 * 1024) + 4096;
}

public sealed class CreateBirthrightBodyValidator : AbstractValidator<CreateBirthrightBody>
{
    public CreateBirthrightBodyValidator()
    {
        RuleFor(b => b.Key).NotEmpty().MaximumLength(64).Matches("^[a-z][a-z0-9_]{1,63}$");
        RuleFor(b => b.Document).NotNull().Must(d => d!.Value.ValueKind == JsonValueKind.Object).WithMessage("The document must be a JSON object.");
    }
}

public sealed class BirthrightDraftBodyValidator : AbstractValidator<BirthrightDraftBody>
{
    public BirthrightDraftBodyValidator()
    {
        RuleFor(b => b.ExpectedConcurrencyVersion).NotNull().GreaterThan(0);
        RuleFor(b => b.Document).NotNull().Must(d => d!.Value.ValueKind == JsonValueKind.Object).WithMessage("The document must be a JSON object.");
    }
}

public sealed class ProposeSodBodyValidator : AbstractValidator<ProposeSodBody>
{
    public ProposeSodBodyValidator()
    {
        RuleFor(b => b.Key).NotEmpty().MaximumLength(64).Matches("^[a-z][a-z0-9_]{1,63}$");
        RuleFor(b => b.Name).NotEmpty().MaximumLength(200);
        RuleFor(b => b.FirstEntitlementId).NotNull().NotEqual(Guid.Empty);
        RuleFor(b => b.SecondEntitlementId).NotNull().NotEqual(Guid.Empty);
        RuleFor(b => b.Reason).NotEmpty().MaximumLength(MatrixApiLimits.ReasonLength);
    }
}

/// <summary>Birthright and SoD failures as ProblemDetails: a field and rule, or a refusal code; never the content.</summary>
internal sealed class PolicyChangeExceptionHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var kind = PolicyChangeApi.Classify(exception, out var code, out var field, out var rule);
        if (kind == MatrixFailureKind.None)
        {
            return false;
        }

        if (kind == MatrixFailureKind.InvalidField)
        {
            await Results.ValidationProblem(new Dictionary<string, string[]> { [field ?? "document"] = [rule ?? "is invalid"] }).ExecuteAsync(httpContext).ConfigureAwait(false);
            return true;
        }

        var (status, title) = kind switch
        {
            MatrixFailureKind.Forbidden => (StatusCodes.Status403Forbidden, "The policy change was refused."),
            MatrixFailureKind.WrongState => (StatusCodes.Status409Conflict, "The policy change was refused."),
            MatrixFailureKind.Conflict => (StatusCodes.Status409Conflict, "Changed by someone else; reload and try again."),
            MatrixFailureKind.NotFound => (StatusCodes.Status404NotFound, "Not found."),
            MatrixFailureKind.Unavailable => (StatusCodes.Status503ServiceUnavailable, "The policy is unavailable."),
            _ => (StatusCodes.Status422UnprocessableEntity, "The policy change was refused."),
        };
        httpContext.Response.StatusCode = status;
        var details = new ProblemDetails { Status = status, Title = title };
        if (code is not null)
        {
            details.Extensions["code"] = code;
        }

        await problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = httpContext, ProblemDetails = details, Exception = null }).ConfigureAwait(false);
        return true;
    }
}

/// <summary>Birthright policy and SoD rule endpoints (DL-112).</summary>
internal static class BirthrightAndSodEndpoints
{
    public const string PoliciesPrefix = PolicyModule.RoutePrefix + "/birthright-policies";
    public const string PolicyRequestsPrefix = PolicyModule.RoutePrefix + "/birthright-change-requests";
    public const string SodPrefix = PolicyModule.RoutePrefix + "/sod-rules";
    public const string SodRequestsPrefix = PolicyModule.RoutePrefix + "/sod-change-requests";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var policies = endpoints.MapGroup(PoliciesPrefix).RequireAuthorization();
        policies.MapGet(string.Empty, ListPoliciesAsync).RequirePermission(AccessActions.BirthrightRead).WithName("Policy.ListBirthrightPolicies");
        policies.MapGet("/{id:guid}", GetPolicyAsync).RequirePermission(AccessActions.BirthrightRead).WithName("Policy.GetBirthrightPolicy");

        // DL-114: the draft's effect on recorded people, counts only, before anyone approves it. A read, rate-limited as a write.
        policies.MapGroup(string.Empty).RequireRateLimiting(IamRateLimits.AdministrationWrites)
            .MapGet("/{id:guid}/draft/preview", PreviewAsync).RequirePermission(AccessActions.BirthrightRead).WithName("Policy.PreviewBirthright");
        var drafts = policies.MapGroup(string.Empty)
            .RequireBodyLimit(PolicyChangeApiLimits.MaxDraftBodyBytes)
            .RequireRateLimiting(IamRateLimits.AdministrationWrites);
        drafts.MapPost(string.Empty, CreatePolicyAsync)
            .AddEndpointFilter<MatrixValidationFilter<CreateBirthrightBody>>()
            .RequirePermission(AccessActions.BirthrightManage)
            .WithName("Policy.CreateBirthrightPolicy");
        drafts.MapPut("/{id:guid}/draft", SetDraftAsync)
            .AddEndpointFilter<MatrixValidationFilter<BirthrightDraftBody>>()
            .RequirePermission(AccessActions.BirthrightManage)
            .WithName("Policy.SetBirthrightDraft");
        Writes(policies).MapPost("/{id:guid}/change-requests", ProposePolicyAsync)
            .AddEndpointFilterFactory(ReasonRequired)
            .RequirePermission(AccessActions.BirthrightManage)
            .WithName("Policy.ProposeBirthright");
        Writes(policies).MapPost("/{id:guid}/retirement-requests", ProposePolicyRetirementAsync)
            .AddEndpointFilterFactory(ReasonRequired)
            .RequirePermission(AccessActions.BirthrightManage)
            .WithName("Policy.ProposeBirthrightRetirement");

        var policyRequests = endpoints.MapGroup(PolicyRequestsPrefix).RequireAuthorization();
        policyRequests.MapGet("/{id:guid}", ReviewPolicyAsync).RequirePermission(AccessActions.BirthrightRead).WithName("Policy.GetBirthrightChange");
        var policyDecisions = Writes(policyRequests);
        policyDecisions.MapPost("/{id:guid}/approve", ApprovePolicyAsync)
            .AddEndpointFilter<MatrixValidationFilter<ApproveMatrixBody>>()
            .RequirePermission(AccessActions.BirthrightApprove)
            .WithName("Policy.ApproveBirthright");
        policyDecisions.MapPost("/{id:guid}/reject", RejectPolicyAsync)
            .AddEndpointFilterFactory(ReasonRequired)
            .RequirePermission(AccessActions.BirthrightApprove)
            .WithName("Policy.RejectBirthright");
        policyDecisions.MapPost("/{id:guid}/withdraw", WithdrawPolicyAsync)
            .AddEndpointFilter<MatrixValidationFilter<MatrixReasonBody>>()
            .RequirePermission(AccessActions.BirthrightManage)
            .WithName("Policy.WithdrawBirthright");

        var rules = endpoints.MapGroup(SodPrefix).RequireAuthorization();
        rules.MapGet(string.Empty, ListRulesAsync).RequirePermission(AccessActions.SodRead).WithName("Policy.ListSodRules");
        rules.MapGet("/{id:guid}", GetRuleAsync).RequirePermission(AccessActions.SodRead).WithName("Policy.GetSodRule");
        Writes(rules).MapPost(string.Empty, ProposeRuleAsync)
            .AddEndpointFilter<MatrixValidationFilter<ProposeSodBody>>()
            .RequirePermission(AccessActions.SodManage)
            .WithName("Policy.ProposeSodRule");
        Writes(rules).MapPost("/{id:guid}/retirement-requests", ProposeRuleRetirementAsync)
            .AddEndpointFilterFactory(ReasonRequired)
            .RequirePermission(AccessActions.SodManage)
            .WithName("Policy.ProposeSodRetirement");

        var ruleRequests = endpoints.MapGroup(SodRequestsPrefix).RequireAuthorization();
        ruleRequests.MapGet("/{id:guid}", ReviewRuleAsync).RequirePermission(AccessActions.SodRead).WithName("Policy.GetSodChange");
        var ruleDecisions = Writes(ruleRequests);
        ruleDecisions.MapPost("/{id:guid}/approve", ApproveRuleAsync)
            .AddEndpointFilter<MatrixValidationFilter<ApproveMatrixBody>>()
            .RequirePermission(AccessActions.SodApprove)
            .WithName("Policy.ApproveSod");
        ruleDecisions.MapPost("/{id:guid}/reject", RejectRuleAsync)
            .AddEndpointFilterFactory(ReasonRequired)
            .RequirePermission(AccessActions.SodApprove)
            .WithName("Policy.RejectSod");
        ruleDecisions.MapPost("/{id:guid}/withdraw", WithdrawRuleAsync)
            .AddEndpointFilter<MatrixValidationFilter<MatrixReasonBody>>()
            .RequirePermission(AccessActions.SodManage)
            .WithName("Policy.WithdrawSod");
    }

    private static RouteGroupBuilder Writes(RouteGroupBuilder group) => group.MapGroup(string.Empty)
        .RequireBodyLimit(MatrixApiLimits.MaxBodyBytes)
        .RequireRateLimiting(IamRateLimits.AdministrationWrites);

    private static readonly Func<EndpointFilterFactoryContext, EndpointFilterDelegate, EndpointFilterDelegate> ReasonRequired = (factory, next) =>
    {
        var filter = new MatrixValidationFilter<MatrixReasonBody>(new MatrixReasonBodyValidator(), reasonRequired: true);
        return context => filter.InvokeAsync(context, next);
    };

    private static async Task<Ok<IReadOnlyList<BirthrightPolicySummary>>> ListPoliciesAsync(IBirthrightPolicyAdministration policies, CancellationToken cancellationToken) =>
        TypedResults.Ok(await policies.ListAsync(cancellationToken).ConfigureAwait(false));

    private static async Task<Results<Ok<BirthrightPolicyView>, NotFound>> GetPolicyAsync(Guid id, IBirthrightPolicyAdministration policies, CancellationToken cancellationToken) =>
        await policies.FindAsync(id, cancellationToken).ConfigureAwait(false) is { } view ? TypedResults.Ok(view) : TypedResults.NotFound();

    private static async Task<Ok<BirthrightPreviewView>> PreviewAsync(Guid id, IBirthrightPreview preview, CancellationToken cancellationToken) =>
        TypedResults.Ok(await preview.PreviewAsync(id, cancellationToken).ConfigureAwait(false));

    private static async Task<Created<BirthrightPolicyView>> CreatePolicyAsync(CreateBirthrightBody body, IBirthrightPolicyAdministration policies, CancellationToken cancellationToken)
    {
        var view = await policies.CreateAsync(body.Key!, body.Document!.Value.GetRawText(), cancellationToken).ConfigureAwait(false);
        return TypedResults.Created($"{PoliciesPrefix}/{view.Id}", view);
    }

    private static async Task<Ok<BirthrightPolicyView>> SetDraftAsync(Guid id, BirthrightDraftBody body, IBirthrightPolicyAdministration policies, CancellationToken cancellationToken) =>
        TypedResults.Ok(await policies.SetDraftAsync(id, body.ExpectedConcurrencyVersion, body.Document!.Value.GetRawText(), cancellationToken).ConfigureAwait(false));

    private static async Task<Created<BirthrightChangeRequestView>> ProposePolicyAsync(Guid id, MatrixReasonBody body, IBirthrightPolicyAdministration policies, CancellationToken cancellationToken)
    {
        var request = await policies.ProposeAsync(id, body.Reason!, cancellationToken).ConfigureAwait(false);
        return TypedResults.Created($"{PolicyRequestsPrefix}/{request.Id}", request);
    }

    private static async Task<Created<BirthrightChangeRequestView>> ProposePolicyRetirementAsync(Guid id, MatrixReasonBody body, IBirthrightPolicyAdministration policies, CancellationToken cancellationToken)
    {
        var request = await policies.ProposeRetirementAsync(id, body.Reason!, cancellationToken).ConfigureAwait(false);
        return TypedResults.Created($"{PolicyRequestsPrefix}/{request.Id}", request);
    }

    private static async Task<Results<Ok<BirthrightChangeReview>, NotFound>> ReviewPolicyAsync(Guid id, IBirthrightPolicyAdministration policies, CancellationToken cancellationToken) =>
        await policies.ReviewAsync(id, cancellationToken).ConfigureAwait(false) is { } view ? TypedResults.Ok(view) : TypedResults.NotFound();

    private static async Task<Ok<BirthrightChangeRequestView>> ApprovePolicyAsync(Guid id, ApproveMatrixBody body, IBirthrightPolicyAdministration policies, CancellationToken cancellationToken) =>
        TypedResults.Ok(await policies.ApproveAsync(id, body.ContentHash!, body.Reason, cancellationToken).ConfigureAwait(false));

    private static async Task<Ok<BirthrightChangeRequestView>> RejectPolicyAsync(Guid id, MatrixReasonBody body, IBirthrightPolicyAdministration policies, CancellationToken cancellationToken) =>
        TypedResults.Ok(await policies.RejectAsync(id, body.Reason!, cancellationToken).ConfigureAwait(false));

    private static async Task<Ok<BirthrightChangeRequestView>> WithdrawPolicyAsync(Guid id, MatrixReasonBody body, IBirthrightPolicyAdministration policies, CancellationToken cancellationToken) =>
        TypedResults.Ok(await policies.WithdrawAsync(id, body.Reason, cancellationToken).ConfigureAwait(false));

    private static async Task<Ok<IReadOnlyList<SodRuleView>>> ListRulesAsync(ISodRuleAdministration rules, CancellationToken cancellationToken) =>
        TypedResults.Ok(await rules.ListAsync(cancellationToken).ConfigureAwait(false));

    private static async Task<Results<Ok<SodRuleView>, NotFound>> GetRuleAsync(Guid id, ISodRuleAdministration rules, CancellationToken cancellationToken) =>
        await rules.FindAsync(id, cancellationToken).ConfigureAwait(false) is { } view ? TypedResults.Ok(view) : TypedResults.NotFound();

    private static async Task<Created<SodChangeRequestView>> ProposeRuleAsync(ProposeSodBody body, ISodRuleAdministration rules, CancellationToken cancellationToken)
    {
        var request = await rules.ProposeCreateAsync(body.Key!, body.Name!, body.FirstEntitlementId!.Value, body.SecondEntitlementId!.Value, body.Reason!, cancellationToken).ConfigureAwait(false);
        return TypedResults.Created($"{SodRequestsPrefix}/{request.Id}", request);
    }

    private static async Task<Created<SodChangeRequestView>> ProposeRuleRetirementAsync(Guid id, MatrixReasonBody body, ISodRuleAdministration rules, CancellationToken cancellationToken)
    {
        var request = await rules.ProposeRetirementAsync(id, body.Reason!, cancellationToken).ConfigureAwait(false);
        return TypedResults.Created($"{SodRequestsPrefix}/{request.Id}", request);
    }

    private static async Task<Results<Ok<SodChangeRequestView>, NotFound>> ReviewRuleAsync(Guid id, ISodRuleAdministration rules, CancellationToken cancellationToken) =>
        await rules.ReviewAsync(id, cancellationToken).ConfigureAwait(false) is { } view ? TypedResults.Ok(view) : TypedResults.NotFound();

    private static async Task<Ok<SodApprovalView>> ApproveRuleAsync(Guid id, ApproveMatrixBody body, ISodRuleAdministration rules, CancellationToken cancellationToken) =>
        TypedResults.Ok(await rules.ApproveAsync(id, body.ContentHash!, body.Reason, cancellationToken).ConfigureAwait(false));

    private static async Task<Ok<SodChangeRequestView>> RejectRuleAsync(Guid id, MatrixReasonBody body, ISodRuleAdministration rules, CancellationToken cancellationToken) =>
        TypedResults.Ok(await rules.RejectAsync(id, body.Reason!, cancellationToken).ConfigureAwait(false));

    private static async Task<Ok<SodChangeRequestView>> WithdrawRuleAsync(Guid id, MatrixReasonBody body, ISodRuleAdministration rules, CancellationToken cancellationToken) =>
        TypedResults.Ok(await rules.WithdrawAsync(id, body.Reason, cancellationToken).ConfigureAwait(false));
}
