using MongoDB.Driver;
using ZeroNova_Packages.Messaging.Mongo;
using ZeroNovaRealEstate.Application.Interfaces;
using ZeroNovaRealEstate.Domain.Documents;
using ZeroNovaRealEstate.Infrastructure.Repositories.Base;
using ZeroNovaRealEstate.Models.Properties;
using ZeroNovaRealEstate.Models.Requirements;

namespace ZeroNovaRealEstate.Infrastructure.Repositories;

public sealed class PropertyRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<PropertyDocument>(database, context), IPropertyRepository
{
    // Deliberately across companies — see the interface. Holds are few and short.
    public async Task<IReadOnlyList<PropertyDocument>> HoldsEndedAsync(string today, int take, CancellationToken ct = default) =>
        await Collection.Find(p => p.Status == PropertyStatus.OnHold && !p.IsDeleted && p.HoldUntil != null && p.HoldUntil.CompareTo(today) < 0)
            .Limit(take).ToListAsync(ct);

    public Task StampProjectConfirmedAsync(string projectId, DateTime at, CancellationToken ct = default)
    {
        var company = ResolveCompanyId(null);
        return Collection.UpdateManyAsync(p => p.CompanyId == company && p.ProjectId == projectId && !p.IsDeleted,
            Builders<PropertyDocument>.Update.Set(p => p.LastConfirmedAt, at).Set(p => p.ConfirmedVia, ConfirmedVia.Call).Set(p => p.UpdatedBy, Stamp())
                .Inc(p => p.Version, 1), cancellationToken: ct);
    }
}

public sealed class ProjectRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<ProjectDocument>(database, context), IProjectRepository;

public sealed class EstateVideoRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<EstateVideoDocument>(database, context), IEstateVideoRepository;

/// <summary>Limits step L5: the company's package limits, from Core.</summary>
public sealed class CompanyLimitsRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<CompanyLimitsDocument>(database, context), ICompanyLimitsRepository
{
    public async Task<bool> ApplySnapshotAsync(CompanyLimitsDocument copy, CancellationToken ct = default)
    {
        // Matches only while older than the event; a newer row makes the upsert a duplicate-key no-op (unique company index).
        var filter = Builders<CompanyLimitsDocument>.Filter.Where(l => l.CompanyId == copy.CompanyId && l.LimitsVersion < copy.LimitsVersion);
        var update = Builders<CompanyLimitsDocument>.Update
            .SetOnInsert(l => l.Id, MongoDB.Bson.ObjectId.GenerateNewId().ToString())
            .Set(l => l.CompanyId, copy.CompanyId)
            .Set(l => l.LimitsVersion, copy.LimitsVersion)
            .Set(l => l.Mode, copy.Mode)
            .Set(l => l.From, copy.From)
            .Set(l => l.To, copy.To)
            .Set(l => l.TimeZone, copy.TimeZone)
            .Set(l => l.Items, copy.Items)
            .Set(l => l.IsDeleted, false)
            .Set(l => l.UpdatedBy, Stamp())
            .Inc(l => l.Version, 1);
        try
        {
            var result = await Collection.UpdateOneAsync(filter, update, new UpdateOptions { IsUpsert = true }, ct);
            return result.ModifiedCount == 1 || result.UpsertedId is not null;
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return false;
        }
    }
}

/// <summary>Reads one company's limits with no caller.</summary>
public sealed class CompanyLimitsReader(IMongoDatabase database) : ICompanyLimitsReader
{
    private readonly IMongoCollection<CompanyLimitsDocument> collection =
        database.GetCollection<CompanyLimitsDocument>(MongoCollectionNames.For(typeof(CompanyLimitsDocument)));

    public async Task<CompanyLimitsDocument?> FindAsync(string companyId, CancellationToken ct = default) =>
        await collection.Find(l => l.CompanyId == companyId && !l.IsDeleted).FirstOrDefaultAsync(ct);
}

public sealed class UnitTypeRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<UnitTypeDocument>(database, context), IUnitTypeRepository;

public sealed class PriceListRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<PriceListDocument>(database, context), IPriceListRepository
{
    // Deliberately across companies — see the interface. Scheduled versions are few.
    public async Task<IReadOnlyList<PriceListDocument>> ScheduledDueAsync(string today, int take, CancellationToken ct = default) =>
        await Collection.Find(l => l.Pending && !l.IsDeleted && l.EffectiveFrom.CompareTo(today) <= 0).Limit(take).ToListAsync(ct);

    public Task MarkAppliedAsync(string priceListId, string companyId, CancellationToken ct = default) =>
        Collection.UpdateOneAsync(l => l.Id == priceListId && l.CompanyId == companyId, Builders<PriceListDocument>.Update.Set(l => l.Pending, false),
            cancellationToken: ct);
}

