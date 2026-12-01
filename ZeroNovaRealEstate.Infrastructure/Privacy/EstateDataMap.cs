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
/// Agreements are built on demand and never stored. <c>PrivacyTests</c> runs the package's check, so a new collection
/// cannot be forgotten: add it to the right list with its reason.
/// </summary>
public static class EstateDataMap
{
    private static readonly PersonMatch[] ByContactDetails =
        [new PersonMatch.Phone("phone"), new PersonMatch.Phone("whatsApp"), new PersonMatch.Email("email")];

    private static PersonDataSource Export<T>(string title, PersonMatch[] matches, string[]? omit = null) =>
        PersonDataSource.Export(MongoCollectionNames.For(typeof(T)), typeof(T), title, matches, omit: omit);

    private static PersonDataSource None<T>(string reason) => PersonDataSource.None(MongoCollectionNames.For(typeof(T)), typeof(T), reason);

    private static PersonMatch.Id Id(string path) => new(path);

    /// <summary>The staff member who deleted a row (PS-2.4) — staff data, never in a person's file.</summary>
    private const string DeletedBy = "deletedBy";

    public static readonly PersonDataMap Map = new("realestate",
    [
        // ── The person ──────────────────────────────────────────────────────────────────────────────────
        Export<PartyDocument>("You in the dealer's records", [new PersonMatch.ById(), .. ByContactDetails], omit: [DeletedBy]),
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
            omit: ["agentId", "witnesses"]),
        Export<BrokerageDocument>("Brokerage bills to you", [Id("partyId")]),
        Export<TenancyDocument>("Tenancies", [Id("landlordIds"), Id("tenantIds")], omit: ["agentId"]),
        // Co-owners' phones, the lead a unit is held for, and the source dealer are other people's.
        Export<PropertyDocument>("Properties you own or owned", [Id("owners.partyId"), Id("history.fromIds"), Id("history.toIds")],
            omit: ["ownerPhones", "holdLeadId", "holdLeadName", "holdBy", "sourceDealerName", "sourceDealerPhone"]),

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
}
