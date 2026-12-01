using ZeroNova_Packages.Privacy;
using ZeroNovaRealEstate.Domain.Documents;
using ZeroNovaRealEstate.Infrastructure.Repositories.Base;

namespace ZeroNovaRealEstate.Infrastructure.Privacy;

/// <summary>
/// <b>Every</b> collection of this service, and what a privacy request does with it (zeronova-core docs/privacy-requests.md),
/// in the platform's shape (<c>ZeroNova_Packages.Privacy</c>). The person here is a dealer's customer: an owner, seller,
/// buyer, landlord or tenant in the dealer's papers (<c>re_parties</c>), or a buyer or tenant who enquired.
/// <list type="bullet">
/// <item>A phone (stored as digits with the country code) or an email finds their party rows and enquiries; those give
/// the party, lead and contact ids, and the leads give their requirements. Deals, tenancies, brokerage bills and
/// properties are then found by those ids.</item>
/// <item>A deal, tenancy or property names several people. The person gets the record they are part of; other people's
/// phones, witnesses' names and addresses, and the staff's names are left out. Other parties stay as opaque ids.</item>
/// <item>Aadhaar and PAN are kept sealed (<c>aadhaarSealed</c>, <c>panSealed</c>): the file gives the last 4 characters
/// only, never the sealed value (the package drops every <c>…Sealed</c> element).</item>
/// </list>
/// A row staff deleted (PS-2.4, <c>deletedAt</c>) is still the person's until the purge removes it; who deleted it
/// (<c>deletedBy</c>) is left out.
/// <para>
/// <b>Erase</b> (PS-3.2, <see cref="EstateEraser"/>): requirements, matches, share links, visits, enquiries and customer
/// summaries are deleted. Deals, tenancies and brokerage bills are kept as legal records (<see cref="LegalRecordReason"/>),
/// and properties as the dealer's stock (<see cref="PropertyStockReason"/>). A party is deleted, unless they are on a legal
/// record (<see cref="EstateLegalParties"/>): then they are minimised (<see cref="LegalPartyErase"/>). The package applies
/// one action per source, so the eraser runs the parties apart (<see cref="LegalPartiesMap"/>, <see cref="OtherPartiesMap"/>)
/// from the rest (<see cref="EraseMap"/>). No files: property photos and papers are the dealer's, not the person's.
/// </para>
/// Agreements are built on demand and never stored. <c>PrivacyTests</c> runs the package's check, so a new collection
/// cannot be forgotten: add it to the right list with its reason.
/// </summary>
public static class EstateDataMap
{
    /// <summary>Why a deal, tenancy or brokerage bill stays after an erase.</summary>
    public const string LegalRecordReason = "Legal record (sale, tenancy or brokerage), kept for the legal period";

    /// <summary>Why a property the person owns or owned stays after an erase.</summary>
    public const string PropertyStockReason =
        "The dealer's property stock, kept by the dealer. The person stays on it only as a party id; their phone is taken out of the owners' phones.";

    /// <summary>
    /// A party on a legal record: the agreement still needs their name, relative's name, address, sealed Aadhaar and PAN
    /// (with their last 4), residency and gender. Their contact details and their links to the lead service go.
    /// </summary>
    public static readonly PersonErasure LegalPartyErase = PersonErasure.Minimise("phone", "whatsApp", "email", "leadId", "contactId");

    private static readonly PersonMatch[] ByContactDetails =
        [new PersonMatch.Phone("phone"), new PersonMatch.Phone("whatsApp"), new PersonMatch.Email("email")];

    private static PersonDataSource Export<T>(string title, PersonMatch[] matches, string[]? omit = null, PersonErasure? erase = null) =>
        PersonDataSource.Export(MongoCollectionNames.For(typeof(T)), typeof(T), title, matches, omit: omit, erase: erase);

    private static PersonDataSource None<T>(string reason) => PersonDataSource.None(MongoCollectionNames.For(typeof(T)), typeof(T), reason);

    private static PersonMatch.Id Id(string path) => new(path);

    /// <summary>The staff member who deleted a row (PS-2.4) — staff data, never in a person's file.</summary>
    private const string DeletedBy = "deletedBy";

