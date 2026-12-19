# Weave

Field mapping, schema diffing and conflict resolution, built on Bridge. It answers three questions when you connect systems: how does one system's record become the other's, did the remote API change, and how do you merge two versions of a record.

Weave holds no tenant data and does no persistence, so it has no database dependency.

## Install

```bash
dotnet add package Abderrelmsd.Weave
```

## Quick start

```csharp
services.AddBridge(); services.AddWeave();

// 1. map a record
var result = mapper.Map(new MappingDefinition("crm-to-erp", [
    new("customer.name") { Source = "contact.full_name", Transforms = [new("trim")] },
    new("age") { Source = "age", Transforms = [new("integer")] },
    new("source") { Constant = "crm" },
]), sourceJson);                                     // result.Target, result.Issues

// 2. check or propose mappings against discovered schemas
var issues = MappingTools.Validate(mapping, crmSchema, "Contact", erpSchema, "Customer");
var draft  = MappingTools.Suggest("draft", crmSchema, "Contact", erpSchema, "Customer");

// 3. did the remote API change?
SchemaDiff diff = await watcher.DiffAgainstLiveAsync(connector, savedBaseline);      // diff.HasBreakingChanges
SchemaDiff j = SchemaDiffer.DiffJsonSchema(oldJson, newJson);  SchemaDiffer.DiffTypes(typeof(A), typeof(B));

// 4. merge two versions of a record
var merged = resolver.Merge(source, target, new ConflictPolicySet(new TargetWinsPolicy(),
    new Dictionary<string, IConflictPolicy> { ["price"] = new SourceWinsPolicy(), ["notes"] = new ManualFlagPolicy() }), baseline);
```

## Mapping

A `MappingDefinition` is a serializable list of `FieldMapping`s. Each one has a target path and takes its value from a source path, several sources, or a constant, with an optional default, a `Required` flag and a pipeline of transforms. Because mappings are data, you can store one per tenant or customer without shipping code.

- **Paths** are dotted, with a `*` projection: `a.b`, `items.0.sku`, `items.*.sku`. Target paths create nested objects.
- **Transforms** are small pure functions registered by name. Built in: `trim`, `lower`, `upper`, `string`, `number`, `integer`, `round`, `boolean`, `date`, `split`, `join`, `first`, `length`, `substring`, `replace` and `map`. Add your own with `AddFieldTransform`; a later registration overrides a built-in.
- **Mapping never throws on bad data.** `Map` returns the target plus `MappingIssue`s (a missing required value, an unknown transform, a failed conversion). A failing field is skipped and the others still map, and the caller (Ferry, for example) decides whether to reject the record. Blank strings count as missing.

## Bank identifiers

`Iban` checks international bank account numbers (ISO 13616): structure, mod-97 check digits and the length each country's IBANs have
(the SWIFT registry, in `Iban.Lengths`; a country not in it is checked by the general rule). `Normalize` stores them in capitals without
spaces, `Format` groups them by four. `Bic` checks business identifier codes (ISO 9362). In mappings, the `iban` and `bic` transforms
normalize the value and flag a bad one.

## Bank statements

`BankStatements.ReadCamt053(stream)` reads a CAMT.053 statement file (ISO 20022 BankToCustomerStatement), which most European banks export. It returns `BankStatementFile` with one `BankStatement` per account:
- the IBAN, currency and period;
- the opening and closing booked balances;
- the lines, signed from the account's side (money in positive), each with its dates, the other party (name and IBAN), the structured payment reference, the free text and the bank's id.

How it reads:
- Every CAMT.053 version reads alike: elements are matched by local name.
- Only booked entries count.
- An entry that batches several payments becomes one line per payment.
- DTDs are refused and the file is capped at 20 MB, so a file can't reach out or expand without bound.

A file that isn't a statement throws `BankStatementFormatException` with the reason.

## Schema diffing

Diffing works on Bridge's `ConnectorSchema`, so schemas discovered from OpenAPI, GraphQL introspection or gRPC diff directly. JSON Schema documents and CLR types are converted into the same model, so one differ serves all three.

**"Breaking" depends on direction.** Types reachable from operation outputs are what consumers read; types reachable from inputs are what callers send. Removing a field, operation or enum value and changing a type are breaking. A new field is breaking only if it is required and on an input. Optional to required breaks senders; required to optional breaks readers who relied on presence.

## Validating and suggesting mappings

`MappingTools.Validate` is static and advisory: it checks paths against the source and target schemas, reports unfilled required target fields as errors and unconvertible types as warnings (silenced when a transform is present). `Suggest` proposes mappings by normalized name (`order_id` matches `orderId`), recurses into nested types and adds a conversion transform where types differ. It is a starting point for a person to review.

## Conflict resolution

Conflict handling is a **policy**, not a fixed behaviour. `IConflictPolicy.Resolve` decides one field: use the source, use the target, flag it for manual review, or a computed value. Built in: source wins, target wins, manual flag (keeps the target value and reports the field), and last-write-wins (falls back to manual when timestamps are unknown or tied). `ConflictPolicySet` gives per-field overrides by exact path or `prefix.*`.

With a **baseline** (the last agreed record) the merge is three-way: a field changed on only one side merges cleanly, and both sides changing it differently is a conflict. Without a baseline any difference is a conflict. Objects merge recursively (with dotted conflict paths); arrays and scalars are compared as whole values.

Flagged conflicts come back in `MergeResult`. Storing a review queue belongs to the caller.

## Depends on

Bridge.
