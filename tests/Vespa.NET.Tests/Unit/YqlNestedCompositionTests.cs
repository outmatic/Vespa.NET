using Vespa.Models.Attributes;
using Vespa.Query;
using Xunit;

namespace Vespa.Tests.Unit;

public sealed class YqlNestedCompositionTests
{
    [Fact]
    public void Indexers_PreserveFieldMappingEscapingAndNestedChaining()
    {
        var typed = YqlBuilder<CatalogItem>.Select()
            .Where(w => w[item => item.Category].Contains("a\"b")["price"].LessThan(30)
                .Or(group => group[item => item.Price].GreaterThan(100)))
            .Build();
        var untyped = YqlBuilder.Select().From("catalog")
            .Where(w => w["category_name"].Contains("a\"b").Field("price").LessThan(30)
                .Or(group => group["price"].GreaterThan(100)))
            .Build();

        Assert.Equal("""select * from catalog where (category_name contains "a\"b" and price < 30) or price > 100""", typed);
        Assert.Equal(typed, untyped);
    }

    [Fact]
    public void FieldIndexers_RejectInvalidIdentifiers()
    {
        Assert.Throws<ArgumentException>(() => YqlBuilder.Select().From("catalog").Where(w => w["bad name"].EqualTo(1)));
        Assert.Throws<ArgumentException>(() => YqlBuilder<CatalogItem>.Select().Where(w => w["bad name"].EqualTo(1)));
    }

    [Fact]
    public void TypedFieldPredicates_KeepTheModelThroughChaining()
    {
        var yql = YqlBuilder<CatalogItem>.Select()
            .Where(where => where.Field(item => item.Category).Contains("books")
                .Field("price").LessThan(30)
                .Field(item => item.Price).GreaterThan(10)
                .Or(group => group.And(branch => branch.Field(item => item.Category).Contains("music")
                    .Field(item => item.Price).LessThan(20))))
            .Build();

        Assert.Equal(
            """select * from catalog where (category_name contains "books" and price < 30 and price > 10) or (category_name contains "music" and price < 20)""",
            yql);
    }

    [Fact]
    public void TypedNestedCallbacks_PreserveMappedFieldsEscapingAndUserQueryBinding()
    {
        const string userText = "one \"quoted\" term";
        var request = YqlBuilder<CatalogItem>.Select()
            .Where(where => where.And(group => group.AnyOf(
                first => first.Rank(
                    match => match.Or(term => term.Field(item => item.Category).Contains("a\"b\\c")),
                    ranking => ranking.WeakAnd(weak => weak.Field(item => item.Category).Contains("ranking"), totalTargetHits: 7)),
                second => second.Not(not => not.NonEmpty(nonEmpty => nonEmpty.UserQuery(userText))))))
            .ToSearchRequest();

        Assert.Equal(
            """select * from catalog where rank(category_name contains "a\"b\\c", ({totalTargetHits:7}weakAnd(category_name contains "ranking"))) or !(nonEmpty(userQuery()))""",
            request.Yql);
        Assert.Equal(userText, request.ModelQueryString);
        Assert.DoesNotContain(userText, request.Yql);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TypedSingleCallback_PreservesMutationOfExistingClause(bool useRank)
    {
        var calls = 0;
        var request = YqlBuilder<CatalogItem>.Select()
            .Where(where =>
            {
                where.UserQuery("initial text");
                Action<TypedYqlWhereClause<CatalogItem>> configure = clause =>
                {
                    calls++;
                    clause.UserQuery("replacement text");
                    clause.Field(item => item.Price).GreaterThan(10);
                };
                if (useRank)
                    where.Rank(configure);
                else
                    where.AnyOf(configure);
            })
            .ToSearchRequest();

        Assert.Equal("select * from catalog where userQuery() and userQuery() and price > 10", request.Yql);
        Assert.Equal("replacement text", request.ModelQueryString);
        Assert.Equal(1, calls);
    }

    [VespaDocument("catalog")]
    private sealed record CatalogItem(
        [property: VespaField(Name = "category_name")] string Category,
        [property: VespaField(Name = "price")] double Price);
}
