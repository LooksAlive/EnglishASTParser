using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace HIVE;

partial class Program
{
    // dotnet run --project .\HIVE.csproj -- --corpus .\datasets\archive --limit 1700
    internal static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        try
        {
            if (args.Length == 2 && args[0] == "--database-list")
            {
                using var existingStore = new DocumentStore(args[1], create: false);
                foreach (var stored in existingStore.Documents())
                    Console.WriteLine($"{stored.Id}\t{stored.Source}\t{stored.SentenceCount} sentences\t{stored.EntityCount} entities");
                return 0;
            }
            string? inputPath = null;
            string? reportPath = null;
            string? inputText = null;
            string? rmdDirectory = null;
            string? corpusDirectory = null;
            int? limit = null;
            int? analysisLimit = null;
            var rawWordNet = false;
            var rebuildWordNet = false;
            var verboseDiagnostics = false;
            string? wordNetCachePath = null;
            string? benchmarkPath = null;
            string? analysisPath = null;
            string? overviewPath = null;
            string? databasePath = null;
            string? sourceId = null;
            var jsonPath = "results.json";
            var jsonOptions = new AstJsonOptions();
            for (var i = 0; i < args.Length; i++)
            {
                if (args[i] == "--input" && inputPath is null && i + 1 < args.Length)
                    inputPath = args[++i];
                else if (args[i] == "--report" && reportPath is null && i + 1 < args.Length)
                    reportPath = args[++i];
                else if (args[i] == "--text" && inputText is null && i + 1 < args.Length)
                    inputText = args[++i];
                else if (args[i] == "--rmd" && rmdDirectory is null && i + 1 < args.Length)
                    rmdDirectory = args[++i];
                else if (args[i] == "--corpus" && corpusDirectory is null && i + 1 < args.Length)
                    corpusDirectory = args[++i];
                else if (args[i] == "--limit" && limit is null && i + 1 < args.Length && int.TryParse(args[++i], out var parsedLimit) && parsedLimit > 0)
                    limit = parsedLimit;
                else if (args[i] == "--analysis-limit" && analysisLimit is null && i + 1 < args.Length && int.TryParse(args[++i], out var parsedAnalysisLimit) && parsedAnalysisLimit > 0)
                    analysisLimit = parsedAnalysisLimit;
                else if (args[i] == "--analysis-out" && analysisPath is null && i + 1 < args.Length)
                    analysisPath = args[++i];
                else if (args[i] == "--analysis-overview-out" && overviewPath is null && i + 1 < args.Length)
                    overviewPath = args[++i];
                else if (args[i] == "--wordnet-raw" && !rawWordNet)
                    rawWordNet = true;
                else if (args[i] == "--wordnet-rebuild" && !rebuildWordNet)
                    rebuildWordNet = true;
                else if (args[i] == "--wordnet-cache" && wordNetCachePath is null && i + 1 < args.Length)
                    wordNetCachePath = args[++i];
                else if (args[i] == "--benchmark" && benchmarkPath is null && i + 1 < args.Length)
                    benchmarkPath = args[++i];
                else if (args[i] == "--json-out" && i + 1 < args.Length)
                    jsonPath = args[++i];
                else if (args[i] == "--json-words")
                    jsonOptions = jsonOptions with { IncludeWords = true };
                else if (args[i] == "--json-locations")
                    jsonOptions = jsonOptions with { IncludeLocations = true };
                else if (args[i] == "--database" && databasePath is null && i + 1 < args.Length)
                    databasePath = args[++i];
                else if (args[i] == "--source-id" && sourceId is null && i + 1 < args.Length)
                    sourceId = args[++i];
                else if (args[i] == "--verbose-diagnostics")
                    verboseDiagnostics = true;
                else
                    throw new ArgumentException("Usage: HIVE [--input <file> | --text <text> | --rmd <directory> | --corpus <directory>] [--database <file> [--source-id <id>]] [--limit <count>] [--analysis-limit <count>] [--analysis-out <new-json-file>] [--analysis-overview-out <new-json-file>] [--benchmark <file>] [--wordnet-raw | --wordnet-rebuild] [--wordnet-cache <file>] [--report <new-json-file>] [--json-out <file>] [--json-words] [--json-locations] [--verbose-diagnostics]; or HIVE --database-list <file>");
            }

            if ((inputText is not null ? 1 : 0) + (inputPath is not null ? 1 : 0) + (rmdDirectory is not null ? 1 : 0) + (corpusDirectory is not null ? 1 : 0) > 1 ||
                limit is not null && rmdDirectory is null && corpusDirectory is null)
                throw new ArgumentException("Choose one input mode; --limit requires --rmd or --corpus.");
            if (rawWordNet && (rebuildWordNet || wordNetCachePath is not null))
                throw new ArgumentException("--wordnet-raw cannot be combined with cache options.");
            if (sourceId is not null && (databasePath is null || inputText is null) ||
                databasePath is not null && inputText is not null && string.IsNullOrWhiteSpace(sourceId))
                throw new ArgumentException("--source-id is required with --database and --text, and is only valid in that mode.");
            var documentMode = rmdDirectory is not null || corpusDirectory is not null;
            var documents = corpusDirectory is not null ? FindCorpusFiles(corpusDirectory, limit).Select(path => new SourceDocument("", path)).ToArray()
                : rmdDirectory is not null ? FindRmdFiles(rmdDirectory, limit).Select(path => new SourceDocument("", path)).ToArray()
                : inputText is not null ? new[] { new SourceDocument(inputText, null) }
                : inputPath is null ? ReadSentences() : [DocumentReader.Read(inputPath)];

            var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (analysisPath is null && documentMode)
            {
                var directory = Path.GetDirectoryName(Path.GetFullPath(jsonPath))!;
                analysisPath = Path.Combine(directory, "PostAnalysisResult.json");
                for (var suffix = 1; File.Exists(analysisPath) || string.Equals(Path.GetFullPath(analysisPath), Path.GetFullPath(jsonPath), pathComparison); suffix++)
                    analysisPath = Path.Combine(directory, $"PostAnalysisResult-{suffix}.json");
            }
            if (analysisPath is not null && (File.Exists(analysisPath) ||
                string.Equals(Path.GetFullPath(analysisPath), Path.GetFullPath(jsonPath), pathComparison) ||
                reportPath is not null && string.Equals(Path.GetFullPath(analysisPath), Path.GetFullPath(reportPath), pathComparison)))
                throw new ArgumentException("The post-analysis output must be a new file distinct from the results and report paths.");
            if (overviewPath is not null && analysisPath is null)
                throw new ArgumentException("--analysis-overview-out requires post-analysis output.");
            if (analysisPath is not null && overviewPath is null)
            {
                var directory = Path.GetDirectoryName(Path.GetFullPath(analysisPath))!;
                var stem = Path.GetFileNameWithoutExtension(analysisPath) + ".overview";
                overviewPath = Path.Combine(directory, stem + ".json");
                for (var suffix = 1; File.Exists(overviewPath) ||
                    string.Equals(Path.GetFullPath(overviewPath), Path.GetFullPath(jsonPath), pathComparison) ||
                    reportPath is not null && string.Equals(Path.GetFullPath(overviewPath), Path.GetFullPath(reportPath), pathComparison); suffix++)
                    overviewPath = Path.Combine(directory, $"{stem}-{suffix}.json");
            }
            if (overviewPath is not null && (File.Exists(overviewPath) ||
                string.Equals(Path.GetFullPath(overviewPath), Path.GetFullPath(jsonPath), pathComparison) ||
                string.Equals(Path.GetFullPath(overviewPath), Path.GetFullPath(analysisPath!), pathComparison) ||
                reportPath is not null && string.Equals(Path.GetFullPath(overviewPath), Path.GetFullPath(reportPath), pathComparison)))
                throw new ArgumentException("The post-analysis overview must be a new file distinct from other outputs.");

            var wordNetPath = Path.Combine(AppContext.BaseDirectory, "english-wordnet-2025", "oewn2025");
            if (databasePath is not null)
            {
                var storePath = Path.GetFullPath(databasePath);
                var reservedPaths = new[] { storePath, storePath + "-wal", storePath + "-shm", storePath + "-journal" };
                var cachePath = rawWordNet ? null : wordNetCachePath ?? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HIVE", "wordnet-cache.bin");
                var otherPaths = new[] { jsonPath, reportPath, analysisPath, overviewPath, inputPath, cachePath, benchmarkPath }
                    .Concat(documentMode ? documents.Select(document => document.Reference) : []);
                if (otherPaths.Where(path => path is not null).Any(path =>
                    reservedPaths.Any(reserved => string.Equals(Path.GetFullPath(path!), reserved, pathComparison))))
                    throw new ArgumentException("The database and its sidecars must differ from all input, output, benchmark, and cache paths.");
            }
            WordNetDatabase database;
            if (rawWordNet)
            {
                database = WordNetReader.Read(wordNetPath);
                Console.WriteLine("WordNet: raw source");
            }
            else
            {
                var cachePath = wordNetCachePath ?? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HIVE", "wordnet-cache.bin");
                var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                if (string.Equals(Path.GetFullPath(cachePath), Path.GetFullPath(jsonPath), comparison) ||
                    reportPath is not null && string.Equals(Path.GetFullPath(cachePath), Path.GetFullPath(reportPath), comparison) ||
                    analysisPath is not null && string.Equals(Path.GetFullPath(cachePath), Path.GetFullPath(analysisPath), comparison) ||
                    overviewPath is not null && string.Equals(Path.GetFullPath(cachePath), Path.GetFullPath(overviewPath), comparison))
                    throw new ArgumentException("The WordNet cache path must differ from output and report paths.");
                var loaded = WordNetCache.Read(wordNetPath, cachePath, rebuildWordNet);
                database = loaded.Database;
                Console.WriteLine(loaded.CacheHit ? "WordNet: cache" :
                    loaded.CacheNotice is null ? "WordNet: source (cache built)" : "WordNet: source (cache unavailable)");
                if (loaded.CacheNotice is not null) Console.Error.WriteLine($"WordNet cache unavailable: {loaded.CacheNotice}");
            }
            var tokenizer = new Tokenizer(new WordMatcher(database));
            var markdownTokenizer = new MarkdownTokenizer(tokenizer);
            var parser = new Parser();
            var failures = new List<DocumentFailures>();
            var passed = 0;
            var partialDocuments = 0;
            var unparsedDocuments = 0;
            var noSentenceDocuments = 0;
            var processingErrors = 0;
            var sentenceCount = 0;
            var understoodCount = 0;
            var partialCount = 0;
            var unmappedCount = 0;
            var unparsedBlockCount = 0;
            var results = new JsonArray();
            var analyzer = new CorpusAnalyzer();
            var diagnosticCounts = new Dictionary<(string Stage, string Severity, string Code), int>();
            using var store = databasePath is null ? null : new DocumentStore(databasePath);

            foreach (var document in documents)
            {
                try
                {
                    var source = documentMode ? DocumentReader.Read(document.Reference!) : document;
                    var tokenization = markdownTokenizer.Tokenize(source.Text);
                    var result = parser.Parse(tokenization);
                    if (store is not null)
                    {
                        var identity = sourceId ?? (documentMode || inputPath is not null
                            ? Path.GetFullPath(source.Reference!) : source.Reference!);
                        var isFile = documentMode || inputPath is not null;
                        var key = isFile ? "file:" + (OperatingSystem.IsWindows() ? identity.ToUpperInvariant() : identity)
                            : sourceId is not null ? "text:" + identity : "list:" + identity;
                        var imported = store.Import(identity, result, key);
                        Console.WriteLine($"Database: {(imported ? "imported" : "skipped existing")} {identity}");
                    }
                    var sentences = result.Sentences.ToArray();
                    var unmapped = DocumentCoverage.Unmapped(result);
                    var unparsedBlocks = DocumentCoverage.UnparsedBlocks(result);
                    var coverage = DocumentCoverage.Classify(sentences, documentMode, unmapped.Count, unparsedBlocks.Count);
                    var success = coverage == DocumentCoverageStatus.Full;
                    if (success) passed++;
                    else if (coverage == DocumentCoverageStatus.Partial) partialDocuments++;
                    else if (coverage == DocumentCoverageStatus.Unparsed) unparsedDocuments++;
                    else noSentenceDocuments++;
                    sentenceCount += sentences.Length;
                    understoodCount += sentences.Count(sentence => sentence.Understood);
                    partialCount += sentences.Count(sentence => sentence.Status == SentenceParseStatus.Partial);
                    unmappedCount += unmapped.Count;
                    unparsedBlockCount += unparsedBlocks.Count;
                    var notices = source.ConversionDiagnostics.Concat(tokenization.Diagnostics).ToArray();
                    var item = new JsonObject
                    {
                        ["source"] = source.Reference,
                        ["passed"] = success,
                        ["coverageStatus"] = coverage.ToString(),
                        ["unmappedCount"] = unmapped.Count,
                        ["unparsedBlockCount"] = unparsedBlocks.Count,
                        ["document"] = new AstJson(jsonOptions).Convert(result)
                    };
                    if (notices.Length > 0)
                        item["conversionDiagnostics"] = JsonSerializer.SerializeToNode(notices,
                            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                    results.Add(item);
                    analyzer.Observe(result, source.Reference);
                    foreach (var notice in notices)
                    {
                        var key = (notice.Stage, notice.Severity, notice.Code);
                        diagnosticCounts[key] = diagnosticCounts.GetValueOrDefault(key) + 1;
                        if (verboseDiagnostics)
                            Console.Error.WriteLine($"{source.Reference ?? "<text>"}: {notice.Stage} {notice.Severity} {notice.Code}: {notice.Message}" +
                                (notice.SourceLocation is null ? "" : $" ({notice.SourceLocation})"));
                    }
                    failures.Add(new DocumentFailures(source.Reference, result.Diagnostics)
                    {
                        ConversionDiagnostics = notices
                    });
                }
                catch (Exception exception) when (documentMode && exception is IOException or ArgumentException or FormatException or NotSupportedException)
                {
                    processingErrors++;
                    results.Add(new JsonObject { ["source"] = document.Reference, ["passed"] = false, ["error"] = exception.Message });
                    failures.Add(new DocumentFailures(document.Reference, [])
                    {
                        ConversionDiagnostics = [new ConversionDiagnostic("corpus", "document-error", "Error", exception.Message, null, null)]
                    });
                    Console.Error.WriteLine($"Cannot process {document.Reference}: {exception.Message}");
                }
            }
            Console.WriteLine($"\nInput items: {documents.Length}");
            var assessed = passed + partialDocuments + unparsedDocuments;
            Console.WriteLine($"Documents with detected sentences: {assessed}; fully covered (strict): {passed}" +
                (assessed > 0 ? $" ({100.0 * passed / assessed:F1}%)" : ""));
            Console.WriteLine($"Documents needing review: partial {partialDocuments}, unparsed {unparsedDocuments}; " +
                $"no detected sentences: {noSentenceDocuments}; processing errors: {processingErrors}");
            var unparsedSentences = sentenceCount - understoodCount - partialCount;
            Console.WriteLine($"Sentences: {sentenceCount}, understood: {understoodCount}, partial: {partialCount}, unparsed: {unparsedSentences}" +
                (sentenceCount > 0 ? $" (understood {100.0 * understoodCount / sentenceCount:F1}%, partial {100.0 * partialCount / sentenceCount:F1}%)" : ""));
            Console.WriteLine("Coverage is heuristic, not a correctness score.");
            Console.WriteLine($"Unmapped tables/math: {unmappedCount}");
            Console.WriteLine($"Unparsed block ranges: {unparsedBlockCount}");
            var analysis = analyzer.Complete(limit: analysisLimit ?? 10);
            Console.WriteLine($"Standalone structured values: {analysis.DataValues}; ambiguous: {analysis.AmbiguousDataValues} (separate from sentence status)");
            Console.WriteLine($"Analyzed documents: {analysis.Documents}/{documents.Length}, tokens: {analysis.Tokens}, unknown-word tokens: {analysis.UnknownTokens}");
            Console.WriteLine($"Unknown-word analysis: {analysis.UnknownTokens - analysis.FilteredUnknownTokens} retained, {analysis.FilteredUnknownTokens} filtered" +
                (analysis.FilteredReasons.Count > 0 ? $" ({string.Join(", ", analysis.FilteredReasons.Select(item => $"{item.Value}: {item.Count}"))})" : ""));
            Console.WriteLine($"Entity mentions: {analysis.EntityMentions}");
            if (analysis.GrammarStructures.Count > 0)
                Console.WriteLine("Grammar structures: " + string.Join(", ", analysis.GrammarStructures.Select(item => $"{item.Value} ({item.Count})")));
            if (analysis.UnknownWords.Count > 0)
            {
                Console.WriteLine("Frequent unknown words (occurrences, documents, shape):");
                foreach (var word in analysis.UnknownWords)
                    Console.WriteLine($"  {word.Text}: {word.Count}, {word.Documents} docs, {word.Category}" +
                        (word.Examples.FirstOrDefault() is { } example ? $" | {example.Source ?? "<text>"}: {example.Text}" : ""));
            }
            if (analysis.UnknownCategories.Count > 0)
                Console.WriteLine("Unknown word shapes: " + string.Join(", ", analysis.UnknownCategories.Select(item => $"{item.Value} ({item.Count})")));
            if (analysis.SpellingClusters.Count > 0)
            {
                Console.WriteLine("Similar observed spellings (one-edit hints, not corrections):");
                foreach (var cluster in analysis.SpellingClusters)
                    Console.WriteLine("  " + string.Join(", ", cluster.Variants.Select(item => $"{item.Value} ({item.Count})")));
            }
            PrintPatterns("Repeated unknown sequences", analysis.UnknownSequences);
            PrintPatterns("Repeated unparsed token patterns", analysis.UnparsedPatterns);
            PrintPatterns("Lexical sequences (possible word classes, not resolved roles)", analysis.LexicalPatterns);
            PrintPatterns("Lexical sequences in unparsed spans", analysis.UnparsedLexicalPatterns);
            PrintPatterns("Lexical sequences containing quotes", analysis.QuotedLexicalPatterns);
            if (analysis.UnparsedStarts.Count > 0)
                Console.WriteLine("Frequent unparsed starts: " + string.Join(", ", analysis.UnparsedStarts.Select(item => $"{item.Value} ({item.Count})")));
            if (diagnosticCounts.Count > 0)
            {
                Console.WriteLine("Conversion diagnostics (top groups; full details in results JSON):");
                foreach (var entry in diagnosticCounts.OrderByDescending(item => item.Value).ThenBy(item => item.Key.Stage, StringComparer.Ordinal)
                    .ThenBy(item => item.Key.Code, StringComparer.Ordinal).Take(10))
                    Console.WriteLine($"  {entry.Key.Stage} {entry.Key.Severity} {entry.Key.Code}: {entry.Value}");
            }
            if (benchmarkPath is not null)
            {
                var benchmark = CorrectnessBenchmark.Evaluate(CorrectnessBenchmark.Read(benchmarkPath), tokenizer);
                Console.WriteLine($"Hand-labeled grammar benchmark: {benchmark.Matches}/{benchmark.Cases.Count} selected-field matches");
                foreach (var failure in benchmark.Cases.Where(item => !item.Matches))
                    Console.WriteLine($"  {failure.Text}: {string.Join(" ", failure.Differences)}");
            }
            File.WriteAllText(jsonPath, results.ToJsonString(new JsonSerializerOptions { WriteIndented = true, MaxDepth = 1024 }), new UTF8Encoding(false));
            Console.WriteLine($"Results JSON: {Path.GetFullPath(jsonPath)}");
            if (reportPath is not null)
                FailureReport.Write(reportPath, failures);
            if (analysisPath is not null)
            {
                var detail = analyzer.CompleteDetailed();
                using var output = new FileStream(analysisPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                JsonSerializer.Serialize(output, detail, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    WriteIndented = false
                });
                Console.WriteLine($"Post-analysis JSON: {Path.GetFullPath(analysisPath)}");
                using var overview = new FileStream(overviewPath!, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                JsonSerializer.Serialize(overview, detail.Overview(), new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    WriteIndented = true
                });
                Console.WriteLine($"Post-analysis overview: {Path.GetFullPath(overviewPath!)}");
            }
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or FormatException or DecoderFallbackException or JsonException or ArgumentException or NotSupportedException or SqliteException)
        {
            Console.Error.WriteLine($"Cannot process input: {exception.Message}");
            return 1;
        }
    }

