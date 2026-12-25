namespace HIVE;

// Linguistic analysis: splits tokens into sentences and parses each into temporary grammatical structures.
public sealed class GrammarParser
{
    public GrammarResult Parse(IReadOnlyList<Token> tokens, int start = 0)
    {
        ArgumentNullException.ThrowIfNull(tokens);

        var paragraphs = new List<GrammarParagraph>();
        var sentences = new List<GrammarSentence>();
        var diagnostics = new List<ParseDiagnostic>();

        void FinishParagraph()
        {
            if (sentences.Count == 0)
                return;
            var first = sentences[0].Location.Start;
            var end = sentences[^1].Location.End;
            paragraphs.Add(new GrammarParagraph(new Location(first, end - first), sentences.ToArray()));
            sentences.Clear();
        }

        foreach (var region in SentenceBoundary.Split(tokens, start))
        {
            var analysis = SentenceAnalysis.Parse(region, diagnostics);
            var parsed = analysis.Parsed;
            sentences.Add(new GrammarSentence(region.Location, region.Tokens)
            {
                Clause = analysis.Complete ? parsed?.Clause : null,
                Coordinations = analysis.Complete ? parsed!.Coordinations : [],
                Fragment = analysis.Complete ? parsed?.Fragment : null,
                Infinitive = parsed?.Infinitive,
                Interjection = analysis.Complete ? parsed?.Interjection : null,
                PrepositionalFragment = parsed?.PrepositionalFragment,
                PartialClause = analysis.Complete ? null : parsed?.Clause,
                PartialCoordinations = analysis.Complete ? [] : parsed?.Coordinations ?? [],
                UnparsedLocation = analysis.UnparsedLocation,
                Recoveries = analysis.Recoveries
            });
            if (region.EndsParagraph) FinishParagraph();
        }

        FinishParagraph();
        var endPosition = tokens.Count == 0 ? start : tokens[^1].Location.End;
        return new GrammarResult(new GrammarDocument(new Location(start, endPosition - start), paragraphs.ToArray()), diagnostics.ToArray());
    }

}
