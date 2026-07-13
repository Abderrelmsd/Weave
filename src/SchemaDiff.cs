using Bridge;

namespace Weave;

public enum ChangeKind
{
    OperationAdded, OperationRemoved, OperationOutputChanged, OperationInputAdded, OperationInputRemoved, OperationInputChanged,
    TypeAdded, TypeRemoved, FieldAdded, FieldRemoved, FieldTypeChanged, FieldRequiredChanged, FieldRepeatedChanged, EnumValueAdded, EnumValueRemoved,
}

/// <param name="Path">e.g. <c>Order.total</c>, <c>op:GetOrder</c>, <c>op:GetOrder.id</c>.</param>
/// <param name="Breaking">Would existing consumers of the schema break? Judged by direction: output fields consumers read, input fields callers send.</param>
public sealed record SchemaChange(ChangeKind Kind, string Path, string? Before, string? After, bool Breaking, string Description);

public sealed record SchemaDiff(IReadOnlyList<SchemaChange> Changes)
{
    public bool IsEmpty => Changes.Count == 0;
    public bool HasBreakingChanges => Changes.Any(c => c.Breaking);
    public IEnumerable<SchemaChange> Breaking => Changes.Where(c => c.Breaking);
}

public static class SchemaDiffer
{
    /// <summary>Compares two schemas. Without operations (a bare type set, e.g. from JSON Schema or a CLR type) every type counts as both input and output.</summary>
    public static SchemaDiff Diff(ConnectorSchema before, ConnectorSchema after)
    {
        var changes = new List<SchemaChange>();
        var (inTypes, outTypes) = Reachability(before);
        var bare = before.Operations.Count == 0 && after.Operations.Count == 0;
        bool AsInput(string t) => bare || inTypes.Contains(t);
        bool AsOutput(string t) => bare || outTypes.Contains(t);

        // operations
        var beforeOps = before.Operations.ToDictionary(o => o.Name); var afterOps = after.Operations.ToDictionary(o => o.Name);
        foreach (var name in beforeOps.Keys.Except(afterOps.Keys).Order())
            changes.Add(new(ChangeKind.OperationRemoved, $"op:{name}", name, null, true, $"Operation '{name}' was removed."));
        foreach (var name in afterOps.Keys.Except(beforeOps.Keys).Order())
            changes.Add(new(ChangeKind.OperationAdded, $"op:{name}", null, name, false, $"Operation '{name}' was added."));
        foreach (var (name, b) in beforeOps.OrderBy(k => k.Key))
        {
            if (!afterOps.TryGetValue(name, out var a)) continue;
            if (b.Output != a.Output)
                changes.Add(new(ChangeKind.OperationOutputChanged, $"op:{name}", b.Output, a.Output, true, $"Operation '{name}' now returns '{a.Output}' instead of '{b.Output}'."));
            DiffInputs(name, b.Inputs, a.Inputs, changes);
        }

        // types
        foreach (var t in before.Types.Keys.Except(after.Types.Keys).Order())
            changes.Add(new(ChangeKind.TypeRemoved, t, t, null, AsInput(t) || AsOutput(t), $"Type '{t}' was removed."));
        foreach (var t in after.Types.Keys.Except(before.Types.Keys).Order())
            changes.Add(new(ChangeKind.TypeAdded, t, null, t, false, $"Type '{t}' was added."));
        foreach (var (tn, bt) in before.Types.OrderBy(k => k.Key))
        {
            if (!after.Types.TryGetValue(tn, out var at)) continue;
            DiffFields(tn, bt, at, AsInput(tn), AsOutput(tn), changes);
            DiffEnum(tn, bt, at, AsInput(tn), AsOutput(tn), changes);
        }
        return new SchemaDiff(changes);
    }

    /// <summary>Diffs two JSON Schema documents (draft-07 / 2020-12 subset: object/properties/required/items/enum/$ref).</summary>
    public static SchemaDiff DiffJsonSchema(System.Text.Json.Nodes.JsonNode before, System.Text.Json.Nodes.JsonNode after, string rootName = "Root")
        => Diff(SchemaConverters.FromJsonSchema(before, rootName), SchemaConverters.FromJsonSchema(after, rootName));

    /// <summary>Diffs two CLR types by reflection (e.g. the DTO a connector was mapped to, before and after a library upgrade).</summary>
    public static SchemaDiff DiffTypes(Type before, Type after) => Diff(SchemaConverters.FromClrType(before), SchemaConverters.FromClrType(after));

