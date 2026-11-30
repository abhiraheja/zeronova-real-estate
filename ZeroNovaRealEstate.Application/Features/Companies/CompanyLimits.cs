using System.Globalization;
using HotChocolate;
using Microsoft.Extensions.Logging;
using MongoDB.Driver.Linq;
using ZeroNova_Packages.MediatR.Interfaces;
using ZeroNova_Packages.Messaging.Abstractions;
using ZeroNovaRealEstate.Application.Exceptions;
using ZeroNovaRealEstate.Application.Interfaces;
using ZeroNovaRealEstate.Domain.Documents;
using ZeroNovaRealEstate.Models.Configuration;
using ZeroNovaRealEstate.Models.Videos;

namespace ZeroNovaRealEstate.Application.Features.Companies;

// Limits step L5: a Super Admin puts a package on a company in Core; Core tells this service its limits on company-updated.
// A package in mode Block stops a NEW property or project video past its "property videos" line. Nothing else changes: a
// video already added keeps playing, and a company with no package (every company today) has no limit, as before.

/// <summary>Core's <c>CompanyEvent</c> as a notification: only what this service keeps (the limits and the company's clock).</summary>
public abstract class CompanyEventNotification : ConsumerNotification
{
    public string CompanyId { get; set; } = string.Empty;
    public long Version { get; set; }
    public string? TimeZone { get; set; }

    /// <summary>The company's package limits; null when the event is not about them (no news: keep what you have).</summary>
    public CompanyEventLimitsModel? Limits { get; set; }
}

/// <summary><c>company-created</c>.</summary>
public sealed class CompanyCreatedNotification : CompanyEventNotification;

/// <summary><c>company-updated</c>.</summary>
public sealed class CompanyUpdatedNotification : CompanyEventNotification;

/// <summary>Core's <c>CompanyEventLimits</c>.</summary>
public sealed class CompanyEventLimitsModel
{
    public long Version { get; set; }
    public string Mode { get; set; } = "None";
    public string? From { get; set; }
    public string? To { get; set; }
    public List<CompanyEventLimitModel> Items { get; set; } = [];
}

public sealed class CompanyEventLimitModel
{
    public string Key { get; set; } = string.Empty;
    public decimal? Total { get; set; }
}

/// <summary>Keeps this service's copy of the company's limits; an event with none, or older than the copy, changes nothing.</summary>
public sealed class CompanyLimitsSyncHandler(ICompanyLimitsRepository limits, ILogger<CompanyLimitsSyncHandler> logger)
    : INotificationHandler<CompanyCreatedNotification>, INotificationHandler<CompanyUpdatedNotification>
{
    public Task Handle(CompanyCreatedNotification n, CancellationToken ct) => ApplyAsync(n, ct);

    public Task Handle(CompanyUpdatedNotification n, CancellationToken ct) => ApplyAsync(n, ct);

    private async Task ApplyAsync(CompanyEventNotification n, CancellationToken ct)
    {
        if (n.Limits is not { } l)
            return;
        if (string.IsNullOrWhiteSpace(n.CompanyId))
            throw new PermanentMessageException("Company event without CompanyId.");

        var applied = await limits.ApplySnapshotAsync(new CompanyLimitsDocument
        {
            Id = string.Empty,
            CompanyId = n.CompanyId,
            LimitsVersion = l.Version,
            Mode = string.IsNullOrWhiteSpace(l.Mode) ? "None" : l.Mode.Trim(),
            From = l.From,
            To = l.To,
            TimeZone = n.TimeZone,
            Items = l.Items.Select(i => new CompanyLimitItem { Key = i.Key, Total = i.Total }).ToList(),
        }, ct);
        logger.LogInformation("Company {CompanyId} limits v{Version} mode {Mode}: {Outcome}",
            n.CompanyId, l.Version, l.Mode, applied ? "saved" : "older, ignored");
    }
}

/// <summary>A package limit stops a new addition: code <c>LIMIT_REACHED</c> with <c>limitKey</c>, <c>limit</c> and <c>used</c>.</summary>
public sealed class LimitReachedException(string limitKey, decimal limit, long used, string message)
    : ValidatorException(ErrorBuilder.New()
        .SetMessage(message)
        .SetCode(Code)
        .SetExtension("limitKey", limitKey)
        .SetExtension("limit", limit)
        .SetExtension("used", used)
        .Build(), message)
{
    public new const string Code = "LIMIT_REACHED";

    public string LimitKey { get; } = limitKey;
    public decimal Limit { get; } = limit;
    public long Used { get; } = used;
}

/// <summary>
/// The "property videos" line of a company's package (limits step L5), counted as the Usage page counts it
/// (<c>realestate.videos.total</c>): the company's property and project videos that did not fail, uploading ones included.
/// </summary>
public sealed class PropertyVideoLimit(ICompanyLimitsReader limits, IEstateVideoRepository videos, LimitOptions options, TimeProvider clock)
{
    public const string Key = "realestate.property.videos";

    /// <summary>
    /// Throws <see cref="LimitReachedException"/> when one more video would pass the limit. With no package, Warn, Off, an
    /// unlimited line, outside the package's dates or with the switch off, nothing is stopped.
    /// </summary>
    public async Task EnsureRoomAsync(string companyId, CancellationToken ct)
    {
        if (!options.Enforce || string.IsNullOrEmpty(companyId))
            return;
        var row = await limits.FindAsync(companyId, ct);
        if (row is null || row.Mode != "Block" || !InForce(row, Today(row.TimeZone)))
            return;
        if (row.Items.FirstOrDefault(i => i.Key == Key)?.Total is not { } limit)
            return;

        var used = await videos.GetDocuments(v => v.Status != EstateVideoStatus.Failed, companyId: companyId).LongCountAsync(ct);
        if (used + 1 <= limit)
            return;
        throw new LimitReachedException(Key, limit, used,
            $"Your package allows {limit.ToString("0.##", CultureInfo.InvariantCulture)} property {(limit == 1 ? "video" : "videos")}, "
            + $"and {used} {(used == 1 ? "is" : "are")} added. "
            + "Ask ZeroNova for more property videos (+100) or a bigger package, or delete a video you no longer need.");
    }

    /// <summary>Whether the package counts on <paramref name="today"/> (the company's day).</summary>
    public static bool InForce(CompanyLimitsDocument row, DateOnly today) =>
        (Day(row.From) is not { } from || from <= today) && (Day(row.To) is not { } to || today <= to);

    private DateOnly Today(string? timeZone)
    {
        TimeZoneInfo zone;
        try
        {
            zone = TimeZoneInfo.FindSystemTimeZoneById(string.IsNullOrWhiteSpace(timeZone) ? "Asia/Kolkata" : timeZone);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
        }
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime);
    }

    private static DateOnly? Day(string? text) =>
        DateOnly.TryParseExact(text ?? string.Empty, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}
