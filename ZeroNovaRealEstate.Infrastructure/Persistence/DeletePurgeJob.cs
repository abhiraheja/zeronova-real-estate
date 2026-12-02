using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ZeroNovaRealEstate.Infrastructure.Privacy;
using ZeroNovaRealEstate.Models.Configuration;

namespace ZeroNovaRealEstate.Infrastructure.Persistence;

/// <summary>
/// Once a day (and at start): rows staff deleted more than <c>DeletePurge:Days</c> ago are removed for good
/// (<see cref="DeletedRowsPurge"/>). Off with <c>DeletePurge:Enabled</c> = false; with <c>DeletePurge:ReportOnly</c> = true it
/// runs but removes nothing and logs the counts it would remove. Every replica runs it, as the other jobs
/// here: the purge is idempotent, so a second run at the same moment finds nothing left.
/// </summary>
public sealed class DeletePurgeJob(IServiceScopeFactory scopes, DeletePurgeOptions options, ILogger<DeletePurgeJob> logger) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            logger.LogInformation("Delete purge is off (DeletePurge:Enabled = false); deleted rows stay until it is on.");
            return;
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<DeletedRowsPurge>().RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "The delete purge failed; trying again tomorrow.");
            }
            await Task.Delay(Every, stoppingToken).ContinueWith(_ => { }, CancellationToken.None);
        }
    }
}
