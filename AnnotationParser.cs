namespace HIVE;

internal static class AnnotationParser
{
    private sealed class GroupFrame(Token open)
    {
        public Token Open { get; } = open;
        public List<GroupNode> Children { get; } = [];
    }

    public static IReadOnlyList<AstNode> Parse(IReadOnlyList<Token> tokens)
    {
        if (tokens.Count == 0) return [];
        var text = string.Concat(tokens.Select(token => token.Text));
        var offset = tokens[0].Location.Start;
        var groups = new List<GroupNode>();
        var stack = new Stack<GroupFrame>();
        void ClearUnclosed()
        {
            while (stack.Count > 0) groups.AddRange(stack.Pop().Children);
        }
        foreach (var token in tokens)
        {
            if (token.Kind == TokenKind.Formatting) continue;
            if (token.Kind == TokenKind.Opaque)
            {
                ClearUnclosed();
                continue;
            }
            if (token.Text is "(" or "[" or "{" or "<")
            {
                if (stack.Count >= 128) { ClearUnclosed(); continue; }
                stack.Push(new GroupFrame(token));
            }
            else if (token.Text is ")" or "]" or "}" or ">")
            {
                if (stack.Count == 0) continue;
                var open = stack.Peek().Open.Text;
                if (!DelimitersMatch(open, token.Text))
                {
                    ClearUnclosed();
                    continue;
                }
                var frame = stack.Pop();
                var location = new Location(frame.Open.Location.Start, token.Location.End - frame.Open.Location.Start);
                var group = new GroupNode(location, text.Substring(location.Start - offset, location.Length), open, token.Text, frame.Children.ToArray());
                if (stack.Count == 0) groups.Add(group);
                else stack.Peek().Children.Add(group);
            }
        }
        ClearUnclosed();
        var annotations = new List<AstNode>(groups);
        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token.Kind is not (TokenKind.Symbol or TokenKind.Punctuation)) continue;
            var dash = token.Text is "\u2013" or "\u2014" ||
                token.Text.Length > 0 && token.Text.All(character => character == '-');
            if (token.Kind == TokenKind.Symbol || dash || token.Text is "&" or "+" or "=" or "%" or "*" or "/" or "@" or "#" or "|" or "^" or "~" or "\\" or ":" or ";")
                annotations.Add(new SymbolNode(token.Location, token.Text));
            if (!dash && token.Text is not ("&" or ":" or "=")) continue;
            if ((dash || token.Text == "=") && (!HasHorizontalSpace(tokens, index - 1) || !HasHorizontalSpace(tokens, index + 1))) continue;
            if (token.Text == ":" && !HasHorizontalSpace(tokens, index + 1)) continue;
            var left = Operand(tokens, text, offset, index - 1, -1);
            var right = Operand(tokens, text, offset, index + 1, 1);
            if (left is null || right is null) continue;
            var location = new Location(left.Location.Start, right.Location.End - left.Location.Start);
            annotations.Add(new RelationCandidateNode(location, text.Substring(location.Start - offset, location.Length), left, token.Text, right));
        }
        annotations.AddRange(ListCandidates(tokens, text, offset, ",", 3));
        annotations.AddRange(ListCandidates(tokens, text, offset, ";", 2));
        annotations.AddRange(ListCandidates(tokens, text, offset, "/", 2));
        return annotations.OrderBy(annotation => annotation.Location.Start).ThenByDescending(annotation => annotation.Location.Length).ToArray();
    }

    private static IReadOnlyList<SeparatedListCandidateNode> ListCandidates(IReadOnlyList<Token> tokens, string text, int offset,
        string separator, int minimumItems)
    {
        var result = new List<SeparatedListCandidateNode>();
        var current = new List<Token>();
        var items = new List<TextSpanNode>();
        var delimiters = new Stack<string>();
        string? quote = null;
        var mismatched = false;
        TextSpanNode? Part()
        {
            var first = current.FindIndex(token => token.Kind is not (TokenKind.Whitespace or TokenKind.Formatting));
            var last = current.FindLastIndex(token => token.Kind is not (TokenKind.Whitespace or TokenKind.Formatting));
            if (first < 0 || !current.Any(token => token.Kind is TokenKind.Word or TokenKind.UnknownWord or TokenKind.Number)) return null;
            var location = new Location(current[first].Location.Start, current[last].Location.End - current[first].Location.Start);
            return new TextSpanNode(location, text.Substring(location.Start - offset, location.Length));
        }
        void Finish()
        {
            if (items.Count > 0 && Part() is { } final) items.Add(final);
            if (items.Count >= minimumItems)
            {
                var location = new Location(items[0].Location.Start, items[^1].Location.End - items[0].Location.Start);
                result.Add(new SeparatedListCandidateNode(location, text.Substring(location.Start - offset, location.Length), separator, items.ToArray()));
            }
            current.Clear();
            items.Clear();
        }
        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (mismatched)
            {
                if (token.Kind == TokenKind.Opaque || token.Kind == TokenKind.Whitespace &&
                    token.Text.Any(character => character is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029') ||
                    SentenceBoundary.EndsSentence(tokens, index))
                    mismatched = false;
                continue;
            }
            if (token.Kind == TokenKind.Opaque || token.Kind == TokenKind.Whitespace &&
                token.Text.Any(character => character is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029'))
            {
                Finish();
                delimiters.Clear();
                quote = null;
                continue;
            }
            if (token.Text is "\"" or "\u201c" or "\u201d" && !TokenCursor.IsEscaped(tokens, index))
            {
                if (quote is null && token.Text != "\u201d") quote = token.Text == "\u201c" ? "\u201d" : "\"";
                else if (token.Text == quote) quote = null;
            }
            else if (quote is null && token.Text is "(" or "[" or "{" or "<") delimiters.Push(token.Text);
            else if (quote is null && token.Text is ")" or "]" or "}" or ">" && delimiters.Count > 0)
            {
                if (!DelimitersMatch(delimiters.Pop(), token.Text))
                {
                    current.Clear();
                    items.Clear();
                    delimiters.Clear();
                    mismatched = true;
                    continue;
                }
            }
            if (quote is null && delimiters.Count == 0)
            {
                var numericComma = token.Text == "," && index > 0 && index + 1 < tokens.Count &&
                    tokens[index - 1].Kind == TokenKind.Number && tokens[index + 1].Kind == TokenKind.Number &&
                    tokens[index - 1].Location.End == token.Location.Start && token.Location.End == tokens[index + 1].Location.Start;
                if (token.Text == separator && !numericComma &&
                    (separator != "/" || HasHorizontalSpace(tokens, index - 1) && HasHorizontalSpace(tokens, index + 1)))
                {
                    if (Part() is { } part) items.Add(part); else Finish();
                    current.Clear();
                    continue;
                }
                if (token.Text is "." or "!" or "?" or ":" || token.Text == ";" && separator != ";")
                {
                    Finish();
                    continue;
                }
            }
            current.Add(token);
        }
        Finish();
        return result;
    }

    private static bool DelimitersMatch(string open, string close) =>
        (open, close) is ("(", ")") or ("[", "]") or ("{", "}") or ("<", ">");

    private static bool HasHorizontalSpace(IReadOnlyList<Token> tokens, int index) => index >= 0 && index < tokens.Count &&
        tokens[index].Kind == TokenKind.Whitespace && tokens[index].Text.All(character => character is ' ' or '\t');

    private static TextSpanNode? Operand(IReadOnlyList<Token> tokens, string text, int offset, int index, int direction)
    {
        while (index >= 0 && index < tokens.Count && HasHorizontalSpace(tokens, index)) index += direction;
        if (index < 0 || index >= tokens.Count || tokens[index].Kind is not (TokenKind.Word or TokenKind.UnknownWord or TokenKind.Number)) return null;
        var first = index;
        var last = index;
        for (var count = 0; count < 12; count++)
        {
            var next = index + direction;
            if (next < 0 || next >= tokens.Count) break;
            if (HasHorizontalSpace(tokens, next)) next += direction;
            if (next < 0 || next >= tokens.Count || tokens[next].Kind is not (TokenKind.Word or TokenKind.UnknownWord or TokenKind.Number)) break;
            index = next;
            first = Math.Min(first, index);
            last = Math.Max(last, index);
        }
        var location = new Location(tokens[first].Location.Start, tokens[last].Location.End - tokens[first].Location.Start);
        return new TextSpanNode(location, text.Substring(location.Start - offset, location.Length));
    }
}