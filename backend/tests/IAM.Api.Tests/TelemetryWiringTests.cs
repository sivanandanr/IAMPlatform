using System.Diagnostics;
using System.Diagnostics.Metrics;
using IAM.BuildingBlocks.Abstractions.Diagnostics;
using IAM.BuildingBlocks.Observability;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Shouldly;

namespace IAM.Api.Tests;

/// <summary>
/// DL-123(l): the controls hold as <see cref="TelemetryRegistration.AddIamTelemetry"/> wires them, on the batch export path production
/// uses, not only when each piece is called on its own.
/// <remarks>
/// Runs alone: an ASP.NET Core server span is seen by every tracer listening in the process, so another test's host running at the same time
/// would add its spans to these assertions (seen in CI on PR 88).
/// </remarks>
[Collection(TelemetryWiringTests.Alone)]
public sealed class TelemetryWiringTests
{
    public const string Alone = "Process-wide telemetry listeners";

    private const string UnreachableCollector = "http://127.0.0.1:9";

    [Fact]
    public void ASpanWithAnExceptionEventIsNotExportedOnTheBatchPath()
    {
        var exported = new List<Activity>();
        using var provider = Build(services => services.ConfigureOpenTelemetryTracerProvider(tracing =>
            tracing.AddProcessor(new BatchActivityExportProcessor(new InMemoryExporter<Activity>(exported)))));
        var tracing = provider.GetRequiredService<TracerProvider>();
        var trace = ActivityTraceId.CreateRandom();
        var parent = new ActivityContext(trace, ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded);

        using (var failing = IamDiagnostics.Source.StartActivity("iam.test.failing", ActivityKind.Internal, parent).ShouldNotBeNull())
        {
            failing.AddException(new InvalidOperationException("The person ana.lim was not found."));
        }

        using (IamDiagnostics.Source.StartActivity("iam.test.plain", ActivityKind.Internal, parent))
        {
        }

        tracing.ForceFlush(5_000).ShouldBeTrue();
        exported.Where(a => a.TraceId == trace).Select(a => a.DisplayName).ShouldBe(["iam.test.plain"]);
    }

    [Fact]
    public void TheMetricAttributeViewIsWiredIn()
    {
        var exported = new List<Metric>();
        using var meter = new Meter("telemetry-test-wiring");
        using var provider = Build(services => services.ConfigureOpenTelemetryMeterProvider(metrics =>
            metrics.AddMeter("telemetry-test-wiring").AddInMemoryExporter(exported)));
        var metrics = provider.GetRequiredService<MeterProvider>();

        meter.CreateCounter<long>("http.client.open_connections").Add(
            1,
            new KeyValuePair<string, object?>("http.request.method", "GET"),
            new KeyValuePair<string, object?>("server.address", "idp.internal"),
            new KeyValuePair<string, object?>("network.peer.address", "10.0.0.7"));
        // False overall (the OTLP reader cannot reach its collector); a long budget so the in-memory reader still collects under load.
        metrics.ForceFlush(30_000);

        var keys = new List<string>();
        foreach (var metric in exported.Where(m => m.MeterName == "telemetry-test-wiring"))
        {
            foreach (ref readonly var point in metric.GetMetricPoints())
            {
                foreach (var tag in point.Tags)
                {
                    keys.Add(tag.Key);
                }
            }
        }

        keys.Distinct().ShouldBe(["http.request.method"]);
    }

    [Fact]
    public void TheBatchSettingsInCodeReplaceAnyOtelBspSetting()
    {
        using var provider = Build(
            _ => { },
            ("OTEL_BSP_MAX_QUEUE_SIZE", "1"),
            ("OTEL_BSP_SCHEDULE_DELAY", "1"),
            ("OTEL_BSP_MAX_EXPORT_BATCH_SIZE", "1"));
        provider.GetRequiredService<TracerProvider>().ShouldNotBeNull();

        // Read from the processor the OTLP exporter actually runs in (OpenTelemetry 1.20.1 internals; a package upgrade that renames them fails here).
        var otlp = FindBatchProcessors(provider.GetRequiredService<TracerProvider>())
            .Single(p => Field(p, "exporter")?.GetType().Name == "OtlpTraceExporter");
        Field(otlp, "MaxExportBatchSize").ShouldBe(512);
        Field(otlp, "ScheduledDelayMilliseconds").ShouldBe(5_000);
        var buffer = Field(otlp, "circularBuffer").ShouldNotBeNull();
        buffer.GetType().GetProperty("Capacity")!.GetValue(buffer).ShouldBe(TelemetryRegistration.MaxQueuedSpans);
    }

