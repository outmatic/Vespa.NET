using System.Linq.Expressions;
using System.Text;
using Vespa.Models.Attributes;

namespace Vespa.Query;

/// <summary>
/// Fluent builder for YQL query strings
/// </summary>
public sealed class YqlBuilder
{
    private string _select = "*";
    private string? _from;
    private YqlWhereClause? _where;
    private readonly List<(string Field, bool Ascending)> _orderByClauses = [];
    private int? _limit;
    private int? _offset;
    private GroupingBuilder? _grouping;

    private YqlBuilder() { }

    internal static YqlBuilder Create(string select, string? from = null) =>
        new() { _select = select, _from = from };

    public static YqlBuilder Select(string fields = "*")
    {
        foreach (var token in fields.Split(','))
        {
            var trimmed = token.Trim();
            if (trimmed != "*")
                YqlIdentifier.Validate(trimmed, nameof(fields));
        }
        var builder = new YqlBuilder { _select = fields };

        return builder;
    }

    public YqlBuilder From(string documentType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentType);
        var value = documentType.Trim();
        if (value != "sources *")
        {
            var body = value.StartsWith("sources ", StringComparison.Ordinal) ? value["sources ".Length..] : value;
            foreach (var token in body.Split(','))
                YqlIdentifier.Validate(token.Trim(), nameof(documentType));
        }
        _from = value;

        return this;
    }

    /// <summary>
    /// Set the document type by reading <c>[VespaDocument]</c> on <typeparamref name="T"/>
    /// and returns a typed builder so that <c>Where</c> lambdas can omit the type argument
    /// when resolving field names via expressions.
    /// </summary>
    public YqlBuilder<T> From<T>() where T : class
    {
        _from = VespaDocumentMeta.For<T>().DocumentType;

        return new YqlBuilder<T>(this);
    }

    public YqlBuilder Where(Action<YqlWhereClause> configure)
    {
        _where = new YqlWhereClause();
        configure(_where);

        return this;
    }

    public YqlBuilder OrderBy(string field, SortDirection direction = SortDirection.Ascending)
    {
        _orderByClauses.Add((YqlIdentifier.Validate(field, nameof(field)), direction.IsAscending()));

        return this;
    }

    /// <summary>
    /// Order by a raw YQL order-by expression, e.g. an annotated field like
    /// <c>{"function":"uca","locale":"en_US"}name</c>. The expression is embedded
    /// verbatim — do not pass unvalidated end-user input.
    /// </summary>
    public YqlBuilder OrderByRaw(string expression, SortDirection direction = SortDirection.Ascending)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        _orderByClauses.Add((expression, direction.IsAscending()));

        return this;
    }

    /// <summary>
    /// Sets the page size. In the generated YQL the <c>limit</c> keyword is a cap on
    /// the total result-set index, so <see cref="Build()"/> emits
    /// <c>limit (limit + offset)</c> when an offset is set — both <c>Build()</c> and
    /// <c>ToSearchRequest()</c> (which maps to <c>hits</c>/<c>offset</c>) return the same page.
    /// </summary>
    public YqlBuilder Limit(int limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        _limit = limit;

        return this;
    }

    public YqlBuilder Offset(int offset)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        _offset = offset;

        return this;
    }

    /// <summary>Append a grouping expression (pipe syntax: <c>| all(group(...)...)</c>)</summary>
    public YqlBuilder GroupBy(GroupingBuilder grouping)
    {
        _grouping = grouping;

        return this;
    }

    /// <summary>Build the final YQL string.</summary>
    public string Build() => Build(includeLimitOffset: true);

    internal string Build(bool includeLimitOffset)
    {
        var sb = new StringBuilder();
        sb.Append("select ");
        sb.Append(_select);
        sb.Append(" from ");
        sb.Append(_from ?? "sources *");

        sb.Append(" where ");
        sb.Append(_where is not null ? _where.Build() : "true");

        if (_orderByClauses.Count > 0)
        {
            sb.Append(" order by ");
            for (var i = 0; i < _orderByClauses.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                var (field, ascending) = _orderByClauses[i];
                sb.Append(field);
                sb.Append(ascending ? " asc" : " desc");
            }
        }

        if (includeLimitOffset && _limit.HasValue)
        {
            // YQL's limit caps the total result-set index (not the page size):
            // "limit L offset O" returns rows [O, L) — so a page of _limit rows
            // starting at _offset needs limit = _limit + _offset.
            sb.Append(" limit ");
            sb.Append(_limit.Value + (_offset ?? 0));
        }

        if (includeLimitOffset && _offset.HasValue)
        {
            sb.Append(" offset ");
            sb.Append(_offset.Value);
        }

        if (_grouping is not null)
        {
            sb.Append(" | ");
            sb.Append(_grouping.Build());
        }

        return sb.ToString();
    }

    internal int? GetLimit() => _limit;
    internal int? GetOffset() => _offset;
    internal string? GetUserQueryText() => _where?.UserQueryText;

    public override string ToString() => Build();
}

