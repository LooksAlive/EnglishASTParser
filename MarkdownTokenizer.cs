using OfficeIMO.Markdown;

namespace HIVE;

public sealed record MarkdownTokenizationResult(
    IReadOnlyList<Token> Tokens, IReadOnlyList<ConversionDiagnostic> Diagnostics)
{
    public IReadOnlyList<MarkdownBlockSpan> Blocks { get; init; } = [];
    public IReadOnlyList<MarkdownInlineSpan> Inlines { get; init; } = [];
    public IReadOnlyList<MathUnmappedNode> UnmappedMath { get; init; } = [];
    public IReadOnlyList<Location> Formatting { get; init; } = [];
}

public enum MarkdownBlockKind { Heading, Code, Math, Table, Image, Quote, List, ThematicBreak, FrontMatter, Html, Other, Paragraph }

public sealed record MarkdownBlockSpan(Location Location, MarkdownBlockKind Kind, int? Level = null,
    string? Title = null, string? Detail = null)
{
    public TableBlockNode? Table { get; init; }
    public TableUnmappedNode? UnmappedTable { get; init; }
    public IReadOnlyList<TableBlockNode> Tables { get; init; } = [];
    public IReadOnlyList<TableUnmappedNode> UnmappedTables { get; init; } = [];
    public MathExpressionNode? Math { get; init; }
    public FigureNode? Figure { get; init; }
    public IReadOnlyList<MarkdownListItemSpan> ListItems { get; init; } = [];
}
public sealed record MarkdownListItemSpan(Location? Location, Location? Marker, Location? TaskMarker, int Level, bool IsTask, bool Checked);
public enum MarkdownInlineKind { Link, Image, Citation, Code, Math }
public sealed record MarkdownInlineSpan(Location Location, MarkdownInlineKind Kind, string? Label = null, string? Destination = null)
{
    public MathExpressionNode? Math { get; init; }
}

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
        var mappingDiagnostics = new List<ConversionDiagnostic>();
        var unmappedMath = new List<MathUnmappedNode>();
        var formatting = new List<Location>();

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

        MathExpressionNode? TryMapMath(string source, Location location, string? structureSource = null)
        {
            try
            {
                return MathMapper.Map(source, location, structureSource);
            }
            catch (Exception exception) when (exception is FormatException or InvalidDataException or ArgumentException or NotSupportedException or OverflowException)
            {
                mappingDiagnostics.Add(new ConversionDiagnostic("markdown-ast", "math-mapping-failed", "Warning",
                    exception.Message, location.ToString(), "Structure"));
                return null;
            }
        }

        MathExpressionNode? MapMath(MarkdownSourceSpan? contentSpan, Location outer, bool display)
        {
            var content = GetLocation(contentSpan);
            if (content is null)
            {
                var raw = markdown[outer.Start..outer.End];
                var delimiter = display ? "$$" : "$";
                var opening = raw.IndexOf(delimiter, StringComparison.Ordinal);
                var closing = raw.LastIndexOf(delimiter, StringComparison.Ordinal);
                if (opening < 0 || closing < opening + delimiter.Length)
                    return null;
                content = new Location(outer.Start + opening + delimiter.Length, closing - opening - delimiter.Length);
            }
            var expression = TryMapMath(markdown[content.Value.Start..content.Value.End], content.Value);
            return expression is null ? null : expression with
            {
                Notation = display ? MathNotation.DisplayDollar : MathNotation.InlineDollar
            };
        }

        MathExpressionNode? MapFencedMath(MarkdownSourceSpan? contentSpan, Location outer)
        {
            var raw = markdown[outer.Start..outer.End];
            var firstBreak = raw.IndexOf('\n');
            if (firstBreak < 0)
                return null;
            var opening = raw[..firstBreak].TrimStart();
            var fence = opening.Length > 0 ? opening[0] : '\0';
            var fenceLength = opening.TakeWhile(character => character == fence).Count();
            var lineEnd = raw.Length;
            while (lineEnd > firstBreak + 1 && raw[lineEnd - 1] is '\r' or '\n') lineEnd--;
            var lastBreak = raw.LastIndexOf('\n', Math.Max(0, lineEnd - 1));
            var closingStart = lastBreak + 1;
            var closing = raw[closingStart..lineEnd].Trim();
            var terminated = fence is '`' or '~' && fenceLength >= 3 && closingStart > firstBreak &&
                closing.Length >= fenceLength && closing.All(character => character == fence);
            var content = GetLocation(contentSpan);
            if (content is null)
            {
                var contentEnd = terminated ? closingStart : raw.Length;
                content = new Location(outer.Start + firstBreak + 1, contentEnd - firstBreak - 1);
            }
            var mapped = TryMapMath(markdown[content.Value.Start..content.Value.End], content.Value);
            if (mapped is null) return null;
            var expression = mapped with
            {
                Notation = MathNotation.Fenced,
                IsTerminated = terminated
            };
            return terminated ? expression : expression with
            {
                Diagnostics = expression.Diagnostics.Append(new MathDiagnostic("math-unterminated-delimiter", "Warning",
                    "Math fence is not closed.", outer)).ToArray()
            };
        }

        foreach (var block in document.TopLevelBlocks)
        {
            if (block is not MarkdownObject root)
                continue;
            var htmlInlines = new List<Location>();
            if (GetLocation(root.SourceSpan, block is FrontMatterBlock) is { } location)
            {
                var nestedTables = root.Descendants().OfType<TableBlock>()
                    .Select(table => (Table: table, Location: GetLocation(table.SourceSpan))).ToArray();
                if (nestedTables.Any(table => table.Location is null))
                    mappingDiagnostics.Add(new ConversionDiagnostic("markdown-ast", "missing-table-span", "Warning",
                        "A nested table has no source span and remains in its enclosing block.", location.ToString(), "Structure"));
                var mappedTable = block is TableBlock table
                    ? TableMapper.TryMap(table, location, markdown[location.Start..location.End], span => GetLocation(span))
                    : (null, null);
                var mappedNested = nestedTables.Where(table => table.Location.HasValue)
                    .Select(table => TableMapper.TryMap(table.Table, table.Location!.Value,
                        markdown[table.Location.Value.Start..table.Location.Value.End], span => GetLocation(span))).ToArray();
                var (kind, level, title, detail) = block switch
                {
                    ParagraphBlock => (MarkdownBlockKind.Paragraph, null, null, null),
                    HeadingBlock heading => (MarkdownBlockKind.Heading, (int?)heading.Level, heading.Text, (string?)null),
                    CodeBlock code => (MarkdownBlockKind.Code, null, null, code.InfoString),
                    MathBlock => (MarkdownBlockKind.Math, null, null, null),
                    SemanticFencedBlock math when math.SemanticKind.Equals("math", StringComparison.OrdinalIgnoreCase) =>
                        (MarkdownBlockKind.Math, null, null, null),
                    TableBlock => (MarkdownBlockKind.Table, null, null, null),
                    ImageBlock image => (MarkdownBlockKind.Image, null, image.PlainAlt, image.Path),
                    QuoteBlock => (MarkdownBlockKind.Quote, null, null, null),
                    OrderedListBlock or UnorderedListBlock => (MarkdownBlockKind.List, null, null, null),
                    HorizontalRuleBlock => (MarkdownBlockKind.ThematicBreak, null, null, null),
                    FrontMatterBlock => (MarkdownBlockKind.FrontMatter, null, null, null),
                    HtmlRawBlock or HtmlCommentBlock => (MarkdownBlockKind.Html, null, null, null),
                    _ => (MarkdownBlockKind.Other, null, null, block.GetType().Name)
                };
                blocks.Add(new MarkdownBlockSpan(location, kind, level, title, detail)
                {
                    Table = mappedTable.Item1,
                    UnmappedTable = mappedTable.Item2,
                    Tables = mappedNested.Where(table => table.Table is not null).Select(table => table.Table!).ToArray(),
                    UnmappedTables = nestedTables.Where(table => table.Location is null)
                        .Select(_ => new TableUnmappedNode(location, markdown[location.Start..location.End],
                            "Nested table source span is unavailable.", true))
                        .Concat(mappedNested.Where(table => table.Unmapped is not null).Select(table => table.Unmapped!)).ToArray(),
                            Figure = block is HtmlRawBlock ? HtmlMapper.MapFigure(markdown[location.Start..location.End], location) : null,
                            ListItems = kind == MarkdownBlockKind.List ? root.Descendants().OfType<ListItem>()
                                .Select(item => new MarkdownListItemSpan(GetLocation(item.SourceSpan), GetLocation(item.MarkerSourceSpan), GetLocation(item.TaskMarkerSourceSpan),
                                    Math.Max(item.Level, item.Ancestors().TakeWhile(parent => parent != root).OfType<ListItem>().Count()),
                                    item.IsTask, item.Checked)).ToArray() : [],
                    Math = block switch
                    {
                        MathBlock math => MapMath(math.ContentSourceSpan, location, true),
                        SemanticFencedBlock math when kind == MarkdownBlockKind.Math => MapFencedMath(math.ContentSourceSpan, location),
                        _ => null
                    }
                });
            }
            foreach (var node in root.Descendants().Prepend(root))
            {
                if (GetLocation(node.SourceSpan) is { } inlineLocation)
                {
                    if (node is BoldInline or BoldSequenceInline or BoldItalicInline or BoldItalicSequenceInline or
                        ItalicInline or ItalicSequenceInline or StrikethroughInline or StrikethroughSequenceInline)
                    {
                        var raw = markdown[inlineLocation.Start..inlineLocation.End];
                        var marker = raw.StartsWith("***", StringComparison.Ordinal) || raw.StartsWith("___", StringComparison.Ordinal) ? 3 :
                            raw.StartsWith("**", StringComparison.Ordinal) || raw.StartsWith("__", StringComparison.Ordinal) || raw.StartsWith("~~", StringComparison.Ordinal) ? 2 : 1;
                        if (raw.Length >= marker * 2 && raw[0] is '*' or '_' or '~' &&
                            raw.AsSpan(0, marker).SequenceEqual(raw.AsSpan(raw.Length - marker, marker)))
                        {
                            formatting.Add(new Location(inlineLocation.Start, marker));
                            formatting.Add(new Location(inlineLocation.End - marker, marker));
                        }
                    }
                    if (node is HtmlRawInline) htmlInlines.Add(inlineLocation);
                    var inline = node switch
                    {
                        LinkInline link => new MarkdownInlineSpan(inlineLocation, MarkdownInlineKind.Link, link.Text, link.Url),
                        ImageInline image => new MarkdownInlineSpan(inlineLocation, MarkdownInlineKind.Image, image.PlainAlt, image.Src),
                        CodeSpanInline => new MarkdownInlineSpan(inlineLocation, MarkdownInlineKind.Code),
                        MathInline math => new MarkdownInlineSpan(inlineLocation, MarkdownInlineKind.Math)
                        {
                            Math = MapMath(math.ContentSourceSpan, inlineLocation, math.IsDisplay)
                        },
                        _ => null
                    };
                    if (inline is not null) inlines.Add(inline);
                }
                if (node is FrontMatterBlock)
                    AddSpan(node.SourceSpan, required: true, frontMatter: true);
                else if (node is CodeBlock or CodeSpanInline or MathBlock or MathInline or SemanticFencedBlock
                    or HtmlRawBlock or HtmlCommentBlock or HtmlRawInline)
                {
                    if (GetLocation(node.SourceSpan) is null)
                    {
                        var enclosing = GetLocation(root.SourceSpan) ?? new Location(0, markdown.Length);
                        opaque.Add(enclosing);
                        mappingDiagnostics.Add(new ConversionDiagnostic("markdown-ast", "missing-nested-span", "Warning",
                            "Nested code or math has no source span and remains in its enclosing block.", enclosing.ToString(), "Structure"));
                        if (node is MathInline or MathBlock)
                            unmappedMath.Add(new MathUnmappedNode(enclosing, markdown[enclosing.Start..enclosing.End],
                                "Math source span is unavailable.", true));
                    }
                    else
                        AddSpan(node.SourceSpan, required: true);
                }
                else if (node is LinkInline link)
                    AddSpan(link.UrlSourceSpan, required: false);
                else if (node is ImageInline image)
                    AddSpan(image.SrcSourceSpan, required: false);
                else if (node is ImageBlock imageBlock)
                    AddSpan(imageBlock.PathSourceSpan, required: false);
            }
            inlines.AddRange(HtmlMapper.MapInlines(markdown, htmlInlines));
        }

        AddCitations(markdown, opaque, inlines);
        var occupied = opaque.OrderBy(span => span.Start).ToArray();
        var scanStart = 0;
        void FindLatexMath(int start, int end)
        {
            if (end <= start) return;
            foreach (var math in MathMapper.FindDelimited(markdown[start..end], start))
            {
                var structureSource = math.Notation == MathNotation.Environment
                    ? markdown[math.Location.Start..math.Location.End] : null;
                var mapped = TryMapMath(markdown[math.Content.Start..math.Content.End], math.Content, structureSource);
                var expression = mapped is null ? null : mapped with { Notation = math.Notation, Environment = math.Environment };
                if (!math.IsTerminated && expression is not null)
                    expression = expression with
                    {
                        IsTerminated = false,
                        Diagnostics = expression.Diagnostics.Append(new MathDiagnostic("math-unterminated-delimiter", "Warning",
                            "Math delimiter or environment is not closed.", math.Location)).ToArray()
                    };
                var overlapsBlock = blocks.Any(block => block.Kind != MarkdownBlockKind.Paragraph &&
                    block.Location.Start < math.Location.End && math.Location.Start < block.Location.End);
                if (math.Notation is MathNotation.DisplayBrackets or MathNotation.Environment && !overlapsBlock)
                {
                    foreach (var paragraph in blocks.Where(block => block.Kind == MarkdownBlockKind.Paragraph &&
                        block.Location.Start < math.Location.End && math.Location.Start < block.Location.End).ToArray())
                    {
                        blocks.Remove(paragraph);
                        if (paragraph.Location.Start < math.Location.Start)
                            blocks.Add(new MarkdownBlockSpan(new Location(paragraph.Location.Start, math.Location.Start - paragraph.Location.Start), MarkdownBlockKind.Paragraph));
                        if (math.Location.End < paragraph.Location.End)
                            blocks.Add(new MarkdownBlockSpan(new Location(math.Location.End, paragraph.Location.End - math.Location.End), MarkdownBlockKind.Paragraph));
                    }
                    blocks.Add(new MarkdownBlockSpan(math.Location, MarkdownBlockKind.Math) { Math = expression });
                }
                else
                    inlines.Add(new MarkdownInlineSpan(math.Location, MarkdownInlineKind.Math) { Math = expression });
                opaque.Add(math.Location);
            }
        }
        foreach (var span in occupied)
        {
            if (span.Start > scanStart) FindLatexMath(scanStart, span.Start);
            scanStart = Math.Max(scanStart, span.End);
        }
        FindLatexMath(scanStart, markdown.Length);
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
        return new MarkdownTokenizationResult(tokens.AsReadOnly(),
            DocumentReader.ToDiagnostics("markdown-parse", report).Concat(mappingDiagnostics).ToArray())
        {
            Blocks = blocks.ToArray(),
            Inlines = inlines.OrderBy(inline => inline.Location.Start).Distinct().ToArray(),
            UnmappedMath = unmappedMath.DistinctBy(node => node.Location).ToArray(),
            Formatting = formatting.Distinct().OrderBy(span => span.Start).ToArray()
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
