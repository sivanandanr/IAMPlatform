using IAM.BuildingBlocks.Security;
using IAM.Modules.Administration.Contracts;
using IAM.Modules.Audit.Application;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Audit.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace IAM.Modules.Audit.Endpoints;

/// <summary>
/// Composition entry point for the Audit module. The host calls these methods only;
/// it never references the module's Application, Domain or Infrastructure directly (ADR-0001).
/// Since DL-116 the API reads audit traces, so it needs <c>ConnectionStrings:audit</c>: the audit reader login.
/// </summary>
public static class AuditModule
{
    /// <summary>Route prefix reserved for this module's endpoints.</summary>
    public const string RoutePrefix = "/api/audit";

    /// <summary>Registers the module; the host doesn't start without the audit keys in <paramref name="configuration"/> (DL-121).</summary>
    public static IServiceCollection AddAuditModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddAuditInfrastructure(configuration);
        services.AddAuditTraces();
        services.AddExceptionHandler<AuditTraceExceptionHandler>();
        return services;
    }

    public static IEndpointRouteBuilder MapAuditEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        // DL-116: the trace of one correlation id or one person, for auditors. Read only, bounded, ids and codes only.
        endpoints.MapGroup(RoutePrefix).RequireAuthorization()
            .MapGet("/trace", TraceAsync)
            .RequirePermission(AccessActions.AuditTraceRead)
            .RequireRateLimiting(IamRateLimits.AdministrationWrites)
            .WithName("Audit.Trace");
        return endpoints;
    }

    private static async Task<Results<Ok<AuditTracePage>, ValidationProblem>> TraceAsync(
        string? correlationId, Guid? personId, long? after, int? pageSize, IAuditTraces traces, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if ((correlationId is null) == (personId is null))
        {
            errors["query"] = ["give exactly one of correlationId or personId"];
        }

        if (correlationId is not null && !AuditTraceFields.IsCorrelationId(correlationId))
        {
            errors["correlationId"] = ["must be 32 lower-case hex digits"];
        }

        if (personId == Guid.Empty)
        {
            errors["personId"] = ["must not be empty"];
        }

        if (after is < 0)
        {
            errors["after"] = ["must not be negative"];
        }

        if (pageSize is < 1 or > IAuditTraces.MaxPageSize)
        {
            errors["pageSize"] = [$"must be 1 to {IAuditTraces.MaxPageSize}"];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var size = pageSize ?? 100;
        var page = personId is { } person
            ? await traces.ForPersonAsync(person, after, size, cancellationToken).ConfigureAwait(false)
            : await traces.ForCorrelationAsync(correlationId!, after, size, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(page);
    }
}

/// <summary>A refused trace read is a plain 403 with no detail.</summary>
internal sealed class AuditTraceExceptionHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not AuditTraceAccessDeniedException)
        {
            return false;
        }

        httpContext.Response.StatusCode = StatusCodes.Status403Forbidden;
        await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new ProblemDetails { Status = StatusCodes.Status403Forbidden, Title = "Not allowed." },
        }).ConfigureAwait(false);
        return true;
    }
}
