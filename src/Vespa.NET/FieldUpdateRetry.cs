using System.Net.Http.Json;
using Vespa.Models;

namespace Vespa;

internal static class FieldUpdateRetry
{
    // Vespa uses PUT for partial updates, including updates by selection. Inspect the
    // original envelope only on failure, without buffering or parsing the request.
    internal static bool CanRetry(HttpRequestMessage? request) =>
        request is not null && (request.Method != HttpMethod.Put ||
            request.Content is JsonContent { Value: FieldUpdateWire update } && IsIdempotent(update.Fields));

    // https://docs.vespa.ai/en/writing/reads-and-writes.html#operations
    internal static bool IsIdempotent(Dictionary<string, FieldOperation> fields)
    {
        // Removing by index shifts the next element into the same position.
        foreach (var (field, operation) in fields)
            if (operation is not { Type: "assign" or "remove" } || (operation.Type == "remove" && field.Contains('[')))
                return false;

        return true;
    }
}
