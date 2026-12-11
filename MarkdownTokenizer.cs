using OfficeIMO.Markdown;

namespace HIVE;

public sealed record MarkdownTokenizationResult(
    IReadOnlyList<Token> Tokens, IReadOnlyList<ConversionDiagnostic> Diagnostics);

public sealed class MarkdownTokenizer(Tokenizer tokenizer)
{
    public MarkdownTokenizationResult Tokenize(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        ArgumentNullException.ThrowIfNull(tokenizer);
        using var document = MarkdownDocument.Parse(markdown, new MarkdownLoadOptions { Math = true }, out var report);
        var sourceOffsets = GetSourceOffsets(markdown);
        var opaque = new List<Location>();

        void AddSpan(MarkdownSourceSpan? span, bool required, bool frontMatter = false)
        {
            if (span is null || span.Value.StartOffset is null || span.Value.EndOffset is null)
            {
                if (required)
                    throw new InvalidDataException("A Markdown non-prose node has no usable source span.");
                return;
            }

            var value = span.Value;
            var startOffset = value.StartOffset.Value;
            var endOffset = value.EndOffset.Value;
            if (startOffset < 0 || endOffset < startOffset || endOffset + 1 >= sourceOffsets.Count)
                throw new InvalidDataException("A Markdown non-prose node has an invalid source span.");
            var start = frontMatter ? 0 : sourceOffsets[startOffset];
            var end = sourceOffsets[endOffset + 1];
            if (start < 0 || end <= start || end > markdown.Length)
                throw new InvalidDataException("A Markdown non-prose node has an invalid source span.");
            opaque.Add(new Location(start, end - start));
        }

        foreach (var block in document.TopLevelBlocks)
        {
            if (block is not MarkdownObject root)
                continue;
            foreach (var node in root.Descendants().Prepend(root))
            {
                if (node is FrontMatterBlock)
                    AddSpan(node.SourceSpan, required: true, frontMatter: true);
                else if (node is CodeBlock or CodeSpanInline or MathBlock or MathInline
                    or HtmlRawBlock or HtmlCommentBlock or HtmlRawInline)
                    AddSpan(node.SourceSpan, required: true);
                else if (node is LinkInline link)
                    AddSpan(link.UrlSourceSpan, required: false);
                else if (node is ImageInline image)
                    AddSpan(image.SrcSourceSpan, required: false);
                else if (node is ImageBlock imageBlock)
                    AddSpan(imageBlock.PathSourceSpan, required: false);
            }
        }

        AddCitations(markdown, opaque);
        var ordered = opaque.OrderBy(span => span.Start).ThenByDescending(span => span.Length);
        var merged = new List<Location>();
        foreach (var span in ordered)
        {
            if (merged.Count > 0 && span.Start <= merged[^1].End)
            {
                var previous = merged[^1];
                merged[^1] = new Location(previous.Start, Math.Max(previous.End, span.End) - previous.Start);
            }
            else
                merged.Add(span);
        }

        var tokens = new List<Token>();
        var position = 0;
        void AddProse(int end)
        {
            foreach (var token in tokenizer.Tokenize(markdown[position..end]))
                tokens.Add(token with { Location = new Location(position + token.Location.Start, token.Location.Length) });
            position = end;
        }

        foreach (var span in merged)
        {
            AddProse(span.Start);
            tokens.Add(new Token(markdown[span.Start..span.End], TokenKind.Opaque, span));
            position = span.End;
        }
        AddProse(markdown.Length);
        return new MarkdownTokenizationResult(tokens.AsReadOnly(), DocumentReader.ToDiagnostics("markdown-parse", report));
    }

    private static List<int> GetSourceOffsets(string text)
    {
        var offsets = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
            }
            offsets.Add(i + 1);
        }
        return offsets;
    }

    private static void AddCitations(string text, List<Location> spans)
    {
        var start = -1;
        var escaped = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (!escaped && c == '[')
                start = i;
            else if (!escaped && c == ']' && start >= 0)
            {
                var first = start + 1;
                if (first < i && text[first] == '-')
                    first++;
                if (first < i && text[first] == '@' && first + 1 < i)
                    spans.Add(new Location(start, i - start + 1));
                start = -1;
            }
            else if (c is '\r' or '\n')
                start = -1;
            escaped = !escaped && c == '\\';
        }
    }
}
