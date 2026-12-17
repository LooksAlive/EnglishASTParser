namespace HIVE;

public sealed class Parser
{
    public DocumentNode Parse(IReadOnlyList<Token> tokens)
    {
        var grammar = new GrammarParser().Parse(tokens);
        var paragraphs = grammar.Document.Paragraphs.Select(paragraph => new ParagraphNode(paragraph.Location,
            paragraph.Sentences.Select(BuildSentence).ToArray())).ToArray();
        return new DocumentNode(string.Concat(tokens.Select(token => token.Text)), paragraphs, grammar.Diagnostics);
    }

    private static SentenceNode BuildSentence(GrammarSentence sentence)
    {
        var nodes = new List<AstNode>();
        if (sentence.Clause is { } clause)
        {
            nodes.Add(BuildStatement(clause));
            nodes.AddRange(sentence.Coordinations.Select(coordination => BuildCoordination(coordination, false)));
        }
        else if (sentence.Fragment is { } fragment)
            nodes.Add(new FragmentExpressionNode(fragment.Location, BuildEntity(fragment.Head),
                fragment.Modifiers.Select(BuildModifier).ToArray(), fragment.Appositions.Select(BuildEntity).ToArray()));
        return new SentenceNode(sentence.Location, sentence.Tokens, nodes, nodes.Count > 0);
    }

    private static ActionStatementNode BuildStatement(ClauseNode clause, bool sharesSubject = false)
    {
        var adverbs = clause.LeadIns.Concat(clause.Adjuncts)
            .Where(adverbial => adverbial.Phrase is null && adverbial.Clause is null)
            .SelectMany(adverbial => adverbial.Tokens).ToArray();
        return new ActionStatementNode(clause.Location,
            sharesSubject || clause.Subject.Tokens.Count == 0 ? null : BuildEntity(clause.Subject),
            BuildAction(clause.Verb, adverbs))
        {
            Arguments = clause.Arguments.Select(argument => new ActionArgumentNode(argument.Location,
                argument.Role switch
                {
                    GrammaticalRole.DirectObject => ArgumentRole.DirectObject,
                    GrammaticalRole.IndirectObject => ArgumentRole.IndirectObject,
                    GrammaticalRole.SubjectComplement => ArgumentRole.SubjectComplement,
                    GrammaticalRole.ObjectComplement => ArgumentRole.ObjectComplement,
                    _ => throw new InvalidOperationException("Unexpected action argument role.")
                }, BuildEntity(argument.Value))).ToArray(),
            Modifiers = clause.Modifiers.Select(BuildModifier).ToArray(),
            LeadIns = clause.LeadIns.Select(BuildAdverbial).ToArray(),
            Adjuncts = clause.Adjuncts.Select(BuildAdverbial).ToArray(),
            Infinitives = clause.Infinitives.Select(infinitive => new InfinitiveExpressionNode(infinitive.Location,
                BuildAction(infinitive.Verb, []), infinitive.Object is null ? null : BuildEntity(infinitive.Object),
                infinitive.Modifiers.Select(BuildModifier).ToArray())).ToArray(),
            Subordinates = clause.Subordinates.Select(BuildSubordinate).ToArray(),
            Coordinations = clause.PredicateCoordinations.Select(coordination => BuildCoordination(coordination, true)).ToArray()
        };
    }

    private static EntityExpressionNode BuildEntity(NounPhraseNode phrase) =>
        new(phrase.Location, phrase.Tokens, phrase.Head)
        {
            Determiners = phrase.Determiners,
            Descriptors = phrase.Adjectives,
            Modifiers = phrase.Modifiers.Select(BuildModifier).ToArray(),
            Conjuncts = phrase.Conjuncts.Select(BuildEntity).ToArray(),
            Conjunction = phrase.Conjunction
        };

    private static ActionExpressionNode BuildAction(VerbPhraseNode phrase, IReadOnlyList<Token> adverbs)
    {
        var info = VerbAnalyzer.Analyze(phrase, adverbs);
        return new ActionExpressionNode(phrase.Location, phrase.Tokens, phrase.Head)
        {
            Lemma = info.Lemma, Tense = info.Tense, Aspect = info.Aspect, IsNegated = info.IsNegated,
            Modality = info.Modality, Certainty = info.Certainty, Voice = info.Voice
        };
    }

    private static PrepositionalModifierNode BuildModifier(PrepositionalPhraseNode phrase) =>
        new(phrase.Location, phrase.Preposition, BuildEntity(phrase.Object));

    private static AdverbialExpressionNode BuildAdverbial(AdverbialNode adverbial) =>
        new(adverbial.Location, adverbial.Tokens, adverbial.Phrase is null ? null : BuildModifier(adverbial.Phrase),
            adverbial.Clause is null ? null : BuildSubordinate(adverbial.Clause));

    private static SubordinateActionNode BuildSubordinate(SubordinateClauseNode subordinate) =>
        new(subordinate.Location, subordinate.Marker, (SubordinateKind)subordinate.Type, BuildStatement(subordinate.Clause));

    private static CoordinatedActionNode BuildCoordination(CoordinatedClauseNode coordination, bool sharesSubject) =>
        new(coordination.Location, coordination.Conjunction, BuildStatement(coordination.Clause, sharesSubject), sharesSubject);
}