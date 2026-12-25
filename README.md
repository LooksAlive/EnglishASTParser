# EnglishASTParser

An English-language parser project targeting a readable AST, built with .NET 10.
Current stage: read the local WordNet database, convert documents to Markdown,
and build an AST with lexical matches and a limited clause parser.

## Run and inspect sentences

```powershell
dotnet run --project .\HIVE.csproj
```

Edit [sentences.json](sentences.json), a JSON array of sentence strings, then run
the program. `Main` loads this file and WordNet once, processes each sentence,
and exits.
The sentence file is copied to build/publish output alongside the application.
Missing or malformed JSON, an empty array, and null/blank sentences produce an
explicit error and nonzero exit code.

The console shows totals and percentages, including fully understood and partially parsed sentences.
Each JSON entry (or the entire `--input`
document) counts as one item. It passes when the parser returns exactly one
understood sentence, including a recognized fragment; multiple sentences or an
unsupported sentence count as failure. Unknown-word diagnostics alone do not
cause failure. This measures coverage, not whether the AST is linguistically correct.

To test the Markdown documents in the archive instead:

```powershell
dotnet run --project .\HIVE.csproj -- --corpus .\datasets\archive --limit 5
```

`--limit` is optional and must be positive. Files are selected in deterministic path order;
`.md`, `.markdown`, and `.rmd` matching is case-insensitive. Each file is handled independently, and an unreadable
or invalid file is recorded as an error without stopping the remaining files. In this mode a
document is fully covered only when it has at least one detected sentence, all detected sentences
are understood, and no table/math fallback or unparsed block range is present. The strict percentage
uses successfully processed documents with detected sentences as its denominator. Partial,
unparsed, no-sentence, and processing-error counts are shown separately, along with sentence
percentages. Results include `coverageStatus`, `unmappedCount`, `unparsedBlockCount`, and
conversion diagnostics when available.
This is a coverage measure, not proof of correct interpretation. The archive is user-provided;
its external references are not fetched. Use `--rmd <directory>` to select only R Markdown files.
Sentence counts include source-backed headings, simple one-line block quotes, list items and table
cells, but exclude empty cells. They are not directly comparable with earlier runs that counted
fewer block types or counted whitespace-only cells as sentences.
More complex block quotes and definition lists remain explicit unparsed blocks, with tentative
recovery where available.

Balanced parenthetical and bracketed content is retained on its sentence as groups, with nested
sentence parses and diagnostics where possible. Groups inside unparsed text are tentative and their
entities are not indexed as confirmed mentions. Unparsed or depth-limited group content prevents
the enclosing sentence from being marked understood; numeric citations remain identified as such.

Corpus analysis shows raw unknown-token counts and exclusions for image spans and common filename
extensions. It reports frequent retained unknown words with occurrence and document counts, source
examples, recurring unknown sequences, observed similar spellings, and unparsed token-shape patterns.
Sequences do not cross punctuation or sentence boundaries. Spelling clusters are bounded one-edit
similarity hints among frequent observed unknowns, not corrections or proof of a shared meaning.
Patterns and document coverage are heuristics, not correctness measurements. The console limits
each ranked list; the programmatic `CorpusAnalyzer.Complete` limit can be adjusted.
Standalone numbers, identifiers, dates, times, percentages, temperatures and supported ranges
are also exposed as sentence `data` values and counted separately from grammar status. Ambiguous
dates (including dates in ranges) are flagged; recognizing a value does not make its sentence
grammatically understood. Mixed prose and quoted text are not classified as standalone data.
It also reports recurring three- and four-token lexical-category sequences, including separate
views of unparsed spans and quotations. Labels such as `Noun|Verb` are possible lexical classes,
not contextually resolved roles. Opaque and nonlinguistic symbol tokens break these sequences.
Use `--analysis-limit 40` to print more entries per ranked group.

