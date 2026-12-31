namespace Imara.Copies;

/// <summary>What to do about a group of copies, from what can be seen in the code: where they are, in which language, and what differs.</summary>
internal static class Advice
{
    private const int MostValues = 3;

    /// <summary>An extension method on one of these would show up everywhere.</summary>
    private static readonly HashSet<string> TooCommon = ["object", "dynamic", "int", "long", "short", "byte", "bool", "char", "float", "double", "decimal", "T"];

    /// <summary>What a method works with, more than what it is about: a handler that takes an HttpContext is no property of it.</summary>
    private static readonly string[] Surroundings = ["Context", "Manager", "Service", "Services", "Client", "Server", "Repository", "Factory", "Provider", "Logger", "Options", "Request", "Response", "Connection", "Dispatcher", "Handler", "Builder"];

    private static readonly HashSet<string> Modifiers = ["public", "private", "protected", "internal", "static", "unsafe", "extern", "]"];

    public static string For(IReadOnlyList<Function> functions, int repeated, bool isSame)
    {
        var parts = new List<string>();
        if (repeated > 0)
        {
            parts.Add($"{(repeated == 1 ? "One commit" : $"{repeated} commits")} had to change more than one of these, so they are worth merging early.");
        }

        if (!isSame)
        {
            parts.Add("They are not identical. Read what differs first: one may lack a repair that another has.");
        }

        var twins = Twins(functions);
        parts.Add(twins is null ? Where(functions) : $"{twins} If they are meant to stay separate, make every repair in each of them. If not: {Where(functions)}");
        if (isSame && Values(functions) is { Count: > 0 } values)
        {
            parts.Add(values.Count > MostValues
                ? $"They differ in {values.Count} texts or numbers. Check that this is meant, then make those parameters."
                : $"They differ only in {string.Join("; ", values.Select(v => string.Join(" / ", v)))}: make {(values.Count == 1 ? "that a parameter" : "those parameters")}.");
        }
        else if (!isSame)
        {
            parts.Add("If a difference is deliberate, a parameter can hold it. If there are many, leave them apart.");
        }

        return string.Join(' ', parts);
    }

    /// <summary>When a whole folder was copied, each function in it is a finding. This says what lies behind them.</summary>
    private static string? Twins(IReadOnlyList<Function> functions)
    {
        var paths = functions.Select(f => f.File.Path.Split('/')).ToList();
        if (functions.Select(f => (f.File.Repository, f.File.Path)).Distinct().Count() < functions.Count)
        {
            return null;
        }

        var shortest = paths.Min(p => p.Length);
        var tail = Enumerable.Range(1, shortest).TakeWhile(i => paths.All(p => p[^i] == paths[0][^i])).Count();
        if (tail < 2)
        {
            return null; // Many folders have an index.ts.
        }

        const string Begin = "These files have the same path in ";
        var head = Enumerable.Range(0, shortest - tail).TakeWhile(i => paths.All(p => p[i] == paths[0][i])).Count();
        var folders = paths.Select(p => string.Join('/', p[head..^tail])).ToList();
        return folders.Contains("") || folders.Distinct().Count() < folders.Count
            ? functions.Select(f => f.File.Repository).Distinct().Count() == functions.Count ? Begin + "each repository, so one may be a copy of the other." : null
            : $"{Begin}{string.Join(", ", folders.SkipLast(1))} and {folders[^1]}, so one folder may be a copy of the other.";
    }

    /// <summary>A file with no project file above it is not taken to be in another project.</summary>
    private static bool AreApart(SourceFile a, SourceFile b) =>
        a.Repository != b.Repository || (a.Project is not null && b.Project is not null && a.Project != b.Project);

    private static string Where(IReadOnlyList<Function> functions)
    {
        var first = functions[0];
        var isSeveral = functions.Any(f => functions.Any(o => AreApart(f.File, o.File)));
        var extension = Path.GetExtension(first.File.Path).ToLowerInvariant();
        if (functions.All(f => f.File == first.File))
        {
            return "Keep one and call it from the other places in this file." + (extension == ".cs" ? Extension(functions) : "");
        }

        if (extension == ".cs")
        {
            return CSharp(functions, isSeveral);
        }

        if (extension == ".py")
        {
            return (isSeveral ? "Move one copy into a package that all of these projects install, and import it." : "Move one copy into a module that all of them import.")
                + (functions.Any(f => Has(f, "self")) ? " It uses self, so pass in what it reads from there." : "");
        }

        var name = OwnName(first);
        var what = name.Length > 3 && name.StartsWith("use", StringComparison.Ordinal) && char.IsUpper(name[3]) ? "hook"
            : extension is ".tsx" or ".jsx" && char.IsUpper(name[0]) ? "component" : "function";
        var target = isSeveral ? "a package that all of these projects install" : "a shared file";
        if (!functions.Any(f => Has(f, "this")))
        {
            return $"Export one {what} from {target} and import it in the others.";
        }

        return functions.All(f => f.File.Tokens.Any(t => t.Text.Trim('"', '\'').StartsWith("@angular/", StringComparison.Ordinal)))
            ? $"It uses \"this\". Move it into {(isSeveral ? "an Angular library with " : "")}a shared service, inject that where it is needed, and pass in what else it reads."
            : $"It uses \"this\". Export one function from {target}, and pass in what it reads from there.";
    }

