using System.Diagnostics;
using IAM.BuildingBlocks.Observability;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Trace;
using Shouldly;

namespace IAM.Api.Tests;

/// <summary>
/// DL-116, DL-123: a request's trace id is the correlation id its audit records carry and the audit trace follows, so the API starts its
/// own trace and never takes the caller's <c>traceparent</c>, with OpenTelemetry on (R-046); and no trace id leaves the host.
/// </summary>
public sealed class TraceContextTests
{
    private const string CallerTraceId = "0af7651916cd43dd8448eb211c80319c";

    /// <summary>Nothing listens there, so every export fails: the API must still answer.</summary>
    private const string UnreachableCollector = "http://127.0.0.1:9";

    [Fact]
    public async Task ACallersTraceparentNeverBecomesTheRequestsTraceIdWithTelemetryOn()
    {
        var seen = new List<string?>();
        var exported = new List<Activity>();
        using (var host = new ApiTestHost(
            configureServices: services =>
            {
                services.AddSingleton<IStartupFilter>(new Probe(seen));
                services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(exported));
            },
            settings: new Dictionary<string, string> { ["Telemetry:OtlpEndpoint"] = UnreachableCollector }))
        {
            using var client = host.CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, Probe.Path);
            request.Headers.Add("traceparent", $"00-{CallerTraceId}-b7ad6b7169203331-01");
            request.Headers.Add("tracestate", "vendor=x");
            request.Headers.Add("baggage", "user=someone");
            (await client.SendAsync(request, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

            // The server span ends just after the response is handed back; wait for its export before the host goes.
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && !Snapshot(exported).Any(a => a.Kind == ActivityKind.Server && a.TraceId.ToHexString() == seen.SingleOrDefault()))
            {
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }
        }

        var traceId = seen.ShouldHaveSingleItem();
        traceId.ShouldNotBeNull("the request has its own trace");
        traceId.ShouldNotBe(CallerTraceId);

        // What was exported is the API's own trace, a root span, with only listed attributes and no caller baggage.
        var span = exported.Where(a => a.Kind == ActivityKind.Server && a.TraceId.ToHexString() == traceId).ShouldHaveSingleItem();
        span.ParentSpanId.ShouldBe(default);
        span.TagObjects.Select(t => t.Key).ShouldAllBe(k => TelemetryAttributeFilter.Allowed.Contains(k));
        span.Baggage.ShouldBeEmpty();
        span.DisplayName.ShouldNotContain(Probe.Path);
        exported.ShouldNotContain(a => a.TraceId.ToHexString() == CallerTraceId);
    }

    [Fact]
    public async Task AFailingRequestExportsNoExceptionText()
    {
        var seen = new List<string?>();
        var exported = new List<Activity>();
        using (var host = new ApiTestHost(
            configureServices: services =>
            {
                services.AddSingleton<IStartupFilter>(new Probe(seen));
                services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(exported));
            },
            settings: new Dictionary<string, string> { ["Telemetry:OtlpEndpoint"] = UnreachableCollector }))
        {
            using var client = host.CreateClient();
            try
            {
                using var response = await client.GetAsync(new Uri(Probe.FailingPath, UriKind.Relative), TestContext.Current.CancellationToken);
                ((int)response.StatusCode).ShouldBe(StatusCodes.Status500InternalServerError);
            }
            catch (InvalidOperationException failure) when (failure.Message.Contains(Probe.Secret, StringComparison.Ordinal))
            {
                // The test server hands an unhandled exception back to the client; the request still failed inside the API.
            }

            // The server span ends just after the failure is handed back; wait for its export before the host goes.
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && !Snapshot(exported).Any(a => a.Kind == ActivityKind.Server && a.TraceId.ToHexString() == seen.SingleOrDefault()))
            {
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }
        }

        var traceId = seen.ShouldHaveSingleItem();
        var spans = Snapshot(exported).Where(a => a.TraceId.ToHexString() == traceId).ToList();
        spans.ShouldAllBe(a => !a.Events.Any() && !a.Links.Any() && a.StatusDescription == null);
        spans.SelectMany(a => a.TagObjects).ShouldNotContain(t => (t.Value as string ?? string.Empty).Contains(Probe.Secret, StringComparison.Ordinal));
        spans.ShouldAllBe(a => a.TagObjects.All(t => TelemetryAttributeFilter.Allowed.Contains(t.Key)));

        // .NET's own server activity records no exception event, so the failing request's span is still exported, without the text.
        spans.ShouldContain(a => a.Kind == ActivityKind.Server);
    }

    [Fact]
    public void TheTraceContextReadsNothingInAndWritesNothingOut()
    {
        var propagator = IamTraceContext.Instance;
        propagator.ExtractTraceIdAndState(new object(), (object? _, string name, out string? value, out IEnumerable<string>? values) =>
        {
            value = name == "traceparent" ? $"00-{CallerTraceId}-b7ad6b7169203331-01" : "x";
            values = null;
        }, out var traceId, out var state);
        traceId.ShouldBeNull();
        state.ShouldBeNull();
        propagator.ExtractBaggage(new object(), (object? _, string _, out string? value, out IEnumerable<string>? values) =>
        {
            value = "user=someone";
            values = null;
        }).ShouldBeNull();

        using var activity = new Activity("outbound").Start();
        var written = new List<string>();
        propagator.Inject(activity, new object(), (_, name, _) => written.Add(name));
        written.ShouldBeEmpty();

        // It names the trace headers only so a proxy removes them (DL-123(h)); it still reads and writes none.
        propagator.Fields.ShouldBe(IamTraceContext.TraceHeaders, ignoreOrder: true);
    }

    [Fact]
    public void OutboundHttpCallsCarryNoTraceHeaders()
    {
        // HttpClient and YARP take the process-wide propagator when their handler is made.
        new ServiceCollection().AddIamTelemetry(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), "test");
        DistributedContextPropagator.Current.ShouldBeSameAs(IamTraceContext.Instance);
        using var handler = new SocketsHttpHandler();
        handler.ActivityHeadersPropagator.ShouldBeSameAs(IamTraceContext.Instance);
    }

    private static Activity[] Snapshot(List<Activity> exported)
    {
        lock (exported)
        {
            return [.. exported];
        }
    }

    private sealed class Probe(List<string?> seen) : IStartupFilter
    {
        public const string Path = "/__trace-probe";

        public const string FailingPath = "/__trace-probe-fail";

        public const string Secret = "ana.lim";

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

                if (context.Request.Path == FailingPath)
                {
                    seen.Add(Activity.Current?.TraceId.ToHexString());
                    throw new InvalidOperationException($"The person {Secret} was not found.");
                }

                await following(context);
            });
            next(app);
        };
    }
}
