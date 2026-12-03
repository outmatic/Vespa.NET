using System.Globalization;
using System.IO.Compression;

namespace Vespa.NET.RetrievalEvaluation;

internal static class EvaluationApplication
{
    internal static string NativeSchema(int dimensions) => $$"""
        schema retrieval_evaluation {
            document retrieval_evaluation {
                field language type string { indexing: "en" | set_language }
                field run_id type string {
                    indexing: attribute | summary
                    attribute: fast-search
                    match: cased
                    rank: filter
                }
                field record_id type string {
                    indexing: attribute | summary
                    attribute: fast-search
                    match: cased
                    rank: filter
                }
                field bucket type int {
                    indexing: attribute | summary
                    attribute: fast-search
                    rank: filter
                }
                field title type string { indexing: index | summary
                    index: enable-bm25 }
                field body type string { indexing: index | summary
                    index: enable-bm25 }
                field text type string { indexing: index | summary
                    index: enable-bm25 }
                field embedding type tensor<float>(x[{{dimensions}}]) {
                    indexing: attribute | index
                    attribute { distance-metric: angular }
                    index { hnsw { max-links-per-node: 16
                        neighbors-to-explore-at-insert: 200 } }
                }
            }
            fieldset default { fields: title, body }
            {{ReadVectorProfile(dimensions)}}
            {{ReadNativeProfile("lexical")}}
            {{ReadNativeProfile("hybrid_normalized")}}
            {{ReadNativeProfile("hybrid_rrf")}}
        }
        """;

    private static string ReadVectorProfile(int dimensions)
    {
        const string sampleTensorType = "tensor<float>(x[768])";
        var profile = ReadNativeProfile("vector_search");
        if (!profile.Contains(sampleTensorType, StringComparison.Ordinal))
            throw new InvalidOperationException($"Expected {sampleTensorType} in the sample vector profile.");

        return profile.Replace(sampleTensorType, string.Create(CultureInfo.InvariantCulture, $"tensor<float>(x[{dimensions}])"), StringComparison.Ordinal);
    }

    private static string ReadNativeProfile(string name) => ReadProfile($"native.{name}.profile");

    private static string ReadProfile(string resource)
    {
        using var stream = typeof(EvaluationApplication).Assembly.GetManifestResourceStream($"RetrievalRankProfiles.{resource}")
            ?? throw new InvalidOperationException($"Missing rank profile '{resource}'.");
        using var reader = new StreamReader(stream);

        return reader.ReadToEnd().TrimEnd();
    }

    internal static string Schema(int dimensions, int rerankCount)
    {
        string Profile(string name) => ReadProfile($"vectordata.{name}.profile.template")
            .Replace("{{dimensions}}", dimensions.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{{rerankCount}}", rerankCount.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("\n", "\n    ", StringComparison.Ordinal);

        return $$"""
        schema retrieval_evaluation {
            document retrieval_evaluation {
                field language type string { indexing: "en" | set_language }
                field run_id type string {
                    indexing: attribute | summary
                    attribute: fast-search
                    match: cased
                    rank: filter
                }
                field text type string {
                    indexing: index | summary
                    index: enable-bm25
                }
                field embedding type tensor<float>(x[{{dimensions}}]) {
                    indexing: attribute
                    attribute { distance-metric: angular }
                }
            }
            document-summary evaluation_data {
                summary documentid {}
                summary run_id {}
                summary text {}
            }
            {{Profile("lexical")}}
            {{Profile("semantic")}}
            {{Profile("hybrid_normalized")}}
            {{Profile("hybrid_rrf")}}
        }
        """;
    }

    internal static MemoryStream Package(string schema)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add("schemas/retrieval_evaluation.sd", schema);
            Add("hosts.xml", "<hosts><host name=\"localhost\"><alias>node1</alias></host></hosts>");
            var services = """
                <services version="1.0">
                    <container id="default" version="1.0"><search/><document-api/></container>
                    <content id="content" version="1.0">
                        <redundancy>1</redundancy>
                        <documents><document type="retrieval_evaluation" mode="index"/></documents>
                        <nodes><node distribution-key="0" hostalias="node1"/></nodes>
                        <tuning><resource-limits><disk>0.95</disk></resource-limits></tuning>
                    </content>
                </services>
                """;
            Add("services.xml", services);

            void Add(string path, string text)
            {
                using var writer = new StreamWriter(archive.CreateEntry(path).Open());
                writer.Write(text);
            }
        }
        stream.Position = 0;

        return stream;
    }
}
