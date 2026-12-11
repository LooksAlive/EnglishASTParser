using System.Globalization;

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

            if (char.IsLetter(text[position]))
            {
                position = ReadWord(text, position);
                words = _matcher.MatchWord(text[start..position]);
                kind = words.Count > 0 ? TokenKind.Word : TokenKind.UnknownWord;
            }
            else if (char.IsDigit(text[position]) ||
                (text[position] == '.' && position + 1 < text.Length && char.IsDigit(text[position + 1])))
            {
                position = ReadNumber(text, position);
                kind = TokenKind.Number;
            }
            else
            {
                kind = char.IsPunctuation(text[position]) ? TokenKind.Punctuation : TokenKind.Symbol;
                if (text.AsSpan(position).StartsWith("...", StringComparison.Ordinal))
                    position += 3;
                else if (text.AsSpan(position).StartsWith("--", StringComparison.Ordinal))
                    position += 2;
                else
                    position += char.IsSurrogatePair(text, position) ? 2 : 1;
            }

            tokens.Add(new Token(text[start..position], kind, new Location(start, position - start))
            {
                Words = words
            });
        }

        return tokens.AsReadOnly();
    }

    private static int ReadWord(string text, int position)
    {
        position++;
        while (position < text.Length)
        {
            var c = text[position];
            if (char.IsLetter(c) || char.GetUnicodeCategory(c) is
                UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
            {
                position++;
            }
            else if (c is '\'' or '\u2019' or '\u02BC' or '-' or '\u2010' or '\u2011' &&
                position + 1 < text.Length && char.IsLetter(text[position + 1]))
            {
                position++;
            }
            else
            {
                break;
            }
        }
        return position;
    }

    private static int ReadNumber(string text, int position)
    {
        if (text[position] == '.')
        {
            position = ReadDigits(text, position + 1);
        }
        else
        {
            var start = position;
            position = ReadDigits(text, position);
            if (position - start <= 3)
            {
                while (position < text.Length && text[position] == ',')
                {
                    var end = ReadDigits(text, position + 1);
                    if (end - position - 1 != 3)
                        break;
                    position = end;
                }
            }
            if (position + 1 < text.Length && text[position] == '.' && char.IsDigit(text[position + 1]))
                position = ReadDigits(text, position + 1);
        }

        if (position < text.Length && text[position] is 'e' or 'E')
        {
            var exponent = position + 1;
            if (exponent < text.Length && text[exponent] is '+' or '-')
                exponent++;
            var end = ReadDigits(text, exponent);
            if (end > exponent)
                position = end;
        }
        return position;
    }

    private static int ReadDigits(string text, int position)
    {
        while (position < text.Length && char.IsDigit(text[position]))
            position++;
        return position;
    }
}
