using System.Text.Json;
using HIVE;
using Xunit;
using Parser = HIVE.GrammarParser;

public sealed class PipelineTests
{
    private static readonly Lazy<Tokenizer> Tokenizer = new(() =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, "english-wordnet-2025", "oewn2025");
        return new Tokenizer(new WordMatcher(WordNetReader.Read(path)));
    });

    [Theory]
    [InlineData("I've", true, false)]
    [InlineData("she’s", true, false)]
    [InlineData("can't", false, true)]
    [InlineData("won’t", false, true)]
    [InlineData("John's", false, false)]
    [InlineData("isn'tx", false, false)]
    public void TokenCursorRecognizesContractionsWithoutPatternMatching(string text, bool pronoun, bool negated)
    {
        var token = new Token(text, TokenKind.UnknownWord, new Location(0, text.Length));
        Assert.Equal(pronoun, TokenCursor.IsPronounContraction(token));
        Assert.Equal(negated, TokenCursor.IsNegatedAuxiliary(token));
    }

    [Theory]
    [InlineData("we're")]
    [InlineData("WE\u2019RE")]
    [InlineData("they\u02bcve")]
    [InlineData("won't")]
    [InlineData("won\u2019t")]
    [InlineData("couldn\u02bct")]
    public void SupportedContractionsAreNotReportedAsUnknown(string text)
    {
        var document = new HIVE.Parser().Parse(Tokenizer.Value.Tokenize(text));
        var token = Assert.Single(document.Tokens);
        Assert.Equal(TokenKind.Word, token.Kind);
        Assert.DoesNotContain(document.Diagnostics, diagnostic => diagnostic.Code == "unknown-word");
        var analyzer = new CorpusAnalyzer();
        analyzer.Observe(document);
        Assert.DoesNotContain(analyzer.Complete().UnknownWords, word => word.Text == text);
    }

    [Fact]
    public void UnsupportedApostropheWordStillProducesUnknownDiagnostic()
    {
        const string text = "zogblor's";
        var document = new HIVE.Parser().Parse(Tokenizer.Value.Tokenize(text));
        Assert.Equal(TokenKind.UnknownWord, Assert.Single(document.Tokens).Kind);
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == "unknown-word" && diagnostic.Text == text);
    }

    [Fact]
    public void UnparsedPatternAnalysisUsesRecognizedContractionKinds()
    {
        var document = new HIVE.Parser().Parse(Tokenizer.Value.Tokenize("@ we're # won't."));
        var analyzer = new CorpusAnalyzer();
        analyzer.Observe(document);
        var patterns = analyzer.Complete(limit: 100, minimumPatternOccurrences: 1).UnparsedLexicalPatterns;
        Assert.Equal("we're", Assert.Single(Assert.Single(patterns, pattern => pattern.Pattern == "Verb|Pronoun").Examples).MatchText);
        Assert.Equal("won't", Assert.Single(Assert.Single(patterns, pattern => pattern.Pattern == "Verb").Examples).MatchText);
    }

    [Fact]
    public void ReportedLongSentenceDoesNotFlagRecognizedContractions()
    {
        const string text = "So we're expected to forklift over, as a simple dinner fork won't cut it, the billions needed for him, again, arguably the richest man on Earth, to acquire more wealth, and as the cherry on top, deliver him one billion more.";
        var document = new HIVE.Parser().Parse(Tokenizer.Value.Tokenize(text));
        Assert.DoesNotContain(document.Diagnostics, diagnostic => diagnostic.Code == "unknown-word" &&
            (diagnostic.Text == "we're" || diagnostic.Text == "won't"));
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == "unparsed-sentence");
        var analyzer = new CorpusAnalyzer();
        analyzer.Observe(document);
        var result = analyzer.Complete(limit: 100);
        Assert.DoesNotContain(result.UnknownWords, word => word.Text is "we're" or "won't");
        Assert.Contains(result.UnparsedLexicalPatterns, pattern => pattern.Pattern == "Verb");
    }

    [Fact]
    public void TokenizerKeepsNumberConstructionInParser()
    {
        const string text = "-1,234.50e-2";
        var tokens = Tokenizer.Value.Tokenize(text);
        Assert.Equal(new[] { "-", "1", ",", "234", ".", "50", "e", "-", "2" }, tokens.Select(token => token.Text));
        Assert.Equal(text, string.Concat(tokens.Select(token => token.Text)));
        Assert.All(tokens.Where(token => token.Kind == TokenKind.Number), token => Assert.All(token.Text, character => Assert.True(char.IsDigit(character))));
    }

    [Theory]
    [InlineData("- https://nptel.ac.in/courses/101/105/101105059/ - Introduction to Aerodynamics", "https://nptel.ac.in/courses/101/105/101105059/", "Introduction to Aerodynamics")]
    [InlineData("- [Course](https://example.test/course) - Course description", "https://example.test/course", "Course description")]
    public void ParserBuildsLinkDescriptionAssociations(string text, string destination, string description)
    {
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var block = Assert.IsType<OtherBlockNode>(Assert.Single(document.Contents));
        var association = Assert.Single(block.Associations);
        Assert.Equal(destination, association.Link.Destination);
        Assert.Equal(description, association.Description);
        Assert.EndsWith(" - " + description, text.Substring(association.Location.Start, association.Location.Length));
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        Assert.Equal(description, json.RootElement.GetProperty("contents")[0].GetProperty("associations")[0].GetProperty("description").GetString());
    }

    [Fact]
    public void ParserDoesNotTreatASecondLinkAsADescription()
    {
        const string text = "- https://example.test/a - https://example.test/b";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        Assert.Empty(Assert.IsType<OtherBlockNode>(Assert.Single(document.Contents)).Associations);
    }

    [Fact]
    public void ListAssociationDescriptionIsParsedOnce()
    {
        const string text = "- https://example.test/birds - Birds fly.";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var item = Assert.Single(Assert.IsType<OtherBlockNode>(Assert.Single(document.Contents)).Items);
        var sentence = Assert.Single(item.Sentences);
        Assert.Equal("fly", Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes)).Action.Text);
        Assert.Same(sentence, Assert.Single(Assert.Single(item.Associations).DescriptionSentences));
        Assert.Single(document.Sentences);
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Fact]
    public void ParserFindsAssociationInAParagraph()
    {
        const string text = "https://example.test/course - Course description.";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var association = Assert.Single(document.Sentences.SelectMany(sentence => sentence.Associations));
        Assert.Equal("https://example.test/course", association.Link.Destination);
        Assert.Equal("Course description.", association.Description);
    }

    [Fact]
    public void MarkdownParagraphSpansBoundProseParsing()
    {
        const string text = "Birds fly.\n\nCats sleep.";
        var tokenization = new MarkdownTokenizer(Tokenizer.Value).Tokenize(text);
        Assert.Equal(2, tokenization.Blocks.Count(block => block.Kind == MarkdownBlockKind.Paragraph));
        var document = new HIVE.Parser().Parse(tokenization);
        Assert.Equal(2, document.Paragraphs.Count);
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
        Assert.All(document.Paragraphs, paragraph => Assert.Single(paragraph.Sentences));
    }

    [Fact]
    public void DecimalPointsDoNotHideSentenceBoundaries()
    {
        var document = ParseDocument("The value is 1.25. Birds fly.");
        Assert.Equal(2, document.Sentences.Count());
        Assert.Contains(document.Sentences.First().Literals, node => node is NumberLiteralNode number && number.Value == 1.25m);
        Assert.Equal(2, ParseDocument("See example.5 cats sleep.").Sentences.Count());
    }

    [Theory]
    [InlineData("Dr. Smith sleeps. Birds fly.")]
    [InlineData("Prof. A. Smith sleeps. Birds fly.")]
    [InlineData("She reads e.g. books. Birds fly.")]
    public void SentenceBoundariesPreserveTitlesInitialsAndAbbreviations(string text)
    {
        var document = ParseDocument(text);
        Assert.Equal(2, document.Sentences.Count());
        Assert.EndsWith("Birds fly.", document.Sentences.Last().Text);
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Fact]
    public void ParserKeepsTitleInSubjectPhrase()
    {
        var sentence = Assert.Single(ParseDocument("Dr. Smith sleeps.").Sentences);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        Assert.Equal("Dr. Smith", action.Subject!.Text);
        Assert.Equal("sleeps", action.Action.Head!.Text);
    }

    [Fact]
    public void SentenceBoundariesDoNotSplitInsideBalancedGroups()
    {
        var document = ParseDocument("The note (see Fig. 2) is here. Birds fly.");
        Assert.Equal(2, document.Sentences.Count());
        Assert.Contains("(see Fig. 2)", document.Sentences.First().Text);
        Assert.Equal("Birds fly.", document.Sentences.Last().Text);
    }

    [Fact]
    public void UnbalancedGroupDoesNotHideSentenceBoundaries()
    {
        var document = ParseDocument("The note (see Fig. Birds fly.");
        Assert.Equal(2, document.Sentences.Count());
    }

    [Fact]
    public void DocumentPreservesNestedDelimiterGroupsAcrossSentences()
    {
        const string text = "Text (one. two [three {four <five>}]) ends.";
        var document = ParseDocument(text);
        var outer = Assert.Single(document.Annotations.OfType<GroupNode>());
        Assert.Equal("(one. two [three {four <five>}])", outer.Text);
        var square = Assert.Single(outer.Children);
        var curly = Assert.Single(square.Children);
        var angle = Assert.Single(curly.Children);
        Assert.Equal("<five>", angle.Text);
        Assert.Equal(outer.Text, text.Substring(outer.Location.Start, outer.Location.Length));
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        Assert.Equal("Group", json.RootElement.GetProperty("annotations")[0].GetProperty("type").GetString());
        Assert.Equal(outer.Location.Start, json.RootElement.GetProperty("annotations")[0].GetProperty("location").GetProperty("start").GetInt32());
    }

    [Fact]
    public void DocumentDoesNotInventUnbalancedGroups()
    {
        var document = ParseDocument("Unclosed (one [two] and mismatched {three].");
        var group = Assert.Single(document.Annotations.OfType<GroupNode>());
        Assert.Equal("[two]", group.Text);
    }

    [Theory]
    [InlineData("word1 - word2", "word1", "-", "word2")]
    [InlineData("a & b", "a", "&", "b")]
    [InlineData("Term: explanation", "Term", ":", "explanation")]
    public void DocumentPreservesUnclassifiedRelationCandidates(string text, string left, string separator, string right)
    {
        var document = ParseDocument(text);
        var relation = Assert.Single(document.Annotations.OfType<RelationCandidateNode>());
        Assert.Equal(left, relation.Left.Text);
        Assert.Equal(right, relation.Right.Text);
        Assert.Equal(separator, relation.Separator);
        Assert.Equal(text, text.Substring(relation.Location.Start, relation.Location.Length));
        Assert.Contains(document.Annotations.OfType<SymbolNode>(), node => node.Text == separator);
        Assert.Contains("RelationCandidate", AstJson.Serialize(document));
    }

    [Theory]
    [InlineData("Alice -- Bob", "--")]
    [InlineData("Alice --- Bob", "---")]
    [InlineData("Alice \u2013 Bob", "\u2013")]
    [InlineData("Alice \u2014 Bob", "\u2014")]
    public void SeparatedDashesAreTentativeSourceBackedRelations(string text, string separator)
    {
        var document = ParseDocument(text);
        var relation = Assert.Single(document.Annotations.OfType<RelationCandidateNode>());
        Assert.Equal("Alice", relation.Left.Text);
        Assert.Equal("Bob", relation.Right.Text);
        Assert.Equal(separator, relation.Separator);
        Assert.Equal(text, document.Text.Substring(relation.Location.Start, relation.Location.Length));
        Assert.Contains(document.Annotations.OfType<SymbolNode>(), symbol => symbol.Text == separator);
    }

    [Theory]
    [InlineData("mixed-race")]
    [InlineData("Alice---Bob")]
    [InlineData("1--2")]
    [InlineData("---")]
    public void UnspacedDashesDoNotCreateRelations(string text)
    {
        Assert.Empty(ParseDocument(text).Annotations.OfType<RelationCandidateNode>());
    }

    [Fact]
    public void SlashSeparatedItemsAreOnlyTentative()
    {
        const string text = "race / ancestry / skin color;";
        var document = ParseDocument(text);
        var list = Assert.Single(document.Annotations.OfType<SeparatedListCandidateNode>(), candidate => candidate.Separator == "/");
        Assert.Equal(new[] { "race", "ancestry", "skin color" }, list.Items.Select(item => item.Text));
        Assert.Equal("race / ancestry / skin color", text.Substring(list.Location.Start, list.Location.Length));
        Assert.Empty(ParseDocument("and/or").Annotations.OfType<SeparatedListCandidateNode>());
    }

    [Fact]
    public void DocumentPreservesAdditionalUnicodeSymbols()
    {
        var document = ParseDocument("alpha ± beta");
        var symbol = Assert.Single(document.Annotations.OfType<SymbolNode>(), item => item.Text == "±");
        Assert.Equal("±", document.Text.Substring(symbol.Location.Start, symbol.Location.Length));
    }

    [Fact]
    public void TableAnnotationsStayWithinCellsAndPreserveLinks()
    {
        const string text = "| Item | Meaning |\n| --- | --- |\n| (a & b) | [Birds](https://example.test) - Birds fly. |\n";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var group = Assert.Single(document.Annotations.OfType<GroupNode>(), item => item.Text == "(a & b)");
        var relation = Assert.Single(document.Annotations.OfType<RelationCandidateNode>(), item => item.Separator == "&");
        Assert.True(group.Location.Start <= relation.Location.Start && relation.Location.End <= group.Location.End);
        Assert.Contains(document.Inlines, inline => inline.Destination == "https://example.test");
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Theory]
    [InlineData("Colors: red, blue, green.", ",", "red", "blue", "green")]
    [InlineData("red; blue; green", ";", "red", "blue", "green")]
    public void DocumentPreservesSeparatedListCandidates(string text, string separator, string first, string second, string third)
    {
        var document = ParseDocument(text);
        var list = Assert.Single(document.Annotations.OfType<SeparatedListCandidateNode>(), item => item.Separator == separator);
        Assert.Equal(new[] { first, second, third }, list.Items.Select(item => item.Text));
        Assert.Equal(list.Text, text.Substring(list.Location.Start, list.Location.Length));
    }

    [Fact]
    public void ListCandidatesDoNotSplitNumbersOrNestedGroups()
    {
        var document = ParseDocument("Amounts: 1,000, two (red, blue), three.");
        var list = Assert.Single(document.Annotations.OfType<SeparatedListCandidateNode>());
        Assert.Equal(new[] { "1,000", "two (red, blue)", "three" }, list.Items.Select(item => item.Text));
    }

    [Fact]
    public void RMarkdownCorpusSelectionIsOrderedAndLimited()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "b.Rmd"), "Second");
            File.WriteAllText(Path.Combine(directory, "a.rmd"), "First");
            File.WriteAllText(Path.Combine(directory, "ignored.md"), "Ignored");
            var selected = HIVE.Program.FindRmdFiles(directory, 1);
            Assert.Equal("First", File.ReadAllText(Assert.Single(selected)));
            Assert.Equal(2, HIVE.Program.FindRmdFiles(directory).Length);
            Assert.Throws<ArgumentOutOfRangeException>(() => HIVE.Program.FindRmdFiles(directory, 0));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void MarkdownCorpusIncludesSupportedExtensionsAndRespectsLimit()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "a.md"), "First");
            File.WriteAllText(Path.Combine(directory, "b.MARKDOWN"), "Second");
            File.WriteAllText(Path.Combine(directory, "c.Rmd"), "Third");
            File.WriteAllText(Path.Combine(directory, "ignored.txt"), "Ignored");
            Assert.Equal(3, HIVE.Program.FindCorpusFiles(directory).Length);
            Assert.Equal("First", File.ReadAllText(Assert.Single(HIVE.Program.FindCorpusFiles(directory, 1))));
            Assert.Single(HIVE.Program.FindRmdFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RMarkdownCorpusSuccessAllowsMultipleUnderstoodSentences()
    {
        var sentences = new HIVE.Parser().Parse(Tokenizer.Value.Tokenize("Cats sleep. Birds fly.")).Sentences.ToArray();
        Assert.All(sentences, sentence => Assert.True(sentence.Understood));
        Assert.True(HIVE.Program.IsSuccessful(sentences, documentMode: true));
        Assert.False(HIVE.Program.IsSuccessful(sentences, documentMode: false));
        Assert.False(HIVE.Program.IsSuccessful([], documentMode: true));
        Assert.Equal(DocumentCoverageStatus.NoSentences, DocumentCoverage.Classify([], true, 0, 0));
        Assert.Equal(DocumentCoverageStatus.Full, DocumentCoverage.Classify(sentences, true, 0, 0));
        Assert.Equal(DocumentCoverageStatus.Partial, DocumentCoverage.Classify(sentences, true, 0, 1));
    }

    [Theory]
    [InlineData("--rmd", ".Rmd")]
    [InlineData("--corpus", ".md")]
    public void MarkdownCorpusContinuesAfterUnreadableFile(string option, string extension)
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllBytes(Path.Combine(directory, "a-bad" + extension), [0xff, 0xff]);
            File.WriteAllText(Path.Combine(directory, "b-good" + extension), "Cats sleep.");
            var output = Path.Combine(directory, "results.json");
            File.WriteAllText(Path.Combine(directory, "PostAnalysisResult.json"), "existing report");
            Assert.Equal(0, HIVE.Program.Main([option, directory, "--wordnet-raw", "--json-out", output]));
            using var json = JsonDocument.Parse(File.ReadAllText(output));
            Assert.Equal(2, json.RootElement.GetArrayLength());
            Assert.False(json.RootElement[0].GetProperty("passed").GetBoolean());
            Assert.True(json.RootElement[0].TryGetProperty("error", out _));
            Assert.Equal("Cats sleep.", json.RootElement[1].GetProperty("document").GetProperty("text").GetString());
            Assert.Equal("existing report", File.ReadAllText(Path.Combine(directory, "PostAnalysisResult.json")));
            using var analysis = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "PostAnalysisResult-1.json")));
            Assert.Equal(1, analysis.RootElement.GetProperty("analysis").GetProperty("documents").GetInt32());
            using var overview = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "PostAnalysisResult-1.overview.json")));
            Assert.Equal(1, overview.RootElement.GetProperty("documents").GetInt32());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void WordNetCacheRoundTripsGraphAndInvalidatesChangedOrCorruptFiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var sourceFiles = new[] { "data.noun", "data.verb", "data.adj", "data.adv", "index.noun", "index.verb",
            "index.adj", "index.adv", "noun.exc", "verb.exc", "adj.exc", "adv.exc", "index.sense" };
        try
        {
            foreach (var file in sourceFiles) File.WriteAllText(Path.Combine(directory, file), "source");
            var id = new WordNetSynsetId(123, WordKind.Noun);
            var synset = new WordNetSynset(id, 5, false, [new WordNetSynsetWord("cat", 1, null)],
                [new WordNetPointer("@", id, 0, 0)], [], "a feline");
            var entry = new WordNetEntry("cat", WordKind.Noun, ["@"], 1, [synset]);
            var sense = new WordNetSense("cat%1", synset, 1, 2);
            var exception = new WordNetException("cats", WordKind.Noun, ["cat"]);
            var database = new WordNetDatabase(new() { [id] = synset },
                new() { [("cat", WordKind.Noun)] = entry }, new() { [sense.Key] = sense },
                new() { [("cats", WordKind.Noun)] = exception });
            var cache = Path.Combine(directory, "wordnet.bin");
            Assert.Throws<ArgumentException>(() => WordNetCache.Write(directory, Path.Combine(directory, "data.noun"), database));
            Assert.Equal("source", File.ReadAllText(Path.Combine(directory, "data.noun")));
            WordNetCache.Write(directory, cache, database);
            Assert.True(WordNetCache.TryRead(directory, cache, out var loaded));
            Assert.NotNull(loaded);
            Assert.Equal("a feline", loaded.Synsets[id].Gloss);
            Assert.Equal("@", Assert.Single(loaded.Synsets[id].Pointers).Symbol);
            Assert.Same(loaded.Synsets[id], Assert.Single(loaded.Entries[("cat", WordKind.Noun)].Synsets));
            Assert.Same(loaded.Synsets[id], loaded.Senses["cat%1"].Synset);
            Assert.Equal("cat", Assert.Single(loaded.Exceptions[("cats", WordKind.Noun)].Lemmas));
            var bytes = File.ReadAllBytes(cache);
            bytes[bytes.Length / 2] ^= 1;
            File.WriteAllBytes(cache, bytes);
            Assert.False(WordNetCache.TryRead(directory, cache, out _));
            WordNetCache.Write(directory, cache, database);
            File.AppendAllText(Path.Combine(directory, "data.noun"), "changed");
            Assert.False(WordNetCache.TryRead(directory, cache, out _));
            File.WriteAllBytes(cache, [1, 2, 3]);
            Assert.False(WordNetCache.TryRead(directory, cache, out _));
            Assert.Throws<IOException>(() => WordNetCache.Write(directory, cache, database));
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(cache));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ProgramRejectsCacheAndOutputPathCollision()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Assert.Equal(1, HIVE.Program.Main(["--text", "Cats sleep.", "--wordnet-cache", path, "--json-out", path]));
        Assert.False(File.Exists(path));
    }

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
        var unknown = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == "unknown-word");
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

    [Fact]
    public void ParserStagesCanBeCalledSeparately()
    {
        const string text = "Birds fly.";
        var tokens = Tokenizer.Value.Tokenize(text);
        var grammar = new HIVE.GrammarParser().Parse(tokens);
        var clause = Assert.Single(Assert.Single(grammar.Document.Paragraphs).Sentences).Clause;
        Assert.NotNull(clause);
        var document = new HIVE.Parser().Parse(grammar);
        Assert.Equal(text, document.Text);
        Assert.Equal("fly", Assert.IsType<ActionStatementNode>(Assert.Single(Assert.Single(document.Sentences).Nodes)).Action.Text);
        Assert.NotNull(new HIVE.SentenceParser(tokens).Parse());
        Assert.True(typeof(HIVE.GrammarParser).IsPublic);
        Assert.True(typeof(HIVE.SentenceParser).IsPublic);
        Assert.True(typeof(HIVE.GrammarResult).IsPublic);
        Assert.True(typeof(HIVE.MathMapper).IsPublic);
        Assert.True(typeof(HIVE.TableMapper).IsPublic);
    }

    [Theory]
    [InlineData("Dr. Smith sleeps. Birds fly.")]
    [InlineData("She reads while @; to understand the rights.")]
    [InlineData("A (small. nested) example.\n\nCats sleep.")]
    [InlineData(" \t")]
    public void DirectAndCompatibilityGrammarPathsAgree(string text)
    {
        var tokens = Tokenizer.Value.Tokenize(text);
        var parser = new HIVE.Parser();
        var direct = parser.Parse(tokens);
        var compatible = parser.Parse(new HIVE.GrammarParser().Parse(tokens));
        Assert.Equal(AstJson.Serialize(compatible, new AstJsonOptions(IncludeLocations: true)),
            AstJson.Serialize(direct, new AstJsonOptions(IncludeLocations: true)));
    }

    [Fact]
    public void CorpusAnalyzerReportsUnknownTokensWithoutChangingTheAst()
    {
        var document = new HIVE.Parser().Parse(Tokenizer.Value.Tokenize("Zogblor reads. Zogblor reads while @ singing."));
        var before = AstJson.Serialize(document);
        var analyzer = new CorpusAnalyzer();
        analyzer.Observe(document);
        var analysis = analyzer.Complete();
        Assert.Equal(1, analysis.Documents);
        Assert.Equal(2, Assert.Single(analysis.UnknownWords, word => word.Text == "Zogblor").Count);
        Assert.Equal(1, Assert.Single(analysis.UnknownWords, word => word.Text == "Zogblor").Documents);
        Assert.NotEmpty(Assert.Single(analysis.UnknownWords, word => word.Text == "Zogblor").Examples);
        Assert.Equal("capitalized", Assert.Single(analysis.UnknownWords, word => word.Text == "Zogblor").Category);
        Assert.True(analysis.PartialSentences > 0);
        Assert.Contains(analysis.UnparsedStarts, item => item.Value.Equals("while", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.GrammarStructures, item => item.Value == "ActionStatementNode" && item.Count > 0);
        Assert.True(analysis.EntityMentions > 0);
        Assert.Equal(before, AstJson.Serialize(document));
    }

    [Fact]
    public void CorpusAnalyzerProvidesBoundedSimilarityHints()
    {
        var id = new WordNetSynsetId(1, WordKind.Noun);
        var synset = new WordNetSynset(id, 0, false, [new WordNetSynsetWord("cat", 0, null)], [], [], "");
        var entry = new WordNetEntry("cat", WordKind.Noun, [], 0, [synset]);
        var database = new WordNetDatabase(new() { [id] = synset }, new() { [("cat", WordKind.Noun)] = entry }, new(), new());
        var token = new Token("caat", TokenKind.UnknownWord, new Location(0, 4));
        var document = new DocumentNode("caat", [], []) { Tokens = [token] };
        var analyzer = new CorpusAnalyzer();
        analyzer.Observe(document);
        var hint = Assert.Single(analyzer.Complete(database).UnknownWords);
        Assert.Contains("cat", hint.SimilarWords);
        Assert.Equal(TokenKind.UnknownWord, document.Tokens[0].Kind);
    }

    [Fact]
    public void CorpusAnalyzerFiltersImageAndFilenameArtifacts()
    {
        const string text = "See ![diagram.png](diagram.png) and flibblexyz.";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var analyzer = new CorpusAnalyzer();
        analyzer.Observe(document);
        var analysis = analyzer.Complete();
        Assert.True(analysis.FilteredUnknownTokens > 0);
        Assert.Contains(analysis.FilteredReasons, item => item.Value == "image" && item.Count > 0);
        Assert.DoesNotContain(analysis.UnknownWords, word => word.Text.Equals("png", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.UnknownWords, word => word.Text == "flibblexyz");
    }

    [Fact]
    public void CorpusAnalyzerGroupsUnknownSequencesAndSpellingVariantsAcrossDocuments()
    {
        const string text = "@ flibblex flabblex flibblex flabblex.";
        var document = new HIVE.Parser().Parse(Tokenizer.Value.Tokenize(text));
        var analyzer = new CorpusAnalyzer();
        analyzer.Observe(document, "first.md");
        analyzer.Observe(document, "second.md");
        var analysis = analyzer.Complete();
        var word = Assert.Single(analysis.UnknownWords, item => item.Text == "flibblex");
        Assert.Equal(4, word.Count);
        Assert.Equal(2, word.Documents);
        Assert.Equal("first.md", word.Examples[0].Source);
        Assert.Contains(analysis.UnknownSequences, item => item.Pattern == "flibblex flabblex" && item.Count == 4 && item.Documents == 2);
        Assert.Contains(analysis.SpellingClusters, cluster => cluster.Variants.Any(item => item.Value == "flibblex") &&
                                                              cluster.Variants.Any(item => item.Value == "flabblex"));
        Assert.Contains(analysis.UnparsedPatterns, item => item.Documents == 2 && item.Example!.Source == "first.md");
        Assert.Empty(analyzer.Complete(limit: 0).SpellingClusters);
    }

    [Fact]
    public void CorpusAnalyzerDoesNotJoinUnknownSequencesAcrossPunctuationOrSentences()
    {
        var document = new HIVE.Parser().Parse(Tokenizer.Value.Tokenize("flibblex, flabblex. flibblex. flabblex."));
        var analyzer = new CorpusAnalyzer();
        analyzer.Observe(document);
        Assert.Empty(analyzer.Complete().UnknownSequences);
    }

    [Fact]
    public void CorpusAnalyzerReportsPossibleLexicalClassesWithoutCrossingSentences()
    {
        var document = ParseDocument("The cat sleeps. The cat sleeps.");
        var analyzer = new CorpusAnalyzer();
        analyzer.Observe(document, "example.md");
        analyzer.Observe(document, "other.md");
        var patterns = analyzer.Complete(limit: 100).LexicalPatterns;
        Assert.Contains(patterns, item => item.Pattern.Contains("Noun") && item.Pattern.Contains("Verb") && item.Count >= 4 && item.Documents == 2);
        Assert.DoesNotContain(patterns, item => item.Pattern.Contains(". Determiner"));
    }

    [Fact]
    public void CorpusAnalyzerReportsSmallAndAbstractUnparsedPatterns()
    {
        var document = ParseDocument("Cats @ dogs. Cats @ dogs.");
        var analyzer = new CorpusAnalyzer();
        analyzer.Observe(document, "one.md");
        analyzer.Observe(document, "two.md");
        var analysis = analyzer.Complete(limit: 100);
        Assert.Contains(analysis.UnparsedLexicalPatterns, item => !item.Pattern.Contains(' ') && item.Count > 1);
        var pattern = Assert.Single(analysis.UnparsedAbstractPatterns, item => item.Pattern == "Nominal|Predicate");
        Assert.Equal(2, pattern.Documents);
        Assert.Equal(2, pattern.Examples.Count);
        Assert.All(pattern.Examples, example => Assert.NotNull(example.Location));
    }

    [Fact]
    public void PatternExamplesUseSourceBackedSentenceContextInsideTableCells()
    {
        const string text = "| Activity | Time | Next |\n| --- | --- | --- |\n| Lectures | 3 Hours: One per Week | KYC |\n";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var analyzer = new CorpusAnalyzer();
        analyzer.Observe(document, "table.md");
        var report = analyzer.CompleteDetailed();
        var colon = Assert.Single(report.Analysis.UnparsedLexicalPatterns, pattern => pattern.Pattern == ":");
        var example = Assert.Single(colon.Examples);
        Assert.Equal("3 Hours: One per Week", example.Text);
        Assert.Equal(":", example.MatchText);
        Assert.Equal(example.Text, text.Substring(example.ContextLocation!.Value.Start, example.ContextLocation.Value.Length));
        Assert.Equal(":", text.Substring(example.Location!.Value.Start, example.Location.Value.Length));
        Assert.True(example.ContextClippedBefore);
        Assert.True(example.ContextClippedAfter);
        Assert.False(example.MatchTruncated);
        Assert.Equal(2, report.Overview().SchemaVersion);
    }

    [Fact]
    public void UnknownWordExamplesMarkBoundedMatchesAndPreserveUtf16()
    {
        var longWord = new string('z', 39) + "\U0001F600" + new string('x', 30);
        var firstPart = longWord[..39];
        var token = new Token(longWord, TokenKind.UnknownWord, new Location(5, longWord.Length));
        var text = "pre: " + longWord + " end";
        var document = new DocumentNode(text, [], []) { Tokens = [token] };
        var analyzer = new CorpusAnalyzer();
        analyzer.Observe(document, "unicode.md");
        var example = Assert.Single(Assert.Single(analyzer.Complete().UnknownWords).Examples);
        Assert.Equal(firstPart, example.MatchText);
        Assert.True(example.MatchTruncated);
        Assert.Equal(text.Substring(example.ContextLocation!.Value.Start, example.ContextLocation.Value.Length), example.Text);
        Assert.Equal(longWord, text.Substring(example.Location!.Value.Start, example.Location.Value.Length));
        Assert.DoesNotContain('\uFFFD', example.Text);
    }

    [Fact]
    public void ExampleWindowsPreserveWordsWhitespaceAndLocationMetadata()
    {
        const string text = "one extraordinarilylongword before several other nearby words surround flarnix " +
            "with several other words alongside extraordinarilylongword and beyond";
        var document = new HIVE.Parser().Parse(Tokenizer.Value.Tokenize(text));
        var analyzer = new CorpusAnalyzer();
        analyzer.Observe(document, "words.md");
        var example = Assert.Single(Assert.Single(analyzer.Complete(limit: 100).UnknownWords,
            word => word.Text == "flarnix").Examples);
        var context = example.ContextLocation!.Value;
        var match = example.Location!.Value;
        Assert.Equal("flarnix", example.MatchText);
        Assert.Equal(text.Substring(context.Start, context.Length), example.Text);
        Assert.Equal("flarnix", text.Substring(match.Start, match.Length));
        Assert.True(example.ContextClippedBefore);
        Assert.True(example.ContextClippedAfter);
        Assert.False(char.IsLetter(text[context.Start - 1]) && char.IsLetter(text[context.Start]));
        Assert.False(char.IsLetter(text[context.End - 1]) && char.IsLetter(text[context.End]));
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(analyzer.CompleteDetailed().Overview(),
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        var wordJson = json.RootElement.GetProperty("topUnknownWords").EnumerateArray()
            .Single(item => item.GetProperty("text").GetString() == "flarnix");
        var exampleJson = wordJson.GetProperty("examples")[0];
        Assert.Equal("flarnix", exampleJson.GetProperty("matchText").GetString());
        Assert.Equal(context.Start, exampleJson.GetProperty("contextLocation").GetProperty("start").GetInt32());
    }

    [Fact]
    public void DetailedAnalysisComparesRareUnknownWordsAndExposesClusters()
    {
        var analyzer = new CorpusAnalyzer();
        analyzer.Observe(ParseDocument("@ flibblex flabblex."), "one.md");
        var result = analyzer.CompleteDetailed();
        var word = Assert.Single(result.UnknownInsights, item => item.Text == "flibblex");
        Assert.Equal(1, word.Count);
        Assert.Equal("compared", word.ComparisonStatus);
        Assert.Contains(word.SimilarWords, item => item.Text == "flabblex" && item.Relation == "one-edit");
        Assert.Contains(result.UnknownGroups, group => group.Kind == "suffix-4" && group.Members.Any(item => item.Value == "flibblex") &&
                                                       group.Members.Any(item => item.Value == "flabblex"));
        Assert.Contains(result.Analysis.UnparsedLexicalPatterns, item => item.Count == 1);
        Assert.Contains(result.PatternIndex, item => item.Stream == "unparsed-sentence-lexical" && item.TokenCount == 2);
    }

    [Fact]
    public void DetailedAnalysisIncludesExplicitUnparsedBlocksSeparately()
    {
        const string text = "> Cats sleep.\n> Birds fly.\n";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var analyzer = new CorpusAnalyzer();
        analyzer.Observe(document, "quote.md");
        var analysis = analyzer.CompleteDetailed().Analysis;
        Assert.NotEmpty(analysis.UnparsedBlockLexicalPatterns);
        Assert.Contains(analysis.UnparsedBlockAbstractPatterns, item => item.Pattern.Contains("Nominal"));
        Assert.All(analysis.UnparsedBlockLexicalPatterns, pattern => Assert.Equal("quote.md", pattern.Example!.Source));
    }

    [Fact]
    public void UnparsedBlockPatternsSkipRecognizedEmphasisButNotLiteralSymbols()
    {
        var tokenizer = new MarkdownTokenizer(Tokenizer.Value);
        var parser = new HIVE.Parser();
        var plain = new CorpusAnalyzer();
        plain.Observe(parser.Parse(tokenizer.Tokenize("Step 1: birds fly")));
        var bold = new CorpusAnalyzer();
        var boldTokens = tokenizer.Tokenize("Step 1: **birds fly**");
        Assert.NotEmpty(boldTokens.Formatting);
        bold.Observe(parser.Parse(boldTokens));
        var plainPatterns = plain.CompleteDetailed().Analysis.UnparsedBlockLexicalPatterns.Select(item => item.Pattern).ToArray();
        var boldPatterns = bold.CompleteDetailed().Analysis.UnparsedBlockLexicalPatterns.Select(item => item.Pattern).ToArray();
        Assert.Equal(plainPatterns, boldPatterns);
        var literal = new CorpusAnalyzer();
        literal.Observe(parser.Parse(tokenizer.Tokenize("Step 1: birds * fly")));
        Assert.DoesNotContain(literal.CompleteDetailed().Analysis.UnparsedBlockLexicalPatterns,
            item => item.Examples.Any(example => example.MatchText == "birds * fly"));
    }

    [Fact]
    public void DetailedAnalysisClustersPatternsWithOneInteriorWildcard()
    {
        var analyzer = new CorpusAnalyzer();
        analyzer.Observe(ParseDocument("@ cats small dogs. @ cats large dogs."), "test.md");
        var patterns = analyzer.CompleteDetailed().Analysis.UnparsedWildcardPatterns;
        Assert.Contains(patterns, item => item.Pattern == "Nominal|Predicate * Nominal|Predicate" && item.Count == 2);
        Assert.DoesNotContain(patterns, item => item.Pattern.StartsWith('*') || item.Pattern.EndsWith('*'));
    }

    [Fact]
    public void CuratedGrammarBenchmarkMatchesExpectedFields()
    {
        var cases = new[]
        {
            new GrammarExpectation("Birds fly.", SentenceParseStatus.Understood, "Birds", "fly", null),
            new GrammarExpectation("A cat sleeps.", SentenceParseStatus.Understood, "A cat", "sleeps", null),
            new GrammarExpectation("She reads a book.", SentenceParseStatus.Understood, "She", "reads", "a book"),
            new GrammarExpectation("She reads while @ singing.", SentenceParseStatus.Partial, "She", "reads", null),
            new GrammarExpectation("- Birds fly.\n- 42\n", SentenceParseStatus.Understood, "Birds", "fly", null,
                Markdown: true, TargetSentence: "Birds fly.")
        };
        var result = CorrectnessBenchmark.Evaluate(cases, Tokenizer.Value);
        Assert.True(result.Matches == cases.Length, string.Join(" | ", result.Cases.SelectMany(item => item.Differences)));
    }

    [Fact]
    public void BundledGrammarBenchmarkMatchesItsLabeledCases()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "datasets", "benchmarks", "grammar.json");
        var cases = CorrectnessBenchmark.Read(path);
        var result = CorrectnessBenchmark.Evaluate(cases, Tokenizer.Value);
        Assert.Equal(26, cases.Count);
        Assert.True(result.Matches == cases.Count, string.Join(" | ", result.Cases.SelectMany(item => item.Differences)));
    }

    [Fact]
    public void GrammarBenchmarkDetectsIncorrectDataAndEntityExpectations()
    {
        var cases = new[]
        {
            new GrammarExpectation("CO-1", SentenceParseStatus.Partial, null, null, null,
                HasData: false, DataKind: "DateLiteralNode", AmbiguousData: true, Entity: "missing")
        };
        var result = Assert.Single(CorrectnessBenchmark.Evaluate(cases, Tokenizer.Value).Cases);
        Assert.False(result.Matches);
        Assert.Equal(4, result.Differences.Count);
    }

    [Fact]
    public void GrammarBenchmarkDoesNotAttributeAnotherSentenceEntityToTarget()
    {
        var expectation = new GrammarExpectation("- Birds fly.\n- Cats sleep.\n",
            SentenceParseStatus.Understood, "Birds", "fly", null,
            Markdown: true, TargetSentence: "Birds fly.", Entity: "Cats");
        var result = Assert.Single(CorrectnessBenchmark.Evaluate([expectation], Tokenizer.Value).Cases);
        Assert.False(result.Matches);
        Assert.Single(result.Differences);
    }

    [Fact]
    public void DocumentLinksRepeatedMentionsAsCandidatesNotConfirmedIdentities()
    {
        const string text = "The cat sleeps. The cat eats. A cat sleeps. A cat eats.";
        var document = new HIVE.Parser().Parse(Tokenizer.Value.Tokenize(text));
        var mentions = document.Entities.Where(entity => entity.Head?.Text.Equals("cat", StringComparison.OrdinalIgnoreCase) == true).ToArray();
        Assert.Equal(4, mentions.Length);
        Assert.Same(mentions[0], Assert.Single(mentions[1].CandidateAntecedents));
        Assert.Empty(mentions[2].CandidateAntecedents);
        Assert.Empty(mentions[3].CandidateAntecedents);
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        Assert.Equal(mentions[0].MentionId, json.RootElement.GetProperty("entities")[1].GetProperty("candidateAntecedents")[0].GetInt32());
    }

    [Fact]
    public void DocumentIndexesMentionsInsideListsAndTablesWithoutGuessingPronouns()
    {
        const string text = "- The cat sleeps.\n\n| Animal | Action |\n| --- | --- |\n| The cat | He runs. |\n";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var cats = document.Entities.Where(entity => entity.Head?.Text.Equals("cat", StringComparison.OrdinalIgnoreCase) == true).ToArray();
        Assert.Equal(2, cats.Length);
        Assert.Same(cats[0], Assert.Single(cats[1].CandidateAntecedents));
        var pronoun = Assert.Single(document.Entities, entity => entity.Text.Trim().Equals("He", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(pronoun.CandidateAntecedents);
    }

    [Theory]
    [InlineData("Peter has one god.", "Peter", "has", "one god")]
    [InlineData("She reads a book.", "She", "reads", "a book")]
    [InlineData("The cat has seen a dog.", "The cat", "has seen", "a dog")]
    public void ParserBuildsClauseNodesFromTokens(string text, string subject, string verb, string obj)
    {
        var result = new Parser().Parse(Tokenizer.Value.Tokenize(text));
        var sentence = Assert.Single(Assert.Single(result.Document.Paragraphs).Sentences);
        Assert.True(sentence.Clause is not null, string.Join(" | ", sentence.Tokens.Select(token =>
            $"{token.Text}: {string.Join(", ", token.Words.Select(word => $"{word.Lemma}/{word.Kind}"))}")));
        var clause = Assert.IsType<ClauseNode>(sentence.Clause);
        Assert.Equal(subject, string.Concat(clause.Subject.Tokens.Select(token => token.Text)));
        Assert.Equal(verb, string.Concat(clause.Verb.Tokens.Select(token => token.Text)));
        Assert.Equal(obj, string.Concat(Assert.IsType<NounPhraseNode>(clause.Object).Tokens.Select(token => token.Text)));
        Assert.Equal(text.Substring(clause.Location.Start, clause.Location.Length),
            $"{subject} {verb} {obj}");
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == "unparsed-sentence");
    }

    [Fact]
    public void ParserHandlesInvertedQuestionsWithForwardLookahead()
    {
        var sentence = Assert.Single(new HIVE.Parser().Parse(Tokenizer.Value.Tokenize("Did she read a book?")).Sentences);
        Assert.True(sentence.Understood);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        Assert.Equal("she", action.Subject?.Text);
        Assert.Equal(new[] { "Did", "read" }, action.Action.Tokens.Select(token => token.Text));
        Assert.Equal("a book", Assert.Single(action.Arguments).Value.Text);
    }

    [Fact]
    public void ParserRetainsIntransitiveAndUnsupportedSentences()
    {
        const string text = "Birds fly. She reads while @ singing.";
        var result = new Parser().Parse(Tokenizer.Value.Tokenize(text));
        var sentences = Assert.Single(result.Document.Paragraphs).Sentences;
        var clause = Assert.IsType<ClauseNode>(sentences[0].Clause);
        Assert.Null(clause.Object);
        Assert.Null(sentences[1].Clause);
        var diagnostic = Assert.Single(result.Diagnostics, item => item.Code == "unparsed-sentence");
        Assert.Equal("She reads while @ singing.", diagnostic.Text);
        Assert.Equal(diagnostic.Text, text.Substring(diagnostic.Location.Start, diagnostic.Location.Length));
        Assert.Equal(text, string.Concat(sentences.SelectMany(sentence => sentence.Tokens).Select(token => token.Text)));
    }

    [Fact]
    public void ParserBuildsPrepositionalPhrasesWithNestedNounPhrases()
    {
        const string text = "She reads a book by the window in the house.";
        var result = new Parser().Parse(Tokenizer.Value.Tokenize(text));
        var clause = Assert.IsType<ClauseNode>(Assert.Single(Assert.Single(result.Document.Paragraphs).Sentences).Clause);
        Assert.Equal("a book", string.Concat(Assert.IsType<NounPhraseNode>(clause.Object).Tokens.Select(token => token.Text)));
        Assert.Collection(clause.Modifiers,
            first =>
            {
                Assert.Equal("by", first.Preposition.Text);
                Assert.Equal("the window", string.Concat(first.Object.Tokens.Select(token => token.Text)));
                Assert.Equal("by the window", text.Substring(first.Location.Start, first.Location.Length));
            },
            second =>
            {
                Assert.Equal("in", second.Preposition.Text);
                Assert.Equal("the house", string.Concat(second.Object.Tokens.Select(token => token.Text)));
                Assert.Equal("in the house", text.Substring(second.Location.Start, second.Location.Length));
            });
        Assert.Equal(text[..^1], text.Substring(clause.Location.Start, clause.Location.Length));
        Assert.DoesNotContain(result.Diagnostics, item => item.Code == "unparsed-sentence");
    }

    [Theory]
    [InlineData("Speakers of these languages are found in the Gambia, in the former Casamance region of Southern Senegal and in Guinea Bissau.", "and", "in", "Guinea Bissau")]
    [InlineData("She reads in the garden or by the window.", "or", "by", "the window")]
    public void AstParsesCoordinatedPrepositionalModifiers(string text, string conjunction, string preposition, string obj)
    {
        var sentence = Assert.Single(new HIVE.Parser().Parse(Tokenizer.Value.Tokenize(text)).Sentences);
        Assert.True(sentence.Understood);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        var modifier = action.Modifiers[^1];
        Assert.Equal(conjunction, modifier.Conjunction?.Text);
        Assert.Equal(preposition, modifier.Preposition.Text);
        Assert.Equal(obj, modifier.Object.Text);
        Assert.Equal($"{conjunction} {preposition} {obj}", text.Substring(modifier.Location.Start, modifier.Location.Length));
        using var json = JsonDocument.Parse(AstJson.Serialize(new HIVE.Parser().Parse(Tokenizer.Value.Tokenize(text))));
        var modifiers = json.RootElement.GetProperty("contents")[0].GetProperty("sentences")[0]
            .GetProperty("nodes")[0].GetProperty("modifiers");
        Assert.Equal(conjunction, modifiers[modifiers.GetArrayLength() - 1].GetProperty("conjunction").GetString());
    }

    [Fact]
    public void AstDistinguishesCoordinatedPredicateWithPrepositionalLeadIn()
    {
        const string text = "He was an early supporter of the Esperanto offshoot Ido and in 1927 published his own project Novial.";
        var sentence = Assert.Single(new HIVE.Parser().Parse(Tokenizer.Value.Tokenize(text)).Sentences);
        Assert.True(sentence.Understood);
        var first = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        Assert.Equal("of", Assert.Single(first.Modifiers).Preposition.Text);
        var next = Assert.Single(first.Coordinations);
        Assert.True(next.SharesSubject);
        Assert.Equal("and", next.Conjunction.Text);
        Assert.Equal("published", next.Statement.Action.Text);
        var leadIn = Assert.Single(next.Statement.LeadIns);
        Assert.Equal("in", leadIn.Phrase?.Preposition.Text);
        Assert.Equal("1927", leadIn.Phrase?.Object.Text);
        Assert.Equal("his own project Novial", Assert.Single(next.Statement.Arguments).Value.Text);
    }

    [Fact]
    public void AstParsesCoordinatedInfinitives()
    {
        const string text = "We called on the manager to meet the team and to review the plan.";
        var sentence = Assert.Single(new HIVE.Parser().Parse(Tokenizer.Value.Tokenize(text)).Sentences);
        Assert.True(sentence.Understood);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        Assert.Collection(action.Infinitives,
            first => { Assert.Equal("to", first.Marker.Text); Assert.Equal("meet", first.Action.Text); Assert.Equal("the team", first.Object?.Text); },
            second =>
            {
                Assert.Equal("and", second.Conjunction?.Text);
                Assert.Equal("to", second.Marker.Text);
                Assert.Equal("review", second.Action.Text);
                Assert.Equal("the plan", second.Object?.Text);
                Assert.Equal("and to review the plan", text.Substring(second.Location.Start, second.Location.Length));
            });
        using var json = JsonDocument.Parse(AstJson.Serialize(new HIVE.Parser().Parse(Tokenizer.Value.Tokenize(text))));
        var infinitives = json.RootElement.GetProperty("contents")[0].GetProperty("sentences")[0]
            .GetProperty("nodes")[0].GetProperty("infinitives");
        Assert.Equal("and", infinitives[1].GetProperty("conjunction").GetString());
        Assert.Equal("to", infinitives[1].GetProperty("marker").GetString());
    }

    [Theory]
    [InlineData("She reads in the garden and in.")]
    [InlineData("She wants to read and to.")]
    public void AstKeepsIncompleteCoordinationsUnparsed(string text)
    {
        var document = new HIVE.Parser().Parse(Tokenizer.Value.Tokenize(text));
        var sentence = Assert.Single(document.Sentences);
        Assert.False(sentence.Understood);
        Assert.Equal(SentenceParseStatus.Partial, sentence.Status);
        Assert.Contains(sentence.Nodes, node => node is UnparsedTextNode);
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == "unparsed-sentence");
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        Assert.Equal("Partial", json.RootElement.GetProperty("contents")[0].GetProperty("sentences")[0].GetProperty("status").GetString());
        Assert.Equal(text, string.Concat(sentence.Tokens.Select(token => token.Text)));
    }

    [Fact]
    public void ParserCanFollowAnIntransitiveVerbWithAPrepositionalPhrase()
    {
        const string text = "She reads in the garden.";
        var result = new Parser().Parse(Tokenizer.Value.Tokenize(text));
        var clause = Assert.IsType<ClauseNode>(Assert.Single(Assert.Single(result.Document.Paragraphs).Sentences).Clause);
        Assert.Null(clause.Object);
        var modifier = Assert.Single(clause.Modifiers);
        Assert.Equal("in", modifier.Preposition.Text);
        Assert.Equal("the garden", string.Concat(modifier.Object.Tokens.Select(token => token.Text)));
        Assert.DoesNotContain(result.Diagnostics, item => item.Code == "unparsed-sentence");
    }

    [Fact]
    public void ParserBuildsBecauseOfModifierWithoutLosingItsMarker()
    {
        const string text = "Birds fly because of rain.";
        var sentence = Assert.Single(new HIVE.Parser().Parse(Tokenizer.Value.Tokenize(text)).Sentences);
        Assert.True(sentence.Understood);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        var modifier = Assert.Single(action.Modifiers);
        Assert.Equal("because", modifier.LeadingMarker?.Text);
        Assert.Equal("of", modifier.Preposition.Text);
        Assert.Equal("rain", modifier.Object.Text);
        Assert.Equal("because of rain", text.Substring(modifier.Location.Start, modifier.Location.Length));
    }

    [Fact]
    public void ParserKeepsIncompleteBecauseOfPhraseUnparsed()
    {
        const string text = "Birds fly because of.";
        var sentence = Assert.Single(new HIVE.Parser().Parse(Tokenizer.Value.Tokenize(text)).Sentences);
        Assert.False(sentence.Understood);
        Assert.Contains(sentence.Nodes, node => node is UnparsedTextNode);
        Assert.Equal(text, string.Concat(sentence.Tokens.Select(token => token.Text)));
    }

    [Fact]
    public void ParserBuildsCoordinatedClauses()
    {
        const string text = "She reads a book and he writes a letter.";
        var result = new Parser().Parse(Tokenizer.Value.Tokenize(text));
        var sentence = Assert.Single(Assert.Single(result.Document.Paragraphs).Sentences);
        Assert.NotNull(sentence.Clause);
        var coordination = Assert.Single(sentence.Coordinations);
        Assert.Equal("and", coordination.Conjunction.Text);
        Assert.Equal("he", string.Concat(coordination.Clause.Subject.Tokens.Select(token => token.Text)));
        Assert.Equal("writes", string.Concat(coordination.Clause.Verb.Tokens.Select(token => token.Text)));
        Assert.Equal("a letter", string.Concat(Assert.IsType<NounPhraseNode>(coordination.Clause.Object).Tokens.Select(token => token.Text)));
        Assert.Equal("and he writes a letter", text.Substring(coordination.Location.Start, coordination.Location.Length));
        Assert.DoesNotContain(result.Diagnostics, item => item.Code == "unparsed-sentence");
    }

    [Fact]
    public void ParserDescendsIntoNestedSubordinateClauses()
    {
        const string text = "She reads because he writes because birds fly.";
        var result = new Parser().Parse(Tokenizer.Value.Tokenize(text));
        var sentence = Assert.Single(Assert.Single(result.Document.Paragraphs).Sentences);
        var clause = Assert.IsType<ClauseNode>(sentence.Clause);
        var first = Assert.IsType<SubordinateClauseNode>(clause.Subordinate);
        var second = Assert.IsType<SubordinateClauseNode>(first.Clause.Subordinate);
        Assert.Equal("because", first.Conjunction.Text);
        Assert.Equal("he", string.Concat(first.Clause.Subject.Tokens.Select(token => token.Text)));
        Assert.Equal("birds", string.Concat(second.Clause.Subject.Tokens.Select(token => token.Text)));
        Assert.Equal("fly", string.Concat(second.Clause.Verb.Tokens.Select(token => token.Text)));
        Assert.Equal("because he writes because birds fly",
            text.Substring(first.Location.Start, first.Location.Length));
        Assert.DoesNotContain(result.Diagnostics, item => item.Code == "unparsed-sentence");
    }

    [Fact]
    public void ParserReportsExcessiveClauseNestingWithoutLosingTokens()
    {
        var text = string.Concat(Enumerable.Repeat("She reads because ", 128)) + "she reads.";
        var result = new Parser().Parse(Tokenizer.Value.Tokenize(text));
        var sentence = Assert.Single(Assert.Single(result.Document.Paragraphs).Sentences);
        Assert.Null(sentence.Clause);
        Assert.Equal(text, string.Concat(sentence.Tokens.Select(token => token.Text)));
        Assert.Contains(result.Diagnostics, item => item.Code == "unparsed-sentence" && item.Text == text);
    }

    [Theory]
    [InlineData("She reads in.")]
    [InlineData("She reads a book and.")]
    [InlineData("She reads because.")]
    public void ParserReportsIncompleteBranches(string text)
    {
        var result = new Parser().Parse(Tokenizer.Value.Tokenize(text));
        var sentence = Assert.Single(Assert.Single(result.Document.Paragraphs).Sentences);
        Assert.Null(sentence.Clause);
        Assert.Empty(sentence.Coordinations);
        Assert.Contains(result.Diagnostics, item => item.Code == "unparsed-sentence" && item.Text == text);
        Assert.Equal(text, string.Concat(sentence.Tokens.Select(token => token.Text)));
    }

    [Fact]
    public void ParserKeepsUnknownProperNounAndItsDiagnostic()
    {
        const string text = "Zogblor reads a book.";
        var result = new Parser().Parse(Tokenizer.Value.Tokenize(text));
        var clause = Assert.IsType<ClauseNode>(Assert.Single(Assert.Single(result.Document.Paragraphs).Sentences).Clause);
        Assert.Equal("Zogblor", Assert.Single(clause.Subject.Tokens).Text);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "unknown-word" && diagnostic.Text == "Zogblor");
    }

    [Fact]
    public void TokenizerRecognizesPerAsPreposition()
    {
        var tokens = Tokenizer.Value.Tokenize("one per week");
        var per = Assert.Single(tokens, token => token.Text == "per");
        Assert.Equal(TokenKind.Word, per.Kind);
        Assert.Contains(per.Words, word => word.Kind == WordKind.Preposition);
    }

    [Theory]
    [InlineData("flibble sleeps.", "flibble")]
    [InlineData("The flibble sleeps.", "The flibble")]
    public void ParserInfersUnknownSubjectFromGrammar(string text, string expectedSubject)
    {
        var document = ParseDocument(text);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(Assert.Single(document.Sentences).Nodes));
        Assert.Equal(expectedSubject, action.Subject!.Text);
        Assert.Equal("flibble", action.Subject.Head!.Text);
        Assert.True(action.Subject.ContainsUnknownWords);
        Assert.True(action.Subject.IsInferred);
        Assert.Equal(SentenceParseStatus.Partial, Assert.Single(document.Sentences).Status);
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == "unknown-word" && diagnostic.Text == "flibble");
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        Assert.True(json.RootElement.GetProperty("contents")[0].GetProperty("sentences")[0]
            .GetProperty("nodes")[0].GetProperty("subject").GetProperty("isInferred").GetBoolean());
        Assert.True(Assert.Single(json.RootElement.GetProperty("entities").EnumerateArray()).GetProperty("isInferred").GetBoolean());
    }

    [Fact]
    public void ParserInfersUnknownObjectAfterDeterminer()
    {
        var document = ParseDocument("She reads the flibble.");
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(Assert.Single(document.Sentences).Nodes));
        var entity = Assert.Single(action.Arguments).Value;
        Assert.Equal("the flibble", entity.Text);
        Assert.Equal("flibble", entity.Head!.Text);
        Assert.True(entity.ContainsUnknownWords);
        Assert.True(entity.IsInferred);
        Assert.Equal(SentenceParseStatus.Partial, Assert.Single(document.Sentences).Status);
    }

    [Fact]
    public void ParserConsidersBareUnknownObjectAndPrepositionalObject()
    {
        var direct = ParseDocument("She reads flibble.");
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(Assert.Single(direct.Sentences).Nodes));
        Assert.True(Assert.Single(action.Arguments).Value.IsInferred);
        Assert.Equal(SentenceParseStatus.Partial, Assert.Single(direct.Sentences).Status);

        var indirect = ParseDocument("She sleeps near flibble.");
        action = Assert.IsType<ActionStatementNode>(Assert.Single(Assert.Single(indirect.Sentences).Nodes));
        Assert.True(Assert.Single(action.Modifiers).Object.IsInferred);
        Assert.Equal(SentenceParseStatus.Partial, Assert.Single(indirect.Sentences).Status);
    }

    [Fact]
    public void ParserKeepsAdverbialNearWithoutPrepositionalObject()
    {
        var sentence = Assert.Single(ParseDocument("She is near.").Sentences);
        Assert.True(sentence.Understood);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        Assert.Contains(action.Adjuncts, adjunct => string.Concat(adjunct.Tokens.Select(token => token.Text)) == "near");
    }

    [Fact]
    public void ParserConsidersMultiwordUnknownSubjectBeforeKnownVerb()
    {
        var document = ParseDocument("flibble blorple sleeps.");
        var sentence = Assert.Single(document.Sentences);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        Assert.Equal("flibble blorple", action.Subject!.Text);
        Assert.True(action.Subject.IsInferred);
        Assert.Equal(SentenceParseStatus.Partial, sentence.Status);
    }

    [Fact]
    public void ParserConsidersUnknownAppositionWithoutConfirmingIt()
    {
        var sentence = Assert.Single(ParseDocument("Mark, flibble.").Sentences);
        var fragment = Assert.IsType<FragmentExpressionNode>(Assert.Single(sentence.Nodes));
        var apposition = Assert.Single(fragment.Appositions);
        Assert.Equal("flibble", apposition.Text);
        Assert.True(apposition.IsInferred);
        Assert.Equal(SentenceParseStatus.Partial, sentence.Status);
    }

    [Fact]
    public void ParserKeepsInferenceFlagWhenKnownNounFollowsUnknown()
    {
        var document = ParseDocument("The flibble mountain sleeps.");
        var sentence = Assert.Single(document.Sentences);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        Assert.Equal("The flibble mountain", action.Subject!.Text);
        Assert.Equal("mountain", action.Subject.Head!.Text);
        Assert.True(action.Subject.IsInferred);
        Assert.Equal(SentenceParseStatus.Partial, sentence.Status);
    }

    [Fact]
    public void ParserKeepsMultiwordUnknownNamesAndMarksUnknownFragmentsInferred()
    {
        var document = ParseDocument("Zogblor Varnell sleeps.");
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(Assert.Single(document.Sentences).Nodes));
        Assert.Equal("Zogblor Varnell", action.Subject!.Text);
        Assert.True(action.Subject.ContainsUnknownWords);
        Assert.False(action.Subject.IsInferred);
        var unsupported = Assert.Single(ParseDocument("flibble.").Sentences);
        var candidate = Assert.IsType<FragmentExpressionNode>(Assert.Single(unsupported.Nodes));
        Assert.True(candidate.Head.IsInferred);
        Assert.Equal(SentenceParseStatus.Partial, unsupported.Status);
        Assert.DoesNotContain(ParseDocument("where sleeps.").Entities, entity => entity.IsInferred);
        Assert.DoesNotContain(ParseDocument("etc.").Entities, entity => entity.IsInferred);
    }

    [Fact]
    public void ParserBuildsFragmentsForHeadingsAndTitles()
    {
        var heading = Assert.Single(Assert.Single(new Parser().Parse(Tokenizer.Value.Tokenize("Introduction.")).Document.Paragraphs).Sentences);
        Assert.Null(heading.Clause);
        Assert.Equal("Introduction", string.Concat(Assert.IsType<FragmentNode>(heading.Fragment).Head.Tokens.Select(token => token.Text)));

        var result = new Parser().Parse(Tokenizer.Value.Tokenize("Reason for discrimination."));
        var fragment = Assert.IsType<FragmentNode>(Assert.Single(Assert.Single(result.Document.Paragraphs).Sentences).Fragment);
        Assert.Equal("Reason", string.Concat(fragment.Head.Tokens.Select(token => token.Text)));
        Assert.Equal("for", Assert.Single(fragment.Modifiers).Preposition.Text);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void ParserRecognizesCommaSeparatedNounListWithoutConjunction()
    {
        const string text = "Cats, dogs, birds.";
        var document = ParseDocument(text);
        var sentence = Assert.Single(document.Sentences);
        var fragment = Assert.IsType<FragmentExpressionNode>(Assert.Single(sentence.Nodes));
        Assert.True(sentence.Understood);
        Assert.Equal("Cats, dogs, birds", fragment.Head.Text);
        Assert.Equal("Cats", fragment.Head.Head!.Text);
        Assert.Equal(new[] { "dogs", "birds" }, fragment.Head.Conjuncts.Select(item => item.Text));
        Assert.Equal("Cats, dogs, birds", text.Substring(fragment.Head.Location.Start, fragment.Head.Location.Length));
        Assert.Null(fragment.Head.Conjunction);
    }

    [Fact]
    public void ParserRecognizesTerminalNounListAsObject()
    {
        var document = ParseDocument("She reads books, papers, journals.");
        var sentence = Assert.Single(document.Sentences);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        var obj = Assert.Single(action.Arguments).Value;
        Assert.True(sentence.Understood);
        Assert.Equal("books, papers, journals", obj.Text);
        Assert.Equal(new[] { "papers", "journals" }, obj.Conjuncts.Select(item => item.Text));
    }

    [Fact]
    public void ParserKeepsTwoItemCommaAppositionSeparate()
    {
        var document = ParseDocument("John, a teacher.");
        var fragment = Assert.IsType<FragmentExpressionNode>(Assert.Single(Assert.Single(document.Sentences).Nodes));
        Assert.Empty(fragment.Head.Conjuncts);
        Assert.Equal("a teacher", Assert.Single(fragment.Appositions).Text);
    }

    [Fact]
    public void ParserPreservesCommaBoundedSubjectRelativeClause()
    {
        const string text = "Mark Stevens, who owns the company, went home.";
        var document = ParseDocument(text);
        var sentence = Assert.Single(document.Sentences);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        Assert.Equal("Mark Stevens", action.Subject!.Text);
        Assert.Equal("went", action.Action.Head!.Text);
        var relative = Assert.Single(action.SubjectClauses);
        Assert.Equal(SubordinateKind.Relative, relative.Kind);
        Assert.Equal("who", relative.Marker.Text);
        Assert.Equal("owns", relative.Statement.Action.Head!.Text);
        Assert.Contains("subjectClauses", AstJson.Serialize(document));
    }

    [Fact]
    public void ParserKeepsTrailingRelativeClauseWithoutResolvingAntecedent()
    {
        var document = ParseDocument("Mark Stevens went home who owns the company.");
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(Assert.Single(document.Sentences).Nodes));
        var relative = Assert.Single(action.Subordinates);
        Assert.Equal(SubordinateKind.Relative, relative.Kind);
        Assert.Equal("who", relative.Statement.Subject!.Text);
    }

    [Fact]
    public void ParserPreservesStandaloneInfinitiveWithoutInventingSubject()
    {
        const string text = "To understand the rights.";
        var document = ParseDocument(text);
        var sentence = Assert.Single(document.Sentences);
        var infinitive = Assert.IsType<InfinitiveExpressionNode>(Assert.Single(sentence.Nodes));
        Assert.Equal(SentenceParseStatus.Partial, sentence.Status);
        Assert.Equal("To", infinitive.Marker.Text);
        Assert.Equal("understand", infinitive.Action.Head!.Text);
        Assert.False(infinitive.Action.IsFinite);
        Assert.Equal(Tense.Unspecified, infinitive.Action.Tense);
        Assert.Equal("the rights", infinitive.Object!.Text);
        Assert.Contains(document.Entities, entity => entity.Text == "the rights");
        Assert.Equal("To understand the rights", text.Substring(infinitive.Location.Start, infinitive.Location.Length));
        Assert.Contains("InfinitiveExpression", AstJson.Serialize(document));
    }

    [Fact]
    public void ParserRetainsUnparsedContinuationOfStandaloneInfinitive()
    {
        const string text = "To understand the rights @ nonsense.";
        var document = ParseDocument(text);
        var sentence = Assert.Single(document.Sentences);
        var infinitive = Assert.IsType<InfinitiveExpressionNode>(sentence.Nodes[0]);
        var unparsed = Assert.IsType<UnparsedTextNode>(sentence.Nodes[1]);
        Assert.Equal(infinitive.Location.End, unparsed.Location.Start);
        Assert.Contains("@ nonsense", text.Substring(unparsed.Location.Start, unparsed.Location.Length));
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == "unparsed-sentence");
    }

    [Fact]
    public void ParserDoesNotTreatPrepositionalToPhraseAsInfinitive()
    {
        var document = ParseDocument("To the garden.");
        Assert.DoesNotContain(document.Sentences.SelectMany(sentence => sentence.Nodes), node => node is InfinitiveExpressionNode);
    }

    [Theory]
    [InlineData("To help the students, she reads.", "help", "the students", "she", "reads")]
    [InlineData("To see the birds, he walks.", "see", "the birds", "he", "walks")]
    public void InfinitiveLeadInRetainsStructureAndEntities(string text, string verb, string obj, string subject, string action)
    {
        var document = ParseDocument(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.Equal(SentenceParseStatus.Understood, sentence.Status);
        var statement = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        Assert.Equal(subject, statement.Subject?.Text);
        Assert.Equal(action, statement.Action.Text);
        var infinitive = Assert.Single(statement.LeadIns).Infinitive;
        Assert.NotNull(infinitive);
        Assert.Equal(verb, infinitive.Action.Text);
        Assert.Equal(obj, infinitive.Object?.Text);
        Assert.Contains(document.Entities, entity => entity.Text == obj);
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        Assert.Contains("\"infinitive\"", json.RootElement.GetRawText());
    }

    [Theory]
    [InlineData("To helped the students, she reads.")]
    [InlineData("To help @, she reads.")]
    public void InvalidInfinitiveLeadInIsNotPromoted(string text)
    {
        var sentence = Assert.Single(ParseDocument(text).Sentences);
        Assert.NotEqual(SentenceParseStatus.Understood, sentence.Status);
    }

    [Fact]
    public void InfinitiveLeadInKeepsCompoundPrepositionAndItsEntity()
    {
        const string text = "To come out of this situation, birds fly.";
        var document = ParseDocument(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.Equal(SentenceParseStatus.Understood, sentence.Status);
        var statement = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        var infinitive = Assert.Single(statement.LeadIns).Infinitive;
        Assert.NotNull(infinitive);
        Assert.Equal("come", infinitive.Action.Text);
        var modifier = Assert.Single(infinitive.Modifiers);
        Assert.Equal("out", modifier.LeadingMarker?.Text);
        Assert.Equal("of", modifier.Preposition.Text);
        Assert.Equal("this situation", modifier.Object.Text);
        Assert.Contains(document.Entities, entity => entity.Text == "this situation");
    }

    [Fact]
    public void ParserRetainsRecoveredStandaloneInfinitiveAfterSemicolon()
    {
        var document = ParseDocument("She reads while @; to understand the rights.");
        var sentence = Assert.Single(document.Sentences);
        Assert.Contains(sentence.Nodes, node => node is UnparsedTextNode);
        Assert.Contains(sentence.Nodes, node => node is InfinitiveExpressionNode infinitive && infinitive.Object?.Text == "the rights");
    }

    [Fact]
    public void ParserBuildsLeadInsAndSubjectModifiers()
    {
        var result = new Parser().Parse(Tokenizer.Value.Tokenize("In the garden, the children played."));
        var clause = Assert.IsType<ClauseNode>(Assert.Single(Assert.Single(result.Document.Paragraphs).Sentences).Clause);
        Assert.Equal("In the garden", string.Concat(Assert.Single(clause.LeadIns).Tokens.Select(token => token.Text)));
        Assert.Equal("the children", string.Concat(clause.Subject.Tokens.Select(token => token.Text)));

        result = new Parser().Parse(Tokenizer.Value.Tokenize("The cat in the garden sleeps."));
        clause = Assert.IsType<ClauseNode>(Assert.Single(Assert.Single(result.Document.Paragraphs).Sentences).Clause);
        Assert.Equal("in", Assert.Single(clause.Subject.Modifiers).Preposition.Text);
    }

    [Fact]
    public void ParserAssignsGrammaticalRolesAndNounPhraseHeads()
    {
        var result = new Parser().Parse(Tokenizer.Value.Tokenize("The large red car in the garden was the focus."));
        var sentence = Assert.Single(Assert.Single(result.Document.Paragraphs).Sentences);
        var clause = Assert.IsType<ClauseNode>(sentence.Clause);
        Assert.Equal("car", clause.Subject.Head?.Text);
        Assert.Equal(["The"], clause.Subject.Determiners.Select(t => t.Text));
        Assert.Equal(["large", "red"], clause.Subject.Adjectives.Select(t => t.Text));
        Assert.Equal(GrammaticalRole.SubjectComplement, Assert.Single(clause.Arguments).Role);

        result = new Parser().Parse(Tokenizer.Value.Tokenize("The employee gave the manager a report."));
        clause = Assert.IsType<ClauseNode>(Assert.Single(Assert.Single(result.Document.Paragraphs).Sentences).Clause);
        Assert.Equal("manager", clause.IndirectObject?.Head?.Text);
        Assert.Equal("report", clause.DirectObject?.Head?.Text);
    }

    private static DocumentNode ParseDocument(string text) => new HIVE.Parser().Parse(Tokenizer.Value.Tokenize(text));

    private static ActionStatementNode Action(string text) =>
        Assert.IsType<ActionStatementNode>(Assert.Single(Assert.Single(ParseDocument(text).Sentences).Nodes));

    [Fact]
    public void AstBuildsOneActionWithSubjectAndPrepositionalModifier()
    {
        var action = Action("Birds fly over the quiet lake.");
        Assert.Equal("Birds", action.Subject?.Text);
        Assert.Equal("fly", action.Action.Text);
        Assert.Equal("fly", action.Action.Head?.Text);
        var modifier = Assert.Single(action.Modifiers);
        Assert.Equal("over", modifier.Preposition.Text);
        Assert.Equal("the quiet lake", modifier.Object.Text);
        Assert.Equal("lake", modifier.Object.Head?.Text);
        Assert.Equal("the", Assert.Single(modifier.Object.Determiners).Text);
        Assert.Equal("quiet", Assert.Single(modifier.Object.Descriptors).Text);
    }

    [Theory]
    [InlineData("However, he sleeps.", "However", "he", "sleeps")]
    [InlineData("However, he must also have broad understanding of society and relationships.", "However", "he", "have")]
    [InlineData("Consequently, birds fly.", "Consequently", "birds", "fly")]
    public void CommaDelimitedInitialAdverbsDoNotBecomeNominalFragments(string text, string leadIn, string subject, string verb)
    {
        var sentence = Assert.Single(ParseDocument(text).Sentences);
        Assert.True(sentence.Understood);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        Assert.Equal(subject, action.Subject?.Text);
        Assert.Equal(verb, action.Action.Head?.Text);
        Assert.Equal(leadIn, TokenText.Visible(Assert.Single(action.LeadIns).Tokens));
    }

    [Theory]
    [InlineData("The graduating student must have knowledge and skills in the area of his study.", "The graduating student", "have")]
    [InlineData("The graduating students work.", "The graduating students", "work")]
    [InlineData("The retired teacher sleeps.", "The retired teacher", "sleeps")]
    public void ParticipialSubjectModifiersPreserveTheHeadAndPredicate(string text, string subject, string verb)
    {
        var sentence = Assert.Single(ParseDocument(text).Sentences);
        Assert.True(sentence.Understood);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        Assert.Equal(subject, action.Subject?.Text);
        Assert.Equal(verb, action.Action.Head?.Text);
        Assert.Contains(action.Subject!.Descriptors, token => token.Text is "graduating" or "retired");
    }

    [Theory]
    [InlineData("Birds & cats sleep.", "Birds", "cats", "sleep")]
    [InlineData("Alice & Bob work.", "Alice", "Bob", "work")]
    public void AmpersandBetweenNounPhrasesIsPreservedAsCoordination(string text, string subject, string conjunct, string verb)
    {
        var sentence = Assert.Single(ParseDocument(text).Sentences);
        Assert.True(sentence.Understood);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        Assert.Equal(subject, action.Subject?.Head?.Text);
        Assert.Equal("&", action.Subject?.Conjunction?.Text);
        Assert.Equal(conjunct, Assert.Single(action.Subject!.Conjuncts).Head?.Text);
        Assert.Equal(verb, action.Action.Head?.Text);
    }

    [Fact]
    public void AmpersandWithoutASecondNounPhraseIsNotSilentlySkipped()
    {
        var sentence = Assert.Single(ParseDocument("Birds & @ cats sleep.").Sentences);
        Assert.False(sentence.Understood);
        Assert.Contains(sentence.Nodes, node => node is UnparsedTextNode);
    }

    [Theory]
    [InlineData("It is important to help them adjust to the new environment.", "them", "adjust", "the new environment")]
    [InlineData("It is important to help us learn about birds.", "us", "learn", "birds")]
    public void HelpInfinitiveConnectsItsObjectToTheBareComplement(string text, string controller, string verb, string modifierObject)
    {
        var document = ParseDocument(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.True(sentence.Understood);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        var help = Assert.Single(action.Infinitives);
        Assert.Equal("help", help.Action.Head?.Text);
        var bare = Assert.IsType<BareInfinitiveExpressionNode>(help.BareComplement);
        Assert.Same(help.Object, bare.Controller);
        Assert.Equal(controller, bare.Controller.Text);
        Assert.Equal(verb, bare.Action.Head?.Text);
        Assert.False(bare.Action.IsFinite);
        Assert.Equal(modifierObject, Assert.Single(bare.Modifiers).Object.Text);
        Assert.Equal(1, document.Entities.Count(entity => entity.Text == controller));
        Assert.Contains(document.Entities, entity => entity.Text == modifierObject);
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        var complement = json.RootElement.GetProperty("contents")[0].GetProperty("sentences")[0]
            .GetProperty("nodes")[0].GetProperty("infinitives")[0].GetProperty("bareComplement");
        Assert.Equal(bare.Controller.MentionId, complement.GetProperty("controller").GetProperty("mentionId").GetInt32());
        Assert.Equal(verb, complement.GetProperty("action").GetProperty("head").GetString());
    }

    [Fact]
    public void InflectedVerbAfterHelpIsNotInventedAsBareInfinitive()
    {
        var sentence = Assert.Single(ParseDocument("It is important to help them adjusts.").Sentences);
        Assert.False(sentence.Understood);
        var action = Assert.IsType<ActionStatementNode>(sentence.Nodes[0]);
        Assert.Null(Assert.Single(action.Infinitives).BareComplement);
        Assert.Contains(sentence.Nodes, node => node is UnparsedTextNode);
    }

    [Fact]
    public void AmbiguousBareVerbAfterHelpIsNotAbsorbedIntoItsObject()
    {
        var sentence = Assert.Single(ParseDocument("It is important to help them sleep.").Sentences);
        Assert.True(sentence.Understood);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        var help = Assert.Single(action.Infinitives);
        Assert.Equal("them", help.Object?.Text);
        Assert.Equal("sleep", help.BareComplement?.Action.Head?.Text);
    }

    [Fact]
    public void BareInfinitiveSurvivesGrammarCompatibilityPath()
    {
        var tokens = Tokenizer.Value.Tokenize("It is important to help them adjust to the new environment.");
        var document = new HIVE.Parser().Parse(new Parser().Parse(tokens));
        var sentence = Assert.Single(document.Sentences);
        Assert.True(sentence.Understood);
        var help = Assert.Single(Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes)).Infinitives);
        Assert.Same(help.Object, Assert.IsType<BareInfinitiveExpressionNode>(help.BareComplement).Controller);
    }

    [Fact]
    public void AstPreservesArgumentRolesAndUnclassifiedPronouns()
    {
        var action = Action("The employee gave the manager a report.");
        Assert.Equal("The employee", action.Subject?.Text);
        Assert.Collection(action.Arguments,
            argument => { Assert.Equal(ArgumentRole.IndirectObject, argument.Role); Assert.Equal("the manager", argument.Value.Text); },
            argument => { Assert.Equal(ArgumentRole.DirectObject, argument.Role); Assert.Equal("a report", argument.Value.Text); });
        Assert.Equal("He", Action("He sat.").Subject?.Text);
    }

    [Fact]
    public void AstKeepsActionProperties()
    {
        var negated = Action("John might not enter the room.").Action;
        Assert.True(negated.IsNegated);
        Assert.Equal(Modality.Possibility, negated.Modality);
        Assert.Equal(Certainty.Possible, negated.Certainty);
        Assert.Equal(Tense.Future, Action("John will enter the room.").Action.Tense);
        Assert.Equal(Voice.Passive, Action("The car was bought by John.").Action.Voice);
    }

    [Fact]
    public void AstNestsSubordinateAndCoordinatedActions()
    {
        var because = Action("John left because the car broke.");
        var subordinate = Assert.Single(because.Subordinates);
        Assert.Equal("because", subordinate.Marker.Text);
        Assert.Equal("broke", subordinate.Statement.Action.Text);
        Assert.Equal("the car", subordinate.Statement.Subject?.Text);

        var coordinated = Action("John smiled and waved.");
        var next = Assert.Single(coordinated.Coordinations);
        Assert.True(next.SharesSubject);
        Assert.Null(next.Statement.Subject);
        Assert.Equal("waved", next.Statement.Action.Text);
    }

    [Fact]
    public void ParserKeepsSharedSubjectForCoordinatedAuxiliaryVerb()
    {
        const string text = "They are comparatively simpler and have shorter duration.";
        var sentence = Assert.Single(ParseDocument(text).Sentences);
        Assert.True(sentence.Understood);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        var coordination = Assert.Single(action.Coordinations);
        Assert.True(coordination.SharesSubject);
        Assert.Equal("have", coordination.Statement.Action.Text);
        Assert.Equal("shorter duration", Assert.Single(coordination.Statement.Arguments).Value.Text);
    }

    [Fact]
    public void AstJsonSerializesNestedActionInsteadOfFlatGraph()
    {
        using var json = JsonDocument.Parse(AstJson.Serialize(ParseDocument("Birds fly over the quiet lake.")));
        var sentence = json.RootElement.GetProperty("contents")[0].GetProperty("sentences")[0];
        var action = Assert.Single(sentence.GetProperty("nodes").EnumerateArray());
        Assert.Equal("ActionStatement", action.GetProperty("type").GetString());
        Assert.Equal("Birds", action.GetProperty("subject").GetProperty("text").GetString());
        Assert.Equal("fly", action.GetProperty("action").GetProperty("text").GetString());
        var modifier = Assert.Single(action.GetProperty("modifiers").EnumerateArray());
        Assert.Equal("over", modifier.GetProperty("preposition").GetString());
        Assert.Equal("the quiet lake", modifier.GetProperty("object").GetProperty("text").GetString());
        Assert.Equal("quiet", modifier.GetProperty("object").GetProperty("descriptors")[0].GetString());
        Assert.False(action.TryGetProperty("connections", out _));
        Assert.False(sentence.TryGetProperty("tokens", out _));
    }

    [Fact]
    public void AstPreservesTokensAcrossParagraphsAndUnsupportedSentences()
    {
        const string text = "  John entered the room. He sat.\r\n\r\nShe reads in.\t";
        var document = ParseDocument(text);
        Assert.Equal(2, document.Paragraphs.Count);
        var sentences = document.Sentences.ToArray();
        Assert.Equal(3, sentences.Length);
        Assert.False(sentences[2].Understood);
        Assert.False(sentences[2].Understood);
        var remainder = Assert.IsType<UnparsedTextNode>(sentences[2].Nodes[^1]);
        Assert.Equal(" in.\t", text.Substring(remainder.Location.Start, remainder.Location.Length));
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == "unparsed-sentence");
        Assert.Equal(text, string.Concat(sentences.SelectMany(sentence => sentence.Tokens).Select(token => token.Text)));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \t\r\n")]
    [InlineData("# Notes\n\n`not prose` and $x + y$.\n")]
    public void AstPreservesMarkdownAndEmptyInput(string text)
    {
        var tokens = new MarkdownTokenizer(Tokenizer.Value).Tokenize(text).Tokens;
        var document = new HIVE.Parser().Parse(tokens);
        var retained = document.Sentences.SelectMany(sentence => sentence.Tokens).ToArray();
        Assert.Equal(text, string.Concat(retained.Select(token => token.Text)));
        Assert.Equal(tokens, retained);
        if (text.Contains("`not prose`"))
            Assert.Contains(retained, token => token.Kind == TokenKind.Opaque && token.Text == "`not prose`");
    }

    [Fact]
    public void AstJsonIncludesOptionalLocationsAndLexicalAlternatives()
    {
        using var json = JsonDocument.Parse(AstJson.Serialize(ParseDocument("John sat."),
            new AstJsonOptions(IncludeLocations: true, IncludeWords: true)));
        var sentence = json.RootElement.GetProperty("contents")[0].GetProperty("sentences")[0];
        Assert.Equal(0, sentence.GetProperty("location").GetProperty("start").GetInt32());
        var token = Assert.Single(sentence.GetProperty("tokens").EnumerateArray(), item =>
            item.GetProperty("text").GetString() == "sat");
        Assert.True(token.GetProperty("words").GetArrayLength() > 0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AstJsonSerializesDeeplyNestedStatements(bool indented)
    {
        var text = string.Concat(Enumerable.Repeat("She reads because ", 25)) + "she reads.";
        var document = ParseDocument(text);
        Assert.True(Assert.Single(document.Sentences).Understood);
        using var json = JsonDocument.Parse(AstJson.Serialize(document, indented: indented),
            new JsonDocumentOptions { MaxDepth = 1024 });
        Assert.Equal(text, json.RootElement.GetProperty("text").GetString());
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void DocumentBuildsNestedSectionsAndBlocks(string newline)
    {
        var text = string.Join(newline, new[]
        {
            "Before the heading.", "", "# First", "", "Birds fly.", "", "## Child", "",
            "```csharp", "int answer = 42;", "```", "", "| Name | Value |", "| --- | --- |", "| x | 1 |", "",
            "![Diagram](image.png)", "", "# Second", "", "Cats sleep.", ""
        });
        var tokenization = new MarkdownTokenizer(Tokenizer.Value).Tokenize(text);
        var document = new HIVE.Parser().Parse(tokenization);
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
        Assert.Collection(document.Contents,
            node => Assert.IsType<ParagraphNode>(node),
            node =>
            {
                var section = Assert.IsType<SectionNode>(node);
                Assert.Equal("First", section.Heading.Text);
                Assert.Equal(1, section.Heading.Level);
                Assert.Equal(text.IndexOf("# Second", StringComparison.Ordinal), section.Location.End);
                Assert.IsType<ParagraphNode>(section.Contents[0]);
                var child = Assert.IsType<SectionNode>(section.Contents[1]);
                Assert.Equal("Child", child.Heading.Text);
                Assert.Contains(child.Contents, item => item is CodeBlockNode code && code.Info == "csharp");
                Assert.Contains(child.Contents, item => item is TableBlockNode);
                Assert.Contains(child.Contents, item => item is ImageBlockNode image && image.Destination == "image.png");
            },
            node => Assert.Equal("Second", Assert.IsType<SectionNode>(node).Heading.Text));
        Assert.DoesNotContain(document.Diagnostics, diagnostic => diagnostic.Text == "csharp");
        using var json = JsonDocument.Parse(AstJson.Serialize(document, new AstJsonOptions(IncludeLocations: true)));
        Assert.Equal("Section", json.RootElement.GetProperty("contents")[1].GetProperty("type").GetString());
    }

    [Theory]
    [InlineData("2024-12-31", 2024, 12, 31)]
    [InlineData("March 15, 2024", 2024, 3, 15)]
    [InlineData("15 March 2024", 2024, 3, 15)]
    [InlineData("15 Sept 2024", 2024, 9, 15)]
    [InlineData("31/12/2024", 2024, 12, 31)]
    public void LiteralParserRecognizesUnambiguousDates(string text, int year, int month, int day)
    {
        var sentence = Assert.Single(ParseDocument(text).Sentences);
        var date = Assert.IsType<DateLiteralNode>(Assert.Single(sentence.Literals));
        Assert.Equal(new DateOnly(year, month, day), date.Value);
        Assert.Equal(text, date.Text);
        Assert.Equal(text, sentence.Text.Substring(date.Location.Start - sentence.Location.Start, date.Location.Length));
    }

    [Fact]
    public void LiteralParserKeepsAmbiguousDatesWithoutGuessing()
    {
        var date = Assert.IsType<DateLiteralNode>(Assert.Single(Assert.Single(ParseDocument("03/04/2024").Sentences).Literals));
        Assert.Null(date.Value);
        Assert.Equal(new[] { new DateOnly(2024, 3, 4), new DateOnly(2024, 4, 3) }, date.Candidates);
    }

    [Theory]
    [InlineData("-12.5 °C", -12.5, TemperatureUnit.Celsius)]
    [InlineData("32 degrees Fahrenheit", 32, TemperatureUnit.Fahrenheit)]
    [InlineData("273.15 °K", 273.15, TemperatureUnit.Kelvin)]
    [InlineData("273.15 K", 273.15, TemperatureUnit.Kelvin)]
    public void LiteralParserRecognizesTemperatures(string text, double value, TemperatureUnit unit)
    {
        var literal = Assert.IsType<TemperatureLiteralNode>(Assert.Single(Assert.Single(ParseDocument(text).Sentences).Literals));
        Assert.Equal((decimal)value, literal.Value);
        Assert.Equal(unit, literal.Unit);
        Assert.Equal(text, literal.Text);
    }

    [Theory]
    [InlineData("-1,234.50", -1234.5)]
    [InlineData("6.02e2", 602)]
    [InlineData(".5", 0.5)]
    public void LiteralParserRecognizesNumberFormats(string text, double value)
    {
        var literal = Assert.IsType<NumberLiteralNode>(Assert.Single(Assert.Single(ParseDocument(text).Sentences).Literals));
        Assert.Equal((decimal)value, literal.Value);
        Assert.Equal(text, literal.Text);
    }

    [Theory]
    [InlineData("10%", 10)]
    [InlineData("-12.5 %", -12.5)]
    [InlineData("125%", 125)]
    public void LiteralParserPreservesPercentageUnit(string text, double value)
    {
        var document = ParseDocument(text);
        var literal = Assert.IsType<PercentageLiteralNode>(Assert.Single(Assert.Single(document.Sentences).Literals));
        Assert.Equal((decimal)value, literal.Value);
        Assert.Equal(text, literal.Text);
        Assert.Equal(text, document.Text.Substring(literal.Location.Start, literal.Location.Length));
        using var json = JsonDocument.Parse(AstJson.Serialize(document, new AstJsonOptions(IncludeLocations: true)));
        Assert.Contains("PercentageLiteral", json.RootElement.GetRawText());
    }

    [Theory]
    [InlineData("CO-1")]
    [InlineData("SCD-44F4-9180-05C756DE1186")]
    [InlineData("F3242986-ESCD-44F4-9180-05C756DE1186")]
    public void LiteralParserRecognizesStructuredIdentifiers(string text)
    {
        var document = ParseDocument(text);
        var literal = Assert.Single(document.Sentences.SelectMany(sentence => sentence.Literals).OfType<IdentifierLiteralNode>());
        Assert.Equal(text, literal.Text);
        Assert.Equal(text, document.Text.Substring(literal.Location.Start, literal.Location.Length));
        Assert.Contains("IdentifierLiteral", AstJson.Serialize(document));
    }

    [Theory]
    [InlineData("2024-12-31")]
    [InlineData("well-known")]
    [InlineData("word-2")]
    public void LiteralParserDoesNotTreatOrdinaryHyphenationAsIdentifier(string text)
    {
        Assert.DoesNotContain(ParseDocument(text).Sentences.SelectMany(sentence => sentence.Literals), literal => literal is IdentifierLiteralNode);
    }

    [Theory]
    [InlineData("\"Mechanical Vibrations\"", "Mechanical Vibrations")]
    [InlineData("\u201cCO-1\u201d", "CO-1")]
    [InlineData("\"\"", "")]
    public void LiteralParserPreservesBalancedQuotedText(string text, string content)
    {
        var literals = LiteralParser.Parse(Tokenizer.Value.Tokenize(text));
        var quoted = Assert.Single(literals.OfType<QuotedTextLiteralNode>());
        Assert.Equal(text, quoted.Text);
        Assert.Equal(content, quoted.Content);
        Assert.Equal(text, text.Substring(quoted.Location.Start, quoted.Location.Length));
        if (content == "CO-1") Assert.Contains(literals, item => item is IdentifierLiteralNode identifier && identifier.Text == content);
    }

    [Theory]
    [InlineData("\"unfinished")]
    [InlineData("\\\"escaped\\\"")]
    [InlineData("\"one\ntwo\"")]
    public void LiteralParserDoesNotInventMissingQuotationBoundaries(string text)
    {
        Assert.DoesNotContain(LiteralParser.Parse(Tokenizer.Value.Tokenize(text)), literal => literal is QuotedTextLiteralNode);
    }

    [Theory]
    [InlineData("20 to 30", typeof(NumberLiteralNode))]
    [InlineData("08:00 am to 10:00 am", typeof(TimeLiteralNode))]
    [InlineData("15/12/2022 to 20/12/2022", typeof(DateLiteralNode))]
    [InlineData("5% to 10%", typeof(PercentageLiteralNode))]
    public void LiteralParserComposesExplicitRanges(string text, Type endpointType)
    {
        var literals = LiteralParser.Parse(Tokenizer.Value.Tokenize(text));
        var range = Assert.Single(literals.OfType<LiteralRangeNode>());
        Assert.Equal(text, range.Text);
        Assert.IsType(endpointType, range.From);
        Assert.IsType(endpointType, range.To);
        Assert.Contains(literals, item => ReferenceEquals(item, range.From));
        Assert.Contains(literals, item => ReferenceEquals(item, range.To));
        Assert.Equal(text, text.Substring(range.Location.Start, range.Location.Length));
    }

    [Theory]
    [InlineData("20-30")]
    [InlineData("20 to 10%")]
    [InlineData("20\nto 30")]
    [InlineData("20 to about 30")]
    public void LiteralParserAvoidsAmbiguousOrMixedRanges(string text)
    {
        Assert.DoesNotContain(LiteralParser.Parse(Tokenizer.Value.Tokenize(text)), literal => literal is LiteralRangeNode);
    }

    [Fact]
    public void LiteralRangeKeepsAmbiguousDateCandidates()
    {
        var range = Assert.Single(LiteralParser.Parse(Tokenizer.Value.Tokenize("03/04/2024 to 05/06/2024")).OfType<LiteralRangeNode>());
        Assert.Null(Assert.IsType<DateLiteralNode>(range.From).Value);
        Assert.Null(Assert.IsType<DateLiteralNode>(range.To).Value);
        Assert.Equal(2, Assert.IsType<DateLiteralNode>(range.From).Candidates.Count);
        Assert.Equal(2, Assert.IsType<DateLiteralNode>(range.To).Candidates.Count);
    }

    [Fact]
    public void DocumentPreservesQuotedIdentifierAndItsSourceInTableCell()
    {
        const string text = "| Outcome |\n| --- |\n| \"CO-1\" |\n";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var literals = document.Sentences.SelectMany(sentence => sentence.Literals).ToArray();
        var quote = Assert.Single(literals.OfType<QuotedTextLiteralNode>());
        var identifier = Assert.Single(literals.OfType<IdentifierLiteralNode>());
        Assert.Equal("\"CO-1\"", text.Substring(quote.Location.Start, quote.Location.Length));
        Assert.Equal("CO-1", text.Substring(identifier.Location.Start, identifier.Location.Length));
        var json = AstJson.Serialize(document);
        Assert.Contains("QuotedTextLiteral", json);
        Assert.Contains("IdentifierLiteral", json);
    }

    [Theory]
    [InlineData("10:30 AM", 10, 30)]
    [InlineData("12:00 am", 0, 0)]
    [InlineData("12:15 PM", 12, 15)]
    [InlineData("1:05pm", 13, 5)]
    public void LiteralParserRecognizesTwelveHourTimes(string text, int hour, int minute)
    {
        var document = ParseDocument(text);
        var literal = Assert.IsType<TimeLiteralNode>(Assert.Single(Assert.Single(document.Sentences).Literals));
        Assert.Equal(new TimeOnly(hour, minute), literal.Value);
        Assert.Equal(text, document.Text.Substring(literal.Location.Start, literal.Location.Length));
        Assert.Contains("TimeLiteral", AstJson.Serialize(document));
    }

    [Theory]
    [InlineData("13:30 AM")]
    [InlineData("10:60 PM")]
    [InlineData("10:30")]
    [InlineData("10:30 AMX")]
    [InlineData("1:10:30 AM")]
    public void LiteralParserDoesNotGuessInvalidOrUnmarkedTimes(string text)
    {
        var literals = ParseDocument(text).Sentences.SelectMany(sentence => sentence.Literals);
        Assert.DoesNotContain(literals, literal => literal is TimeLiteralNode);
    }

    [Theory]
    [InlineData("item2024-12-31suffix")]
    [InlineData("model123")]
    public void LiteralParserDoesNotTreatEmbeddedIdentifierDigitsAsLiterals(string text)
    {
        var literals = Assert.Single(ParseDocument(text).Sentences).Literals;
        Assert.DoesNotContain(literals, node => node is DateLiteralNode);
        Assert.DoesNotContain(literals, node => node.Location.Start == text.IndexOf('2') && node.Text == "2024");
        Assert.DoesNotContain(literals, node => node.Text == "123");
    }

    [Fact]
    public void LiteralParserDoesNotReadOpaqueMarkdown()
    {
        const string text = "The value is 5, not `2024-12-31` or $20°C$.";
        var tokenization = new MarkdownTokenizer(Tokenizer.Value).Tokenize(text);
        var document = new HIVE.Parser().Parse(tokenization);
        var literals = document.Sentences.SelectMany(sentence => sentence.Literals).ToArray();
        Assert.Equal(5, Assert.IsType<NumberLiteralNode>(Assert.Single(literals)).Value);
    }

    [Fact]
    public void AstKeepsParsedPrefixAndUnparsedContinuation()
    {
        const string text = "She reads while @ singing.";
        var document = ParseDocument(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.False(sentence.Understood);
        Assert.Collection(sentence.Nodes,
            node =>
            {
                var action = Assert.IsType<ActionStatementNode>(node);
                Assert.Equal("She", action.Subject?.Text);
                Assert.Equal("reads", action.Action.Text);
            },
            node =>
            {
                var remainder = Assert.IsType<UnparsedTextNode>(node);
                Assert.Equal(" while @ singing.", text.Substring(remainder.Location.Start, remainder.Location.Length));
            });
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == "unparsed-sentence");
    }

    [Fact]
    public void AstKeepsCompletedCoordinationsBeforeAnUnparsedContinuation()
    {
        const string text = "She reads and he writes while @ singing.";
        var sentence = Assert.Single(ParseDocument(text).Sentences);
        Assert.False(sentence.Understood);
        Assert.IsType<ActionStatementNode>(sentence.Nodes[0]);
        var coordination = Assert.IsType<CoordinatedActionNode>(sentence.Nodes[1]);
        Assert.Equal("writes", coordination.Statement.Action.Text);
        var remainder = Assert.IsType<UnparsedTextNode>(sentence.Nodes[2]);
        Assert.Equal(" while @ singing.", text.Substring(remainder.Location.Start, remainder.Location.Length));
    }

    [Fact]
    public void ParserRecoversAfterAnUnparsedClauseAtASemicolon()
    {
        const string text = "She reads while @ singing; birds fly.";
        var sentence = Assert.Single(ParseDocument(text).Sentences);
        Assert.False(sentence.Understood);
        Assert.Collection(sentence.Nodes,
            node => Assert.Equal("reads", Assert.IsType<ActionStatementNode>(node).Action.Text),
            node => Assert.Equal(" while @ singing;", text.Substring(node.Location.Start, node.Location.Length)),
            node => Assert.Equal("fly", Assert.IsType<ActionStatementNode>(node).Action.Text));
        Assert.Equal(text, string.Concat(sentence.Tokens.Select(token => token.Text)));
    }

    [Fact]
    public void ParserRecoversSeveralClausesWithoutSplittingQuotedSemicolons()
    {
        const string text = "She reads while @ singing; birds fly; dogs run.";
        var sentence = Assert.Single(ParseDocument(text).Sentences);
        Assert.False(sentence.Understood);
        Assert.Equal(new[] { "reads", "fly", "run" }, sentence.Nodes.OfType<ActionStatementNode>().Select(node => node.Action.Text));
        Assert.Equal(text, string.Concat(sentence.Tokens.Select(token => token.Text)));

        const string quoted = "She reads while @ singing \"a; b\".";
        sentence = Assert.Single(ParseDocument(quoted).Sentences);
        Assert.Single(sentence.Nodes.OfType<UnparsedTextNode>());
    }

    [Theory]
    [InlineData("She reads while singing.", "while")]
    [InlineData("She reads when singing.", "when")]
    public void ParserBuildsReducedAdverbialClausesWithSharedSubject(string text, string marker)
    {
        var sentence = Assert.Single(ParseDocument(text).Sentences);
        Assert.True(sentence.Understood);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        var subordinate = Assert.Single(action.Subordinates);
        Assert.Equal(marker, subordinate.Marker.Text);
        Assert.True(subordinate.SharesSubject);
        Assert.Null(subordinate.Statement.Subject);
        Assert.Equal("singing", subordinate.Statement.Action.Text);
        Assert.Equal(text, string.Concat(sentence.Tokens.Select(token => token.Text)));
    }

    [Fact]
    public void AstPreservesPartialAnalysisOfCorpusSentence()
    {
        const string text = "psychologists have examined the mental processes that underpin conscious and unconscious biases;";
        var sentence = Assert.Single(ParseDocument(text).Sentences);
        Assert.False(sentence.Understood);
        var action = Assert.IsType<ActionStatementNode>(sentence.Nodes[0]);
        Assert.Equal("psychologists", action.Subject?.Text);
        Assert.Equal("have examined", action.Action.Text);
        var remainder = Assert.IsType<UnparsedTextNode>(sentence.Nodes[^1]);
        Assert.True(remainder.Location.Length > 0);
        Assert.Equal(text, sentence.Text);
    }

    [Fact]
    public void DocumentCapturesInlineReferencesWithoutInterpretingCode()
    {
        const string text = "Read [the paper](https://example.test) [@book] and [1 - 3] and `[@not-a-citation]` with $x+1$.";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        Assert.Contains(document.Inlines, inline => inline.Kind == MarkdownInlineKind.Link && inline.Destination == "https://example.test");
        Assert.Equal(2, document.Inlines.Count(inline => inline.Kind == MarkdownInlineKind.Citation));
        Assert.Empty(document.Sentences.SelectMany(sentence => sentence.Literals));
        Assert.Contains(document.Inlines, inline => inline.Kind == MarkdownInlineKind.Code);
        Assert.Contains(document.Inlines, inline => inline.Kind == MarkdownInlineKind.Math);
        Assert.All(document.Inlines, inline => Assert.NotEmpty(text.Substring(inline.Location.Start, inline.Location.Length)));
        Assert.Contains(document.Sentences.SelectMany(sentence => sentence.Inlines), inline => inline.Kind == MarkdownInlineKind.Link);
    }

    [Fact]
    public void DocumentKeepsSetextHeadingsAndMathBlocks()
    {
        const string text = "Title\n=====\n\n$$\nx + y\n$$\n";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var section = Assert.IsType<SectionNode>(Assert.Single(document.Contents));
        Assert.Equal("Title", section.Heading.Text);
        var math = Assert.IsType<MathBlockNode>(Assert.Single(section.Contents));
        Assert.Contains("x + y", math.Text);
        Assert.Equal(math.Text, text.Substring(math.Location.Start, math.Location.Length));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void DocumentMapsMarkdownTableRowsCellsAndAlignment(string newline)
    {
        var text = string.Join(newline, ["| Name | Value |", "| :--- | ---: |", "| A\\|B | **2** |", "| C | $x^2$ |", ""]);
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var table = Assert.IsType<TableBlockNode>(Assert.Single(document.Contents));
        Assert.Equal(text.TrimEnd('\r', '\n'), table.Text.TrimEnd('\r', '\n'));
        Assert.Equal(2, table.Header?.Cells.Count);
        Assert.Equal("Name", table.Header?.Cells[0].Markdown.Trim());
        Assert.Equal(2, table.Rows.Count);
        Assert.Contains("A", table.Rows[0].Cells[0].Markdown);
        Assert.Contains("B", table.Rows[0].Cells[0].Markdown);
        Assert.Contains("2", table.Rows[0].Cells[1].Markdown);
        Assert.Equal(["Left", "Right"], table.Alignments);
        Assert.NotNull(table.Rows[1].Cells[1].Location);
        Assert.Contains(document.Inlines, inline => inline.Kind == MarkdownInlineKind.Math && inline.Math is not null);
        var cellMath = Assert.Single(table.Rows[1].Cells[1].Math);
        Assert.Equal("x^2", cellMath.Source);
        Assert.Equal("x^2", text.Substring(cellMath.Location.Start, cellMath.Location.Length));
        using var json = JsonDocument.Parse(AstJson.Serialize(document, new AstJsonOptions(IncludeLocations: true)));
        var tableJson = json.RootElement.GetProperty("contents")[0];
        Assert.Equal(2, tableJson.GetProperty("rows").GetArrayLength());
        Assert.Equal("Name", tableJson.GetProperty("header").GetProperty("cells")[0].GetProperty("markdown").GetString()?.Trim());
        Assert.Equal("x^2", tableJson.GetProperty("rows")[1].GetProperty("cells")[1].GetProperty("math")[0].GetProperty("source").GetString());
    }

    [Fact]
    public void DocumentParsesTextAndNumbersInsideTableCells()
    {
        const string text = "| Item | Value |\n| --- | ---: |\n| Birds fly. | 42 |\n";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var table = Assert.IsType<TableBlockNode>(Assert.Single(document.Contents));
        var row = Assert.Single(table.Rows);
        var sentence = Assert.Single(row.Cells[0].Sentences);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        Assert.Equal("Birds", action.Subject?.Text);
        Assert.Equal("fly", action.Action.Text);
        var number = Assert.IsType<NumberLiteralNode>(Assert.Single(Assert.Single(row.Cells[1].Sentences).Literals));
        Assert.Equal(42m, number.Value);
        Assert.Equal("42", text.Substring(number.Location.Start, number.Location.Length));
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Theory]
    [InlineData("CO-1", typeof(IdentifierLiteralNode), false)]
    [InlineData("10%", typeof(PercentageLiteralNode), false)]
    [InlineData("10:30 AM", typeof(TimeLiteralNode), false)]
    [InlineData("03/04/2022", typeof(DateLiteralNode), true)]
    [InlineData("03/04/2022 to 05/06/2022", typeof(LiteralRangeNode), true)]
    [InlineData("15/12/2022 to 20/12/2022", typeof(LiteralRangeNode), false)]
    public void StandaloneLiteralsHaveSeparateDataCoverage(string text, Type literalType, bool ambiguous)
    {
        var document = ParseDocument(text);
        var sentence = Assert.Single(document.Sentences);
        var data = Assert.IsType<DataValueNode>(sentence.Data);
        Assert.IsType(literalType, data.Value);
        Assert.Equal(ambiguous, data.IsAmbiguous);
        Assert.Equal(text, data.Value.Text);
        Assert.Equal(text, document.Text.Substring(data.Location.Start, data.Location.Length));
        var analyzer = new CorpusAnalyzer();
        analyzer.Observe(document);
        Assert.Equal(1, analyzer.Complete().DataValues);
        Assert.Equal(ambiguous ? 1 : 0, analyzer.Complete().AmbiguousDataValues);
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        var serialized = json.RootElement.GetProperty("contents")[0].GetProperty("sentences")[0];
        Assert.Equal("DataValue", serialized.GetProperty("data").GetProperty("type").GetString());
        Assert.Equal(ambiguous, serialized.GetProperty("data").GetProperty("ambiguous").GetBoolean());
        Assert.Equal(sentence.Status.ToString(), serialized.GetProperty("status").GetString());
    }

    [Theory]
    [InlineData("CO-1 and other items")]
    [InlineData("10% of students")]
    [InlineData("\"Birds fly.\"")]
    public void MixedProseAndQuotedTextAreNotStandaloneData(string text)
    {
        Assert.Null(Assert.Single(ParseDocument(text).Sentences).Data);
    }

    [Fact]
    public void FormattedStandaloneDataRetainsItsSource()
    {
        const string text = "| Value |\n| --- |\n| **CO-1** |\n";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var table = Assert.IsType<TableBlockNode>(Assert.Single(document.Contents));
        var data = Assert.IsType<DataValueNode>(Assert.Single(Assert.Single(Assert.Single(table.Rows).Cells).Sentences).Data);
        Assert.Equal("CO-1", data.Value.Text);
        Assert.Equal("CO-1", text.Substring(data.Location.Start, data.Location.Length));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void EmptyTableCellsRemainExplicitWithoutCreatingSentences(string newline)
    {
        var text = string.Join(newline, ["| Name | Empty |", "| --- | --- |", "| Birds fly. |    |", "|  | 42 |", ""]);
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var table = Assert.IsType<TableBlockNode>(Assert.Single(document.Contents));
        var cells = new[] { table.Rows[0].Cells[1], table.Rows[1].Cells[0] };
        Assert.All(cells, cell =>
        {
            Assert.True(cell.IsEmpty);
            Assert.Empty(cell.Sentences);
            Assert.Null(cell.UnparsedReason);
        });
        var emptyLocation = Assert.IsType<Location>(cells[0].Location);
        Assert.True(string.IsNullOrWhiteSpace(text.Substring(emptyLocation.Start, emptyLocation.Length)));
        Assert.False(table.Rows[1].Cells[1].IsEmpty);
        Assert.Contains(Assert.Single(table.Rows[1].Cells[1].Sentences).Literals.OfType<NumberLiteralNode>(), number => number.Value == 42);
        Assert.Equal(4, document.Sentences.Count());
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        var empty = json.RootElement.GetProperty("contents")[0].GetProperty("rows")[0].GetProperty("cells")[1];
        Assert.True(empty.GetProperty("isEmpty").GetBoolean());
        Assert.False(empty.TryGetProperty("sentences", out _));
    }

    [Theory]
    [InlineData("-")]
    [InlineData("\u2013")]
    [InlineData("\u2014")]
    [InlineData("\u2212")]
    public void DashOnlyTableCellsRemainSourceBackedWithoutInventingSentences(string dash)
    {
        var text = $"| Item | Value | Number |\n| --- | --- | --- |\n| Birds fly. | {dash} | -2 |\n";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var table = Assert.IsType<TableBlockNode>(Assert.Single(document.Contents));
        var cells = Assert.Single(table.Rows).Cells;
        var placeholder = cells[1];
        Assert.Equal(dash, placeholder.Markdown.Trim());
        Assert.Equal(dash, text.Substring(placeholder.Location!.Value.Start, placeholder.Location.Value.Length));
        Assert.Empty(placeholder.Sentences);
        Assert.Contains(document.Annotations.OfType<SymbolNode>(), symbol => symbol.Text == dash);
        Assert.Contains(Assert.Single(cells[2].Sentences).Literals.OfType<NumberLiteralNode>(), number => number.Value == -2);
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Fact]
    public void PrivateUseSymbolsInTableCellsArePreservedWithoutAssumingTheirMeaning()
    {
        const string text = "| Contents |\n| --- |\n| \uF0B7 Post an introductory message. |\n";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var table = Assert.IsType<TableBlockNode>(Assert.Single(document.Contents));
        var cell = Assert.Single(Assert.Single(table.Rows).Cells);
        Assert.Contains("\uF0B7", cell.Markdown);
        var sentence = Assert.Single(cell.Sentences);
        Assert.False(sentence.Understood);
        Assert.Contains(sentence.Tokens, token => token.Kind == TokenKind.Symbol && token.Text == "\uF0B7");
        Assert.Contains(sentence.Nodes, node => node is UnparsedTextNode);
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Fact]
    public void DocumentParsesTextAndNumbersInsideListItems()
    {
        const string text = "- Birds fly.\n- 42\n";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var list = Assert.IsType<OtherBlockNode>(Assert.Single(document.Contents));
        Assert.Equal(2, list.Items.Count);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(Assert.Single(list.Items[0].Sentences).Nodes));
        Assert.Equal("fly", action.Action.Text);
        Assert.Equal(42m, Assert.IsType<NumberLiteralNode>(Assert.Single(Assert.Single(list.Items[1].Sentences).Literals)).Value);
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
        Assert.Equal(2, document.Sentences.Count());
    }

    [Fact]
    public void DocumentParsesEmphasizedTextInsideListsAndTables()
    {
        const string text = "- **Birds fly.**\n\n| Text |\n| --- |\n| *Cats sleep.* |\n";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var actions = document.Sentences.SelectMany(sentence => sentence.Nodes).OfType<ActionStatementNode>().ToArray();
        Assert.Contains(actions, action => action.Subject?.Text == "Birds" && action.Action.Text == "fly");
        Assert.Contains(actions, action => action.Subject?.Text == "Cats" && action.Action.Text == "sleep");
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Fact]
    public void EmphasisInsideEntityProducesReadableTextAndPreservesSource()
    {
        const string text = "The **cat** sleeps.";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var sentence = Assert.Single(document.Sentences);
        Assert.True(sentence.Understood);
        var subject = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes)).Subject!;
        Assert.Equal("The cat", subject.Text);
        Assert.Equal("The **cat", text.Substring(subject.Location.Start, subject.Location.Length));
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
        Assert.Equal(text, sentence.Text);
    }

    [Fact]
    public void ParentheticalClausesArePreservedAndParsedInsideTheSentence()
    {
        const string text = "Birds (cats sleep) fly.";
        var document = new HIVE.Parser().Parse(Tokenizer.Value.Tokenize(text));
        var sentence = Assert.Single(document.Sentences);
        Assert.True(sentence.Understood);
        var group = Assert.Single(sentence.Groups);
        Assert.Equal("(cats sleep)", group.Text);
        var nested = Assert.Single(group.Sentences);
        Assert.True(nested.Understood);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(nested.Nodes));
        Assert.Equal("cats", action.Subject?.Text);
        Assert.Equal("sleep", action.Action.Text);
        Assert.Contains(document.Entities, entity => entity.Text == "cats");
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        Assert.Equal("cats sleep", json.RootElement.GetProperty("contents")[0].GetProperty("sentences")[0]
            .GetProperty("groups")[0].GetProperty("sentences")[0].GetProperty("text").GetString());
    }

    [Theory]
    [InlineData("# **Birds** fly.\n\nCats sleep.", "**Birds** fly.")]
    [InlineData("Birds fly.\n==========\n\nCats sleep.", "Birds fly.")]
    public void HeadingTextHasSourceBackedSentences(string text, string headingText)
    {
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var section = Assert.IsType<SectionNode>(Assert.Single(document.Contents));
        var sentence = Assert.Single(section.Heading.Sentences);
        Assert.Equal(headingText, sentence.Text.Trim());
        Assert.True(sentence.Understood);
        Assert.Equal(sentence.Text, text.Substring(sentence.Location.Start, sentence.Location.Length));
        Assert.Equal(2, document.Sentences.Count());
        Assert.Contains(document.Entities, entity => entity.Text == "Birds");
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        Assert.True(json.RootElement.GetProperty("contents")[0].GetProperty("heading")
            .GetProperty("sentences")[0].GetProperty("understood").GetBoolean());
    }

    [Fact]
    public void GroupsWithinUnparsedTextAreTentativeAndNotLinked()
    {
        var document = ParseDocument("@ (birds fly).");
        var group = Assert.Single(Assert.Single(document.Sentences).Groups);
        Assert.True(group.IsTentative);
        Assert.True(Assert.Single(group.Sentences).Understood);
        Assert.DoesNotContain(document.Entities, entity => entity.Text == "birds");
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        Assert.True(json.RootElement.GetProperty("contents")[0].GetProperty("sentences")[0]
            .GetProperty("groups")[0].GetProperty("isTentative").GetBoolean());
    }

    [Fact]
    public void UnparsedParentheticalPreventsFalseFullCoverage()
    {
        const string text = "Birds (cats @ sleep) fly.";
        var document = new HIVE.Parser().Parse(Tokenizer.Value.Tokenize(text));
        var sentence = Assert.Single(document.Sentences);
        Assert.False(sentence.Understood);
        var group = Assert.Single(sentence.Groups);
        Assert.False(Assert.Single(group.Sentences).Understood);
        Assert.Contains(group.Diagnostics, diagnostic => diagnostic.Code == "unparsed-sentence");
        Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
    }

    [Fact]
    public void NumericCitationsRemainExplicitWithoutBecomingUnparsedText()
    {
        var document = new HIVE.Parser().Parse(Tokenizer.Value.Tokenize("Birds [1] fly."));
        var sentence = Assert.Single(document.Sentences);
        Assert.True(sentence.Understood);
        Assert.True(Assert.Single(sentence.Groups).IsCitation);
    }

    [Fact]
    public void OpaqueContentInsideParenthesesIsNotSilentlySkipped()
    {
        const string text = "Birds (cats `x` sleep) fly.";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var sentence = Assert.Single(document.Sentences);
        Assert.False(sentence.Understood);
        Assert.Contains(sentence.Nodes, node => node is UnparsedTextNode);
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Fact]
    public void DeepParentheticalContentDoesNotClaimFullCoverage()
    {
        var text = "Birds " + new string('(', 40) + "cats sleep" + new string(')', 40) + " fly.";
        var sentence = Assert.Single(ParseDocument(text).Sentences);
        Assert.False(sentence.Understood);
        var nested = Assert.Single(sentence.Groups);
        while (!nested.ScanTruncated)
            nested = Assert.Single(Assert.Single(nested.Sentences).Groups);
        Assert.True(nested.ScanTruncated);
    }

    [Theory]
    [InlineData("The [cat](https://example.test) sleeps.", "The cat", "sleeps")]
    [InlineData("<em>Birds</em> fly.", "Birds", "fly")]
    [InlineData("The <strong>cat</strong> sleeps.", "The cat", "sleeps")]
    [InlineData("The [**cat**](https://example.test) sleeps.", "The cat", "sleeps")]
    public void InlineMarkupKeepsVisibleWordsInTheGrammar(string text, string subject, string action)
    {
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var sentence = Assert.Single(document.Sentences);
        Assert.True(sentence.Understood);
        var statement = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        Assert.Equal(subject, statement.Subject?.Text);
        Assert.Equal(action, statement.Action.Text);
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Fact]
    public void UnmatchedHtmlIsNotSilentlySkipped()
    {
        const string text = "The <em>cat sleeps.";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        Assert.False(Assert.Single(document.Sentences).Understood);
    }

    [Theory]
    [InlineData("The U.S. government works.", 1)]
    [InlineData("We met Dr. smith yesterday.", 1)]
    [InlineData("We live in the U.S. Birds fly.", 2)]
    [InlineData("This is 3.14 meters.", 1)]
    public void SentenceBoundariesHandleTitlesAndInitialisms(string text, int expected)
    {
        var document = new HIVE.Parser().Parse(Tokenizer.Value.Tokenize(text));
        Assert.Equal(expected, document.Sentences.Count());
        Assert.Equal(text, string.Concat(document.Sentences.SelectMany(sentence => sentence.Tokens).Select(token => token.Text)));
    }

    [Fact]
    public void FormattingIsSkippedOnlyWhenMarkdownRecognizesIt()
    {
        const string text = "**Birds fly.**\n\n2 * 3";
        var tokenization = new MarkdownTokenizer(Tokenizer.Value).Tokenize(text);
        var document = new HIVE.Parser().Parse(tokenization);
        Assert.Contains(document.Sentences.SelectMany(sentence => sentence.Nodes).OfType<ActionStatementNode>(),
            action => action.Subject?.Text == "Birds" && action.Action.Text == "fly");
        Assert.All(document.Tokens.Where(token => token.Text == "*"), token => Assert.NotEqual(TokenKind.Formatting, token.Kind));
        var multiplication = document.Sentences.Last();
        Assert.Contains(multiplication.Tokens, token => token.Text == "*" && token.Kind != TokenKind.Formatting);
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Fact]
    public void DocumentIncludesTableSentencesInItsSentenceView()
    {
        const string text = "| Item | Value |\n| --- | --- |\n| Birds fly. | 42 |\n";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        Assert.Contains(document.Sentences, sentence => sentence.Nodes.OfType<ActionStatementNode>().Any(node => node.Action.Text == "fly"));
        Assert.Contains(document.Sentences, sentence => sentence.Literals.OfType<NumberLiteralNode>().Any(node => node.Value == 42));
        Assert.DoesNotContain(document.Entities, entity => entity.Head?.Kind == TokenKind.Number);
    }

    [Fact]
    public void DocumentExtractsPercentagesAndTimesFromTableCells()
    {
        const string text = "| Weightage | Time |\n| --- | --- |\n| 10% | 10:30 AM |\n";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var literals = document.Sentences.SelectMany(sentence => sentence.Literals).ToArray();
        var percentage = Assert.Single(literals.OfType<PercentageLiteralNode>());
        var time = Assert.Single(literals.OfType<TimeLiteralNode>());
        Assert.Equal(10, percentage.Value);
        Assert.Equal(new TimeOnly(10, 30), time.Value);
        Assert.Equal("10%", text.Substring(percentage.Location.Start, percentage.Location.Length));
        Assert.Equal("10:30 AM", text.Substring(time.Location.Start, time.Location.Length));
    }

    [Fact]
    public void DocumentExtractsInfinitivesAndRangesFromTableCells()
    {
        const string text = "| Outcome | Schedule |\n| --- | --- |\n| To understand the rights | 08:00 am to 10:00 am |\n";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var infinitive = Assert.Single(document.Sentences.SelectMany(sentence => sentence.Nodes).OfType<InfinitiveExpressionNode>());
        var range = Assert.Single(document.Sentences.SelectMany(sentence => sentence.Literals).OfType<LiteralRangeNode>());
        Assert.Equal("the rights", infinitive.Object!.Text);
        Assert.Equal("08:00 am to 10:00 am", text.Substring(range.Location.Start, range.Location.Length));
        Assert.IsType<TimeLiteralNode>(range.From);
        Assert.IsType<TimeLiteralNode>(range.To);
        using var json = JsonDocument.Parse(AstJson.Serialize(document, new AstJsonOptions(IncludeLocations: true)));
        Assert.Contains("LiteralRange", json.RootElement.GetRawText());
        Assert.Contains("InfinitiveExpression", json.RootElement.GetRawText());
    }

    [Fact]
    public void MissingContainerSpansRemainExplicitlyUnparsed()
    {
        const string text = "| data |";
        var location = new Location(0, text.Length);
        var table = new TableBlockNode(location, text)
        {
            Rows = [new TableRowNode(null, false, [new TableCellNode(null, "data", 0, null, 1, 1)])]
        };
        var input = new MarkdownTokenizationResult(Tokenizer.Value.Tokenize(text), [])
        {
            Blocks = [new MarkdownBlockSpan(location, MarkdownBlockKind.Table) { Table = table }]
        };
        var document = new HIVE.Parser().Parse(input);
        var parsedTable = Assert.IsType<TableBlockNode>(Assert.Single(document.Contents));
        Assert.NotNull(Assert.Single(Assert.Single(parsedTable.Rows).Cells).UnparsedReason);
        Assert.Equal(text, parsedTable.Unmapped?.Text);
        Assert.Single(DocumentCoverage.Unmapped(document));

        const string listText = "- unknown";
        location = new Location(0, listText.Length);
        input = new MarkdownTokenizationResult(Tokenizer.Value.Tokenize(listText), [])
        {
            Blocks = [new MarkdownBlockSpan(location, MarkdownBlockKind.List)]
        };
        document = new HIVE.Parser().Parse(input);
        var fallback = Assert.Single(DocumentCoverage.UnparsedBlocks(document));
        Assert.Equal(listText, document.Text.Substring(fallback.Location.Start, fallback.Location.Length));
    }

    [Fact]
    public void SimpleQuoteContentIsParsedInItsBlock()
    {
        const string text = "> Birds fly.\n";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var quote = Assert.IsType<OtherBlockNode>(Assert.Single(document.Contents));
        Assert.Equal(MarkdownBlockKind.Quote, quote.Kind);
        var sentence = Assert.Single(quote.Sentences);
        Assert.True(sentence.Understood);
        Assert.Equal("fly", Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes)).Action.Text);
        Assert.Single(document.Sentences);
        Assert.Empty(DocumentCoverage.UnparsedBlocks(document));
    }

    [Fact]
    public void UnsupportedQuoteContentIsVisibleInCoverage()
    {
        const string text = "> Birds fly.\n> Cats sleep.\n";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var unparsed = Assert.Single(DocumentCoverage.UnparsedBlocks(document));
        Assert.Contains("Birds fly.", text.Substring(unparsed.Location.Start, unparsed.Location.Length));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void DocumentPreservesNestedListItemsAndTaskMarkers(string newline)
    {
        var text = string.Join(newline, ["- Birds fly.", "  - [x] Cats sleep.", "- 42", ""]);
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var list = Assert.IsType<OtherBlockNode>(Assert.Single(document.Contents));
        Assert.Equal(3, list.Items.Count);
        Assert.Contains(list.Items.SelectMany(item => item.Sentences), sentence =>
            sentence.Nodes.OfType<ActionStatementNode>().Any(action => action.Action.Text == "fly"));
        Assert.Contains(list.Items.SelectMany(item => item.Sentences), sentence =>
            sentence.Nodes.OfType<ActionStatementNode>().Any(action => action.Action.Text == "sleep"));
        Assert.Contains(list.Items.SelectMany(item => item.Sentences), sentence =>
            sentence.Literals.OfType<NumberLiteralNode>().Any(number => number.Value == 42));
        Assert.Single(list.Items, item => item.IsTask && item.Checked);
        Assert.True(list.Items[1].Level > list.Items[0].Level);
        Assert.Equal(3, document.Sentences.Count());
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Fact]
    public void DocumentMapsInlineAndDisplayLatexSyntax()
    {
        const string text = "Value $\\frac{x^2}{y_1}$ here.\n\n$$\n\\alpha + \\sqrt{z}\n$$\n";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var inline = Assert.Single(document.Inlines, item => item.Kind == MarkdownInlineKind.Math);
        var expression = Assert.IsType<MathExpressionNode>(inline.Math);
        Assert.Equal(@"\frac{x^2}{y_1}", expression.Source);
        Assert.True(expression.IsLossless);
        Assert.Equal(expression.Source, text.Substring(expression.Location.Start, expression.Location.Length));
        Assert.Contains(expression.Syntax.Children, node => node.Text.Contains(@"\frac"));
        var display = Assert.IsType<MathBlockNode>(document.Contents[1]);
        Assert.NotNull(display.Expression);
        Assert.Contains(@"\sqrt{z}", display.Expression.Source);
        Assert.Equal(display.Expression.Source, text.Substring(display.Expression.Location.Start, display.Expression.Location.Length));
        using var json = JsonDocument.Parse(AstJson.Serialize(document, new AstJsonOptions(IncludeLocations: true)));
        Assert.True(json.RootElement.GetProperty("contents")[1].GetProperty("expression").GetProperty("isLossless").GetBoolean());
    }

    [Theory]
    [InlineData("Inline \\(x^2 + \\alpha\\) text.", false, "x^2 + \\alpha")]
    [InlineData("\\[\n\\frac{x}{y}\n\\]", true, "\n\\frac{x}{y}")]
    [InlineData("```math\n\\frac{x}{y}\n```", true, "\\frac{x}{y}")]
    public void DocumentMapsAlternateLatexDelimiters(string text, bool display, string expected)
    {
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var expression = display
            ? Assert.IsType<MathBlockNode>(Assert.Single(document.Contents)).Expression
            : Assert.Single(document.Inlines, inline => inline.Kind == MarkdownInlineKind.Math).Math;
        Assert.NotNull(expression);
        Assert.Equal(expected, expression.Source.TrimEnd('\r', '\n'));
        Assert.Equal(expression.Source, text.Substring(expression.Location.Start, expression.Location.Length));
    }

    [Fact]
    public void MathSyntaxPreservesNestedCommandsUnknownMacrosAndOffsets()
    {
        const string text = "Math $\\frac{a_1}{\\sqrt{x^2}} + \\unknown{z}$ end.";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var expression = Assert.Single(document.Inlines, inline => inline.Kind == MarkdownInlineKind.Math).Math!;
        IEnumerable<MathSyntaxNode> Descendants(MathSyntaxNode node) =>
            new[] { node }.Concat(node.Children.SelectMany(Descendants));
        var syntax = Descendants(expression.Syntax).ToArray();
        Assert.True(expression.IsLossless);
        Assert.Contains(syntax, node => node.Kind == "Command" && node.Text.StartsWith(@"\frac"));
        Assert.Contains(syntax, node => node.Kind == "Command" && node.Text.StartsWith(@"\sqrt"));
        Assert.Contains(syntax, node => node.Kind == "Command" && node.Text.StartsWith(@"\unknown"));
        Assert.Contains(syntax, node => node.Kind == "RequiredGroup");
        Assert.All(syntax, node => Assert.Equal(node.Text, text.Substring(node.Location.Start, node.Location.Length)));
        Assert.Null(expression.Structure);
        Assert.Equal("math-unknown-command", expression.StructureDiagnostic?.Code);
        Assert.Equal(expression.Source, expression.Unmapped?.Text);
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        var fallback = json.RootElement.GetProperty("contents")[0].GetProperty("sentences")[0]
            .GetProperty("inlines")[0].GetProperty("math").GetProperty("unmapped");
        Assert.Equal("MathUnmapped", fallback.GetProperty("type").GetString());
        Assert.Equal(expression.Source, fallback.GetProperty("text").GetString());
    }

    [Fact]
    public void MathSyntaxReportsMalformedGroupsWithoutLosingSource()
    {
        const string text = "Value $\\frac{x$ remains.";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var expression = Assert.Single(document.Inlines, inline => inline.Kind == MarkdownInlineKind.Math).Math!;
        Assert.Equal(@"\frac{x", expression.Source);
        Assert.NotEmpty(expression.Diagnostics);
        Assert.Equal(expression.Source, text.Substring(expression.Location.Start, expression.Location.Length));
    }

    [Fact]
    public void MathKeepsUnterminatedLatexDelimiterAndReportsIt()
    {
        const string text = "Value \\(x^2";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var expression = Assert.Single(document.Inlines, inline => inline.Kind == MarkdownInlineKind.Math).Math!;
        Assert.False(expression.IsTerminated);
        Assert.Contains(expression.Diagnostics, diagnostic => diagnostic.Code == "math-unterminated-delimiter");
        Assert.Equal(expression.Source, text.Substring(expression.Location.Start, expression.Location.Length));
    }

    [Fact]
    public void MathKeepsUnterminatedMathFenceContent()
    {
        const string text = "```math\nx + y\n";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var math = Assert.IsType<MathBlockNode>(Assert.Single(document.Contents));
        var expression = Assert.IsType<MathExpressionNode>(math.Expression);
        Assert.False(expression.IsTerminated);
        Assert.Contains("x + y", expression.Source);
        Assert.Equal(expression.Source, text.Substring(expression.Location.Start, expression.Location.Length));
    }

    [Fact]
    public void MathMapsFractionRootAndScriptsToStructuredExpressions()
    {
        const string text = "Value $\\frac{x^2}{\\sqrt{y_1}}$.";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var expression = Assert.Single(document.Inlines, inline => inline.Kind == MarkdownInlineKind.Math).Math!;
        Assert.NotNull(expression.Structure);
        IEnumerable<MathStructureNode> Descendants(MathStructureNode node) =>
            new[] { node }.Concat(node.Children.SelectMany(Descendants));
        var nodes = Descendants(expression.Structure).ToArray();
        Assert.Contains(nodes, node => node.Kind == "Fraction");
        Assert.Contains(nodes, node => node.Kind == "Radical");
        Assert.Contains(nodes, node => node.Kind == "Superscript");
        Assert.Contains(nodes, node => node.Kind == "Subscript");
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        var inline = json.RootElement.GetProperty("contents")[0].GetProperty("sentences")[0].GetProperty("inlines")[0];
        Assert.Equal("$\\frac{x^2}{\\sqrt{y_1}}$", inline.GetProperty("text").GetString());
        Assert.False(inline.TryGetProperty("location", out _));
        Assert.True(inline.GetProperty("math").TryGetProperty("structure", out _));
        using var located = JsonDocument.Parse(AstJson.Serialize(document, new AstJsonOptions(IncludeLocations: true)));
        var location = located.RootElement.GetProperty("contents")[0].GetProperty("sentences")[0]
            .GetProperty("inlines")[0].GetProperty("location");
        Assert.Equal("$\\frac{x^2}{\\sqrt{y_1}}$",
            text.Substring(location.GetProperty("start").GetInt32(), location.GetProperty("length").GetInt32()));
    }

    [Theory]
    [InlineData("\\sum_{i=1}^{n} x_i", "Nary")]
    [InlineData("\\begin{matrix} a & b \\\\ c & d \\end{matrix}", "Matrix")]
    public void MathMapsOperatorsAndMatrices(string source, string expectedKind)
    {
        var text = "$" + source + "$";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var expression = Assert.Single(document.Inlines, inline => inline.Kind == MarkdownInlineKind.Math).Math!;
        Assert.NotNull(expression.Structure);
        IEnumerable<MathStructureNode> Descendants(MathStructureNode node) =>
            new[] { node }.Concat(node.Children.SelectMany(Descendants));
        Assert.Contains(Descendants(expression.Structure), node => node.Kind == expectedKind);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void DisplayMathAndCodeChunksPreserveOriginalOffsets(string newline)
    {
        var text = string.Join(newline, ["```{r}", "value <- '\\(not math\\)'", "```", "", "$$", "\\frac{x}{y}", "$$", ""]);
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        Assert.IsType<CodeBlockNode>(document.Contents[0]);
        var math = Assert.IsType<MathBlockNode>(document.Contents[1]);
        Assert.NotNull(math.Expression);
        Assert.Equal(math.Expression.Source, text.Substring(math.Expression.Location.Start, math.Expression.Location.Length));
        Assert.Empty(document.Inlines);
    }

    [Fact]
    public void DocumentMapsLatexEquationEnvironment()
    {
        const string text = "\\begin{equation}\n\\frac{x}{y}=1\n\\end{equation}";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var block = Assert.IsType<MathBlockNode>(Assert.Single(document.Contents));
        var expression = Assert.IsType<MathExpressionNode>(block.Expression);
        Assert.Equal(MathNotation.Environment, expression.Notation);
        Assert.Contains("equation", expression.Environment);
        Assert.Equal(expression.Source, text.Substring(expression.Location.Start, expression.Location.Length));
        Assert.Equal(text, block.Text);
    }

    [Theory]
    [InlineData("  $$\n  x^2\n  $$\n")]
    [InlineData("  $$\r\n  x^2\r\n  $$\r\n")]
    public void IndentedDisplayMathKeepsCorrectContent(string text)
    {
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var expression = Assert.IsType<MathBlockNode>(Assert.Single(document.Contents)).Expression!;
        Assert.DoesNotContain("$", expression.Source);
        Assert.Contains("x^2", expression.Source);
        Assert.Equal(expression.Source, text.Substring(expression.Location.Start, expression.Location.Length));
    }

    [Fact]
    public void EscapedLatexDelimitersAndCodeDoNotBecomeMath()
    {
        const string text = "Literal \\\\(x\\\\) and `\\(y\\)` and \\$5.";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        Assert.DoesNotContain(document.Inlines, inline => inline.Kind == MarkdownInlineKind.Math);
    }

    [Fact]
    public void DocumentMapsMathInHeadingsAndLists()
    {
        const string text = "# Results $x^2$\n\n- Value $\\alpha$\n";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var section = Assert.IsType<SectionNode>(Assert.Single(document.Contents));
        Assert.Equal("x^2", Assert.Single(section.Heading.Inlines).Math?.Source);
        var list = Assert.IsType<OtherBlockNode>(Assert.Single(section.Contents));
        Assert.Equal(@"\alpha", Assert.Single(list.Inlines).Math?.Source);
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        var sectionJson = json.RootElement.GetProperty("contents")[0];
        Assert.Equal("x^2", sectionJson.GetProperty("heading").GetProperty("inlines")[0].GetProperty("math").GetProperty("source").GetString());
        Assert.Equal(@"\alpha", sectionJson.GetProperty("contents")[0].GetProperty("inlines")[0].GetProperty("math").GetProperty("source").GetString());
    }

    [Fact]
    public void DocumentPreservesNestedTableWithoutSourceSpan()
    {
        const string text = "> | Name | Value |\n> | --- | ---: |\n> | x | $x^2$ |\n";
        var tokenization = new MarkdownTokenizer(Tokenizer.Value).Tokenize(text);
        var document = new HIVE.Parser().Parse(tokenization);
        var quote = Assert.IsType<OtherBlockNode>(Assert.Single(document.Contents));
        Assert.Empty(quote.Tables);
        var fallback = Assert.Single(quote.UnmappedTables);
        Assert.True(fallback.IncludesEnclosingBlock);
        Assert.Equal(quote.Text, fallback.Text);
        Assert.Contains("$x^2$", quote.Text);
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
        Assert.Contains(tokenization.Diagnostics, diagnostic => diagnostic.Code == "missing-table-span");
        var math = Assert.Single(document.UnmappedMath);
        Assert.True(math.IncludesEnclosingBlock);
        Assert.Contains("$x^2$", math.Text);
        Assert.Equal(2, DocumentCoverage.Unmapped(document).Count);
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        Assert.True(json.RootElement.GetProperty("unmappedMath")[0].GetProperty("includesEnclosingBlock").GetBoolean());
        Assert.True(json.RootElement.GetProperty("contents")[0].GetProperty("unmappedTables")[0].GetProperty("includesEnclosingBlock").GetBoolean());
    }

    [Fact]
    public void DocumentPreservesUnmappedTableAndMathBlocks()
    {
        const string text = "| x |\n|---|\n| y |\n";
        var tokenization = new MarkdownTokenizationResult(Tokenizer.Value.Tokenize(text), [])
        {
            Blocks = [new MarkdownBlockSpan(new Location(0, text.Length), MarkdownBlockKind.Table)]
        };
        var document = new HIVE.Parser().Parse(tokenization);
        var fallback = Assert.IsType<TableUnmappedNode>(Assert.Single(document.Contents));
        Assert.Equal(text, fallback.Text);
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        Assert.Equal("TableUnmapped", json.RootElement.GetProperty("contents")[0].GetProperty("type").GetString());
        var partial = new TableBlockNode(new Location(0, text.Length), text) { SkippedRows = 1 };
        Assert.Equal(text, partial.Unmapped?.Text);
        Assert.Single(DocumentCoverage.Unmapped(document));

        const string formula = "Unmapped $x$.";
        var mathLocation = new Location(formula.IndexOf('$'), 3);
        var mathTokens = new MarkdownTokenizationResult(Tokenizer.Value.Tokenize(formula), [])
        {
            Inlines = [new MarkdownInlineSpan(mathLocation, MarkdownInlineKind.Math)]
        };
        var mathDocument = new HIVE.Parser().Parse(mathTokens);
        var unmapped = Assert.Single(DocumentCoverage.Unmapped(mathDocument));
        Assert.Equal("$x$", Assert.IsType<MathUnmappedNode>(unmapped).Text);
    }

    [Fact]
    public void DocumentMapsHtmlLinksAndImages()
    {
        const string text = "See <a href=\"https://example.org\">the source</a> and <img src=\"chart.png\" alt=\"Chart\">.";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        Assert.Contains(document.Inlines, inline => inline.Kind == MarkdownInlineKind.Link && inline.Destination == "https://example.org" && inline.Label == "the source");
        Assert.Contains(document.Inlines, inline => inline.Kind == MarkdownInlineKind.Image && inline.Destination == "chart.png");
    }

    [Fact]
    public void HtmlLinkMappingDoesNotCloseOnOtherTags()
    {
        const string text = "See <a href=\"https://example.org\"><abbr title=\"example\">ABC</abbr> source</a>.";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var link = Assert.Single(document.Inlines, inline => inline.Kind == MarkdownInlineKind.Link);
        Assert.Equal("ABC source", link.Label);
        Assert.EndsWith("</a>", text.Substring(link.Location.Start, link.Location.Length));
    }

    [Fact]
    public void DocumentMapsHtmlFiguresWithoutLoadingImages()
    {
        const string text = "<figure>\n<img src=\"chart.png\" alt=\"Chart\">\n<figcaption>A <em>result</em></figcaption>\n</figure>\n";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var figure = Assert.IsType<FigureNode>(Assert.Single(document.Contents));
        Assert.Equal("A result", figure.Caption);
        Assert.Equal("chart.png", Assert.Single(figure.Images).Destination);
        Assert.Equal("Chart", figure.Images[0].Alt);
        Assert.Equal(figure.Text, text.Substring(figure.Location.Start, figure.Location.Length));
    }

    [Fact]
    public void UnknownMathEnvironmentDoesNotInventStructure()
    {
        const string text = "Value $\\begin{mystery}x\\end{mystery}$.";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var expression = Assert.Single(document.Inlines, inline => inline.Kind == MarkdownInlineKind.Math).Math!;
        Assert.Equal(@"\begin{mystery}x\end{mystery}", expression.Source);
        Assert.Null(expression.Structure);
        Assert.NotNull(expression.StructureDiagnostic);
    }

    [Fact]
    public void LatexDocumentConversionKeepsMathAndTableStructures()
    {
        const string text = "\\documentclass{article}\n\\begin{document}\nValue $x^2$.\n\\begin{tabular}{lr}\nName & Value \\\\\nA & 2 \\\\\n\\end{tabular}\n\\end{document}";
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.tex");
        try
        {
            File.WriteAllText(path, text);
            var source = DocumentReader.Read(path);
            var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(source.Text));
            Assert.Contains(document.Inlines, inline => inline.Math?.Source == "x^2");
            Assert.Contains(document.Contents, node => node is TableBlockNode table && table.Rows.Count > 0);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RMarkdownPipelineMapsTablesAndMathWithoutExecutingChunks()
    {
        const string text = "---\ntitle: Test\n---\n\n# Results\n\nInline $x^2$.\n\n| Result |\n| --- |\n| $\\alpha$ |\n\n```{r}\nstop('must not execute')\n```\n\n\\[\n\\frac{a}{b}\n\\]\n";
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.Rmd");
        try
        {
            File.WriteAllText(path, text);
            var source = DocumentReader.Read(path);
            var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(source.Text));
            Assert.Equal(text, document.Text);
            var section = Assert.IsType<SectionNode>(document.Contents[1]);
            var table = Assert.Single(section.Contents.OfType<TableBlockNode>());
            var tableMath = Assert.Single(Assert.Single(table.Rows).Cells[0].Math);
            Assert.Equal(@"\alpha", tableMath.Source);
            Assert.NotNull(tableMath.Structure);
            Assert.Contains(section.Contents, node => node is CodeBlockNode code && code.Text.Contains("stop('must not execute')"));
            Assert.Contains(section.Contents, node => node is MathBlockNode math && math.Expression != null && math.Expression.Source.Contains(@"\frac{a}{b}"));
            Assert.Contains(document.Inlines, inline => inline.Math?.Source == "x^2");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ParserReportsUnsupportedInlineMarkdownWithoutLosingTokens()
    {
        const string text = "  She reads `a book`.\n";
        var tokens = new MarkdownTokenizer(Tokenizer.Value).Tokenize(text).Tokens;
        var result = new Parser().Parse(tokens);
        var sentence = Assert.Single(Assert.Single(result.Document.Paragraphs).Sentences);
        Assert.Null(sentence.Clause);
        Assert.Equal(text, string.Concat(sentence.Tokens.Select(token => token.Text)));
        var diagnostic = Assert.Single(result.Diagnostics, item => item.Code == "unparsed-sentence");
        Assert.Equal("She reads `a book`.", diagnostic.Text);
        Assert.Equal(diagnostic.Text, text.Substring(diagnostic.Location.Start, diagnostic.Location.Length));
    }

    [Theory]
    [InlineData(".txt", "Text  \r\nnext")]
    [InlineData(".md", "# Heading\n\nHello **world** &amp; friends.")]
    [InlineData(".rmd", "---\ntitle: Test\n---\n\n```{r}\nx <- 1\n```\n")]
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
