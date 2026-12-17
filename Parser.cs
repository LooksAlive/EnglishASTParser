namespace HIVE;

// Pipeline entry point: tokens -> linguistic analysis (internal grammar) -> semantic builder (entities, events,
// relationships, entity and pronoun resolution) -> DocumentNode.
public sealed class Parser
{
    public DocumentNode Parse(IReadOnlyList<Token> tokens)
    {
        var grammar = new GrammarParser().Parse(tokens);
        var builder = new SemanticBuilder();
        var sentences = new List<SentenceSource>();
        foreach (var sentence in grammar.Document.Paragraphs.SelectMany(paragraph => paragraph.Sentences))
            sentences.Add(new SentenceSource(sentence.Location, builder.AddSentence(sentence)));

        var (nodes, relationships) = builder.Build();
        return new DocumentNode(string.Concat(tokens.Select(token => token.Text)), nodes, relationships, sentences, grammar.Diagnostics);
    }
}
