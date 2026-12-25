using System.Globalization;

namespace HIVE;

public static class LiteralParser
{
    internal static DataValueNode? StandaloneData(IReadOnlyList<Token> tokens, IReadOnlyList<LiteralNode> literals)
    {
        var significant = tokens.Where(token => token.Kind is not (TokenKind.Whitespace or TokenKind.Formatting)).ToArray();
        if (significant.Length == 0) return null;
        var first = significant[0].Location.Start;
        var end = significant[^1].Location.End;
        var value = literals.FirstOrDefault(literal => literal is not QuotedTextLiteralNode &&
            literal.Location.Start == first && literal.Location.End == end);
        return value is null ? null : new DataValueNode(value.Location, value);
    }

    private static readonly string[] DateFormats =
    [
        "yyyy-M-d", "yyyy/M/d", "M/d/yyyy", "d/M/yyyy", "MMMM d, yyyy", "MMM d, yyyy",
        "MMMM d yyyy", "MMM d yyyy", "d MMMM yyyy", "d MMM yyyy"
    ];

    private static readonly HashSet<string> Months = new(StringComparer.OrdinalIgnoreCase)
    {
        "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December",
        "Jan", "Feb", "Mar", "Apr", "Jun", "Jul", "Aug", "Sep", "Sept", "Oct", "Nov", "Dec"
    };

    public static IReadOnlyList<LiteralNode> Parse(IReadOnlyList<Token> tokens)
    {
        var result = new List<LiteralNode>();
        for (var index = 0; index < tokens.Count;)
        {
            if (tokens[index].Kind == TokenKind.Opaque)
            {
                index++;
                continue;
            }
            var citationEnd = TokenCursor.NumericCitationEnd(tokens, index);
            if (citationEnd >= 0)
            {
                index = citationEnd + 1;
                continue;
            }
            if (TryIdentifier(tokens, index, out var identifier, out var end))
                result.Add(identifier!);
            else if (TryTime(tokens, index, out var time, out end))
                result.Add(time!);
            else if (TryDate(tokens, index, out var date, out end))
                result.Add(date!);
            else if (TryNumber(tokens, index, out var number, out end))
            {
                if (TryTemperature(tokens, index, end, number, out var temperature, out var temperatureEnd))
                {
                    result.Add(temperature!);
                    end = temperatureEnd;
                }
                else if (TryPercentage(tokens, index, end, number!, out var percentage, out var percentageEnd))
                {
                    result.Add(percentage!);
                    end = percentageEnd;
                }
                else result.Add(number!);
            }
            else
            {
                index++;
                continue;
            }
            index = end;
        }
        result.AddRange(Ranges(tokens, result));
        result.AddRange(QuotedTexts(tokens));
        return result.OrderBy(literal => literal.Location.Start).ThenByDescending(literal => literal.Location.Length).ToArray();
    }

    private static IReadOnlyList<LiteralRangeNode> Ranges(IReadOnlyList<Token> tokens, IReadOnlyList<LiteralNode> literals)
    {
        if (literals.Count < 2 || tokens.Count == 0) return [];
        var text = Text(tokens, 0, tokens.Count);
        var offset = tokens[0].Location.Start;
        var result = new List<LiteralRangeNode>();
        for (var index = 0; index + 1 < literals.Count; index++)
        {
            var from = literals[index];
            var to = literals[index + 1];
            if (from.GetType() != to.GetType() || from is not (NumberLiteralNode or DateLiteralNode or TimeLiteralNode or PercentageLiteralNode or TemperatureLiteralNode)) continue;
            var separatorStart = from.Location.End - offset;
            var separatorLength = to.Location.Start - from.Location.End;
            if (separatorLength < 4 || separatorStart < 0 || separatorStart + separatorLength > text.Length) continue;
            var separator = text.Substring(separatorStart, separatorLength);
            if (separator[0] is not (' ' or '\t') || separator[^1] is not (' ' or '\t') ||
                !separator.Trim(' ', '\t').Equals("to", StringComparison.OrdinalIgnoreCase)) continue;
            var location = new Location(from.Location.Start, to.Location.End - from.Location.Start);
            result.Add(new LiteralRangeNode(location, text.Substring(location.Start - offset, location.Length), from, to));
        }
        return result;
    }

