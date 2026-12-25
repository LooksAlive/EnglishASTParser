using System.Text.Json;
using HIVE;
using Microsoft.Data.Sqlite;
using Xunit;

public sealed class DocumentStoreTests
{
    private static readonly Lazy<Tokenizer> Tokenizer = new(() =>
        new Tokenizer(new WordMatcher(WordNetReader.Read(
            Path.Combine(AppContext.BaseDirectory, "english-wordnet-2025", "oewn2025")))));

    private static DocumentNode Parse(string text) => new Parser().Parse(Tokenizer.Value.Tokenize(text));

    [Fact]
    public void ImportsPersistSourcesOffsetsAndTentativeCrossDocumentMatches()
    {
        var directory = Path.Combine(Path.GetTempPath(), "hive-store-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "documents.sqlite");
        try
        {
            var first = Parse("Alice reads. She smiles.");
            var second = Parse("Alice writes.");
            using (var store = new DocumentStore(path))
            {
                Assert.True(store.Import("first", first));
                Assert.True(store.Import("second", second));
                Assert.False(store.Import("first", Parse("Bob sleeps.")));
                Assert.False(store.Import("another spelling", Parse("Bob sleeps."), sourceKey: "first"));
            }
            using (var store = new DocumentStore(path, create: false))
            {
                var documents = store.Documents();
                Assert.Equal(2, documents.Count);
                Assert.Equal("first", documents[0].Source);
                Assert.Equal(2, documents[0].SentenceCount);
                var alice = Assert.Single(first.Entities, entity => entity.Text == "Alice");
                var candidate = Assert.Single(store.FindCandidates(documents[0].Id, alice.MentionId));
                Assert.Equal("second", candidate.Source);
                Assert.Equal("Alice", candidate.Text);
                Assert.Equal("Alice", second.Text.Substring(candidate.Location.Start, candidate.Location.Length));
                var she = Assert.Single(first.Entities, entity => entity.Text == "She");
                Assert.Empty(store.FindCandidates(documents[0].Id, she.MentionId));
            }
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT text, ast_json FROM documents WHERE source = 'first'";
            using var reader = command.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal(first.Text, reader.GetString(0));
            using var json = JsonDocument.Parse(reader.GetString(1));
            Assert.Equal(first.Text, json.RootElement.GetProperty("text").GetString());
            Assert.Equal(aliceLocation(first), json.RootElement.GetProperty("entities")[0].GetProperty("location").GetProperty("start").GetInt32());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (Directory.Exists(directory)) Directory.Delete(directory);
        }

        static int aliceLocation(DocumentNode document) => document.Entities[0].Location.Start;
    }

    [Fact]
    public void FailedImportRollsBackDocumentAndIndexes()
    {
        var directory = Path.Combine(Path.GetTempPath(), "hive-store-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "documents.sqlite");
        try
        {
            using var store = new DocumentStore(path);
            var document = Parse("Alice reads.");
            var invalid = document with { Entities = [document.Entities[0], document.Entities[0]] };
            Assert.Throws<SqliteException>(() => store.Import("invalid", invalid));
            Assert.Empty(store.Documents());
            Assert.True(store.Import("valid", document));
            Assert.Single(store.Documents());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (Directory.Exists(directory)) Directory.Delete(directory);
        }
    }

    [Fact]
    public void RejectsUnrelatedSqliteDatabase()
    {
        var directory = Path.Combine(Path.GetTempPath(), "hive-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "other.sqlite");
        try
        {
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE unrelated (id INTEGER)";
                command.ExecuteNonQuery();
            }
            Assert.Throws<InvalidDataException>(() => new DocumentStore(path));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            Directory.Delete(directory);
        }
    }
}
