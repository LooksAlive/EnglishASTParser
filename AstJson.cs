using System.Text.Json;
using System.Text.Json.Nodes;

namespace HIVE;

public sealed record AstJsonOptions(bool IncludeLocations = false, bool IncludeWords = false);

public sealed class AstJson(AstJsonOptions? options = null)
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, MaxDepth = 1024 };
    private static readonly JsonSerializerOptions Compact = new() { MaxDepth = 1024 };
    private readonly AstJsonOptions _options = options ?? new AstJsonOptions();

    public static string Serialize(DocumentNode document, AstJsonOptions? options = null, bool indented = true) =>
        new AstJson(options).Convert(document).ToJsonString(indented ? Indented : Compact);

    public JsonObject Convert(DocumentNode document) => new()
    {
        ["text"] = document.Text,
        ["paragraphs"] = Array(document.Paragraphs, paragraph => WithLocation(new JsonObject
        {
            ["sentences"] = Array(paragraph.Sentences, ConvertSentence)
        }, paragraph.Location)),
        ["diagnostics"] = Array(document.Diagnostics, diagnostic => WithLocation(new JsonObject
        {
            ["code"] = diagnostic.Code,
            ["message"] = diagnostic.Message,
            ["text"] = diagnostic.Text
        }, diagnostic.Location))
    };

    private JsonObject ConvertSentence(SentenceNode sentence)
    {
        var json = new JsonObject
        {
            ["text"] = sentence.Text,
            ["understood"] = sentence.Understood,
            ["nodes"] = Array(sentence.Nodes, ConvertNode)
        };
        if (_options.IncludeWords) json["tokens"] = Array(sentence.Tokens, ConvertToken);
        return WithLocation(json, sentence.Location);
    }

    private JsonObject ConvertNode(AstNode node)
    {
        var json = new JsonObject();
        switch (node)
        {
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
                AddItems(json, "coordinations", statement.Coordinations);
                break;
            case EntityExpressionNode entity:
                json["type"] = "EntityExpression";
                json["text"] = entity.Text;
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
                json["preposition"] = modifier.Preposition.Text;
                json["object"] = ConvertNode(modifier.Object);
                break;
            case AdverbialExpressionNode adverbial:
                json["text"] = string.Concat(adverbial.Tokens.Select(token => token.Text));
                if (adverbial.Phrase is not null) json["phrase"] = ConvertNode(adverbial.Phrase);
                if (adverbial.Clause is not null) json["clause"] = ConvertNode(adverbial.Clause);
                break;
            case InfinitiveExpressionNode infinitive:
                json["action"] = ConvertNode(infinitive.Action);
                if (infinitive.Object is not null) json["object"] = ConvertNode(infinitive.Object);
                AddItems(json, "modifiers", infinitive.Modifiers);
                break;
            case SubordinateActionNode subordinate:
                json["marker"] = subordinate.Marker.Text;
                json["kind"] = subordinate.Kind.ToString();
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
            default:
                throw new InvalidOperationException($"Unsupported AST node: {node.GetType().Name}");
        }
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