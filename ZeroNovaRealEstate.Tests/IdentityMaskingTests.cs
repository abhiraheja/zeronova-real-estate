using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using ZeroNova_Packages.Security;
using ZeroNovaRealEstate.Application.Exceptions;
using ZeroNovaRealEstate.Application.Features.Agreements;
using ZeroNovaRealEstate.Application.Features.Common;
using ZeroNovaRealEstate.Application.Features.Deals;
using ZeroNovaRealEstate.Application.Features.Parties;
using ZeroNovaRealEstate.Application.Features.Properties;
using ZeroNovaRealEstate.Application.Features.Settings;
using ZeroNovaRealEstate.Infrastructure.Privacy;
using ZeroNovaRealEstate.Models.Constants;
using ZeroNovaRealEstate.Models.Deals;
using ZeroNovaRealEstate.Models.Parties;
using ZeroNovaRealEstate.Models.Properties;
using ZeroNovaRealEstate.Models.Settings;
using static ZeroNovaRealEstate.Tests.TestHost;

namespace ZeroNovaRealEstate.Tests;

/// <summary>
/// PS-5.9: Aadhaar and PAN print masked in agreements unless staff with POWV ask for the full numbers; the dealer's own PAN
/// is sealed (and a PAN saved in clear before is sealed at start, with nothing lost); the GSTIN stays in clear.
/// </summary>
[Collection(MongoCollection.Name)]
public sealed class IdentityMaskingTests(MongoFixture mongo) : IAsyncLifetime
{
    private TestHost host = null!;
    private DealDto deal = null!;

    public async Task InitializeAsync()
    {
        host = new TestHost(mongo);
        await host.EnsureIndexesAsync();
        var flat = await host.SendAs(CompanyA, new SavePropertyCommand(null, new PropertyInput
        {
            Purpose = PropertyPurpose.Sale, Type = PropertyType.Flat, City = "Mohali", Locality = "Sector 65", UnitNumber = "411", Bhk = 3, Price = 9000000m,
        }));
        var seller = await Party("Mira Gupta", "359937523954", "AMNPG7188C", "9810000001");
        var buyer = await Party("Mohit Gupta", "111122223333", null, "9810000002");
        await host.SendAs(CompanyA, new SetPropertyOwnersCommand(flat.Id, [new PropertyOwnerInput(seller.Id, null, HoldingKind.RegisteredSaleDeed)]));
        deal = await host.SendAs(CompanyA, new SaveDealCommand(null, new DealInput
        {
            PropertyId = flat.Id, BuyerIds = [buyer.Id], LeadId = "lead-1", Price = 9000000m, ExecutionPlace = "Mohali", ExecutionDate = "2026-05-19",
        }));
    }

    public async Task DisposeAsync() => await host.DisposeAsync();

    private Task<PartyDto> Party(string name, string aadhaar, string? pan, string phone) =>
        host.SendAs(CompanyA, new SavePartyCommand(null, new PartyInput
        {
            Name = name, Relation = RelationKind.SonOf, RelativeName = "Suresh", Aadhaar = aadhaar, Pan = pan, Address = "Mohali", Phone = phone,
        }));

    private static string WordText(string base64)
    {
        using var doc = WordprocessingDocument.Open(new MemoryStream(Convert.FromBase64String(base64)), false);
        return string.Join('\n', doc.MainDocumentPart!.Document.Descendants<Paragraph>().Select(p => p.InnerText));
    }

    // ── Agreements ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_masks_keep_only_the_last_four()
    {
        Assert.Equal("XXXX XXXX 9012", IdentityMask.Aadhaar("9012"));
        Assert.Equal("XXXXXX234F", IdentityMask.Pan("234F"));
        Assert.True(IdentityMask.IsMaskedPan("XXXXXX234F"));
        Assert.True(IdentityMask.IsMaskedPan(" xxxxxx234f "));
        Assert.False(IdentityMask.IsMaskedPan("ABCDE1234F"));
        Assert.False(IdentityMask.IsMaskedPan(null));
    }

