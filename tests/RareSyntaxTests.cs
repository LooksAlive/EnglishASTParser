using System.Text.Json;
using HIVE;
using Xunit;

public sealed class RareSyntaxTests
{
    private static readonly Lazy<Tokenizer> Tokenizer = new(() =>
        new Tokenizer(new WordMatcher(WordNetReader.Read(
            Path.Combine(AppContext.BaseDirectory, "english-wordnet-2025", "oewn2025")))));

    private static DocumentNode Parse(string text) => new Parser().Parse(Tokenizer.Value.Tokenize(text));

    public static IEnumerable<object[]> NestedLists()
    {
        string[] firstItems =
        [
            "(alpha, beta)",
            "[alpha, beta]",
            "{alpha, beta}",
            "<alpha, beta>",
            "(alpha, [beta, gamma])",
            "[alpha, {beta, gamma}]",
            "{alpha, (beta, gamma)}",
            "(alpha, [beta, {gamma, delta}])",
            "\"alpha, beta\"",
            "“alpha, beta”",
            "\"alpha; beta, gamma\"",
            "\"alpha \\\"beta, gamma\\\" delta\"",
            "\"alpha \\\"beta; gamma\\\" delta\"",
            "“alpha \\”beta, gamma\\” delta”",
            "\"alpha \\\\\"",
            "(\"alpha, beta\", gamma)",
            "[\"alpha, beta\", {gamma, delta}]"
        ];
        (string Second, string Third)[] endings =
        [
            ("red", "blue"),
            ("Zogblor", "Varnell"),
            ("flarnix", "zorvex")
        ];
        foreach (var first in firstItems)
            foreach (var (second, third) in endings)
                yield return [first, second, third];
    }

    [Theory]
    [MemberData(nameof(NestedLists))]
    public void CommaListsPreserveNestedAndQuotedItems(string first, string second, string third)
    {
        var text = $"Inventory: {first}, {second}, {third}.";
        var document = Parse(text);
        var list = Assert.Single(document.Annotations.OfType<SeparatedListCandidateNode>(), candidate => candidate.Separator == ",");
        Assert.Equal(new[] { first, second, third }, list.Items.Select(item => item.Text));
        Assert.Equal($"{first}, {second}, {third}", list.Text);
        Assert.Equal(list.Text, text.Substring(list.Location.Start, list.Location.Length));
        Assert.All(list.Items, item => Assert.Equal(item.Text, text.Substring(item.Location.Start, item.Location.Length)));
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Theory]
    [InlineData("(alpha, beta]")]
    [InlineData("[alpha, beta}")]
    [InlineData("{alpha, beta)")]
    [InlineData("<alpha, beta]")]
    [InlineData("([alpha, beta)}")]
    [InlineData("[{alpha, beta])")]
    [InlineData("{(alpha, beta]}")]
    [InlineData("<[alpha, beta}>")]
    public void MismatchedGroupsDoNotInventCommaLists(string malformed)
    {
        var text = $"Inventory: {malformed}, red, blue.";
        var document = Parse(text);
        Assert.DoesNotContain(document.Annotations.OfType<SeparatedListCandidateNode>(), candidate => candidate.Separator == ",");
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Theory]
    [InlineData("(alpha, beta]")]
    [InlineData("[alpha, beta}")]
    [InlineData("{alpha, beta)")]
    [InlineData("<alpha, beta]")]
    public void ListRecognitionContinuesAfterSentenceWithMismatchedGroup(string malformed)
    {
        var text = $"Inventory: {malformed}, red, blue. Colors: black, white, green.";
        var list = Assert.Single(Parse(text).Annotations.OfType<SeparatedListCandidateNode>(), candidate => candidate.Separator == ",");
        Assert.Equal(new[] { "black", "white", "green" }, list.Items.Select(item => item.Text));
        Assert.Equal(list.Text, text.Substring(list.Location.Start, list.Location.Length));
    }

    [Theory]
    [InlineData("(alpha, beta]", "Dr. Zogblor")]
    [InlineData("[alpha, beta}", "Prof. Varnell")]
    [InlineData("{alpha, beta)", "Mr. Flarnix")]
    public void MismatchedGroupDoesNotEndAtTitleAbbreviation(string malformed, string title)
    {
        var text = $"Inventory: {malformed}, {title}, red, blue.";
        Assert.DoesNotContain(Parse(text).Annotations.OfType<SeparatedListCandidateNode>(), candidate => candidate.Separator == ",");
    }

