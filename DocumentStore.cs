using Microsoft.Data.Sqlite;

namespace HIVE;

public sealed record StoredDocument(long Id, string Source, int SentenceCount, int EntityCount);
public sealed record StoredEntityCandidate(long DocumentId, string Source, int MentionId, string Text, Location Location);

public sealed class DocumentStore : IDisposable
{
    private const int ApplicationId = 1212765765;
    private readonly SqliteConnection _connection;

    public DocumentStore(string path, bool create = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        if (create)
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite,
            ForeignKeys = true,
            Pooling = false
        }.ToString());
        try
        {
            _connection.Open();
            Initialize(create);
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    private void Initialize(bool create)
    {
        using var transaction = _connection.BeginTransaction();
        using var versionCommand = _connection.CreateCommand();
        versionCommand.Transaction = transaction;
        versionCommand.CommandText = "PRAGMA user_version";
        var version = Convert.ToInt32(versionCommand.ExecuteScalar());
        versionCommand.CommandText = "PRAGMA application_id";
        var applicationId = Convert.ToInt32(versionCommand.ExecuteScalar());
        if (version == 0 && create)
        {
            using var check = _connection.CreateCommand();
            check.Transaction = transaction;
            check.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name NOT LIKE 'sqlite_%'";
            if (applicationId != 0 || Convert.ToInt64(check.ExecuteScalar()) != 0)
                throw new InvalidDataException("The database is not an empty HIVE document store.");
            using var schema = _connection.CreateCommand();
            schema.Transaction = transaction;
            schema.CommandText = """
                CREATE TABLE documents (
                    id INTEGER PRIMARY KEY,
                    source TEXT NOT NULL,
                    source_key TEXT NOT NULL UNIQUE,
                    text TEXT NOT NULL,
                    ast_json TEXT NOT NULL
                );
                CREATE TABLE sentences (
                    document_id INTEGER NOT NULL REFERENCES documents(id),
                    ordinal INTEGER NOT NULL,
                    start INTEGER NOT NULL,
                    length INTEGER NOT NULL,
                    status TEXT NOT NULL,
                    PRIMARY KEY (document_id, ordinal)
                );
                CREATE TABLE entities (
                    document_id INTEGER NOT NULL REFERENCES documents(id),
                    mention_id INTEGER NOT NULL,
                    start INTEGER NOT NULL,
                    length INTEGER NOT NULL,
                    text TEXT NOT NULL,
                    surface_key TEXT,
                    PRIMARY KEY (document_id, mention_id)
                );
                CREATE INDEX entities_surface_key ON entities(surface_key);
                PRAGMA application_id = 1212765765;
                PRAGMA user_version = 1;
                """;
            schema.ExecuteNonQuery();
        }
        else if (version != 1 || applicationId != ApplicationId)
            throw new InvalidDataException($"Unsupported HIVE document store schema version: {version}.");
        transaction.Commit();
    }

    public bool Import(string source, DocumentNode document, string? sourceKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentNullException.ThrowIfNull(document);
        sourceKey ??= source;
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceKey);
        using var transaction = _connection.BeginTransaction();
        using var existing = _connection.CreateCommand();
        existing.Transaction = transaction;
        existing.CommandText = "SELECT 1 FROM documents WHERE source_key = $key";
        existing.Parameters.AddWithValue("$key", sourceKey);
        if (existing.ExecuteScalar() is not null)
        {
            transaction.Commit();
            return false;
        }
        using var insert = _connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO documents(source, source_key, text, ast_json) VALUES ($source, $key, $text, $ast)
            ON CONFLICT(source_key) DO NOTHING;
            """;
        insert.Parameters.AddWithValue("$source", source);
        insert.Parameters.AddWithValue("$key", sourceKey);
        insert.Parameters.AddWithValue("$text", document.Text);
        insert.Parameters.AddWithValue("$ast", AstJson.Serialize(document,
            new AstJsonOptions(IncludeLocations: true, IncludeWords: true), indented: false));
        if (insert.ExecuteNonQuery() == 0)
        {
            transaction.Commit();
            return false;
        }
        using var idCommand = _connection.CreateCommand();
        idCommand.Transaction = transaction;
        idCommand.CommandText = "SELECT last_insert_rowid()";
        var id = (long)idCommand.ExecuteScalar()!;
        var ordinal = 0;
        foreach (var sentence in document.Sentences)
        {
            using var command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO sentences VALUES ($id, $ordinal, $start, $length, $status)";
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$ordinal", ordinal++);
            command.Parameters.AddWithValue("$start", sentence.Location.Start);
            command.Parameters.AddWithValue("$length", sentence.Location.Length);
            command.Parameters.AddWithValue("$status", sentence.Status.ToString());
            command.ExecuteNonQuery();
        }
        foreach (var entity in document.Entities)
        {
            using var command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO entities VALUES ($id, $mention, $start, $length, $text, $key)";
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$mention", entity.MentionId);
            command.Parameters.AddWithValue("$start", entity.Location.Start);
            command.Parameters.AddWithValue("$length", entity.Location.Length);
            command.Parameters.AddWithValue("$text", entity.Text);
            var key = entity.Head is null || TokenCursor.HasKind(entity.Head, WordKind.Pronoun)
                ? null : EntityLinker.SurfaceKey(entity, false).ToUpperInvariant();
            command.Parameters.AddWithValue("$key", (object?)key ?? DBNull.Value);
            command.ExecuteNonQuery();
        }
        transaction.Commit();
        return true;
    }

    public IReadOnlyList<StoredDocument> Documents()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT d.id, d.source,
                (SELECT COUNT(*) FROM sentences s WHERE s.document_id = d.id),
                (SELECT COUNT(*) FROM entities e WHERE e.document_id = d.id)
            FROM documents d ORDER BY d.id
            """;
        using var reader = command.ExecuteReader();
        var documents = new List<StoredDocument>();
        while (reader.Read())
            documents.Add(new StoredDocument(reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3)));
        return documents;
    }

    public IReadOnlyList<StoredEntityCandidate> FindCandidates(long documentId, int mentionId)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT d.id, d.source, candidate.mention_id, candidate.text, candidate.start, candidate.length
            FROM entities original
            JOIN entities candidate ON candidate.surface_key = original.surface_key AND candidate.document_id != original.document_id
            JOIN documents d ON d.id = candidate.document_id
            WHERE original.document_id = $id AND original.mention_id = $mention
            ORDER BY d.id, candidate.mention_id
            """;
        command.Parameters.AddWithValue("$id", documentId);
        command.Parameters.AddWithValue("$mention", mentionId);
        using var reader = command.ExecuteReader();
        var candidates = new List<StoredEntityCandidate>();
        while (reader.Read())
            candidates.Add(new StoredEntityCandidate(reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2),
                reader.GetString(3), new Location(reader.GetInt32(4), reader.GetInt32(5))));
        return candidates;
    }

    public void Dispose() => _connection.Dispose();
}
