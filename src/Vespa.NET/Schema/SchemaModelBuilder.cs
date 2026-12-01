using System.Reflection;
using Vespa.Models;
using Vespa.Models.Attributes;
using Vespa.Models.Schema;

namespace Vespa.Schema;

/// <summary>
/// Builds a <see cref="SchemaModel"/> from an attributed CLR type in a single
/// reflection pass, performing all schema validation up front.
/// </summary>
internal sealed class SchemaModelBuilder(Func<Type, PropertyInfo[]> getProperties)
{
    private readonly List<SchemaStructModel> _structs = [];
    private readonly Dictionary<Type, SchemaStructModel> _structIndex = [];
    private readonly Dictionary<string, (Type Type, string Field, SchemaStructModel Model)> _structsByName =
        new(StringComparer.Ordinal);
    private readonly HashSet<Type> _structsInProgress = [];

    private sealed record ResolvedFieldType(
        string VespaType,
        FieldShape Shape,
        Type? StructType = null,
        string? MapValueType = null,
        Type? MapValueStructType = null);

    private readonly record struct FieldIndexing(
        string? Indexing,
        IReadOnlyList<(string Path, string Indexing)>? StructFields = null,
        int? PredicateArity = null,
        long? PredicateLowerBound = null,
        long? PredicateUpperBound = null);

    public static SchemaModel Build(
        Type type, Func<Type, PropertyInfo[]> getProperties, ApplicationPackageOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(type);

        var docAttr = type.GetCustomAttribute<VespaDocumentAttribute>()
            ?? throw new InvalidOperationException(
                $"Type '{type.Name}' must be decorated with [VespaDocument].");

        return new SchemaModelBuilder(getProperties).BuildCore(type, docAttr, options);
    }

    private SchemaModel BuildCore(
        Type type, VespaDocumentAttribute docAttr, ApplicationPackageOptions? options)
    {
        var fields = new List<SchemaFieldModel>();
        var tensorInputs = new List<(string QueryName, string TensorType)>();

        foreach (var prop in getProperties(type))
        {
            // [VespaExtraFields] is a catch-all bag for unmapped fields — skip in schema generation
            if (prop.GetCustomAttribute<VespaExtraFieldsAttribute>() is not null)
                continue;

            var tensorAttr = prop.GetCustomAttribute<VespaTensorAttribute>();
            var fieldAttr = prop.GetCustomAttribute<VespaFieldAttribute>();

            if (tensorAttr is not null)
                fields.Add(BuildTensorField(prop, tensorAttr, fieldAttr, tensorInputs));
            else if (fieldAttr is not null)
                fields.Add(BuildRegularField(prop, fieldAttr));
        }

        return new SchemaModel
        {
            DocType = docAttr.DocumentType,
            Inherits = docAttr.Inherits,
            Structs = _structs,
            Fields = fields,
            TensorInputs = tensorInputs,
            ImportFields = [.. type.GetCustomAttributes<VespaImportFieldAttribute>()],
            Constants = [.. type.GetCustomAttributes<VespaConstantAttribute>()],
            OnnxModels = [.. type.GetCustomAttributes<VespaOnnxModelAttribute>()],
            FieldSets = [.. type.GetCustomAttributes<VespaFieldSetAttribute>()],
            DocumentSummaries = BuildDocumentSummaries(type, options?.DocumentSummaries?.GetValueOrDefault(type)),
            RankProfiles = BuildRankProfiles(type, tensorInputs, options?.RankProfiles?.GetValueOrDefault(type))
        };
    }

    private static List<DocumentSummaryDefinition> BuildDocumentSummaries(
        Type type, IReadOnlyList<DocumentSummaryDefinition>? configured)
    {
        var summaries = type.GetCustomAttributes<VespaDocumentSummaryAttribute>()
            .Select(summary => new DocumentSummaryDefinition(summary.Name, summary.Inherits, summary.Fields)).ToList();
        if (configured is null)
            return summaries;

        foreach (var summary in configured)
        {
            if (summaries.Exists(existing => existing.Name == summary.Name))
                throw new InvalidOperationException(
                    $"Document summary '{summary.Name}' already has an attribute declaration on type '{type.Name}'.");
            summaries.Add(summary);
        }

        return summaries;
    }

