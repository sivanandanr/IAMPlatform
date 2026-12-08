using System.Diagnostics;
using IAM.BuildingBlocks.Abstractions.Diagnostics;
using IAM.BuildingBlocks.Messaging;
using IAM.BuildingBlocks.Observability;
using Microsoft.Extensions.Configuration;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Shouldly;

namespace IAM.Api.Tests;

/// <summary>
/// DL-123: telemetry settings fail closed, spans keep only listed attributes, and the platform's own work (publishing, handling a
/// message, stored work) is exported under the request's correlation id, so one trace runs from the API call to the worker.
/// </summary>
public sealed class TelemetryTests
{
    /// <summary>A fresh trace id per test, so activities from tests running alongside never count.</summary>
    private readonly string _correlation = ActivityTraceId.CreateRandom().ToHexString();

    [Fact]
    public void TelemetryIsOffUntilAnEndpointIsSet() =>
        TelemetrySettings.From(Settings()).Enabled.ShouldBeFalse();

    [Theory]
    [InlineData("http://localhost:4317")]
    [InlineData("http://127.0.0.1:4317")]
    [InlineData("http://[::1]:4317")]
    [InlineData("https://LOCALHOST:4317/")]
    public void ALoopbackCollectorIsAllowed(string endpoint) =>
        TelemetrySettings.From(Settings(("Telemetry:OtlpEndpoint", endpoint))).OtlpEndpoint.ShouldNotBeNull();

    [Fact]
    public void AListedCollectorIsAllowedOverHttps() =>
        TelemetrySettings.From(Settings(("Telemetry:OtlpEndpoint", "https://otel-collector:4317"), ("Telemetry:AllowedHosts:0", "otel-collector")))
            .OtlpEndpoint!.Host.ShouldBe("otel-collector");

    [Fact]
    public void AListedCollectorOffThisMachineIsRefusedOverPlainHttp() =>
        Should.Throw<InvalidOperationException>(() =>
                TelemetrySettings.From(Settings(("Telemetry:OtlpEndpoint", "http://otel-collector:4317"), ("Telemetry:AllowedHosts:0", "otel-collector"))))
            .Message.ShouldContain("https");

    [Theory]
    [InlineData("http://collector.example:4317")]
    [InlineData("http://user:secret@localhost:4317")]
    [InlineData("http://localhost:4317/v1/traces")]
    [InlineData("http://localhost:4317/?key=secret")]
    [InlineData("http://localhost:4317/#x")]
    [InlineData("ftp://localhost:4317")]
    [InlineData("localhost:4317")]
    public void AnyOtherCollectorStopsTheHostWithoutEchoingIt(string endpoint)
    {
        var refused = Should.Throw<InvalidOperationException>(() => TelemetrySettings.From(Settings(("Telemetry:OtlpEndpoint", endpoint))));
        refused.Message.ShouldNotContain("secret");
        refused.Message.ShouldNotContain("collector.example");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("11")]
    [InlineData("five")]
    public void TheExportTimeoutIsBoundedWhenTelemetryIsOn(string seconds)
    {
        Should.Throw<InvalidOperationException>(() =>
            TelemetrySettings.From(Settings(("Telemetry:OtlpEndpoint", "http://localhost:4317"), ("Telemetry:ExportTimeoutSeconds", seconds))));

        // With telemetry off the setting is never used, so it never stops a host.
        TelemetrySettings.From(Settings(("Telemetry:ExportTimeoutSeconds", seconds))).Enabled.ShouldBeFalse();
    }

    [Theory]
    [InlineData("disk")]
    [InlineData(" DISK ")]
    public void UnsentTelemetryIsNeverWrittenToDisk(string retry) =>
        Should.Throw<InvalidOperationException>(() =>
            TelemetrySettings.From(Settings(("Telemetry:OtlpEndpoint", "http://localhost:4317"), (TelemetrySettings.RetrySetting, retry))));

