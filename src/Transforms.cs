using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Weave;

internal sealed class DelegateTransform(string name, Func<JsonNode?, JsonObject?, JsonNode?> apply) : IFieldTransform
{
    public string Name => name;
    public JsonNode? Apply(JsonNode? value, JsonObject? args) => apply(value, args);
}

internal static class BuiltInTransforms
{
    public static IEnumerable<IFieldTransform> All()
    {
        yield return T("trim", (v, _) => Str(v)?.Trim());
        yield return T("lower", (v, _) => Str(v)?.ToLowerInvariant());
        yield return T("upper", (v, _) => Str(v)?.ToUpperInvariant());
        yield return T("string", (v, _) => v is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : v?.ToJsonString());
        yield return T("number", (v, _) => Num(v));
        yield return T("integer", (v, _) => (long)Math.Round(Num(v), MidpointRounding.ToZero));
        yield return T("round", (v, a) => Math.Round(Num(v), a?["decimals"]?.GetValue<int>() ?? 0, MidpointRounding.AwayFromZero));
        yield return T("boolean", (v, _) => Bool(v));
        yield return T("date", Date);
        yield return T("split", (v, a) => new JsonArray((Str(v) ?? "").Split(a?["separator"]?.GetValue<string>() ?? ",").Select(x => (JsonNode?)JsonValue.Create(x.Trim())).ToArray()));
        yield return T("join", (v, a) => v is JsonArray arr ? string.Join(a?["separator"]?.GetValue<string>() ?? " ", arr.Where(x => x is not null).Select(x => Str(x)).Where(s => !string.IsNullOrEmpty(s))) : v);
        yield return T("first", (v, _) => v is JsonArray { Count: > 0 } arr ? arr[0]?.DeepClone() : null);
        yield return T("length", (v, _) => v switch { JsonArray a => a.Count, JsonValue jv when jv.TryGetValue<string>(out var s) => s.Length, _ => 0 });
        yield return T("substring", (v, a) => { var s = Str(v) ?? ""; var start = Math.Min(a?["start"]?.GetValue<int>() ?? 0, s.Length); return s.Substring(start, Math.Min(a?["length"]?.GetValue<int>() ?? s.Length - start, s.Length - start)); });
        yield return T("replace", (v, a) => Regex.Replace(Str(v) ?? "", a?["pattern"]?.GetValue<string>() ?? throw new ArgumentException("pattern is required"), a["replacement"]?.GetValue<string>() ?? "", RegexOptions.None, TimeSpan.FromMilliseconds(100)));
        yield return T("iban", (v, _) => Str(v) is { } s ? Iban.IsValid(Iban.Normalize(s)) ? Iban.Normalize(s) : throw new ArgumentException($"'{s}' is not a valid IBAN") : null);
        yield return T("bic", (v, _) => Str(v) is { } s ? Bic.IsValid(Bic.Normalize(s)) ? Bic.Normalize(s) : throw new ArgumentException($"'{s}' is not a valid BIC") : null);
        yield return T("map", (v, a) =>
        {
            var key = Str(v) ?? "";
            if (a?["values"] is JsonObject table && table.TryGetPropertyValue(key, out var hit)) return hit?.DeepClone();
            if (a is not null && a.ContainsKey("fallback")) return a["fallback"]?.DeepClone();
            throw new ArgumentException($"no mapping for '{key}'");
        });
    }

    private static IFieldTransform T(string n, Func<JsonNode?, JsonObject?, JsonNode?> f) => new DelegateTransform(n, f);

    private static string? Str(JsonNode? n) => n switch
    {
        null => null,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v => v.ToJsonString().Trim('"'),
        _ => n.ToJsonString(),
    };

    private static double Num(JsonNode? n)
    {
        if (n is JsonValue v)
        {
            if (v.GetValueKind() == JsonValueKind.Number) return double.Parse(v.ToJsonString(), CultureInfo.InvariantCulture);
            if (v.TryGetValue<string>(out var s) && double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
            if (v.GetValueKind() is JsonValueKind.True) return 1; if (v.GetValueKind() is JsonValueKind.False) return 0;
        }
        throw new FormatException($"'{n}' is not a number");
    }

    private static bool Bool(JsonNode? n)
    {
        if (n is JsonValue v)
        {
            switch (v.GetValueKind())
            {
                case JsonValueKind.True: return true;
                case JsonValueKind.False: return false;
                case JsonValueKind.Number: return Num(n) != 0;
                case JsonValueKind.String when v.TryGetValue<string>(out var s):
                    switch (s.Trim().ToLowerInvariant()) { case "true" or "yes" or "y" or "1" or "on": return true; case "false" or "no" or "n" or "0" or "off": return false; }
                    break;
            }
        }
        throw new FormatException($"'{n}' is not a boolean");
    }

    private static JsonNode? Date(JsonNode? n, JsonObject? a)
    {
        var s = Str(n) ?? throw new FormatException("no date");
        var formats = a?["from"] is JsonNode f ? new[] { f.GetValue<string>() } : null;
        var ok = formats is null
            ? DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt)
            : DateTimeOffset.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out dt);
        if (!ok) throw new FormatException($"'{s}' is not a date");
        return dt.ToString(a?["to"]?.GetValue<string>() ?? "yyyy-MM-dd'T'HH:mm:ssK", CultureInfo.InvariantCulture);
    }
}
