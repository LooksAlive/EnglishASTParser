namespace HIVE;

public sealed class Tokenizer
{
    private readonly WordMatcher _matcher;

    public Tokenizer(WordMatcher matcher)
    {
        ArgumentNullException.ThrowIfNull(matcher);
        _matcher = matcher;
    }

    public IReadOnlyList<Token> Tokenize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var tokens = new List<Token>();
        var position = 0;

        while (position < text.Length)
        {
            var start = position;
            TokenKind kind;
            IReadOnlyList<Word> words = [];

            if (text.TryReadWhitespace(ref position))
            {
                kind = TokenKind.Whitespace;
            }
            else if (text.TryReadWord(ref position))
            {
                var word = text[start..position];
                words = _matcher.MatchWord(word);
                kind = words.Count > 0 || TokenCursor.IsPronounContraction(word) || TokenCursor.IsNegatedAuxiliary(word)
                    ? TokenKind.Word : TokenKind.UnknownWord;
            }
            else if (text.TryReadDigits(ref position))
            {
                kind = TokenKind.Number;
            }
            else
            {
                kind = text.ReadPunctuationOrSymbol(ref position);
            }

            tokens.Add(new Token(text[start..position], kind, new Location(start, position - start))
            {
                Words = words
            });
        }

        return tokens.AsReadOnly();
    }
}
