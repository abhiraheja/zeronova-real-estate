using MongoDB.Bson;
using MongoDB.Driver;
using ZeroNova_Packages.Privacy;

namespace ZeroNovaRealEstate.Infrastructure.Privacy;

/// <summary>
/// Erases a person from this service (PS-3.2, zeronova-core docs/privacy-requests.md "Erase requests"): the rows the
/// export shows (<see cref="EstateDataMap"/>), each by its erase action, with the package's <see cref="PersonEraser"/>.
/// <para>
/// The package applies one action per source, but a party has two: a party on a legal record (a deal, tenancy, brokerage
/// bill, or a property's owners or ownership history; <see cref="EstateLegalParties"/>) must stay for the agreement, so it is
/// minimised; any other party is deleted. So the eraser:
/// </para>
/// <list type="number">
/// <item>resolves the person's keys as the export does, and finds their party rows (by id, phone, WhatsApp or email), with
/// the phones those rows hold;</item>
/// <item>splits the party ids into those on a legal record and the rest;</item>
/// <item>erases everything but the parties (<see cref="EstateDataMap.EraseMap"/>): requirements, matches, share links,
/// visits, enquiries and customer summaries are deleted; deals, tenancies, brokerage bills and properties are kept with
/// their reason;</item>
/// <item>takes the person's phones out of properties' owners' phones (<see cref="EstateDataMap.OwnerPhonesMap"/>);</item>
/// <item>minimises the legal-record parties and deletes the others, by id (<see cref="EstateDataMap.LegalPartiesMap"/>,
/// <see cref="EstateDataMap.OtherPartiesMap"/>). The parties go last: they are how a retry after a failure finds the rest.</item>
/// </list>
/// A dry run writes nothing and gives the same counts. Running it again is safe: deleted rows are gone and a minimised
/// party is not found again (its phone and email are gone; by id it no longer needs anything). Only this company is
/// read or written. No files: property photos and papers are the dealer's, not the person's.
/// </summary>
public static class EstateEraser
{
    private static readonly FilterDefinitionBuilder<BsonDocument> F = Builders<BsonDocument>.Filter;

    public static async Task<PersonErasureResult> EraseAsync(IMongoDatabase database, string companyId, PersonKeys who, bool dryRun, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(companyId);
        ArgumentNullException.ThrowIfNull(who);

        var keys = await PersonDataReader.ResolveAsync(database, EstateDataMap.Map, companyId, who, ct);
        var (partyIds, partyPhones) = await PartiesAsync(database, companyId, keys, ct);
        var legal = await EstateLegalParties.FindAsync(database, partyIds, companyId, ct);
        var others = partyIds.Where(id => !legal.Contains(id)).ToList();

        var rest = await new PersonEraser(database, EstateDataMap.EraseMap).EraseAsync(companyId, keys, dryRun, ct);
        var ownerPhones = await new PersonEraser(database, EstateDataMap.OwnerPhonesMap)
            .EraseAsync(companyId, PersonKeys.Of(phones: keys.Phones.Concat(partyPhones)), dryRun, ct);
        var minimised = await new PersonEraser(database, EstateDataMap.LegalPartiesMap).EraseAsync(companyId, PersonKeys.Of(ids: legal), dryRun, ct);
        var deleted = await new PersonEraser(database, EstateDataMap.OtherPartiesMap).EraseAsync(companyId, PersonKeys.Of(ids: others), dryRun, ct);

        return new PersonErasureResult(EstateDataMap.Map.Service,
            [.. minimised.Collections, .. deleted.Collections, .. rest.Collections, .. ownerPhones.Collections])
        {
            DryRun = dryRun,
            FilesErased = 0,
        };
    }

    /// <summary>The person's party rows in the company (as the export finds them), and the phones and WhatsApp numbers they hold.</summary>
    private static async Task<(List<string> Ids, List<string> Phones)> PartiesAsync(IMongoDatabase database, string companyId, PersonKeys keys, CancellationToken ct)
    {
        var matches = EstateDataMap.PartiesSource.Matches.Select(m => m.Filter(keys)).OfType<FilterDefinition<BsonDocument>>().ToList();
        if (matches.Count == 0) return ([], []);
        var rows = await database.GetCollection<BsonDocument>(EstateDataMap.Parties)
            .Find(F.And(F.Eq(EstateDataMap.Map.TenantElement, companyId), F.Or(matches)))
            .Project(Builders<BsonDocument>.Projection.Include("_id").Include("phone").Include("whatsApp"))
            .ToListAsync(ct);
        var ids = rows.Select(r => r["_id"].ToString()!).Distinct().ToList();
        var phones = rows.SelectMany(r => new[] { "phone", "whatsApp" }.Select(e => r.GetValue(e, BsonNull.Value)))
            .OfType<BsonString>().Select(p => p.Value).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().ToList();
        return (ids, phones);
    }
}