/// <summary>
/// Typed variant of <see cref="YqlBuilder"/> returned by <c>From&lt;T&gt;()</c>
/// or created directly via <c>YqlBuilder&lt;T&gt;.Select(...)</c>.
/// Allows lambda-based field resolution without repeating the type argument:
/// <code>
/// // entry point 1 — typed select + auto-inferred From:
/// YqlBuilder&lt;Product&gt;.Select(p => p.Price, p => p.Name).Where(...)
///
/// // entry point 2 — untyped select, typed From:
/// YqlBuilder.Select("*").From&lt;Product&gt;().Where(w => w.Field(p => p.Price).LessThan(100))
/// </code>
/// </summary>
public sealed class YqlBuilder<T> where T : class
{
    private readonly YqlBuilder _inner;

    internal YqlBuilder(YqlBuilder inner) => _inner = inner;

    // ── Static entry point ────────────────────────────────────────────────────

    /// <summary>
    /// Creates a fully-typed query builder selecting the specified fields.
    /// The document type is inferred from <c>[VespaDocument]</c> on <typeparamref name="T"/>.
    /// Pass no arguments (or call <c>Select()</c>) to select all fields (<c>*</c>).
    /// </summary>
    /// <example>
    /// <code>
    /// var yql = YqlBuilder&lt;Product&gt;
    ///     .Select(p => p.Price, p => p.Name)
    ///     .Where(w => w.Field(p => p.Price).LessThan(100))
    ///     .Build();
    /// // → select price, name from product where price &lt; 100
    /// </code>
    /// </example>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1000:Do not declare static members on generic types",
        Justification = "YqlBuilder<T>.Select(...) is the intended fluent entry point of the typed YQL DSL.")]
    public static YqlBuilder<T> Select(params Expression<Func<T, object?>>[] fields)
    {
        var fieldList = fields.Length == 0 ? "*" : string.Join(", ", fields.Select(VespaDocumentMeta.FieldName));
        var (docType, _) = VespaDocumentMeta.For<T>();

        return new YqlBuilder<T>(YqlBuilder.Create(fieldList, docType));
    }

    // ── Instance methods ──────────────────────────────────────────────────────

    /// <summary>
    /// Filter with a typed WHERE clause — field names are resolved from
    /// <c>[VespaField]</c> attributes via lambda expressions, no explicit type argument needed.
    /// </summary>
    public YqlBuilder<T> Where(Action<TypedYqlWhereClause<T>> configure)
    {
        _inner.Where(w => configure(new TypedYqlWhereClause<T>(w)));

        return this;
    }

    public YqlBuilder<T> OrderBy(string field, SortDirection direction = SortDirection.Ascending)
    {
        _inner.OrderBy(field, direction);

        return this;
    }

    public YqlBuilder<T> OrderBy(Expression<Func<T, object?>> selector, SortDirection direction = SortDirection.Ascending)
    {
        _inner.OrderBy(VespaDocumentMeta.FieldName(selector), direction);

        return this;
    }

    public YqlBuilder<T> Limit(int limit)
    {
        _inner.Limit(limit);

        return this;
    }

    public YqlBuilder<T> Offset(int offset)
    {
        _inner.Offset(offset);

        return this;
    }

    public YqlBuilder<T> GroupBy(GroupingBuilder grouping)
    {
        _inner.GroupBy(grouping);

        return this;
    }

    internal YqlBuilder Inner => _inner;

    public string Build() => _inner.Build();
    public override string ToString() => _inner.ToString();
}
