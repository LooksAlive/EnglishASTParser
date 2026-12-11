using System.Text.Json;
using HIVE;
using Xunit;

public sealed class PipelineTests
{
    private static readonly Lazy<Tokenizer> Tokenizer = new(() =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, "english-wordnet-2025", "oewn2025");
        return new Tokenizer(new WordMatcher(WordNetReader.Read(path)));
    });

    [Fact]
    public void ParserPreservesEveryTokenAndBuildsParagraphsAndSentences()
    {
        const string text = "  The cat!  Dogs?\r\n \r\nflibblexyz.\t";
        var tokens = Tokenizer.Value.Tokenize(text);
        var result = new Parser().Parse(tokens);

        Assert.Contains(tokens, token => token.Kind == TokenKind.Whitespace && token.Text == "\r\n \r\n");
        Assert.Equal(text, string.Concat(result.Document.Paragraphs
            .SelectMany(paragraph => paragraph.Sentences)
            .SelectMany(sentence => sentence.Tokens)
            .Select(token => token.Text)));
        Assert.Equal(new Location(0, text.Length), result.Document.Location);
        Assert.Equal(2, result.Document.Paragraphs.Count);
        Assert.Equal(2, result.Document.Paragraphs[0].Sentences.Count);
        Assert.Single(result.Document.Paragraphs[1].Sentences);
        var unknown = Assert.Single(result.Diagnostics);
        Assert.Equal("unknown-word", unknown.Code);
        Assert.Equal("flibblexyz", text.Substring(unknown.Location.Start, unknown.Location.Length));
    }

    [Fact]
    public void ParserHandlesEmptyAndWhitespaceOnlyText()
    {
        Assert.Empty(new Parser().Parse([]).Document.Paragraphs);
        var result = new Parser().Parse(Tokenizer.Value.Tokenize(" \t"));
        Assert.Equal(" \t", Assert.Single(Assert.Single(Assert.Single(result.Document.Paragraphs).Sentences).Tokens).Text);
    }

    [Fact]
    public void ParserRejectsTokenGaps()
    {
        var tokens = new[] { new Token("x", TokenKind.Symbol, new Location(1, 1)) };
        Assert.Throws<ArgumentException>(() => new Parser().Parse(tokens));
    }

    [Theory]
    [InlineData(".txt", "Text  \r\nnext")]
    [InlineData(".md", "# Heading\n\nHello **world** &amp; friends.")]
    public void ReadsMarkdownAndPlainTextWithoutChangingSource(string extension, string source)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}{extension}");
        try
        {
            File.WriteAllText(path, source);
            var document = DocumentReader.Read(path);
            Assert.Equal(source, document.Text);
            Assert.Equal(path, document.Reference);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ConvertsHtmlToMarkdownWithFormattingAndLinks()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.html");
        try
        {
            File.WriteAllText(path, "<h1>Heading</h1><p>Hello <b>world</b> <a href=\"https://example.test\">link</a>.</p>");
            var document = DocumentReader.Read(path);
            Assert.Contains("# Heading", document.Text);
            Assert.Contains("**world**", document.Text);
            Assert.Contains("[link](https://example.test)", document.Text);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ConvertsLatexAndReportsPreservedUnsupportedCommands()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.tex");
        try
        {
            File.WriteAllText(path, "\\begin{document}Hello \\textbf{world}! $x+y$ \\unknown{test}\\end{document}");
            var document = DocumentReader.Read(path);
            Assert.Contains("**world**", document.Text);
            Assert.Contains("$x+y$", document.Text);
            Assert.Contains("\\unknown{test}", document.Text);
            Assert.Contains(document.ConversionDiagnostics, diagnostic => diagnostic.Code == "LATEXMD109");
            var tokens = new MarkdownTokenizer(Tokenizer.Value).Tokenize(document.Text).Tokens;
            Assert.Contains(tokens, token => token.Kind == TokenKind.Opaque && token.Text.Contains("\\unknown{test}"));
            Assert.Contains(tokens, token => token.Kind == TokenKind.Opaque && token.Text == "$x+y$");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MarkdownTokenizationPreservesOpaqueContentAndOffsets()
    {
        const string text = "# Heading\r\n\r\nThe `flibblexyz` and $zog+1$ [link](https://example.test/x) [@book].\r\n\r\n```bibtex\r\n@book{zog}\r\n```\r\n";
        var tokens = new MarkdownTokenizer(Tokenizer.Value).Tokenize(text).Tokens;
        var result = new Parser().Parse(tokens);
        Assert.Equal(text, string.Concat(tokens.Select(token => token.Text)));
        foreach (var token in tokens)
            Assert.Equal(token.Text, text.Substring(token.Location.Start, token.Location.Length));
        Assert.Contains(tokens, token => token.Kind == TokenKind.Opaque && token.Text == "`flibblexyz`");
        Assert.Contains(tokens, token => token.Kind == TokenKind.Opaque && token.Text == "$zog+1$");
        Assert.Contains(tokens, token => token.Kind == TokenKind.Opaque && token.Text == "https://example.test/x");
        Assert.Contains(tokens, token => token.Kind == TokenKind.Opaque && token.Text == "[@book]");
        Assert.Contains(tokens, token => token.Kind == TokenKind.Opaque && token.Text.Contains("@book{zog}"));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Text is "flibblexyz" or "zog" or "example");
    }

    [Theory]
    [InlineData("---\r\ntitle: flibblexyz\r\n---\r\n\r\nThe cat.", "title: flibblexyz")]
    [InlineData("- item `flibblexyz`\n", "`flibblexyz`")]
    [InlineData("\t```\n\tflibblexyz\n\t```\n", "flibblexyz")]
    public void OpaqueMarkdownSpansPreserveNestedAndIndentedSource(string text, string expectedOpaqueText)
    {
        var tokens = new MarkdownTokenizer(Tokenizer.Value).Tokenize(text).Tokens;
        Assert.Equal(text, string.Concat(tokens.Select(token => token.Text)));
        Assert.Contains(tokens, token => token.Kind == TokenKind.Opaque && token.Text.Contains(expectedOpaqueText));
        Assert.DoesNotContain(new Parser().Parse(tokens).Diagnostics, diagnostic => diagnostic.Text == "flibblexyz");
    }

    [Fact]
    public void MalformedLatexProducesDiagnostics()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.tex");
        try
        {
            File.WriteAllText(path, "\\begin{document}Hello");
            var document = DocumentReader.Read(path);
            Assert.Contains(document.ConversionDiagnostics, diagnostic => diagnostic.Stage == "latex-parse" && diagnostic.Severity == "Error");
            Assert.Contains("\\begin{document}Hello", document.Text);
            Assert.Contains(new MarkdownTokenizer(Tokenizer.Value).Tokenize(document.Text).Tokens,
                token => token.Kind == TokenKind.Opaque && token.Text.Contains("\\begin{document}Hello"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReportsUnknownWordsWithOptionalSourceAndNeverOverwrites()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json");
        try
        {
            var diagnostics = new Parser().Parse(Tokenizer.Value.Tokenize("flibblexyz")).Diagnostics;
            FailureReport.Write(path, [new DocumentFailures(null, diagnostics)]);
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            var entry = json.RootElement.GetProperty("documents")[0];
            Assert.Equal(JsonValueKind.Null, entry.GetProperty("source").ValueKind);
            Assert.Equal("flibblexyz", entry.GetProperty("failures")[0].GetProperty("text").GetString());
            Assert.Throws<IOException>(() => FailureReport.Write(path, []));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReportIncludesConversionDiagnosticsSeparatelyFromMarkdownOffsets()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json");
        try
        {
            var notice = new ConversionDiagnostic("latex-to-markdown", "LATEXMD109", "Warning",
                "Unsupported command", "1:1-1:5", "Unassessed");
            FailureReport.Write(path, [new DocumentFailures("input.tex", []) { ConversionDiagnostics = [notice] }]);
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            var entry = json.RootElement.GetProperty("documents")[0].GetProperty("conversionDiagnostics")[0];
            Assert.Equal("1:1-1:5", entry.GetProperty("sourceLocation").GetString());
            Assert.Equal("latex-to-markdown", entry.GetProperty("stage").GetString());
        }
        finally
        {
            File.Delete(path);
        }
    }
}
