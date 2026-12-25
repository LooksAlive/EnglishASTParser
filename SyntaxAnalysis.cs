namespace HIVE;

// Derives explicit structure (heads, determiners, premodifiers, list members) for noun phrases.
internal static class NounPhraseAnalyzer
{
    public static NounPhraseNode Analyze(NounPhraseNode phrase)
    {
        var segments = new List<List<Token>> { new() };
        Token? conjunction = null;
        foreach (var token in phrase.Tokens)
        {
            if (TokenCursor.IsComma(token))
            {
                segments.Add([]);
            }
            else if (token.Kind is TokenKind.Symbol or TokenKind.Punctuation && token.Text == "&" ||
                     token.Kind == TokenKind.Word && TokenCursor.HasKind(token, WordKind.Conjunction) &&
                     token.Text.ToLowerInvariant() is "and" or "or" or "but" or "nor")
            {
                conjunction ??= token;
                if (segments[^1].Count > 0)
                    segments.Add([]);
            }
            else if (token.Kind is TokenKind.Word or TokenKind.UnknownWord or TokenKind.Number)
            {
                segments[^1].Add(token);
            }
        }
        segments.RemoveAll(segment => segment.Count == 0);
        if (segments.Count == 0)
            return phrase;

        var first = Describe(phrase, segments[0]);
        var conjuncts = segments.Skip(1)
            .Select(segment => Describe(new NounPhraseNode(SpanOf(segment), segment), segment))
            .ToArray();
        return first with { Conjunction = conjunction, Conjuncts = conjuncts };
    }

    private static NounPhraseNode Describe(NounPhraseNode phrase, List<Token> segment)
    {
        // Prefer a real noun over trailing adverbial nouns ("a report yesterday").
        var headIndex = segment.FindLastIndex(token =>
            (TokenCursor.IsNominalHead(token) || token.Kind == TokenKind.UnknownWord) &&
            !(TokenCursor.HasKind(token, WordKind.Adverb) && !TokenCursor.HasKind(token, WordKind.Pronoun)));
        if (headIndex < 0)
            headIndex = segment.FindLastIndex(token => TokenCursor.IsNominalHead(token));
        if (headIndex < 0)
            headIndex = segment.Count - 1;

        var before = segment.Take(headIndex).ToList();
        var determiners = before.TakeWhile(token =>
            token.Kind == TokenKind.Number || TokenCursor.HasKind(token, WordKind.Determiner)).ToArray();
        return phrase with
        {
            Head = segment[headIndex],
            Determiners = determiners,
            Adjectives = before.Skip(determiners.Length).ToArray()
        };
    }

    private static Location SpanOf(List<Token> tokens) =>
        new(tokens[0].Location.Start, tokens[^1].Location.End - tokens[0].Location.Start);
}

internal static class ClauseArguments
{
    private static readonly HashSet<string> LinkingVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "be", "become", "seem", "appear", "remain", "stay", "feel", "look", "sound"
    };

    public static bool IsLinking(VerbPhraseNode verb) =>
        verb.Head is { } head && head.Words.Any(word => word.Kind == WordKind.Verb && LinkingVerbs.Contains(word.Lemma));

    public static IReadOnlyList<ArgumentNode> Resolve(ClauseNode clause)
    {
        var phrases = new List<NounPhraseNode>();
        if (clause.Object is not null)
            phrases.Add(clause.Object);
        phrases.AddRange(clause.Complements);
        if (phrases.Count == 0)
            return [];

        var linking = IsLinking(clause.Verb);
        var arguments = new List<ArgumentNode>();
        for (var i = 0; i < phrases.Count; i++)
        {
            var role = linking ? GrammaticalRole.SubjectComplement
                : phrases.Count == 1 ? GrammaticalRole.DirectObject
                : i == 0 ? GrammaticalRole.IndirectObject
                : i == 1 ? GrammaticalRole.DirectObject
                : GrammaticalRole.ObjectComplement;
            arguments.Add(new ArgumentNode(phrases[i].Location, role, phrases[i]));
        }
        return arguments;
    }
}
