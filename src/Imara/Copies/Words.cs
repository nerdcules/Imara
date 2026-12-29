using System.Text.RegularExpressions;

namespace Imara.Copies;

/// <summary>Judges whether a change is worth a reader's time.</summary>
internal static partial class Words
{
    private static readonly HashSet<string> Guarding = ["if", "throw", "raise", "try", "catch", "except", "finally", "await", "?.", "??", "isinstance", "hasattr", "clearTimeout", "clearInterval", "abort", "rollback"];

    private static readonly HashSet<string> Everywhere =
    [
        "if", "else", "return", "throw", "try", "catch", "finally", "await", "async", "new", "const", "let", "var", "typeof", "instanceof", "in", "of", "for", "while", "continue", "break", "void", "delete",
        "null", "undefined", "true", "false", "this", "function", "raise", "except", "None", "True", "False", "not", "and", "or", "is", "as", "with", "self", "isinstance", "hasattr", "getattr", "str", "int", "len", "print",
        "Array", "Object", "String", "Number", "Boolean", "Math", "Date", "JSON", "Error", "Promise", "Map", "Set", "console", "window", "document", "location", "encodeURIComponent", "parseInt", "parseFloat", "isNaN", "Exception", "ValueError",
        "setTimeout", "clearTimeout", "setInterval", "clearInterval", "AbortController", "Response", "length", "map", "filter", "some", "trim", "toString", "message", "includes", "slice", "push", "get", "has", "join", "split", "string", "number", "boolean", "unknown", "any", "Record",
    ];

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

    /// <summary>True when the code uses only names that the other copy has too, that it declares itself, or that exist everywhere.</summary>
    public static bool Fits(ReadOnlySpan<Token> added, ReadOnlySpan<Token> copy)
    {
        var known = new HashSet<string>(Everywhere);
        foreach (var token in copy)
        {
            known.Add(token.Text);
        }

        for (var i = 0; i < added.Length; i++)
        {
            // const x, let x, (x) => and (x: string) declare x; Python and object keys name it before = or :
            if ((i > 0 && added[i - 1].Text is "const" or "let" or "var" or "function" or "as" or "for") || (i + 1 < added.Length && added[i + 1].Text is "=>" or "=" or ":"))
            {
                known.Add(added[i].Text);
            }
            else if (i > 0 && added[i].Text == "=>" && added[i - 1].Text == ")")
            {
                for (var j = i - 2; j >= 0 && added[j].Text != "("; j--)
                {
                    known.Add(added[j].Text);
                }
            }
        }

        for (var i = 0; i < added.Length; i++)
        {
            var isMember = i > 1 && added[i - 1].Text is "." or "?." && (char.IsUpper(added[i - 2].Text[0]) || Everywhere.Contains(added[i - 2].Text));
            if (added[i].Kind == TokenKind.Code && (char.IsLetter(added[i].Text[0]) || added[i].Text[0] == '_') && !isMember && !known.Contains(added[i].Text))
            {
                return false;
            }
        }

        return true;
    }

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

    [GeneratedRegex(@"\b(fix(e[sd]|ing)?|hotfix|bugs?|bugfix|security|secure|prevent(s|ed)?|crash(es)?|leak(s|ed)?|race|vulnerab\w*|sanitiz\w*|escap(e|ing)|validat\w*|regression|broken|correct(s|ed|ly)?|repair(s|ed)?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Fix();
}
