using MongoDB.Bson;
using MongoDB.Driver.Linq;
using ZeroNova_Packages.MediatR.Interfaces;
using ZeroNovaRealEstate.Application.Exceptions;
using ZeroNovaRealEstate.Application.Features.Common;
using ZeroNovaRealEstate.Application.Features.Customers;
using ZeroNovaRealEstate.Application.Features.Enquiries;
using ZeroNovaRealEstate.Application.Features.Matching;
using ZeroNovaRealEstate.Application.Features.Parties;
using ZeroNovaRealEstate.Application.Features.Requirements;
using ZeroNovaRealEstate.Application.Features.Visits;
using ZeroNovaRealEstate.Application.Interfaces;
using ZeroNovaRealEstate.Application.Interfaces.Base;
using ZeroNovaRealEstate.Domain.Base;
using ZeroNovaRealEstate.Domain.Documents;
using ZeroNovaRealEstate.Models.Configuration;
using ZeroNovaRealEstate.Models.Deleted;
using ZeroNovaRealEstate.Models.Enquiries;
using ZeroNovaRealEstate.Models.Parties;
using ZeroNovaRealEstate.Models.Requirements;
using ZeroNovaRealEstate.Models.Visits;

namespace ZeroNovaRealEstate.Application.Features.Deleted;

// PS-2.4 of the privacy baseline (marketing/knowledge-base/privacy-security-baseline.md): staff delete parties,
// requirements, visits and enquiries. A delete is soft, with its day (deletedAt) and who did it (deletedBy): the row leaves
// every list, count, search, match, report, share page, reminder and message at once (the repositories leave deleted rows
// out), and waits under "Deleted" for a restore. The daily purge (Infrastructure/Privacy/DeletedRowsPurge) removes it for
// good after DeletePurge:Days. Deals, tenancies and brokerage bills are legal records: they are never deleted here, and a
// person or requirement on one stays (EstateLegalRecords). The Customers list is a summary built from these rows, so it is
// refreshed, never deleted by itself.

/// <summary>Why a person or a requirement cannot be deleted: they are on a record the dealer must keep (a legal record).</summary>
public sealed class EstateLegalRecords(IDealRepository deals, ITenancyRepository tenancies, IBrokerageRepository brokerages, IPropertyRepository properties)
{
    public const string LegalRecord = "which is kept as a legal record";

    public static string OnDeal(string name, string code) => $"{name} is on deal {code}, {LegalRecord}, so this person cannot be deleted.";

    public static string OnTenancy(string name, string? propertyCode) =>
        $"{name} is on a tenancy{(propertyCode is null ? string.Empty : " of " + propertyCode)}, {LegalRecord}, so this person cannot be deleted.";

    public static string OnBrokerage(string name, string invoiceNo) => $"{name} is on brokerage bill {invoiceNo}, {LegalRecord}, so this person cannot be deleted.";

    public static string InHistory(string name, string code) =>
        $"{name} is in the ownership history of {code}, {LegalRecord}, so this person cannot be deleted.";

    public static string Owns(string name, string code) => $"{name} owns {code}. Remove them from the property's owners first, then delete them.";

    public static string RequirementOnDeal(string code) =>
        $"This requirement became deal {code}, {LegalRecord}, so the requirement stays. Close it instead of deleting it.";

