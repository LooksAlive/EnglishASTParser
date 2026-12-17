namespace HIVE;

internal sealed record SentenceParse(
    ClauseNode? Clause, IReadOnlyList<CoordinatedClauseNode> Coordinations, FragmentNode? Fragment = null);

internal sealed class SentenceParser(IReadOnlyList<Token> tokens)
{
    private const int MaxClauseDepth = 128;
    // Backtracking can revisit the same tokens; the budget keeps pathological sentences from running away.
    private const int MaxSteps = 5000;

    private static readonly HashSet<string> Subordinators = new(StringComparer.OrdinalIgnoreCase)
    {
        "because", "if", "when", "while", "although", "though", "since", "unless", "whereas", "whether",
        "that", "which", "who", "whom", "where", "after", "before", "until", "as", "once"
    };

    private static readonly HashSet<string> RelativePronouns = new(StringComparer.OrdinalIgnoreCase)
    {
        "that", "which", "who", "whom", "where"
    };

    private TokenCursor _cursor = new(tokens);
    private int _steps;
    private bool _tooDeep;

    public SentenceParse? Parse()
    {
        var parsed = ParseClauseSentence();
        if (parsed is not null)
            return parsed;

        _cursor = new TokenCursor(tokens);
        return ParseFragment();
    }

    public (ClauseNode Clause, Location Remainder)? ParsePrefix()
    {
        var clause = ParseClause();
        if (clause is null || _tooDeep || _cursor.Current is null || TokenCursor.IsClosingPunctuation(_cursor.Current))
            return null;
        var end = tokens[^1].Location.End;
        return (clause, new Location(clause.Location.End, end - clause.Location.End));
    }

    private SentenceParse? ParseClauseSentence()
    {
        var clause = ParseClause();
        if (clause is null || _tooDeep)
            return null;

        var coordinations = new List<CoordinatedClauseNode>();
        while (_cursor.Current is { } conjunction && IsClauseConjunction(conjunction))
        {
            _cursor.Consume();
            var next = ParseClause();
            if (next is null)
                return null;
            coordinations.Add(new CoordinatedClauseNode(conjunction, next));
        }

        return AtEnd() ? new SentenceParse(clause, coordinations.ToArray()) : null;
    }

    private SentenceParse? ParseFragment()
    {
        var start = _cursor.Position;
        var head = ParseNounPhrase(stopAtVerb: false);
        if (head is null)
            return ParseShortFragment();

        var modifiers = ParsePrepositionalPhrases(stopAtVerb: false);
        if (modifiers is null)
            return null;

        // "Marion, Ohio" and "Saturday, October 19, 2013" are comma-separated noun phrases.
        var appositions = new List<NounPhraseNode>();
        while (_cursor.Current is { } comma && TokenCursor.IsComma(comma))
        {
            var mark = _cursor.Mark();
            _cursor.Consume();
            if (ParseNounPhrase(stopAtVerb: false) is not { } apposition)
            {
                _cursor.Reset(mark);
                break;
            }
            appositions.Add(apposition);
        }

        var fragment = new FragmentNode(_cursor.LocationFrom(start), head)
        {
            Modifiers = modifiers,
            Appositions = appositions
        };
        return AtEnd() ? new SentenceParse(null, [], fragment) : null;
    }

    // One or two stray words ("Published", "Ooh.") form a minimal fragment.
    private SentenceParse? ParseShortFragment()
    {
        _cursor = new TokenCursor(tokens);
        var start = _cursor.Position;
        var count = 0;
        while (_cursor.Current is { } token && token.Kind is TokenKind.Word or TokenKind.UnknownWord or TokenKind.Number)
        {
            _cursor.Consume();
            count++;
        }
        if (count is 0 or > 2)
            return null;

        var head = NounPhraseAnalyzer.Analyze(new NounPhraseNode(_cursor.LocationFrom(start), _cursor.TokensFrom(start)));
        return AtEnd() ? new SentenceParse(null, [], new FragmentNode(head.Location, head)) : null;
    }

    // Trailing pauses (":", ";", ",") and closing punctuation do not change the structure.
    private bool AtEnd()
    {
        while (_cursor.Current is { } token && (TokenCursor.IsClosingPunctuation(token) || TokenCursor.IsPause(token)))
            _cursor.Consume();
        return _cursor.Current is null;
    }

