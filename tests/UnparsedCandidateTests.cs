using System.Text.Json;
using HIVE;
using Xunit;

public sealed class UnparsedCandidateTests
{
    private static readonly Lazy<Tokenizer> Tokenizer = new(() =>
        new Tokenizer(new WordMatcher(WordNetReader.Read(
            Path.Combine(AppContext.BaseDirectory, "english-wordnet-2025", "oewn2025")))));

    private static DocumentNode Parse(string text) => new Parser().Parse(Tokenizer.Value.Tokenize(text));

    public static IEnumerable<object[]> SymbolSeparatedClauses()
    {
        var clauses = new (string Text, string Subject, string Verb)[]
        {
            ("birds fly", "birds", "fly"),
            ("cats sleep", "cats", "sleep"),
            ("dogs bark", "dogs", "bark"),
            ("the child reads", "the child", "reads"),
            ("the teacher writes", "the teacher", "writes"),
            ("the dog sleeps", "the dog", "sleeps"),
            ("the red bird sings", "the red bird", "sings"),
            ("she reads a book", "she", "reads"),
            ("the baby cried", "the baby", "cried"),
            ("the sun shines", "the sun", "shines"),
            ("Zogblor reads", "Zogblor", "reads"),
            ("flarnix sleeps", "flarnix", "sleeps")
        };
        foreach (var separator in new[] { "#", "@", "/", "+", "=", "%", "|", "\u2014", "\u2013" })
            foreach (var clause in clauses)
                yield return [clause.Text, clause.Subject, clause.Verb, separator];
    }

    [Theory]
    [MemberData(nameof(SymbolSeparatedClauses))]
    public void SymbolSeparatedRecoveryRemainsTentativeAndSourceBacked(
        string clause, string subject, string verb, string separator)
    {
        var text = $"@ {clause} {separator} cats sleep.";
        var document = Parse(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.False(sentence.Understood);
        var unparsed = Assert.Single(sentence.Nodes.OfType<UnparsedTextNode>());
        var first = unparsed.Candidates[0];
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(first.Nodes));
        Assert.Equal(subject, action.Subject?.Text);
        Assert.Equal(verb, action.Action.Text);
        Assert.Equal(clause, text.Substring(first.Location.Start, first.Location.Length));
        Assert.Empty(document.Entities);
    }

