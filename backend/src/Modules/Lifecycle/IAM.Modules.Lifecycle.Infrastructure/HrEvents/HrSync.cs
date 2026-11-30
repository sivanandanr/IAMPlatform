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
public sealed record HrSyncPass(int Read, int Skipped, int Recorded, int Rejected, int Superseded, int Deferred, IReadOnlyDictionary<string, int> Failures)
{
    /// <summary>People Identity anonymised whose employee ids this pass erased from the event log (DL-113).</summary>
    public int Erased { get; init; }
}

/// <summary>
/// One pass of the HR sync (DL-111): reads the source and processes its events oldest first (by when they took effect, then event id),
/// each in its own scope, until <see cref="HrSyncSettings.BatchSize"/> events were decided. Events already decided cost a lookup and
/// nothing else. A failure or a deferral on one event is counted and the pass goes on, but skips that person's later events in this
/// pass, so a later event never overtakes one that is still undecided (DL-111 re-review). With what is left of the batch, it then
/// sweeps received events older than two intervals that the source no longer sends. A source that can't be read throws
/// <see cref="HrSourceUnavailableException"/>: nothing is recorded and nothing is swept. Before anything else, the employee ids of
/// people Identity anonymised are erased (DL-113); if that fails the pass stops, so no event for them is taken in the meantime.
/// </summary>
public sealed class HrSync(IHrSource source, IServiceScopeFactory scopes, HrSyncSettings settings, TimeProvider clock)
{
    public async Task<HrSyncPass> RunOnceAsync(CancellationToken cancellationToken)
    {
        int erased;
        using (var eraseScope = scopes.CreateScope())
        {
            erased = await eraseScope.ServiceProvider.GetRequiredService<IHrEventProcessor>().EraseAnonymisedAsync(source.Source, cancellationToken).ConfigureAwait(false);
        }

        var batch = await source.ReadAsync(cancellationToken).ConfigureAwait(false);
        int recorded = 0, rejected = 0, superseded = 0, deferred = 0;
        var failures = new Dictionary<string, int>(StringComparer.Ordinal);
        var held = new HashSet<string>(StringComparer.Ordinal);
        foreach (var hrEvent in batch.Events.OrderBy(e => e.EffectiveAtUtc ?? DateTimeOffset.MinValue).ThenBy(e => e.SourceEventId, StringComparer.Ordinal))
        {
            if (recorded + rejected + superseded >= settings.BatchSize)
            {
                break;
            }

            if (hrEvent.EmployeeId is { } waiting && held.Contains(waiting))
            {
                deferred++;
                continue;
            }

            HrEventResult? result;
            try
            {
                using var scope = scopes.CreateScope();
                result = await scope.ServiceProvider.GetRequiredService<IHrEventProcessor>().ProcessAsync(batch.Source, hrEvent, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                failures[ex.GetType().Name] = failures.GetValueOrDefault(ex.GetType().Name) + 1;
                result = null;
            }

            switch (result)
            {
                case HrEventResult.Recorded: recorded++; break;
                case HrEventResult.Rejected: rejected++; break;
                case HrEventResult.Superseded: superseded++; break;
                case HrEventResult.Deferred: deferred++; break;
            }

            // An event left undecided (deferred or failed) holds that person's later events until the next pass.
            if (result is null or HrEventResult.Deferred && hrEvent.EmployeeId is { } employee)
            {
                held.Add(employee);
            }
        }

        var left = settings.BatchSize - (recorded + rejected + superseded);
        if (left > 0)
        {
            var stillSent = batch.Events.Select(e => e.SourceEventId).ToHashSet(StringComparer.Ordinal);
            using var scope = scopes.CreateScope();
            var swept = await scope.ServiceProvider.GetRequiredService<IHrEventProcessor>()
                .SweepAsync(batch.Source, stillSent, clock.GetUtcNow() - (2 * settings.Interval), left, cancellationToken).ConfigureAwait(false);
            recorded += swept.Count(r => r == HrEventResult.Recorded);
            rejected += swept.Count(r => r == HrEventResult.Rejected);
            superseded += swept.Count(r => r == HrEventResult.Superseded);
            deferred += swept.Count(r => r == HrEventResult.Deferred);
        }

        return new HrSyncPass(batch.Events.Count, batch.Skipped, recorded, rejected, superseded, deferred, failures) { Erased = erased };
    }
}
