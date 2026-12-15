namespace HIVE;

public sealed record DocumentNode(Location Location, IReadOnlyList<ParagraphNode> Paragraphs);

public sealed record ParagraphNode(Location Location, IReadOnlyList<SentenceNode> Sentences);

public sealed record SentenceNode(Location Location, IReadOnlyList<Token> Tokens)
{
    public ClauseNode? Clause { get; init; }
    public IReadOnlyList<CoordinatedClauseNode> Coordinations { get; init; } = [];
    public FragmentNode? Fragment { get; init; }
}

// A verbless sentence such as a heading ("Introduction.") or a title ("Reason for discrimination.").
public sealed record FragmentNode(Location Location, NounPhraseNode Head)
{
    public IReadOnlyList<PrepositionalPhraseNode> Modifiers { get; init; } = [];
    public IReadOnlyList<NounPhraseNode> Appositions { get; init; } = [];
}

public sealed record AdverbialNode(Location Location, IReadOnlyList<Token> Tokens, PrepositionalPhraseNode? Phrase)
{
    public SubordinateClauseNode? Clause { get; init; }
}

public sealed record ClauseNode(
    Location Location, NounPhraseNode Subject, VerbPhraseNode Verb, NounPhraseNode? Object)
{
    public IReadOnlyList<AdverbialNode> LeadIns { get; init; } = [];
    public IReadOnlyList<PrepositionalPhraseNode> Modifiers { get; init; } = [];
    public IReadOnlyList<NounPhraseNode> Complements { get; init; } = [];
    public IReadOnlyList<AdverbialNode> Adjuncts { get; init; } = [];
    public IReadOnlyList<InfinitiveNode> Infinitives { get; init; } = [];
    public IReadOnlyList<SubordinateClauseNode> Subordinates { get; init; } = [];
    // Further predicates sharing this clause's subject ("sat in there and studied").
    public IReadOnlyList<CoordinatedClauseNode> PredicateCoordinations { get; init; } = [];
    public SubordinateClauseNode? Subordinate => Subordinates.Count > 0 ? Subordinates[0] : null;
}

public sealed record InfinitiveNode(Location Location, VerbPhraseNode Verb, NounPhraseNode? Object)
{
    public IReadOnlyList<PrepositionalPhraseNode> Modifiers { get; init; } = [];
}

public sealed record CoordinatedClauseNode(Token Conjunction, ClauseNode Clause)
{
    public Location Location => new(Conjunction.Location.Start, Clause.Location.End - Conjunction.Location.Start);
}

public sealed record PrepositionalPhraseNode(Location Location, Token Preposition, NounPhraseNode Object);

public sealed record SubordinateClauseNode(Token Conjunction, ClauseNode Clause)
{
    public Location Location => new(Conjunction.Location.Start, Clause.Location.End - Conjunction.Location.Start);
}

public sealed record NounPhraseNode(Location Location, IReadOnlyList<Token> Tokens)
{
    public IReadOnlyList<PrepositionalPhraseNode> Modifiers { get; init; } = [];
}

public sealed record VerbPhraseNode(Location Location, IReadOnlyList<Token> Tokens);

public sealed record ParseDiagnostic(string Code, string Message, string Text, Location Location);

public sealed record ParseResult(DocumentNode Document, IReadOnlyList<ParseDiagnostic> Diagnostics);
