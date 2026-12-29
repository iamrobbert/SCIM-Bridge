using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ScimBridge.Core.Inbound;

/// <summary>
/// Runs the import on the configured cron schedule. Runs never overlap: one that comes due while another is
/// still going is skipped. Each replica runs its own schedule, so set the schedule on one replica only.
/// </summary>
internal sealed class InboundScheduler(
    InboundRunner runner, IOptions<InboundOptions> options, TimeProvider clock, ILogger<InboundScheduler> logger) : BackgroundService
{
    // Task.Delay takes at most about 49 days.
    private static readonly TimeSpan LongestDelay = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var cron = options.Value.ParseSchedule();
        var zone = options.Value.ParseTimeZone();

        while (cron.GetNextOccurrence(clock.GetUtcNow(), zone) is { } next)
        {
            logger.LogInformation("Next import at {Next}", next);
            for (var left = next - clock.GetUtcNow(); left > TimeSpan.Zero; left = next - clock.GetUtcNow())
            {
                await Task.Delay(left < LongestDelay ? left : LongestDelay, clock, stoppingToken);
            }

            await runner.RunAsync(stoppingToken);

            if (cron.GetNextOccurrence(next, zone) is { } missed && missed <= clock.GetUtcNow())
            {
                logger.LogWarning("Skipped the import of {Missed}: the previous one was still running", missed);
            }
        }
    }
}
