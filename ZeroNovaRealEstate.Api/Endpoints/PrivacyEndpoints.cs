using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using ZeroNova_Packages.Privacy;
using ZeroNovaRealEstate.Infrastructure.Documents;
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
/// <para>
/// <c>POST /internal/privacy/erase</c> (PS-3.2), beside it with the same key and the same internal-path rule, takes the same
/// keys plus this service's own ids for the person and <c>dryRun</c>, and answers the package's
/// <see cref="PersonErasureResult"/> (<see cref="EstateEraser"/>): requirements, matches, share links, visits, enquiries and
/// customer summaries deleted; a party deleted, or minimised when on a legal record; deals, tenancies, brokerage bills and
/// properties kept, with the reason. A dry run writes nothing. Running it again is safe.
/// </para>
/// <para>
/// <c>POST /internal/privacy/erase-company</c> (PS-4.4), with the same key and internal-path rule, erases the whole
/// company (the company exit): <c>{ companyId, dryRun, confirm }</c>, refused with a 400 by the package's
/// <see cref="CompanyEraseRequest.Validate"/> (<c>dryRun</c> required; a real run needs <c>confirm</c> equal to
/// <c>companyId</c>). It answers the package's <see cref="CompanyErasureResult"/> (<see cref="EstateCompanyEraser"/>): every
/// row of the company in every collection, legal records too, and its photos and papers in zeronova-document-helper
/// (deleted first). A real run that finds files while document-helper's internal door is not configured is a 503, and a
/// refused or failed file delete a 502; nothing is erased then. Running it again is safe.
/// </para>
/// </summary>
public static class PrivacyEndpoints
{
    public const string Route = "/internal/privacy/export";
    public const string EraseRoute = "/internal/privacy/erase";
    public const string EraseCompanyRoute = "/internal/privacy/erase-company";
    public const string KeyHeader = "X-Privacy-Key";

    /// <summary>At most this many phones and this many emails in one request.</summary>
    public const int MaxKeys = 10;

    /// <summary>At most this many ids in one erase.</summary>
    public const int MaxIds = 50;

    /// <summary>Core's request: the company and the person's phones (with the country code) and emails.</summary>
    public sealed record PartRequest(string? CompanyId, List<string>? Phones, List<string>? Emails);

    /// <summary>
    /// Core's erase: the company, the person's phones and emails as for the export, this service's own ids for them (party,
    /// lead, contact or requirement ids) if Core has any, Core's refs (not used here), and <c>dryRun</c>, which must be
    /// given: a body without it erases nothing.
    /// </summary>
    public sealed record EraseRequest(string? CompanyId, List<string>? Ids, List<string>? Phones, List<string>? Emails, List<string>? Refs, bool? DryRun);

    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static IServiceCollection AddPrivacyEndpoint(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<PrivacyOptions>(configuration.GetSection(PrivacyOptions.SectionName));
        return services;
    }

