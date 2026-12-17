using System.Globalization;

namespace HIVE;

// Semantic builder: turns the temporary grammatical structures of each sentence into entities, events, attributes and
// relationships. Entity reuse and pronoun resolution are delegated to the EntityResolver, so later sentences connect
// to the entities introduced by earlier ones.
internal sealed class SemanticBuilder
{
    private const double SubjectWeight = 3;
    private const double ObjectWeight = 1.5;
    private const double OtherWeight = 1;
    private const double PossessiveWeight = 0.5;

    private static readonly HashSet<Guid> None = [];

    private static readonly Dictionary<string, RelationshipType> Prepositions = new()
    {
        ["in"] = RelationshipType.Location, ["at"] = RelationshipType.Location, ["on"] = RelationshipType.Location,
        ["near"] = RelationshipType.Location, ["inside"] = RelationshipType.Location, ["outside"] = RelationshipType.Location,
        ["under"] = RelationshipType.Location, ["over"] = RelationshipType.Location, ["above"] = RelationshipType.Location,
        ["below"] = RelationshipType.Location, ["between"] = RelationshipType.Location, ["among"] = RelationshipType.Location,
        ["behind"] = RelationshipType.Location, ["beside"] = RelationshipType.Location, ["across"] = RelationshipType.Location,
        ["around"] = RelationshipType.Location, ["through"] = RelationshipType.Location, ["throughout"] = RelationshipType.Location,
        ["within"] = RelationshipType.Location, ["along"] = RelationshipType.Location,
        ["to"] = RelationshipType.Recipient, ["toward"] = RelationshipType.Recipient, ["towards"] = RelationshipType.Recipient,
        ["from"] = RelationshipType.Source,
        ["with"] = RelationshipType.Instrument, ["using"] = RelationshipType.Instrument,
        ["for"] = RelationshipType.Beneficiary,
        ["about"] = RelationshipType.Topic, ["regarding"] = RelationshipType.Topic, ["concerning"] = RelationshipType.Topic,
        ["during"] = RelationshipType.Time, ["before"] = RelationshipType.Time, ["after"] = RelationshipType.Time,
        ["until"] = RelationshipType.Time, ["since"] = RelationshipType.Time,
        ["of"] = RelationshipType.PartOf,
        ["because"] = RelationshipType.Cause
    };

    private static readonly Dictionary<string, RelationshipType> SubordinateMarkers = new()
    {
        ["if"] = RelationshipType.Condition, ["unless"] = RelationshipType.Condition, ["provided"] = RelationshipType.Condition,
        ["because"] = RelationshipType.Cause, ["since"] = RelationshipType.Cause, ["as"] = RelationshipType.Cause,
        ["when"] = RelationshipType.Time, ["while"] = RelationshipType.Time, ["whenever"] = RelationshipType.Time,
        ["until"] = RelationshipType.Time, ["till"] = RelationshipType.Time,
        ["before"] = RelationshipType.Before, ["after"] = RelationshipType.After,
        ["although"] = RelationshipType.Contrast, ["though"] = RelationshipType.Contrast, ["whereas"] = RelationshipType.Contrast,
        ["that"] = RelationshipType.Content, ["whether"] = RelationshipType.Content
    };

    private static readonly Dictionary<string, RelationshipType> DiscourseMarkers = new()
    {
        ["but"] = RelationshipType.Contrast, ["yet"] = RelationshipType.Contrast, ["however"] = RelationshipType.Contrast,
        ["so"] = RelationshipType.Cause, ["therefore"] = RelationshipType.Cause, ["thus"] = RelationshipType.Cause,
        ["consequently"] = RelationshipType.Cause, ["then"] = RelationshipType.After, ["afterwards"] = RelationshipType.After
    };

    private static readonly HashSet<string> TemporalWords = new()
    {
        "yesterday", "today", "tomorrow", "now", "later", "soon", "earlier", "recently", "currently", "already",
        "formerly", "eventually", "previously", "tonight", "always", "often", "sometimes", "usually"
    };

    private static readonly HashSet<string> ContentVerbs = new()
    {
        "want", "try", "need", "begin", "start", "like", "hope", "plan", "decide", "continue", "wish", "attempt", "love"
    };

