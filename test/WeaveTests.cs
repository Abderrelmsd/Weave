using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Bridge;

namespace Weave.Tests;

public class MapperTests
{
    private static IFieldMapper Mapper(Action<IServiceCollection>? more = null)
    {
        var s = new ServiceCollection(); s.AddWeave(); more?.Invoke(s);
        return s.BuildServiceProvider().GetRequiredService<IFieldMapper>();
    }

    private static JsonNode Json(string j) => JsonNode.Parse(j)!;

    [Fact]
    public void Fields_map_from_nested_sources_into_nested_targets_with_constants_and_defaults()
    {
        var m = new MappingDefinition("crm-to-erp",
        [
            new("customer.name") { Source = "contact.full_name" },
            new("customer.city") { Source = "contact.address.city", Default = "Unknown" },
            new("customer.country") { Source = "contact.address.country", Default = "FR" },
            new("source") { Constant = "crm" },
            new("firstSku") { Source = "items.0.sku" },
            new("skus") { Source = "items.*.sku" },
        ]);
        var r = Mapper().Map(m, Json("""{"contact":{"full_name":"Ada L","address":{"country":"GB"}},"items":[{"sku":"A1"},{"sku":"B2"},{"nosku":true}]}"""));
        Assert.True(r.Success);
        Assert.Equal("""{"customer":{"name":"Ada L","city":"Unknown","country":"GB"},"source":"crm","firstSku":"A1","skus":["A1","B2"]}""", r.Target.ToJsonString());
    }

    [Fact]
    public void Transform_pipelines_convert_values()
    {
        var m = new MappingDefinition("t",
        [
            new("email") { Source = "e", Transforms = [new("trim"), new("lower")] },
            new("qty") { Source = "q", Transforms = [new("integer")] },
            new("price") { Source = "p", Transforms = [new("number"), new("round", new JsonObject { ["decimals"] = 2 })] },
            new("active") { Source = "a", Transforms = [new("boolean")] },
            new("when") { Source = "d", Transforms = [new("date", new JsonObject { ["from"] = "dd/MM/yyyy", ["to"] = "yyyy-MM-dd" })] },
            new("tags") { Source = "t", Transforms = [new("split", new JsonObject { ["separator"] = ";" })] },
            new("full") { Sources = ["first", "last"], Transforms = [new("join", new JsonObject { ["separator"] = " " })] },
            new("tier") { Source = "plan", Transforms = [new("map", new JsonObject { ["values"] = new JsonObject { ["pro"] = 2, ["free"] = 1 }, ["fallback"] = 0 })] },
            new("code") { Source = "c", Transforms = [new("replace", new JsonObject { ["pattern"] = "[^0-9]", ["replacement"] = "" }), new("substring", new JsonObject { ["start"] = 0, ["length"] = 4 })] },
        ]);
        var r = Mapper().Map(m, Json("""{"e":"  Ada@X.IO ","q":"41.9","p":"19.995","a":"yes","d":"15/03/2026","t":"a; b ;c","first":"Ada","last":"Lovelace","plan":"gold","c":"AB-12-34-56"}"""));
        Assert.True(r.Success, string.Join(";", r.Issues.Select(i => i.Message)));
        Assert.Equal("ada@x.io", (string)r.Target["email"]!);
        Assert.Equal(41, (long)r.Target["qty"]!);
        Assert.Equal(20.00, (double)r.Target["price"]!);
        Assert.True((bool)r.Target["active"]!);
        Assert.Equal("2026-03-15", (string)r.Target["when"]!);
        Assert.Equal("""["a","b","c"]""", r.Target["tags"]!.ToJsonString());
        Assert.Equal("Ada Lovelace", (string)r.Target["full"]!);
        Assert.Equal(0, (int)r.Target["tier"]!);
        Assert.Equal("1234", (string)r.Target["code"]!);
    }