    private ClauseNode? ParseClause(int depth = 0)
    {
        if (depth >= MaxClauseDepth)
        {
            _tooDeep = true;
            return null;
        }

        var start = _cursor.Position;
        var leadIns = ParseLeadIns(depth);
        if (_cursor.Current is { } first)
        {
            if (TokenCursor.IsPronounContraction(first))
            {
                _cursor.Consume();
                var contractedSubject = NounPhraseAnalyzer.Analyze(new NounPhraseNode(first.Location, [first]));
                return ParsePredicate(start, leadIns, contractedSubject, depth, first);
            }

            if (TokenCursor.IsAuxiliary(first) && TokenCursor.HasKind(first, WordKind.Verb) &&
                ParseInvertedClause(start, leadIns, first, depth) is { } inverted)
                return inverted;
        }

        var subjectMark = _cursor.Mark();
        var subject = ParseSubject();
        if (subject is not null && ParsePredicate(start, leadIns, subject, depth) is { } clause)
            return clause;

        // Imperatives ("Place a cotton ball under your can.") have no subject.
        _cursor.Reset(subjectMark);
        if (depth == 0 && _cursor.Current is { } verb && TokenCursor.HasKind(verb, WordKind.Verb) &&
            !TokenCursor.IsNominalHead(verb))
            return ParsePredicate(start, leadIns, new NounPhraseNode(new Location(verb.Location.Start, 0), []), depth);
        return null;
    }

    // Questions such as "Did I give him some?" put the auxiliary before the subject.
    private ClauseNode? ParseInvertedClause(int start, IReadOnlyList<AdverbialNode> leadIns, Token auxiliary, int depth)
    {
        var mark = _cursor.Mark();
        _cursor.Consume();
        var subject = ParseSubject();
        var clause = subject is null ? null : ParsePredicate(start, leadIns, subject, depth, auxiliary);
        if (clause is null)
            _cursor.Reset(mark);
        return clause;
    }

