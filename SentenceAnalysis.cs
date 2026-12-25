namespace HIVE;

internal sealed record SentenceAnalysis(SentenceTokenRegion Region, SentenceParse? Parsed, bool Complete,
    Location? UnparsedLocation, IReadOnlyList<GrammarRecovery> Recoveries)
{
    public static SentenceAnalysis Parse(SentenceTokenRegion region, List<ParseDiagnostic> diagnostics)
    {
        foreach (var token in region.Tokens)
            if (token.Kind == TokenKind.UnknownWord)
                diagnostics.Add(new ParseDiagnostic("unknown-word", "Word has no lexical match.", token.Text, token.Location));
        var parsed = new SentenceParser(region.Tokens).Parse();
        var complete = parsed is not null && parsed.UnparsedLocation is null;
        var recovery = complete ? (Remainder: (Location?)null, Segments: Array.Empty<GrammarRecovery>()) :
            Recover(region.Tokens, parsed?.UnparsedLocation ?? region.Location);
        if (!complete && region.Tokens.Any(token => token.Kind is TokenKind.Word or TokenKind.UnknownWord or TokenKind.Number))
        {
            var content = region.Tokens.Where(token => token.Kind != TokenKind.Whitespace).ToArray();
            var location = new Location(content[0].Location.Start, content[^1].Location.End - content[0].Location.Start);
            diagnostics.Add(new ParseDiagnostic("unparsed-sentence", "Sentence does not match the supported clause grammar or exceeds the nesting limit.",
                string.Concat(region.Tokens.Select(token => token.Text)).Substring(location.Start - region.Location.Start, location.Length), location));
        }
        return new SentenceAnalysis(region, parsed, complete, recovery.Remainder, recovery.Segments);
    }

    private static (Location? Remainder, GrammarRecovery[] Segments) Recover(IReadOnlyList<Token> tokens, Location remainder)
    {
        var segments = new List<GrammarRecovery>();
        var scan = 0;
        while (scan < tokens.Count && tokens[scan].Location.End <= remainder.Start) scan++;
        var lastContent = tokens.Count - 1;
        while (lastContent >= scan && tokens[lastContent].Kind is not (TokenKind.Word or TokenKind.UnknownWord or TokenKind.Number)) lastContent--;
        var boundaries = new List<int>();
        var depth = 0;
        string? closingQuote = null;
        for (var index = 0; index < lastContent; index++)
        {
            var token = tokens[index];
            if (token.Kind == TokenKind.Opaque) continue;
            if (token.Text is "\"" or "\u201c" or "\u201d" && !TokenCursor.IsEscaped(tokens, index))
            {
                if (closingQuote is null && token.Text != "\u201d")
                    closingQuote = token.Text == "\u201c" ? "\u201d" : "\"";
                else if (token.Text == closingQuote)
                    closingQuote = null;
            }
            else if (closingQuote is null && token.Text is "(" or "[" or "{") depth++;
            else if (closingQuote is null && token.Text is ")" or "]" or "}") depth = Math.Max(0, depth - 1);
            else if (closingQuote is null && depth == 0 && index >= scan && token.Text == ";") boundaries.Add(index);
        }
        if (boundaries.Count == 0) return (remainder, []);
        var first = new Location(remainder.Start, tokens[boundaries[0]].Location.End - remainder.Start);
        for (var index = 0; index < boundaries.Count; index++)
        {
            var start = boundaries[index] + 1;
            var end = index + 1 < boundaries.Count ? boundaries[index + 1] + 1 : tokens.Count;
            var slice = tokens.Skip(start).Take(end - start).ToArray();
            if (slice.Length == 0) continue;
            var parsed = new SentenceParser(slice).Parse();
            if (parsed is null)
                segments.Add(new GrammarRecovery(null, new Location(slice[0].Location.Start, slice[^1].Location.End - slice[0].Location.Start)));
            else
            {
                segments.Add(new GrammarRecovery(parsed, null));
                if (parsed.UnparsedLocation is { } unparsed) segments.Add(new GrammarRecovery(null, unparsed));
            }
        }
        return (first, segments.ToArray());
    }
}