    [Theory]
    [InlineData("@ birds fly, cats sleep.", "birds", "fly", "cats", "sleep")]
    [InlineData("@ dogs bark, the child reads.", "dogs", "bark", "the child", "reads")]
    [InlineData("@ she reads a book # birds fly.", "she", "reads", "birds", "fly")]
    [InlineData("@ the red bird sings / the small dog barks.", "the red bird", "sings", "the small dog", "barks")]
    [InlineData("@ Zogblor reads, flarnix sleeps.", "Zogblor", "reads", "flarnix", "sleeps")]
    [InlineData("@ [birds fly], \"cats sleep\".", "birds", "fly", "cats", "sleep")]
    [InlineData("@ (dogs bark) + {birds fly}.", "dogs", "bark", "birds", "fly")]
    [InlineData("@ she has read the book, they have opened the door.", "she", "has read", "they", "have opened")]
    [InlineData("@ the dog sleeps in the house, the child reads a book.", "the dog", "sleeps", "the child", "reads")]
    [InlineData("@ Dr. Zogblor reads, the dog sleeps.", "Dr. Zogblor", "reads", "the dog", "sleeps")]
    public void UnsupportedTextContainsOrderedTentativeClauses(
        string text, string firstSubject, string firstVerb, string secondSubject, string secondVerb)
    {
        var document = Parse(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.False(sentence.Understood);
        Assert.Equal(sentence.Literals.Count == 0 ? SentenceParseStatus.Unparsed : SentenceParseStatus.Partial, sentence.Status);
        var unparsed = Assert.IsType<UnparsedTextNode>(Assert.Single(sentence.Nodes));
        Assert.Equal(2, unparsed.Candidates.Count);
        var first = Assert.IsType<ActionStatementNode>(Assert.Single(unparsed.Candidates[0].Nodes));
        var second = Assert.IsType<ActionStatementNode>(Assert.Single(unparsed.Candidates[1].Nodes));
        Assert.Equal(firstSubject, first.Subject?.Text);
        Assert.Equal(firstVerb, first.Action.Text);
        Assert.Equal(secondSubject, second.Subject?.Text);
        Assert.Equal(secondVerb, second.Action.Text);
        Assert.True(unparsed.Candidates[0].Location.End <= unparsed.Candidates[1].Location.Start);
        Assert.All(unparsed.Candidates, candidate =>
        {
            Assert.True(candidate.Location.Start >= unparsed.Location.Start);
            Assert.True(candidate.Location.End <= unparsed.Location.End);
            Assert.Equal(text.Substring(candidate.Location.Start, candidate.Location.Length),
                text.Substring(candidate.Nodes[0].Location.Start, candidate.Nodes[0].Location.Length));
        });
        Assert.Empty(document.Entities);
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == "unparsed-sentence");
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Fact]
    public void CandidateFragmentsAndClausesRemainInsideUnparsedRange()
    {
        const string text = "She reads while @ the flarnix, [Zogblor sleeps].";
        var document = Parse(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.False(sentence.Understood);
        var unparsed = Assert.Single(sentence.Nodes.OfType<UnparsedTextNode>());
        var fragment = Assert.Single(unparsed.Candidates.SelectMany(candidate => candidate.Nodes).OfType<FragmentExpressionNode>());
        Assert.Equal("the flarnix", fragment.Head.Text);
        Assert.True(fragment.Head.IsInferred);
        var action = Assert.Single(unparsed.Candidates.SelectMany(candidate => candidate.Nodes).OfType<ActionStatementNode>());
        Assert.Equal("Zogblor", action.Subject?.Text);
        Assert.Equal("sleeps", action.Action.Text);
        Assert.DoesNotContain(document.Entities, entity => entity.Text is "the flarnix" or "Zogblor");
        Assert.Equal(" while @ the flarnix, [Zogblor sleeps].",
            text.Substring(unparsed.Location.Start, unparsed.Location.Length));
    }

    [Fact]
    public void UnparsedJsonIncludesExactTextAndOptionalLocations()
    {
        const string text = "@ flarnix sleeps, birds fly.";
        var document = Parse(text);
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        var sentence = json.RootElement.GetProperty("contents")[0].GetProperty("sentences")[0];
        Assert.Equal("Unparsed", sentence.GetProperty("status").GetString());
        var unparsed = sentence.GetProperty("nodes")[0];
        Assert.Equal("UnparsedText", unparsed.GetProperty("type").GetString());
        Assert.Equal(text, unparsed.GetProperty("text").GetString());
        Assert.False(unparsed.TryGetProperty("location", out _));
        var candidate = unparsed.GetProperty("candidates")[0];
        Assert.Equal("UnparsedCandidate", candidate.GetProperty("type").GetString());
        Assert.Equal("flarnix sleeps", candidate.GetProperty("text").GetString());
        Assert.False(candidate.TryGetProperty("location", out _));
        using var located = JsonDocument.Parse(AstJson.Serialize(document, new AstJsonOptions(IncludeLocations: true)));
        var locatedUnparsed = located.RootElement.GetProperty("contents")[0].GetProperty("sentences")[0].GetProperty("nodes")[0];
        var unparsedLocation = locatedUnparsed.GetProperty("location");
        Assert.Equal(text, text.Substring(unparsedLocation.GetProperty("start").GetInt32(), unparsedLocation.GetProperty("length").GetInt32()));
        var location = locatedUnparsed.GetProperty("candidates")[0].GetProperty("location");
        Assert.Equal("flarnix sleeps", text.Substring(location.GetProperty("start").GetInt32(), location.GetProperty("length").GetInt32()));
        var subject = candidate.GetProperty("nodes")[0].GetProperty("subject");
        Assert.True(subject.GetProperty("isInferred").GetBoolean());
        Assert.False(subject.TryGetProperty("mentionId", out _));
        Assert.Empty(json.RootElement.GetProperty("entities").EnumerateArray());
    }

    [Fact]
    public void UnsupportedStepBlockShowsSourceAndTentativeFormattedClause()
    {
        const string text = "Step 1: **Birds fly.**";
        var document = new Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        var block = json.RootElement.GetProperty("contents")[0];
        Assert.Equal("DefinitionListBlock", block.GetProperty("detail").GetString());
        var unparsed = block.GetProperty("unparsed")[0];
        Assert.Equal(text, unparsed.GetProperty("text").GetString());
        Assert.Contains(unparsed.GetProperty("candidates").EnumerateArray(),
            candidate => candidate.GetProperty("text").GetString() == "Birds fly");
        Assert.Empty(document.Sentences);
    }

    [Fact]
    public void RangeOnlyMarkdownFallbackSerializesExactSourceText()
    {
        const string text = "> \U0001F600 unsupported text\r\n> More text.\r\n";
        var document = new Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var unparsed = Assert.Single(DocumentCoverage.UnparsedBlocks(document));
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        var result = json.RootElement.GetProperty("contents")[0].GetProperty("unparsed")[0];
        Assert.Equal(text.Substring(unparsed.Location.Start, unparsed.Location.Length), result.GetProperty("text").GetString());
        Assert.False(result.TryGetProperty("location", out _));
    }

    [Fact]
    public void CandidateScanningDoesNotInterpretOpaqueMarkdown()
    {
        const string text = "@ `flarnix sleeps` # birds fly.";
        var document = new Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var sentence = Assert.Single(document.Sentences);
        var unparsed = Assert.Single(sentence.Nodes.OfType<UnparsedTextNode>());
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(Assert.Single(unparsed.Candidates).Nodes));
        Assert.Equal("birds", action.Subject?.Text);
        Assert.Equal("fly", action.Action.Text);
        Assert.Contains(sentence.Tokens, token => token.Kind == TokenKind.Opaque && token.Text.Contains("flarnix"));
    }

