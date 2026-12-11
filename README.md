# EnglishASTParser

An English-language parser project targeting a readable AST, built with .NET 10.
Current stage: read the local WordNet database, tokenize sentences and identify
possible words. This is not yet a grammatical parser.

## Run and inspect sentences

```powershell
dotnet run --project .\HIVE.csproj
```

Edit [sentences.json](sentences.json), a JSON array of sentence strings, then run
the program. `Main` loads this file and WordNet once, processes each sentence,
and exits. There is no console input, command-line input or test project.
The sentence file is copied to build/publish output alongside the application.
Missing or malformed JSON, an empty array, and null/blank sentences produce an
explicit error and nonzero exit code.

For each sentence, output shows the sentence, its tokens, and a short list of
recognized tokens. Recognition means at least one lexical match, not a
context-resolved part of speech. WordNet definitions and relations remain loaded
but are not printed.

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

`Tokenizer` walks characters directly, splitting on spaces, tabs, newlines and
special characters. It groups letters into words and digits into numbers.
Internal apostrophes/hyphens stay with words (`can't`, `well-known`); trailing
apostrophes are separate. Decimal numbers, comma thousands groups and scientific
notation are supported. Punctuation/symbols are retained, including grouped
`...` and `--`. No regular expressions are used.

Token rules are string extensions in `TokenizerExtensions.cs`. Add a rule to
the ordered checks in `Tokenizer.Tokenize` before the punctuation/symbol
fallback. A `TryRead` rule advances the UTF-16 position on success and leaves it
unchanged when it does not match; the caller invokes rules only within the text.

Each token has the exact source `Text`, a `Location` (`Start`, `Length`, exclusive
`End`, in UTF-16 indices), a `Kind` and its possible `Words`:

- `Word`: found in WordNet or the explicitly separate built-in function-word set.
- `UnknownWord`: letter text with no lexical match; no guessed classification.
- `Number`, `Punctuation`, `Symbol`: non-word tokens.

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
