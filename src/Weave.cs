using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Bridge;

namespace Weave;

/// <summary>Bridge-backed schema checks: compare what a connector's remote system exposes now with a saved baseline.</summary>
public interface ISchemaWatcher
{
    /// <summary>Discovers the connector's live schema (OpenAPI / introspection / reflection / uploaded .proto) and diffs it against <paramref name="baseline"/>.</summary>
    Task<SchemaDiff> DiffAgainstLiveAsync(ConnectorDefinition connector, ConnectorSchema baseline, SchemaSource? source = null, CancellationToken cancellationToken = default);
}

internal sealed class SchemaWatcher(IConnectorRuntime runtime) : ISchemaWatcher
{
    public async Task<SchemaDiff> DiffAgainstLiveAsync(ConnectorDefinition connector, ConnectorSchema baseline, SchemaSource? source = null, CancellationToken cancellationToken = default)
        => SchemaDiffer.Diff(baseline, await runtime.DiscoverAsync(connector, source, cancellationToken));
}

public static class ServiceCollectionExtensions
{
    /// <summary>Registers the field mapper (with the built-in transforms), conflict resolver and schema watcher. Requires <c>AddBridge</c> for the watcher.</summary>
    public static IServiceCollection AddWeave(this IServiceCollection services)
    {
        foreach (var t in BuiltInTransforms.All()) services.AddSingleton(t);
        services.TryAddSingleton<IFieldMapper, FieldMapper>();
        services.TryAddSingleton<IConflictResolver, ConflictResolver>();
        services.TryAddSingleton<ISchemaWatcher, SchemaWatcher>();
        return services;
    }

    /// <summary>Adds a custom transform (a later registration overrides a built-in of the same name).</summary>
    public static IServiceCollection AddFieldTransform(this IServiceCollection services, string name, Func<System.Text.Json.Nodes.JsonNode?, System.Text.Json.Nodes.JsonObject?, System.Text.Json.Nodes.JsonNode?> apply)
        => services.AddSingleton<IFieldTransform>(new DelegateTransform(name, apply));
}
