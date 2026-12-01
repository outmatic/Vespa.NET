using System.Globalization;
using Vespa.Models.Schema;

namespace Vespa.Schema;

/// <summary>Renders the intermediate schema model as a Vespa schema.</summary>
internal static class SchemaEmitter
{
    internal static string Emit(SchemaModel model)
    {
        var writer = new SchemaWriter();
        EmitSchema(writer, model);

        return writer.ToString();
    }

    private static void EmitSchema(SchemaWriter w, SchemaModel model)
    {
        // A schema inheriting another schema must also declare the document
        // inheritance explicitly, otherwise Vespa rejects the package at deploy.
        var inherits = model.Inherits is not null ? $" inherits {model.Inherits}" : "";
        w.Open($"schema {model.DocType}{inherits}");
        w.Open($"document {model.DocType}{inherits}");

        foreach (var s in model.Structs)
        {
            w.Open($"struct {s.Name}");
            foreach (var (name, vespaType) in s.Fields)
                w.Line($"field {name} type {vespaType} {{}}");
            w.Close();
        }

        foreach (var field in model.Fields)
            EmitField(w, field);

        w.Close(); // document

        // Import fields (schema-level, outside document block)
        foreach (var imp in model.ImportFields)
            w.Line($"import field {imp.ReferenceField}.{imp.ForeignField} as {imp.Alias} {{}}");

        foreach (var constant in model.Constants)
        {
            w.Open($"constant {constant.Name}");
            w.Line($"file: {constant.File}");
            w.Line($"type: {constant.TensorType}");
            w.Close();
        }

        foreach (var onnx in model.OnnxModels)
        {
            w.Open($"onnx-model {onnx.Name}");
            w.Line($"file: {onnx.File}");
            w.Close();
        }

        foreach (var fieldSet in model.FieldSets)
        {
            w.Open($"fieldset {fieldSet.Name}");
            w.Line($"fields: {string.Join(", ", fieldSet.Fields)}");
            w.Close();
        }

        foreach (var summary in model.DocumentSummaries)
        {
            var summaryInherits = summary.Inherits is not null ? $" inherits {summary.Inherits}" : "";
            w.Open($"document-summary {summary.Name}{summaryInherits}");
            if (summary.OmitSummaryFeatures)
                w.Line("omit-summary-features");
            foreach (var field in summary.Fields)
                w.Line($"summary {field} {{}}");
            w.Close();
        }

        foreach (var profile in model.RankProfiles)
            EmitRankProfile(w, profile, model.TensorInputs);

        w.Close(); // schema
    }

    private static void EmitField(SchemaWriter w, SchemaFieldModel field)
    {
        w.Open($"field {field.Name} type {field.VespaType}");

        if (field.Indexing is not null)
            w.Line($"indexing: {field.Indexing}");

        if (field.IsTensor)
        {
            if (field.DistanceMetric is not null)
            {
                w.Open("attribute");
                w.Line($"distance-metric: {field.DistanceMetric}");
                w.Close();
            }

            if (field.HnswIndex)
            {
                w.Open("index");
                w.Open("hnsw");
                w.Line($"max-links-per-node: {field.MaxLinksPerNode}");
                w.Line($"neighbors-to-explore-at-insert: {field.NeighborsToExploreAtInsert}");
                w.Close();
                w.Close();
            }
        }

        if (field.PredicateArity is { } arity)
        {
            w.Open("index");
            w.Line($"arity: {arity}");
            if (field.PredicateLowerBound is { } lower)
                w.Line($"lower-bound: {lower}");
            if (field.PredicateUpperBound is { } upper)
                w.Line($"upper-bound: {upper}");
            w.Close();
        }

        if (field.Match is not null)
            w.Line($"match: {field.Match}");
        if (field.Stemming is not null)
            w.Line($"stemming: {field.Stemming}");
        if (field.Bolding)
            w.Line("bolding: on");
        if (field.FastSearch)
            w.Line("attribute: fast-search");
        if (field.EnableBm25)
            w.Line("index: enable-bm25");
        if (field.Normalizing is not null)
            w.Line($"normalizing: {field.Normalizing}");

        // Field-level rank accepts only filter/normal; identity/about/tags/empty
        // belong to the separate rank-type element.
        if (field.Rank is not null)
            w.Line($"rank: {field.Rank}");
        if (field.RankTypeName is not null)
            w.Line($"rank-type: {field.RankTypeName}");

        foreach (var (path, indexing) in field.StructFields)
            w.Line($"struct-field {path} {{ indexing: {indexing} }}");

        w.Close();
    }

