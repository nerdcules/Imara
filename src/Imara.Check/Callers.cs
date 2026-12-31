using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Imara;

/// <summary>One way in which a method is called.</summary>
/// <param name="Site">The call that settles what the tokens are worth.</param>
/// <param name="Tokens">What the tokens are worth that the method is given.</param>
/// <param name="Wait">How long the caller waits: without a limit of its own, with one, or not known.</param>
/// <param name="IsDirect">False when the site calls another method, which passes on what it is given.</param>
internal sealed record Calling(InvocationExpressionSyntax Site, IReadOnlyDictionary<ISymbol, Limit> Tokens, Limit Wait, bool IsDirect = true);

/// <summary>Finds the calls to a method, and what time limits they give it.</summary>
/// <param name="compilations">The project of the method, and others that may call it.</param>
internal sealed class Callers(IReadOnlyList<Compilation> compilations, CancellationToken cancellationToken)
{
    private const int MaxDepth = 3;

    private readonly ConcurrentDictionary<SyntaxTree, SemanticModel> _models = new();
    private readonly Lazy<ILookup<string, Use>> _uses = new(() => Uses(compilations, cancellationToken));
    private readonly Lazy<Dictionary<string, int>> _implementers = new(() => Implementers(compilations, cancellationToken));

    /// <summary>A place where a name stands.</summary>
    /// <param name="Call">Null when it is not called there, so a method of that name may be passed around.</param>
    private sealed record Use(string Name, InvocationExpressionSyntax? Call, Compilation In);

    /// <summary>True if every call to the method is one that <see cref="Of"/> can see.</summary>
    public bool SeesAll(IMethodSymbol method)
    {
        if (method.MethodKind is not (MethodKind.Ordinary or MethodKind.LocalFunction) || method.IsVirtual || method.IsOverride || method.IsAbstract
            || _uses.Value[method.Name].Any(u => u.Call is null && u.In.Assembly.Name == method.ContainingAssembly.Name) || Implemented(method).Any())
        {
            return false;
        }

        var isInternal = false;
        for (ISymbol? symbol = method; symbol is not null and not INamespaceSymbol; symbol = symbol.ContainingSymbol)
        {
            if (symbol.DeclaredAccessibility == Accessibility.Private || symbol is IMethodSymbol { MethodKind: MethodKind.LocalFunction })
            {
                return true;
            }

            isInternal |= symbol.DeclaredAccessibility == Accessibility.Internal;
        }

        return isInternal && !method.ContainingAssembly.GetAttributes().Any(a => a.AttributeClass?.Name == "InternalsVisibleToAttribute");
    }

    public List<Calling> Of(IMethodSymbol method, int depth = 0)
    {
        var targets = Implemented(method).Where(m => _implementers.Value.GetValueOrDefault(Key(m.ContainingType)) == 1).Append(method).Select(Key).ToHashSet();
        var found = new List<Calling>();
        foreach (var (_, site, compilation) in _uses.Value[method.Name])
        {
            if (site is null)
            {
                continue;
            }

            var model = _models.GetOrAdd(site.SyntaxTree, tree => compilation.GetSemanticModel(tree));
            if (model.GetOperation(site, cancellationToken) is IInvocationOperation operation && targets.Contains(Key(operation.TargetMethod.OriginalDefinition)))
            {
                found.AddRange(At(site, operation, method, model, depth));
            }
        }

        return found;
    }

    /// <summary>Judges a method again for each call to it, when it cannot be judged alone.</summary>
    /// <param name="judge">Judges the method, given what its tokens are worth.</param>
    /// <param name="mayBeSafe">True when the callers are all that stands between the method and a "safe".</param>
    public CheckedMethod Settle(CheckedMethod alone, IMethodSymbol method, SyntaxTree tree, bool mayBeSafe, Func<IReadOnlyDictionary<ISymbol, Limit>, CheckedMethod> judge)
    {
        if (alone.Verdict != Verdict.NotJudged || !method.Parameters.Any(p => p.Type.Name == "CancellationToken"))
        {
            return alone;
        }

        var callings = Of(method);
        var isSafe = callings.Count > 0;
        foreach (var calling in callings.Where(c => c.Wait != Limit.Set))
        {
            var judged = judge(calling.Tokens);
            if (judged.Verdict == Verdict.Unsafe && calling.Wait == Limit.None)
            {
                var line = calling.Site.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                var path = calling.Site.SyntaxTree.FilePath;
                var place = calling.Site.SyntaxTree == tree ? $"{line}" : $"{line} of {Path.GetFileName(Path.GetDirectoryName(path))}/{Path.GetFileName(path)}"; // there may be many a Program.cs
                return judged with { Problems = [$"The call on line {place} {(calling.IsDirect ? "gives it" : "leads here with")} no time limit. {judged.Problems[0]}", .. judged.Problems.Skip(1)] };
            }

            isSafe &= judged.Verdict == Verdict.Safe;
        }

        return isSafe && mayBeSafe && SeesAll(method) ? alone with { Verdict = Verdict.Safe, Reason = null } : alone;
    }

