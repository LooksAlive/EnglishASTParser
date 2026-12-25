namespace HIVE;

public sealed class Parser
{
    public DocumentNode Parse(IReadOnlyList<Token> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var paragraphs = new List<ParagraphNode>();
        var sentences = new List<SentenceNode>();
        var annotations = new List<AstNode>();
        var diagnostics = new List<ParseDiagnostic>();
        void FinishParagraph()
        {
            if (sentences.Count == 0) return;
            var location = new Location(sentences[0].Location.Start, sentences[^1].Location.End - sentences[0].Location.Start);
            paragraphs.Add(new ParagraphNode(location, sentences.ToArray()));
            annotations.AddRange(AnnotationParser.Parse(sentences.SelectMany(sentence => sentence.Tokens).ToArray()));
            sentences.Clear();
        }
        foreach (var region in SentenceBoundary.Split(tokens, 0))
        {
            sentences.Add(BuildSentence(SentenceAnalysis.Parse(region, diagnostics)));
            if (region.EndsParagraph) FinishParagraph();
        }
        FinishParagraph();
        return EntityLinker.Link(new DocumentNode(string.Concat(tokens.Select(token => token.Text)), paragraphs, diagnostics)
        {
            Contents = paragraphs,
            Tokens = tokens,
            Annotations = annotations
        });
    }

