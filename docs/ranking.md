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
        .SecondPhase(RankExpression.Call("weighted_popularity", 2), totalRerankCount: 100)
        .MatchFeatures(profile.Distance(p => p.Embedding))
        .SummaryFeatures(profile.Bm25(p => p.Title)));

await client.Admin.DeploySchemaAsync<Product>(options);
```

Select the deployed profile with `WithRankProfile("hybrid")` on the search request. Use `GlobalPhase` with `RankExpression.NormalizeLinear`, `ReciprocalRank`, or `ReciprocalRankFusion` to combine features across reranked hits. Each takes rank features or named functions. `ReciprocalRank` accepts an optional numeric constant `k` and Vespa defaults it to 60. Use `RankExpression.Raw` for other native syntax such as tensor reductions. Use `VespaSchemaBuilder.GenerateSchema<Product>(options)` to inspect the schema before deployment. [Ranking expressions](https://docs.vespa.ai/en/reference/ranking/ranking-expressions.html) · [Phased ranking](https://docs.vespa.ai/en/ranking/phased-ranking.html)

`MatchFeatures` exports features computed during matching. `SummaryFeatures` exports features computed during summary fill. Use a named function to export a compound expression. Each call replaces the local list, and an empty call clears inherited features. [Match features](https://docs.vespa.ai/en/reference/schemas/schemas.html#match-features) · [Summary features](https://docs.vespa.ai/en/reference/schemas/schemas.html#summary-features)

`QueryInput` declares a scalar default or a named tensor input in the rank profile. To override a scalar for one request, use `request.WithParameter("input.query(vector_weight)", 0.5)`. To use a custom tensor name, declare `QueryInput("q", TensorTypeSpec.Float().WithIndexedDimension("x", 384))`, use `q` as the query tensor name in `NearestNeighbor`, and bind it with `WithQueryTensor("q", vector)`. The tensor type must agree with the document vector field. The schema generator also infers names such as `query_embedding` for vector fields. [Rank profile inputs](https://docs.vespa.ai/en/reference/schemas/schemas.html#inputs)

Use `SecondPhase(..., totalRerankCount: n)` to set the budget across the content nodes that serve a query. This requires Vespa 8.650.16 or later. Generated packages declare that minimum automatically. If you supply your own `services.xml`, declare the minimum there. Use `rerankCount: n` for a per-node budget, including on earlier servers. [Second-phase ranking](https://docs.vespa.ai/en/reference/schemas/schemas.html#second-phase)

Use `Inherits("default", "shared_functions")` to compose settings from multiple rank profiles. Give the parents compatible definitions. Use `RankScoreDropLimits(firstPhase: 0.1, globalPhase: 0.5)` to set score cutoffs in the schema. The cutoffs can also apply to expressions inherited from a parent. [Rank profiles](https://docs.vespa.ai/en/reference/schemas/schemas.html#rank-profile)

Persist a matching budget with `MatchPhase(p => p.Popularity, maxHits: 400, direction: SortDirection.Descending)`. Select a single-value numeric attribute with `FastSearch = true`. Use `KeepRankCount(250)` to specify how many first-phase scores Vespa keeps per content node. Both counts must be positive. [Match phase](https://docs.vespa.ai/en/reference/schemas/schemas.html#match-phase) · [First phase](https://docs.vespa.ai/en/reference/schemas/schemas.html#first-phase)

For budgets across content nodes, use `totalMaxHits:` in `MatchPhase` on Vespa 8.657.27 or later and `TotalKeepRankCount` on Vespa 8.650.16 or later. Generated packages declare the required minimum for the options you use. If you supply your own `services.xml`, declare the minimum there. [Package configuration](schema.md#minimum-server-version)

Use `profile.WeakAnd(stopwordLimit: 0.6, allowDropAll: true)` to let a hybrid query skip its lexical branch when every term is a stopword. Combine `weakAnd` with an independent retrieval operator such as `nearestNeighbor` in an OR expression. On a lexical-only query this setting can leave you with zero hits. Use the same named arguments on `RankingBuilder.WeakAnd` for one request. Set `allowDropAll: false` on the request to override an enabled profile. [WeakAnd settings](https://docs.vespa.ai/en/reference/schemas/schemas.html#weakand)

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
| `.NearestNeighborMatching(...)` | HNSW pre- and post-filtering, exploration, and candidate adjustment |
| `.AnnTimeBudget(TimeSpan)` | Time budget per approximate nearest-neighbor operator (Vespa 8.684.9+) |
| `.AnnTimeout(enable, factor)` | Adaptive timeout shared by approximate nearest-neighbor operators (Vespa 8.696.20+) |
| `.WeakAnd(...)` | Term and score pruning using normalized document frequencies from 0 to 1, with an optional `allowDropAll` override |

### Filtered nearest-neighbor queries

Use `NearestNeighborMatching` to override matching settings for a single approximate nearest-neighbor request. For example:

```csharp
var tuned = request.WithRanking(RankingBuilder.WithProfile("semantic")
    .NearestNeighborMatching(postFilterThreshold: 0.9, filterFirstThreshold: 0.4,
        filterFirstExploration: 0.03, explorationSlack: 0.1, targetHitsMaxAdjustmentFactor: 2));
```

Set `filterFirstThreshold` and `filterFirstExploration` together. Vespa sends both settings to the content nodes when it receives the threshold. Providing both values keeps the exploration setting explicit. Check recall and latency with representative filters before adopting a preset. [Matching parameters](https://docs.vespa.ai/en/reference/api/query.html#ranking-matching)

Use `.AnnTimeBudget(TimeSpan.FromMilliseconds(25))` to give each approximate nearest-neighbor operator up to 25 milliseconds. The builder requires at least one millisecond and rounds fractional milliseconds down. If an operator reaches its budget, Vespa returns the best candidates found so far without marking search coverage as degraded. Omit the call to leave the budget unset. [ANN time budget](https://docs.vespa.ai/en/reference/api/query.html#ranking.matching.anntimebudget)

Use `.AnnTimeout(factor: 0.5)` to give ANN half of the soft timeout calculated by Vespa. If the query has several ANN operators, Vespa divides that time between them. The adaptive timeout requires soft timeout to be enabled. When it fires, the response exposes `Root.Coverage.Degraded.AnnTimeout`. Omit the call to inherit Vespa's behavior. Vespa 8.709.26 and later enable the adaptive timeout by default with a factor of 0.9. [Adaptive ANN timeout](https://docs.vespa.ai/en/reference/api/query.html#ranking.matching.anntimeout.enable)