    private static IReadOnlyList<QuotedTextLiteralNode> QuotedTexts(IReadOnlyList<Token> tokens)
    {
        var result = new List<QuotedTextLiteralNode>();
        int? opening = null;
        string? closing = null;
        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token.Kind == TokenKind.Opaque || token.Kind == TokenKind.Whitespace &&
                token.Text.Any(character => character is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029'))
            {
                opening = null;
                continue;
            }
            if (token.Text is not ("\"" or "\u201c" or "\u201d") || TokenCursor.IsEscaped(tokens, index)) continue;
            if (opening is null)
            {
                if (token.Text == "\u201d") continue;
                opening = index;
                closing = token.Text == "\u201c" ? "\u201d" : "\"";
            }
            else if (token.Text == closing)
            {
                var text = Text(tokens, opening.Value, index + 1);
                result.Add(new QuotedTextLiteralNode(Span(tokens, opening.Value, index + 1), text, text[1..^1]));
                opening = null;
            }
            else if (token.Text == "\u201c") opening = null;
        }
        return result;
    }

    private static bool TryIdentifier(IReadOnlyList<Token> tokens, int start, out IdentifierLiteralNode? identifier, out int end)
    {
        identifier = null;
        end = start;
        if (!StartsAtBoundary(tokens, start) || start > 0 && Adjacent(tokens, start - 1, start) && tokens[start - 1].Text == "-") return false;
        var index = start;
        while (index < tokens.Count && (index == start || Adjacent(tokens, index - 1, index)) &&
            tokens[index].Kind is TokenKind.Word or TokenKind.UnknownWord or TokenKind.Number or TokenKind.Punctuation or TokenKind.Symbol &&
            tokens[index].Text.All(character => char.IsAsciiLetterOrDigit(character) || character == '-')) index++;
        if (index == start) return false;
        var text = Text(tokens, start, index);
        var groups = text.Split('-');
        if (groups.Length < 2 || groups[0].Length is < 2 or > 16 || !char.IsAsciiLetterUpper(groups[0][0]) ||
            !groups[0].All(character => char.IsAsciiLetterUpper(character) || char.IsAsciiDigit(character)) ||
            groups.Skip(1).Any(group => group.Length == 0) || !groups.Skip(1).Any(group => group.Any(char.IsAsciiDigit)) ||
            groups.Length == 2 && (groups[1].Length > 8 || !groups[1].All(char.IsAsciiDigit))) return false;
        end = index;
        identifier = new IdentifierLiteralNode(Span(tokens, start, end), text);
        return true;
    }

    private static bool TryTime(IReadOnlyList<Token> tokens, int start, out TimeLiteralNode? time, out int end)
    {
        time = null;
        end = start;
        if (!StartsAtBoundary(tokens, start) || start > 0 && tokens[start - 1].Text == ":" && Adjacent(tokens, start - 1, start) ||
            !IsDigits(tokens, start) || tokens[start].Text.Length > 2 ||
            start + 2 >= tokens.Count || tokens[start + 1].Text != ":" || !Adjacent(tokens, start, start + 1) ||
            !IsDigits(tokens, start + 2) || tokens[start + 2].Text.Length != 2 || !Adjacent(tokens, start + 1, start + 2) ||
            !int.TryParse(tokens[start].Text, NumberStyles.None, CultureInfo.InvariantCulture, out var hour) || hour is < 1 or > 12 ||
            !int.TryParse(tokens[start + 2].Text, NumberStyles.None, CultureInfo.InvariantCulture, out var minute) || minute > 59)
            return false;
        var index = start + 3;
        SkipHorizontalSpace(tokens, ref index);
        if (index >= tokens.Count || !(tokens[index].Text.Equals("AM", StringComparison.OrdinalIgnoreCase) ||
            tokens[index].Text.Equals("PM", StringComparison.OrdinalIgnoreCase)) || !EndsAtBoundary(tokens, index + 1)) return false;
        var afternoon = tokens[index].Text.Equals("PM", StringComparison.OrdinalIgnoreCase);
        end = index + 1;
        time = new TimeLiteralNode(Span(tokens, start, end), Text(tokens, start, end), new TimeOnly(hour % 12 + (afternoon ? 12 : 0), minute));
        return true;
    }