    private IEnumerable<Calling> At(InvocationExpressionSyntax site, IInvocationOperation operation, IMethodSymbol method, SemanticModel model, int depth)
    {
        var body = ProcessRule.BodyOf(site);
        var here = Calling(null);
        if (here.Wait == Limit.Set || !here.Tokens.Values.Append(here.Wait).Contains(Limit.Elsewhere)
            || depth == MaxDepth || model.GetDeclaredSymbol(body, cancellationToken) is not IMethodSymbol caller)
        {
            return [here];
        }

        // It passes on what it is given itself, so its own callers may tell.
        var above = Of(caller, depth + 1);
        var isPassedOn = here.Tokens.Values.Contains(Limit.Elsewhere);
        var settled = above.Select(a => isPassedOn ? Calling(a) with { Site = a.Site, IsDirect = false } : Calling(a)); // the call that leaves out the limit is the one to show
        return above.Count > 0 && SeesAll(caller) ? settled : settled.Append(here);

        Calling Calling(Calling? from)
        {
            var limits = new TimeLimits(model, body, cancellationToken, from?.Tokens);
            var tokens = new Dictionary<ISymbol, Limit>(SymbolEqualityComparer.Default);
            foreach (var argument in operation.Arguments.Where(a => a.Parameter?.Type.Name == "CancellationToken"))
            {
                tokens[method.Parameters[argument.Parameter!.Ordinal]] = argument is { ArgumentKind: ArgumentKind.Explicit, Value.Syntax: ExpressionSyntax token } ? limits.Of(token) ?? Limit.Elsewhere : Limit.None;
            }

            var wait = from is { Wait: not Limit.None } ? from.Wait // whoever waits for the caller waits for this too
                : DownloadRule.EndedAlongside(body.DescendantNodes(), model, cancellationToken) ? Limit.Elsewhere
                : operation.TargetMethod.ReturnType.Name is not ("Task" or "ValueTask" or "IAsyncEnumerable") ? Limit.None
                : site.Parent is ReturnStatementSyntax or ArrowExpressionClauseSyntax ? from?.Wait ?? Limit.Elsewhere
                : TimeLimits.BlocksOn(site, Limit.None, limits.Of) ?? Limit.Elsewhere;

            return new Calling(site, tokens, wait);
        }
    }

    private static IEnumerable<IMethodSymbol> Implemented(IMethodSymbol method) => method.ContainingType.AllInterfaces
        .SelectMany(i => i.GetMembers(method.Name).OfType<IMethodSymbol>())
        .Where(m => SymbolEqualityComparer.Default.Equals(method.ContainingType.FindImplementationForInterfaceMember(m), method))
        .Select(m => m.OriginalDefinition);

    /// <summary>Each project has its own symbol for the same method, so they are compared by name.</summary>
    private static string Key(ISymbol symbol) => symbol is IMethodSymbol { MethodKind: MethodKind.LocalFunction }
        ? $"{symbol.Locations[0].SourceTree?.FilePath}:{symbol.Locations[0].SourceSpan}"
        : $"{symbol.ContainingAssembly?.Name}|{symbol.OriginalDefinition.GetDocumentationCommentId()}";

    /// <summary>How many classes stand behind each interface. With a second one, a call through it may not reach the method.</summary>
    private static Dictionary<string, int> Implementers(IReadOnlyList<Compilation> compilations, CancellationToken cancellationToken) => compilations
        .SelectMany(c => c.GetSymbolsWithName(_ => true, SymbolFilter.Type, cancellationToken)).OfType<INamedTypeSymbol>()
        .Where(t => t.TypeKind is TypeKind.Class or TypeKind.Struct)
        .SelectMany(t => t.AllInterfaces.Select(i => (Interface: Key(i), Type: Key(t)))).Distinct()
        .CountBy(p => p.Interface).ToDictionary();

    private static ILookup<string, Use> Uses(IReadOnlyList<Compilation> compilations, CancellationToken cancellationToken) => compilations
        .SelectMany(c => c.SyntaxTrees.Select(t => (Tree: t, In: c))).ToList().AsParallel().AsOrdered().WithCancellation(cancellationToken)
        .SelectMany(p => p.Tree.GetRoot(cancellationToken).DescendantNodes().OfType<SimpleNameSyntax>().Select(n => new Use(n.Identifier.ValueText, CallOf(n), p.In)))
        .ToLookup(u => u.Name);

    private static InvocationExpressionSyntax? CallOf(SimpleNameSyntax name)
    {
        ExpressionSyntax whole = name.Parent switch
        {
            MemberAccessExpressionSyntax member when member.Name == name => member,
            MemberBindingExpressionSyntax binding => binding,
            _ => name,
        };
        return whole.Parent is InvocationExpressionSyntax call && call.Expression == whole ? call : null;
    }
}
