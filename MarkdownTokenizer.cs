using OfficeIMO.Markdown;

namespace HIVE;

public sealed record MarkdownTokenizationResult(
    IReadOnlyList<Token> Tokens, IReadOnlyList<ConversionDiagnostic> Diagnostics)
{
    public IReadOnlyList<MarkdownBlockSpan> Blocks { get; init; } = [];
    public IReadOnlyList<MarkdownInlineSpan> Inlines { get; init; } = [];
}

public enum MarkdownBlockKind { Heading, Code, Math, Table, Image, Quote, List, ThematicBreak, FrontMatter, Html, Other }

public sealed record MarkdownBlockSpan(Location Location, MarkdownBlockKind Kind, int? Level = null,
    string? Title = null, string? Detail = null);
public enum MarkdownInlineKind { Link, Image, Citation, Code, Math }
public sealed record MarkdownInlineSpan(Location Location, MarkdownInlineKind Kind, string? Label = null, string? Destination = null);

public sealed class MarkdownTokenizer(Tokenizer tokenizer)
{
    public MarkdownTokenizationResult Tokenize(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        ArgumentNullException.ThrowIfNull(tokenizer);
        using var document = MarkdownDocument.Parse(markdown, new MarkdownLoadOptions { Math = true }, out var report);
        var sourceOffsets = GetSourceOffsets(markdown);
        var opaque = new List<Location>();
        var blocks = new List<MarkdownBlockSpan>();
        var inlines = new List<MarkdownInlineSpan>();

        Location? GetLocation(MarkdownSourceSpan? span, bool frontMatter = false)
        {
            if (span is null || span.Value.StartOffset is null || span.Value.EndOffset is null)
                return null;
            var startOffset = span.Value.StartOffset.Value;
            var endOffset = span.Value.EndOffset.Value;
            if (startOffset < 0 || endOffset < startOffset || endOffset + 1 >= sourceOffsets.Count)
                throw new InvalidDataException("A Markdown node has an invalid source span.");
            var start = frontMatter ? 0 : sourceOffsets[startOffset];
            var end = sourceOffsets[endOffset + 1];
            if (start < 0 || end <= start || end > markdown.Length)
                throw new InvalidDataException("A Markdown node has an invalid source span.");
            return new Location(start, end - start);
        }

        void AddSpan(MarkdownSourceSpan? span, bool required, bool frontMatter = false)
        {
            if (GetLocation(span, frontMatter) is not { } location)
            {
                if (required)
                    throw new InvalidDataException("A Markdown non-prose node has no usable source span.");
                return;
            }

            opaque.Add(location);
        }

        foreach (var block in document.TopLevelBlocks)
        {
            if (block is not MarkdownObject root)
                continue;
            if (block is not ParagraphBlock && GetLocation(root.SourceSpan, block is FrontMatterBlock) is { } location)
            {
                var (kind, level, title, detail) = block switch
                {
                    HeadingBlock heading => (MarkdownBlockKind.Heading, (int?)heading.Level, heading.Text, (string?)null),
                    CodeBlock code => (MarkdownBlockKind.Code, null, null, code.InfoString),
                    MathBlock => (MarkdownBlockKind.Math, null, null, null),
                    TableBlock => (MarkdownBlockKind.Table, null, null, null),
                    ImageBlock image => (MarkdownBlockKind.Image, null, image.PlainAlt, image.Path),
                    QuoteBlock => (MarkdownBlockKind.Quote, null, null, null),
                    OrderedListBlock or UnorderedListBlock => (MarkdownBlockKind.List, null, null, null),
                    HorizontalRuleBlock => (MarkdownBlockKind.ThematicBreak, null, null, null),
                    FrontMatterBlock => (MarkdownBlockKind.FrontMatter, null, null, null),
                    HtmlRawBlock or HtmlCommentBlock => (MarkdownBlockKind.Html, null, null, null),
                    _ => (MarkdownBlockKind.Other, null, null, block.GetType().Name)
                };
                blocks.Add(new MarkdownBlockSpan(location, kind, level, title, detail));
            }
            foreach (var node in root.Descendants().Prepend(root))
            {
                if (GetLocation(node.SourceSpan) is { } inlineLocation)
                {
                    var inline = node switch
                    {
                        LinkInline link => new MarkdownInlineSpan(inlineLocation, MarkdownInlineKind.Link, link.Text, link.Url),
                        ImageInline image => new MarkdownInlineSpan(inlineLocation, MarkdownInlineKind.Image, image.PlainAlt, image.Src),
                        CodeSpanInline => new MarkdownInlineSpan(inlineLocation, MarkdownInlineKind.Code),
                        MathInline => new MarkdownInlineSpan(inlineLocation, MarkdownInlineKind.Math),
                        _ => null
                    };
                    if (inline is not null) inlines.Add(inline);
                }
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

        AddCitations(markdown, opaque, inlines);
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
        for (var index = 0; index < tokens.Count; index++)
        {
            var end = TokenCursor.NumericCitationEnd(tokens, index);
            if (end < 0) continue;
            var location = new Location(tokens[index].Location.Start, tokens[end].Location.End - tokens[index].Location.Start);
            inlines.Add(new MarkdownInlineSpan(location, MarkdownInlineKind.Citation));
            index = end;
        }
        return new MarkdownTokenizationResult(tokens.AsReadOnly(), DocumentReader.ToDiagnostics("markdown-parse", report))
        {
            Blocks = blocks.ToArray(),
            Inlines = inlines.OrderBy(inline => inline.Location.Start).Distinct().ToArray()
        };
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

    private static void AddCitations(string text, List<Location> spans, List<MarkdownInlineSpan> inlines)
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
                {
                    var location = new Location(start, i - start + 1);
                    if (!spans.Any(span => span.Start < location.End && location.Start < span.End))
                    {
                        spans.Add(location);
                        inlines.Add(new MarkdownInlineSpan(location, MarkdownInlineKind.Citation));
                    }
                }
                start = -1;
            }
            else if (c is '\r' or '\n')
                start = -1;
            escaped = !escaped && c == '\\';
        }
    }
}
