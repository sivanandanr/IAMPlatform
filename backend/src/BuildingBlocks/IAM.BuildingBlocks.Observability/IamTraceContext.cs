using System.Diagnostics;

namespace IAM.BuildingBlocks.Observability;

/// <summary>
/// The trace context of every host (DL-116, DL-123). A trace id is the correlation id audit records carry and the audit trace follows,
/// so nobody outside chooses it and it never leaves the platform's own hosts: inbound <c>traceparent</c>, <c>tracestate</c> and
/// <c>baggage</c> headers are ignored, and outbound HTTP calls (the identity provider today, connectors and target systems later)
/// carry none. Inside the platform the id travels in the message envelope, never in headers.
/// </summary>
public sealed class IamTraceContext : DistributedContextPropagator
{
    /// <summary>The one instance every host uses.</summary>
    public static readonly IamTraceContext Instance = new();

    private IamTraceContext()
    {
    }

    /// <summary>
    /// The trace context headers .NET reads or writes (W3C and the older hierarchical ones). Named here so a proxy removes them from
    /// what it forwards (DL-123(h)): with nothing to inject, a copied caller header would otherwise pass through unchanged.
    /// </summary>
    public static readonly IReadOnlyList<string> TraceHeaders = ["traceparent", "tracestate", "baggage", "Request-Id", "Correlation-Context"];

    /// <summary>The headers this context owns; it still reads and writes none of them.</summary>
    public override IReadOnlyCollection<string> Fields => TraceHeaders;

    public override void Inject(Activity? activity, object? carrier, PropagatorSetterCallback? setter)
    {
        // Nothing leaves: no traceparent, tracestate or baggage on outbound calls.
    }

    public override void ExtractTraceIdAndState(object? carrier, PropagatorGetterCallback? getter, out string? traceId, out string? traceState)
    {
        traceId = null;
        traceState = null;
    }

    public override IEnumerable<KeyValuePair<string, string?>>? ExtractBaggage(object? carrier, PropagatorGetterCallback? getter) => null;
}