Corpus runs also write a separate `PostAnalysisResult.json` next to the results JSON. Existing
reports are preserved by choosing a numbered name; use `--analysis-out <new-file>` to choose
the destination. A smaller `.overview.json` companion contains the ranked pattern index and top
100 unknown words and groups; use `--analysis-overview-out <new-file>` to select its destination.
The detailed compact JSON can be large: it includes singleton patterns, source excerpts
and UTF-16 locations, exact and abstract 1-4 token sequences from unparsed sentence spans and
unparsed block ranges, and wildcard patterns with one unspecified interior token. A `patternIndex`
lists the most frequent examples per stream and length. Streams and pattern occurrences can overlap.
Unknown-word entries include observed one-edit neighbors, word shapes and prefix/suffix groups;
these are hints, not corrections or proven causes. The report records comparison limits and
identifies words excluded by length or non-letter characters. Reports may contain source paths and
input excerpts. Unmapped content without usable source tokens cannot be analyzed this way.
In report schema version 2, each example's `text` is a bounded, exact source excerpt, not the
matched token or a whole sentence. `contextLocation` identifies that excerpt; `location` identifies
the matched range. `matchText` shows up to 40 UTF-16 code units from that range and
`matchTruncated` indicates whether it was shortened. The context clipping flags indicate omitted
source before or after the excerpt. Pattern excerpts stay within their sentence or unparsed block,
including table cells; unknown-word excerpts can include surrounding document text.

For a small hand-labeled correctness check, add:

```powershell
dotnet run --project .\HIVE.csproj -- --corpus .\datasets\archive --limit 5 --benchmark .\datasets\benchmarks\grammar.json
```

The benchmark compares status, subject, action and direct object on 26 curated examples, including
headings, lists, tables and malformed input. Some cases also check data classification, date
ambiguity, retained unparsed text, introductory infinitives and indexed entities. A match does not
establish that the entire AST is correct. The examples are small and not an independent or
representative accuracy evaluation.

To read a file instead and optionally write diagnostics:

```powershell
dotnet run --project .\HIVE.csproj -- --input .\document.md --report .\failures.json
```

`--input` supports UTF-8 `.txt`, `.md`/`.markdown`, `.rmd`/`.Rmd`, `.html`/`.htm`, and `.tex`.
Without it, the bundled sentence list is used. `--report` is optional and
requires a **new** file; existing files are never overwritten. Reports can
contain source paths and input excerpts, so choose the destination accordingly.
No report is written unless requested.

### Local document store

Import documents into one local SQLite database explicitly:

```powershell
dotnet run --project .\HIVE.csproj -- --input .\document.md --database .\.local\documents.sqlite
dotnet run --project .\HIVE.csproj -- --corpus .\datasets\archive --database .\.local\documents.sqlite
dotnet run --project .\HIVE.csproj -- --text "Alice reads." --source-id example-1 --database .\.local\documents.sqlite
dotnet run --project .\HIVE.csproj -- --database-list .\.local\documents.sqlite
```

The `.local` directory is Git-ignored; other database paths must be protected separately.
The store is not encrypted and contains input-derived text and source paths, so keep it private. Files are identified
by their absolute path, and text input requires an explicit stable `--source-id`. A repeated
source is skipped, even if its contents changed; use a different source identity for a new version.
The default sentence list uses its file path and entry index as source identities.

Each import is transactional and stores the parsed document text, compact AST JSON with UTF-16
locations and tokens, plus sentence and entity indexes. For converted HTML or LaTeX, the stored
text and offsets refer to the converted Markdown, not the original file. The store is versioned;
unrecognized databases are rejected. `DocumentStore.FindCandidates` finds equal normalized entity
surfaces in other documents, excluding pronouns. These are tentative matches, not established
identities, and candidate nodes from unparsed text are not indexed as confirmed mentions.
The database contains output data, not a deserializable AST API.

Markdown and R Markdown are retained as supplied; plain text is treated as Markdown.
R chunks and inline R code remain opaque and are never executed. Tables or math produced
only by running R, knitr, or external tools are therefore not available until rendered into
the input document. HTML and
LaTeX are converted to Markdown using `OfficeIMO.Markdown.Html` and
`OfficeIMO.Latex.Markdown`. The latter uses `OfficeIMO.Latex`'s bounded LaTeX
profile: it does not compile TeX, execute commands, load packages or resolve
external bibliography files. Unsupported LaTeX is retained as source when the
converter supports that fallback. Malformed LaTeX with parse errors is retained
as an opaque LaTeX block instead of projecting a partial document.

Conversion can simplify or omit features. Conversion diagnostics are grouped in the console and
preserved per document in results JSON and an explicitly requested failure report. Add
`--verbose-diagnostics` to also print each diagnostic to stderr. In particular,
OfficeIMO currently projects LaTeX citations as visible bracketed keys and
reports loss of bibliography styling; those projected keys can be tokenized as
words. Pandoc-style `[@key]` citations and BibTeX code fences remain opaque.
Standalone `.bib`, PDF and Word files are not yet supported.

