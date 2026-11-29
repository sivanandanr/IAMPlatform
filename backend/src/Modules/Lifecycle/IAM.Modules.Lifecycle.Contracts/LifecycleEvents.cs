using IAM.BuildingBlocks.Abstractions.Messaging;

namespace IAM.Modules.Lifecycle.Contracts;

public static class LifecycleEvents
{
    public const string Source = "lifecycle";
}

/// <summary>
/// A joiner from the HR source was recorded in Identity (DL-111): which event and which person. It carries no attribute value and no
/// employee id: a consumer reads the person from Identity's directory. Slice 10.3 plans the joiner's access from it; nothing consumes
/// it before then.
/// </summary>
public sealed record JoinerRecorded(Guid HrEventId, Guid PersonId, string Source, string SourceEventId, DateOnly StartDate, DateTimeOffset EffectiveAtUtc) : IIntegrationEvent
{
    public static string MessageType => "lifecycle.joiner.recorded";

    public static int SchemaVersion => 1;
}
