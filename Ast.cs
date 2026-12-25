namespace HIVE;

public abstract record AstNode(Location Location);

public enum Tense { Present, Past, Future, Unspecified }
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
    public IEnumerable<SentenceNode> Sentences => Contents.Count > 0
        ? DocumentTraversal.Sentences(Contents) : Paragraphs.SelectMany(paragraph => paragraph.Sentences);
    public IReadOnlyList<AstNode> Contents { get; init; } = [];
    public IReadOnlyList<Token> Tokens { get; init; } = [];
    public IReadOnlyList<Location> Formatting { get; init; } = [];
    public IReadOnlyList<InlineNode> Inlines { get; init; } = [];
    public IReadOnlyList<MathUnmappedNode> UnmappedMath { get; init; } = [];
    public IReadOnlyList<EntityExpressionNode> Entities { get; init; } = [];
    public IReadOnlyList<AstNode> Annotations { get; init; } = [];
}

public sealed record GroupNode(Location Location, string Text, string OpenDelimiter, string CloseDelimiter,
    IReadOnlyList<GroupNode> Children) : AstNode(Location)
{
    public IReadOnlyList<SentenceNode> Sentences { get; init; } = [];
    public bool IsCitation { get; init; }
    public bool IsTentative { get; init; }
    public bool ScanTruncated { get; init; }
    public IReadOnlyList<ParseDiagnostic> Diagnostics { get; init; } = [];
}
public sealed record SymbolNode(Location Location, string Text) : AstNode(Location);
public sealed record TextSpanNode(Location Location, string Text) : AstNode(Location);
public sealed record RelationCandidateNode(Location Location, string Text, TextSpanNode Left, string Separator,
    TextSpanNode Right) : AstNode(Location);
public sealed record SeparatedListCandidateNode(Location Location, string Text, string Separator,
    IReadOnlyList<TextSpanNode> Items) : AstNode(Location);

public sealed record ParagraphNode(Location Location, IReadOnlyList<SentenceNode> Sentences) : AstNode(Location);

public sealed record HeadingNode(Location Location, int Level, string Text) : AstNode(Location)
{
    public IReadOnlyList<InlineNode> Inlines { get; init; } = [];
    public IReadOnlyList<SentenceNode> Sentences { get; init; } = [];
    public IReadOnlyList<UnparsedTextNode> Unparsed { get; init; } = [];
}
public sealed record SectionNode(Location Location, HeadingNode Heading, IReadOnlyList<AstNode> Contents) : AstNode(Location);
public sealed record CodeBlockNode(Location Location, string Text, string? Info) : AstNode(Location);
public sealed record MathBlockNode(Location Location, string Text) : AstNode(Location)
{
    public MathExpressionNode? Expression { get; init; }
    public MathUnmappedNode? Unmapped { get; init; }
}
public sealed record TableBlockNode(Location Location, string Text) : AstNode(Location)
{
    public IReadOnlyList<string?> Alignments { get; init; } = [];
    public TableRowNode? Header { get; init; }
    public IReadOnlyList<TableRowNode> Rows { get; init; } = [];
    public int SkippedRows { get; init; }
    public int SkippedColumns { get; init; }
    public TableUnmappedNode? Unmapped => SkippedRows > 0 || SkippedColumns > 0 ||
        (Header is not null && Header.Cells.Any(cell => cell.UnparsedReason is not null)) ||
        Rows.SelectMany(row => row.Cells).Any(cell => cell.UnparsedReason is not null)
        ? new TableUnmappedNode(Location, Text, "Table rows, columns, or cell source spans could not be mapped.", false) : null;
}
public sealed record TableUnmappedNode(Location Location, string Text, string Reason, bool IncludesEnclosingBlock) : AstNode(Location);
public sealed record MathUnmappedNode(Location Location, string Text, string Reason, bool IncludesEnclosingBlock = false) : AstNode(Location);
public sealed record ImageBlockNode(Location Location, string Text, string? Alt, string? Destination) : AstNode(Location);
public sealed record FigureImage(string? Destination, string? Alt, string? Title);
public sealed record FigureNode(Location Location, string Text, string? Caption, IReadOnlyList<FigureImage> Images) : AstNode(Location);
public sealed record OtherBlockNode(Location Location, string Text, MarkdownBlockKind Kind, string? Detail) : AstNode(Location)
{
    public IReadOnlyList<InlineNode> Inlines { get; init; } = [];
    public IReadOnlyList<TableBlockNode> Tables { get; init; } = [];
    public IReadOnlyList<TableUnmappedNode> UnmappedTables { get; init; } = [];
    public IReadOnlyList<AssociationNode> Associations { get; init; } = [];
    public IReadOnlyList<ListItemNode> Items { get; init; } = [];
    public IReadOnlyList<SentenceNode> Sentences { get; init; } = [];
    public IReadOnlyList<UnparsedTextNode> Unparsed { get; init; } = [];
}
public sealed record ListItemNode(Location Location, int Level, bool IsTask, bool Checked,
    IReadOnlyList<SentenceNode> Sentences, IReadOnlyList<AstNode> Unparsed) : AstNode(Location)
{
    public IReadOnlyList<AssociationNode> Associations { get; init; } = [];
}
public sealed record InlineNode(Location Location, MarkdownInlineKind Kind, string? Label, string? Destination) : AstNode(Location)
{
    public MathExpressionNode? Math { get; init; }
    public MathUnmappedNode? UnmappedMath { get; init; }
}

