using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using ZeroNova_Packages.MediatR.Interfaces;
using ZeroNovaRealEstate.Application.Exceptions;
using ZeroNovaRealEstate.Application.Features.Brokerage;
using ZeroNovaRealEstate.Application.Features.Customers;
using ZeroNovaRealEstate.Application.Features.Deals;
using ZeroNovaRealEstate.Application.Features.Deleted;
using ZeroNovaRealEstate.Application.Features.Enquiries;
using ZeroNovaRealEstate.Application.Features.Matching;
using ZeroNovaRealEstate.Application.Features.Parties;
using ZeroNovaRealEstate.Application.Features.Properties;
using ZeroNovaRealEstate.Application.Features.Rentals;
using ZeroNovaRealEstate.Application.Features.Requirements;
using ZeroNovaRealEstate.Application.Features.Settings;
using ZeroNovaRealEstate.Application.Features.Visits;
using ZeroNovaRealEstate.Application.Interfaces;
using ZeroNovaRealEstate.Domain.Documents;
using ZeroNovaRealEstate.Infrastructure.Privacy;
using ZeroNovaRealEstate.Models.Configuration;
using ZeroNovaRealEstate.Models.Constants;
using ZeroNovaRealEstate.Models.Customers;
using ZeroNovaRealEstate.Models.Deals;
using ZeroNovaRealEstate.Models.Enquiries;
using ZeroNovaRealEstate.Models.Money;
using ZeroNovaRealEstate.Models.Parties;
using ZeroNovaRealEstate.Models.Properties;
using ZeroNovaRealEstate.Models.Requirements;
using ZeroNovaRealEstate.Models.Settings;
using ZeroNovaRealEstate.Models.Visits;
using static ZeroNovaRealEstate.Tests.TestHost;

namespace ZeroNovaRealEstate.Tests;

/// <summary>
/// PS-2.4: staff delete parties, requirements, visits and enquiries — soft, with the day and who; gone from every list,
/// count, match, share page and reminder; listed under "Deleted" and restorable; refused for a person or requirement on a
/// legal record; and the daily purge that removes them after 90 days, never a row deleted before dates were kept.
/// </summary>
[Collection(MongoCollection.Name)]
public sealed class DeleteTests(MongoFixture mongo) : IAsyncLifetime
{
    private TestHost host = null!;
    private PropertyDto plot = null!;
    private RequirementDto requirement = null!;

    public async Task InitializeAsync()
    {
        host = new TestHost(mongo);
        await host.EnsureIndexesAsync();
        await host.SendAs(CompanyA, new SaveEstateSettingsCommand(new EstateSettingsInput(272.25m, 5445m, 27225m, 1361.25m, 1361.25m, 10, 30, 15, 50, "Mohali",
            null, "Sharma Properties", "9876012345")));
        plot = await Plot("Sector 70");
        requirement = await Requirement("lead-1", "Rahul", "9811122233");
    }

    public async Task DisposeAsync() => await host.DisposeAsync();

    private Task<PropertyDto> Plot(string locality, PropertyPurpose purpose = PropertyPurpose.Sale) =>
        host.SendAs(CompanyA, new SavePropertyCommand(null, new PropertyInput
        {
            Purpose = purpose, Type = PropertyType.Plot, Locality = locality, Price = purpose == PropertyPurpose.Sale ? 12000000m : 25000m,
            PlotArea = new AreaInput(200, AreaUnit.SqYd),
        }));

    private Task<RequirementDto> Requirement(string lead, string name, string phone, string? contact = null) =>
        host.SendAs(CompanyA, new SaveRequirementCommand(null, new RequirementInput
        {
            LeadId = lead, ContactId = contact, LeadName = name, LeadPhone = phone, Purpose = PropertyPurpose.Sale, Types = [PropertyType.Plot], BudgetMax = 12500000m,
        }));

    private Task<PartyDto> Party(string name, string phone, string? lead = null) =>
        host.SendAs(CompanyA, new SavePartyCommand(null, new PartyInput { Name = name, Phone = phone, LeadId = lead, Relation = RelationKind.SonOf, RelativeName = "Ram" }));

    private static string Today => DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromMinutes(330)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private async Task<EnquiryDocument> Enquiry(string agent = "user-test", string? propertyId = null, string lead = "lead-1")
    {
        var id = ObjectId.GenerateNewId().ToString();
        var row = new EnquiryDocument
        {
            Id = id, Code = "E-" + id[^4..], Ref = "estate:" + id, OccurredAt = DateTime.UtcNow, Source = EnquirySource.Call, LeadId = lead, ContactId = "contact-" + lead,
            Name = "Rahul Verma", Phone = "919811122233", PropertyId = propertyId, AgentId = agent, SearchText = "rahul verma 919811122233",
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow,
        };
        await host.WithAsync(CompanyA, sp => sp.GetRequiredService<IEnquiryRepository>().AddAsync(row));
        return row;
    }

