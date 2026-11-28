using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Json;
using System.Reflection;
using Vespa.Models;
using Vespa.Models.Attributes;

namespace Vespa;

/// <summary>
/// Post-deserialization helper that copies the wrapper-level document ID
/// into the <see cref="VespaIdAttribute"/>-marked property on the fields object.
/// Vespa's JSON responses carry the ID at the envelope level, not inside
/// the <c>fields</c> object, so the property would otherwise stay empty.
/// </summary>
internal static class VespaIdInjector
{
    private static readonly ConcurrentDictionary<Type, Action<object, string>?> SetterCache = new();

    /// <summary>
    /// Deserializes a <see cref="VespaDocument{T}"/> from HTTP content and
    /// injects the wrapper-level ID into the <see cref="VespaIdAttribute"/>-marked property.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "Document reads call this fallback only when reflection JSON is enabled and no model metadata is registered.")]
    [UnconditionalSuppressMessage("AOT", "IL3050",
        Justification = "Native AOT document reads use the registered JsonTypeInfo and its optional ID callback.")]
    internal static async Task<VespaDocument<T>?> DeserializeAndInjectAsync<T>(
        HttpContent content, CancellationToken cancellationToken) where T : class
    {
        var doc = await content.ReadFromJsonAsync<VespaDocument<T>>(VespaJsonOptions.Default, cancellationToken);
        if (doc is not null)
            Inject(doc);

        return doc;
    }

    /// <summary>
    /// Deserializes a <see cref="VespaSearchResponse{T}"/> from HTTP content and
    /// injects wrapper-level IDs into the <see cref="VespaIdAttribute"/>-marked property on each hit.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "Search calls this fallback only when reflection JSON is enabled and no model metadata is registered.")]
    [UnconditionalSuppressMessage("AOT", "IL3050",
        Justification = "Native AOT search reads the generated envelope and uses the optional registered ID callback.")]
    internal static async Task<VespaSearchResponse<T>?> DeserializeSearchAndInjectAsync<T>(
        HttpContent content, CancellationToken cancellationToken) where T : class
    {
        var result = await content.ReadFromJsonAsync<VespaSearchResponse<T>>(VespaJsonOptions.Default, cancellationToken);
        if (result is not null)
            foreach (var hit in result.Root.Children)
                Inject(hit);

        return result;
    }

    /// <summary>
    /// Deserializes a <see cref="VespaVisitResponse{T}"/> from HTTP content and
    /// injects wrapper-level IDs into the <see cref="VespaIdAttribute"/>-marked property on each document.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "Visits call this fallback only when reflection JSON is enabled and no model metadata is registered.")]
    [UnconditionalSuppressMessage("AOT", "IL3050",
        Justification = "Native AOT visits read documents with the registered JsonTypeInfo and its optional ID callback.")]
    internal static async Task<VespaVisitResponse<T>?> DeserializeVisitAndInjectAsync<T>(
        HttpContent content, CancellationToken cancellationToken) where T : class
    {
        var page = await content.ReadFromJsonAsync<VespaVisitResponse<T>>(VespaJsonOptions.Default, cancellationToken);
        if (page is not null)
            foreach (var doc in page.Documents)
                Inject(doc);

        return page;
    }

    internal static void Inject<T>(VespaDocument<T> doc) where T : class
    {
        if (doc.Fields is null || string.IsNullOrEmpty(doc.Id))
            return;

        var setter = GetOrCreateSetter(typeof(T));
        setter?.Invoke(doc.Fields, doc.Id);
    }

    internal static void Inject<T>(SearchHit<T> hit) where T : class
    {
        if (hit.Fields is null)
            return;

        var id = hit.Id;
        if (string.IsNullOrEmpty(id))
            return;

        var setter = GetOrCreateSetter(typeof(T));
        setter?.Invoke(hit.Fields, id);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2070",
        Justification = "The reflection-only ID injector is bypassed when JSON reflection is disabled. Registered metadata supplies its own callback.")]
    private static Action<object, string>? GetOrCreateSetter(Type type) =>
        SetterCache.GetOrAdd(type, static t =>
        {
            var prop = Array.Find(
                t.GetProperties(BindingFlags.Public | BindingFlags.Instance),
                p => p.GetCustomAttribute<VespaIdAttribute>() is not null);

            if (prop is null || !prop.CanWrite || prop.PropertyType != typeof(string))
                return null;

            // Compile the setter once per type — PropertyInfo.SetValue would pay the
            // reflection cost per document on the visit/search hot path.
            var objParam = System.Linq.Expressions.Expression.Parameter(typeof(object));
            var valueParam = System.Linq.Expressions.Expression.Parameter(typeof(string));
            var body = System.Linq.Expressions.Expression.Assign(
                System.Linq.Expressions.Expression.Property(
                    System.Linq.Expressions.Expression.Convert(objParam, t), prop),
                valueParam);

            return System.Linq.Expressions.Expression
                .Lambda<Action<object, string>>(body, objParam, valueParam)
                .Compile();
        });
}
