using MongoDB.Bson;
using MongoDB.Driver;
using ZeroNova_Packages.Privacy;

namespace ZeroNovaRealEstate.Infrastructure.Privacy;

/// <summary>
/// Erases a whole company from this service (the company exit, PS-4.4): the package's <see cref="CompanyEraser"/> on
/// <see cref="EstateDataMap.CompanyMap"/>.
/// <list type="bullet">
/// <item><b>Every row</b> whose <c>companyId</c> is the company, in every collection of the map — deals, tenancies,
/// brokerage bills and minimised parties too: the company is leaving and the export window was its chance.</item>
/// <item><b>Every other collection</b> of the database (<see cref="CollectionsAsync"/>), filtered on <c>companyId</c>
/// as well, so a collection added later without a map entry, or an old one, still loses the company's rows. A
/// collection without the element (the messaging outbox and inbox, transport records with a TTL) finds none.</item>
/// <item><b>Files</b> (<see cref="EstateDataMap.CompanyFiles"/>) go first, through <see cref="EstateFileEraser"/>. With
/// files and no file eraser the package throws before writing anything.</item>
/// </list>
/// A dry run writes nothing and deletes no file. Running it again is safe: the second run finds nothing. Only this
/// company is read or written.
/// </summary>
public static class EstateCompanyEraser
{
    public static async Task<CompanyErasureResult> EraseAsync(IMongoDatabase database, IPersonFileEraser? files, string companyId, bool dryRun,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(companyId);
        var extras = await CollectionsAsync(database, ct);
        return await new CompanyEraser(database, EstateDataMap.CompanyMap, files, extras).EraseAsync(companyId, dryRun, ct);
    }

    /// <summary>The database's collections (not views, not <c>system.*</c>), by name.</summary>
    public static async Task<List<string>> CollectionsAsync(IMongoDatabase database, CancellationToken ct)
    {
        var options = new ListCollectionNamesOptions { Filter = new BsonDocument("type", "collection") };
        var names = await (await database.ListCollectionNamesAsync(options, ct)).ToListAsync(ct);
        return names.Where(n => !n.StartsWith("system.", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
    }
}
