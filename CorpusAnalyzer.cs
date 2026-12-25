namespace HIVE;

public sealed record FrequencySummary(string Value, int Count);
public sealed record AnalysisExample(string? Source, string Text)
{
    public Location? Location { get; init; }
    public Location? ContextLocation { get; init; }
    public string? MatchText { get; init; }
    public bool MatchTruncated { get; init; }
    public bool ContextClippedBefore { get; init; }
    public bool ContextClippedAfter { get; init; }
}
public sealed record PatternSummary(string Pattern, int Count, int Documents,
    [property: System.Text.Json.Serialization.JsonIgnore] AnalysisExample? Example)
{
    public IReadOnlyList<AnalysisExample> Examples { get; init; } = [];
}
public sealed record SpellingCluster(IReadOnlyList<FrequencySummary> Variants);
public sealed record UnknownTokenSummary(string Text, int Count, string Category, IReadOnlyList<string> SimilarWords)
{
    public int Documents { get; init; }
    public IReadOnlyList<AnalysisExample> Examples { get; init; } = [];
}
public sealed record CorpusAnalysis(int Documents, int Tokens, int UnknownTokens, int UnderstoodSentences,
    int PartialSentences, int UnparsedSentences, IReadOnlyList<UnknownTokenSummary> UnknownWords,
    IReadOnlyList<FrequencySummary> UnknownCategories, IReadOnlyList<FrequencySummary> UnparsedStarts,
    IReadOnlyList<FrequencySummary> GrammarStructures, int EntityMentions, int FilteredUnknownTokens,
    IReadOnlyList<FrequencySummary> FilteredReasons, IReadOnlyList<PatternSummary> UnknownSequences,
    IReadOnlyList<PatternSummary> UnparsedPatterns, IReadOnlyList<SpellingCluster> SpellingClusters)
{
    public IReadOnlyList<PatternSummary> LexicalPatterns { get; init; } = [];
    public IReadOnlyList<PatternSummary> UnparsedLexicalPatterns { get; init; } = [];
    public IReadOnlyList<PatternSummary> QuotedLexicalPatterns { get; init; } = [];
    public IReadOnlyList<PatternSummary> UnparsedAbstractPatterns { get; init; } = [];
    public IReadOnlyList<PatternSummary> UnparsedBlockLexicalPatterns { get; init; } = [];
    public IReadOnlyList<PatternSummary> UnparsedBlockAbstractPatterns { get; init; } = [];
    public IReadOnlyList<PatternSummary> UnparsedWildcardPatterns { get; init; } = [];
    public IReadOnlyList<PatternSummary> UnparsedBlockWildcardPatterns { get; init; } = [];
    public int DataValues { get; init; }
    public int AmbiguousDataValues { get; init; }
}

public sealed partial class CorpusAnalyzer
{
    private readonly Dictionary<string, int> _unknown = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _knownWords = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _unparsedStarts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _unknownDocuments = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<AnalysisExample>> _unknownExamples = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _filteredReasons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PatternStats> _unknownSequences = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PatternStats> _unparsedPatterns = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PatternStats> _lexicalPatterns = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PatternStats> _unparsedLexicalPatterns = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PatternStats> _unparsedAbstractPatterns = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PatternStats> _unparsedBlockLexicalPatterns = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PatternStats> _unparsedBlockAbstractPatterns = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PatternStats> _unparsedWildcardPatterns = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PatternStats> _unparsedBlockWildcardPatterns = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _structures = new(StringComparer.Ordinal);
    private int _documents;
    private int _tokens;
    private int _unknownTokens;
    private int _filteredUnknownTokens;
    private int _understood;
    private int _partial;
    private int _unparsed;
    private int _entityMentions;
    private int _dataValues;
    private int _ambiguousDataValues;