public sealed class PaymentPlanRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<PaymentPlanDocument>(database, context), IPaymentPlanRepository;

public sealed class PartyRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<PartyDocument>(database, context), IPartyRepository
{
    public async Task<long> BackfillContactAsync(string leadId, string contactId, CancellationToken ct = default, string? companyId = null)
    {
        var company = ResolveCompanyId(companyId);
        var result = await Collection.UpdateManyAsync(p => p.CompanyId == company && p.LeadId == leadId && p.ContactId == null && !p.IsDeleted,
            Builders<PartyDocument>.Update.Set(p => p.ContactId, contactId).Inc(p => p.Version, 1), cancellationToken: ct);
        return result.ModifiedCount;
    }
}

public sealed class RequirementRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<RequirementDocument>(database, context), IRequirementRepository
{
    // Deliberately across companies — see the interface. Ended watches are few a day.
    public async Task<IReadOnlyList<RequirementDocument>> WatchesEndedAsync(DateTime now, int take, CancellationToken ct = default) =>
        await Collection.Find(r => r.Status == RequirementStatus.Watching && !r.IsDeleted && r.WatchUntil != null && r.WatchUntil < now)
            .Limit(take).ToListAsync(ct);

    public async Task<long> BackfillContactAsync(string leadId, string contactId, CancellationToken ct = default, string? companyId = null)
    {
        var company = ResolveCompanyId(companyId);
        var result = await Collection.UpdateManyAsync(r => r.CompanyId == company && r.LeadId == leadId && r.ContactId == null && !r.IsDeleted,
            Builders<RequirementDocument>.Update.Set(r => r.ContactId, contactId).Inc(r => r.Version, 1), cancellationToken: ct);
        return result.ModifiedCount;
    }
}

public sealed class CustomerRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<CustomerDocument>(database, context), ICustomerRepository
{
    public async Task UpsertAsync(CustomerDocument customer, CancellationToken ct = default, string? companyId = null)
    {
        var company = ResolveCompanyId(companyId);
        customer.CompanyId = company;
        var byKey = Builders<CustomerDocument>.Filter.Where(c => c.CompanyId == company && c.Key == customer.Key);
        for (var attempt = 0; ; attempt++)
        {
            customer.Id = await Collection.Find(byKey).Project(c => c.Id).FirstOrDefaultAsync(ct) ?? GetNewId;
            try
            {
                await Collection.ReplaceOneAsync(byKey, customer, new ReplaceOptions { IsUpsert = true }, ct);
                return;
            }
            catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey && attempt == 0)
            {
                // Made by a parallel refresh a moment ago; replace that one.
            }
        }
    }

    public Task RemoveKeysAsync(IReadOnlyCollection<string> keys, CancellationToken ct = default, string? companyId = null)
    {
        if (keys.Count == 0)
            return Task.CompletedTask;
        var company = ResolveCompanyId(companyId);
        return Collection.DeleteManyAsync(c => c.CompanyId == company && keys.Contains(c.Key), ct);
    }
}

public sealed class MatchRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<MatchDocument>(database, context), IMatchRepository
{
    public async Task<bool> UpsertNewAsync(MatchDocument match, CancellationToken ct = default, string? companyId = null)
    {
        var company = ResolveCompanyId(companyId);
        var f = Builders<MatchDocument>.Filter;
        var pair = f.Where(m => m.CompanyId == company && m.PropertyId == match.PropertyId && m.RequirementId == match.RequirementId);
        var existing = await Collection.Find(pair).FirstOrDefaultAsync(ct);
        if (existing is null)
        {
            try
            {
                match.Id = GetNewId;
                await AddAsync(match, ct, company);
                return true;
            }
            catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
            {
                return false;   // made by a parallel save; that one stands
            }
        }
        if (existing.Status != MatchStatus.New)
            return false;
        await AmbientWrites.UpdateOneAsync(Collection, f.Where(m => m.Id == existing.Id && m.CompanyId == company),
            Builders<MatchDocument>.Update
                .Set(m => m.Score, match.Score)
                .Set(m => m.Reasons, match.Reasons)
                .Set(m => m.AgentId, match.AgentId)
                .Set(m => m.UpdatedAt, match.UpdatedAt)
                .Set(m => m.UpdatedBy, Stamp())
                .Inc(m => m.Version, 1), ct);
        return false;
    }

