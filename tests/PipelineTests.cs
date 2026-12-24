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
    public void ParserFindsAssociationInAParagraph()
    {
        const string text = "https://example.test/course - Course description.";
        var document = new HIVE.Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var association = Assert.Single(document.Sentences.SelectMany(sentence => sentence.Associations));
        Assert.Equal("https://example.test/course", association.Link.Destination);
        Assert.Equal("Course description.", association.Description);
    }

    [Fact]
    public void DecimalPointsDoNotHideSentenceBoundaries()
    {
        var document = ParseDocument("The value is 1.25. Birds fly.");
        Assert.Equal(2, document.Sentences.Count());
        Assert.Contains(document.Sentences.First().Literals, node => node is NumberLiteralNode number && number.Value == 1.25m);
        Assert.Equal(2, ParseDocument("See example.5 cats sleep.").Sentences.Count());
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
            Assert.Equal(0, HIVE.Program.Main([option, directory, "--wordnet-raw", "--json-out", output]));
            using var json = JsonDocument.Parse(File.ReadAllText(output));
            Assert.Equal(2, json.RootElement.GetArrayLength());
            Assert.False(json.RootElement[0].GetProperty("passed").GetBoolean());
            Assert.True(json.RootElement[0].TryGetProperty("error", out _));
            Assert.Equal("Cats sleep.", json.RootElement[1].GetProperty("document").GetProperty("text").GetString());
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
        const string text = "Birds fly. She reads while singing.";
        var result = new Parser().Parse(Tokenizer.Value.Tokenize(text));
        var sentences = Assert.Single(result.Document.Paragraphs).Sentences;
        var clause = Assert.IsType<ClauseNode>(sentences[0].Clause);
        Assert.Null(clause.Object);
        Assert.Null(sentences[1].Clause);
        var diagnostic = Assert.Single(result.Diagnostics, item => item.Code == "unparsed-sentence");
        Assert.Equal("She reads while singing.", diagnostic.Text);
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
        const string text = "She reads while singing.";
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
                Assert.Equal(" while singing.", text.Substring(remainder.Location.Start, remainder.Location.Length));
            });
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == "unparsed-sentence");
    }

    [Fact]
    public void AstKeepsCompletedCoordinationsBeforeAnUnparsedContinuation()
    {
        const string text = "She reads and he writes while singing.";
        var sentence = Assert.Single(ParseDocument(text).Sentences);
        Assert.False(sentence.Understood);
        Assert.IsType<ActionStatementNode>(sentence.Nodes[0]);
        var coordination = Assert.IsType<CoordinatedActionNode>(sentence.Nodes[1]);
        Assert.Equal("writes", coordination.Statement.Action.Text);
        var remainder = Assert.IsType<UnparsedTextNode>(sentence.Nodes[2]);
        Assert.Equal(" while singing.", text.Substring(remainder.Location.Start, remainder.Location.Length));
    }

    [Fact]
    public void ParserRecoversAfterAnUnparsedClauseAtASemicolon()
    {
        const string text = "She reads while singing; birds fly.";
        var sentence = Assert.Single(ParseDocument(text).Sentences);
        Assert.False(sentence.Understood);
        Assert.Collection(sentence.Nodes,
            node => Assert.Equal("reads", Assert.IsType<ActionStatementNode>(node).Action.Text),
            node => Assert.Equal(" while singing;", text.Substring(node.Location.Start, node.Location.Length)),
            node => Assert.Equal("fly", Assert.IsType<ActionStatementNode>(node).Action.Text));
        Assert.Equal(text, string.Concat(sentence.Tokens.Select(token => token.Text)));
    }

    [Fact]
    public void ParserRecoversSeveralClausesWithoutSplittingQuotedSemicolons()
    {
        const string text = "She reads while singing; birds fly; dogs run.";
        var sentence = Assert.Single(ParseDocument(text).Sentences);
        Assert.False(sentence.Understood);
        Assert.Equal(new[] { "reads", "fly", "run" }, sentence.Nodes.OfType<ActionStatementNode>().Select(node => node.Action.Text));
        Assert.Equal(text, string.Concat(sentence.Tokens.Select(token => token.Text)));

        const string quoted = "She reads while singing \"a; b\".";
        sentence = Assert.Single(ParseDocument(quoted).Sentences);
        Assert.Single(sentence.Nodes.OfType<UnparsedTextNode>());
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
        Assert.True(inline.GetProperty("math").TryGetProperty("structure", out _));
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
