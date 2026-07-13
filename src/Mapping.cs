using System.Text.Json.Nodes;

namespace Weave;

/// <summary>One transform in a field's pipeline (<c>trim</c>, <c>lower</c>, <c>number</c>, <c>date</c>, <c>map</c>, <c>join</c>…), with optional arguments.</summary>
public sealed record TransformStep(string Name, JsonObject? Args = null);

/// <summary>
/// Maps one target field. The value comes from <see cref="Source"/> (a dotted path: <c>customer.address.city</c>, <c>items.0.sku</c>, <c>items.*.sku</c> for a projection),
/// or from several <see cref="Sources"/> collected into an array (feed to <c>join</c>), or from <see cref="Constant"/>.
/// </summary>
public sealed record FieldMapping(string Target)
{
    public string? Source { get; init; }
    public IReadOnlyList<string>? Sources { get; init; }
    public System.Text.Json.Nodes.JsonNode? Constant { get; init; }
    public IReadOnlyList<TransformStep>? Transforms { get; init; }
    /// <summary>Used when the source is missing or null (before transforms).</summary>
    public System.Text.Json.Nodes.JsonNode? Default { get; init; }
    /// <summary>A missing value is an error instead of leaving the target field unset.</summary>
    public bool Required { get; init; }
}

public sealed record MappingDefinition(string Name, IReadOnlyList<FieldMapping> Fields)
{
    public int Version { get; init; } = 1;
}

public enum IssueSeverity { Warning, Error }

public sealed record MappingIssue(string Target, string Message, IssueSeverity Severity = IssueSeverity.Error);

public sealed record MappingResult(JsonObject Target, IReadOnlyList<MappingIssue> Issues)
{
    public bool Success => Issues.All(i => i.Severity != IssueSeverity.Error);
}

public interface IFieldMapper
{
    /// <summary>Applies the mapping to one source record. Never throws for bad data: problems come back as issues on the result.</summary>
    MappingResult Map(MappingDefinition mapping, System.Text.Json.Nodes.JsonNode? source);
}

/// <summary>A named, pure value conversion usable in a <see cref="TransformStep"/>. Register with <c>AddFieldTransform</c>. Throw to signal an unconvertible value.</summary>
public interface IFieldTransform
{
    string Name { get; }
    System.Text.Json.Nodes.JsonNode? Apply(System.Text.Json.Nodes.JsonNode? value, JsonObject? args);
}

public class WeaveException(string message) : Exception(message);