    /// <summary>Throws with the reason when the person is on a deal, tenancy, brokerage bill, ownership history, or owns a property.</summary>
    public async Task RefusePartyAsync(PartyDocument party, CancellationToken ct)
    {
        var id = party.Id;
        // Legal records count even if ever hidden (includeDeleted): nothing may take a person off one.
        if (await deals.GetDocuments(d => d.SellerIds.Contains(id) || d.BuyerIds.Contains(id) || d.Payments.Any(p => p.PayerPartyId == id), true)
                .Select(d => d.Code).FirstOrDefaultAsync(ct) is { } dealCode)
            throw new ValidatorException(OnDeal(party.Name, dealCode));
        if (await tenancies.GetDocuments(t => t.LandlordIds.Contains(id) || t.TenantIds.Contains(id), true).Select(t => t.PropertyId).FirstOrDefaultAsync(ct)
            is { } rentedId)
            throw new ValidatorException(OnTenancy(party.Name, await properties.GetDocument(rentedId, true).Select(p => p.Code).FirstOrDefaultAsync(ct)));
        if (await brokerages.GetDocuments(b => b.PartyId == id, true).Select(b => b.InvoiceNo).FirstOrDefaultAsync(ct) is { } invoiceNo)
            throw new ValidatorException(OnBrokerage(party.Name, invoiceNo));
        if (await properties.GetDocuments(p => p.History.Any(h => h.FromPartyIds.Contains(id) || h.ToPartyIds.Contains(id)))
                .Select(p => p.Code).FirstOrDefaultAsync(ct) is { } historyCode)
            throw new ValidatorException(InHistory(party.Name, historyCode));
        if (await properties.GetDocuments(p => p.Owners.Any(o => o.PartyId == id)).Select(p => p.Code).FirstOrDefaultAsync(ct) is { } ownedCode)
            throw new ValidatorException(Owns(party.Name, ownedCode));
    }

    /// <summary>Throws when a deal was made from the requirement: the requirement is part of that deal's record.</summary>
    public async Task RefuseRequirementAsync(RequirementDocument requirement, CancellationToken ct)
    {
        var id = requirement.Id;
        if (await deals.GetDocuments(d => d.RequirementId == id, true).Select(d => d.Code).FirstOrDefaultAsync(ct) is { } dealCode)
            throw new ValidatorException(RequirementOnDeal(dealCode));
    }
}

/// <summary>What the "Deleted" lists share: the page, the purge day, and the deleted row of an id.</summary>
public static class DeletedRows
{
    public static DateTimeOffset? Utc(DateTime? at) => at is { } t ? new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Utc)) : null;

    public static EstateDeletedRowDto Row(DocumentBase d, string title, string? detail, string? phone, string? agentId, DeletePurgeOptions options) =>
        new(d.Id, title, detail, phone, agentId, Utc(d.DeletedAt), d.DeletedBy?.ChangedByName, Utc(d.DeletedAt?.AddDays(options.KeepDays)));

    /// <summary>The most recently deleted first (rows without a day last), a page of it, and the total.</summary>
    public static async Task<(int Total, List<T> Rows)> PageAsync<T>(IQueryable<T> query, int skip, int take, CancellationToken ct) where T : DocumentBase
    {
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(d => d.DeletedAt).ThenByDescending(d => d.Id)
            .Skip(Math.Max(0, skip)).Take(Math.Clamp(take, 1, 200)).ToListAsync(ct);
        return (total, rows);
    }

    /// <summary>The deleted row with this id, or <paramref name="notFound"/>.</summary>
    public static async Task<T> RequireDeletedAsync<T>(ICompanyRepositoryBase<T> repository, string? id, string notFound, CancellationToken ct) where T : CompanyDocumentBase
    {
        var key = id?.Trim();
        var row = ObjectId.TryParse(key, out _) ? await repository.GetDocument(key!, true).FirstOrDefaultAsync(ct) : null;
        return row is { IsDeleted: true } ? row : throw new ValidatorException(notFound);
    }

    /// <summary>Digits of a search when it is a phone (4 or more digits and nothing else), else null.</summary>
    public static string? PhoneDigits(string search)
    {
        var digits = new string(search.Where(char.IsDigit).ToArray());
        return digits.Length >= 4 && digits.Length == search.Count(c => !char.IsWhiteSpace(c) && c is not ('+' or '-')) ? digits : null;
    }

    public const string StillThere = "This was restored a moment ago.";
}

// ── Parties ───────────────────────────────────────────────────────────────────────────────────────────

/// <summary>
/// Deletes a person from the dealer's papers — refused while they are on a deal, tenancy, brokerage bill or a property's
/// ownership history (legal records), or own a property (remove them as owner first). Their customer summary is refreshed.
/// </summary>
public sealed record DeletePartyCommand(string PartyId) : IRequest<bool>;

