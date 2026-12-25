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

    internal static bool TryReadDigits(this string text, ref int position)
    {
        if (!char.IsDigit(text[position])) return false;
        do position++;
        while (position < text.Length && char.IsDigit(text[position]));
        return true;
    }

    internal static TokenKind ReadPunctuationOrSymbol(this string text, ref int position)
    {
        var kind = char.IsPunctuation(text[position]) ? TokenKind.Punctuation : TokenKind.Symbol;
        if (text.AsSpan(position).StartsWith("...", StringComparison.Ordinal))
            position += 3;
        else if (text.AsSpan(position).StartsWith("--", StringComparison.Ordinal))
        {
            do position++;
            while (position < text.Length && text[position] == '-');
        }
        else
            position += char.IsSurrogatePair(text, position) ? 2 : 1;
        return kind;
    }

}