    [Theory]
    [InlineData("@#$")]
    [InlineData("@ 123 # 456")]
    [InlineData("@ () [] {}")]
    [InlineData("@ \"\"")]
    [InlineData("@ + = /")]
    public void UnparsedNonWordsDoNotBecomeCandidateEntities(string text)
    {
        var document = Parse(text);
        var sentence = Assert.Single(document.Sentences);
        var unparsed = Assert.IsType<UnparsedTextNode>(Assert.Single(sentence.Nodes));
        Assert.Empty(unparsed.Candidates);
        Assert.Empty(document.Entities);
        Assert.False(unparsed.CandidateScanTruncated);
    }

    [Fact]
    public void CandidateScanningReportsItsSegmentLimit()
    {
        var text = "@ " + string.Join(" @ ", Enumerable.Repeat("birds fly", 70)) + ".";
        var sentence = Assert.Single(Parse(text).Sentences);
        var unparsed = Assert.Single(sentence.Nodes.OfType<UnparsedTextNode>());
        Assert.Equal(64, unparsed.Candidates.Count);
        Assert.True(unparsed.CandidateScanTruncated);
        Assert.False(sentence.Understood);
        using var json = JsonDocument.Parse(AstJson.Serialize(Parse(text)));
        Assert.True(json.RootElement.GetProperty("contents")[0].GetProperty("sentences")[0]
            .GetProperty("nodes")[0].GetProperty("candidateScanTruncated").GetBoolean());
    }

