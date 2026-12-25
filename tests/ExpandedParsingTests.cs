using HIVE;
using Xunit;

public sealed class ExpandedParsingTests
{
    private static readonly Lazy<Tokenizer> Tokenizer = new(() =>
        new Tokenizer(new WordMatcher(WordNetReader.Read(
            Path.Combine(AppContext.BaseDirectory, "english-wordnet-2025", "oewn2025")))));

    [Theory]
    [InlineData("Dogs bark.", "Dogs", "bark", null)]
    [InlineData("Cats sleep.", "Cats", "sleep", null)]
    [InlineData("Birds sing.", "Birds", "sing", null)]
    [InlineData("The dog barked.", "The dog", "barked", null)]
    [InlineData("The children laughed.", "The children", "laughed", null)]
    [InlineData("The baby cried.", "The baby", "cried", null)]
    [InlineData("The sun shines.", "The sun", "shines", null)]
    [InlineData("The water flows.", "The water", "flows", null)]
    [InlineData("The students study.", "The students", "study", null)]
    [InlineData("John walks.", "John", "walks", null)]
    [InlineData("She reads a book.", "She", "reads", "a book")]
    [InlineData("He opened the door.", "He", "opened", "the door")]
    [InlineData("The dog chased the cat.", "The dog", "chased", "the cat")]
    [InlineData("The teacher answered the question.", "The teacher", "answered", "the question")]
    [InlineData("The child ate an apple.", "The child", "ate", "an apple")]
    [InlineData("They built a house.", "They", "built", "a house")]
    [InlineData("We saw the birds.", "We", "saw", "the birds")]
    [InlineData("The student wrote a letter.", "The student", "wrote", "a letter")]
    [InlineData("The woman carries a bag.", "The woman", "carries", "a bag")]
    [InlineData("The scientist studies the stars.", "The scientist", "studies", "the stars")]
    [InlineData("She has read the book.", "She", "has read", "the book")]
    [InlineData("They have opened the door.", "They", "have opened", "the door")]
    [InlineData("The child is reading a book.", "The child", "is reading", "a book")]
    [InlineData("The dog was chasing the cat.", "The dog", "was chasing", "the cat")]
    [InlineData("She will read the book.", "She", "will read", "the book")]
    [InlineData("They can open the door.", "They", "can open", "the door")]
    [InlineData("The students must finish the work.", "The students", "must finish", "the work")]
    [InlineData("The cat has seen a dog.", "The cat", "has seen", "a dog")]
    [InlineData("The red bird sings.", "The red bird", "sings", null)]
    [InlineData("The small dog chased the cat.", "The small dog", "chased", "the cat")]
    [InlineData("The young bird sings.", "The young bird", "sings", null)]
    [InlineData("The small bird flies.", "The small bird", "flies", null)]
    [InlineData("The small dog barks.", "The small dog", "barks", null)]
    [InlineData("The red bird flies over the trees.", "The red bird", "flies", null)]
    [InlineData("My brother reads the newspaper.", "My brother", "reads", "the newspaper")]
    [InlineData("A young girl opened the window.", "A young girl", "opened", "the window")]
    [InlineData("The old teacher wrote a letter.", "The old teacher", "wrote", "a letter")]
    [InlineData("These children play games.", "These children", "play", "games")]
    [InlineData("The poor need food.", "The poor", "need", "food")]
    [InlineData("The young play games.", "The young", "play", "games")]
    [InlineData("The young play games in the garden.", "The young", "play", "games")]
    [InlineData("The cat sleeps in the house.", "The cat", "sleeps", null)]
    [InlineData("Birds fly over the trees.", "Birds", "fly", null)]
    [InlineData("She reads a book in the garden.", "She", "reads", "a book")]
    [InlineData("The dog sleeps under the table.", "The dog", "sleeps", null)]
    [InlineData("The children played in the garden.", "The children", "played", null)]
    [InlineData("In the garden, the children played.", "the children", "played", null)]
    public void ClausesPreserveExpectedRoles(string text, string subject, string verb, string? obj)
    {
        var document = new Parser().Parse(Tokenizer.Value.Tokenize(text));
        var sentence = Assert.Single(document.Sentences);
        Assert.True(sentence.Understood, $"Not understood: {text}");
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        Assert.Equal(subject, action.Subject?.Text);
        Assert.Equal(verb, action.Action.Text);
        Assert.Equal(obj, action.Arguments.FirstOrDefault(argument => argument.Role == ArgumentRole.DirectObject)?.Value.Text);
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
        Assert.Equal(text.Substring(action.Location.Start, action.Location.Length),
            string.Concat(sentence.Tokens.Where(token => token.Location.Start >= action.Location.Start &&
                token.Location.End <= action.Location.End).Select(token => token.Text)));
    }

