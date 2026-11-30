using Vespa.Models.Attributes;
using Vespa.Models.Schema;
using Vespa.Models.Tensors;
using Vespa.Schema;

namespace Vespa.NET.AgentFramework.Tests;

[VespaDocument(SchemaName)]
[VespaFieldSet("default", "title", "body")]
internal sealed record GeneratedArticleRanking
{
    internal const string SchemaName = "generated_article";
    internal const int EmbeddingDimensions = 768;
    internal const string FusionProfile = "unweighted_fusion";
    internal const string FusionReferenceProfile = "unweighted_fusion_reference";
    internal const string ExplicitVectorProfile = "explicit_vector";
    internal const string CompactSummary = "compact_article";

    [VespaField(Name = "title", IndexingMode = IndexingMode.SummaryIndex, EnableBm25 = true)]
    public string Title { get; init; } = "";

    [VespaField(Name = "body", IndexingMode = IndexingMode.SummaryIndex, EnableBm25 = true)]
    public string Body { get; init; } = "";

    [VespaField(Name = "embedding")]
    [VespaTensor("tensor<float>(x[768])", EnableIndex = true, DistanceMetric = DistanceMetric.Angular)]
    public VespaTensor? Embedding { get; init; }

    internal static string GenerateSchema(Version serverVersion)
    {
        var supportsTotalRerankCount = serverVersion >= new Version(8, 650, 16);
        var lexical = RankExpression.Reference("lexical_score");
        var semantic = RankExpression.Reference("semantic_score");
        var rrfSemantic = RankExpression.Reference("rrf_semantic_score");
        var hasSemantic = RankExpression.Reference("has_semantic_score");
        var vectorWeight = RankExpression.Query("vector_weight");
        var options = new ApplicationPackageOptions()
            .WithRankProfile<GeneratedArticleRanking>("vector_search", profile => profile
                .FirstPhase(profile.Closeness(article => article.Embedding))
                .MatchFeatures(RankExpression.Raw("distance(field,\n embedding)")))
            .WithRankProfile<GeneratedArticleRanking>("hybrid_normalized", profile => profile
                .Inherits("vector_search")
                .QueryInput("vector_weight", .5)
                .QueryInput("title_weight", 1)
                .Function("lexical_score",
                    RankExpression.Query("title_weight") * profile.Bm25(article => article.Title) + profile.Bm25(article => article.Body))
                .Function("semantic_distance", profile.Distance(article => article.Embedding))
                .Function("has_semantic_score", RankExpression.Raw("semantic_distance <= 3.141592653589793 + 1e-12"))
                .Function("semantic_score", RankExpression.Raw("if(has_semantic_score, cos(semantic_distance), -1)"))
                .Function("rrf_semantic_score", RankExpression.Raw("if(has_semantic_score, semantic_score, -2)"))
                .FirstPhase(RankExpression.Call("log", 1 + lexical) + profile.Closeness(article => article.Embedding))
                .GlobalPhase((1 - vectorWeight) * RankExpression.NormalizeLinear(lexical)
                    + vectorWeight * hasSemantic * RankExpression.NormalizeLinear(semantic), rerankCount: 200)
                .MatchFeatures(lexical, semantic, hasSemantic)
                .SummaryFeatures(lexical, RankExpression.Raw("bm25(\n title)")))
            .WithRankProfile<GeneratedArticleRanking>("hybrid_rrf", profile => profile
                .Inherits("hybrid_normalized")
                .QueryInput("rrf_k", 60)
                .GlobalPhase((1 - vectorWeight) * RescaleReciprocalRank(lexical)
                    + vectorWeight * hasSemantic * RescaleReciprocalRank(rrfSemantic), rerankCount: 200))
            .WithRankProfile<GeneratedArticleRanking>(FusionProfile, profile => profile
                .Inherits("hybrid_normalized")
                .GlobalPhase(RankExpression.ReciprocalRankFusion(lexical, semantic), rerankCount: 200))
            .WithRankProfile<GeneratedArticleRanking>(FusionReferenceProfile, profile => profile
                .Inherits("hybrid_normalized")
                .GlobalPhase(RankExpression.ReciprocalRank(lexical) + RankExpression.ReciprocalRank(semantic), rerankCount: 200))
            .WithRankProfile<GeneratedArticleRanking>(ExplicitVectorProfile, profile => profile
                .QueryInput("search_vector", TensorTypeSpec.Float().WithIndexedDimension("x", EmbeddingDimensions))
                .FirstPhase(profile.Closeness(article => article.Embedding))
                .SecondPhase(profile.Closeness(article => article.Embedding),
                    rerankCount: supportsTotalRerankCount ? null : 20, totalRerankCount: supportsTotalRerankCount ? 20 : null)
                .SummaryFeatures(profile.Distance(article => article.Embedding)))
            .WithDocumentSummary<GeneratedArticleRanking>(CompactSummary, summary => summary
                .Fields(article => article.Title)
                .IncludeDocumentId()
                .OmitSummaryFeatures());

        return VespaSchemaBuilder.GenerateSchema<GeneratedArticleRanking>(options);
    }

    private static RankExpression RescaleReciprocalRank(RankExpression feature) =>
        1 / (RankExpression.Query("rrf_k") + (RankExpression.Call("floor", .5 + 1 / RankExpression.ReciprocalRank(feature, 60)) - 60));
}