    private static void EmitRankProfile(
        SchemaWriter w,
        RankProfileModel profile,
        IReadOnlyList<(string QueryName, string TensorType)> tensorInputs)
    {
        var inherits = profile.Inherits is not null ? $" inherits {profile.Inherits}" : "";
        w.Open($"rank-profile {profile.Name}{inherits}");

        EmitRankInputs(w, profile, tensorInputs);

        if (profile.WeakAnd is { } weakAnd)
        {
            w.Open("weakand");
            if (weakAnd.StopwordLimit is { } stopwordLimit)
                w.Line(string.Create(CultureInfo.InvariantCulture, $"stopword-limit: {stopwordLimit:R}"));
            if (weakAnd.AdjustTarget is { } adjustTarget)
                w.Line(string.Create(CultureInfo.InvariantCulture, $"adjust-target: {adjustTarget:R}"));
            if (weakAnd.AllowDropAll is { } allowDropAll)
                w.Line($"allow-drop-all: {(allowDropAll ? "true" : "false")}");
            w.Close();
        }

        if (profile.MatchPhase is { } matchPhase)
        {
            w.Open("match-phase");
            w.Line($"attribute: {matchPhase.Attribute}");
            if (matchPhase.Ascending is { } ascending)
                w.Line($"order: {(ascending ? "ascending" : "descending")}");
            var countKey = matchPhase.IsTotal ? "total-max-hits" : "max-hits";
            w.Line(string.Create(CultureInfo.InvariantCulture, $"{countKey}: {matchPhase.MaxHits}"));
            w.Close();
        }

        EmitRankPhase(w, "first-phase", profile.FirstPhase, rankScoreDropLimit: profile.FirstPhaseRankScoreDropLimit,
            keepRankCount: profile.KeepRankCount);
        EmitRankPhase(w, "second-phase", profile.SecondPhase,
            profile.SecondPhaseRerankCount, profile.SecondPhaseTotalRerankCount, profile.SecondPhaseRankScoreDropLimit);
        EmitRankPhase(w, "global-phase", profile.GlobalPhase, profile.GlobalPhaseRerankCount,
            rankScoreDropLimit: profile.GlobalPhaseRankScoreDropLimit);

        EmitRankFeatures(w, "match-features", profile.MatchFeatures);
        EmitRankFeatures(w, "summary-features", profile.SummaryFeatures);

        if (profile.DiversityAttribute is not null)
        {
            w.Open("diversity");
            w.Line($"attribute: {profile.DiversityAttribute}");
            if (profile.DiversityMinGroups > 0)
                w.Line($"min-groups: {profile.DiversityMinGroups}");
            w.Close();
        }

        foreach (var function in profile.Functions)
        {
            // Vespa's schema grammar requires a parameter list even for zero-argument
            // functions ("function name() { … }") — a bare name fails deployment.
            var signature = function.Signature.Contains('(')
                ? function.Signature
                : $"{function.Signature}()";
            w.Open($"function {signature}");
            EmitRankValue(w, "expression", function.Expression);
            w.Close();
        }

        w.Close();
    }

    private static void EmitRankInputs(SchemaWriter w, RankProfileModel profile, IReadOnlyList<(string QueryName, string TensorType)> tensorInputs)
    {
        if (profile.EmitInputs || profile.QueryInputs.Count > 0)
        {
            w.Open("inputs");
            if (profile.EmitInputs)
                foreach (var (queryName, tensorType) in tensorInputs)
                    if (!profile.QueryInputs.Any(input => input.Name == queryName))
                        w.Line($"query({queryName}) {tensorType}");
            foreach (var (name, type, defaultValue) in profile.QueryInputs)
            {
                var declaration = $"query({name}) {type}";
                if (defaultValue is { } value)
                    declaration += string.Create(CultureInfo.InvariantCulture, $": {value:R}");
                w.Line(declaration);
            }
            w.Close();
        }
    }

    private static void EmitRankPhase(SchemaWriter w, string phase, string? expression,
        int rerankCount = 0, int totalRerankCount = 0, double? rankScoreDropLimit = null, RankKeepCount? keepRankCount = null)
    {
        if (expression is null && !rankScoreDropLimit.HasValue && keepRankCount is null)
            return;

        w.Open(phase);
        if (expression is not null)
            EmitRankValue(w, "expression", expression);
        if (rerankCount > 0)
            w.Line($"rerank-count: {rerankCount}");
        if (totalRerankCount > 0)
            w.Line($"total-rerank-count: {totalRerankCount}");
        if (keepRankCount is { } keepCount)
        {
            var countKey = keepCount.IsTotal ? "total-keep-rank-count" : "keep-rank-count";
            w.Line(string.Create(CultureInfo.InvariantCulture, $"{countKey}: {keepCount.Count}"));
        }
        if (rankScoreDropLimit is { } limit)
            w.Line($"rank-score-drop-limit: {FormatScoreDropLimit(limit)}");
        w.Close();
    }

    private static string FormatScoreDropLimit(double value)
    {
        // The schema grammar requires a decimal point and does not accept an exponent here.
        var literal = value.ToString("R", CultureInfo.InvariantCulture);
        var exponentIndex = literal.IndexOf('E');
        var decimalIndex = literal.IndexOf('.');
        if (exponentIndex < 0)
            return decimalIndex < 0 ? literal + ".0" : literal;

        var exponent = int.Parse(literal.AsSpan(exponentIndex + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        var fractionalDigits = decimalIndex < 0 ? 0 : exponentIndex - decimalIndex - 1;
        var precision = Math.Max(1, fractionalDigits - exponent);

        return value.ToString("F" + precision.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    }

    private static void EmitRankFeatures(SchemaWriter w, string name, string? features)
    {
        if (features is null)
            return;
        if (features.Length == 0)
            w.Line($"{name} {{}}");
        else
            EmitRankValue(w, name, features);
    }

    private static void EmitRankValue(SchemaWriter w, string name, string value)
    {
        if (!value.Contains('\n') && !value.Contains('\r'))
        {
            w.Line($"{name}: {value}");

            return;
        }

        w.Open(name);
        foreach (var line in value.ReplaceLineEndings("\n").Split('\n'))
            w.Line(line);
        w.Close();
    }
}
