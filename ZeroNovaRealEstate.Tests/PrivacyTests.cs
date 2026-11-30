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
/// The privacy door <c>POST /internal/privacy/export</c> (zeronova-core docs/privacy-requests.md): the map covers every
/// collection, the key gate, and one customer's part read from a real MongoDB (Mongo2Go): the records they are part of,
/// found through their party, lead and requirement ids, without other people's phones, witnesses, staff, or the sealed
/// Aadhaar.
/// </summary>
public sealed class PrivacyTests : IDisposable
{
    private const string Key = "privacy-key-0123456789abcdef";
    private const string A = "company-a";
    private const string B = "company-b";

    private readonly MongoDbRunner runner = MongoDbRunner.Start();
    private readonly IMongoDatabase db;

    public PrivacyTests() => db = new MongoClient(runner.ConnectionString).GetDatabase("estate-privacy-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose() => runner.Dispose();

    // ── The map ──────────────────────────────────────────────────────────────

    private static IEnumerable<Type> DocumentTypes() =>
        typeof(PartyDocument).Assembly.GetTypes().Where(t => t.GetCustomAttribute<DocumentNameAttribute>() is not null);

    [Fact]
    public void Every_collection_is_in_the_map_and_every_path_is_real()
    {
        Assert.Equal(24, DocumentTypes().Count());
        Assert.Empty(PersonDataMapCheck.Problems(EstateDataMap.Map, DocumentTypes()));
        Assert.Equal("realestate", EstateDataMap.Map.Service);
    }

    [Fact]
    public void Other_peoples_and_the_staffs_data_is_left_out_of_shared_records()
    {
        PersonDataSource Of(string collection) => EstateDataMap.Map.Sources.Single(s => s.Collection == collection);
        Assert.Equal(["agentId", "witnesses"], Of("re_deals").Omit);
        Assert.Contains("ownerPhones", Of("re_properties").Omit);
        Assert.Contains("holdLeadName", Of("re_properties").Omit);
        Assert.Contains("shareToken", Of("re_enquiries").Omit);
        Assert.Contains("agentName", Of("re_customers").Omit);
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
        var request = new HttpRequestMessage(HttpMethod.Post, PrivacyEndpoints.Route) { Content = JsonContent.Create(body) };
        if (key is not null) request.Headers.Add(PrivacyEndpoints.KeyHeader, key);
        return http.SendAsync(request);
    }

    [Fact]
    public async Task Without_a_configured_key_the_door_is_off()
    {
        var (app, http) = await StartAsync("");
        await using var _ = app;
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(http, new { companyId = A, phones = new[] { "+919876543210" } }, Key)).StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("wrong")]
    [InlineData(Key + "x")]
    public async Task A_missing_or_wrong_key_is_refused(string? key)
    {
        await SeedAsync();
        var (app, http) = await StartAsync(Key);
        await using var _ = app;
        var response = await PostAsync(http, new { companyId = A, phones = new[] { "+919876543210" } }, key);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.DoesNotContain("Asha", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_request_without_a_company_or_a_person_or_with_too_many_is_refused()
    {
        var (app, http) = await StartAsync(Key);
        await using var _ = app;
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, new { phones = new[] { "+919876543210" } }, Key)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, new { companyId = new string('x', 65), phones = new[] { "+91" } }, Key)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, new { companyId = A, phones = new[] { " " } }, Key)).StatusCode);
        var many = Enumerable.Range(0, 11).Select(i => $"+9198765432{i:00}").ToArray();
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, new { companyId = A, phones = many }, Key)).StatusCode);
    }

    [Fact]
    public async Task A_phone_gives_every_record_the_customer_is_part_of_and_nothing_of_anyone_else()
    {
        await SeedAsync();
        var (app, http) = await StartAsync(Key);
        await using var _ = app;

        var response = await PostAsync(http, new { companyId = A, phones = new[] { "+91 98765 43210" } }, Key);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var text = await response.Content.ReadAsStringAsync();
        var part = JsonNode.Parse(text)!.AsObject();
        Assert.Equal("realestate", (string?)part["service"]);
        Assert.Equal(
            ["You in the dealer's records", "Your customer summary", "Your enquiries", "What you are looking for", "Properties suggested to you",
             "Property lists shared with you", "Site visits", "Deals you are part of", "Brokerage bills to you", "Tenancies", "Properties you own or owned"],
            part["sections"]!.AsArray().Select(s => (string)s!["title"]!).ToArray());

        Assert.Contains("Asha Verma", text);
        Assert.Contains("\"aadhaarLast4\": \"1234\"", text);       // the last 4 only
        Assert.Contains("3BHK, east facing", text);              // her requirement (found by its lead phone)
        Assert.Contains("Liked the balcony", text);              // her visit
        Assert.Contains("Sold to Asha", text);                   // the deal she bought in
        Assert.Contains("Brokerage on Asha's purchase", text);
        Assert.Contains("Asha rents flat 4B", text);             // her tenancy
        Assert.Contains("Asha's own plot", text);                // a property she owns
        Assert.Contains("Wants a villa", text);                  // her enquiry, no contact yet

        Assert.DoesNotContain("SEALED-AADHAAR", text);           // never the sealed value
        Assert.DoesNotContain("SHARE-TOKEN", text);              // the share link's key
        Assert.DoesNotContain("Witness Mehta", text);
        Assert.DoesNotContain("919811111111", text);             // the co-owner's and the seller's phone
        Assert.DoesNotContain("Ravi's plot", text);              // not hers
        Assert.DoesNotContain("A stranger's enquiry", text);     // its contactId is empty too
        Assert.DoesNotContain("Company B", text);
        Assert.DoesNotContain("staff-7", text);
        Assert.DoesNotContain("Priya", text);
        Assert.DoesNotContain("companyId", text);
    }

    [Fact]
    public async Task An_email_finds_the_party_and_an_unknown_phone_gives_an_empty_part()
    {
        await SeedAsync();
        var (app, http) = await StartAsync(Key);
        await using var _ = app;

        var byEmail = JsonNode.Parse(await (await PostAsync(http, new { companyId = A, emails = new[] { "ASHA@example.TEST" } }, Key)).Content.ReadAsStringAsync())!;
        Assert.Contains("Deals you are part of", byEmail.ToJsonString());

        var nobody = JsonNode.Parse(await (await PostAsync(http, new { companyId = A, phones = new[] { "+14155550123" } }, Key)).Content.ReadAsStringAsync())!;
        Assert.Equal(0, (int)nobody["itemCount"]!);
    }

    private async Task SeedAsync()
    {
        var asha = ObjectId.GenerateNewId();
        var ravi = ObjectId.GenerateNewId();
        var requirement = ObjectId.GenerateNewId();
        var staff = new BsonDocument { { "changedById", "staff-7" }, { "changedByName", "Priya" }, { "changedByEmail", "priya@dealer.test" } };
        BsonDocument Row(string company, BsonDocument fields) => new BsonDocument { { "companyId", company }, { "createdBy", staff } }.AddRange(fields);
        IMongoCollection<BsonDocument> C(string name) => db.GetCollection<BsonDocument>(name);

        await C("re_parties").InsertManyAsync(
        [
            Row(A, new BsonDocument
            {
                { "_id", asha }, { "name", "Asha Verma" }, { "phone", "919876543210" }, { "email", "asha@example.test" }, { "leadId", "lead-asha" },
                { "contactId", "" }, { "aadhaarSealed", "SEALED-AADHAAR" }, { "aadhaarLast4", "1234" },
            }),
            Row(A, new BsonDocument { { "_id", ravi }, { "name", "Ravi" }, { "phone", "919811111111" }, { "leadId", "" }, { "contactId", "" } }),
            Row(B, new BsonDocument { { "name", "Company B's Asha" }, { "phone", "919876543210" } }),
        ]);
        await C("re_enquiries").InsertManyAsync(
        [
            Row(A, new BsonDocument { { "phone", "919876543210" }, { "contactId", "" }, { "leadId", "" }, { "message", "Wants a villa" }, { "shareToken", "SHARE-TOKEN" }, { "agentName", "Priya" } }),
            Row(A, new BsonDocument { { "phone", "919899999999" }, { "contactId", "" }, { "leadId", "" }, { "message", "A stranger's enquiry" } }),
        ]);
        await C("re_customers").InsertOneAsync(Row(A, new BsonDocument { { "phone", "919876543210" }, { "name", "Asha Verma" }, { "agentName", "Priya" }, { "agentId", "staff-7" } }));
        await C("re_requirements").InsertOneAsync(Row(A, new BsonDocument
        {
            { "_id", requirement }, { "leadId", "lead-asha" }, { "leadPhone", "919876543210" }, { "notes", "3BHK, east facing" }, { "agentId", "staff-7" },
        }));
        await C("re_matches").InsertOneAsync(Row(A, new BsonDocument { { "requirementId", requirement.ToString() }, { "propertyId", "p1" } }));
        await C("re_shares").InsertOneAsync(Row(A, new BsonDocument { { "requirementId", requirement.ToString() }, { "token", "SHARE-TOKEN" } }));
        await C("re_visits").InsertOneAsync(Row(A, new BsonDocument { { "requirementId", requirement.ToString() }, { "feedback", "Liked the balcony" }, { "agentId", "staff-7" } }));
        await C("re_deals").InsertOneAsync(Row(A, new BsonDocument
        {
            { "sellerIds", new BsonArray { ravi.ToString() } }, { "buyerIds", new BsonArray { asha.ToString() } }, { "notes", "Sold to Asha" },
            { "witnesses", new BsonArray { new BsonDocument { { "name", "Witness Mehta" }, { "address", "12 MG Road" } } } }, { "agentId", "staff-7" },
        }));
        await C("re_brokerages").InsertOneAsync(Row(A, new BsonDocument { { "partyId", asha.ToString() }, { "notes", "Brokerage on Asha's purchase" } }));
        await C("re_tenancies").InsertOneAsync(Row(A, new BsonDocument
        {
            { "landlordIds", new BsonArray { ravi.ToString() } }, { "tenantIds", new BsonArray { asha.ToString() } }, { "notes", "Asha rents flat 4B" }, { "agentId", "staff-7" },
        }));
        await C("re_properties").InsertManyAsync(
        [
            Row(A, new BsonDocument
            {
                { "title", "Asha's own plot" }, { "owners", new BsonArray { new BsonDocument { { "partyId", asha.ToString() } }, new BsonDocument { { "partyId", ravi.ToString() } } } },
                { "ownerPhones", new BsonArray { "919876543210", "919811111111" } }, { "holdLeadName", "Someone else" },
            }),
            Row(A, new BsonDocument { { "title", "Ravi's plot" }, { "owners", new BsonArray { new BsonDocument { { "partyId", ravi.ToString() } } } } }),
        ]);
    }
}
