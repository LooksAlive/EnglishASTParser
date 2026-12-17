namespace HIVE;

// The semantic AST: what a text expresses (entities, events, attributes and the relationships between them),
// not the grammatical structure used to express it. Every node and relationship keeps its source location.
public abstract record AstNode(Guid Id, Location Location);

public enum Number
{
    Unknown,
    Singular,
    Plural
}

public abstract record EntityNode(Guid Id, Location Location, string Text) : AstNode(Id, Location)
{
    public string? Lemma { get; init; }
    public Number Number { get; init; }
    // Every place in the text where this entity is mentioned, including pronoun references resolved to it.
    public IReadOnlyList<Location> Mentions { get; init; } = [];
}

public sealed record PersonNode(Guid Id, Location Location, string Text) : EntityNode(Id, Location, Text);

public sealed record OrganizationNode(Guid Id, Location Location, string Text) : EntityNode(Id, Location, Text);

public sealed record PlaceNode(Guid Id, Location Location, string Text) : EntityNode(Id, Location, Text);

public sealed record ObjectNode(Guid Id, Location Location, string Text) : EntityNode(Id, Location, Text);

public sealed record ConceptNode(Guid Id, Location Location, string Text) : EntityNode(Id, Location, Text);

public enum Tense
{
    Present,
    Past,
    Future
}

public enum Aspect
{
    Simple,
    Progressive,
    Perfect
}

public enum Modality
{
    None,
    Ability,
    Possibility,
    Necessity,
    Obligation,
    Hypothetical
}

public enum Certainty
{
    Certain,
    Probable,
    Possible
}

public enum Voice
{
    Active,
    Passive
}

public enum Mood
{
    Declarative,
    Imperative,
    Interrogative
}

// Verb meaning is a lemma plus classification and properties rather than one class per English verb.
public abstract record EventNode(Guid Id, Location Location, string Text) : AstNode(Id, Location)
{
    public string? Lemma { get; init; }
    public Tense Tense { get; init; }
    public Aspect Aspect { get; init; }
    public bool IsNegated { get; init; }
    public Modality Modality { get; init; }
    public Certainty Certainty { get; init; }
    public Voice Voice { get; init; }
    public Mood Mood { get; init; }
}

// A dynamic happening: "entered", "bought", "to leave".
public sealed record ActionNode(Guid Id, Location Location, string Text) : EventNode(Id, Location, Text);

// A state or condition: "was", "seems", "remained".
public sealed record OccurrenceNode(Guid Id, Location Location, string Text) : EventNode(Id, Location, Text);

public enum AttributeKind
{
    Property,
    Manner,
    Degree
}

public sealed record AttributeNode(Guid Id, Location Location, string Text, AttributeKind Kind) : AstNode(Id, Location);

public sealed record QuantityNode(Guid Id, Location Location, string Text, double? Value) : AstNode(Id, Location);

public sealed record TemporalExpressionNode(Guid Id, Location Location, string Text) : AstNode(Id, Location);

public enum ReferenceKind
{
    Pronoun,
    Relative,
    Demonstrative,
    Possessive
}

public enum ResolutionStatus
{
    Resolved,
    // Several candidates were equally plausible; they are listed instead of guessing one.
    Ambiguous,
    Unresolved
}

public sealed record EntityReferenceNode(
    Guid Id, Location Location, string Text, ReferenceKind Kind, ResolutionStatus Status, Guid? ResolvedId)
    : AstNode(Id, Location)
{
    public IReadOnlyList<Guid> Candidates { get; init; } = [];
}

// Event-centred roles point from the event to the participant; Reference points from the reference to its entity.
public enum RelationshipType
{
    Agent,
    Patient,
    Theme,
    Recipient,
    Beneficiary,
    Instrument,
    Possessor,
    Location,
    Source,
    Time,
    Cause,
    Condition,
    Purpose,
    Content,
    Topic,
    Contrast,
    Coordination,
    Before,
    After,
    Attribute,
    Manner,
    Quantity,
    PartOf,
    Identity,
    Apposition,
    Modifier,
    Reference
}

public sealed record AstRelationship(Guid Id, Guid SourceId, Guid TargetId, RelationshipType Type, Location Location);

public sealed record SentenceSource(Location Location, bool Understood);

public sealed record ParseDiagnostic(string Code, string Message, string Text, Location Location);

// The central semantic container: the original text, every node, every relationship and the diagnostics.
public sealed record DocumentNode(
    string Text,
    IReadOnlyList<AstNode> Nodes,
    IReadOnlyList<AstRelationship> Relationships,
    IReadOnlyList<SentenceSource> Sentences,
    IReadOnlyList<ParseDiagnostic> Diagnostics)
{
    private readonly Lazy<IReadOnlyDictionary<Guid, AstNode>> _index =
        new(() => Nodes.ToDictionary(node => node.Id));

    public AstNode? Find(Guid id) => _index.Value.GetValueOrDefault(id);

    public IEnumerable<EntityNode> Entities => Nodes.OfType<EntityNode>();

    public IEnumerable<EventNode> Events => Nodes.OfType<EventNode>();

    public IEnumerable<AstRelationship> RelationshipsOf(Guid id) =>
        Relationships.Where(relationship => relationship.SourceId == id || relationship.TargetId == id);

    // The most connected entities: where the text spends its attention.
    public IReadOnlyList<EntityNode> MainEntities(int count = 5) =>
        Entities.OrderByDescending(entity => entity.Mentions.Count + RelationshipsOf(entity.Id).Count())
            .ThenBy(entity => entity.Location.Start)
            .Take(count)
            .ToArray();
}
