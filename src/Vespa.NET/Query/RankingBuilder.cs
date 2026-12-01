using Vespa.Models;
using Vespa.Models.Schema;

namespace Vespa.Query;

/// <summary>
/// Fluent builder for <see cref="RankingConfig"/>.
/// <para>
/// Example:
/// <code>
/// var ranking = RankingBuilder
///     .WithProfile("semantic")
///     .Feature("query(threshold)", 0.8)
///     .Feature("query(embedding)", myTensor)
///     .RerankCount(200)
///     .Build();
/// </code>
/// </para>
/// </summary>
public sealed class RankingBuilder
{
    private string? _profile;
    private readonly Dictionary<string, object> _features = [];
    private readonly Dictionary<string, object> _properties = [];
    private int? _rerankCount;
    private int? _totalRerankCount;
    private double? _secondPhaseRankScoreDropLimit;
    private bool? _listFeatures;
    private string? _sorting;
    private bool? _softTimeoutEnable;
    private double? _softTimeoutFactor;
    private string? _freshness;
    private bool? _queryCache;
    private int? _keepRankCount;
    private int? _totalKeepRankCount;
    private double? _rankScoreDropLimit;
    private int? _globalPhaseRerankCount;
    private double? _globalPhaseRankScoreDropLimit;
    private string? _matchPhaseAttribute;
    private long? _matchPhaseMaxHits;
    private long? _matchPhaseTotalMaxHits;
    private bool? _matchPhaseAscending;
    private string? _matchPhaseDiversityAttribute;
    private int? _matchPhaseDiversityMinGroups;
    private int? _matchingNumThreadsPerSearch;
    private int? _matchingMinHitsPerThread;
    private double? _matchingTermwiseLimit;
    private double? _matchingApproximateThreshold;
    private double? _matchingPostFilterThreshold;
    private double? _matchingFilterFirstThreshold;
    private double? _matchingFilterFirstExploration;
    private double? _matchingExplorationSlack;
    private double? _matchingTargetHitsMaxAdjustmentFactor;
    private string? _matchingAnnTimeBudget;
    private bool? _matchingAnnTimeoutEnable;
    private double? _matchingAnnTimeoutFactor;
    private RankWeakAnd? _weakAnd;
    private bool? _significanceUseModel;

    private RankingBuilder() { }

    /// <summary>Start with a ranking profile name</summary>
    public static RankingBuilder WithProfile(string profile) => new() { _profile = profile };

    /// <summary>Start without a preset profile (set later via <see cref="Profile"/>)</summary>
    public static RankingBuilder Create() => new();

    /// <summary>Set or change the ranking profile name</summary>
    public RankingBuilder Profile(string profile)
    {
        _profile = profile;

        return this;
    }

    /// <summary>
    /// Add a rank feature override.
    /// Use to pass query-time tensors or scalars into ranking expressions,
    /// e.g. <c>Feature("query(threshold)", 0.8)</c> or <c>Feature("query(embedding)", tensor)</c>.
    /// </summary>
    public RankingBuilder Feature(string name, object value)
    {
        _features[name] = value;

        return this;
    }

    /// <summary>
    /// Set the number of top-N first-phase documents per node to pass to second-phase
    /// re-ranking (<c>ranking.secondPhase.rerankCount</c>). Prefer <see cref="TotalRerankCount"/>.
    /// </summary>
    public RankingBuilder RerankCount(int count)
    {
        _rerankCount = count;

        return this;
    }

    /// <summary>
    /// Number of documents ranked in the second phase in total over the queried
    /// content nodes (<c>ranking.secondPhase.totalRerankCount</c>); 0 disables second phase.
    /// </summary>
    public RankingBuilder TotalRerankCount(int count)
    {
        _totalRerankCount = count;

        return this;
    }

    /// <summary>Minimum rank score to remain a hit after second-phase reranking</summary>
    public RankingBuilder SecondPhaseRankScoreDropLimit(double limit)
    {
        _secondPhaseRankScoreDropLimit = limit;

        return this;
    }

    /// <summary>
    /// Return all computed rank features per hit.
    /// Useful for debugging; avoid in production (adds overhead).
    /// </summary>
    public RankingBuilder ListAllFeatures(bool list = true)
    {
        _listFeatures = list;

        return this;
    }

    /// <summary>Override a single rank property (advanced, profile-specific)</summary>
    public RankingBuilder Property(string key, object value)
    {
        _properties[key] = value;

        return this;
    }

    /// <summary>
    /// Vespa sort specification, for example <c>+year -[relevance]</c>.
    /// Use <see cref="SortingBuilder"/> for attribute and relevance keys.
    /// </summary>
    public RankingBuilder Sorting(string spec)
    {
        _sorting = spec;

        return this;
    }

    /// <summary>Enable soft timeout with optional factor (0.0-1.0)</summary>
    public RankingBuilder SoftTimeout(bool enable = true, double? factor = null)
    {
        _softTimeoutEnable = enable;
        _softTimeoutFactor = factor;

        return this;
    }

