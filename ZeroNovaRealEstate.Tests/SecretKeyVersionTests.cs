using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using ZeroNova_Packages.Security;
using ZeroNova_Packages.Security.Mongo;
using ZeroNovaRealEstate.Application.Features.Agreements;
using ZeroNovaRealEstate.Application.Features.Deals;
using ZeroNovaRealEstate.Application.Features.Parties;
using ZeroNovaRealEstate.Application.Features.Properties;
using ZeroNovaRealEstate.Application.Features.Settings;
using ZeroNovaRealEstate.Infrastructure;
using ZeroNovaRealEstate.Infrastructure.Security;
using ZeroNovaRealEstate.Models.Deals;
using ZeroNovaRealEstate.Models.Parties;
using ZeroNovaRealEstate.Models.Properties;
using ZeroNovaRealEstate.Models.Settings;
using static ZeroNovaRealEstate.Tests.TestHost;

namespace ZeroNovaRealEstate.Tests;

/// <summary>
/// PS-5.6, versioned master keys: the protector built from the whole <c>Encryption</c> section, still "or none" (one key =
/// exactly as before; a placeholder keeps the service up; v2 primary seals v2 and still opens v1), and the re-seal job
/// over the parties' Aadhaar and PAN and the dealer's PAN (off by default, a dry run writes nothing, a real run re-seals
/// for the company and a full-identity agreement still prints the numbers).
/// </summary>
[Collection(MongoCollection.Name)]
public sealed class SecretKeyVersionTests(MongoFixture mongo) : IAsyncLifetime
{
    private static readonly string V1 = Convert.ToBase64String(Enumerable.Range(7, 32).Select(i => (byte)i).ToArray());   // TestHost's key
    private static readonly string V2 = Convert.ToBase64String(Enumerable.Range(101, 32).Select(i => (byte)i).ToArray());

    private static readonly Dictionary<string, string?> V2Primary = new() { ["Encryption:Keys:2"] = V2, ["Encryption:PrimaryVersion"] = "2" };

    private TestHost host = null!;   // version 1 only, as every company's data is today
    private DealDto deal = null!;
    private readonly List<TestHost> others = [];

    public async Task InitializeAsync()
    {
        host = new TestHost(mongo);
        await host.EnsureIndexesAsync();
        var flat = await host.SendAs(CompanyA, new SavePropertyCommand(null, new PropertyInput
        {
            Purpose = PropertyPurpose.Sale, Type = PropertyType.Flat, City = "Mohali", Locality = "Sector 65", UnitNumber = "411", Bhk = 3, Price = 9000000m,
        }));
        var seller = await Party(CompanyA, "Mira Gupta", "359937523954", "AMNPG7188C", "9810000001");
        var buyer = await Party(CompanyA, "Mohit Gupta", "111122223333", null, "9810000002");
        await Party(CompanyB, "Ravi Kumar", "222233334444", "BCDEF2345G", "9810000003");
        await host.SendAs(CompanyA, new SetPropertyOwnersCommand(flat.Id, [new PropertyOwnerInput(seller.Id, null, HoldingKind.RegisteredSaleDeed)]));
        deal = await host.SendAs(CompanyA, new SaveDealCommand(null, new DealInput
        {
            PropertyId = flat.Id, BuyerIds = [buyer.Id], LeadId = "lead-1", Price = 9000000m, ExecutionPlace = "Mohali", ExecutionDate = "2026-05-19",
        }));
        await host.SendAs(CompanyA, new SaveEstateSettingsCommand(
            new EstateSettingsInput(272.25m, 5445m, 27225m, 1361.25m, 1361.25m, 10, 30, 15, 50, "Mohali", null, DealerPan: "ABCDE1234F")));
    }

    public async Task DisposeAsync()
    {
        foreach (var other in others)
            await other.DisposeAsync();
        await host.DisposeAsync();
    }

    private Task<PartyDto> Party(string company, string name, string aadhaar, string? pan, string phone) =>
        host.SendAs(company, new SavePartyCommand(null, new PartyInput
        {
            Name = name, Relation = RelationKind.SonOf, RelativeName = "Suresh", Aadhaar = aadhaar, Pan = pan, Address = "Mohali", Phone = phone,
        }));

