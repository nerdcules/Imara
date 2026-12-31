using System.Text.Json;
using System.Text.Json.Serialization;

namespace Imara.Copies;

/// <summary>What <c>imara copies --json</c> writes. Named types: native code cannot look at a type while it runs, so the build writes the code for these.</summary>
internal static partial class CopiesJson
{
    public static string From(CopiesResult result) => JsonSerializer.Serialize(new Everything(
        [.. result.Missed.Select(m => new Miss(result.IsWorthALook(m), m.Commit.Id, m.Commit.Date, m.Commit.Subject, At(m.Changed), At(m.Missed), Math.Round(m.Shared, 2),
            [.. m.Edits.Select(e => new Change(e.ChangedLine, e.MissedLine, e.Old, e.New))]))],
        [.. result.Groups.Select(g => new Copy(g.Repeated, g.ExtraLines, Math.Floor(g.Alike * 100) / 100, g.Advice, [.. g.Functions.Select(At)]))],
        result.Files, result.Functions, result.Folders, result.Languages, result.Times?.ToJson()), Writer.Default.Everything);

    private static Place At(Function function) => new(function.File.Path, function.File.Repository, function.Line, function.LastLine, function.Name);

    internal sealed record Everything(IReadOnlyList<Miss> Missed, IReadOnlyList<Copy> Copies, int Files, int Functions, IReadOnlyList<ReadFolder> Folders, IReadOnlyList<ReadLanguage>? Languages, Performance? Performance);

    internal sealed record Miss(bool WorthALook, string? Commit, DateTimeOffset Date, string Subject, Place Changed, Place Missed, double Shared, IReadOnlyList<Change> Edits);

    internal sealed record Change(int ChangedLine, int MissedLine, string Old, string New);

    internal sealed record Copy(int Repeated, int ExtraLines, double Alike, string? Advice, IReadOnlyList<Place> Functions);

    internal sealed record Place(string File, int Folder, int Line, int LastLine, string Name);

    [JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(Everything))]
    private sealed partial class Writer : JsonSerializerContext;
}
