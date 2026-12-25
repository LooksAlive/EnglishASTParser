using System.Text.Json;
using HIVE;
using Xunit;

public sealed class FailedResultsTests
{
    private sealed record FailedInput(int Index, string Text, string OriginalStatus);

    private static readonly Lazy<Tokenizer> Tokenizer = new(() =>
        new Tokenizer(new WordMatcher(WordNetReader.Read(
            Path.Combine(AppContext.BaseDirectory, "english-wordnet-2025", "oewn2025")))));

    [Theory]
    [InlineData("Oh my.", "Oh my")]
    [InlineData("Oh my God!", "Oh my God")]
    [InlineData("Oh my goodness!", "Oh my goodness")]
    [InlineData("Good morning.", "Good morning")]
    [InlineData("Yes, good morning.", "Yes, good morning")]
    [InlineData("Well, excuse me.", "Well, excuse me")]
    [InlineData("Well.", "Well")]
    public void ShortExpressionsAreInterjections(string text, string expected)
    {
        var tokens = Tokenizer.Value.Tokenize(text);
        foreach (var document in new[]
        {
            new Parser().Parse(tokens),
            new Parser().Parse(new GrammarParser().Parse(tokens)),
            new Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text))
        })
        {
            var sentence = Assert.Single(document.Sentences);
            Assert.True(sentence.Understood);
            var interjection = Assert.IsType<InterjectionExpressionNode>(Assert.Single(sentence.Nodes));
            Assert.Equal(expected, interjection.Text);
            Assert.Equal(expected, text.Substring(interjection.Location.Start, interjection.Location.Length));
        }
    }

    [Theory]
    [InlineData("Of it.", "Of", "it")]
    [InlineData("From seed?", "From", "seed")]
    [InlineData("In his thinking.", "In", "his thinking")]
    [InlineData("By Arash Javanbakht", "By", "Arash Javanbakht")]
    public void StandalonePrepositionalFragmentsKeepTheirEntity(string text, string preposition, string obj)
    {
        var tokens = Tokenizer.Value.Tokenize(text);
        foreach (var document in new[]
        {
            new Parser().Parse(tokens),
            new Parser().Parse(new GrammarParser().Parse(tokens)),
            new Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text))
        })
        {
            var sentence = Assert.Single(document.Sentences);
            var fragment = Assert.IsType<PrepositionalFragmentNode>(Assert.Single(sentence.Nodes));
            Assert.Equal(preposition, fragment.Phrase.Preposition.Text);
            Assert.Equal(obj, fragment.Phrase.Object.Text);
            Assert.Contains(document.Entities, entity => ReferenceEquals(entity, fragment.Phrase.Object));
            Assert.Equal(text.TrimEnd('.', '?'), text.Substring(fragment.Location.Start, fragment.Location.Length));
            using var json = JsonDocument.Parse(AstJson.Serialize(document, new AstJsonOptions(IncludeLocations: true)));
            Assert.Equal("PrepositionalFragment", json.RootElement.GetProperty("contents")[0]
                .GetProperty("sentences")[0].GetProperty("nodes")[0].GetProperty("type").GetString());
        }
    }

    [Fact]
    public void UnknownPrepositionalObjectIsExposedAsAnInferredEntity()
    {
        const string text = "From flarnix.";
        var document = new Parser().Parse(Tokenizer.Value.Tokenize(text));
        var sentence = Assert.Single(document.Sentences);
        var phrase = Assert.IsType<PrepositionalFragmentNode>(Assert.Single(sentence.Nodes)).Phrase;
        Assert.True(phrase.Object.IsInferred);
        Assert.Equal("flarnix", phrase.Object.Text);
        Assert.Contains(document.Entities, entity => ReferenceEquals(entity, phrase.Object));
        Assert.Equal(SentenceParseStatus.Partial, sentence.Status);
        Assert.DoesNotContain(sentence.Nodes, node => node is UnparsedTextNode);
    }

    [Theory]
    [InlineData("On the last night \u2014", "\u2014")]
    [InlineData("From seed --", "--")]
    [InlineData("From seed ---", "---")]
    [InlineData("From seed -", "-")]
    public void TrailingDashPreservesAnIncompleteFragment(string text, string dash)
    {
        var tokens = Tokenizer.Value.Tokenize(text);
        foreach (var document in new[]
        {
            new Parser().Parse(tokens),
            new Parser().Parse(new GrammarParser().Parse(tokens)),
            new Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text))
        })
        {
            var sentence = Assert.Single(document.Sentences);
            Assert.Equal(SentenceParseStatus.Partial, sentence.Status);
            Assert.Single(sentence.Nodes.OfType<PrepositionalFragmentNode>());
            var unparsed = Assert.Single(sentence.Nodes.OfType<UnparsedTextNode>());
            Assert.Contains(dash, text.Substring(unparsed.Location.Start, unparsed.Location.Length));
        }
    }

    [Theory]
    [InlineData("The Ethnologue language codes are provided for language varieties that have them.", "The Ethnologue language codes", "are provided")]
    [InlineData("Language names are written.", "Language names", "are written")]
    [InlineData("The book covers are blue.", "The book covers", "are")]
    public void AmbiguousNounBeforeAuxiliaryRemainsInTheSubject(string text, string subject, string verb)
    {
        var document = new Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var sentence = Assert.Single(document.Sentences);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        Assert.Equal(subject, action.Subject?.Text);
        Assert.Equal(verb, action.Action.Text);
        Assert.DoesNotContain(sentence.Nodes, node => node is UnparsedTextNode);
    }

    [Fact]
    public void AVerbWithoutFollowingAuxiliaryStillStartsThePredicate()
    {
        var sentence = Assert.Single(new Parser().Parse(Tokenizer.Value.Tokenize("The bird flies away.")).Sentences);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        Assert.Equal("The bird", action.Subject?.Text);
        Assert.Equal("flies", action.Action.Text);
    }

    [Theory]
    [InlineData("Yeah, you guys could be partners.")]
    [InlineData("We even had inquiries from the Wisconsin State College, D. F. Costello, Prof.")]
    [InlineData("A sensitive Environment Canada document was found wet on an Ottawa street by someone who gave it to the CBC today.")]
    [InlineData("Public health staff will remain in touch with individuals to monitor the situation and give ongoing advice.")]
    public void AmbiguousPredicatesAreNotPromotedToCompleteParses(string text)
    {
        var sentence = Assert.Single(new Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text)).Sentences);
        Assert.False(sentence.Understood);
        Assert.Contains(sentence.Nodes, node => node is UnparsedTextNode);
    }

    [Fact]
    public void CorpusUnknownDescriptorRemainsAnIndexedPossibleEntity()
    {
        const string text = "neuroscientists have examined the neurobiological underpinnings of discrimination [7 \u2013 9];";
        var document = new Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var sentence = Assert.Single(document.Sentences);
        var entity = Assert.Single(document.Entities, item => item.Text == "the neurobiological underpinnings");
        Assert.True(entity.ContainsUnknownWords);
        Assert.True(entity.IsInferred);
        Assert.Equal(SentenceParseStatus.Partial, sentence.Status);
        Assert.DoesNotContain(sentence.Nodes, node => node is UnparsedTextNode);
    }

    [Fact]
    public void PrepositionalCandidatesInUnparsedTextAreNotConfirmedEntities()
    {
        const string text = "@ From flarnix; birds fly.";
        var document = new Parser().Parse(Tokenizer.Value.Tokenize(text));
        var sentence = Assert.Single(document.Sentences);
        Assert.False(sentence.Understood);
        var unparsed = Assert.Single(sentence.Nodes.OfType<UnparsedTextNode>());
        var fragment = Assert.Single(unparsed.Candidates.SelectMany(candidate => candidate.Nodes).OfType<PrepositionalFragmentNode>());
        Assert.True(fragment.Phrase.Object.IsInferred);
        Assert.Equal("flarnix", fragment.Phrase.Object.Text);
        Assert.DoesNotContain(document.Entities, entity => entity.Text == "flarnix");
        Assert.Contains(sentence.Nodes.OfType<ActionStatementNode>(), action => action.Subject?.Text == "birds");
    }

    [Theory]
    [InlineData("From.")]
    [InlineData("Of @.")]
    [InlineData("Oh my house.")]
    [InlineData("Oh my @.")]
    [InlineData("Well \u2013")]
    public void IncompleteExpressionsDoNotBecomeCompletedInterjectionsOrPrepositionalFragments(string text)
    {
        var sentence = Assert.Single(new Parser().Parse(Tokenizer.Value.Tokenize(text)).Sentences);
        Assert.DoesNotContain(sentence.Nodes, node => node is PrepositionalFragmentNode or InterjectionExpressionNode);
    }

    [Theory]
    [InlineData("Order out of chaos.", "Order", "chaos")]
    [InlineData("A path out of darkness.", "A path", "darkness")]
    public void CompoundPrepositionPreservesBothWords(string text, string head, string obj)
    {
        var sentence = Assert.Single(new Parser().Parse(Tokenizer.Value.Tokenize(text)).Sentences);
        Assert.True(sentence.Understood);
        var fragment = Assert.IsType<FragmentExpressionNode>(Assert.Single(sentence.Nodes));
        Assert.Equal(head, fragment.Head.Text);
        var modifier = Assert.Single(fragment.Modifiers);
        Assert.Equal("out", modifier.LeadingMarker?.Text, ignoreCase: true);
        Assert.Equal("of", modifier.Preposition.Text);
        Assert.Equal(obj, modifier.Object.Text);
        Assert.Equal("out of " + obj, text.Substring(modifier.Location.Start, modifier.Location.Length));
    }

    [Theory]
    [InlineData("You won't work.", "won't", "will", true)]
    [InlineData("You won\u2019t work.", "won\u2019t", "will", true)]
    [InlineData("You won\u02bct work.", "won\u02bct", "will", true)]
    [InlineData("She'll work.", "She'll", "will", false)]
    [InlineData("She\u2019ll work.", "She\u2019ll", "will", false)]
    [InlineData("She\u02bcll work.", "She\u02bcll", "will", false)]
    public void ContractionsPreserveOriginalSpelling(string text, string contraction, string lemma, bool negated)
    {
        var document = new Parser().Parse(Tokenizer.Value.Tokenize(text));
        var sentence = Assert.Single(document.Sentences);
        Assert.True(sentence.Understood);
        var token = Assert.Single(document.Tokens, token => token.Text == contraction);
        Assert.Equal(contraction, text.Substring(token.Location.Start, token.Location.Length));
        Assert.Equal(lemma, VerbAnalyzer.LemmaOf(token));
        Assert.Equal(negated, Assert.Single(sentence.Nodes.OfType<ActionStatementNode>()).Action.IsNegated);
    }

    [Theory]
    [InlineData("Order out of.")]
    [InlineData("Order out of @.")]
    public void IncompleteCompoundPrepositionsAreNotUnderstood(string text)
    {
        var sentence = Assert.Single(new Parser().Parse(Tokenizer.Value.Tokenize(text)).Sentences);
        Assert.False(sentence.Understood);
        Assert.Contains(sentence.Nodes, node => node is UnparsedTextNode);
    }

    public static IEnumerable<object[]> FailedInputs()
    {
        using var stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "FailedResultInputs.json"));
        var inputs = JsonSerializer.Deserialize<FailedInput[]>(stream,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("Failed-result fixture must contain an array.");
        foreach (var input in inputs)
            yield return [input.Index, input.Text, input.OriginalStatus];
    }

    [Theory]
    [MemberData(nameof(FailedInputs))]
    public void FailedResultRetainsSourceAndBoundedRecovery(int index, string text, string originalStatus)
    {
        var document = new Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        Assert.Equal(text, document.Text);
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
        var sentences = document.Sentences.ToArray();
        var coverage = DocumentCoverage.Classify(sentences, documentMode: false, 0, 0);
        if (originalStatus == "Partial")
            Assert.True(coverage is DocumentCoverageStatus.Partial or DocumentCoverageStatus.Full,
                $"Input {index} lost its previously parsed structure: {coverage}.");
        else if (originalStatus == "Unparsed")
            Assert.NotEqual(DocumentCoverageStatus.NoSentences, coverage);
        else if (originalStatus != "NoSentences")
            throw new InvalidDataException($"Unsupported original status for input {index}: {originalStatus}.");
        foreach (var sentence in sentences)
        {
            Assert.InRange(sentence.Location.Start, 0, text.Length);
            Assert.InRange(sentence.Location.End, sentence.Location.Start, text.Length);
            Assert.Equal(text.Substring(sentence.Location.Start, sentence.Location.Length), sentence.Text);
            foreach (var unparsed in sentence.Nodes.OfType<UnparsedTextNode>())
            {
                Assert.InRange(unparsed.Location.Start, sentence.Location.Start, sentence.Location.End);
                Assert.InRange(unparsed.Location.End, unparsed.Location.Start, sentence.Location.End);
                Assert.False(sentence.Understood);
                foreach (var candidate in unparsed.Candidates)
                {
                    Assert.InRange(candidate.Location.Start, unparsed.Location.Start, unparsed.Location.End);
                    Assert.InRange(candidate.Location.End, candidate.Location.Start, unparsed.Location.End);
                    Assert.NotEmpty(candidate.Nodes);
                }
            }
        }
    }

    [Theory]
    [InlineData(295, "That", "topples", "over")]
    [InlineData(465, "The list", "goes", "on and on")]
    public void TerminalParticlesStayWithTheirActions(int index, string subject, string verb, string particle)
    {
        var text = (string)FailedInputs().Single(item => (int)item[0] == index)[1];
        var sentence = Assert.Single(new Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text)).Sentences);
        Assert.True(sentence.Understood);
        var action = Assert.Single(sentence.Nodes.OfType<ActionStatementNode>());
        Assert.Equal(subject, action.Subject?.Text);
        Assert.Equal(verb, action.Action.Text);
        var adjunct = Assert.Single(action.Adjuncts);
        Assert.Equal(particle, string.Concat(adjunct.Tokens.Select(token => token.Text)));
        Assert.Equal(particle, text.Substring(adjunct.Location.Start, adjunct.Location.Length));
        Assert.Empty(action.Modifiers);
    }

    [Fact]
    public void PrepositionWithAnObjectIsNotAStandaloneParticle()
    {
        var sentence = Assert.Single(new Parser().Parse(Tokenizer.Value.Tokenize("She looked over the wall.")).Sentences);
        var action = Assert.Single(sentence.Nodes.OfType<ActionStatementNode>());
        var modifier = Assert.Single(action.Modifiers);
        Assert.Equal("over", modifier.Preposition.Text);
        Assert.Equal("the wall", modifier.Object.Text);
        Assert.Empty(action.Adjuncts);
    }

    [Fact]
    public void TerminalParticleBelongsToTheInfinitive()
    {
        const string text = "She wants to speak out.";
        var sentence = Assert.Single(new Parser().Parse(Tokenizer.Value.Tokenize(text)).Sentences);
        var action = Assert.Single(sentence.Nodes.OfType<ActionStatementNode>());
        var infinitive = Assert.Single(action.Infinitives);
        Assert.Equal("speak", infinitive.Action.Text);
        Assert.Equal("out", string.Concat(Assert.Single(infinitive.Adjuncts).Tokens.Select(token => token.Text)));
        Assert.Empty(action.Adjuncts);
        Assert.Equal("to speak out", text.Substring(infinitive.Location.Start, infinitive.Location.Length));
        using var json = JsonDocument.Parse(AstJson.Serialize(new Parser().Parse(Tokenizer.Value.Tokenize(text))));
        var node = json.RootElement.GetProperty("contents")[0].GetProperty("sentences")[0]
            .GetProperty("nodes")[0].GetProperty("infinitives")[0];
        Assert.Equal("out", node.GetProperty("adjuncts")[0].GetProperty("text").GetString());
    }

    [Fact]
    public void TimeBeforeForIsACopularComplementRatherThanAVerb()
    {
        var text = (string)FailedInputs().Single(item => (int)item[0] == 841)[1];
        var sentence = Assert.Single(new Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text)).Sentences);
        var action = Assert.Single(sentence.Nodes.OfType<ActionStatementNode>());
        Assert.Equal("It", action.Subject?.Text);
        Assert.Equal("is", action.Action.Text);
        var complement = Assert.Single(action.Arguments);
        Assert.Equal(ArgumentRole.SubjectComplement, complement.Role);
        Assert.Equal("time", complement.Value.Text);
        var infinitive = Assert.Single(action.Infinitives);
        Assert.Equal("speak", infinitive.Action.Text);
        Assert.Equal("out", string.Concat(Assert.Single(infinitive.Adjuncts).Tokens.Select(token => token.Text)));
    }

    [Fact]
    public void PassiveVerbBeforeForIsNotTreatedAsACopularNoun()
    {
        var sentence = Assert.Single(new Parser().Parse(Tokenizer.Value.Tokenize("The room is locked for hours.")).Sentences);
        var action = Assert.Single(sentence.Nodes.OfType<ActionStatementNode>());
        Assert.Equal("is locked", action.Action.Text);
        Assert.Equal("hours", Assert.Single(action.Modifiers).Object.Text);
    }

    [Theory]
    [InlineData(237)]
    [InlineData(564)]
    public void AmbiguousParticleDoesNotMakeAnIncompleteClauseUnderstood(int index)
    {
        var text = (string)FailedInputs().Single(item => (int)item[0] == index)[1];
        var sentence = Assert.Single(new Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text)).Sentences);
        Assert.False(sentence.Understood);
        Assert.Contains(sentence.Nodes, node => node is UnparsedTextNode);
    }

    [Fact]
    public void PrepositionalLeadInAndModalDoNotBecomePartOfTheSubject()
    {
        var text = (string)FailedInputs().Single(item => (int)item[0] == 702)[1];
        var sentence = Assert.Single(new Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text)).Sentences);
        Assert.True(sentence.Understood);
        var action = Assert.Single(sentence.Nodes.OfType<ActionStatementNode>());
        Assert.Equal("I", action.Subject?.Text);
        Assert.Equal("may reconsider", action.Action.Text);
        var leadIn = Assert.Single(action.LeadIns);
        Assert.Equal("After that", string.Concat(leadIn.Tokens.Select(token => token.Text)));
        Assert.Equal("After", leadIn.Phrase?.Preposition.Text);
        Assert.Equal("that", leadIn.Phrase?.Object.Text);
    }

    [Theory]
    [InlineData(169, "Oh yeah")]
    [InlineData(278, "Oh")]
    [InlineData(290, "Oh")]
    [InlineData(297, "Oh")]
    [InlineData(357, "Oh")]
    public void StandaloneInterjectionsHaveTheirOwnNode(int index, string expected)
    {
        var text = (string)FailedInputs().Single(item => (int)item[0] == index)[1];
        var tokens = Tokenizer.Value.Tokenize(text);
        var documents = new[]
        {
            new Parser().Parse(tokens),
            new Parser().Parse(new GrammarParser().Parse(tokens)),
            new Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text))
        };
        foreach (var document in documents)
        {
            var sentence = Assert.Single(document.Sentences);
            Assert.True(sentence.Understood);
            var interjection = Assert.IsType<InterjectionExpressionNode>(Assert.Single(sentence.Nodes));
            Assert.Equal(expected, interjection.Text);
            Assert.Equal(expected, text.Substring(interjection.Location.Start, interjection.Location.Length));
            Assert.Empty(document.Entities);
            Assert.DoesNotContain(document.Diagnostics, diagnostic => diagnostic.Code == "unparsed-sentence");
            using var json = JsonDocument.Parse(AstJson.Serialize(document));
            var node = json.RootElement.GetProperty("contents")[0].GetProperty("sentences")[0].GetProperty("nodes")[0];
            Assert.Equal("Interjection", node.GetProperty("type").GetString());
            Assert.Equal(expected, node.GetProperty("text").GetString());
        }
    }

    [Fact]
    public void AnInterjectionPrefixPreservesTheFollowingClause()
    {
        var text = (string)FailedInputs().Single(item => (int)item[0] == 350)[1];
        var document = new Parser().Parse(Tokenizer.Value.Tokenize(text));
        var sentence = Assert.Single(document.Sentences);
        Assert.True(sentence.Understood);
        Assert.DoesNotContain(sentence.Nodes, node => node is InterjectionExpressionNode);
        var action = Assert.Single(sentence.Nodes.OfType<ActionStatementNode>());
        Assert.Equal("it's", action.Subject?.Text);
        Assert.Equal("it's", action.Action.Text);
        Assert.Equal("Yeah", string.Concat(Assert.Single(action.LeadIns).Tokens.Select(token => token.Text)));
        Assert.Equal("out", string.Concat(Assert.Single(action.Adjuncts).Tokens.Select(token => token.Text)));
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Fact]
    public void DefinitionListFallbackExposesTentativeSentenceFragments()
    {
        var text = (string)FailedInputs().Single(item => (int)item[0] == 611)[1];
        var document = new Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        Assert.Empty(document.Sentences);
        Assert.Empty(document.Entities);
        var block = Assert.IsType<OtherBlockNode>(Assert.Single(document.Contents));
        Assert.Equal("DefinitionListBlock", block.Detail);
        var unparsed = Assert.Single(block.Unparsed);
        Assert.Equal(text, text.Substring(unparsed.Location.Start, unparsed.Location.Length));
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(unparsed.Candidates[0].Nodes));
        Assert.Equal("You", action.Subject?.Text);
        Assert.Equal("realize", action.Action.Text);
        var fragment = Assert.IsType<FragmentExpressionNode>(Assert.Single(unparsed.Candidates[1].Nodes));
        Assert.Equal("no mites", fragment.Head.Text);
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        var candidates = json.RootElement.GetProperty("contents")[0].GetProperty("unparsed")[0].GetProperty("candidates");
        Assert.Equal(2, candidates.GetArrayLength());
        Assert.Equal("UnparsedCandidate", candidates[0].GetProperty("type").GetString());
    }

    [Fact]
    public void DefinitionListCandidatesDoNotParseInlineCode()
    {
        const string text = "`birds fly`: cats sleep.";
        var document = new Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var block = Assert.IsType<OtherBlockNode>(Assert.Single(document.Contents));
        var unparsed = Assert.Single(block.Unparsed);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(Assert.Single(unparsed.Candidates).Nodes));
        Assert.Equal("cats", action.Subject?.Text);
        Assert.Equal("sleep", action.Action.Text);
        Assert.Empty(document.Entities);
    }
}
