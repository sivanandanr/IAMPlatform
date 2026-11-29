using IAM.Modules.Lifecycle.Application.HrEvents;
using Microsoft.Extensions.DependencyInjection;

namespace IAM.Modules.Lifecycle.Infrastructure.HrEvents;

/// <summary>
/// The HR sync settings (DL-111): <c>Lifecycle:HrSync:IntervalSeconds</c> (5 to 3,600, default 60) and <c>BatchSize</c> (1 to 1,000,
/// default 100: the most events one pass decides).
/// </summary>
public sealed record HrSyncSettings(TimeSpan Interval, int BatchSize)
{
    public const string Section = "Lifecycle:HrSync";

    public static HrSyncSettings Create(int? intervalSeconds, int? batchSize)
    {
        var interval = intervalSeconds ?? 60;
        var batch = batchSize ?? 100;
        if (interval is < 5 or > 3600 || batch is < 1 or > 1000)
        {
            throw new InvalidOperationException($"{Section}:IntervalSeconds must be 5 to 3600 and BatchSize 1 to 1000 (DL-111).");
        }

        return new HrSyncSettings(TimeSpan.FromSeconds(interval), batch);
    }
}

/// <summary>What one pass did: counts only, never a value or an employee id.</summary>
public sealed record HrSyncPass(int Read, int Skipped, int Recorded, int Rejected, int Superseded, int Deferred, IReadOnlyDictionary<string, int> Failures);

/// <summary>
/// One pass of the HR sync (DL-111): reads the source and processes its events oldest first (by when they took effect, then event id),
/// each in its own scope, until <see cref="HrSyncSettings.BatchSize"/> events were decided. Events already decided cost a lookup and
/// nothing else. A failure on one event is counted by exception type and the pass goes on: that event stays received and is tried
/// again next pass. A source that can't be read throws <see cref="HrSourceUnavailableException"/>: nothing is recorded.
/// </summary>
public sealed class HrSync(IHrSource source, IServiceScopeFactory scopes, HrSyncSettings settings)
{
    public async Task<HrSyncPass> RunOnceAsync(CancellationToken cancellationToken)
    {
        var batch = await source.ReadAsync(cancellationToken).ConfigureAwait(false);
        int recorded = 0, rejected = 0, superseded = 0, deferred = 0;
        var failures = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var hrEvent in batch.Events.OrderBy(e => e.EffectiveAtUtc ?? DateTimeOffset.MinValue).ThenBy(e => e.SourceEventId, StringComparer.Ordinal))
        {
            if (recorded + rejected + superseded >= settings.BatchSize)
            {
                break;
            }

            HrEventResult result;
            try
            {
                using var scope = scopes.CreateScope();
                result = await scope.ServiceProvider.GetRequiredService<IHrEventProcessor>().ProcessAsync(batch.Source, hrEvent, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                failures[ex.GetType().Name] = failures.GetValueOrDefault(ex.GetType().Name) + 1;
                continue;
            }

            switch (result)
            {
                case HrEventResult.Recorded: recorded++; break;
                case HrEventResult.Rejected: rejected++; break;
                case HrEventResult.Superseded: superseded++; break;
                case HrEventResult.Deferred: deferred++; break;
            }
        }

        return new HrSyncPass(batch.Events.Count, batch.Skipped, recorded, rejected, superseded, deferred, failures);
    }
}
