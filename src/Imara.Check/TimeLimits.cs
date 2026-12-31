using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Imara;

/// <summary>What ends a wait or a read if the other side does not.</summary>
internal enum Limit
{
    None,

    /// <summary>A time limit that this method sets.</summary>
    Set,

    /// <summary>A token or task whose end is decided elsewhere.</summary>
    Elsewhere,
}

/// <summary>Tells what a time or a token given to a call is worth as a limit, within one method.</summary>
/// <param name="given">What the tokens that this method is given are worth, when the call to it is known.</param>
internal sealed class TimeLimits(SemanticModel model, SyntaxNode body, CancellationToken cancellationToken, IReadOnlyDictionary<ISymbol, Limit>? given = null)
{
    /// <summary>Null when the argument is neither a time nor a token.</summary>
    public Limit? Of(ExpressionSyntax argument)
    {
        // limit ?? Timeout.InfiniteTimeSpan
        var (one, other) = argument switch
        {
            ConditionalExpressionSyntax choice => (choice.WhenTrue, choice.WhenFalse),
            BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } choice => (choice.Left, choice.Right),
            ParenthesizedExpressionSyntax inner => (inner.Expression, inner.Expression),
            _ => (null, null),
        };
        if (one is not null && Of(one) is { } first && Of(other!) is { } second)
        {
            // The left side of ?? counts only when it is not null.
            if (argument is BinaryExpressionSyntax && Symbol(one) is IParameterSymbol { HasExplicitDefaultValue: true, ExplicitDefaultValue: null })
            {
                first = Limit.Set;
            }

            return first == second ? first : Limit.Elsewhere;
        }

        var symbol = Symbol(argument);
        var type = model.GetTypeInfo(argument, cancellationToken).ConvertedType;
        if (type?.Name == "CancellationToken")
        {
            return OfToken(argument);
        }

