using TreeSitter;

namespace Imara.Copies;

/// <summary>What a token is, as far as a reader of a report cares: words and looks change without the behaviour changing.</summary>
internal enum TokenKind
{
    Code,

    /// <summary>A string or a number.</summary>
    Literal,

    /// <summary>Text or styling on a page.</summary>
    Looks,
}

/// <summary>A piece of code as the parser sees it, without comments or spacing. <see cref="Line"/> counts from 1.</summary>
internal readonly record struct Token(string Text, int Line, TokenKind Kind);

/// <summary>One function: a range of the file's tokens. <see cref="Name"/> includes the functions around it, as in <c>Page.handleSave</c>.</summary>
internal sealed record Function(SourceFile File, string Name, int Start, int End, int Line, int LastLine)
{
    public ReadOnlySpan<Token> Tokens => File.Tokens.AsSpan(Start, End - Start);

    public int Length => End - Start;
}

/// <summary>The functions of one file, found with tree-sitter, so the code needs no build and no installed packages.</summary>
internal sealed class SourceFile
{
    /// <summary>Longer files are generated or bundled, and nobody edits their copies by hand.</summary>
    private const int LongestFile = 400_000;

    private static readonly Dictionary<string, string> Languages = new(StringComparer.OrdinalIgnoreCase)
    {
        [".ts"] = "TypeScript", [".mts"] = "TypeScript", [".cts"] = "TypeScript", [".tsx"] = "Tsx",
        [".js"] = "Tsx", [".jsx"] = "Tsx", [".mjs"] = "Tsx", [".cjs"] = "Tsx", [".cs"] = "C-Sharp", [".py"] = "Python",
    };

    private static readonly HashSet<string> FunctionTypes =
    [
        "function_declaration", "generator_function_declaration", "function_expression", "arrow_function", "method_definition", // JavaScript and TypeScript
        "method_declaration", "constructor_declaration", "local_function_statement", // C#
        "function_definition", // Python
    ];

    private static readonly HashSet<string> WholeLiterals = ["string", "string_literal", "verbatim_string_literal", "raw_string_literal", "regex", "number", "integer", "float", "integer_literal", "real_literal", "character_literal"];

    private static readonly ThreadLocal<Dictionary<string, Parser>> Parsers = new(() => []);

    public required string Path { get; init; }

    public required Token[] Tokens { get; init; }

    public required IReadOnlyList<Function> Functions { get; init; }

    public static bool IsSupported(string path) => Languages.ContainsKey(System.IO.Path.GetExtension(path))
        && !path.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) && !path.Contains(".min.", StringComparison.OrdinalIgnoreCase);

    /// <summary>Null for a file that is too long to have been written by hand.</summary>
    public static SourceFile? Parse(string path, string text)
    {
        if (text.Length > LongestFile || text.Length / (text.AsSpan().Count('\n') + 1) > 200)
        {
            return null;
        }

        var name = Languages[System.IO.Path.GetExtension(path)];
        if (!Parsers.Value!.TryGetValue(name, out var parser))
        {
            Parsers.Value[name] = parser = new Parser(new Language(name));
        }

        using var tree = parser.Parse(text);
        if (tree is null)
        {
            return null;
        }

        var tokens = new List<Token>();
        var functions = new List<Function>();
        var file = new SourceFile { Path = path, Tokens = [], Functions = functions };
        Walk(tree.RootNode, "", TokenKind.Code);
        var done = new SourceFile { Path = path, Tokens = [.. tokens], Functions = functions };
        for (var i = 0; i < functions.Count; i++)
        {
            functions[i] = functions[i] with { File = done };
        }

        return done;

        void Walk(Node node, string scope, TokenKind kind)
        {
            var type = node.Type;
            if (type.EndsWith("comment", StringComparison.Ordinal))
            {
                return;
            }

            // Markup is looks, but the code inside its braces is code again, unless it only describes how something looks.
            kind = type switch
            {
                "jsx_text" or "jsx_element" or "jsx_self_closing_element" or "jsx_fragment" or "jsx_attribute" or "type_annotation" or "type_arguments" => TokenKind.Looks,
                "jsx_expression" when !IsStyling(node) => TokenKind.Code,
                _ => kind,
            };

            var isFunction = FunctionTypes.Contains(type);
            var (start, inner) = (tokens.Count, scope);
            if (isFunction)
            {
                inner = scope + (scope.Length > 0 ? "." : "") + NameOf(node);
            }

            var isWhole = WholeLiterals.Contains(type);
            var children = isWhole ? [] : node.Children;
            if (children.Count == 0)
            {
                var own = node.Text.Trim();
                if (own.Length > 0)
                {
                    tokens.Add(new Token(own, node.StartPosition.Row + 1, kind != TokenKind.Code ? kind : isWhole || type == "string_fragment" ? TokenKind.Literal : kind));
                }
            }
            else
            {
                foreach (var child in children)
                {
                    Walk(child, inner, kind);
                }
            }

            if (isFunction)
            {
                functions.Add(new Function(file, inner, start, tokens.Count, node.StartPosition.Row + 1, node.EndPosition.Row + 1));
            }
        }
    }

    /// <summary>An attribute such as <c>className={...}</c>, or one that is given an object with no function in it, as animations are.</summary>
    private static bool IsStyling(Node expression) =>
        expression.Parent is { Type: "jsx_attribute" } attribute
        && (attribute.Children.FirstOrDefault()?.Text is "className" or "class" or "style"
            || expression.Children.Any(c => c.Type == "object" && !c.Text.Contains("=>", StringComparison.Ordinal)));

    private static string NameOf(Node function)
    {
        if (function.GetChildForField("name") is { } name)
        {
            return name.Text;
        }

        // An unnamed function goes by what it is given to: a variable, a property, or the call it is passed to.
        for (var (node, depth) = (function.Parent, 0); node is not null && depth < 4; node = node.Parent, depth++)
        {
            var named = node.Type switch
            {
                "variable_declarator" => node.GetChildForField("name"),
                "pair" => node.GetChildForField("key"),
                "public_field_definition" => node.GetChildForField("name"),
                "assignment_expression" => node.GetChildForField("left"),
                "jsx_attribute" => node.Children.FirstOrDefault(),
                "call_expression" => node.GetChildForField("function"),
                _ => null,
            };
            if (named is not null)
            {
                var text = named.Text;
                var last = text.AsSpan(text.LastIndexOf('.') + 1).Trim();
                return last.Length is > 0 and < 60 && !last.Contains('\n') ? last.ToString() + (node.Type == "call_expression" ? "()" : "") : "function";
            }

            if (node.Type is "statement_block" or "program")
            {
                break;
            }
        }

        return "function";
    }
}