    [Fact]
    public void Bad_data_is_reported_as_issues_without_throwing_and_other_fields_still_map()
    {
        var m = new MappingDefinition("t",
        [
            new("n") { Source = "n", Transforms = [new("number")] },
            new("ok") { Source = "ok" },
            new("must") { Source = "missing", Required = true },
            new("x") { Source = "ok", Transforms = [new("no-such-transform")] },
            new("mapped") { Source = "plan", Transforms = [new("map", new JsonObject { ["values"] = new JsonObject { ["a"] = 1 } })] },
        ]);
        var r = Mapper().Map(m, Json("""{"n":"abc","ok":"fine","plan":"zzz"}"""));
        Assert.False(r.Success);
        Assert.Equal("fine", (string)r.Target["ok"]!);
        Assert.False(r.Target.ContainsKey("n"));
        Assert.Equal(["n", "must", "x", "mapped"], r.Issues.Select(i => i.Target));
        Assert.Contains("not a number", r.Issues[0].Message);
        Assert.Contains("no-such-transform", r.Issues[2].Message);
    }

    [Fact]
    public void Custom_transforms_are_pluggable_and_can_override_built_ins()
    {
        var mapper = Mapper(s => { s.AddFieldTransform("vat", (v, a) => (double)v! * 1.2); s.AddFieldTransform("upper", (v, _) => "custom"); });
        var r = mapper.Map(new MappingDefinition("t", [new("gross") { Source = "net", Transforms = [new("vat")] }, new("name") { Source = "n", Transforms = [new("upper")] }]), Json("""{"net":100.0,"n":"x"}"""));
        Assert.Equal(120.0, (double)r.Target["gross"]!, 6);
        Assert.Equal("custom", (string)r.Target["name"]!);
    }

    [Fact]
    public void Blank_strings_count_as_missing_so_defaults_and_required_apply()
    {
        var m = new MappingDefinition("t", [new("a") { Source = "a", Default = "dflt" }, new("b") { Source = "b" }, new("c") { Source = "c", Required = true }]);
        var r = Mapper().Map(m, Json("""{"a":"  ","b":"","c":""}"""));
        Assert.Equal("dflt", (string)r.Target["a"]!);
        Assert.False(r.Target.ContainsKey("b"));
        Assert.False(r.Success);
        Assert.Equal("c", Assert.Single(r.Issues).Target);
    }

    [Fact]
    public void Mappings_serialize_and_null_sources_use_defaults()
    {
        var r = Mapper().Map(new MappingDefinition("t", [new("a") { Source = "x", Default = 5 }]), Json("""{"x":null}"""));
        Assert.Equal(5, (int)r.Target["a"]!);
    }
}

public class DiffTests
{
    private static TypeSchema T(string n, params FieldSchema[] f) => new(n, f);
    private static ConnectorSchema S(IEnumerable<OperationSchema> ops, params TypeSchema[] types) => new(ConnectorProtocol.Rest, [.. ops], types.ToDictionary(t => t.Name));
    private static OperationSchema Op(string name, string? output, params FieldSchema[] inputs) => new(name, null, inputs, output, new ConnectorOperation(name));