    private ClauseNode? ParsePredicate(
        int start, IReadOnlyList<AdverbialNode> leadIns, NounPhraseNode subject, int depth, Token? preVerb = null)
    {
        if (++_steps > MaxSteps || (preVerb is null && !StartsVerbPhrase()))
            return null;

        var verb = ParseVerbPhrase(preVerb);
        NounPhraseNode? obj = null;
        var complements = new List<NounPhraseNode>();
        var modifiers = new List<PrepositionalPhraseNode>();
        var adjuncts = new List<AdverbialNode>();
        var infinitives = new List<InfinitiveNode>();
        var subordinates = new List<SubordinateClauseNode>();
        var coordinations = new List<CoordinatedClauseNode>();

        while (_cursor.Current is { } token && _steps++ <= MaxSteps)
        {
            var mark = _cursor.Mark();
            if (TokenCursor.IsComma(token))
            {
                // A nested clause ends at a comma so the enclosing clause can continue.
                if (depth > 0)
                    break;
                _cursor.Consume();
                continue;
            }

            if (IsSubordinator(token))
            {
                if (TryParseSubordinate(depth) is { } subordinate)
                {
                    subordinates.Add(subordinate);
                    continue;
                }
                _cursor.Reset(mark);
            }

            if (IsClauseConjunction(token))
            {
                if (infinitives.Count > 0 && _cursor.PeekNext() is { } infinitiveMarker &&
                    infinitiveMarker.Text.Equals("to", StringComparison.OrdinalIgnoreCase) &&
                    _cursor.PeekNext(2) is { } infinitiveHead && TokenCursor.HasKind(infinitiveHead, WordKind.Verb))
                {
                    _cursor.Consume();
                    var coordinatedInfinitive = ParseInfinitive();
                    if (coordinatedInfinitive is not null)
                    {
                        infinitives.Add(coordinatedInfinitive with
                        {
                            Location = new Location(token.Location.Start, coordinatedInfinitive.Location.End - token.Location.Start),
                            Conjunction = token
                        });
                        continue;
                    }
                    _cursor.Reset(mark);
                }
                if (_cursor.PeekNext() is { } preposition &&
                    TokenCursor.HasKind(preposition, WordKind.Preposition) &&
                    !TokenCursor.HasKind(preposition, WordKind.Determiner) &&
                    !(preposition.Text.Equals("to", StringComparison.OrdinalIgnoreCase) &&
                      _cursor.PeekNext(2) is { } infinitiveVerb && TokenCursor.HasKind(infinitiveVerb, WordKind.Verb)))
                {
                    _cursor.Consume();
                    var phraseStart = _cursor.Position;
                    if (ParsePrepositionalPhrase(stopAtVerb: true) is { } leadIn &&
                        _cursor.Current is { } predicate && TokenCursor.HasKind(predicate, WordKind.Verb) &&
                        !TokenCursor.IsNominalHead(predicate))
                    {
                        var adverbial = new AdverbialNode(leadIn.Location, _cursor.TokensFrom(phraseStart), leadIn);
                        if (ParsePredicate(phraseStart, [adverbial], subject, depth) is { } coordinatedPredicate)
                        {
                            coordinations.Add(new CoordinatedClauseNode(token, coordinatedPredicate));
                            continue;
                        }
                        _cursor.Reset(mark);
                        break;
                    }
                    _cursor.Reset(mark);
                    if (modifiers.Count > 0)
                    {
                        _cursor.Consume();
                        if (ParsePrepositionalPhrase(stopAtVerb: false) is { } coordinatedModifier)
                        {
                            modifiers.Add(coordinatedModifier with
                            {
                                Location = new Location(token.Location.Start, coordinatedModifier.Location.End - token.Location.Start),
                                Conjunction = token
                            });
                            continue;
                        }
                        _cursor.Reset(mark);
                    }
                }
                if (_cursor.PeekNext() is { } next && TokenCursor.HasKind(next, WordKind.Verb) &&
                    !TokenCursor.IsNominalHead(next))
                {
                    _cursor.Consume();
                    var predicate = ParsePredicate(_cursor.Position, [], subject, depth);
                    if (predicate is not null)
                    {
                        coordinations.Add(new CoordinatedClauseNode(token, predicate));
                        continue;
                    }
                    _cursor.Reset(mark);
                }
                break;
            }

            if (token.Text.Equals("to", StringComparison.OrdinalIgnoreCase) && _cursor.PeekNext() is { } verbToken &&
                TokenCursor.HasKind(verbToken, WordKind.Verb))
            {
                if (ParseInfinitive() is { } infinitive)
                {
                    infinitives.Add(infinitive);
                    continue;
                }
                _cursor.Reset(mark);
            }

            if (TokenCursor.HasKind(token, WordKind.Preposition) && !TokenCursor.HasKind(token, WordKind.Determiner))
            {
                if (ParsePrepositionalPhrase(stopAtVerb: false) is { } phrase)
                {
                    modifiers.Add(phrase);
                    continue;
                }
                _cursor.Reset(mark);
                // Relative and question clauses may strand a preposition ("the topic they asked about").
                if (depth > 0 && (_cursor.PeekNext() is not { } after || TokenCursor.IsClosingPunctuation(after) ||
                                  TokenCursor.IsPause(after)))
                {
                    _cursor.Consume();
                    adjuncts.Add(new AdverbialNode(_cursor.LocationFrom(mark.Position), _cursor.TokensFrom(mark.Position), null));
                    continue;
                }
            }
            {
                if (ParseNounPhrase(stopAtVerb: false) is { } phrase)
                {
                    if (obj is null && modifiers.Count == 0 && infinitives.Count == 0)
                        obj = phrase;
                    else
                        complements.Add(phrase);
                    continue;
                }
                _cursor.Reset(mark);
            }

            if (!TokenCursor.HasKind(token, WordKind.Preposition) &&
                (TokenCursor.HasKind(token, WordKind.Adverb) || TokenCursor.HasKind(token, WordKind.Adjective)))
            {
                var adjunctStart = _cursor.Position;
                do
                    _cursor.Consume();
                while (_cursor.Current is { } more && !TokenCursor.IsNominalBoundary(more) &&
                       (TokenCursor.HasKind(more, WordKind.Adverb) || TokenCursor.HasKind(more, WordKind.Adjective)));
                adjuncts.Add(new AdverbialNode(
                    _cursor.LocationFrom(adjunctStart), _cursor.TokensFrom(adjunctStart), null));
                continue;
            }

            break;
        }

        return new ClauseNode(_cursor.LocationFrom(start), subject, verb, obj)
        {
            LeadIns = leadIns,
            Modifiers = modifiers,
            Complements = complements,
            Adjuncts = adjuncts,
            Infinitives = infinitives,
            Subordinates = subordinates,
            PredicateCoordinations = coordinations
        };
    }