    public Task DropNewAsync(string? propertyId, string? requirementId, IReadOnlyCollection<string> keep, CancellationToken ct = default,
        string? companyId = null)
    {
        var company = ResolveCompanyId(companyId);
        var f = Builders<MatchDocument>.Filter;
        var filter = f.Where(m => m.CompanyId == company && m.Status == MatchStatus.New);
        if (propertyId is not null)
            filter &= f.Eq(m => m.PropertyId, propertyId) & f.Nin(m => m.RequirementId, keep);
        if (requirementId is not null)
            filter &= f.Eq(m => m.RequirementId, requirementId) & f.Nin(m => m.PropertyId, keep);
        return Collection.DeleteManyAsync(filter, ct);
    }

    public Task RemoveNewAsync(string matchId, CancellationToken ct = default, string? companyId = null)
    {
        var company = ResolveCompanyId(companyId);
        return Collection.DeleteOneAsync(m => m.Id == matchId && m.CompanyId == company && m.Status == MatchStatus.New, ct);
    }
}

public sealed class VisitRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<VisitDocument>(database, context), IVisitRepository
{
    // Deliberately across companies — see the interface.
    public async Task<IReadOnlyList<VisitDocument>> DueForReminderAsync(DateTime until, int take, CancellationToken ct = default) =>
        await Collection.Find(v => v.Status == Models.Visits.VisitStatus.Scheduled && !v.Reminded && !v.IsDeleted && v.At <= until)
            .Limit(take).ToListAsync(ct);

    public async Task<long> BackfillContactAsync(string leadId, string contactId, CancellationToken ct = default, string? companyId = null)
    {
        var company = ResolveCompanyId(companyId);
        var result = await Collection.UpdateManyAsync(v => v.CompanyId == company && v.LeadId == leadId && v.ContactId == null && !v.IsDeleted,
            Builders<VisitDocument>.Update.Set(v => v.ContactId, contactId).Inc(v => v.Version, 1), cancellationToken: ct);
        return result.ModifiedCount;
    }
}

public sealed class ShareRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<ShareDocument>(database, context), IShareRepository
{
    // Deliberately across companies — see the interface. The token is the only key.
    public async Task<ShareDocument?> FindByTokenAnyTenantAsync(string token, CancellationToken ct = default) =>
        await Collection.Find(s => s.Token == token && !s.IsDeleted).FirstOrDefaultAsync(ct);

    public Task RecordOpenAsync(string shareId, string companyId, DateTime at, CancellationToken ct = default) =>
        Collection.UpdateOneAsync(s => s.Id == shareId && s.CompanyId == companyId,
            Builders<ShareDocument>.Update.Inc(s => s.Opens, 1).Set(s => s.LastOpenedAt, at), cancellationToken: ct);

    public async Task<bool> TryRecordEnquiryAsync(string shareId, string companyId, DateTime at, int perHour, CancellationToken ct = default)
    {
        var f = Builders<ShareDocument>.Filter;
        var share = f.Where(s => s.Id == shareId && s.CompanyId == companyId);
        // Forget the times older than an hour, then add this one only while fewer than perHour remain (no element at index perHour - 1).
        await Collection.UpdateOneAsync(share, Builders<ShareDocument>.Update.PullFilter(s => s.RecentEnquiries, t => t < at.AddHours(-1)), cancellationToken: ct);
        var result = await Collection.UpdateOneAsync(share & f.Exists($"recentEnquiries.{Math.Max(perHour, 1) - 1}", false),
            Builders<ShareDocument>.Update.Push(s => s.RecentEnquiries, at).Inc(s => s.Enquiries, 1).Set(s => s.LastEnquiryAt, at), cancellationToken: ct);
        return result.ModifiedCount > 0;
    }
}

public sealed class EnquiryRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<EnquiryDocument>(database, context), IEnquiryRepository
{
    public async Task<bool> AddIfNewAsync(EnquiryDocument enquiry, CancellationToken ct = default, string? companyId = null)
    {
        var company = ResolveCompanyId(companyId);
        if (await Collection.Find(e => e.CompanyId == company && e.Ref == enquiry.Ref).AnyAsync(ct))
            return false;
        try
        {
            await AddAsync(enquiry, ct, company);
            return true;
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return false;   // the same event, delivered twice at once; that one stands
        }
    }

    public Task SetCodeAsync(string enquiryId, string code, string searchText, CancellationToken ct = default, string? companyId = null)
    {
        var company = ResolveCompanyId(companyId);
        return Collection.UpdateOneAsync(e => e.Id == enquiryId && e.CompanyId == company,
            Builders<EnquiryDocument>.Update.Set(e => e.Code, code).Set(e => e.SearchText, searchText), cancellationToken: ct);
    }
}

