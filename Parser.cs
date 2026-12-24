namespace HIVE;

public sealed class Parser
{
    public DocumentNode Parse(IReadOnlyList<Token> tokens)
    {
        var grammar = new GrammarParser().Parse(tokens);
        var paragraphs = grammar.Document.Paragraphs.Select(paragraph => new ParagraphNode(paragraph.Location,
            paragraph.Sentences.Select(BuildSentence).ToArray())).ToArray();
        return new DocumentNode(string.Concat(tokens.Select(token => token.Text)), paragraphs, grammar.Diagnostics)
        {
            Contents = paragraphs,
            Tokens = tokens
        };
    }

    public DocumentNode Parse(MarkdownTokenizationResult tokenization)
    {
        ArgumentNullException.ThrowIfNull(tokenization);
        var tokens = tokenization.Tokens;
        var text = string.Concat(tokens.Select(token => token.Text));
        var position = 0;
        foreach (var token in tokens)
        {
            if (string.IsNullOrEmpty(token.Text) || token.Location.Start != position || token.Location.Length != token.Text.Length)
                throw new ArgumentException("Tokens must cover the text contiguously in order.", nameof(tokenization));
            position = token.Location.End;
        }

        var paragraphs = new List<ParagraphNode>();
        var diagnostics = new List<ParseDiagnostic>();
        var inlines = tokenization.Inlines.Select(inline => new InlineNode(inline.Location, inline.Kind, inline.Label, inline.Destination)
        {
            Math = inline.Math,
            UnmappedMath = inline.Kind == MarkdownInlineKind.Math && inline.Math is null
                ? new MathUnmappedNode(inline.Location, text[inline.Location.Start..inline.Location.End], "Math content span is unavailable.") : null
        }).ToArray();
        var root = new List<object>();
        var sections = new Stack<SectionBuilder>();
        var tokenIndex = 0;

        List<object> Current() => sections.Count == 0 ? root : sections.Peek().Contents;

        IReadOnlyList<Token> Slice(int start, int end)
        {
            while (tokenIndex < tokens.Count && tokens[tokenIndex].Location.End <= start)
                tokenIndex++;
            var slice = new List<Token>();
            for (var index = tokenIndex; index < tokens.Count && tokens[index].Location.Start < end; index++)
            {
                var token = tokens[index];
                var first = Math.Max(start, token.Location.Start);
                var last = Math.Min(end, token.Location.End);
                slice.Add(first == token.Location.Start && last == token.Location.End ? token :
                    new Token(text[first..last], token.Kind, new Location(first, last - first)));
            }
            return slice;
        }

        void AddProse(int start, int end)
        {
            if (end <= start || string.IsNullOrWhiteSpace(text[start..end]))
                return;
            var slice = Slice(start, end);
            var grammar = new GrammarParser().Parse(slice, start);
            diagnostics.AddRange(grammar.Diagnostics);
            foreach (var paragraph in grammar.Document.Paragraphs)
            {
                if (paragraph.Sentences.SelectMany(sentence => sentence.Tokens).All(token => token.Kind == TokenKind.Whitespace))
                    continue;
                var node = new ParagraphNode(paragraph.Location, paragraph.Sentences.Select(sentence =>
                {
                    var sentenceInlines = inlines.Where(inline => inline.Location.Start >= sentence.Location.Start &&
                        inline.Location.Start < sentence.Location.End).ToArray();
                    return BuildSentence(sentence) with
                    {
                        Inlines = sentenceInlines,
                        Associations = AssociationParser.Parse(sentence.Tokens, sentenceInlines)
                    };
                }).ToArray());
                paragraphs.Add(node);
                Current().Add(node);
            }
        }

        position = 0;
        foreach (var block in tokenization.Blocks.OrderBy(block => block.Location.Start))
        {
            if (block.Location.Start < position || block.Location.End > text.Length)
                throw new ArgumentException("Markdown blocks must be ordered, non-overlapping source ranges.", nameof(tokenization));
            AddProse(position, block.Location.Start);
            if (block.Kind == MarkdownBlockKind.Heading && block.Level is { } level)
            {
                while (sections.Count > 0 && sections.Peek().Heading.Level >= level)
                    sections.Pop().End = block.Location.Start;
                var heading = new HeadingNode(block.Location, level, block.Title ?? "")
                {
                    Inlines = inlines.Where(inline => inline.Location.Start >= block.Location.Start &&
                        inline.Location.End <= block.Location.End).ToArray()
                };
                var section = new SectionBuilder(heading);
                Current().Add(section);
                sections.Push(section);
            }
            else
            {
                var blockText = text[block.Location.Start..block.Location.End];
                Current().Add(block.Kind switch
                {
                    MarkdownBlockKind.Code => (AstNode)new CodeBlockNode(block.Location, blockText, block.Detail),
                    MarkdownBlockKind.Math => new MathBlockNode(block.Location, blockText)
                    {
                        Expression = block.Math,
                        Unmapped = block.Math is null ? new MathUnmappedNode(block.Location, blockText, "Math content span is unavailable.") : null
                    },
                    MarkdownBlockKind.Table => block.Table is null
                        ? block.UnmappedTable ?? new TableUnmappedNode(block.Location, blockText, "Table structure is unavailable.", false)
                        : TableMapper.AttachMath(block.Table, inlines),
                    MarkdownBlockKind.Image => new ImageBlockNode(block.Location, blockText, block.Title, block.Detail),
                    MarkdownBlockKind.Html when block.Figure is not null => block.Figure,
                    _ => new OtherBlockNode(block.Location, blockText, block.Kind, block.Detail)
                    {
                        Inlines = inlines.Where(inline => inline.Location.Start >= block.Location.Start &&
                            inline.Location.End <= block.Location.End).ToArray(),
                        Associations = block.Kind == MarkdownBlockKind.List
                            ? AssociationParser.Parse(Slice(block.Location.Start, block.Location.End), inlines.Where(inline =>
                                inline.Location.Start >= block.Location.Start && inline.Location.End <= block.Location.End).ToArray()) : [],
                        Tables = block.Tables.Select(table => TableMapper.AttachMath(table, inlines)).ToArray(),
                        UnmappedTables = block.UnmappedTables
                    }
                });
            }
            position = block.Location.End;
        }
        AddProse(position, text.Length);
        while (sections.Count > 0)
            sections.Pop().End = text.Length;
        return new DocumentNode(text, paragraphs, diagnostics)
        {
            Contents = root.Select(Freeze).ToArray(),
            Tokens = tokens,
            Inlines = inlines,
            UnmappedMath = tokenization.UnmappedMath
        };
    }

