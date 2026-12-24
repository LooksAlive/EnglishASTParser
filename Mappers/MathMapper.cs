using OfficeIMO.Latex;
using OfficeIMO.Drawing;

namespace HIVE;

public sealed record MathSyntaxNode(Location Location, string Kind, string Text, string? Value,
    IReadOnlyList<MathSyntaxNode> Children) : AstNode(Location);

public sealed record MathDiagnostic(string Code, string Severity, string Message, Location Location);

public enum MathNotation { InlineDollar, DisplayDollar, InlineParentheses, DisplayBrackets, Environment, Fenced }

public sealed record MathStructureNode(string Kind, string? Text, string? Character, string? SecondaryCharacter,
    string? SeparatorCharacter, int RowCount, int ColumnCount, IReadOnlyList<MathStructureNode> Children,
    MathStructureNode? LowerLimit, MathStructureNode? UpperLimit);

public sealed record MathExpressionNode(Location Location, string Source, MathSyntaxNode Syntax,
    IReadOnlyList<MathDiagnostic> Diagnostics, bool IsLossless) : AstNode(Location)
{
    public MathStructureNode? Structure { get; init; }
    public MathDiagnostic? StructureDiagnostic { get; init; }
    public bool IsTerminated { get; init; } = true;
    public MathNotation Notation { get; init; }
    public string? Environment { get; init; }
    public MathUnmappedNode? Unmapped => Structure is null || !IsTerminated || !IsLossless ||
        Diagnostics.Any(diagnostic => diagnostic.Severity.Equals("Error", StringComparison.OrdinalIgnoreCase))
        ? new MathUnmappedNode(Location, Source, StructureDiagnostic?.Message ?? "Math could not be fully mapped.") : null;
}

public static class MathMapper
{
    internal sealed record DelimitedMath(Location Location, Location Content, MathNotation Notation, string? Environment, bool IsTerminated);

    internal static IReadOnlyList<DelimitedMath> FindDelimited(string source, int start)
    {
        if (!source.Contains(@"\(", StringComparison.Ordinal) && !source.Contains(@"\[", StringComparison.Ordinal) &&
            !source.Contains(@"\begin{", StringComparison.Ordinal))
            return [];
        var result = LatexDocument.ParseResult(source);
        return result.Document.Math
            .Where(math => math.Kind is LatexMathKind.InlineParentheses or LatexMathKind.DisplayBrackets or LatexMathKind.Environment)
            .Select(math => new DelimitedMath(
                new Location(start + math.Syntax.Span.Start.Offset, math.Syntax.Span.Length),
                new Location(start + math.ContentSpan.Start.Offset, math.ContentSpan.Length),
                math.Kind switch
                {
                    LatexMathKind.InlineParentheses => MathNotation.InlineParentheses,
                    LatexMathKind.DisplayBrackets => MathNotation.DisplayBrackets,
                    _ => MathNotation.Environment
                }, math.Kind == LatexMathKind.Environment ? math.Delimiter : null, math.IsTerminated)).ToArray();
    }

    public static MathExpressionNode Map(string source, Location location, string? structureSource = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (location.Start < 0 || location.Length != source.Length)
            throw new ArgumentException("Math source and location must have matching UTF-16 lengths.", nameof(location));
        var result = LatexDocument.ParseResult(source);
        var structureSyntax = structureSource is null ? result : LatexDocument.ParseResult(structureSource);
        MathSyntaxNode MapNode(LatexSyntaxNode node) => new(
            new Location(location.Start + node.Span.Start.Offset, node.Span.Length),
            node.Kind.ToString(), node.OriginalText, node.Value, node.Children.Select(MapNode).ToArray());

        MathStructureNode MapStructure(OfficeMathExpression node) => new(
            node.Kind.ToString(), node.Text, node.Character?.ToString(), node.SecondaryCharacter?.ToString(),
            node.SeparatorCharacter?.ToString(), node.RowCount, node.ColumnCount,
            node.Children.Select(MapStructure).ToArray(),
            node.NaryLowerLimit is null ? null : MapStructure(node.NaryLowerLimit),
            node.NaryUpperLimit is null ? null : MapStructure(node.NaryUpperLimit));

        MathStructureNode? structure = null;
        MathDiagnostic? structureDiagnostic = null;
        try
        {
            var unknown = structureSyntax.Document.SyntaxTree.Root.DescendantsAndSelf()
                .Where(node => node.Kind == LatexSyntaxKind.CommandToken && !string.IsNullOrEmpty(node.Value))
                .Where(node => node.Parent?.Parent?.Kind != LatexSyntaxKind.Environment ||
                    node.Value is not ("begin" or "end" or "\\"))
                .Select(node => node.Value!).Distinct().Where(IsUnknownCommand).ToArray();
            if (unknown.Length > 0)
                structureDiagnostic = new MathDiagnostic("math-unknown-command", "Warning",
                    "Unsupported LaTeX commands: " + string.Join(", ", unknown.Select(command => "\\" + command)), location);
            else
            {
                structure = MapStructure(OfficeMathMarkup.FromLatex(structureSource ?? source));
                var significant = structureSyntax.Document.SyntaxTree.Root.Children
                    .Where(node => node.Kind is not (LatexSyntaxKind.Trivia or LatexSyntaxKind.Comment)).ToArray();
                if (structure.Kind == "EquationArray" && significant is [{ Kind: LatexSyntaxKind.Environment, Value: "matrix" }])
                    structure = structure with { Kind = "Matrix" };
            }
        }
        catch (Exception exception) when (exception is OfficeMathParseException or FormatException)
        {
            var code = exception is OfficeMathParseException mathException ? mathException.Code : "math-structure-parse";
            structureDiagnostic = new MathDiagnostic(code, "Warning", exception.Message, location);
        }

        return new MathExpressionNode(location, source, MapNode(result.Document.SyntaxTree.Root),
            result.Diagnostics.Select(diagnostic => new MathDiagnostic(diagnostic.Code, diagnostic.Severity.ToString(),
                diagnostic.Message, new Location(location.Start + diagnostic.Span.Start.Offset, diagnostic.Span.Length))).ToArray(),
            result.IsLossless) { Structure = structure, StructureDiagnostic = structureDiagnostic };
    }

    private static bool IsUnknownCommand(string command)
    {
        try
        {
            var probe = OfficeMathMarkup.FromLatex("\\" + command);
            while (probe.Kind == OfficeMathKind.Row && probe.Children.Count == 1)
                probe = probe.Children[0];
            return probe.Kind == OfficeMathKind.Identifier && probe.Text == command;
        }
        catch (Exception exception) when (exception is OfficeMathParseException or FormatException)
        {
            return false;
        }
    }
}