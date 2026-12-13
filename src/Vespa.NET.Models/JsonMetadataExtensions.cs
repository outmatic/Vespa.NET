#if !NET11_0_OR_GREATER
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Vespa.Models;

internal static class JsonMetadataExtensions
{
    internal static JsonTypeInfo<T> GetTypeInfo<T>(this JsonSerializerOptions options) =>
        (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T));
}
#endif