    /// <summary>Time reference for freshness ranking (epoch seconds)</summary>
    public RankingBuilder Freshness(string time)
    {
        _freshness = time;

        return this;
    }

    /// <summary>Cache the query between ranking phases</summary>
    public RankingBuilder QueryCache(bool enable = true)
    {
        _queryCache = enable;

        return this;
    }

    /// <summary>Hits keeping their rank score after first phase, per node. Prefer <see cref="TotalKeepRankCount"/>.</summary>
    public RankingBuilder KeepRankCount(int count)
    {
        _keepRankCount = count;

        return this;
    }

    /// <summary>Hits keeping their rank score after first phase, in total over the queried nodes</summary>
    public RankingBuilder TotalKeepRankCount(int count)
    {
        _totalKeepRankCount = count;

        return this;
    }

    /// <summary>Minimum first-phase score threshold</summary>
    public RankingBuilder RankScoreDropLimit(double limit)
    {
        _rankScoreDropLimit = limit;

        return this;
    }

    /// <summary>Global phase rerank count</summary>
    public RankingBuilder GlobalPhaseRerankCount(int count)
    {
        _globalPhaseRerankCount = count;

        return this;
    }

    /// <summary>Minimum rank score to remain a hit after global-phase reranking</summary>
    public RankingBuilder GlobalPhaseRankScoreDropLimit(double limit)
    {
        _globalPhaseRankScoreDropLimit = limit;

        return this;
    }

    /// <summary>
    /// Configure match-phase early termination. Omit <paramref name="direction"/>
    /// to use the server's configured direction.
    /// Prefer <paramref name="totalMaxHits"/> (over all content nodes) to the per-node
    /// <paramref name="maxHits"/>.
    /// </summary>
    public RankingBuilder MatchPhase(string attribute, long? maxHits = null, SortDirection? direction = null, long? totalMaxHits = null)
    {
        var ascending = direction?.IsAscending();
        _matchPhaseAttribute = attribute;
        _matchPhaseMaxHits = maxHits;
        _matchPhaseAscending = ascending;
        _matchPhaseTotalMaxHits = totalMaxHits;

        return this;
    }

    /// <summary>Configure match-phase diversity</summary>
    public RankingBuilder MatchPhaseDiversity(string attribute, int? minGroups = null)
    {
        _matchPhaseDiversityAttribute = attribute;
        _matchPhaseDiversityMinGroups = minGroups;

        return this;
    }

    /// <summary>Configure matching parameters (threads, termwise limit, approximate threshold)</summary>
    public RankingBuilder Matching(int? numThreadsPerSearch = null, int? minHitsPerThread = null, double? termwiseLimit = null, double? approximateThreshold = null)
    {
        _matchingNumThreadsPerSearch = numThreadsPerSearch;
        _matchingMinHitsPerThread = minHitsPerThread;
        _matchingTermwiseLimit = termwiseLimit;
        _matchingApproximateThreshold = approximateThreshold;

        return this;
    }

    /// <summary>Overrides approximate nearest-neighbor filtering and exploration for this request.</summary>
    /// <remarks>Set both filter-first parameters together. Omitted settings use Vespa's configured values.</remarks>
    public RankingBuilder NearestNeighborMatching(double? postFilterThreshold = null, double? filterFirstThreshold = null,
        double? filterFirstExploration = null, double? explorationSlack = null, double? targetHitsMaxAdjustmentFactor = null)
    {
        ValidateFraction(postFilterThreshold, nameof(postFilterThreshold));
        ValidateFraction(filterFirstThreshold, nameof(filterFirstThreshold));
        ValidateFraction(filterFirstExploration, nameof(filterFirstExploration));
        ValidateFraction(explorationSlack, nameof(explorationSlack));
        if (filterFirstThreshold.HasValue != filterFirstExploration.HasValue)
            throw new ArgumentException("Set the filter-first threshold and exploration together.",
                filterFirstThreshold.HasValue ? nameof(filterFirstThreshold) : nameof(filterFirstExploration));
        if (targetHitsMaxAdjustmentFactor is { } factor && (!double.IsFinite(factor) || factor < 1))
            throw new ArgumentOutOfRangeException(nameof(targetHitsMaxAdjustmentFactor), factor, "Use a finite factor of at least 1.");
        _matchingPostFilterThreshold = postFilterThreshold;
        _matchingFilterFirstThreshold = filterFirstThreshold;
        _matchingFilterFirstExploration = filterFirstExploration;
        _matchingExplorationSlack = explorationSlack;
        _matchingTargetHitsMaxAdjustmentFactor = targetHitsMaxAdjustmentFactor;

        return this;
    }

