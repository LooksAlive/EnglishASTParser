using System.Text;
using OfficeIMO;
using OfficeIMO.Html;
using OfficeIMO.Latex;
using OfficeIMO.Latex.Markdown;
using OfficeIMO.Markdown.Html;

namespace HIVE;

public sealed record ConversionDiagnostic(
    string Stage, string Code, string Severity, string Message, string? SourceLocation, string? LossKind);

public sealed record SourceDocument(string Text, string? Reference)
{
    public IReadOnlyList<ConversionDiagnostic> ConversionDiagnostics { get; init; } = [];
}

public static class DocumentReader
{
    public static SourceDocument Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".txt" or ".md" or ".markdown" or ".rmd" or ".html" or ".htm" or ".tex"))
            throw new NotSupportedException($"Unsupported document format '{extension}'.");

        var content = File.ReadAllText(path, new UTF8Encoding(false, true));
        if (extension is ".txt" or ".md" or ".markdown" or ".rmd")
            return new SourceDocument(content, path);

        if (extension == ".tex")
        {
            var parsed = LatexDocument.ParseResult(content);
            var diagnostics = parsed.Diagnostics.Select(diagnostic => new ConversionDiagnostic(
                "latex-parse", diagnostic.Code, diagnostic.Severity.ToString(), diagnostic.Message,
                diagnostic.Span.ToString(), null)).ToList();
            var latex = parsed.HasErrors
                ? LatexDocument.Parse(content, LatexParseOptions.CreateProfile(LatexDocumentProfile.PreserveOnly))
                : parsed.Document;
            using var markdown = latex.ToMarkdown(
                new LatexMarkdownExportOptions { PreserveUnsupportedAsSource = true },
                out OfficeConversionReport report);
            diagnostics.AddRange(ToDiagnostics("latex-to-markdown", report));
            return new SourceDocument(markdown.ToMarkdown(), path) { ConversionDiagnostics = diagnostics };
        }

        var html = HtmlConversionDocument.Parse(content);
        using var converted = html.ToMarkdown(new HtmlMarkdownExportOptions
        {
            PreserveUnsupportedBlocks = true,
            PreserveUnsupportedInlineHtml = true
        }, out OfficeConversionReport htmlReport);
        return new SourceDocument(converted.ToMarkdown(), path)
        {
            ConversionDiagnostics = ToDiagnostics("html-to-markdown", htmlReport)
        };
    }

    internal static ConversionDiagnostic[] ToDiagnostics(string stage, OfficeConversionReport report) =>
        report.Diagnostics.Select(diagnostic => new ConversionDiagnostic(
            stage, diagnostic.Code, diagnostic.Severity.ToString(), diagnostic.Message,
            diagnostic.Location, diagnostic.LossKind.ToString())).ToArray();
}