    private Task<VisitDto> Visit(DateTimeOffset at) => host.SendAs(CompanyA, new ScheduleVisitCommand(new VisitInput
    {
        PropertyId = plot.Id, RequirementId = requirement.Id, LeadId = "lead-1", LeadName = "Rahul", LeadPhone = "9811122233", At = at,
    }));

    private async Task<IMongoDatabase> DatabaseAsync()
    {
        IMongoDatabase db = null!;
        await host.WithAsync(CompanyA, sp =>
        {
            db = sp.GetRequiredService<IMongoDatabase>();
            return Task.CompletedTask;
        });
        return db;
    }

    private async Task<DeletePurgeReport> PurgeAsync(TimeSpan later, DeletePurgeOptions? options = null, ILogger<DeletedRowsPurge>? logger = null) =>
        await new DeletedRowsPurge(await DatabaseAsync(), options ?? new DeletePurgeOptions(), new ShiftedClock(later), logger ?? NullLogger<DeletedRowsPurge>.Instance)
            .RunOnceAsync(CancellationToken.None);

    private static async Task<string> Refused(Func<Task> act) => (await Assert.ThrowsAsync<ValidatorException>(act)).Message;

    // ── Parties ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_deleted_person_leaves_the_lists_waits_under_deleted_and_comes_back()
    {
        var party = await Party("Gaurav Mittal", "9888800000", "lead-9");
        Assert.Contains((await host.SendAs(CompanyA, new GetCustomersQuery(new EstateCustomerFilterInput()))).Items, c => c.LeadIds.Contains("lead-9"));

        Assert.True(await host.SendAs(CompanyA, new DeletePartyCommand(party.Id)));

        Assert.DoesNotContain(await host.SendAs(CompanyA, new GetPartiesQuery(null)), p => p.Id == party.Id);
        Assert.Empty(await host.SendAs(CompanyA, new GetPartiesQuery("98888")));
        Assert.Equal("Person not found.", await Refused(() => host.SendAs(CompanyA, new GetPartyQuery(party.Id))));
        Assert.DoesNotContain((await host.SendAs(CompanyA, new GetCustomersQuery(new EstateCustomerFilterInput()))).Items, c => c.LeadIds.Contains("lead-9"));

        var deleted = await host.SendAs(CompanyA, new GetDeletedPartiesQuery("98888"));
        var row = Assert.Single(deleted.Items);
        Assert.Equal((1, party.Id, "Gaurav Mittal", "S/o Ram", "919888800000", "dealer@example.test"),
            (deleted.Total, row.Id, row.Title, row.Detail, row.Phone, row.DeletedByName));
        Assert.NotNull(row.DeletedAt);
        Assert.Equal(row.DeletedAt!.Value.AddDays(90), row.PurgeAfter);
        Assert.Single((await host.SendAs(CompanyA, new GetDeletedPartiesQuery("gaurav"))).Items);
        Assert.Empty((await host.SendAs(CompanyA, new GetDeletedPartiesQuery("nobody"))).Items);
        Assert.Empty((await host.SendAs(CompanyB, new GetDeletedPartiesQuery(null))).Items);   // another company's
        Assert.Equal("Person not found.", await Refused(() => host.SendAs(CompanyA, new DeletePartyCommand(party.Id))));   // twice

        var back = await host.SendAs(CompanyA, new RestorePartyCommand(party.Id));
        Assert.Equal(("Gaurav Mittal", "919888800000"), (back.Name, back.Phone));
        Assert.Contains(await host.SendAs(CompanyA, new GetPartiesQuery(null)), p => p.Id == party.Id);
        Assert.Contains((await host.SendAs(CompanyA, new GetCustomersQuery(new EstateCustomerFilterInput()))).Items, c => c.LeadIds.Contains("lead-9"));
        Assert.Empty((await host.SendAs(CompanyA, new GetDeletedPartiesQuery(null))).Items);
        Assert.Equal("Deleted person not found.", await Refused(() => host.SendAs(CompanyA, new RestorePartyCommand(party.Id))));

        // The stored row: no day or name of the delete is left after a restore.
        var stored = await (await DatabaseAsync()).GetCollection<BsonDocument>("re_parties").Find(new BsonDocument("_id", ObjectId.Parse(party.Id))).SingleAsync();
        Assert.False(stored.Contains("deletedAt") || stored.Contains("deletedBy"));
        Assert.False(stored["isDeleted"].AsBoolean);
    }