    private static readonly HashSet<string> PossessionVerbs = new() { "have", "own", "possess" };
    private static readonly HashSet<string> IndefiniteDeterminers = new() { "a", "an", "another", "one" };
    private static readonly HashSet<string> PluralDeterminers = new() { "these", "those", "many", "several", "few", "both", "some" };

    private readonly List<AstNode> _nodes = [];
    private readonly List<AstRelationship> _relationships = [];
    private readonly HashSet<(Guid, Guid, RelationshipType)> _linked = [];
    private readonly HashSet<(Guid, string)> _attributes = [];
    private readonly EntityResolver _resolver;
    private int _counter;
    private Guid? _previous;
    private Guid? _last;

    public SemanticBuilder() => _resolver = new EntityResolver(NextId);

    private Guid NextId() => new(++_counter, 0, 0, new byte[8]);

    public bool AddSentence(GrammarSentence sentence)
    {
        if (sentence.Clause is null && sentence.Fragment is null)
            return false;

        _resolver.StartSentence();
        _previous = _last;
        var mood = IsQuestion(sentence) ? Mood.Interrogative : Mood.Declarative;

        if (sentence.Fragment is { } fragment)
        {
            var heads = Mention(fragment.Head, SubjectWeight, None, false);
            if (heads.Count > 0)
            {
                foreach (var apposition in fragment.Appositions)
                    foreach (var target in Mention(apposition, OtherWeight, None, false))
                        Link(heads[0], target, RelationshipType.Apposition, apposition.Location);
                foreach (var modifier in fragment.Modifiers)
                    AttachPreposition(heads[0], modifier, false);
            }
            return true;
        }

        var last = ProcessClause(sentence.Clause!, mood, null, false);
        foreach (var coordination in sentence.Coordinations)
        {
            var next = ProcessClause(coordination.Clause, mood, null, false);
            Link(last, next, ConjunctionType(coordination.Conjunction), coordination.Location);
            last = next;
        }
        _last = last;
        return true;
    }

    public (IReadOnlyList<AstNode> Nodes, IReadOnlyList<AstRelationship> Relationships) Build()
    {
        var entities = _resolver.Entities.Select(ToNode);
        var nodes = entities.Concat(_nodes).OrderBy(node => node.Location.Start).ToArray();
        return (nodes, _relationships.ToArray());
    }

    private static EntityNode ToNode(EntityState state)
    {
        var mentions = state.Mentions.ToArray();
        var location = state.First;
        return state.Class switch
        {
            EntityClass.Person => new PersonNode(state.Id, location, state.Text) { Lemma = state.Lemma, Number = state.Number, Mentions = mentions },
            EntityClass.Organization => new OrganizationNode(state.Id, location, state.Text) { Lemma = state.Lemma, Number = state.Number, Mentions = mentions },
            EntityClass.Place => new PlaceNode(state.Id, location, state.Text) { Lemma = state.Lemma, Number = state.Number, Mentions = mentions },
            EntityClass.Concept => new ConceptNode(state.Id, location, state.Text) { Lemma = state.Lemma, Number = state.Number, Mentions = mentions },
            _ => new ObjectNode(state.Id, location, state.Text) { Lemma = state.Lemma, Number = state.Number, Mentions = mentions }
        };
    }

    private static bool IsQuestion(GrammarSentence sentence) =>
        sentence.Tokens.LastOrDefault(token => token.Kind != TokenKind.Whitespace)?.Text == "?";

    private static RelationshipType ConjunctionType(Token conjunction) => conjunction.Text.ToLowerInvariant() switch
    {
        "but" or "yet" => RelationshipType.Contrast,
        "so" => RelationshipType.Cause,
        _ => RelationshipType.Coordination
    };

    // ----- clauses and events -----

