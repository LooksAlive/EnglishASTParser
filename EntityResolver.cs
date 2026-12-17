namespace HIVE;

internal enum EntityClass
{
    Person,
    Organization,
    Place,
    Object,
    Concept
}

internal enum PronounClass
{
    Speaker,
    Addressee,
    Speakers,
    Person,
    Neuter,
    Plural,
    Relative,
    DemonstrativeSingular,
    DemonstrativePlural
}

internal sealed class EntityState(Guid id, string key, string text, string? lemma, EntityClass entityClass, Number number)
{
    public Guid Id { get; } = id;
    public string Key { get; } = key;
    public string Text { get; } = text;
    public string? Lemma { get; } = lemma;
    public EntityClass Class { get; } = entityClass;
    public Number Number { get; } = number;
    public bool IsDiscourseParticipant { get; init; }
    public double Salience { get; set; }
    public List<Location> Mentions { get; } = [];
    public Location First => Mentions[0];
}

internal sealed record PronounResolution(ResolutionStatus Status, EntityState? Entity, IReadOnlyList<EntityState> Candidates);

// Entity lookup and resolution: reuses entities for repeated mentions and resolves pronouns by salience.
internal sealed class EntityResolver
{
    private const double AmbiguityRatio = 1.5;
    private const double SalienceFloor = 0.05;
    private readonly List<EntityState> _entities = [];
    private readonly Func<Guid> _nextId;

    public EntityResolver(Func<Guid> nextId) => _nextId = nextId;

    public IReadOnlyList<EntityState> Entities => _entities;

    // Older entities fade, so recent subjects and objects win pronoun resolution.
    public void StartSentence()
    {
        foreach (var entity in _entities)
            entity.Salience *= 0.5;
    }

    public EntityState Mention(
        string key, string text, string? lemma, EntityClass entityClass, Number number, bool allowReuse,
        Location location, double weight)
    {
        var entity = allowReuse ? _entities.FirstOrDefault(candidate => candidate.Key == key && !candidate.IsDiscourseParticipant) : null;
        if (entity is null)
        {
            entity = new EntityState(_nextId(), key, text, lemma, entityClass, number);
            _entities.Add(entity);
        }
        Touch(entity, location, weight);
        return entity;
    }

    // "I", "you" and "we" are the participants of the discourse and exist once per document.
    public EntityState Participant(PronounClass pronoun, string text, Location location, double weight)
    {
        var key = "<" + pronoun + ">";
        var entity = _entities.FirstOrDefault(candidate => candidate.Key == key);
        if (entity is null)
        {
            entity = new EntityState(_nextId(), key, text, text.ToLowerInvariant(), EntityClass.Person,
                pronoun == PronounClass.Speakers ? Number.Plural : Number.Singular) { IsDiscourseParticipant = true };
            _entities.Add(entity);
        }
        Touch(entity, location, weight);
        return entity;
    }

    public PronounResolution Resolve(PronounClass pronoun, IReadOnlySet<Guid> exclude, Location? antecedentBefore = null)
    {
        var candidates = _entities
            .Where(entity => !exclude.Contains(entity.Id) && !entity.IsDiscourseParticipant &&
                             entity.Salience > SalienceFloor && IsCompatible(pronoun, entity))
            .OrderByDescending(entity => entity.Salience)
            .ToList();

        if (pronoun == PronounClass.Relative)
        {
            // The antecedent is the closest entity mentioned before the relative pronoun.
            var before = antecedentBefore?.Start ?? int.MaxValue;
            var antecedent = _entities
                .Select(entity => (entity, mention: entity.Mentions.Where(m => m.End <= before).OrderByDescending(m => m.End).FirstOrDefault()))
                .Where(pair => pair.mention.Length > 0)
                .OrderByDescending(pair => pair.mention.End)
                .FirstOrDefault();
            return antecedent.entity is null
                ? new PronounResolution(ResolutionStatus.Unresolved, null, [])
                : new PronounResolution(ResolutionStatus.Resolved, antecedent.entity, [antecedent.entity]);
        }

        if (candidates.Count == 0)
            return new PronounResolution(ResolutionStatus.Unresolved, null, []);
        if (candidates.Count > 1 && candidates[0].Salience < candidates[1].Salience * AmbiguityRatio)
        {
            var close = candidates.Where(entity => entity.Salience * AmbiguityRatio > candidates[0].Salience).ToArray();
            return new PronounResolution(ResolutionStatus.Ambiguous, null, close);
        }
        return new PronounResolution(ResolutionStatus.Resolved, candidates[0], [candidates[0]]);
    }

