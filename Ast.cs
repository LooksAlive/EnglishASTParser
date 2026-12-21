namespace HIVE;

public abstract record AstNode(Location Location);

public enum Tense { Present, Past, Future }
public enum Aspect { Simple, Progressive, Perfect }
public enum Modality { None, Ability, Possibility, Necessity, Obligation, Hypothetical }
public enum Certainty { Certain, Probable, Possible }
public enum Voice { Active, Passive }

public enum ArgumentRole { DirectObject, IndirectObject, SubjectComplement, ObjectComplement }
public enum SubordinateKind { Content, Relative, Adverbial, Interrogative }

public sealed record DocumentNode(
    string Text, IReadOnlyList<ParagraphNode> Paragraphs, IReadOnlyList<ParseDiagnostic> Diagnostics)
    : AstNode(new Location(0, Text.Length))
{
    public IEnumerable<SentenceNode> Sentences => Paragraphs.SelectMany(paragraph => paragraph.Sentences);
    public IReadOnlyList<AstNode> Contents { get; init; } = [];
    public IReadOnlyList<Token> Tokens { get; init; } = [];
    public IReadOnlyList<InlineNode> Inlines { get; init; } = [];
}

public sealed record ParagraphNode(Location Location, IReadOnlyList<SentenceNode> Sentences) : AstNode(Location);

public sealed record HeadingNode(Location Location, int Level, string Text) : AstNode(Location)
{
    public IReadOnlyList<InlineNode> Inlines { get; init; } = [];
}
public sealed record SectionNode(Location Location, HeadingNode Heading, IReadOnlyList<AstNode> Contents) : AstNode(Location);
public sealed record CodeBlockNode(Location Location, string Text, string? Info) : AstNode(Location);
public sealed record MathBlockNode(Location Location, string Text) : AstNode(Location)
{
    public MathExpressionNode? Expression { get; init; }
}
public sealed record TableBlockNode(Location Location, string Text) : AstNode(Location)
{
    public IReadOnlyList<string?> Alignments { get; init; } = [];
    public TableRowNode? Header { get; init; }
    public IReadOnlyList<TableRowNode> Rows { get; init; } = [];
    public int SkippedRows { get; init; }
    public int SkippedColumns { get; init; }
}
public sealed record ImageBlockNode(Location Location, string Text, string? Alt, string? Destination) : AstNode(Location);
public sealed record OtherBlockNode(Location Location, string Text, MarkdownBlockKind Kind, string? Detail) : AstNode(Location)
{
    public IReadOnlyList<InlineNode> Inlines { get; init; } = [];
    public IReadOnlyList<TableBlockNode> Tables { get; init; } = [];
}
public sealed record InlineNode(Location Location, MarkdownInlineKind Kind, string? Label, string? Destination) : AstNode(Location)
{
    public MathExpressionNode? Math { get; init; }
}

public sealed record UnparsedTextNode(Location Location) : AstNode(Location);

public abstract record LiteralNode(Location Location, string Text) : AstNode(Location);
public sealed record NumberLiteralNode(Location Location, string Text, decimal Value) : LiteralNode(Location, Text);
public sealed record DateLiteralNode(Location Location, string Text, IReadOnlyList<DateOnly> Candidates) : LiteralNode(Location, Text)
{
    public DateOnly? Value => Candidates.Count == 1 ? Candidates[0] : null;
}
public enum TemperatureUnit { Celsius, Fahrenheit, Kelvin }
public sealed record TemperatureLiteralNode(Location Location, string Text, decimal Value, TemperatureUnit Unit)
    : LiteralNode(Location, Text);

public sealed record SentenceNode(
    Location Location, IReadOnlyList<Token> Tokens, IReadOnlyList<AstNode> Nodes, bool Understood)
    : AstNode(Location)
{
    public string Text => string.Concat(Tokens.Select(token => token.Text));
    public IReadOnlyList<LiteralNode> Literals { get; init; } = [];
    public IReadOnlyList<InlineNode> Inlines { get; init; } = [];
}

public sealed record EntityExpressionNode(Location Location, IReadOnlyList<Token> Tokens, Token? Head)
    : AstNode(Location)
{
    public string Text => string.Concat(Tokens.Select(token => token.Text));
    public IReadOnlyList<Token> Determiners { get; init; } = [];
    public IReadOnlyList<Token> Descriptors { get; init; } = [];
    public IReadOnlyList<PrepositionalModifierNode> Modifiers { get; init; } = [];
    public IReadOnlyList<EntityExpressionNode> Conjuncts { get; init; } = [];
    public Token? Conjunction { get; init; }
}

public sealed record ActionExpressionNode(Location Location, IReadOnlyList<Token> Tokens, Token? Head)
    : AstNode(Location)
{
    public string Text => string.Concat(Tokens.Select(token => token.Text));
    public string? Lemma { get; init; }
    public Tense Tense { get; init; }
    public Aspect Aspect { get; init; }
    public bool IsNegated { get; init; }
    public Modality Modality { get; init; }
    public Certainty Certainty { get; init; }
    public Voice Voice { get; init; }
}

public sealed record ActionStatementNode(
    Location Location, EntityExpressionNode? Subject, ActionExpressionNode Action) : AstNode(Location)
{
    public IReadOnlyList<ActionArgumentNode> Arguments { get; init; } = [];
    public IReadOnlyList<PrepositionalModifierNode> Modifiers { get; init; } = [];
    public IReadOnlyList<AdverbialExpressionNode> LeadIns { get; init; } = [];
    public IReadOnlyList<AdverbialExpressionNode> Adjuncts { get; init; } = [];
    public IReadOnlyList<InfinitiveExpressionNode> Infinitives { get; init; } = [];
    public IReadOnlyList<SubordinateActionNode> Subordinates { get; init; } = [];
    public IReadOnlyList<CoordinatedActionNode> Coordinations { get; init; } = [];
}

public sealed record ActionArgumentNode(Location Location, ArgumentRole Role, EntityExpressionNode Value) : AstNode(Location);
public sealed record PrepositionalModifierNode(Location Location, Token Preposition, EntityExpressionNode Object) : AstNode(Location)
{
    public Token? Conjunction { get; init; }
}
public sealed record AdverbialExpressionNode(Location Location, IReadOnlyList<Token> Tokens,
    PrepositionalModifierNode? Phrase, SubordinateActionNode? Clause) : AstNode(Location);
public sealed record InfinitiveExpressionNode(Location Location, Token Marker, ActionExpressionNode Action, EntityExpressionNode? Object,
    IReadOnlyList<PrepositionalModifierNode> Modifiers) : AstNode(Location)
{
    public Token? Conjunction { get; init; }
}
public sealed record SubordinateActionNode(Location Location, Token Marker, SubordinateKind Kind, ActionStatementNode Statement)
    : AstNode(Location);
public sealed record CoordinatedActionNode(Location Location, Token Conjunction, ActionStatementNode Statement, bool SharesSubject)
    : AstNode(Location);
public sealed record FragmentExpressionNode(Location Location, EntityExpressionNode Head,
    IReadOnlyList<PrepositionalModifierNode> Modifiers, IReadOnlyList<EntityExpressionNode> Appositions) : AstNode(Location);

public sealed record ParseDiagnostic(string Code, string Message, string Text, Location Location);