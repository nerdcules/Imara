using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.CodeAnalysis;

namespace Imara;

/// <summary>What a method does to a program. The words are explained in methods.json.</summary>
internal enum Does
{
    Other,
    Starts,
    Waits,
    Stops,
    ReadsOutput,
    ReadsError,
    ReadsBoth,
    ReadsStream,
    ReadsPart,
    Runs,
    Downloads,
    DownloadsStream,
    OpensBody,
    ReadsBody,
    ReadsArgument,
}

internal enum LimitedBy
{
    Argument,
    Always,
}

/// <param name="Method">Namespace, type and name; it stands for every overload.</param>
/// <param name="Rank">For methods that do the whole job: which to suggest first, 1 being the best.</param>
/// <param name="Since">For the reader only: a method is suggested when the project has it.</param>
internal sealed record KnownMethod([property: JsonRequired] string Method, [property: JsonRequired] Does Does, LimitedBy Limit = LimitedBy.Argument, int? Rank = null, string? Since = null)
{
    public string Type => Method[..Method.LastIndexOf('.')];

    public string Name => Method[(Method.LastIndexOf('.') + 1)..];

    /// <summary>Such as <c>Process.Run</c>.</summary>
    public string ShortName => $"{Type[(Type.LastIndexOf('.') + 1)..]}.{Name}";
}

/// <summary>The methods that Imara knows, read from files when it runs, so that new ones need no new build.</summary>
internal sealed class MethodCatalogue
{
    public const string FileName = "imara.methods.json";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, // a misspelt word must not be ignored
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    private static readonly Lazy<MethodCatalogue> Shipped = new(() => new MethodCatalogue(Read(Path.Combine(AppContext.BaseDirectory, "methods.json"))));

    private readonly Dictionary<string, KnownMethod> _methods = new(StringComparer.Ordinal);
    private readonly Dictionary<string, KnownMethod> _streamReads;
    private readonly HashSet<string> _entryNames;
    private readonly HashSet<string> _downloadNames;

    private MethodCatalogue(IEnumerable<KnownMethod> methods)
    {
        foreach (var method in methods)
        {
            _methods[method.Method] = method;
        }

        _streamReads = _methods.Values.Where(m => m.Does is Does.ReadsStream or Does.ReadsPart).GroupBy(m => m.Name).ToDictionary(g => g.Key, g => g.Last());
        _entryNames = [.. _methods.Values.Where(m => m.Does is Does.Starts or Does.Runs).Select(m => m.Name)];
        _downloadNames = [.. _methods.Values.Where(m => m.Does is Does.Downloads or Does.DownloadsStream).Select(m => m.Name)];
    }

    private sealed record Contents([property: JsonRequired] IReadOnlyList<KnownMethod> Methods);

    /// <summary>The file that comes with Imara.</summary>
    public static MethodCatalogue BuiltIn => Shipped.Value;

    public IEnumerable<KnownMethod> All => _methods.Values;

    /// <summary>These methods as well; one that is already known is replaced.</summary>
    public MethodCatalogue With(IEnumerable<KnownMethod> more) => new([.. _methods.Values, .. more]);

    /// <summary>The built-in file, then the one next to the solution, then the one that was asked for.</summary>
    /// <exception cref="InvalidDataException">A file cannot be used; the message says why.</exception>
    public static MethodCatalogue Load(string? folder, string? file, TextWriter notes)
    {
        var catalogue = BuiltIn;
        var beside = folder is null ? null : Path.Combine(folder, FileName);
        foreach (var path in new[] { File.Exists(beside) ? beside : null, file }.OfType<string>().Select(Path.GetFullPath).Distinct())
        {
            var more = Read(path);
            catalogue = catalogue.With(more);
            notes.WriteLine($"using {more.Count} method(s) from {path}");
        }

        return catalogue;
    }

    internal static IReadOnlyList<KnownMethod> Read(string path)
    {
        try
        {
            return Parse(File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            throw new InvalidDataException($"cannot use {path}: {e.Message}", e);
        }
    }

    internal static IReadOnlyList<KnownMethod> Parse(string json)
    {
        var methods = JsonSerializer.Deserialize<Contents>(json, Json)?.Methods ?? throw new InvalidDataException("it holds no \"methods\"");
        foreach (var method in methods)
        {
            if (method?.Method is not { } name || name.Split('.') is not { Length: > 1 } parts || parts.Any(string.IsNullOrWhiteSpace))
            {
                throw new InvalidDataException($"\"{method?.Method}\" is not a method with its type, such as \"MyApp.Shell.Run\"");
            }

            if (method.Rank is not null && method.Does != Does.Runs)
            {
                throw new InvalidDataException($"{name} has a rank, which is only for methods that do the whole job (\"runs\")");
            }
        }

        return methods;
    }

    public KnownMethod? Find(IMethodSymbol method) => _methods.GetValueOrDefault(KeyOf(method));

    public static string KeyOf(IMethodSymbol method) => $"{method.ContainingType?.OriginalDefinition.ToDisplayString()}.{method.Name}";

    /// <summary>A read of a stream, by name alone: the caller knows that it is called on a captured stream.</summary>
    public KnownMethod? StreamRead(string? name) => name is null ? null : _streamReads.GetValueOrDefault(name);

    /// <summary>A quick test before the slower look at what a call refers to.</summary>
    public bool MayRunAProgram(string? name) => name is not null && _entryNames.Contains(name);

    public bool MayDownload(string? name) => name is not null && _downloadNames.Contains(name);

    /// <summary>Ranked methods that do the whole job and exist for this project, best first.</summary>
    public IEnumerable<KnownMethod> Suggestions(Compilation compilation) => _methods.Values
        .Where(m => m is { Does: Does.Runs, Rank: not null } && compilation.GetTypeByMetadataName(m.Type)?.GetMembers(m.Name).Length > 0)
        .OrderBy(m => m.Rank);
}