## How the downloaded WordNet is read

By default the application caches the preprocessed database in
`<LocalApplicationData>/HIVE/wordnet-cache.bin`. The first run reads the original files and
builds the cache; subsequent runs reconstruct the database and shared synset references from
the cache. A version, source directory, source file sizes and modification times, and a cache
checksum guard reuse. If a source file changes, the cache is stale and is rebuilt; changes that
deliberately preserve both size and timestamp require a manual rebuild. Invalid or unavailable
caches fall back to the original reader. An existing unrecognized file at the cache path is
never overwritten.

```powershell
dotnet run --project .\HIVE.csproj -- --wordnet-raw
dotnet run --project .\HIVE.csproj -- --wordnet-rebuild
dotnet run --project .\HIVE.csproj -- --wordnet-cache .\wordnet-cache.bin
```

`--wordnet-raw` bypasses the cache; `--wordnet-rebuild` rereads the source and refreshes it.
The cache path must differ from the results and report paths. Cache read/write problems do not
prevent parsing when the original database is available.

`WordNetReader.Read(directory)` reads the existing files directly as UTF-8.
No downloads, regexes, external libraries or generated dictionaries are needed.
The result is a `WordNetDatabase` containing explicit C# structures from
[WordNet/WordNet.cs](WordNet/WordNet.cs):

| Files | In-memory structures |
| --- | --- |
| `data.noun`, `data.verb`, `data.adj`, `data.adv` | `WordNetSynset`: words, lexical IDs, adjective positions, relations, verb frames and gloss |
| `index.noun`, `index.verb`, `index.adj`, `index.adv` | `WordNetEntry`: lemma, part of speech, pointer symbols, tagged-sense count and ordered references to synsets |
| `index.sense` | `WordNetSense`: original sense key, referenced synset, sense number and tag count |
| `noun.exc`, `verb.exc`, `adj.exc`, `adv.exc` | `WordNetException`: an inflected form and its possible base forms |

All thirteen bundled WordNet files are read. The four `index.*` lookup tables map
a lemma and part of speech to the synsets in `data.*`; these make word lookup
possible without scanning every definition. The separate `index.sense` maps
individual word-sense keys to synsets and records sense numbers and tag counts.
The `.exc` lists supply irregular forms such as `children -> child`.
Metadata that is not printed is still retained in the database structures.

For example, the entry for `dog`/noun refers to multiple synsets. Each synset
contains its own synonyms, definition/examples (the original `Gloss`) and
relations to other synsets. This information is retained rather than reducing
WordNet to a list of strings.

The reader skips the indented license headers. In `data.*`, fields before `|`
are structural data, while everything after it is the gloss. Word counts,
lexical IDs and relation/frame word numbers use hexadecimal where specified by
WordNet; other counts and offsets are decimal. Adjective satellite tag `s` is
preserved by `IsAdjectiveSatellite` but shares adjective lookup.
Some verbs in this export omit the entire frame block when they have no frames;
these are represented by an empty `VerbFrames` list.

Offsets are keyed together with the part of speech in `WordNetSynsetId`: the same
offset can occur in multiple files. They are used as IDs, not byte positions in
these local files. A `WordNetPointer` retains its original relation symbol and
target ID, resolved through `database.Synsets[pointer.Target]`. Pointer word
numbers are one-based; zero denotes a synset-wide relation. Verb-frame word
number zero means all words in that synset.

Missing files, malformed records and invalid references produce explicit errors,
not partially loaded dictionaries. All thirteen resource files are copied to
build/publish output so the executable can find them independently of its working
directory.

## From text to identified tokens

```csharp
var database = WordNetReader.Read(wordNetDirectory);
var matcher = new WordMatcher(database);
var tokenizer = new Tokenizer(matcher);
IReadOnlyList<Token> tokens = tokenizer.Tokenize("The children saw dogs.");
```

`Tokenizer` walks characters directly, retaining whitespace and special
characters as tokens. It groups letters into words and consecutive digits into digit-run tokens.
Internal apostrophes/hyphens stay with words (`can't`, `well-known`); trailing
apostrophes are separate. Decimal separators, signs, and exponent markers remain separate
tokens; the literal parser assembles numbers, percentages, dates, times and temperatures later. Punctuation/symbols
are retained, including grouped `...` and `--`. The project's lexer and grammar use no regular
expressions; the OfficeIMO Markdown and LaTeX front ends are external libraries.