    [Fact]
    public void AllowedHostsAreBounded()
    {
        var hosts = Enumerable.Range(0, TelemetrySettings.MaxAllowedHosts + 1).Select(i => ($"Telemetry:AllowedHosts:{i}", $"h{i}")).ToArray();
        Should.Throw<InvalidOperationException>(() => TelemetrySettings.From(Settings([("Telemetry:OtlpEndpoint", "http://h0:4317"), .. hosts])));
    }

    [Fact]
    public void ASpanKeepsOnlyListedAttributesAndNoStatusText()
    {
        using var activity = new Activity("Microsoft.AspNetCore.Hosting.HttpRequestIn");
        activity.SetIdFormat(ActivityIdFormat.W3C);
        activity.Start();
        activity.SetTag("http.request.method", "POST");
        activity.SetTag("http.route", "/api/identity/person-link-requests/{id}/evidence");
        activity.SetTag("url.path", "/api/identity/person-link-requests/01938a/evidence");
        activity.SetTag("url.query", "?signInId=someone");
        activity.SetTag("client.address", "10.0.0.7");
        activity.SetTag("user_agent.original", "browser");
        activity.SetTag("server.port", 8443);
        activity.SetTag("http.response.status_code", 500);
        activity.SetStatus(ActivityStatusCode.Error, "The person ana.lim was not found.");
        activity.Stop();

        new TelemetryAttributeFilter().OnEnd(activity);

        // Numbers too (DL-123(l)): TagObjects holds every attribute, Tags only the text ones.
        activity.TagObjects.Select(t => t.Key).ShouldBe(["http.request.method", "http.route", "http.response.status_code"], ignoreOrder: true);
        activity.StatusDescription.ShouldBeNull();
        activity.Status.ShouldBe(ActivityStatusCode.Error);
    }

    [Fact]
    public void ASpanWithAnEventOrALinkIsNotExported()
    {
        var exported = new List<Activity>();
        using (var tracing = Sdk.CreateTracerProviderBuilder()
            .AddSource("telemetry-test-events")
            .SetSampler(new AlwaysOnSampler())
            .AddProcessor(new TelemetryAttributeFilter())
            .AddInMemoryExporter(exported)
            .Build())
        {
            using var source = new ActivitySource("telemetry-test-events");
            using (var failing = source.StartActivity("failing").ShouldNotBeNull())
            {
                failing.AddException(new InvalidOperationException("The person ana.lim was not found."));
            }

            using (source.StartActivity("linked", ActivityKind.Internal, default(ActivityContext), links: [new ActivityLink(new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded))]))
            {
            }

            using (source.StartActivity("plain"))
            {
            }
        }