    public void Touch(EntityState entity, Location location, double weight)
    {
        entity.Mentions.Add(location);
        entity.Salience += weight;
    }

    private static bool IsCompatible(PronounClass pronoun, EntityState entity) => pronoun switch
    {
        PronounClass.Person => entity.Class == EntityClass.Person && entity.Number != Number.Plural,
        PronounClass.Neuter => entity.Class != EntityClass.Person && entity.Number != Number.Plural,
        PronounClass.Plural => entity.Number == Number.Plural || entity.Class == EntityClass.Organization,
        PronounClass.DemonstrativeSingular => entity.Class != EntityClass.Person && entity.Number != Number.Plural,
        PronounClass.DemonstrativePlural => entity.Number == Number.Plural,
        _ => false
    };
}

internal static class Pronouns
{
    private static readonly Dictionary<string, PronounClass> Personal = new()
    {
        ["i"] = PronounClass.Speaker, ["me"] = PronounClass.Speaker, ["myself"] = PronounClass.Speaker,
        ["we"] = PronounClass.Speakers, ["us"] = PronounClass.Speakers, ["ourselves"] = PronounClass.Speakers,
        ["you"] = PronounClass.Addressee, ["yourself"] = PronounClass.Addressee, ["yourselves"] = PronounClass.Addressee,
        ["he"] = PronounClass.Person, ["him"] = PronounClass.Person, ["himself"] = PronounClass.Person,
        ["she"] = PronounClass.Person, ["her"] = PronounClass.Person, ["herself"] = PronounClass.Person,
        ["it"] = PronounClass.Neuter, ["itself"] = PronounClass.Neuter,
        ["they"] = PronounClass.Plural, ["them"] = PronounClass.Plural, ["themselves"] = PronounClass.Plural,
        ["this"] = PronounClass.DemonstrativeSingular, ["that"] = PronounClass.DemonstrativeSingular,
        ["these"] = PronounClass.DemonstrativePlural, ["those"] = PronounClass.DemonstrativePlural,
        ["who"] = PronounClass.Relative, ["whom"] = PronounClass.Relative, ["which"] = PronounClass.Relative
    };

    private static readonly Dictionary<string, PronounClass> Possessive = new()
    {
        ["my"] = PronounClass.Speaker, ["mine"] = PronounClass.Speaker,
        ["our"] = PronounClass.Speakers, ["ours"] = PronounClass.Speakers,
        ["your"] = PronounClass.Addressee, ["yours"] = PronounClass.Addressee,
        ["his"] = PronounClass.Person, ["her"] = PronounClass.Person, ["hers"] = PronounClass.Person,
        ["its"] = PronounClass.Neuter,
        ["their"] = PronounClass.Plural, ["theirs"] = PronounClass.Plural,
        ["whose"] = PronounClass.Relative
    };

    // "it's" and "I've" are one token: the pronoun is the part before the apostrophe.
    public static string Normalize(string text)
    {
        var lower = text.ToLowerInvariant().Replace('\u2019', '\'');
        var apostrophe = lower.IndexOf('\'');
        return apostrophe > 0 ? lower[..apostrophe] : lower;
    }

    public static bool TryGet(Token token, out PronounClass pronoun) =>
        Personal.TryGetValue(Normalize(token.Text), out pronoun);

    public static bool TryGetPossessive(Token token, out PronounClass pronoun) =>
        Possessive.TryGetValue(token.Text.ToLowerInvariant(), out pronoun);
}