Token rules are string extensions in `TokenizerExtensions.cs`. Add a rule to
the ordered checks in `Tokenizer.Tokenize` before the punctuation/symbol
fallback. A `TryRead` rule advances the UTF-16 position on success and leaves it
unchanged when it does not match; the caller invokes rules only within the text.

For documents, `MarkdownTokenizer` uses OfficeIMO's Markdown parser to keep
code, math, front matter, raw HTML and link/image destinations as opaque tokens.
Pandoc-style `[@key]` citations are also opaque. These tokens remain in the
stream but their contents are not matched as English words. Other Markdown
syntax remains in the stream as ordinary tokens. The tokenization result also
contains source-backed Markdown block and inline spans.
OfficeIMO analyzes Markdown structure and math separately from the English token grammar.

Each token has the exact source `Text`, a `Location` (`Start`, `Length`, exclusive
`End`, in UTF-16 indices), a `Kind` and its possible `Words`:

- `Word`: found in WordNet or the built-in function-word set, or recognized as a supported
	pronoun or negative-auxiliary contraction. A recognized contraction can have no `Words` entries;
	the grammar supplies its possible roles without inventing a WordNet match.
- `UnknownWord`: letter text with no lexical match and no supported contraction; no guessed classification.
- `Number`, `Punctuation`, `Symbol`, `Whitespace`, `Opaque`: non-word tokens.
- `Formatting`: source-backed Markdown delimiters skipped by the grammar view; the original
	document token stream retains their original punctuation/symbol kinds.

## Document AST

The output is a document tree containing action statements. The pipeline is:

```
Markdown -> MarkdownTokenizer -> Parser -> document AST
```

Use the complete tokenization result to preserve Markdown structure:

```csharp
var tokenization = new MarkdownTokenizer(tokenizer).Tokenize(markdown);
DocumentNode document = new Parser().Parse(tokenization);
```

`Parser.Parse(tokens)` is also available for plain token streams, but cannot recover Markdown block
metadata. Both entry points analyze bounded token regions directly; `GrammarParser` and
`Parser.Parse(grammar)` remain available as compatibility APIs. Sentence boundaries are heuristic:
common titles, initials, abbreviations, decimals and punctuation inside balanced groups receive
special handling, but ambiguous boundaries can still be wrong. `DocumentNode.Contents` holds ordered paragraphs, sections and blocks; `Paragraphs` and
`Sentences` are flattened views; `Sentences` includes parsed list items and table cells. Each sentence contains its source `Tokens` and a list of parsed `Nodes`. A simple
sentence has one `ActionStatementNode`, with a `Subject`, an `Action`, arguments and modifiers.
For `Birds fly over the quiet lake.`, the subject is `Birds`, the action is `fly`, and a modifier
contains `over` and the entity expression `the quiet lake`.

Entity expressions contain the source tokens, head, determiners, descriptors and nested modifiers.
They are not classified as people, places or objects, and pronouns are not resolved. `DocumentNode.Entities`
is an index of word-headed mentions, including those in recovered clauses, lists and tables.
Repeated non-indefinite surface forms may contain direct `CandidateAntecedents` references to earlier
mentions. A definite article may also match an earlier indefinite article when the remaining phrase
and its modifiers match. Indefinite mentions do not themselves claim antecedents; pronouns remain
unresolved. At most eight earlier mentions are retained per surface form. These links are heuristic
suggestions, not confirmed identities. JSON uses mention IDs to avoid cycles. Action
expressions preserve their verb tokens and inferred tense, aspect, negation, modality and voice.
Subordinate and coordinated actions are nested; a coordination that shares its subject marks that
fact rather than fabricating a second occurrence. Fragments have a `FragmentExpressionNode`.
Standalone prepositional fragments such as `From seed?` have a `PrepositionalFragmentNode`;
their objects are included in the entity index. An unfinished trailing dash remains an
unparsed range and keeps the sentence partial.
Recognized standalone interjections such as `Oh?`, `Oh my.` and `Oh yeah.` have an
`InterjectionExpressionNode` and do not invent an entity or action.
Comma-bounded relative clauses between a subject and its verb are retained in `SubjectClauses`;
the relative marker is not resolved to an antecedent.
Terminal comma-separated noun lists with at least three items retain their members as conjuncts;
two-item comma appositions remain separate. Some comma-separated independent clauses retain their
comma as the coordination separator. Simple absolute lead-ins such as `Eyes closing,` are retained
as source-backed adverbial tokens, not as independent actions. Standalone `to`-infinitive objectives become
`InfinitiveExpressionNode` values with no invented subject and remain `Partial`.
Infinitive actions are marked non-finite with unspecified tense, rather than asserted to be present tense.
For supported constructions such as `to help them adjust`, the infinitive's `BareComplement` contains
the second non-finite action and refers to the same controller entity as the object of `help`.
An ampersand between recognized noun phrases is retained as their coordination marker.
Coordinated prepositional modifiers retain their conjunction, as do coordinated infinitives;
infinitive nodes also retain the `to` marker. A shared-subject action can begin with a
prepositional lead-in, such as `and in 1927 published ...`. Incomplete coordinations remain unparsed.
Recognized terminal particles, including `on and on`, are stored as adverbial adjuncts;
when attached to an infinitive, they appear in its `Adjuncts`.
Reduced `while`/`when` clauses with an `-ing` verb expose `SharesSubject`; `because of` retains
both source markers in its prepositional modifier. These are grammatical heuristics, not semantic proof.
Unknown `-ed` words immediately following an auxiliary remain unparsed rather than being asserted
as objects. Colon ellipsis, complex introductions and quoted-speech attribution can still be partial,
unparsed or split across sentences.
The grammar parser and syntax records are public so individual stages can be inspected separately:

