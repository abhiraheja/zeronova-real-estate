using System.Globalization;
using System.Threading.RateLimiting;
using HotChocolate;
using ZeroNovaRealEstate.Models.Configuration;

namespace ZeroNovaRealEstate.Api.Installers;

/// <summary>
/// Per-address limits on this service's anonymous writes (privacy baseline PS-5.8), with the rate limiters ASP.NET Core's
/// rate limiting is built on (<c>System.Threading.RateLimiting</c>): <see cref="PublicWriteLimitOptions.PerMinute"/> in a
/// fixed minute and <see cref="PublicWriteLimitOptions.PerDay"/> in a sliding 24 hours, per client address
/// (<see cref="ClientAddress"/>). Off unless <c>PublicWriteLimits:Enabled</c>.
/// <para>
/// The one anonymous write is the share page's "Enquire" (<c>ZeroNova_enquireEstateShare</c>), which also keeps its
/// per-link limit (<c>Share:EnquiriesPerHour</c>). The other anonymous fields read (the share page, the website listings)
/// or ask zeronova-media for a short play grant (the video playback fields; the website's is called by the site's server,
/// one address for all its visitors), so they are not limited here.
/// </para>
/// <para>
/// Why not the ASP.NET middleware (<c>UseRateLimiter</c>) as zeronova-cms does: every GraphQL request comes to one
/// endpoint, and nothing outside the body tells an enquiry from a read (the CMS has its site-key header). So the field
/// takes a permit itself, one per enquiry — an aliased mutation with several enquiries spends several.
/// </para>
/// Over a limit: HTTP 429 with <c>Retry-After</c>, and a GraphQL error <c>RATE_LIMITED</c> with
/// <see cref="RejectedMessage"/>. The address is never logged or stored.
/// </summary>
public sealed class PublicWriteLimiter : IDisposable
{
    public const string RejectedMessage = "Too many enquiries from this address. Please wait a little and try again.";
    public const string RejectedCode = "RATE_LIMITED";

    private readonly PartitionedRateLimiter<string>? limiter;
    private readonly ILogger<PublicWriteLimiter> logger;

    public PublicWriteLimiter(PublicWriteLimitOptions options, ILogger<PublicWriteLimiter> logger)
    {
        this.logger = logger;
        if (!options.Enabled)
            return;
        var perMinute = Math.Max(1, options.PerMinute);
        var perDay = Math.Max(1, options.PerDay);
        limiter = PartitionedRateLimiter.CreateChained(
            PartitionedRateLimiter.Create<string, string>(address => RateLimitPartition.GetFixedWindowLimiter("m|" + address,
                _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })),
            PartitionedRateLimiter.Create<string, string>(address => RateLimitPartition.GetSlidingWindowLimiter("d|" + address,
                _ => new SlidingWindowRateLimiterOptions { PermitLimit = perDay, Window = TimeSpan.FromDays(1), SegmentsPerWindow = 24, QueueLimit = 0 })));
    }

    public bool Enabled => limiter is not null;

    /// <summary>
    /// Takes one permit for the request's client address. Over a limit, the response becomes a 429 with
    /// <c>Retry-After</c> and a <see cref="GraphQLException"/> (<see cref="RejectedCode"/>) is thrown. Off: does nothing.
    /// </summary>
    public void Check(HttpContext? http)
    {
        if (limiter is null || http is null)
            return;
        using var lease = limiter.AttemptAcquire(ClientAddress.Of(http));
        if (lease.IsAcquired)
            return;

        var retryAfter = lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : (TimeSpan?)null;
        var response = http.Response;
        // GraphQL writes 200 for a field error; the status is turned to 429 as the response starts.
        response.OnStarting(() =>
        {
            response.StatusCode = StatusCodes.Status429TooManyRequests;
            if (retryAfter is { } r)
                response.Headers.RetryAfter = ((int)Math.Ceiling(r.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            return Task.CompletedTask;
        });
        logger.LogWarning("Anonymous write refused by the per-address limit (PS-5.8).");
        throw new GraphQLException(ErrorBuilder.New().SetMessage(RejectedMessage).SetCode(RejectedCode).Build());
    }

    public void Dispose() => limiter?.Dispose();
}

/// <summary>
/// The client's address as this service sees it behind Cloudflare, the ingress and the graph gateway — the same rule as
/// Core's <c>HttpClientAddress</c> for its sign-up limit, and what the gateway forwards these headers for (gateway G4):
/// <c>CF-Connecting-IP</c> (set by Cloudflare), else the first <c>X-Forwarded-For</c> entry, else the socket peer.
/// <para>
/// Good enough for a rate limit, never for access. Limitation: a caller who reaches the service around Cloudflare can set
/// these headers and spread their requests over made-up addresses; the per-link limit still holds them. Without the
/// headers every request would come from the gateway's own address, so the socket peer alone would limit everyone together.
/// </para>
/// </summary>
public static class ClientAddress
{
    public const string Unknown = "unknown";

    public static string Of(HttpContext http)
    {
        var headers = http.Request.Headers;
        if (headers["CF-Connecting-IP"].ToString().Trim() is { Length: > 0 } cf)
            return cf;
        if (headers["X-Forwarded-For"].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault() is { Length: > 0 } forwarded)
            return forwarded;
        return http.Connection.RemoteIpAddress?.ToString() ?? Unknown;
    }
}

public static class PublicWriteLimitsInstaller
{
    public static IServiceCollection AddPublicWriteLimits(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.AddSingleton(configuration.GetSection(PublicWriteLimitOptions.SectionName).Get<PublicWriteLimitOptions>()
            ?? new PublicWriteLimitOptions());
        services.AddSingleton<PublicWriteLimiter>();
        return services;
    }
}