    private static void PrintPatterns(string title, IReadOnlyList<PatternSummary> patterns)
    {
        if (patterns.Count == 0) return;
        Console.WriteLine(title + " (occurrences, documents):");
        foreach (var pattern in patterns)
            Console.WriteLine($"  {pattern.Pattern}: {pattern.Count}, {pattern.Documents} docs" +
                (pattern.Example is { } example ? $" | {example.Source ?? "<text>"}: {example.Text}" : ""));
    }

    internal static string[] FindRmdFiles(string directory, int? limit = null)
        => FindFiles(directory, limit, [".rmd"]);

    internal static string[] FindCorpusFiles(string directory, int? limit = null)
        => FindFiles(directory, limit, [".md", ".markdown", ".rmd"]);

    private static string[] FindFiles(string directory, int? limit, IReadOnlyList<string> extensions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (limit is <= 0) throw new ArgumentOutOfRangeException(nameof(limit));
        var files = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Where(path => extensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
            .OrderBy(path => path, StringComparer.Ordinal);
        var selected = (limit is { } count ? files.Take(count) : files).ToArray();
        if (selected.Length == 0) throw new InvalidDataException("No supported Markdown files were found in the input directory.");
        return selected;
    }

    internal static bool IsSuccessful(IReadOnlyList<SentenceNode> sentences, bool documentMode) =>
        sentences.Count > 0 && (documentMode ? sentences.All(sentence => sentence.Understood) : sentences.Count == 1 && sentences[0].Understood);

    private static SourceDocument[] ReadSentences()
    {
        var sentencesPath = Path.Combine(AppContext.BaseDirectory, "sentences.json");
        using var file = File.OpenRead(sentencesPath);
        var sentences = JsonSerializer.Deserialize<string[]>(file)
            ?? throw new InvalidDataException("sentences.json must contain a JSON array of sentences.");
        if (sentences.Length == 0)
            throw new InvalidDataException("sentences.json must contain at least one sentence.");
        var documents = new List<SourceDocument>();
        for (var i = 0; i < sentences.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(sentences[i]))
                throw new InvalidDataException($"sentences.json: sentence {i + 1} must be a non-empty string.");
            var text = sentences[i];
            if (text.Any(char.IsLetter))
                documents.Add(new SourceDocument(text, $"{sentencesPath}#{i}"));
        }
        return documents.ToArray();
    }

}
