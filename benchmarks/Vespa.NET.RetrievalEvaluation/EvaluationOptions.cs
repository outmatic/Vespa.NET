using System.Globalization;

namespace Vespa.NET.RetrievalEvaluation;

internal enum EvaluationStudy { Quality, Ann, Latency, Load }

internal sealed class EvaluationOptions
{
    internal const string Help = """
        Opt-in retrieval evaluation on a dedicated Vespa instance (no LLM judge).
        --dataset FILE --endpoint URL --out DIRECTORY  Required. Dataset includes real vectors and qrels.
        --deploy --config-endpoint URL                Replace the WHOLE dedicated application.
        --feed                                        Feed the complete corpus; otherwise reuse it.
        --k 10 --candidates 100                        Same lexical/dense candidate target; exact vectors.
        --server-label TEXT                           Image digest/hardware for the report.
        --native --config FILE                        Native multi-field retrieval using named configurations.
        --ann --scopes 100,10,1 --explore 0,32,128     HNSW/filter matrix; requires --native.
        --repeats 3 --warmup 5                        ANN latency samples per query and excluded warmups.
        --trace-only                                 With --ann, --latency or --load, capture plans only.
        --latency --repeats 3 --warmup 5              Interleaved native configurations with quality and p95.
        --load --scopes 100,10,1 --concurrency 1,4,8  Filtered closed-loop load; requires --native.
        --timeout-minutes 30                         Whole-run limit, including deployment and feeding.
        Writes complete rankings to results.json for scripts/retrieval-quality.py report.
        Nothing deploys, feeds, downloads or deletes by default. See docs/retrieval-quality.md.
        """;

    internal string DatasetPath { get; }
    internal string Endpoint { get; }
    internal string Output { get; }
    internal string? ConfigEndpoint { get; }
    internal string? NativeConfig { get; }
    internal string? ServerLabel { get; }
    internal bool Feed { get; }
    internal bool TracesOnly { get; }
    internal EvaluationStudy Study { get; }
    internal int K { get; }
    internal int Candidates { get; }
    internal int Repeats { get; }
    internal int Warmup { get; }
    internal int TimeoutMinutes { get; }
    internal int[] Scopes { get; }
    internal int[] Explorations { get; }
    internal int[] Concurrencies { get; }
    internal bool Native => NativeConfig is not null;

    internal EvaluationOptions(string[] args)
    {
        var (flags, values) = ReadArguments(args);
        DatasetPath = Required("--dataset");
        Endpoint = Required("--endpoint");
        Output = Required("--out");
        K = Number("--k", 10);
        Candidates = Number("--candidates", 100);
        if (K < 1 || K > 100 || Candidates < K || Candidates > 1000)
            throw new ArgumentException("Require 1 <= k <= 100 and k <= candidates <= 1000.");
        if (flags.Contains("--deploy"))
            ConfigEndpoint = Required("--config-endpoint");
        else if (values.ContainsKey("--config-endpoint"))
            throw new ArgumentException("--config-endpoint requires --deploy.");
        var native = flags.Contains("--native");
        if (!native && values.ContainsKey("--config"))
            throw new ArgumentException("--config requires --native.");
        if (native && values.ContainsKey("--candidates"))
            throw new ArgumentException("Native candidate budgets belong to each configuration in --config.");
        Scopes = Numbers("--scopes", "100,10,1");
        Explorations = Numbers("--explore", "0,32,128");
        Concurrencies = Numbers("--concurrency", "1,4,8");
        Repeats = Number("--repeats", 3);
        Warmup = Number("--warmup", 5);
        TimeoutMinutes = Number("--timeout-minutes", 30);
        if (TimeoutMinutes is < 1 or > 240)
            throw new ArgumentException("Require 1 <= timeout-minutes <= 240.");
        var ann = flags.Contains("--ann");
        var latency = flags.Contains("--latency");
        var load = flags.Contains("--load");
        if (ann && !native)
            throw new ArgumentException("--ann requires --native.");
        if (latency && (!native || ann))
            throw new ArgumentException("--latency requires --native and cannot combine with --ann.");
        if (load && (!native || ann || latency))
            throw new ArgumentException("--load requires --native and cannot combine with --ann or --latency.");
        Study = (ann, latency, load) switch
        {
            (true, _, _) => EvaluationStudy.Ann,
            (_, true, _) => EvaluationStudy.Latency,
            (_, _, true) => EvaluationStudy.Load,
            _ => EvaluationStudy.Quality
        };
        TracesOnly = flags.Contains("--trace-only");
        if (TracesOnly && Study == EvaluationStudy.Quality)
            throw new ArgumentException("--trace-only requires --ann, --latency or --load.");
        if ((!ann && values.ContainsKey("--explore")) ||
            (!load && values.ContainsKey("--concurrency")) ||
            (!ann && !load && values.ContainsKey("--scopes")) ||
            (Study == EvaluationStudy.Quality && (values.ContainsKey("--repeats") || values.ContainsKey("--warmup"))))
            throw new ArgumentException("Exploration requires --ann, concurrency requires --load, scopes require --ann/--load, timing requires a measurement mode.");
        if (!DistinctInRange(Scopes, 1, 100) || !DistinctInRange(Explorations, 0, int.MaxValue) || Repeats < 1 || Warmup < 0)
            throw new ArgumentException("Invalid ANN scope, exploration, repeat or warmup settings.");
        if (!Concurrencies.Contains(1) || !DistinctInRange(Concurrencies, 1, 64))
            throw new ArgumentException("Concurrency levels must be distinct, in [1,64], and include the serial control 1.");
        NativeConfig = native ? Required("--config") : null;
        Feed = flags.Contains("--feed");
        ServerLabel = values.GetValueOrDefault("--server-label");

        string Required(string key) => values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value : throw new ArgumentException("Missing " + key);

        int Number(string key, int fallback) =>
            values.TryGetValue(key, out var value) ? int.Parse(value, CultureInfo.InvariantCulture) : fallback;

        int[] Numbers(string key, string fallback) => values.GetValueOrDefault(key, fallback).Split(',').Select(int.Parse).ToArray();
    }

    private static bool DistinctInRange(int[] values, int min, int max) =>
        values.All(v => v >= min && v <= max) && values.Distinct().Count() == values.Length;

    private static (HashSet<string> Flags, Dictionary<string, string> Values) ReadArguments(string[] args)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var flags = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var key = args[i];
            if (IsFlag(key))
            {
                if (!flags.Add(key))
                    throw new ArgumentException("Duplicate flag: " + key);
                continue;
            }
            if (!RequiresValue(key))
                throw new ArgumentException("Unknown option: " + key);
            if (++i == args.Length || IsFlag(args[i]) || RequiresValue(args[i]))
                throw new ArgumentException("Missing value for " + key);
            if (!values.TryAdd(key, args[i]))
                throw new ArgumentException("Duplicate option: " + key);
        }

        return (flags, values);

        static bool IsFlag(string option) =>
            option is "--deploy" or "--feed" or "--native" or "--ann" or "--latency" or "--load" or "--trace-only";

        static bool RequiresValue(string option) =>
            option is "--dataset" or "--endpoint" or "--out" or "--config-endpoint" or "--k" or "--candidates"
                or "--server-label" or "--config" or "--scopes" or "--explore" or "--repeats" or "--warmup"
                or "--timeout-minutes" or "--concurrency";
    }
}
