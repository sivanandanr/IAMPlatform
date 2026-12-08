using Microsoft.Extensions.Configuration;

namespace IAM.BuildingBlocks.Observability;

/// <summary>
/// Where a host sends traces and metrics (DL-123), from the <c>Telemetry</c> section. Off unless <c>Telemetry:OtlpEndpoint</c> is set.
/// The endpoint must name a host on <c>Telemetry:AllowedHosts</c> (default: loopback only), carry no user name, password, query or
/// fragment, and use https (http only on loopback, DL-123(k)); anything else stops the host at startup, without echoing the value (it
/// could hold a credential). The export timeout and OpenTelemetry's disk retry are checked only when telemetry is on.
/// </summary>
public sealed record TelemetrySettings(Uri? OtlpEndpoint, TimeSpan ExportTimeout)
{
    public const string Section = "Telemetry";

    /// <summary>At most this many allowed hosts.</summary>
    public const int MaxAllowedHosts = 10;

    /// <summary>OpenTelemetry's switch that, set to <c>disk</c>, writes unsent telemetry to the temp folder.</summary>
    public const string RetrySetting = "OTEL_DOTNET_EXPERIMENTAL_OTLP_RETRY";

    private static readonly string[] LoopbackHosts = ["localhost", "127.0.0.1", "[::1]"];

    /// <summary>Whether anything is exported.</summary>
    public bool Enabled => OtlpEndpoint is not null;

    /// <summary>
    /// The longest export timeout (DL-123(l)). A host that stops with its collector down waits for one trace export and one metric export,
    /// so at most twice this, inside a container's usual 30-second grace period.
    /// </summary>
    public const int MaxTimeoutSeconds = 10;

    private const int DefaultTimeoutSeconds = 5;

    public static TelemetrySettings From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(Section);
        var raw = section["OtlpEndpoint"];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new TelemetrySettings(null, TimeSpan.FromSeconds(DefaultTimeoutSeconds));
        }

        var timeout = TimeSpan.FromSeconds(ReadSeconds(section["ExportTimeoutSeconds"]));

        // Unsent spans written to disk would keep route templates and correlation ids at rest outside the platform's stores.
        if (string.Equals((configuration[RetrySetting] ?? Environment.GetEnvironmentVariable(RetrySetting))?.Trim(), "disk", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"{RetrySetting}=disk is not allowed: telemetry that can't be sent is dropped, never written to disk.");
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

        var loopback = LoopbackHosts.Any(h => string.Equals(h, endpoint.Host, StringComparison.OrdinalIgnoreCase));
        if (!loopback && !allowed.Any(h => string.Equals(h.Trim(), endpoint.Host, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"{Section}:OtlpEndpoint names a host that is not on {Section}:AllowedHosts.");
        }

        // Off the machine, trace ids (the audit correlation ids) and any collector credential travel only over TLS.
        if (!loopback && endpoint.Scheme != "https")
        {
            throw new InvalidOperationException($"{Section}:OtlpEndpoint must use https unless the collector is on this machine.");
        }

        return new TelemetrySettings(endpoint, timeout);
    }

    private static int ReadSeconds(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return DefaultTimeoutSeconds;
        }

        return int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds) && seconds is >= 1 and <= MaxTimeoutSeconds
            ? seconds
            : throw new InvalidOperationException($"{Section}:ExportTimeoutSeconds must be a whole number from 1 to {MaxTimeoutSeconds}.");
    }
}