    /// <summary>The same data under other settings (another start of the service).</summary>
    private TestHost Restart(Dictionary<string, string?> settings)
    {
        var other = new TestHost(mongo, settings: settings, database: host.DatabaseName);
        others.Add(other);
        return other;
    }

    private static Dictionary<string, string?> With(Dictionary<string, string?> a, params (string Key, string? Value)[] more)
    {
        var all = new Dictionary<string, string?>(a);
        foreach (var (k, v) in more)
            all[k] = v;
        return all;
    }

    private static async Task<IReadOnlyList<SecretResealResult>> RunJobAsync(TestHost on)
    {
        IReadOnlyList<SecretResealResult> results = [];
        await on.RunAsJobAsync(async sp =>
            results = await sp.GetServices<IHostedService>().OfType<SecretResealJob>().Single().RunAsync(CancellationToken.None));
        return results;
    }

    private async Task<List<BsonDocument>> RawAsync(string collection)
    {
        List<BsonDocument> rows = [];
        await host.RunAsJobAsync(async sp => rows = await sp.GetRequiredService<IMongoDatabase>().GetCollection<BsonDocument>(collection)
            .Find(FilterDefinition<BsonDocument>.Empty).Sort("{ _id: 1 }").ToListAsync());
        return rows;
    }

    private async Task<string> SnapshotAsync() =>
        string.Join("\n", (await RawAsync("re_parties")).Concat(await RawAsync("re_settings")).Select(r => r.ToJson()));

    private static IEnumerable<string> SealedValues(IEnumerable<BsonDocument> rows, params string[] elements) =>
        rows.SelectMany(r => elements.Where(e => r.Contains(e) && r[e].IsString).Select(e => r[e].AsString));

    // ── The protector ──

    [Fact]
    public void One_key_is_the_protector_this_service_always_had()
    {
        var now = InfrastructureInstaller.SecretProtectorOrNone(new SecretKeyOptions { Key = V1 }, NullLogger.Instance);
        var before = new AesGcmSecretProtector(V1);

        var p = Assert.IsType<AesGcmSecretProtector>(now);
        Assert.Equal((true, 1), (p.IsConfigured, p.PrimaryVersion));
        var sealedNow = p.Protect(CompanyA, "359937523954");
        Assert.StartsWith("v1.", sealedNow);
        Assert.Equal("359937523954", before.Unprotect(CompanyA, sealedNow));
        Assert.Equal("359937523954", p.Unprotect(CompanyA, before.Protect(CompanyA, "359937523954")));
        // The old overload is the same thing.
        Assert.Equal("359937523954", InfrastructureInstaller.SecretProtectorOrNone(V1, NullLogger.Instance).Unprotect(CompanyA, sealedNow));
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("set-me", null, null)]                      // a placeholder Key
    [InlineData("valid", "not-base64!", null)]              // a placeholder Keys:2
    [InlineData("valid", null, "2")]                        // a primary version without its key
    [InlineData("valid", "short", null)]                    // not 32 bytes
    public void A_missing_or_placeholder_key_keeps_the_service_up(string? key, string? keys2, string? primary)
    {
        var options = new SecretKeyOptions
        {
            Key = key == "valid" ? V1 : key,
            Keys = keys2 is null ? [] : new() { ["2"] = keys2 == "short" ? Convert.ToBase64String(new byte[16]) : keys2 },
            PrimaryVersion = primary is null ? null : int.Parse(primary),
        };
        Assert.False(InfrastructureInstaller.SecretProtectorOrNone(options, NullLogger.Instance).IsConfigured);
    }

    [Fact]
    public async Task V2_primary_seals_v2_and_still_opens_v1()
    {
        var v2 = Restart(V2Primary);

        // A v1 party still prints in full.
        var preview = await v2.SendAs(CompanyA, new PreviewAgreementQuery(deal.Id, "builtin:format-a", FullIdentity: true));
        Assert.Contains("having Aadhaar No. 3599 3752 3954 PAN AMNPG7188C R/O Mohali", preview.Text);

        // A new one is sealed with version 2.
        var fresh = await v2.SendAs(CompanyA, new SavePartyCommand(null, new PartyInput { Name = "New Person", Aadhaar = "999988887777", Phone = "9810000009" }));
        var row = (await RawAsync("re_parties")).Single(r => r["_id"].ToString() == fresh.Id);
        Assert.StartsWith("v2.", row["aadhaarSealed"].AsString);
    }

