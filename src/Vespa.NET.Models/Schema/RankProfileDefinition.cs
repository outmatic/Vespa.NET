namespace Vespa.Models.Schema;

internal sealed record RankFunctionModel(string Signature, string Expression);

internal sealed record RankQueryInput(string Name, string Type, double? DefaultValue = null);

internal sealed record RankMatchPhase(string Attribute, int MaxHits, bool IsTotal, bool? Ascending);

internal sealed record RankKeepCount(int Count, bool IsTotal);

internal sealed record RankProfileDefinition(
    string Name,
    string? Inherits,
    string? FirstPhase,
    string? SecondPhase,
    int SecondPhaseRerankCount,
    int SecondPhaseTotalRerankCount,
    string? GlobalPhase,
    int GlobalPhaseRerankCount,
    IReadOnlyList<RankFunctionModel> Functions,
    IReadOnlyList<RankQueryInput> QueryInputs)
{
    private static readonly Version TotalRankCountMinimumVersion = new(8, 650, 16);
    private static readonly Version TotalMatchPhaseMinimumVersion = new(8, 657, 27);

    public string? MatchFeatures { get; init; }
    public string? SummaryFeatures { get; init; }
    public RankMatchPhase? MatchPhase { get; init; }
    public RankKeepCount? KeepRankCount { get; init; }
    public double? FirstPhaseRankScoreDropLimit { get; init; }
    public double? SecondPhaseRankScoreDropLimit { get; init; }
    public double? GlobalPhaseRankScoreDropLimit { get; init; }

    internal Version? MinimumRequiredVespaVersion => MatchPhase is { IsTotal: true }
        ? TotalMatchPhaseMinimumVersion
        : SecondPhaseTotalRerankCount > 0 || KeepRankCount is { IsTotal: true } ? TotalRankCountMinimumVersion : null;
}
