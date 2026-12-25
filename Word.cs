namespace HIVE;

public enum TokenKind
{
    Word,
    UnknownWord,
    Number,
    Punctuation,
    Symbol,
    Whitespace,
    Opaque,
    Formatting
}

// Offsets are UTF-16 indices into the original input; End is exclusive.
public readonly record struct Location(int Start, int Length)
{
    public int End => Start + Length;
}

public sealed record Token(string Text, TokenKind Kind, Location Location)
{
    public IReadOnlyList<Word> Words { get; init; } = [];
}

internal static class TokenText
{
    public static string Visible(IEnumerable<Token> tokens) =>
        string.Concat(tokens.Where(token => token.Kind != TokenKind.Formatting).Select(token => token.Text));
}

public enum WordKind
{
    Noun,
    Verb,
    Adjective,
    Pronoun,
    Adverb,
    Determiner,
    Preposition,
    Conjunction,
    Particle
}

// A lexical possibility, not a contextually resolved part of speech or sense.
public sealed record Word(string Lemma, WordKind Kind, WordNetEntry? Entry);
