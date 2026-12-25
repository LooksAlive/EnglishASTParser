using HIVE;
using Xunit;

public sealed class ReportedSentenceTests
{
    private static readonly Lazy<Tokenizer> Tokenizer = new(() =>
        new Tokenizer(new WordMatcher(WordNetReader.Read(
            Path.Combine(AppContext.BaseDirectory, "english-wordnet-2025", "oewn2025")))));

    private static DocumentNode Parse(string text) => new Parser().Parse(Tokenizer.Value.Tokenize(text));
    private static string Text(string source, Location location) => source.Substring(location.Start, location.Length);
    private static string Text(IEnumerable<Token> tokens) => string.Concat(tokens.Select(token => token.Text));

    [Theory]
    [InlineData("The city has no eyes or ears here.", "The city", "no eyes or ears", "here")]
    [InlineData("The house has no doors or windows here.", "The house", "no doors or windows", "here")]
    [InlineData("The city has no streets or parks there.", "The city", "no streets or parks", "there")]
    [InlineData("She has no books or papers here.", "She", "no books or papers", "here")]
    public void DeterminerNoIsNotConsumedAsAnAdverb(string text, string subject, string objects, string place)
    {
        var sentence = Assert.Single(Parse(text).Sentences);
        Assert.True(sentence.Understood);
        var action = Assert.Single(sentence.Nodes.OfType<ActionStatementNode>());
        Assert.Equal(subject, action.Subject?.Text);
        Assert.Equal("has", action.Action.Text);
        var argument = Assert.Single(action.Arguments).Value;
        Assert.Equal(objects, argument.Text);
        Assert.Equal("no", Assert.Single(argument.Determiners).Text);
        Assert.Single(argument.Conjuncts);
        Assert.Equal(place, Text(Assert.Single(action.Adjuncts).Tokens));
        Assert.Equal(place, Text(text, Assert.Single(action.Adjuncts).Location));
    }

    [Fact]
    public void AmbiguousNounAfterHaveRemainsAnObjectInATwoItemList()
    {
        var sentence = Assert.Single(Parse("The city has eyes or ears here.").Sentences);
        var action = Assert.Single(sentence.Nodes.OfType<ActionStatementNode>());
        Assert.Equal("has", action.Action.Text);
        var value = Assert.Single(action.Arguments).Value;
        Assert.Equal("eyes or ears", value.Text);
        Assert.Single(value.Conjuncts);
        Assert.Equal("here", Text(Assert.Single(action.Adjuncts).Tokens));
    }

    [Fact]
    public void PerfectVerbsAreNotMistakenForANounList()
    {
        var sentence = Assert.Single(Parse("She has read and slept.").Sentences);
        var action = Assert.Single(sentence.Nodes.OfType<ActionStatementNode>());
        Assert.Equal("has read", action.Action.Text);
        Assert.Empty(action.Arguments);
        Assert.Equal("slept", Assert.Single(action.Coordinations).Statement.Action.Text);
    }

    [Theory]
    [InlineData("She sees the outside.", "the outside")]
    [InlineData("She sees the inside.", "the inside")]
    public void LocativeWordsRemainNounsWhenGovernedByADeterminer(string text, string expected)
    {
        var sentence = Assert.Single(Parse(text).Sentences);
        var action = Assert.Single(sentence.Nodes.OfType<ActionStatementNode>());
        Assert.Equal(expected, Assert.Single(action.Arguments).Value.Text);
        Assert.Empty(action.Adjuncts);
    }

    [Fact]
    public void FocusedPossessiveSubjectIsPreservedAcrossCoordinatedClauses()
    {
        const string text = "The instruments were locked away in glass cabinets and only his parents had the key.";
        var sentence = Assert.Single(Parse(text).Sentences);
        Assert.True(sentence.Understood);
        var first = Assert.Single(sentence.Nodes.OfType<ActionStatementNode>());
        Assert.Equal("The instruments", first.Subject?.Text);
        Assert.Equal("were locked", first.Action.Text);
        Assert.Equal("away", Text(Assert.Single(first.Adjuncts).Tokens));
        Assert.Equal("glass cabinets", Assert.Single(first.Modifiers).Object.Text);
        var coordinated = Assert.Single(sentence.Nodes.OfType<CoordinatedActionNode>());
        Assert.Equal("and", coordinated.Conjunction.Text);
        Assert.Equal("his parents", coordinated.Statement.Subject?.Text);
        Assert.Equal("had", coordinated.Statement.Action.Text);
        Assert.Equal("the key", Assert.Single(coordinated.Statement.Arguments).Value.Text);
        Assert.Equal("only", Text(Assert.Single(coordinated.Statement.LeadIns).Tokens));
    }