    [Fact]
    public void AMetricExportWaitsNoLongerThanTheExportTimeout()
    {
        using var provider = Build(_ => { }, ("Telemetry:ExportTimeoutSeconds", "3"));
        var reader = Find<PeriodicExportingMetricReader>(provider.GetRequiredService<MeterProvider>()).ShouldHaveSingleItem();
        Field(reader, "ExportTimeoutMilliseconds").ShouldBe(3_000);
        Field(reader, "ExportIntervalMilliseconds").ShouldBe(30_000);
    }

    [Fact]
    public async Task OnKestrelTheServerSpanCarriesNoPathAndNoHttpAttributes()
    {
        var exported = new List<Activity>();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection([new("Telemetry:OtlpEndpoint", UnreachableCollector)]);
        builder.Services.AddIamTelemetry(builder.Configuration, "iam-test");
        builder.Services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(exported));
        await using var app = builder.Build();
        app.MapGet("/things/{id}", (string id) => Results.Ok());
        await app.StartAsync(TestContext.Current.CancellationToken);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();

        using (var client = new HttpClient { BaseAddress = new Uri(address) })
        {
            (await client.GetAsync(new Uri("/things/ana.lim?x=secret", UriKind.Relative), TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        }

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !Snapshot(exported).Any(a => a.Kind == ActivityKind.Server))
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        await app.StopAsync(TestContext.Current.CancellationToken);
        var span = Snapshot(exported).Where(a => a.Kind == ActivityKind.Server).ShouldHaveSingleItem();
        var tags = string.Join(",", span.TagObjects.Select(t => $"{t.Key}={t.Value}"));
        span.TagObjects.ShouldAllBe(t => TelemetryAttributeFilter.Allowed.Contains(t.Key), tags);
        span.DisplayName.ShouldNotContain("ana.lim");

        // What .NET 10 does today (DL-123(l)): its own server activity carries no HTTP attributes, so the span is named "HTTP". If this
        // fails because a .NET update adds them, update DL-123(l)(4) and the runbook: method and route would then show.
        span.TagObjects.ShouldBeEmpty(tags);
        span.DisplayName.ShouldBe("HTTP", tags);
    }

    private static ServiceProvider Build(Action<IServiceCollection> configure, params (string Key, string Value)[] extra)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([new("Telemetry:OtlpEndpoint", UnreachableCollector), .. extra.Select(e => new KeyValuePair<string, string?>(e.Key, e.Value))])
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddIamTelemetry(configuration, "iam-test");
        configure(services);
        return services.BuildServiceProvider();
    }

    private static IEnumerable<object> FindBatchProcessors(object root) => Find<BatchExportProcessor<Activity>>(root);

    private static IEnumerable<object> Find<T>(object root)
    {
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<(object Value, int Depth)>([(root, 0)]);
        while (queue.Count > 0)
        {
            var (value, depth) = queue.Dequeue();
            if (!seen.Add(value) || depth > 6)
            {
                continue;
            }

            if (value is T)
            {
                yield return value;
            }

            foreach (var field in AllFields(value.GetType()))
            {
                if (field.GetValue(value) is { } next && !next.GetType().IsPrimitive && next is not string && (next.GetType().Namespace ?? string.Empty).StartsWith("OpenTelemetry", StringComparison.Ordinal))
                {
                    queue.Enqueue((next, depth + 1));
                }
            }
        }
    }

    private static object? Field(object value, string name) => AllFields(value.GetType()).First(f => f.Name == name).GetValue(value);

    private static IEnumerable<System.Reflection.FieldInfo> AllFields(Type? type)
    {
        for (; type is not null; type = type.BaseType)
        {
            foreach (var field in type.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly))
            {
                yield return field;
            }
        }
    }

    private static Activity[] Snapshot(List<Activity> exported)
    {
        lock (exported)
        {
            return [.. exported];
        }
    }
}

/// <summary>Tests that listen to process-wide activity sources run with no other test alongside.</summary>
[CollectionDefinition(TelemetryWiringTests.Alone, DisableParallelization = true)]
public sealed class TelemetryWiringGroup;
