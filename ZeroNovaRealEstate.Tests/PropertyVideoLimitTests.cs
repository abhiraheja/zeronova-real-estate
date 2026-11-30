using Microsoft.Extensions.DependencyInjection;
using ZeroNovaRealEstate.Application.Features.Companies;
using ZeroNovaRealEstate.Application.Features.Properties;
using ZeroNovaRealEstate.Application.Features.Settings;
using ZeroNovaRealEstate.Application.Features.Videos;
using ZeroNovaRealEstate.Models.Configuration;
using ZeroNovaRealEstate.Models.Constants;
using ZeroNovaRealEstate.Models.Properties;
using ZeroNovaRealEstate.Models.Settings;
using ZeroNovaRealEstate.Models.Videos;
using static ZeroNovaRealEstate.Tests.TestHost;

namespace ZeroNovaRealEstate.Tests;

/// <summary>
/// Limits step L5 — the package's property videos (<c>realestate.property.videos</c>). Core sends the limits on company-updated;
/// a package in mode Block stops a NEW video past them before anything reaches zeronova-media. A video already added is never
/// touched; no package, Warn, an unlimited line, a later start or the kill switch never stop anything; an event without limits
/// or an older one changes nothing.
/// </summary>
[Collection(MongoCollection.Name)]
public sealed class PropertyVideoLimitTests(MongoFixture mongo) : IAsyncLifetime
{
    private TestHost host = null!;
    private long version;

    public async Task InitializeAsync()
    {
        host = new TestHost(mongo);
        await host.EnsureIndexesAsync();
        await host.SendAs(CompanyA, new SaveEstateSettingsCommand(new EstateSettingsInput(272.25m, 5445m, 27225m, 1361.25m, 1361.25m, 10, 30, 15, 50, "Mohali",
            "PBRERA-SAS79-REA0123", "Sharma Properties", "9876012345")));
    }

    public async Task DisposeAsync() => await host.DisposeAsync();

    private Task Limits(string mode, decimal? videos, string? from = null, bool withLimits = true, long? at = null) =>
        host.PublishAsync(new CompanyUpdatedNotification
        {
            CompanyId = CompanyA,
            Version = 1,
            TimeZone = "Asia/Kolkata",
            Limits = withLimits
                ? new CompanyEventLimitsModel
                {
                    Version = at ?? ++version, Mode = mode, From = from,
                    Items = [new CompanyEventLimitModel { Key = "realestate.property.videos", Total = videos }],
                }
                : null,
        });

    private async Task<string> Flat(string locality) => (await host.SendAs(CompanyA, new SavePropertyCommand(null, new PropertyInput
    {
        Purpose = PropertyPurpose.Sale, Type = PropertyType.Flat, City = "Mohali", Locality = locality, Bhk = 3, Price = 9500000m,
        SuperArea = new AreaInput(1650, AreaUnit.SqFt),
    }))).Id;

    private Task<EstateVideoUploadDto> Start(string listingId) =>
        host.SendAs(CompanyA, new StartEstateVideoUploadCommand(EstateListingKind.Property, listingId, "walkthrough.mp4", 50L << 20, "video/mp4", null));

    [Fact]
    public async Task In_block_mode_a_video_past_the_limit_is_stopped_and_room_comes_back()
    {
        await Limits("Block", 2);
        var flat = await Flat("Sector 70");
        var other = await Flat("Sector 71");
        await Start(flat);
        var second = await Start(other);

        var stop = await Assert.ThrowsAsync<LimitReachedException>(() => Start(flat));
        Assert.Equal(("realestate.property.videos", 2m, 2L), (stop.LimitKey, stop.Limit, stop.Used));
        Assert.Equal("LIMIT_REACHED", stop.Errors[0].Code);
        Assert.StartsWith("Your package allows 2 property videos, and 2 are added.", stop.Message);
        Assert.Equal(2, host.Media.Videos.Count);   // the third never reached zeronova-media

        // Deleting one makes room.
        await host.SendAs(CompanyA, new DeleteEstateVideoCommand(second.VideoId));
        await Start(flat);
    }

    [Fact]
    public async Task No_package_warn_an_unlimited_line_or_a_later_start_never_stop_anyone()
    {
        var flat = await Flat("Sector 70");
        await Start(flat);                                  // no limits held: as before
        await Limits("Warn", 1);
        await Start(flat);
        await Limits("Block", null);                        // unlimited line
        await Start(flat);
        await Limits("Block", 1, from: "2099-01-01");       // not started yet
        await Start(await Flat("Sector 71"));
        await Limits("None", null);                         // taken off
        await Start(await Flat("Sector 72"));
    }

    [Fact]
    public async Task An_event_without_limits_or_an_older_one_changes_nothing()
    {
        await Limits("Block", 1);
        await Limits("Block", 1, withLimits: false);         // a company edit: no news about limits
        var flat = await Flat("Sector 70");
        await Start(flat);
        var stop = await Assert.ThrowsAsync<LimitReachedException>(() => Start(flat));
        Assert.StartsWith("Your package allows 1 property video, and 1 is added.", stop.Message);

        await Limits("None", null, at: 0);                  // a late, older event
        await Assert.ThrowsAsync<LimitReachedException>(() => Start(flat));
    }

    [Fact]
    public async Task The_kill_switch_turns_every_block_off()
    {
        await host.RunAsJobAsync(sp =>
        {
            sp.GetRequiredService<LimitOptions>().Enforce = false;
            return Task.CompletedTask;
        });
        await Limits("Block", 1);
        var flat = await Flat("Sector 70");
        await Start(flat);
        await Start(flat);
    }
}
