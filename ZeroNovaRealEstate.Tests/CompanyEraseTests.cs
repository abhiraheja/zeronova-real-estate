using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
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
using ZeroNovaRealEstate.Infrastructure.Documents;
using ZeroNovaRealEstate.Infrastructure.Privacy;
using ZeroNovaRealEstate.Models.Configuration;

namespace ZeroNovaRealEstate.Tests;

/// <summary>
/// The company exit door <c>POST /internal/privacy/erase-company</c> (PS-4.4): the key gate, the package's 400s, a dry
/// run that writes nothing and deletes no file, and a real erase on a real MongoDB (Mongo2Go) that leaves no row of the
/// company in any collection of the database (legal records and a collection outside the map too), deletes its photos
/// and papers in zeronova-document-helper first, leaves another company untouched, and finds nothing a second time.
/// </summary>
public sealed class CompanyEraseTests : IDisposable
{
    private const string Key = "privacy-key-0123456789abcdef";
    private const string A = "company-a";
    private const string B = "company-b";

    /// <summary>A collection that is not in the map (an old or future one): it still loses the company's rows.</summary>
    private const string Unmapped = "re_legacy_imports";

    private const string PhotoUrl = "https://storage.googleapis.com/zeronova-public-dev/company-a/zeronova.real-estate.ai/i/real-estate/photos/1733_ab12cd.jpg";
    private const string PhotoKey = "zeronova.real-estate.ai/i/real-estate/photos/1733_ab12cd.jpg";
    private const string ProjectPhotoUrl = "https://cdn.zrnova.com/company-a/zeronova.real-estate.ai/i/real-estate/projects/1733_tower%20a.jpg";
    private const string ProjectPhotoKey = "zeronova.real-estate.ai/i/real-estate/projects/1733_tower a.jpg";
    private const string BrochureUrl = "https://storage.googleapis.com/zeronova-public-dev/company-a/zeronova.real-estate.ai/p/real-estate/projects/files/1733_x1.pdf";
    private const string SitePlanUrl = "https://storage.googleapis.com/zeronova-public-dev/company-a/zeronova.real-estate.ai/i/real-estate/projects/1733_site.png";
    private const string UpdatePhotoUrl = "https://storage.googleapis.com/zeronova-public-dev/company-a/zeronova.real-estate.ai/i/real-estate/projects/updates/1733_u1.jpg";
    private const string FloorPlanUrl = "https://storage.googleapis.com/zeronova-public-dev/company-a/zeronova.real-estate.ai/i/real-estate/projects/1733_plan.jpg";
    private const string PoliceKey = "zeronova.real-estate.ai/p/real-estate/tenancies/1733_police_form.pdf";
    private const string HandTypedLink = "https://example.test/my-photo.jpg";
    private const string OtherFeatureKey = "zeronova.settings.ai/i/logo/company.png";

    private readonly MongoDbRunner runner = MongoDbRunner.Start();
    private readonly IMongoDatabase db;
    private readonly FakeDocumentFiles documents = new();