        var optional = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
        type = optional ? ((INamedTypeSymbol)type!).TypeArguments[0] : type;
        return type is { SpecialType: SpecialType.System_Int32 } or { Name: "TimeSpan" }
            ? (optional && argument is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NullLiteralExpression or (int)SyntaxKind.DefaultLiteralExpression })
                || model.GetConstantValue(argument, cancellationToken) is { Value: -1 } || symbol?.Name == "InfiniteTimeSpan" ? Limit.None
                : symbol is IParameterSymbol { HasExplicitDefaultValue: true, ExplicitDefaultValue: -1 or null } || IsSetElsewhere(symbol) ? Limit.Elsewhere
                : Limit.Set
            : null;
    }

    /// <summary>A field or property that is given no value where it is declared, or one that means "never".</summary>
    private bool IsSetElsewhere(ISymbol? symbol)
    {
        if (symbol is not (IFieldSymbol { HasConstantValue: false } or IPropertySymbol) || symbol.ContainingNamespace?.Name == "System")
        {
            return false;
        }

        SyntaxNode? value = symbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken) switch
        {
            VariableDeclaratorSyntax field => field.Initializer?.Value,
            PropertyDeclarationSyntax property => property.Initializer?.Value ?? property.ExpressionBody?.Expression,
            _ => null,
        };
        return value is null || value.DescendantNodesAndSelf().Any(n => n is PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.UnaryMinusExpression }
            or IdentifierNameSyntax { Identifier.ValueText: "Infinite" or "InfiniteTimeSpan" });
    }

    /// <summary>A token is a limit of this method only if the source it comes from is on a timer here.</summary>
    private Limit OfToken(ExpressionSyntax token, int depth = 0)
    {
        var symbol = Symbol(token);
        if (token is LiteralExpressionSyntax or DefaultExpressionSyntax || symbol is IPropertySymbol { Name: "None" })
        {
            return Limit.None;
        }

        if (depth > 4)
        {
            return Limit.Elsewhere;
        }

        // token = timeout.Token;
        if (symbol is IParameterSymbol or ILocalSymbol && AssignedTo(symbol) is { Count: > 0 } assigned)
        {
            return assigned.All(a => OfToken(a, depth + 1) == Limit.Set) && (symbol is IParameterSymbol || InitialValue(symbol) is not { } first || OfToken(first, depth + 1) == Limit.Set) ? Limit.Set : Limit.Elsewhere;
        }

        return token is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Token", Expression: var source } && Symbol(source) is ILocalSymbol local ? OfSource(local, depth)
            : symbol is IParameterSymbol && given is not null && given.TryGetValue(symbol, out var limit) ? limit
            : symbol is ILocalSymbol && InitialValue(symbol) is { } initial ? OfToken(initial, depth + 1)
            : Limit.Elsewhere;
    }

    private Limit OfSource(ILocalSymbol source, int depth)
    {
        var isSet = InitialValue(source) switch
        {
            BaseObjectCreationExpressionSyntax { ArgumentList.Arguments: [var delay, ..] } => Of(delay.Expression) == Limit.Set,
            InvocationExpressionSyntax linked => linked.ArgumentList.Arguments.Any(a =>
                model.GetTypeInfo(a.Expression, cancellationToken).Type?.Name == "CancellationToken" && OfToken(a.Expression, depth + 1) == Limit.Set),
            _ => false,
        };
        var declared = source.DeclaringSyntaxReferences.FirstOrDefault()?.Span ?? default;
        var timers = body.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(c => c.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "CancelAfter", Expression: var timed } && SymbolEqualityComparer.Default.Equals(Symbol(timed), source))
            .Select(c => (Call: c, Limit: c.ArgumentList.Arguments.Select(a => Of(a.Expression)).FirstOrDefault(l => l is not null)))
            .ToList();

        // A timer that is switched off somewhere may be off when it is needed.
        return !timers.Any(t => t.Limit == Limit.None)
            && (isSet || timers.Any(t => t.Limit == Limit.Set && !t.Call.Ancestors().OfType<IfStatementSyntax>().Any(i => !i.Span.Contains(declared))))
            ? Limit.Set : Limit.Elsewhere;
    }

    private List<ExpressionSyntax> AssignedTo(ISymbol variable) =>
        [.. body.DescendantNodes().OfType<AssignmentExpressionSyntax>().Where(a => SymbolEqualityComparer.Default.Equals(Symbol(a.Left), variable)).Select(a => a.Right)];

    public ExpressionSyntax? InitialValue(ISymbol local) =>
        (local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken) as VariableDeclaratorSyntax)?.Initializer?.Value;

    /// <summary>The limit under which the method waits for this task on the spot, or null when it only keeps or passes on the task.</summary>
    public static Limit? BlocksOn(ExpressionSyntax task, Limit limit, Func<ExpressionSyntax, Limit?> limitOf)
    {
        SyntaxNode node = task;
        while (true)
        {
            switch (node.Parent)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    node = parenthesized;
                    continue;
                case AwaitExpressionSyntax:
                case CommonForEachStatementSyntax { AwaitKeyword.RawKind: not 0 } each when each.Expression == node:
                    return limit;
                case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Result" }:
                    return limit;
                case MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax call } member when member.Expression == node:
                    var given = call.ArgumentList.Arguments.Select(a => limitOf(a.Expression)).FirstOrDefault(l => l is not null);
                    switch (member.Name.Identifier.ValueText)
                    {
                        case "GetResult":
                            return limit;
                        case "Wait":
                            return given ?? limit;
                        case "WaitAsync" or "WithCancellation":
                            limit = given ?? limit;
                            node = call;
                            continue;
                        case "ConfigureAwait" or "GetAwaiter":
                            node = call;
                            continue;
                        default:
                            return null;
                    }

                default:
                    return null;
            }
        }
    }

    private ISymbol? Symbol(SyntaxNode node) => model.GetSymbolInfo(node, cancellationToken).Symbol;
}
