# EnglishASTParser

An English-language parser project targeting a readable AST, built with .NET 10.
Current stage: read the local WordNet database, convert documents to Markdown,
and build a structural AST with lexical matches. Grammatical roles are not yet
parsed.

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

For each document, output shows its text, non-whitespace tokens, recognized
tokens, and an AST summary. Recognition means at least one lexical match, not a
context-resolved part of speech. WordNet definitions and relations remain loaded
but are not printed.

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
Locations are UTF-16 offsets into the **Markdown being processed**, not the
original HTML or LaTeX. Token text and locations reconstruct that Markdown
exactly, including whitespace and opaque content.

The JSON report has a version, an optional source reference per document, and
diagnostic records containing a code, message, text and location. Conversion
diagnostics are separate and use OfficeIMO's original-source location, when
available; they must not be interpreted as Markdown token offsets. Currently the
parser emits `unknown-word` records; the same structure can represent unparsed
spans when grammatical parsing is added. Unknown words remain in the AST and do
not cause parsing to fail. Unsupported input formats and conversion errors fail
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
No contextual part of speech, tense, sense or sentence grammar is claimed yet.

## Data provenance

The bundled `english-wordnet-2025/oewn2025` contains
[Open English WordNet](https://en-word.net/) in the Princeton-compatible format.
The embedded headers attribute the Open English Wordnet team and state
[CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). They say "2023" despite
the folder name's "2025"; the precise release has not been independently verified.
Original data and embedded notices are unchanged.
