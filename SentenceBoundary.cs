namespace HIVE;

internal sealed record SentenceTokenRegion(Location Location, IReadOnlyList<Token> Tokens, bool EndsParagraph);

internal static class SentenceBoundary
{
    private static readonly HashSet<string> Titles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Mr", "Mrs", "Ms", "Dr", "Prof", "Rev", "Hon", "St"
    };

    public static IReadOnlyList<SentenceTokenRegion> Split(IReadOnlyList<Token> tokens, int start)
    {
        var result = new List<SentenceTokenRegion>();
        var current = new List<Token>();
        var position = start;
        var sentenceEnded = false;
        var citationUntil = -1;
        var groupDepthChanges = BalancedGroupDepthChanges(tokens);
        var groupDepth = 0;
        void Finish(bool endsParagraph)
        {
            if (current.Count == 0) return;
            var first = current[0].Location.Start;
            result.Add(new SentenceTokenRegion(new Location(first, current[^1].Location.End - first), current.ToArray(), endsParagraph));
            current.Clear();
            sentenceEnded = false;
        }
        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token is null || string.IsNullOrEmpty(token.Text) || token.Location.Start != position || token.Location.Length != token.Text.Length)
                throw new ArgumentException("Tokens must cover the text contiguously in order, with nonempty text and matching UTF-16 locations.", nameof(tokens));
            groupDepth += groupDepthChanges[index];
            if (index > citationUntil && TokenCursor.NumericCitationEnd(tokens, index) is var end and >= 0) citationUntil = end;
            var inCitation = index <= citationUntil;
            if (sentenceEnded && token.Kind is not (TokenKind.Whitespace or TokenKind.Formatting) && !TokenCursor.IsClosingPunctuation(token) &&
                !inCitation && !TokenCursor.IsCitation(token)) Finish(false);
            current.Add(token);
            position += token.Text.Length;
            if (token.Kind == TokenKind.Whitespace && HasParagraphBreak(token.Text)) Finish(true);
            else if (groupDepth == 0 && EndsSentence(tokens, index)) sentenceEnded = true;
        }
        Finish(true);
        return result;
    }

    private static int[] BalancedGroupDepthChanges(IReadOnlyList<Token> tokens)
    {
        var changes = new int[tokens.Count + 1];
        var openings = new Stack<(int Index, string Text)>();
        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token is null || token.Kind == TokenKind.Opaque || token.Kind == TokenKind.Whitespace && HasParagraphBreak(token.Text))
            {
                openings.Clear();
                continue;
            }
            if (token.Text is "(" or "[" or "{") openings.Push((index, token.Text));
            else if (token.Text is ")" or "]" or "}")
            {
                if (openings.Count == 0) continue;
                var opening = openings.Pop();
                if ((opening.Text, token.Text) is not (("(", ")") or ("[", "]") or ("{", "}")))
                {
                    openings.Clear();
                    continue;
                }
                changes[opening.Index + 1]++;
                changes[index]--;
            }
        }
        return changes;
    }

    private static bool HasParagraphBreak(string text)
    {
        var lineBreaks = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '\r')
            {
                lineBreaks++;
                if (index + 1 < text.Length && text[index + 1] == '\n') index++;
            }
            else if (text[index] is '\n' or '\u0085' or '\u2028' or '\u2029') lineBreaks++;
            if (lineBreaks >= 2 || text[index] == '\u2029') return true;
        }
        return false;
    }

    public static bool EndsSentence(IReadOnlyList<Token> tokens, int index)
    {
        var token = tokens[index];
        if (token.Kind != TokenKind.Punctuation || token.Text is not ("." or "..." or "!" or "?")) return false;
        return token.Text != "." || !IsDecimalPoint(tokens, index) && !IsAbbreviationPoint(tokens, index);
    }

    private static bool IsDecimalPoint(IReadOnlyList<Token> tokens, int index) =>
        index + 1 < tokens.Count && tokens[index + 1].Kind == TokenKind.Number &&
        tokens[index].Location.End == tokens[index + 1].Location.Start &&
        !(index > 0 && tokens[index - 1].Location.End == tokens[index].Location.Start &&
          tokens[index - 1].Kind is TokenKind.Word or TokenKind.UnknownWord);

    internal static bool IsAbbreviationPoint(IReadOnlyList<Token> tokens, int index)
    {
        if (index == 0 || tokens[index - 1].Location.End != tokens[index].Location.Start) return false;
        var previous = tokens[index - 1].Text;
        if (index + 2 < tokens.Count && tokens[index].Location.End == tokens[index + 1].Location.Start &&
            tokens[index + 1].Location.End == tokens[index + 2].Location.Start && tokens[index + 2].Text == "." &&
            ((previous.Equals("e", StringComparison.OrdinalIgnoreCase) && tokens[index + 1].Text.Equals("g", StringComparison.OrdinalIgnoreCase)) ||
             (previous.Equals("i", StringComparison.OrdinalIgnoreCase) && tokens[index + 1].Text.Equals("e", StringComparison.OrdinalIgnoreCase))))
            return true;
        if (index >= 3 && tokens[index - 2].Text == "." && tokens[index - 3].Location.End == tokens[index - 2].Location.Start &&
            tokens[index - 2].Location.End == tokens[index - 1].Location.Start &&
            ((tokens[index - 3].Text.Equals("e", StringComparison.OrdinalIgnoreCase) && previous.Equals("g", StringComparison.OrdinalIgnoreCase)) ||
             (tokens[index - 3].Text.Equals("i", StringComparison.OrdinalIgnoreCase) && previous.Equals("e", StringComparison.OrdinalIgnoreCase))))
            return true;
        var next = index + 1;
        while (next < tokens.Count && tokens[next].Kind == TokenKind.Whitespace &&
               !tokens[next].Text.Any(character => character is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029')) next++;
        if (next >= tokens.Count || string.IsNullOrEmpty(tokens[next].Text) ||
            tokens[next].Kind is not (TokenKind.Word or TokenKind.UnknownWord)) return false;
        if (Titles.Contains(previous)) return true;
        if (previous.Length != 1 || !char.IsUpper(previous[0])) return false;
        var followsInitial = index >= 3 && tokens[index - 2].Text == "." &&
            tokens[index - 3].Text.Length == 1 && char.IsUpper(tokens[index - 3].Text[0]) &&
            tokens[index - 3].Location.End == tokens[index - 2].Location.Start &&
            tokens[index - 2].Location.End == tokens[index - 1].Location.Start;
        if (!followsInitial) return char.IsUpper(tokens[next].Text[0]);
        return char.IsLower(tokens[next].Text[0]) ||
            tokens[next].Text.Length == 1 && char.IsUpper(tokens[next].Text[0]) &&
            next + 1 < tokens.Count && tokens[next + 1].Text == "." &&
            tokens[next].Location.End == tokens[next + 1].Location.Start;
    }
}