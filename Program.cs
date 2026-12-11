using System.Text;
using System.Text.Json;

namespace HIVE;

class Program
{
    static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;

        try
        {
            var sentencesPath = Path.Combine(AppContext.BaseDirectory, "sentences.json");
            string[] sentences;
            using (var file = File.OpenRead(sentencesPath))
                sentences = JsonSerializer.Deserialize<string[]>(file)
                    ?? throw new InvalidDataException("sentences.json must contain a JSON array of sentences.");
            if (sentences.Length == 0)
                throw new InvalidDataException("sentences.json must contain at least one sentence.");
            for (var i = 0; i < sentences.Length; i++)
                if (string.IsNullOrWhiteSpace(sentences[i]))
                    throw new InvalidDataException($"sentences.json: sentence {i + 1} must be a non-empty string.");

            var wordNetPath = Path.Combine(AppContext.BaseDirectory, "english-wordnet-2025", "oewn2025");
            var database = WordNetReader.Read(wordNetPath);
            var tokenizer = new Tokenizer(new WordMatcher(database));

            foreach (var sentence in sentences)
                PrintSentence(sentence, tokenizer);
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or FormatException or DecoderFallbackException or JsonException)
        {
            Console.Error.WriteLine($"Cannot read WordNet or sentences.json: {exception.Message}");
            return 1;
        }
    }

    private static void PrintSentence(string sentence, Tokenizer tokenizer)
    {
        var tokens = tokenizer.Tokenize(sentence);
        Console.WriteLine($"\nSentence: {sentence}");
        Console.WriteLine($"Tokens: {string.Join(" | ", tokens.Select(token => token.Text))}");

        var recognized = tokens
            .Where(token => token.Words.Count > 0)
            .Select(token => token.Text);
        Console.WriteLine($"Recognized words: {string.Join(", ", recognized.DefaultIfEmpty("none"))}");
    }
}
