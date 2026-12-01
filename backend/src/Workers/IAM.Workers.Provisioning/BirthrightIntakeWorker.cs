using IAM.Modules.Provisioning.Infrastructure.Items;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace IAM.Workers.Provisioning;

/// <summary>
/// Takes due birthright plan items into provisioning every interval (DL-115), each pass in its own scope. A pass that fails is logged
/// with its exception type only and the next pass tries again; nothing is half-taken, as each item is saved in one transaction.
/// </summary>
public sealed partial class BirthrightIntakeWorker(IServiceScopeFactory scopes, BirthrightIntakeSettings settings, TimeProvider clock, ILogger<BirthrightIntakeWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var taken = await scope.ServiceProvider.GetRequiredService<BirthrightIntake>().RunOnceAsync(stoppingToken).ConfigureAwait(false);
                if (taken > 0)
                {
                    LogTaken(logger, taken);
                }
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Birthright intake took {Count} items.")]
    private static partial void LogTaken(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "A birthright intake pass failed ({Error}); the next pass tries again.")]
    private static partial void LogPassFailed(ILogger logger, string error);
}
