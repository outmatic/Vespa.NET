namespace Vespa.Query;

/// <summary>
/// Intermediate builder returned by <see cref="YqlWhereClause.Field"/>
/// </summary>
public sealed class YqlFieldClause(string fieldName, YqlWhereClause parent)
    : YqlFieldClause<YqlWhereClause>(fieldName, parent, parent);

/// <summary>Builds a field predicate and returns the surrounding clause.</summary>
/// <typeparam name="TClause">The surrounding typed or untyped clause.</typeparam>
public class YqlFieldClause<TClause>
{
    private readonly string _fieldName;
    private readonly YqlWhereClause _inner;
    private readonly TClause _parent;

    internal YqlFieldClause(string fieldName, YqlWhereClause inner, TClause parent)
    {
        _fieldName = fieldName;
        _inner = inner;
        _parent = parent;
    }

    private TClause Add(YqlPredicate predicate)
    {
        _inner.AddPredicate(predicate);

        return _parent;
    }

    public TClause Contains(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);

        return Add(new YqlPredicate.Contains(_fieldName, value));
    }

    /// <summary>Matches a term with the specified Vespa annotations.</summary>
    /// <param name="value">The term to match.</param>
    /// <param name="annotations">The annotations to apply to this term.</param>
    public TClause ContainsAnnotated(string value, YqlTermAnnotations annotations)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        ArgumentNullException.ThrowIfNull(annotations);

        return Add(new YqlPredicate.Contains(_fieldName, value, annotations));
    }

    /// <summary>
    /// <c>field contains text("value")</c> — linguistics-based text matching with tokenization and stemming.
    /// </summary>
    /// <param name="value">The text to match.</param>
    /// <param name="language">Optional RFC 3066 language code annotation (<c>{language: "…"}</c>).</param>
    public TClause Text(string value, string? language = null)
        => Add(new YqlPredicate.Text(_fieldName, value, language));

    public TClause Matches(string regex)
        => Add(new YqlPredicate.Matches(_fieldName, regex));

    public TClause GreaterThan(object value)
        => Add(new YqlPredicate.Comparison(_fieldName, ">", value));

    public TClause LessThan(object value)
        => Add(new YqlPredicate.Comparison(_fieldName, "<", value));

    public TClause GreaterOrEqual(object value)
        => Add(new YqlPredicate.Comparison(_fieldName, ">=", value));

    public TClause LessOrEqual(object value)
        => Add(new YqlPredicate.Comparison(_fieldName, "<=", value));

    public TClause EqualTo(object value)
    {
        // YQL's = operator is defined for numeric and boolean values only;
        // field = "x" is a parse error on the server.
        if (value is string)
            throw new NotSupportedException(
                "YQL's = operator does not accept strings — use Contains(...) for text matching or In(...) for exact membership.");

        return Add(new YqlPredicate.Comparison(_fieldName, "=", value));
    }

    public TClause Range(object from, object to, int? hitLimit = null, string? bounds = null)
        => Add(new YqlPredicate.Range(_fieldName, from, to, hitLimit, bounds));

    /// <summary>
    /// <c>field in ("a", "b")</c> — matches documents whose field value is one of the given values.
    /// <para>
    /// Supported for attribute or index fields of type <c>byte</c>, <c>int</c>, <c>long</c>
    /// or <c>string</c>. String fields must have <c>match: word</c> or <c>match: exact</c> —
    /// with the default <c>match: text</c> the field contents are tokenized at indexing time
    /// while <c>in</c> values are not, causing recall issues.
    /// </para>
    /// </summary>
    public TClause In(params object[] values)
    {
        if (values.Length == 0)
            throw new ArgumentException("in requires at least one value — 'field in ()' is invalid YQL.", nameof(values));

        return Add(new YqlPredicate.In(_fieldName, values));
    }

    /// <summary>
    /// <c>field in (@param)</c> — set membership with parameter substitution.
    /// Pass the comma-separated values as a request parameter at query time
    /// (e.g. <c>request.WithParameter("param", "10,20,30")</c>). Recommended over
    /// inline values for large sets: faster query parsing, no YQL quoting.
    /// </summary>
    public TClause InParameter(string paramName)
    {
        YqlIdentifier.Validate(paramName, nameof(paramName));

        return Add(new YqlPredicate.InParameter(_fieldName, paramName));
    }

    /// <summary>
    /// <c>field contains phrase("word1", "word2")</c> — ordered phrase match.
    /// </summary>
    public TClause Phrase(params string[] terms)
        => Add(new YqlPredicate.Phrase(_fieldName, terms));

    /// <summary>
    /// <c>field contains fuzzy("term")</c> — approximate / fuzzy string match.
    /// </summary>
    /// <param name="term">The term to match approximately.</param>
    /// <param name="maxEditDistance">Max Levenshtein distance (default: 2).</param>
    /// <param name="prefixLength">Number of leading characters that must match exactly (default: 0).</param>
    public TClause Fuzzy(string term, int? maxEditDistance = null, int? prefixLength = null)
        => Add(new YqlPredicate.Fuzzy(_fieldName, term, maxEditDistance, prefixLength));

    /// <summary>
    /// <c>field contains near("t1", "t2", !"t3")</c> — terms within <paramref name="distance"/>
    /// positions, any order. Terms in <paramref name="excludedTerms"/> are emitted negated
    /// (<c>!"term"</c>): documents match only when those terms do not occur within the
    /// exclusion zone (default <c>(distance+1)/2</c>, override with <paramref name="exclusionDistance"/>).
    /// </summary>
    public TClause Near(string[] terms, int? distance = null, string[]? excludedTerms = null, int? exclusionDistance = null)
        => Add(new YqlPredicate.Near(_fieldName, terms, distance, excludedTerms, exclusionDistance));

    /// <summary>
    /// <c>field contains onear("t1", "t2", !"t3")</c> — ordered near; positive terms must
    /// appear in query sequence. See <see cref="Near"/> for the negated-term semantics.
    /// </summary>
    public TClause ONear(string[] terms, int? distance = null, string[]? excludedTerms = null, int? exclusionDistance = null)
        => Add(new YqlPredicate.Near(_fieldName, terms, distance, excludedTerms, exclusionDistance, ordered: true));

    /// <summary>
    /// <c>field contains equiv("t1", "t2")</c> — treats terms as synonyms; ranks as a single term.
    /// </summary>
    public TClause Equiv(params string[] terms)
        => Add(new YqlPredicate.Equiv(_fieldName, terms));

    /// <summary>
    /// <c>field contains sameElement(...)</c> — conditions must match within the same
    /// struct element or array element.
    /// </summary>
    /// <param name="configure">Builds the conditions that must match in the same element.</param>
    /// <param name="elementFilter">
    /// Optional element indices: <c>{elementFilter:[…]}sameElement(…)</c> restricts
    /// matching to those positions in the array field.
    /// </param>
    public TClause SameElement(Action<SameElementClause> configure, int[]? elementFilter = null)
    {
        var clause = new SameElementClause();
        configure(clause);

        return Add(new YqlPredicate.SameElement(_fieldName, clause.GetPredicates(), elementFilter));
    }

    /// <summary>
    /// <c>field contains uri("value")</c> — URL component matching.
    /// </summary>
    [Obsolete("The Vespa uri field type (and the uri query operator) is deprecated upstream.")]
    public TClause Uri(string value, bool? startAnchor = null, bool? endAnchor = null)
        => Add(new YqlPredicate.Uri(_fieldName, value, startAnchor, endAnchor));
}
