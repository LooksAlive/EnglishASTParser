namespace HIVE;

public sealed class Parser
{
    public ParseResult Parse(IReadOnlyList<Token> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);

        var paragraphs = new List<ParagraphNode>();
        var sentences = new List<SentenceNode>();
        var sentenceTokens = new List<Token>();
        var diagnostics = new List<ParseDiagnostic>();
        var position = 0;
        var sentenceEnded = false;

        void FinishSentence()
        {
            if (sentenceTokens.Count == 0)
                return;
            var first = sentenceTokens[0].Location.Start;
            var end = sentenceTokens[^1].Location.End;
            sentences.Add(new SentenceNode(new Location(first, end - first), sentenceTokens.ToArray()));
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
            paragraphs.Add(new ParagraphNode(new Location(first, end - first), sentences.ToArray()));
            sentences.Clear();
        }

        foreach (var token in tokens)
        {
            if (token is null || string.IsNullOrEmpty(token.Text) ||
                token.Location.Start != position || token.Location.Length != token.Text.Length)
                throw new ArgumentException("Tokens must cover the text contiguously in order, with nonempty text and matching UTF-16 locations.", nameof(tokens));

            if (sentenceEnded && token.Kind != TokenKind.Whitespace && !IsClosingPunctuation(token))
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
        return new ParseResult(new DocumentNode(new Location(0, position), paragraphs.ToArray()), diagnostics.ToArray());
    }

    private static bool IsSentenceTerminator(Token token) =>
        token.Kind == TokenKind.Punctuation && token.Text is "." or "..." or "!" or "?";

    private static bool IsClosingPunctuation(Token token) =>
        token.Kind == TokenKind.Punctuation &&
        token.Text is "." or "..." or "!" or "?" or "\"" or "'" or "\u2019" or "\u201d" or ")" or "]" or "}";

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
