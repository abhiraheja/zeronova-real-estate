using System.Text.RegularExpressions;
using ZeroNova_Packages.Privacy;
using ZeroNovaRealEstate.Infrastructure.Documents;

namespace ZeroNovaRealEstate.Infrastructure.Privacy;

/// <summary>
/// The company erase's <see cref="IPersonFileEraser"/> (PS-4.4): deletes the company's photos and papers in
/// zeronova-document-helper (<see cref="IDocumentFiles"/>), for one company.
/// <para>
/// The rows hold what the app's upload answered: a public file (photos, brochures, site and floor plans) as its full
/// public address, a private one (a tenancy's police-verification paper) as its key. Both become the key
/// document-helper takes, <c>zeronova.real-estate.ai/&lt;type&gt;/…</c> (<see cref="KeyOf"/>). A value that is not a
/// document-helper file (a link typed by hand) is not sent, and neither is a key filed under another feature, because
/// document-helper refuses the whole call for one key this service may not delete: both are counted in
/// <see cref="Skipped"/>.
/// </para>
/// Safe to run twice: document-helper counts a key with nothing left as missing, not as an error.
/// </summary>
public sealed class EstateFileEraser(IDocumentFiles documents, string companyId) : IPersonFileEraser
{
    /// <summary>The feature the app files every real-estate upload under (<c>project="real-estate"</c>).</summary>
    public const string Feature = "real-estate";

    private static readonly Regex Domain = new(@"^zeronova\.([^./]+)\.(in|ai|com)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Values handed in that were not sent: not a document-helper file, or another feature's.</summary>
    public int Skipped { get; private set; }

    public async Task<int> DeleteAsync(IReadOnlyList<string> files, CancellationToken ct)
    {
        var keys = new List<string>();
        foreach (var file in files)
        {
            if (KeyOf(file) is { } key && FeatureOf(key) == Feature) keys.Add(key);
            else Skipped++;
        }
        keys = keys.Distinct(StringComparer.Ordinal).ToList();
        return keys.Count == 0 ? 0 : await documents.DeleteAsync(companyId, keys, ct);
    }

    /// <summary>
    /// The document-helper key of a stored value: a key as it is (<c>zeronova.real-estate.ai/p/…</c>), or the key inside a
    /// public address (<c>https://…/&lt;company&gt;/zeronova.real-estate.ai/i/…</c>, decoded). Null when it holds none.
    /// </summary>
    public static string? KeyOf(string? stored)
    {
        var value = stored?.Trim() ?? string.Empty;
        if (value.Length == 0) return null;

        string[] segments;
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        else if (value.Contains("://", StringComparison.Ordinal))
            return null;
        else
            segments = value.Split('/', StringSplitOptions.RemoveEmptyEntries);

        var at = Array.FindIndex(segments, s => Domain.IsMatch(s));
        // A key is the domain, the type letter and at least a file name.
        if (at < 0 || segments.Length - at < 3) return null;
        return string.Join('/', segments[at..]);
    }

    /// <summary>The feature of a key (<c>real-estate</c> in <c>zeronova.real-estate.ai/i/…</c>), lower case.</summary>
    public static string? FeatureOf(string key)
    {
        var match = Domain.Match(key.Split('/')[0]);
        return match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
    }
}
