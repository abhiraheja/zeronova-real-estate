using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Mongo2Go;
using MongoDB.Bson;
using MongoDB.Driver;
using ZeroNova_Packages.Privacy;
using ZeroNovaRealEstate.Api.Endpoints;
using ZeroNovaRealEstate.Domain.Documents;
using ZeroNovaRealEstate.Domain.Helper;
using ZeroNovaRealEstate.Infrastructure.Privacy;

namespace ZeroNovaRealEstate.Tests;

/// <summary>
/// The erase door <c>POST /internal/privacy/erase</c> (PS-3.2, zeronova-core docs/privacy-requests.md "Erase requests"):
/// the key gate, the refusals, a dry run that writes nothing, and a real erase on a real MongoDB (Mongo2Go): the person's
/// requirements, matches, shares, visits, enquiries and customer summary deleted; a party not on a legal record deleted;
/// a party on a deal minimised (contact details gone, the agreement's details kept); deals, tenancies, brokerage bills and
/// properties kept with the reason; their phone out of the owners' phones; another person and another company untouched;
/// and a second run finds nothing more.
/// </summary>
public sealed class PrivacyEraseTests : IDisposable
{
    private const string Key = "privacy-key-0123456789abcdef";
    private const string A = "company-a";
    private const string B = "company-b";
    private const string AshaPhone = "919876543210";
    private const string RaviPhone = "919811111111";

    private readonly MongoDbRunner runner = MongoDbRunner.Start();
    private readonly IMongoDatabase db;

    private readonly ObjectId asha = ObjectId.GenerateNewId();
    private readonly ObjectId ashaAgain = ObjectId.GenerateNewId();   // a second row for her, on no record
    private readonly ObjectId ravi = ObjectId.GenerateNewId();
    private readonly ObjectId requirement = ObjectId.GenerateNewId();