    // ── Fields ────────────────────────────────────────────────────────────────

    private static string ResolveFieldName(PropertyInfo prop, VespaFieldAttribute? fieldAttr)
    {
        var name = fieldAttr?.Name ?? VespaNaming.ToSnakeCase(prop.Name);
        if (name.Equals("id", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Field '{prop.Name}' on type '{prop.DeclaringType?.Name}' resolves to Vespa field name 'id', " +
                "which conflicts with the document identifier. Use [VespaId] for the document ID, " +
                "or choose a different field name.");

        return name;
    }

    private SchemaFieldModel BuildRegularField(PropertyInfo prop, VespaFieldAttribute fieldAttr)
    {
        var name = ResolveFieldName(prop, fieldAttr);
        var context = $"property '{prop.Name}' on type '{prop.DeclaringType?.Name}'";
        var resolved = ResolveDeclaredType(prop, fieldAttr, context);
        var mode = fieldAttr.IndexingMode;
        if (fieldAttr.EnableBm25 && ((mode & IndexingMode.Index) == 0 ||
            resolved.VespaType is not ("string" or "array<string>" or "weightedset<string>")))
            throw new InvalidOperationException($"EnableBm25 requires an indexed string field ({context}).");

        var indexing = resolved.Shape switch
        {
            not FieldShape.Simple => BuildComplexFieldIndexing(resolved, fieldAttr, context),
            _ when resolved.VespaType == "predicate" => BuildPredicateFieldIndexing(fieldAttr, name, context),
            _ => new FieldIndexing(mode == IndexingMode.None ? null : BuildIndexingString(mode))
        };

        if (fieldAttr.PredicateArity != 0 && resolved.VespaType != "predicate")
            throw new InvalidOperationException(
                $"PredicateArity is set on non-predicate field '{name}' ({context}); " +
                "it only applies to FieldType = VespaFieldType.Predicate.");

        (string? Rank, string? RankTypeName) ranking = fieldAttr.RankType switch
        {
            RankType.Filter => ("filter", null),
            RankType.Default => ("normal", null),
            RankType.Identity => (null, "identity"),
            RankType.About => (null, "about"),
            RankType.Tags => (null, "tags"),
            RankType.Empty => (null, "empty"),
            _ => (null, null)
        };

        return new SchemaFieldModel
        {
            Name = name,
            VespaType = resolved.VespaType,
            Indexing = indexing.Indexing,
            Match = ToVespaMatchName(fieldAttr.MatchMode),
            Stemming = ToVespaStemmingName(fieldAttr.Stemming),
            Bolding = fieldAttr.Bolding,
            FastSearch = fieldAttr.FastSearch,
            EnableBm25 = fieldAttr.EnableBm25,
            Normalizing = fieldAttr.Normalizing,
            Rank = ranking.Rank,
            RankTypeName = ranking.RankTypeName,
            StructFields = indexing.StructFields ?? [],
            PredicateArity = indexing.PredicateArity,
            PredicateLowerBound = indexing.PredicateLowerBound,
            PredicateUpperBound = indexing.PredicateUpperBound
        };
    }

    private FieldIndexing BuildComplexFieldIndexing(
        ResolvedFieldType resolved, VespaFieldAttribute fieldAttr, string context)
    {
        // Struct, array-of-struct and map fields: attribute/index are invalid on the
        // outer field; Summary maps to `indexing: summary`, Attribute to struct-field blocks.
        var mode = fieldAttr.IndexingMode;
        var kind = resolved.Shape is FieldShape.Map ? "map" : "struct";
        if ((mode & IndexingMode.Index) != 0)
            throw new InvalidOperationException(
                $"IndexingMode.Index is not supported for {kind} fields in indexed search ({context}). " +
                "Use IndexingMode.Summary, optionally combined with IndexingMode.Attribute to generate " +
                "struct-field attribute blocks for primitive-typed struct members.");
        if (fieldAttr.FastSearch)
            throw new InvalidOperationException(
                $"FastSearch cannot be set on a {kind} field ({context}): fast-search applies to " +
                "attribute fields only, and the outer field of a struct/map cannot be an attribute.");

        // Vespa's ComplexFieldsWithStructFieldAttributesValidator only accepts
        // struct-field attributes on array-of-struct and map fields; a single
        // struct field with attributed members fails deployment.
        var hasAttributes = (mode & IndexingMode.Attribute) != 0;
        if (hasAttributes && resolved.Shape is FieldShape.Struct)
            throw new InvalidOperationException(
                $"IndexingMode.Attribute is not supported for single struct fields in indexed search ({context}): " +
                "Vespa allows struct-field attributes only on array-of-struct and map fields. " +
                "Set IndexingMode = IndexingMode.Summary explicitly (the default AttributeSummary includes Attribute).");

        return new FieldIndexing(
            (mode & IndexingMode.Summary) != 0 ? "summary" : null,
            hasAttributes ? BuildStructFieldEntries(resolved) : null);
    }

    private static FieldIndexing BuildPredicateFieldIndexing(VespaFieldAttribute fieldAttr, string name, string context)
    {
        var mode = fieldAttr.IndexingMode;
        if (fieldAttr.PredicateArity < 1)
            throw new InvalidOperationException(
                $"Predicate field '{name}' ({context}) requires PredicateArity >= 1 — " +
                "Vespa mandates `index { arity: N }` on predicate fields.");
        if ((mode & IndexingMode.Index) != 0)
            throw new InvalidOperationException(
                $"IndexingMode.Index is not supported for predicate fields ({context}); " +
                "predicates use an implicit attribute-backed index configured via PredicateArity.");
        if ((mode & IndexingMode.Attribute) == 0)
            throw new InvalidOperationException(
                $"Predicate field '{name}' ({context}) must include IndexingMode.Attribute — " +
                "predicate fields are stored as attributes.");

        return new FieldIndexing(BuildIndexingString(mode),
            PredicateArity: fieldAttr.PredicateArity,
            PredicateLowerBound: fieldAttr.PredicateLowerBound != long.MinValue ? fieldAttr.PredicateLowerBound : null,
            PredicateUpperBound: fieldAttr.PredicateUpperBound != long.MaxValue ? fieldAttr.PredicateUpperBound : null);
    }

    private static SchemaFieldModel BuildTensorField(
        PropertyInfo prop,
        VespaTensorAttribute tensorAttr,
        VespaFieldAttribute? fieldAttr,
        List<(string QueryName, string TensorType)> tensorInputs)
    {
        var name = ResolveFieldName(prop, fieldAttr);
        var context = $"property '{prop.Name}' on type '{prop.DeclaringType?.Name}'";
        if (fieldAttr?.EnableBm25 == true)
            throw new InvalidOperationException($"EnableBm25 requires an indexed string field ({context}).");
        var typeStr = tensorAttr.GetTensorTypeString();
        var mode = fieldAttr?.IndexingMode ?? IndexingMode.None;

        var wantsIndex = tensorAttr.EnableIndex || (mode & IndexingMode.Index) != 0;
        if (wantsIndex && tensorAttr.IndexType == TensorIndexType.None)
            throw new InvalidOperationException(
                $"Tensor field '{name}' ({context}) requests an index (EnableIndex or IndexingMode.Index) " +
                "but IndexType is TensorIndexType.None. Use TensorIndexType.Hnsw, or drop the index request " +
                "for exact (brute-force) nearest neighbor search.");

        var wantsSummary = tensorAttr.IncludeInSummary || (mode & IndexingMode.Summary) != 0;

        var indexingParts = new List<string> { "attribute" };
        if (wantsIndex)
            indexingParts.Add("index");
        if (wantsSummary)
            indexingParts.Add("summary");

        tensorInputs.Add(($"query_{name}", typeStr));

        return new SchemaFieldModel
        {
            Name = name,
            VespaType = typeStr,
            Indexing = string.Join(" | ", indexingParts),
            IsTensor = true,
            DistanceMetric = ToVespaMetricName(tensorAttr.DistanceMetric),
            HnswIndex = wantsIndex,
            MaxLinksPerNode = tensorAttr.MaxLinksPerNode,
            NeighborsToExploreAtInsert = tensorAttr.NeighborsToExploreAtInsert
        };
    }

    private List<(string, string)> BuildStructFieldEntries(ResolvedFieldType resolved)
    {
        var entries = new List<(string, string)>();
        switch (resolved.Shape)
        {
            case FieldShape.Map:
                // Map entries are structs with `key`/`value` members; keys are validated primitive.
                entries.Add(("key", "attribute"));
                if (resolved.MapValueType is { } valueType && VespaTypeMapper.IsPrimitiveVespaType(valueType))
                    entries.Add(("value", "attribute"));
                else if (resolved.MapValueStructType is { } valueStruct)
                    entries.AddRange(PrimitiveStructMembers(valueStruct).Select(m => ($"value.{m}", "attribute")));
                break;

            case FieldShape.StructCollection:
                entries.AddRange(PrimitiveStructMembers(resolved.StructType!).Select(m => (m, "attribute")));
                break;
        }

        return entries;

        IEnumerable<string> PrimitiveStructMembers(Type structType) =>
            _structIndex[structType].Fields
                .Where(f => VespaTypeMapper.IsPrimitiveVespaType(f.VespaType))
                .Select(f => f.Name);
    }

    // ── Type resolution ───────────────────────────────────────────────────────

    private ResolvedFieldType ResolveDeclaredType(PropertyInfo prop, VespaFieldAttribute fieldAttr, string context)
    {
        if (fieldAttr.FieldType == VespaFieldType.Reference)
        {
            var target = fieldAttr.ReferenceDocumentType
                ?? throw new InvalidOperationException(
                    $"Field '{prop.Name}' has FieldType=Reference but ReferenceDocumentType is not set.");

            return new ResolvedFieldType($"reference<{target}>", FieldShape.Simple);
        }

        return fieldAttr.FieldType switch
        {
            VespaFieldType.None => ResolveClrType(prop.PropertyType, context),
            VespaFieldType.MapStringString => new ResolvedFieldType("map<string,string>", FieldShape.Map, MapValueType: "string"),
            VespaFieldType.MapStringInt => new ResolvedFieldType("map<string,int>", FieldShape.Map, MapValueType: "int"),
            _ => new ResolvedFieldType(ToVespaTypeName(fieldAttr.FieldType), FieldShape.Simple)
        };
    }

    private ResolvedFieldType ResolveClrType(Type clrType, string context)
    {
        var type = Nullable.GetUnderlyingType(clrType) ?? clrType;

        // Scalars first: byte[] → raw must win over array unwrapping.
        if (VespaTypeMapper.MapScalar(type, context) is { } scalar)
            return new ResolvedFieldType(scalar, FieldShape.Simple);

        if (type.GetCustomAttribute<VespaStructAttribute>() is not null)
            return new ResolvedFieldType(CollectStruct(type, context).Name, FieldShape.Struct, type);

        if (VespaTypeMapper.TryGetDictionaryTypes(type, out var keyType, out var valueType))
        {
            var key = ResolveClrType(keyType, context).VespaType;
            if (!VespaTypeMapper.IsPrimitiveVespaType(key))
                throw new NotSupportedException(
                    $"Cannot map dictionary key type '{keyType.Name}' ({context}): Vespa map keys must be primitive.");

            var unwrappedValue = Nullable.GetUnderlyingType(valueType) ?? valueType;
            if (unwrappedValue.GetCustomAttribute<VespaStructAttribute>() is not null)
            {
                var structModel = CollectStruct(unwrappedValue, context);

                return new ResolvedFieldType(
                    $"map<{key},{structModel.Name}>", FieldShape.Map, MapValueStructType: unwrappedValue);
            }

            var value = ResolveClrType(valueType, context).VespaType;

            return key == "string" && value == "int"
                ? new ResolvedFieldType("weightedset<string>", FieldShape.Simple)
                : new ResolvedFieldType($"map<{key},{value}>", FieldShape.Map, MapValueType: value);
        }

        if (VespaTypeMapper.TryGetElementType(type, out var elementType))
        {
            var element = Nullable.GetUnderlyingType(elementType) ?? elementType;
            if (element.GetCustomAttribute<VespaStructAttribute>() is not null)
                return new ResolvedFieldType(
                    $"array<{CollectStruct(element, context).Name}>", FieldShape.StructCollection, element);

            return new ResolvedFieldType(
                $"array<{ResolveClrType(element, context).VespaType}>", FieldShape.Simple);
        }

        throw new NotSupportedException(
            $"Cannot map CLR type '{type.Name}' ({context}) to a Vespa field type. " +
            "Set VespaFieldAttribute.FieldType explicitly, or use a supported type: string, bool, int, " +
            "long, float, double, decimal, short, ushort, uint, sbyte, Guid, char, byte[] (raw), " +
            "collections/dictionaries of these, or a [VespaStruct]-annotated type.");
    }

    private SchemaStructModel CollectStruct(Type structType, string context)
    {
        if (_structIndex.TryGetValue(structType, out var existing))
            return existing;

        if (!_structsInProgress.Add(structType))
            throw new NotSupportedException(
                $"Struct type '{structType.Name}' is recursive (directly or via a nested struct); " +
                "Vespa schemas cannot express recursive struct types.");

        var structAttr = structType.GetCustomAttribute<VespaStructAttribute>()!;
        var structName = structAttr.Name ?? VespaNaming.ToSnakeCase(structType.Name);

        var members = new List<(string Name, string VespaType)>();
        foreach (var prop in getProperties(structType))
        {
            var fieldAttr = prop.GetCustomAttribute<VespaFieldAttribute>();
            var memberName = fieldAttr?.Name ?? VespaNaming.ToSnakeCase(prop.Name);
            var memberContext = $"property '{prop.Name}' on struct '{structType.Name}'";
            var memberType = fieldAttr is { FieldType: not VespaFieldType.None }
                ? ToVespaTypeName(fieldAttr.FieldType)
                : ResolveClrType(prop.PropertyType, memberContext).VespaType;
            members.Add((memberName, memberType));
        }

        _structsInProgress.Remove(structType);

        if (_structsByName.TryGetValue(structName, out var named))
        {
            if (!named.Model.Fields.SequenceEqual(members))
                throw new NotSupportedException(
                    $"Vespa struct '{structName}' has different members on CLR types '{named.Type}' " +
                    $"({named.Field}) and '{structType}' ({context}). " +
                    "Give one type a different [VespaStruct] name or use separate schemas.");

            _structIndex[structType] = named.Model;

            return named.Model;
        }

        // Nested structs were collected during member resolution, so dependencies
        // land in _structs before their containing struct.
        var model = new SchemaStructModel(structName, members);
        _structIndex[structType] = model;
        _structsByName.Add(structName, (structType, context, model));
        _structs.Add(model);

        return model;
    }

    // ── Rank profiles ─────────────────────────────────────────────────────────

    private static List<RankProfileModel> BuildRankProfiles(
        Type type,
        List<(string QueryName, string TensorType)> tensorInputs,
        IReadOnlyList<RankProfileDefinition>? runtimeProfiles)
    {
        var profiles = new List<RankProfileModel>();

        foreach (var rp in type.GetCustomAttributes<VespaRankProfileAttribute>())
        {
            var profile = new RankProfileModel
            {
                Name = rp.Name,
                Inherits = rp.Inherits,
                FirstPhase = rp.FirstPhase,
                SecondPhase = rp.SecondPhase,
                SecondPhaseRerankCount = rp.SecondPhaseRerankCount,
                GlobalPhase = rp.GlobalPhase,
                GlobalPhaseRerankCount = rp.GlobalPhaseRerankCount,
                MatchFeatures = rp.MatchFeatures,
                SummaryFeatures = rp.SummaryFeatures,
                DiversityAttribute = rp.DiversityAttribute,
                DiversityMinGroups = rp.DiversityMinGroups
            };
            profiles.Add(profile);
        }

        RankProfileModel? generatedDefault = null;
        if (tensorInputs.Count > 0 && !profiles.Any(p => p.Name == "default"))
        {
            generatedDefault = new RankProfileModel { Name = "default" };
            profiles.Insert(0, generatedDefault);
        }

        // Bind attribute functions before adding runtime profiles so implicit targets stay stable.
        foreach (var fn in type.GetCustomAttributes<VespaRankFunctionAttribute>())
            ResolveFunctionTarget(fn, profiles, type).Functions.Add(new RankFunctionModel(fn.Signature, fn.Expression));

        if (runtimeProfiles is not null)
            MergeRuntimeRankProfiles(type, tensorInputs, runtimeProfiles, profiles, generatedDefault);

        // Emit the tensor inputs into every profile that does not (transitively)
        // inherit them from another generated profile — a profile inheriting only
        // built-in/external profiles would otherwise get untyped query tensors.
        // A same-name parent is resolved in an inherited schema, outside this list.
        var names = profiles.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var profile in profiles)
            profile.EmitInputs = tensorInputs.Count > 0
                && profile.Inherits?.Split(',', StringSplitOptions.TrimEntries)
                    .Any(parent => parent != profile.Name && names.Contains(parent)) != true;

        return profiles;
    }