    private Guid ProcessClause(ClauseNode clause, Mood mood, IReadOnlyList<Guid>? sharedSubjects, bool relative)
    {
        var deferred = new List<Action<Guid>>();
        foreach (var leadIn in clause.LeadIns)
            deferred.AddRange(ProcessAdverbial(leadIn));

        IReadOnlyList<Guid> subjects;
        if (sharedSubjects is not null)
        {
            subjects = sharedSubjects;
        }
        else if (clause.Subject.Tokens.Count == 0)
        {
            mood = Mood.Imperative;
            var addressee = _resolver.Participant(PronounClass.Addressee, "you", new Location(clause.Verb.Location.Start, 0), SubjectWeight);
            subjects = [addressee.Id];
        }
        else
        {
            subjects = Mention(clause.Subject, SubjectWeight, None, relative);
        }
        var subjectSet = subjects.ToHashSet();

        var adverbs = clause.LeadIns.Concat(clause.Adjuncts)
            .Where(adverbial => adverbial.Phrase is null && adverbial.Clause is null)
            .SelectMany(adverbial => adverbial.Tokens)
            .ToList();
        var info = VerbAnalyzer.Analyze(clause.Verb, adverbs);
        var eventId = AddEvent(info, mood, info.IsLinking);

        var subjectRole = info.IsLinking ? RelationshipType.Theme
            : info.Voice == Voice.Passive ? RelationshipType.Patient
            : RelationshipType.Agent;
        foreach (var subject in subjects)
            Link(eventId, subject, subjectRole, clause.Subject.Location);

        var arguments = clause.Arguments;
        var hasIndirect = arguments.Any(argument => argument.Role == GrammaticalRole.IndirectObject);
        var objects = new List<Guid>();
        foreach (var argument in arguments)
        {
            if (argument.Role == GrammaticalRole.SubjectComplement)
            {
                ProcessComplement(argument.Value, subjects, subjectSet, eventId);
                continue;
            }
            var targets = Mention(argument.Value, ObjectWeight, subjectSet, false);
            var role = argument.Role switch
            {
                GrammaticalRole.IndirectObject => RelationshipType.Recipient,
                GrammaticalRole.DirectObject => hasIndirect ? RelationshipType.Theme : RelationshipType.Patient,
                _ => RelationshipType.Modifier
            };
            foreach (var target in targets)
            {
                Link(eventId, target, role, argument.Location);
                if (role is RelationshipType.Patient or RelationshipType.Theme)
                    objects.Add(target);
            }
            AddAdverbs(eventId, argument.Value.Tokens.SkipWhile(token => token != argument.Value.Head).Skip(1), null);
        }

        if (PossessionVerbs.Contains(info.Lemma))
            foreach (var owned in objects)
                foreach (var owner in subjects)
                    Link(owned, owner, RelationshipType.Possessor, clause.Verb.Location);

        AddAdverbs(eventId, clause.Verb.Tokens, clause.Verb.Head);
        foreach (var modifier in clause.Modifiers)
            AttachPreposition(eventId, modifier, info.Voice == Voice.Passive);
        foreach (var adjunct in clause.Adjuncts)
            foreach (var link in ProcessAdverbial(adjunct))
                link(eventId);
        foreach (var link in deferred)
            link(eventId);

        foreach (var infinitive in clause.Infinitives)
            ProcessInfinitive(infinitive, eventId, info.Lemma, subjects, subjectSet);
        foreach (var subordinate in clause.Subordinates)
        {
            var (subEvent, type) = ProcessSubordinate(subordinate);
            if (type is { } linkType)
                Link(eventId, subEvent, linkType, subordinate.Location);
        }

        var chained = eventId;
        foreach (var coordination in clause.PredicateCoordinations)
        {
            var next = ProcessClause(coordination.Clause, mood, subjects, false);
            Link(chained, next, ConjunctionType(coordination.Conjunction), coordination.Location);
            chained = next;
        }
        return eventId;
    }

    private Guid AddEvent(VerbInfo info, Mood mood, bool occurrence)
    {
        var id = NextId();
        EventNode node = occurrence
            ? new OccurrenceNode(id, info.Location, info.Text)
            : new ActionNode(id, info.Location, info.Text);
        _nodes.Add(node with
        {
            Lemma = info.Lemma, Tense = info.Tense, Aspect = info.Aspect, IsNegated = info.IsNegated,
            Modality = info.Modality, Certainty = info.Certainty, Voice = info.Voice, Mood = mood
        });
        return id;
    }

