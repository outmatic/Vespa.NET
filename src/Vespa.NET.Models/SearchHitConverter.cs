using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vespa.Models;

/// <summary>
/// Creates <see cref="SearchHitConverter{T}"/> instances for <see cref="SearchHit{T}"/>.
/// </summary>
public sealed class SearchHitConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) =>
        typeToConvert.IsGenericType && typeToConvert.GetGenericTypeDefinition() == typeof(SearchHit<>);

    [UnconditionalSuppressMessage("AOT", "IL3050",
        Justification = "The factory checks IsDynamicCodeSupported before closing a generic converter. Native AOT uses registered metadata and the hit reader directly.")]
    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported)
            throw new NotSupportedException(
                "Register the fields model in VespaClientOptions.JsonModels to read search hits in Native AOT.");

        return (JsonConverter)Activator.CreateInstance(
            typeof(SearchHitConverter<>).MakeGenericType(typeToConvert.GetGenericArguments()[0]))!;
    }
}

/// <summary>
/// Converter for <see cref="SearchHit{T}"/>. Vespa's default JSON renderer emits
/// <c>matchfeatures</c>/<c>summaryfeatures</c> as pseudo-fields inside <c>fields</c>,
/// not at hit level; this converter lifts them onto
/// <see cref="SearchHit{T}.MatchFeatures"/>/<see cref="SearchHit{T}.SummaryFeatures"/>.
/// Hit-level occurrences (custom renderers) are still read; <c>fields</c> wins when
/// both are present. The <c>fields</c> object is deserialized into <typeparamref name="T"/>
/// unchanged, so a <typeparamref name="T"/> declaring the pseudo-fields itself keeps working.
/// </summary>
internal sealed class SearchHitConverter<T> : JsonConverter<SearchHit<T>> where T : class
{
    public override SearchHit<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.StartObject && TryReadHit(ref reader, options) is { } hit)
            return hit;

        using var document = JsonDocument.ParseValue(ref reader);

        return Read(document.RootElement, options);
    }

    // Defer converters until the hit is complete. Hit-level features and duplicate
    // fields use the full parser without invoking custom converters twice.
    private static SearchHit<T>? TryReadHit(ref Utf8JsonReader reader, JsonSerializerOptions options)
    {
        var probe = reader;
        Utf8JsonReader id = default, relevance = default, source = default, fields = default;
        JsonDocument? document = null;
        try
        {
            while (probe.Read() && probe.TokenType == JsonTokenType.PropertyName)
            {
                if (IsFeatureMap(ref probe))
                    return null;

                var name = probe;
                probe.Read();
                if (name.ValueTextEquals("id"u8))
                    id = probe;
                else if (name.ValueTextEquals("relevance"u8))
                    relevance = probe;
                else if (name.ValueTextEquals("source"u8))
                    source = probe;
                else if (name.ValueTextEquals("fields"u8))
                {
                    if (fields.TokenType != JsonTokenType.None)
                        return null;
                    fields = probe;
                    if (probe.TokenType == JsonTokenType.StartObject)
                        document = ScanFields(ref probe);
                }
                probe.Skip();
            }

            if (probe.TokenType != JsonTokenType.EndObject)
                return null;
            reader = probe;
            var element = document?.RootElement ?? default;

            return Create(
                id.TokenType == JsonTokenType.String ? id.GetString()! : string.Empty,
                ReadValue<double>(ref relevance, options),
                source.TokenType == JsonTokenType.String ? source.GetString() : null,
                document is null ? ReadValue<T>(ref fields, options) : element.Deserialize(options.GetTypeInfo<T>()),
                element);
        }
        finally
        {
            document?.Dispose();
        }
    }

    private static TValue? ReadValue<TValue>(ref Utf8JsonReader reader, JsonSerializerOptions options) =>
        reader.TokenType is JsonTokenType.None or JsonTokenType.Null
            ? default : JsonSerializer.Deserialize(ref reader, options.GetTypeInfo<TValue>());

    // Stop at the first feature and materialize only the fields object.
    private static JsonDocument? ScanFields(ref Utf8JsonReader reader)
    {
        var start = reader;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (IsFeatureMap(ref reader))
            {
                reader = start;

                return JsonDocument.ParseValue(ref reader);
            }
            reader.Skip();
        }

        return null;
    }

    private static bool IsFeatureMap(ref Utf8JsonReader reader) =>
        reader.ValueTextEquals("matchfeatures"u8) || reader.ValueTextEquals("summaryfeatures"u8);

    internal static SearchHit<T> Read(
        JsonElement root, JsonSerializerOptions options, Func<JsonElement, string, T?>? readFields = null)
    {
        var fullId = root.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
            ? id.GetString()! : string.Empty;
        var relevance = root.TryGetProperty("relevance", out var rel) && rel.ValueKind != JsonValueKind.Null
            ? rel.Deserialize(options.GetTypeInfo<double>()) : 0;
        var source = root.TryGetProperty("source", out var src) && src.ValueKind == JsonValueKind.String
            ? src.GetString() : null;
        T? fields = null;
        if (root.TryGetProperty("fields", out var fieldsElement) && fieldsElement.ValueKind != JsonValueKind.Null)
            fields = readFields is null
                ? fieldsElement.Deserialize(options.GetTypeInfo<T>())
                : readFields(fieldsElement, fullId);

        return Create(fullId, relevance, source, fields, root, fieldsElement);
    }

    private static SearchHit<T> Create(string fullId, double relevance, string? source, T? fields,
        JsonElement root, JsonElement fieldsElement = default) => new()
        {
            FullId = fullId,
            Relevance = relevance,
            Source = source,
            Fields = fields,
            MatchFeatures = root.ValueKind == JsonValueKind.Undefined ? null : ReadFeatureMap(root, fieldsElement, "matchfeatures"),
            SummaryFeatures = root.ValueKind == JsonValueKind.Undefined ? null : ReadFeatureMap(root, fieldsElement, "summaryfeatures")
        };

    public override void Write(Utf8JsonWriter writer, SearchHit<T> value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("id", value.FullId);
        writer.WritePropertyName("relevance");
        JsonSerializer.Serialize(writer, value.Relevance, options.GetTypeInfo<double>());
        if (value.Source is not null)
            writer.WriteString("source", value.Source);
        if (value.Fields is not null)
        {
            writer.WritePropertyName("fields");
            JsonSerializer.Serialize(writer, value.Fields, options.GetTypeInfo<T>());
        }
        WriteFeatureMap(writer, "matchfeatures", value.MatchFeatures);
        WriteFeatureMap(writer, "summaryfeatures", value.SummaryFeatures);
        writer.WriteEndObject();
    }

    private static Dictionary<string, JsonElement>? ReadFeatureMap(JsonElement root, JsonElement fields, string name)
    {
        if (fields.ValueKind != JsonValueKind.Object || !fields.TryGetProperty(name, out var element) ||
            element.ValueKind != JsonValueKind.Object)
        {
            if (!root.TryGetProperty(name, out element) || element.ValueKind != JsonValueKind.Object)
                return null;
        }

#if NET10_0_OR_GREATER
        var count = element.GetPropertyCount();
#else
        var count = 0;
        foreach (var _ in element.EnumerateObject())
            count++;
#endif
        // Keep values alive after the hit document is disposed, sharing one copy for multiple features.
        if (count > 1)
            element = element.Clone();

        var map = new Dictionary<string, JsonElement>(count);
        foreach (var property in element.EnumerateObject())
            map[property.Name] = count == 1 ? property.Value.Clone() : property.Value;

        return map;
    }

    private static void WriteFeatureMap(Utf8JsonWriter writer, string name, Dictionary<string, JsonElement>? features)
    {
        if (features is null)
            return;

        writer.WriteStartObject(name);
        foreach (var (key, value) in features)
        {
            writer.WritePropertyName(key);
            value.WriteTo(writer);
        }
        writer.WriteEndObject();
    }
}