    private static void MergeRuntimeRankProfiles(
        Type type,
        List<(string QueryName, string TensorType)> tensorInputs,
        IReadOnlyList<RankProfileDefinition> runtimeProfiles,
        List<RankProfileModel> profiles,
        RankProfileModel? generatedDefault)
    {
        foreach (var definition in runtimeProfiles)
        {
            var existing = profiles.FindIndex(profile => profile.Name == definition.Name);
            if (existing >= 0 && (profiles[existing] != generatedDefault || profiles[existing].Functions.Count > 0))
                throw new InvalidOperationException(
                    $"Rank profile '{definition.Name}' already has an attribute declaration on type '{type.Name}'.");

            foreach (var input in definition.QueryInputs)
            {
                if (tensorInputs.Exists(tensor => tensor.QueryName == input.Name && tensor.TensorType != input.Type))
                    throw new InvalidOperationException(
                        $"Query input '{input.Name}' in rank profile '{definition.Name}' conflicts with a generated tensor input.");
            }

            var profile = new RankProfileModel
            {
                Name = definition.Name,
                Inherits = definition.Inherits,
                FirstPhase = definition.FirstPhase,
                FirstPhaseRankScoreDropLimit = definition.FirstPhaseRankScoreDropLimit,
                SecondPhase = definition.SecondPhase,
                SecondPhaseRankScoreDropLimit = definition.SecondPhaseRankScoreDropLimit,
                SecondPhaseRerankCount = definition.SecondPhaseRerankCount,
                SecondPhaseTotalRerankCount = definition.SecondPhaseTotalRerankCount,
                GlobalPhase = definition.GlobalPhase,
                GlobalPhaseRankScoreDropLimit = definition.GlobalPhaseRankScoreDropLimit,
                GlobalPhaseRerankCount = definition.GlobalPhaseRerankCount,
                MatchFeatures = definition.MatchFeatures,
                SummaryFeatures = definition.SummaryFeatures,
                MatchPhase = definition.MatchPhase,
                KeepRankCount = definition.KeepRankCount,
                WeakAnd = definition.WeakAnd,
                QueryInputs = definition.QueryInputs
            };
            profile.Functions.AddRange(definition.Functions);
            if (existing >= 0)
                profiles[existing] = profile;
            else
                profiles.Add(profile);
        }
    }

