# Ranking DSL

Vespa.NET provides a fluent `RankingBuilder` for constructing `RankingConfig` objects — profiles, features, match-phase, soft timeout, diversity, and more.

---

## Builder

```csharp
using Vespa.Query;

var ranking = RankingBuilder
    .WithProfile("semantic")
    .Feature("query(threshold)", 0.8)
    .Feature("query(embedding)", queryEmbedding)
    .RerankCount(200)
    .SoftTimeout(enable: true, factor: 0.7)
    .MatchPhase("popularity", maxHits: 10000)
    .MatchPhaseDiversity("category", minGroups: 5)
    .GlobalPhaseRerankCount(100)
    .Matching(numThreadsPerSearch: 4);

var request = new VespaSearchRequest { Yql = yql }.WithRanking(ranking);
```

## Sort specification

Use `SortingBuilder` to set `ranking.sorting` independently of the YQL. Put the primary key first and append tie-breakers in order. The model selectors resolve the attribute names from the same mappings as `YqlBuilder`.

```csharp
var sorting = new SortingBuilder()
    .OrderBy<Product>(p => p.Price)
    .OrderBy<Product>(p => p.ProductId, SortDirection.Descending);

var request = new VespaSearchRequest { Yql = yql }
    .WithRanking(RankingBuilder.WithProfile("unranked").Sorting(sorting.Build()));
```

Sort keys use ascending order by default. Use `OrderByRelevance()` to sort by rank score, highest first by default. Pass functions such as `uca(...)` as a native expression to `RankingBuilder.Sorting(string)`. Vespa applies the YQL `order by` when both forms are present. [Sort grammar](https://docs.vespa.ai/en/reference/querying/sorting-language.html) · [YQL order by](https://docs.vespa.ai/en/reference/querying/yql.html#order-by)

---

## Code-First Rank Profiles

Define rank profiles directly on your model with `[VespaRankProfile]`:

```csharp
[VespaDocument("product")]
[VespaRankProfile("semantic",
    Inherits = "default",
    FirstPhase = "closeness(field, embedding)",
    SecondPhase = "closeness(field, embedding) * attribute(popularity)",
    SecondPhaseRerankCount = 200)]
[VespaRankFunction("freshness", "now - attribute(timestamp)", Profile = "semantic")]
public record Product { ... }
```

Declare one `[VespaRankFunction(signature, expression)]` per function. Set `Profile` to target a named profile. If you omit it, there must be exactly one profile, counting the `default` profile that the schema generator can add for tensor inputs.

### Build a rank profile at runtime

Use `WithRankProfile<T>` when the formula depends on application configuration or when you want field references checked by C#. For BM25, set `EnableBm25 = true` on the indexed string field's `[VespaField]` attribute. In this example, `Popularity` is an attribute field.

```csharp
using Vespa.Models.Schema;
using Vespa.Schema;

var options = new ApplicationPackageOptions()
    .WithRankProfile<Product>("hybrid", profile => profile
        .Inherits("default")
        .QueryInput("vector_weight", defaultValue: 0.3)
        .FirstPhase(0.7 * profile.Bm25(p => p.Title) + RankExpression.Query("vector_weight") * profile.Closeness(p => p.Embedding))
        .Function("weighted_popularity", profile.Attribute(p => p.Popularity) * RankExpression.Reference("weight"), "weight")
        .SecondPhase(RankExpression.Call("weighted_popularity", 2), rerankCount: 100)
        .MatchFeatures(profile.Distance(p => p.Embedding))
        .SummaryFeatures(profile.Bm25(p => p.Title)));

await client.Admin.DeploySchemaAsync<Product>(options);
```

Select the deployed profile with `WithRankProfile("hybrid")` on the search request. Use `GlobalPhase` with `RankExpression.NormalizeLinear`, `ReciprocalRank`, or `ReciprocalRankFusion` to combine features across reranked hits. Each takes rank features or named functions. `ReciprocalRank` accepts an optional numeric constant `k` and Vespa defaults it to 60. Use `RankExpression.Raw` for other native syntax such as tensor reductions. Use `VespaSchemaBuilder.GenerateSchema<Product>(options)` to inspect the schema before deployment. [Ranking expressions](https://docs.vespa.ai/en/reference/ranking/ranking-expressions.html) · [Phased ranking](https://docs.vespa.ai/en/ranking/phased-ranking.html)

`MatchFeatures` exports features computed during matching. `SummaryFeatures` exports features computed during summary fill. Use a named function to export a compound expression. Each call replaces the local list, and an empty call clears inherited features. [Match features](https://docs.vespa.ai/en/reference/schemas/schemas.html#match-features) · [Summary features](https://docs.vespa.ai/en/reference/schemas/schemas.html#summary-features)

`QueryInput` declares a scalar default in the rank profile. To override it for one request, use `request.WithParameter("input.query(vector_weight)", 0.5)`. The schema generator reserves names such as `query_embedding` for the corresponding tensor fields. [Rank profile inputs](https://docs.vespa.ai/en/reference/schemas/schemas.html#inputs)

### Rank Profile Options

| Property | Description |
|---|---|
| `Name` | Profile name |
| `Inherits` | Parent profile to inherit from |
| `FirstPhase` | First-phase ranking expression |
| `SecondPhase` | Second-phase ranking expression |
| `SecondPhaseRerankCount` | Number of documents to re-rank in second phase |
| `GlobalPhase` | Global-phase ranking expression |
| `GlobalPhaseRerankCount` | Number of documents to re-rank in global phase |
| `SummaryFeatures` | Features included in search results |
| `DiversityAttribute` | Attribute field for result diversity |
| `DiversityMinGroups` | Minimum number of diverse groups |

---

## RankingBuilder Methods

| Method | What It Configures |
|---|---|
| `.WithProfile(name)` | Ranking profile name |
| `.Feature(name, value)` | Query feature (tensor or scalar) |
| `.RerankCount(n)` | Second-phase rerank count per node (`ranking.secondPhase.rerankCount`) |
| `.TotalRerankCount(n)` | Second-phase rerank count over all content nodes (preferred) |
| `.SecondPhaseRankScoreDropLimit(x)` | Second-phase score drop limit |
| `.KeepRankCount(n)` / `.TotalKeepRankCount(n)` | Hits keeping their rank score after first phase |
| `.SoftTimeout(enable, factor)` | Soft timeout with coverage factor |
| `.MatchPhase(field, maxHits, direction, totalMaxHits)` | Match-phase early termination. Prefer `totalMaxHits` and omit `direction` to use Vespa's configured order. |
| `.MatchPhaseDiversity(field, minGroups)` | Diversity on match-phase |
| `.GlobalPhaseRerankCount(n)` | Global-phase rerank count |
| `.GlobalPhaseRankScoreDropLimit(x)` | Global-phase score drop limit |
| `.Matching(numThreadsPerSearch)` | Matching thread configuration |
