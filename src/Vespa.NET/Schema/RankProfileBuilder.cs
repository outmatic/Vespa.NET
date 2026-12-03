using System.Linq.Expressions;
using Vespa.Models.Attributes;
using Vespa.Models.Schema;
using Vespa.Query;

namespace Vespa.Schema;

/// <summary>Composes Vespa ranking phases and functions for a document schema.</summary>
public sealed class RankProfileBuilder<T> where T : class
{
    private string? _inherits;
    private string? _firstPhase;
    private string? _secondPhase;
    private int _secondPhaseRerankCount;
    private int _secondPhaseTotalRerankCount;
    private string? _globalPhase;
    private int _globalPhaseRerankCount;
    private string? _matchFeatures;
    private string? _summaryFeatures;
    private RankMatchPhase? _matchPhase;
    private RankKeepCount? _keepRankCount;
    private RankWeakAnd? _weakAnd;
    private double? _firstPhaseRankScoreDropLimit;
    private double? _secondPhaseRankScoreDropLimit;
    private double? _globalPhaseRankScoreDropLimit;
    private readonly Dictionary<string, RankFunctionModel> _functions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RankQueryInput> _queryInputs = new(StringComparer.Ordinal);

    internal RankProfileBuilder() { }

    /// <summary>Inherits settings from the named rank profile.</summary>
    public RankProfileBuilder<T> Inherits(string profile)
    {
        _inherits = ValidateProfileName(profile, nameof(profile));

        return this;
    }

    /// <summary>Inherits settings from multiple rank profiles in the specified order.</summary>
    public RankProfileBuilder<T> Inherits(string profile, params string[] additionalProfiles)
    {
        ArgumentNullException.ThrowIfNull(additionalProfiles);
        var seen = new HashSet<string>(StringComparer.Ordinal) { ValidateProfileName(profile, nameof(profile)) };
        foreach (var parent in additionalProfiles)
            if (!seen.Add(ValidateProfileName(parent, nameof(additionalProfiles))))
                throw new ArgumentException($"Rank profile '{parent}' is already listed as a parent.", nameof(additionalProfiles));
        _inherits = string.Join(", ", additionalProfiles.Prepend(profile));

        return this;
    }

    /// <summary>Sets the expression used to score all matching documents.</summary>
    public RankProfileBuilder<T> FirstPhase(RankExpression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        _firstPhase = expression.ToString();

        return this;
    }

    /// <summary>Limits the hits exposed to first-phase ranking.</summary>
    /// <remarks>Select a single-value numeric attribute with fast-search enabled. Specify one positive count.
    /// Vespa defaults to descending order. A total across content nodes requires Vespa 8.657.27 or later.</remarks>
    public RankProfileBuilder<T> MatchPhase(Expression<Func<T, object?>> attribute, int? maxHits = null,
        SortDirection? direction = null, int? totalMaxHits = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxHits ?? 1, nameof(maxHits));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(totalMaxHits ?? 1, nameof(totalMaxHits));
        if (maxHits.HasValue == totalMaxHits.HasValue)
            throw new ArgumentException("Specify either a per-node or total hit count.", nameof(totalMaxHits));
        var field = RankExpression.ValidateIdentifier(VespaDocumentMeta.FieldName(attribute), nameof(attribute));
        _matchPhase = new(field, totalMaxHits ?? maxHits!.Value, totalMaxHits.HasValue, direction?.IsAscending());

