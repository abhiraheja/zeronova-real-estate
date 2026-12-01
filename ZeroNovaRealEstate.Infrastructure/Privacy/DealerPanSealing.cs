using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using ZeroNova_Packages.Security;
using ZeroNovaRealEstate.Domain.Documents;
using ZeroNovaRealEstate.Infrastructure.Repositories.Base;

namespace ZeroNovaRealEstate.Infrastructure.Privacy;

/// <summary>What one sealing run did: PANs sealed, and PANs left in clear (no key, no company, or not a PAN).</summary>
public sealed record DealerPanSealingResult(int Sealed, int Left);

/// <summary>
/// PS-5.9: seals the dealer's own PAN saved in clear before it was sealed (<c>re_settings.dealerPan</c>) into
/// <c>dealerPanSealed</c> with the company's key, keeps its last 4 in <c>dealerPanLast4</c>, and removes the clear value.
/// <list type="bullet">
/// <item><b>Zero data loss:</b> the sealed value is opened again and compared before anything is written; the update
/// matches the row only while it still holds that same clear PAN, so a save in between is never overwritten.</item>
/// <item><b>Idempotent:</b> only rows with a clear PAN are touched; a second run finds none. Every replica may run it at
/// once: one update wins, the others match nothing.</item>
/// <item><b>No key</b> (Encryption:Key missing or a placeholder): nothing changes; the count is logged, and the next start
/// with the key seals them. A value that is not a PAN (it was validated on save, so none is expected) is left in clear
/// and counted, never lost.</item>
/// </list>
/// The GSTIN stays in clear: it is a public business number printed on every bill. Logs carry counts and ids only.
/// </summary>
public sealed class DealerPanSealing(IMongoDatabase database, ISecretProtector secrets, ILogger<DealerPanSealing> logger)
{
    private const string Plain = "dealerPan";
    private const string Sealed = "dealerPanSealed";
    private const string Last4 = "dealerPanLast4";
    private const string Company = "companyId";

    private static readonly FilterDefinitionBuilder<BsonDocument> F = Builders<BsonDocument>.Filter;

    public async Task<DealerPanSealingResult> RunOnceAsync(CancellationToken ct)
    {
        var settings = database.GetCollection<BsonDocument>(MongoCollectionNames.For(typeof(EstateSettingsDocument)));
        var waiting = F.Type(Plain, BsonType.String);
        if (!secrets.IsConfigured)
        {
            var count = (int)await settings.CountDocumentsAsync(waiting, cancellationToken: ct);
            if (count > 0)
                logger.LogWarning("Dealer PAN sealing: {Count} PANs stay in clear until Encryption:Key is set.", count);
            return new DealerPanSealingResult(0, count);
        }

        var (done, left) = (0, 0);
        var rows = await settings.Find(waiting).Project(Builders<BsonDocument>.Projection.Include(Company).Include(Plain)).ToListAsync(ct);
        foreach (var row in rows)
        {
            var id = row["_id"];
            var original = row[Plain].AsString;
            var pan = original.Trim().ToUpperInvariant();
            var company = row.GetValue(Company, BsonNull.Value) is { IsString: true } c && c.AsString.Length > 0 ? c.AsString : null;
            var update = pan.Length == 0
                ? Builders<BsonDocument>.Update.Unset(Plain)   // an empty value holds nothing to keep
                : company is not null && pan.Length == 10 && Seal(company, pan) is { } sealedPan
                    ? Builders<BsonDocument>.Update.Set(Sealed, sealedPan).Set(Last4, pan[^4..]).Unset(Plain)
                    : null;
            if (update is null)
            {
                left++;
                logger.LogWarning("Dealer PAN sealing: settings {SettingsId} left in clear (no company or not a PAN).", id.ToString());
                continue;
            }
            var result = await settings.UpdateOneAsync(F.Eq("_id", id) & F.Eq(Plain, original), update, cancellationToken: ct);
            if (result.ModifiedCount > 0 && pan.Length > 0)
                done++;
        }
        if (done > 0 || left > 0)
            logger.LogInformation("Dealer PAN sealing: {Sealed} sealed, {Left} left in clear.", done, left);
        return new DealerPanSealingResult(done, left);
    }

    /// <summary>The sealed PAN, only when it opens back to the same PAN; else null (left in clear).</summary>
    private string? Seal(string company, string pan)
    {
        try
        {
            var sealedPan = secrets.Protect(company, pan);
            return secrets.Unprotect(company, sealedPan) == pan ? sealedPan : null;
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }
}

/// <summary>Runs <see cref="DealerPanSealing"/> once at start-up, in the background (a failure is logged, never fatal).</summary>
public sealed class DealerPanSealingJob(IServiceScopeFactory scopes, ILogger<DealerPanSealingJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<DealerPanSealing>().RunOnceAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Dealer PAN sealing failed; it runs again at the next start.");
        }
    }
}
