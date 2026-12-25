namespace HIVE;

public sealed record SentenceParse(
    ClauseNode? Clause, IReadOnlyList<CoordinatedClauseNode> Coordinations, FragmentNode? Fragment = null,
    Location? UnparsedLocation = null)
{
    public InfinitiveNode? Infinitive { get; init; }
    public InterjectionNode? Interjection { get; init; }
    public PrepositionalPhraseNode? PrepositionalFragment { get; init; }
}

public sealed class SentenceParser(IReadOnlyList<Token> tokens)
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
    private FragmentNode? _fragment;

    public SentenceParse? Parse()
    {
        if (ParseInterjection() is { } interjection)
            return new SentenceParse(null, []) { Interjection = interjection };
        if (_cursor.Current is { } marker && marker.Text.Equals("to", StringComparison.OrdinalIgnoreCase) &&
            _cursor.PeekNext() is { } verb && TokenCursor.HasKind(verb, WordKind.Verb) &&
            !tokens.Any(TokenCursor.IsComma))
        {
            var infinitive = ParseInfinitive()!;
            var remainder = AtEnd() ? (Location?)null : new Location(infinitive.Location.End, tokens[^1].Location.End - infinitive.Location.End);
            return new SentenceParse(null, [], UnparsedLocation: remainder) { Infinitive = infinitive };
        }
        var checkpoint = _cursor.Save();
        var parsed = ParseClauseSentence();
        if (parsed is not null) return parsed;
        if (_tooDeep) return null;
        if (_fragment is not null) return new SentenceParse(null, [], _fragment);
        _cursor.Restore(checkpoint);
        if (ParsePrepositionalFragment() is { } phrase)
            return new SentenceParse(null, [], UnparsedLocation: HasTrailingDash()
                ? new Location(phrase.Location.End, tokens[^1].Location.End - phrase.Location.End) : null)
            {
                PrepositionalFragment = phrase
            };
        return null;
    }

    private PrepositionalPhraseNode? ParsePrepositionalFragment()
    {
        if (_cursor.Current is not { } preposition || !TokenCursor.HasKind(preposition, WordKind.Preposition) ||
            TokenCursor.HasKind(preposition, WordKind.Determiner))
            return null;
        var checkpoint = _cursor.Save();
        if (ParsePrepositionalPhrase(stopAtVerb: true) is { } phrase && AtEndOfPrepositionalFragment())
            return phrase;
        _cursor.Restore(checkpoint);
        if (ParsePrepositionalPhrase(stopAtVerb: false) is not { } gerundPhrase || !AtEndOfPrepositionalFragment())
            return null;
        var words = gerundPhrase.Object.Tokens.Where(token => token.Kind is TokenKind.Word or TokenKind.UnknownWord).ToArray();
        return words.Length == 2 && TokenCursor.HasKind(words[0], WordKind.Determiner) &&
            words[1].Text.EndsWith("ing", StringComparison.OrdinalIgnoreCase) && TokenCursor.HasKind(words[1], WordKind.Noun)
            ? gerundPhrase : null;
    }

    private InterjectionNode? ParseInterjection()
    {
        var checkpoint = _cursor.Save();
        var start = _cursor.Position;
        if (_cursor.Current is { } prefix && prefix.Text.ToLowerInvariant() is "yes" or "well" &&
            _cursor.PeekNext() is { } prefixComma && TokenCursor.IsComma(prefixComma) &&
            _cursor.PeekNext(2) is { } afterPrefix && afterPrefix.Text.ToLowerInvariant() is "good" or "excuse")
        {
            _cursor.Consume();
            _cursor.Consume();
        }
        if (_cursor.Current is { } first &&
            (first.Text.Equals("oh", StringComparison.OrdinalIgnoreCase) &&
             _cursor.PeekNext() is { } my && my.Text.Equals("my", StringComparison.OrdinalIgnoreCase) ||
             first.Text.Equals("good", StringComparison.OrdinalIgnoreCase) &&
             _cursor.PeekNext() is { } greeting && greeting.Text.ToLowerInvariant() is "morning" or "afternoon" or "evening" ||
             first.Text.Equals("excuse", StringComparison.OrdinalIgnoreCase) &&
             _cursor.PeekNext() is { } me && me.Text.Equals("me", StringComparison.OrdinalIgnoreCase)))
        {
            _cursor.Consume();
            _cursor.Consume();
            if (first.Text.Equals("oh", StringComparison.OrdinalIgnoreCase) && _cursor.Current is { } ending &&
                ending.Text.ToLowerInvariant() is "god" or "gosh" or "goodness")
                _cursor.Consume();
            var phrase = new InterjectionNode(_cursor.LocationFrom(start), _cursor.TokensFrom(start));
            if (AtEnd() && !HasTrailingDash()) return phrase;
            _cursor.Restore(checkpoint);
        }
        else
            _cursor.Restore(checkpoint);
        var count = 0;
        while (_cursor.Current is { } token && IsInterjection(token) && count < 3)
        {
            _cursor.Consume();
            count++;
            if (_cursor.Current is { } comma && TokenCursor.IsComma(comma) &&
                _cursor.PeekNext() is { } next && IsInterjection(next))
                _cursor.Consume();
        }
        if (count > 0)
        {
            var result = new InterjectionNode(_cursor.LocationFrom(start), _cursor.TokensFrom(start));
            if (AtEnd() && !HasTrailingDash()) return result;
        }
        _cursor.Restore(checkpoint);
        return null;
    }

    private static bool IsInterjection(Token token) =>
        token.Kind is TokenKind.Word or TokenKind.UnknownWord &&
        token.Text.ToLowerInvariant() is "oh" or "yeah" or "uh" or "um" or "hmm" or "ouch" or "wow" or
            "yes" or "no" or "yep" or "nope" or "hey" or "hello" or "goodbye" or "thanks" or "well";

    private bool HasTrailingDash()
    {
        var last = tokens.LastOrDefault(token => token.Kind is not (TokenKind.Whitespace or TokenKind.Formatting) &&
            !TokenCursor.IsClosingPunctuation(token));
        return last is not null && IsDash(last);
    }

    private bool AtEndOfPrepositionalFragment()
    {
        if (HasTrailingDash() && _cursor.Current is { } token && IsDash(token))
            _cursor.Consume();
        return AtEnd();
    }

    private static bool IsDash(Token token) => token.Text is "\u2013" or "\u2014" ||
        token.Text.Length > 0 && token.Text.All(character => character == '-');

    private SentenceParse? ParseClauseSentence()
    {
        var clause = ParseClause();
        if (clause is null || _tooDeep)
            return null;

        if (_cursor.Current is { } comma && TokenCursor.IsComma(comma) &&
            LooksLikeCommaSeparatedClause() && IsAbsoluteLeadIn(clause))
        {
            _cursor.Consume();
            var main = ParseClause();
            if (main is null)
                return null;
            var leadInTokens = tokens.Where(token => token.Location.Start >= clause.Location.Start &&
                token.Location.End <= clause.Location.End).ToArray();
            clause = main with
            {
                Location = new Location(clause.Location.Start, main.Location.End - clause.Location.Start),
                LeadIns = new[] { new AdverbialNode(clause.Location, leadInTokens, null) }.Concat(main.LeadIns).ToArray()
            };
        }

        var coordinations = new List<CoordinatedClauseNode>();
        var parsedEnd = clause.Location.End;
        while (_cursor.Current is { } conjunction &&
               (IsClauseConjunction(conjunction) || TokenCursor.IsComma(conjunction) && LooksLikeCommaSeparatedClause()))
        {
            if (LooksLikeTrailingAdjectiveNoun()) break;
            _cursor.Consume();
            var next = ParseClause();
            if (next is null)
                return _tooDeep ? null : new SentenceParse(clause, coordinations, UnparsedLocation:
                    new Location(parsedEnd, tokens[^1].Location.End - parsedEnd));
            coordinations.Add(new CoordinatedClauseNode(conjunction, next));
            parsedEnd = next.Location.End;
        }

        return AtEnd() ? new SentenceParse(clause, coordinations.ToArray()) :
            new SentenceParse(clause, coordinations.ToArray(), UnparsedLocation:
                new Location(parsedEnd, tokens[^1].Location.End - parsedEnd));
    }

    private FragmentNode? FinishFragment(int start, NounPhraseNode subject)
    {
        var appositions = new List<NounPhraseNode>();
        while (_cursor.Current is { } comma && TokenCursor.IsComma(comma) &&
               _cursor.PeekNext() is { } next && (TokenCursor.IsNominal(next) || next.Kind == TokenKind.UnknownWord))
        {
            _cursor.Consume();
            if (ParseNounPhrase(stopAtVerb: false, allowUnknownHead: true) is not { } apposition)
                break;
            appositions.Add(apposition);
        }
        var head = subject with
        {
            Location = new Location(subject.Tokens[0].Location.Start,
                subject.Tokens[^1].Location.End - subject.Tokens[0].Location.Start),
            Modifiers = []
        };
        var fragment = new FragmentNode(_cursor.LocationFrom(start), head)
        {
            Modifiers = subject.Modifiers,
            Appositions = appositions
        };
        return AtEnd() ? fragment : null;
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
                _cursor.PeekNext() is { } next && TokenCursor.IsNominal(next) &&
                tokens.LastOrDefault(token => token.Kind != TokenKind.Whitespace)?.Text == "?")
                return ParseInvertedClause(start, leadIns, first, depth);
            if (depth == 0 && TokenCursor.HasKind(first, WordKind.Verb) && !TokenCursor.IsNominalHead(first))
                return ParsePredicate(start, leadIns, new NounPhraseNode(new Location(first.Location.Start, 0), []), depth);
        }

        var subject = ParseSubject(allowUnknownHead: depth == 0 && leadIns.Count == 0 && IsStandaloneUnknownRun(),
            allowNominalBeforeAuxiliary: depth == 0 && _cursor.Current is { } subjectStart && !IsSubordinator(subjectStart));
        if (subject is not null)
        {
            var subjectSubordinates = new List<SubordinateClauseNode>();
            if (HasBoundedSubjectRelative())
            {
                _cursor.Consume();
                if (TryParseSubordinate(depth) is { } relative && _cursor.Current is { } comma && TokenCursor.IsComma(comma))
                {
                    subjectSubordinates.Add(relative);
                    _cursor.Consume();
                }
            }
            if (ParsePredicate(start, leadIns, subject, depth) is { } clause)
            {
                if (leadIns.Count == 0 && subject.Tokens.FirstOrDefault() is { } marker &&
                    IsSubordinator(marker) && clause.Verb.Head is { } ambiguous &&
                    TokenCursor.IsNominalHead(ambiguous) && _cursor.Current is { } auxiliary &&
                    TokenCursor.IsAuxiliary(auxiliary))
                    return null;
                return clause with { SubjectSubordinates = subjectSubordinates };
            }
        }
        if (depth == 0 && leadIns.Count == 0 && subject is not null && subject.Tokens.Count > 0)
        {
            _fragment = FinishFragment(start, subject);
            return null;
        }

        return null;
    }

    // Questions such as "Did I give him some?" put the auxiliary before the subject.
    private ClauseNode? ParseInvertedClause(int start, IReadOnlyList<AdverbialNode> leadIns, Token auxiliary, int depth)
    {
        _cursor.Consume();
        var subject = ParseSubject();
        return subject is null ? null : ParsePredicate(start, leadIns, subject, depth, auxiliary);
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
            var tokenStart = _cursor.Position;
            if (token.Kind == TokenKind.UnknownWord && token.Text.EndsWith("ed", StringComparison.OrdinalIgnoreCase) &&
                verb.Head is { } auxiliary && TokenCursor.IsAuxiliary(auxiliary))
                break;
            if (TokenCursor.IsComma(token))
            {
                // A nested clause ends at a comma so the enclosing clause can continue.
                if (depth > 0 || LooksLikeCommaSeparatedClause())
                    break;
                _cursor.Consume();
                continue;
            }

            if (token.Text.Equals("because", StringComparison.OrdinalIgnoreCase) &&
                _cursor.PeekNext() is { } nextPreposition && nextPreposition.Text.Equals("of", StringComparison.OrdinalIgnoreCase) &&
                PreviewNounPhrase(2, stopAtVerb: false, out _, allowUnknownHead: true))
            {
                _cursor.Consume();
                var phrase = ParsePrepositionalPhrase(stopAtVerb: false)!;
                modifiers.Add(phrase with
                {
                    Location = new Location(token.Location.Start, phrase.Location.End - token.Location.Start),
                    LeadingMarker = token
                });
                continue;
            }

            if (IsSubordinator(token) && CanStartSubordinate())
            {
                if (TryParseSubordinate(depth) is { } subordinate)
                {
                    subordinates.Add(subordinate);
                    continue;
                }
                break;
            }

            if (IsClauseConjunction(token))
            {
                if (infinitives.Count > 0 && _cursor.PeekNext() is { } infinitiveMarker &&
                    infinitiveMarker.Text.Equals("to", StringComparison.OrdinalIgnoreCase) &&
                    _cursor.PeekNext(2) is { } infinitiveHead && TokenCursor.HasKind(infinitiveHead, WordKind.Verb))
                {
                    _cursor.Consume();
                    var coordinatedInfinitive = ParseInfinitive()!;
                    infinitives.Add(coordinatedInfinitive with
                    {
                        Location = new Location(token.Location.Start, coordinatedInfinitive.Location.End - token.Location.Start),
                        Conjunction = token
                    });
                    continue;
                }
                if (_cursor.PeekNext() is { } preposition &&
                    TokenCursor.HasKind(preposition, WordKind.Preposition) &&
                    !TokenCursor.HasKind(preposition, WordKind.Determiner) &&
                    !(preposition.Text.Equals("to", StringComparison.OrdinalIgnoreCase) &&
                      _cursor.PeekNext(2) is { } infinitiveVerb && TokenCursor.HasKind(infinitiveVerb, WordKind.Verb)))
                {
                    if (PreviewNounPhrase(2, stopAtVerb: true, out var afterLeadIn) &&
                        LookAhead(afterLeadIn) is { } predicate && TokenCursor.HasKind(predicate, WordKind.Verb) &&
                        !TokenCursor.IsNominalHead(predicate))
                    {
                        _cursor.Consume();
                        var phraseStart = _cursor.Position;
                        var leadIn = ParsePrepositionalPhrase(stopAtVerb: true)!;
                        var adverbial = new AdverbialNode(leadIn.Location, _cursor.TokensFrom(phraseStart), leadIn);
                        if (ParsePredicate(phraseStart, [adverbial], subject, depth) is { } coordinatedPredicate)
                        {
                            coordinations.Add(new CoordinatedClauseNode(token, coordinatedPredicate));
                            continue;
                        }
                        break;
                    }
                    if (modifiers.Count > 0 && PreviewNounPhrase(2, stopAtVerb: false, out _, allowUnknownHead: true))
                    {
                        _cursor.Consume();
                        var coordinatedModifier = ParsePrepositionalPhrase(stopAtVerb: false)!;
                        modifiers.Add(coordinatedModifier with
                        {
                            Location = new Location(token.Location.Start, coordinatedModifier.Location.End - token.Location.Start),
                            Conjunction = token
                        });
                        continue;
                    }
                }
                if (_cursor.PeekNext() is { } next && TokenCursor.HasKind(next, WordKind.Verb) &&
                    (!TokenCursor.IsNominalHead(next) || TokenCursor.IsAuxiliary(next)))
                {
                    _cursor.Consume();
                    var predicate = ParsePredicate(_cursor.Position, [], subject, depth);
                    if (predicate is not null)
                    {
                        coordinations.Add(new CoordinatedClauseNode(token, predicate));
                        continue;
                    }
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
            }

            if (TokenCursor.HasKind(token, WordKind.Preposition) && !TokenCursor.HasKind(token, WordKind.Determiner))
            {
                if (ParsePrepositionalPhrase(stopAtVerb: false) is { } phrase)
                {
                    modifiers.Add(phrase);
                    continue;
                }
                // Relative and question clauses may strand a preposition ("the topic they asked about").
                if (depth > 0 && (_cursor.PeekNext() is not { } after || TokenCursor.IsClosingPunctuation(after) ||
                                  TokenCursor.IsPause(after)))
                {
                    _cursor.Consume();
                    adjuncts.Add(new AdverbialNode(_cursor.LocationFrom(tokenStart), _cursor.TokensFrom(tokenStart), null));
                    continue;
                }
            }
            if (IsTerminalLocativeAdverb(0))
            {
                _cursor.Consume();
                adjuncts.Add(new AdverbialNode(_cursor.LocationFrom(tokenStart), _cursor.TokensFrom(tokenStart), null));
                continue;
            }
            if (obj is null && infinitives.Count == 0 && ParseTerminalParticle() is { } particle)
            {
                adjuncts.Add(particle);
                continue;
            }
            if (token.Text.Equals("in", StringComparison.OrdinalIgnoreCase) &&
                _cursor.PeekNext() is { } following && following.Text.Equals("for", StringComparison.OrdinalIgnoreCase) &&
                PreviewNounPhrase(2, stopAtVerb: false, out _, allowUnknownHead: true))
            {
                _cursor.Consume();
                adjuncts.Add(new AdverbialNode(_cursor.LocationFrom(tokenStart), _cursor.TokensFrom(tokenStart), null));
                continue;
            }
            {
                if (ParseNounPhrase(stopAtVerb: false, allowUnknownHead: true) is { } phrase)
                {
                    if (obj is null && modifiers.Count == 0 && infinitives.Count == 0)
                        obj = phrase;
                    else
                        complements.Add(phrase);
                    continue;
                }
            }

              if ((!TokenCursor.HasKind(token, WordKind.Preposition) ||
                  verb.Head is { } linking && linking.Words.Any(word => word.Kind == WordKind.Verb && word.Lemma == "be") &&
                  TokenCursor.HasKind(token, WordKind.Adjective) && (_cursor.PeekNext() is not { } afterModifier ||
                     TokenCursor.IsClosingPunctuation(afterModifier) || TokenCursor.IsPause(afterModifier))) &&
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

    private bool LooksLikeCommaSeparatedClause() =>
        _cursor.PeekNext() is { } next && (TokenCursor.IsPronounContraction(next) ||
            PreviewNounPhrase(1, stopAtVerb: true, out var after) &&
            LookAhead(after) is { } predicate && TokenCursor.HasKind(predicate, WordKind.Verb));

    private static bool IsAbsoluteLeadIn(ClauseNode clause) =>
        clause.LeadIns.Count == 0 && clause.Object is null && clause.Modifiers.Count == 0 &&
        clause.Verb.Tokens.Count == 1 && clause.Verb.Head is { } verb &&
        verb.Text.EndsWith("ing", StringComparison.OrdinalIgnoreCase) &&
        verb.Words.Any(word => word.Kind == WordKind.Verb &&
            !word.Lemma.Equals(verb.Text, StringComparison.OrdinalIgnoreCase));

    private bool LooksLikeTrailingAdjectiveNoun()
    {
        var adjective = _cursor.PeekNext();
        var noun = _cursor.PeekNext(2);
        var after = _cursor.PeekNext(3);
        return adjective is not null && TokenCursor.HasKind(adjective, WordKind.Adjective) &&
            noun is not null && TokenCursor.HasKind(noun, WordKind.Noun) &&
            (after is null || TokenCursor.IsClosingPunctuation(after) || TokenCursor.IsPause(after));
    }

    private bool HasBoundedSubjectRelative()
    {
        if (_cursor.Current is not { } comma || !TokenCursor.IsComma(comma) ||
            _cursor.PeekNext() is not { } marker || !RelativePronouns.Contains(marker.Text) ||
            _cursor.PeekNext(2) is not { } predicate || !TokenCursor.HasKind(predicate, WordKind.Verb)) return false;
        for (var offset = 3; offset <= 128 && _cursor.PeekNext(offset) is { } token; offset++)
        {
            if (TokenCursor.IsClosingPunctuation(token)) return false;
            if (!TokenCursor.IsComma(token)) continue;
            var after = _cursor.PeekNext(offset + 1);
            return after is not null && (TokenCursor.HasKind(after, WordKind.Verb) ||
                IsPureAdverb(after) && _cursor.PeekNext(offset + 2) is { } verb && TokenCursor.HasKind(verb, WordKind.Verb));
        }
        return false;
    }

    private bool CanStartSubordinate()
    {
        if (_cursor.Current is not { } marker) return false;
        if (IsReducedAdverbial(marker, _cursor.PeekNext())) return true;
        if (RelativePronouns.Contains(marker.Text) && _cursor.PeekNext() is { } verb && TokenCursor.HasKind(verb, WordKind.Verb))
            return true;
        return PreviewNounPhrase(1, stopAtVerb: true, out var afterSubject) &&
            LookAhead(afterSubject) is { } predicate && TokenCursor.HasKind(predicate, WordKind.Verb);
    }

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
        var sharesSubject = IsReducedAdverbial(conjunction, _cursor.Current);
        if (sharesSubject && _cursor.Current is { } reducedVerb)
        {
            var subject = new NounPhraseNode(new Location(reducedVerb.Location.Start, 0), []);
            nested = ParsePredicate(_cursor.Position, [], subject, depth + 1);
        }
        else if (RelativePronouns.Contains(conjunction.Text) && _cursor.Current is { } verb &&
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
            : new SubordinateClauseNode(conjunction, nested)
            {
                Type = sharesSubject ? SubordinationType.Adverbial : ClassifySubordinate(conjunction, markerIsSubject),
                SharesSubject = sharesSubject
            };
    }

    private static bool IsReducedAdverbial(Token marker, Token? verb) =>
        marker.Text.ToLowerInvariant() is "while" or "when" && verb is not null &&
        verb.Text.EndsWith("ing", StringComparison.OrdinalIgnoreCase) && TokenCursor.HasKind(verb, WordKind.Verb);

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
        var objectControlledHelp = verb.Head is { } help &&
            help.Words.Any(word => word.Kind == WordKind.Verb && word.Lemma == "help") &&
            _cursor.Current is { } controller && controller.Text.ToLowerInvariant() is
                "me" or "you" or "him" or "her" or "it" or "us" or "them" &&
            _cursor.PeekNext() is { } bareVerb && IsBareInfinitiveVerb(bareVerb);
        if (objectControlledHelp)
            obj = ParseNounPhrase(stopAtVerb: true, allowUnknownHead: true);
        else if (_cursor.Current is { } token && (TokenCursor.IsNominal(token) || token.Kind == TokenKind.UnknownWord) && !TokenCursor.IsNominalBoundary(token))
            obj = ParseNounPhrase(stopAtVerb: false, allowUnknownHead: true);

        BareInfinitiveNode? bare = null;
        if (objectControlledHelp && obj is not null && _cursor.Current is { } next && IsBareInfinitiveVerb(next))
        {
            var bareStart = _cursor.Position;
            var bareAction = ParseVerbPhrase();
            var (bareObject, bareModifiers, bareAdjuncts) = ParseInfinitiveArguments();
            bare = new BareInfinitiveNode(_cursor.LocationFrom(bareStart), bareAction, bareObject)
            {
                Modifiers = bareModifiers,
                Adjuncts = bareAdjuncts
            };
        }

        var (_, modifiers, adjuncts) = ParseInfinitiveArguments(parseObject: false, allowParticle: obj is null && bare is null);
        return new InfinitiveNode(_cursor.LocationFrom(start), marker, verb, obj)
        {
            Modifiers = modifiers,
            Adjuncts = adjuncts,
            BareComplement = bare
        };
    }

    private static bool IsBareInfinitiveVerb(Token token) =>
        token.Words.Any(word => word.Kind == WordKind.Verb && word.Lemma.Equals(token.Text, StringComparison.OrdinalIgnoreCase));

    private (NounPhraseNode? Object, IReadOnlyList<PrepositionalPhraseNode> Modifiers, IReadOnlyList<AdverbialNode> Adjuncts)
        ParseInfinitiveArguments(bool parseObject = true, bool allowParticle = true)
    {
        NounPhraseNode? obj = null;
        if (parseObject && _cursor.Current is { } token &&
            (TokenCursor.IsNominal(token) || token.Kind == TokenKind.UnknownWord) && !TokenCursor.IsNominalBoundary(token))
            obj = ParseNounPhrase(stopAtVerb: false, allowUnknownHead: true);
        var modifiers = new List<PrepositionalPhraseNode>();
        while (_cursor.Current is { } preposition && TokenCursor.HasKind(preposition, WordKind.Preposition) &&
               !TokenCursor.HasKind(preposition, WordKind.Determiner))
        {
            if (ParsePrepositionalPhrase(stopAtVerb: false) is not { } phrase)
                break;
            modifiers.Add(phrase);
        }
        var particle = allowParticle && obj is null ? ParseTerminalParticle() : null;
        return (obj, modifiers, particle is null ? [] : [particle]);
    }

    // Leading adverbs ("Indeed,"), conjunctions ("And"), subordinate clauses ("When it rained,")
    // and prepositional phrases ("In many respects,").
    private IReadOnlyList<AdverbialNode> ParseLeadIns(int depth)
    {
        var leadIns = new List<AdverbialNode>();
        while (_cursor.Current is { } token && _steps++ <= MaxSteps)
        {
            var start = _cursor.Position;
            var checkpoint = _cursor.Save();
            AdverbialNode? leadIn = null;
            var commaRequired = true;
            var commaAdverb = TokenCursor.HasKind(token, WordKind.Adverb) &&
                !TokenCursor.HasKind(token, WordKind.Noun) && !TokenCursor.HasKind(token, WordKind.Verb) &&
                !TokenCursor.HasKind(token, WordKind.Determiner) && !TokenCursor.HasKind(token, WordKind.Preposition) &&
                _cursor.PeekNext() is { } adverbComma && TokenCursor.IsComma(adverbComma);
            if (token.Text.Equals("to", StringComparison.OrdinalIgnoreCase) &&
                _cursor.PeekNext() is { } infinitiveVerb && IsBareInfinitiveVerb(infinitiveVerb) && HasCommaAhead())
            {
                var infinitive = ParseInfinitive();
                if (infinitive is not null)
                    leadIn = new AdverbialNode(infinitive.Location, _cursor.TokensFrom(start), null)
                    {
                        Infinitive = infinitive
                    };
            }
            else if (IsPureAdverb(token) || commaAdverb || IsDiscourseMarker(token) || IsSubjectFocusLeadIn(token) ||
                (TokenCursor.HasKind(token, WordKind.Conjunction) && !IsSubordinator(token) &&
                 token.Text.ToLowerInvariant() is "and" or "but" or "or" or "so" or "yet"))
            {
                commaRequired = commaAdverb || IsDiscourseMarker(token) && !IsPureAdverb(token) &&
                                !token.Text.ToLowerInvariant().Equals("oh") &&
                                token.Text.ToLowerInvariant() is not ("well" or "um" or "uh" or "okay" or "ok" or "hey");
                if (commaRequired && !(_cursor.PeekNext() is { } followingComma && TokenCursor.IsComma(followingComma))) break;
                _cursor.Consume();
                leadIn = new AdverbialNode(_cursor.LocationFrom(start), _cursor.TokensFrom(start), null);
            }
            else if (IsSubordinator(token) && CanStartSubordinate() && HasCommaAhead())
            {
                if (TryParseSubordinate(depth) is { } subordinate)
                    leadIn = new AdverbialNode(subordinate.Location, _cursor.TokensFrom(start), null)
                    {
                        Clause = subordinate
                    };
            }
            else if (TokenCursor.IsNominalBoundary(token) && !TokenCursor.HasKind(token, WordKind.Conjunction))
            {
                if (!PreviewNounPhrase(1, stopAtVerb: false, out var after, allowUnknownHead: true) ||
                    !(LookAhead(after) is { } phraseComma && TokenCursor.IsComma(phraseComma))) break;
                var phrase = ParsePrepositionalPhrase(stopAtVerb: false);
                if (phrase is not null)
                    leadIn = new AdverbialNode(phrase.Location, _cursor.TokensFrom(start), phrase);
            }

            if (leadIn is not null && _cursor.Current is { } comma && TokenCursor.IsComma(comma))
                _cursor.Consume();
            else if (leadIn is null || commaRequired)
            {
                _cursor.Restore(checkpoint);
                break;
            }
            leadIns.Add(leadIn);
        }
        return leadIns;
    }

    private bool IsSubjectFocusLeadIn(Token token) =>
        token.Text.ToLowerInvariant() is "only" or "even" or "just" &&
        PreviewNounPhrase(1, stopAtVerb: true, out var after) &&
        LookAhead(after) is { } predicate && TokenCursor.HasKind(predicate, WordKind.Verb);

    private bool HasCommaAhead()
    {
        for (var offset = 1; offset <= MaxSteps && LookAhead(offset) is { } token; offset++)
        {
            if (TokenCursor.IsComma(token)) return true;
            if (TokenCursor.IsClosingPunctuation(token)) return false;
        }
        return false;
    }

    private NounPhraseNode? ParseSubject(bool allowUnknownHead = false, bool allowNominalBeforeAuxiliary = false)
    {
        var start = _cursor.Position;
        var core = ParseNounPhrase(stopAtVerb: true, allowUnknownHead, allowNominalBeforeAuxiliary);
        if (core is null)
            return null;

        var modifiers = ParsePrepositionalPhrases(stopAtVerb: true);
        return modifiers is null
            ? null
            : core with { Location = _cursor.LocationFrom(start), Modifiers = modifiers };
    }

    private NounPhraseNode? ParseNounPhrase(bool stopAtVerb, bool allowUnknownHead = false, bool allowNominalBeforeAuxiliary = false)
    {
        var start = _cursor.Position;
        if (!PreviewNounPhrase(0, stopAtVerb, out _, allowUnknownHead, allowNominalBeforeAuxiliary))
            return null;
        ConsumeNounPhrase(stopAtVerb, allowUnknownHead, allowNominalBeforeAuxiliary);
        var sawCommaListItem = false;

        // Lists and coordinated nouns ("discrimination and biases", "money, violence, and simplicity") stay in one phrase,
        // unless the extension is followed by a verb that more likely starts the next clause.
        while (_cursor.Current is { } separator && IsListSeparator(separator))
        {
            var viaComma = TokenCursor.IsComma(separator);
            var hadConjunction = viaComma && _cursor.PeekNext() is { } conjunction && IsConjunctionWord(conjunction);
            var offset = hadConjunction ? 2 : 1;
            if (!PreviewNounPhrase(offset, stopAtVerb, out var after, allowUnknownHead, allowNominalBeforeAuxiliary) ||
                (!stopAtVerb && LookAhead(after) is { } verb && TokenCursor.HasKind(verb, WordKind.Verb)) ||
                (viaComma && !hadConjunction && !(LookAhead(after) is { } next && IsListSeparator(next)) &&
                    !(sawCommaListItem && (LookAhead(after) is null || TokenCursor.IsClosingPunctuation(LookAhead(after)!)))))
                break;
            _cursor.Consume();
            if (hadConjunction) _cursor.Consume();
            ConsumeNounPhrase(stopAtVerb, allowUnknownHead, allowNominalBeforeAuxiliary);
            if (viaComma && !hadConjunction) sawCommaListItem = true;
        }

        return NounPhraseAnalyzer.Analyze(new NounPhraseNode(_cursor.LocationFrom(start), _cursor.TokensFrom(start)));
    }

    private Token? LookAhead(int offset) => offset == 0 ? _cursor.Current : _cursor.PeekNext(offset);

    private bool PreviewNounPhrase(int offset, bool stopAtVerb, out int end, bool allowUnknownHead = false,
        bool allowNominalBeforeAuxiliary = false)
    {
        var hasHead = false;
        var afterNoun = false;
        var hasDeterminer = false;
        while (LookAhead(offset) is { } token)
        {
            if (hasHead && IsTerminalLocativeAdverb(offset)) break;
            if (!hasHead && TokenCursor.IsComma(token) && LookAhead(offset + 1) is { } next &&
                TokenCursor.HasKind(next, WordKind.Adjective))
            {
                offset++;
                continue;
            }
            if (TokenCursor.IsPronounContraction(token) ||
                hasHead && RelativePronouns.Contains(token.Text) && LookAhead(offset + 1) is { } relativeVerb &&
                    TokenCursor.HasKind(relativeVerb, WordKind.Verb) ||
                afterNoun && TokenCursor.HasKind(token, WordKind.Determiner) && !TokenCursor.HasKind(token, WordKind.Adjective) &&
                    !TokenCursor.HasKind(token, WordKind.Preposition) ||
                stopAtVerb && hasHead && TokenCursor.HasKind(token, WordKind.Verb) &&
                    !(allowNominalBeforeAuxiliary && IsNominalBeforeAuxiliary(offset)) ||
                TokenCursor.IsNominalBoundary(token))
                break;
            var modifierAdverb = TokenCursor.HasKind(token, WordKind.Adverb) && LookAhead(offset + 1) is { } adjective &&
                TokenCursor.HasKind(adjective, WordKind.Adjective);
            var subjectRun = stopAtVerb && UnknownRunBeforeVerb(offset);
            var participle = !hasHead && IsPrenominalParticiple(offset, hasDeterminer, stopAtVerb);
            var inferred = (!hasHead || allowUnknownHead || subjectRun) &&
                CanInferUnknownNominal(token, hasDeterminer || allowUnknownHead || subjectRun, stopAtVerb, LookAhead(offset + 1));
            if (!TokenCursor.IsNominal(token) && !modifierAdverb && !inferred && !participle) break;
            hasHead |= IsNounPhraseHead(token) && !IsPrenominalAdjective(offset, stopAtVerb) &&
                !IsPrenominalDeterminer(offset, stopAtVerb) && !participle || inferred;
            hasDeterminer |= TokenCursor.HasKind(token, WordKind.Determiner);
            afterNoun = (TokenCursor.HasKind(token, WordKind.Noun) || TokenCursor.HasKind(token, WordKind.Pronoun)) &&
                        !TokenCursor.HasKind(token, WordKind.Determiner) && !TokenCursor.HasKind(token, WordKind.Verb) &&
                        !TokenCursor.HasKind(token, WordKind.Adverb);
            offset++;
        }
        end = offset;
        return hasHead;
    }

    private bool ConsumeNounPhrase(bool stopAtVerb, bool allowUnknownHead, bool allowNominalBeforeAuxiliary)
    {
        var hasHead = false;
        var afterNoun = false;
        var hasDeterminer = false;
        while (_cursor.Current is { } token)
        {
            if (hasHead && IsTerminalLocativeAdverb(0)) break;
            if (!hasHead && TokenCursor.IsComma(token) && _cursor.PeekNext() is { } next &&
                TokenCursor.HasKind(next, WordKind.Adjective))
            {
                _cursor.Consume();
                continue;
            }

            if (TokenCursor.IsPronounContraction(token))
                break;

            if (hasHead && RelativePronouns.Contains(token.Text) && _cursor.PeekNext() is { } relativeVerb &&
                TokenCursor.HasKind(relativeVerb, WordKind.Verb))
                break;

            // A determiner right after a noun starts the next noun phrase ("gave [the manager] [a report]").
            if (afterNoun && TokenCursor.HasKind(token, WordKind.Determiner) && !TokenCursor.HasKind(token, WordKind.Adjective) &&
                !TokenCursor.HasKind(token, WordKind.Preposition))
                break;

            var subjectRun = stopAtVerb && UnknownRunBeforeVerb(0);
            var participle = !hasHead && IsPrenominalParticiple(0, hasDeterminer, stopAtVerb);
            var inferred = (!hasHead || allowUnknownHead || subjectRun) &&
                CanInferUnknownNominal(token, hasDeterminer || allowUnknownHead || subjectRun, stopAtVerb, _cursor.PeekNext());
            if ((stopAtVerb && hasHead && TokenCursor.HasKind(token, WordKind.Verb) &&
                 !(allowNominalBeforeAuxiliary && IsNominalBeforeAuxiliary(0))) ||
                TokenCursor.IsNominalBoundary(token) || !(TokenCursor.IsNominal(token) || IsModifierAdverb(token) || inferred || participle))
                break;
            hasHead |= IsNounPhraseHead(token) && !IsPrenominalAdjective(0, stopAtVerb) &&
                !IsPrenominalDeterminer(0, stopAtVerb) && !participle || inferred;
            hasDeterminer |= TokenCursor.HasKind(token, WordKind.Determiner);
            afterNoun = (TokenCursor.HasKind(token, WordKind.Noun) || TokenCursor.HasKind(token, WordKind.Pronoun)) &&
                        !TokenCursor.HasKind(token, WordKind.Determiner) && !TokenCursor.HasKind(token, WordKind.Verb) &&
                        !TokenCursor.HasKind(token, WordKind.Adverb);
            _cursor.Consume();
        }
        return hasHead;
    }

    private bool IsNominalBeforeAuxiliary(int offset) =>
        LookAhead(offset) is { } noun && TokenCursor.HasKind(noun, WordKind.Noun) &&
        LookAhead(offset + 1) is { } auxiliary &&
        auxiliary.Words.Any(word => word.Kind == WordKind.Verb && word.Lemma == "be") &&
        !(LookAhead(offset + 2) is { } verb && TokenCursor.HasKind(verb, WordKind.Verb) &&
          LookAhead(offset + 3) is { } adjective && TokenCursor.HasKind(adjective, WordKind.Adjective));

    private bool IsPrenominalParticiple(int offset, bool hasDeterminer, bool stopAtVerb) =>
        stopAtVerb && hasDeterminer && LookAhead(offset) is { } participle &&
        TokenCursor.HasKind(participle, WordKind.Verb) &&
        (participle.Text.EndsWith("ing", StringComparison.OrdinalIgnoreCase) ||
         participle.Text.EndsWith("ed", StringComparison.OrdinalIgnoreCase)) &&
        LookAhead(offset + 1) is { } noun && TokenCursor.HasKind(noun, WordKind.Noun) &&
        LookAhead(offset + 2) is { } predicate && TokenCursor.HasKind(predicate, WordKind.Verb);

    private static bool CanInferUnknownNominal(Token token, bool hasDeterminer, bool stopAtVerb, Token? next) =>
        token.Kind == TokenKind.UnknownWord && !TokenCursor.IsPronounContraction(token) &&
        !TokenCursor.IsNegatedAuxiliary(token) && !Subordinators.Contains(token.Text) && !IsDiscourseMarker(token) &&
        (hasDeterminer || stopAtVerb && next is not null && TokenCursor.HasKind(next, WordKind.Verb));

    private bool UnknownRunBeforeVerb(int offset)
    {
        for (var count = 0; count < 4; count++, offset++)
        {
            var token = LookAhead(offset);
            if (token is null || token.Kind != TokenKind.UnknownWord ||
                !CanInferUnknownNominal(token, true, false, null)) return false;
            if (LookAhead(offset + 1) is { } next && TokenCursor.HasKind(next, WordKind.Verb)) return true;
        }
        return false;
    }

    private bool IsStandaloneUnknownRun()
    {
        for (var offset = 0; offset < 4; offset++)
        {
            var token = LookAhead(offset);
            if (token is null || token.Kind != TokenKind.UnknownWord || !CanInferUnknownNominal(token, true, false, null)) return false;
            var next = LookAhead(offset + 1);
            if (next is null || TokenCursor.IsClosingPunctuation(next) || TokenCursor.IsPause(next)) return true;
        }
        return false;
    }

    // An adverb inside a noun phrase only counts when it modifies the adjective after it ("nationally representative").
    private bool IsModifierAdverb(Token token) =>
        TokenCursor.HasKind(token, WordKind.Adverb) && _cursor.PeekNext() is { } next &&
        TokenCursor.HasKind(next, WordKind.Adjective);

    private bool IsPrenominalAdjective(int offset, bool stopAtVerb) =>
        stopAtVerb && LookAhead(offset) is { } adjective && TokenCursor.HasKind(adjective, WordKind.Adjective) &&
        !TokenCursor.HasKind(adjective, WordKind.Pronoun) &&
        LookAhead(offset + 1) is { } noun && TokenCursor.HasKind(noun, WordKind.Noun) &&
        LookAhead(offset + 2) is { } verb && TokenCursor.HasKind(verb, WordKind.Verb) &&
        (!TokenCursor.IsNominalHead(verb) ||
         noun.Words.Where(word => word.Kind == WordKind.Noun).Max(word => word.Entry?.Synsets.Count ?? 0) >
         noun.Words.Where(word => word.Kind == WordKind.Verb).Select(word => word.Entry?.Synsets.Count ?? 0).DefaultIfEmpty().Max());

    private bool IsPrenominalDeterminer(int offset, bool stopAtVerb) =>
        stopAtVerb && LookAhead(offset) is { } determiner && TokenCursor.HasKind(determiner, WordKind.Determiner) &&
        LookAhead(offset + 1) is { } noun && TokenCursor.HasKind(noun, WordKind.Noun) &&
        LookAhead(offset + 2) is { } verb && TokenCursor.HasKind(verb, WordKind.Verb);

    private bool IsTerminalLocativeAdverb(int offset) =>
        LookAhead(offset) is { } token && token.Text.ToLowerInvariant() is "here" or "there" or "elsewhere" or "outside" or "inside" &&
        (LookAhead(offset + 1) is not { } next || TokenCursor.IsClosingPunctuation(next) || TokenCursor.IsPause(next));

    private bool IsTerminalParticle()
    {
        if (_cursor.Current is not { } token ||
            token.Text.ToLowerInvariant() is not ("over" or "on" or "off" or "up" or "down" or "out" or "away" or "back" or "around"))
            return false;
        var after = 1;
        if (LookAhead(after) is { } conjunction && conjunction.Text.Equals("and", StringComparison.OrdinalIgnoreCase) &&
            LookAhead(after + 1) is { } repeated && repeated.Text.Equals(token.Text, StringComparison.OrdinalIgnoreCase))
            after += 2;
        return LookAhead(after) is not { } next || TokenCursor.IsClosingPunctuation(next);
    }

    private AdverbialNode? ParseTerminalParticle()
    {
        if (!IsTerminalParticle()) return null;
        var start = _cursor.Position;
        _cursor.Consume();
        if (_cursor.Current is { } conjunction && conjunction.Text.Equals("and", StringComparison.OrdinalIgnoreCase))
        {
            _cursor.Consume();
            _cursor.Consume();
        }
        return new AdverbialNode(_cursor.LocationFrom(start), _cursor.TokensFrom(start), null);
    }

    private static bool IsNounPhraseHead(Token token) => TokenCursor.IsNominalHead(token) &&
        !(TokenCursor.HasKind(token, WordKind.Determiner) && token.Text.ToLowerInvariant() is "a" or "an" or "the");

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
            if (verb.Words.Any(word => word.Kind == WordKind.Verb && word.Lemma == "have") &&
                TokenCursor.IsNominalHead(next) && LooksLikeNominalList())
                break;
            if (verb.Words.Any(word => word.Kind == WordKind.Verb && word.Lemma == "be") &&
                next.Text.Equals("time", StringComparison.OrdinalIgnoreCase) &&
                _cursor.PeekNext() is { } afterTime && afterTime.Text.ToLowerInvariant() is "for" or "to")
                break;
            if ((verb.Words.Any(word => word.Kind == WordKind.Verb && word.Lemma == "be") ||
                 TokenCursor.IsPronounContraction(verb) && TokenCursor.NormalizeApostrophes(verb.Text).EndsWith("'s", StringComparison.OrdinalIgnoreCase)) &&
                IsTerminalParticle())
                break;
            if (TokenCursor.HasKind(next, WordKind.Verb) && !TokenCursor.IsPronounContraction(next) && !IsPredicativeAdjective(verb, next))
            {
                verb = _cursor.Consume();
            }
            else if (TokenCursor.HasKind(next, WordKind.Adverb) && !TokenCursor.HasKind(next, WordKind.Determiner) &&
                     _cursor.PeekNext() is { } after &&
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
        if (TokenCursor.IsPronounContraction(preVerb) && consumed.Count > 0)
        {
            var gapStart = start;
            while (gapStart > 0 && tokens[gapStart - 1].Location.Start >= preVerb.Location.End)
                gapStart--;
            for (var index = gapStart; index < start; index++)
                verbTokens.Add(tokens[index]);
        }
        verbTokens.AddRange(consumed);
        var first = preVerb.Location.Start;
        return new VerbPhraseNode(new Location(first, verbTokens[^1].Location.End - first), verbTokens);
    }

    private bool LooksLikeNominalList()
    {
        if (!PreviewNounPhrase(0, stopAtVerb: false, out var after) ||
            LookAhead(after) is not { } separator || !IsListSeparator(separator))
            return false;
        var next = after + 1;
        if (TokenCursor.IsComma(separator) && LookAhead(next) is { } conjunction && IsConjunctionWord(conjunction))
            next++;
        return PreviewNounPhrase(next, stopAtVerb: false, out _);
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
        var compound = _cursor.Current is { } current && current.Text.Equals("out", StringComparison.OrdinalIgnoreCase) &&
            _cursor.PeekNext() is { } next && next.Text.Equals("of", StringComparison.OrdinalIgnoreCase);
        if (!PreviewNounPhrase(compound ? 2 : 1, stopAtVerb, out _, allowUnknownHead: true)) return null;
        var marker = compound ? _cursor.Consume() : null;
        var preposition = _cursor.Consume();
        var obj = ParseNounPhrase(stopAtVerb, allowUnknownHead: true);
        return obj is null ? null : new PrepositionalPhraseNode(_cursor.LocationFrom(start), preposition, obj)
        {
            LeadingMarker = marker
        };
    }

    private static bool IsDiscourseMarker(Token token) =>
        token.Text.ToLowerInvariant() is "no" or "yes" or "yeah" or "well" or "okay" or "ok" or "oh" or "now" or "anyway" or
            "um" or "uh" or "look" or "listen" or "right" or "sure" or "hey" or "hello" or "thanks" or "like" or "etc";

    private static bool IsPureAdverb(Token token) =>
        TokenCursor.HasKind(token, WordKind.Adverb) && !TokenCursor.IsNominalHead(token) &&
        !TokenCursor.HasKind(token, WordKind.Determiner) &&
        !TokenCursor.HasKind(token, WordKind.Verb) && !TokenCursor.HasKind(token, WordKind.Preposition) &&
        !TokenCursor.HasKind(token, WordKind.Adjective);

    private static bool IsPredicativeAdjective(Token auxiliary, Token next) =>
        auxiliary.Words.Any(word => word.Kind == WordKind.Verb && word.Lemma == "be") &&
        TokenCursor.HasKind(next, WordKind.Adjective) && next.Words.Any(word => word.Kind == WordKind.Verb &&
            word.Lemma.Equals(next.Text, StringComparison.OrdinalIgnoreCase));

    private static bool IsSubordinator(Token token) =>
        token.Kind is TokenKind.Word or TokenKind.UnknownWord && Subordinators.Contains(token.Text);

    private static bool IsConjunctionWord(Token token) =>
        token.Text.Equals("and", StringComparison.OrdinalIgnoreCase) ||
        token.Text.Equals("or", StringComparison.OrdinalIgnoreCase);

    private static bool IsListSeparator(Token token) =>
        TokenCursor.IsComma(token) || (token.Kind is TokenKind.Symbol or TokenKind.Punctuation && token.Text == "&") ||
        (TokenCursor.HasKind(token, WordKind.Conjunction) && IsConjunctionWord(token));

    private static bool IsClauseConjunction(Token token) =>
        TokenCursor.HasKind(token, WordKind.Conjunction) &&
        (token.Text.Equals("and", StringComparison.OrdinalIgnoreCase) ||
         token.Text.Equals("or", StringComparison.OrdinalIgnoreCase) ||
         token.Text.Equals("but", StringComparison.OrdinalIgnoreCase));
}
