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
internal sealed record Calling(InvocationExpressionSyntax Site, IReadOnlyDictionary<ISymbol, Limit> Tokens, Limit Wait);

/// <summary>Finds the calls to a method in the same project, and what time limits they give it.</summary>
internal sealed class Callers(Compilation compilation, CancellationToken cancellationToken)
{
    private const int MaxDepth = 3;

    private readonly ConcurrentDictionary<SyntaxTree, SemanticModel> _models = new();
    private readonly Lazy<(ILookup<string, InvocationExpressionSyntax> Calls, HashSet<string> Passed)> _uses = new(() => Uses(compilation, cancellationToken));

    /// <summary>True if every call to the method is one that <see cref="Of"/> can see.</summary>
    public bool SeesAll(IMethodSymbol method)
    {
        if (method.MethodKind is not (MethodKind.Ordinary or MethodKind.LocalFunction) || method.IsVirtual || method.IsOverride || method.IsAbstract
            || _uses.Value.Passed.Contains(method.Name) || Implemented(method).Any())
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

        return isInternal && !compilation.Assembly.GetAttributes().Any(a => a.AttributeClass?.Name == "InternalsVisibleToAttribute");
    }

    public List<Calling> Of(IMethodSymbol method, int depth = 0)
    {
        var targets = Implemented(method).Where(IsOnlyImplementedOnce).Append(method).ToHashSet<ISymbol>(SymbolEqualityComparer.Default);
        var found = new List<Calling>();
        foreach (var site in _uses.Value.Calls[method.Name])
        {
            var model = _models.GetOrAdd(site.SyntaxTree, tree => compilation.GetSemanticModel(tree));
            if (model.GetOperation(site, cancellationToken) is IInvocationOperation operation && targets.Contains(operation.TargetMethod.OriginalDefinition))
            {
                found.AddRange(At(site, operation, method, model, depth));
            }
        }

        return found;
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
        var settled = above.Select(a => Calling(a) with { Site = isPassedOn ? a.Site : site }); // the call that leaves out the limit is the one to show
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

    /// <summary>With a second class behind the interface, a call through it may not reach this method.</summary>
    private bool IsOnlyImplementedOnce(IMethodSymbol member) =>
        compilation.GetSymbolsWithName(_ => true, SymbolFilter.Type, cancellationToken).OfType<INamedTypeSymbol>()
            .Count(t => t.TypeKind is TypeKind.Class or TypeKind.Struct && t.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, member.ContainingType))) == 1;

    /// <summary>The calls by name, and the names of methods that are passed around without being called.</summary>
    private static (ILookup<string, InvocationExpressionSyntax>, HashSet<string>) Uses(Compilation compilation, CancellationToken cancellationToken)
    {
        var nodes = compilation.SyntaxTrees.AsParallel().AsOrdered().WithCancellation(cancellationToken)
            .SelectMany(t => t.GetRoot(cancellationToken).DescendantNodes().OfType<SimpleNameSyntax>())
            .Select(n => (Name: n.Identifier.ValueText, Call: CallOf(n))).ToList();
        return (nodes.Where(n => n.Call is not null).ToLookup(n => n.Name, n => n.Call!), [.. nodes.Where(n => n.Call is null).Select(n => n.Name)]);
    }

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