```csharp
var tokens = tokenizer.Tokenize("Birds fly.");
GrammarResult grammar = new GrammarParser().Parse(tokens);
SentenceParse? sentence = new SentenceParser(tokens).Parse();
DocumentNode document = new Parser().Parse(grammar);
IReadOnlyList<LiteralNode> literals = LiteralParser.Parse(tokens);
```

Create a new `SentenceParser` for each parse. `Parser.Parse(grammar)` accepts a complete
zero-based token stream; use `Parser.Parse(markdownTokenizer.Tokenize(markdown))` when Markdown
sections, lists and tables are needed. `EntityLinker.Link(document)` can also be called separately.

`DocumentNode.Text` and `DocumentNode.Tokens` retain the entire input exactly, including headings,
block syntax, separators, whitespace and unsupported content. Sentence tokens cover the prose
assigned to each sentence; they do not include enclosing document block markers. AST phrase tokens
can overlap, for example in contractions or nested modifiers; use document tokens for reconstruction.

### Document structures

- `SectionNode` contains a `HeadingNode` and ordered `Contents`. Markdown heading levels 1-6,
	including setext headings, nest under the nearest preceding lower-level section. A heading at
	the same or a higher level closes the current section. Content before the first heading remains
	directly under the document. Section locations extend to the next peer/ancestor heading or EOF.
- `ParagraphNode` contains sentences. `CodeBlockNode`, `MathBlockNode`, `TableBlockNode`, and
	`ImageBlockNode` preserve the block's original Markdown and source location. Code includes its
	info string; images include alt text and destination where available.
- `TableBlockNode` maps OfficeIMO's parsed pipe-table header, rows, cells, column and cell
	alignments, row/column spans, and skipped-row/column counts. Each cell retains its Markdown;
	cell and row locations are included when the Markdown library supplies source spans. Source-backed
	cells contain parsed sentences and literals as well as math. Cells without usable spans retain their
	Markdown and an `UnparsedReason`. The whole table retains exact original source, including escapes.
	Empty cells remain `TableCellNode` values with `IsEmpty` (`isEmpty` in JSON), not empty sentences.
	Cells containing only a dash are retained as source-backed cell data rather than English sentences.
	A cell's unparsed English does not by itself mean that its table structure failed to map.
	Nested tables are mapped when source spans are available. If a nested table or its math lacks
	a source span, the enclosing block remains intact and a `markdown-ast` warning reports the omission.
	`TableUnmappedNode` retains the original table or, when necessary, the explicitly marked enclosing
	block; partially skipped tables also expose this fallback.
- `MathExpressionNode` preserves source, notation and a source-located LaTeX syntax tree. A second
	`Structure` tree represents common mathematical forms such as fractions, roots, scripts, large
	operators and matrices. The structural parser does not expand macros, evaluate expressions,
	or assign mathematical meaning to identifiers. Unsupported commands or malformed expressions
	retain their syntax and report diagnostics; unknown-command detection is conservative and does
	not guarantee semantic completeness. Structural nodes do not have individual source offsets;
	use the lossless syntax tree for source mapping. `IsLossless` describes syntax coverage, not
	mathematical correctness.
	`MathUnmappedNode` preserves the expression source whenever its structure is unavailable or incomplete;
	when the source span is unavailable it explicitly retains the enclosing block instead.