    [Fact]
    public async Task A_person_on_a_deal_tenancy_or_brokerage_bill_is_kept_as_a_legal_record()
    {
        var seller = await Party("Harpreet Singh", "9814000001");
        var buyer = await Party("Anjali Sharma", "9814000002");
        var payer = await Party("Kamal Sharma", "9814000003");
        var billed = await Party("Rohit Bansal", "9814000004");
        await host.SendAs(CompanyA, new SetPropertyOwnersCommand(plot.Id, [new PropertyOwnerInput(seller.Id, null, HoldingKind.RegisteredSaleDeed)]));
        var deal = await host.SendAs(CompanyA, new SaveDealCommand(null, new DealInput
        {
            PropertyId = plot.Id, BuyerIds = [buyer.Id], Price = 12000000m,
            Payments = [new DealPaymentInput(PaymentMode.Imps, 100000m, "T2M1", null, Today, payer.Id)],
        }));
        await host.SendAs(CompanyA, new SaveBrokerageCommand(null, new BrokerageInput { DealId = deal.Id, Side = BrokerageSide.Buyer, PartyId = billed.Id }));

        Assert.Equal(EstateLegalRecords.OnDeal("Harpreet Singh", deal.Code), await Refused(() => host.SendAs(CompanyA, new DeletePartyCommand(seller.Id))));
        Assert.Equal(EstateLegalRecords.OnDeal("Anjali Sharma", deal.Code), await Refused(() => host.SendAs(CompanyA, new DeletePartyCommand(buyer.Id))));
        Assert.Equal(EstateLegalRecords.OnDeal("Kamal Sharma", deal.Code), await Refused(() => host.SendAs(CompanyA, new DeletePartyCommand(payer.Id))));
        var bill = await Refused(() => host.SendAs(CompanyA, new DeletePartyCommand(billed.Id)));
        Assert.StartsWith("Rohit Bansal is on brokerage bill BR/", bill);
        Assert.Contains("which is kept as a legal record", bill);

        var landlord = await Party("Jaswant Kaur", "9814000005");
        var tenant = await Party("Neha Arora", "9814000006");
        var flat = await Plot("Sector 71", PropertyPurpose.Rent);
        await host.SendAs(CompanyA, new SetPropertyOwnersCommand(flat.Id, [new PropertyOwnerInput(landlord.Id, null, HoldingKind.RegisteredSaleDeed)]));
        await host.SendAs(CompanyA, new SaveTenancyCommand(null, new TenancyInput
        {
            PropertyId = flat.Id, TenantIds = [tenant.Id], Rent = 25000m, StartDate = Today, Months = 11, RentDueDay = 1,
        }));
        Assert.Equal(EstateLegalRecords.OnTenancy("Neha Arora", flat.Code), await Refused(() => host.SendAs(CompanyA, new DeletePartyCommand(tenant.Id))));
        Assert.Equal(EstateLegalRecords.OnTenancy("Jaswant Kaur", flat.Code), await Refused(() => host.SendAs(CompanyA, new DeletePartyCommand(landlord.Id))));

        // Nothing changed: every one of them is still listed.
        var listed = (await host.SendAs(CompanyA, new GetPartiesQuery(null))).Select(p => p.Id).ToHashSet();
        Assert.True(new[] { seller.Id, buyer.Id, payer.Id, billed.Id, landlord.Id, tenant.Id }.All(listed.Contains));
        Assert.Empty((await host.SendAs(CompanyA, new GetDeletedPartiesQuery(null))).Items);
    }

