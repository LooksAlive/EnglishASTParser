namespace HIVE;

public sealed record UnknownSimilarity(string Text, int Count, string Source, string Relation);
public sealed record UnknownInsight(string Text, int Count, int Documents, IReadOnlyList<string> Characteristics,
    string ComparisonStatus, IReadOnlyList<UnknownSimilarity> SimilarWords, IReadOnlyList<AnalysisExample> Examples);
public sealed record UnknownGroup(string Kind, string Key, int Occurrences, IReadOnlyList<FrequencySummary> Members);
public sealed record PatternIndex(string Stream, int TokenCount, int DistinctPatterns, long Occurrences, IReadOnlyList<PatternSummary> Top);
public sealed record UnknownGroupOverview(string Kind, string Key, int Occurrences, int DistinctMembers, IReadOnlyList<FrequencySummary> TopMembers);
public sealed record PostAnalysisOverview(int SchemaVersion, string UnknownMeaning, string PatternMeaning, string GroupMeaning,
    string ComparisonMethod, int ComparisonBucketLimit, int TruncatedComparisonBuckets,
    int Documents, int Tokens, int UnknownTokens, int FilteredUnknownTokens,
    IReadOnlyList<PatternIndex> PatternIndex, IReadOnlyList<UnknownInsight> TopUnknownWords, IReadOnlyList<UnknownGroupOverview> TopUnknownGroups);
public sealed record PostAnalysisResult(int SchemaVersion, string UnknownMeaning, string PatternMeaning, string GroupMeaning,
    string ComparisonMethod, int ComparisonBucketLimit, int TruncatedComparisonBuckets,
    IReadOnlyList<PatternIndex> PatternIndex, CorpusAnalysis Analysis,
    IReadOnlyList<UnknownInsight> UnknownInsights, IReadOnlyList<UnknownGroup> UnknownGroups)
{
    public PostAnalysisOverview Overview() => new(SchemaVersion, UnknownMeaning, PatternMeaning, GroupMeaning,
        ComparisonMethod, ComparisonBucketLimit, TruncatedComparisonBuckets, Analysis.Documents, Analysis.Tokens,
        Analysis.UnknownTokens, Analysis.FilteredUnknownTokens, PatternIndex, UnknownInsights.Take(100).ToArray(),
        UnknownGroups.Take(100).Select(group => new UnknownGroupOverview(group.Kind, group.Key, group.Occurrences,
            group.Members.Count, group.Members.Take(20).ToArray())).ToArray());
}

public sealed partial class CorpusAnalyzer
{
    private const int ComparisonBucketLimit = 64;
    private const int SimilarityLimit = 8;