    public DocumentNode Parse(GrammarResult grammar)
    {
        ArgumentNullException.ThrowIfNull(grammar);
        if (grammar.Document.Location.Start != 0)
            throw new ArgumentException("A standalone grammar document must start at offset zero.", nameof(grammar));
        var tokens = grammar.Document.Paragraphs.SelectMany(paragraph => paragraph.Sentences)
            .SelectMany(sentence => sentence.Tokens).ToArray();
        var position = 0;
        foreach (var token in tokens)
        {
            if (string.IsNullOrEmpty(token.Text) || token.Location.Start != position || token.Location.Length != token.Text.Length)
                throw new ArgumentException("Grammar tokens must cover the document contiguously.", nameof(grammar));
            position = token.Location.End;
        }
        if (position != grammar.Document.Location.End)
            throw new ArgumentException("Grammar tokens must cover the document location.", nameof(grammar));
        var paragraphs = grammar.Document.Paragraphs.Select(paragraph => new ParagraphNode(paragraph.Location,
            paragraph.Sentences.Select(BuildSentence).ToArray())).ToArray();
        return EntityLinker.Link(new DocumentNode(string.Concat(tokens.Select(token => token.Text)), paragraphs, grammar.Diagnostics)
        {
            Contents = paragraphs,
            Tokens = tokens,
            Annotations = grammar.Document.Paragraphs.SelectMany(paragraph => AnnotationParser.Parse(
                paragraph.Sentences.SelectMany(sentence => sentence.Tokens).ToArray())).ToArray()
        });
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
        var annotations = new List<AstNode>();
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
        var formatting = tokenization.Formatting.OrderBy(span => span.Start).ToArray();

        Token ForGrammar(Token token) => MarkdownTokenizer.ApplyFormatting(token, formatting);

        List<object> Current() => sections.Count == 0 ? root : sections.Peek().Contents;

        IReadOnlyList<Token> SliceRegion(Location location)
        {
            var low = 0;
            var high = tokens.Count;
            while (low < high)
            {
                var middle = low + (high - low) / 2;
                if (tokens[middle].Location.End <= location.Start) low = middle + 1;
                else high = middle;
            }
            var result = new List<Token>();
            for (var index = low; index < tokens.Count && tokens[index].Location.Start < location.End; index++)
            {
                var token = tokens[index];
                var first = Math.Max(location.Start, token.Location.Start);
                var last = Math.Min(location.End, token.Location.End);
                result.Add(ForGrammar(first == token.Location.Start && last == token.Location.End ? token :
                    new Token(text[first..last], token.Kind, new Location(first, last - first))));
            }
            return result;
        }

        IReadOnlyList<SentenceNode> ParseRegion(Location location)
        {
            var regionTokens = SliceRegion(location);
            if (regionTokens.Count == 0) return [];
            annotations.AddRange(AnnotationParser.Parse(regionTokens));
            return SentenceBoundary.Split(regionTokens, location.Start).Select(ParseSentenceRegion).ToArray();
        }

        SentenceNode ParseSentenceRegion(SentenceTokenRegion region)
        {
            var sentence = BuildSentence(SentenceAnalysis.Parse(region, diagnostics));
            var sentenceInlines = inlines.Where(inline => inline.Location.Start >= sentence.Location.Start &&
                inline.Location.Start < sentence.Location.End).ToArray();
            return sentence with
            {
                Inlines = sentenceInlines,
                Associations = AssociationParser.Parse(sentence.Tokens, sentenceInlines)
            };
        }

        TableBlockNode ParseTable(TableBlockNode table)
        {
            TableRowNode ParseRow(TableRowNode row) => row with
            {
                Cells = row.Cells.Select(cell =>
                {
                    if (cell.Location is not { } location)
                        return cell with { UnparsedReason = string.IsNullOrWhiteSpace(cell.Markdown) ? null : "Cell source span is unavailable." };
                    if (cell.IsEmpty && string.IsNullOrWhiteSpace(text[location.Start..location.End]))
                        return cell;
                    if (cell.Markdown.Trim() is "-" or "\u2013" or "\u2014" or "\u2212")
                    {
                        annotations.AddRange(AnnotationParser.Parse(SliceRegion(location)));
                        return cell;
                    }
                    return cell with { Sentences = ParseRegion(location) };
                }).ToArray()
            };
            var mapped = TableMapper.AttachMath(table, inlines);
            return mapped with
            {
                Header = mapped.Header is null ? null : ParseRow(mapped.Header),
                Rows = mapped.Rows.Select(ParseRow).ToArray()
            };
        }

        IReadOnlyList<ListItemNode> ParseList(MarkdownBlockSpan block)
        {
            var items = block.ListItems.Where(item => item.Location.HasValue)
                .OrderBy(item => item.Location!.Value.Start).ToArray();
            var result = new List<ListItemNode>();
            for (var index = 0; index < items.Length; index++)
            {
                var item = items[index];
                var location = item.Location!.Value;
                var start = item.TaskMarker?.End ?? item.Marker?.End ?? location.Start;
                var end = location.End;
                var unparsed = new List<AstNode>();
                if (index + 1 < items.Length && items[index + 1].Location!.Value.Start < end)
                {
                    end = items[index + 1].Location!.Value.Start;
                    var childEnd = end;
                    for (var child = index + 1; child < items.Length && items[child].Level > item.Level; child++)
                        childEnd = Math.Max(childEnd, Math.Min(location.End, items[child].Location!.Value.End));
                    if (childEnd < location.End && !string.IsNullOrWhiteSpace(text[childEnd..location.End]))
                        unparsed.Add(new UnparsedTextNode(new Location(childEnd, location.End - childEnd)));
                }
                var content = new Location(start, Math.Max(0, end - start));
                var contentTokens = SliceRegion(content);
                var itemInlines = inlines.Where(inline => inline.Location.Start >= content.Start && inline.Location.End <= content.End).ToArray();
                var associations = AssociationParser.Parse(contentTokens, itemInlines);
                var firstToken = contentTokens.FirstOrDefault(token => token.Kind != TokenKind.Whitespace);
                if (associations.Count == 1 && firstToken is not null && associations[0].Link.Location.Start == firstToken.Location.Start)
                {
                    var association = associations[0];
                    var first = association.DescriptionTokens[0].Location.Start;
                    var last = association.DescriptionTokens[^1].Location.End;
                    var descriptionSentences = ParseRegion(new Location(first, last - first));
                    if (association.Location.End < content.End && !string.IsNullOrWhiteSpace(text[association.Location.End..content.End]))
                        unparsed.Add(new UnparsedTextNode(new Location(association.Location.End, content.End - association.Location.End)));
                    result.Add(new ListItemNode(location, item.Level, item.IsTask, item.Checked, descriptionSentences, unparsed)
                    {
                        Associations = [association with { DescriptionSentences = descriptionSentences }]
                    });
                }
                else
                    result.Add(new ListItemNode(location, item.Level, item.IsTask, item.Checked, ParseRegion(content), unparsed));
            }
            return result;
        }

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
                slice.Add(ForGrammar(first == token.Location.Start && last == token.Location.End ? token :
                    new Token(text[first..last], token.Kind, new Location(first, last - first))));
            }
            return slice;
        }

        void AddProse(int start, int end)
        {
            if (end <= start || string.IsNullOrWhiteSpace(text[start..end]))
                return;
            var slice = Slice(start, end);
            annotations.AddRange(AnnotationParser.Parse(slice));
            var sentences = new List<SentenceNode>();
            void FinishParagraph()
            {
                if (sentences.Count == 0 || sentences.SelectMany(sentence => sentence.Tokens).All(token => token.Kind == TokenKind.Whitespace))
                {
                    sentences.Clear();
                    return;
                }
                var location = new Location(sentences[0].Location.Start, sentences[^1].Location.End - sentences[0].Location.Start);
                var node = new ParagraphNode(location, sentences.ToArray());
                paragraphs.Add(node);
                Current().Add(node);
                sentences.Clear();
            }
            foreach (var region in SentenceBoundary.Split(slice, start))
            {
                sentences.Add(ParseSentenceRegion(region));
                if (region.EndsParagraph) FinishParagraph();
            }
            FinishParagraph();
        }

        position = 0;
        foreach (var block in tokenization.Blocks.OrderBy(block => block.Location.Start))
        {
            if (block.Location.Start < position || block.Location.End > text.Length)
                throw new ArgumentException("Markdown blocks must be ordered, non-overlapping source ranges.", nameof(tokenization));
            AddProse(position, block.Location.Start);
            if (block.Kind == MarkdownBlockKind.Other || block.Kind == MarkdownBlockKind.Quote && block.QuoteText is null)
                annotations.AddRange(AnnotationParser.Parse(SliceRegion(block.Location)));
            if (block.Kind == MarkdownBlockKind.Paragraph)
                AddProse(block.Location.Start, block.Location.End);
            else if (block.Kind == MarkdownBlockKind.Heading && block.Level is { } level)
            {
                while (sections.Count > 0 && sections.Peek().Heading.Level >= level)
                    sections.Pop().End = block.Location.Start;
                var heading = new HeadingNode(block.Location, level, block.Title ?? "")
                {
                    Inlines = inlines.Where(inline => inline.Location.Start >= block.Location.Start &&
                        inline.Location.End <= block.Location.End).ToArray(),
                    Sentences = block.HeadingText is { } headingText ? ParseRegion(headingText) : [],
                    Unparsed = block.HeadingText is null && !string.IsNullOrWhiteSpace(block.Title)
                        ? [new UnparsedTextNode(block.Location)] : []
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
                        : ParseTable(block.Table),
                    MarkdownBlockKind.Image => new ImageBlockNode(block.Location, blockText, block.Title, block.Detail),
                    MarkdownBlockKind.Html when block.Figure is not null => block.Figure,
                    _ => new OtherBlockNode(block.Location, blockText, block.Kind, block.Detail)
                    {
                        Inlines = inlines.Where(inline => inline.Location.Start >= block.Location.Start &&
                            inline.Location.End <= block.Location.End).ToArray(),
                        Associations = block.Kind == MarkdownBlockKind.List
                            ? AssociationParser.Parse(Slice(block.Location.Start, block.Location.End), inlines.Where(inline =>
                                inline.Location.Start >= block.Location.Start && inline.Location.End <= block.Location.End).ToArray()) : [],
                            Items = block.Kind == MarkdownBlockKind.List ? ParseList(block) : [],
                            Sentences = block.QuoteText is { } quoteText ? ParseRegion(quoteText) : [],
                            Unparsed = block.Kind is MarkdownBlockKind.Html or MarkdownBlockKind.FrontMatter or MarkdownBlockKind.Other ||
                                block.Kind == MarkdownBlockKind.Quote && block.QuoteText is null ||
                                block.Kind == MarkdownBlockKind.List && (block.ListItems.Count == 0 || block.ListItems.Any(item => item.Location is null))
                                ? [block.Kind == MarkdownBlockKind.Other && block.Detail == "DefinitionListBlock"
                                    ? BuildUnparsed(block.Location, SliceRegion(block.Location))
                                    : new UnparsedTextNode(block.Location)] : [],
                        Tables = block.Tables.Select(ParseTable).ToArray(),
                        UnmappedTables = block.UnmappedTables
                    }
                });
            }
            position = block.Location.End;
        }
        AddProse(position, text.Length);
        while (sections.Count > 0)
            sections.Pop().End = text.Length;
        return EntityLinker.Link(new DocumentNode(text, paragraphs, diagnostics)
        {
            Contents = root.Select(Freeze).ToArray(),
            Tokens = tokens,
            Formatting = formatting,
            Inlines = inlines,
            Annotations = annotations.OrderBy(annotation => annotation.Location.Start).ToArray(),
            UnmappedMath = tokenization.UnmappedMath
        });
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

    private static SentenceNode BuildSentence(GrammarSentence sentence) => BuildSentence(sentence.Location, sentence.Tokens,
        sentence.Clause, sentence.Coordinations, sentence.Fragment, sentence.Infinitive, sentence.Interjection, sentence.PrepositionalFragment, sentence.PartialClause,
        sentence.PartialCoordinations, sentence.UnparsedLocation, sentence.Recoveries);

    private static SentenceNode BuildSentence(SentenceAnalysis analysis, int groupDepth = 0)
    {
        var parsed = analysis.Parsed;
        return BuildSentence(analysis.Region.Location, analysis.Region.Tokens,
            analysis.Complete ? parsed?.Clause : null, analysis.Complete ? parsed!.Coordinations : [],
            analysis.Complete ? parsed?.Fragment : null, parsed?.Infinitive, analysis.Complete ? parsed?.Interjection : null,
            parsed?.PrepositionalFragment,
            analysis.Complete ? null : parsed?.Clause, analysis.Complete ? [] : parsed?.Coordinations ?? [],
            analysis.UnparsedLocation, analysis.Recoveries, groupDepth);
    }

    private static SentenceNode BuildSentence(Location location, IReadOnlyList<Token> tokens, ClauseNode? clause,
        IReadOnlyList<CoordinatedClauseNode> coordinations, FragmentNode? fragment, InfinitiveNode? infinitive,
        InterjectionNode? interjection, PrepositionalPhraseNode? prepositionalFragment, ClauseNode? partialClause, IReadOnlyList<CoordinatedClauseNode> partialCoordinations,
        Location? unparsedLocation, IReadOnlyList<GrammarRecovery> recoveries, int groupDepth = 0)
    {
        var nodes = new List<AstNode>();
        if (clause is not null)
        {
            nodes.Add(BuildStatement(clause));
            nodes.AddRange(coordinations.Select(coordination => BuildCoordination(coordination, false)));
        }
        else if (fragment is not null)
            nodes.Add(new FragmentExpressionNode(fragment.Location, BuildEntity(fragment.Head),
                fragment.Modifiers.Select(BuildModifier).ToArray(), fragment.Appositions.Select(BuildEntity).ToArray()));
        else if (infinitive is not null)
            nodes.Add(BuildInfinitive(infinitive));
        else if (interjection is not null)
            nodes.Add(new InterjectionExpressionNode(interjection.Location, interjection.Tokens));
        else if (prepositionalFragment is not null)
            nodes.Add(new PrepositionalFragmentNode(prepositionalFragment.Location, BuildModifier(prepositionalFragment)));
        var hasStructure = nodes.Count > 0;
        var understood = hasStructure && infinitive is null && unparsedLocation is null &&
            !nodes.SelectMany(DocumentTraversal.Entities).Any(entity => entity.IsInferred);
        if (infinitive is not null && unparsedLocation is { } infinitiveRemainder)
            nodes.Add(BuildUnparsed(infinitiveRemainder, tokens));
        if (prepositionalFragment is not null && unparsedLocation is { } prepositionalRemainder)
            nodes.Add(BuildUnparsed(prepositionalRemainder, tokens));
        if (!hasStructure && partialClause is { } partial && unparsedLocation is { } remainder)
        {
            nodes.Add(BuildStatement(partial));
            nodes.AddRange(partialCoordinations.Select(coordination => BuildCoordination(coordination, false)));
            nodes.Add(BuildUnparsed(remainder, tokens));
        }
        else if (!hasStructure && tokens.Any(token => token.Kind != TokenKind.Whitespace))
            nodes.Add(BuildUnparsed(unparsedLocation ?? location, tokens));
        foreach (var recovery in recoveries)
        {
            if (recovery.Parsed is { } parsed)
            {
                if (parsed.Clause is { } recoveredClause) nodes.Add(BuildStatement(recoveredClause));
                nodes.AddRange(parsed.Coordinations.Select(coordination => BuildCoordination(coordination, false)));
                if (parsed.Fragment is { } recoveredFragment)
                    nodes.Add(new FragmentExpressionNode(recoveredFragment.Location, BuildEntity(recoveredFragment.Head),
                        recoveredFragment.Modifiers.Select(BuildModifier).ToArray(), recoveredFragment.Appositions.Select(BuildEntity).ToArray()));
                if (parsed.Infinitive is { } recoveredInfinitive) nodes.Add(BuildInfinitive(recoveredInfinitive));
                if (parsed.Interjection is { } recoveredInterjection)
                    nodes.Add(new InterjectionExpressionNode(recoveredInterjection.Location, recoveredInterjection.Tokens));
                if (parsed.PrepositionalFragment is { } recoveredPhrase)
                    nodes.Add(new PrepositionalFragmentNode(recoveredPhrase.Location, BuildModifier(recoveredPhrase)));
            }
            if (recovery.UnparsedLocation is { } unparsed) nodes.Add(BuildUnparsed(unparsed, tokens));
        }
        var groups = ParseGroups(tokens, nodes.OfType<UnparsedTextNode>().ToArray(), groupDepth);
        var literals = LiteralParser.Parse(tokens);
        return new SentenceNode(location, tokens, nodes, understood && groups.All(group =>
            !group.ScanTruncated && (group.IsCitation || group.Sentences.All(sentence => sentence.Understood))))
        {
            Literals = literals,
            Data = LiteralParser.StandaloneData(tokens, literals),
            Groups = groups
        };
    }

    private static IReadOnlyList<GroupNode> ParseGroups(IReadOnlyList<Token> tokens,
        IReadOnlyList<UnparsedTextNode> unparsed, int depth)
    {
        const int maxGroupDepth = 32;
        var groups = AnnotationParser.Parse(tokens).OfType<GroupNode>()
            .Where(group => group.OpenDelimiter is "(" or "[" or "{").ToArray();
        return groups.Select(group =>
        {
            group = group with { IsTentative = unparsed.Any(part =>
                part.Location.Start < group.Location.End && group.Location.Start < part.Location.End) };
            var groupTokens = tokens.Where(token => token.Location.Start >= group.Location.Start &&
                token.Location.End <= group.Location.End).ToArray();
            if (group.OpenDelimiter == "[" && groupTokens.Length > 0 &&
                TokenCursor.NumericCitationEnd(groupTokens, 0) == groupTokens.Length - 1)
                return group with { IsCitation = true };
            var content = groupTokens.Where(token => token.Location.Start > group.Location.Start &&
                token.Location.End < group.Location.End).ToArray();
            if (!content.Any(token => token.Kind is not (TokenKind.Whitespace or TokenKind.Formatting)))
                return group;
            if (depth >= maxGroupDepth) return group with { ScanTruncated = true };
            var diagnostics = new List<ParseDiagnostic>();
            var sentences = SentenceBoundary.Split(content, content[0].Location.Start)
                .Select(region => BuildSentence(SentenceAnalysis.Parse(region, diagnostics), depth + 1)).ToArray();
            return group with { Sentences = sentences, Diagnostics = diagnostics };
        }).ToArray();
    }

    private static UnparsedTextNode BuildUnparsed(Location location, IReadOnlyList<Token> tokens)
    {
        const int maxSegments = 64;
        const int maxTokensPerSegment = 128;
        var candidates = new List<UnparsedCandidateNode>();
        var start = 0;
        var end = tokens.Count;
        while (start < end)
        {
            var middle = start + (end - start) / 2;
            if (tokens[middle].Location.End <= location.Start) start = middle + 1;
            else end = middle;
        }

        var segment = new List<Token>();
        var segments = 0;
        var truncated = false;
        var oversized = false;
        void FinishSegment()
        {
            if (oversized)
            {
                truncated = true;
                segment.Clear();
                oversized = false;
                segments++;
                return;
            }
            if (!segment.Any(token => token.Kind is TokenKind.Word or TokenKind.UnknownWord))
            {
                segment.Clear();
                return;
            }
            if (++segments > maxSegments)
            {
                truncated = true;
                segment.Clear();
                return;
            }
            var parsed = new SentenceParser(segment).Parse();
            if (parsed is not null && parsed.UnparsedLocation is null)
            {
                var nodes = new List<AstNode>();
                if (parsed.Clause is { } clause) nodes.Add(BuildStatement(clause));
                nodes.AddRange(parsed.Coordinations.Select(coordination => BuildCoordination(coordination, false)));
                if (parsed.Fragment is { } fragment)
                    nodes.Add(new FragmentExpressionNode(fragment.Location, BuildEntity(fragment.Head),
                        fragment.Modifiers.Select(BuildModifier).ToArray(), fragment.Appositions.Select(BuildEntity).ToArray()));
                if (parsed.Infinitive is { } infinitive) nodes.Add(BuildInfinitive(infinitive));
                if (parsed.Interjection is { } interjection)
                    nodes.Add(new InterjectionExpressionNode(interjection.Location, interjection.Tokens));
                if (parsed.PrepositionalFragment is { } phrase)
                    nodes.Add(new PrepositionalFragmentNode(phrase.Location, BuildModifier(phrase)));
                if (nodes.Count > 0)
                    candidates.Add(new UnparsedCandidateNode(
                        new Location(nodes[0].Location.Start, nodes[^1].Location.End - nodes[0].Location.Start), nodes.ToArray()));
            }
            segment.Clear();
        }

        for (var index = start; index < tokens.Count && tokens[index].Location.Start < location.End; index++)
        {
            var token = tokens[index];
            if (token.Location.Start < location.Start || token.Location.End > location.End)
            {
                truncated = true;
                FinishSegment();
                continue;
            }
            if (token.Kind == TokenKind.Opaque ||
                token.Kind == TokenKind.Whitespace && token.Text.Any(character => character is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029') ||
                token.Kind is TokenKind.Symbol or TokenKind.Punctuation &&
                    !(token.Text == "." && SentenceBoundary.IsAbbreviationPoint(tokens, index)))
            {
                FinishSegment();
                continue;
            }
            if (segment.Count < maxTokensPerSegment && !oversized) segment.Add(token);
            else oversized = true;
        }
        FinishSegment();
        return new UnparsedTextNode(location)
        {
            Candidates = candidates.ToArray(),
            CandidateScanTruncated = truncated
        };
    }

    private static ActionStatementNode BuildStatement(ClauseNode clause, bool sharesSubject = false)
    {
        var adverbs = clause.LeadIns.Concat(clause.Adjuncts)
            .Where(adverbial => adverbial.Phrase is null && adverbial.Clause is null && adverbial.Infinitive is null)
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
            Infinitives = clause.Infinitives.Select(BuildInfinitive).ToArray(),
            Subordinates = clause.Subordinates.Select(BuildSubordinate).ToArray(),
            SubjectClauses = clause.SubjectSubordinates.Select(BuildSubordinate).ToArray(),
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

    private static InfinitiveExpressionNode BuildInfinitive(InfinitiveNode infinitive)
    {
        var obj = infinitive.Object is null ? null : BuildEntity(infinitive.Object);
        return new(infinitive.Location, infinitive.Marker, BuildAction(infinitive.Verb, [], isFinite: false),
            obj, infinitive.Modifiers.Select(BuildModifier).ToArray())
        {
            Conjunction = infinitive.Conjunction,
            Adjuncts = infinitive.Adjuncts.Select(BuildAdverbial).ToArray(),
            BareComplement = infinitive.BareComplement is { } bare
                ? new BareInfinitiveExpressionNode(bare.Location,
                    obj ?? throw new InvalidOperationException("A bare infinitive requires a controller."),
                    BuildAction(bare.Verb, [], isFinite: false),
                    bare.Object is null ? null : BuildEntity(bare.Object), bare.Modifiers.Select(BuildModifier).ToArray())
                {
                    Adjuncts = bare.Adjuncts.Select(BuildAdverbial).ToArray()
                }
                : null
        };
    }

    private static ActionExpressionNode BuildAction(VerbPhraseNode phrase, IReadOnlyList<Token> adverbs, bool isFinite = true)
    {
        var info = VerbAnalyzer.Analyze(phrase, adverbs);
        return new ActionExpressionNode(phrase.Location, phrase.Tokens, phrase.Head)
        {
            Lemma = info.Lemma, IsFinite = isFinite, Tense = isFinite ? info.Tense : Tense.Unspecified,
            Aspect = info.Aspect, IsNegated = info.IsNegated,
            Modality = info.Modality, Certainty = info.Certainty, Voice = info.Voice
        };
    }

    private static PrepositionalModifierNode BuildModifier(PrepositionalPhraseNode phrase) =>
        new(phrase.Location, phrase.Preposition, BuildEntity(phrase.Object))
        {
            Conjunction = phrase.Conjunction,
            LeadingMarker = phrase.LeadingMarker
        };

    private static AdverbialExpressionNode BuildAdverbial(AdverbialNode adverbial) =>
        new(adverbial.Location, adverbial.Tokens, adverbial.Phrase is null ? null : BuildModifier(adverbial.Phrase),
            adverbial.Clause is null ? null : BuildSubordinate(adverbial.Clause))
        {
            Infinitive = adverbial.Infinitive is null ? null : BuildInfinitive(adverbial.Infinitive)
        };

    private static SubordinateActionNode BuildSubordinate(SubordinateClauseNode subordinate) =>
        new(subordinate.Location, subordinate.Marker, (SubordinateKind)subordinate.Type, BuildStatement(subordinate.Clause))
        {
            SharesSubject = subordinate.SharesSubject
        };

    private static CoordinatedActionNode BuildCoordination(CoordinatedClauseNode coordination, bool sharesSubject) =>
        new(coordination.Location, coordination.Conjunction, BuildStatement(coordination.Clause, sharesSubject), sharesSubject);
}