using Vespa.Models;
using Vespa.Models.Tensors;
using Vespa.Query;

namespace Vespa.NET.AgentFramework;

// This recipe uses the existing native client. Query parsing, fieldsets, BM25,
// normalization, RRF and ranking execute in Vespa, including during evaluation.
internal sealed record RetrievalSettings
{
    public string Name { get; init; } = "semantic";
    public string Mode { get; init; } = "semantic";
    public int VectorCandidates { get; init; } = 100;
    public int KeywordCandidates { get; init; } = 100;
    public double VectorWeight { get; init; } = 0.5;
    public double TitleWeight { get; init; } = 1;
    public int RrfK { get; init; } = 60;
    public string? Language { get; init; } = "en";
    public string TextFieldSet { get; init; } = "default";
    public string Grammar { get; init; } = "weakAnd";
    public string[] ResultFields { get; init; } = ["title", "body"];
    public string? SummaryClass { get; init; }
    public string? RankProfileOverride { get; init; }
    public bool Approximate { get; init; } = true;
    public int? HnswExploreAdditionalHits { get; init; }
    public int? GlobalPhaseRerankCount { get; init; }
    public double? WeakAndStopwordLimit { get; init; }
    public double? WeakAndAdjustTarget { get; init; }

    // Keep sample defaults separate from settings loaded by historical evaluations.
    internal static RetrievalSettings ForSample(string? mode = null)
    {
        var selected = mode ?? "semantic";

        return new()
        {
            Name = selected,
            Mode = selected switch
            {
                "lexical" => "lexical",
                "semantic" => "semantic",
                "hybrid" => "hybrid_normalized",
                "rrf" => "hybrid_rrf",
                _ => throw new ArgumentException("Choose --retrieval lexical, semantic, hybrid or rrf.")
            },
            Grammar = "tokenize",
            GlobalPhaseRerankCount = selected is "hybrid" or "rrf" ? 100 : null
        };
    }

    internal string RankProfile => RankProfileOverride ?? (Mode switch
    {
        "lexical" => "lexical",
        "semantic" => "vector_search",
        "hybrid_normalized" or "hybrid_rrf" => Mode,
        _ => throw new ArgumentException("Choose lexical, semantic, hybrid_normalized or hybrid_rrf.")
    });

    internal void Validate(int hits)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Name);
        if (Mode is not ("lexical" or "semantic" or "hybrid_normalized" or "hybrid_rrf"))
            throw new ArgumentException("Unsupported retrieval mode.");
        _ = RankProfile;
        if (!IsIdentifier(TextFieldSet) || ResultFields is not { Length: > 0 } || ResultFields.Any(f => !IsIdentifier(f)))
            throw new ArgumentException("TextFieldSet and ResultFields must contain native field identifiers.");
        if (Grammar is not ("weakAnd" or "tokenize" or "all" or "any" or "phrase" or "raw"))
            throw new ArgumentException("Unsupported native query grammar.");
        if (Language is not null && string.IsNullOrWhiteSpace(Language) ||
            SummaryClass is not null && string.IsNullOrWhiteSpace(SummaryClass) ||
            RankProfileOverride is not null && string.IsNullOrWhiteSpace(RankProfileOverride))
            throw new ArgumentException("Optional language, summary and profile names cannot be blank.");
        if (HnswExploreAdditionalHits is < 0)
            throw new ArgumentOutOfRangeException(nameof(HnswExploreAdditionalHits));
        if (GlobalPhaseRerankCount is { } rerank &&
            (rerank < hits || rerank > 2000 || !Mode.StartsWith("hybrid_", StringComparison.Ordinal)))
            throw new ArgumentException("GlobalPhaseRerankCount requires hybrid mode and hits <= count <= 2000.");
        if (!IsFraction(WeakAndStopwordLimit) || !IsFraction(WeakAndAdjustTarget) ||
            (WeakAndStopwordLimit is not null || WeakAndAdjustTarget is not null) &&
            (Mode == "semantic" || Grammar is not ("weakAnd" or "tokenize")))
            throw new ArgumentException("WeakAnd tuning requires lexical/hybrid weakAnd or tokenize grammar and finite values in [0,1].");
        if (hits is < 1 or > 100 || VectorCandidates < hits || KeywordCandidates < hits ||
            VectorCandidates > 1000 || KeywordCandidates > 1000)
            throw new ArgumentException("Require 1 <= hits <= 100 and hits <= each candidate target <= 1000.");
        if (!double.IsFinite(VectorWeight) || VectorWeight is < 0 or > 1 || !double.IsFinite(TitleWeight) || TitleWeight is <= 0 or > 10)
            throw new ArgumentException("VectorWeight must be in [0,1] and TitleWeight in (0,10].");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(RrfK);
    }

    internal static bool IsIdentifier(string? value) => !string.IsNullOrEmpty(value) && value.Split('.').All(part =>
        part.Length > 0 && (char.IsAsciiLetter(part[0]) || part[0] == '_') &&
        part.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'));

    private static bool IsFraction(double? value) => value is null || double.IsFinite(value.Value) && value is >= 0 and <= 1;
}