- `OtherBlockNode` preserves recognized lists, quotations, thematic breaks, front matter, HTML,
	and other non-paragraph blocks as source text with a kind. Source-backed list items contain parsed
	sentences and literals; link-description pairs are represented as `AssociationNode` values,
	with leading list-item descriptions parsed as sentences.
	Missing item spans and unsupported continuations remain explicit unparsed ranges. Raw quotations,
	front matter, HTML and other unsupported blocks are also marked unparsed. Structural recognition
	depends on source spans supplied by OfficeIMO.
- `InlineNode` records source-backed links, images, numeric and Pandoc-style citations, inline code,
	and inline math. Links and images include labels/destinations where available. Inline nodes are
	available on the document and in their sentence, heading or other containing block. Math is
	recognized in `$...$`, `$$...$$`, `\(...\)`, `\[...\]`, supported LaTeX math environments,
	and `math` fences. Math in code chunks is not interpreted. No link is fetched, citation resolved,
	or code/math evaluated.
- Markdown links and images and raw HTML anchors and images expose their destinations. Raw HTML
	`<figure>` blocks expose their caption and image metadata as `FigureNode`; resources are never fetched.
- `UnparsedTextNode` is a UTF-16 source range, not a second copy of the input. When a sentence has
	a recognizable initial clause followed by unsupported text, the sentence contains the action
	followed by an unparsed continuation. Recovery can continue at a top-level semicolon, retaining
	later parsed clauses as well as the unparsed range. Semicolons inside quotations or balanced groups
	are not recovery boundaries, including when a quotation starts before the unparsed range.
	`Understood` remains false and the diagnostic
	remains present. `Status` distinguishes `Understood`, `Partial`, and `Unparsed`; analysis is heuristic.
	For sentence-level unparsed ranges and unsupported Markdown definition-list blocks, `Candidates`
	contains ordered `UnparsedCandidateNode` values
	for independently parseable snippets separated by punctuation, symbols, opaque content or line breaks.
	Their nested nodes are tentative alternatives, not recovered facts; they do not
	change sentence or document coverage status or enter the document entity index. They may overlap sentence literals or
	document annotations. Source text outside them remains unparsed, and code and other opaque tokens
	are never inspected. The scan considers at most 64 word-containing segments of at most 128 tokens each;
	`CandidateScanTruncated` indicates when a limit or a partially overlapping token prevents complete scanning.
	JSON includes the exact source `text` for both unparsed ranges and candidates, including unsupported
	blocks. Use `--json-locations` to include their UTF-16 locations as well.
- `AssociationNode` links a recognized URL or Markdown link to a same-line description after a
	spaced dash or colon. It preserves the separator and description tokens without fetching the URL.

`DocumentNode.Annotations` contains source-backed `GroupNode` values for balanced `()`, `[]`, `{}`
and `<>`, `SymbolNode` values, and unclassified `RelationCandidateNode` and
`SeparatedListCandidateNode` values. These are structural candidates, not confirmed meanings;
spaced dashes can indicate tentative relations, and spaced slashes can indicate tentative lists.
quoted list items respect escaped quotes, and mismatched groups do not form list candidates across
the malformed text. Unmatched delimiters remain in the original tokens. Annotations are scoped to source regions and
their JSON locations are always included. Opaque code and destinations are not interpreted.

Entity phrases can include unknown words, including multiword capitalized names. A lowercase unknown
can also be proposed as a noun head after a determiner, in an object position, or before a recognized
subject verb, including short multiword unknown subject phrases.
Such phrases have `IsInferred` set and keep their sentence `Partial`, even if no unparsed range remains;
they are not confirmed nouns or
identified entities. `ContainsUnknownWords` flags unknown words in any entity phrase, including
capitalized names, whose existing grammar status is unchanged. Unknown-word diagnostics and original
tokens remain available. A short standalone unknown phrase can be proposed as an inferred, partial
entity fragment; it is not classified or confirmed as a noun.

### Literals

Sentence `Literals` are source-backed annotations, independent of whether the sentence was fully
parsed. They do not replace tokens and do not imply entity identity or a semantic relationship.