        exported.Select(a => a.DisplayName).ShouldBe(["plain"]);
    }

    [Fact]
    public void AMetricKeepsOnlyListedAttributes()
    {
        var exported = new List<Metric>();
        using var meter = new System.Diagnostics.Metrics.Meter("telemetry-test-metrics");
        using (var metrics = Sdk.CreateMeterProviderBuilder()
            .AddMeter("telemetry-test-metrics")
            .AddView(TelemetryRegistration.MetricTagView)
            .AddInMemoryExporter(exported)
            .Build())
        {
            meter.CreateCounter<long>("http.client.open_connections").Add(
                1,
                new KeyValuePair<string, object?>("http.request.method", "GET"),
                new KeyValuePair<string, object?>("server.address", "idp.internal"),
                new KeyValuePair<string, object?>("server.port", 8443),
                new KeyValuePair<string, object?>("network.peer.address", "10.0.0.7"));
            metrics.ForceFlush();
        }

        var keys = new List<string>();
        foreach (var metric in exported)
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
    public void TheExportedResourceNamesTheServiceOnly()
    {
        var configuration = Settings(
            ("Telemetry:OtlpEndpoint", "http://127.0.0.1:9"),
            ("OTEL_RESOURCE_ATTRIBUTES", "deployment.secret=abc,host.name=build-01"),
            ("OTEL_SERVICE_NAME", "chosen-elsewhere"));
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(services, configuration);
        services.AddIamTelemetry(configuration, "iam-test");
        using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);

        var resource = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<TracerProvider>(provider).GetResource();

        var attributes = resource.Attributes.ToDictionary(a => a.Key, a => a.Value);
        attributes["service.name"].ShouldBe("iam-test");
        attributes.Keys.ShouldNotContain("deployment.secret");
        attributes.Keys.ShouldNotContain("host.name");
        attributes.Keys.ShouldAllBe(k => k.StartsWith("service.", StringComparison.Ordinal) || k.StartsWith("telemetry.sdk.", StringComparison.Ordinal));
    }

    [Fact]
    public void AServerSpanIsNamedByItsRouteTemplateNeverItsPath()
    {
        using var source = new ActivitySource("telemetry-test-server");
        using var listener = Listen("telemetry-test-server");
        using var activity = source.StartActivity("Microsoft.AspNetCore.Hosting.HttpRequestIn", ActivityKind.Server).ShouldNotBeNull();
        activity.DisplayName = "/api/accounts/ana.lim";
        activity.SetTag("http.request.method", "GET");
        activity.SetTag("http.route", "/api/accounts/{id}");
        activity.Stop();

        new TelemetryAttributeFilter().OnEnd(activity);

        activity.DisplayName.ShouldBe("GET /api/accounts/{id}");
    }

    [Fact]
    public void PublishingAndHandlingAMessageAreExportedUnderItsCorrelationId()
    {
        var exported = new List<Activity>();
        using (var tracing = Sdk.CreateTracerProviderBuilder()
            .AddSource(IamDiagnostics.Name)
            .SetSampler(new AlwaysOnSampler())
            .AddProcessor(new TelemetryAttributeFilter())
            .AddInMemoryExporter(exported)
            .Build())
        {
            using (MessageCorrelation.StartPublishing(_correlation, "workflow.approval.authorized"))
            {
            }

            using (var handling = MessageCorrelation.StartHandling(Envelope(), "provisioning.authorized"))
            {
                // What the handling audits carries the message's correlation id.
                MessageCorrelation.Current().ShouldBe(_correlation);
                handling.ShouldNotBeNull().Recorded.ShouldBeTrue();
            }

            using (MessageCorrelation.StartFor(_correlation, "iam.provisioning.run"))
            {
            }
        }

        exported.Where(a => a.TraceId.ToHexString() == _correlation).Select(a => (a.TraceId.ToHexString(), a.Kind, a.DisplayName)).ShouldBe(
        [
            (_correlation, ActivityKind.Producer, "iam.publish workflow.approval.authorized"),
            (_correlation, ActivityKind.Consumer, "iam.consume provisioning.authorized"),
            (_correlation, ActivityKind.Internal, "iam.provisioning.run"),
        ]);
    }

    [Fact]
    public void WithNothingListeningTheCorrelationIdIsStillKept()
    {
        // Telemetry off: no listener samples the platform's source in this test, and the id must not be lost.
        using var activity = MessageCorrelation.StartFor(_correlation, "iam.provisioning.run").ShouldNotBeNull();
        activity.TraceId.ToHexString().ShouldBe(_correlation);
        MessageCorrelation.Current().ShouldBe(_correlation);
    }

    [Fact]
    public void AnIdThatIsNotATraceIdStartsNothing() =>
        MessageCorrelation.StartFor("not-a-trace-id", "iam.provisioning.run").ShouldBeNull();

    private MessageEnvelope Envelope() =>
        new(Guid.CreateVersion7(), "workflow.approval.authorized", 1, "workflow", _correlation, null, "workflow:authorized:1", DateTimeOffset.UtcNow, "{}");

    private static ActivityListener Listen(string name)
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private static IConfiguration Settings(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();
}
