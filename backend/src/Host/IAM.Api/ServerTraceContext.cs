using System.Diagnostics;

namespace IAM.Api;

/// <summary>
/// The API's trace context (DL-116): a request's trace id is the correlation id its audit records carry (<c>MessageCorrelation</c>), and
/// the audit trace follows it, so a caller must not choose it. Inbound <c>traceparent</c>, <c>tracestate</c> and <c>baggage</c> headers are
/// ignored and every request starts its own trace; outbound calls still carry the API's trace as usual.
/// </summary>
public sealed class ServerTraceContext : DistributedContextPropagator
{
    private readonly DistributedContextPropagator _outbound = CreateDefaultPropagator();

    public override IReadOnlyCollection<string> Fields => _outbound.Fields;

    public override void Inject(Activity? activity, object? carrier, PropagatorSetterCallback? setter) => _outbound.Inject(activity, carrier, setter);

    public override void ExtractTraceIdAndState(object? carrier, PropagatorGetterCallback? getter, out string? traceId, out string? traceState)
    {
        traceId = null;
        traceState = null;
    }

    public override IEnumerable<KeyValuePair<string, string?>>? ExtractBaggage(object? carrier, PropagatorGetterCallback? getter) => null;
}
