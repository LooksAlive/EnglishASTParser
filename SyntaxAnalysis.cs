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
            else if (token.Kind == TokenKind.Word && TokenCursor.HasKind(token, WordKind.Conjunction) &&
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
            TokenCursor.IsNominalHead(token) && !(TokenCursor.HasKind(token, WordKind.Adverb) && !TokenCursor.HasKind(token, WordKind.Pronoun)));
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

    public static IReadOnlyList<ArgumentNode> Resolve(ClauseNode clause)
    {
        var phrases = new List<NounPhraseNode>();
        if (clause.Object is not null)
            phrases.Add(clause.Object);
        phrases.AddRange(clause.Complements);
        if (phrases.Count == 0)
            return [];

        var linking = clause.Verb.Head is { } head && head.Words.Any(word => word.Kind == WordKind.Verb && LinkingVerbs.Contains(word.Lemma));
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

// Linear views over the tree, for linking later sentences to the entities mentioned in earlier ones.
public static class SyntaxWalker
{
    // Every noun phrase of the sentence in reading order, including those nested in prepositional phrases and subordinates.
    public static IReadOnlyList<NounPhraseNode> NounPhrases(SentenceNode sentence)
    {
        var found = new List<NounPhraseNode>();
        if (sentence.Clause is not null)
            Collect(sentence.Clause, found);
        foreach (var coordination in sentence.Coordinations)
            Collect(coordination.Clause, found);
        if (sentence.Fragment is { } fragment)
        {
            Collect(fragment.Head, found);
            foreach (var modifier in fragment.Modifiers)
                Collect(modifier.Object, found);
            foreach (var apposition in fragment.Appositions)
                Collect(apposition, found);
        }
        return found.OrderBy(phrase => phrase.Location.Start).ToArray();
    }

    private static void Collect(ClauseNode clause, List<NounPhraseNode> found)
    {
        foreach (var leadIn in clause.LeadIns)
            Collect(leadIn, found);
        Collect(clause.Subject, found);
        foreach (var argument in clause.Arguments)
            Collect(argument.Value, found);
        foreach (var modifier in clause.Modifiers)
            Collect(modifier.Object, found);
        foreach (var adjunct in clause.Adjuncts)
            Collect(adjunct, found);
        foreach (var infinitive in clause.Infinitives)
        {
            if (infinitive.Object is not null)
                Collect(infinitive.Object, found);
            foreach (var modifier in infinitive.Modifiers)
                Collect(modifier.Object, found);
        }
        foreach (var subordinate in clause.Subordinates)
            Collect(subordinate.Clause, found);
        foreach (var coordination in clause.PredicateCoordinations)
            Collect(coordination.Clause, found);
    }

    private static void Collect(AdverbialNode adverbial, List<NounPhraseNode> found)
    {
        if (adverbial.Phrase is not null)
            Collect(adverbial.Phrase.Object, found);
        if (adverbial.Clause is not null)
            Collect(adverbial.Clause.Clause, found);
    }

    private static void Collect(NounPhraseNode phrase, List<NounPhraseNode> found)
    {
        if (phrase.Tokens.Count == 0)
            return;
        found.Add(phrase);
        foreach (var modifier in phrase.Modifiers)
            Collect(modifier.Object, found);
    }
}
