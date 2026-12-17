using System.Globalization;
using System.Text.RegularExpressions;

namespace HIVE;

internal static class LiteralParser
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private const string NumberPattern = @"[+-]?(?:(?:\d{1,3}(?:,\d{3})+|\d+)(?:\.\d+)?|\.\d+)(?:[eE][+-]?\d+)?";
    private static readonly Regex Dates = new(
        @"(?:\d{4}[-/]\d{1,2}[-/]\d{1,2}|\d{1,2}/\d{1,2}/\d{4}|(?:January|February|March|April|May|June|July|August|September|October|November|December|Jan|Feb|Mar|Apr|Jun|Jul|Aug|Sep|Sept|Oct|Nov|Dec)[ \t]+\d{1,2},?[ \t]+\d{4}|\d{1,2}[ \t]+(?:January|February|March|April|May|June|July|August|September|October|November|December|Jan|Feb|Mar|Apr|Jun|Jul|Aug|Sep|Sept|Oct|Nov|Dec)[ \t]+\d{4})", Options);
    private static readonly Regex Temperatures = new(
        @"(?<value>" + NumberPattern + @")[ \t]*(?:°[ \t]*(?<symbol>[CFK])|degrees?[ \t]+(?<name>Celsius|Fahrenheit|Kelvin)|(?<kelvin>Kelvin|K))", Options);
    private static readonly string[] DateFormats =
    [
        "yyyy-M-d", "yyyy/M/d", "M/d/yyyy", "d/M/yyyy", "MMMM d, yyyy", "MMM d, yyyy",
        "MMMM d yyyy", "MMM d yyyy", "d MMMM yyyy", "d MMM yyyy"
    ];

    public static IReadOnlyList<LiteralNode> Parse(IReadOnlyList<Token> tokens)
    {
        if (tokens.Count == 0)
            return [];
        var text = string.Concat(tokens.Select(token => token.Text));
        var start = tokens[0].Location.Start;
        var literals = new List<LiteralNode>();
        var excluded = tokens.Where(token => token.Kind == TokenKind.Opaque).Select(token => token.Location).ToList();
        for (var index = 0; index < tokens.Count; index++)
        {
            var end = TokenCursor.NumericCitationEnd(tokens, index);
            if (end < 0) continue;
            excluded.Add(new Location(tokens[index].Location.Start, tokens[end].Location.End - tokens[index].Location.Start));
            index = end;
        }

        bool IsExcluded(Location location) => excluded.Any(span => span.Start < location.End && location.Start < span.End);
        bool Overlaps(Location location) => literals.Any(literal =>
            literal.Location.Start < location.End && location.Start < literal.Location.End);
        bool IsBounded(Match match) =>
            (match.Index == 0 || !char.IsLetterOrDigit(text[match.Index - 1]) && text[match.Index - 1] is not '.' and not ',') &&
            (match.Index + match.Length == text.Length || !char.IsLetterOrDigit(text[match.Index + match.Length]));

        foreach (Match match in Dates.Matches(text))
        {
            var location = new Location(start + match.Index, match.Length);
            if (!IsBounded(match) || IsExcluded(location)) continue;
            var dateText = Regex.Replace(match.Value, @"\bSept\b", "Sep", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var candidates = DateFormats.Select(format => DateOnly.TryParseExact(dateText, format,
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? (DateOnly?)date : null)
                .Where(date => date.HasValue).Select(date => date!.Value).Distinct().Order().ToArray();
            if (candidates.Length > 0) literals.Add(new DateLiteralNode(location, match.Value, candidates));
        }

        foreach (Match match in Temperatures.Matches(text))
        {
            var location = new Location(start + match.Index, match.Length);
            if (!IsBounded(match) || IsExcluded(location) || Overlaps(location) || !decimal.TryParse(match.Groups["value"].Value,
                    NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var value))
                continue;
            var unit = match.Groups["symbol"].Success ? match.Groups["symbol"].Value
                : match.Groups["name"].Success ? match.Groups["name"].Value : match.Groups["kelvin"].Value;
            literals.Add(new TemperatureLiteralNode(location, match.Value, value, char.ToUpperInvariant(unit[0]) switch
            {
                'C' => TemperatureUnit.Celsius,
                'F' => TemperatureUnit.Fahrenheit,
                _ => TemperatureUnit.Kelvin
            }));
        }

        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token.Kind != TokenKind.Number) continue;
            var location = token.Location;
            var valueText = token.Text;
            if (index > 0 && tokens[index - 1] is { Text: "+" or "-" } sign && sign.Location.End == location.Start &&
                (index < 2 || tokens[index - 2].Kind is TokenKind.Whitespace or TokenKind.Symbol or TokenKind.Punctuation))
            {
                location = new Location(sign.Location.Start, location.End - sign.Location.Start);
                valueText = sign.Text + valueText;
            }
            if (!IsExcluded(location) && !Overlaps(location) && decimal.TryParse(valueText, NumberStyles.Float | NumberStyles.AllowThousands,
                    CultureInfo.InvariantCulture, out var value))
                literals.Add(new NumberLiteralNode(location, valueText, value));
        }
        return literals.OrderBy(literal => literal.Location.Start).ToArray();
    }
}