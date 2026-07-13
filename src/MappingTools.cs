using Bridge;

namespace Weave;

/// <summary>Checks a mapping against the source and target schemas, and proposes one from field names.</summary>
public static class MappingTools
{
    private static readonly HashSet<string> Primitives = ["string", "integer", "number", "boolean", "bytes", "object"];

    /// <summary>Static validation: unknown source/target paths, required target fields nobody fills, and types that don't line up without a transform.</summary>
    public static IReadOnlyList<MappingIssue> Validate(MappingDefinition mapping, ConnectorSchema sourceSchema, string sourceType, ConnectorSchema targetSchema, string targetType)
    {
        var issues = new List<MappingIssue>();
        var filled = new HashSet<string>(StringComparer.Ordinal);

        foreach (var f in mapping.Fields)
        {
            filled.Add(f.Target);
            var targetField = Resolve(targetSchema, targetType, f.Target, allowWildcard: false, out var targetRepeated, out var targetMissing);
            if (targetField is null) { issues.Add(new(f.Target, $"Target path '{f.Target}' does not exist on '{targetType}'.{targetMissing}")); continue; }

            var sources = f.Sources ?? (f.Source is null ? [] : [f.Source]);
            foreach (var src in sources)
            {
                var sf = Resolve(sourceSchema, sourceType, src, allowWildcard: true, out var srcRepeated, out var srcMissing);
                if (sf is null) { issues.Add(new(f.Target, $"Source path '{src}' does not exist on '{sourceType}'.{srcMissing}")); continue; }
                if (f.Transforms is { Count: > 0 } || f.Sources is { Count: > 1 }) continue;         // a transform may convert; can't judge statically
                if (srcRepeated != targetRepeated) issues.Add(new(f.Target, $"'{src}' is {(srcRepeated ? "a list" : "a single value")} but '{f.Target}' is {(targetRepeated ? "a list" : "a single value")}.", IssueSeverity.Warning));
                else if (!Compatible(sf.Type, targetField.Type)) issues.Add(new(f.Target, $"'{src}' ({sf.Type}) is not assignable to '{f.Target}' ({targetField.Type}); add a transform.", IssueSeverity.Warning));
            }
        }

        if (targetSchema.Types.TryGetValue(targetType, out var tt))
            foreach (var req in tt.Fields.Where(x => x.Required && !filled.Any(t => t == x.Name || t.StartsWith(x.Name + ".", StringComparison.Ordinal))))
                issues.Add(new(req.Name, $"Required target field '{req.Name}' has no mapping."));
        return issues;
    }

    /// <summary>Proposes mappings for fields whose names match after ignoring case and separators (<c>order_id</c> ≙ <c>orderId</c>), adding a conversion transform where types differ. A starting point for a human, not an answer.</summary>
    public static MappingDefinition Suggest(string name, ConnectorSchema sourceSchema, string sourceType, ConnectorSchema targetSchema, string targetType)
    {
        var fields = new List<FieldMapping>();
        Suggest(sourceSchema, sourceType, "", targetSchema, targetType, "", fields, 0);
        return new MappingDefinition(name, fields);
    }

    private static void Suggest(ConnectorSchema ss, string st, string sp, ConnectorSchema ts, string tt, string tp, List<FieldMapping> output, int depth)
    {
        if (depth > 4 || !ss.Types.TryGetValue(st, out var source) || !ts.Types.TryGetValue(tt, out var target)) return;
        var sourceByName = source.Fields.GroupBy(f => Normalize(f.Name)).ToDictionary(g => g.Key, g => g.First());
        foreach (var t in target.Fields)
        {
            if (!sourceByName.TryGetValue(Normalize(t.Name), out var s)) continue;
            var sPath = sp + s.Name; var tPath = tp + t.Name;
            if (ss.Types.ContainsKey(s.Type) && ts.Types.ContainsKey(t.Type) && !s.Repeated && !t.Repeated && ss.Types[s.Type].EnumValues is null)
            {
                Suggest(ss, s.Type, sPath + ".", ts, t.Type, tPath + ".", output, depth + 1);
                continue;
            }
            output.Add(new FieldMapping(tPath) { Source = sPath, Required = t.Required, Transforms = ConversionFor(s.Type, t.Type) });
        }
    }

    private static IReadOnlyList<TransformStep>? ConversionFor(string from, string to)
    {
        if (from == to || Compatible(from, to)) return null;
        return to switch
        {
            "string" => [new TransformStep("string")],
            "number" => [new TransformStep("number")],
            "integer" => [new TransformStep("integer")],
            "boolean" => [new TransformStep("boolean")],
            _ => null,
        };
    }

    private static bool Compatible(string from, string to) => from == to || (from == "integer" && to == "number") || to == "object" || from == "object" && !Primitives.Contains(to);

    private static string Normalize(string s) => new([.. s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);

    /// <summary>Walks a dotted path through the schema, returning the addressed field (or null and why).</summary>
    private static FieldSchema? Resolve(ConnectorSchema schema, string typeName, string path, bool allowWildcard, out bool repeated, out string why)
    {
        repeated = false; why = "";
        var current = typeName; FieldSchema? field = null;
        var segs = (path.StartsWith("$.", StringComparison.Ordinal) ? path[2..] : path).Split('.');
        for (var i = 0; i < segs.Length; i++)
        {
            var seg = segs[i];
            if (field is { Repeated: true } && (seg == "*" && allowWildcard || int.TryParse(seg, out _))) { if (seg == "*") repeated = true; else repeated = false; if (i == segs.Length - 1) return field; continue; }
            if (!schema.Types.TryGetValue(current, out var type)) { why = $" '{current}' has no fields."; return null; }
            field = type.Fields.FirstOrDefault(f => f.Name == seg);
            if (field is null) { why = $" Unknown field '{seg}' on '{current}'."; return null; }
            repeated = field.Repeated;
            current = field.Type;
        }
        return field;
    }
}