public sealed class DeletePartyHandler(IPartyRepository parties, EstateLegalRecords legal, CustomerBook customers, TimeProvider clock)
    : IRequestHandler<DeletePartyCommand, bool>
{
    public async Task<bool> Handle(DeletePartyCommand request, CancellationToken ct)
    {
        var party = await PartyLookup.RequireAsync(parties, request.PartyId, ct);
        await legal.RefusePartyAsync(party, ct);
        if (await parties.SoftDeleteAsync(p => p.Id == party.Id, clock.GetUtcNow().UtcDateTime, ct) == 0)
            throw new ValidatorException("Person not found.");
        await customers.TouchPartiesAsync([party.Id], ct);
        return true;
    }
}

/// <summary>Deleted people, the most recently deleted first; <paramref name="Search"/> by name, or phone digits.</summary>
public sealed record GetDeletedPartiesQuery(string? Search, int Skip = 0, int Take = 50) : IRequest<EstateDeletedPageDto>;

public sealed class GetDeletedPartiesHandler(IPartyRepository parties, DeletePurgeOptions options) : IRequestHandler<GetDeletedPartiesQuery, EstateDeletedPageDto>
{
    public async Task<EstateDeletedPageDto> Handle(GetDeletedPartiesQuery request, CancellationToken ct)
    {
        var query = parties.GetDocuments(true).Where(p => p.IsDeleted);
        if (EstateText.Clean(request.Search) is { } search)
        {
            var lower = search.ToLowerInvariant();
            query = DeletedRows.PhoneDigits(search) is { } digits
                ? query.Where(p => (p.Phone != null && p.Phone.Contains(digits)) || (p.WhatsApp != null && p.WhatsApp.Contains(digits)))
                : query.Where(p => p.Name.ToLower().Contains(lower));
        }
        var (total, rows) = await DeletedRows.PageAsync(query, request.Skip, request.Take, ct);
        return new EstateDeletedPageDto(total, [.. rows.Select(p => DeletedRows.Row(p, p.Name, Relation(p), p.Phone ?? p.WhatsApp, null, options))]);
    }

    private static string? Relation(PartyDocument p) => p.Relation is { } r && p.RelativeName is { } name
        ? r switch { RelationKind.SonOf => "S/o ", RelationKind.WifeOf => "W/o ", RelationKind.DaughterOf => "D/o ", _ => "C/o " } + name
        : null;
}

/// <summary>Brings a deleted person back as they were; their customer summary is refreshed.</summary>
public sealed record RestorePartyCommand(string PartyId) : IRequest<PartyDto>;

public sealed class RestorePartyHandler(IPartyRepository parties, IPropertyRepository properties, EstateScope scope, CustomerBook customers)
    : IRequestHandler<RestorePartyCommand, PartyDto>
{
    public async Task<PartyDto> Handle(RestorePartyCommand request, CancellationToken ct)
    {
        var party = await DeletedRows.RequireDeletedAsync(parties, request.PartyId, "Deleted person not found.", ct);
        if (await parties.RestoreAsync(p => p.Id == party.Id, ct) == 0)
            throw new ValidatorException(DeletedRows.StillThere);
        await customers.TouchPartiesAsync([party.Id], ct);
        return await PartyMapping.ToDtoAsync(await PartyLookup.RequireAsync(parties, party.Id, ct), properties, scope, ct);
    }
}

// ── Requirements ──────────────────────────────────────────────────────────────────────────────────────

/// <summary>
/// Deletes a customer's requirement with its matches and share links (their pages stop opening) — refused when a deal
/// was made from it: the requirement is part of that deal's record (close it instead). An agent deletes their own;
/// a manager (PRQV) anyone's.
/// </summary>
public sealed record DeleteRequirementCommand(string RequirementId) : IRequest<bool>;

