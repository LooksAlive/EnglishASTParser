using System.Text.Json;
using HIVE;
using Xunit;

public sealed class RecoveryEntityTests
{
    private static readonly Lazy<Tokenizer> Tokenizer = new(() =>
        new Tokenizer(new WordMatcher(WordNetReader.Read(
            Path.Combine(AppContext.BaseDirectory, "english-wordnet-2025", "oewn2025")))));

    private static DocumentNode Parse(string text) => new Parser().Parse(Tokenizer.Value.Tokenize(text));

    [Theory]
    [InlineData("birds fly", "birds", "fly")]
    [InlineData("cats sleep", "cats", "sleep")]
    [InlineData("dogs bark", "dogs", "bark")]
    [InlineData("the child reads", "the child", "reads")]
    [InlineData("the teacher writes", "the teacher", "writes")]
    [InlineData("the dog sleeps", "the dog", "sleeps")]
    [InlineData("the cat eats", "the cat", "eats")]
    [InlineData("she reads a book", "she", "reads")]
    [InlineData("he opened the door", "he", "opened")]
    [InlineData("the children played", "the children", "played")]
    [InlineData("the red bird sings", "the red bird", "sings")]
    [InlineData("the small dog barks", "the small dog", "barks")]
    [InlineData("the students study", "the students", "study")]
    [InlineData("the baby cried", "the baby", "cried")]
    [InlineData("the sun shines", "the sun", "shines")]
    [InlineData("the old teacher wrote a letter", "the old teacher", "wrote")]
    [InlineData("the dog chased the cat", "the dog", "chased")]
    [InlineData("the child ate an apple", "the child", "ate")]
    [InlineData("the cat sleeps in the house", "the cat", "sleeps")]
    [InlineData("the children played in the garden", "the children", "played")]
    [InlineData("she has read the book", "she", "has read")]
    [InlineData("the child is reading a book", "the child", "is reading")]
    [InlineData("they have opened the door", "they", "have opened")]
    [InlineData("the dog was chasing the cat", "the dog", "was chasing")]
    [InlineData("she will read the book", "she", "will read")]
    public void RecoversIndependentClauseAfterUnsupportedText(string continuation, string subject, string verb)
    {
        var text = $"She reads while @ singing; {continuation}.";
        var document = Parse(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.False(sentence.Understood);
        Assert.Equal(SentenceParseStatus.Partial, sentence.Status);
        Assert.Collection(sentence.Nodes,
            node => Assert.Equal("reads", Assert.IsType<ActionStatementNode>(node).Action.Text),
            node => Assert.Equal(" while @ singing;", text.Substring(node.Location.Start, node.Location.Length)),
            node =>
            {
                var action = Assert.IsType<ActionStatementNode>(node);
                Assert.Equal(subject, action.Subject?.Text);
                Assert.Equal(verb, action.Action.Text);
            });
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == "unparsed-sentence");
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Theory]
    [InlineData("@ broken; birds fly.", "birds", "fly")]
    [InlineData("@ broken; cats sleep.", "cats", "sleep")]
    [InlineData("@ broken; the dog barks.", "the dog", "barks")]
    [InlineData("@ broken; she reads a book.", "she", "reads")]
    [InlineData("@ broken; the red bird sings.", "the red bird", "sings")]
    public void RecoversWhenFirstSegmentHasNoParsedPrefix(string text, string subject, string verb)
    {
        var document = Parse(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.False(sentence.Understood);
        Assert.Collection(sentence.Nodes,
            node => Assert.Equal("@ broken;", text.Substring(node.Location.Start, node.Location.Length)),
            node =>
            {
                var action = Assert.IsType<ActionStatementNode>(node);
                Assert.Equal(subject, action.Subject?.Text);
                Assert.Equal(verb, action.Action.Text);
            });
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Fact]
    public void RecoveryContinuesAcrossMultipleBadAndGoodSegments()
    {
        const string text = "She reads while @ singing; birds fly; @ broken; cats sleep; dogs bark.";
        var document = Parse(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.False(sentence.Understood);
        Assert.Equal(new[] { "reads", "fly", "sleep", "bark" },
            sentence.Nodes.OfType<ActionStatementNode>().Select(node => node.Action.Text));
        Assert.Equal(new[] { " while @ singing;", " @ broken;" },
            sentence.Nodes.OfType<UnparsedTextNode>().Select(node => text.Substring(node.Location.Start, node.Location.Length)));
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Theory]
    [InlineData("@ malformed")]
    [InlineData("@ #")]
    [InlineData("@ 42")]
    [InlineData("@ + 42")]
    [InlineData("@ -")]
    [InlineData("@ (x; y)")]
    [InlineData("@ [x; y]")]
    [InlineData("@ {x; y}")]
    [InlineData("@ \"x; y\"")]
    [InlineData("@ “x; y”")]
    [InlineData("@ (x; [y; z])")]
    [InlineData("@ {x; (y; z)}")]
    [InlineData("@ \"x \\\"; y\"")]
    [InlineData("@ 1,000")]
    [InlineData("@ 10:30")]
    public void RecoveryPreservesDifferentUnsupportedPrefixes(string unsupported)
    {
        var text = $"{unsupported}; birds fly.";
        var sentence = Assert.Single(Parse(text).Sentences);
        Assert.False(sentence.Understood);
        Assert.Collection(sentence.Nodes,
            node => Assert.Equal(unsupported + ";", text.Substring(node.Location.Start, node.Location.Length)),
            node => Assert.Equal("fly", Assert.IsType<ActionStatementNode>(node).Action.Text));
        Assert.Equal(text, sentence.Text);
    }

    [Theory]
    [InlineData("\"She reads while @; singing\"; birds fly.")]
    [InlineData("“She reads while @; singing”; birds fly.")]
    public void RecoveryDoesNotSplitQuotationOpenedBeforeUnparsedRemainder(string text)
    {
        var document = Parse(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.False(sentence.Understood);
        Assert.Collection(sentence.Nodes,
            node => Assert.Equal("reads", Assert.IsType<ActionStatementNode>(node).Action.Text),
            node => Assert.Contains("@; singing", text.Substring(node.Location.Start, node.Location.Length)),
            node => Assert.Equal("fly", Assert.IsType<ActionStatementNode>(node).Action.Text));
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Theory]
    [InlineData("She reads while @ \"a; b\"; birds fly.")]
    [InlineData("She reads while @ (a; b); birds fly.")]
    [InlineData("She reads while @ [a; b]; birds fly.")]
    [InlineData("She reads while @ {a; b}; birds fly.")]
    [InlineData("She reads while @ (a; [b; c]); birds fly.")]
    [InlineData("She reads while @ \"a \\\"; b\"; birds fly.")]
    [InlineData("She reads while @ “a; b”; birds fly.")]
    [InlineData("She reads while @ (a; \"b; c\"); birds fly.")]
    public void RecoveryIgnoresSemicolonsInsideBalancedGroups(string text)
    {
        var sentence = Assert.Single(Parse(text).Sentences);
        Assert.False(sentence.Understood);
        Assert.Equal(new[] { "reads", "fly" }, sentence.Nodes.OfType<ActionStatementNode>().Select(node => node.Action.Text));
        var unparsed = Assert.Single(sentence.Nodes.OfType<UnparsedTextNode>());
        Assert.EndsWith(";", text.Substring(unparsed.Location.Start, unparsed.Location.Length));
        Assert.Equal(text.LastIndexOf(';') + 1, unparsed.Location.End);
    }

    [Fact]
    public void RecoveredClausesAndGrammarCompatibilityPathShareEntityLinks()
    {
        const string text = "The cat sleeps while @ singing; the cat eats.";
        var tokens = Tokenizer.Value.Tokenize(text);
        var direct = new Parser().Parse(tokens);
        var compatibility = new Parser().Parse(new GrammarParser().Parse(tokens));
        foreach (var document in new[] { direct, compatibility })
        {
            var sentence = Assert.Single(document.Sentences);
            var actions = sentence.Nodes.OfType<ActionStatementNode>().ToArray();
            Assert.Equal(2, actions.Length);
            var first = Assert.IsType<EntityExpressionNode>(actions[0].Subject);
            var second = Assert.IsType<EntityExpressionNode>(actions[1].Subject);
            Assert.Same(first, Assert.Single(second.CandidateAntecedents));
            Assert.Contains(document.Entities, item => ReferenceEquals(item, first));
            Assert.Contains(document.Entities, item => ReferenceEquals(item, second));
            Assert.NotEqual(first.MentionId, second.MentionId);
        }
    }

    [Theory]
    [InlineData("A cat sleeps. The cat eats.", "A cat", "The cat")]
    [InlineData("An apple fell. The apple fell.", "An apple", "The apple")]
    [InlineData("A dog barks. The dog sleeps.", "A dog", "The dog")]
    [InlineData("A red bird sings. The red bird flies.", "A red bird", "The red bird")]
    [InlineData("A child reads. The child writes.", "A child", "The child")]
    [InlineData("A teacher writes. The teacher reads.", "A teacher", "The teacher")]
    [InlineData("A cat sleeps. THE CAT eats.", "A cat", "THE CAT")]
    [InlineData("Another cat sleeps. The cat eats.", "Another cat", "The cat")]
    [InlineData("A small dog barks. The small dog sleeps.", "A small dog", "The small dog")]
    [InlineData("A student reads. The student writes.", "A student", "The student")]
    [InlineData("A baby sleeps. The baby cried.", "A baby", "The baby")]
    [InlineData("A woman reads. The woman writes.", "A woman", "The woman")]
    [InlineData("A man sleeps. The man walks.", "A man", "The man")]
    [InlineData("A book fell. The book fell.", "A book", "The book")]
    [InlineData("A door opened. The door opened.", "A door", "The door")]
    [InlineData("A bird sings. The bird flies.", "A bird", "The bird")]
    public void DefiniteMentionsCanSuggestEarlierIndefiniteMentions(string text, string firstText, string secondText)
    {
        var document = Parse(text);
        var first = Assert.Single(document.Entities, entity => entity.Text == firstText);
        var second = Assert.Single(document.Entities, entity => entity.Text == secondText);
        Assert.Empty(first.CandidateAntecedents);
        Assert.Same(first, Assert.Single(second.CandidateAntecedents));
        Assert.True(first.MentionId > 0);
        Assert.True(second.MentionId > first.MentionId);

        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        var nodes = json.RootElement.GetProperty("contents")[0].GetProperty("sentences");
        var subject = nodes[1].GetProperty("nodes")[0].GetProperty("subject");
        Assert.Equal(second.MentionId, subject.GetProperty("mentionId").GetInt32());
        Assert.Equal(first.MentionId, subject.GetProperty("candidateAntecedents")[0].GetInt32());
    }

    [Theory]
    [InlineData("A cat sleeps. A cat eats.", "A cat")]
    [InlineData("A dog barks. A dog sleeps.", "A dog")]
    [InlineData("An apple fell. An apple fell.", "An apple")]
    public void IndefiniteMentionsDoNotClaimEarlierMentions(string text, string phrase)
    {
        var mentions = Parse(text).Entities.Where(entity => entity.Text == phrase).ToArray();
        Assert.Equal(2, mentions.Length);
        Assert.All(mentions, mention => Assert.Empty(mention.CandidateAntecedents));
    }

    [Fact]
    public void LaterDefiniteMentionKeepsMultiplePossibleAntecedents()
    {
        var document = Parse("A cat sleeps. A cat eats. The cat sleeps.");
        var cats = document.Entities.Where(entity => entity.Head?.Text.Equals("cat", StringComparison.OrdinalIgnoreCase) == true).ToArray();
        Assert.Equal(3, cats.Length);
        Assert.Empty(cats[0].CandidateAntecedents);
        Assert.Empty(cats[1].CandidateAntecedents);
        Assert.Equal(new[] { cats[0].MentionId, cats[1].MentionId },
            cats[2].CandidateAntecedents.Select(candidate => candidate.MentionId));
    }

    [Fact]
    public void DifferentlyModifiedMentionsAreNotTreatedAsIdenticalSurfaceForms()
    {
        var document = Parse("The cat in the garden sleeps. The cat in the house sleeps.");
        var cats = document.Entities.Where(entity => entity.Head?.Text.Equals("cat", StringComparison.OrdinalIgnoreCase) == true).ToArray();
        Assert.Equal(2, cats.Length);
        Assert.Empty(cats[1].CandidateAntecedents);
        Assert.NotEmpty(cats[0].Modifiers);
        Assert.NotEmpty(cats[1].Modifiers);
    }

    [Theory]
    [InlineData("The cat in the garden sleeps. The cat in the garden eats.")]
    [InlineData("A cat in the garden sleeps. The cat in the garden eats.")]
    [InlineData("The dog in the house sleeps. The dog in the house barks.")]
    [InlineData("A bird in the garden sings. The bird in the garden flies.")]
    public void RepeatedModifiedMentionsLinkWhenTheirCompletePhrasesMatch(string text)
    {
        var document = Parse(text);
        var actions = document.Sentences.SelectMany(sentence => sentence.Nodes).OfType<ActionStatementNode>().ToArray();
        Assert.Equal(2, actions.Length);
        var first = Assert.IsType<EntityExpressionNode>(actions[0].Subject);
        var second = Assert.IsType<EntityExpressionNode>(actions[1].Subject);
        Assert.NotEmpty(first.Modifiers);
        Assert.NotEmpty(second.Modifiers);
        Assert.Same(first, Assert.Single(second.CandidateAntecedents));
        Assert.Equal(text.Substring(first.Location.Start, first.Location.Length).Split(' ', 2)[1],
            text.Substring(second.Location.Start, second.Location.Length).Split(' ', 2)[1]);
    }

    [Theory]
    [InlineData("The cat in the garden sleeps. The cat in the house sleeps.")]
    [InlineData("A cat in the garden sleeps. The cat in the house sleeps.")]
    [InlineData("The dog in the house sleeps. The dog in the garden barks.")]
    [InlineData("The red bird sings. The small bird flies.")]
    [InlineData("A cat sleeps. The dog sleeps.")]
    [InlineData("A cat sleeps. The cats sleep.")]
    public void DistinctNounPhrasesAreNotLinkedByHeadAlone(string text)
    {
        var actions = Parse(text).Sentences.SelectMany(sentence => sentence.Nodes).OfType<ActionStatementNode>().ToArray();
        Assert.Equal(2, actions.Length);
        Assert.Empty(Assert.IsType<EntityExpressionNode>(actions[1].Subject).CandidateAntecedents);
    }

    [Fact]
    public void EntityCandidatesAreBoundedToTheMostRecentMentions()
    {
        var text = string.Concat(Enumerable.Repeat("A cat sleeps. ", 10)) + "The cat sleeps.";
        var cats = Parse(text).Entities.Where(entity => entity.Head?.Text.Equals("cat", StringComparison.OrdinalIgnoreCase) == true).ToArray();
        Assert.Equal(11, cats.Length);
        Assert.All(cats.Take(10), cat => Assert.Empty(cat.CandidateAntecedents));
        Assert.Equal(cats.Skip(2).Take(8).Select(cat => cat.MentionId),
            cats[^1].CandidateAntecedents.Select(cat => cat.MentionId));
    }

    [Fact]
    public void EntityLinksAcrossMarkdownListsAndTablesReferToAstMentions()
    {
        const string text = "- A cat sleeps.\n- The cat eats.\n\n| Animal | Action |\n| --- | --- |\n| The cat | Birds fly. |\n";
        var document = new Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var cats = document.Entities.Where(entity => entity.Head?.Text.Equals("cat", StringComparison.OrdinalIgnoreCase) == true).ToArray();
        Assert.Equal(3, cats.Length);
        Assert.Same(cats[0], Assert.Single(cats[1].CandidateAntecedents));
        Assert.Equal(new[] { cats[0].MentionId, cats[1].MentionId },
            cats[2].CandidateAntecedents.Select(candidate => candidate.MentionId));
        var indexed = DocumentTraversal.Entities(document).ToArray();
        Assert.All(cats, cat => Assert.Contains(indexed, item => ReferenceEquals(item, cat)));
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Theory]
    [InlineData("- She reads while @ singing; birds fly.\n")]
    [InlineData("| Text |\n| --- |\n| She reads while @ singing; birds fly. |\n")]
    public void RecoveryRemainsInsideItsMarkdownSourceRegion(string text)
    {
        var document = new Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var sentence = Assert.Single(document.Sentences, item => item.Text.Contains("@"));
        Assert.False(sentence.Understood);
        Assert.Equal(new[] { "reads", "fly" }, sentence.Nodes.OfType<ActionStatementNode>().Select(node => node.Action.Text));
        var unparsed = Assert.Single(sentence.Nodes.OfType<UnparsedTextNode>());
        Assert.Contains("@ singing;", text.Substring(unparsed.Location.Start, unparsed.Location.Length));
        Assert.True(unparsed.Location.Start >= sentence.Location.Start);
        Assert.True(unparsed.Location.End <= sentence.Location.End);
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Theory]
    [InlineData("- **A cat** sleeps.\n- The cat eats.\n")]
    [InlineData("- A cat sleeps.\n- **The cat** eats.\n")]
    [InlineData("- *A cat* sleeps.\n- The cat eats.\n")]
    public void EntityCandidatesDoNotDependOnMarkdownEmphasis(string text)
    {
        var document = new Parser().Parse(new MarkdownTokenizer(Tokenizer.Value).Tokenize(text));
        var cats = document.Entities.Where(entity => entity.Head?.Text.Equals("cat", StringComparison.OrdinalIgnoreCase) == true).ToArray();
        Assert.Equal(2, cats.Length);
        Assert.Same(cats[0], Assert.Single(cats[1].CandidateAntecedents));
    }

    [Theory]
    [InlineData("A cat sleeps and the cat eats.", "sleeps", "eats")]
    [InlineData("A dog barks and the dog sleeps.", "barks", "sleeps")]
    [InlineData("A bird sings and the bird flies.", "sings", "flies")]
    public void EntityCandidatesConnectSeparateCoordinatedClauses(string text, string firstVerb, string secondVerb)
    {
        var document = Parse(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.True(sentence.Understood);
        var first = Assert.IsType<ActionStatementNode>(sentence.Nodes[0]);
        var second = Assert.IsType<CoordinatedActionNode>(sentence.Nodes[1]).Statement;
        Assert.Equal(firstVerb, first.Action.Text);
        Assert.Equal(secondVerb, second.Action.Text);
        Assert.Same(first.Subject, Assert.Single(second.Subject!.CandidateAntecedents));
    }

    [Theory]
    [InlineData("\"a \\\" b\"", "a \\\" b")]
    [InlineData("\"a \\\\\"", "a \\\\")]
    [InlineData("“a \\” b”", "a \\” b")]
    public void QuotedLiteralsDistinguishEscapedAndClosingQuotes(string text, string content)
    {
        var quote = Assert.Single(LiteralParser.Parse(Tokenizer.Value.Tokenize(text)).OfType<QuotedTextLiteralNode>());
        Assert.Equal(text, quote.Text);
        Assert.Equal(content, quote.Content);
    }

    [Fact]
    public void RecoveryCanPreserveAPartialRecoveredClauseAndContinue()
    {
        const string text = "@ broken; the cat sleeps while @ singing; the cat eats.";
        var document = Parse(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.False(sentence.Understood);
        Assert.Equal(new[] { "sleeps", "eats" }, sentence.Nodes.OfType<ActionStatementNode>().Select(node => node.Action.Text));
        Assert.Equal(new[] { "@ broken;", " while @ singing;" },
            sentence.Nodes.OfType<UnparsedTextNode>().Select(node => text.Substring(node.Location.Start, node.Location.Length)));
        var cats = sentence.Nodes.OfType<ActionStatementNode>().Select(action => action.Subject!).ToArray();
        Assert.Same(cats[0], Assert.Single(cats[1].CandidateAntecedents));
    }

    [Fact]
    public void PronounsStayUnresolvedEvenWhenPreviousEntitiesAreAvailable()
    {
        var document = Parse("A cat sleeps. It eats. The cat sleeps.");
        var pronoun = Assert.Single(document.Entities, entity => entity.Text == "It");
        Assert.Empty(pronoun.CandidateAntecedents);
        var cats = document.Entities.Where(entity => entity.Head?.Text.Equals("cat", StringComparison.OrdinalIgnoreCase) == true).ToArray();
        Assert.Equal(2, cats.Length);
        Assert.Same(cats[0], Assert.Single(cats[1].CandidateAntecedents));
    }

    [Fact]
    public void EntityReferencesIncludeNestedRolesAndRecoveredStatements()
    {
        const string text = "The cat sees the dog in the garden while @ singing; the dog sleeps.";
        var document = Parse(text);
        var actions = Assert.Single(document.Sentences).Nodes.OfType<ActionStatementNode>().ToArray();
        Assert.Equal(2, actions.Length);
        var cat = Assert.IsType<EntityExpressionNode>(actions[0].Subject);
        var dog = Assert.Single(actions[0].Arguments, argument => argument.Role == ArgumentRole.DirectObject).Value;
        var garden = Assert.Single(actions[0].Modifiers).Object;
        var recoveredDog = Assert.IsType<EntityExpressionNode>(actions[1].Subject);
        Assert.Same(dog, Assert.Single(recoveredDog.CandidateAntecedents));
        Assert.All(new[] { cat, dog, garden, recoveredDog }, entity =>
        {
            Assert.True(entity.MentionId > 0);
            Assert.Contains(document.Entities, item => ReferenceEquals(item, entity));
        });
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        var nodes = json.RootElement.GetProperty("contents")[0].GetProperty("sentences")[0].GetProperty("nodes");
        Assert.Equal(cat.MentionId, nodes[0].GetProperty("subject").GetProperty("mentionId").GetInt32());
        Assert.Equal(dog.MentionId, nodes[0].GetProperty("arguments")[0].GetProperty("value").GetProperty("mentionId").GetInt32());
        Assert.Equal(garden.MentionId, nodes[0].GetProperty("modifiers")[0].GetProperty("object").GetProperty("mentionId").GetInt32());
        Assert.Equal(recoveredDog.MentionId, nodes[2].GetProperty("subject").GetProperty("mentionId").GetInt32());
        Assert.Equal(dog.MentionId, nodes[2].GetProperty("subject").GetProperty("candidateAntecedents")[0].GetInt32());
    }
}
