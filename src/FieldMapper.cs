using System.Text.Json.Nodes;

namespace Weave;

internal static class Paths
{
    /// <summary>Reads a dotted path. Segments: property names, array indexes, <c>*</c> (project over an array).</summary>
    public static JsonNode? Read(JsonNode? root, string path)
    {
        var p = path.StartsWith("$.", StringComparison.Ordinal) ? path[2..] : path;
        return p.Length == 0 ? root : Walk(root, p.Split('.'), 0);
    }

    private static JsonNode? Walk(JsonNode? node, string[] segs, int i)
    {
        if (node is null) return null;
        if (i == segs.Length) return node;
        var seg = segs[i];
        switch (node)
        {
            case JsonArray arr when seg == "*":
            {
                var result = new JsonArray();
                foreach (var item in arr) if (Walk(item, segs, i + 1) is { } v) result.Add(v.DeepClone());
                return result;
            }
            case JsonArray arr when int.TryParse(seg, out var idx): return idx >= 0 && idx < arr.Count ? Walk(arr[idx], segs, i + 1) : null;
            case JsonObject o: return o.TryGetPropertyValue(seg, out var child) ? Walk(child, segs, i + 1) : null;
            default: return null;
        }
    }

    /// <summary>Writes a dotted path, creating intermediate objects.</summary>
    public static void Write(JsonObject root, string path, JsonNode? value)
    {
        var segs = path.Split('.');
        var cur = root;
        for (var i = 0; i < segs.Length - 1; i++)
        {
            if (cur[segs[i]] is not JsonObject next) cur[segs[i]] = next = new JsonObject();
            cur = next;
        }
        cur[segs[^1]] = value;
    }
}

internal sealed class FieldMapper(IEnumerable<IFieldTransform> transforms) : IFieldMapper
{
    private readonly Dictionary<string, IFieldTransform> _transforms = Index(transforms);

    private static Dictionary<string, IFieldTransform> Index(IEnumerable<IFieldTransform> all)
    {
        var d = new Dictionary<string, IFieldTransform>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in all) d[t.Name] = t;   // later registrations override built-ins
        return d;
    }

    public MappingResult Map(MappingDefinition mapping, JsonNode? source)
    {
        var target = new JsonObject();
        var issues = new List<MappingIssue>();

        foreach (var f in mapping.Fields)
        {
            JsonNode? value;
            if (f.Constant is not null) value = f.Constant.DeepClone();
            else if (f.Sources is { Count: > 0 } many) value = new JsonArray(many.Select(p => Paths.Read(source, p)?.DeepClone()).ToArray());
            else value = f.Source is null ? null : Paths.Read(source, f.Source)?.DeepClone();

            if (value is null || IsNull(value) || IsBlank(value)) value = f.Default?.DeepClone();       // blank cells (CSV) count as missing
            if (value is null)
            {
                if (f.Required) issues.Add(new MappingIssue(f.Target, $"Required value is missing (source '{f.Source ?? string.Join(",", f.Sources ?? [])}')."));
                continue;
            }

            var failed = false;
            foreach (var step in f.Transforms ?? [])
            {
                if (!_transforms.TryGetValue(step.Name, out var t)) { issues.Add(new MappingIssue(f.Target, $"Unknown transform '{step.Name}'.")); failed = true; break; }
                try { value = t.Apply(value, step.Args); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    issues.Add(new MappingIssue(f.Target, $"Transform '{step.Name}' failed: {ex.Message}")); failed = true; break;
                }
            }
            if (failed) continue;

            Paths.Write(target, f.Target, value);
        }
        return new MappingResult(target, issues);
    }

    private static bool IsBlank(JsonNode n) => n is JsonValue v && v.TryGetValue<string>(out var str) && string.IsNullOrWhiteSpace(str);

    private static bool IsNull(JsonNode n) => n is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Null;
}