    private static bool TryDate(IReadOnlyList<Token> tokens, int start, out DateLiteralNode? date, out int end)
    {
        date = null;
        end = start;
        if (!StartsAtBoundary(tokens, start)) return false;
        var index = start;
        if (IsDigits(tokens, index) && index + 4 < tokens.Count && tokens[index + 1].Text is "-" or "/" &&
            Adjacent(tokens, index, index + 1) && IsDigits(tokens, index + 2) && Adjacent(tokens, index + 1, index + 2) &&
            tokens[index + 3].Text == tokens[index + 1].Text && Adjacent(tokens, index + 2, index + 3) &&
            IsDigits(tokens, index + 4) && Adjacent(tokens, index + 3, index + 4) &&
            (tokens[index].Text.Length == 4 || tokens[index + 1].Text == "/" && tokens[index + 4].Text.Length == 4))
        {
            index += 5;
        }
        else if (index < tokens.Count && Months.Contains(tokens[index].Text))
        {
            index++;
            if (!SkipHorizontalSpace(tokens, ref index) || !IsDigits(tokens, index)) return false;
            index++;
            if (index < tokens.Count && tokens[index].Text == ",") index++;
            if (!SkipHorizontalSpace(tokens, ref index) || !IsYear(tokens, index)) return false;
            index++;
        }
        else if (IsDigits(tokens, index))
        {
            index++;
            if (!SkipHorizontalSpace(tokens, ref index) || index >= tokens.Count || !Months.Contains(tokens[index].Text)) return false;
            index++;
            if (!SkipHorizontalSpace(tokens, ref index) || !IsYear(tokens, index)) return false;
            index++;
        }
        else return false;

        if (!EndsAtBoundary(tokens, index)) return false;
        var text = Text(tokens, start, index);
        var normalized = string.Concat(tokens.Skip(start).Take(index - start).Select(token =>
            token.Text.Equals("Sept", StringComparison.OrdinalIgnoreCase) ? "Sep" : token.Text));
        var candidates = DateFormats.Select(format => DateOnly.TryParseExact(normalized, format,
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var value) ? (DateOnly?)value : null)
            .Where(value => value.HasValue).Select(value => value!.Value).Distinct().Order().ToArray();
        if (candidates.Length == 0) return false;
        end = index;
        date = new DateLiteralNode(Span(tokens, start, end), text, candidates);
        return true;
    }

