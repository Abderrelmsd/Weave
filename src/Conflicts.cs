using System.Text.Json.Nodes;

namespace Weave;

public enum ResolutionKind { UseSource, UseTarget, Manual, UseValue }

/// <summary>A field whose value differs between the two systems (and, with a baseline, changed on both sides).</summary>
public sealed record ConflictContext(string Path, JsonNode? SourceValue, JsonNode? TargetValue, JsonNode? BaselineValue, DateTimeOffset? SourceModifiedAt, DateTimeOffset? TargetModifiedAt);

public sealed record Resolution(ResolutionKind Kind, JsonNode? Value = null)
{
    public static Resolution Source { get; } = new(ResolutionKind.UseSource);
    public static Resolution Target { get; } = new(ResolutionKind.UseTarget);
    public static Resolution Manual { get; } = new(ResolutionKind.Manual);
    public static Resolution With(JsonNode? value) => new(ResolutionKind.UseValue, value);
}

/// <summary>Decides one field conflict. Implement for domain rules (e.g. "price: finance system wins, phone: newest wins").</summary>
public interface IConflictPolicy
{
    string Name { get; }
    Resolution Resolve(ConflictContext conflict);
}

public sealed class SourceWinsPolicy : IConflictPolicy { public string Name => "source-wins"; public Resolution Resolve(ConflictContext c) => Resolution.Source; }
public sealed class TargetWinsPolicy : IConflictPolicy { public string Name => "target-wins"; public Resolution Resolve(ConflictContext c) => Resolution.Target; }
/// <summary>Keeps the target value and flags the field for a human. Nothing is overwritten until someone decides.</summary>
public sealed class ManualFlagPolicy : IConflictPolicy { public string Name => "manual-flag"; public Resolution Resolve(ConflictContext c) => Resolution.Manual; }

/// <summary>Newest modification wins; when either timestamp is unknown, or they tie, the fallback decides (default: flag for review).</summary>
public sealed class LastWriteWinsPolicy(IConflictPolicy? fallback = null) : IConflictPolicy
{
    public string Name => "last-write-wins";
    public Resolution Resolve(ConflictContext c)
    {
        if (c.SourceModifiedAt is { } s && c.TargetModifiedAt is { } t && s != t) return s > t ? Resolution.Source : Resolution.Target;
        return (fallback ?? new ManualFlagPolicy()).Resolve(c);
    }
}

/// <summary>A default policy plus per-field overrides (exact path or <c>prefix.*</c>).</summary>
public sealed class ConflictPolicySet(IConflictPolicy defaultPolicy, IReadOnlyDictionary<string, IConflictPolicy>? overrides = null) : IConflictPolicy
{
    public string Name => "policy-set";

    public Resolution Resolve(ConflictContext c)
    {
        if (overrides is not null)
        {
            if (overrides.TryGetValue(c.Path, out var exact)) return exact.Resolve(c);
            var best = overrides.Where(kv => kv.Key.EndsWith(".*", StringComparison.Ordinal) && c.Path.StartsWith(kv.Key[..^1], StringComparison.Ordinal)).OrderByDescending(kv => kv.Key.Length).FirstOrDefault();
            if (best.Value is not null) return best.Value.Resolve(c);
        }
        return defaultPolicy.Resolve(c);
    }
}

public sealed record FieldConflict(string Path, JsonNode? SourceValue, JsonNode? TargetValue, ResolutionKind Resolution, string Policy, JsonNode? ResolvedValue)
{
    public bool NeedsReview => Resolution == ResolutionKind.Manual;
}

public sealed record MergeResult(JsonObject Merged, IReadOnlyList<FieldConflict> Conflicts)
{
    public bool NeedsReview => Conflicts.Any(c => c.NeedsReview);
    public IEnumerable<FieldConflict> Flagged => Conflicts.Where(c => c.NeedsReview);
}

public interface IConflictResolver
{
    /// <summary>
    /// Merges a source record into a target record field by field (recursing into objects; arrays and scalars are compared as values).
    /// With a <paramref name="baseline"/> (the last agreed state) a field changed on only one side is taken without a conflict; with none, any difference is a conflict.
    /// </summary>
    MergeResult Merge(JsonObject source, JsonObject target, IConflictPolicy policy, JsonObject? baseline = null, DateTimeOffset? sourceModifiedAt = null, DateTimeOffset? targetModifiedAt = null);
}

internal sealed class ConflictResolver : IConflictResolver
{
    public MergeResult Merge(JsonObject source, JsonObject target, IConflictPolicy policy, JsonObject? baseline = null, DateTimeOffset? sourceModifiedAt = null, DateTimeOffset? targetModifiedAt = null)
    {
        var conflicts = new List<FieldConflict>();
        var merged = MergeObject(source, target, baseline, "", policy, sourceModifiedAt, targetModifiedAt, conflicts);
        return new MergeResult(merged, conflicts);
    }

    private static JsonObject MergeObject(JsonObject source, JsonObject target, JsonObject? baseline, string prefix, IConflictPolicy policy, DateTimeOffset? sm, DateTimeOffset? tm, List<FieldConflict> conflicts)
    {
        var result = new JsonObject();
        var keys = target.Select(k => k.Key).Concat(source.Select(k => k.Key)).Distinct();
        foreach (var key in keys)
        {
            var path = prefix + key;
            var hasS = source.TryGetPropertyValue(key, out var s); var hasT = target.TryGetPropertyValue(key, out var t);
            var b = baseline?[key];

            if (hasS && hasT && s is JsonObject so && t is JsonObject to)
            {
                result[key] = MergeObject(so, to, b as JsonObject, path + ".", policy, sm, tm, conflicts);
                continue;
            }
            if (hasS && hasT && Same(s, t)) { result[key] = t?.DeepClone(); continue; }

            if (baseline is not null)
            {
                var sourceChanged = !hasS ? baseline.ContainsKey(key) : !Same(s, b);
                var targetChanged = !hasT ? baseline.ContainsKey(key) : !Same(t, b);
                if (sourceChanged && !targetChanged) { if (hasS) result[key] = s?.DeepClone(); continue; }
                if (targetChanged && !sourceChanged) { if (hasT) result[key] = t?.DeepClone(); continue; }
            }
            else if (!hasT) { result[key] = s?.DeepClone(); continue; }      // new on the source side, nothing to conflict with
            else if (!hasS) { result[key] = t?.DeepClone(); continue; }

            var res = policy.Resolve(new ConflictContext(path, s, t, b, sm, tm));
            JsonNode? value = res.Kind switch { ResolutionKind.UseSource => s, ResolutionKind.UseValue => res.Value, _ => t };
            if (res.Kind == ResolutionKind.UseSource && !hasS) { conflicts.Add(new(path, s, t, res.Kind, policy.Name, null)); continue; }   // source deleted it and wins
            if (value is not null || res.Kind == ResolutionKind.UseValue) result[key] = value?.DeepClone();
            conflicts.Add(new FieldConflict(path, s?.DeepClone(), t?.DeepClone(), res.Kind, policy.Name, value?.DeepClone()));
        }
        return result;
    }

    private static bool Same(JsonNode? a, JsonNode? b)
    {
        if (a is null || b is null) return a is null && b is null;
        return JsonNode.DeepEquals(a, b) || (a is JsonValue && b is JsonValue && a.ToJsonString() == b.ToJsonString());
    }
}
