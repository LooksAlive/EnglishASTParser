namespace HIVE;

public sealed class TokenCursor
{
    private readonly IReadOnlyList<Token> _tokens;
    private readonly List<int> _lookahead = [];
    private int _lastConsumed = -1;

    public TokenCursor(IReadOnlyList<Token> tokens)
    {
        _tokens = tokens;
        SkipWhitespace();
    }

    public int Position { get; private set; }
    public Token? Current => Position < _tokens.Count ? _tokens[Position] : null;

    internal (int Position, int LastConsumed) Save() => (Position, _lastConsumed);

    internal void Restore((int Position, int LastConsumed) checkpoint)
    {
        Position = checkpoint.Position;
        _lastConsumed = checkpoint.LastConsumed;
        _lookahead.Clear();
    }

    public Token? PeekNext(int offset = 1)
    {
        if (offset <= 0) throw new ArgumentOutOfRangeException(nameof(offset));
        while (_lookahead.Count < offset)
        {
            var previous = _lookahead.Count == 0 ? Position : _lookahead[^1];
            if (previous >= _tokens.Count) return null;
            _lookahead.Add(SkipFrom(previous + 1));
        }
        var index = _lookahead[offset - 1];
        return index < _tokens.Count ? _tokens[index] : null;
    }

    public Token Consume()
    {
        var token = Current ?? throw new InvalidOperationException("No token remains to consume.");
        _lastConsumed = Position++;
        _lookahead.Clear();
        SkipWhitespace();
        return token;
    }

    public Location LocationFrom(int start)
    {
        var first = _tokens[start].Location.Start;
        return new Location(first, _tokens[_lastConsumed].Location.End - first);
    }

    public IReadOnlyList<Token> TokensFrom(int start)
    {
        var result = new Token[_lastConsumed - start + 1];
        for (var i = 0; i < result.Length; i++)
            result[i] = _tokens[start + i];
        return result;
    }

    public static bool HasKind(Token token, WordKind kind) =>
        token.Words.Any(word => word.Kind == kind) || ContractionHasKind(token, kind);

    private static readonly HashSet<string> ContractedPronouns = new(StringComparer.OrdinalIgnoreCase)
    {
        "i", "you", "he", "she", "it", "we", "they", "that", "there", "here", "who", "what", "where"
    };

    private static readonly HashSet<string> NegativeAuxiliaries = new(StringComparer.OrdinalIgnoreCase)
    {
        "don't", "doesn't", "didn't", "isn't", "aren't", "wasn't", "weren't", "hasn't", "haven't", "hadn't",
        "couldn't", "wouldn't", "shouldn't", "mustn't", "mightn't", "ain't", "can't", "won't", "cannot"
    };

    // Pronoun + verb contractions ("it's", "I've") are one token that serves as both subject and verb.
    public static bool IsPronounContraction(Token token)
    {
        if (token.Kind is not (TokenKind.Word or TokenKind.UnknownWord)) return false;
        return IsPronounContraction(token.Text);
    }

    internal static bool IsPronounContraction(string value)
    {
        var text = NormalizeApostrophes(value);
        var apostrophe = text.IndexOf('\'');
        return apostrophe > 0 && ContractedPronouns.Contains(text[..apostrophe]) &&
            text[(apostrophe + 1)..].ToLowerInvariant() is "s" or "m" or "re" or "ve" or "ll" or "d";
    }

    public static bool IsNegatedAuxiliary(Token token) =>
        token.Kind is TokenKind.Word or TokenKind.UnknownWord && IsNegatedAuxiliary(token.Text);

    internal static bool IsNegatedAuxiliary(string text) => NegativeAuxiliaries.Contains(NormalizeApostrophes(text));

    internal static string NormalizeApostrophes(string text) => text.Replace('\u2019', '\'').Replace('\u02bc', '\'');

    private static bool ContractionHasKind(Token token, WordKind kind) =>
        token.Words.Count == 0 &&
        ((kind == WordKind.Verb && (IsPronounContraction(token) || IsNegatedAuxiliary(token))) ||
         (kind == WordKind.Pronoun && IsPronounContraction(token)));

    // Demonstratives and quantifiers can stand alone as a noun phrase ("After that", "gave him some").
    private static bool IsStandaloneDeterminer(Token token) =>
        token.Kind == TokenKind.Word && token.Text.ToLowerInvariant() is
            "this" or "that" or "these" or "those" or "some" or "any" or "all" or "both" or "each" or "either" or
            "neither" or "many" or "much" or "few" or "several" or "none" or "one" or "another" or "more" or
            "most" or "less" or "enough" or "what" or "who" or "whom" or "which";