    public PostAnalysisResult CompleteDetailed()
    {
        var candidates = _unknown.Select(item => new UnknownSimilarity(item.Key, item.Value, "unknown", "one-edit"))
            .Concat(_knownWords.Select(item => new UnknownSimilarity(item.Key, item.Value, "observed-known", "one-edit")))
            .Where(item => item.Text.Length is >= 4 and <= 32 && item.Text.All(char.IsLetter))
            .OrderByDescending(item => item.Count).ThenBy(item => item.Text, StringComparer.OrdinalIgnoreCase).ToArray();
        var index = new Dictionary<string, List<UnknownSimilarity>>(StringComparer.OrdinalIgnoreCase);
        var truncated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            foreach (var signature in Signatures(candidate.Text).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!index.TryGetValue(signature, out var bucket)) index[signature] = bucket = [];
                if (bucket.Count < ComparisonBucketLimit) bucket.Add(candidate);
                else truncated.Add(signature);
            }
        }

        var insights = _unknown.OrderByDescending(item => item.Value).ThenBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
            .Select(item => new UnknownInsight(item.Key, item.Value, _unknownDocuments.GetValueOrDefault(item.Key),
                Characteristics(item.Key), ComparisonStatus(item.Key), FindSimilar(item.Key, index),
                _unknownExamples.GetValueOrDefault(item.Key)?.ToArray() ?? [])).ToArray();
        var groups = _unknown.SelectMany(item => GroupKeys(item.Key).Select(key =>
                (Kind: key.Kind, GroupKey: key.Key, Word: item.Key, Count: item.Value)))
            .GroupBy(item => (item.Kind, item.GroupKey), item => new FrequencySummary(item.Word, item.Count))
            .Where(group => group.Count() > 1)
            .Select(group => new UnknownGroup(group.Key.Kind, group.Key.GroupKey, group.Sum(item => item.Count),
                group.OrderByDescending(item => item.Count).ThenBy(item => item.Value, StringComparer.OrdinalIgnoreCase).ToArray()))
            .OrderByDescending(group => group.Occurrences).ThenBy(group => group.Kind, StringComparer.Ordinal)
            .ThenBy(group => group.Key, StringComparer.Ordinal).ToArray();
        var analysis = Complete(limit: int.MaxValue, minimumPatternOccurrences: 1);
        var patterns = new[]
        {
            (Name: "unparsed-sentence-lexical", Items: analysis.UnparsedLexicalPatterns),
            (Name: "unparsed-sentence-abstract", Items: analysis.UnparsedAbstractPatterns),
            (Name: "unparsed-block-lexical", Items: analysis.UnparsedBlockLexicalPatterns),
            (Name: "unparsed-block-abstract", Items: analysis.UnparsedBlockAbstractPatterns),
            (Name: "unparsed-sentence-wildcard", Items: analysis.UnparsedWildcardPatterns),
            (Name: "unparsed-block-wildcard", Items: analysis.UnparsedBlockWildcardPatterns)
        }.SelectMany(stream => stream.Items.GroupBy(item => item.Pattern.Count(character => character == ' ') + 1)
            .OrderBy(group => group.Key)
            .Select(group => new PatternIndex(stream.Name, group.Key, group.Count(), group.Sum(item => (long)item.Count),
                group.Take(25).ToArray()))).ToArray();
        return new PostAnalysisResult(2,
            "No lexical match from the configured matcher and not a supported contraction; characteristics and spelling neighbors do not establish the cause.",
            "Contiguous token n-grams in sentence unparsed spans and separately in explicit unparsed blocks; lexical and supported contraction kinds are alternatives, not resolved grammatical roles. A wildcard matches exactly one interior token. Example text is bounded source context, not the matched text; location identifies the match and contextLocation identifies the excerpt. Formatting is skipped; line breaks, opaque tokens, filtered artifacts and unrecognized symbols stop windows. Counts and streams can overlap.",
            "Shape and case-insensitive four-character prefix/suffix groups indicate shared surface forms only, not common meaning or morphology.",
            "Observed unknown and known alphabetic words of length 4-32, one insertion/deletion/substitution; at most 8 neighbors per word.",
            ComparisonBucketLimit, truncated.Count, patterns, analysis, insights, groups);
    }

    private static IReadOnlyList<UnknownSimilarity> FindSimilar(string text, Dictionary<string, List<UnknownSimilarity>> index)
    {
        if (text.Length is < 4 or > 32 || !text.All(char.IsLetter)) return [];
        var candidates = new Dictionary<string, UnknownSimilarity>(StringComparer.OrdinalIgnoreCase);
        foreach (var signature in Signatures(text).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!index.TryGetValue(signature, out var bucket)) continue;
            foreach (var candidate in bucket)
                if (!candidates.ContainsKey(candidate.Text) && OneEditApart(text, candidate.Text)) candidates[candidate.Text] = candidate;
        }
        return candidates.Values.OrderByDescending(item => item.Count).ThenBy(item => item.Text, StringComparer.OrdinalIgnoreCase)
            .Take(SimilarityLimit).ToArray();
    }

    private static string ComparisonStatus(string text) => text.Length is < 4 or > 32 ? "not-compared-length" :
        !text.All(char.IsLetter) ? "not-compared-nonletter" : "compared";

    private static IEnumerable<string> Signatures(string text)
    {
        yield return text;
        for (var index = 0; index < text.Length; index++) yield return text.Remove(index, 1);
    }

    private static IReadOnlyList<string> Characteristics(string text)
    {
        var result = new List<string> { Classify(text) };
        if (text.Any(character => character > 127)) result.Add("non-ascii");
        if (text.Any(char.IsDigit)) result.Add("contains-digit");
        return result;
    }

    private static IEnumerable<(string Kind, string Key)> GroupKeys(string text)
    {
        foreach (var characteristic in Characteristics(text)) yield return ("shape", characteristic);
        if (text.Length >= 6 && text.All(char.IsLetter))
        {
            yield return ("prefix-4", text[..4].ToLowerInvariant());
            yield return ("suffix-4", text[^4..].ToLowerInvariant());
        }
    }
}