    [Theory]
    [InlineData("Birds fly, cats sleep.", "Birds", "fly", "cats", "sleep")]
    [InlineData("Dogs bark, birds sing.", "Dogs", "bark", "birds", "sing")]
    [InlineData("She reads, he writes.", "She", "reads", "he", "writes")]
    [InlineData("The dog sleeps, the child reads.", "The dog", "sleeps", "the child", "reads")]
    [InlineData("The child reads, the dog sleeps.", "The child", "reads", "the dog", "sleeps")]
    [InlineData("Cats sleep, dogs bark.", "Cats", "sleep", "dogs", "bark")]
    [InlineData("He sings, she dances.", "He", "sings", "she", "dances")]
    [InlineData("Birds sing, children play.", "Birds", "sing", "children", "play")]
    public void CommaSeparatedClausesPreserveTheirSubjectsAndSeparator(
        string text, string subject, string verb, string nextSubject, string nextVerb)
    {
        var sentence = Assert.Single(Parse(text).Sentences);
        Assert.True(sentence.Understood);
        var first = Assert.Single(sentence.Nodes.OfType<ActionStatementNode>());
        Assert.Equal(subject, first.Subject?.Text);
        Assert.Equal(verb, first.Action.Text);
        Assert.Empty(first.Arguments);
        var next = Assert.Single(sentence.Nodes.OfType<CoordinatedActionNode>());
        Assert.Equal(",", next.Conjunction.Text);
        Assert.Equal(",", Text(text, next.Conjunction.Location));
        Assert.Equal(nextSubject, next.Statement.Subject?.Text);
        Assert.Equal(nextVerb, next.Statement.Action.Text);
        Assert.False(next.SharesSubject);
    }

    [Theory]
    [InlineData("She has books, pens, and papers.", "books, pens, and papers")]
    [InlineData("She has cats, dogs, and birds.", "cats, dogs, and birds")]
    public void CommaSeparatedNounListsDoNotBecomeClauses(string text, string expected)
    {
        var sentence = Assert.Single(Parse(text).Sentences);
        Assert.True(sentence.Understood);
        var action = Assert.Single(sentence.Nodes.OfType<ActionStatementNode>());
        var value = Assert.Single(action.Arguments).Value;
        Assert.Equal(expected, value.Text);
        Assert.Equal(2, value.Conjuncts.Count);
        Assert.Empty(sentence.Nodes.OfType<CoordinatedActionNode>());
    }

