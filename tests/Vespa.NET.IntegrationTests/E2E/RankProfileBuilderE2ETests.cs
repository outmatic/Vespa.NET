using Vespa.Documents;
using Vespa.IntegrationTests.Fixtures;
using Vespa.Models;
using Vespa.Models.Attributes;
using Vespa.Models.Schema;
using Vespa.Models.Tensors;
using Vespa.Query;
using Vespa.Schema;
using Vespa.Testcontainers;
using Xunit;

namespace Vespa.IntegrationTests.E2E;

[Trait("Category", "E2E")]
public sealed class RankProfileBuilderE2ETests
{
    [Fact]
    public async Task DeploySchema_ExecutesLexicalAndVectorFeaturesAndBothRerankingPhases()
    {
        if (!VespaFixture.IntegrationEnabled) return;

        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var token = deadline.Token;
        var queryTimeout = TimeSpan.FromSeconds(10);
        await using var container = new VespaContainer(VespaFixture.Image);
        await container.StartAsync(token);
        var client = container.CreateClient("test");
        var expectedVersion = Environment.GetEnvironmentVariable("VESPA_EXPECTED_VERSION");
        var supportsTotalBudgets = Version.TryParse(expectedVersion, out var version) && version >= new Version(8, 657, 27);
        var options = new ApplicationPackageOptions()
            .WithRankProfile<Article>("boost-functions", profile => profile
                .Function("boost", profile.Attribute(article => article.Popularity) * RankExpression.Reference("factor"), "factor"))
            .WithRankProfile<Article>("hybrid-score", profile => profile
                .Inherits("default", "boost-functions")
                .FirstPhase(profile.Bm25(article => article.Title) + profile.Closeness(article => article.Embedding)))
            .WithRankProfile<Article>("prune-common", profile => profile.Inherits("hybrid-score")
                .WeakAnd(stopwordLimit: .5, allowDropAll: true))
            .WithRankProfile<Article>("second", profile => profile.Inherits("hybrid-score")
                .SecondPhase(RankExpression.Call("boost", 2) + 10, rerankCount: 10))
            .WithRankProfile<Article>("bounded", profile => profile.Inherits("second")
                .MatchPhase(article => article.Popularity, maxHits: 20, direction: SortDirection.Descending)
                .KeepRankCount(20))
            .WithRankProfile<Article>("global", profile => profile.Inherits("second")
                .GlobalPhase(RankExpression.Raw("""
                    if (attribute(popularity_score) > 0,
                        boost(2) + 20,
                        0)
                    """), rerankCount: 10))
            .WithRankProfile<Article>("weighted", profile => profile.Inherits("default")
                .QueryInput("weight", 0.5)
                .QueryInput("small_weight", 1e-6)
                .WeakAnd(stopwordLimit: 1, adjustTarget: 1e-6)
                .FirstPhase(RankExpression.Query("weight") * profile.Attribute(article => article.Popularity)))
            .WithRankProfile<Article>("drop-first", profile => profile.Inherits("hybrid-score").RankScoreDropLimits(firstPhase: 100))
            .WithRankProfile<Article>("drop-second", profile => profile.Inherits("second").RankScoreDropLimits(secondPhase: 60))
            .WithRankProfile<Article>("drop-global", profile => profile.Inherits("global").RankScoreDropLimits(globalPhase: 70));
        if (supportsTotalBudgets)
            options = options.WithRankProfile<Article>("bounded-total", profile => profile.Inherits("second")
                .MatchPhase(article => article.Popularity, totalMaxHits: 20).TotalKeepRankCount(20));
        await client.Admin.DeploySchemaAsync<Article>(options, cancellationToken: token);

        while (!await client.IsReadyAsync(token))
            await Task.Delay(500, token);
        if (expectedVersion is not null)
            Assert.Equal(expectedVersion, await client.GetVersionAsync(token));

        const string term = "ranking";
        const string commonTerm = "commonplace";
        const string queryTensor = "query_vector_embedding";
        var embedding = VespaTensor.FromDenseValues([1f, 2f]);
        var put = await client.Documents.PutAsync("one", new Article
        {
            Title = term + " " + commonTerm,
            Popularity = 21,
            Embedding = embedding
        }, cancellationToken: token);
        Assert.True(put.IsSuccess);

        var lexical = YqlBuilder<Article>.Select().Where(w => w.Field(p => p.Title).Contains(term));
        var vector = YqlBuilder<Article>.Select().Where(w =>
            w.NearestNeighbor(p => p.Embedding, queryTensor, mode: NearestNeighborMode.Exact, totalTargetHits: 5));
        var hybrid = YqlBuilder<Article>.Select().Where(w => w.Rank(
            matching => matching.NearestNeighbor(p => p.Embedding, queryTensor, mode: NearestNeighborMode.Exact, totalTargetHits: 5),
            ranking => ranking.Field(p => p.Title).Contains(term)));

        var lexicalHit = await SearchForHitAsync(lexical.ToSearchRequest().WithRankProfile("hybrid-score"));
        var vectorHit = await SearchForHitAsync(VectorRequest(vector, "hybrid-score"));
        var hybridHit = await SearchForHitAsync(VectorRequest(hybrid, "hybrid-score"));
        Assert.True(lexicalHit.Relevance > 0);
        Assert.True(vectorHit.Relevance > 0);
        Assert.Equal(lexicalHit.Relevance + vectorHit.Relevance, hybridHit.Relevance, precision: 5);
        Assert.Equal(52.0, (await SearchForHitAsync(VectorRequest(hybrid, "second"))).Relevance);
        Assert.Equal(52.0, (await SearchForHitAsync(VectorRequest(hybrid, "bounded"))).Relevance);
        if (supportsTotalBudgets)
            Assert.Equal(52.0, (await SearchForHitAsync(VectorRequest(hybrid, "bounded-total"))).Relevance);
        Assert.Equal(62.0, (await SearchForHitAsync(VectorRequest(hybrid, "global"))).Relevance);
        Assert.Equal(10.5, (await SearchForHitAsync(VectorRequest(vector, "weighted"))).Relevance);
        var overrideWeight = VectorRequest(vector, "weighted").WithParameter("input.query(weight)", 2.0);
        Assert.Equal(42.0, (await SearchForHitAsync(overrideWeight)).Relevance);
        foreach (var profile in new[] { "drop-first", "drop-second", "drop-global" })
        {
            var result = await client.Search.SearchAsync<Article>(VectorRequest(hybrid, profile).WithTimeout(queryTimeout), cancellationToken: token);
            Assert.Empty(result.Root.Errors ?? []);
            Assert.True(result.Root.Coverage?.Full);
            Assert.Empty(result.Root.Children);
        }

        Assert.True((await client.Documents.PutAsync("excluded", new Article
        {
            Title = term + " " + commonTerm,
            Embedding = VespaTensor.FromDenseValues([9f, 10f])
        }, cancellationToken: token)).IsSuccess);
        var visibility = YqlBuilder<Article>.Select().Limit(0).ToSearchRequest().WithTimeout(queryTimeout);
        while ((await client.Search.SearchAsync<Article>(visibility, cancellationToken: token)).Root.Fields?.TotalCount != 2)
            await Task.Delay(250, token);

        var filtered = YqlBuilder<Article>.Select().Where(where =>
        {
            where.Field(p => p.Popularity).GreaterThan(0);
            where.NearestNeighbor(p => p.Embedding, queryTensor,
                mode: NearestNeighborMode.Approximate, totalTargetHits: 5);
        });
        var filterRequest = VectorRequest(filtered, "hybrid-score");
        var typed = filterRequest.WithRanking(RankingBuilder.WithProfile("hybrid-score")
            .NearestNeighborMatching(postFilterThreshold: .9, filterFirstThreshold: .7,
                filterFirstExploration: .03, explorationSlack: .1, targetHitsMaxAdjustmentFactor: 2));
        var native = filterRequest
            .WithParameter("ranking.matching.postFilterThreshold", .9)
            .WithParameter("ranking.matching.filterFirstThreshold", .7)
            .WithParameter("ranking.matching.filterFirstExploration", .03)
            .WithParameter("ranking.matching.explorationSlack", .1)
            .WithParameter("ranking.matching.targetHitsMaxAdjustmentFactor", 2);
        Assert.Equal((await SearchForHitAsync(native)).Relevance, (await SearchForHitAsync(typed)).Relevance);
        var postFilterOnly = filterRequest.WithRanking(RankingBuilder.WithProfile("hybrid-score")
            .NearestNeighborMatching(postFilterThreshold: .4));
        Assert.Equal("one", (await SearchForHitAsync(postFilterOnly)).Id);

        if (version is not null && version >= new Version(8, 684, 9))
        {
            var nativeBudget = filterRequest.WithParameter("ranking.matching.anntimebudget", "1000ms");
            var typedBudget = filterRequest.WithRanking(RankingBuilder.WithProfile("hybrid-score")
                .AnnTimeBudget(TimeSpan.FromSeconds(1)));
            Assert.Equal((await SearchForHitAsync(nativeBudget)).Relevance, (await SearchForHitAsync(typedBudget)).Relevance);
        }

        void CommonTerms(TypedYqlWhereClause<Article> where) => where.WeakAnd(weak => weak
            .Field(article => article.Title).Contains(term)
            .Field(article => article.Title).Contains(commonTerm));

        var weakAnd = YqlBuilder<Article>.Select().Where(CommonTerms);
        var profilePruned = VectorRequest(weakAnd, "prune-common");
        var requestPruned = profilePruned.WithRanking(RankingBuilder.WithProfile("hybrid-score")
            .WeakAnd(stopwordLimit: .5, allowDropAll: true));
        var retained = profilePruned.WithRanking(RankingBuilder.WithProfile("prune-common")
            .WeakAnd(allowDropAll: false));
        await AssertWeakAndHitsAsync(profilePruned, 0);
        await AssertWeakAndHitsAsync(requestPruned, 0);
        await AssertWeakAndHitsAsync(retained, 2);

        var withVectorFallback = YqlBuilder<Article>.Select().Where(where => where.AnyOf(CommonTerms,
            nearest => nearest.NearestNeighbor(article => article.Embedding, queryTensor,
                mode: NearestNeighborMode.Exact, distanceThreshold: 0.1, totalTargetHits: 1)));
        Assert.Equal("one", (await SearchForHitAsync(VectorRequest(withVectorFallback, "prune-common"))).Id);

        async Task AssertWeakAndHitsAsync(VespaSearchRequest request, int expected)
        {
            var result = await client.Search.SearchAsync<Article>(request.WithTimeout(queryTimeout),
                cancellationToken: token);
            Assert.Empty(result.Root.Errors ?? []);
            Assert.True(result.Root.Coverage?.Full);
            Assert.Equal(expected, result.Root.Children.Count);
        }

        VespaSearchRequest VectorRequest(YqlBuilder<Article> query, string profile) =>
            query.ToSearchRequest().WithRankProfile(profile).WithQueryTensor(queryTensor, embedding);

        async Task<SearchHit<Article>> SearchForHitAsync(VespaSearchRequest request)
        {
            var timedRequest = request.WithTimeout(queryTimeout);
            while (true)
            {
                var result = await client.Search.SearchAsync<Article>(timedRequest, cancellationToken: token);
                Assert.Empty(result.Root.Errors ?? []);
                if (result.Root.Children.Count > 0)
                {
                    var hit = Assert.Single(result.Root.Children);
                    Assert.Equal("one", hit.Id);

                    return hit;
                }

                await Task.Delay(500, token);
            }
        }
    }

    [VespaDocument("ranked_article", Namespace = "test")]
    private sealed record Article
    {
        [VespaField(Name = "article_title", IndexingMode = IndexingMode.SummaryIndex, EnableBm25 = true)]
        public string Title { get; init; } = "";

        [VespaField(Name = "popularity_score", FastSearch = true)]
        public double Popularity { get; init; }

        [VespaField(Name = "vector_embedding")]
        [VespaTensor("tensor<float>(x[2])", EnableIndex = true, DistanceMetric = DistanceMetric.Euclidean)]
        public VespaTensor? Embedding { get; init; }
    }
}
