using OfficeIMO.Html;

namespace HIVE;

internal static class HtmlMapper
{
    public static FigureNode? MapFigure(string text, Location location)
    {
        if (!text.TrimStart().StartsWith("<figure", StringComparison.OrdinalIgnoreCase))
            return null;
        var document = HtmlConversionDocument.Parse(text).Document;
        var figure = document.QuerySelector("figure");
        if (figure is null) return null;
        var images = figure.QuerySelectorAll("img").Select(image => new FigureImage(
            image.GetAttribute("src"), image.GetAttribute("alt"), image.GetAttribute("title"))).ToArray();
        return new FigureNode(location, text, figure.QuerySelector("figcaption")?.TextContent, images);
    }

    public static IReadOnlyList<MarkdownInlineSpan> MapInlines(string text, IEnumerable<Location> tags)
    {
        var result = new List<MarkdownInlineSpan>();
        var anchors = new Stack<(Location Location, string Destination)>();
        foreach (var location in tags.OrderBy(span => span.Start))
        {
            var raw = text[location.Start..location.End];
            var trimmed = raw.TrimStart();
            if (trimmed.StartsWith("</a", StringComparison.OrdinalIgnoreCase) && trimmed.Length > 3 &&
                (trimmed[3] == '>' || char.IsWhiteSpace(trimmed[3])) && anchors.TryPop(out var open))
            {
                var span = new Location(open.Location.Start, location.End - open.Location.Start);
                var parsed = HtmlConversionDocument.Parse(text[span.Start..span.End]);
                var anchor = parsed.Document.QuerySelector("a");
                result.Add(new MarkdownInlineSpan(span, MarkdownInlineKind.Link, anchor?.TextContent, open.Destination));
                continue;
            }
            if (trimmed.StartsWith("</", StringComparison.Ordinal) || !trimmed.StartsWith('<'))
                continue;
            var document = HtmlConversionDocument.Parse(raw).Document;
            var image = document.QuerySelector("img[src]");
            if (image is not null)
                result.Add(new MarkdownInlineSpan(location, MarkdownInlineKind.Image, image.GetAttribute("alt"), image.GetAttribute("src")));
            var link = document.QuerySelector("a[href]");
            if (link?.GetAttribute("href") is { } destination)
            {
                if (trimmed.Contains("</a", StringComparison.OrdinalIgnoreCase))
                    result.Add(new MarkdownInlineSpan(location, MarkdownInlineKind.Link, link.TextContent, destination));
                else
                    anchors.Push((location, destination));
            }
        }
        foreach (var anchor in anchors)
            result.Add(new MarkdownInlineSpan(anchor.Location, MarkdownInlineKind.Link, null, anchor.Destination));
        return result;
    }
}