    private bool StartsVerbPhrase() =>
        _cursor.Current is { } token &&
        (TokenCursor.HasKind(token, WordKind.Verb) ||
         (IsPureAdverb(token) && _cursor.PeekNext() is { } next && TokenCursor.HasKind(next, WordKind.Verb)));

    private SubordinateClauseNode? TryParseSubordinate(int depth)
    {
        var conjunction = _cursor.Consume();
        if (depth + 1 >= MaxClauseDepth)
        {
            _tooDeep = true;
            return null;
        }

        ClauseNode? nested;
        var markerIsSubject = false;
        if (RelativePronouns.Contains(conjunction.Text) && _cursor.Current is { } verb &&
            TokenCursor.HasKind(verb, WordKind.Verb))
        {
            var subject = NounPhraseAnalyzer.Analyze(new NounPhraseNode(conjunction.Location, [conjunction]));
            nested = ParsePredicate(_cursor.Position, [], subject, depth + 1);
            markerIsSubject = true;
        }
        else
        {
            nested = ParseClause(depth + 1);
        }
        return nested is null
            ? null
            : new SubordinateClauseNode(conjunction, nested) { Type = ClassifySubordinate(conjunction, markerIsSubject) };
    }

    private static SubordinationType ClassifySubordinate(Token marker, bool markerIsSubject) =>
        marker.Text.ToLowerInvariant() switch
        {
            "who" or "whom" or "whose" or "which" or "where" when markerIsSubject => SubordinationType.Relative,
            "that" => markerIsSubject ? SubordinationType.Relative : SubordinationType.Content,
            "what" or "who" or "whom" or "whose" or "which" or "how" or "why" or "if" or "whether" or "when" or "where"
                when !markerIsSubject => SubordinationType.Interrogative,
            _ => SubordinationType.Adverbial
        };

    private InfinitiveNode? ParseInfinitive()
    {
        var start = _cursor.Position;
        var marker = _cursor.Consume();
        var verb = ParseVerbPhrase();

        NounPhraseNode? obj = null;
        var objectMark = _cursor.Mark();
        if (_cursor.Current is { } token && TokenCursor.IsNominal(token) && !TokenCursor.IsNominalBoundary(token))
        {
            obj = ParseNounPhrase(stopAtVerb: false);
            if (obj is null)
                _cursor.Reset(objectMark);
        }

        var modifiers = new List<PrepositionalPhraseNode>();
        while (_cursor.Current is { } preposition && TokenCursor.HasKind(preposition, WordKind.Preposition) &&
               !TokenCursor.HasKind(preposition, WordKind.Determiner))
        {
            var mark = _cursor.Mark();
            if (ParsePrepositionalPhrase(stopAtVerb: false) is not { } phrase)
            {
                _cursor.Reset(mark);
                break;
            }
            modifiers.Add(phrase);
        }
        return new InfinitiveNode(_cursor.LocationFrom(start), marker, verb, obj) { Modifiers = modifiers };
    }

    // Leading adverbs ("Indeed,"), conjunctions ("And"), subordinate clauses ("When it rained,")
    // and prepositional phrases ("In many respects,").
    private IReadOnlyList<AdverbialNode> ParseLeadIns(int depth)
    {
        var leadIns = new List<AdverbialNode>();
        while (_cursor.Current is { } token && _steps++ <= MaxSteps)
        {
            var mark = _cursor.Mark();
            var start = _cursor.Position;
            AdverbialNode? leadIn = null;
            var commaRequired = true;
            if (IsPureAdverb(token) || IsDiscourseMarker(token) ||
                (TokenCursor.HasKind(token, WordKind.Conjunction) && !IsSubordinator(token) &&
                 token.Text.ToLowerInvariant() is "and" or "but" or "or" or "so" or "yet"))
            {
                _cursor.Consume();
                leadIn = new AdverbialNode(_cursor.LocationFrom(start), _cursor.TokensFrom(start), null);
                commaRequired = IsDiscourseMarker(token) && !IsPureAdverb(token) &&
                                !token.Text.ToLowerInvariant().Equals("oh") &&
                                token.Text.ToLowerInvariant() is not ("well" or "um" or "uh" or "okay" or "ok" or "hey");
            }
            else if (IsSubordinator(token))
            {
                if (TryParseSubordinate(depth) is { } subordinate)
                    leadIn = new AdverbialNode(subordinate.Location, _cursor.TokensFrom(start), null)
                    {
                        Clause = subordinate
                    };
            }
            else if (TokenCursor.IsNominalBoundary(token) && !TokenCursor.HasKind(token, WordKind.Conjunction))
            {
                var phrase = ParsePrepositionalPhrase(stopAtVerb: false);
                if (phrase is not null)
                    leadIn = new AdverbialNode(phrase.Location, _cursor.TokensFrom(start), phrase);
            }

            if (leadIn is not null && _cursor.Current is { } comma && TokenCursor.IsComma(comma))
                _cursor.Consume();
            else if (leadIn is null || commaRequired)
            {
                _cursor.Reset(mark);
                break;
            }
            leadIns.Add(leadIn);
        }
        return leadIns;
    }