- `NumberLiteralNode`: invariant decimal numbers, optional signs, comma thousands groups and
	scientific notation, within .NET `decimal` range. Other locale conventions are not inferred.
- `LiteralRangeNode`: two matching supported number, date, time, percentage, or temperature literals
	joined by the word `to`. Both source-backed endpoints remain independently available; a hyphen
	is not assumed to be a range, and ambiguous dates retain their candidates.
- `IdentifierLiteralNode`: conservative uppercase-led, hyphenated alphanumeric identifiers such as
	`CO-1` and `SCD-44F4-9180-05C756DE1186`. These are unclassified data, not resolved entities.
- `QuotedTextLiteralNode`: same-sentence, same-line balanced straight or curly double-quoted text,
	retaining delimiters and raw content. Other literals inside the quotation are also retained;
	unclosed, escaped, multiline and nested quotations are not generally interpreted.
- `PercentageLiteralNode`: a number followed by `%`, optionally separated by horizontal space.
	The value is in percentage points, so `10%` has value `10`.
- `TimeLiteralNode`: a valid `h:mm AM` or `h:mm PM` time, with optional space and case-insensitive
	AM/PM. Its value is a time of day without a date or time zone.
- `DateLiteralNode`: ISO-style `yyyy-MM-dd` and `yyyy/M/d`, numeric `M/d/yyyy` or `d/M/yyyy`,
	and English month-name dates with a four-digit year. Invalid dates are not dates. Numeric dates
	that could be either month-first or day-first retain both `Candidates`; `Value` is null until
	only one interpretation remains. No locale is guessed.
- `TemperatureLiteralNode`: signed or decimal values with `°C`, `°F`, `°K`, `K`, `Kelvin`, or
	`degree(s) Celsius/Fahrenheit/Kelvin`. The value and unit are retained without conversion.

Code, math, opaque destinations and numeric citations are excluded from literal recognition.
Dates without a year, unmarked or 24-hour times, currency, units other than temperature, locale-specific number
formats, other range forms, and complex mathematical expressions need dedicated future parsers. Numeric
substrings can still appear as number literals when a larger form is not recognized.

### Future Structures

The following are not yet interpreted beyond the source-backed nodes above:

- Fully structured nested quotations, callouts, footnotes and definitions.
- Non-pipe Pandoc tables, raw HTML tables in `.Rmd`, rich table captions and generated R output.
- Rich image captions, other embedded media and figure cross-references.
- Bibliography entries, citation targets, footnote targets and resolved links between sections.
- Complete TeX macro expansion, symbolic algebra, equation solving and language-specific code syntax.
- Other time formats, time zones, durations, currencies, measurements and locale-aware dates/numbers.
- Entity identity, cross-sentence references, document-level context and inferred semantic roles.

Implementations of these should preserve original text and offsets, distinguish uncertain from
resolved interpretations, and avoid treating code, math, URLs or citation keys as ordinary prose.

The internal grammar: every token appears exactly once in a sentence; even
whitespace-only input is retained. Blank lines split paragraphs and `.`, `...`,
`!`, and `?` end sentences using a simple punctuation heuristic. Abbreviations,
quoted text and other ambiguous cases are not linguistically resolved.
`SentenceParser` parses clauses and phrases using `TokenCursor` for token
navigation and lexical checks. Its cursor moves forward and uses lookahead for ambiguous phrases;
unsupported blocks are retained and recovery continues at a later boundary. A clause has a subject noun phrase, a verb phrase, an optional
object and prepositional phrases. Additional complete clauses joined by `and`, `or`, or `but`
are coordinations. Subordinate clauses nest up to 128 deep. An unsupported sentence yields an
`unparsed-sentence` diagnostic and may retain a parsed prefix.

The grammar recognizes noun/pronoun/number heads with determiners and adjectives,
a verb (optionally with auxiliaries), an optional noun phrase object,
prepositional phrases, and a nested `because` clause. Capitalized words can also act as noun heads when their
lexical matches do not include a determiner, verb, preposition, or conjunction;
unknown words still produce an unknown-word diagnostic. The parser chooses the
first eligible verb after a subject head, with limited lookahead for adjective-noun
subjects such as "the red bird sings", and retains lexical alternatives on each
token; when both following words can be nouns or verbs, that lookahead may compare
the candidate head's WordNet noun and verb sense counts. This is a heuristic, not reliable disambiguation. Prepositional phrases
are recorded at clause level without claiming whether they modify a verb or noun.
Some inverted questions, phrase coordinations and source-backed Markdown emphasis are recognized; other
unsupported structures may not be parsed as clauses. An unsupported sentence
retains all its tokens, includes an unparsed range, and produces an `unparsed-sentence`
diagnostic. Non-prose-only input does not produce that diagnostic.

