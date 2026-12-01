using System.Net.Http.Json;
using System.Text.Json;
using ZeroNovaRealEstate.Models.Configuration;

namespace ZeroNovaRealEstate.Infrastructure.Documents;

/// <summary>
/// zeronova-document-helper's internal door for the files this service stored (photos, brochures, site and floor plans,
/// police-verification papers): <c>POST /internal/documents/delete</c>.
/// </summary>
public interface IDocumentFiles
{
    /// <summary>False while <c>Documents:InternalUrl</c> or <c>Documents:ServiceKey</c> is not set.</summary>
    bool IsConfigured { get; }

    /// <summary>
    /// Deletes these keys (<c>zeronova.&lt;feature&gt;.ai/&lt;type&gt;/…</c>, relative to the company) in the company's folder and
    /// returns how many had files. A key with nothing left is not an error. A refusal or failure throws
    /// <see cref="HttpRequestException"/>.
    /// </summary>
    Task<int> DeleteAsync(string companyId, IReadOnlyList<string> keys, CancellationToken ct);
}

/// <summary>
/// <see cref="IDocumentFiles"/> over HTTP: this service's key in <c>x-service-key</c> (document-helper knows it as the
/// service <c>realestate</c>) and the company in <c>x-company-id</c>, at most <see cref="MaxPaths"/> keys a call. The
/// answer is document-helper's <c>{ success, data: { paths, deleted, missing, objects }, errors }</c>.
/// </summary>
public sealed class DocumentFilesClient(HttpClient http, DocumentsOptions options) : IDocumentFiles
{
    public const string DeleteRoute = "/internal/documents/delete";

    /// <summary>document-helper's limit (<c>DocumentService.MaxDeletePaths</c>).</summary>
    public const int MaxPaths = 200;

    public bool IsConfigured => options.CanDeleteFiles;

    public async Task<int> DeleteAsync(string companyId, IReadOnlyList<string> keys, CancellationToken ct)
    {
        if (!IsConfigured)
            throw new InvalidOperationException("Documents:InternalUrl and Documents:ServiceKey must be set to delete files.");

        var deleted = 0;
        foreach (var chunk in keys.Chunk(MaxPaths))
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, options.InternalUrl.Trim().TrimEnd('/') + DeleteRoute)
            {
                Content = JsonContent.Create(new { paths = chunk }, options: Json),
            };
            request.Headers.Add("x-service-key", options.ServiceKey.Trim());
            request.Headers.Add("x-company-id", companyId);

            using var response = await http.SendAsync(request, ct);
            Envelope? envelope;
            try
            {
                envelope = await response.Content.ReadFromJsonAsync<Envelope>(Json, ct);
            }
            catch (JsonException)
            {
                envelope = null;
            }
            if (!response.IsSuccessStatusCode || envelope is not { Success: true, Data: { } result })
                throw new HttpRequestException(
                    $"zeronova-document-helper did not delete the files: {(int)response.StatusCode} {envelope?.Errors?.FirstOrDefault()}".TrimEnd(),
                    null, response.StatusCode);
            deleted += result.Deleted;
        }
        return deleted;
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Result(int Paths, int Deleted, int Missing, int Objects);

    private sealed record Envelope(bool Success, Result? Data, IReadOnlyList<string>? Errors);
}
