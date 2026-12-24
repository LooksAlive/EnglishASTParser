using System.Text;

namespace HIVE;

public static class EntityLinker
{
    private const int MaxCandidates = 8;

    public static DocumentNode Link(DocumentNode document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var mentions = DocumentTraversal.Entities(document)
            .Where(entity => entity.Head?.Kind is TokenKind.Word or TokenKind.UnknownWord)
            .Distinct<EntityExpressionNode>(ReferenceEqualityComparer.Instance)
            .OrderBy(entity => entity.Location.Start).ThenBy(entity => entity.Location.Length).ToArray();
        var previous = new Dictionary<string, List<EntityExpressionNode>>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < mentions.Length; index++)
        {
            var mention = mentions[index];
            mention.MentionId = index + 1;
            mention.CandidateAntecedents = [];
            if (mention.Head is null || TokenCursor.HasKind(mention.Head, WordKind.Pronoun) ||
                mention.Determiners.Any(token => token.Text.Equals("a", StringComparison.OrdinalIgnoreCase) ||
                    token.Text.Equals("an", StringComparison.OrdinalIgnoreCase) || token.Text.Equals("another", StringComparison.OrdinalIgnoreCase)))
                continue;
            var key = string.Join(" ", mention.Tokens.Where(token => token.Kind != TokenKind.Whitespace).Select(token => token.Text))
                .Normalize(NormalizationForm.FormC);
            if (!previous.TryGetValue(key, out var candidates)) previous[key] = candidates = [];
            mention.CandidateAntecedents = candidates.ToArray();
            candidates.Add(mention);
            if (candidates.Count > MaxCandidates) candidates.RemoveAt(0);
        }
        return document with { Entities = mentions };
    }
}