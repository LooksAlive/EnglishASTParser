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
            if (char.IsWhiteSpace(text[position]))
            {
                position++;
                continue;
            }

            var start = position;
            TokenKind kind;
            IReadOnlyList<Word> words = [];

            if (text.TryReadWord(ref position))
            {
                words = _matcher.MatchWord(text[start..position]);
                kind = words.Count > 0 ? TokenKind.Word : TokenKind.UnknownWord;
            }
            else if (text.TryReadNumber(ref position))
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