public sealed record UnparsedTextNode(Location Location) : AstNode(Location)
{
    public IReadOnlyList<UnparsedCandidateNode> Candidates { get; init; } = [];
    public bool CandidateScanTruncated { get; init; }
}

public sealed record UnparsedCandidateNode(Location Location, IReadOnlyList<AstNode> Nodes) : AstNode(Location);

public sealed record AssociationNode(Location Location, InlineNode Link, Token Separator, IReadOnlyList<Token> DescriptionTokens)
    : AstNode(Location)
{
    public string Description => string.Concat(DescriptionTokens.Select(token => token.Text));
    public IReadOnlyList<SentenceNode> DescriptionSentences { get; init; } = [];
}

public abstract record LiteralNode(Location Location, string Text) : AstNode(Location);
public sealed record NumberLiteralNode(Location Location, string Text, decimal Value) : LiteralNode(Location, Text);
public sealed record IdentifierLiteralNode(Location Location, string Text) : LiteralNode(Location, Text);
public sealed record QuotedTextLiteralNode(Location Location, string Text, string Content) : LiteralNode(Location, Text);
public sealed record LiteralRangeNode(Location Location, string Text, LiteralNode From, LiteralNode To) : LiteralNode(Location, Text);
public sealed record PercentageLiteralNode(Location Location, string Text, decimal Value) : LiteralNode(Location, Text);
public sealed record TimeLiteralNode(Location Location, string Text, TimeOnly Value) : LiteralNode(Location, Text);
public sealed record DateLiteralNode(Location Location, string Text, IReadOnlyList<DateOnly> Candidates) : LiteralNode(Location, Text)
{
    public DateOnly? Value => Candidates.Count == 1 ? Candidates[0] : null;
}
public enum TemperatureUnit { Celsius, Fahrenheit, Kelvin }
public sealed record TemperatureLiteralNode(Location Location, string Text, decimal Value, TemperatureUnit Unit)
    : LiteralNode(Location, Text);

public sealed record DataValueNode(Location Location, LiteralNode Value) : AstNode(Location)
{
    public bool IsAmbiguous => Ambiguous(Value);

    private static bool Ambiguous(LiteralNode value) => value switch
    {
        DateLiteralNode date => date.Value is null,
        LiteralRangeNode range => Ambiguous(range.From) || Ambiguous(range.To),
        _ => false
    };
}

public enum SentenceParseStatus { Understood, Partial, Unparsed }

public sealed record SentenceNode(
    Location Location, IReadOnlyList<Token> Tokens, IReadOnlyList<AstNode> Nodes, bool Understood)
    : AstNode(Location)
{
    public string Text => string.Concat(Tokens.Select(token => token.Text));
    public SentenceParseStatus Status => Understood ? SentenceParseStatus.Understood :
        Nodes.Any(node => node is not UnparsedTextNode) || Associations.Count > 0 || Literals.Count > 0 ||
        Inlines.Any(inline => inline.Math is not null) ? SentenceParseStatus.Partial : SentenceParseStatus.Unparsed;
    public IReadOnlyList<LiteralNode> Literals { get; init; } = [];
    public DataValueNode? Data { get; init; }
    public IReadOnlyList<InlineNode> Inlines { get; init; } = [];
    public IReadOnlyList<AssociationNode> Associations { get; init; } = [];
    public IReadOnlyList<GroupNode> Groups { get; init; } = [];
}