    private static AstNode Freeze(object item) => item is SectionBuilder section
        ? new SectionNode(new Location(section.Heading.Location.Start, section.End - section.Heading.Location.Start),
            section.Heading, section.Contents.Select(Freeze).ToArray())
        : (AstNode)item;

    private sealed class SectionBuilder(HeadingNode heading)
    {
        public HeadingNode Heading { get; } = heading;
        public int End { get; set; }
        public List<object> Contents { get; } = [];
    }

    private static SentenceNode BuildSentence(GrammarSentence sentence)
    {
        var nodes = new List<AstNode>();
        if (sentence.Clause is { } clause)
        {
            nodes.Add(BuildStatement(clause));
            nodes.AddRange(sentence.Coordinations.Select(coordination => BuildCoordination(coordination, false)));
        }
        else if (sentence.Fragment is { } fragment)
            nodes.Add(new FragmentExpressionNode(fragment.Location, BuildEntity(fragment.Head),
                fragment.Modifiers.Select(BuildModifier).ToArray(), fragment.Appositions.Select(BuildEntity).ToArray()));
        var understood = nodes.Count > 0;
        if (!understood && sentence.PartialClause is { } partial && sentence.UnparsedLocation is { } remainder)
        {
            nodes.Add(BuildStatement(partial));
            nodes.AddRange(sentence.PartialCoordinations.Select(coordination => BuildCoordination(coordination, false)));
            nodes.Add(new UnparsedTextNode(remainder));
        }
        else if (!understood && sentence.Tokens.Any(token => token.Kind != TokenKind.Whitespace))
            nodes.Add(new UnparsedTextNode(sentence.UnparsedLocation ?? sentence.Location));
        foreach (var recovery in sentence.Recoveries)
        {
            if (recovery.Parsed is { } parsed)
            {
                if (parsed.Clause is { } recoveredClause) nodes.Add(BuildStatement(recoveredClause));
                nodes.AddRange(parsed.Coordinations.Select(coordination => BuildCoordination(coordination, false)));
                if (parsed.Fragment is { } recoveredFragment)
                    nodes.Add(new FragmentExpressionNode(recoveredFragment.Location, BuildEntity(recoveredFragment.Head),
                        recoveredFragment.Modifiers.Select(BuildModifier).ToArray(), recoveredFragment.Appositions.Select(BuildEntity).ToArray()));
            }
            if (recovery.UnparsedLocation is { } unparsed) nodes.Add(new UnparsedTextNode(unparsed));
        }
        return new SentenceNode(sentence.Location, sentence.Tokens, nodes, understood)
        {
            Literals = LiteralParser.Parse(sentence.Tokens)
        };
    }