    [Fact]
    public void Operation_and_field_changes_are_classified_as_breaking_or_not_by_direction()
    {
        var before = S([Op("GetOrder", "Order", new FieldSchema("id", "string", true)), Op("CreateOrder", "Order", new FieldSchema("body", "NewOrder", true)), Op("Legacy", "Order")],
            T("Order", new("id", "string", true), new("total", "number", true), new("note", "string"), new("status", "Status")),
            T("NewOrder", new("total", "number", true), new("memo", "string")),
            new TypeSchema("Status", [], ["OPEN", "PAID"]));
        var after = S([Op("GetOrder", "Order", new FieldSchema("id", "string", true), new FieldSchema("expand", "boolean")), Op("CreateOrder", "Order", new FieldSchema("body", "NewOrder", true)), Op("Archive", "Order")],
            T("Order", new("id", "string", true), new("total", "string", true), new("currency", "string"), new("status", "Status")),
            T("NewOrder", new("total", "number", true), new("memo", "string"), new("channel", "string", true), new("tag", "string")),
            new TypeSchema("Status", [], ["OPEN", "VOID"]));

        var d = SchemaDiffer.Diff(before, after);
        SchemaChange Get(ChangeKind k, string path) => Assert.Single(d.Changes, c => c.Kind == k && c.Path == path);

        Assert.True(Get(ChangeKind.OperationRemoved, "op:Legacy").Breaking);
        Assert.False(Get(ChangeKind.OperationAdded, "op:Archive").Breaking);
        Assert.False(Get(ChangeKind.OperationInputAdded, "op:GetOrder.expand").Breaking);              // optional input
        Assert.True(Get(ChangeKind.FieldTypeChanged, "Order.total").Breaking);
        Assert.True(Get(ChangeKind.FieldRemoved, "Order.note").Breaking);                                // readers of it break
        Assert.False(Get(ChangeKind.FieldAdded, "Order.currency").Breaking);                             // new optional output field
        Assert.True(Get(ChangeKind.FieldAdded, "NewOrder.channel").Breaking);                            // new REQUIRED input field
        Assert.False(Get(ChangeKind.FieldAdded, "NewOrder.tag").Breaking);
        Assert.True(Get(ChangeKind.EnumValueRemoved, "Status.PAID").Breaking);
        Assert.False(Get(ChangeKind.EnumValueAdded, "Status.VOID").Breaking);
        Assert.True(d.HasBreakingChanges);
    }

    [Fact]
    public void Identical_schemas_produce_no_changes_and_required_flips_break_the_right_side()
    {
        var a = S([Op("Get", "Out", new FieldSchema("x", "string"))], T("Out", new("p", "string", true), new("q", "string")), T("In"));
        Assert.True(SchemaDiffer.Diff(a, a).IsEmpty);

        var b = S([Op("Get", "Out", new FieldSchema("x", "string", true))], T("Out", new("p", "string"), new("q", "string", true)), T("In"));
        var d = SchemaDiffer.Diff(a, b);
        Assert.True(Assert.Single(d.Changes, c => c.Path == "Out.p").Breaking);        // output field lost its presence guarantee
        Assert.False(Assert.Single(d.Changes, c => c.Path == "Out.q").Breaking);       // output field gained one
        Assert.True(Assert.Single(d.Changes, c => c.Path == "op:Get.x").Breaking);     // input became required
    }

    [Fact]
    public void Json_schemas_are_diffed_including_refs_arrays_and_enums()
    {
        var v1 = JsonNode.Parse("""
        {"type":"object","required":["id"],"properties":{"id":{"type":"string"},"qty":{"type":"integer"},"lines":{"type":"array","items":{"$ref":"#/$defs/Line"}},"kind":{"enum":["a","b"]}},
         "$defs":{"Line":{"type":"object","required":["sku"],"properties":{"sku":{"type":"string"},"price":{"type":"number"}}}}}
        """)!;
        var v2 = JsonNode.Parse("""
        {"type":"object","required":["id","owner"],"properties":{"id":{"type":"string"},"qty":{"type":"string"},"owner":{"type":"string"},"lines":{"type":"array","items":{"$ref":"#/$defs/Line"}},"kind":{"enum":["a"]}},
         "$defs":{"Line":{"type":"object","required":["sku"],"properties":{"sku":{"type":"string"}}}}}
        """)!;
        var d = SchemaDiffer.DiffJsonSchema(v1, v2, "Order");
        Assert.Contains(d.Changes, c => c.Kind == ChangeKind.FieldTypeChanged && c.Path == "Order.qty" && c.Before == "integer" && c.After == "string");
        Assert.Contains(d.Changes, c => c.Kind == ChangeKind.FieldAdded && c.Path == "Order.owner" && c.Breaking);
        Assert.Contains(d.Changes, c => c.Kind == ChangeKind.FieldRemoved && c.Path == "Line.price");
        Assert.Contains(d.Changes, c => c.Kind == ChangeKind.EnumValueRemoved && c.Path == "Order.kind.b");
        Assert.True(SchemaDiffer.DiffJsonSchema(v1, v1, "Order").IsEmpty);
    }