    private const string PartiesTitle = "You in the dealer's records";

    public static readonly string Parties = MongoCollectionNames.For(typeof(PartyDocument));

    public static readonly string Properties = MongoCollectionNames.For(typeof(PropertyDocument));

    public static readonly PersonDataMap Map = new("realestate",
    [
        // ── The person ──────────────────────────────────────────────────────────────────────────────────
        // Erase: deleted, or minimised when on a legal record (EstateEraser runs the parties apart).
        Export<PartyDocument>(PartiesTitle, [new PersonMatch.ById(), .. ByContactDetails], omit: [DeletedBy]),
        Export<CustomerDocument>("Your customer summary", [new PersonMatch.Phone("phone"), new PersonMatch.Phone("partyPhone"), Id("contactId"), Id("leadIds"), Id("partyIds")],
            omit: ["agentId", "agentName", "agentIds", "agents", "totals", "searchText"]),

        // ── Looking for a property ──────────────────────────────────────────────────────────────────────
        Export<EnquiryDocument>("Your enquiries", [new PersonMatch.Phone("phone"), new PersonMatch.Email("email"), Id("leadId"), Id("contactId")],
            omit: ["agentId", "agentName", "shareToken", "searchText", DeletedBy]),
        Export<RequirementDocument>("What you are looking for", [new PersonMatch.Phone("leadPhone"), Id("leadId"), Id("contactId")], omit: ["agentId", DeletedBy]),
        Export<MatchDocument>("Properties suggested to you", [Id("requirementId")], omit: ["agentId", DeletedBy]),
        Export<ShareDocument>("Property lists shared with you", [Id("requirementId")], omit: [DeletedBy]),
        Export<VisitDocument>("Site visits", [new PersonMatch.Phone("leadPhone"), Id("leadId"), Id("contactId"), Id("requirementId")], omit: ["agentId", DeletedBy]),

        // ── Deals and what you own or rent ──────────────────────────────────────────────────────────────
        // Witnesses are third people: their names and addresses stay out. Other parties stay as ids.
        Export<DealDocument>("Deals you are part of", [Id("sellerIds"), Id("buyerIds"), Id("payments.payerId"), Id("leadId"), Id("requirementId")],
            omit: ["agentId", "witnesses"], erase: PersonErasure.Keep(LegalRecordReason)),
        Export<BrokerageDocument>("Brokerage bills to you", [Id("partyId")], erase: PersonErasure.Keep(LegalRecordReason)),
        Export<TenancyDocument>("Tenancies", [Id("landlordIds"), Id("tenantIds")], omit: ["agentId"], erase: PersonErasure.Keep(LegalRecordReason)),
        // Co-owners' phones, the lead a unit is held for, and the source dealer are other people's.
        Export<PropertyDocument>("Properties you own or owned", [Id("owners.partyId"), Id("history.fromIds"), Id("history.toIds")],
            omit: ["ownerPhones", "holdLeadId", "holdLeadName", "holdBy", "sourceDealerName", "sourceDealerPhone"],
            erase: PersonErasure.Keep(PropertyStockReason)),

        // ── Nothing about any one person ────────────────────────────────────────────────────────────────
        None<DemandSignalDocument>("Anonymous counts of website searches"),
        None<EstateSettingsDocument>("The dealer's settings"),
        None<EstateWebsiteDocument>("The dealer's website switch"),
        None<CustomFieldDocument>("The dealer's custom fields"),
        None<LocalityDocument>("Localities"),
        None<CounterDocument>("Counters"),
        None<AgreementTemplateDocument>("The dealer's agreement templates (placeholders only)"),
        None<ProjectDocument>("Builder projects (the builder's business contact, not a customer)"),
        None<UnitTypeDocument>("Project unit types"),
        None<PriceListDocument>("Price lists"),
        None<PaymentPlanDocument>("Payment plans"),
        None<EstateVideoDocument>("Property and project videos"),
        None<CompanyLimitsDocument>("The company's package limits, copied from Core (limits step L5)"),
    ],
    [
        // A phone or an email finds the person's party rows: their ids, and the lead and contact they came from.
        new PersonResolver(MongoCollectionNames.For(typeof(PartyDocument)), ByContactDetails),
        new PersonResolver(MongoCollectionNames.For(typeof(PartyDocument)), ByContactDetails, "contactId"),
        new PersonResolver(MongoCollectionNames.For(typeof(PartyDocument)), ByContactDetails, "leadId"),
        // Their enquiries give the lead and contact too (an enquirer may never have become a party).
        new PersonResolver(MongoCollectionNames.For(typeof(EnquiryDocument)), [new PersonMatch.Phone("phone"), new PersonMatch.Email("email")], "leadId"),
        new PersonResolver(MongoCollectionNames.For(typeof(EnquiryDocument)), [new PersonMatch.Phone("phone"), new PersonMatch.Email("email")], "contactId"),
        // Then their requirements (by phone, lead or contact), whose ids the matches, shares, visits and deals carry.
        new PersonResolver(MongoCollectionNames.For(typeof(RequirementDocument)), [new PersonMatch.Phone("leadPhone"), Id("leadId"), Id("contactId")]),
    ]);