    /// <summary>Limits the time spent on each approximate nearest-neighbor search.</summary>
    /// <remarks>Requires Vespa 8.684.9 or later. Fractional milliseconds are rounded down.</remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="budget"/> is less than one millisecond.</exception>
    public RankingBuilder AnnTimeBudget(TimeSpan budget)
    {
        if (budget < TimeSpan.FromMilliseconds(1))
            throw new ArgumentOutOfRangeException(nameof(budget), budget, "Use a budget of at least one millisecond.");

        _matchingAnnTimeBudget = VespaQueryValues.ToMilliseconds(budget);

        return this;
    }

    /// <summary>Overrides the adaptive timeout for approximate nearest-neighbor search.</summary>
    /// <remarks>Requires Vespa 8.696.20 or later and soft timeout enabled on the server or request.</remarks>
    /// <param name="enable">Whether to enable the timeout.</param>
    /// <param name="factor">Fraction of the soft timeout allocated to ANN, from 0 to 1. Omit to use Vespa's default.</param>
    public RankingBuilder AnnTimeout(bool enable = true, double? factor = null)
    {
        ValidateFraction(factor, nameof(factor));
        _matchingAnnTimeoutEnable = enable;
        _matchingAnnTimeoutFactor = factor;

        return this;
    }

    /// <summary>Configures weakAnd term and score pruning using normalized document frequencies between 0 and 1.</summary>
    /// <remarks>Use <paramref name="allowDropAll"/> with an independent retrieval operator when results are required.</remarks>
    public RankingBuilder WeakAnd(double? stopwordLimit = null, double? adjustTarget = null, bool? allowDropAll = null)
    {
        _weakAnd = new(stopwordLimit, adjustTarget, allowDropAll);

        return this;
    }

    private static void ValidateFraction(double? value, string paramName)
    {
        if (value is { } fraction && !(fraction is >= 0 and <= 1))
            throw new ArgumentOutOfRangeException(paramName, "Use a value between 0 and 1.");
    }

    /// <summary>Use the language model for significance estimation</summary>
    public RankingBuilder SignificanceUseModel(bool enable = true)
    {
        _significanceUseModel = enable;

        return this;
    }

    /// <summary>Build the <see cref="RankingConfig"/></summary>
    public RankingConfig Build() => new()
    {
        Profile = _profile,
        Features = _features.Count > 0 ? _features : null,
        RerankCount = _rerankCount,
        TotalRerankCount = _totalRerankCount,
        SecondPhaseRankScoreDropLimit = _secondPhaseRankScoreDropLimit,
        ListFeatures = _listFeatures,
        Properties = _properties.Count > 0 ? _properties : null,
        Sorting = _sorting,
        SoftTimeoutEnable = _softTimeoutEnable,
        SoftTimeoutFactor = _softTimeoutFactor,
        Freshness = _freshness,
        QueryCache = _queryCache,
        KeepRankCount = _keepRankCount,
        TotalKeepRankCount = _totalKeepRankCount,
        RankScoreDropLimit = _rankScoreDropLimit,
        GlobalPhaseRerankCount = _globalPhaseRerankCount,
        GlobalPhaseRankScoreDropLimit = _globalPhaseRankScoreDropLimit,
        MatchPhaseAttribute = _matchPhaseAttribute,
        MatchPhaseMaxHits = _matchPhaseMaxHits,
        MatchPhaseTotalMaxHits = _matchPhaseTotalMaxHits,
        MatchPhaseAscending = _matchPhaseAscending,
        MatchPhaseDiversityAttribute = _matchPhaseDiversityAttribute,
        MatchPhaseDiversityMinGroups = _matchPhaseDiversityMinGroups,
        MatchingNumThreadsPerSearch = _matchingNumThreadsPerSearch,
        MatchingMinHitsPerThread = _matchingMinHitsPerThread,
        MatchingTermwiseLimit = _matchingTermwiseLimit,
        MatchingApproximateThreshold = _matchingApproximateThreshold,
        MatchingPostFilterThreshold = _matchingPostFilterThreshold,
        MatchingFilterFirstThreshold = _matchingFilterFirstThreshold,
        MatchingFilterFirstExploration = _matchingFilterFirstExploration,
        MatchingExplorationSlack = _matchingExplorationSlack,
        MatchingTargetHitsMaxAdjustmentFactor = _matchingTargetHitsMaxAdjustmentFactor,
        MatchingAnnTimeBudget = _matchingAnnTimeBudget,
        MatchingAnnTimeoutEnable = _matchingAnnTimeoutEnable,
        MatchingAnnTimeoutFactor = _matchingAnnTimeoutFactor,
        WeakAndStopwordLimit = _weakAnd?.StopwordLimit,
        WeakAndAdjustTarget = _weakAnd?.AdjustTarget,
        WeakAndAllowDropAll = _weakAnd?.AllowDropAll,
        SignificanceUseModel = _significanceUseModel,
    };

    public static implicit operator RankingConfig(RankingBuilder builder) => builder.Build();
}
