using System.Text;
using System.Security.Cryptography;

namespace HIVE;

public sealed record WordNetLoadResult(WordNetDatabase Database, bool CacheHit, string? CacheNotice);

public static class WordNetCache
{
    private const int Magic = 0x48495645;
    private const int Version = 2;
    private const int ChecksumLength = 32;
    private const int MaxRecords = 2_000_000;
    private const int MaxStringBytes = 16 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly string[] Files =
    [
        "data.noun", "data.verb", "data.adj", "data.adv", "index.noun", "index.verb", "index.adj", "index.adv",
        "noun.exc", "verb.exc", "adj.exc", "adv.exc", "index.sense"
    ];

    public static WordNetLoadResult Read(string directory, string cachePath, bool rebuild = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(cachePath);
        ValidateCachePath(directory, cachePath);
        if (!rebuild && TryRead(directory, cachePath, out var cached))
            return new WordNetLoadResult(cached!, true, null);

        var sourceState = SourceState(directory);
        var database = WordNetReader.Read(directory);
        if (!sourceState.SequenceEqual(SourceState(directory)))
            return new WordNetLoadResult(database, false, "WordNet source changed while reading; cache was not written.");
        try
        {
            Write(directory, cachePath, database, sourceState);
            return new WordNetLoadResult(database, false, null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new WordNetLoadResult(database, false, exception.Message);
        }
    }

    internal static bool TryRead(string directory, string cachePath, out WordNetDatabase? database)
    {
        database = null;
        try
        {
            using var stream = File.OpenRead(cachePath);
            using var reader = new BinaryReader(stream, Utf8);
            if (!VerifyChecksum(stream)) return false;
            if (reader.ReadInt32() != Magic || reader.ReadInt32() != Version || ReadText(reader) != Path.GetFullPath(directory))
                return false;
            foreach (var file in Files)
            {
                var info = new FileInfo(Path.Combine(directory, file));
                if (!info.Exists || reader.ReadInt64() != info.Length || reader.ReadInt64() != info.LastWriteTimeUtc.Ticks)
                    return false;
            }

            var synsets = new Dictionary<WordNetSynsetId, WordNetSynset>();
            var synsetCount = ReadCount(reader);
            for (var index = 0; index < synsetCount; index++)
            {
                var id = ReadId(reader);
                var lexicographer = reader.ReadInt32();
                var satellite = reader.ReadBoolean();
                var words = ReadArray(reader, item => new WordNetSynsetWord(ReadText(item), item.ReadInt32(), ReadPosition(item)));
                var pointers = ReadArray(reader, item => new WordNetPointer(ReadText(item), ReadId(item), item.ReadInt32(), item.ReadInt32()));
                var frames = ReadArray(reader, item => new WordNetVerbFrame(item.ReadInt32(), item.ReadInt32()));
                synsets.Add(id, new WordNetSynset(id, lexicographer, satellite, words, pointers, frames, ReadText(reader)));
            }

            var entries = new Dictionary<(string, WordKind), WordNetEntry>();
            var entryCount = ReadCount(reader);
            for (var index = 0; index < entryCount; index++)
            {
                var lemma = ReadText(reader);
                var kind = ReadKind(reader);
                var symbols = ReadArray(reader, ReadText);
                var tagged = reader.ReadInt32();
                var meanings = ReadArray(reader, item => synsets[ReadId(item)]);
                entries.Add((WordNetDatabase.Normalize(lemma), kind), new WordNetEntry(lemma, kind, symbols, tagged, meanings));
            }

            var senses = new Dictionary<string, WordNetSense>(StringComparer.Ordinal);
            var senseCount = ReadCount(reader);
            for (var index = 0; index < senseCount; index++)
            {
                var key = ReadText(reader);
                senses.Add(key, new WordNetSense(key, synsets[ReadId(reader)], reader.ReadInt32(), reader.ReadInt32()));
            }

            var exceptions = new Dictionary<(string, WordKind), WordNetException>();
            var exceptionCount = ReadCount(reader);
            for (var index = 0; index < exceptionCount; index++)
            {
                var form = ReadText(reader);
                var kind = ReadKind(reader);
                var lemmas = ReadArray(reader, ReadText);
                exceptions.Add((WordNetDatabase.Normalize(form), kind), new WordNetException(form, kind, lemmas));
            }
            if (stream.Position != stream.Length - ChecksumLength) return false;
            database = new WordNetDatabase(synsets, entries, senses, exceptions);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or
            FormatException or OverflowException or KeyNotFoundException)
        {
            return false;
        }
    }

    internal static void Write(string directory, string cachePath, WordNetDatabase database)
        => Write(directory, cachePath, database, SourceState(directory));

    private static void Write(string directory, string cachePath, WordNetDatabase database, (long Length, long Modified)[] sourceState)
    {
        ValidateCachePath(directory, cachePath);
        if (!sourceState.SequenceEqual(SourceState(directory)))
            throw new IOException("WordNet source changed before the cache could be written.");
        var fullPath = Path.GetFullPath(cachePath);
        var exists = File.Exists(fullPath);
        if (exists && !HasCacheHeader(fullPath))
            throw new IOException("The cache path contains an unrecognized file and will not be overwritten.");
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var temporary = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new BinaryWriter(stream, Utf8))
            {
                writer.Write(Magic);
                writer.Write(Version);
                WriteText(writer, Path.GetFullPath(directory));
                foreach (var file in sourceState)
                {
                    writer.Write(file.Length);
                    writer.Write(file.Modified);
                }

                writer.Write(database.Synsets.Count);
                foreach (var synset in database.Synsets.Values)
                {
                    WriteId(writer, synset.Id);
                    writer.Write(synset.LexicographerFileNumber);
                    writer.Write(synset.IsAdjectiveSatellite);
                    WriteArray(writer, synset.Words, (item, word) =>
                    {
                        WriteText(item, word.Lemma);
                        item.Write(word.LexicalId);
                        item.Write(word.Position is { } position ? (int)position : -1);
                    });
                    WriteArray(writer, synset.Pointers, (item, pointer) =>
                    {
                        WriteText(item, pointer.Symbol);
                        WriteId(item, pointer.Target);
                        item.Write(pointer.SourceWordNumber);
                        item.Write(pointer.TargetWordNumber);
                    });
                    WriteArray(writer, synset.VerbFrames, (item, frame) => { item.Write(frame.FrameNumber); item.Write(frame.WordNumber); });
                    WriteText(writer, synset.Gloss);
                }

                writer.Write(database.Entries.Count);
                foreach (var entry in database.Entries.Values)
                {
                    WriteText(writer, entry.Lemma);
                    writer.Write((int)entry.Kind);
                    WriteArray(writer, entry.PointerSymbols, WriteText);
                    writer.Write(entry.TaggedSenseCount);
                    WriteArray(writer, entry.Synsets, (item, synset) => WriteId(item, synset.Id));
                }

                writer.Write(database.Senses.Count);
                foreach (var sense in database.Senses.Values)
                {
                    WriteText(writer, sense.Key);
                    WriteId(writer, sense.Synset.Id);
                    writer.Write(sense.SenseNumber);
                    writer.Write(sense.TagCount);
                }

                writer.Write(database.Exceptions.Count);
                foreach (var exception in database.Exceptions.Values)
                {
                    WriteText(writer, exception.InflectedForm);
                    writer.Write((int)exception.Kind);
                    WriteArray(writer, exception.Lemmas, WriteText);
                }
            }
            using (var stream = new FileStream(temporary, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var checksum = SHA256.HashData(stream);
                stream.Write(checksum);
                stream.Flush(flushToDisk: true);
            }
            if (!sourceState.SequenceEqual(SourceState(directory)))
                throw new IOException("WordNet source changed while the cache was being written.");
            File.Move(temporary, fullPath, overwrite: exists);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static void WriteId(BinaryWriter writer, WordNetSynsetId id) { writer.Write(id.Offset); writer.Write((int)id.Kind); }

    private static bool HasCacheHeader(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length < sizeof(int)) return false;
        using var reader = new BinaryReader(stream, Utf8);
        return reader.ReadInt32() == Magic;
    }

    private static void ValidateCachePath(string directory, string cachePath)
    {
        var target = Path.GetFullPath(cachePath);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (Files.Any(file => string.Equals(target, Path.GetFullPath(Path.Combine(directory, file)), comparison)))
            throw new ArgumentException("The cache path must not overwrite a WordNet source file.", nameof(cachePath));
    }

    private static (long Length, long Modified)[] SourceState(string directory) => Files.Select(file =>
    {
        var info = new FileInfo(Path.Combine(directory, file));
        return (info.Length, info.LastWriteTimeUtc.Ticks);
    }).ToArray();

    private static bool VerifyChecksum(FileStream stream)
    {
        if (stream.Length < ChecksumLength) return false;
        var length = stream.Length - ChecksumLength;
        stream.Position = length;
        var expected = new byte[ChecksumLength];
        stream.ReadExactly(expected);
        stream.Position = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        var remaining = length;
        while (remaining > 0)
        {
            var read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (read == 0) return false;
            hash.AppendData(buffer, 0, read);
            remaining -= read;
        }
        var valid = CryptographicOperations.FixedTimeEquals(expected, hash.GetHashAndReset());
        stream.Position = 0;
        return valid;
    }
    private static WordNetSynsetId ReadId(BinaryReader reader) => new(reader.ReadInt32(), ReadKind(reader));
    private static WordKind ReadKind(BinaryReader reader)
    {
        var kind = (WordKind)reader.ReadInt32();
        if (kind is not (WordKind.Noun or WordKind.Verb or WordKind.Adjective or WordKind.Adverb))
            throw new InvalidDataException("Invalid WordNet part of speech in cache.");
        return kind;
    }
    private static AdjectivePosition? ReadPosition(BinaryReader reader)
    {
        var value = reader.ReadInt32();
        if (value == -1) return null;
        if (!Enum.IsDefined((AdjectivePosition)value)) throw new InvalidDataException("Invalid adjective position in cache.");
        return (AdjectivePosition)value;
    }
    private static int ReadCount(BinaryReader reader)
    {
        var count = reader.ReadInt32();
        if (count < 0 || count > MaxRecords || count > (reader.BaseStream.Length - reader.BaseStream.Position) / sizeof(int))
            throw new InvalidDataException("Invalid record count in WordNet cache.");
        return count;
    }
    private static T[] ReadArray<T>(BinaryReader reader, Func<BinaryReader, T> read)
    {
        var count = ReadCount(reader);
        var values = new T[count];
        for (var index = 0; index < count; index++) values[index] = read(reader);
        return values;
    }
    private static void WriteArray<T>(BinaryWriter writer, IReadOnlyList<T> values, Action<BinaryWriter, T> write)
    {
        writer.Write(values.Count);
        foreach (var value in values) write(writer, value);
    }
    private static string ReadText(BinaryReader reader)
    {
        var length = reader.ReadInt32();
        if (length < 0 || length > MaxStringBytes || length > reader.BaseStream.Length - reader.BaseStream.Position)
            throw new InvalidDataException("Invalid string length in WordNet cache.");
        return Utf8.GetString(reader.ReadBytes(length));
    }
    private static void WriteText(BinaryWriter writer, string value)
    {
        var bytes = Utf8.GetBytes(value);
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }
}