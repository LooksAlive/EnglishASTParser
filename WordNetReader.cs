using System.Globalization;
using System.Text;

namespace HIVE;

public static class WordNetReader
{
    private static readonly (string File, WordKind Kind)[] PartsOfSpeech =
    [
        ("noun", WordKind.Noun),
        ("verb", WordKind.Verb),
        ("adj", WordKind.Adjective),
        ("adv", WordKind.Adverb)
    ];

    public static WordNetDatabase Read(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var synsets = new Dictionary<WordNetSynsetId, WordNetSynset>();
        var entries = new Dictionary<(string, WordKind), WordNetEntry>();
        var exceptions = new Dictionary<(string, WordKind), WordNetException>();

        foreach (var (file, kind) in PartsOfSpeech)
            ReadSynsets(Path.Combine(directory, $"data.{file}"), kind, synsets);

        foreach (var (file, kind) in PartsOfSpeech)
        {
            ReadEntries(Path.Combine(directory, $"index.{file}"), kind, synsets, entries);
            ReadExceptions(Path.Combine(directory, $"{file}.exc"), kind, exceptions);
        }

        var senses = ReadSenses(Path.Combine(directory, "index.sense"), synsets);
        foreach (var synset in synsets.Values)
        {
            foreach (var pointer in synset.Pointers)
            {
                if (!synsets.TryGetValue(pointer.Target, out var target))
                    throw new FormatException($"Synset {synset.Id} references missing synset {pointer.Target}.");
                if (pointer.SourceWordNumber > synset.Words.Count || pointer.TargetWordNumber > target.Words.Count)
                    throw new FormatException($"Synset {synset.Id} contains an out-of-range relation word number.");
            }
        }

        return new WordNetDatabase(synsets, entries, senses, exceptions);
    }

    private static void ReadSynsets(
        string path, WordKind expectedKind, Dictionary<WordNetSynsetId, WordNetSynset> synsets)
    {
        foreach (var (line, number) in ReadLines(path))
        {
            var separator = line.IndexOf('|');
            var fields = new RecordFields(separator < 0 ? line : line[..separator], path, number);
            if (separator < 0)
                throw fields.Error("Missing gloss separator '|'.");

            var offset = fields.ReadNumber();
            var lexicographerFile = fields.ReadNumber();
            var tag = fields.Read();
            var kind = ReadKind(tag, fields);
            if (kind != expectedKind)
                throw fields.Error("Part of speech does not match the data file.");

            var words = new List<WordNetSynsetWord>();
            var wordCount = fields.ReadCount(hexadecimal: true);
            if (wordCount == 0)
                throw fields.Error("A synset must contain words.");
            for (var i = 0; i < wordCount; i++)
            {
                var lemma = fields.Read();
                AdjectivePosition? position = null;
                foreach (var (suffix, value) in AdjectivePositions)
                {
                    if (lemma.EndsWith(suffix, StringComparison.Ordinal))
                    {
                        lemma = lemma[..^suffix.Length];
                        position = value;
                        break;
                    }
                }
                words.Add(new WordNetSynsetWord(lemma, fields.ReadNumber(hexadecimal: true), position));
            }

            var pointers = new List<WordNetPointer>();
            var pointerCount = fields.ReadCount();
            for (var i = 0; i < pointerCount; i++)
            {
                var symbol = fields.Read();
                var targetOffset = fields.ReadNumber();
                var targetKind = ReadKind(fields.Read(), fields);
                var wordNumbers = fields.ReadNumber(hexadecimal: true);
                if (wordNumbers > ushort.MaxValue)
                    throw fields.Error("Relation word numbers must fit in four hexadecimal digits.");
                pointers.Add(new WordNetPointer(symbol, new WordNetSynsetId(targetOffset, targetKind),
                    wordNumbers >> 8, wordNumbers & 0xff));
            }

            var frames = new List<WordNetVerbFrame>();
            // This OEWN export omits the entire frame block for some frameless verbs.
            if (kind == WordKind.Verb && fields.HasMore)
            {
                var frameCount = fields.ReadCount();
                for (var i = 0; i < frameCount; i++)
                {
                    if (fields.Read() != "+")
                        throw fields.Error("Expected '+' before a verb frame.");
                    var frameNumber = fields.ReadNumber();
                    var wordNumber = fields.ReadNumber(hexadecimal: true);
                    if (frameNumber == 0 || wordNumber > words.Count)
                        throw fields.Error("Invalid verb frame or word number.");
                    frames.Add(new WordNetVerbFrame(frameNumber, wordNumber));
                }
            }
            fields.EnsureEnd();

            var id = new WordNetSynsetId(offset, kind);
            var synset = new WordNetSynset(id, lexicographerFile, tag == "s",
                words.AsReadOnly(), pointers.AsReadOnly(), frames.AsReadOnly(), line[(separator + 1)..].Trim());
            if (!synsets.TryAdd(id, synset))
                throw fields.Error($"Duplicate synset {id}.");
        }

        if (!synsets.Keys.Any(id => id.Kind == expectedKind))
            throw new FormatException($"WordNet data file contains no synsets: {path}.");
    }

    private static readonly (string Suffix, AdjectivePosition Position)[] AdjectivePositions =
    [
        ("(a)", AdjectivePosition.Attributive),
        ("(p)", AdjectivePosition.Predicative),
        ("(ip)", AdjectivePosition.ImmediatelyPostnominal)
    ];