    [Fact]
    public async Task An_agreement_prints_aadhaar_and_pan_masked_by_default()
    {
        var preview = await host.SendAs(CompanyA, new PreviewAgreementQuery(deal.Id, "builtin:format-a"));
        Assert.Contains("Mira Gupta S/O Suresh having Aadhaar No. XXXX XXXX 3954 PAN XXXXXX188C R/O Mohali", preview.Text);
        Assert.Contains("Mohit Gupta S/O Suresh having Aadhaar No. XXXX XXXX 3333 R/O Mohali", preview.Text);
        Assert.DoesNotContain("3599 3752", preview.Text);
        Assert.DoesNotContain("AMNPG7188C", preview.Text);

        var file = await host.SendAs(CompanyA, new BuildAgreementCommand(deal.Id, "builtin:format-a", null));
        var text = WordText(file.DocxBase64);
        Assert.Contains("XXXX XXXX 3954", text);
        Assert.DoesNotContain("AMNPG7188C", text);

        // The dealer's own Word template is filled masked too.
        var own = await host.SendAs(CompanyA, new SaveAgreementTemplateCommand(null, new AgreementTemplateInput("Own", AgreementKind.AgreementToSell,
            Convert.ToBase64String(AgreementEngine.ToDocx("Seller: {{sellers.text}}")))));
        var ownFile = await host.SendAs(CompanyA, new BuildAgreementCommand(deal.Id, own.Id, null));
        Assert.Contains("Aadhaar No. XXXX XXXX 3954 PAN XXXXXX188C", WordText(ownFile.DocxBase64));
    }

    [Fact]
    public async Task Staff_with_POWV_may_print_the_full_numbers()
    {
        var preview = await host.SendAsMember(CompanyA, "user-test", [EstatePermissions.DealManage, EstatePermissions.OwnerView],
            new PreviewAgreementQuery(deal.Id, "builtin:format-a", FullIdentity: true));
        Assert.Contains("having Aadhaar No. 3599 3752 3954 PAN AMNPG7188C R/O Mohali", preview.Text);

        var file = await host.SendAs(CompanyA, new BuildAgreementCommand(deal.Id, "builtin:format-a", null, FullIdentity: true));
        Assert.Contains("Aadhaar No. 3599 3752 3954 PAN AMNPG7188C", WordText(file.DocxBase64));
    }

    [Fact]
    public async Task Without_POWV_the_full_numbers_are_refused()
    {
        var refused = await Assert.ThrowsAsync<ValidatorException>(() => host.SendAsMember(CompanyA, "user-test", [EstatePermissions.DealManage],
            new BuildAgreementCommand(deal.Id, "builtin:format-a", null, FullIdentity: true)));
        Assert.Equal(AgreementSource.FullIdentityRefused, refused.Message);
        await Assert.ThrowsAsync<ValidatorException>(() => host.SendAsMember(CompanyA, "user-test", [EstatePermissions.DealManage, EstatePermissions.DealView],
            new PreviewAgreementQuery(deal.Id, "builtin:format-a", FullIdentity: true)));

        // Masked needs no POWV in the handler (the API still asks for it to print at all).
        var masked = await host.SendAsMember(CompanyA, "user-test", [EstatePermissions.DealManage], new PreviewAgreementQuery(deal.Id, "builtin:format-a"));
        Assert.Contains("XXXX XXXX 3954", masked.Text);
    }

    // ── The dealer's own PAN ────────────────────────────────────────────────────────────────────────

    private static EstateSettingsInput Settings(string? pan, string? gstin = "03ABCDE1234F1Z5") =>
        new(272.25m, 5445m, 27225m, 1361.25m, 1361.25m, 10, 30, 15, 50, "Mohali", null, GstRegistered: gstin is not null, Gstin: gstin, DealerPan: pan);

    private async Task<BsonDocument> RawSettings(string company)
    {
        BsonDocument? row = null;
        await host.RunAsJobAsync(async sp => row = await sp.GetRequiredService<IMongoDatabase>().GetCollection<BsonDocument>("re_settings")
            .Find(Builders<BsonDocument>.Filter.Eq("companyId", company)).FirstOrDefaultAsync());
        return row!;
    }

