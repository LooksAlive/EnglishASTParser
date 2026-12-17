using System.Text.Json;
using System.Text.Json.Nodes;

namespace HIVE;

// Locations and lexical lemmas are omitted by default so the log shows only the semantic structure.
public sealed record AstJsonOptions(bool IncludeLocations = false, bool IncludeWords = false);

// Projects a semantic document to JSON: nodes with short ids ("n1"), relationships between those ids, and diagnostics.
public sealed class AstJson(AstJsonOptions? options = null)
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private readonly AstJsonOptions _options = options ?? new AstJsonOptions();

    public static string Serialize(DocumentNode document, AstJsonOptions? options = null, bool indented = true) =>
        new AstJson(options).Convert(document).ToJsonString(indented ? Indented : null);

    public JsonObject Convert(DocumentNode document)
    {
        var aliases = new Dictionary<Guid, string>();
        foreach (var node in document.Nodes)
            aliases[node.Id] = "n" + (aliases.Count + 1);
        var labels = document.Nodes.ToDictionary(node => node.Id, Label);

        var json = new JsonObject
        {
            ["nodes"] = Array(document.Nodes, node => Convert(node, aliases)),
            ["relationships"] = Array(document.Relationships, relationship =>
            {
                var item = new JsonObject
                {
                    ["type"] = relationship.Type.ToString(),
                    ["source"] = aliases.GetValueOrDefault(relationship.SourceId),
                    ["target"] = aliases.GetValueOrDefault(relationship.TargetId),
                    ["description"] = $"{labels.GetValueOrDefault(relationship.SourceId)} -{relationship.Type}-> {labels.GetValueOrDefault(relationship.TargetId)}"
                };
                AddLocation(item, relationship.Location);
                return item;
            }),
            ["sentences"] = Array(document.Sentences, sentence =>
            {
                var item = new JsonObject { ["understood"] = sentence.Understood };
                AddLocation(item, sentence.Location);
                return item;
            }),
            ["diagnostics"] = Array(document.Diagnostics, diagnostic =>
            {
                var item = new JsonObject
                {
                    ["code"] = diagnostic.Code,
                    ["message"] = diagnostic.Message,
                    ["text"] = diagnostic.Text
                };
                AddLocation(item, diagnostic.Location);
                return item;
            })
        };
        return json;
    }

    private JsonObject Convert(AstNode node, IReadOnlyDictionary<Guid, string> aliases)
    {
        var json = new JsonObject { ["id"] = aliases[node.Id], ["type"] = node.GetType().Name.Replace("Node", "") };
        switch (node)
        {
            case EntityNode entity:
                json["text"] = entity.Text;
                json["number"] = entity.Number.ToString();
                if (_options.IncludeWords && entity.Lemma is not null)
                    json["lemma"] = entity.Lemma;
                json["mentions"] = entity.Mentions.Count;
                if (_options.IncludeLocations)
                    json["mentionLocations"] = Array(entity.Mentions, LocationJson);
                break;
            case EventNode @event:
                json["text"] = @event.Text;
                if (_options.IncludeWords && @event.Lemma is not null)
                    json["lemma"] = @event.Lemma;
                json["tense"] = @event.Tense.ToString();
                if (@event.Aspect != Aspect.Simple)
                    json["aspect"] = @event.Aspect.ToString();
                if (@event.IsNegated)
                    json["negated"] = true;
                if (@event.Modality != Modality.None)
                    json["modality"] = @event.Modality.ToString();
                if (@event.Certainty != Certainty.Certain)
                    json["certainty"] = @event.Certainty.ToString();
                if (@event.Voice != Voice.Active)
                    json["voice"] = @event.Voice.ToString();
                if (@event.Mood != Mood.Declarative)
                    json["mood"] = @event.Mood.ToString();
                break;
            case AttributeNode attribute:
                json["text"] = attribute.Text;
                json["kind"] = attribute.Kind.ToString();
                break;
            case QuantityNode quantity:
                json["text"] = quantity.Text;
                if (quantity.Value is { } value)
                    json["value"] = value;
                break;
            case TemporalExpressionNode temporal:
                json["text"] = temporal.Text;
                break;
            case EntityReferenceNode reference:
                json["text"] = reference.Text;
                json["kind"] = reference.Kind.ToString();
                json["status"] = reference.Status.ToString();
                if (reference.ResolvedId is { } resolved)
                    json["resolvedTo"] = aliases.GetValueOrDefault(resolved);
                if (reference.Candidates.Count > 0)
                    json["candidates"] = Array(reference.Candidates, id => (JsonNode?)aliases.GetValueOrDefault(id));
                break;
        }
        AddLocation(json, node.Location);
        return json;
    }

    private static string Label(AstNode node) => node switch
    {
        EntityNode entity => entity.Text,
        EventNode @event => @event.Text,
        AttributeNode attribute => attribute.Text,
        QuantityNode quantity => quantity.Text,
        TemporalExpressionNode temporal => temporal.Text,
        EntityReferenceNode reference => reference.Text,
        _ => node.GetType().Name
    };

    private void AddLocation(JsonObject json, Location location)
    {
        if (_options.IncludeLocations)
            json["location"] = LocationJson(location);
    }

    private static JsonNode LocationJson(Location location) =>
        new JsonObject { ["start"] = location.Start, ["length"] = location.Length };

    private static JsonArray Array<T>(IEnumerable<T> items, Func<T, JsonNode?> convert)
    {
        var array = new JsonArray();
        foreach (var item in items)
            array.Add(convert(item));
        return array;
    }
}
