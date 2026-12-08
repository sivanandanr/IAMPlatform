using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using IAM.BuildingBlocks.Abstractions.Diagnostics;
using IAM.Modules.Provisioning.Application.Items;
using IAM.Modules.Provisioning.Domain.Items;
using Shouldly;

namespace IAM.Persistence.Tests.Parity;

/// <summary>DL-123, on both engines: a provisioning run is counted by its basis and the state it left the item in, and nothing more.</summary>
public sealed partial class RequestItemParityTests
{
    private static readonly string[] RunTagKeys = ["iam.basis", "iam.state"];

    [Fact]
    public async Task AProvisioningRunIsCountedByBasisAndResultingStateOnly()
    {
        var item = await PlannedExistingAsync();
        var seen = new ConcurrentBag<(long Value, Dictionary<string, object?> Tags)>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == IamDiagnostics.Name && instrument.Name == "iam.provisioning.runs")
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) => seen.Add((value, tags.ToArray().ToDictionary(t => t.Key, t => t.Value))));
        listener.Start();

        (await RunAsync(item, new ScriptedTarget(StepStatus.Done))).ShouldBeTrue();
        (await PlannedAsync(item)).Item.State.ShouldBe(ProvisioningState.Succeeded);

        // Other tests may run items meanwhile; this run's measurement is among those seen, and every one carries the two tags only.
        seen.ShouldContain(m => m.Value == 1 && Equals(m.Tags["iam.basis"], "Approval") && Equals(m.Tags["iam.state"], "Succeeded"));
        seen.ShouldAllBe(m => m.Tags.Keys.OrderBy(k => k).SequenceEqual(RunTagKeys));
    }
}
