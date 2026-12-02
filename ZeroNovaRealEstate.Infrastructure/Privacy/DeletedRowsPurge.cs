using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using ZeroNovaRealEstate.Domain.Base;
using ZeroNovaRealEstate.Domain.Documents;
using ZeroNovaRealEstate.Infrastructure.Repositories.Base;
using ZeroNovaRealEstate.Models.Configuration;

namespace ZeroNovaRealEstate.Infrastructure.Privacy;

/// <summary>
/// What one purge removed, kept, and left alone. With <see cref="ReportOnly"/> the counts are what it would have removed
/// (nothing was).
/// </summary>
public sealed record DeletePurgeReport(
    DateTime Cutoff,
    long Parties,
    long Requirements,
    long Matches,
    long Shares,
    long Visits,
    long Enquiries,
    long KeptOnLegalRecord,
    long Undated,
    bool ReportOnly = false);

/// <summary>
/// PS-2.4's purge, once a day, across companies (a job: no caller). Parties, requirements, visits and enquiries that staff
/// deleted more than <see cref="DeletePurgeOptions.Days"/> ago (<c>deletedAt</c>) are removed for good; a requirement takes
/// its matches and share links with it. Nothing else is touched:
/// <list type="bullet">
/// <item>a row deleted before dates were kept (no <c>deletedAt</c>) is only counted in the log line;</item>
/// <item>a person still on a deal, tenancy, brokerage bill, ownership history or as an owner, and a requirement a deal was
/// made from, stay (the delete refuses those; checked again here, because a purge cannot be undone);</item>
/// <item>each delete asks again for <c>isDeleted</c> and the day, so a row restored a moment ago stays.</item>
/// </list>
/// Running it twice, or on two replicas at once, is safe: the second run finds nothing left to remove. Ids only in the
/// log, never a name or phone. With <see cref="DeletePurgeOptions.ReportOnly"/> it removes nothing and logs one line of
/// counts: what is past the window and would go, per collection, and the undated rows.
/// </summary>
public sealed class DeletedRowsPurge(IMongoDatabase database, DeletePurgeOptions options, TimeProvider clock, ILogger<DeletedRowsPurge> logger)
{
    /// <summary>Ids per query: Mongo takes big <c>$in</c> lists, but not unbounded ones.</summary>
    private const int Chunk = 500;

    public async Task<DeletePurgeReport> RunOnceAsync(CancellationToken ct)
    {
        var cutoff = clock.GetUtcNow().UtcDateTime.AddDays(-options.KeepDays);

        var dueParties = await DueIdsAsync<PartyDocument>(cutoff, ct);
        var keptParties = await EstateLegalParties.FindAsync(database, dueParties, companyId: null, ct);
        if (options.ReportOnly)
            return await ReportAsync(cutoff, dueParties.Except(keptParties).ToList(), keptParties.Count, ct);
        var parties = await DeleteDueAsync<PartyDocument>(dueParties.Except(keptParties).ToList(), cutoff, ct);

        var dueRequirements = await DueIdsAsync<RequirementDocument>(cutoff, ct);
        var keptRequirements = await RequirementsOnDealsAsync(dueRequirements, ct);
        var purge = dueRequirements.Except(keptRequirements).ToList();
        var requirements = await DeleteDueAsync<RequirementDocument>(purge, cutoff, ct);
        // Their matches and share links go with them — only those of a requirement really gone (one restored meanwhile keeps its own).
        var gone = purge.Except(await ExistingAsync<RequirementDocument>(purge, ct)).ToList();
        var matches = await DeleteWhereInAsync<MatchDocument>("requirementId", gone, ct);
        var shares = await DeleteWhereInAsync<ShareDocument>("requirementId", gone, ct);

        var visits = await DeleteDueAsync<VisitDocument>(await DueIdsAsync<VisitDocument>(cutoff, ct), cutoff, ct);
        var enquiries = await DeleteDueAsync<EnquiryDocument>(await DueIdsAsync<EnquiryDocument>(cutoff, ct), cutoff, ct);

        var undated = await UndatedTotalAsync(ct);

        var report = new DeletePurgeReport(cutoff, parties, requirements, matches, shares, visits, enquiries, keptParties.Count + keptRequirements.Count, undated);
        logger.LogInformation(
            "Delete purge (deleted before {Cutoff:O}): removed {Parties} parties, {Requirements} requirements with {Matches} matches and {Shares} share links, "
            + "{Visits} visits and {Enquiries} enquiries; kept {Kept} still on a legal record; left alone {Undated} rows deleted before dates were kept.",
            cutoff, parties, requirements, matches, shares, visits, enquiries, report.KeptOnLegalRecord, undated);
        foreach (var id in keptParties)
            logger.LogWarning("Delete purge: deleted party {PartyId} is still on a legal record; kept.", id);
        foreach (var id in keptRequirements)
            logger.LogWarning("Delete purge: deleted requirement {RequirementId} is on a deal; kept.", id);
        return report;
    }

