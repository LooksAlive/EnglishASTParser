using System.Text.Json;

namespace HIVE;

public sealed record DocumentFailures(string? Source, IReadOnlyList<ParseDiagnostic> Failures)
{
    public IReadOnlyList<ConversionDiagnostic> ConversionDiagnostics { get; init; } = [];
}

public sealed record FailureReport(int Version, IReadOnlyList<DocumentFailures> Documents)
{
    public static void Write(string path, IReadOnlyList<DocumentFailures> documents)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(documents);
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(file, new FailureReport(1, documents), new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
    }
}
