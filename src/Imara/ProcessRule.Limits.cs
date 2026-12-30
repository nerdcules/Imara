using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Imara;

/// <summary>What a time limit is worth: whether it is one, and what the method does when it runs out.</summary>
internal static partial class ProcessRule
{
    private enum Expiry
    {
        /// <summary>The method stops the program or leaves, so what follows does not wait for a program that is stuck.</summary>
        Ends,

        /// <summary>The method carries on with the program still running.</summary>
        GoesOn,

        Unknown,
    }

    private sealed partial class Reader
    {
        /// <summary>What happens between a limited wait that ran out and a later one.</summary>
        private Expiry WhenItRunsOut(SyntaxNode limited, SyntaxNode later)
        {
            var between = _body.DescendantNodes().Where(n => n.SpanStart > limited.SpanStart && n.SpanStart < later.SpanStart).ToList();
            var calls = between.OfType<InvocationExpressionSyntax>().Where(c => !RunsAlongside(c)).ToList();
            if (calls.Any(IsKill) || between.OfType<IfStatementSyntax>().Any(LeavesIfStillRunning))
            {
                return Expiry.Ends;
            }

            var found = limited is InvocationExpressionSyntax call && Symbol(call) is IMethodSymbol { ReturnType.SpecialType: SpecialType.System_Boolean }
                ? AfterFalse(call, later)
                : AfterThrow(limited, later);

            // "TerminateProcess(p)" probably ends it, but that is in other code.
            return found == Expiry.GoesOn && calls.Any(c => c.ArgumentList.Arguments.Any(a => IsProcess(a.Expression))) ? Expiry.Unknown : found;
        }

        private bool IsToken(ExpressionSyntax argument) => model.GetTypeInfo(argument, cancellationToken).ConvertedType?.Name == "CancellationToken";

        /// <summary>True when code outside the method's own flow can stop the program: a local function, or another member through the variable it is kept in.</summary>
        private bool CanBeStoppedElsewhere()
        {
            var around = _body.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault() ?? _body;
            var kept = _body.DescendantNodes().OfType<AssignmentExpressionSyntax>().Where(a => IsProcess(a.Left)).Select(a => Symbol(a.Left)).OfType<ISymbol>()
                .Where(s => s is IFieldSymbol or IPropertySymbol || s.DeclaringSyntaxReferences.Any(r => !_body.Span.Contains(r.Span))).ToHashSet<ISymbol>(SymbolEqualityComparer.Default);
            return _body.DescendantNodes().OfType<LocalFunctionStatementSyntax>().Any(f => f.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(IsKill))
                || (kept.Count > 0 && around.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(c => !_body.Span.Contains(c.Span) && KilledBy(c) is { } killed && kept.Contains(killed)));
        }

        /// <summary>The variable in <c>p.Kill()</c>, <c>p?.Kill()</c> or, for a known method, <c>KillTree(p)</c>.</summary>
        private ISymbol? KilledBy(InvocationExpressionSyntax call) => !Stops(call) ? null
            : StoppedArgument(call) is { } given ? Symbol(given)
            : call.Expression switch
            {
                MemberAccessExpressionSyntax member => Symbol(member.Expression),
                MemberBindingExpressionSyntax => call.Ancestors().OfType<ConditionalAccessExpressionSyntax>().FirstOrDefault() is { } access ? Symbol(access.Expression) : null,
                _ => null,
            };

        /// <summary>The program was given to other code before this point, which may have waited for it or stopped it.</summary>
        private bool HandedOnBefore(SyntaxNode wait) => _body.DescendantNodes().OfType<ArgumentSyntax>()
            .Any(a => a.SpanStart > _start.SpanStart && a.Span.End < wait.SpanStart && a.Parent?.Parent is InvocationExpressionSyntax && IsProcess(a.Expression) && !RunsAlongside(a) && MayBothRun(a, wait));

        /// <summary>A time limit in a loop starts anew each time round. A token's does not, and a loop that also starts the program is a retry.</summary>
        private bool WaitsAgain(SyntaxNode wait) =>
            !wait.DescendantNodesAndSelf().OfType<ArgumentSyntax>().Any(a => IsToken(a.Expression))
            && wait.Ancestors().TakeWhile(n => n != _body && !IsBody(n)).Any(n => n is WhileStatementSyntax or DoStatementSyntax or ForStatementSyntax && !n.Span.Contains(_start.Span));

        /// <summary>Inside <c>if (p.HasExited)</c>, so there is nothing left to wait for.</summary>
        private static bool HasAlreadyExited(SyntaxNode wait) => wait.Ancestors().OfType<IfStatementSyntax>()
            .Any(i => i.Statement.Span.Contains(wait.Span) && i.Condition is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "HasExited" });