    public static IEnumerable<object[]> NestedRecovery()
    {
        string[] uncertainParts =
        [
            "(alpha; beta)",
            "[alpha; beta]",
            "{alpha; beta}",
            "(alpha; [beta; gamma])",
            "[alpha; {beta; gamma}]",
            "{alpha; (beta; gamma)}",
            "\"alpha; beta\"",
            "“alpha; beta”",
            "(\"a; b\"; [c; d])",
            "(\"a ) ; b\"; c)",
            "\"a \\\"; b\\\"; c\"",
            "“a \\”; b\\”; c”"
        ];
        (string Text, string Subject, string Verb)[] continuations =
        [
            ("birds fly", "birds", "fly"),
            ("cats sleep", "cats", "sleep"),
            ("the small dog barks", "the small dog", "barks"),
            ("Zogblor reads a book", "Zogblor", "reads")
        ];
        foreach (var uncertain in uncertainParts)
            foreach (var (continuation, subject, verb) in continuations)
                yield return [uncertain, continuation, subject, verb];
    }

    [Theory]
    [MemberData(nameof(NestedRecovery))]
    public void RecoveryWaitsForSemicolonsOutsideNestedAndQuotedContent(
        string uncertain, string continuation, string subject, string verb)
    {
        var text = $"She reads while @ {uncertain}; {continuation}.";
        var document = Parse(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.False(sentence.Understood);
        Assert.Collection(sentence.Nodes,
            node => Assert.Equal("reads", Assert.IsType<ActionStatementNode>(node).Action.Text),
            node => Assert.Equal($" while @ {uncertain};", text.Substring(node.Location.Start, node.Location.Length)),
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
    [InlineData("(alpha)", "(", ")", "alpha")]
    [InlineData("[alpha]", "[", "]", "alpha")]
    [InlineData("{alpha}", "{", "}", "alpha")]
    [InlineData("<alpha>", "<", ">", "alpha")]
    [InlineData("(alpha [beta])", "(", ")", "alpha [beta]")]
    [InlineData("[alpha {beta}]", "[", "]", "alpha {beta}")]
    [InlineData("{alpha (beta)}", "{", "}", "alpha (beta)")]
    [InlineData("<alpha [beta]>", "<", ">", "alpha [beta]")]
    [InlineData("(alpha [beta {gamma}])", "(", ")", "alpha [beta {gamma}]")]
    [InlineData("[alpha {beta (gamma)}]", "[", "]", "alpha {beta (gamma)}")]
    [InlineData("{alpha (beta [gamma])}", "{", "}", "alpha (beta [gamma])")]
    [InlineData("<alpha (beta [gamma {delta}])>", "<", ">", "alpha (beta [gamma {delta}])")]
    [InlineData("(Zogblor, Varnell; flarnix)", "(", ")", "Zogblor, Varnell; flarnix")]
    [InlineData("[1,000; 2024-02-29]", "[", "]", "1,000; 2024-02-29")]
    [InlineData("{\"alpha, beta\"; gamma}", "{", "}", "\"alpha, beta\"; gamma")]
    [InlineData("(😀 [alpha])", "(", ")", "😀 [alpha]")]
    public void GroupsKeepExactNestedSourceSpans(string groupText, string open, string close, string content)
    {
        var text = "Prefix " + groupText + " suffix.";
        var document = Parse(text);
        var group = Assert.Single(document.Annotations.OfType<GroupNode>(), item => item.Text == groupText);
        Assert.Equal(open, group.OpenDelimiter);
        Assert.Equal(close, group.CloseDelimiter);
        Assert.Equal(content, group.Text[open.Length..^close.Length]);
        Assert.Equal(groupText, text.Substring(group.Location.Start, group.Location.Length));
        Assert.All(group.Children, child =>
        {
            Assert.True(child.Location.Start > group.Location.Start);
            Assert.True(child.Location.End < group.Location.End);
            Assert.Equal(child.Text, text.Substring(child.Location.Start, child.Location.Length));
        });
        using var json = JsonDocument.Parse(AstJson.Serialize(document));
        Assert.Contains(json.RootElement.GetProperty("annotations").EnumerateArray(),
            item => item.GetProperty("type").GetString() == "Group" && item.GetProperty("text").GetString() == groupText);
    }

    [Theory]
    [InlineData("She reads because he writes when birds fly.", "She", "reads", "because", "he", "writes", "when", "birds", "fly")]
    [InlineData("Cats sleep because dogs bark when birds fly.", "Cats", "sleep", "because", "dogs", "bark", "when", "birds", "fly")]
    [InlineData("The cat sleeps while the dog barks when birds fly.", "The cat", "sleeps", "while", "the dog", "barks", "when", "birds", "fly")]
    [InlineData("She reads if he writes because birds fly.", "She", "reads", "if", "he", "writes", "because", "birds", "fly")]
    [InlineData("The child reads because the teacher writes when birds fly.", "The child", "reads", "because", "the teacher", "writes", "when", "birds", "fly")]
    [InlineData("Zogblor reads because Varnell writes when birds fly.", "Zogblor", "reads", "because", "Varnell", "writes", "when", "birds", "fly")]
    public void NestedClausesRetainTheirOwnSubjectsAndMarkers(
        string text, string firstSubject, string firstVerb, string firstMarker, string secondSubject, string secondVerb,
        string secondMarker, string thirdSubject, string thirdVerb)
    {
        var document = Parse(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.True(sentence.Understood);
        var first = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        Assert.Equal(firstSubject, first.Subject?.Text);
        Assert.Equal(firstVerb, first.Action.Text);
        var middle = Assert.Single(first.Subordinates);
        Assert.Equal(firstMarker, middle.Marker.Text);
        Assert.Equal(secondSubject, middle.Statement.Subject?.Text);
        Assert.Equal(secondVerb, middle.Statement.Action.Text);
        var last = Assert.Single(middle.Statement.Subordinates);
        Assert.Equal(secondMarker, last.Marker.Text);
        Assert.Equal(thirdSubject, last.Statement.Subject?.Text);
        Assert.Equal(thirdVerb, last.Statement.Action.Text);
        Assert.True(last.Location.Start >= middle.Location.Start);
        Assert.True(last.Location.End <= middle.Location.End);
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(64)]
    [InlineData(100)]
    [InlineData(127)]
    [InlineData(128)]
    public void DeepBalancedGroupsRetainTheirTreeAndLocations(int depth)
    {
        const string opens = "([{";
        const string closes = ")]}";
        var opening = string.Concat(Enumerable.Range(0, depth).Select(index => opens[index % opens.Length]));
        var closing = string.Concat(Enumerable.Range(0, depth).Reverse().Select(index => closes[index % closes.Length]));
        var text = $"Example {opening}alpha, beta; gamma{closing} ends. Birds fly.";
        var document = Parse(text);
        Assert.Equal(2, document.Sentences.Count());
        var group = Assert.Single(document.Annotations.OfType<GroupNode>());
        for (var index = 0; index < depth; index++)
        {
            Assert.Equal(opens[index % opens.Length].ToString(), group.OpenDelimiter);
            Assert.Equal(closes[index % closes.Length].ToString(), group.CloseDelimiter);
            Assert.Equal(group.Text, text.Substring(group.Location.Start, group.Location.Length));
            if (index + 1 < depth) group = Assert.Single(group.Children);
            else Assert.Empty(group.Children);
        }
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(64)]
    public void DeepSubordinateClausesKeepAllSubjectsAndActions(int depth)
    {
        var text = string.Join(" because ", Enumerable.Repeat("birds fly", depth)) + ".";
        var document = Parse(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.True(sentence.Understood);
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        for (var index = 0; index < depth; index++)
        {
            Assert.Equal("birds", action.Subject?.Text);
            Assert.Equal("fly", action.Action.Text);
            if (index + 1 < depth)
            {
                var subordinate = Assert.Single(action.Subordinates);
                Assert.Equal("because", subordinate.Marker.Text);
                action = subordinate.Statement;
            }
            else Assert.Empty(action.Subordinates);
        }
        Assert.Equal(depth, document.Entities.Count(entity => entity.Text == "birds"));
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }

    [Fact]
    public void LongNestedRecoveryPreservesNamesGroupsAndSubsequentClauses()
    {
        const string text = "She reads while @ (\"Dr. Zogblor; \\\"Varnell, Flarnix\\\"\"; " +
            "[alpha, {beta; gamma}]); Zogblor sleeps; the cat reads.";
        var document = Parse(text);
        var sentence = Assert.Single(document.Sentences);
        Assert.False(sentence.Understood);
        Assert.Equal(new[] { "reads", "sleeps", "reads" },
            sentence.Nodes.OfType<ActionStatementNode>().Select(action => action.Action.Text));
        var unparsed = Assert.Single(sentence.Nodes.OfType<UnparsedTextNode>());
        Assert.Equal(" while @ (\"Dr. Zogblor; \\\"Varnell, Flarnix\\\"\"; [alpha, {beta; gamma}]);",
            text.Substring(unparsed.Location.Start, unparsed.Location.Length));
        var outer = Assert.Single(document.Annotations.OfType<GroupNode>());
        Assert.Equal("(\"Dr. Zogblor; \\\"Varnell, Flarnix\\\"\"; [alpha, {beta; gamma}])", outer.Text);
        var square = Assert.Single(outer.Children);
        Assert.Equal("[alpha, {beta; gamma}]", square.Text);
        Assert.Equal("{beta; gamma}", Assert.Single(square.Children).Text);
        Assert.Contains(document.Entities, entity => entity.Text == "Zogblor");
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == "unknown-word" && diagnostic.Text == "Zogblor");
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
    }
}
