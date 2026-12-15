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

Output shows up to three passed and three failed examples, followed by totals
and percentages. Each JSON entry (or the entire `--input` document) counts as
one item. It passes when the parser returns exactly one sentence with a clause;
multiple detected sentences or no clause count as failure. Unknown-word
diagnostics alone do not cause failure. This measures coverage, not whether
the AST is linguistically correct. Examples show their text, tokens, recognized
words, AST summary and diagnostics. Recognition means at least one lexical
match, not a context-resolved part of speech. WordNet definitions and relations
remain loaded but are not printed.

To read a file instead and optionally write diagnostics:

```powershell
dotnet run --project .\HIVE.csproj -- --input .\document.md --report .\failures.json
```

`--input` supports UTF-8 `.txt`, `.md`/`.markdown`, `.html`/`.htm`, and `.tex`.
Without it, the bundled sentence list is used. `--report` is optional and
requires a **new** file; existing files are never overwritten. Reports can
contain source paths and input excerpts, so choose the destination accordingly.
No report is written unless requested.

Markdown is retained as supplied; plain text is treated as Markdown. HTML and
LaTeX are converted to Markdown using `OfficeIMO.Markdown.Html` and
`OfficeIMO.Latex.Markdown`. The latter uses `OfficeIMO.Latex`'s bounded LaTeX
profile: it does not compile TeX, execute commands, load packages or resolve
external bibliography files. Unsupported LaTeX is retained as source when the
converter supports that fallback. Malformed LaTeX with parse errors is retained
as an opaque LaTeX block instead of projecting a partial document.

Conversion can simplify or omit features. OfficeIMO diagnostics are printed to
stderr and included in an explicitly requested JSON report. In particular,
OfficeIMO currently projects LaTeX citations as visible bracketed keys and
reports loss of bibliography styling; those projected keys can be tokenized as
words. Pandoc-style `[@key]` citations and BibTeX code fences remain opaque.
Standalone `.bib`, PDF and Word files are not yet supported.

## How the downloaded WordNet is read

`WordNetReader.Read(directory)` reads the existing files directly as UTF-8.
No downloads, regexes, external libraries or generated dictionaries are needed.
The result is a `WordNetDatabase` containing explicit C# structures from
[WordNet.cs](WordNet.cs):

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
characters as tokens. It groups letters into words and digits into numbers.
Internal apostrophes/hyphens stay with words (`can't`, `well-known`); trailing
apostrophes are separate. Decimal numbers, comma thousands groups and scientific
notation are supported. Punctuation/symbols are retained, including grouped
`...` and `--`. No regular expressions are used.

Token rules are string extensions in `TokenizerExtensions.cs`. Add a rule to
the ordered checks in `Tokenizer.Tokenize` before the punctuation/symbol
fallback. A `TryRead` rule advances the UTF-16 position on success and leaves it
unchanged when it does not match; the caller invokes rules only within the text.

For documents, `MarkdownTokenizer` uses OfficeIMO's Markdown parser to keep
code, math, front matter, raw HTML and link/image destinations as opaque tokens.
Pandoc-style `[@key]` citations are also opaque. These tokens remain in the
stream but their contents are not matched as English words. Other Markdown
syntax remains in the stream as ordinary tokens. Markdown's structural meaning
is not yet represented in the AST; the current parser still uses its simple
paragraph and sentence heuristics.

Each token has the exact source `Text`, a `Location` (`Start`, `Length`, exclusive
`End`, in UTF-16 indices), a `Kind` and its possible `Words`:

- `Word`: found in WordNet or the explicitly separate built-in function-word set.
- `UnknownWord`: letter text with no lexical match; no guessed classification.
- `Number`, `Punctuation`, `Symbol`, `Whitespace`, `Opaque`: non-word tokens.

