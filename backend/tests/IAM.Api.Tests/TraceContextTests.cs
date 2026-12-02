using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace IAM.Api.Tests;

/// <summary>
/// DL-116: a request's trace id is the correlation id its audit records carry and the audit trace follows, so the API starts its own
/// trace and never takes the caller's <c>traceparent</c>.
/// </summary>
public sealed class TraceContextTests
{
    private const string CallerTraceId = "0af7651916cd43dd8448eb211c80319c";

    [Fact]
    public async Task ACallersTraceparentNeverBecomesTheRequestsTraceId()
    {
        // Listen to ASP.NET Core's activities so every request has one. This is not the OpenTelemetry instrumentation, which reads
        // inbound headers itself: when it is added, this test must run with it on (R-046).
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Microsoft.AspNetCore",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);

        var seen = new List<string?>();
        using var host = new ApiTestHost(configureServices: services => services.AddSingleton<IStartupFilter>(new Probe(seen)));
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, Probe.Path);
        request.Headers.Add("traceparent", $"00-{CallerTraceId}-b7ad6b7169203331-01");
        request.Headers.Add("tracestate", "vendor=x");
        (await client.SendAsync(request, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        var traceId = seen.ShouldHaveSingleItem();
        traceId.ShouldNotBeNull("the request has its own trace");
        traceId.ShouldNotBe(CallerTraceId);
    }

    [Fact]
    public void TheApiPropagatorIgnoresInboundContextAndStillWritesOutbound()
    {
        var propagator = new ServerTraceContext();
        propagator.ExtractTraceIdAndState(new object(), (object? _, string name, out string? value, out IEnumerable<string>? values) =>
        {
            value = name == "traceparent" ? $"00-{CallerTraceId}-b7ad6b7169203331-01" : "x";
            values = null;
        }, out var traceId, out var state);
        traceId.ShouldBeNull();
        state.ShouldBeNull();
        propagator.Fields.ShouldContain("traceparent");
    }

    private sealed class Probe(List<string?> seen) : IStartupFilter
    {
        public const string Path = "/__trace-probe";

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (HttpContext context, RequestDelegate following) =>
            {
                if (context.Request.Path == Path)
                {
                    seen.Add(Activity.Current?.TraceId.ToHexString());
                    context.Response.StatusCode = StatusCodes.Status200OK;
                    return;
                }

                await following(context);
            });
            next(app);
        };
    }
}
