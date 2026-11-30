using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using ZeroNova_Packages.Privacy;
using ZeroNovaRealEstate.Infrastructure.Privacy;
using ZeroNovaRealEstate.Models.Configuration;

namespace ZeroNovaRealEstate.Api.Endpoints;

/// <summary>
/// The privacy door: <c>POST /internal/privacy/export</c>. ZeroNovaCore's privacy requests hub asks for this service's part
/// of one person's data in one company (zeronova-core docs/privacy-requests.md, "The contract"), inside the network
/// (<c>http://zeronova-real-estate:8080</c>), never through the edge gateway.
/// <para>
/// No JWT: the gate is the shared privacy key in <c>X-Privacy-Key</c> (<c>Privacy:ServiceKey</c>, Core's secret
/// <c>zeronovacore--Privacy--ServiceKey</c>), apart from the usage key because it hands out personal data, compared in
/// constant time. Key not configured → 404 (the door is off); missing or wrong key → 401. Reads only. The answer is built
/// from <see cref="EstateDataMap"/>: only that company, deleted rows included, Aadhaar and PAN as their last 4 only.
/// </para>
/// </summary>
public static class PrivacyEndpoints
{
    public const string Route = "/internal/privacy/export";
    public const string KeyHeader = "X-Privacy-Key";

    /// <summary>At most this many phones and this many emails in one request.</summary>
    public const int MaxKeys = 10;

    /// <summary>Core's request: the company and the person's phones (with the country code) and emails.</summary>
    public sealed record PartRequest(string? CompanyId, List<string>? Phones, List<string>? Emails);

    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static IServiceCollection AddPrivacyEndpoint(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<PrivacyOptions>(configuration.GetSection(PrivacyOptions.SectionName));
        return services;
    }

    public static IEndpointRouteBuilder MapPrivacyEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost(Route, ExportAsync).AllowAnonymous().ExcludeFromDescription();   // the key below is the gate, not a token
        return app;
    }

    private static async Task<IResult> ExportAsync(HttpContext http, PartRequest? body, IOptions<PrivacyOptions> options, IMongoDatabase database,
        CancellationToken ct)
    {
        var expected = options.Value.ServiceKey?.Trim();
        if (string.IsNullOrEmpty(expected))
            return Results.NotFound();
        if (!KeyMatches(http.Request.Headers[KeyHeader].ToString().Trim(), expected))
            return Results.Unauthorized();

        var company = body?.CompanyId?.Trim() ?? string.Empty;
        if (company.Length is 0 or > 64)
            return Results.BadRequest(new { error = "companyId is required." });
        var phones = Clean(body?.Phones);
        var emails = Clean(body?.Emails);
        if (phones.Count + emails.Count == 0)
            return Results.BadRequest(new { error = "Give the person's phone or email." });
        if (phones.Count > MaxKeys || emails.Count > MaxKeys)
            return Results.BadRequest(new { error = $"At most {MaxKeys} phones and {MaxKeys} emails." });

        var part = await PersonDataReader.ReadAsync(database, EstateDataMap.Map, company, PersonKeys.Of(phones: phones, emails: emails), resolve: true, ct);
        http.Response.Headers.CacheControl = "no-store";
        return Results.Bytes(JsonSerializer.SerializeToUtf8Bytes(part.Json, Readable), "application/json");
    }

    private static List<string> Clean(List<string>? values) =>
        (values ?? []).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).Distinct().ToList();

    /// <summary>Constant time, whatever the lengths: both sides are hashed first.</summary>
    private static bool KeyMatches(string given, string expected) =>
        given.Length > 0
        && CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(given)), SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
}
