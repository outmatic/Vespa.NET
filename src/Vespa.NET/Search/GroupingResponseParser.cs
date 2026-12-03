using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Vespa.Models;

namespace Vespa.Search;

/// <summary>Parses grouping trees and metadata independently of HTTP execution.</summary>
internal static class GroupingResponseParser
{
    internal static GroupingSearchResponse<T> Parse<T>(JsonElement rootEl, ModelJson<T>? model) where T : class
    {
        var metadata = VespaProtocolJsonContext.Default;
        var readHit = CreateHitReader(model);
        var timing = rootEl.TryGetProperty("timing", out var timingEl)
            ? timingEl.Deserialize(metadata.TimingInfo)
            : null;

        var trace = rootEl.TryGetProperty("trace", out var traceEl)
            ? traceEl.Deserialize(metadata.TraceInfo)
            : null;

        if (!rootEl.TryGetProperty("root", out var searchRoot))
            throw new VespaException("Search response does not contain a root object.");

        var coverage = searchRoot.TryGetProperty("coverage", out var coverageEl)
            ? coverageEl.Deserialize(metadata.Coverage)
            : null;
        var errors = searchRoot.TryGetProperty("errors", out var errorsEl)
            ? errorsEl.Deserialize(metadata.ListVespaError)
            : null;

        var totalCount = searchRoot.TryGetProperty("fields", out var fields) &&
            fields.TryGetProperty("totalCount", out var tc)
                ? tc.GetInt64()
                : 0;

        var (hits, groupingResults, groupingRoots, continuationTokens) = ParseChildren(searchRoot, readHit);

        return new GroupingSearchResponse<T>(hits, groupingResults, totalCount, timing, continuationTokens)
        {
            GroupingRoots = groupingRoots,
            Coverage = coverage,
            Errors = errors,
            Trace = trace
        };
    }

