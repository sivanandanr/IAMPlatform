using IAM.Modules.Lifecycle.Application.HrEvents;
using IAM.Modules.Lifecycle.Infrastructure.HrEvents;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace IAM.Workers.Lifecycle;

/// <summary>
/// Runs an HR sync pass every interval (DL-111). Logs counts and codes only: never an employee id, a name or an attribute value. A pass
/// that fails is logged with its exception type or the source's code, and the next pass tries again.
/// </summary>
public sealed partial class HrSyncWorker(HrSync sync, HrSyncSettings settings, TimeProvider clock, ILogger<HrSyncWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var pass = await sync.RunOnceAsync(stoppingToken).ConfigureAwait(false);
                if (pass.Recorded + pass.Rejected + pass.Superseded + pass.Deferred + pass.Skipped + pass.Failures.Count > 0 && logger.IsEnabled(LogLevel.Information))
                {
                    var failures = string.Join(',', pass.Failures.Select(f => $"{f.Key}={f.Value}"));
                    LogPass(logger, pass.Read, pass.Recorded, pass.Rejected, pass.Superseded, pass.Deferred, pass.Skipped, failures);
                }
            }
            catch (HrSourceUnavailableException ex)
            {
                LogSourceUnavailable(logger, ex.Message);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                LogPassFailed(logger, ex.GetType().Name);
            }

            try
            {
                await Task.Delay(settings.Interval, clock, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "HR sync read {Read} events: {Recorded} recorded, {Rejected} refused, {Superseded} superseded, {Deferred} deferred, {Skipped} skipped; failures {Failures}.")]
    private static partial void LogPass(ILogger logger, int read, int recorded, int rejected, int superseded, int deferred, int skipped, string failures);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The HR source couldn't be read ({Code}); nothing was recorded, the next pass tries again.")]
    private static partial void LogSourceUnavailable(ILogger logger, string code);

    [LoggerMessage(Level = LogLevel.Error, Message = "An HR sync pass failed ({Error}); the next pass tries again.")]
    private static partial void LogPassFailed(ILogger logger, string error);
}