    [Fact]
    public async Task An_owner_is_removed_from_the_property_first_and_ownership_history_stays()
    {
        var owner = await Party("Gaurav Mittal", "9888800000");
        await host.SendAs(CompanyA, new SetPropertyOwnersCommand(plot.Id, [new PropertyOwnerInput(owner.Id, null, HoldingKind.RegisteredSaleDeed)]));
        Assert.Equal(EstateLegalRecords.Owns("Gaurav Mittal", plot.Code), await Refused(() => host.SendAs(CompanyA, new DeletePartyCommand(owner.Id))));

        // Removed as owner, but an earlier transfer names them: the history is the property's legal record.
        var earlier = await Party("Old Owner", "9888800001");
        await host.WithAsync(CompanyA, async sp =>
        {
            var properties = sp.GetRequiredService<IPropertyRepository>();
            var p = await MongoDB.Driver.Linq.MongoQueryable.FirstAsync(properties.GetDocument(plot.Id));
            p.History.Add(new OwnershipRecordModel { FromNames = ["Old Owner"], FromPartyIds = [earlier.Id], ToNames = ["Gaurav Mittal"], ToPartyIds = [owner.Id] });
            await properties.UpdateAsync(p);
        });
        Assert.Equal(EstateLegalRecords.InHistory("Old Owner", plot.Code), await Refused(() => host.SendAs(CompanyA, new DeletePartyCommand(earlier.Id))));

        var other = await Party("Free Person", "9888800002");
        await host.SendAs(CompanyA, new SetPropertyOwnersCommand(plot.Id, [new PropertyOwnerInput(other.Id, null, HoldingKind.RegisteredSaleDeed)]));
        Assert.Equal(EstateLegalRecords.InHistory("Gaurav Mittal", plot.Code), await Refused(() => host.SendAs(CompanyA, new DeletePartyCommand(owner.Id))));
        Assert.Equal(EstateLegalRecords.Owns("Free Person", plot.Code), await Refused(() => host.SendAs(CompanyA, new DeletePartyCommand(other.Id))));
    }

    // ── Requirements and matching ────────────────────────────────────────────

    [Fact]
    public async Task A_deleted_requirement_leaves_lists_counts_matching_and_its_share_page()
    {
        var match = Assert.Single(await host.SendAs(CompanyA, new GetMatchesQuery(plot.Id, null, null)));
        Assert.Equal(requirement.Id, match.RequirementId);
        var share = await host.SendAs(CompanyA, new CreateShareCommand(plot.Id, requirement.Id));
        var before = await host.SendAs(CompanyA, new GetEstateDashboardQuery());
        Assert.Equal(1, before.ActiveRequirements);

        Assert.True(await host.SendAs(CompanyA, new DeleteRequirementCommand(requirement.Id)));

        Assert.Empty(await host.SendAs(CompanyA, new GetRequirementsQuery(null, null, null, null)));
        Assert.Equal("Requirement not found.", await Refused(() => host.SendAs(CompanyA, new GetRequirementQuery(requirement.Id))));
        Assert.Empty(await host.SendAs(CompanyA, new GetMatchesQuery(plot.Id, null, null)));
        Assert.Empty(await host.SendAs(CompanyA, new GetSharesQuery(plot.Id)));
        var after = await host.SendAs(CompanyA, new GetEstateDashboardQuery());
        Assert.Equal((0, 0), (after.ActiveRequirements, after.NewMatches));
        Assert.Empty((await host.SendAs(CompanyA, new GetCustomersQuery(new EstateCustomerFilterInput()))).Items);
        await Assert.ThrowsAsync<ValidatorException>(() => host.RunAsJobAsync(sp =>
            sp.GetRequiredService<IMediator>().Send(new GetSharedPropertyQuery(share.Token))));

        // Matching never offers a deleted requirement a new property.
        var another = await Plot("Sector 71");
        Assert.Empty(await host.SendAs(CompanyA, new GetMatchesQuery(another.Id, null, null)));

        var row = Assert.Single((await host.SendAs(CompanyA, new GetDeletedRequirementsQuery("rahul"))).Items);
        Assert.Equal(("Rahul", "919811122233"), (row.Title, row.Phone));
        Assert.Contains("plot for sale", row.Detail);
        Assert.Single((await host.SendAs(CompanyA, new GetDeletedRequirementsQuery("98111"))).Items);

        var back = await host.SendAs(CompanyA, new RestoreRequirementCommand(requirement.Id));
        Assert.Equal(1, back.NewMatches);   // the property added while it was deleted; its old match was shown, and stays so
        Assert.Equal(2, (await host.SendAs(CompanyA, new GetMatchesQuery(null, requirement.Id, null))).Count);
        Assert.Single(await host.SendAs(CompanyA, new GetSharesQuery(plot.Id)));
        await host.RunAsJobAsync(sp => sp.GetRequiredService<IMediator>().Send(new GetSharedPropertyQuery(share.Token)));
        Assert.Single((await host.SendAs(CompanyA, new GetCustomersQuery(new EstateCustomerFilterInput()))).Items);
        Assert.Equal(1, (await host.SendAs(CompanyA, new GetEstateDashboardQuery())).ActiveRequirements);
    }