    private static void ReadEntries(
        string path, WordKind expectedKind,
        Dictionary<WordNetSynsetId, WordNetSynset> synsets,
        Dictionary<(string, WordKind), WordNetEntry> entries)
    {
        var count = 0;
        foreach (var (line, number) in ReadLines(path))
        {
            var fields = new RecordFields(line, path, number);
            var lemma = fields.Read();
            var kind = ReadKind(fields.Read(), fields);
            if (kind != expectedKind)
                throw fields.Error("Part of speech does not match the index file.");
            var synsetCount = fields.ReadCount();
            var pointerCount = fields.ReadCount();
            var symbols = new List<string>();
            for (var i = 0; i < pointerCount; i++)
                symbols.Add(fields.Read());
            var senseCount = fields.ReadNumber();
            var taggedSenseCount = fields.ReadNumber();
            if (synsetCount == 0 || senseCount != synsetCount || taggedSenseCount > senseCount)
                throw fields.Error("Inconsistent sense counts.");

            var meanings = new List<WordNetSynset>();
            for (var i = 0; i < synsetCount; i++)
            {
                var id = new WordNetSynsetId(fields.ReadNumber(), kind);
                if (!synsets.TryGetValue(id, out var synset))
                    throw fields.Error($"Index references missing synset {id}.");
                meanings.Add(synset);
            }
            fields.EnsureEnd();

            var entry = new WordNetEntry(lemma, kind, symbols.AsReadOnly(), taggedSenseCount, meanings.AsReadOnly());
            if (!entries.TryAdd((WordNetDatabase.Normalize(lemma), kind), entry))
                throw fields.Error($"Duplicate index entry {lemma}/{kind}.");
            count++;
        }
        if (count == 0)
            throw new FormatException($"WordNet index contains no entries: {path}.");
    }

    private static Dictionary<string, WordNetSense> ReadSenses(
        string path, Dictionary<WordNetSynsetId, WordNetSynset> synsets)
    {
        var senses = new Dictionary<string, WordNetSense>(StringComparer.Ordinal);
        foreach (var (line, number) in ReadLines(path))
        {
            var fields = new RecordFields(line, path, number);
            var key = fields.Read();
            var delimiter = key.LastIndexOf('%');
            if (delimiter < 1 || delimiter + 2 >= key.Length || key[delimiter + 2] != ':')
                throw fields.Error("Invalid sense key.");
            var kind = key[delimiter + 1] switch
            {
                '1' => WordKind.Noun,
                '2' => WordKind.Verb,
                '3' or '5' => WordKind.Adjective,
                '4' => WordKind.Adverb,
                _ => throw fields.Error("Invalid sense-key part of speech.")
            };
            var id = new WordNetSynsetId(fields.ReadNumber(), kind);
            var senseNumber = fields.ReadNumber();
            var tagCount = fields.ReadNumber();
            fields.EnsureEnd();
            if (senseNumber == 0 || !synsets.TryGetValue(id, out var synset))
                throw fields.Error($"Invalid sense number or missing synset {id}.");
            if (!senses.TryAdd(key, new WordNetSense(key, synset, senseNumber, tagCount)))
                throw fields.Error($"Duplicate sense key {key}.");
        }
        if (senses.Count == 0)
            throw new FormatException($"WordNet sense index contains no entries: {path}.");
        return senses;
    }

    private static void ReadExceptions(
        string path, WordKind kind, Dictionary<(string, WordKind), WordNetException> exceptions)
    {
        foreach (var (line, number) in ReadLines(path))
        {
            var fields = new RecordFields(line, path, number);
            var form = fields.Read();
            var lemmas = new List<string>();
            while (fields.HasMore)
                lemmas.Add(fields.Read());
            if (lemmas.Count == 0)
                throw fields.Error("An exception must contain at least one base form.");

            var key = (WordNetDatabase.Normalize(form), kind);
            if (exceptions.TryGetValue(key, out var previous))
                lemmas.InsertRange(0, previous.Lemmas);
            exceptions[key] = new WordNetException(form, kind, lemmas.Distinct(StringComparer.Ordinal).ToList().AsReadOnly());
        }
    }

    private static WordKind ReadKind(string tag, RecordFields fields) => tag switch
    {
        "n" => WordKind.Noun,
        "v" => WordKind.Verb,
        "a" or "s" => WordKind.Adjective,
        "r" => WordKind.Adverb,
        _ => throw fields.Error($"Unknown part-of-speech tag '{tag}'.")
    };

    private static IEnumerable<(string Text, int Number)> ReadLines(string path)
    {
        var number = 0;
        foreach (var line in File.ReadLines(path, new UTF8Encoding(false, true)))
        {
            number++;
            if (!string.IsNullOrWhiteSpace(line) && !line.StartsWith("  ", StringComparison.Ordinal))
                yield return (line, number);
        }
    }

    private sealed class RecordFields(string text, string path, int lineNumber)
    {
        private readonly string[] _fields = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        private int _position;

        public bool HasMore => _position < _fields.Length;

        public string Read() => HasMore ? _fields[_position++] : throw Error("Unexpected end of record.");

        public int ReadNumber(bool hexadecimal = false)
        {
            var value = Read();
            var style = hexadecimal ? NumberStyles.AllowHexSpecifier : NumberStyles.None;
            if (!int.TryParse(value, style, CultureInfo.InvariantCulture, out var number) || number < 0)
                throw Error($"Invalid {(hexadecimal ? "hexadecimal" : "decimal")} number '{value}'.");
            return number;
        }

        public int ReadCount(bool hexadecimal = false)
        {
            var count = ReadNumber(hexadecimal);
            if (count > _fields.Length - _position)
                throw Error("Count exceeds the remaining record fields.");
            return count;
        }

        public void EnsureEnd()
        {
            if (HasMore)
                throw Error("Unexpected fields at the end of the record.");
        }

        public FormatException Error(string message) => new($"{path}:{lineNumber}: {message}");
    }
}