    public static IEndpointRouteBuilder MapPrivacyEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost(Route, ExportAsync).AllowAnonymous().ExcludeFromDescription();   // the key below is the gate, not a token
        app.MapPost(EraseRoute, EraseAsync).AllowAnonymous().ExcludeFromDescription();
        app.MapPost(EraseCompanyRoute, EraseCompanyAsync).AllowAnonymous().ExcludeFromDescription();
        return app;
    }

    /// <summary>Null when the key is right; else the door's answer: 404 (no key configured, the door is off) or 401.</summary>
    private static IResult? Gate(HttpContext http, IOptions<PrivacyOptions> options)
    {
        var expected = options.Value.ServiceKey?.Trim();
        if (string.IsNullOrEmpty(expected))
            return Results.NotFound();
        if (!KeyMatches(http.Request.Headers[KeyHeader].ToString().Trim(), expected))
            return Results.Unauthorized();
        return null;
    }

    private static async Task<IResult> EraseAsync(HttpContext http, EraseRequest? body, IOptions<PrivacyOptions> options, IMongoDatabase database,
        ILoggerFactory loggers, CancellationToken ct)
    {
        if (Gate(http, options) is { } refused)
            return refused;

        var company = body?.CompanyId?.Trim() ?? string.Empty;
        if (company.Length is 0 or > 64)
            return Results.BadRequest(new { error = "companyId is required." });
        if (body?.DryRun is not { } dryRun)
            return Results.BadRequest(new { error = "Say dryRun: true to count, false to erase." });
        var ids = Clean(body.Ids);
        var phones = Clean(body.Phones);
        var emails = Clean(body.Emails);
        if (ids.Count + phones.Count + emails.Count == 0)
            return Results.BadRequest(new { error = "Give the person's phone, email or ids." });
        if (phones.Count > MaxKeys || emails.Count > MaxKeys || ids.Count > MaxIds)
            return Results.BadRequest(new { error = $"At most {MaxKeys} phones, {MaxKeys} emails and {MaxIds} ids." });

        var result = await EstateEraser.EraseAsync(database, company, PersonKeys.Of(ids, phones, emails), dryRun, ct);

        // Counts only, never a name, phone or email.
        loggers.CreateLogger(typeof(PrivacyEndpoints).FullName!).LogInformation(
            "Privacy erase for a person ({Mode}): {Rows} rows in {Collections} collections.", dryRun ? "dry run" : "erased", result.Rows, result.Collections.Count);
        http.Response.Headers.CacheControl = "no-store";
        return Results.Bytes(JsonSerializer.SerializeToUtf8Bytes(result, Readable), "application/json");
    }

    private static async Task<IResult> EraseCompanyAsync(HttpContext http, CompanyEraseRequest? body, IOptions<PrivacyOptions> options,
        IMongoDatabase database, ILoggerFactory loggers, CancellationToken ct)
    {
        if (Gate(http, options) is { } refused)
            return refused;
        if (CompanyEraseRequest.Validate(body) is { } error)
            return Results.BadRequest(new { error });
        var company = body!.CompanyId!.Trim();
        if (company.Length > 64)
            return Results.BadRequest(new { error = "companyId is too long." });
        var dryRun = body.DryRun!.Value;

        var log = loggers.CreateLogger(typeof(PrivacyEndpoints).FullName!);
        http.Response.Headers.CacheControl = "no-store";
        var files = http.RequestServices.GetService<IDocumentFiles>() is { IsConfigured: true } documents ? new EstateFileEraser(documents, company) : null;
        CompanyErasureResult result;
        try
        {
            result = await EstateCompanyEraser.EraseAsync(database, files, company, dryRun, ct);
        }
        catch (InvalidOperationException) when (files is null)
        {
            // The package found files and had no file eraser: it threw before writing anything.
            log.LogWarning("Company erase of {CompanyId} refused: it has files and Documents:InternalUrl or Documents:ServiceKey is not set. Nothing was erased.", company);
            return Results.Json(new { error = "The company has files in zeronova-document-helper, and this service cannot delete them yet (Documents:InternalUrl and Documents:ServiceKey). Nothing was erased." },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        catch (HttpRequestException ex)
        {
            // Files go first: the rows that point at them are all still here for the next run.
            log.LogWarning("Company erase of {CompanyId} stopped: zeronova-document-helper answered {Status} to the file delete. No row was erased.",
                company, (int?)ex.StatusCode);
            return Results.Json(new { error = "zeronova-document-helper did not delete the company's files, so no row was erased. Run the erase again." },
                statusCode: StatusCodes.Status502BadGateway);
        }

        // Counts only: the company, never a name, phone, email or file name.
        log.LogInformation(
            "Company erase of {CompanyId} ({Mode}): {Rows} rows in {Collections} collections, {Files} files ({FilesErased} deleted, {Skipped} not document-helper's).",
            company, dryRun ? "dry run" : "erased", result.Rows, result.Collections.Count, result.Collections.Sum(c => c.Files), result.FilesErased, files?.Skipped ?? 0);
        return Results.Bytes(JsonSerializer.SerializeToUtf8Bytes(result, Readable), "application/json");
    }

    private static async Task<IResult> ExportAsync(HttpContext http, PartRequest? body, IOptions<PrivacyOptions> options, IMongoDatabase database,
        CancellationToken ct)
    {
        if (Gate(http, options) is { } refused)
            return refused;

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
