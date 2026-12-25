namespace HIVE;

public sealed class WordMatcher
{
    private static readonly WordKind[] PartsOfSpeech =
        [WordKind.Noun, WordKind.Verb, WordKind.Adjective, WordKind.Adverb];

    private static readonly (string Suffix, string Ending)[] NounRules =
    [
        ("s", ""), ("ses", "s"), ("xes", "x"), ("zes", "z"),
        ("ches", "ch"), ("shes", "sh"), ("men", "man"), ("ies", "y")
    ];

    private static readonly (string Suffix, string Ending)[] VerbRules =
    [
        ("s", ""), ("ies", "y"), ("es", "e"), ("es", ""),
        ("ed", "e"), ("ed", ""), ("ing", "e"), ("ing", "")
    ];

    private static readonly (string Suffix, string Ending)[] AdjectiveRules =
    [
        ("er", ""), ("est", ""), ("er", "e"), ("est", "e")
    ];

    private readonly WordNetDatabase _database;
    private readonly Dictionary<string, HashSet<WordKind>> _functionWords = new(StringComparer.Ordinal);

    public WordMatcher(WordNetDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);
        _database = database;

        // WordNet focuses on content words, not the closed classes needed by a parser.
        AddWords(WordKind.Pronoun, "i me you he him she her it we us they them myself yourself himself herself itself ourselves yourselves themselves who whom whose which that mine yours his hers ours theirs");
        AddWords(WordKind.Determiner, "a an the this that these those my your his her its our their some any no every each either neither both all much many few several what which whose");
        AddWords(WordKind.Preposition, "of in to for with on at from by about as into like through after over between out against during without before under around among per near");
        AddWords(WordKind.Conjunction, "and or but nor so yet for if because although though while when since unless until whether that as than");
        AddWords(WordKind.Particle, "to not");
        AddWords(WordKind.Verb, "can could may might must shall should will would");
    }

    public IReadOnlyList<Word> MatchWord(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (!text.Any(char.IsLetter) || text.Any(character => !IsWordCharacter(character)))
            return [];

        var normalized = WordNetDatabase.Normalize(text);
        var matches = new HashSet<Word>();

        if (_functionWords.TryGetValue(normalized, out var kinds))
            foreach (var kind in kinds)
                if (!_database.Entries.ContainsKey((normalized, kind)))
                    matches.Add(new Word(normalized.Replace('_', ' '), kind, null));

        foreach (var kind in PartsOfSpeech)
        {
            AddMatch(normalized, kind, matches);
            if (_database.Exceptions.TryGetValue((normalized, kind), out var exception))
            {
                foreach (var lemma in exception.Lemmas)
                    AddMatch(WordNetDatabase.Normalize(lemma), kind, matches);
                continue;
            }

            var rules = kind switch
            {
                WordKind.Noun => NounRules,
                WordKind.Verb => VerbRules,
                WordKind.Adjective => AdjectiveRules,
                _ => []
            };

            foreach (var (suffix, ending) in rules)
                if (normalized.Length > suffix.Length && normalized.EndsWith(suffix, StringComparison.Ordinal))
                    AddMatch(normalized[..^suffix.Length] + ending, kind, matches);
        }

        return matches.OrderBy(word => word.Kind)
            .ThenBy(word => word.Lemma, StringComparer.Ordinal).ToArray();
    }

    private static bool IsWordCharacter(char character) =>
        char.IsLetter(character) ||
        char.GetUnicodeCategory(character) is
            System.Globalization.UnicodeCategory.NonSpacingMark or
            System.Globalization.UnicodeCategory.SpacingCombiningMark or
            System.Globalization.UnicodeCategory.EnclosingMark ||
        char.IsWhiteSpace(character) ||
        character is '_' or '\'' or '\u2019' or '\u02BC' or '-' or '\u2010' or '\u2011';

    private void AddMatch(string lemma, WordKind kind, HashSet<Word> matches)
    {
        if (_database.Entries.TryGetValue((lemma, kind), out var entry))
            matches.Add(new Word(entry.Lemma.Replace('_', ' '), kind, entry));
    }

    private void AddWords(WordKind kind, string words)
    {
        foreach (var word in words.Split(' '))
        {
            if (!_functionWords.TryGetValue(word, out var kinds))
            {
                kinds = [];
                _functionWords.Add(word, kinds);
            }
            kinds.Add(kind);
        }
    }
}
