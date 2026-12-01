using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using ZeroNova_Packages.Security;
using ZeroNova_Packages.Security.Mongo;
using ZeroNovaRealEstate.Domain.Documents;
using ZeroNovaRealEstate.Infrastructure.Repositories.Base;
using ZeroNovaRealEstate.Models.Configuration;

namespace ZeroNovaRealEstate.Infrastructure.Security;

/// <summary>
/// Every sealed value this service keeps, and the owner it was sealed for. All three are sealed for the active company
/// (<c>Protect(context.CompanyId, …)</c> in <c>SavePartyHandler</c> and <c>SaveEstateSettingsHandler</c>; the start-up
/// <c>DealerPanSealing</c> uses the row's <c>companyId</c>) and the repositories pin a row to that same company, so the owner
/// is the row's <c>companyId</c>. They are opened the same way (<c>AgreementEngine</c>: <c>Unprotect(companyId, …)</c>).
/// Soft-deleted rows are re-sealed too: they are kept until purged, or as legal records.
/// </summary>
public static class EstateSecretTargets
{
    public static IReadOnlyList<SecretResealTarget> All { get; } =
    [
        SecretResealTarget.ByElement(MongoCollectionNames.For(typeof(PartyDocument)), "aadhaarSealed", "companyId"),
        SecretResealTarget.ByElement(MongoCollectionNames.For(typeof(PartyDocument)), "panSealed", "companyId"),
        SecretResealTarget.ByElement(MongoCollectionNames.For(typeof(EstateSettingsDocument)), "dealerPanSealed", "companyId"),
    ];
}

/// <summary>
/// The re-seal job (PS-5.6): once when the service starts, and only with <c>Encryption:Reseal:Enabled</c>, moves every
/// sealed value of <see cref="EstateSecretTargets"/> to the primary key version with the package's
/// <see cref="MongoSecretResealer"/>. <c>Encryption:Reseal:DryRun</c> (default true) only counts. Logs counts only —
/// never a value, never an owner. Safe on several replicas at once: each write is a compare-and-set on the old value.
/// </summary>
public sealed class SecretResealJob(
    IMongoDatabase database, ISecretProtector protector, SecretResealOptions options, ILogger<SecretResealJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();   // never hold up the start
        try
        {
            await RunAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>One pass over every target. Returns nothing when the job is off or no key is configured.</summary>
    public async Task<IReadOnlyList<SecretResealResult>> RunAsync(CancellationToken ct)
    {
        if (!options.Enabled)
            return [];
        if (!protector.IsConfigured)
        {
            logger.LogWarning("Secret re-seal is enabled but Encryption:Key is not configured; nothing was done.");
            return [];
        }

        var resealer = new MongoSecretResealer(database, protector);
        var results = new List<SecretResealResult>();
        foreach (var target in EstateSecretTargets.All)
        {
            try
            {
                var r = await resealer.ResealAsync(target, options.DryRun, options.BatchSize, ct);
                results.Add(r);
                logger.LogInformation(
                    "Secret re-seal {Collection}.{Element} (dry run: {DryRun}): rows {Rows}, values {Values}, by version {ByVersion}, " +
                    "current {Current}, re-sealed {Resealed}, not sealed {NotSealed}, no owner {NoOwner}, failed {Failed}, " +
                    "conflicts {Conflicts}, all current {AllCurrent}",
                    r.Collection, r.Element, r.DryRun, r.Rows, r.Values, string.Join(", ", r.ByVersion.Select(v => $"v{v.Key}: {v.Value}")),
                    r.Current, r.Resealed, r.NotSealed, r.NoOwner, r.Failed, r.Conflicts, r.AllCurrent);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError("Secret re-seal of {Collection}.{Element} stopped: {Error}", target.Collection, target.Element, ex.GetType().Name);
            }
        }
        return results;
    }
}
