using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace IAM.BuildingBlocks.Abstractions.Diagnostics;

/// <summary>
/// The platform's own trace and metric sources (DL-123). Plain .NET types, so any layer may use them without a package; the
/// OpenTelemetry SDK that exports them lives only in the hosts (<c>IAM.BuildingBlocks.Observability</c>). Nothing recorded here may
/// carry a sign-in id, a person's details, a reason, a secret or free text: names, codes, counts and bounded enum values only.
/// </summary>
public static class IamDiagnostics
{
    /// <summary>The name of the platform's activity source and meter.</summary>
    public const string Name = "IAM";

    /// <summary>Activities for work the platform starts itself: handling a message, publishing one, running stored work.</summary>
    public static readonly ActivitySource Source = new(Name);

    /// <summary>The platform's own metrics.</summary>
    public static readonly Meter Meter = new(Name);
}