    public CompanyEraseTests() => db = new MongoClient(runner.ConnectionString).GetDatabase("estate-exit-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose() => runner.Dispose();

    private IMongoCollection<BsonDocument> C(string name) => db.GetCollection<BsonDocument>(name);

    // ── The map ──────────────────────────────────────────────────────────────

    private static IEnumerable<Type> DocumentTypes() =>
        typeof(PartyDocument).Assembly.GetTypes().Where(t => t.GetCustomAttribute<DocumentNameAttribute>() is not null);

    [Fact]
    public void The_company_map_has_every_source_of_the_map_and_its_file_elements_are_stored_elements()
    {
        Assert.Equal(EstateDataMap.Map.Sources.Select(s => s.Collection), EstateDataMap.CompanyMap.Sources.Select(s => s.Collection));
        Assert.Equal(EstateDataMap.Map.Service, EstateDataMap.CompanyMap.Service);
        Assert.Equal(EstateDataMap.Map.TenantElement, EstateDataMap.CompanyMap.TenantElement);

        // Files are only the company map's: the person's map keeps none (photos and papers are the dealer's stock).
        Assert.All(EstateDataMap.Map.Sources, s => Assert.Empty(s.FileElements));
        var withFiles = EstateDataMap.CompanyMap.Sources.Where(s => s.FileElements.Count > 0).ToDictionary(s => s.Collection, s => s.FileElements);
        Assert.Equal(["re_projects", "re_properties", "re_tenancies", "re_unit_types"], withFiles.Keys.Order());
        Assert.All(EstateDataMap.CompanyMap.Sources.Where(s => s.FileElements.Count > 0), s => Assert.Equal(PersonDataUse.Export, s.Use));

        // The package's check: the file elements are real stored elements (the projects and unit types have no person
        // match, which only the person's map needs).
        var problems = PersonDataMapCheck.Problems(EstateDataMap.CompanyMap, DocumentTypes()).Where(p => !p.EndsWith("is Export with no match.", StringComparison.Ordinal));
        Assert.Empty(problems);
    }

    [Theory]
    [InlineData(PhotoUrl, PhotoKey)]
    [InlineData(ProjectPhotoUrl, ProjectPhotoKey)]
    [InlineData(PoliceKey, PoliceKey)]
    [InlineData("/" + PoliceKey, PoliceKey)]
    [InlineData(" " + PhotoKey + " ", PhotoKey)]
    [InlineData(OtherFeatureKey, OtherFeatureKey)]
    [InlineData(HandTypedLink, null)]
    [InlineData("https://storage.googleapis.com/bucket/company-a/zeronova.real-estate.ai", null)]
    [InlineData("ftp://host/company-a/zeronova.real-estate.ai/i/x.jpg", null)]
    [InlineData("photo.jpg", null)]
    [InlineData("", null)]
    public void A_stored_value_becomes_the_document_helper_key(string stored, string? key) =>
        Assert.Equal(key, EstateFileEraser.KeyOf(stored));

    [Fact]
    public async Task The_file_eraser_sends_only_real_estate_keys_once_for_the_company()
    {
        var eraser = new EstateFileEraser(documents, A);
        var deleted = await eraser.DeleteAsync([PhotoUrl, PhotoKey, PoliceKey, HandTypedLink, OtherFeatureKey], CancellationToken.None);

        Assert.Equal(2, deleted);
        var call = Assert.Single(documents.Calls);
        Assert.Equal(A, call.Company);
        Assert.Equal([PhotoKey, PoliceKey], call.Keys);
        Assert.Equal(2, eraser.Skipped);
        // Nothing to send: no call at all.
        Assert.Equal(0, await new EstateFileEraser(documents, A).DeleteAsync([HandTypedLink], CancellationToken.None));
        Assert.Single(documents.Calls);
    }

    // ── document-helper's client ────────────────────────────────────────────

    [Fact]
    public async Task The_client_sends_the_service_key_and_the_company_in_chunks_of_200()
    {
        var handler = new RecordingHandler(_ => (HttpStatusCode.OK, """{"success":true,"data":{"paths":3,"deleted":2,"missing":1,"objects":4}}"""));
        var client = new DocumentFilesClient(new HttpClient(handler),
            new DocumentsOptions { InternalUrl = "http://zeronova-document-helper:8080/", ServiceKey = " estate-docs-key " });

        var keys = Enumerable.Range(0, 450).Select(i => $"zeronova.real-estate.ai/i/real-estate/photos/{i}.jpg").ToList();
        Assert.Equal(6, await client.DeleteAsync(A, keys, CancellationToken.None));

        Assert.Equal(3, handler.Requests.Count);
        Assert.All(handler.Requests, r =>
        {
            Assert.Equal(HttpMethod.Post, r.Method);
            Assert.Equal("http://zeronova-document-helper:8080/internal/documents/delete", r.Uri);
            Assert.Equal("estate-docs-key", r.ServiceKey);
            Assert.Equal(A, r.Company);
        });
        Assert.Equal([200, 200, 50], handler.Requests.Select(r => JsonNode.Parse(r.Body)!["paths"]!.AsArray().Count));
        Assert.Equal(keys[200], (string?)JsonNode.Parse(handler.Requests[1].Body)!["paths"]![0]);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, """{"success":false,"errors":["The realestate service may not delete files under 'zeronova.real-estate.ai'."]}""")]
    [InlineData(HttpStatusCode.InternalServerError, "oops")]
    [InlineData(HttpStatusCode.OK, """{"success":false}""")]
    public async Task A_refusal_or_failure_of_document_helper_throws(HttpStatusCode status, string body)
    {
        var client = new DocumentFilesClient(new HttpClient(new RecordingHandler(_ => (status, body))),
            new DocumentsOptions { InternalUrl = "http://zeronova-document-helper:8080", ServiceKey = "k" });
        await Assert.ThrowsAsync<HttpRequestException>(() => client.DeleteAsync(A, [PhotoKey], CancellationToken.None));
    }