    public enum Color { Red, Green }
    public sealed class LineV1 { public string Sku { get; set; } = ""; public decimal Price { get; set; } }
    public sealed class OrderV1 { public required string Id { get; set; } public int Qty { get; set; } public List<LineV1> Lines { get; set; } = []; public Color Color { get; set; } }
    public sealed class LineV2 { public string Sku { get; set; } = ""; }
    public sealed class OrderV2 { public required string Id { get; set; } public string Qty { get; set; } = ""; public List<LineV1> Lines { get; set; } = []; public Color Color { get; set; } public string? Note { get; set; } }

    [Fact]
    public void Clr_types_are_reflected_and_diffed()
    {
        var schema = SchemaConverters.FromClrType(typeof(OrderV1));
        var order = schema.Types["OrderV1"];
        Assert.Contains(order.Fields, f => f.Name == "id" && f.Required && f.Type == "string");
        Assert.Contains(order.Fields, f => f.Name == "qty" && f.Type == "integer");
        Assert.Contains(order.Fields, f => f.Name == "lines" && f.Repeated && f.Type == "LineV1");
        Assert.Equal(["Red", "Green"], schema.Types["Color"].EnumValues);

        var d = SchemaDiffer.Diff(SchemaConverters.FromClrType(typeof(OrderV1)), SchemaConverters.FromClrType(typeof(OrderV1)));
        Assert.True(d.IsEmpty);
        var cross = SchemaDiffer.DiffTypes(typeof(OrderV1), typeof(OrderV2));            // different type names: whole-type replace, reported as removed/added
        Assert.Contains(cross.Changes, c => c.Kind == ChangeKind.TypeRemoved && c.Path == "OrderV1");
    }

    private sealed class FakeProtocol(ConnectorSchema live) : IConnectorProtocol
    {
        public ConnectorProtocol Protocol => ConnectorProtocol.Rest;
        public Task<ConnectorResult> ExecuteAsync(ConnectorDefinition c, ConnectorOperation o, JsonObject a, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ConnectorSchema> DiscoverAsync(ConnectorDefinition c, SchemaSource? s = null, CancellationToken ct = default) => Task.FromResult(live);
    }

    [Fact]
    public async Task The_schema_watcher_diffs_a_connectors_live_schema_against_a_baseline()
    {
        var baseline = S([Op("Get", "Out")], T("Out", new FieldSchema("a", "string")));
        var live = S([Op("Get", "Out")], T("Out", new FieldSchema("a", "integer")));
        var s = new ServiceCollection(); s.AddWeave();
        s.AddSingleton<IConnectorProtocol>(new FakeProtocol(live));
        s.AddSingleton<IConnectorRuntime>(sp => (IConnectorRuntime)Activator.CreateInstance(typeof(ConnectorDefinition).Assembly.GetType("Bridge.ConnectorRuntime")!, sp.GetServices<IConnectorProtocol>())!);
        var watcher = s.BuildServiceProvider().GetRequiredService<ISchemaWatcher>();
        var c = new ConnectorDefinition("c1", "t1", "erp", ConnectorProtocol.Rest, "https://x.test", []);
        var d = await watcher.DiffAgainstLiveAsync(c, baseline);
        Assert.Equal(ChangeKind.FieldTypeChanged, Assert.Single(d.Changes).Kind);
    }
}

public class MappingValidationTests
{
    private static ConnectorSchema Schema(params TypeSchema[] t) => new(ConnectorProtocol.Rest, [], t.ToDictionary(x => x.Name));

    private static readonly ConnectorSchema Crm = Schema(
        new TypeSchema("Contact", [new("full_name", "string"), new("age", "string"), new("address", "Address"), new("emails", "string", Repeated: true), new("score", "integer")]),
        new TypeSchema("Address", [new("city", "string"), new("zip", "string")]));
    private static readonly ConnectorSchema Erp = Schema(
        new TypeSchema("Customer", [new("fullName", "string", true), new("age", "integer"), new("city", "string"), new("email", "string"), new("score", "number"), new("vatId", "string", true)]));

