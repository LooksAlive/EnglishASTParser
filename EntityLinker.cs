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
            if (mention.Head is null || TokenCursor.HasKind(mention.Head, WordKind.Pronoun))
                continue;
            var initial = mention.Tokens.FirstOrDefault(token => token.Kind is not (TokenKind.Whitespace or TokenKind.Formatting));
            var article = initial is not null && initial.Text.ToLowerInvariant() is "a" or "an" or "another" or "the";
            var indefinite = initial is not null && initial.Text.ToLowerInvariant() is "a" or "an" or "another";
            var key = (article ? "article:" : "exact:") + SurfaceKey(mention, article);
            if (!previous.TryGetValue(key, out var candidates)) previous[key] = candidates = [];
            if (!indefinite) mention.CandidateAntecedents = candidates.ToArray();
            candidates.Add(mention);
            if (candidates.Count > MaxCandidates) candidates.RemoveAt(0);
        }
        return document with { Entities = mentions };
    }

    internal static string SurfaceKey(EntityExpressionNode mention, bool skipArticle)
    {
        var tokens = mention.Tokens.Where(token => token.Kind is not (TokenKind.Whitespace or TokenKind.Formatting));
        if (skipArticle) tokens = tokens.Skip(1);
        var key = new StringBuilder(string.Join("\u001f", tokens.Select(token => token.Text)));
        foreach (var modifier in mention.Modifiers)
        {
            key.Append('\u001e').Append(modifier.Conjunction?.Text).Append('\u001f')
                .Append(modifier.LeadingMarker?.Text).Append('\u001f').Append(modifier.Preposition.Text)
                .Append('\u001f').Append(SurfaceKey(modifier.Object, false));
        }
        return key.ToString().Normalize(NormalizationForm.FormC);
    }
}