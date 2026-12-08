using System.Diagnostics;
using OpenTelemetry;

namespace IAM.BuildingBlocks.Observability;

/// <summary>
/// Keeps only listed attribute names on every exported span (DL-123, CLAUDE.md rule 9). A request's raw path, query, client address,
/// server address and headers are dropped, so a sign-in id, person id or token in a URL never leaves the host; the route template stays.
/// A span's status description (which can hold an exception message) is dropped too. The collector's own filter is a second layer.
/// <para>Span events and links can't be edited, and an exception event holds the exception's message, so a span carrying either is not
/// exported at all (DL-123(k)): it is marked not recorded, which the export processor after this one skips.</para>
/// </summary>
public sealed class TelemetryAttributeFilter : BaseProcessor<Activity>
{
    /// <summary>The attribute names a span may keep.</summary>
    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.Ordinal)
    {
        "http.request.method",
        "http.route",
        "http.response.status_code",
        "error.type",
        "url.scheme",
        "network.protocol.version",
    };

    public override void OnEnd(Activity data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Events.Any() || data.Links.Any())
        {
            data.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
            return;
        }
        foreach (var name in data.TagObjects.Select(t => t.Key).Where(k => !Allowed.Contains(k)).ToList())
        {
            data.SetTag(name, null);
        }

        if (data.StatusDescription is not null)
        {
            data.SetStatus(data.Status);
        }

        // A server request's name says its method and route template, never its path.
        if (data.Kind == ActivityKind.Server)
        {
            var method = data.GetTagItem("http.request.method") as string ?? "HTTP";
            data.DisplayName = data.GetTagItem("http.route") is string route ? $"{method} {route}" : method;
        }
    }
}