    private NounPhraseNode? ParseSubject()
    {
        var start = _cursor.Position;
        var core = ParseNounPhrase(stopAtVerb: true);
        if (core is null)
            return null;

        var modifiers = ParsePrepositionalPhrases(stopAtVerb: true);
        return modifiers is null
            ? null
            : core with { Location = _cursor.LocationFrom(start), Modifiers = modifiers };
    }

    private NounPhraseNode? ParseNounPhrase(bool stopAtVerb)
    {
        var start = _cursor.Position;
        if (!ConsumeNounPhrase(stopAtVerb))
            return null;

        // Lists and coordinated nouns ("discrimination and biases", "money, violence, and simplicity") stay in one phrase,
        // unless the extension is followed by a verb that more likely starts the next clause.
        while (_cursor.Current is { } separator && IsListSeparator(separator))
        {
            var mark = _cursor.Mark();
            var viaComma = TokenCursor.IsComma(separator);
            _cursor.Consume();
            var hadConjunction = false;
            if (viaComma && _cursor.Current is { } conjunction && IsConjunctionWord(conjunction))
            {
                _cursor.Consume();
                hadConjunction = true;
            }
            // A bare comma only continues a list that goes on ("a, b, and c"); otherwise it likely ends the phrase.
            if (!ConsumeNounPhrase(stopAtVerb) ||
                (!stopAtVerb && _cursor.Current is { } verb && TokenCursor.HasKind(verb, WordKind.Verb)) ||
                (viaComma && !hadConjunction && !(_cursor.Current is { } next && IsListSeparator(next))))
            {
                _cursor.Reset(mark);
                break;
            }
        }

        return NounPhraseAnalyzer.Analyze(new NounPhraseNode(_cursor.LocationFrom(start), _cursor.TokensFrom(start)));
    }

    private bool ConsumeNounPhrase(bool stopAtVerb)
    {
        var hasHead = false;
        var afterNoun = false;
        while (_cursor.Current is { } token)
        {
            if (!hasHead && TokenCursor.IsComma(token) && _cursor.PeekNext() is { } next &&
                TokenCursor.HasKind(next, WordKind.Adjective))
            {
                _cursor.Consume();
                continue;
            }

            if (TokenCursor.IsPronounContraction(token))
                break;

            // A determiner right after a noun starts the next noun phrase ("gave [the manager] [a report]").
            if (afterNoun && TokenCursor.HasKind(token, WordKind.Determiner) && !TokenCursor.HasKind(token, WordKind.Adjective) &&
                !TokenCursor.HasKind(token, WordKind.Preposition))
                break;

            if ((stopAtVerb && hasHead && TokenCursor.HasKind(token, WordKind.Verb)) ||
                TokenCursor.IsNominalBoundary(token) || !(TokenCursor.IsNominal(token) || IsModifierAdverb(token)))
                break;
            hasHead |= TokenCursor.IsNominalHead(token);
            afterNoun = (TokenCursor.HasKind(token, WordKind.Noun) || TokenCursor.HasKind(token, WordKind.Pronoun)) &&
                        !TokenCursor.HasKind(token, WordKind.Determiner) && !TokenCursor.HasKind(token, WordKind.Verb) &&
                        !TokenCursor.HasKind(token, WordKind.Adverb);
            _cursor.Consume();
        }
        return hasHead;
    }

