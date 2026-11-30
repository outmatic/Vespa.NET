using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using Vespa.Documents;
using Vespa.Models;
using Vespa.Models.Schema;

namespace Vespa.Schema;

/// <summary>Defines a document summary for a generated Vespa schema.</summary>
public sealed class DocumentSummaryBuilder<[DynamicallyAccessedMembers(DocumentFieldSelector.ModelMembers)] T> where T : class
{
    private string? _inherits;
    private string[] _fields = [];
    private bool _includeDocumentId;
    private bool _omitSummaryFeatures;

    internal DocumentSummaryBuilder() { }

    /// <summary>Inherits the fields of the named document summary.</summary>
    public DocumentSummaryBuilder<T> Inherits(string summary)
    {
        _inherits = ValidateName(summary, nameof(summary));

        return this;
    }

    /// <summary>Sets the fields using direct model properties and their mapped Vespa names.</summary>
    public DocumentSummaryBuilder<T> Fields(params Expression<Func<T, object?>>[] fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        _fields = fields.Select(field =>
        {
            ArgumentNullException.ThrowIfNull(field, nameof(fields));
            return ValidateName(DocumentFieldSelector.FieldName(field), nameof(fields));
        }).Distinct(StringComparer.Ordinal).ToArray();

        return this;
    }

    /// <summary>Includes the built-in document ID so Vespa can return it with each hit.</summary>
    public DocumentSummaryBuilder<T> IncludeDocumentId(bool include = true)
    {
        _includeDocumentId = include;

        return this;
    }

    /// <summary>Omits ranking summary features when Vespa fills this summary.</summary>
    public DocumentSummaryBuilder<T> OmitSummaryFeatures(bool omit = true)
    {
        _omitSummaryFeatures = omit;

        return this;
    }

    internal DocumentSummaryDefinition Build(string name)
    {
        var fields = _includeDocumentId && !_fields.Contains("documentid", StringComparer.Ordinal)
            ? ["documentid", .. _fields] : _fields;

        return new(name, _inherits, fields, _omitSummaryFeatures);
    }

    internal static string ValidateName(string name, string paramName)
    {
        if (!IdentifierSyntax.IsSimple(name))
            throw new ArgumentException($"'{name}' is not a valid document summary name or field.", paramName);

        return name;
    }
}
