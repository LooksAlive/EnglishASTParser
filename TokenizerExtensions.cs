using System.Globalization;

namespace HIVE;

internal static class TokenizerExtensions
{
    internal static bool TryReadWhitespace(this string text, ref int position)
    {
        if (!char.IsWhiteSpace(text[position]))
            return false;

        do
            position++;
        while (position < text.Length && char.IsWhiteSpace(text[position]));
        return true;
    }

    internal static bool TryReadWord(this string text, ref int position)
    {
        if (!char.IsLetter(text[position]))
            return false;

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
        return true;
    }

    internal static bool TryReadNumber(this string text, ref int position)
    {
        if (!char.IsDigit(text[position]) &&
            !(text[position] == '.' && position + 1 < text.Length && char.IsDigit(text[position + 1])))
            return false;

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
        return true;
    }

    internal static TokenKind ReadPunctuationOrSymbol(this string text, ref int position)
    {
        var kind = char.IsPunctuation(text[position]) ? TokenKind.Punctuation : TokenKind.Symbol;
        if (text.AsSpan(position).StartsWith("...", StringComparison.Ordinal))
            position += 3;
        else if (text.AsSpan(position).StartsWith("--", StringComparison.Ordinal))
            position += 2;
        else
            position += char.IsSurrogatePair(text, position) ? 2 : 1;
        return kind;
    }

    private static int ReadDigits(string text, int position)
    {
        while (position < text.Length && char.IsDigit(text[position]))
            position++;
        return position;
    }
}
