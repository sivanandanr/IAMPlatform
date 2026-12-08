using System.Diagnostics;
using IAM.BuildingBlocks.Abstractions.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace IAM.BuildingBlocks.Observability;

/// <summary>
/// One telemetry set-up for every host (DL-123): traces and metrics over OTLP to an allowed collector, no logs (they can carry
/// sign-in ids until a log field allowlist exists), no database spans, every trace kept. The trace context never reads inbound or
/// writes outbound headers (<see cref="IamTraceContext"/>), whether or not telemetry is on. Export runs on a background batch with a
/// bounded queue and a timeout, so a collector that is down never slows or stops a host; what can't be sent is dropped.
/// </summary>
public static class TelemetryRegistration
{
    /// <summary>The activity sources traced: the platform's own work, ASP.NET Core's requests and .NET's outbound HTTP calls.</summary>
    public static readonly IReadOnlyList<string> TracedSources = [IamDiagnostics.Name, "Microsoft.AspNetCore", "System.Net.Http"];

    /// <summary>The meters exported: the platform's own, ASP.NET Core and Kestrel, .NET's HTTP client and the runtime.</summary>
    public static readonly IReadOnlyList<string> ExportedMeters =
        [IamDiagnostics.Name, "Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Server.Kestrel", "System.Net.Http", "System.Runtime"];

    /// <summary>Sets the trace context and, when <c>Telemetry:OtlpEndpoint</c> is set, exports traces and metrics as <paramref name="serviceName"/>.</summary>
    public static TelemetrySettings AddIamTelemetry(this IServiceCollection services, IConfiguration configuration, string serviceName)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        var settings = TelemetrySettings.From(configuration);

        // Whatever else happens, a caller never chooses a trace id and none leaves the host (DL-116, DL-123). ASP.NET Core reads the
        // registered propagator; HttpClient and YARP read the process-wide one; OpenTelemetry's own is emptied in case a library uses it.
        DistributedContextPropagator.Current = IamTraceContext.Instance;
        services.AddSingleton<DistributedContextPropagator>(IamTraceContext.Instance);
        Sdk.SetDefaultTextMapPropagator(new CompositeTextMapPropagator([]));

        if (settings.OtlpEndpoint is not { } endpoint)
        {
            return settings;
        }

        var timeout = (int)settings.ExportTimeout.TotalMilliseconds;
        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.Clear().AddService(serviceName))
            .WithTracing(tracing =>
            {
                tracing.SetSampler(new AlwaysOnSampler());
                foreach (var source in TracedSources)
                {
                    tracing.AddSource(source);
                }

                tracing.AddProcessor(new TelemetryAttributeFilter());
                tracing.AddOtlpExporter(o => Configure(o, endpoint, timeout));
            })
            .WithMetrics(metrics =>
            {
                foreach (var meter in ExportedMeters)
                {
                    metrics.AddMeter(meter);
                }

                metrics.AddOtlpExporter((o, reader) =>
                {
                    Configure(o, endpoint, timeout);
                    reader.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds = 30_000;
                });
            });
        return settings;
    }

    private static void Configure(OtlpExporterOptions options, Uri endpoint, int timeoutMilliseconds)
    {
        options.Endpoint = endpoint;
        options.Protocol = OtlpExportProtocol.Grpc;
        options.TimeoutMilliseconds = timeoutMilliseconds;
    }
}