    private static ActionStatementNode BuildStatement(ClauseNode clause, bool sharesSubject = false)
    {
        var adverbs = clause.LeadIns.Concat(clause.Adjuncts)
            .Where(adverbial => adverbial.Phrase is null && adverbial.Clause is null)
            .SelectMany(adverbial => adverbial.Tokens).ToArray();
        return new ActionStatementNode(clause.Location,
            sharesSubject || clause.Subject.Tokens.Count == 0 ? null : BuildEntity(clause.Subject),
            BuildAction(clause.Verb, adverbs))
        {
            Arguments = clause.Arguments.Select(argument => new ActionArgumentNode(argument.Location,
                argument.Role switch
                {
                    GrammaticalRole.DirectObject => ArgumentRole.DirectObject,
                    GrammaticalRole.IndirectObject => ArgumentRole.IndirectObject,
                    GrammaticalRole.SubjectComplement => ArgumentRole.SubjectComplement,
                    GrammaticalRole.ObjectComplement => ArgumentRole.ObjectComplement,
                    _ => throw new InvalidOperationException("Unexpected action argument role.")
                }, BuildEntity(argument.Value))).ToArray(),
            Modifiers = clause.Modifiers.Select(BuildModifier).ToArray(),
            LeadIns = clause.LeadIns.Select(BuildAdverbial).ToArray(),
            Adjuncts = clause.Adjuncts.Select(BuildAdverbial).ToArray(),
            Infinitives = clause.Infinitives.Select(infinitive => new InfinitiveExpressionNode(infinitive.Location, infinitive.Marker,
                BuildAction(infinitive.Verb, []), infinitive.Object is null ? null : BuildEntity(infinitive.Object),
                infinitive.Modifiers.Select(BuildModifier).ToArray()) { Conjunction = infinitive.Conjunction }).ToArray(),
            Subordinates = clause.Subordinates.Select(BuildSubordinate).ToArray(),
            Coordinations = clause.PredicateCoordinations.Select(coordination => BuildCoordination(coordination, true)).ToArray()
        };
    }

    private static EntityExpressionNode BuildEntity(NounPhraseNode phrase) =>
        new(phrase.Location, phrase.Tokens, phrase.Head)
        {
            Determiners = phrase.Determiners,
            Descriptors = phrase.Adjectives,
            Modifiers = phrase.Modifiers.Select(BuildModifier).ToArray(),
            Conjuncts = phrase.Conjuncts.Select(BuildEntity).ToArray(),
            Conjunction = phrase.Conjunction
        };

    private static ActionExpressionNode BuildAction(VerbPhraseNode phrase, IReadOnlyList<Token> adverbs)
    {
        var info = VerbAnalyzer.Analyze(phrase, adverbs);
        return new ActionExpressionNode(phrase.Location, phrase.Tokens, phrase.Head)
        {
            Lemma = info.Lemma, Tense = info.Tense, Aspect = info.Aspect, IsNegated = info.IsNegated,
            Modality = info.Modality, Certainty = info.Certainty, Voice = info.Voice
        };
    }

    private static PrepositionalModifierNode BuildModifier(PrepositionalPhraseNode phrase) =>
        new(phrase.Location, phrase.Preposition, BuildEntity(phrase.Object)) { Conjunction = phrase.Conjunction };

    private static AdverbialExpressionNode BuildAdverbial(AdverbialNode adverbial) =>
        new(adverbial.Location, adverbial.Tokens, adverbial.Phrase is null ? null : BuildModifier(adverbial.Phrase),
            adverbial.Clause is null ? null : BuildSubordinate(adverbial.Clause));

    private static SubordinateActionNode BuildSubordinate(SubordinateClauseNode subordinate) =>
        new(subordinate.Location, subordinate.Marker, (SubordinateKind)subordinate.Type, BuildStatement(subordinate.Clause));

    private static CoordinatedActionNode BuildCoordination(CoordinatedClauseNode coordination, bool sharesSubject) =>
        new(coordination.Location, coordination.Conjunction, BuildStatement(coordination.Clause, sharesSubject), sharesSubject);
}