public sealed record EntityExpressionNode(Location Location, IReadOnlyList<Token> Tokens, Token? Head)
    : AstNode(Location)
{
    public string Text => TokenText.Visible(Tokens);
    public bool ContainsUnknownWords => Tokens.Any(token => token.Kind == TokenKind.UnknownWord);
    public bool IsInferred => Tokens.Any(token => token.Kind == TokenKind.UnknownWord && !TokenCursor.IsNominalHead(token));
    public IReadOnlyList<Token> Determiners { get; init; } = [];
    public IReadOnlyList<Token> Descriptors { get; init; } = [];
    public IReadOnlyList<PrepositionalModifierNode> Modifiers { get; init; } = [];
    public IReadOnlyList<EntityExpressionNode> Conjuncts { get; init; } = [];
    public Token? Conjunction { get; init; }
    public int MentionId { get; internal set; }
    public IReadOnlyList<EntityExpressionNode> CandidateAntecedents { get; internal set; } = [];
}

public sealed record ActionExpressionNode(Location Location, IReadOnlyList<Token> Tokens, Token? Head)
    : AstNode(Location)
{
    public string Text => TokenText.Visible(Tokens);
    public string? Lemma { get; init; }
    public bool IsFinite { get; init; } = true;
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
    public IReadOnlyList<SubordinateActionNode> SubjectClauses { get; init; } = [];
    public IReadOnlyList<CoordinatedActionNode> Coordinations { get; init; } = [];
}

public sealed record ActionArgumentNode(Location Location, ArgumentRole Role, EntityExpressionNode Value) : AstNode(Location);
public sealed record PrepositionalModifierNode(Location Location, Token Preposition, EntityExpressionNode Object) : AstNode(Location)
{
    public Token? Conjunction { get; init; }
    public Token? LeadingMarker { get; init; }
}
public sealed record AdverbialExpressionNode(Location Location, IReadOnlyList<Token> Tokens,
    PrepositionalModifierNode? Phrase, SubordinateActionNode? Clause) : AstNode(Location)
{
    public InfinitiveExpressionNode? Infinitive { get; init; }
}
public sealed record InfinitiveExpressionNode(Location Location, Token Marker, ActionExpressionNode Action, EntityExpressionNode? Object,
    IReadOnlyList<PrepositionalModifierNode> Modifiers) : AstNode(Location)
{
    public Token? Conjunction { get; init; }
    public IReadOnlyList<AdverbialExpressionNode> Adjuncts { get; init; } = [];
    public BareInfinitiveExpressionNode? BareComplement { get; init; }
}
public sealed record BareInfinitiveExpressionNode(Location Location, EntityExpressionNode Controller, ActionExpressionNode Action,
    EntityExpressionNode? Object, IReadOnlyList<PrepositionalModifierNode> Modifiers) : AstNode(Location)
{
    public IReadOnlyList<AdverbialExpressionNode> Adjuncts { get; init; } = [];
}
public sealed record SubordinateActionNode(Location Location, Token Marker, SubordinateKind Kind, ActionStatementNode Statement)
    : AstNode(Location)
{
    public bool SharesSubject { get; init; }
}
public sealed record CoordinatedActionNode(Location Location, Token Conjunction, ActionStatementNode Statement, bool SharesSubject)
    : AstNode(Location);
public sealed record InterjectionExpressionNode(Location Location, IReadOnlyList<Token> Tokens) : AstNode(Location)
{
    public string Text => TokenText.Visible(Tokens);
}
public sealed record FragmentExpressionNode(Location Location, EntityExpressionNode Head,
    IReadOnlyList<PrepositionalModifierNode> Modifiers, IReadOnlyList<EntityExpressionNode> Appositions) : AstNode(Location);
public sealed record PrepositionalFragmentNode(Location Location, PrepositionalModifierNode Phrase) : AstNode(Location);

public sealed record ParseDiagnostic(string Code, string Message, string Text, Location Location);