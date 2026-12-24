using System.Text.Json;
using System.Text.Json.Serialization;

namespace HIVE;

public sealed record GrammarExpectation(string Text, SentenceParseStatus Status, string? Subject, string? Action, string? Object,
    bool Markdown = false, string? TargetSentence = null);
public sealed record BenchmarkCaseResult(string Text, bool Matches, IReadOnlyList<string> Differences);
public sealed record BenchmarkResult(IReadOnlyList<BenchmarkCaseResult> Cases)
{
    public int Matches => Cases.Count(item => item.Matches);
}

public static class CorrectnessBenchmark
{
    public static IReadOnlyList<GrammarExpectation> Read(string path)
    {
        using var stream = File.OpenRead(path);
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new JsonStringEnumConverter());
        var cases = JsonSerializer.Deserialize<GrammarExpectation[]>(stream, options)
            ?? throw new InvalidDataException("Benchmark must be a JSON array.");
        if (cases.Length == 0 || cases.Any(item => item is null || string.IsNullOrWhiteSpace(item.Text) || !Enum.IsDefined(item.Status)))
            throw new InvalidDataException("Benchmark cases require non-empty text and a valid status.");
        return cases;
    }

    public static BenchmarkResult Evaluate(IEnumerable<GrammarExpectation> cases, Tokenizer tokenizer)
    {
        ArgumentNullException.ThrowIfNull(cases);
        ArgumentNullException.ThrowIfNull(tokenizer);
        var results = new List<BenchmarkCaseResult>();
        foreach (var expected in cases)
        {
            if (expected is null || string.IsNullOrWhiteSpace(expected.Text) || !Enum.IsDefined(expected.Status))
                throw new ArgumentException("Benchmark cases require non-empty text and a valid status.", nameof(cases));
            var document = expected.Markdown
                ? new Parser().Parse(new MarkdownTokenizer(tokenizer).Tokenize(expected.Text))
                : new Parser().Parse(tokenizer.Tokenize(expected.Text));
            var sentences = document.Sentences.Where(sentence => expected.TargetSentence is null ||
                sentence.Text.Trim().Equals(expected.TargetSentence, StringComparison.Ordinal)).ToArray();
            var differences = new List<string>();
            if (sentences.Length != 1)
                differences.Add($"Expected one matching sentence, found {sentences.Length}.");
            else
            {
                var sentence = sentences[0];
                if (sentence.Status != expected.Status) differences.Add($"Status: expected {expected.Status}, got {sentence.Status}.");
                var action = sentence.Nodes.OfType<ActionStatementNode>().FirstOrDefault();
                Check("Subject", expected.Subject, action?.Subject?.Text, differences);
                Check("Action", expected.Action, action?.Action.Text, differences);
                Check("Object", expected.Object, action?.Arguments.FirstOrDefault(argument => argument.Role == ArgumentRole.DirectObject)?.Value.Text, differences);
            }
            results.Add(new BenchmarkCaseResult(expected.Text, differences.Count == 0, differences));
        }
        return new BenchmarkResult(results);
    }

    private static void Check(string name, string? expected, string? actual, List<string> differences)
    {
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
            differences.Add($"{name}: expected '{expected ?? "<none>"}', got '{actual ?? "<none>"}'.");
    }
}