    [Fact]
    public void The_client_is_configured_only_with_the_internal_address_and_the_key()
    {
        Assert.False(new DocumentFilesClient(new HttpClient(), new DocumentsOptions { Url = "https://document-dev.zrnova.com", ServiceKey = "k" }).IsConfigured);
        Assert.False(new DocumentFilesClient(new HttpClient(), new DocumentsOptions { InternalUrl = "http://zeronova-document-helper:8080" }).IsConfigured);
        Assert.True(new DocumentFilesClient(new HttpClient(), new DocumentsOptions { InternalUrl = "http://zeronova-document-helper:8080", ServiceKey = "k" }).IsConfigured);
    }

    // ── The door ─────────────────────────────────────────────────────────────

    private async Task<(WebApplication App, HttpClient Http)> StartAsync(string serviceKey, IDocumentFiles? files)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Privacy:ServiceKey"] = serviceKey });
        builder.Services.AddPrivacyEndpoint(builder.Configuration);
        builder.Services.AddSingleton(db);
        if (files is not null) builder.Services.AddSingleton(files);
        var app = builder.Build();
        app.MapPrivacyEndpoints();
        await app.StartAsync();
        return (app, app.GetTestClient());
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient http, string? json, string? key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, PrivacyEndpoints.EraseCompanyRoute)
        {
            Content = new StringContent(json ?? string.Empty, Encoding.UTF8, "application/json"),
        };
        if (key is not null) request.Headers.Add(PrivacyEndpoints.KeyHeader, key);
        return http.SendAsync(request);
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient http, object body, string? key) =>
        PostAsync(http, System.Text.Json.JsonSerializer.Serialize(body), key);

    private static async Task<JsonObject> EraseAsync(HttpClient http, object body)
    {
        var response = await PostAsync(http, body, Key);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
    }

    private static SortedDictionary<string, (long Rows, int Files)> Rows(JsonObject result) =>
        new(result["collections"]!.AsArray().ToDictionary(c => (string)c!["collection"]!, c => ((long)c!["rows"]!, (int)c["files"]!)), StringComparer.Ordinal);

    private static string[] RowCounts(JsonObject result) => Rows(result).Select(r => $"{r.Key} {r.Value.Rows}").ToArray();

    private static string[] Lines(Dictionary<string, long> counts) => counts.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{c.Key} {c.Value}").ToArray();

    [Fact]
    public async Task Without_a_configured_key_the_door_is_off()
    {
        await SeedAsync();
        var before = await SnapshotAsync();
        var (app, http) = await StartAsync("", documents);
        await using var _ = app;
        var response = await PostAsync(http, new { companyId = A, dryRun = false, confirm = A }, Key);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(before, await SnapshotAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("wrong")]
    [InlineData(Key + "x")]
    public async Task A_missing_or_wrong_key_is_refused_and_nothing_is_erased(string? key)
    {
        await SeedAsync();
        var before = await SnapshotAsync();
        var (app, http) = await StartAsync(Key, documents);
        await using var _ = app;
        var response = await PostAsync(http, new { companyId = A, dryRun = false, confirm = A }, key);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(before, await SnapshotAsync());
        Assert.Empty(documents.Calls);
    }

    [Theory]
    [InlineData(null)]                                                       // no body
    [InlineData("""{"dryRun":true}""")]                                       // no company
    [InlineData("""{"companyId":"  ","dryRun":true}""")]                      // a blank company
    [InlineData("""{"companyId":"company-a"}""")]                             // no dryRun: never taken as a real run
    [InlineData("""{"companyId":"company-a","dryRun":false}""")]              // a real run without confirm
    [InlineData("""{"companyId":"company-a","dryRun":false,"confirm":"company-b"}""")]
    [InlineData("""{"companyId":"company-a","dryRun":false,"confirm":"COMPANY-A"}""")]
    [InlineData("""{"companyId":"company-a","dryRun":false,"confirm":" company-a"}""")]
    public async Task A_bad_request_is_refused_and_nothing_is_erased(string? json)
    {
        await SeedAsync();
        var before = await SnapshotAsync();
        var (app, http) = await StartAsync(Key, documents);
        await using var _ = app;
        var response = await PostAsync(http, json, Key);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await SnapshotAsync());
        Assert.Empty(documents.Calls);
    }

    [Fact]
    public async Task A_dry_run_counts_every_row_and_file_and_changes_nothing()
    {
        await SeedAsync();
        var before = await SnapshotAsync();
        var (app, http) = await StartAsync(Key, documents);
        await using var _ = app;

        // confirm is not needed on a dry run.
        var dry = await EraseAsync(http, new { companyId = A, dryRun = true });

        Assert.Equal("realestate", (string?)dry["service"]);
        Assert.True((bool)dry["dryRun"]!);
        Assert.Equal(0, (int)dry["filesErased"]!);
        Assert.Equal(Lines(await CountsAsync(A)), RowCounts(dry));
        Assert.Equal((2, 2), Rows(dry)["re_properties"]);   // the same photo on two rows is one file; the hand-typed link is counted too
        Assert.Equal((1, 5), Rows(dry)["re_projects"]);
        Assert.Equal((1, 1), Rows(dry)["re_unit_types"]);
        Assert.Equal((1, 1), Rows(dry)["re_tenancies"]);
        Assert.Equal((1, 0), Rows(dry)[Unmapped]);
        Assert.Equal(before, await SnapshotAsync());
        Assert.Empty(documents.Calls);
    }

    [Fact]
    public async Task A_real_erase_leaves_no_row_of_the_company_in_any_collection_deletes_its_files_first_and_leaves_the_other_company()
    {
        await SeedAsync();
        var otherBefore = await SnapshotAsync(B);
        var counts = await CountsAsync(A);
        var (app, http) = await StartAsync(Key, documents);
        await using var _ = app;

        var dry = await EraseAsync(http, new { companyId = A, dryRun = true });
        var real = await EraseAsync(http, new { companyId = A, dryRun = false, confirm = A });

        Assert.False((bool)real["dryRun"]!);
        Assert.Equal(Rows(dry), Rows(real));
        Assert.Equal(Lines(counts), RowCounts(real));
        Assert.Equal(EstateDataMap.Map.Sources.Count + 1, counts.Count);   // every collection of the map, and the unmapped one

        // Every collection of the database: nothing of company A is left, legal records and the unmapped one included.
        foreach (var name in await EstateCompanyEraser.CollectionsAsync(db, CancellationToken.None))
            Assert.True(await C(name).CountDocumentsAsync(new BsonDocument("companyId", A)) == 0, name);
        Assert.Contains("re_deals", counts.Keys);
        Assert.Contains("re_tenancies", counts.Keys);
        Assert.Contains("re_brokerages", counts.Keys);

        // Company B is exactly as it was, and so are the rows that belong to no company.
        Assert.Equal(otherBefore, await SnapshotAsync(B));
        Assert.Equal(1, await C("messaging_outbox").CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty));

        // The files: once each, as keys, for company A only; a hand-typed link and another feature's key are not sent.
        var call = Assert.Single(documents.Calls);
        Assert.Equal(A, call.Company);
        Assert.Equal(
            new[] { PhotoKey, ProjectPhotoKey, KeyOf(BrochureUrl), KeyOf(SitePlanUrl), KeyOf(UpdatePhotoUrl), KeyOf(FloorPlanUrl), PoliceKey }.Order(),
            call.Keys.Order());
        Assert.Equal(7, (int)real["filesErased"]!);
    }

    [Fact]
    public async Task Erasing_again_finds_nothing_and_deletes_no_file()
    {
        await SeedAsync();
        var (app, http) = await StartAsync(Key, documents);
        await using var _ = app;
        await EraseAsync(http, new { companyId = A, dryRun = false, confirm = A });
        var after = await SnapshotAsync();

        var again = await EraseAsync(http, new { companyId = A, dryRun = false, confirm = A });
        Assert.Empty(again["collections"]!.AsArray());
        Assert.Equal(0, (int)again["filesErased"]!);
        Assert.Single(documents.Calls);
        Assert.Equal(after, await SnapshotAsync());
    }

    [Fact]
    public async Task Files_and_no_document_helper_door_refuse_the_real_run_and_erase_nothing()
    {
        await SeedAsync();
        var before = await SnapshotAsync();
        var (app, http) = await StartAsync(Key, new FakeDocumentFiles { IsConfigured = false });
        await using var _ = app;

        // The dry run still counts.
        var dry = await EraseAsync(http, new { companyId = A, dryRun = true });
        Assert.Equal(5, Rows(dry)["re_projects"].Files);

        var response = await PostAsync(http, new { companyId = A, dryRun = false, confirm = A }, Key);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(before, await SnapshotAsync());
    }

    [Fact]
    public async Task A_company_without_files_is_erased_without_document_helper()
    {
        await SeedAsync();
        await C("re_properties").DeleteManyAsync(new BsonDocument { { "companyId", B }, { "photos", new BsonDocument("$exists", true) } });
        var (app, http) = await StartAsync(Key, null);
        await using var _ = app;

        var real = await EraseAsync(http, new { companyId = B, dryRun = false, confirm = B });
        Assert.Empty(await CountsAsync(B));
        Assert.Contains("re_parties", Rows(real).Keys);
        Assert.Equal(0, (int)real["filesErased"]!);
    }

    [Fact]
    public async Task A_failed_file_delete_erases_no_row()
    {
        await SeedAsync();
        var before = await SnapshotAsync();
        var (app, http) = await StartAsync(Key, new FakeDocumentFiles { Fail = true });
        await using var _ = app;

        var response = await PostAsync(http, new { companyId = A, dryRun = false, confirm = A }, Key);
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal(before, await SnapshotAsync());
    }

    // ── Data ─────────────────────────────────────────────────────────────────

    private static string KeyOf(string url) => EstateFileEraser.KeyOf(url)!;

    /// <summary>The company's rows, by collection, in every collection of the database that has any.</summary>
    private async Task<Dictionary<string, long>> CountsAsync(string company)
    {
        var counts = new Dictionary<string, long>();
        foreach (var name in await EstateCompanyEraser.CollectionsAsync(db, CancellationToken.None))
            if (await C(name).CountDocumentsAsync(new BsonDocument("companyId", company)) is > 0 and var n)
                counts[name] = n;
        return counts;
    }

    /// <summary>Every row (or, with a company, every row of that company) of every collection.</summary>
    private async Task<string> SnapshotAsync(string? company = null)
    {
        var filter = company is null ? new BsonDocument() : new BsonDocument("companyId", company);
        var all = new List<string>();
        foreach (var name in await EstateCompanyEraser.CollectionsAsync(db, CancellationToken.None))
            all.AddRange((await C(name).Find(filter).Sort(new BsonDocument("_id", 1)).ToListAsync()).Select(d => name + d.ToJson()));
        return string.Join("\n", all);
    }

    private static BsonDocument Photo(string value) => new() { { "key", value }, { "url", value } };

    private async Task SeedAsync()
    {
        // A row of both companies in every collection of the map.
        foreach (var source in EstateDataMap.Map.Sources)
            foreach (var company in new[] { A, B })
                await C(source.Collection).InsertOneAsync(new BsonDocument { { "companyId", company }, { "note", $"{source.Collection} of {company}" } });

        // Company A's files.
        await C("re_properties").InsertOneAsync(new BsonDocument
        {
            { "companyId", A }, { "title", "Unit 1204" }, { "projectId", "p1" },
            { "photos", new BsonArray { Photo(PhotoUrl), Photo(HandTypedLink) } },
        });
        await C("re_properties").UpdateOneAsync(new BsonDocument { { "companyId", A }, { "title", BsonNull.Value } },
            new BsonDocument("$set", new BsonDocument("photos", new BsonArray { Photo(PhotoUrl) })));
        await C("re_projects").UpdateOneAsync(new BsonDocument("companyId", A), new BsonDocument("$set", new BsonDocument
        {
            { "photos", new BsonArray { Photo(ProjectPhotoUrl), Photo(OtherFeatureKey) } },
            { "brochure", new BsonDocument { { "key", BrochureUrl }, { "url", BrochureUrl }, { "name", "Brochure" } } },
            { "sitePlan", Photo(SitePlanUrl) },
            { "updates", new BsonArray { new BsonDocument { { "id", "u1" }, { "photos", new BsonArray { Photo(UpdatePhotoUrl) } } } } },
        }));
        await C("re_unit_types").UpdateOneAsync(new BsonDocument("companyId", A), new BsonDocument("$set", new BsonDocument("floorPlan", Photo(FloorPlanUrl))));
        await C("re_tenancies").UpdateOneAsync(new BsonDocument("companyId", A), new BsonDocument("$set", new BsonDocument("policeDocument", Photo(PoliceKey))));
        await C("re_parties").UpdateOneAsync(new BsonDocument("companyId", A),
            new BsonDocument("$set", new BsonDocument { { "minimisedAt", DateTime.UtcNow }, { "aadhaarSealed", "SEALED" } }));

        // A collection outside the map, and the messaging outbox (a transport record with no company).
        await C(Unmapped).InsertManyAsync([new BsonDocument("companyId", A), new BsonDocument("companyId", B)]);
        await C("messaging_outbox").InsertOneAsync(new BsonDocument { { "topic", "lead-captured" }, { "payload", "{\"companyId\":\"company-a\"}" } });

        // Company B has files too: never sent.
        await C("re_properties").InsertOneAsync(new BsonDocument { { "companyId", B }, { "photos", new BsonArray { Photo(PhotoUrl.Replace("company-a", "company-b")) } } });
    }

    private sealed class FakeDocumentFiles : IDocumentFiles
    {
        public bool IsConfigured { get; init; } = true;
        public bool Fail { get; init; }
        public List<(string Company, List<string> Keys)> Calls { get; } = [];

        public Task<int> DeleteAsync(string companyId, IReadOnlyList<string> keys, CancellationToken ct)
        {
            if (Fail) throw new HttpRequestException("document-helper is down", null, HttpStatusCode.ServiceUnavailable);
            Calls.Add((companyId, keys.ToList()));
            return Task.FromResult(keys.Count);
        }
    }

    private sealed record Sent(HttpMethod Method, string Uri, string? ServiceKey, string? Company, string Body);

    private sealed class RecordingHandler(Func<HttpRequestMessage, (HttpStatusCode Status, string Body)> answer) : HttpMessageHandler
    {
        public List<Sent> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(new Sent(request.Method, request.RequestUri!.ToString(),
                request.Headers.TryGetValues("x-service-key", out var key) ? key.Single() : null,
                request.Headers.TryGetValues("x-company-id", out var company) ? company.Single() : null,
                request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)));
            var (status, body) = answer(request);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
