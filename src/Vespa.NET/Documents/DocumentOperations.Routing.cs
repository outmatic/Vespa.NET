using System.Globalization;
using System.Text;
using Vespa.Models;

namespace Vespa.Documents;

public sealed partial class DocumentOperations
{
    private string ResolveNamespace(string? @namespace) =>
        @namespace ?? _options.DefaultNamespace;

    private static string EscapePathSegment(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        // EscapeDataString leaves dots intact. Uri would normalize these segments
        // away, potentially turning a single-document GET into a visit.
        if (value is "." or "..")
            throw new ArgumentException("A document path segment cannot be '.' or '..'.", parameterName);

        return Uri.EscapeDataString(value);
    }

    /// <summary>
    /// Validated and escaped <c>/document/v1/{namespace}/{documentType}</c> prefix.
    /// The document type must be an identifier; the namespace is escaped as a path segment.
    /// </summary>
    private static string DocTypePrefix(string documentType, string ns)
    {
        VespaIdentifier.ValidateDocumentType(documentType);

        return $"{VespaPaths.DocV1}/{EscapePathSegment(ns, "namespace")}/{Uri.EscapeDataString(documentType)}";
    }

    private string DocBasePath(string documentType, string? @namespace) =>
        $"{DocTypePrefix(documentType, ResolveNamespace(@namespace))}/docid/";

    private string DocumentCollectionPath(
        string documentType, string? @namespace, string? group, long? number, string optionsParameter)
    {
        if (group is null && number is null)
            return DocBasePath(documentType, @namespace);
        if (group is not null && number is not null)
            throw new ArgumentException("Group and Number are mutually exclusive.", optionsParameter);
        var prefix = DocTypePrefix(documentType, ResolveNamespace(@namespace));

        return group is not null
            ? $"{prefix}/group/{EscapePathSegment(group, optionsParameter)}"
            : $"{prefix}/number/{FormatDocumentNumber(number!.Value, optionsParameter)}";
    }

    /// <summary>
    /// Builds the URL for a by-document-ID operation. Full Vespa IDs
    /// (<c>id:ns:type:kv:user</c>) are parsed structurally: <c>g=</c>/<c>n=</c> location
    /// selectors route to the <c>group/…</c>/<c>number/…</c> path levels, and a namespace
    /// or document type differing from the operation's target throws
    /// <see cref="ArgumentException"/> instead of silently re-targeting another document.
    /// Bare IDs pass through unchanged. Malformed full IDs are rejected.
    /// </summary>
    private (string Namespace, string Url) BuildDocIdUrl(
        string documentType,
        string documentId,
        string? @namespace,
        DocumentRequestOptions? requestOptions,
        params (string Key, string? Value)[] extraParams)
    {
        var ns = ResolveNamespace(@namespace);
        var prefix = DocTypePrefix(documentType, ns);
        string path;

        if (VespaDocumentId.TryParse(documentId, out var parts))
        {
            if (!string.Equals(parts.Namespace, ns, StringComparison.Ordinal))
                throw new ArgumentException(
                    $"Document ID '{documentId}' addresses namespace '{parts.Namespace}', but the operation targets namespace '{ns}'.",
                    nameof(documentId));
            if (!string.Equals(parts.DocumentType, documentType, StringComparison.Ordinal))
                throw new ArgumentException(
                    $"Document ID '{documentId}' addresses document type '{parts.DocumentType}', but the operation targets document type '{documentType}'.",
                    nameof(documentId));

            var userId = EscapePathSegment(parts.UserSpecified, nameof(documentId));
            path = parts switch
            {
                { Group: not null } => $"{prefix}/group/{EscapePathSegment(parts.Group, nameof(documentId))}/{userId}",
                { Number: { } number } => $"{prefix}/number/{number.ToString(CultureInfo.InvariantCulture)}/{userId}",
                _ => $"{prefix}/docid/{userId}"
            };
        }
        else
        {
            if (VespaDocumentId.GetUserSpecified(documentId) != documentId)
                throw new ArgumentException($"'{documentId}' is not a valid full Vespa document ID.", nameof(documentId));

            path = $"{prefix}/docid/{EscapePathSegment(documentId, nameof(documentId))}";
        }

        return (ns, BuildUrl(path, requestOptions, extraParams));
    }

    private static string FormatDocumentNumber(long number, string parameterName = "number")
    {
        ArgumentOutOfRangeException.ThrowIfNegative(number, parameterName);

        return number.ToString(CultureInfo.InvariantCulture);
    }

    private static string BuildUrl(string basePath, DocumentRequestOptions? requestOptions, params (string Key, string? Value)[] queryParams)
    {
        var sb = new StringBuilder(basePath);
        var first = true;

        void Append((string Key, string? Value) p)
        {
            if (p.Value is null) return;
            sb.Append(first ? '?' : '&');
            first = false;
            sb.Append(p.Key).Append('=').Append(Uri.EscapeDataString(p.Value));
        }

        if (requestOptions is not null)
            foreach (var p in requestOptions.ToQueryParams())
            {
                // Explicit method parameters win over request options — emitting the
                // same key twice (e.g. timeout) is undefined behaviour server-side.
                if (Array.Exists(queryParams, q => q.Value is not null && q.Key == p.Key))
                    continue;
                Append(p);
            }

        foreach (var p in queryParams)
            Append(p);

        return sb.ToString();
    }
}
