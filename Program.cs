using System.Text;
using System.Text.Json;

namespace HIVE;

class Program
{
    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        try
        {
            string? inputPath = null;
            string? reportPath = null;
            for (var i = 0; i < args.Length; i++)
            {
                if (args[i] == "--input" && inputPath is null && i + 1 < args.Length)
                    inputPath = args[++i];
                else if (args[i] == "--report" && reportPath is null && i + 1 < args.Length)
                    reportPath = args[++i];
                else
                    throw new ArgumentException("Usage: HIVE [--input <file>] [--report <new-json-file>]");
            }

            var documents = inputPath is null ? ReadSentences() : [DocumentReader.Read(inputPath)];

            var wordNetPath = Path.Combine(AppContext.BaseDirectory, "english-wordnet-2025", "oewn2025");
            var database = WordNetReader.Read(wordNetPath);
            var tokenizer = new Tokenizer(new WordMatcher(database));
            var markdownTokenizer = new MarkdownTokenizer(tokenizer);
            var parser = new Parser();
            var failures = new List<DocumentFailures>();

            foreach (var document in documents)
            {
                var tokenization = markdownTokenizer.Tokenize(document.Text);
                var tokens = tokenization.Tokens;
                var result = parser.Parse(tokens);
                PrintDocument(document.Text, tokens, result);
                var notices = document.ConversionDiagnostics.Concat(tokenization.Diagnostics).ToArray();
                foreach (var notice in notices)
                    Console.Error.WriteLine($"{notice.Stage} {notice.Severity} {notice.Code}: {notice.Message}" +
                        (notice.SourceLocation is null ? "" : $" ({notice.SourceLocation})"));
                failures.Add(new DocumentFailures(document.Reference, result.Diagnostics)
                {
                    ConversionDiagnostics = notices
                });
            }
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
        var documents = new SourceDocument[sentences.Length];
        for (var i = 0; i < sentences.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(sentences[i]))
                throw new InvalidDataException($"sentences.json: sentence {i + 1} must be a non-empty string.");
            documents[i] = new SourceDocument(sentences[i], $"{sentencesPath}#{i}");
        }
        return documents;
    }

    private static void PrintDocument(string text, IReadOnlyList<Token> tokens, ParseResult result)
    {
        Console.WriteLine($"\nSentence: {text}");
        Console.WriteLine($"Tokens: {string.Join(" | ", tokens.Where(token => token.Kind != TokenKind.Whitespace).Select(token => token.Text))}");

        var recognized = tokens
            .Where(token => token.Words.Count > 0)
            .Select(token => token.Text);
        Console.WriteLine($"Recognized words: {string.Join(", ", recognized.DefaultIfEmpty("none"))}");
        Console.WriteLine($"AST: {result.Document.Paragraphs.Count} paragraph(s), " +
            $"{result.Document.Paragraphs.Sum(paragraph => paragraph.Sentences.Count)} sentence(s); " +
            $"{result.Diagnostics.Count} unknown word(s).");
    }
}