    private static (List<SearchHit<T>> Hits, List<VespaGroupList> Groups, List<VespaGroup> Roots, IReadOnlyList<string>? Tokens)
        ParseChildren<T>(JsonElement searchRoot, Func<JsonElement, SearchHit<T>?> readHit) where T : class
    {
        var hits = new List<SearchHit<T>>();
        var groups = new List<VespaGroupList>();
        var roots = new List<VespaGroup>();
        IReadOnlyList<string>? tokens = null;

        if (searchRoot.TryGetProperty("children", out var children))
        {
            foreach (var child in children.EnumerateArray())
            {
                if (!child.TryGetProperty("id", out var idEl))
                    continue;
                var id = idEl.GetString() ?? "";

                if (id.StartsWith("group:root:", StringComparison.Ordinal))
                {
                    var groupRoot = ParseGroup(child, readHit);
                    roots.Add(groupRoot);
                    groups.AddRange(groupRoot.SubGroups);
                    tokens ??= ExtractContinuationTokens(child);
                }
                else
                {
                    var hit = readHit(child);
                    if (hit is not null)
                        hits.Add(hit);
                }
            }
        }

        return (hits, groups, roots, tokens);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "With reflection JSON disabled, GroupByAsync resolves registered model metadata before parsing hits.")]
    [UnconditionalSuppressMessage("AOT", "IL3050",
        Justification = "The reflection-disabled reader uses the generated protocol context and the registered fields metadata.")]
    private static Func<JsonElement, SearchHit<T>?> CreateHitReader<T>(ModelJson<T>? model) where T : class
    {
        if (VespaJsonReflection.IsEnabled && model is null)
            return static node =>
            {
                var hit = node.Deserialize<SearchHit<T>>(VespaJsonOptions.Default);
                if (hit is not null)
                    VespaIdInjector.Inject(hit);

                return hit;
            };

        var options = VespaProtocolJsonContext.Default.Options;
        var readFields = model!.ReadFields;

        return node => node.ValueKind == JsonValueKind.Null ? null : SearchHitConverter<T>.Read(node, options, readFields);
    }

    /// <summary>
    /// Collects grouping continuation tokens from a <c>group:root</c> node:
    /// the root's <c>continuation.this</c> first, then every group list's
    /// <c>continuation.next</c> (recursively). Returns <see langword="null"/> when
    /// no list has a next page.
    /// </summary>
    private static List<string>? ExtractContinuationTokens(JsonElement groupRootNode)
    {
        var nextTokens = new List<string>();
        CollectNextTokens(groupRootNode, nextTokens);
        if (nextTokens.Count == 0)
            return null;

        var tokens = new List<string>();
        // Vespa renders "this" as an empty string on the first page — skip it
        if (groupRootNode.TryGetProperty("continuation", out var contEl) &&
            contEl.TryGetProperty("this", out var thisEl) &&
            thisEl.GetString() is { Length: > 0 } thisToken)
            tokens.Add(thisToken);
        tokens.AddRange(nextTokens);

        return tokens;
    }

    private static void CollectNextTokens(JsonElement node, List<string> output)
    {
        if (node.TryGetProperty("id", out var idEl) &&
            (idEl.GetString() ?? "").StartsWith("grouplist:", StringComparison.Ordinal) &&
            node.TryGetProperty("continuation", out var contEl) &&
            contEl.TryGetProperty("next", out var nextEl) &&
            nextEl.GetString() is { Length: > 0 } token)
            output.Add(token);

        if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
            foreach (var child in children.EnumerateArray())
                CollectNextTokens(child, output);
    }

    private static VespaGroupList ParseSingleGroupList<T>(
        JsonElement groupListNode, string label, Func<JsonElement, SearchHit<T>?> readHit) where T : class
    {
        var groups = new List<VespaGroup>();

        if (groupListNode.TryGetProperty("children", out var groupChildren))
            foreach (var groupNode in groupChildren.EnumerateArray())
                groups.Add(ParseGroup(groupNode, readHit));

        return new VespaGroupList(label, groups);
    }

    private static VespaGroup ParseGroup<T>(JsonElement node, Func<JsonElement, SearchHit<T>?> readHit) where T : class
    {
        var id = node.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
        var value = node.TryGetProperty("value", out var valueEl) ? valueEl.ToString() : ParseBucketId(id);
        var aggregations = new Dictionary<string, double>();
        var rawAggregations = new Dictionary<string, JsonElement>();

        if (node.TryGetProperty("fields", out var fields))
        {
            // The detached fields object keeps every value readable after the response is disposed.
            foreach (var field in fields.Clone().EnumerateObject())
            {
                rawAggregations[field.Name] = field.Value;
                if (field.Value.ValueKind == JsonValueKind.Number && field.Value.TryGetDouble(out var number))
                    aggregations[field.Name] = number;
            }
        }

        var subGroups = (IReadOnlyList<VespaGroupList>)[];
        var hits = (IReadOnlyList<object>)[];
        if (node.TryGetProperty("children", out var children))
            (subGroups, hits) = ParseGroupChildren(children, readHit);

        return new VespaGroup(value, aggregations, subGroups)
        {
            Id = id,
            Hits = hits,
            RawAggregations = rawAggregations
        };
    }

    /// <summary>
    /// A group node's children mix nested groupings (<c>grouplist:*</c>) with
    /// per-group document summaries (<c>hitlist:*</c>, from <c>each(output(summary()))</c>).
    /// </summary>
    private static (IReadOnlyList<VespaGroupList> SubGroups, IReadOnlyList<object> Hits) ParseGroupChildren<T>(
        JsonElement childrenEl, Func<JsonElement, SearchHit<T>?> readHit) where T : class
    {
        var subGroups = new List<VespaGroupList>();
        var hits = new List<object>();

        foreach (var child in childrenEl.EnumerateArray())
        {
            if (!child.TryGetProperty("id", out var idEl)) continue;
            var id = idEl.GetString() ?? "";

            if (id.StartsWith("grouplist:", StringComparison.Ordinal))
                subGroups.Add(ParseSingleGroupList(child, id["grouplist:".Length..], readHit));
            else if (id.StartsWith("hitlist:", StringComparison.Ordinal) && child.TryGetProperty("children", out var hitChildren))
            {
                foreach (var hitNode in hitChildren.EnumerateArray())
                {
                    var hit = readHit(hitNode);
                    if (hit is not null)
                        hits.Add(hit);
                }
            }
        }

        return (subGroups, hits);
    }

    /// <summary>
    /// Extracts "from:to" from bucket group IDs like "group:long_bucket:0:100"
    /// or "group:double_bucket:0.0:99.9" or "group:string_bucket:a:m".
    /// </summary>
    private static string ParseBucketId(string groupId)
    {
        // Format: "group:{type}_bucket:{from}:{to}"
        const string bucketMarker = "_bucket:";
        var bucketIdx = groupId.IndexOf(bucketMarker, StringComparison.Ordinal);
        if (bucketIdx < 0)
            return groupId;

        var rangeStart = bucketIdx + bucketMarker.Length;
        if (rangeStart >= groupId.Length)
            return groupId;

        // The range portion is "from:to" — return as-is
        return groupId[rangeStart..];
    }
}