        /// <summary>Any "Kill…" counts, because many projects have their own version of it.</summary>
        private bool Stops(InvocationExpressionSyntax call) => NameOf(call)?.StartsWith("Kill", StringComparison.Ordinal) == true || DoneBy(call) == Does.Stops;

        private bool IsKill(InvocationExpressionSyntax call) => Stops(call)
            && ((call.Expression is MemberAccessExpressionSyntax { Expression: var killed } && IsProcess(killed)) || StoppedArgument(call) is not null);

        private ExpressionSyntax? StoppedArgument(InvocationExpressionSyntax call) =>
            DoneBy(call) == Does.Stops ? call.ArgumentList.Arguments.Select(a => a.Expression).FirstOrDefault(IsProcess) : null;

        /// <summary><c>if (!p.HasExited) return;</c></summary>
        private bool LeavesIfStillRunning(IfStatementSyntax choice) =>
            choice.Condition is PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression, Operand: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "HasExited" } }
            && AlwaysLeaves(choice.Statement);

        /// <summary>For a wait that ends with an exception, which leaves the method unless it is caught on the way.</summary>
        private Expiry AfterThrow(SyntaxNode limited, SyntaxNode later)
        {
            foreach (var attempt in limited.Ancestors().TakeWhile(a => a != _body).OfType<TryStatementSyntax>().Where(t => t.Block.Span.Contains(limited.Span)))
            {
                if (attempt.Finally?.Span.Contains(later.Span) == true)
                {
                    return Expiry.GoesOn;
                }

                if (attempt.Catches.FirstOrDefault(CatchesTimeout) is { } caught)
                {
                    return caught.Span.Contains(later.Span) || (!attempt.Block.Span.Contains(later.Span) && !AlwaysLeaves(caught.Block)) ? Expiry.GoesOn : Expiry.Ends;
                }
            }

            return Expiry.Ends;
        }

        private static bool CatchesTimeout(CatchClauseSyntax caught) => caught.Declaration is null
            || caught.Declaration.Type.ToString().Split('.')[^1] is "Exception" or "SystemException" or "OperationCanceledException" or "TaskCanceledException" or "TimeoutException" or "AggregateException";

        /// <summary>For a wait that returns false: follows the answer to the branch it leads to.</summary>
        private Expiry AfterFalse(ExpressionSyntax answer, SyntaxNode later)
        {
            var (node, value) = (answer, false);
            while (true)
            {
                switch (node.Parent)
                {
                    case ParenthesizedExpressionSyntax parenthesized:
                        node = parenthesized;
                        continue;
                    case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression } not:
                        (node, value) = (not, !value);
                        continue;
                    case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.EqualsExpression, Right.RawKind: (int)SyntaxKind.FalseLiteralExpression } isFalse when isFalse.Left == node:
                        (node, value) = (isFalse, !value);
                        continue;
                    case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalAndExpression or (int)SyntaxKind.LogicalOrExpression } pair
                        when pair.Left == node && value == (pair.RawKind == (int)SyntaxKind.LogicalOrExpression) && pair.Right.Span.Contains(later.Span):
                        return Expiry.Ends; // the right side is not evaluated
                    case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalAndExpression } both when !value:
                        node = both;
                        continue;
                    case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalOrExpression } either when value:
                        node = either;
                        continue;
                    case IfStatementSyntax choice when choice.Condition == node:
                        StatementSyntax? taken = value ? choice.Statement : (choice.Else?.Statement), other = value ? (choice.Else?.Statement) : choice.Statement;
                        return other?.Span.Contains(later.Span) == true || (taken is not null && !taken.Span.Contains(later.Span) && AlwaysLeaves(taken)) ? Expiry.Ends : Expiry.GoesOn;
                    case ConditionalExpressionSyntax choice when choice.Condition == node:
                        return (value ? choice.WhenFalse : choice.WhenTrue).Span.Contains(later.Span) ? Expiry.Ends : Expiry.GoesOn;
                    case ReturnStatementSyntax or ArrowExpressionClauseSyntax:
                        return Expiry.Ends;
                    case ExpressionStatementSyntax:
                        return Expiry.GoesOn;
                    case EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declared } when !value:
                        return AfterFalse(model.GetDeclaredSymbol(declared, cancellationToken), node, later);
                    case AssignmentExpressionSyntax { Left: IdentifierNameSyntax kept } when !value:
                        return AfterFalse(Symbol(kept), node, later);
                    case ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax check } when IsAssertion(check):
                    case MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax should } when IsAssertion(should):
                        return Expiry.Ends;
                    default:
                        return Expiry.Unknown;
                }
            }
        }

        /// <summary>For an answer kept in a variable: the first use that ends it decides.</summary>
        private Expiry AfterFalse(ISymbol? kept, SyntaxNode from, SyntaxNode later)
        {
            var uses = _body.DescendantNodes().OfType<IdentifierNameSyntax>()
                .Where(n => n.SpanStart > from.Span.End && n.SpanStart < later.SpanStart && SymbolEqualityComparer.Default.Equals(Symbol(n), kept))
                .Select(n => AfterFalse(n, later)).ToList();
            return uses.Contains(Expiry.Ends) ? Expiry.Ends : uses.Contains(Expiry.Unknown) ? Expiry.Unknown : Expiry.GoesOn;
        }

        private static bool IsAssertion(InvocationExpressionSyntax call) =>
            NameOf(call) is { } name && (name.StartsWith("Should", StringComparison.Ordinal) || name is "Assert" or "Be" or "BeTrue"
                || (call.Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "Assert" or "ClassicAssert" } } && name is "True" or "IsTrue" or "That"));

        /// <summary>A token is a limit of this method only if the source it comes from is on a timer here.</summary>
        private Limit LimitOfToken(ExpressionSyntax token, int depth = 0)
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

            return token is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Token", Expression: var source } && Symbol(source) is ILocalSymbol local ? LimitOfSource(local, depth)
                : symbol is ILocalSymbol && InitialValue(symbol) is { } initial ? LimitOfToken(initial, depth + 1)
                : Limit.Elsewhere;
        }

        private Limit LimitOfSource(ILocalSymbol source, int depth)
        {
            var isSet = InitialValue(source) switch
            {
                BaseObjectCreationExpressionSyntax { ArgumentList.Arguments: [var delay, ..] } => LimitOf(delay.Expression) == Limit.Set,
                InvocationExpressionSyntax linked => linked.ArgumentList.Arguments.Any(a =>
                    model.GetTypeInfo(a.Expression, cancellationToken).Type?.Name == "CancellationToken" && LimitOfToken(a.Expression, depth + 1) == Limit.Set),
                _ => false,
            };
            var declared = source.DeclaringSyntaxReferences.FirstOrDefault()?.Span ?? default;
            return isSet || _body.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(c => NameOf(c) == "CancelAfter"
                && c.Expression is MemberAccessExpressionSyntax { Expression: var timed } && SymbolEqualityComparer.Default.Equals(Symbol(timed), source)
                && LimitOf(c) == Limit.Set && !c.Ancestors().OfType<IfStatementSyntax>().Any(i => !i.Span.Contains(declared)))
                ? Limit.Set : Limit.Elsewhere;
        }

        private ExpressionSyntax? InitialValue(ISymbol local) =>
            (local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken) as VariableDeclaratorSyntax)?.Initializer?.Value;

        /// <summary>Input written on the spot, with neither a token nor a text that is known to be short.</summary>
        private bool WritesInputUnlimited(InvocationExpressionSyntax call)
        {
            var name = NameOf(call) ?? "";
            var writes = call.Expression is MemberAccessExpressionSyntax { Expression: var to } && IsInput(to) && name.StartsWith("Write", StringComparison.Ordinal);
            var given = call.ArgumentList.Arguments;
            if (RunsAlongside(call) || !(writes || given.Any(a => IsInput(a.Expression))) || given.Any(a => IsToken(a.Expression) && LimitOf(a.Expression) == Limit.Set))
            {
                return false;
            }

            return (!IsAsync(name) || BlocksOn(call, Limit.None) is not null)
                && !(writes && given.All(a => model.GetConstantValue(a.Expression, cancellationToken).HasValue));
        }

        private bool IsInput(ExpressionSyntax expression) => expression switch
        {
            ParenthesizedExpressionSyntax parenthesized => IsInput(parenthesized.Expression),
            MemberAccessExpressionSyntax { Name.Identifier.ValueText: "BaseStream", Expression: var writer } => IsInput(writer),
            BaseObjectCreationExpressionSyntax { ArgumentList.Arguments: [var wrapped, ..] } => IsInput(wrapped.Expression),
            _ => Symbol(expression) switch
            {
                IPropertySymbol { Name: "StandardInput" } property => Is(property, process),
                ILocalSymbol local => InitialValue(local) is { } initial and not IdentifierNameSyntax && IsInput(initial),
                _ => false,
            },
        };
    }
}
