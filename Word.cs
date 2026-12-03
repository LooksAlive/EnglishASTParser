using System.Text;

namespace HIVE;

public interface IToken {}

public enum WordKind
{
	Noun,
	Verb,
	Adjective,
	Pronoun,
}

public enum WordFeature
{
	Base,
	Past,
	Present,
	Future,
	Progressive,
	Gerund,
	Plural,
	Singular
}

// Known Word
public class Word(int WordId, WordKind kind, WordFeature feature) : IToken
{
	public int WordId { get; } = WordId;
	public WordKind Kind { get; set; } = kind;
	public WordFeature Feature { get; } = feature;
}

public enum NumberKind
{
	Integer,
	Double,
	Special
}

public class Number(string text, NumberKind Kind) : IToken
{
	public string Text { get; } = text;
	public NumberKind Kind { get; } = Kind;
}

public enum PunctuationKind
{
	Comma,
	Dot,
	TrippleDot,
	QuestionMark,
	ExclamationMark,
	LParen, RParen,
	LBrace, RBrace,
	LBracket, RBracket 
}

public class PunctuationToken(PunctuationKind Kind) : IToken
{
	public PunctuationKind Kind { get; } = Kind;
}


// Unknown or some else
public class UnknownStringToken(string text) : IToken
{
	public string Text { get; } = text;
}

public struct Location
{
	public int start { get; set; }
	public int end  { get; set; }
}

public class Sentence(Location loc)
{
	public Location loc { get; } = loc;
}

public class WordMatcher
{
	private IEnumerable<IToken>? Words { get; } = null;
	private bool _anyWordChanged = false;
	private string? _path = null;

	public WordMatcher(string path)
	{
		_path = path;
	}
	
	public void ReadWords()
	{
		
	}
	
	public void WriteWords()
	{
		if (!_anyWordChanged) return;
		// write to path		
		
		_anyWordChanged = false;
	}

	/*public Word? MatchWord(string word)
	{
		if (Words == null) return null;

		return Words.FirstOrDefault(w => w.Text == word);
	}
	*/
}

public class Tokenizer
{
	public IEnumerable<string> Tokenize(string text)
	{
		if (string.IsNullOrEmpty(text)) yield break;

		var buffer = new StringBuilder();

		foreach (var c in text)
		{
			if (char.IsWhiteSpace(c))
			{
				if (buffer.Length > 0)
				{
					yield return buffer.ToString();
					buffer.Clear();
				}
				continue;
			}

			// Logic: Group letters together as words, digits as numbers,
			// and treat every single other character as a unique token.
			if (char.IsLetter(c))
			{
				if (buffer.Length > 0 && !char.IsLetter(buffer[0]))
				{
					yield return buffer.ToString();
					buffer.Clear();
				}
				buffer.Append(c);
			}
			else if (char.IsDigit(c))
			{
				if (buffer.Length > 0 && !char.IsDigit(buffer[0]))
				{
					yield return buffer.ToString();
					buffer.Clear();
				}
				buffer.Append(c);
			}
			else
			{
				// It's a symbol/punctuation (.,?!@#$% etc.)
				if (buffer.Length > 0)
				{
					yield return buffer.ToString();
					buffer.Clear();
				}
				yield return c.ToString();
			}
		}

		if (buffer.Length > 0) yield return buffer.ToString();
	}
}