    private void ProcessComplement(NounPhraseNode complement, IReadOnlyList<Guid> subjects, IReadOnlySet<Guid> subjectSet, Guid eventId)
    {
        var analyzed = complement.Head is null ? NounPhraseAnalyzer.Analyze(complement) : complement;
        foreach (var phrase in Phrases(analyzed))
        {
            if (phrase.Head is { } head && !TokenCursor.HasKind(head, WordKind.Noun) && TokenCursor.HasKind(head, WordKind.Adjective))
            {
                foreach (var subject in subjects)
                    AddAttribute(subject, head, AttributeKind.Property);
                continue;
            }
            foreach (var target in MentionSingle(phrase, ObjectWeight, subjectSet, false))
                foreach (var subject in subjects)
                    Link(subject, target, RelationshipType.Identity, phrase.Location);
        }
    }

    private void ProcessInfinitive(
        InfinitiveNode infinitive, Guid main, string mainLemma, IReadOnlyList<Guid> subjects, IReadOnlySet<Guid> subjectSet)
    {
        var info = VerbAnalyzer.Analyze(infinitive.Verb, []);
        var id = AddEvent(info, Mood.Declarative, false);
        foreach (var subject in subjects)
            Link(id, subject, RelationshipType.Agent, infinitive.Verb.Location);
        if (infinitive.Object is { } target)
            foreach (var entity in Mention(target, ObjectWeight, subjectSet, false))
                Link(id, entity, RelationshipType.Patient, target.Location);
        foreach (var modifier in infinitive.Modifiers)
            AttachPreposition(id, modifier, false);
        Link(main, id, ContentVerbs.Contains(mainLemma) ? RelationshipType.Content : RelationshipType.Purpose, infinitive.Location);
    }

    private (Guid Event, RelationshipType? Type) ProcessSubordinate(SubordinateClauseNode subordinate)
    {
        var relative = subordinate.Type == SubordinationType.Relative;
        var id = ProcessClause(subordinate.Clause, Mood.Declarative, null, relative);
        if (relative)
            return (id, null);
        if (SubordinateMarkers.TryGetValue(subordinate.Marker.Text.ToLowerInvariant(), out var type))
            return (id, type);
        return (id, subordinate.Type is SubordinationType.Content or SubordinationType.Interrogative
            ? RelationshipType.Content
            : RelationshipType.Modifier);
    }

    // Adverbials are processed before the main event may exist, so they return the links to make once it does.
    private List<Action<Guid>> ProcessAdverbial(AdverbialNode adverbial)
    {
        var links = new List<Action<Guid>>();
        if (adverbial.Clause is { } clause)
        {
            var (subEvent, type) = ProcessSubordinate(clause);
            if (type is { } linkType)
                links.Add(main => Link(main, subEvent, linkType, clause.Location));
        }
        if (adverbial.Phrase is { } phrase)
        {
            var targets = Mention(phrase.Object, OtherWeight, None, false);
            var type = PrepositionType(phrase.Preposition);
            links.Add(main =>
            {
                foreach (var target in targets)
                    Link(main, target, type, phrase.Location);
            });
        }
        if (adverbial.Phrase is null && adverbial.Clause is null)
        {
            var first = adverbial.Tokens.FirstOrDefault(token => token.Kind == TokenKind.Word);
            if (first is not null && DiscourseMarkers.TryGetValue(first.Text.ToLowerInvariant(), out var marker))
            {
                var previous = _previous;
                links.Add(main =>
                {
                    if (previous is { } before)
                        Link(before, main, marker, first.Location);
                });
            }
            links.Add(main => AddAdverbs(main, adverbial.Tokens, null));
        }
        return links;
    }

    private void AddAdverbs(Guid owner, IEnumerable<Token> tokens, Token? skip)
    {
        foreach (var token in tokens)
        {
            if (token == skip || token.Kind != TokenKind.Word || TokenCursor.IsAuxiliary(token))
                continue;
            var text = token.Text.ToLowerInvariant();
            if (TemporalWords.Contains(text))
            {
                var node = new TemporalExpressionNode(NextId(), token.Location, token.Text);
                _nodes.Add(node);
                Link(owner, node.Id, RelationshipType.Time, token.Location);
            }
            else if (text.EndsWith("ly") && TokenCursor.HasKind(token, WordKind.Adverb) && !VerbAnalyzer.IsNegationOrCertaintyWord(text))
            {
                AddAttribute(owner, token, AttributeKind.Manner);
            }
        }
    }

