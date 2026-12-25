namespace HIVE;

public static class DocumentTraversal
{
    public static IEnumerable<EntityExpressionNode> Entities(DocumentNode document)
    {
        foreach (var sentence in document.Sentences)
            foreach (var entity in SentenceEntities(sentence)) yield return entity;
    }

    internal static IEnumerable<EntityExpressionNode> SentenceEntities(SentenceNode sentence)
    {
        foreach (var node in sentence.Nodes)
            foreach (var entity in Entities(node)) yield return entity;
        foreach (var group in sentence.Groups.Where(group => !group.IsTentative))
            foreach (var nested in group.Sentences)
                foreach (var entity in SentenceEntities(nested)) yield return entity;
    }

    internal static IEnumerable<EntityExpressionNode> Entities(AstNode node)
    {
        switch (node)
        {
            case EntityExpressionNode entity:
                yield return entity;
                foreach (var modifier in entity.Modifiers)
                    foreach (var child in Entities(modifier)) yield return child;
                foreach (var conjunct in entity.Conjuncts)
                    foreach (var child in Entities(conjunct)) yield return child;
                break;
            case ActionStatementNode statement:
                if (statement.Subject is not null)
                    foreach (var child in Entities(statement.Subject)) yield return child;
                foreach (var argument in statement.Arguments)
                    foreach (var child in Entities(argument.Value)) yield return child;
                foreach (var modifier in statement.Modifiers)
                    foreach (var child in Entities(modifier)) yield return child;
                foreach (var adverbial in statement.LeadIns.Concat(statement.Adjuncts))
                {
                    if (adverbial.Phrase is not null)
                        foreach (var child in Entities(adverbial.Phrase)) yield return child;
                    if (adverbial.Infinitive is not null)
                        foreach (var child in Entities(adverbial.Infinitive)) yield return child;
                    if (adverbial.Clause is not null)
                        foreach (var child in Entities(adverbial.Clause.Statement)) yield return child;
                }
                foreach (var infinitive in statement.Infinitives)
                {
                    foreach (var child in Entities(infinitive)) yield return child;
                }
                foreach (var subordinate in statement.Subordinates)
                    foreach (var child in Entities(subordinate.Statement)) yield return child;
                foreach (var subordinate in statement.SubjectClauses)
                    foreach (var child in Entities(subordinate.Statement)) yield return child;
                foreach (var coordination in statement.Coordinations)
                    foreach (var child in Entities(coordination.Statement)) yield return child;
                break;
            case PrepositionalModifierNode modifier:
                foreach (var child in Entities(modifier.Object)) yield return child;
                break;
            case PrepositionalFragmentNode prepositionalFragment:
                foreach (var child in Entities(prepositionalFragment.Phrase)) yield return child;
                break;
            case InfinitiveExpressionNode infinitive:
                if (infinitive.Object is not null)
                    foreach (var child in Entities(infinitive.Object)) yield return child;
                foreach (var modifier in infinitive.Modifiers)
                    foreach (var child in Entities(modifier)) yield return child;
                foreach (var adverbial in infinitive.Adjuncts)
                    foreach (var child in Entities(adverbial)) yield return child;
                if (infinitive.BareComplement is { } complement)
                    foreach (var child in Entities(complement)) yield return child;
                break;
            case BareInfinitiveExpressionNode bare:
                if (bare.Object is not null)
                    foreach (var child in Entities(bare.Object)) yield return child;
                foreach (var modifier in bare.Modifiers)
                    foreach (var child in Entities(modifier)) yield return child;
                foreach (var adverbial in bare.Adjuncts)
                    foreach (var child in Entities(adverbial)) yield return child;
                break;
            case AdverbialExpressionNode adverbial:
                if (adverbial.Phrase is not null)
                    foreach (var child in Entities(adverbial.Phrase)) yield return child;
                if (adverbial.Infinitive is not null)
                    foreach (var child in Entities(adverbial.Infinitive)) yield return child;
                if (adverbial.Clause is not null)
                    foreach (var child in Entities(adverbial.Clause.Statement)) yield return child;
                break;
            case CoordinatedActionNode coordination:
                foreach (var child in Entities(coordination.Statement)) yield return child;
                break;
            case FragmentExpressionNode fragment:
                foreach (var child in Entities(fragment.Head)) yield return child;
                foreach (var modifier in fragment.Modifiers)
                    foreach (var child in Entities(modifier)) yield return child;
                foreach (var apposition in fragment.Appositions)
                    foreach (var child in Entities(apposition)) yield return child;
                break;
        }
    }

    public static IEnumerable<SentenceNode> Sentences(IEnumerable<AstNode> nodes)
    {
        foreach (var node in nodes)
        {
            switch (node)
            {
                case SectionNode section:
                    foreach (var sentence in section.Heading.Sentences) yield return sentence;
                    foreach (var sentence in Sentences(section.Contents)) yield return sentence;
                    break;
                case ParagraphNode paragraph:
                    foreach (var sentence in paragraph.Sentences) yield return sentence;
                    break;
                case TableBlockNode table:
                    foreach (var sentence in TableSentences(table)) yield return sentence;
                    break;
                case OtherBlockNode block:
                    foreach (var sentence in block.Sentences) yield return sentence;
                    foreach (var item in block.Items)
                        foreach (var sentence in item.Sentences) yield return sentence;
                    foreach (var table in block.Tables)
                        foreach (var sentence in TableSentences(table)) yield return sentence;
                    break;
            }
        }
    }

    private static IEnumerable<SentenceNode> TableSentences(TableBlockNode table)
    {
        var rows = table.Header is { } header ? table.Rows.Prepend(header) : table.Rows;
        return rows.SelectMany(row => row.Cells).SelectMany(cell => cell.Sentences);
    }
}