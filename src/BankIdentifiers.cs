using System.Collections.Frozen;

namespace Weave;

/// <summary>
/// International bank account numbers (ISO 13616): letters in capitals with no spaces, a country code, two check digits whose mod-97
/// remainder is 1, and the length that country's IBANs have (the SWIFT registry). A country not in <see cref="Lengths"/> is checked by the
/// general rule only (15 to 34 characters).
/// </summary>
public static class Iban
{
    /// <summary>IBAN length per country (SWIFT IBAN registry).</summary>
    public static readonly FrozenDictionary<string, int> Lengths = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["AD"] = 24, ["AE"] = 23, ["AL"] = 28, ["AT"] = 20, ["AZ"] = 28, ["BA"] = 20, ["BE"] = 16, ["BG"] = 22, ["BH"] = 22, ["BR"] = 29,
        ["BY"] = 28, ["CH"] = 21, ["CR"] = 22, ["CY"] = 28, ["CZ"] = 24, ["DE"] = 22, ["DK"] = 18, ["DO"] = 28, ["EE"] = 20, ["EG"] = 29,
        ["ES"] = 24, ["FI"] = 18, ["FO"] = 18, ["FR"] = 27, ["GB"] = 22, ["GE"] = 22, ["GI"] = 23, ["GL"] = 18, ["GR"] = 27, ["GT"] = 28,
        ["HR"] = 21, ["HU"] = 28, ["IE"] = 22, ["IL"] = 23, ["IQ"] = 23, ["IS"] = 26, ["IT"] = 27, ["JO"] = 30, ["KW"] = 30, ["KZ"] = 20,
        ["LB"] = 28, ["LC"] = 32, ["LI"] = 21, ["LT"] = 20, ["LU"] = 20, ["LV"] = 21, ["MC"] = 27, ["MD"] = 24, ["ME"] = 22, ["MK"] = 19,
        ["MR"] = 27, ["MT"] = 31, ["MU"] = 30, ["NL"] = 18, ["NO"] = 15, ["PK"] = 24, ["PL"] = 28, ["PS"] = 29, ["PT"] = 25, ["QA"] = 29,
        ["RO"] = 24, ["RS"] = 22, ["SA"] = 24, ["SC"] = 31, ["SE"] = 24, ["SI"] = 19, ["SK"] = 24, ["SM"] = 27, ["ST"] = 25, ["SV"] = 28,
        ["TL"] = 23, ["TN"] = 24, ["TR"] = 26, ["UA"] = 29, ["VA"] = 22, ["VG"] = 24, ["XK"] = 20,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Capitals, without spaces or hyphens (how IBANs are stored and compared).</summary>
    public static string Normalize(string? iban) =>
        new([.. (iban ?? string.Empty).Where(c => !char.IsWhiteSpace(c) && c != '-').Select(char.ToUpperInvariant)]);

    /// <summary>True for a normalized IBAN with a valid structure, check digits and (for registry countries) length.</summary>
    public static bool IsValid(string? normalized)
    {
        if (normalized is not { Length: >= 15 and <= 34 } || !char.IsAsciiLetterUpper(normalized[0]) || !char.IsAsciiLetterUpper(normalized[1]) ||
            !char.IsAsciiDigit(normalized[2]) || !char.IsAsciiDigit(normalized[3]) || !normalized.All(char.IsAsciiLetterOrDigit))
        {
            return false;
        }

        if (Lengths.TryGetValue(normalized[..2], out var length) && normalized.Length != length) return false;

        var remainder = 0;
        foreach (var c in normalized[4..] + normalized[..4])
        {
            remainder = char.IsAsciiDigit(c) ? ((remainder * 10) + (c - '0')) % 97 : ((remainder * 100) + (c - 'A' + 10)) % 97;
        }

        return remainder == 1;
    }

    /// <summary>The country code of a normalized IBAN.</summary>
    public static string CountryOf(string normalized) => normalized.Length >= 2 ? normalized[..2] : string.Empty;

    /// <summary>Spaces every four characters, as people read IBANs.</summary>
    public static string Format(string normalized) =>
        string.Join(' ', Enumerable.Range(0, (normalized.Length + 3) / 4).Select(i => normalized.Substring(i * 4, Math.Min(4, normalized.Length - (i * 4)))));
}

/// <summary>Business identifier codes (ISO 9362): 4 letters (bank), 2 letters (country), 2 letters or digits (location), optionally 3 more (branch).</summary>
public static class Bic
{
    public static string Normalize(string? bic) => new([.. (bic ?? string.Empty).Where(c => !char.IsWhiteSpace(c)).Select(char.ToUpperInvariant)]);

    public static bool IsValid(string? normalized) =>
        normalized is { Length: 8 or 11 } && normalized[..6].All(char.IsAsciiLetterUpper) && normalized[6..].All(char.IsAsciiLetterOrDigit);
}
