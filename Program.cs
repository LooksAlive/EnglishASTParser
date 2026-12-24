using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HIVE;

partial class Program
{
    // dotnet run --project .\HIVE.csproj -- --corpus .\datasets\archive --limit 1700
    internal static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        try
        {
            string? inputPath = null;
            string? reportPath = null;
            string? inputText = null;
            string? rmdDirectory = null;
            string? corpusDirectory = null;
            int? limit = null;
            var rawWordNet = false;
            var rebuildWordNet = false;
            string? wordNetCachePath = null;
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
                else if (args[i] == "--wordnet-raw" && !rawWordNet)
                    rawWordNet = true;
                else if (args[i] == "--wordnet-rebuild" && !rebuildWordNet)
                    rebuildWordNet = true;
                else if (args[i] == "--wordnet-cache" && wordNetCachePath is null && i + 1 < args.Length)
                    wordNetCachePath = args[++i];
                else if (args[i] == "--json-out" && i + 1 < args.Length)
                    jsonPath = args[++i];
                else if (args[i] == "--json-words")
                    jsonOptions = jsonOptions with { IncludeWords = true };
                else if (args[i] == "--json-locations")
                    jsonOptions = jsonOptions with { IncludeLocations = true };
                else
                    throw new ArgumentException("Usage: HIVE [--input <file> | --text <text> | --rmd <directory> | --corpus <directory>] [--limit <count>] [--wordnet-raw | --wordnet-rebuild] [--wordnet-cache <file>] [--report <new-json-file>] [--json-out <file>] [--json-words] [--json-locations]");
            }

            if ((inputText is not null ? 1 : 0) + (inputPath is not null ? 1 : 0) + (rmdDirectory is not null ? 1 : 0) + (corpusDirectory is not null ? 1 : 0) > 1 ||
                limit is not null && rmdDirectory is null && corpusDirectory is null)
                throw new ArgumentException("Choose one input mode; --limit requires --rmd or --corpus.");
            if (rawWordNet && (rebuildWordNet || wordNetCachePath is not null))
                throw new ArgumentException("--wordnet-raw cannot be combined with cache options.");
            var documentMode = rmdDirectory is not null || corpusDirectory is not null;
            var documents = corpusDirectory is not null ? FindCorpusFiles(corpusDirectory, limit).Select(path => new SourceDocument("", path)).ToArray()
                : rmdDirectory is not null ? FindRmdFiles(rmdDirectory, limit).Select(path => new SourceDocument("", path)).ToArray()
                : inputText is not null ? new[] { new SourceDocument(inputText, null) }
                : inputPath is null ? ReadSentences() : [DocumentReader.Read(inputPath)];

            var wordNetPath = Path.Combine(AppContext.BaseDirectory, "english-wordnet-2025", "oewn2025");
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
                    reportPath is not null && string.Equals(Path.GetFullPath(cachePath), Path.GetFullPath(reportPath), comparison))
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
            var failed = 0;
            var sentenceCount = 0;
            var understoodCount = 0;
            var partialCount = 0;
            var unmappedCount = 0;
            var results = new JsonArray();

            foreach (var document in documents)
            {
                try
                {
                    var source = documentMode ? DocumentReader.Read(document.Reference!) : document;
                    var tokenization = markdownTokenizer.Tokenize(source.Text);
                    var result = parser.Parse(tokenization);
                    var sentences = result.Sentences.ToArray();
                    var unmapped = DocumentCoverage.Unmapped(result);
                    var success = IsSuccessful(sentences, documentMode) && (!documentMode || unmapped.Count == 0);
                    if (success) passed++; else failed++;
                    sentenceCount += sentences.Length;
                    understoodCount += sentences.Count(sentence => sentence.Understood);
                    partialCount += sentences.Count(sentence => sentence.Status == SentenceParseStatus.Partial);
                    unmappedCount += unmapped.Count;
                    var notices = source.ConversionDiagnostics.Concat(tokenization.Diagnostics).ToArray();
                    var item = new JsonObject
                    {
                        ["source"] = source.Reference,
                        ["passed"] = success,
                        ["unmappedCount"] = unmapped.Count,
                        ["document"] = new AstJson(jsonOptions).Convert(result)
                    };
                    if (notices.Length > 0)
                        item["conversionDiagnostics"] = JsonSerializer.SerializeToNode(notices,
                            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                    results.Add(item);
                    foreach (var notice in notices)
                        Console.Error.WriteLine($"{notice.Stage} {notice.Severity} {notice.Code}: {notice.Message}" +
                            (notice.SourceLocation is null ? "" : $" ({notice.SourceLocation})"));
                    failures.Add(new DocumentFailures(source.Reference, result.Diagnostics)
                    {
                        ConversionDiagnostics = notices
                    });
                }
                catch (Exception exception) when (documentMode && exception is IOException or ArgumentException or FormatException or NotSupportedException)
                {
                    failed++;
                    results.Add(new JsonObject { ["source"] = document.Reference, ["passed"] = false, ["error"] = exception.Message });
                    failures.Add(new DocumentFailures(document.Reference, [])
                    {
                        ConversionDiagnostics = [new ConversionDiagnostic("corpus", "document-error", "Error", exception.Message, null, null)]
                    });
                    Console.Error.WriteLine($"Cannot process {document.Reference}: {exception.Message}");
                }
            }
            Console.WriteLine($"\nInput items: {documents.Length}");
            Console.WriteLine($"Passed: {passed} ({100.0 * passed / documents.Length:F1}%)");
            Console.WriteLine($"Failed: {failed} ({100.0 * failed / documents.Length:F1}%)");
            Console.WriteLine($"Sentences: {sentenceCount}, understood: {understoodCount}, partial: {partialCount}");
            Console.WriteLine($"Unmapped tables/math: {unmappedCount}");
            File.WriteAllText(jsonPath, results.ToJsonString(new JsonSerializerOptions { WriteIndented = true, MaxDepth = 1024 }), new UTF8Encoding(false));
            Console.WriteLine($"Results JSON: {Path.GetFullPath(jsonPath)}");
            if (reportPath is not null)
                FailureReport.Write(reportPath, failures);
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or FormatException or DecoderFallbackException or JsonException or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine($"Cannot process input: {exception.Message}");
            return 1;
        }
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
        documentMode ? sentences.All(sentence => sentence.Understood) : sentences.Count == 1 && sentences[0].Understood;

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