    private static RankProfileModel ResolveFunctionTarget(
        VespaRankFunctionAttribute fn,
        List<RankProfileModel> profiles,
        Type type)
    {
        if (fn.Profile is not null)
            return profiles.FirstOrDefault(p => p.Name == fn.Profile)
                ?? throw new InvalidOperationException(
                    $"[VespaRankFunction(\"{fn.Signature}\")] on type '{type.Name}' targets rank profile " +
                    $"'{fn.Profile}', which is not declared (and not auto-generated) on this type.");

        return profiles.Count switch
        {
            1 => profiles[0],
            0 => throw new InvalidOperationException(
                $"[VespaRankFunction(\"{fn.Signature}\")] on type '{type.Name}' requires a rank profile; " +
                "declare one with [VespaRankProfile]."),
            _ => throw new InvalidOperationException(
                $"[VespaRankFunction(\"{fn.Signature}\")] on type '{type.Name}' is ambiguous: " +
                $"{profiles.Count} rank profiles exist ({string.Join(", ", profiles.Select(p => p.Name))}). " +
                "Set Profile to pick one.")
        };
    }

    // ── Name tables ───────────────────────────────────────────────────────────

    private static string BuildIndexingString(IndexingMode mode)
    {
        var parts = new List<string>();
        if ((mode & IndexingMode.Index) != 0) parts.Add("index");
        if ((mode & IndexingMode.Attribute) != 0) parts.Add("attribute");
        if ((mode & IndexingMode.Summary) != 0) parts.Add("summary");

        return string.Join(" | ", parts);
    }

