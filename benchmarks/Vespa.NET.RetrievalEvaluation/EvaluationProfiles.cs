using System.Security.Cryptography;
using System.Text.Json;
using Vespa.NET.AgentFramework;

namespace Vespa.NET.RetrievalEvaluation;

internal sealed record EvaluationProfiles(RetrievalSettings[] Settings, string Sha256, JsonElement Source)
{
    internal static async Task<EvaluationProfiles> ReadAsync(string path, EvaluationOptions options)
    {
        var bytes = await File.ReadAllBytesAsync(path);
        var source = JsonSerializer.Deserialize<JsonElement>(bytes);
        var presets = source.ValueKind switch
        {
            JsonValueKind.Array => source,
            JsonValueKind.Object when source.TryGetProperty("configurations", out var value) => value,
            _ => default
        };
        if (presets.ValueKind != JsonValueKind.Array || presets.GetArrayLength() == 0)
            throw new ArgumentException("Supply a nonempty array of native configurations.");

        var settings = presets.Deserialize<RetrievalSettings[]>(EvaluationCorpus.Json)!;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var preset in settings)
        {
            ArgumentNullException.ThrowIfNull(preset);
            preset.Validate(options.K);
            if (!names.Add(preset.Name))
                throw new ArgumentException("Native configurations need distinct names.");
        }

        return options.Study switch
        {
            EvaluationStudy.Load when settings.Any(c => c.Mode != "hybrid_normalized" || !c.Approximate) => throw
                new ArgumentException("This load study accepts explicit normalized-hybrid ANN presets only."),
            EvaluationStudy.Ann when (settings.Count(c => c.Mode == "semantic") != 1 ||
                                      settings.Count(c => c.Mode == "hybrid_normalized") != 1) => throw
                new ArgumentException(
                    "ANN evaluation needs exactly one semantic and one normalized-hybrid configuration."),
            _ => new(settings, Convert.ToHexStringLower(SHA256.HashData(bytes)), source)
        };
    }
}