public sealed class DeleteRequirementHandler(IRequirementRepository requirements, IMatchRepository matches, IShareRepository shares, EstateLegalRecords legal,
    EstateScope scope, CustomerBook customers, TimeProvider clock)
    : IRequestHandler<DeleteRequirementCommand, bool>
{
    public async Task<bool> Handle(DeleteRequirementCommand request, CancellationToken ct)
    {
        var requirement = await RequirementLookup.RequireAsync(requirements, request.RequirementId, ct);
        scope.RequireWork(requirement);
        await legal.RefuseRequirementAsync(requirement, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        if (await requirements.SoftDeleteAsync(r => r.Id == requirement.Id, now, ct) == 0)
            throw new ValidatorException("Requirement not found.");
        // The rows that hang off it go with it (and come back with it): one day for all, so the purge takes them together.
        var id = requirement.Id;
        await matches.SoftDeleteAsync(m => m.RequirementId == id, now, ct);
        await shares.SoftDeleteAsync(s => s.RequirementId == id, now, ct);
        await customers.TouchAsync(requirement.ContactId, [requirement.LeadId], ct);
        return true;
    }
}

/// <summary>Deleted requirements the caller may see (their own, or everyone's with PRQV); search by name or phone digits.</summary>
public sealed record GetDeletedRequirementsQuery(string? Search, int Skip = 0, int Take = 50) : IRequest<EstateDeletedPageDto>;

public sealed class GetDeletedRequirementsHandler(IRequirementRepository requirements, EstateScope scope, DeletePurgeOptions options)
    : IRequestHandler<GetDeletedRequirementsQuery, EstateDeletedPageDto>
{
    public async Task<EstateDeletedPageDto> Handle(GetDeletedRequirementsQuery request, CancellationToken ct)
    {
        var query = requirements.GetDocuments(true).Where(r => r.IsDeleted);
        if (!scope.SeesAllRequirements)
        {
            var me = scope.UserId;
            query = query.Where(r => r.AgentId == me);
        }
        if (EstateText.Clean(request.Search) is { } search)
        {
            var lower = search.ToLowerInvariant();
            query = DeletedRows.PhoneDigits(search) is { } digits
                ? query.Where(r => r.LeadPhone != null && r.LeadPhone.Contains(digits))
                : query.Where(r => r.LeadName != null && r.LeadName.ToLower().Contains(lower));
        }
        var (total, rows) = await DeletedRows.PageAsync(query, request.Skip, request.Take, ct);
        return new EstateDeletedPageDto(total,
            [.. rows.Select(r => DeletedRows.Row(r, r.LeadName ?? "Customer", CustomerRules.Summary(r), r.LeadPhone, r.AgentId, options))]);
    }
}

/// <summary>Brings a deleted requirement back with its matches and share links, and matches it against the stock again.</summary>
public sealed record RestoreRequirementCommand(string RequirementId) : IRequest<RequirementDto>;

public sealed class RestoreRequirementHandler(IRequirementRepository requirements, IMatchRepository matches, IShareRepository shares, MatchEngine engine,
    EstateScope scope, CustomerBook customers)
    : IRequestHandler<RestoreRequirementCommand, RequirementDto>
{
    public async Task<RequirementDto> Handle(RestoreRequirementCommand request, CancellationToken ct)
    {
        var deleted = await DeletedRows.RequireDeletedAsync(requirements, request.RequirementId, "Deleted requirement not found.", ct);
        scope.RequireWork(deleted);
        var id = deleted.Id;
        if (await requirements.RestoreAsync(r => r.Id == id, ct) == 0)
            throw new ValidatorException(DeletedRows.StillThere);
        await matches.RestoreAsync(m => m.RequirementId == id, ct);
        await shares.RestoreAsync(s => s.RequirementId == id, ct);
        var requirement = await RequirementLookup.RequireAsync(requirements, id, ct);
        await engine.ForRequirementAsync(requirement, ct);
        await customers.TouchAsync(requirement.ContactId, [requirement.LeadId], ct);
        return await RequirementMapping.ToDtoAsync(requirement, matches, ct);
    }
}

// ── Visits ────────────────────────────────────────────────────────────────────────────────────────────

/// <summary>Deletes a site visit (no reminder rings for it). An agent deletes their own; a manager (PRQV) anyone's.</summary>
public sealed record DeleteVisitCommand(string VisitId) : IRequest<bool>;

public sealed class DeleteVisitHandler(IVisitRepository visits, EstateScope scope, CustomerBook customers, TimeProvider clock)
    : IRequestHandler<DeleteVisitCommand, bool>
{
    public async Task<bool> Handle(DeleteVisitCommand request, CancellationToken ct)
    {
        var visit = await VisitLookup.RequireAsync(visits, scope, request.VisitId, ct);
        if (await visits.SoftDeleteAsync(v => v.Id == visit.Id, clock.GetUtcNow().UtcDateTime, ct) == 0)
            throw new ValidatorException("Visit not found.");
        await customers.TouchAsync(visit.ContactId, [visit.LeadId], ct);
        return true;
    }
}

/// <summary>Deleted visits the caller may see (their own, or everyone's with PRQV); search by name or phone digits.</summary>
public sealed record GetDeletedVisitsQuery(string? Search, int Skip = 0, int Take = 50) : IRequest<EstateDeletedPageDto>;

public sealed class GetDeletedVisitsHandler(IVisitRepository visits, IPropertyRepository properties, IProjectRepository projects, EstateScope scope,
    DeletePurgeOptions options)
    : IRequestHandler<GetDeletedVisitsQuery, EstateDeletedPageDto>
{
    public async Task<EstateDeletedPageDto> Handle(GetDeletedVisitsQuery request, CancellationToken ct)
    {
        var query = visits.GetDocuments(true).Where(v => v.IsDeleted);
        if (!scope.SeesAllRequirements)
        {
            var me = scope.UserId;
            query = query.Where(v => v.AgentId == me);
        }
        if (EstateText.Clean(request.Search) is { } search)
        {
            var lower = search.ToLowerInvariant();
            query = DeletedRows.PhoneDigits(search) is { } digits
                ? query.Where(v => v.LeadPhone != null && v.LeadPhone.Contains(digits))
                : query.Where(v => v.LeadName != null && v.LeadName.ToLower().Contains(lower));
        }
        var (total, rows) = await DeletedRows.PageAsync(query, request.Skip, request.Take, ct);
        var propertyIds = rows.Select(v => v.PropertyId).OfType<string>().Distinct().ToList();
        var codes = propertyIds.Count == 0
            ? new Dictionary<string, string>()
            : (await properties.GetDocuments(p => propertyIds.Contains(p.Id), true).Select(p => new { p.Id, p.Code }).ToListAsync(ct)).ToDictionary(p => p.Id, p => p.Code);
        var projectIds = rows.Where(v => v.PropertyId is null).Select(v => v.ProjectId).OfType<string>().Distinct().ToList();
        var names = projectIds.Count == 0
            ? new Dictionary<string, string>()
            : (await projects.GetDocuments(p => projectIds.Contains(p.Id), true).Select(p => new { p.Id, p.Name }).ToListAsync(ct)).ToDictionary(p => p.Id, p => p.Name);
        return new EstateDeletedPageDto(total, [.. rows.Select(v =>
        {
            var what = v.PropertyId is { } pid ? codes.GetValueOrDefault(pid) : v.ProjectId is { } pj ? names.GetValueOrDefault(pj) : null;
            var detail = (what is null ? "Visit" : what + " visit") + " on " + Drafts.When(v.At);
            return DeletedRows.Row(v, v.LeadName ?? "Customer", detail, v.LeadPhone, v.AgentId, options);
        })]);
    }
}

/// <summary>Brings a deleted visit back as it was (a scheduled one is reminded again when due).</summary>
public sealed record RestoreVisitCommand(string VisitId) : IRequest<VisitDto>;

public sealed class RestoreVisitHandler(IVisitRepository visits, VisitMapper mapper, EstateScope scope, CustomerBook customers)
    : IRequestHandler<RestoreVisitCommand, VisitDto>
{
    public async Task<VisitDto> Handle(RestoreVisitCommand request, CancellationToken ct)
    {
        var deleted = await DeletedRows.RequireDeletedAsync(visits, request.VisitId, "Deleted visit not found.", ct);
        if (!scope.SeesAllRequirements && deleted.AgentId != scope.UserId)
            throw new ValidatorException("This visit is another agent's.");
        if (await visits.RestoreAsync(v => v.Id == deleted.Id, ct) == 0)
            throw new ValidatorException(DeletedRows.StillThere);
        var visit = await VisitLookup.RequireAsync(visits, scope, deleted.Id, ct);
        await customers.TouchAsync(visit.ContactId, [visit.LeadId], ct);
        return await mapper.OneAsync(visit, ct);
    }
}

// ── Enquiries ─────────────────────────────────────────────────────────────────────────────────────────

/// <summary>
/// Deletes an enquiry (it leaves the Enquiries screen, its counts and the demand report). Its number and ref stay taken
/// while it waits, so the same capture is never kept twice. An agent deletes their own; a manager (PRQV) anyone's.
/// </summary>
public sealed record DeleteEnquiryCommand(string EnquiryId) : IRequest<bool>;

public sealed class DeleteEnquiryHandler(IEnquiryRepository enquiries, EstateScope scope, CustomerBook customers, TimeProvider clock)
    : IRequestHandler<DeleteEnquiryCommand, bool>
{
    public async Task<bool> Handle(DeleteEnquiryCommand request, CancellationToken ct)
    {
        var enquiry = await EnquiryLookup.RequireAsync(enquiries, scope, request.EnquiryId, ct);
        if (await enquiries.SoftDeleteAsync(e => e.Id == enquiry.Id, clock.GetUtcNow().UtcDateTime, ct) == 0)
            throw new ValidatorException("Enquiry not found.");
        await customers.TouchAsync(enquiry.ContactId, [enquiry.LeadId], ct);
        return true;
    }
}

/// <summary>Deleted enquiries the caller may see (their own, or everyone's with PRQV); search as on the Enquiries screen.</summary>
public sealed record GetDeletedEnquiriesQuery(string? Search, int Skip = 0, int Take = 50) : IRequest<EstateDeletedPageDto>;

public sealed class GetDeletedEnquiriesHandler(IEnquiryRepository enquiries, EstateScope scope, DeletePurgeOptions options)
    : IRequestHandler<GetDeletedEnquiriesQuery, EstateDeletedPageDto>
{
    public async Task<EstateDeletedPageDto> Handle(GetDeletedEnquiriesQuery request, CancellationToken ct)
    {
        var query = enquiries.GetDocuments(true).Where(e => e.IsDeleted);
        if (!scope.SeesAllRequirements)
        {
            var me = scope.UserId;
            query = query.Where(e => e.AgentId == me);
        }
        foreach (var word in (request.Search ?? string.Empty).ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(6))
        {
            var term = DeletedRows.PhoneDigits(word) ?? word;
            query = query.Where(e => e.SearchText.Contains(term));
        }
        var (total, rows) = await DeletedRows.PageAsync(query, request.Skip, request.Take, ct);
        return new EstateDeletedPageDto(total, [.. rows.Select(e => DeletedRows.Row(e, e.Name ?? e.Code,
            EnquiryLeadSync.SubjectOf(e) is { } subject ? $"{e.Code} · {subject}" : e.Code, e.Phone, e.AgentId, options))]);
    }
}

/// <summary>Brings a deleted enquiry back as it was.</summary>
public sealed record RestoreEnquiryCommand(string EnquiryId) : IRequest<EnquiryDto>;

public sealed class RestoreEnquiryHandler(IEnquiryRepository enquiries, EstateScope scope, CustomerBook customers)
    : IRequestHandler<RestoreEnquiryCommand, EnquiryDto>
{
    public async Task<EnquiryDto> Handle(RestoreEnquiryCommand request, CancellationToken ct)
    {
        var deleted = await DeletedRows.RequireDeletedAsync(enquiries, request.EnquiryId, "Deleted enquiry not found.", ct);
        scope.RequireWork(deleted);
        if (await enquiries.RestoreAsync(e => e.Id == deleted.Id, ct) == 0)
            throw new ValidatorException(DeletedRows.StillThere);
        var enquiry = await EnquiryLookup.RequireAsync(enquiries, scope, deleted.Id, ct);
        await customers.TouchAsync(enquiry.ContactId, [enquiry.LeadId], ct);
        return EnquiryMapping.ToDto(enquiry);
    }
}