    [Fact]
    public void Validation_flags_unknown_paths_missing_required_fields_and_type_mismatches()
    {
        var m = new MappingDefinition("m",
        [
            new("fullName") { Source = "full_name" },
            new("age") { Source = "age" },                                 // string -> integer without a transform
            new("city") { Source = "address.city" },
            new("email") { Source = "emails" },                            // list -> single
            new("score") { Source = "score" },                             // integer -> number is fine
            new("nickname") { Source = "full_name" },                      // no such target
            new("zip") { Source = "address.zipcode" },                     // no such source (and no such target)
        ]);
        var issues = MappingTools.Validate(m, Crm, "Contact", Erp, "Customer");

        Assert.Contains(issues, i => i.Target == "nickname" && i.Message.Contains("Target path"));
        Assert.Contains(issues, i => i.Target == "age" && i.Severity == IssueSeverity.Warning && i.Message.Contains("add a transform"));
        Assert.Contains(issues, i => i.Target == "email" && i.Message.Contains("list"));
        Assert.Contains(issues, i => i.Target == "vatId" && i.Severity == IssueSeverity.Error && i.Message.Contains("Required target field"));
        Assert.DoesNotContain(issues, i => i.Target is "fullName" or "city" or "score");
        Assert.DoesNotContain(issues, i => i.Target == "fullName");
    }

    [Fact]
    public void Unknown_source_paths_are_reported_and_transforms_silence_type_warnings()
    {
        var m = new MappingDefinition("m", [new("fullName") { Source = "nope" }, new("age") { Source = "age", Transforms = [new("integer")] }, new("vatId") { Constant = "FR1" }]);
        var issues = MappingTools.Validate(m, Crm, "Contact", Erp, "Customer");
        Assert.Contains(issues, i => i.Target == "fullName" && i.Message.Contains("Source path 'nope'"));
        Assert.DoesNotContain(issues, i => i.Target == "age");
        Assert.DoesNotContain(issues, i => i.Target == "vatId");
    }

    [Fact]
    public void Suggestions_match_names_ignoring_case_and_separators_and_add_conversions()
    {
        var s = MappingTools.Suggest("auto", Crm, "Contact", Erp, "Customer");
        var byTarget = s.Fields.ToDictionary(f => f.Target);
        Assert.Equal("full_name", byTarget["fullName"].Source);
        Assert.True(byTarget["fullName"].Required);
        Assert.Equal("integer", byTarget["age"].Transforms![0].Name);                  // string -> integer needs a conversion
        Assert.Null(byTarget["score"].Transforms);                                       // integer -> number doesn't
        Assert.False(byTarget.ContainsKey("vatId"));                                     // nothing to match
    }
}

public class ConflictTests
{
    private static IConflictResolver Resolver() => new ServiceCollection().AddWeave().BuildServiceProvider().GetRequiredService<IConflictResolver>();
    private static JsonObject J(string j) => (JsonObject)JsonNode.Parse(j)!;

    [Fact]
    public void Source_wins_and_target_wins_pick_a_side_for_every_conflict()
    {
        var source = J("""{"name":"Ada","phone":"111","only_source":1}""");
        var target = J("""{"name":"Ada","phone":"222","only_target":2}""");

        var s = Resolver().Merge(source, target, new SourceWinsPolicy());
        Assert.Equal("""{"name":"Ada","phone":"111","only_target":2,"only_source":1}""", s.Merged.ToJsonString());
        Assert.Equal(["phone"], s.Conflicts.Select(c => c.Path));
        Assert.False(s.NeedsReview);

        var t = Resolver().Merge(source, target, new TargetWinsPolicy());
        Assert.Equal("222", (string)t.Merged["phone"]!);
    }

