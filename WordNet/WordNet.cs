using System.Collections.ObjectModel;
using System.Text;

namespace HIVE;

// Offsets are identifiers within a part-of-speech file, not globally unique IDs.
public readonly record struct WordNetSynsetId(int Offset, WordKind Kind);

public enum AdjectivePosition
{
    Attributive,
    Predicative,
    ImmediatelyPostnominal
}

public sealed record WordNetSynsetWord(string Lemma, int LexicalId, AdjectivePosition? Position)
{
    public string Text => Lemma.Replace('_', ' ');
}

// Word numbers are one-based; zero means the relation applies to the whole synset.
public sealed record WordNetPointer(
    string Symbol,
    WordNetSynsetId Target,
    int SourceWordNumber,
    int TargetWordNumber);

public sealed record WordNetVerbFrame(int FrameNumber, int WordNumber);

public sealed record WordNetSynset(
    WordNetSynsetId Id,
    int LexicographerFileNumber,
    bool IsAdjectiveSatellite,
    IReadOnlyList<WordNetSynsetWord> Words,
    IReadOnlyList<WordNetPointer> Pointers,
    IReadOnlyList<WordNetVerbFrame> VerbFrames,
    string Gloss);

public sealed record WordNetEntry(
    string Lemma,
    WordKind Kind,
    IReadOnlyList<string> PointerSymbols,
    int TaggedSenseCount,
    IReadOnlyList<WordNetSynset> Synsets);

public sealed record WordNetSense(
    string Key,
    WordNetSynset Synset,
    int SenseNumber,
    int TagCount);

public sealed record WordNetException(
    string InflectedForm,
    WordKind Kind,
    IReadOnlyList<string> Lemmas);

public sealed class WordNetDatabase
{
    public IReadOnlyDictionary<WordNetSynsetId, WordNetSynset> Synsets { get; }
    public IReadOnlyDictionary<(string Lemma, WordKind Kind), WordNetEntry> Entries { get; }
    public IReadOnlyDictionary<string, WordNetSense> Senses { get; }
    public IReadOnlyDictionary<(string Form, WordKind Kind), WordNetException> Exceptions { get; }

    internal WordNetDatabase(
        Dictionary<WordNetSynsetId, WordNetSynset> synsets,
        Dictionary<(string, WordKind), WordNetEntry> entries,
        Dictionary<string, WordNetSense> senses,
        Dictionary<(string, WordKind), WordNetException> exceptions)
    {
        Synsets = new ReadOnlyDictionary<WordNetSynsetId, WordNetSynset>(synsets);
        Entries = new ReadOnlyDictionary<(string, WordKind), WordNetEntry>(entries);
        Senses = new ReadOnlyDictionary<string, WordNetSense>(senses);
        Exceptions = new ReadOnlyDictionary<(string, WordKind), WordNetException>(exceptions);
    }

    internal static string Normalize(string text) =>
        text.Normalize(NormalizationForm.FormC).ToLowerInvariant()
            .Replace('\u2019', '\'').Replace('\u02BC', '\'')
            .Replace('\u2010', '-').Replace('\u2011', '-').Replace(' ', '_');
}