    private static bool TryNumber(IReadOnlyList<Token> tokens, int start, out NumberLiteralNode? number, out int end)
    {
        number = null;
        end = start;
        if (!StartsAtBoundary(tokens, start)) return false;
        var index = start;
        if (tokens[index].Text is "+" or "-")
        {
            if (index > 0 && tokens[index - 1].Location.End == tokens[index].Location.Start &&
                tokens[index - 1].Kind is TokenKind.Number or TokenKind.Word or TokenKind.UnknownWord) return false;
            index++;
            if (index >= tokens.Count || !Adjacent(tokens, index - 1, index)) return false;
        }
        if (IsDigits(tokens, index))
        {
            var firstLength = tokens[index].Text.Length;
            index++;
            while (firstLength <= 3 && index + 1 < tokens.Count && tokens[index].Text == "," &&
                   IsDigits(tokens, index + 1) && tokens[index + 1].Text.Length == 3 &&
                   Adjacent(tokens, index - 1, index) && Adjacent(tokens, index, index + 1))
                index += 2;
            if (index + 1 < tokens.Count && tokens[index].Text == "." && IsDigits(tokens, index + 1) &&
                Adjacent(tokens, index - 1, index) && Adjacent(tokens, index, index + 1)) index += 2;
        }
        else if (index + 1 < tokens.Count && tokens[index].Text == "." && IsDigits(tokens, index + 1) &&
                 Adjacent(tokens, index, index + 1))
            index += 2;
        else return false;

        if (index < tokens.Count && tokens[index].Text is "e" or "E" && Adjacent(tokens, index - 1, index))
        {
            var exponent = index + 1;
            if (exponent < tokens.Count && tokens[exponent].Text is "+" or "-" && Adjacent(tokens, exponent - 1, exponent)) exponent++;
            if (IsDigits(tokens, exponent) && Adjacent(tokens, exponent - 1, exponent)) index = exponent + 1;
        }
        if (!EndsAtBoundary(tokens, index)) return false;
        var text = Text(tokens, start, index);
        if (!decimal.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var value))
            return false;
        end = index;
        number = new NumberLiteralNode(Span(tokens, start, end), text, value);
        return true;
    }

    private static bool TryPercentage(IReadOnlyList<Token> tokens, int start, int numberEnd, NumberLiteralNode number,
        out PercentageLiteralNode? percentage, out int end)
    {
        percentage = null;
        end = numberEnd;
        var index = numberEnd;
        SkipHorizontalSpace(tokens, ref index);
        if (index >= tokens.Count || tokens[index].Text != "%" || !EndsAtBoundary(tokens, index + 1)) return false;
        end = index + 1;
        percentage = new PercentageLiteralNode(Span(tokens, start, end), Text(tokens, start, end), number.Value);
        return true;
    }

    private static bool TryTemperature(IReadOnlyList<Token> tokens, int start, int numberEnd, NumberLiteralNode? number,
        out TemperatureLiteralNode? temperature, out int end)
    {
        temperature = null;
        end = numberEnd;
        var index = numberEnd;
        SkipHorizontalSpace(tokens, ref index);
        if (index >= tokens.Count) return false;
        string unit;
        if (tokens[index].Text == "°")
        {
            index++;
            SkipHorizontalSpace(tokens, ref index);
            if (index >= tokens.Count || tokens[index].Text.ToUpperInvariant() is not ("C" or "F" or "K")) return false;
            unit = tokens[index++].Text;
        }
        else if (tokens[index].Text.Equals("degree", StringComparison.OrdinalIgnoreCase) ||
                 tokens[index].Text.Equals("degrees", StringComparison.OrdinalIgnoreCase))
        {
            index++;
            if (!SkipHorizontalSpace(tokens, ref index) || index >= tokens.Count ||
                tokens[index].Text.ToLowerInvariant() is not ("celsius" or "fahrenheit" or "kelvin")) return false;
            unit = tokens[index++].Text;
        }
        else if (tokens[index].Text.Equals("K", StringComparison.OrdinalIgnoreCase) ||
                 tokens[index].Text.Equals("Kelvin", StringComparison.OrdinalIgnoreCase))
            unit = tokens[index++].Text;
        else return false;

        if (!EndsAtBoundary(tokens, index)) return false;

        var kind = char.ToUpperInvariant(unit[0]) switch
        {
            'C' => TemperatureUnit.Celsius,
            'F' => TemperatureUnit.Fahrenheit,
            _ => TemperatureUnit.Kelvin
        };
        end = index;
        temperature = new TemperatureLiteralNode(Span(tokens, start, end), Text(tokens, start, end), number!.Value, kind);
        return true;
    }

    private static bool IsDigits(IReadOnlyList<Token> tokens, int index) => index < tokens.Count && tokens[index].Kind == TokenKind.Number;
    private static bool IsYear(IReadOnlyList<Token> tokens, int index) => IsDigits(tokens, index) && tokens[index].Text.Length == 4;
    private static bool Adjacent(IReadOnlyList<Token> tokens, int first, int second) => tokens[first].Location.End == tokens[second].Location.Start;
    private static bool StartsAtBoundary(IReadOnlyList<Token> tokens, int index) => index == 0 || !Adjacent(tokens, index - 1, index) ||
        tokens[index - 1].Kind is not (TokenKind.Word or TokenKind.UnknownWord or TokenKind.Number);
    private static bool EndsAtBoundary(IReadOnlyList<Token> tokens, int index) => index >= tokens.Count || !Adjacent(tokens, index - 1, index) ||
        tokens[index].Kind is not (TokenKind.Word or TokenKind.UnknownWord or TokenKind.Number);
    private static Location Span(IReadOnlyList<Token> tokens, int start, int end) =>
        new(tokens[start].Location.Start, tokens[end - 1].Location.End - tokens[start].Location.Start);
    private static string Text(IReadOnlyList<Token> tokens, int start, int end) =>
        string.Concat(tokens.Skip(start).Take(end - start).Select(token => token.Text));

    private static bool SkipHorizontalSpace(IReadOnlyList<Token> tokens, ref int index)
    {
        if (index >= tokens.Count || tokens[index].Kind != TokenKind.Whitespace ||
            tokens[index].Text.Any(character => character is not (' ' or '\t'))) return false;
        index++;
        return true;
    }
}