namespace HIVE;

// Linguistic analysis: splits tokens into sentences and parses each into temporary grammatical structures.
public sealed class GrammarParser
{
    public GrammarResult Parse(IReadOnlyList<Token> tokens, int start = 0)
    {
        ArgumentNullException.ThrowIfNull(tokens);

        var paragraphs = new List<GrammarParagraph>();
        var sentences = new List<GrammarSentence>();
        var sentenceTokens = new List<Token>();
        var diagnostics = new List<ParseDiagnostic>();
        var position = start;
        var sentenceEnded = false;

        void FinishSentence()
        {
            if (sentenceTokens.Count == 0)
                return;
            var first = sentenceTokens[0].Location.Start;
            var end = sentenceTokens[^1].Location.End;
            var tokensInSentence = sentenceTokens.ToArray();
            var parsed = new SentenceParser(tokensInSentence).Parse();
            var complete = parsed is not null && parsed.UnparsedLocation is null;
            var recovery = complete ? (Remainder: (Location?)null, Segments: Array.Empty<GrammarRecovery>()) :
                Recover(tokensInSentence, parsed?.UnparsedLocation ?? new Location(first, end - first));
            sentences.Add(new GrammarSentence(new Location(first, end - first), tokensInSentence)
            {
                Clause = complete ? parsed?.Clause : null,
                Coordinations = complete ? parsed!.Coordinations : [],
                Fragment = complete ? parsed?.Fragment : null,
                Infinitive = parsed?.Infinitive,
                PartialClause = complete ? null : parsed?.Clause,
                PartialCoordinations = complete ? [] : parsed?.Coordinations ?? [],
                UnparsedLocation = recovery.Remainder,
                Recoveries = recovery.Segments
            });
            if (!complete && tokensInSentence.Any(token =>
                    token.Kind is TokenKind.Word or TokenKind.UnknownWord or TokenKind.Number))
            {
                var content = tokensInSentence.Where(token => token.Kind != TokenKind.Whitespace).ToArray();
                var location = new Location(content[0].Location.Start, content[^1].Location.End - content[0].Location.Start);
                diagnostics.Add(new ParseDiagnostic("unparsed-sentence", "Sentence does not match the supported clause grammar or exceeds the nesting limit.",
                    string.Concat(tokensInSentence.Select(token => token.Text))
                        .Substring(location.Start - first, location.Length), location));
            }
            sentenceTokens.Clear();
            sentenceEnded = false;
        }

        void FinishParagraph()
        {
            FinishSentence();
            if (sentences.Count == 0)
                return;
            var first = sentences[0].Location.Start;
            var end = sentences[^1].Location.End;
            paragraphs.Add(new GrammarParagraph(new Location(first, end - first), sentences.ToArray()));
            sentences.Clear();
        }

        var citationUntil = -1;
        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token is not null && index > citationUntil && TokenCursor.NumericCitationEnd(tokens, index) is var end and >= 0)
                citationUntil = end;
            var inCitation = index <= citationUntil;

            if (token is null || string.IsNullOrEmpty(token.Text) ||
                token.Location.Start != position || token.Location.Length != token.Text.Length)
                throw new ArgumentException("Tokens must cover the text contiguously in order, with nonempty text and matching UTF-16 locations.", nameof(tokens));

            if (sentenceEnded && token.Kind is not (TokenKind.Whitespace or TokenKind.Formatting) && !TokenCursor.IsClosingPunctuation(token) &&
                !inCitation && !TokenCursor.IsCitation(token))
                FinishSentence();

            sentenceTokens.Add(token);
            position += token.Text.Length;

            if (token.Kind == TokenKind.UnknownWord)
                diagnostics.Add(new ParseDiagnostic("unknown-word", "Word has no lexical match.", token.Text, token.Location));

            if (token.Kind == TokenKind.Whitespace && HasParagraphBreak(token.Text))
                FinishParagraph();
            else if (IsSentenceTerminator(token) && !IsDecimalPoint(tokens, index))
                sentenceEnded = true;
        }

        FinishParagraph();
        return new GrammarResult(new GrammarDocument(new Location(start, position - start), paragraphs.ToArray()), diagnostics.ToArray());
    }

    private static bool IsSentenceTerminator(Token token) =>
        token.Kind == TokenKind.Punctuation && token.Text is "." or "..." or "!" or "?";

    private static bool IsDecimalPoint(IReadOnlyList<Token> tokens, int index) =>
        tokens[index].Text == "." && index + 1 < tokens.Count && tokens[index + 1].Kind == TokenKind.Number &&
                tokens[index].Location.End == tokens[index + 1].Location.Start &&
                !(index > 0 && tokens[index - 1].Location.End == tokens[index].Location.Start &&
                    tokens[index - 1].Kind is TokenKind.Word or TokenKind.UnknownWord);

    private static (Location? Remainder, GrammarRecovery[] Segments) Recover(IReadOnlyList<Token> tokens, Location remainder)
    {
        var segments = new List<GrammarRecovery>();
        var scan = 0;
        while (scan < tokens.Count && tokens[scan].Location.End <= remainder.Start) scan++;
        var lastContent = tokens.Count - 1;
        while (lastContent >= scan && tokens[lastContent].Kind is not (TokenKind.Word or TokenKind.UnknownWord or TokenKind.Number))
            lastContent--;
        var boundaries = new List<int>();
        var depth = 0;
        var quoted = false;
        for (; scan < lastContent; scan++)
        {
            var token = tokens[scan];
            if (token.Kind == TokenKind.Opaque) continue;
            if (token.Text is "\"" or "“" or "”") quoted = !quoted;
            else if (!quoted && token.Text is "(" or "[" or "{") depth++;
            else if (!quoted && token.Text is ")" or "]" or "}") depth = Math.Max(0, depth - 1);
            else if (!quoted && depth == 0 && token.Text == ";") boundaries.Add(scan);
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

    private static bool HasParagraphBreak(string text)
    {
        var lineBreaks = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r')
            {
                lineBreaks++;
                if (i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
            }
            else if (text[i] is '\n' or '\u0085' or '\u2028' or '\u2029')
            {
                lineBreaks++;
            }

            if (lineBreaks >= 2 || text[i] == '\u2029')
                return true;
        }
        return false;
    }
}
