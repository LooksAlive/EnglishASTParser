using System.Text;
using System.Text.Json;

namespace HIVE;

partial class Program
{
    private const int MaxExamplesPerOutcome = 3;

    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        try
        {
            string? inputPath = null;
            string? reportPath = null;
            string? inputText = null;
            var jsonOptions = new AstJsonOptions();
            for (var i = 0; i < args.Length; i++)
            {
                if (args[i] == "--input" && inputPath is null && i + 1 < args.Length)
                    inputPath = args[++i];
                else if (args[i] == "--report" && reportPath is null && i + 1 < args.Length)
                    reportPath = args[++i];
                else if (args[i] == "--text" && inputText is null && i + 1 < args.Length)
                    inputText = args[++i];
                else if (args[i] == "--json-words")
                    jsonOptions = jsonOptions with { IncludeWords = true };
                else if (args[i] == "--json-locations")
                    jsonOptions = jsonOptions with { IncludeLocations = true };
                else
                    throw new ArgumentException("Usage: HIVE [--input <file>] [--report <new-json-file>] [--json-words] [--json-locations]");
            }

            var documents = inputText is not null ? new[] { new SourceDocument(inputText, null) }
                : inputPath is null ? ReadSentences() : [DocumentReader.Read(inputPath)];

            var wordNetPath = Path.Combine(AppContext.BaseDirectory, "english-wordnet-2025", "oewn2025");
            var database = WordNetReader.Read(wordNetPath);
            var tokenizer = new Tokenizer(new WordMatcher(database));
            var markdownTokenizer = new MarkdownTokenizer(tokenizer);
            var parser = new Parser();
            var failures = new List<DocumentFailures>();
            var passed = 0;
            var failed = 0;

            foreach (var document in documents)
            {
                var tokenization = markdownTokenizer.Tokenize(document.Text);
                var tokens = tokenization.Tokens;
                var result = parser.Parse(tokens);
                var sentences = result.Document.Paragraphs.SelectMany(paragraph => paragraph.Sentences).ToArray();
                var success = sentences.Length == 1 && (sentences[0].Clause is not null || sentences[0].Fragment is not null);
                var outcomeCount = success ? ++passed : ++failed;
                if (outcomeCount <= MaxExamplesPerOutcome)
                {
                    Console.WriteLine(success ? "\nPASSED example:" : "\nFAILED example:");
                    PrintDocument(document.Text, tokens, result, jsonOptions);
                }
                var notices = document.ConversionDiagnostics.Concat(tokenization.Diagnostics).ToArray();
                foreach (var notice in notices)
                    Console.Error.WriteLine($"{notice.Stage} {notice.Severity} {notice.Code}: {notice.Message}" +
                        (notice.SourceLocation is null ? "" : $" ({notice.SourceLocation})"));
                failures.Add(new DocumentFailures(document.Reference, result.Diagnostics)
                {
                    ConversionDiagnostics = notices
                });
            }
            Console.WriteLine($"\nInput items: {documents.Length}");
            Console.WriteLine($"Passed: {passed} ({100.0 * passed / documents.Length:F1}%)");
            Console.WriteLine($"Failed: {failed} ({100.0 * failed / documents.Length:F1}%)");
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
            // Numeric references such as "[1 - 3]" or "[3 – 5]" carry no structure; items made only of them are dropped.
            var text = NumericReference().Replace(sentences[i], "").Trim();
            if (text.Any(char.IsLetter))
                documents.Add(new SourceDocument(text, $"{sentencesPath}#{i}"));
        }
        return documents.ToArray();
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\s*\[\s*\d+(?:\s*[-,\u2013\u2014]\s*\d+)*\s*\]")]
    private static partial System.Text.RegularExpressions.Regex NumericReference();

    private static void PrintDocument(string text, IReadOnlyList<Token> tokens, ParseResult result, AstJsonOptions jsonOptions)
    {
        Console.WriteLine($"\nSentence: {text}");
        Console.WriteLine($"Tokens: {string.Join(" | ", tokens.Where(token => token.Kind != TokenKind.Whitespace).Select(token => token.Text))}");

        var recognized = tokens
            .Where(token => token.Words.Count > 0)
            .Select(token => token.Text);
        Console.WriteLine($"Recognized words: {string.Join(", ", recognized.DefaultIfEmpty("none"))}");
        if (jsonOptions.IncludeWords)
            Console.WriteLine("Lexicon: " + string.Join(" | ", tokens.Where(token => token.Kind != TokenKind.Whitespace)
                .Select(token => $"{token.Text}={string.Join("/", token.Words.Select(word => word.Kind).Distinct())}")));
        Console.WriteLine($"AST: {result.Document.Paragraphs.Count} paragraph(s), " +
            $"{result.Document.Paragraphs.Sum(paragraph => paragraph.Sentences.Count)} sentence(s); " +
            $"{result.Diagnostics.Count} diagnostic(s).");
        Console.WriteLine("AST (JSON):");
        Console.WriteLine(AstJson.Serialize(result, jsonOptions));
    }
}
