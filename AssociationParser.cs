namespace HIVE;

internal static class AssociationParser
{
    public static IReadOnlyList<AssociationNode> Parse(IReadOnlyList<Token> tokens, IReadOnlyList<InlineNode> inlines)
    {
        var links = inlines.Where(inline => inline.Kind == MarkdownInlineKind.Link && inline.Destination is not null)
            .OrderBy(inline => inline.Location.Start).ToArray();
        var associations = new List<AssociationNode>();
        var index = 0;
        foreach (var link in links)
        {
            while (index < tokens.Count && tokens[index].Location.End <= link.Location.End) index++;
            if (index >= tokens.Count || tokens[index].Location.Start < link.Location.End ||
                !SkipSpaces(tokens, ref index)) continue;
            if (index >= tokens.Count || tokens[index].Text is not ("-" or "–" or "—" or ":")) continue;
            var separator = tokens[index++];
            if (!SkipSpaces(tokens, ref index) || index >= tokens.Count) continue;
            var descriptionStart = index;
            if (links.Any(other => other.Location.Start == tokens[descriptionStart].Location.Start)) continue;
            while (index < tokens.Count && !ContainsLineBreak(tokens[index])) index++;
            var description = tokens.Skip(descriptionStart).Take(index - descriptionStart).ToArray();
            if (!description.Any(token => token.Kind is TokenKind.Word or TokenKind.UnknownWord or TokenKind.Number)) continue;
            var end = description[^1].Location.End;
            associations.Add(new AssociationNode(new Location(link.Location.Start, end - link.Location.Start), link, separator, description));
        }
        return associations;
    }

    private static bool SkipSpaces(IReadOnlyList<Token> tokens, ref int index)
    {
        if (index >= tokens.Count || tokens[index].Kind != TokenKind.Whitespace || ContainsLineBreak(tokens[index])) return false;
        index++;
        return true;
    }

    private static bool ContainsLineBreak(Token token) => token.Text.IndexOfAny(['\r', '\n', '\u0085', '\u2028', '\u2029']) >= 0;
}