    private static string CSharp(IReadOnlyList<Function> functions, bool isSeveral)
    {
        if (functions.Any(IsConstructor))
        {
            return "Move the shared steps into one method, and call that from each constructor.";
        }

        var place = isSeveral ? "a library that all of these projects reference" : functions.All(IsStatic) ? "a static class" : "a class that all of them can use";
        return $"Move one copy into {place}, and call it from the others."
            + (functions.All(IsStatic) ? "" : " Pass in what it reads from its own class.")
            + Extension(functions)
            + (isSeveral ? " A library for .NET Standard 2.0 works in .NET Framework 4.8 and in .NET 10." : "");
    }

    /// <summary>Only for static methods, whose first parameter has the same, telling type in every copy.</summary>
    private static string Extension(IReadOnlyList<Function> functions)
    {
        if (!functions.All(IsStatic) || functions.Any(f => f.Name.Contains('.')) || functions.Select(FirstParameter).Distinct().ToList() is not [{ } parameter] || TooCommon.Contains(parameter.Type)
            || Surroundings.Any(s => parameter.Type.Split('<')[0].TrimEnd('?').EndsWith(s, StringComparison.Ordinal)))
        {
            return "";
        }

        return $" It could be an extension method: add \"this\" before its first parameter, as in (this {parameter.Type} {parameter.Name}).";
    }

    private static (string Type, string Name)? FirstParameter(Function function)
    {
        var tokens = function.Tokens;
        var at = NameAt(function);
        while (at >= 0 && at < tokens.Length && tokens[at].Text != "(")
        {
            at++;
        }

        var (depth, words) = (0, new List<string>());
        for (var i = at + 1; at >= 0 && i < tokens.Length; i++)
        {
            var text = tokens[i].Text;
            if (depth == 0 && text is "," or ")" or "=")
            {
                break;
            }

            depth += text is "<" or "(" or "[" ? 1 : text is ">" or ")" or "]" ? -1 : 0;
            words.Add(text);
        }

        // One that starts with ref, out, params or an attribute, or is an extension method already, does not fit.
        return words.Count < 2 || words[0] is "ref" or "out" or "in" or "params" or "this" or "[" or "(" ? null
            : (string.Concat(words.SkipLast(1)).Replace(",", ", ", StringComparison.Ordinal), words[^1]);
    }

    private static bool IsStatic(Function function)
    {
        foreach (var token in function.Tokens[..Math.Max(0, NameAt(function))])
        {
            if (token.Text == "static")
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsConstructor(Function function) => NameAt(function) is var at && at >= 0 && (at == 0 || Modifiers.Contains(function.Tokens[at - 1].Text));

    private static int NameAt(Function function)
    {
        var tokens = function.Tokens;
        var name = OwnName(function);
        for (var i = 0; i + 1 < tokens.Length; i++)
        {
            if (tokens[i].Text == name && tokens[i + 1].Text is "(" or "<")
            {
                return i;
            }
        }

        return -1;
    }

    private static bool Has(Function function, string word)
    {
        foreach (var token in function.Tokens)
        {
            if (token.Kind == TokenKind.Code && token.Text == word)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The texts and numbers in which copies of the same code differ, each with what the copies have there.</summary>
    private static List<string[]> Values(IReadOnlyList<Function> functions)
    {
        var found = new List<string[]>();
        var tokens = functions.Select(WithoutAccess).ToList();
        for (var i = 0; i < tokens[0].Length; i++)
        {
            if (tokens[0][i].Kind != TokenKind.Literal)
            {
                continue;
            }

            var here = new string[functions.Count];
            for (var f = 0; f < here.Length; f++)
            {
                here[f] = tokens[f][i].Text;
            }

            var different = here.Distinct().Select(Short).ToArray();
            if (different.Length > 1 && !found.Any(o => o.SequenceEqual(different)))
            {
                found.Add(different);
            }
        }

        return found;
    }

    private static string Short(string text) => text.Length > 30 ? text[..30] + "..." : text;

    /// <summary>The code without words such as public: they say who may call it, not what it does.</summary>
    internal static Token[] WithoutAccess(Function function) => [.. function.Tokens.ToArray().Where(t => t.Text is not ("public" or "private" or "protected" or "internal"))];

    internal static string OwnName(Function function) => function.Name[(function.Name.LastIndexOf('.') + 1)..];
}