    [Fact]
    public async Task A_requirement_that_became_a_deal_stays_but_its_visits_and_enquiries_can_go()
    {
        var buyer = await Party("Rahul", "9811122233", "lead-1");
        var seller = await Party("Gaurav Mittal", "9888800000");
        await host.SendAs(CompanyA, new SetPropertyOwnersCommand(plot.Id, [new PropertyOwnerInput(seller.Id, null, HoldingKind.RegisteredSaleDeed)]));
        var deal = await host.SendAs(CompanyA, new SaveDealCommand(null, new DealInput
        {
            PropertyId = plot.Id, BuyerIds = [buyer.Id], RequirementId = requirement.Id, LeadId = "lead-1", Price = 12000000m,
        }));
        Assert.Equal(EstateLegalRecords.RequirementOnDeal(deal.Code), await Refused(() => host.SendAs(CompanyA, new DeleteRequirementCommand(requirement.Id))));
        Assert.Single(await host.SendAs(CompanyA, new GetRequirementsQuery(null, null, null, null)));

        // The customer's visits and enquiries are not part of the deal's record.
        var visit = await Visit(DateTimeOffset.UtcNow.AddDays(1));
        var enquiry = await Enquiry(propertyId: plot.Id);
        Assert.True(await host.SendAs(CompanyA, new DeleteVisitCommand(visit.Id)));
        Assert.True(await host.SendAs(CompanyA, new DeleteEnquiryCommand(enquiry.Id)));
    }

    [Fact]
    public async Task An_agent_deletes_and_sees_only_their_own()
    {
        string[] agent = [EstatePermissions.RequirementManage];
        var mine = await host.SendAsMember(CompanyA, "agent-1", agent, new SaveRequirementCommand(null, new RequirementInput
        {
            LeadId = "lead-2", LeadName = "Asha", Purpose = PropertyPurpose.Sale, Types = [PropertyType.Plot],
        }));
        Assert.Equal("This customer is another agent's.", await Refused(() => host.SendAsMember(CompanyA, "agent-1", agent, new DeleteRequirementCommand(requirement.Id))));
        Assert.True(await host.SendAsMember(CompanyA, "agent-1", agent, new DeleteRequirementCommand(mine.Id)));
        await host.SendAs(CompanyA, new DeleteRequirementCommand(requirement.Id));

        var seen = await host.SendAsMember(CompanyA, "agent-1", agent, new GetDeletedRequirementsQuery(null));
        Assert.Equal(mine.Id, Assert.Single(seen.Items).Id);
        Assert.Equal(2, (await host.SendAs(CompanyA, new GetDeletedRequirementsQuery(null))).Total);   // a manager sees both
        Assert.Equal("This customer is another agent's.", await Refused(() => host.SendAsMember(CompanyA, "agent-1", agent, new RestoreRequirementCommand(requirement.Id))));

        var theirs = await Enquiry(agent: "agent-2");
        Assert.Equal("This enquiry is another agent's.", await Refused(() => host.SendAsMember(CompanyA, "agent-1", agent, new DeleteEnquiryCommand(theirs.Id))));
    }

    // ── Visits ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_deleted_visit_is_not_listed_or_reminded_and_comes_back()
    {
        var visit = await Visit(DateTimeOffset.UtcNow.AddMinutes(40));
        Assert.True(await host.SendAs(CompanyA, new DeleteVisitCommand(visit.Id)));

        Assert.Empty(await host.SendAs(CompanyA, new GetVisitsQuery(null, null, plot.Id, null, null)));
        await host.RunAsJobAsync(async sp => Assert.Equal(0, await sp.GetRequiredService<VisitReminders>().RunOnceAsync(CancellationToken.None)));
        var row = Assert.Single((await host.SendAs(CompanyA, new GetDeletedVisitsQuery(null))).Items);
        Assert.Equal("Rahul", row.Title);
        Assert.StartsWith(plot.Code + " visit on ", row.Detail);
        Assert.Equal("Visit not found.", await Refused(() => host.SendAs(CompanyA, new RescheduleVisitCommand(visit.Id, DateTimeOffset.UtcNow.AddDays(1)))));

        var back = await host.SendAs(CompanyA, new RestoreVisitCommand(visit.Id));
        Assert.Equal(VisitStatus.Scheduled, back.Status);
        Assert.Single(await host.SendAs(CompanyA, new GetVisitsQuery(null, null, plot.Id, null, null)));
        await host.RunAsJobAsync(async sp => Assert.Equal(1, await sp.GetRequiredService<VisitReminders>().RunOnceAsync(CancellationToken.None)));
    }