    private void AttachPreposition(Guid source, PrepositionalPhraseNode phrase, bool passive)
    {
        var type = passive && phrase.Preposition.Text.Equals("by", StringComparison.OrdinalIgnoreCase)
            ? RelationshipType.Agent
            : PrepositionType(phrase.Preposition);
        foreach (var target in Mention(phrase.Object, OtherWeight, None, false))
            Link(source, target, type, phrase.Location);
    }

    private static RelationshipType PrepositionType(Token preposition) =>
        Prepositions.GetValueOrDefault(preposition.Text.ToLowerInvariant(), RelationshipType.Modifier);

    // ----- entities -----

    private static IEnumerable<NounPhraseNode> Phrases(NounPhraseNode phrase) => new[] { phrase }.Concat(phrase.Conjuncts);

    private List<Guid> Mention(NounPhraseNode phrase, double weight, IReadOnlySet<Guid> exclude, bool relative)
    {
        var analyzed = phrase.Head is null ? NounPhraseAnalyzer.Analyze(phrase) : phrase;
        var targets = new List<Guid>();
        foreach (var part in Phrases(analyzed))
            targets.AddRange(MentionSingle(part, weight, exclude, relative));
        for (var i = 1; i < targets.Count; i++)
            Link(targets[0], targets[i], RelationshipType.Coordination, analyzed.Location);
        return targets;
    }