    public PrivacyEraseTests() => db = new MongoClient(runner.ConnectionString).GetDatabase("estate-erase-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose() => runner.Dispose();

    private IMongoCollection<BsonDocument> C(string name) => db.GetCollection<BsonDocument>(name);

    // ── The map ──────────────────────────────────────────────────────────────

    private static IEnumerable<Type> DocumentTypes() =>
        typeof(PartyDocument).Assembly.GetTypes().Where(t => t.GetCustomAttribute<DocumentNameAttribute>() is not null);

    [Fact]
    public void Every_export_source_has_its_erase_action()
    {
        var actions = EstateDataMap.Map.Sources.Where(s => s.Use == PersonDataUse.Export).ToDictionary(s => s.Collection, s => s.Erase);
        foreach (var deleted in new[] { "re_parties", "re_customers", "re_enquiries", "re_requirements", "re_matches", "re_shares", "re_visits" })
            Assert.Equal(PersonErasureAction.Delete, actions[deleted].Action);
        foreach (var legal in new[] { "re_deals", "re_brokerages", "re_tenancies" })
            Assert.Equal(EstateDataMap.LegalRecordReason, actions[legal].Reason);
        Assert.Equal(EstateDataMap.PropertyStockReason, actions["re_properties"].Reason);
        Assert.Equal(11, actions.Count);

        // The parties are erased apart from the rest; no source of the map has files (photos and papers are the dealer's).
        Assert.DoesNotContain(EstateDataMap.EraseMap.Sources, s => s.Collection == "re_parties");
        Assert.Equal(EstateDataMap.Map.Resolvers, EstateDataMap.EraseMap.Resolvers);
        Assert.All(EstateDataMap.Map.Sources, s => Assert.Empty(s.FileElements));
        Assert.Equal(["phone", "whatsApp", "email", "leadId", "contactId"], EstateDataMap.LegalPartyErase.Unset);
    }

    [Fact]
    public void The_party_minimise_and_the_owner_phones_removal_pass_the_package_check()
    {
        // The package checks one action per source: swap each extra action into the full map and check it.
        PersonDataMap With(string collection, Func<PersonDataSource, PersonDataSource> change) =>
            EstateDataMap.Map with { Sources = EstateDataMap.Map.Sources.Select(s => s.Collection == collection ? change(s) : s).ToList() };

        Assert.Empty(PersonDataMapCheck.Problems(With("re_parties", s => s.ErasedBy(EstateDataMap.LegalPartyErase)), DocumentTypes()));
        Assert.Empty(PersonDataMapCheck.Problems(With("re_properties", _ => EstateDataMap.OwnerPhonesMap.Sources.Single()), DocumentTypes()));
    }

    // ── The door ─────────────────────────────────────────────────────────────

    private async Task<(WebApplication App, HttpClient Http)> StartAsync(string serviceKey)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Privacy:ServiceKey"] = serviceKey });
        builder.Services.AddPrivacyEndpoint(builder.Configuration);
        builder.Services.AddSingleton(db);
        var app = builder.Build();
        app.MapPrivacyEndpoints();
        await app.StartAsync();
        return (app, app.GetTestClient());
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient http, object body, string? key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, PrivacyEndpoints.EraseRoute) { Content = JsonContent.Create(body) };
        if (key is not null) request.Headers.Add(PrivacyEndpoints.KeyHeader, key);
        return http.SendAsync(request);
    }

    private static async Task<JsonObject> EraseAsync(HttpClient http, object body)
    {
        var response = await PostAsync(http, body, Key);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
    }

    private static string[] Rows(JsonObject result) =>
        result["collections"]!.AsArray().Select(c => $"{(string)c!["collection"]!} {(string)c["action"]!} {(long)c["rows"]!}").ToArray();

    [Fact]
    public async Task Without_a_configured_key_the_door_is_off()
    {
        await SeedAsync();
        var (app, http) = await StartAsync("");
        await using var _ = app;
        var response = await PostAsync(http, new { companyId = A, phones = new[] { "+" + AshaPhone }, dryRun = false }, Key);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(2, await C("re_parties").CountDocumentsAsync(Mine()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("wrong")]
    [InlineData(Key + "x")]
    public async Task A_missing_or_wrong_key_is_refused_and_nothing_is_erased(string? key)
    {
        await SeedAsync();
        var (app, http) = await StartAsync(Key);
        await using var _ = app;
        var response = await PostAsync(http, new { companyId = A, phones = new[] { "+" + AshaPhone }, dryRun = false }, key);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(2, await C("re_parties").CountDocumentsAsync(Mine()));
        Assert.Equal(1, await C("re_requirements").CountDocumentsAsync(new BsonDocument("_id", requirement)));
    }

    [Fact]
    public async Task A_request_without_a_company_a_person_or_dryRun_or_with_too_many_keys_is_refused()
    {
        await SeedAsync();
        var (app, http) = await StartAsync(Key);
        await using var _ = app;
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, new { phones = new[] { "+" + AshaPhone }, dryRun = true }, Key)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, new { companyId = A, phones = new[] { " " }, dryRun = true }, Key)).StatusCode);
        // No dryRun: refused, never taken as a real erase.
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, new { companyId = A, phones = new[] { "+" + AshaPhone } }, Key)).StatusCode);
        var ids = Enumerable.Range(0, PrivacyEndpoints.MaxIds + 1).Select(_ => ObjectId.GenerateNewId().ToString()).ToArray();
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, new { companyId = A, ids, dryRun = true }, Key)).StatusCode);
        var phones = Enumerable.Range(0, 11).Select(i => $"+9198765432{i:00}").ToArray();
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, new { companyId = A, phones, dryRun = true }, Key)).StatusCode);
        Assert.Equal(2, await C("re_parties").CountDocumentsAsync(Mine()));
    }

    /// <summary>What a real erase of Asha by her phone does, collection by collection.</summary>
    private static readonly string[] Expected =
    [
        "re_parties minimise 1",       // on the deal, the tenancy and the brokerage bill
        "re_parties delete 1",         // her second row, on no record
        "re_customers delete 1",
        "re_enquiries delete 1",
        "re_requirements delete 1",
        "re_matches delete 1",
        "re_shares delete 1",
        "re_visits delete 1",
        "re_deals keep 1",
        "re_brokerages keep 1",
        "re_tenancies keep 1",
        "re_properties keep 1",
        "re_properties remove-entries 1",   // her phone out of the owners' phones
    ];

    [Fact]
    public async Task A_dry_run_counts_what_a_real_erase_does_and_writes_nothing()
    {
        await SeedAsync();
        var before = await SnapshotAsync();
        var (app, http) = await StartAsync(Key);
        await using var _ = app;

        var dry = await EraseAsync(http, new { companyId = A, phones = new[] { "+" + AshaPhone }, dryRun = true });

        Assert.Equal("realestate", (string?)dry["service"]);
        Assert.True((bool)dry["dryRun"]!);
        Assert.Equal(0, (int)dry["filesErased"]!);
        Assert.Equal(Expected, Rows(dry));
        Assert.Equal(before, await SnapshotAsync());

        var real = await EraseAsync(http, new { companyId = A, phones = new[] { "+" + AshaPhone }, dryRun = false });
        Assert.False((bool)real["dryRun"]!);
        Assert.Equal(Rows(dry), Rows(real));
        var kept = real["collections"]!.AsArray().Where(c => (string)c!["action"]! == "keep").ToList();
        Assert.All(kept.Take(3), c => Assert.Equal(EstateDataMap.LegalRecordReason, (string?)c!["reason"]));
        Assert.Equal(EstateDataMap.PropertyStockReason, (string?)kept[3]!["reason"]);
        Assert.All(real["collections"]!.AsArray().Where(c => (string)c!["action"]! != "keep"), c => Assert.Null(c!["reason"]));
    }

    [Fact]
    public async Task A_real_erase_deletes_her_rows_minimises_her_party_on_a_legal_record_and_keeps_the_records()
    {
        await SeedAsync();
        var (app, http) = await StartAsync(Key);
        await using var _ = app;

        var result = await EraseAsync(http, new { companyId = A, phones = new[] { "+" + AshaPhone }, dryRun = false });
        Assert.Equal(Expected, Rows(result));

        // Her party on the deal: the agreement's details stay, the contact details and lead links go.
        var party = await C("re_parties").Find(new BsonDocument("_id", asha)).SingleAsync();
        foreach (var gone in new[] { "phone", "whatsApp", "email", "leadId", "contactId" })
            Assert.False(party.Contains(gone), gone);
        Assert.Equal("Asha Verma", party["name"].AsString);
        Assert.Equal("Mohan Verma", party["relativeName"].AsString);
        Assert.Equal("4B, Palm Court", party["address"].AsString);
        Assert.Equal("SEALED-AADHAAR", party["aadhaarSealed"].AsString);
        Assert.Equal("SEALED-PAN", party["panSealed"].AsString);
        Assert.Equal(BsonType.DateTime, party["minimisedAt"].BsonType);
        // Her second row, on no record, is gone.
        Assert.Equal(0, await C("re_parties").CountDocumentsAsync(new BsonDocument("_id", ashaAgain)));

        // Her own rows are gone.
        foreach (var collection in new[] { "re_customers", "re_requirements", "re_matches", "re_shares", "re_visits" })
            Assert.Equal(0, await C(collection).CountDocumentsAsync(new BsonDocument("companyId", A)));
        Assert.Equal(["A stranger's enquiry"], (await C("re_enquiries").Find(new BsonDocument("companyId", A)).ToListAsync()).Select(e => e["message"].AsString));

        // The legal records and the dealer's stock stay as they were; only her phone leaves the owners' phones.
        Assert.Equal("Sold to Asha", (await C("re_deals").Find(FilterDefinition<BsonDocument>.Empty).SingleAsync())["notes"].AsString);
        Assert.Equal(1, await C("re_brokerages").CountDocumentsAsync(new BsonDocument("partyId", asha.ToString())));
        Assert.Equal(1, await C("re_tenancies").CountDocumentsAsync(new BsonDocument("tenantIds", asha.ToString())));
        var plot = await C("re_properties").Find(new BsonDocument("title", "Asha's own plot")).SingleAsync();
        Assert.Equal([RaviPhone], plot["ownerPhones"].AsBsonArray.Select(p => p.AsString));
        Assert.Equal(2, plot["owners"].AsBsonArray.Count);

        // Ravi (the seller) and company B are untouched.
        var raviRow = await C("re_parties").Find(new BsonDocument("_id", ravi)).SingleAsync();
        Assert.Equal(RaviPhone, raviRow["phone"].AsString);
        Assert.False(raviRow.Contains("minimisedAt"));
        Assert.Equal(1, await C("re_parties").CountDocumentsAsync(new BsonDocument { { "companyId", B }, { "phone", AshaPhone } }));
        Assert.Equal(1, await C("re_enquiries").CountDocumentsAsync(new BsonDocument { { "companyId", B }, { "phone", AshaPhone } }));
        Assert.Equal(1, await C("re_requirements").CountDocumentsAsync(new BsonDocument("companyId", B)));
    }

    [Fact]
    public async Task Erasing_again_finds_nothing_more_and_changes_nothing()
    {
        await SeedAsync();
        var (app, http) = await StartAsync(Key);
        await using var _ = app;
        await EraseAsync(http, new { companyId = A, phones = new[] { "+" + AshaPhone }, dryRun = false });
        var after = await SnapshotAsync();

        // By phone she is no longer found at all; by her party id only the kept records are (still held, so counted).
        var again = await EraseAsync(http, new { companyId = A, phones = new[] { "+" + AshaPhone }, dryRun = false });
        Assert.Empty(Rows(again));
        var byId = await EraseAsync(http, new { companyId = A, ids = new[] { asha.ToString() }, dryRun = false });
        Assert.Equal(["re_deals keep 1", "re_brokerages keep 1", "re_tenancies keep 1", "re_properties keep 1"], Rows(byId));
        Assert.Equal(after, await SnapshotAsync());
    }

    [Fact]
    public async Task An_email_finds_her_party_and_a_party_on_no_legal_record_is_deleted()
    {
        await SeedAsync();
        await C("re_deals").DeleteManyAsync(FilterDefinition<BsonDocument>.Empty);
        await C("re_tenancies").DeleteManyAsync(FilterDefinition<BsonDocument>.Empty);
        await C("re_brokerages").DeleteManyAsync(FilterDefinition<BsonDocument>.Empty);
        await C("re_properties").DeleteManyAsync(FilterDefinition<BsonDocument>.Empty);
        var (app, http) = await StartAsync(Key);
        await using var _ = app;

        var result = await EraseAsync(http, new { companyId = A, emails = new[] { "ASHA@example.TEST" }, dryRun = false });

        Assert.Contains("re_parties delete 1", Rows(result));
        Assert.DoesNotContain(Rows(result), r => r.Contains("minimise"));
        Assert.Equal(0, await C("re_parties").CountDocumentsAsync(new BsonDocument("_id", asha)));
        // Her lead (found through the party) takes her requirement with it.
        Assert.Equal(0, await C("re_requirements").CountDocumentsAsync(new BsonDocument("companyId", A)));
        Assert.Equal(1, await C("re_parties").CountDocumentsAsync(new BsonDocument("_id", ravi)));
    }

    [Fact]
    public async Task The_legal_record_rule_is_the_staff_delete_rule()
    {
        await SeedAsync();
        var onRecords = await EstateLegalParties.FindAsync(db, [asha.ToString(), ashaAgain.ToString(), ravi.ToString()], A, CancellationToken.None);
        Assert.Equal(new[] { asha.ToString(), ravi.ToString() }.Order(), onRecords.Order());
        // Another company's records never count.
        Assert.Empty(await EstateLegalParties.FindAsync(db, [asha.ToString()], B, CancellationToken.None));
    }

    // ── Data ─────────────────────────────────────────────────────────────────

    private FilterDefinition<BsonDocument> Mine() =>
        Builders<BsonDocument>.Filter.In("_id", new[] { asha, ashaAgain });

    /// <summary>Every row of every seeded collection, to show nothing changed.</summary>
    private async Task<string> SnapshotAsync()
    {
        var all = new List<string>();
        foreach (var name in (await (await db.ListCollectionNamesAsync()).ToListAsync()).Order())
            all.AddRange((await C(name).Find(FilterDefinition<BsonDocument>.Empty).Sort(new BsonDocument("_id", 1)).ToListAsync()).Select(d => name + d.ToJson()));
        return string.Join("\n", all);
    }

    private async Task SeedAsync()
    {
        BsonDocument Row(string company, BsonDocument fields) => new BsonDocument { { "companyId", company } }.AddRange(fields);

        await C("re_parties").InsertManyAsync(
        [
            Row(A, new BsonDocument
            {
                { "_id", asha }, { "name", "Asha Verma" }, { "relativeName", "Mohan Verma" }, { "phone", AshaPhone }, { "whatsApp", AshaPhone },
                { "email", "asha@example.test" }, { "address", "4B, Palm Court" }, { "leadId", "lead-asha" }, { "contactId", "contact-asha" },
                { "aadhaarSealed", "SEALED-AADHAAR" }, { "aadhaarLast4", "1234" }, { "panSealed", "SEALED-PAN" }, { "panLast4", "567F" },
            }),
            Row(A, new BsonDocument { { "_id", ashaAgain }, { "name", "Asha V" }, { "phone", AshaPhone }, { "leadId", "" }, { "contactId", "" } }),
            Row(A, new BsonDocument { { "_id", ravi }, { "name", "Ravi" }, { "phone", RaviPhone }, { "leadId", "" }, { "contactId", "" } }),
            Row(B, new BsonDocument { { "name", "Company B's Asha" }, { "phone", AshaPhone }, { "leadId", "lead-asha" } }),
        ]);
        await C("re_enquiries").InsertManyAsync(
        [
            Row(A, new BsonDocument { { "phone", AshaPhone }, { "contactId", "" }, { "leadId", "" }, { "message", "Wants a villa" } }),
            Row(A, new BsonDocument { { "phone", "919899999999" }, { "contactId", "" }, { "leadId", "" }, { "message", "A stranger's enquiry" } }),
            Row(B, new BsonDocument { { "phone", AshaPhone }, { "contactId", "" }, { "leadId", "" }, { "message", "Company B's enquiry" } }),
        ]);
        await C("re_customers").InsertOneAsync(Row(A, new BsonDocument { { "phone", AshaPhone }, { "name", "Asha Verma" }, { "partyIds", new BsonArray { asha.ToString() } } }));
        await C("re_requirements").InsertManyAsync(
        [
            Row(A, new BsonDocument { { "_id", requirement }, { "leadId", "lead-asha" }, { "leadPhone", AshaPhone }, { "notes", "3BHK, east facing" } }),
            Row(B, new BsonDocument { { "leadId", "lead-asha" }, { "leadPhone", AshaPhone }, { "notes", "Company B's requirement" } }),
        ]);
        await C("re_matches").InsertOneAsync(Row(A, new BsonDocument { { "requirementId", requirement.ToString() }, { "propertyId", "p1" } }));
        await C("re_shares").InsertOneAsync(Row(A, new BsonDocument { { "requirementId", requirement.ToString() }, { "token", "SHARE-TOKEN" } }));
        await C("re_visits").InsertOneAsync(Row(A, new BsonDocument { { "requirementId", requirement.ToString() }, { "feedback", "Liked the balcony" } }));
        await C("re_deals").InsertOneAsync(Row(A, new BsonDocument
        {
            { "sellerIds", new BsonArray { ravi.ToString() } }, { "buyerIds", new BsonArray { asha.ToString() } }, { "requirementId", requirement.ToString() },
            { "notes", "Sold to Asha" },
        }));
        await C("re_brokerages").InsertOneAsync(Row(A, new BsonDocument { { "partyId", asha.ToString() }, { "notes", "Brokerage on Asha's purchase" } }));
        await C("re_tenancies").InsertOneAsync(Row(A, new BsonDocument
        {
            { "landlordIds", new BsonArray { ravi.ToString() } }, { "tenantIds", new BsonArray { asha.ToString() } }, { "notes", "Asha rents flat 4B" },
        }));
        await C("re_properties").InsertManyAsync(
        [
            Row(A, new BsonDocument
            {
                { "title", "Asha's own plot" }, { "isDeleted", false },
                { "owners", new BsonArray { new BsonDocument { { "partyId", asha.ToString() } }, new BsonDocument { { "partyId", ravi.ToString() } } } },
                { "ownerPhones", new BsonArray { AshaPhone, RaviPhone } },
            }),
            Row(A, new BsonDocument { { "title", "Ravi's plot" }, { "owners", new BsonArray { new BsonDocument { { "partyId", ravi.ToString() } } } } }),
        ]);
    }
}