    /// <summary>Report only: counts what the purge would remove, removes nothing, logs one line of counts (no ids).</summary>
    private async Task<DeletePurgeReport> ReportAsync(DateTime cutoff, List<string> parties, int keptParties, CancellationToken ct)
    {
        var dueRequirements = await DueIdsAsync<RequirementDocument>(cutoff, ct);
        var keptRequirements = await RequirementsOnDealsAsync(dueRequirements, ct);
        var requirements = dueRequirements.Except(keptRequirements).ToList();
        var matches = await CountWhereInAsync<MatchDocument>("requirementId", requirements, ct);
        var shares = await CountWhereInAsync<ShareDocument>("requirementId", requirements, ct);
        var visits = await Of<VisitDocument>().CountDocumentsAsync(Due<VisitDocument>(cutoff), cancellationToken: ct);
        var enquiries = await Of<EnquiryDocument>().CountDocumentsAsync(Due<EnquiryDocument>(cutoff), cancellationToken: ct);
        var undated = await UndatedTotalAsync(ct);

        var report = new DeletePurgeReport(cutoff, parties.Count, requirements.Count, matches, shares, visits, enquiries,
            keptParties + keptRequirements.Count, undated, ReportOnly: true);
        logger.LogInformation(
            "Delete purge REPORT ONLY (DeletePurge:ReportOnly = true), nothing removed. Past {Days} days (deleted before {Cutoff:O}), would remove: "
            + "re_parties {Parties}, re_requirements {Requirements}, re_matches {Matches}, re_shares {Shares}, re_visits {Visits}, re_enquiries {Enquiries}; "
            + "would keep {Kept} still on a legal record; {Undated} rows deleted before dates were kept are left alone.",
            options.KeepDays, cutoff, report.Parties, report.Requirements, matches, shares, visits, enquiries, report.KeptOnLegalRecord, undated);
        return report;
    }

    private async Task<long> UndatedTotalAsync(CancellationToken ct) =>
        await UndatedAsync<PartyDocument>(ct) + await UndatedAsync<RequirementDocument>(ct) + await UndatedAsync<MatchDocument>(ct)
        + await UndatedAsync<ShareDocument>(ct) + await UndatedAsync<VisitDocument>(ct) + await UndatedAsync<EnquiryDocument>(ct);

    private async Task<long> CountWhereInAsync<T>(string element, IReadOnlyList<string> values, CancellationToken ct)
    {
        long count = 0;
        foreach (var chunk in values.Chunk(Chunk))
            count += await Of<T>().CountDocumentsAsync(Builders<T>.Filter.In(element, chunk), cancellationToken: ct);
        return count;
    }

    private IMongoCollection<T> Of<T>() => database.GetCollection<T>(MongoCollectionNames.For(typeof(T)));

    private static FilterDefinition<T> Due<T>(DateTime cutoff) where T : DocumentBase =>
        Builders<T>.Filter.Eq(d => d.IsDeleted, true) & Builders<T>.Filter.Lte(d => d.DeletedAt, cutoff);

    private async Task<List<string>> DueIdsAsync<T>(DateTime cutoff, CancellationToken ct) where T : DocumentBase =>
        await Of<T>().Find(Due<T>(cutoff)).Project(d => d.Id).ToListAsync(ct);

    /// <summary>Removes the rows with these ids that are still deleted and due (a restore since the read keeps its row).</summary>
    private async Task<long> DeleteDueAsync<T>(IReadOnlyList<string> ids, DateTime cutoff, CancellationToken ct) where T : DocumentBase
    {
        long removed = 0;
        foreach (var chunk in ids.Chunk(Chunk))
            removed += (await Of<T>().DeleteManyAsync(Due<T>(cutoff) & Builders<T>.Filter.In(d => d.Id, chunk), ct)).DeletedCount;
        return removed;
    }

    private async Task<long> DeleteWhereInAsync<T>(string element, IReadOnlyList<string> values, CancellationToken ct)
    {
        long removed = 0;
        foreach (var chunk in values.Chunk(Chunk))
            removed += (await Of<T>().DeleteManyAsync(Builders<T>.Filter.In(element, chunk), ct)).DeletedCount;
        return removed;
    }

    private async Task<List<string>> ExistingAsync<T>(IReadOnlyList<string> ids, CancellationToken ct) where T : DocumentBase
    {
        var found = new List<string>();
        foreach (var chunk in ids.Chunk(Chunk))
            found.AddRange(await Of<T>().Find(Builders<T>.Filter.In(d => d.Id, chunk)).Project(d => d.Id).ToListAsync(ct));
        return found;
    }

    /// <summary>Deleted before dates were kept: counted, never touched.</summary>
    private Task<long> UndatedAsync<T>(CancellationToken ct) where T : DocumentBase =>
        Of<T>().CountDocumentsAsync(Builders<T>.Filter.Eq(d => d.IsDeleted, true) & Builders<T>.Filter.Eq(d => d.DeletedAt, null), cancellationToken: ct);

    private async Task<HashSet<string>> RequirementsOnDealsAsync(IReadOnlyList<string> ids, CancellationToken ct)
    {
        var kept = new HashSet<string>();
        foreach (var chunk in ids.Chunk(Chunk))
            kept.UnionWith((await Of<DealDocument>().Find(Builders<DealDocument>.Filter.In("requirementId", chunk)).Project(d => d.RequirementId).ToListAsync(ct))
                .OfType<string>());
        return kept;
    }
}