`Parser.Parse(tokens)` consumes the complete, contiguous token stream in order
and returns a `ParseResult` containing `DocumentNode`, `ParagraphNode`, and
`SentenceNode` objects. Every token appears exactly once in a sentence; even
whitespace-only input is retained. Blank lines split paragraphs and `.`, `...`,
`!`, and `?` end sentences using a simple punctuation heuristic. Abbreviations,
quoted text and other ambiguous cases are not linguistically resolved.
Sentence detection is separate from the token-by-token descending parser.
`SentenceParser` parses clauses and phrases using `TokenCursor` for token
navigation and lexical checks. For a supported sentence, `SentenceNode.Clause`
contains a subject noun phrase, a verb phrase, an optional object noun phrase,
and zero or more prepositional phrases, each containing a preposition and a
noun phrase. Additional complete clauses joined by `and`, `or`, or `but` are
available in `SentenceNode.Coordinations`. A clause can also contain a nested
`because` clause; nesting is limited to 128 clauses. For example, `Peter has one god.`
gives `Peter`, `has`, and `one god`. Phrase spans exclude surrounding whitespace
and sentence punctuation; `SentenceNode.Tokens` retains the complete source.

The grammar recognizes noun/pronoun/number heads with determiners and adjectives,
a verb (optionally with auxiliaries), an optional noun phrase object,
prepositional phrases, and a nested `because` clause. Capitalized words can also act as noun heads when their
lexical matches do not include a determiner, verb, preposition, or conjunction;
unknown words still produce an unknown-word diagnostic. The parser chooses the
first eligible verb after a subject head and retains lexical alternatives on each
token; this is a heuristic, not reliable disambiguation. Prepositional phrases
are recorded at clause level without claiming whether they modify a verb or noun.
Inverted questions, coordination within a phrase, inline Markdown formatting and other
unsupported structures are not parsed as clauses. An unsupported sentence
retains all its tokens, has a null `Clause` and `Fragment`, and produces an `unparsed-sentence`
diagnostic. Non-prose-only input does not produce that diagnostic.

Beyond plain clauses, the parser recognizes verbless fragments such as headings
(`Introduction.`, `Reason for discrimination:`) in `SentenceNode.Fragment`, leading
adverbs and comma-terminated prepositional phrases (`Indeed,`, `In many respects,`)
in `ClauseNode.LeadIns`, prepositional modifiers on the subject
(`NounPhraseNode.Modifiers`), adverbs inside verb phrases (`should not be lost`) and
bracketed citations such as `[1 - 3]`, which are skipped and stay attached to the
preceding sentence. Trailing `:`, `;` and `,` are tolerated.

All nodes derive from `SyntaxNode`. Noun phrases expose an explicit `Head`, `Determiners`,
`Adjectives` (premodifiers) and list `Conjuncts`; clauses expose post-verb `Arguments` with a
`GrammaticalRole` (`DirectObject`, `IndirectObject`, `SubjectComplement`, ...); subordinate clauses
carry a `SubordinationType` (`Content`, `Relative`, `Adverbial`, `Interrogative`).
`SyntaxWalker.NounPhrases(sentence)` returns a flat, reading-order list of the sentence's noun
phrases (also emitted as `mentions` in the JSON) for linking entities across sentences.

`AstJson.Serialize(ParseResult)` renders the tree as JSON with a `type` per node
(`Document`, `Sentence`, `Clause`, `Fragment`, `NounPhrase`, `Token`, ...). By default
only structure is emitted; word details and locations are opt-in via
`AstJsonOptions(IncludeWords, IncludeLocations)`. The console runner prints this JSON
and accepts `--json-words`, `--json-locations` and `--text "<sentence>"` (parse one
ad-hoc sentence).
Locations are UTF-16 offsets into the **Markdown being processed**, not the
original HTML or LaTeX. Token text and locations reconstruct that Markdown
exactly, including whitespace and opaque content.

The JSON report has a version, an optional source reference per document, and
diagnostic records containing a code, message, text and location. Conversion
diagnostics are separate and use OfficeIMO's original-source location, when
available; they must not be interpreted as Markdown token offsets. Currently the
parser emits `unknown-word` and `unparsed-sentence` records. Unknown words
remain in the AST and do not cause parsing to fail. Unsupported input formats and conversion errors fail
explicitly and are not represented as successful parse diagnostics.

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