    [Fact]
    public void UnknownPassiveParticipleRemainsUnparsedAfterCommaClauses()
    {
        const string text = "You won’t work, you won’t party, you’ll be defriended by every one of your tribes.";
        var document = Parse(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.Equal(SentenceParseStatus.Partial, sentence.Status);
        var first = Assert.Single(sentence.Nodes.OfType<ActionStatementNode>());
        Assert.Equal("You", first.Subject?.Text);
        Assert.Equal("won’t work", first.Action.Text);
        Assert.Empty(first.Arguments);
        var clauses = sentence.Nodes.OfType<CoordinatedActionNode>().ToArray();
        Assert.Equal(2, clauses.Length);
        Assert.Equal("you", clauses[0].Statement.Subject?.Text);
        Assert.Equal("won’t party", clauses[0].Statement.Action.Text);
        Assert.All(clauses, clause => Assert.Equal(",", clause.Conjunction.Text));
        Assert.Equal("you’ll be", clauses[1].Statement.Action.Text);
        Assert.Empty(clauses[1].Statement.Arguments);
        var unparsed = Assert.Single(sentence.Nodes.OfType<UnparsedTextNode>());
        Assert.Equal(" defriended by every one of your tribes.", Text(text, unparsed.Location));
        Assert.DoesNotContain(document.Entities, entity => entity.Text == "defriended");
    }

    [Theory]
    [InlineData("She was flarned.", " flarned.")]
    [InlineData("The dog was zorvexed.", " zorvexed.")]
    [InlineData("They have plimbled.", " plimbled.")]
    public void UnknownParticipleAfterAuxiliaryIsNotInventedAsAnObject(string text, string remainder)
    {
        var document = Parse(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.Equal(SentenceParseStatus.Partial, sentence.Status);
        Assert.Empty(Assert.Single(sentence.Nodes.OfType<ActionStatementNode>()).Arguments);
        Assert.Equal(remainder, Text(text, Assert.Single(sentence.Nodes.OfType<UnparsedTextNode>()).Location));
        Assert.DoesNotContain(document.Entities, entity => entity.Text.Contains(remainder.Trim().TrimEnd('.')));
    }

    [Theory]
    [InlineData("Eyes closing, she leans in for the kiss.", "Eyes closing", "she")]
    [InlineData("Eyes closing, he leans in for the kiss.", "Eyes closing", "he")]
    [InlineData("Hands shaking, she leans in for the kiss.", "Hands shaking", "she")]
    [InlineData("Hands trembling, he leans in for the kiss.", "Hands trembling", "he")]
    public void AbsoluteLeadInDoesNotBecomeTheMainClause(string text, string leadIn, string subject)
    {
        var sentence = Assert.Single(Parse(text).Sentences);
        Assert.True(sentence.Understood);
        var action = Assert.Single(sentence.Nodes.OfType<ActionStatementNode>());
        Assert.Equal(subject, action.Subject?.Text);
        Assert.Equal("leans", action.Action.Text);
        Assert.Equal(leadIn, Text(Assert.Single(action.LeadIns).Tokens));
        Assert.Equal(leadIn, Text(text, Assert.Single(action.LeadIns).Location));
        Assert.Equal("in", Text(Assert.Single(action.Adjuncts).Tokens));
        var modifier = Assert.Single(action.Modifiers);
        Assert.Equal("for", modifier.Preposition.Text);
        Assert.Equal("the kiss", modifier.Object.Text);
        Assert.Empty(sentence.Nodes.OfType<CoordinatedActionNode>());
    }

    [Fact]
    public void ColonEllipsisRemainsAnExplicitUnparsedRange()
    {
        const string text = "You realize: no mites.";
        var document = Parse(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.Equal(SentenceParseStatus.Partial, sentence.Status);
        var action = Assert.Single(sentence.Nodes.OfType<ActionStatementNode>());
        Assert.Equal("You", action.Subject?.Text);
        Assert.Equal("realize", action.Action.Text);
        Assert.Empty(action.Arguments);
        var unparsed = Assert.Single(sentence.Nodes.OfType<UnparsedTextNode>());
        Assert.Equal(": no mites.", Text(text, unparsed.Location));
        var candidate = Assert.Single(unparsed.Candidates.SelectMany(item => item.Nodes).OfType<FragmentExpressionNode>());
        Assert.Equal("no mites", candidate.Head.Text);
        Assert.DoesNotContain(document.Entities, entity => entity.Text == "no mites");
    }

    [Fact]
    public void UnknownAdjectiveAndTrailingParticiplePreserveTheirSource()
    {
        const string text = "You walk through empty, miteless rooms, stepping around light fixtures.";
        var document = Parse(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.Equal(SentenceParseStatus.Partial, sentence.Status);
        var action = Assert.Single(sentence.Nodes.OfType<ActionStatementNode>());
        Assert.Equal("You", action.Subject?.Text);
        Assert.Equal("walk", action.Action.Text);
        var modifier = Assert.Single(action.Modifiers);
        Assert.Equal("through", modifier.Preposition.Text);
        Assert.Equal("empty, miteless rooms", modifier.Object.Text);
        Assert.True(modifier.Object.ContainsUnknownWords);
        Assert.Equal(" stepping around light fixtures.", Text(text, Assert.Single(sentence.Nodes.OfType<UnparsedTextNode>()).Location));
        Assert.Equal(text, Text(document.Tokens));
    }

    [Fact]
    public void QuotedQuestionAndAttributionAreNotInventedAsOneAction()
    {
        const string text = "“You want it?” she says.";
        var document = Parse(text);
        var sentences = document.Sentences.ToArray();
        Assert.Equal(2, sentences.Length);
        var question = Assert.Single(sentences[0].Nodes.OfType<ActionStatementNode>());
        Assert.Equal("You", question.Subject?.Text);
        Assert.Equal("want", question.Action.Text);
        Assert.Equal("it", Assert.Single(question.Arguments).Value.Text);
        var reporting = Assert.Single(sentences[1].Nodes.OfType<ActionStatementNode>());
        Assert.Equal("she", reporting.Subject?.Text);
        Assert.Equal("says", reporting.Action.Text);
        Assert.Equal(text, Text(document.Tokens));
    }

    [Theory]
    [InlineData("When, a couple of weeks later we were invited over to his house we saw that this was not an idle remark.")]
    [InlineData("Where our bedroom walls were decorated with posters of pop stars and footballers, Steven had diagrams setting out tooth implementations, anatomical drawings of the jaw with brightly coloured nerves, muscle, blood vessels, bones, and, of course, teeth.")]
    public void UnsupportedLongIntroductionsRemainExplicitlyUnparsed(string text)
    {
        var document = Parse(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.False(sentence.Understood);
        Assert.Empty(sentence.Nodes.OfType<ActionStatementNode>());
        var unparsed = Assert.Single(sentence.Nodes.OfType<UnparsedTextNode>());
        Assert.Equal(text, Text(text, unparsed.Location));
        Assert.Equal(text, Text(document.Tokens));
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == "unparsed-sentence");
    }
}