    // ── Enquiries ────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_deleted_enquiry_leaves_the_screen_and_its_counts_and_comes_back()
    {
        var enquiry = await Enquiry(propertyId: plot.Id);
        Assert.Equal(1, (await host.SendAs(CompanyA, new GetEnquiriesQuery(new EnquiryFilterInput()))).Total);

        Assert.True(await host.SendAs(CompanyA, new DeleteEnquiryCommand(enquiry.Id)));

        Assert.Equal(0, (await host.SendAs(CompanyA, new GetEnquiriesQuery(new EnquiryFilterInput()))).Total);
        Assert.Equal(0, (await host.SendAs(CompanyA, new GetEnquiryStatsQuery(new EnquiryFilterInput(), EnquiryBucket.Day, null, null))).Total);
        Assert.Equal(0, (await host.SendAs(CompanyA, new GetPropertyQuery(plot.Id))).Enquiries.Total);
        Assert.Equal(0, (await host.SendAs(CompanyA, new GetEstateDashboardQuery())).OpenEnquiries);
        Assert.Null(await host.SendAs(CompanyA, new GetEnquiryByRefQuery(enquiry.Ref)));
        var row = Assert.Single((await host.SendAs(CompanyA, new GetDeletedEnquiriesQuery("98111"))).Items);
        Assert.Equal(("Rahul Verma", enquiry.Code, "919811122233"), (row.Title, row.Detail, row.Phone));

        var back = await host.SendAs(CompanyA, new RestoreEnquiryCommand(enquiry.Id));
        Assert.Equal(enquiry.Code, back.Code);
        Assert.Equal(1, (await host.SendAs(CompanyA, new GetEnquiriesQuery(new EnquiryFilterInput()))).Total);
        Assert.Equal(1, (await host.SendAs(CompanyA, new GetPropertyQuery(plot.Id))).Enquiries.Total);
    }

    // ── The purge ────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_purge_removes_rows_deleted_90_days_ago_with_their_matches_and_shares()
    {
        var party = await Party("Gaurav Mittal", "9888800000");
        var visit = await Visit(DateTimeOffset.UtcNow.AddDays(1));
        var enquiry = await Enquiry();
        var share = await host.SendAs(CompanyA, new CreateShareCommand(plot.Id, requirement.Id));
        var kept = await Requirement("lead-5", "Kept", "9811100000");   // not deleted
        await host.SendAs(CompanyA, new DeletePartyCommand(party.Id));
        await host.SendAs(CompanyA, new DeleteVisitCommand(visit.Id));
        await host.SendAs(CompanyA, new DeleteEnquiryCommand(enquiry.Id));
        await host.SendAs(CompanyA, new DeleteRequirementCommand(requirement.Id));
        var db = await DatabaseAsync();
        long Count(string collection) => db.GetCollection<BsonDocument>(collection).CountDocuments(FilterDefinition<BsonDocument>.Empty);
        Assert.Equal((2L, 1L), (Count("re_matches"), Count("re_shares")));

        // 89 days on: still waiting, nothing removed.
        var early = await PurgeAsync(TimeSpan.FromDays(89));
        Assert.Equal((0L, 0L, 0L, 0L), (early.Parties, early.Requirements, early.Visits, early.Enquiries));
        Assert.Single((await host.SendAs(CompanyA, new GetDeletedPartiesQuery(null))).Items);

        var report = await PurgeAsync(TimeSpan.FromDays(91));
        Assert.Equal((1L, 1L, 1L, 1L, 1L, 1L), (report.Parties, report.Requirements, report.Matches, report.Shares, report.Visits, report.Enquiries));
        Assert.Equal((0L, 0L), (report.KeptOnLegalRecord, report.Undated));
        Assert.Empty((await host.SendAs(CompanyA, new GetDeletedPartiesQuery(null))).Items);
        Assert.Empty((await host.SendAs(CompanyA, new GetDeletedRequirementsQuery(null))).Items);
        Assert.Empty((await host.SendAs(CompanyA, new GetDeletedVisitsQuery(null))).Items);
        Assert.Empty((await host.SendAs(CompanyA, new GetDeletedEnquiriesQuery(null))).Items);
        Assert.Equal("Deleted requirement not found.", await Refused(() => host.SendAs(CompanyA, new RestoreRequirementCommand(requirement.Id))));
        Assert.Equal(0, db.GetCollection<BsonDocument>("re_shares").CountDocuments(new BsonDocument("token", share.Token)));
        // The live requirement and its match are untouched.
        Assert.Equal(kept.Id, Assert.Single(await host.SendAs(CompanyA, new GetRequirementsQuery(null, null, null, null))).Id);
        Assert.Equal(kept.Id, Assert.Single(await host.SendAs(CompanyA, new GetMatchesQuery(plot.Id, null, null))).RequirementId);

        var again = await PurgeAsync(TimeSpan.FromDays(91));   // idempotent
        Assert.Equal((0L, 0L, 0L), (again.Parties, again.Requirements, again.Matches));
    }