Beyond plain clauses, the internal grammar recognizes verbless fragments such as headings
(`Introduction.`, `Reason for discrimination:`), leading
adverbs and comma-terminated prepositional phrases (`Indeed,`, `In many respects,`)
in `ClauseNode.LeadIns`, prepositional modifiers on the subject
(`NounPhraseNode.Modifiers`), adverbs inside verb phrases (`should not be lost`) and
bracketed citations such as `[1 - 3]`, which are skipped and stay attached to the
preceding sentence. Trailing `:`, `;` and `,` are tolerated.

`AstJson.Serialize(DocumentNode)` renders the original text, paragraphs, sentences, nested action
statements and diagnostics. By default it omits the token list; `--json-words` includes it with lexical
alternatives and `--json-locations` includes locations. The console runner writes JSON to `results.json`
(override with `--json-out <file>`) and accepts `--text "<sentence>"` for an ad-hoc sentence.
Inline and unparsed nodes include their exact source text; their locations are optional.
Locations are UTF-16 offsets into the **Markdown being processed**, not the
original HTML or LaTeX. Token text and locations reconstruct that Markdown
exactly, including whitespace and opaque content.

The JSON report has a version, an optional source reference per document, and
diagnostic records containing a code, message, text and location. Conversion
diagnostics are separate and use OfficeIMO's original-source location, when
available; they must not be interpreted as Markdown token offsets. Currently the
parser emits `unknown-word` and `unparsed-sentence` records. Unknown words
remain in the document and do not cause parsing to fail. Unsupported input formats and conversion errors fail
explicitly and are not represented as successful parse diagnostics.

`CorpusAnalyzer` can be used after parsing to aggregate token counts, unknown-word frequencies,
grammar-node and entity-mention counts, unparsed starts, heuristic word categories and a bounded
set of similar WordNet spellings. The console prints a short summary for documents that were
successfully read. Unknown words and similarity suggestions are not automatic classifications or
corrections. They may include names, abbreviations, variables or OCR artifacts.
Call `Observe(document)` after each real parse and `Complete(wordNet)` after the corpus has been
processed; the analyzer does not mutate the AST.

Run the focused tests with:

```powershell
dotnet test .\tests\HIVE.Tests.csproj
```

`WordMatcher` uses normalized, case-insensitive lookup, inflection exceptions and
WordNet-style suffix rules, accepting only known lemmas. Each matched `Word.Entry`
links to the loaded `WordNetEntry` and its meanings. A small built-in set covers
function words such as `the` and `she`, which WordNet does not comprehensively
cover; those matches have `Entry == null` and are labeled in console output.
Numeric-only WordNet lemmas such as `1000` remain in the database, but
`MatchWord` rejects inputs containing digits or punctuation.

Multiple possibilities are retained (`saw` can be a noun, the verb *saw*, or a
form of *see*). Contractions are kept intact but not expanded. Names, slang and
some contractions will remain unknown. Compounds can be looked up explicitly
with spaces or underscores but are not automatically merged across spaces.
Lexical alternatives are not resolved to a unique part of speech, tense or sense.

## Data provenance

Sentences in `sentences.json` include text from the test split of
[Universal Dependencies English GUM, release 2.18](https://github.com/UniversalDependencies/UD_English-GUM/tree/r2.18).
It is distributed under [CC BY-NC-SA 4.0](https://creativecommons.org/licenses/by-nc-sa/4.0/);
see its bundled [license and attribution notice](datasets/ud-english-gum-r2.18/LICENSE.txt).
The [original corpus file](datasets/ud-english-gum-r2.18/en_gum-ud-test.conllu)
retains document-level author and source metadata.

The bundled `english-wordnet-2025/oewn2025` contains
[Open English WordNet](https://en-word.net/) in the Princeton-compatible format.
The embedded headers attribute the Open English Wordnet team and state
[CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). They say "2023" despite
the folder name's "2025"; the precise release has not been independently verified.
Original data and embedded notices are unchanged.