    [Fact]
    public void Manual_flag_keeps_the_target_value_and_reports_the_field_for_review()
    {
        var r = Resolver().Merge(J("""{"price":10,"stock":5}"""), J("""{"price":12,"stock":5}"""), new ManualFlagPolicy());
        Assert.Equal(12, (int)r.Merged["price"]!);
        var flagged = Assert.Single(r.Flagged);
        Assert.Equal(("price", 10, 12), (flagged.Path, (int)flagged.SourceValue!, (int)flagged.TargetValue!));
        Assert.True(r.NeedsReview);
    }

    [Fact]
    public void A_baseline_turns_one_sided_changes_into_clean_merges_and_two_sided_ones_into_conflicts()
    {
        var baseline = J("""{"a":1,"b":1,"c":1,"d":1}""");
        var source = J("""{"a":2,"b":1,"c":5,"d":1}""");      // source changed a and c
        var target = J("""{"a":1,"b":9,"c":6,"d":1}""");      // target changed b and c
        var r = Resolver().Merge(source, target, new ManualFlagPolicy(), baseline);
        Assert.Equal("""{"a":2,"b":9,"c":6,"d":1}""", r.Merged.ToJsonString());
        Assert.Equal(["c"], r.Conflicts.Select(c => c.Path));
    }

    [Fact]
    public void Nested_objects_merge_field_by_field_with_dotted_paths()
    {
        var r = Resolver().Merge(J("""{"address":{"city":"Paris","zip":"75001"}}"""), J("""{"address":{"city":"Lyon","zip":"75001"}}"""), new SourceWinsPolicy());
        Assert.Equal("Paris", (string)r.Merged["address"]!["city"]!);
        Assert.Equal("address.city", Assert.Single(r.Conflicts).Path);
    }

    [Fact]
    public void Last_write_wins_uses_timestamps_and_falls_back_to_manual_review()
    {
        var t0 = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);
        var newerSource = Resolver().Merge(J("""{"x":"s"}"""), J("""{"x":"t"}"""), new LastWriteWinsPolicy(), sourceModifiedAt: t0.AddDays(1), targetModifiedAt: t0);
        Assert.Equal("s", (string)newerSource.Merged["x"]!);
        var newerTarget = Resolver().Merge(J("""{"x":"s"}"""), J("""{"x":"t"}"""), new LastWriteWinsPolicy(), sourceModifiedAt: t0, targetModifiedAt: t0.AddDays(1));
        Assert.Equal("t", (string)newerTarget.Merged["x"]!);
        var unknown = Resolver().Merge(J("""{"x":"s"}"""), J("""{"x":"t"}"""), new LastWriteWinsPolicy());
        Assert.True(unknown.NeedsReview);
    }

    [Fact]
    public void Policies_can_differ_per_field_and_custom_policies_can_supply_a_merged_value()
    {
        var policy = new ConflictPolicySet(new TargetWinsPolicy(), new Dictionary<string, IConflictPolicy>
        {
            ["price"] = new SourceWinsPolicy(),
            ["meta.*"] = new ManualFlagPolicy(),
            ["tags"] = new SumPolicy(),
        });
        var r = Resolver().Merge(J("""{"price":1,"name":"s","meta":{"k":"s"},"tags":3}"""), J("""{"price":2,"name":"t","meta":{"k":"t"},"tags":4}"""), policy);
        Assert.Equal(1, (int)r.Merged["price"]!);                    // source wins for price
        Assert.Equal("t", (string)r.Merged["name"]!);                // default: target wins
        Assert.Equal("t", (string)r.Merged["meta"]!["k"]!);
        Assert.Equal(["meta.k"], r.Flagged.Select(f => f.Path));     // wildcard override flags it
        Assert.Equal(7, (int)r.Merged["tags"]!);
    }

    private sealed class SumPolicy : IConflictPolicy
    {
        public string Name => "sum";
        public Resolution Resolve(ConflictContext c) => Resolution.With((int)c.SourceValue! + (int)c.TargetValue!);
    }
}