        return this;
    }

    /// <summary>Sets the number of first-phase scores to keep per content node.</summary>
    public RankProfileBuilder<T> KeepRankCount(int count) => SetKeepRankCount(count, isTotal: false);

    /// <summary>Sets the number of first-phase scores to keep across the content nodes serving the query.</summary>
    /// <remarks>Requires Vespa 8.650.16 or later.</remarks>
    public RankProfileBuilder<T> TotalKeepRankCount(int count) => SetKeepRankCount(count, isTotal: true);

    private RankProfileBuilder<T> SetKeepRankCount(int count, bool isTotal)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        _keepRankCount = new(count, isTotal);

        return this;
    }

    /// <summary>Configures weakAnd term and score pruning for this rank profile.</summary>
    /// <remarks>Both frequencies are normalized from 0 to 1. Omitted values inherit Vespa's settings.</remarks>
    public RankProfileBuilder<T> WeakAnd(double? stopwordLimit = null, double? adjustTarget = null, bool? allowDropAll = null)
    {
        _weakAnd = stopwordLimit is null && adjustTarget is null && allowDropAll is null
            ? null
            : new(stopwordLimit, adjustTarget, allowDropAll);

        return this;
    }

    /// <summary>Sets the expression used to rerank top hits on the content nodes.</summary>
    /// <param name="expression">The ranking expression.</param>
    /// <param name="rerankCount">Optional number of hits to rerank on each content node.</param>
    /// <param name="totalRerankCount">Optional total across the content nodes serving the query. Requires Vespa 8.650.16 or later. Specify at most one count.</param>
    public RankProfileBuilder<T> SecondPhase(RankExpression expression, int? rerankCount = null, int? totalRerankCount = null)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rerankCount ?? 1, nameof(rerankCount));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(totalRerankCount ?? 1, nameof(totalRerankCount));
        if (rerankCount.HasValue && totalRerankCount.HasValue)
            throw new ArgumentException("Specify a total or per-node rerank count.", nameof(totalRerankCount));
        _secondPhase = expression.ToString();
        _secondPhaseRerankCount = rerankCount.GetValueOrDefault();
        _secondPhaseTotalRerankCount = totalRerankCount.GetValueOrDefault();

        return this;
    }

    /// <summary>Sets the expression used to rerank hits after merging the content-node results.</summary>
    /// <param name="expression">The ranking expression.</param>
    /// <param name="rerankCount">Optional number of hits to rerank.</param>
    public RankProfileBuilder<T> GlobalPhase(RankExpression expression, int? rerankCount = null)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rerankCount ?? 1, nameof(rerankCount));
        _globalPhase = expression.ToString();
        _globalPhaseRerankCount = rerankCount.GetValueOrDefault();

        return this;
    }

    /// <summary>Sets score cutoffs for ranking phases. Omitted phases use the inherited or default cutoff.</summary>
    public RankProfileBuilder<T> RankScoreDropLimits(double? firstPhase = null, double? secondPhase = null, double? globalPhase = null)
    {
        ValidateScoreDropLimit(firstPhase, nameof(firstPhase));
        ValidateScoreDropLimit(secondPhase, nameof(secondPhase));
        ValidateScoreDropLimit(globalPhase, nameof(globalPhase));
        _firstPhaseRankScoreDropLimit = firstPhase;
        _secondPhaseRankScoreDropLimit = secondPhase;
        _globalPhaseRankScoreDropLimit = globalPhase;

        return this;
    }

    private static void ValidateScoreDropLimit(double? value, string paramName)
    {
        if (value is { } limit && !double.IsFinite(limit))
            throw new ArgumentOutOfRangeException(paramName, limit, "Rank score limits must be finite.");
    }

    /// <summary>Sets the features computed during matching. An empty list clears inherited features.</summary>
    /// <param name="features">Rank features or named functions. Define a function for a compound expression.</param>
    public RankProfileBuilder<T> MatchFeatures(params RankExpression[] features)
    {
        _matchFeatures = FormatFeatures(features);

        return this;
    }

    /// <summary>Sets the features computed during summary fill. An empty list clears inherited features.</summary>
    /// <param name="features">Rank features or named functions. Define a function for a compound expression.</param>
    public RankProfileBuilder<T> SummaryFeatures(params RankExpression[] features)
    {
        _summaryFeatures = FormatFeatures(features);

        return this;
    }

    /// <summary>Declares a scalar query input with a default that a search request can override.</summary>
    public RankProfileBuilder<T> QueryInput(string name, double defaultValue)
    {
        if (!double.IsFinite(defaultValue))
            throw new ArgumentOutOfRangeException(nameof(defaultValue), defaultValue, "Query input defaults must be finite.");

        return AddQueryInput(name, "double", defaultValue);
    }

    /// <summary>Declares a named tensor input supplied by the search request.</summary>
    public RankProfileBuilder<T> QueryInput(string name, TensorTypeSpec tensorType)
    {
        ArgumentNullException.ThrowIfNull(tensorType);

        return AddQueryInput(name, tensorType.ToString());
    }

    private RankProfileBuilder<T> AddQueryInput(string name, string type, double? defaultValue = null)
    {
        RankExpression.ValidateIdentifier(name, nameof(name));
        if (!_queryInputs.TryAdd(name, new RankQueryInput(name, type, defaultValue)))
            throw new ArgumentException($"Query input '{name}' is already defined.", nameof(name));

        return this;
    }

    /// <summary>Defines a named ranking function with an optional parameter list.</summary>
    public RankProfileBuilder<T> Function(string name, RankExpression expression, params string[] parameters)
    {
        RankExpression.ValidateIdentifier(name, nameof(name));
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentNullException.ThrowIfNull(parameters);
        foreach (var parameter in parameters)
            RankExpression.ValidateIdentifier(parameter, nameof(parameters));
        if (parameters.Distinct(StringComparer.Ordinal).Count() != parameters.Length)
            throw new ArgumentException("Function parameter names must be unique.", nameof(parameters));

        var function = new RankFunctionModel($"{name}({string.Join(", ", parameters)})", expression.ToString());
        if (!_functions.TryAdd(name, function))
            throw new ArgumentException($"Ranking function '{name}' is already defined.", nameof(name));

        return this;
    }

    /// <summary>References an attribute field by its model property.</summary>
    public RankExpression Attribute(Expression<Func<T, object?>> selector) =>
        RankExpression.Attribute(VespaDocumentMeta.FieldName(selector));

    /// <summary>Scores an indexed string field by its model property.</summary>
    public RankExpression Bm25(Expression<Func<T, object?>> selector) =>
        RankExpression.Bm25(VespaDocumentMeta.FieldName(selector));

    /// <summary>Scores vector proximity on the field selected by its model property.</summary>
    public RankExpression Closeness(Expression<Func<T, object?>> selector) =>
        RankExpression.Closeness(VespaDocumentMeta.FieldName(selector));

    /// <summary>Returns the nearest-neighbor distance on the vector field selected by its model property.</summary>
    public RankExpression Distance(Expression<Func<T, object?>> selector) =>
        RankExpression.Distance(VespaDocumentMeta.FieldName(selector));

    internal RankProfileDefinition Build(string name) =>
        new(name, _inherits, _firstPhase, _secondPhase, _secondPhaseRerankCount, _secondPhaseTotalRerankCount,
            _globalPhase, _globalPhaseRerankCount, _functions.Values.ToArray(), _queryInputs.Values.ToArray())
        {
            MatchFeatures = _matchFeatures,
            SummaryFeatures = _summaryFeatures,
            MatchPhase = _matchPhase,
            KeepRankCount = _keepRankCount,
            WeakAnd = _weakAnd,
            FirstPhaseRankScoreDropLimit = _firstPhaseRankScoreDropLimit,
            SecondPhaseRankScoreDropLimit = _secondPhaseRankScoreDropLimit,
            GlobalPhaseRankScoreDropLimit = _globalPhaseRankScoreDropLimit
        };

    private static string FormatFeatures(RankExpression[] features)
    {
        RankExpression.RequireFeatures(features);

        return string.Join(" ", features.Select(feature => feature.ToString()));
    }

    internal static string ValidateProfileName(string name, string paramName)
    {
        if (string.IsNullOrEmpty(name) || (!char.IsAsciiLetter(name[0]) && name[0] != '_') ||
            !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
            throw new ArgumentException($"'{name}' is not a valid rank profile name.", paramName);

        return name;
    }
}
