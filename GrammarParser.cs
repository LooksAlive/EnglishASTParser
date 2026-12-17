namespace HIVE;

// Linguistic analysis: splits tokens into sentences and parses each into temporary grammatical structures.
internal sealed class GrammarParser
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
            var partial = parsed is null ? new SentenceParser(tokensInSentence).ParsePrefix() : null;
            sentences.Add(new GrammarSentence(new Location(first, end - first), tokensInSentence)
            {
                Clause = parsed?.Clause,
                Coordinations = parsed?.Coordinations ?? [],
                Fragment = parsed?.Fragment,
                PartialClause = partial?.Clause,
                UnparsedLocation = partial?.Remainder
            });
            if (parsed is null && tokensInSentence.Any(token =>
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

            if (sentenceEnded && token.Kind != TokenKind.Whitespace && !TokenCursor.IsClosingPunctuation(token) &&
                !inCitation && !TokenCursor.IsCitation(token))
                FinishSentence();

            sentenceTokens.Add(token);
            position += token.Text.Length;

            if (token.Kind == TokenKind.UnknownWord)
                diagnostics.Add(new ParseDiagnostic("unknown-word", "Word has no lexical match.", token.Text, token.Location));

            if (token.Kind == TokenKind.Whitespace && HasParagraphBreak(token.Text))
                FinishParagraph();
            else if (IsSentenceTerminator(token))
                sentenceEnded = true;
        }

        FinishParagraph();
        return new GrammarResult(new GrammarDocument(new Location(start, position - start), paragraphs.ToArray()), diagnostics.ToArray());
    }

    private static bool IsSentenceTerminator(Token token) =>
        token.Kind == TokenKind.Punctuation && token.Text is "." or "..." or "!" or "?";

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
