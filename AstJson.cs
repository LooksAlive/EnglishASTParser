using System.Text.Json;
using System.Text.Json.Nodes;

namespace HIVE;

public sealed record AstJsonOptions(bool IncludeLocations = false, bool IncludeWords = false);

public sealed class AstJson
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, MaxDepth = 1024 };
    private static readonly JsonSerializerOptions Compact = new() { MaxDepth = 1024 };
    private readonly AstJsonOptions _options;
    private readonly string _source;

    public AstJson(AstJsonOptions? options = null) : this(options ?? new AstJsonOptions(), "") { }

    private AstJson(AstJsonOptions options, string source)
    {
        _options = options;
        _source = source;
    }

    public static string Serialize(DocumentNode document, AstJsonOptions? options = null, bool indented = true) =>
        new AstJson(options).Convert(document).ToJsonString(indented ? Indented : Compact);

    public JsonObject Convert(DocumentNode document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return new AstJson(_options, document.Text).ConvertDocument(document);
    }

    private JsonObject ConvertDocument(DocumentNode document) => new()
    {
        ["text"] = document.Text,
        ["contents"] = Array(document.Contents, ConvertNode),
        ["annotations"] = Array(document.Annotations, ConvertNode),
        ["entities"] = Array(document.Entities, ConvertEntityReference),
        ["unmappedMath"] = Array(document.UnmappedMath, ConvertNode),
        ["diagnostics"] = Array(document.Diagnostics, diagnostic => WithLocation(new JsonObject
        {
            ["code"] = diagnostic.Code,
            ["message"] = diagnostic.Message,
            ["text"] = diagnostic.Text
        }, diagnostic.Location))
    };

    private JsonObject ConvertEntityReference(EntityExpressionNode entity)
    {
        var json = new JsonObject
        {
            ["id"] = entity.MentionId,
            ["text"] = entity.Text,
            ["candidateAntecedents"] = Array(entity.CandidateAntecedents, candidate => JsonValue.Create(candidate.MentionId))
        };
        if (entity.ContainsUnknownWords) json["containsUnknownWords"] = true;
        if (entity.IsInferred) json["isInferred"] = true;
        return WithLocation(json, entity.Location);
    }

    private JsonObject ConvertSentence(SentenceNode sentence)
    {
        var json = new JsonObject
        {
            ["text"] = sentence.Text,
            ["understood"] = sentence.Understood,
            ["status"] = sentence.Status.ToString(),
            ["nodes"] = Array(sentence.Nodes, ConvertNode)
        };
        if (_options.IncludeWords) json["tokens"] = Array(sentence.Tokens, ConvertToken);
        AddItems(json, "literals", sentence.Literals);
        if (sentence.Data is not null) json["data"] = ConvertNode(sentence.Data);
        AddItems(json, "inlines", sentence.Inlines);
        AddItems(json, "associations", sentence.Associations);
        AddItems(json, "groups", sentence.Groups);
        return WithLocation(json, sentence.Location);
    }

    private JsonObject ConvertNode(AstNode node)
    {
        var json = new JsonObject();
        switch (node)
        {
            case DataValueNode data:
                json["type"] = "DataValue";
                json["value"] = ConvertNode(data.Value);
                json["ambiguous"] = data.IsAmbiguous;
                break;
            case GroupNode group:
                json["type"] = "Group";
                json["text"] = group.Text;
                json["openDelimiter"] = group.OpenDelimiter;
                json["closeDelimiter"] = group.CloseDelimiter;
                AddItems(json, "children", group.Children);
                if (group.Sentences.Count > 0) json["sentences"] = Array(group.Sentences, ConvertSentence);
                if (group.IsCitation) json["isCitation"] = true;
                if (group.IsTentative) json["isTentative"] = true;
                if (group.ScanTruncated) json["scanTruncated"] = true;
                if (group.Diagnostics.Count > 0) json["diagnostics"] = Array(group.Diagnostics, diagnostic => WithLocation(new JsonObject
                {
                    ["code"] = diagnostic.Code,
                    ["message"] = diagnostic.Message,
                    ["text"] = diagnostic.Text
                }, diagnostic.Location));
                break;
            case SymbolNode symbol:
                json["type"] = "Symbol";
                json["text"] = symbol.Text;
                break;
            case TextSpanNode span:
                json["type"] = "TextSpan";
                json["text"] = span.Text;
                break;
            case RelationCandidateNode relation:
                json["type"] = "RelationCandidate";
                json["text"] = relation.Text;
                json["separator"] = relation.Separator;
                json["left"] = ConvertNode(relation.Left);
                json["right"] = ConvertNode(relation.Right);
                break;
            case PrepositionalFragmentNode prepositionalFragment:
                json["type"] = "PrepositionalFragment";
                json["phrase"] = ConvertNode(prepositionalFragment.Phrase);
                break;
            case SeparatedListCandidateNode list:
                json["type"] = "SeparatedListCandidate";
                json["text"] = list.Text;
                json["separator"] = list.Separator;
                AddItems(json, "items", list.Items);
                break;
            case AssociationNode association:
                json["type"] = "Association";
                json["link"] = ConvertNode(association.Link);
                json["separator"] = association.Separator.Text;
                json["description"] = association.Description;
                if (association.DescriptionSentences.Count > 0) json["descriptionSentences"] = Array(association.DescriptionSentences, ConvertSentence);
                break;
            case InlineNode inline:
                json["type"] = "Inline";
                json["kind"] = inline.Kind.ToString();
                json["text"] = _source[inline.Location.Start..inline.Location.End];
                if (inline.Label is not null) json["label"] = inline.Label;
                if (inline.Destination is not null) json["destination"] = inline.Destination;
                if (inline.Math is not null) json["math"] = ConvertNode(inline.Math);
                if (inline.UnmappedMath is not null) json["unmappedMath"] = ConvertNode(inline.UnmappedMath);
                break;
            case MathExpressionNode expression:
                json["type"] = "MathExpression";
                json["source"] = expression.Source;
                json["notation"] = expression.Notation.ToString();
                if (expression.Environment is not null) json["environment"] = expression.Environment;
                json["isLossless"] = expression.IsLossless;
                if (!expression.IsTerminated) json["isTerminated"] = false;
                json["syntax"] = ConvertNode(expression.Syntax);
                if (expression.Structure is not null) json["structure"] = ConvertMathStructure(expression.Structure);
                if (expression.Unmapped is not null) json["unmapped"] = ConvertNode(expression.Unmapped);
                if (expression.StructureDiagnostic is { } warning)
                    json["structureDiagnostic"] = WithLocation(new JsonObject
                    {
                        ["code"] = warning.Code,
                        ["severity"] = warning.Severity,
                        ["message"] = warning.Message
                    }, warning.Location);
                if (expression.Diagnostics.Count > 0)
                    json["diagnostics"] = Array(expression.Diagnostics, diagnostic => WithLocation(new JsonObject
                    {
                        ["code"] = diagnostic.Code,
                        ["severity"] = diagnostic.Severity,
                        ["message"] = diagnostic.Message
                    }, diagnostic.Location));
                break;
            case MathSyntaxNode syntax:
                json["kind"] = syntax.Kind;
                json["text"] = syntax.Text;
                if (syntax.Value is not null) json["value"] = syntax.Value;
                if (syntax.Children.Count > 0) json["children"] = Array(syntax.Children, ConvertNode);
                break;
            case NumberLiteralNode number:
                json["type"] = "NumberLiteral";
                json["text"] = number.Text;
                json["value"] = number.Value;
                break;
            case IdentifierLiteralNode identifier:
                json["type"] = "IdentifierLiteral";
                json["text"] = identifier.Text;
                break;
            case QuotedTextLiteralNode quoted:
                json["type"] = "QuotedTextLiteral";
                json["text"] = quoted.Text;
                json["content"] = quoted.Content;
                break;
            case LiteralRangeNode range:
                json["type"] = "LiteralRange";
                json["text"] = range.Text;
                json["from"] = ConvertNode(range.From);
                json["to"] = ConvertNode(range.To);
                break;
            case PercentageLiteralNode percentage:
                json["type"] = "PercentageLiteral";
                json["text"] = percentage.Text;
                json["value"] = percentage.Value;
                break;
            case TimeLiteralNode time:
                json["type"] = "TimeLiteral";
                json["text"] = time.Text;
                json["value"] = time.Value.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
                break;
            case DateLiteralNode date:
                json["type"] = "DateLiteral";
                json["text"] = date.Text;
                json["candidates"] = Array(date.Candidates, candidate => JsonValue.Create(candidate.ToString("yyyy-MM-dd")));
                break;
            case TemperatureLiteralNode temperature:
                json["type"] = "TemperatureLiteral";
                json["text"] = temperature.Text;
                json["value"] = temperature.Value;
                json["unit"] = temperature.Unit.ToString();
                break;
            case SectionNode section:
                json["type"] = "Section";
                json["heading"] = ConvertNode(section.Heading);
                json["contents"] = Array(section.Contents, ConvertNode);
                break;
            case HeadingNode heading:
                json["type"] = "Heading";
                json["level"] = heading.Level;
                json["text"] = heading.Text;
                AddItems(json, "inlines", heading.Inlines);
                if (heading.Sentences.Count > 0) json["sentences"] = Array(heading.Sentences, ConvertSentence);
                AddItems(json, "unparsed", heading.Unparsed);
                break;
            case ParagraphNode paragraph:
                json["type"] = "Paragraph";
                json["sentences"] = Array(paragraph.Sentences, ConvertSentence);
                break;
            case CodeBlockNode code:
                json["type"] = "CodeBlock";
                json["text"] = code.Text;
                if (!string.IsNullOrEmpty(code.Info)) json["info"] = code.Info;
                break;
            case MathBlockNode math:
                json["type"] = "MathBlock";
                json["text"] = math.Text;
                if (math.Expression is not null) json["expression"] = ConvertNode(math.Expression);
                if (math.Unmapped is not null) json["unmapped"] = ConvertNode(math.Unmapped);
                break;
            case TableBlockNode table:
                json["type"] = "TableBlock";
                json["text"] = table.Text;
                json["alignments"] = Array(table.Alignments, alignment => JsonValue.Create(alignment));
                if (table.Header is not null) json["header"] = ConvertTableRow(table.Header);
                json["rows"] = Array(table.Rows, ConvertTableRow);
                if (table.SkippedRows > 0) json["skippedRows"] = table.SkippedRows;
                if (table.SkippedColumns > 0) json["skippedColumns"] = table.SkippedColumns;
                if (table.Unmapped is not null) json["unmapped"] = ConvertNode(table.Unmapped);
                break;
            case TableUnmappedNode table:
                json["type"] = "TableUnmapped";
                json["text"] = table.Text;
                json["reason"] = table.Reason;
                if (table.IncludesEnclosingBlock) json["includesEnclosingBlock"] = true;
                break;
            case MathUnmappedNode math:
                json["type"] = "MathUnmapped";
                json["text"] = math.Text;
                json["reason"] = math.Reason;
                if (math.IncludesEnclosingBlock) json["includesEnclosingBlock"] = true;
                break;
            case ImageBlockNode image:
                json["type"] = "ImageBlock";
                json["text"] = image.Text;
                if (image.Alt is not null) json["alt"] = image.Alt;
                if (image.Destination is not null) json["destination"] = image.Destination;
                break;
            case FigureNode figure:
                json["type"] = "Figure";
                json["text"] = figure.Text;
                if (figure.Caption is not null) json["caption"] = figure.Caption;
                json["images"] = Array(figure.Images, image => new JsonObject
                {
                    ["destination"] = image.Destination,
                    ["alt"] = image.Alt,
                    ["title"] = image.Title
                });
                break;
            case OtherBlockNode block:
                json["type"] = "Block";
                json["text"] = block.Text;
                json["kind"] = block.Kind.ToString();
                if (block.Detail is not null) json["detail"] = block.Detail;
                AddItems(json, "inlines", block.Inlines);
                AddItems(json, "tables", block.Tables);
                AddItems(json, "unmappedTables", block.UnmappedTables);
                AddItems(json, "associations", block.Associations);
                AddItems(json, "items", block.Items);
                if (block.Sentences.Count > 0) json["sentences"] = Array(block.Sentences, ConvertSentence);
                AddItems(json, "unparsed", block.Unparsed);
                break;
            case ListItemNode item:
                json["type"] = "ListItem";
                json["level"] = item.Level;
                if (item.IsTask) json["checked"] = item.Checked;
                json["sentences"] = Array(item.Sentences, ConvertSentence);
                AddItems(json, "associations", item.Associations);
                AddItems(json, "unparsed", item.Unparsed);
                break;
            case UnparsedTextNode unparsed:
                json["type"] = "UnparsedText";
                json["text"] = _source[unparsed.Location.Start..unparsed.Location.End];
                AddItems(json, "candidates", unparsed.Candidates);
                if (unparsed.CandidateScanTruncated) json["candidateScanTruncated"] = true;
                break;
            case UnparsedCandidateNode candidate:
                json["type"] = "UnparsedCandidate";
                json["text"] = _source[candidate.Location.Start..candidate.Location.End];
                AddItems(json, "nodes", candidate.Nodes);
                break;
            case ActionStatementNode statement:
                json["type"] = "ActionStatement";
                if (statement.Subject is not null) json["subject"] = ConvertNode(statement.Subject);
                json["action"] = ConvertNode(statement.Action);
                AddItems(json, "arguments", statement.Arguments);
                AddItems(json, "modifiers", statement.Modifiers);
                AddItems(json, "leadIns", statement.LeadIns);
                AddItems(json, "adjuncts", statement.Adjuncts);
                AddItems(json, "infinitives", statement.Infinitives);
                AddItems(json, "subordinates", statement.Subordinates);
                AddItems(json, "subjectClauses", statement.SubjectClauses);
                AddItems(json, "coordinations", statement.Coordinations);
                break;
            case EntityExpressionNode entity:
                json["type"] = "EntityExpression";
                json["text"] = entity.Text;
                if (entity.ContainsUnknownWords) json["containsUnknownWords"] = true;
                if (entity.IsInferred) json["isInferred"] = true;
                if (entity.MentionId > 0) json["mentionId"] = entity.MentionId;
                if (entity.CandidateAntecedents.Count > 0)
                    json["candidateAntecedents"] = Array(entity.CandidateAntecedents, candidate => JsonValue.Create(candidate.MentionId));
                if (entity.Head is not null) json["head"] = entity.Head.Text;
                if (entity.Determiners.Count > 0) json["determiners"] = Array(entity.Determiners, token => JsonValue.Create(token.Text));
                if (entity.Descriptors.Count > 0) json["descriptors"] = Array(entity.Descriptors, token => JsonValue.Create(token.Text));
                AddItems(json, "modifiers", entity.Modifiers);
                AddItems(json, "conjuncts", entity.Conjuncts);
                if (entity.Conjunction is not null) json["conjunction"] = entity.Conjunction.Text;
                break;
            case ActionExpressionNode action:
                json["type"] = "ActionExpression";
                json["text"] = action.Text;
                if (action.Head is not null) json["head"] = action.Head.Text;
                if (_options.IncludeWords && action.Lemma is not null) json["lemma"] = action.Lemma;
                if (!action.IsFinite) json["isFinite"] = false;
                json["tense"] = action.Tense.ToString();
                if (action.Aspect != Aspect.Simple) json["aspect"] = action.Aspect.ToString();
                if (action.IsNegated) json["negated"] = true;
                if (action.Modality != Modality.None) json["modality"] = action.Modality.ToString();
                if (action.Certainty != Certainty.Certain) json["certainty"] = action.Certainty.ToString();
                if (action.Voice != Voice.Active) json["voice"] = action.Voice.ToString();
                break;
            case ActionArgumentNode argument:
                json["role"] = argument.Role.ToString();
                json["value"] = ConvertNode(argument.Value);
                break;
            case PrepositionalModifierNode modifier:
                if (modifier.Conjunction is not null) json["conjunction"] = modifier.Conjunction.Text;
                if (modifier.LeadingMarker is not null) json["leadingMarker"] = modifier.LeadingMarker.Text;
                json["preposition"] = modifier.Preposition.Text;
                json["object"] = ConvertNode(modifier.Object);
                break;
            case AdverbialExpressionNode adverbial:
                json["text"] = TokenText.Visible(adverbial.Tokens);
                if (adverbial.Phrase is not null) json["phrase"] = ConvertNode(adverbial.Phrase);
                if (adverbial.Clause is not null) json["clause"] = ConvertNode(adverbial.Clause);
                if (adverbial.Infinitive is not null) json["infinitive"] = ConvertNode(adverbial.Infinitive);
                break;
            case InfinitiveExpressionNode infinitive:
                json["type"] = "InfinitiveExpression";
                if (infinitive.Conjunction is not null) json["conjunction"] = infinitive.Conjunction.Text;
                json["marker"] = infinitive.Marker.Text;
                json["action"] = ConvertNode(infinitive.Action);
                if (infinitive.Object is not null) json["object"] = ConvertNode(infinitive.Object);
                AddItems(json, "modifiers", infinitive.Modifiers);
                AddItems(json, "adjuncts", infinitive.Adjuncts);
                if (infinitive.BareComplement is not null) json["bareComplement"] = ConvertNode(infinitive.BareComplement);
                break;
            case BareInfinitiveExpressionNode bare:
                json["type"] = "BareInfinitiveExpression";
                json["controller"] = ConvertNode(bare.Controller);
                json["action"] = ConvertNode(bare.Action);
                if (bare.Object is not null) json["object"] = ConvertNode(bare.Object);
                AddItems(json, "modifiers", bare.Modifiers);
                AddItems(json, "adjuncts", bare.Adjuncts);
                break;
            case SubordinateActionNode subordinate:
                json["marker"] = subordinate.Marker.Text;
                json["kind"] = subordinate.Kind.ToString();
                if (subordinate.SharesSubject) json["sharesSubject"] = true;
                json["statement"] = ConvertNode(subordinate.Statement);
                break;
            case CoordinatedActionNode coordination:
                json["type"] = "CoordinatedAction";
                json["conjunction"] = coordination.Conjunction.Text;
                if (coordination.SharesSubject) json["sharesSubject"] = true;
                json["statement"] = ConvertNode(coordination.Statement);
                break;
            case FragmentExpressionNode fragment:
                json["type"] = "Fragment";
                json["head"] = ConvertNode(fragment.Head);
                AddItems(json, "modifiers", fragment.Modifiers);
                AddItems(json, "appositions", fragment.Appositions);
                break;
            case InterjectionExpressionNode interjection:
                json["type"] = "Interjection";
                json["text"] = interjection.Text;
                break;
            default:
                throw new InvalidOperationException($"Unsupported AST node: {node.GetType().Name}");
        }
        if (node is GroupNode or SymbolNode or TextSpanNode or RelationCandidateNode or SeparatedListCandidateNode)
            json["location"] = new JsonObject { ["start"] = node.Location.Start, ["length"] = node.Location.Length };
        return WithLocation(json, node.Location);
    }

    private JsonObject ConvertToken(Token token) => WithLocation(new JsonObject
    {
        ["text"] = token.Text,
        ["kind"] = token.Kind.ToString(),
        ["words"] = Array(token.Words, word => new JsonObject
        {
            ["lemma"] = word.Lemma,
            ["kind"] = word.Kind.ToString()
        })
    }, token.Location);

    private JsonObject ConvertTableRow(TableRowNode row)
    {
        var json = new JsonObject
        {
            ["isHeader"] = row.IsHeader,
            ["cells"] = Array(row.Cells, cell =>
            {
                var cellJson = new JsonObject
                {
                    ["markdown"] = cell.Markdown,
                    ["column"] = cell.Column,
                    ["alignment"] = cell.Alignment,
                    ["rowSpan"] = cell.RowSpan,
                    ["columnSpan"] = cell.ColumnSpan
                };
                AddItems(cellJson, "math", cell.Math);
                if (cell.IsEmpty) cellJson["isEmpty"] = true;
                if (cell.Sentences.Count > 0) cellJson["sentences"] = Array(cell.Sentences, ConvertSentence);
                if (cell.UnparsedReason is not null) cellJson["unparsedReason"] = cell.UnparsedReason;
                return cell.Location is { } location ? WithLocation(cellJson, location) : cellJson;
            })
        };
        return row.Location is { } location ? WithLocation(json, location) : json;
    }

    private JsonObject ConvertMathStructure(MathStructureNode node)
    {
        var json = new JsonObject { ["kind"] = node.Kind };
        if (node.Text is not null) json["text"] = node.Text;
        if (node.Character is not null) json["character"] = node.Character;
        if (node.SecondaryCharacter is not null) json["secondaryCharacter"] = node.SecondaryCharacter;
        if (node.SeparatorCharacter is not null) json["separatorCharacter"] = node.SeparatorCharacter;
        if (node.RowCount > 0) json["rowCount"] = node.RowCount;
        if (node.ColumnCount > 0) json["columnCount"] = node.ColumnCount;
        if (node.Children.Count > 0) json["children"] = Array(node.Children, ConvertMathStructure);
        if (node.LowerLimit is not null) json["lowerLimit"] = ConvertMathStructure(node.LowerLimit);
        if (node.UpperLimit is not null) json["upperLimit"] = ConvertMathStructure(node.UpperLimit);
        return json;
    }

    private void AddItems<T>(JsonObject json, string name, IReadOnlyList<T> items) where T : AstNode
    {
        if (items.Count > 0) json[name] = Array(items, item => ConvertNode(item));
    }

    private JsonObject WithLocation(JsonObject json, Location location)
    {
        if (_options.IncludeLocations)
            json["location"] = new JsonObject { ["start"] = location.Start, ["length"] = location.Length };
        return json;
    }

    private static JsonArray Array<T>(IEnumerable<T> items, Func<T, JsonNode?> convert)
    {
        var array = new JsonArray();
        foreach (var item in items) array.Add(convert(item));
        return array;
    }
}