    // ── The job ──

    [Fact]
    public void The_targets_are_the_three_sealed_elements_owned_by_the_company()
    {
        Assert.Equal(["re_parties.aadhaarSealed", "re_parties.panSealed", "re_settings.dealerPanSealed"],
            EstateSecretTargets.All.Select(t => $"{t.Collection}.{t.Element}"));
        var row = new BsonDocument { ["_id"] = ObjectId.GenerateNewId(), ["companyId"] = CompanyA };
        Assert.All(EstateSecretTargets.All, t => Assert.Equal(CompanyA, t.Owner(row)));
    }

    [Fact]
    public async Task Off_by_default_does_nothing()
    {
        var before = await SnapshotAsync();

        Assert.Empty(await RunJobAsync(Restart(With(V2Primary, ("Encryption:Reseal:DryRun", "false")))));
        Assert.Equal(before, await SnapshotAsync());
    }

    [Fact]
    public async Task Enabled_without_a_usable_key_does_nothing()
    {
        var before = await SnapshotAsync();

        var broken = With(V2Primary, ("Encryption:Keys:2", "set-me"), ("Encryption:Reseal:Enabled", "true"), ("Encryption:Reseal:DryRun", "false"));
        Assert.Empty(await RunJobAsync(Restart(broken)));
        Assert.Equal(before, await SnapshotAsync());
    }

    [Fact]
    public async Task A_dry_run_counts_and_writes_nothing()
    {
        var before = await SnapshotAsync();

        var results = await RunJobAsync(Restart(With(V2Primary, ("Encryption:Reseal:Enabled", "true"))));

        Assert.Equal(before, await SnapshotAsync());
        Assert.All(results, r => Assert.True(r.DryRun));
        Assert.Equal([3, 2, 1], results.Select(r => r.Resealed));   // 3 Aadhaar, 2 PAN (one party has none), the dealer's PAN
        Assert.All(results, r => Assert.Equal((0, 0), (r.Failed, r.NoOwner)));
    }

    [Fact]
    public async Task A_real_run_reseals_for_the_company_and_the_agreement_still_prints_the_numbers()
    {
        var v2 = Restart(With(V2Primary, ("Encryption:Reseal:Enabled", "true"), ("Encryption:Reseal:DryRun", "false")));

        var results = await RunJobAsync(v2);

        Assert.Equal([3, 2, 1], results.Select(r => r.Resealed));
        Assert.All(results, r => Assert.Equal((0, 0, 0), (r.Failed, r.NoOwner, r.Conflicts)));
        var parties = await RawAsync("re_parties");
        var settings = await RawAsync("re_settings");
        Assert.All(SealedValues(parties, "aadhaarSealed", "panSealed").Concat(SealedValues(settings, "dealerPanSealed")),
            v => Assert.StartsWith("v2.", v));

        // Opened as the code opens them: the agreement (AgreementEngine, the company's id) and the dealer's PAN.
        var preview = await v2.SendAs(CompanyA, new PreviewAgreementQuery(deal.Id, "builtin:format-a", FullIdentity: true));
        Assert.Contains("having Aadhaar No. 3599 3752 3954 PAN AMNPG7188C R/O Mohali", preview.Text);
        Assert.Contains("Mohit Gupta S/O Suresh having Aadhaar No. 1111 2222 3333 R/O Mohali", preview.Text);
        await v2.RunAsJobAsync(sp =>
        {
            var protector = sp.GetRequiredService<ISecretProtector>();
            Assert.Equal("ABCDE1234F", protector.Unprotect(CompanyA, settings.Single()["dealerPanSealed"].AsString));
            var ravi = parties.Single(r => r["companyId"] == CompanyB);
            Assert.Equal("222233334444", protector.Unprotect(CompanyB, ravi["aadhaarSealed"].AsString));
            Assert.Equal("BCDEF2345G", protector.Unprotect(CompanyB, ravi["panSealed"].AsString));
            return Task.CompletedTask;
        });
        // The last 4 in clear are untouched.
        Assert.Equal("3954", parties.First()["aadhaarLast4"].AsString);

        // A second pass finds everything current and writes nothing.
        var before = await SnapshotAsync();
        Assert.All(await RunJobAsync(v2), r => Assert.True(r.AllCurrent));
        Assert.Equal(before, await SnapshotAsync());
    }
}
