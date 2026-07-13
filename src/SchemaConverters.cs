using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json.Nodes;
using Bridge;

namespace Weave;

/// <summary>Turns JSON Schema documents and CLR types into Bridge's protocol-neutral <see cref="ConnectorSchema"/> so they can be diffed and mapped like discovered schemas.</summary>
public static class SchemaConverters
{
    private static readonly ConnectorOperation NoBinding = new("-");

    public static ConnectorSchema FromJsonSchema(JsonNode schema, string rootName = "Root")
    {
        var types = new Dictionary<string, TypeSchema>();
        var defs = (schema["$defs"] ?? schema["definitions"]) as JsonObject;
        var root = Convert(schema, rootName, types, defs, 0);
        if (root.Type != rootName && !types.ContainsKey(rootName))                       // a scalar/array root: wrap so it still diffs
            types[rootName] = new TypeSchema(rootName, [new FieldSchema("value", root.Type, Repeated: root.Repeated)]);
        if (defs is not null) foreach (var (n, d) in defs) if (d is not null && !types.ContainsKey(n)) Convert(d, n, types, defs, 0);
        return new ConnectorSchema(ConnectorProtocol.Rest, [], types);
    }

    private static (string Type, bool Repeated) Convert(JsonNode? node, string name, Dictionary<string, TypeSchema> types, JsonObject? defs, int depth)
    {
        if (node is not JsonObject o || depth > 12) return ("object", false);

        if (o["$ref"]?.GetValue<string>() is { } reference)
        {
            var target = reference[(reference.LastIndexOf('/') + 1)..];
            if (!types.ContainsKey(target) && defs?[target] is { } d) { types[target] = new TypeSchema(target, []); Convert(d, target, types, defs, depth + 1); }
            return (target, false);
        }

        var type = o["type"] is JsonArray ta ? ta.Select(t => t?.GetValue<string>()).FirstOrDefault(t => t != "null") : o["type"]?.GetValue<string>();
        if (o["enum"] is JsonArray en)
        {
            types[name] = new TypeSchema(name, [], [.. en.Select(e => e?.ToString() ?? "null")]);
            return (name, false);
        }

        switch (type)
        {
            case "array":
            {
                var (itemType, _) = Convert(o["items"], name + "Item", types, defs, depth + 1);
                return (itemType, true);
            }
            case "object" or null when o["properties"] is JsonObject props:
            {
                var required = (o["required"] as JsonArray)?.Select(r => r?.GetValue<string>()).ToHashSet() ?? [];
                var fields = new List<FieldSchema>();
                types[name] = new TypeSchema(name, fields);
                foreach (var (pn, pv) in props)
                {
                    var (ft, repeated) = Convert(pv, $"{name}.{pn}", types, defs, depth + 1);
                    fields.Add(new FieldSchema(pn, ft, required.Contains(pn), repeated, pv?["description"]?.GetValue<string>()));
                }
                return (name, false);
            }
            case "string": return ("string", false);
            case "integer": return ("integer", false);
            case "number": return ("number", false);
            case "boolean": return ("boolean", false);
            default: return ("object", false);
        }
    }

    public static ConnectorSchema FromClrType(Type root)
    {
        var types = new Dictionary<string, TypeSchema>();
        var (t, repeated) = Describe(root, types, 0);
        if (!types.ContainsKey(TypeName(root)) && t != TypeName(root)) types["Root"] = new TypeSchema("Root", [new FieldSchema("value", t, Repeated: repeated)]);
        return new ConnectorSchema(ConnectorProtocol.Rest, [], types);
    }

    private static string TypeName(Type t) => t.IsGenericType ? t.Name[..t.Name.IndexOf('`')] + "Of" + string.Join("", t.GetGenericArguments().Select(TypeName)) : t.Name;

    private static (string Type, bool Repeated) Describe(Type type, Dictionary<string, TypeSchema> types, int depth)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string) || type == typeof(char) || type == typeof(Guid) || type == typeof(Uri)) return ("string", false);
        if (type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly) || type == typeof(TimeOnly) || type == typeof(TimeSpan)) return ("string", false);
        if (type == typeof(bool)) return ("boolean", false);
        if (type == typeof(byte[])) return ("bytes", false);
        if (type == typeof(decimal) || type == typeof(double) || type == typeof(float)) return ("number", false);
        if (type.IsPrimitive) return ("integer", false);
        if (type.IsEnum)
        {
            var n = TypeName(type);
            types[n] = new TypeSchema(n, [], [.. Enum.GetNames(type)]);
            return (n, false);
        }
        if (type == typeof(object) || typeof(System.Collections.IDictionary).IsAssignableFrom(type) || type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDictionary<,>))) return ("object", false);
        if (type.IsArray) return (Describe(type.GetElementType()!, types, depth + 1).Type, true);
        if (type.GetInterfaces().Concat([type]).FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>)) is { } en)
            return (Describe(en.GetGenericArguments()[0], types, depth + 1).Type, true);

        var name = TypeName(type);
        if (types.ContainsKey(name) || depth > 10) return (name, false);
        var fields = new List<FieldSchema>();
        types[name] = new TypeSchema(name, fields);
        var nullability = new NullabilityInfoContext();
        foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0 && p.CanRead).OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            var (ft, repeated) = Describe(p.PropertyType, types, depth + 1);
            var required = p.GetCustomAttribute<RequiredAttribute>() is not null || p.GetCustomAttributes().Any(a => a.GetType().Name == "RequiredMemberAttribute");
            fields.Add(new FieldSchema(ToCamel(p.Name), ft, required, repeated));
        }
        return (name, false);
    }

    private static string ToCamel(string s) => s.Length == 0 ? s : char.ToLowerInvariant(s[0]) + s[1..];
}