    private List<Guid> MentionSingle(NounPhraseNode phrase, double weight, IReadOnlySet<Guid> exclude, bool relative)
    {
        if (phrase.Head is not { } head)
            return [];

        if (relative && phrase.Tokens.Count == 1)
            return [ResolvePronoun(head, PronounClass.Relative, ReferenceKind.Relative, None, weight)];

        if (Pronouns.TryGet(head, out var pronoun) && phrase.Tokens.Count(token => token.Kind == TokenKind.Word) == 1)
        {
            var kind = pronoun switch
            {
                PronounClass.Relative => ReferenceKind.Relative,
                PronounClass.DemonstrativeSingular or PronounClass.DemonstrativePlural => ReferenceKind.Demonstrative,
                _ => ReferenceKind.Pronoun
            };
            var reflexive = head.Text.EndsWith("self", StringComparison.OrdinalIgnoreCase) ||
                            head.Text.EndsWith("selves", StringComparison.OrdinalIgnoreCase);
            return [ResolvePronoun(head, pronoun, kind, reflexive ? None : exclude, weight)];
        }

        if (head.Kind == TokenKind.Word && !TokenCursor.HasKind(head, WordKind.Noun) && !TokenCursor.HasKind(head, WordKind.Pronoun) &&
            (TokenCursor.HasKind(head, WordKind.Adverb) || TokenCursor.HasKind(head, WordKind.Particle)))
            return [];

        var compound = new List<Token>();
        var attributes = new List<Token>();
        var quantities = new List<Token>(phrase.Determiners.Where(token => token.Kind == TokenKind.Number));
        foreach (var token in phrase.Adjectives)
        {
            if (token.Kind == TokenKind.Number)
                quantities.Add(token);
            else if (TokenCursor.HasKind(token, WordKind.Adjective))
                attributes.Add(token);
            else if (TokenCursor.HasKind(token, WordKind.Noun) || token.Kind == TokenKind.UnknownWord)
                compound.Add(token);
        }

        var noun = head.Words.FirstOrDefault(word => word.Kind == WordKind.Noun);
        var lemma = (noun?.Lemma ?? head.Text).ToLowerInvariant();
        var compoundText = string.Concat(compound.Select(token => token.Text + " "));
        var text = compoundText + head.Text;
        var number = DetermineNumber(phrase, head, lemma);
        var indefinite = phrase.Determiners.Any(token => IndefiniteDeterminers.Contains(token.Text.ToLowerInvariant()));
        var first = phrase.Determiners.Concat(phrase.Adjectives).Cast<Token?>().FirstOrDefault() ?? head;
        var span = new Location(first.Location.Start, head.Location.End - first.Location.Start);

        var state = _resolver.Mention(
            compoundText.ToLowerInvariant() + lemma, text, lemma, ClassOf(head, noun), number, !indefinite, span, weight);

        foreach (var attribute in attributes)
            AddAttribute(state.Id, attribute, AttributeKind.Property);
        foreach (var quantity in quantities)
        {
            var node = new QuantityNode(NextId(), quantity.Location, quantity.Text,
                double.TryParse(quantity.Text.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null);
            _nodes.Add(node);
            Link(state.Id, node.Id, RelationshipType.Quantity, quantity.Location);
        }
        foreach (var determiner in phrase.Determiners.Where(token => Pronouns.TryGetPossessive(token, out _)))
        {
            Pronouns.TryGetPossessive(determiner, out var cls);
            var owner = ResolvePronoun(determiner, cls, ReferenceKind.Possessive, None, PossessiveWeight);
            Link(state.Id, owner, RelationshipType.Possessor, determiner.Location);
        }
        foreach (var modifier in phrase.Modifiers)
            AttachPreposition(state.Id, modifier, false);
        return [state.Id];
    }

    private static Number DetermineNumber(NounPhraseNode phrase, Token head, string lemma)
    {
        if (phrase.Determiners.Any(token => PluralDeterminers.Contains(token.Text.ToLowerInvariant()) ||
                                           token.Kind == TokenKind.Number && token.Text != "1"))
            return Number.Plural;
        var text = head.Text.ToLowerInvariant();
        return text != lemma && text.EndsWith('s') ? Number.Plural : Number.Singular;
    }

    private static EntityClass ClassOf(Token head, Word? noun)
    {
        // Names are capitalised and often share a spelling with common nouns ("John", "Bill"), so any person sense wins.
        if (char.IsUpper(head.Text[0]) && noun?.Entry?.Synsets.Any(synset => synset.LexicographerFileNumber == 18) == true)
            return EntityClass.Person;
        if (noun?.Entry?.Synsets.FirstOrDefault() is { } synset)
            return synset.LexicographerFileNumber switch
            {
                18 => EntityClass.Person,
                14 => EntityClass.Organization,
                15 => EntityClass.Place,
                4 or 7 or 9 or 10 or 11 or 12 or 16 or 19 or 21 or 22 or 23 or 24 or 25 or 26 or 28 => EntityClass.Concept,
                _ => EntityClass.Object
            };
        return head.Kind == TokenKind.UnknownWord && char.IsUpper(head.Text[0]) ? EntityClass.Person : EntityClass.Object;
    }

    private Guid ResolvePronoun(Token token, PronounClass pronoun, ReferenceKind kind, IReadOnlySet<Guid> exclude, double weight)
    {
        var id = NextId();
        EntityState? entity;
        PronounResolution resolution;
        if (pronoun is PronounClass.Speaker or PronounClass.Speakers or PronounClass.Addressee)
        {
            var text = pronoun switch { PronounClass.Speaker => "I", PronounClass.Speakers => "we", _ => "you" };
            entity = _resolver.Participant(pronoun, text, token.Location, weight);
            resolution = new PronounResolution(ResolutionStatus.Resolved, entity, [entity]);
        }
        else
        {
            resolution = _resolver.Resolve(pronoun, exclude, token.Location);
            entity = resolution.Entity;
            if (entity is not null)
                _resolver.Touch(entity, token.Location, weight);
        }

        _nodes.Add(new EntityReferenceNode(id, token.Location, token.Text, kind, resolution.Status, entity?.Id)
        {
            Candidates = resolution.Candidates.Select(candidate => candidate.Id).ToArray()
        });
        if (entity is null)
            return id;
        Link(id, entity.Id, RelationshipType.Reference, token.Location);
        return entity.Id;
    }

    private void AddAttribute(Guid owner, Token token, AttributeKind kind)
    {
        if (!_attributes.Add((owner, token.Text.ToLowerInvariant())))
            return;
        var node = new AttributeNode(NextId(), token.Location, token.Text, kind);
        _nodes.Add(node);
        Link(owner, node.Id, kind == AttributeKind.Manner ? RelationshipType.Manner : RelationshipType.Attribute, token.Location);
    }

    private void Link(Guid source, Guid target, RelationshipType type, Location location)
    {
        if (source == target || !_linked.Add((source, target, type)))
            return;
        _relationships.Add(new AstRelationship(NextId(), source, target, type, location));
    }
}
