namespace ZeroNovaRealEstate.Application.Features.Common;

/// <summary>
/// How Aadhaar and PAN are shown and printed masked (privacy baseline PS-5.9). Only the last four characters are kept in
/// clear (<c>aadhaarLast4</c>, <c>panLast4</c>, <c>dealerPanLast4</c>), so a masked number never needs the sealed value:
/// <list type="bullet">
/// <item>Aadhaar <c>1234 5678 9012</c> → <c>XXXX XXXX 9012</c> (UIDAI's masked Aadhaar: only the last 4 digits).</item>
/// <item>PAN <c>ABCDE1234F</c> → <c>XXXXXX234F</c>: the last 4 characters (3 digits and the check letter), the rest X. Ten
/// characters like a PAN, but never a valid one (a real PAN has 5 letters then 4 digits), so it is never mistaken for one
/// when an app sends it back (<see cref="IsMaskedPan"/>).</item>
/// </list>
/// </summary>
public static class IdentityMask
{
    public static string Aadhaar(string last4) => $"XXXX XXXX {last4}";

    public static string Pan(string last4) => "XXXXXX" + last4;

    /// <summary>A masked PAN as <see cref="Pan"/> makes it (an app sending the shown value back unchanged).</summary>
    public static bool IsMaskedPan(string? value) =>
        value?.Trim() is { Length: 10 } v && v.StartsWith("XXXXXX", StringComparison.OrdinalIgnoreCase);
}