    [Fact]
    public void OversizedCandidateIsSkippedAndLaterSegmentsAreStillExamined()
    {
        var text = "@ " + string.Concat(Enumerable.Repeat("birds ", 130)) + "fly, cats sleep.";
        var unparsed = Assert.Single(Assert.Single(Parse(text).Sentences).Nodes.OfType<UnparsedTextNode>());
        Assert.True(unparsed.CandidateScanTruncated);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(Assert.Single(unparsed.Candidates).Nodes));
        Assert.Equal("cats", action.Subject?.Text);
        Assert.Equal("sleep", action.Action.Text);
    }

    [Fact]
    public void CandidateScannerReportsAPartiallyOverlappingToken()
    {
        const string text = "@ bird";
        var tokens = Tokenizer.Value.Tokenize(text);
        var grammarSentence = new GrammarSentence(new Location(0, text.Length), tokens)
        {
            UnparsedLocation = new Location(1, 3)
        };
        var grammar = new GrammarResult(new GrammarDocument(new Location(0, text.Length),
            [new GrammarParagraph(new Location(0, text.Length), [grammarSentence])]), []);
        var unparsed = Assert.Single(Assert.Single(new Parser().Parse(grammar).Sentences).Nodes.OfType<UnparsedTextNode>());
        Assert.True(unparsed.CandidateScanTruncated);
        Assert.Empty(unparsed.Candidates);
    }

    [Fact]
    public void CandidateSnippetsCanRepresentInfinitivesWithoutInventingSubjects()
    {
        const string text = "@ to read the flarnix, birds fly.";
        var document = Parse(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.False(sentence.Understood);
        var unparsed = Assert.Single(sentence.Nodes.OfType<UnparsedTextNode>());
        var infinitive = Assert.IsType<InfinitiveExpressionNode>(Assert.Single(unparsed.Candidates[0].Nodes));
        Assert.Equal("read", infinitive.Action.Text);
        Assert.False(infinitive.Action.IsFinite);
        Assert.Equal("the flarnix", infinitive.Object?.Text);
        Assert.True(infinitive.Object?.IsInferred);
        Assert.Empty(document.Entities);
    }

    [Fact]
    public void CandidateAnalysisAgreesAcrossBothGrammarEntryPoints()
    {
        const string text = "@ birds fly, flarnix sleeps; dogs bark.";
        var tokens = Tokenizer.Value.Tokenize(text);
        var direct = new Parser().Parse(tokens);
        var compatibility = new Parser().Parse(new GrammarParser().Parse(tokens));
        foreach (var document in new[] { direct, compatibility })
        {
            var sentence = Assert.Single(document.Sentences);
            Assert.False(sentence.Understood);
            var unparsed = Assert.Single(sentence.Nodes.OfType<UnparsedTextNode>());
            Assert.Equal(new[] { "fly", "sleeps" }, unparsed.Candidates
                .SelectMany(candidate => candidate.Nodes).OfType<ActionStatementNode>().Select(node => node.Action.Text));
            Assert.Equal("bark", Assert.Single(sentence.Nodes.OfType<ActionStatementNode>()).Action.Text);
        }
    }

    [Theory]
    [InlineData("flarnix")]
    [InlineData("zorvex")]
    [InlineData("plimble")]
    [InlineData("quorvix")]
    [InlineData("blorvane")]
    [InlineData("trivnax")]
    [InlineData("smevlor")]
    [InlineData("drimvex")]
    [InlineData("glorvix")]
    [InlineData("norbex")]
    [InlineData("flindrox")]
    [InlineData("vornax")]
    [InlineData("zembrix")]
    [InlineData("quindrelx")]
    [InlineData("tharnix")]
    [InlineData("brivnox")]
    [InlineData("klorvex")]
    [InlineData("mivnara")]
    [InlineData("praxvorn")]
    [InlineData("xelvorn")]
    public void UnknownWordsCanBeInferredInDifferentEntityRoles(string word)
    {
        Assert.Equal(TokenKind.UnknownWord, Assert.Single(Tokenizer.Value.Tokenize(word)).Kind);
        var subjectDocument = Parse($"The {word} sleeps.");
        var subjectSentence = Assert.Single(subjectDocument.Sentences);
        var subject = Assert.IsType<ActionStatementNode>(Assert.Single(subjectSentence.Nodes)).Subject!;
        Assert.Equal(word, subject.Head?.Text);
        Assert.True(subject.IsInferred);
        Assert.Equal(SentenceParseStatus.Partial, subjectSentence.Status);
        Assert.Contains(subjectDocument.Diagnostics, diagnostic => diagnostic.Code == "unknown-word" && diagnostic.Text == word);
        Assert.Contains(subjectDocument.Entities, entity => ReferenceEquals(entity, subject));

        var objectDocument = Parse($"She reads the {word}.");
        var objectSentence = Assert.Single(objectDocument.Sentences);
        var argument = Assert.Single(Assert.IsType<ActionStatementNode>(Assert.Single(objectSentence.Nodes)).Arguments);
        Assert.Equal(ArgumentRole.DirectObject, argument.Role);
        Assert.Equal(word, argument.Value.Head?.Text);
        Assert.True(argument.Value.IsInferred);
        Assert.Equal(SentenceParseStatus.Partial, objectSentence.Status);
        Assert.Contains(objectDocument.Entities, entity => ReferenceEquals(entity, argument.Value));

        var modifiedDocument = Parse($"She sleeps near the {word}.");
        var modifierSentence = Assert.Single(modifiedDocument.Sentences);
        var modifier = Assert.Single(Assert.IsType<ActionStatementNode>(Assert.Single(modifierSentence.Nodes)).Modifiers);
        Assert.Equal(word, modifier.Object.Head?.Text);
        Assert.True(modifier.Object.IsInferred);
        Assert.Equal(SentenceParseStatus.Partial, modifierSentence.Status);
    }

    [Theory]
    [InlineData("Zogblor Varnell")]
    [InlineData("Flarnix Zorvex")]
    [InlineData("Quorvix Plimble")]
    [InlineData("Blorvane Trivnax")]
    [InlineData("Smevlor Drimvex")]
    [InlineData("Glorvix Norbex")]
    [InlineData("Flindrox Vornax")]
    [InlineData("Zembrix Tharnix")]
    [InlineData("Brivnox Klorvex")]
    [InlineData("Mivnara Praxvorn")]
    public void MultiwordUnknownNamesStaySourceBackedAndLinkAsCandidates(string name)
    {
        var text = $"{name} sleeps. {name} reads.";
        var document = Parse(text);
        var subjects = document.Sentences.SelectMany(sentence => sentence.Nodes).OfType<ActionStatementNode>()
            .Select(action => action.Subject!).ToArray();
        Assert.Equal(2, subjects.Length);
        Assert.All(subjects, subject =>
        {
            Assert.Equal(name, subject.Text);
            Assert.True(subject.ContainsUnknownWords);
            Assert.Equal(name, text.Substring(subject.Location.Start, subject.Location.Length));
        });
        Assert.Same(subjects[0], Assert.Single(subjects[1].CandidateAntecedents));
        Assert.All(name.Split(' '), word =>
            Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == "unknown-word" && diagnostic.Text == word));
    }

    [Theory]
    [InlineData("flarnix")]
    [InlineData("zorvex")]
    [InlineData("plimble")]
    [InlineData("quorvix")]
    [InlineData("blorvane")]
    [InlineData("trivnax")]
    [InlineData("smevlor")]
    [InlineData("drimvex")]
    [InlineData("glorvix")]
    [InlineData("norbex")]
    public void UnknownIndefiniteAndDefiniteMentionsLinkOnlyAsCandidates(string word)
    {
        var document = Parse($"A {word} sleeps. The {word} sleeps.");
        var entities = document.Entities.Where(entity => entity.Head?.Text == word).ToArray();
        Assert.Equal(2, entities.Length);
        Assert.All(entities, entity => Assert.True(entity.IsInferred));
        Assert.Empty(entities[0].CandidateAntecedents);
        Assert.Same(entities[0], Assert.Single(entities[1].CandidateAntecedents));
        Assert.All(document.Sentences, sentence => Assert.Equal(SentenceParseStatus.Partial, sentence.Status));
    }

    [Fact]
    public void LongMalformedSentenceKeepsNamesGroupsQuotesAndCandidateOrder()
    {
        const string text = "@ Zogblor reads a book, flarnix sleeps, \"birds fly; cats sleep\", " +
            "[dogs bark, Dr. Varnell writes], {the child reads, the dog sleeps}, she sings.";
        var document = Parse(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.False(sentence.Understood);
        var unparsed = Assert.Single(sentence.Nodes.OfType<UnparsedTextNode>());
        var actions = unparsed.Candidates.SelectMany(candidate => candidate.Nodes).OfType<ActionStatementNode>().ToArray();
        Assert.Equal(new[] { "Zogblor", "flarnix", "birds", "cats", "dogs", "Dr. Varnell", "the child", "the dog", "she" },
            actions.Select(action => action.Subject?.Text));
        Assert.Equal(new[] { "reads", "sleeps", "fly", "sleep", "bark", "writes", "reads", "sleeps", "sings" },
            actions.Select(action => action.Action.Text));
        Assert.All(unparsed.Candidates, candidate => Assert.InRange(candidate.Location.Start, unparsed.Location.Start, unparsed.Location.End));
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \t\r\n")]
    [InlineData("@@@")]
    [InlineData("!!??...")]
    [InlineData("((((((((")]
    [InlineData("]]]]}}}}")]
    [InlineData("@ [one, two; (three")]
    [InlineData("@ one ) two ] three }")]
    [InlineData("@ \"unterminated; birds fly")]
    [InlineData("@ “mismatched\"; cats sleep")]
    [InlineData("@ \\\\\"escaped\\\\\" / words")]
    [InlineData("@ abc123-def456 : foo_bar")]
    [InlineData("@ 1,000.20e-3 + .5%")]
    [InlineData("@ 2024-02-29 / 12:30 PM")]
    [InlineData("@ [1 - 3] ## [@citation]")]
    [InlineData("@ 😀 😺 🦋")]
    [InlineData("😀 @ flarnix sleeps, Zogblor reads.")]
    [InlineData("@ \u0301 \u200d \u2028 words")]
    [InlineData("@ cat,,,dog;;;bird")]
    [InlineData("@\t\tbirds\tfly,\tcats\tsleep.")]
    [InlineData("  @ birds fly ;  \r\n cats sleep  ")]
    [InlineData("@ /\\/\\/\\ # @ + = - :")]
    [InlineData("@ a(b[c{d<e>f}g]h)i")]
    [InlineData("@ \"one; [two, {three}]\"; birds fly.")]
    [InlineData("@ a & b - c : d")]
    [InlineData("@ \0 x \u0001 y")]
    [InlineData("I... I... I...")]
    [InlineData("Mr. X. Dr. Zogblor sleeps.")]
    [InlineData("@ nooooooootawordzzzzz, flarnix, Zogblor")]
    [InlineData("@ αβγ δέλτα, 東京, café")]
    [InlineData("@ the the the the")]
    [InlineData("@ and or but because while")]
    [InlineData("@ 0/0/0 99:99 PM 999999999999999999999999999999999999")]
    [InlineData("@ a...b?c!d")]
    [InlineData("@ a—b – c -- d")]
    [InlineData("@ a & (b; c] ; birds fly.")]
    [InlineData("@ \"a \\\"; b\"; cats sleep.")]
    [InlineData("@ .5, -12.5 °C, 100%")]
    [InlineData("@ file.name@example.test")]
    [InlineData("@ [a, b], {c; d}, \"e, f\".")]
    public void MalformedInputPreservesTextAndAllCandidateSpans(string text)
    {
        var document = Parse(text);
        Assert.Equal(text, document.Text);
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
        var position = 0;
        foreach (var token in document.Tokens)
        {
            Assert.Equal(position, token.Location.Start);
            Assert.Equal(token.Text, text.Substring(token.Location.Start, token.Location.Length));
            position = token.Location.End;
        }
        Assert.Equal(text.Length, position);
        foreach (var sentence in document.Sentences)
        {
            Assert.Equal(sentence.Text, text.Substring(sentence.Location.Start, sentence.Location.Length));
            foreach (var unparsed in sentence.Nodes.OfType<UnparsedTextNode>())
            {
                var previous = unparsed.Location.Start;
                foreach (var candidate in unparsed.Candidates)
                {
                    Assert.True(candidate.Location.Start >= previous);
                    Assert.True(candidate.Location.End <= unparsed.Location.End);
                    Assert.NotEmpty(candidate.Nodes);
                    Assert.All(candidate.Nodes, node =>
                    {
                        Assert.True(node.Location.Start >= candidate.Location.Start);
                        Assert.True(node.Location.End <= candidate.Location.End);
                    });
                    previous = candidate.Location.End;
                }
            }
        }
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        Assert.Equal(text, json.RootElement.GetProperty("text").GetString());
    }
}
