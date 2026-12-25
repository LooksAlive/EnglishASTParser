namespace HIVE;

public abstract record SyntaxNode(Location Location);

public sealed record GrammarDocument(Location Location, IReadOnlyList<GrammarParagraph> Paragraphs) : SyntaxNode(Location);

public sealed record GrammarParagraph(Location Location, IReadOnlyList<GrammarSentence> Sentences) : SyntaxNode(Location);

public sealed record GrammarSentence(Location Location, IReadOnlyList<Token> Tokens) : SyntaxNode(Location)
{
    public ClauseNode? Clause { get; init; }
    public IReadOnlyList<CoordinatedClauseNode> Coordinations { get; init; } = [];
    public FragmentNode? Fragment { get; init; }
    public InfinitiveNode? Infinitive { get; init; }
    public InterjectionNode? Interjection { get; init; }
    public PrepositionalPhraseNode? PrepositionalFragment { get; init; }
    public ClauseNode? PartialClause { get; init; }
    public IReadOnlyList<CoordinatedClauseNode> PartialCoordinations { get; init; } = [];
    public Location? UnparsedLocation { get; init; }
    public IReadOnlyList<GrammarRecovery> Recoveries { get; init; } = [];
}

public sealed record GrammarRecovery(SentenceParse? Parsed, Location? UnparsedLocation);

public sealed record InterjectionNode(Location Location, IReadOnlyList<Token> Tokens) : SyntaxNode(Location);

// A verbless sentence such as a heading ("Introduction.") or a title ("Reason for discrimination.").
public sealed record FragmentNode(Location Location, NounPhraseNode Head) : SyntaxNode(Location)
{
    public IReadOnlyList<PrepositionalPhraseNode> Modifiers { get; init; } = [];
    public IReadOnlyList<NounPhraseNode> Appositions { get; init; } = [];
}

public sealed record AdverbialNode(Location Location, IReadOnlyList<Token> Tokens, PrepositionalPhraseNode? Phrase)
    : SyntaxNode(Location)
{
    public SubordinateClauseNode? Clause { get; init; }
    public InfinitiveNode? Infinitive { get; init; }
}

public enum GrammaticalRole
{
    Subject,
    DirectObject,
    IndirectObject,
    SubjectComplement,
    ObjectComplement
}

// A noun phrase together with the role it plays for the clause's verb.
public sealed record ArgumentNode(Location Location, GrammaticalRole Role, NounPhraseNode Value) : SyntaxNode(Location);

public enum SubordinationType
{
    Content,
    Relative,
    Adverbial,
    Interrogative
}

public sealed record ClauseNode(
    Location Location, NounPhraseNode Subject, VerbPhraseNode Verb, NounPhraseNode? Object)
    : SyntaxNode(Location)
{
    // Post-verb noun phrases with explicit roles: "gave the manager a report" has IndirectObject and DirectObject,
    // "was the focus" has a SubjectComplement.
    public IReadOnlyList<ArgumentNode> Arguments => ClauseArguments.Resolve(this);
    public NounPhraseNode? DirectObject => Arguments.FirstOrDefault(a => a.Role == GrammaticalRole.DirectObject)?.Value;
    public NounPhraseNode? IndirectObject => Arguments.FirstOrDefault(a => a.Role == GrammaticalRole.IndirectObject)?.Value;
    public NounPhraseNode? SubjectComplement => Arguments.FirstOrDefault(a => a.Role == GrammaticalRole.SubjectComplement)?.Value;
    public IReadOnlyList<AdverbialNode> LeadIns { get; init; } = [];
    public IReadOnlyList<PrepositionalPhraseNode> Modifiers { get; init; } = [];
    public IReadOnlyList<NounPhraseNode> Complements { get; init; } = [];
    public IReadOnlyList<AdverbialNode> Adjuncts { get; init; } = [];
    public IReadOnlyList<InfinitiveNode> Infinitives { get; init; } = [];
    public IReadOnlyList<SubordinateClauseNode> Subordinates { get; init; } = [];
    public IReadOnlyList<SubordinateClauseNode> SubjectSubordinates { get; init; } = [];
    // Further predicates sharing this clause's subject ("sat in there and studied").
    public IReadOnlyList<CoordinatedClauseNode> PredicateCoordinations { get; init; } = [];
    public SubordinateClauseNode? Subordinate => Subordinates.Count > 0 ? Subordinates[0] : null;
}

public sealed record InfinitiveNode(Location Location, Token Marker, VerbPhraseNode Verb, NounPhraseNode? Object) : SyntaxNode(Location)
{
    public IReadOnlyList<PrepositionalPhraseNode> Modifiers { get; init; } = [];
    public IReadOnlyList<AdverbialNode> Adjuncts { get; init; } = [];
    public Token? Conjunction { get; init; }
    public BareInfinitiveNode? BareComplement { get; init; }
}

public sealed record BareInfinitiveNode(Location Location, VerbPhraseNode Verb, NounPhraseNode? Object) : SyntaxNode(Location)
{
    public IReadOnlyList<PrepositionalPhraseNode> Modifiers { get; init; } = [];
    public IReadOnlyList<AdverbialNode> Adjuncts { get; init; } = [];
}

public sealed record CoordinatedClauseNode(Token Conjunction, ClauseNode Clause)
    : SyntaxNode(new Location(Conjunction.Location.Start, Clause.Location.End - Conjunction.Location.Start));

public sealed record PrepositionalPhraseNode(Location Location, Token Preposition, NounPhraseNode Object) : SyntaxNode(Location)
{
    public Token? Conjunction { get; init; }
    public Token? LeadingMarker { get; init; }
}

public sealed record SubordinateClauseNode(Token Conjunction, ClauseNode Clause)
    : SyntaxNode(new Location(Conjunction.Location.Start, Clause.Location.End - Conjunction.Location.Start))
{
    public Token Marker => Conjunction;
    public SubordinationType Type { get; init; } = SubordinationType.Adverbial;
    public bool SharesSubject { get; init; }
}

// "The large red car near the building": Head = car, Determiners = [The], Adjectives = [large, red],
// Modifiers = [near the building]. Lists ("a, b and c") put the first item here and the rest in Conjuncts.
public sealed record NounPhraseNode(Location Location, IReadOnlyList<Token> Tokens) : SyntaxNode(Location)
{
    public IReadOnlyList<PrepositionalPhraseNode> Modifiers { get; init; } = [];
    public Token? Head { get; init; }
    public IReadOnlyList<Token> Determiners { get; init; } = [];
    public IReadOnlyList<Token> Adjectives { get; init; } = [];
    public Token? Conjunction { get; init; }
    public IReadOnlyList<NounPhraseNode> Conjuncts { get; init; } = [];
}

// The head is the last verb-capable token; auxiliaries and adverbs around it stay in Tokens ("has not been waiting").
public sealed record VerbPhraseNode(Location Location, IReadOnlyList<Token> Tokens) : SyntaxNode(Location)
{
    public Token? Head => Tokens.LastOrDefault(token => TokenCursor.HasKind(token, WordKind.Verb)) ?? Tokens.LastOrDefault();
    public IReadOnlyList<Token> Auxiliaries =>
        Head is { } head ? Tokens.TakeWhile(token => token != head).Where(token => TokenCursor.IsAuxiliary(token)).ToArray() : [];
}

public sealed record GrammarResult(GrammarDocument Document, IReadOnlyList<ParseDiagnostic> Diagnostics);