    private static string ToVespaTypeName(VespaFieldType ft) => ft switch
    {
        VespaFieldType.Bool => "bool",
        VespaFieldType.Byte => "byte",
        VespaFieldType.Int => "int",
        VespaFieldType.Long => "long",
        VespaFieldType.Float => "float",
        VespaFieldType.Double => "double",
        VespaFieldType.String => "string",
        VespaFieldType.Raw => "raw",
        VespaFieldType.Uri => "uri",
        VespaFieldType.Predicate => "predicate",
        VespaFieldType.ArrayBool => "array<bool>",
        VespaFieldType.ArrayByte => "array<byte>",
        VespaFieldType.ArrayInt => "array<int>",
        VespaFieldType.ArrayLong => "array<long>",
        VespaFieldType.ArrayFloat => "array<float>",
        VespaFieldType.ArrayDouble => "array<double>",
        VespaFieldType.ArrayString => "array<string>",
        VespaFieldType.WeightedSetString => "weightedset<string>",
        VespaFieldType.WeightedSetInt => "weightedset<int>",
        VespaFieldType.MapStringString => "map<string,string>",
        VespaFieldType.MapStringInt => "map<string,int>",
        _ => throw new NotSupportedException($"VespaFieldType.{ft} is not supported for schema generation.")
    };

