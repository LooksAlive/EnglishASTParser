namespace HIVE;

internal static class DocumentCoverage
{
    public static IReadOnlyList<AstNode> Unmapped(DocumentNode document)
    {
        var result = new List<AstNode>(document.UnmappedMath);
        void AddMath(MathExpressionNode? math)
        {
            if (math?.Unmapped is { } unmapped) result.Add(unmapped);
        }
        void AddInline(InlineNode inline)
        {
            if (inline.UnmappedMath is { } unmapped) result.Add(unmapped);
            AddMath(inline.Math);
        }
        void AddTable(TableBlockNode table)
        {
            if (table.Unmapped is { } unmapped) result.Add(unmapped);
            var rows = table.Header is { } header ? table.Rows.Prepend(header) : table.Rows;
            foreach (var math in rows.SelectMany(row => row.Cells).SelectMany(cell => cell.Math)) AddMath(math);
        }
        void Visit(AstNode node)
        {
            switch (node)
            {
                case SectionNode section:
                    Visit(section.Heading);
                    foreach (var child in section.Contents) Visit(child);
                    break;
                case HeadingNode heading:
                    foreach (var inline in heading.Inlines) AddInline(inline);
                    break;
                case ParagraphNode paragraph:
                    foreach (var sentence in paragraph.Sentences)
                        foreach (var inline in sentence.Inlines) AddInline(inline);
                    break;
                case MathBlockNode math:
                    if (math.Unmapped is { } unmapped) result.Add(unmapped);
                    AddMath(math.Expression);
                    break;
                case TableBlockNode table:
                    AddTable(table);
                    break;
                case TableUnmappedNode table:
                    result.Add(table);
                    break;
                case OtherBlockNode block:
                    result.AddRange(block.UnmappedTables);
                    foreach (var inline in block.Inlines) AddInline(inline);
                    foreach (var table in block.Tables) AddTable(table);
                    break;
            }
        }
        foreach (var node in document.Contents) Visit(node);
        return result.DistinctBy(node => (node.GetType(), node.Location)).ToArray();
    }
}