    [Fact]
    public async Task Report_only_removes_nothing_and_logs_what_is_past_the_window_per_collection()
    {
        var party = await Party("Gaurav Mittal", "9888800000");
        var onDeal = await Party("Kept On Deal", "9888800001");
        var visit = await Visit(DateTimeOffset.UtcNow.AddDays(1));
        var enquiry = await Enquiry();
        await host.SendAs(CompanyA, new CreateShareCommand(plot.Id, requirement.Id));
        await host.SendAs(CompanyA, new DeletePartyCommand(party.Id));
        await host.SendAs(CompanyA, new DeletePartyCommand(onDeal.Id));
        await host.SendAs(CompanyA, new DeleteVisitCommand(visit.Id));
        await host.SendAs(CompanyA, new DeleteEnquiryCommand(enquiry.Id));
        await host.SendAs(CompanyA, new DeleteRequirementCommand(requirement.Id));
        await host.WithAsync(CompanyA, sp => sp.GetRequiredService<IDealRepository>().AddAsync(new DealDocument
        {
            Id = ObjectId.GenerateNewId().ToString(), Code = "D-9998", PropertyId = plot.Id, AgentId = "user-test", BuyerIds = [onDeal.Id],
        }));
        var db = await DatabaseAsync();
        await db.GetCollection<BsonDocument>("re_visits").InsertOneAsync(new BsonDocument
            { { "_id", ObjectId.GenerateNewId() }, { "companyId", CompanyA }, { "leadId", "x" }, { "agentId", "a" }, { "isDeleted", true } });
        long Count(string collection) => db.GetCollection<BsonDocument>(collection).CountDocuments(FilterDefinition<BsonDocument>.Empty);
        var before = (Count("re_parties"), Count("re_requirements"), Count("re_matches"), Count("re_shares"), Count("re_visits"), Count("re_enquiries"));
        var reportOnly = new DeletePurgeOptions { ReportOnly = true };

        // 89 days on: nothing is past the window yet.
        var early = await PurgeAsync(TimeSpan.FromDays(89), reportOnly);
        Assert.Equal((true, 0L, 0L, 0L, 0L, 0L, 0L), (early.ReportOnly, early.Parties, early.Requirements, early.Matches, early.Shares, early.Visits, early.Enquiries));

        // 91 days on: every count is what a real run would remove, and nothing is removed.
        var log = new ListLogger<DeletedRowsPurge>();
        var report = await PurgeAsync(TimeSpan.FromDays(91), reportOnly, log);
        Assert.Equal((true, 1L, 1L, 1L, 1L, 1L, 1L, 1L, 1L),
            (report.ReportOnly, report.Parties, report.Requirements, report.Matches, report.Shares, report.Visits, report.Enquiries, report.KeptOnLegalRecord, report.Undated));
        Assert.Equal(before, (Count("re_parties"), Count("re_requirements"), Count("re_matches"), Count("re_shares"), Count("re_visits"), Count("re_enquiries")));
        Assert.Equal(2, (await host.SendAs(CompanyA, new GetDeletedPartiesQuery(null))).Items.Count);
        var line = Assert.Single(log.Lines);
        Assert.Contains("REPORT ONLY", line);
        Assert.Contains("Past 90 days", line);
        Assert.Contains("re_parties 1, re_requirements 1, re_matches 1, re_shares 1, re_visits 1, re_enquiries 1", line);
        Assert.Contains("would keep 1 still on a legal record; 1 rows deleted before dates were kept", line);

        // Switched back (the default): the same rows go, as before.
        Assert.False(new DeletePurgeOptions().ReportOnly);
        var purged = await PurgeAsync(TimeSpan.FromDays(91));
        Assert.Equal((false, 1L, 1L, 1L, 1L, 1L, 1L, 1L, 1L),
            (purged.ReportOnly, purged.Parties, purged.Requirements, purged.Matches, purged.Shares, purged.Visits, purged.Enquiries, purged.KeptOnLegalRecord, purged.Undated));
        Assert.Equal((before.Item1 - 1, before.Item2 - 1, before.Item3 - 1, before.Item4 - 1, before.Item5 - 1, before.Item6 - 1),
            (Count("re_parties"), Count("re_requirements"), Count("re_matches"), Count("re_shares"), Count("re_visits"), Count("re_enquiries")));
    }