    private static void DiffInputs(string op, IReadOnlyList<FieldSchema> before, IReadOnlyList<FieldSchema> after, List<SchemaChange> changes)
    {
        var b = before.ToDictionary(f => f.Name); var a = after.ToDictionary(f => f.Name);
        foreach (var n in b.Keys.Except(a.Keys).Order())
            changes.Add(new(ChangeKind.OperationInputRemoved, $"op:{op}.{n}", n, null, true, $"Input '{n}' of '{op}' was removed."));
        foreach (var n in a.Keys.Except(b.Keys).Order())
            changes.Add(new(ChangeKind.OperationInputAdded, $"op:{op}.{n}", null, n, a[n].Required, a[n].Required ? $"Required input '{n}' was added to '{op}'." : $"Optional input '{n}' was added to '{op}'."));
        foreach (var n in b.Keys.Intersect(a.Keys).Order())
        {
            if (b[n].Type != a[n].Type || b[n].Repeated != a[n].Repeated)
                changes.Add(new(ChangeKind.OperationInputChanged, $"op:{op}.{n}", Describe(b[n]), Describe(a[n]), true, $"Input '{n}' of '{op}' changed from {Describe(b[n])} to {Describe(a[n])}."));
            else if (b[n].Required != a[n].Required)
                changes.Add(new(ChangeKind.OperationInputChanged, $"op:{op}.{n}", b[n].Required ? "required" : "optional", a[n].Required ? "required" : "optional", a[n].Required, $"Input '{n}' of '{op}' became {(a[n].Required ? "required" : "optional")}."));
        }
    }

    private static void DiffFields(string type, TypeSchema before, TypeSchema after, bool input, bool output, List<SchemaChange> changes)
    {
        var b = before.Fields.ToDictionary(f => f.Name); var a = after.Fields.ToDictionary(f => f.Name);
        foreach (var n in b.Keys.Except(a.Keys).Order())
            changes.Add(new(ChangeKind.FieldRemoved, $"{type}.{n}", Describe(b[n]), null, input || output, $"Field '{type}.{n}' was removed."));
        foreach (var n in a.Keys.Except(b.Keys).Order())
            changes.Add(new(ChangeKind.FieldAdded, $"{type}.{n}", null, Describe(a[n]), input && a[n].Required, a[n].Required ? $"Required field '{type}.{n}' was added." : $"Optional field '{type}.{n}' was added."));
        foreach (var n in b.Keys.Intersect(a.Keys).Order())
        {
            var (x, y) = (b[n], a[n]);
            if (x.Type != y.Type) changes.Add(new(ChangeKind.FieldTypeChanged, $"{type}.{n}", x.Type, y.Type, true, $"Field '{type}.{n}' changed type from {x.Type} to {y.Type}."));
            if (x.Repeated != y.Repeated) changes.Add(new(ChangeKind.FieldRepeatedChanged, $"{type}.{n}", x.Repeated ? "list" : "single", y.Repeated ? "list" : "single", true, $"Field '{type}.{n}' changed between single value and list."));
            if (x.Required != y.Required)
            {
                var breaking = y.Required ? input : output;   // optional→required breaks senders; required→optional breaks readers relying on presence
                changes.Add(new(ChangeKind.FieldRequiredChanged, $"{type}.{n}", x.Required ? "required" : "optional", y.Required ? "required" : "optional", breaking, $"Field '{type}.{n}' became {(y.Required ? "required" : "optional")}."));
            }
        }
    }

    private static void DiffEnum(string type, TypeSchema before, TypeSchema after, bool input, bool output, List<SchemaChange> changes)
    {
        var b = before.EnumValues ?? []; var a = after.EnumValues ?? [];
        foreach (var v in b.Except(a).Order()) changes.Add(new(ChangeKind.EnumValueRemoved, $"{type}.{v}", v, null, input || output, $"Enum value '{type}.{v}' was removed."));
        foreach (var v in a.Except(b).Order()) changes.Add(new(ChangeKind.EnumValueAdded, $"{type}.{v}", null, v, false, $"Enum value '{type}.{v}' was added."));
    }

    private static string Describe(FieldSchema f) => f.Repeated ? $"{f.Type}[]" : f.Type;

    /// <summary>Type names reachable from operation inputs / outputs.</summary>
    private static (HashSet<string> In, HashSet<string> Out) Reachability(ConnectorSchema s)
    {
        HashSet<string> Closure(IEnumerable<string?> roots)
        {
            var seen = new HashSet<string>(); var stack = new Stack<string>(roots.Where(r => r is not null)!);
            while (stack.Count > 0)
            {
                var t = stack.Pop();
                if (!seen.Add(t) || !s.Types.TryGetValue(t, out var ts)) continue;
                foreach (var f in ts.Fields) stack.Push(f.Type);
            }
            return seen;
        }
        return (Closure(s.Operations.SelectMany(o => o.Inputs.Select(i => (string?)i.Type))), Closure(s.Operations.Select(o => o.Output)));
    }
}
