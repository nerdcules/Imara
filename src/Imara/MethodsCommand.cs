using System.Text.Json;
using CodeGraph.Workspaces;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Imara;

/// <summary>A method that has to do with running programs and is not in the catalogue.</summary>
/// <param name="First">Where the code first calls it; null when it does not.</param>
internal sealed record UnknownMethod(string Method, int Calls, string? First);

/// <summary><c>imara methods</c>: what Imara knows, and what it has yet to be told about.</summary>
internal static class MethodsCommand
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static async Task<int> RunAsync(string target, bool json, MethodCatalogue known, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        using var workspace = await SolutionLoader.OpenAsync(target, error.WriteLine, cancellationToken);
        var compilations = new List<Compilation>();
        var notChecked = new List<string>();
        foreach (var project in workspace.CurrentSolution.Projects.Where(p => p.Language == LanguageNames.CSharp))
        {
            if (await project.GetCompilationAsync(cancellationToken) is { } compilation && compilation.GetTypeByMetadataName("System.Diagnostics.Process") is not null)
            {
                compilations.Add(compilation);
            }
            else
            {
                notChecked.Add(project.Name);
            }
        }

        var unknown = Find(compilations, known, Path.GetDirectoryName(target)!, cancellationToken);
        output.WriteLine(json ? JsonSerializer.Serialize(new { Unknown = unknown, notChecked }, Json) : ToText(unknown));
        if (notChecked.Count > 0)
        {
            error.WriteLine($"NOT CHECKED, because references did not load (run dotnet restore): {string.Join(", ", notChecked)}");
        }

        return compilations.Count == 0 || notChecked.Count > 0 ? 2 : 0;
    }

    /// <summary>Methods of Process itself, and those called here that take or return one. Most used first.</summary>
    internal static IReadOnlyList<UnknownMethod> Find(IEnumerable<Compilation> compilations, MethodCatalogue known, string root, CancellationToken cancellationToken)
    {
        var calls = new Dictionary<string, HashSet<(string File, int Line, int Column)>>(StringComparer.Ordinal);
        foreach (var compilation in compilations)
        {
            var process = compilation.GetTypeByMetadataName("System.Diagnostics.Process")!;
            var startInfo = compilation.GetTypeByMetadataName("System.Diagnostics.ProcessStartInfo");
            foreach (var method in process.GetMembers().OfType<IMethodSymbol>().Where(m => m is { MethodKind: MethodKind.Ordinary, DeclaredAccessibility: Accessibility.Public }))
            {
                calls.TryAdd(MethodCatalogue.KeyOf(method), []);
            }

            foreach (var tree in compilation.SyntaxTrees)
            {
                var model = compilation.GetSemanticModel(tree);
                foreach (var call in tree.GetRoot(cancellationToken).DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    if (model.GetSymbolInfo(call, cancellationToken).Symbol is IMethodSymbol { MethodKind: MethodKind.Ordinary or MethodKind.ReducedExtension } method
                        && (IsProgram(method.ContainingType) || Mentions(method.ReturnType) || (method.ReducedFrom ?? method).OriginalDefinition.Parameters.Any(p => Mentions(p.Type))))
                    {
                        var key = MethodCatalogue.KeyOf(method);
                        if (!calls.TryGetValue(key, out var places))
                        {
                            calls[key] = places = [];
                        }

                        // A file can belong to several projects; its calls count once.
                        var at = call.GetLocation().GetLineSpan();
                        places.Add((at.Path, at.StartLinePosition.Line + 1, at.StartLinePosition.Character));
                    }
                }
            }

            bool IsProgram(ITypeSymbol? type) => type is not null && (SymbolEqualityComparer.Default.Equals(type, process) || SymbolEqualityComparer.Default.Equals(type, startInfo));

            // Also inside a Task or a tuple.
            bool Mentions(ITypeSymbol type) => IsProgram(type) || (type is INamedTypeSymbol { TypeArguments: { Length: > 0 } inner } && inner.Any(Mentions));
        }

        var isKnown = known.All.Select(m => m.Method).ToHashSet(StringComparer.Ordinal);
        return [.. calls.Where(c => !isKnown.Contains(c.Key)).OrderByDescending(c => c.Value.Count).ThenBy(c => c.Key, StringComparer.Ordinal)
            .Select(c => new UnknownMethod(c.Key, c.Value.Count, c.Value.Count == 0 ? null
                : c.Value.Order().Select(p => $"{Path.GetRelativePath(root, p.File).Replace('\\', '/')}:{p.Line}").First()))];
    }

    internal static string ToText(IReadOnlyList<UnknownMethod> unknown)
    {
        if (unknown.Count == 0)
        {
            return "Imara knows every method here that has to do with running programs.";
        }

        var text = new StringWriter();
        text.WriteLine($"{unknown.Count} method(s) that may run or handle programs, which Imara does not know. Most used first:");
        foreach (var method in unknown)
        {
            text.WriteLine($"  {method.Calls,4} call(s)  {method.Method}{(method.First is null ? "" : $"  {method.First}")}");
        }

        text.WriteLine();
        text.WriteLine($"To add one, put it in a file called {MethodCatalogue.FileName} next to the solution. No build is needed:");
        text.WriteLine($$"""  { "methods": [ { "method": "{{unknown[0].Method}}", "does": "other" } ] }""");
        text.Write($"methods.json, in {AppContext.BaseDirectory}, explains what \"does\" can say.");
        return text.ToString();
    }

    /// <summary>The catalogue itself: ranked methods first.</summary>
    internal static string ToText(MethodCatalogue known)
    {
        var text = new StringWriter();
        text.WriteLine("Suggested when no method in the code does it safely, best first:");
        foreach (var method in known.All.Where(m => m.Rank is not null).OrderBy(m => m.Rank))
        {
            text.WriteLine($"  {method.Rank}. {method.Method}{Since(method)}");
        }

        foreach (var group in known.All.Where(m => m.Rank is null).GroupBy(m => m.Does).OrderBy(g => g.Key == Does.Other).ThenBy(g => g.Key))
        {
            text.WriteLine();
            text.WriteLine($"{JsonNamingPolicy.CamelCase.ConvertName(group.Key.ToString())}:");
            foreach (var method in group)
            {
                text.WriteLine($"  {method.Method}{Since(method)}{(method.Limit == LimitedBy.Always ? "  (has its own time limit)" : "")}");
            }
        }

        return text.ToString().TrimEnd();

        static string Since(KnownMethod method) => method.Since is null ? "" : $"  (since {method.Since})";
    }
}
