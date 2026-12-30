using System.Text.RegularExpressions;

namespace Imara.Copies;

/// <summary>Judges whether a change is worth a reader's time.</summary>
internal static partial class Words
{
    private static readonly HashSet<string> Guarding = ["if", "throw", "raise", "try", "catch", "except", "finally", "await", "?.", "??", "isinstance", "hasattr", "clearTimeout", "clearInterval", "abort", "rollback"];

    /// <summary>Objects that every program has, so their members need no proof.</summary>
    private static readonly HashSet<string> Common = ["Array", "Object", "Math", "JSON", "Number", "Promise", "console", "window", "document", "location", "process", "e", "err", "error", "event"];

    private static readonly HashSet<string> CommonMembers = ["length", "map", "filter", "some", "trim", "toString", "message", "includes", "slice", "push", "get", "has", "join", "split"];

    private static readonly HashSet<string> Everywhere =
    [
        "if", "else", "return", "throw", "try", "catch", "finally", "await", "async", "new", "const", "let", "var", "typeof", "instanceof", "in", "of", "for", "while", "continue", "break", "void", "delete",
        "null", "undefined", "true", "false", "this", "function", "raise", "except", "None", "True", "False", "not", "and", "or", "is", "as", "with", "self", "isinstance", "hasattr", "getattr", "str", "int", "len", "print",
        "Array", "Object", "String", "Number", "Boolean", "Math", "Date", "JSON", "Error", "Promise", "Map", "Set", "console", "window", "document", "location", "encodeURIComponent", "parseInt", "parseFloat", "isNaN", "Exception", "ValueError",
        "setTimeout", "clearTimeout", "setInterval", "clearInterval", "AbortController", "Response", "string", "number", "boolean", "unknown", "any", "Record",
    ];

    /// <summary>The title is about a repair: the word is among its first, not somewhere in a list of what else was done.</summary>
    public static bool SaysFix(string subject) => Fix().IsMatch(subject);

    /// <summary>How many tokens check something, handle an error or wait.</summary>
    public static int Guards(ReadOnlySpan<Token> tokens)
    {
        var count = 0;
        foreach (var token in tokens)
        {
            count += token.Kind == TokenKind.Code && Guarding.Contains(token.Text) ? 1 : 0;
        }

        return count;
    }

    /// <summary>
    /// True when the code would make sense in the other copy: it says more than a declaration, and uses only names and
    /// members that the other copy's file has too, that it declares itself, or that exist everywhere.
    /// </summary>
    public static bool Fits(ReadOnlySpan<Token> added, Function copy)
    {
        var known = new HashSet<string>(Everywhere);
        var isAsync = false;
        foreach (var token in Outermost(copy))
        {
            known.Add(token.Text);
            isAsync |= token.Text is "async" or "await";
        }

        var members = copy.File.Tokens.Select(t => t.Text).ToHashSet(StringComparer.Ordinal);
        var declared = new HashSet<string>();
        for (var i = 0; i < added.Length; i++)
        {
            // const x and x => declare x; so does Python's x =.
            if ((i > 0 && added[i - 1].Text is "const" or "let" or "var" or "function" or "as" or "for") || (i + 1 < added.Length && added[i + 1].Text is "=>" or "=" && !IsMember(added, i)))
            {
                declared.Add(added[i].Text);
            }
            else if (i > 0 && added[i].Text == "=>" && added[i - 1].Text == ")")
            {
                for (var j = i - 2; j >= 0 && added[j].Text != "("; j--)
                {
                    declared.Add(added[j].Text);
                }
            }
        }

        var says = false;
        for (var i = 0; i < added.Length; i++)
        {
            var text = added[i].Text;
            if (added[i].Kind == TokenKind.Literal || text is "?." or "??")
            {
                says = true;
            }

            if (added[i].Kind != TokenKind.Code || !(char.IsLetter(text[0]) || text[0] == '_'))
            {
                continue;
            }

            var isKey = i + 1 < added.Length && added[i + 1].Text == ":" && (i == 0 || added[i - 1].Text is "{" or ",");
            if (text == "await" ? !isAsync
                : isKey ? false
                : IsMember(added, i) ? !members.Contains(text) && !(i > 1 && (Common.Contains(added[i - 2].Text) || char.IsUpper(added[i - 2].Text[0]))) && !CommonMembers.Contains(text)
                : !known.Contains(text) && !declared.Contains(text))
            {
                return false;
            }

            says |= !declared.Contains(text) && text is not ("const" or "let" or "var" or "else" or "return");
        }

        return says;
    }

    private static bool IsMember(ReadOnlySpan<Token> tokens, int i) => i > 0 && tokens[i - 1].Text is "." or "?.";

    /// <summary>The function around this one that no other function contains.</summary>
    public static ReadOnlySpan<Token> Outermost(Function function) =>
        function.File.Functions.Where(f => f.Start <= function.Start && f.End >= function.End).MaxBy(f => f.Length)!.Tokens;

    /// <summary>True when most of the added code is in the other copy already, only written in another place or order.</summary>
    public static bool IsAlreadyIn(ReadOnlySpan<Token> added, ReadOnlySpan<Token> copy)
    {
        const int Run = 4;
        var (runs, there) = (0, 0);
        for (var i = 0; i + Run <= added.Length; i++)
        {
            runs++;
            for (var j = 0; j + Run <= copy.Length; j++)
            {
                if (added[i].Text == copy[j].Text && added[i + 1].Text == copy[j + 1].Text && added[i + 2].Text == copy[j + 2].Text && added[i + 3].Text == copy[j + 3].Text)
                {
                    there++;
                    break;
                }
            }
        }

        return runs >= 6 && there >= runs * 0.6;
    }

    /// <summary>False for page text, styling, logging, and for one name in place of another.</summary>
    public static bool ChangesBehaviour(ReadOnlySpan<Token> old, ReadOnlySpan<Token> now)
    {
        var (was, became) = (Names(old), Names(now));
        if (was.SequenceEqual(became) || (was.Count == became.Count && old.Length == now.Length))
        {
            return false;
        }

        became.RemoveAll(n => n is "else" or "log" or "warn" or "info" or "debug");
        return !(was.Count == 0 && became is [] or ["console" or "logger" or "print", ..] && Guards(now) == 0);
    }

    private static List<string> Names(ReadOnlySpan<Token> tokens)
    {
        var names = new List<string>();
        foreach (var token in tokens)
        {
            if (token.Kind == TokenKind.Code && (char.IsLetter(token.Text[0]) || token.Text is "?." or "??"))
            {
                names.Add(token.Text);
            }
        }

        return names;
    }

    [GeneratedRegex(@"^\W*(\S+\s+){0,2}?\W*(fix(e[sd]|ing)?|hotfix|bugs?|bugfix|security|prevent(s|ed)?|crash(es)?|leaks?|race|vulnerab\w*|sanitiz\w*|regression|correct(s|ed)?|repair(s|ed)?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Fix();
}