    // An adverb inside a noun phrase only counts when it modifies the adjective after it ("nationally representative").
    private bool IsModifierAdverb(Token token) =>
        TokenCursor.HasKind(token, WordKind.Adverb) && _cursor.PeekNext() is { } next &&
        TokenCursor.HasKind(next, WordKind.Adjective);

    private VerbPhraseNode ParseVerbPhrase(Token? preVerb = null)
    {
        var start = _cursor.Position;
        Token verb;
        if (preVerb is null)
        {
            if (_cursor.Current is { } lead && IsPureAdverb(lead))
                _cursor.Consume();
            verb = _cursor.Consume();
        }
        else
        {
            verb = preVerb;
        }

        while (TokenCursor.IsAuxiliary(verb) && _cursor.Current is { } next)
        {
            if (TokenCursor.HasKind(next, WordKind.Verb) && !TokenCursor.IsPronounContraction(next))
            {
                verb = _cursor.Consume();
            }
            else if (TokenCursor.HasKind(next, WordKind.Adverb) && _cursor.PeekNext() is { } after &&
                     TokenCursor.HasKind(after, WordKind.Verb))
            {
                _cursor.Consume();
                verb = _cursor.Consume();
            }
            else
            {
                break;
            }
        }

        while (_cursor.Current is { } adverb && IsPureAdverb(adverb))
            _cursor.Consume();

        var consumed = _cursor.Position > start ? _cursor.TokensFrom(start) : [];
        if (preVerb is null)
            return new VerbPhraseNode(_cursor.LocationFrom(start), consumed);

        var verbTokens = new List<Token> { preVerb };
        verbTokens.AddRange(consumed);
        var first = preVerb.Location.Start;
        return new VerbPhraseNode(new Location(first, verbTokens[^1].Location.End - first), verbTokens);
    }

    private IReadOnlyList<PrepositionalPhraseNode>? ParsePrepositionalPhrases(bool stopAtVerb)
    {
        var phrases = new List<PrepositionalPhraseNode>();
        while (_cursor.Current is { } preposition && TokenCursor.HasKind(preposition, WordKind.Preposition) &&
               !TokenCursor.HasKind(preposition, WordKind.Determiner))
        {
            var phrase = ParsePrepositionalPhrase(stopAtVerb);
            if (phrase is null)
                return null;
            phrases.Add(phrase);
        }
        return phrases;
    }

    private PrepositionalPhraseNode? ParsePrepositionalPhrase(bool stopAtVerb)
    {
        var start = _cursor.Position;
        var preposition = _cursor.Consume();
        var obj = ParseNounPhrase(stopAtVerb);
        return obj is null ? null : new PrepositionalPhraseNode(_cursor.LocationFrom(start), preposition, obj);
    }

    private static bool IsDiscourseMarker(Token token) =>
        token.Text.ToLowerInvariant() is "no" or "yes" or "well" or "okay" or "ok" or "oh" or "now" or "anyway" or
            "um" or "uh" or "look" or "listen" or "right" or "sure" or "hey" or "hello" or "thanks" or "like";

    private static bool IsPureAdverb(Token token) =>
        TokenCursor.HasKind(token, WordKind.Adverb) && !TokenCursor.IsNominalHead(token) &&
        !TokenCursor.HasKind(token, WordKind.Verb) && !TokenCursor.HasKind(token, WordKind.Preposition) &&
        !TokenCursor.HasKind(token, WordKind.Adjective);

    private static bool IsSubordinator(Token token) =>
        token.Kind == TokenKind.Word && Subordinators.Contains(token.Text);

    private static bool IsConjunctionWord(Token token) =>
        token.Text.Equals("and", StringComparison.OrdinalIgnoreCase) ||
        token.Text.Equals("or", StringComparison.OrdinalIgnoreCase);

    private static bool IsListSeparator(Token token) =>
        TokenCursor.IsComma(token) || (TokenCursor.HasKind(token, WordKind.Conjunction) && IsConjunctionWord(token));

    private static bool IsClauseConjunction(Token token) =>
        TokenCursor.HasKind(token, WordKind.Conjunction) &&
        (token.Text.Equals("and", StringComparison.OrdinalIgnoreCase) ||
         token.Text.Equals("or", StringComparison.OrdinalIgnoreCase) ||
         token.Text.Equals("but", StringComparison.OrdinalIgnoreCase));
}
