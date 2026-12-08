using Microsoft.Extensions.Configuration;

namespace IAM.BuildingBlocks.Observability;

/// <summary>
/// Where a host sends traces and metrics (DL-123), from the <c>Telemetry</c> section. Off unless <c>Telemetry:OtlpEndpoint</c> is set.
/// The endpoint must name a host on <c>Telemetry:AllowedHosts</c> (default: loopback only), carry no user name, password, query or
/// fragment, and use http or https; anything else stops the host at startup, without echoing the value (it could hold a credential).
/// </summary>
public sealed record TelemetrySettings(Uri? OtlpEndpoint, TimeSpan ExportTimeout)
{
    public const string Section = "Telemetry";

    /// <summary>At most this many allowed hosts.</summary>
    public const int MaxAllowedHosts = 10;

    private static readonly string[] LoopbackHosts = ["localhost", "127.0.0.1", "[::1]"];

    /// <summary>Whether anything is exported.</summary>
    public bool Enabled => OtlpEndpoint is not null;

    public static TelemetrySettings From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(Section);
        var raw = section["OtlpEndpoint"];
        var timeout = TimeSpan.FromSeconds(ReadSeconds(section["ExportTimeoutSeconds"]));
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new TelemetrySettings(null, timeout);
        }

        var allowed = section.GetSection("AllowedHosts").Get<string[]>() ?? [];
        if (allowed.Length > MaxAllowedHosts || allowed.Any(h => string.IsNullOrWhiteSpace(h) || h.Length > 253))
        {
            throw new InvalidOperationException($"{Section}:AllowedHosts must list at most {MaxAllowedHosts} host names.");
        }

        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var endpoint)
            || endpoint.Scheme is not ("http" or "https")
            || endpoint.UserInfo.Length > 0
            || endpoint.Query.Length > 0
            || endpoint.Fragment.Length > 0
            || endpoint.AbsolutePath != "/")
        {
            throw new InvalidOperationException($"{Section}:OtlpEndpoint must be an http or https address with no user name, password, path, query or fragment.");
        }

        var hosts = LoopbackHosts.Concat(allowed.Select(h => h.Trim()));
        if (!hosts.Any(h => string.Equals(h, endpoint.Host, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"{Section}:OtlpEndpoint names a host that is not on {Section}:AllowedHosts.");
        }

        return new TelemetrySettings(endpoint, timeout);
    }

    private static int ReadSeconds(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return 5;
        }

        return int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds) && seconds is >= 1 and <= 30
            ? seconds
            : throw new InvalidOperationException($"{Section}:ExportTimeoutSeconds must be a whole number from 1 to 30.");
    }
}