    [Fact]
    public async Task The_purge_never_touches_rows_deleted_before_dates_were_kept_and_can_be_off()
    {
        var db = await DatabaseAsync();
        // As on prod today: soft-deleted with no deletedAt (none of these could be deleted before, but a script might have).
        var oldParty = new BsonDocument { { "_id", ObjectId.GenerateNewId() }, { "companyId", CompanyA }, { "name", "Old" }, { "isDeleted", true }, { "version", 0L } };
        var oldVisit = new BsonDocument { { "_id", ObjectId.GenerateNewId() }, { "companyId", CompanyA }, { "leadId", "x" }, { "agentId", "a" }, { "isDeleted", true } };
        await db.GetCollection<BsonDocument>("re_parties").InsertOneAsync(oldParty);
        await db.GetCollection<BsonDocument>("re_visits").InsertOneAsync(oldVisit);
        var party = await Party("Gaurav Mittal", "9888800000");
        await host.SendAs(CompanyA, new DeletePartyCommand(party.Id));

        var report = await PurgeAsync(TimeSpan.FromDays(4000));
        Assert.Equal((1L, 2L), (report.Parties, report.Undated));
        Assert.Equal(1, db.GetCollection<BsonDocument>("re_parties").CountDocuments(new BsonDocument("_id", oldParty["_id"])));
        Assert.Equal(1, db.GetCollection<BsonDocument>("re_visits").CountDocuments(new BsonDocument("_id", oldVisit["_id"])));
        // Listed under "Deleted" without a day, never with a purge day.
        var old = Assert.Single((await host.SendAs(CompanyA, new GetDeletedPartiesQuery(null))).Items);
        Assert.Equal(("Old", null, null), (old.Title, old.DeletedAt, old.PurgeAfter));
    }

    [Fact]
    public async Task The_purge_keeps_a_deleted_person_or_requirement_found_on_a_legal_record()
    {
        var party = await Party("Gaurav Mittal", "9888800000");
        await host.SendAs(CompanyA, new DeletePartyCommand(party.Id));
        await host.SendAs(CompanyA, new DeleteRequirementCommand(requirement.Id));
        // Something put them on a deal after the delete (no screen does; a purge cannot be undone, so it checks again).
        await host.WithAsync(CompanyA, sp => sp.GetRequiredService<IDealRepository>().AddAsync(new DealDocument
        {
            Id = ObjectId.GenerateNewId().ToString(), Code = "D-9999", PropertyId = plot.Id, AgentId = "user-test", BuyerIds = [party.Id], RequirementId = requirement.Id,
        }));

        var report = await PurgeAsync(TimeSpan.FromDays(91));
        Assert.Equal((0L, 0L, 0L, 2L), (report.Parties, report.Requirements, report.Matches, report.KeptOnLegalRecord));
        Assert.Single((await host.SendAs(CompanyA, new GetDeletedPartiesQuery(null))).Items);
        Assert.Single((await host.SendAs(CompanyA, new GetDeletedRequirementsQuery(null))).Items);
    }

    [Fact]
    public async Task The_job_does_nothing_when_switched_off()
    {
        var off = new Infrastructure.Persistence.DeletePurgeJob(new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            new DeletePurgeOptions { Enabled = false }, NullLogger<Infrastructure.Persistence.DeletePurgeJob>.Instance);
        await off.StartAsync(CancellationToken.None);
        await off.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));   // returned: no purge, no daily loop (an enabled job never ends)
        Assert.True(off.ExecuteTask.IsCompletedSuccessfully);
        await off.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task The_purge_and_its_options_come_from_the_container()
    {
        await host.RunAsJobAsync(sp =>
        {
            var options = sp.GetRequiredService<DeletePurgeOptions>();
            Assert.Equal((true, 90, false), (options.Enabled, options.Days, options.ReportOnly));
            Assert.NotNull(sp.GetRequiredService<DeletedRowsPurge>());
            return Task.CompletedTask;
        });
        Assert.Equal(1, new DeletePurgeOptions { Days = 0 }.KeepDays);
    }
}

/// <summary>Keeps the formatted log lines at Information and above.</summary>
public sealed class ListLogger<T> : ILogger<T>
{
    public List<string> Lines { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (IsEnabled(logLevel)) Lines.Add(formatter(state, exception));
    }
}

/// <summary>The system clock moved by <paramref name="by"/> (the purge "later").</summary>
public sealed class ShiftedClock(TimeSpan by) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + by;
}