    /// <summary>The parties source of <see cref="Map"/>: <see cref="EstateEraser"/> finds the person's party rows with its matches.</summary>
    public static PersonDataSource PartiesSource => Map.Sources.Single(s => s.Collection == Parties);

    /// <summary>The erase of everything but the parties, with the map's resolvers, so it finds exactly what the export shows.</summary>
    public static readonly PersonDataMap EraseMap = Map with { Sources = Map.Sources.Where(s => s.Collection != Parties).ToList() };

    /// <summary>The person's parties that are on a legal record, by their ids only: minimised.</summary>
    public static readonly PersonDataMap LegalPartiesMap = PartiesBy(LegalPartyErase);

    /// <summary>The person's other parties, by their ids only: deleted.</summary>
    public static readonly PersonDataMap OtherPartiesMap = PartiesBy(PersonErasure.Delete);

    /// <summary>
    /// Properties keep their owners' phones (<c>ownerPhones</c>, for the "same owner" check). The person's phones are taken
    /// out of them (<c>$pull</c>), so a minimised owner's phone does not live on in the property; the property stays.
    /// </summary>
    public static readonly PersonDataMap OwnerPhonesMap = new(Map.Service,
        [PersonDataSource.Export(Properties, typeof(PropertyDocument), "Owners' phones", [new PersonMatch.Phone("ownerPhones")], erase: PersonErasure.RemoveEntries)],
        []);

    /// <summary>
    /// The elements that hold the company's files in zeronova-document-helper (what the app's upload answered: a public
    /// address or a private key), by collection. Only the company erase deletes them (<see cref="CompanyMap"/>): a
    /// person's erase keeps the dealer's stock and its photos.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> CompanyFiles = new Dictionary<string, string[]>
    {
        // A project's units copy its photos and the floor plan: the same files, deleted once.
        [Properties] = ["photos.key"],
        [MongoCollectionNames.For(typeof(ProjectDocument))] = ["photos.key", "brochure.key", "sitePlan.key", "updates.photos.key"],
        [MongoCollectionNames.For(typeof(UnitTypeDocument))] = ["floorPlan.key"],
        [MongoCollectionNames.For(typeof(TenancyDocument))] = ["policeDocument.key"],
    };

    /// <summary>
    /// The company exit (PS-4.4, <see cref="EstateCompanyEraser"/>): every source of <see cref="Map"/> — legal records
    /// too, the company is leaving and the export was its chance — with the file elements of <see cref="CompanyFiles"/>.
    /// The package's company eraser reads file elements only from Export sources, so a source with files is marked Export
    /// here; this map is never used for a person's export or erase.
    /// </summary>
    public static readonly PersonDataMap CompanyMap = Map with
    {
        Sources = Map.Sources
            .Select(s => CompanyFiles.TryGetValue(s.Collection, out var files) ? s with { Use = PersonDataUse.Export, FileElements = files } : s)
            .ToList(),
    };

    private static PersonDataMap PartiesBy(PersonErasure erase) => new(Map.Service,
        [PersonDataSource.Export(Parties, typeof(PartyDocument), PartiesTitle, [new PersonMatch.ById()], erase: erase)],
        []);
}