public sealed class DemandSignalRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<DemandSignalDocument>(database, context), IDemandSignalRepository
{
    public async Task RecordAsync(DemandSignalDocument signal, string companyId, int maxKeysPerDay, string overflowKey, CancellationToken ct = default)
    {
        var day = signal.Day;
        var key = signal.Key;
        if (key != overflowKey && !await Collection.Find(x => x.CompanyId == companyId && x.Day == day && x.Key == key).AnyAsync(ct)
            && await Collection.CountDocumentsAsync(x => x.CompanyId == companyId && x.Day == day, new CountOptions { Limit = maxKeysPerDay }, ct) >= maxKeysPerDay)
            signal = new DemandSignalDocument { Id = string.Empty, Day = day, Key = overflowKey };   // the day is full: counted, without its criteria
        var u = Builders<DemandSignalDocument>.Update;
        var update = u.Inc(x => x.Count, 1)
            .SetOnInsert(x => x.Id, GetNewId).SetOnInsert(x => x.IsDeleted, false).SetOnInsert(x => x.Purpose, signal.Purpose)
            .SetOnInsert(x => x.Types, signal.Types).SetOnInsert(x => x.City, signal.City).SetOnInsert(x => x.Locality, signal.Locality)
            .SetOnInsert(x => x.LocalityKey, signal.LocalityKey).SetOnInsert(x => x.BudgetBand, signal.BudgetBand).SetOnInsert(x => x.Bhk, signal.Bhk);
        var row = Builders<DemandSignalDocument>.Filter.Where(x => x.CompanyId == companyId && x.Day == signal.Day && x.Key == signal.Key);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await Collection.UpdateOneAsync(row, update, new UpdateOptions { IsUpsert = true }, ct);
                return;
            }
            catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey && attempt == 0)
            {
                // Made by a parallel search a moment ago; count on that one.
            }
        }
    }
}

public sealed class DealRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<DealDocument>(database, context), IDealRepository;

public sealed class AgreementTemplateRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<AgreementTemplateDocument>(database, context), IAgreementTemplateRepository;

public sealed class BrokerageRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<BrokerageDocument>(database, context), IBrokerageRepository;

public sealed class TenancyRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<TenancyDocument>(database, context), ITenancyRepository
{
    // Deliberately across companies — see the interface.
    public async Task<IReadOnlyList<TenancyDocument>> ActiveAnyTenantAsync(int skip, int take, CancellationToken ct = default) =>
        await Collection.Find(t => t.Status == Models.Money.TenancyStatus.Active && !t.IsDeleted).SortBy(t => t.Id).Skip(skip).Limit(take).ToListAsync(ct);
}

public sealed class EstateSettingsRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<EstateSettingsDocument>(database, context), IEstateSettingsRepository;

public sealed class WebsiteRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<EstateWebsiteDocument>(database, context), IWebsiteRepository
{
    // Deliberately across companies — see the interface.
    public async Task<EstateWebsiteDocument?> FindByCodeAnyTenantAsync(string code, CancellationToken ct = default) =>
        await Collection.Find(w => w.Code == code && !w.IsDeleted).FirstOrDefaultAsync(ct);
}

public sealed class CustomFieldRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<CustomFieldDocument>(database, context), ICustomFieldRepository;

public sealed class LocalityRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<LocalityDocument>(database, context), ILocalityRepository
{
    public async Task EnsureAsync(string name, string key, string? city, CancellationToken ct = default, string? companyId = null)
    {
        var company = ResolveCompanyId(companyId);
        if (await Collection.Find(l => l.CompanyId == company && l.Key == key && !l.IsDeleted).AnyAsync(ct))
            return;
        try
        {
            await AddAsync(new LocalityDocument { Id = GetNewId, Name = name, Key = key, City = city }, ct, company);
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            // Typed by someone else at the same moment.
        }
    }
}

public sealed class CounterRepository(IMongoDatabase database, IRequestContext context)
    : CompanyRepositoryBase<CounterDocument>(database, context), ICounterRepository
{
    public async Task<long> NextAsync(string name, CancellationToken ct = default, string? companyId = null)
    {
        var company = ResolveCompanyId(companyId);
        var counter = await Collection.FindOneAndUpdateAsync(
            Builders<CounterDocument>.Filter.Where(c => c.CompanyId == company && c.Name == name),
            Builders<CounterDocument>.Update.Inc(c => c.Value, 1).SetOnInsert(c => c.Id, GetNewId).SetOnInsert(c => c.IsDeleted, false),
            new FindOneAndUpdateOptions<CounterDocument> { IsUpsert = true, ReturnDocument = ReturnDocument.After }, ct);
        return counter.Value;
    }
}