    [Theory]
    [InlineData("2024-02-29", 2024, 2, 29)]
    [InlineData("2000-02-29", 2000, 2, 29)]
    [InlineData("2023-01-01", 2023, 1, 1)]
    [InlineData("2025/12/31", 2025, 12, 31)]
    [InlineData("2024/2/9", 2024, 2, 9)]
    [InlineData("January 31, 2024", 2024, 1, 31)]
    [InlineData("Feb 29, 2024", 2024, 2, 29)]
    [InlineData("March 1 2023", 2023, 3, 1)]
    [InlineData("Apr 30 2025", 2025, 4, 30)]
    [InlineData("31 May 2024", 2024, 5, 31)]
    [InlineData("30 June 2024", 2024, 6, 30)]
    [InlineData("4 Jul 2024", 2024, 7, 4)]
    [InlineData("August 31, 2024", 2024, 8, 31)]
    [InlineData("30 Sept 2024", 2024, 9, 30)]
    [InlineData("October 31, 2024", 2024, 10, 31)]
    [InlineData("30 Nov 2024", 2024, 11, 30)]
    [InlineData("December 31, 2024", 2024, 12, 31)]
    [InlineData("12/31/2024", 2024, 12, 31)]
    [InlineData("31/12/2024", 2024, 12, 31)]
    [InlineData("01/01/2024", 2024, 1, 1)]
    public void DatesHaveCorrectCalendarValueAndSourceSpan(string text, int year, int month, int day)
    {
        var literal = Assert.Single(LiteralParser.Parse(Tokenizer.Value.Tokenize("On " + text + ".")).OfType<DateLiteralNode>());
        Assert.Equal(new DateOnly(year, month, day), literal.Value);
        Assert.Equal(text, literal.Text);
        Assert.Equal(text, ("On " + text + ".").Substring(literal.Location.Start, literal.Location.Length));
    }

    [Theory]
    [InlineData("2023-02-29")]
    [InlineData("1900-02-29")]
    [InlineData("2024-13-01")]
    [InlineData("2024-00-01")]
    [InlineData("2024-04-31")]
    [InlineData("February 30, 2024")]
    [InlineData("31 June 2024")]
    [InlineData("32/12/2024")]
    [InlineData("12/32/2024")]
    [InlineData("2024-1-0")]
    public void InvalidCalendarDatesAreNotDateNodes(string text)
    {
        Assert.Empty(LiteralParser.Parse(Tokenizer.Value.Tokenize(text)).OfType<DateLiteralNode>());
    }