    public static bool IsNominal(Token token) =>
        IsNominalHead(token) || HasKind(token, WordKind.Determiner) || HasKind(token, WordKind.Adjective);

    public static bool IsNominalHead(Token token) =>
        token.Kind == TokenKind.Number || IsStandaloneDeterminer(token) ||
        (token.Kind is TokenKind.Word or TokenKind.UnknownWord && char.IsUpper(token.Text[0]) &&
         !HasKind(token, WordKind.Determiner) && !HasKind(token, WordKind.Verb) &&
         !HasKind(token, WordKind.Preposition) && !HasKind(token, WordKind.Conjunction)) ||
        HasKind(token, WordKind.Noun) || HasKind(token, WordKind.Pronoun);

    public static bool IsAuxiliary(Token token) =>
        IsPronounContraction(token) || IsNegatedAuxiliary(token) ||
        token.Words.Any(word => word.Kind == WordKind.Verb && word.Lemma is
            "be" or "have" or "do" or "can" or "could" or "may" or "might" or
            "must" or "shall" or "should" or "will" or "would");

    public static bool IsNominalBoundary(Token token) =>
        (HasKind(token, WordKind.Preposition) || HasKind(token, WordKind.Conjunction)) &&
        !HasKind(token, WordKind.Determiner);

    public static bool IsClosingPunctuation(Token token) =>
        token.Kind == TokenKind.Punctuation &&
        token.Text is "." or "..." or "!" or "?" or "\"" or "'" or "\u2019" or "\u201d" or ")" or "]" or "}";

    internal static bool IsEscaped(IReadOnlyList<Token> tokens, int index)
    {
        var count = 0;
        for (var previous = index - 1; previous >= 0 &&
            tokens[previous].Location.End == tokens[previous + 1].Location.Start && tokens[previous].Text == "\\"; previous--)
            count++;
        return count % 2 != 0;
    }

    private static bool IsSkipped(Token token) =>
        token.Kind is TokenKind.Whitespace or TokenKind.Formatting || IsCitation(token) ||
        (token.Kind is TokenKind.Punctuation or TokenKind.Symbol &&
         token.Text is "\u201c" or "\u201d" or "\"" or "\u2018" or "\u2014" or "\u2013" or "--");

    // Bracketed references such as "[1 - 3]" are opaque to the grammar and carry no structure.
    public static bool IsCitation(Token token) =>
        token.Kind == TokenKind.Opaque && token.Text.StartsWith('[') && token.Text.EndsWith(']');

    // Index of the closing "]" of a tokenized numeric reference such as "[ 1 - 3 ]", or -1.
    public static int NumericCitationEnd(IReadOnlyList<Token> tokens, int index)
    {
        if (tokens[index].Text != "[")
            return -1;
        var sawNumber = false;
        for (var i = index + 1; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Text == "]")
                return sawNumber ? i : -1;
            if (token.Kind == TokenKind.Number)
                sawNumber = true;
            else if (token.Kind != TokenKind.Whitespace && token.Text is not ("-" or "," or "\u2013" or "\u2014"))
                return -1;
        }
        return -1;
    }

    public static bool IsComma(Token token) => token.Kind == TokenKind.Punctuation && token.Text == ",";

    public static bool IsPause(Token token) =>
        token.Kind == TokenKind.Punctuation && token.Text is ":" or ";" or ",";

    private void SkipWhitespace() => Position = SkipFrom(Position);

    // Whitespace, citations, quotes, dashes and balanced parenthetical groups never affect the grammar.
    private int SkipFrom(int index)
    {
        while (index < _tokens.Count)
        {
            if (IsSkipped(_tokens[index]) || _tokens[index].Text == "." && SentenceBoundary.IsAbbreviationPoint(_tokens, index))
            {
                index++;
            }
            else if (NumericCitationEnd(_tokens, index) is var citationEnd and >= 0)
            {
                index = citationEnd + 1;
            }
            else if (_tokens[index].Text == "(" && ParentheticalEnd(index) is { } end)
            {
                index = end + 1;
            }
            else
            {
                break;
            }
        }
        return index;
    }

    private int? ParentheticalEnd(int open)
    {
        var depth = 0;
        for (var i = open; i < _tokens.Count; i++)
        {
            if (_tokens[i].Kind == TokenKind.Opaque)
                return null;
            if (_tokens[i].Text == "(")
            {
                if (++depth > 128) return null;
            }
            else if (_tokens[i].Text == ")" && --depth == 0)
                return i;
        }
        return null;
    }
}
