namespace Vespa.Models.Schema;

internal sealed record RankFunctionModel(string Signature, string Expression);

internal sealed record RankQueryInput(string Name, string Type, double? DefaultValue = null);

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
    internal static readonly Version TotalRerankCountMinimumVersion = new(8, 650, 16);

    public string? MatchFeatures { get; init; }
    public string? SummaryFeatures { get; init; }
    public double? FirstPhaseRankScoreDropLimit { get; init; }
    public double? SecondPhaseRankScoreDropLimit { get; init; }
    public double? GlobalPhaseRankScoreDropLimit { get; init; }
}