    public void Observe(DocumentNode document, string? source = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        _documents++;
        _tokens += document.Tokens.Count;
        _entityMentions += document.Entities.Count;
        var imageRanges = document.Inlines.Where(inline => inline.Kind == MarkdownInlineKind.Image)
            .Select(inline => inline.Location).ToList();
        void CollectImages(IEnumerable<AstNode> nodes)
        {
            foreach (var node in nodes)
            {
                if (node is SectionNode section) CollectImages(section.Contents);
                else if (node is ImageBlockNode or FigureNode) imageRanges.Add(node.Location);
            }
        }
        CollectImages(document.Contents);
        var mergedImages = new List<Location>();
        foreach (var range in imageRanges.OrderBy(range => range.Start))
        {
            if (mergedImages.Count > 0 && range.Start <= mergedImages[^1].End)
            {
                var previous = mergedImages[^1];
                mergedImages[^1] = new Location(previous.Start, Math.Max(previous.End, range.End) - previous.Start);
            }
            else mergedImages.Add(range);
        }
        var imageIndex = 0;
        var seenUnknown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var filteredLocations = new HashSet<Location>();
        for (var index = 0; index < document.Tokens.Count; index++)
        {
            var token = document.Tokens[index];
            while (imageIndex < mergedImages.Count && mergedImages[imageIndex].End <= token.Location.Start) imageIndex++;
            if (token.Kind == TokenKind.Word) _knownWords[token.Text] = _knownWords.GetValueOrDefault(token.Text) + 1;
            if (token.Kind != TokenKind.UnknownWord) continue;
            _unknownTokens++;
            var reason = imageIndex < mergedImages.Count && token.Location.Start >= mergedImages[imageIndex].Start &&
                token.Location.End <= mergedImages[imageIndex].End ? "image" :
                IsFileExtension(document.Tokens, index) ? "file extension" : null;
            if (reason is not null)
            {
                _filteredUnknownTokens++;
                _filteredReasons[reason] = _filteredReasons.GetValueOrDefault(reason) + 1;
                filteredLocations.Add(token.Location);
                continue;
            }
            _unknown[token.Text] = _unknown.GetValueOrDefault(token.Text) + 1;
            if (seenUnknown.Add(token.Text)) _unknownDocuments[token.Text] = _unknownDocuments.GetValueOrDefault(token.Text) + 1;
            if (!_unknownExamples.TryGetValue(token.Text, out var examples)) _unknownExamples[token.Text] = examples = [];
            if (examples.Count < 2 && (source is null || examples.All(example => example.Source != source)))
                examples.Add(CreateExample(source, document.Text, token.Location, document.Location));
        }
        var seenSequences = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPatterns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenLexical = new HashSet<string>(StringComparer.Ordinal);
        var seenUnparsedLexical = new HashSet<string>(StringComparer.Ordinal);
        var seenUnparsedAbstract = new HashSet<string>(StringComparer.Ordinal);
        var seenUnparsedWildcard = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sentence in document.Sentences)
        {
            if (sentence.Data is { } data)
            {
                _dataValues++;
                if (data.IsAmbiguous) _ambiguousDataValues++;
            }
            ObserveLexical(sentence.Tokens, _lexicalPatterns, seenLexical, filteredLocations, source, document.Text,
                contextRange: sentence.Location);
            var run = new Queue<Token>();
            foreach (var token in sentence.Tokens)
            {
                if (token.Kind == TokenKind.Whitespace && !token.Text.Any(character => character is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029')) continue;
                if (token.Kind != TokenKind.UnknownWord || filteredLocations.Contains(token.Location)) { run.Clear(); continue; }
                run.Enqueue(token);
                if (run.Count > 3) run.Dequeue();
                var sequence = run.ToArray();
                for (var size = 2; size <= sequence.Length; size++)
                {
                    var selected = sequence[^size..];
                    var key = string.Join(" ", selected.Select(item => item.Text));
                    var span = new Location(selected[0].Location.Start, selected[^1].Location.End - selected[0].Location.Start);
                    Record(_unknownSequences, seenSequences, key, source, document.Text, span, sentence.Location);
                }
            }
            foreach (var node in sentence.Nodes) ObserveStructure(node);
            switch (sentence.Status)
            {
                case SentenceParseStatus.Understood: _understood++; break;
                case SentenceParseStatus.Partial: _partial++; break;
                default: _unparsed++; break;
            }
            foreach (var unparsed in sentence.Nodes.OfType<UnparsedTextNode>())
            {
                ObserveLexical(sentence.Tokens.Where(token => token.Location.Start >= unparsed.Location.Start &&
                    token.Location.End <= unparsed.Location.End), _unparsedLexicalPatterns, seenUnparsedLexical,
                    filteredLocations, source, document.Text, 1, contextRange: sentence.Location);
                ObserveLexical(sentence.Tokens.Where(token => token.Location.Start >= unparsed.Location.Start &&
                    token.Location.End <= unparsed.Location.End), _unparsedAbstractPatterns, seenUnparsedAbstract,
                    filteredLocations, source, document.Text, 1, abstractKinds: true,
                    _unparsedWildcardPatterns, seenUnparsedWildcard, sentence.Location);
                var first = sentence.Tokens.FirstOrDefault(token => token.Location.End > unparsed.Location.Start &&
                    token.Location.Start < unparsed.Location.End && token.Kind != TokenKind.Whitespace);
                if (first is not null)
                    _unparsedStarts[first.Text] = _unparsedStarts.GetValueOrDefault(first.Text) + 1;
                var prefix = sentence.Tokens.Where(token => token.Location.End > unparsed.Location.Start &&
                    token.Location.Start < unparsed.Location.End && token.Kind is not (TokenKind.Whitespace or TokenKind.Formatting))
                    .Take(4).ToArray();
                if (prefix.Length > 0)
                {
                    var pattern = string.Join(" ", prefix.Select(TokenShape));
                    Record(_unparsedPatterns, seenPatterns, pattern, source, document.Text, unparsed.Location, sentence.Location);
                }
            }
        }
        var seenBlockLexical = new HashSet<string>(StringComparer.Ordinal);
        var seenBlockAbstract = new HashSet<string>(StringComparer.Ordinal);
        var seenBlockWildcard = new HashSet<string>(StringComparer.Ordinal);
        var formatting = document.Formatting.OrderBy(range => range.Start).ToArray();
        foreach (var block in DocumentCoverage.UnparsedBlocks(document))
        {
            var tokens = TokensInRange(document.Tokens, block.Location)
                .Select(token => MarkdownTokenizer.ApplyFormatting(token, formatting));
            ObserveLexical(tokens, _unparsedBlockLexicalPatterns, seenBlockLexical, filteredLocations, source, document.Text, 1,
                contextRange: block.Location);
            ObserveLexical(tokens, _unparsedBlockAbstractPatterns, seenBlockAbstract, filteredLocations, source, document.Text, 1,
                abstractKinds: true, _unparsedBlockWildcardPatterns, seenBlockWildcard, block.Location);
        }
    }

    public CorpusAnalysis Complete(WordNetDatabase? wordNet = null, int limit = 10, int minimumPatternOccurrences = 2)
    {
        if (limit < 0) throw new ArgumentOutOfRangeException(nameof(limit));
        if (minimumPatternOccurrences < 1) throw new ArgumentOutOfRangeException(nameof(minimumPatternOccurrences));
        var topWords = _unknown.OrderByDescending(item => item.Value).ThenBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
            .Take(limit).ToArray();
        var keys = topWords.Where(item => item.Key.Length is >= 3 and <= 32 && item.Key.All(char.IsLetter))
            .SelectMany(item => Enumerable.Range(Math.Max(3, item.Key.Length - 1), item.Key.Length < 4 ? item.Key.Length - 1 : 3)
                .Select(length => (char.ToLowerInvariant(item.Key[0]), length))).ToHashSet();
        var vocabulary = wordNet is null || keys.Count == 0 ? null : wordNet.Entries.Values.Select(entry => entry.Lemma)
            .Where(word => word.Length is >= 3 and <= 33 && keys.Contains((char.ToLowerInvariant(word[0]), word.Length)) && word.All(char.IsLetter))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .GroupBy(word => (char.ToLowerInvariant(word[0]), word.Length))
            .ToDictionary(group => group.Key, group => group.OrderBy(word => word, StringComparer.OrdinalIgnoreCase).Take(2000).ToArray());
        var words = topWords.Select(item => new UnknownTokenSummary(item.Key, item.Value, Classify(item.Key),
                Similar(item.Key, vocabulary))
            {
                Documents = _unknownDocuments.GetValueOrDefault(item.Key),
                Examples = _unknownExamples.GetValueOrDefault(item.Key)?.ToArray() ?? []
            }).ToArray();
        var categories = _unknown.GroupBy(item => Classify(item.Key)).Select(group => new FrequencySummary(group.Key, group.Sum(item => item.Value)))
            .OrderByDescending(item => item.Count).ThenBy(item => item.Value, StringComparer.Ordinal).ToArray();
        var starts = _unparsedStarts.OrderByDescending(item => item.Value).ThenBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
            .Take(limit).Select(item => new FrequencySummary(item.Key, item.Value)).ToArray();
        var structures = _structures.OrderByDescending(item => item.Value).ThenBy(item => item.Key, StringComparer.Ordinal)
            .Select(item => new FrequencySummary(item.Key, item.Value)).ToArray();
        return new CorpusAnalysis(_documents, _tokens, _unknownTokens, _understood, _partial, _unparsed,
            words, categories, starts, structures, _entityMentions, _filteredUnknownTokens,
            _filteredReasons.OrderByDescending(item => item.Value).Select(item => new FrequencySummary(item.Key, item.Value)).ToArray(),
            Summaries(_unknownSequences, limit, minimumPatternOccurrences), Summaries(_unparsedPatterns, limit, minimumPatternOccurrences), Clusters(limit))
        {
            DataValues = _dataValues,
            AmbiguousDataValues = _ambiguousDataValues,
            LexicalPatterns = Summaries(_lexicalPatterns, limit, minimumPatternOccurrences),
            UnparsedLexicalPatterns = Summaries(_unparsedLexicalPatterns, limit, minimumPatternOccurrences),
            QuotedLexicalPatterns = Summaries(_lexicalPatterns.Where(item => item.Key.Split(' ').Contains("Quote")), limit, minimumPatternOccurrences),
            UnparsedAbstractPatterns = Summaries(_unparsedAbstractPatterns, limit, minimumPatternOccurrences),
            UnparsedBlockLexicalPatterns = Summaries(_unparsedBlockLexicalPatterns, limit, minimumPatternOccurrences),
            UnparsedBlockAbstractPatterns = Summaries(_unparsedBlockAbstractPatterns, limit, minimumPatternOccurrences),
            UnparsedWildcardPatterns = Summaries(_unparsedWildcardPatterns, limit, minimumPatternOccurrences),
            UnparsedBlockWildcardPatterns = Summaries(_unparsedBlockWildcardPatterns, limit, minimumPatternOccurrences)
        };
    }

    private static IReadOnlyList<Token> TokensInRange(IReadOnlyList<Token> tokens, Location location)
    {
        var lower = 0;
        var upper = tokens.Count;
        while (lower < upper)
        {
            var middle = lower + (upper - lower) / 2;
            if (tokens[middle].Location.Start < location.Start) lower = middle + 1;
            else upper = middle;
        }
        var result = new List<Token>();
        for (var index = lower; index < tokens.Count && tokens[index].Location.Start < location.End; index++)
            if (tokens[index].Location.End <= location.End) result.Add(tokens[index]);
        return result;
    }

    private static void ObserveLexical(IEnumerable<Token> tokens, Dictionary<string, PatternStats> groups,
        HashSet<string> seen, HashSet<Location> filtered, string? source, string text, int minimumSize = 3, bool abstractKinds = false,
        Dictionary<string, PatternStats>? wildcardGroups = null, HashSet<string>? wildcardSeen = null, Location? contextRange = null)
    {
        var window = new Queue<(Token Token, string Shape)>();
        foreach (var token in tokens)
        {
            if (token.Kind == TokenKind.Formatting) continue;
            if (token.Kind == TokenKind.Whitespace)
            {
                if (token.Text.Any(character => character is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029')) window.Clear();
                continue;
            }
            if (filtered.Contains(token.Location) || token.Kind == TokenKind.Opaque) { window.Clear(); continue; }
            var shape = abstractKinds ? AbstractShape(token) : LexicalShape(token);
            if (shape == "Symbol") { window.Clear(); continue; }
            window.Enqueue((token, shape));
            if (window.Count > 4) window.Dequeue();
            var items = window.ToArray();
            for (var size = minimumSize; size <= items.Length; size++)
            {
                var selected = items[^size..];
                var pattern = string.Join(" ", selected.Select(item => item.Shape));
                var span = new Location(selected[0].Token.Location.Start, selected[^1].Token.Location.End - selected[0].Token.Location.Start);
                Record(groups, seen, pattern, source, text, span, contextRange ?? new Location(0, text.Length));
                if (wildcardGroups is not null && wildcardSeen is not null)
                    for (var wildcard = 1; wildcard < selected.Length - 1; wildcard++)
                    {
                        var generalized = string.Join(" ", selected.Select((item, index) => index == wildcard ? "*" : item.Shape));
                        Record(wildcardGroups, wildcardSeen, generalized, source, text, span, contextRange ?? new Location(0, text.Length));
                    }
            }
        }
    }

    private static string LexicalShape(Token token)
    {
        if (token.Text is "\"" or "\u201c" or "\u201d") return "Quote";
        if (token.Kind == TokenKind.UnknownWord) return "Unknown";
        if (token.Kind == TokenKind.Number) return "Number";
        if (token.Kind == TokenKind.Word)
        {
            var kinds = PossibleKinds(token).Distinct().Order().Select(kind => kind.ToString()).ToArray();
            return kinds.Length == 0 ? "Word" : string.Join("|", kinds);
        }
        return token.Text is "." or "," or ":" or ";" or "-" or "/" or "(" or ")" or "%" ? token.Text : "Symbol";
    }

    private static string AbstractShape(Token token)
    {
        if (token.Kind != TokenKind.Word) return LexicalShape(token);
        var groups = PossibleKinds(token).Select(kind => kind switch
        {
            WordKind.Noun or WordKind.Pronoun => "Nominal",
            WordKind.Verb => "Predicate",
            WordKind.Adjective or WordKind.Adverb => "Modifier",
            WordKind.Preposition or WordKind.Particle => "Relation",
            _ => kind.ToString()
        }).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return groups.Length == 0 ? "Word" : string.Join("|", groups);
    }

    private static IEnumerable<WordKind> PossibleKinds(Token token) => token.Words.Count > 0
        ? token.Words.Select(word => word.Kind)
        : Enum.GetValues<WordKind>().Where(kind => TokenCursor.HasKind(token, kind));

    private sealed class PatternStats
    {
        public int Count { get; set; }
        public int Documents { get; set; }
        public List<AnalysisExample> Examples { get; } = [];
    }

    private static void Record(Dictionary<string, PatternStats> groups, HashSet<string> seen, string pattern,
        string? source, string text, Location location, Location contextRange)
    {
        if (!groups.TryGetValue(pattern, out var item)) groups[pattern] = item = new PatternStats();
        item.Count++;
        if (seen.Add(pattern))
        {
            item.Documents++;
            if (item.Examples.Count < 3)
                item.Examples.Add(CreateExample(source, text, location, contextRange));
        }
    }

    private static PatternSummary[] Summaries(IEnumerable<KeyValuePair<string, PatternStats>> groups, int limit, int minimumOccurrences) => groups
        .Where(item => item.Value.Count >= minimumOccurrences).OrderByDescending(item => item.Value.Count)
        .ThenBy(item => item.Key, StringComparer.OrdinalIgnoreCase).Take(limit)
        .Select(item => new PatternSummary(item.Key, item.Value.Count, item.Value.Documents, item.Value.Examples.FirstOrDefault())
        {
            Examples = item.Value.Examples.ToArray()
        }).ToArray();

    private IReadOnlyList<SpellingCluster> Clusters(int limit)
    {
        if (limit == 0) return [];
        var words = _unknown.Where(item => item.Value > 1 && item.Key.Length is >= 4 and <= 32 && item.Key.All(char.IsLetter) &&
                Classify(item.Key) != "uppercase")
            .OrderByDescending(item => item.Value).ThenBy(item => item.Key, StringComparer.OrdinalIgnoreCase).Take(400).ToArray();
        var assigned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var clusters = new List<SpellingCluster>();
        foreach (var word in words)
        {
            if (assigned.Contains(word.Key)) continue;
            var variants = new List<FrequencySummary> { new(word.Key, word.Value) };
            foreach (var candidate in words)
            {
                if (variants.Count == 5) break;
                if (assigned.Contains(candidate.Key) || candidate.Key.Equals(word.Key, StringComparison.OrdinalIgnoreCase) ||
                    !candidate.Key.StartsWith(word.Key[..2], StringComparison.OrdinalIgnoreCase) || !OneEditApart(word.Key, candidate.Key)) continue;
                variants.Add(new FrequencySummary(candidate.Key, candidate.Value));
            }
            if (variants.Count < 2) continue;
            foreach (var variant in variants) assigned.Add(variant.Value);
            clusters.Add(new SpellingCluster(variants));
            if (clusters.Count == limit) break;
        }
        return clusters;
    }

    private static string TokenShape(Token token)
    {
        if (token.Kind == TokenKind.Number) return "<number>";
        if (token.Kind == TokenKind.Opaque) return "<opaque>";
        if (token.Kind == TokenKind.UnknownWord)
            return token.Text.Length is >= 2 and <= 5 && Classify(token.Text) == "uppercase"
                ? token.Text : "<unknown:" + Classify(token.Text) + ">";
        if (token.Kind == TokenKind.Word)
        {
            if (token.Text.Length is >= 2 and <= 5 && token.Text.Where(char.IsLetter).All(char.IsUpper)) return token.Text;
            if (token.Words.Any(word => word.Kind is WordKind.Preposition or WordKind.Conjunction or WordKind.Determiner or WordKind.Pronoun or WordKind.Particle))
                return token.Text.ToLowerInvariant();
            return "<word>";
        }
        return token.Text;
    }

    private static AnalysisExample CreateExample(string? source, string text, Location location, Location contextRange)
    {
        var matchEnd = (int)Math.Min(location.End, (long)location.Start + 40);
        if (matchEnd < location.End && matchEnd > location.Start &&
            char.IsHighSurrogate(text[matchEnd - 1]) && char.IsLowSurrogate(text[matchEnd]))
            matchEnd--;
        var start = Math.Max(contextRange.Start, location.Start - 35);
        var end = (int)Math.Min(contextRange.End, (long)matchEnd + 35);
        var minStart = Math.Max(contextRange.Start, start - 24);
        var maxEnd = (int)Math.Min(contextRange.End, (long)end + 24);
        while (start > minStart && IsWordCharacter(text[start - 1]) && IsWordCharacter(text[start])) start--;
        while (end < maxEnd && IsWordCharacter(text[end - 1]) && IsWordCharacter(text[end])) end++;
        if (start > contextRange.Start && char.IsLowSurrogate(text[start]) && char.IsHighSurrogate(text[start - 1])) start--;
        if (end < contextRange.End && end > 0 && char.IsHighSurrogate(text[end - 1]) && char.IsLowSurrogate(text[end])) end++;
        var context = new Location(start, end - start);
        return new AnalysisExample(source, text[start..end])
        {
            Location = location,
            ContextLocation = context,
            MatchText = text[location.Start..matchEnd],
            MatchTruncated = matchEnd < location.End,
            ContextClippedBefore = start > 0,
            ContextClippedAfter = end < text.Length
        };
    }

    private static bool IsWordCharacter(char character) => char.IsLetterOrDigit(character) ||
        char.GetUnicodeCategory(character) is System.Globalization.UnicodeCategory.NonSpacingMark or
            System.Globalization.UnicodeCategory.SpacingCombiningMark or System.Globalization.UnicodeCategory.EnclosingMark;

    private static bool IsFileExtension(IReadOnlyList<Token> tokens, int index) => index >= 2 &&
        tokens[index - 1].Text == "." && tokens[index - 1].Location.End == tokens[index].Location.Start &&
        tokens[index - 2].Location.End == tokens[index - 1].Location.Start &&
        tokens[index].Text.ToLowerInvariant() is "png" or "jpg" or "jpeg" or "gif" or "svg" or "webp" or "pdf" or "docx" or "xlsx" or "html" or "htm";

    private void ObserveStructure(AstNode node)
    {
        var kind = node.GetType().Name;
        _structures[kind] = _structures.GetValueOrDefault(kind) + 1;
        switch (node)
        {
            case ActionStatementNode statement:
                foreach (var modifier in statement.Modifiers) ObserveStructure(modifier);
                foreach (var infinitive in statement.Infinitives) ObserveStructure(infinitive);
                foreach (var subordinate in statement.Subordinates) ObserveStructure(subordinate);
                foreach (var subordinate in statement.SubjectClauses) ObserveStructure(subordinate);
                foreach (var coordination in statement.Coordinations) ObserveStructure(coordination);
                foreach (var adverbial in statement.LeadIns.Concat(statement.Adjuncts)) ObserveStructure(adverbial);
                break;
            case CoordinatedActionNode coordination:
                ObserveStructure(coordination.Statement);
                break;
            case SubordinateActionNode subordinate:
                ObserveStructure(subordinate.Statement);
                break;
            case InfinitiveExpressionNode infinitive:
                foreach (var modifier in infinitive.Modifiers) ObserveStructure(modifier);
                foreach (var adverbial in infinitive.Adjuncts) ObserveStructure(adverbial);
                break;
            case AdverbialExpressionNode adverbial:
                if (adverbial.Phrase is not null) ObserveStructure(adverbial.Phrase);
                if (adverbial.Clause is not null) ObserveStructure(adverbial.Clause);
                if (adverbial.Infinitive is not null) ObserveStructure(adverbial.Infinitive);
                break;
        }
    }

    private static string Classify(string text)
    {
        if (text.Any(character => character is '-' or '\u2010' or '\u2011')) return "hyphenated";
        if (text.Any(character => character is '\'' or '\u2019' or '\u02bc')) return "apostrophe";
        if (text.Length > 1 && text.Where(char.IsLetter).All(char.IsUpper)) return "uppercase";
        return text.Length > 0 && char.IsUpper(text[0]) ? "capitalized" : "other";
    }

    private static IReadOnlyList<string> Similar(string text, Dictionary<(char, int), string[]>? vocabulary)
    {
        if (vocabulary is null || text.Length is < 3 or > 32 || !text.All(char.IsLetter)) return [];
        var result = new List<string>();
        var first = char.ToLowerInvariant(text[0]);
        for (var length = Math.Max(3, text.Length - 1); length <= text.Length + 1; length++)
        {
            if (!vocabulary.TryGetValue((first, length), out var candidates)) continue;
            foreach (var candidate in candidates)
            {
                if (OneEditApart(text, candidate)) result.Add(candidate);
                if (result.Count == 3) return result;
            }
        }
        return result;
    }

    private static bool OneEditApart(string first, string second)
    {
        if (Math.Abs(first.Length - second.Length) > 1 || first.Equals(second, StringComparison.OrdinalIgnoreCase)) return false;
        var left = 0;
        var right = 0;
        var edits = 0;
        while (left < first.Length && right < second.Length)
        {
            if (char.ToLowerInvariant(first[left]) == char.ToLowerInvariant(second[right])) { left++; right++; continue; }
            if (++edits > 1) return false;
            if (first.Length >= second.Length) left++;
            if (second.Length >= first.Length) right++;
        }
        return edits + (left < first.Length || right < second.Length ? 1 : 0) == 1;
    }
}