    private async Task<string> Open(string company, string sealedValue)
    {
        string? value = null;
        await host.RunAsJobAsync(sp =>
        {
            value = sp.GetRequiredService<ISecretProtector>().Unprotect(company, sealedValue);
            return Task.CompletedTask;
        });
        return value!;
    }

    [Fact]
    public async Task The_dealers_pan_is_sealed_shown_masked_and_kept_when_the_mask_comes_back()
    {
        var saved = await host.SendAs(CompanyA, new SaveEstateSettingsCommand(Settings("abcde1234f")));
        Assert.Equal("XXXXXX234F", saved.DealerPan);
        Assert.Equal("03ABCDE1234F1Z5", saved.Gstin);   // the GSTIN is a public business number: clear

        var raw = await RawSettings(CompanyA);
        Assert.False(raw.Contains("dealerPan"));
        Assert.Equal("234F", raw["dealerPanLast4"].AsString);
        var sealedPan = raw["dealerPanSealed"].AsString;
        Assert.DoesNotContain("1234", sealedPan);
        Assert.Equal("ABCDE1234F", await Open(CompanyA, sealedPan));
        Assert.Equal("XXXXXX234F", (await host.SendAs(CompanyA, new GetEstateSettingsQuery())).DealerPan);

        // The app sends the masked value back unchanged: the sealed PAN stays as it was.
        await host.SendAs(CompanyA, new SaveEstateSettingsCommand(Settings("XXXXXX234F")));
        Assert.Equal(sealedPan, (await RawSettings(CompanyA))["dealerPanSealed"].AsString);
        // Null keeps too; a new PAN replaces it; empty clears.
        await host.SendAs(CompanyA, new SaveEstateSettingsCommand(Settings(null)));
        Assert.Equal(sealedPan, (await RawSettings(CompanyA))["dealerPanSealed"].AsString);
        Assert.Equal("XXXXXX678Z", (await host.SendAs(CompanyA, new SaveEstateSettingsCommand(Settings("PQRST5678Z")))).DealerPan);
        Assert.Null((await host.SendAs(CompanyA, new SaveEstateSettingsCommand(Settings("")))).DealerPan);
        var cleared = await RawSettings(CompanyA);
        Assert.False(cleared.Contains("dealerPanSealed") || cleared.Contains("dealerPanLast4") || cleared.Contains("dealerPan"));

        await Assert.ThrowsAsync<ValidatorException>(() => host.SendAs(CompanyA, new SaveEstateSettingsCommand(Settings("ABCD1234FF"))));
    }

    [Fact]
    public async Task The_brokerage_tds_still_knows_the_dealer_has_a_pan()
    {
        await host.SendAs(CompanyA, new SaveEstateSettingsCommand(Settings("ABCDE1234F", gstin: null)));
        var row = Assert.IsType<Domain.Documents.EstateSettingsDocument>(await Load(CompanyA));
        Assert.True(BrokerageTds.DealerHasPan(row));
        await host.SendAs(CompanyA, new SaveEstateSettingsCommand(Settings("", gstin: null)));
        Assert.False(BrokerageTds.DealerHasPan((await Load(CompanyA))!));
    }

    private async Task<Domain.Documents.EstateSettingsDocument?> Load(string company)
    {
        Domain.Documents.EstateSettingsDocument? row = null;
        await host.RunAsJobAsync(async sp => row = await sp.GetRequiredService<IMongoDatabase>()
            .GetCollection<Domain.Documents.EstateSettingsDocument>("re_settings").Find(s => s.CompanyId == company).FirstOrDefaultAsync());
        return row;
    }

    [Fact]
    public async Task Without_the_key_a_new_pan_is_refused_and_nothing_else_changes()
    {
        await using var noKey = new TestHost(mongo, encryptionKey: null);
        var refused = await Assert.ThrowsAsync<ValidatorException>(() => noKey.SendAs(CompanyA, new SaveEstateSettingsCommand(Settings("ABCDE1234F"))));
        Assert.Contains("encryption is not set up", refused.Message);
        var saved = await noKey.SendAs(CompanyA, new SaveEstateSettingsCommand(Settings(null)));
        Assert.Equal("Mohali", saved.DefaultCity);
        Assert.Null(saved.DealerPan);
    }

