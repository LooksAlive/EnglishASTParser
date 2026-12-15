using System.Text.Json;
using System.Text.Json.Nodes;

namespace HIVE;

// Locations and lexical words are omitted by default so the log shows only the tree structure.
public sealed record AstJsonOptions(bool IncludeLocations = false, bool IncludeWords = false);

// Projects the syntax tree to JSON, one object per node with a "type" discriminator.
public sealed class AstJson(AstJsonOptions? options = null)
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private readonly AstJsonOptions _options = options ?? new AstJsonOptions();

    public static string Serialize(ParseResult result, AstJsonOptions? options = null, bool indented = true) =>
        new AstJson(options).Convert(result).ToJsonString(indented ? Indented : null);

    public JsonObject Convert(ParseResult result) => new()
    {
        ["document"] = Convert(result.Document),
        ["diagnostics"] = Array(result.Diagnostics, diagnostic =>
        {
            var json = new JsonObject
            {
                ["code"] = diagnostic.Code,
                ["message"] = diagnostic.Message,
                ["text"] = diagnostic.Text
            };
            AddLocation(json, diagnostic.Location);
            return json;
        })
    };

    public JsonObject Convert(DocumentNode node) => Node("Document", node.Location, json =>
        json["paragraphs"] = Array(node.Paragraphs, Convert));

    public JsonObject Convert(ParagraphNode node) => Node("Paragraph", node.Location, json =>
        json["sentences"] = Array(node.Sentences, Convert));

    public JsonObject Convert(SentenceNode node) => Node("Sentence", node.Location, json =>
    {
        if (node.Clause is not null)
        {
            json["clause"] = Convert(node.Clause);
            if (node.Coordinations.Count > 0)
                json["coordinations"] = Array(node.Coordinations, Convert);
        }
        if (node.Fragment is not null)
            json["fragment"] = Convert(node.Fragment);
        // Flat, reading-order list of mentioned entities (noun-phrase heads) for linking across sentences.
        var mentions = SyntaxWalker.NounPhrases(node).Where(p => p.Head is not null).Select(p => p.Head!.Text).ToArray();
        if (mentions.Length > 0)
            json["mentions"] = Array(mentions, text => (JsonNode?)text);
    });

    public JsonObject Convert(FragmentNode node) => Node("Fragment", node.Location, json =>
    {
        json["head"] = Convert(node.Head);
        AddList(json, "modifiers", node.Modifiers, Convert);
        AddList(json, "appositions", node.Appositions, Convert);
    });

    public JsonObject Convert(ClauseNode node) => Node("Clause", node.Location, json =>
    {
        AddList(json, "leadIns", node.LeadIns, Convert);
        json["subject"] = Convert(node.Subject);
        json["verb"] = Convert(node.Verb);
        AddList(json, "arguments", node.Arguments, Convert);
        AddList(json, "modifiers", node.Modifiers, Convert);
        AddList(json, "adjuncts", node.Adjuncts, Convert);
        AddList(json, "infinitives", node.Infinitives, Convert);
        AddList(json, "predicateCoordinations", node.PredicateCoordinations, Convert);
        AddList(json, "subordinates", node.Subordinates, Convert);
    });

    public JsonObject Convert(InfinitiveNode node) => Node("Infinitive", node.Location, json =>
    {
        json["verb"] = Convert(node.Verb);
        if (node.Object is not null)
            json["object"] = Convert(node.Object);
        AddList(json, "modifiers", node.Modifiers, Convert);
    });

    public JsonObject Convert(CoordinatedClauseNode node) => Node("CoordinatedClause", node.Location, json =>
    {
        json["conjunction"] = Convert(node.Conjunction);
        json["clause"] = Convert(node.Clause);
    });

    public JsonObject Convert(ArgumentNode node) => Node("Argument", node.Location, json =>
    {
        json["role"] = node.Role.ToString();
        json["value"] = Convert(node.Value);
    });

    public JsonObject Convert(SubordinateClauseNode node) => Node("SubordinateClause", node.Location, json =>
    {
        json["subordination"] = node.Type.ToString();
        json["conjunction"] = Convert(node.Conjunction);
        json["clause"] = Convert(node.Clause);
    });

    public JsonObject Convert(AdverbialNode node) => Node("Adverbial", node.Location, json =>
    {
        json["text"] = Text(node.Tokens);
        if (node.Phrase is not null)
            json["phrase"] = Convert(node.Phrase);
        if (node.Clause is not null)
            json["clause"] = Convert(node.Clause);
    });

    public JsonObject Convert(PrepositionalPhraseNode node) => Node("PrepositionalPhrase", node.Location, json =>
    {
        json["preposition"] = Convert(node.Preposition);
        json["object"] = Convert(node.Object);
    });

    public JsonObject Convert(NounPhraseNode node) => Node("NounPhrase", node.Location, json =>
    {
        json["text"] = Text(node.Tokens);
        if (node.Head is not null)
            json["head"] = node.Head.Text;
        if (node.Determiners.Count > 0)
            json["determiners"] = Array(node.Determiners, token => (JsonNode?)token.Text);
        if (node.Adjectives.Count > 0)
            json["adjectives"] = Array(node.Adjectives, token => (JsonNode?)token.Text);
        if (node.Conjunction is not null)
            json["conjunction"] = node.Conjunction.Text;
        AddList(json, "conjuncts", node.Conjuncts, Convert);
        AddTokens(json, node.Tokens);
        AddList(json, "modifiers", node.Modifiers, Convert);
    });

    public JsonObject Convert(VerbPhraseNode node) => Node("VerbPhrase", node.Location, json =>
    {
        if (node.Head is not null)
            json["head"] = node.Head.Text;
        if (node.Auxiliaries.Count > 0)
            json["auxiliaries"] = Array(node.Auxiliaries, token => (JsonNode?)token.Text);
        json["text"] = Text(node.Tokens);
        AddTokens(json, node.Tokens);
    });

    public JsonObject Convert(Token token)
    {
        var json = new JsonObject { ["type"] = "Token", ["text"] = token.Text, ["kind"] = token.Kind.ToString() };
        AddLocation(json, token.Location);
        AddWords(json, token);
        return json;
    }

    // Token detail is only written when words or locations were requested; the phrase "text" covers structure.
    private void AddTokens(JsonObject json, IReadOnlyList<Token> tokens)
    {
        if (_options.IncludeLocations || _options.IncludeWords)
            json["tokens"] = Array(tokens, Convert);
    }

    private void AddWords(JsonObject json, Token token)
    {
        if (_options.IncludeWords)
            json["words"] = Array(token.Words, word => new JsonObject
            {
                ["lemma"] = word.Lemma,
                ["kind"] = word.Kind.ToString()
            });
    }

    private void AddLocation(JsonObject json, Location location)
    {
        if (_options.IncludeLocations)
            json["location"] = new JsonObject { ["start"] = location.Start, ["length"] = location.Length };
    }

    private JsonObject Node(string type, Location location, Action<JsonObject> fill)
    {
        var json = new JsonObject { ["type"] = type };
        AddLocation(json, location);
        fill(json);
        return json;
    }

    private static void AddList<T>(JsonObject json, string name, IReadOnlyList<T> items, Func<T, JsonNode?> convert)
    {
        if (items.Count > 0)
            json[name] = Array(items, convert);
    }

    private static string Text(IReadOnlyList<Token> tokens) => string.Concat(tokens.Select(token => token.Text));

    private static JsonArray Array<T>(IEnumerable<T> items, Func<T, JsonNode?> convert)
    {
        var array = new JsonArray();
        foreach (var item in items)
            array.Add(convert(item));
        return array;
    }
}
