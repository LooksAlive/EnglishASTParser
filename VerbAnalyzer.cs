namespace HIVE;

internal sealed record VerbInfo(
    string Text, string Lemma, Location Location, Tense Tense, Aspect Aspect, bool IsNegated,
    Modality Modality, Certainty Certainty, Voice Voice, bool IsLinking);

// Derives tense, aspect, voice, negation, modality and certainty from a verb phrase and nearby adverbs.
internal static class VerbAnalyzer
{
    private static readonly HashSet<string> PastForms = new() { "was", "were", "had", "did" };
    private static readonly HashSet<string> PresentForms = new() { "is", "am", "are", "has", "does" };
    private static readonly HashSet<string> NegationWords = new() { "not", "never", "cannot", "neither", "nor" };

    private static readonly Dictionary<string, Certainty> CertaintyAdverbs = new()
    {
        ["probably"] = Certainty.Probable, ["likely"] = Certainty.Probable, ["presumably"] = Certainty.Probable,
        ["apparently"] = Certainty.Probable, ["possibly"] = Certainty.Possible, ["perhaps"] = Certainty.Possible,
        ["maybe"] = Certainty.Possible, ["conceivably"] = Certainty.Possible, ["definitely"] = Certainty.Certain,
        ["certainly"] = Certainty.Certain, ["surely"] = Certainty.Certain
    };

    public static bool IsNegationOrCertaintyWord(string text) =>
        NegationWords.Contains(text.ToLowerInvariant()) || CertaintyAdverbs.ContainsKey(text.ToLowerInvariant());

    public static VerbInfo Analyze(VerbPhraseNode phrase, IEnumerable<Token> nearbyAdverbs)
    {
        var head = phrase.Head ?? phrase.Tokens[^1];
        var lemma = LemmaOf(head);
        var auxiliaries = phrase.Tokens.TakeWhile(token => token != head).Where(TokenCursor.IsAuxiliary).ToList();
        var auxiliaryLemmas = auxiliaries.Select(LemmaOf).ToList();
        var all = phrase.Tokens.Concat(nearbyAdverbs).ToList();

        var negated = all.Any(token => NegationWords.Contains(token.Text.ToLowerInvariant()) || TokenCursor.IsNegatedAuxiliary(token));

        var certainty = Certainty.Certain;
        foreach (var token in all)
            if (CertaintyAdverbs.TryGetValue(token.Text.ToLowerInvariant(), out var stated))
                certainty = stated;
        var modality = Modality.None;
        foreach (var auxiliary in auxiliaryLemmas)
        {
            modality = auxiliary switch
            {
                "can" or "could" => Modality.Ability,
                "may" or "might" => Modality.Possibility,
                "must" => Modality.Necessity,
                "should" or "ought" => Modality.Obligation,
                "would" => Modality.Hypothetical,
                _ => modality
            };
            if (auxiliary is "may" or "might" or "could" && certainty == Certainty.Certain)
                certainty = Certainty.Possible;
        }

        var future = auxiliaryLemmas.Any(auxiliary => auxiliary is "will" or "shall");
        var finite = auxiliaries.Count > 0 ? auxiliaries[0] : head;
        var tense = future ? Tense.Future
            : IsModal(LemmaOf(finite)) ? Tense.Present
            : IsPastForm(finite, LemmaOf(finite)) ? Tense.Past
            : Tense.Present;

        var headText = head.Text.ToLowerInvariant();
        var aspect = auxiliaryLemmas.Contains("have") && lemma != "have" || (auxiliaryLemmas.Contains("have") && headText is "been" or "had")
            ? Aspect.Perfect
            : headText.EndsWith("ing") && auxiliaryLemmas.Contains("be") ? Aspect.Progressive
            : Aspect.Simple;

        var passive = auxiliaryLemmas.Contains("be") && lemma != "be" && !headText.EndsWith("ing") && IsPastForm(head, lemma);

        return new VerbInfo(TextOf(phrase.Tokens), lemma, phrase.Location, tense, aspect, negated, modality, certainty,
            passive ? Voice.Passive : Voice.Active, ClauseArguments.IsLinking(phrase));
    }

    public static string LemmaOf(Token token)
    {
        if (token.Words.FirstOrDefault(word => word.Kind == WordKind.Verb) is { } verb)
            return verb.Lemma.ToLowerInvariant();

        var text = TokenCursor.NormalizeApostrophes(token.Text).ToLowerInvariant();
        if (TokenCursor.IsPronounContraction(token))
            return text[(text.IndexOf('\'') + 1)..] switch
            {
                "ve" => "have",
                "ll" => "will",
                "d" => "would",
                _ => "be"
            };
        if (TokenCursor.IsNegatedAuxiliary(token))
            return text switch
            {
                "cannot" or "can't" => "can",
                "won't" => "will",
                _ => text[..^3] switch
                {
                    "is" or "are" or "was" or "were" or "ai" => "be",
                    "has" or "have" or "had" => "have",
                    "does" or "do" or "did" => "do",
                    var other => other
                }
            };
        return text;
    }

    private static bool IsModal(string lemma) =>
        lemma is "can" or "could" or "may" or "might" or "must" or "should" or "would" or "will" or "shall" or "ought";

    // Irregular past tense and participles are recognised as "not the lemma, not -s, not -ing".
    private static bool IsPastForm(Token token, string lemma)
    {
        var text = TokenCursor.NormalizeApostrophes(token.Text).ToLowerInvariant();
        if (PastForms.Contains(text))
            return true;
        if (PresentForms.Contains(text) || text == lemma || text.EndsWith("ing") || text.EndsWith("s") || text.Contains('\''))
            return false;
        return true;
    }

    public static string TextOf(IEnumerable<Token> tokens) =>
        string.Join(" ", tokens.Where(token => token.Kind != TokenKind.Whitespace).Select(token => token.Text));
}
