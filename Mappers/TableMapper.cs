using OfficeIMO.Markdown;

namespace HIVE;

public sealed record TableRowNode(Location? Location, bool IsHeader, IReadOnlyList<TableCellNode> Cells);

public sealed record TableCellNode(Location? Location, string Markdown, int Column, string? Alignment, int RowSpan, int ColumnSpan)
{
    public IReadOnlyList<MathExpressionNode> Math { get; init; } = [];
    public IReadOnlyList<SentenceNode> Sentences { get; init; } = [];
    public string? UnparsedReason { get; init; }
    public bool IsEmpty => string.IsNullOrWhiteSpace(Markdown) && Math.Count == 0 &&
        Sentences.Count == 0 && UnparsedReason is null;
}

public static class TableMapper
{
    public static (TableBlockNode? Table, TableUnmappedNode? Unmapped) TryMap(TableBlock table, Location location, string text,
        Func<MarkdownSourceSpan?, Location?> sourceLocation)
    {
        try
        {
            return (Map(table, location, text, sourceLocation), null);
        }
        catch (Exception exception) when (exception is FormatException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            return (null, new TableUnmappedNode(location, text, exception.Message, false));
        }
    }

    public static TableBlockNode AttachMath(TableBlockNode table, IReadOnlyList<InlineNode> inlines)
    {
        TableRowNode MapRow(TableRowNode row) => row with
        {
            Cells = row.Cells.Select(cell => cell with
            {
                Math = cell.Location is { } location
                    ? inlines.Where(inline => inline.Math is not null && inline.Location.Start >= location.Start &&
                        inline.Location.End <= location.End).Select(inline => inline.Math!).ToArray()
                    : []
            }).ToArray()
        };
        return table with
        {
            Header = table.Header is null ? null : MapRow(table.Header),
            Rows = table.Rows.Select(MapRow).ToArray()
        };
    }

    public static TableBlockNode Map(TableBlock table, Location location, string text,
        Func<MarkdownSourceSpan?, Location?> sourceLocation)
    {
        TableRowNode MapRow(TableRow row) => new(
            row is MarkdownObject rowObject ? sourceLocation(rowObject.SourceSpan) : null,
            row.IsHeader,
            row.Cells.Select(cell => new TableCellNode(
                cell is MarkdownObject cellObject ? sourceLocation(cellObject.SourceSpan) : null,
                cell.Markdown, cell.ColumnIndex, cell.Alignment.ToString(), cell.RowSpan, cell.ColumnSpan)).ToArray());

        return new TableBlockNode(location, text)
        {
            Alignments = table.Alignments.Select(alignment => alignment.ToString()).ToArray(),
            Header = table.HeaderRow is { } header ? MapRow(header) : null,
            Rows = table.BodyRows.Select(MapRow).ToArray(),
            SkippedRows = table.SkippedRowCount,
            SkippedColumns = table.SkippedColumnCount
        };
    }
}