namespace HIVE;

public sealed record DocumentNode(Location Location, IReadOnlyList<ParagraphNode> Paragraphs);

public sealed record ParagraphNode(Location Location, IReadOnlyList<SentenceNode> Sentences);

public sealed record SentenceNode(Location Location, IReadOnlyList<Token> Tokens);

public sealed record ParseDiagnostic(string Code, string Message, string Text, Location Location);

public sealed record ParseResult(DocumentNode Document, IReadOnlyList<ParseDiagnostic> Diagnostics);