internal static class NativeRetrieval
{
    // schema and filter come from trusted application code, never from a model.
    internal static VespaSearchRequest CreateRequest(string query, float[]? vector, string schema, string filter,
        RetrievalSettings settings, int hits = 3, bool? approximate = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        settings.Validate(hits);
        if (string.IsNullOrEmpty(schema) || !(char.IsAsciiLetter(schema[0]) || schema[0] == '_') ||
            schema.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
            throw new ArgumentException("Expected a simple schema identifier.", nameof(schema));
        ArgumentException.ThrowIfNullOrWhiteSpace(filter);
        if (settings.Mode != "lexical" && (vector is not { Length: > 0 } || vector.Any(v => !float.IsFinite(v)) || !vector.Any(v => v != 0)))
            throw new ArgumentException("Semantic and hybrid retrieval require a finite, nonzero query vector.", nameof(vector));

        const string lexicalParameter = "lexical_query";
        var useApproximate = approximate ?? settings.Approximate;
        void Lexical(YqlWhereClause where) =>
            where.UserInput(lexicalParameter, grammar: settings.Grammar, defaultIndex: settings.TextFieldSet,
                totalTargetHits: settings.KeywordCandidates);

        void Semantic(YqlWhereClause where) =>
            where.NearestNeighbor("embedding", "query_embedding",
                mode: useApproximate ? NearestNeighborMode.Approximate : NearestNeighborMode.Exact,
                hnswExploreAdditionalHits: useApproximate ? settings.HnswExploreAdditionalHits : null,
                totalTargetHits: settings.VectorCandidates);

        var resultFields = new[] { "documentid" }.Concat(settings.ResultFields).Distinct(StringComparer.Ordinal);
        var yql = YqlBuilder.Select(string.Join(", ", resultFields)).From($"sources {schema}").Where(where =>
        {
            where.Raw($"({filter})");
            switch (settings.Mode)
            {
                case "lexical": Lexical(where); break;
                case "semantic": Semantic(where); break;
                default: where.AnyOf(Semantic, Lexical); break;
            }
        }).Limit(hits);

        var input = new Dictionary<string, object?>
        {
            ["query(vector_weight)"] = settings.VectorWeight,
            ["query(title_weight)"] = settings.TitleWeight
        };
        if (settings.Mode != "lexical")
            input["query(query_embedding)"] = VespaTensor.FromDenseValues(vector!);
        if (settings.Mode == "hybrid_rrf")
            input["query(rrf_k)"] = settings.RrfK;

        var ranking = RankingBuilder.WithProfile(settings.RankProfile);
        if (settings.Mode.StartsWith("hybrid_", StringComparison.Ordinal))
            ranking.GlobalPhaseRerankCount(settings.GlobalPhaseRerankCount ?? settings.VectorCandidates + settings.KeywordCandidates);
        if (settings.Mode != "semantic")
            ranking.WeakAnd(settings.WeakAndStopwordLimit, settings.WeakAndAdjustTarget);

        var request = new VespaSearchRequest
        {
            ModelLanguage = settings.Language,
            PresentationSummary = settings.SummaryClass,
            Input = input
        }.WithYql(yql).WithRanking(ranking).WithTimeout(TimeSpan.FromSeconds(30));

        return settings.Mode == "semantic" ? request : request.WithUserInput(lexicalParameter, query);
    }
}