    [Theory]
    [InlineData("0", "0")]
    [InlineData("+42", "42")]
    [InlineData("-42", "-42")]
    [InlineData("1,000", "1000")]
    [InlineData("1,234,567", "1234567")]
    [InlineData("123.456", "123.456")]
    [InlineData(".125", "0.125")]
    [InlineData("-.5", "-0.5")]
    [InlineData("1e3", "1000")]
    [InlineData("1E-3", "0.001")]
    [InlineData("-2.5e+2", "-250")]
    [InlineData("0.0001", "0.0001")]
    [InlineData("999,999.99", "999999.99")]
    [InlineData("+0.75", "0.75")]
    [InlineData("42", "42")]
    public void NumbersPreserveExactDecimalValues(string text, string value)
    {
        var source = "Value: " + text + ".";
        var number = Assert.Single(LiteralParser.Parse(Tokenizer.Value.Tokenize(source)).OfType<NumberLiteralNode>());
        Assert.Equal(decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture), number.Value);
        Assert.Equal(text, number.Text);
        Assert.Equal(text, source.Substring(number.Location.Start, number.Location.Length));
    }

    [Theory]
    [InlineData("1:00 AM", 1, 0)]
    [InlineData("12:00 AM", 0, 0)]
    [InlineData("12:59 am", 0, 59)]
    [InlineData("11:59 AM", 11, 59)]
    [InlineData("12:00 PM", 12, 0)]
    [InlineData("1:01 PM", 13, 1)]
    [InlineData("11:59 pm", 23, 59)]
    [InlineData("09:05am", 9, 5)]
    [InlineData("10:30\tPM", 22, 30)]
    [InlineData("8:45 pM", 20, 45)]
    public void TimesResolveTwelveHourClock(string text, int hour, int minute)
    {
        var time = Assert.Single(LiteralParser.Parse(Tokenizer.Value.Tokenize(text)).OfType<TimeLiteralNode>());
        Assert.Equal(new TimeOnly(hour, minute), time.Value);
        Assert.Equal(text, time.Text);
    }

    [Theory]
    [InlineData("0:00 AM")]
    [InlineData("13:00 PM")]
    [InlineData("12:60 PM")]
    [InlineData("1:5 AM")]
    [InlineData("01:00")]
    [InlineData("1:00 AMX")]
    [InlineData("1:00:00 AM")]
    [InlineData("123:00 AM")]
    [InlineData("1:00\nAM")]
    [InlineData("1:99 pm")]
    public void InvalidOrAmbiguousTimesAreNotTimeNodes(string text)
    {
        Assert.Empty(LiteralParser.Parse(Tokenizer.Value.Tokenize(text)).OfType<TimeLiteralNode>());
    }

    [Theory]
    [InlineData("Birds fly. Cats sleep.", "Birds fly.", "Cats sleep.")]
    [InlineData("Birds fly! Cats sleep.", "Birds fly!", "Cats sleep.")]
    [InlineData("Birds fly? Cats sleep.", "Birds fly?", "Cats sleep.")]
    [InlineData("Birds fly... Cats sleep.", "Birds fly...", "Cats sleep.")]
    [InlineData("The value is 3.14. Cats sleep.", "The value is 3.14.", "Cats sleep.")]
    [InlineData("The value is .5. Cats sleep.", "The value is .5.", "Cats sleep.")]
    [InlineData("Dr. Smith sleeps. Cats sleep.", "Dr. Smith sleeps.", "Cats sleep.")]
    [InlineData("Mrs. Smith sleeps. Cats sleep.", "Mrs. Smith sleeps.", "Cats sleep.")]
    [InlineData("Prof. A. Smith sleeps. Cats sleep.", "Prof. A. Smith sleeps.", "Cats sleep.")]
    [InlineData("She reads e.g. books. Cats sleep.", "She reads e.g. books.", "Cats sleep.")]
    [InlineData("The note (see Fig. 2) is here. Cats sleep.", "The note (see Fig. 2) is here.", "Cats sleep.")]
    [InlineData("Birds fly.\nCats sleep.", "Birds fly.", "Cats sleep.")]
    [InlineData("Birds fly.\r\n\r\nCats sleep.", "Birds fly.", "Cats sleep.")]
    [InlineData("Birds fly.) Cats sleep.", "Birds fly.)", "Cats sleep.")]
    [InlineData("\"Birds fly.\" Cats sleep.", "\"Birds fly.\"", "Cats sleep.")]
    public void SentenceBoundariesPreserveSourceText(string text, string first, string second)
    {
        var document = new Parser().Parse(Tokenizer.Value.Tokenize(text));
        var sentences = document.Sentences.ToArray();
        Assert.Equal(2, sentences.Length);
        Assert.Equal(first, sentences[0].Text.Trim());
        Assert.Equal(second, sentences[1].Text.Trim());
        Assert.Equal(text, string.Concat(document.Tokens.Select(token => token.Text)));
        Assert.All(sentences, sentence => Assert.Equal(sentence.Text,
            text.Substring(sentence.Location.Start, sentence.Location.Length)));
    }

    [Theory]
    [InlineData("0%", "0")]
    [InlineData("100%", "100")]
    [InlineData("-2.5 %", "-2.5")]
    [InlineData("+12.75%", "12.75")]
    [InlineData("1,000%", "1000")]
    [InlineData(".5%", "0.5")]
    [InlineData("1e2%", "100")]
    [InlineData("125.5 %", "125.5")]
    public void PercentagesKeepTheirNumericValueAndSpan(string text, string value)
    {
        var percentage = Assert.Single(LiteralParser.Parse(Tokenizer.Value.Tokenize(text)).OfType<PercentageLiteralNode>());
        Assert.Equal(decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture), percentage.Value);
        Assert.Equal(text, percentage.Text);
    }

    [Theory]
    [InlineData("She reads because he writes.", "She", "reads", "because", "he", "writes")]
    [InlineData("Birds fly when cats sleep.", "Birds", "fly", "when", "cats", "sleep")]
    [InlineData("The dog sleeps while the child reads.", "The dog", "sleeps", "while", "the child", "reads")]
    [InlineData("She reads if he writes.", "She", "reads", "if", "he", "writes")]
    [InlineData("Cats sleep because dogs bark.", "Cats", "sleep", "because", "dogs", "bark")]
    [InlineData("The child laughed when the dog barked.", "The child", "laughed", "when", "the dog", "barked")]
    [InlineData("He sleeps while she reads.", "He", "sleeps", "while", "she", "reads")]
    [InlineData("The students study because the teacher writes.", "The students", "study", "because", "the teacher", "writes")]
    public void SubordinateClausesHaveSeparateSubjectsAndActions(
        string text, string subject, string verb, string marker, string nestedSubject, string nestedVerb)
    {
        var document = new Parser().Parse(Tokenizer.Value.Tokenize(text));
        var sentence = Assert.Single(document.Sentences);
        Assert.True(sentence.Understood, $"Not understood: {text}");
        var action = Assert.IsType<ActionStatementNode>(Assert.Single(sentence.Nodes));
        Assert.Equal(subject, action.Subject?.Text);
        Assert.Equal(verb, action.Action.Text);
        var subordinate = Assert.Single(action.Subordinates);
        Assert.Equal(marker, subordinate.Marker.Text);
        Assert.Equal(nestedSubject, subordinate.Statement.Subject?.Text);
        Assert.Equal(nestedVerb, subordinate.Statement.Action.Text);
        Assert.Equal(text.Substring(subordinate.Location.Start, subordinate.Location.Length),
            $"{marker} {nestedSubject} {nestedVerb}");
    }

    [Theory]
    [InlineData("1 to 5", typeof(NumberLiteralNode))]
    [InlineData("-5 to -1", typeof(NumberLiteralNode))]
    [InlineData(".5 to 2.5", typeof(NumberLiteralNode))]
    [InlineData("1,000 to 2,000", typeof(NumberLiteralNode))]
    [InlineData("5% TO 10%", typeof(PercentageLiteralNode))]
    [InlineData("-5 °C to 10 °C", typeof(TemperatureLiteralNode))]
    [InlineData("32 degrees Fahrenheit to 100 degrees Fahrenheit", typeof(TemperatureLiteralNode))]
    [InlineData("12:00 AM to 11:59 PM", typeof(TimeLiteralNode))]
    [InlineData("2024-01-01 to 2024-12-31", typeof(DateLiteralNode))]
    [InlineData("January 1, 2024 to December 31, 2024", typeof(DateLiteralNode))]
    public void RangesKeepTypedEndpointsAndSourceLocations(string text, Type endpointType)
    {
        var source = "Range: " + text + ".";
        var literals = LiteralParser.Parse(Tokenizer.Value.Tokenize(source));
        var range = Assert.Single(literals.OfType<LiteralRangeNode>());
        Assert.Equal(text, range.Text);
        Assert.Equal(text, source.Substring(range.Location.Start, range.Location.Length));
        Assert.IsType(endpointType, range.From);
        Assert.IsType(endpointType, range.To);
        Assert.Contains(literals, item => ReferenceEquals(item, range.From));
        Assert.Contains(literals, item => ReferenceEquals(item, range.To));
    }

    [Theory]
    [InlineData("1-5")]
    [InlineData("1 to 5%")]
    [InlineData("5% to 10 °C")]
    [InlineData("1 to about 5")]
    [InlineData("1\n to 5")]
    [InlineData("1 through 5")]
    [InlineData("1 to 12:00 PM")]
    [InlineData("2024-01-01 to 5")]
    public void RangeCandidatesDoNotJoinDifferentOrUnspecifiedForms(string text)
    {
        Assert.Empty(LiteralParser.Parse(Tokenizer.Value.Tokenize(text)).OfType<LiteralRangeNode>());
    }

    [Fact]
    public void LiteralLocationsUseUtf16OffsetsInSurroundingText()
    {
        const string text = "😀 Range: -5 °C to 10 °C.";
        var range = Assert.Single(LiteralParser.Parse(Tokenizer.Value.Tokenize(text)).OfType<LiteralRangeNode>());
        Assert.Equal(10, range.Location.Start);
        Assert.Equal("-5 °C to 10 °C", text.Substring(range.Location.Start, range.Location.Length));
        Assert.Equal("-5 °C", text.Substring(range.From.Location.Start, range.From.Location.Length));
        Assert.Equal("10 °C", text.Substring(range.To.Location.Start, range.To.Location.Length));
    }
}