    // ── The start-up sealing of PANs saved in clear before ──────────────────────────────────────────

    private static async Task InsertOld(TestHost on, string company, string? pan)
    {
        await on.RunAsJobAsync(sp => sp.GetRequiredService<IMongoDatabase>().GetCollection<BsonDocument>("re_settings").InsertOneAsync(new BsonDocument
        {
            ["_id"] = ObjectId.GenerateNewId(), ["companyId"] = company, ["isDeleted"] = false, ["version"] = 0L, ["gstin"] = "03ABCDE1234F1Z5",
            ["dealerPan"] = pan is null ? BsonNull.Value : pan,
        }));
    }

    private static async Task<DealerPanSealingResult> Seal(TestHost on)
    {
        DealerPanSealingResult? result = null;
        await on.RunAsJobAsync(async sp => result = await sp.GetRequiredService<DealerPanSealing>().RunOnceAsync(CancellationToken.None));
        return result!;
    }

    [Fact]
    public async Task Pans_saved_in_clear_are_sealed_once_with_nothing_lost()
    {
        await InsertOld(host, CompanyA, " abcde1234f");
        await InsertOld(host, CompanyB, "PQRST5678Z");

        Assert.Equal(new DealerPanSealingResult(2, 0), await Seal(host));

        var a = await RawSettings(CompanyA);
        Assert.False(a.Contains("dealerPan"));
        Assert.Equal(("234F", "ABCDE1234F"), (a["dealerPanLast4"].AsString, await Open(CompanyA, a["dealerPanSealed"].AsString)));
        Assert.Equal("03ABCDE1234F1Z5", a["gstin"].AsString);   // the GSTIN stays in clear
        var b = await RawSettings(CompanyB);
        Assert.Equal("PQRST5678Z", await Open(CompanyB, b["dealerPanSealed"].AsString));   // each company's own key
        await Assert.ThrowsAnyAsync<System.Security.Cryptography.CryptographicException>(() => Open(CompanyA, b["dealerPanSealed"].AsString));

        // Idempotent: a second run (another replica, the next start) finds nothing and changes nothing.
        Assert.Equal(new DealerPanSealingResult(0, 0), await Seal(host));
        Assert.Equal(a["dealerPanSealed"], (await RawSettings(CompanyA))["dealerPanSealed"]);
        Assert.Equal("XXXXXX234F", (await host.SendAs(CompanyA, new GetEstateSettingsQuery())).DealerPan);
    }

    [Fact]
    public async Task A_pan_that_cannot_be_sealed_stays_in_clear()
    {
        await InsertOld(host, CompanyA, "NOT-A-PAN");
        await InsertOld(host, "", "ABCDE1234F");   // no company: no key to seal it with

        Assert.Equal(new DealerPanSealingResult(0, 2), await Seal(host));
        Assert.Equal("NOT-A-PAN", (await RawSettings(CompanyA))["dealerPan"].AsString);
        Assert.Equal("ABCDE1234F", (await RawSettings(""))["dealerPan"].AsString);
    }

    [Fact]
    public async Task Without_the_key_the_sealing_waits_and_the_settings_show_the_pan_masked()
    {
        await using var noKey = new TestHost(mongo, encryptionKey: null);
        await InsertOld(noKey, CompanyA, "ABCDE1234F");

        Assert.Equal(new DealerPanSealingResult(0, 1), await Seal(noKey));
        BsonDocument? raw = null;
        await noKey.RunAsJobAsync(async sp => raw = await sp.GetRequiredService<IMongoDatabase>().GetCollection<BsonDocument>("re_settings")
            .Find(FilterDefinition<BsonDocument>.Empty).FirstAsync());
        Assert.Equal("ABCDE1234F", raw!["dealerPan"].AsString);
        Assert.False(raw.Contains("dealerPanSealed"));
        Assert.Equal("XXXXXX234F", (await noKey.SendAs(CompanyA, new GetEstateSettingsQuery())).DealerPan);
    }
}
