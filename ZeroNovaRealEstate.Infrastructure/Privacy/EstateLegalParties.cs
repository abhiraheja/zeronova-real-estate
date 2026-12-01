using MongoDB.Bson;
using MongoDB.Driver;
using ZeroNovaRealEstate.Domain.Documents;
using ZeroNovaRealEstate.Infrastructure.Repositories.Base;

namespace ZeroNovaRealEstate.Infrastructure.Privacy;

/// <summary>
/// Which parties are on a legal record: a deal (seller, buyer, or payer of a payment), a tenancy (landlord, tenant), a
/// brokerage bill, or a live property's owners or ownership history. The same rule as the staff delete
/// (<c>EstateLegalRecords</c>, PS-2.4), read straight from the database so the purge (<see cref="DeletedRowsPurge"/>) and
/// the privacy erase (<see cref="EstateEraser"/>) agree on it. Deals, tenancies and bills count even when hidden: nothing
/// may take a person off one.
/// </summary>
public static class EstateLegalParties
{
    /// <summary>Ids per query: Mongo takes big <c>$in</c> lists, but not unbounded ones.</summary>
    private const int Chunk = 500;

    private static readonly FilterDefinitionBuilder<BsonDocument> F = Builders<BsonDocument>.Filter;

    /// <summary>The records and the elements that hold a party id.</summary>
    private static readonly (Type Document, string[] Paths, bool LiveOnly)[] Records =
    [
        (typeof(DealDocument), ["sellerIds", "buyerIds", "payments.payerId"], false),
        (typeof(TenancyDocument), ["landlordIds", "tenantIds"], false),
        (typeof(BrokerageDocument), ["partyId"], false),
        (typeof(PropertyDocument), ["owners.partyId", "history.fromIds", "history.toIds"], true),
    ];

    /// <summary>The parties among <paramref name="ids"/> on a legal record.</summary>
    /// <param name="database">The service's database.</param>
    /// <param name="ids">Party ids.</param>
    /// <param name="companyId">Only that company's records (the erase); null for every company (the purge, by ids that are unique anyway).</param>
    /// <param name="ct">Cancellation.</param>
    public static async Task<HashSet<string>> FindAsync(IMongoDatabase database, IReadOnlyCollection<string> ids, string? companyId, CancellationToken ct)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var chunk in ids.Distinct().Chunk(Chunk))
        {
            var wanted = chunk.ToHashSet(StringComparer.Ordinal);
            foreach (var (document, paths, liveOnly) in Records)
            {
                var collection = database.GetCollection<BsonDocument>(MongoCollectionNames.For(document));
                foreach (var path in paths)
                {
                    var filter = F.In(path, chunk);
                    if (companyId is not null) filter &= F.Eq("companyId", companyId);
                    if (liveOnly) filter &= F.Ne("isDeleted", true);
                    // Distinct on an array element gives its items, so a deal with three buyers gives three ids.
                    using var values = await collection.DistinctAsync<BsonValue>(path, filter, cancellationToken: ct);
                    foreach (var value in await values.ToListAsync(ct))
                        if (value is BsonString text && wanted.Contains(text.Value))
                            found.Add(text.Value);
                }
            }
        }
        return found;
    }
}