    private static string? ToVespaMetricName(DistanceMetric m) => m switch
    {
        DistanceMetric.None => null,
        DistanceMetric.Euclidean => "euclidean",
        DistanceMetric.Angular => "angular",
        DistanceMetric.DotProduct => "dotproduct",
        DistanceMetric.Hamming => "hamming",
        DistanceMetric.Geodesic => "geodegrees",
        // Compiled attributes and saved numeric settings can still contain the former InnerProduct value.
        (DistanceMetric)6 or DistanceMetric.PrenormalizedAngular => "prenormalized-angular",
        _ => null
    };

    private static string? ToVespaStemmingName(StemmingMode s) => s switch
    {
        StemmingMode.None => null,
        StemmingMode.Best => "best",
        StemmingMode.Multiple => "multiple",
        StemmingMode.Off => "none",
        StemmingMode.Shortest => "shortest",
        _ => null
    };

    private static string? ToVespaMatchName(MatchMode m) => m switch
    {
        MatchMode.None => null,
        MatchMode.Text => "text",
        MatchMode.Word => "word",
        MatchMode.Exact => "exact",
        MatchMode.Prefix => "prefix",
        MatchMode.Substring => "substring",
        MatchMode.Suffix => "suffix",
        MatchMode.Cased => "cased",
        MatchMode.Uncased => "uncased",
        MatchMode.Gram => "gram",
        _ => null
    };
}
