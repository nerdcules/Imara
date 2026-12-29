using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Imara;

internal enum Verdict
{
    /// <summary>Captures output, within a limit that holds.</summary>
    Safe,

    Unsafe,

    /// <summary>The process or its time limit is up to other code, or nothing waits for it, so this method alone does not show whether it is safe.</summary>
    NotJudged,

    /// <summary>Captures no output, so the pipe rules do not apply (a program run in the foreground may run as long as it likes).</summary>
    NotApplicable,
}

/// <summary>One method that starts a program, and what is wrong with how it does so.</summary>
internal sealed record ProcessSite(string File, int Line, string Method, Verdict Verdict, IReadOnlyList<string> Problems);

/// <summary>
/// Finds the methods that start a program and capture its output, and checks the two things such copies tend to
/// disagree on: a time limit that really applies, and draining both output pipes. It reads one method at a time and
/// goes by the order of the source text, apart from branches that cannot both run and lambdas that run alongside; it
/// does not follow a process into other methods.
/// </summary>
internal static class ProcessRule
{
    private const string LimitTooLate = "The time limit starts only after all output has been read, so a stuck program is never stopped.";
    private const string NoLimit = "Nothing limits how long it waits, so a stuck program blocks it for good.";
    private const string NoLimitOnOnePath = "On one path, nothing limits how long it waits, so a stuck program blocks it for good.";

    /// <summary>Null when the compilation has no <c>System.Diagnostics.Process</c>: its references did not load, so silence would mean nothing.</summary>
    public static IReadOnlyList<ProcessSite>? Check(Compilation compilation, CancellationToken cancellationToken = default)
    {
        var process = compilation.GetTypeByMetadataName("System.Diagnostics.Process");
        var startInfo = compilation.GetTypeByMetadataName("System.Diagnostics.ProcessStartInfo");
        if (process is null || startInfo is null)
        {
            return null;
        }

        var sites = new List<ProcessSite>();
        foreach (var tree in compilation.SyntaxTrees)
        {
            var root = tree.GetRoot(cancellationToken);
            var model = compilation.GetSemanticModel(tree);
            var starts = root.DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Where(call => NameOf(call) == "Start" && Is(model.GetSymbolInfo(call, cancellationToken).Symbol, process));
            foreach (var group in starts.GroupBy(BodyOf))
            {
                sites.Add(new Reader(model, process, startInfo, cancellationToken).Read(group.Key, group.First()));
            }
        }

        return sites;
    }

    private static string? NameOf(InvocationExpressionSyntax call) => call.Expression switch
    {
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
        MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
        SimpleNameSyntax name => name.Identifier.ValueText,
        _ => null,
    };

    private static bool Is(ISymbol? symbol, INamedTypeSymbol type) => SymbolEqualityComparer.Default.Equals(symbol?.ContainingType, type);

    /// <summary>The method, accessor, local function or top-level program around a node. A lambda belongs to the method that holds it.</summary>
    private static SyntaxNode BodyOf(SyntaxNode node) => node.Ancestors().First(IsBody);

    private static bool IsBody(SyntaxNode node) =>
        node is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax
            or BasePropertyDeclarationSyntax or BaseFieldDeclarationSyntax or CompilationUnitSyntax;

    /// <summary>What ends a wait or a read if the program does not.</summary>
    private enum Limit
    {
        None,

        /// <summary>A time limit that this method sets.</summary>
        Set,

        /// <summary>A token or task whose end is decided elsewhere.</summary>
        Elsewhere,
    }

    /// <summary>A point where the method stops until the program ends (<see cref="Stream"/> is null) or a stream does.</summary>
    private sealed record Block(SyntaxNode Node, Limit Limit, bool IsRead, string? Stream);

    private sealed class Reader(SemanticModel model, INamedTypeSymbol process, INamedTypeSymbol startInfo, CancellationToken cancellationToken)
    {
        private static readonly string[] Streams = ["Output", "Error"];

        private readonly HashSet<string> _redirected = [];
        private readonly Dictionary<string, SyntaxNode> _firstRead = [];
        private readonly List<Block> _blocks = [];
        private readonly Dictionary<ISymbol, string> _streamLocals = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<ISymbol, string> _readTasks = new(SymbolEqualityComparer.Default);
        private SyntaxNode _body = null!;
        private SyntaxNode _start = null!;
        private bool _setsTimer;
        private bool _escapes;
        private bool _keptInMember;
        private bool _mayCapture;
        private bool _killedAlongside;

        public ProcessSite Read(SyntaxNode body, SyntaxNode start)
        {
            (_body, _start) = (body, start);
            var nodes = body.DescendantNodes(child => child == body || !IsBody(child)).ToList();
            _setsTimer = nodes.Any(SetsTimer);
            foreach (var node in nodes)
            {
                Visit(node);
            }

            var problems = Problems();
            var limited = _blocks.Any(b => b.Limit == Limit.Set);
            var handlesItAll = _redirected.All(_firstRead.ContainsKey);
            var verdict = _redirected.Count == 0 ? _mayCapture ? Verdict.NotJudged : Verdict.NotApplicable
                : problems.Count > 0 ? Verdict.Unsafe
                : !limited || _keptInMember || (_escapes && !handlesItAll) ? Verdict.NotJudged
                : Verdict.Safe;
            var line = start.GetLocation().GetLineSpan();
            return new ProcessSite(line.Path, line.StartLinePosition.Line + 1, Display(body), verdict, problems);
        }

        private void Visit(SyntaxNode node)
        {
            switch (node)
            {
                case AssignmentExpressionSyntax assignment:
                    var target = Symbol(assignment.Left);
                    if (Is(target, startInfo) && Streams.FirstOrDefault(s => target!.Name == "RedirectStandard" + s) is { } captured)
                    {
                        var value = model.GetConstantValue(assignment.Right, cancellationToken);
                        _mayCapture |= !value.HasValue;
                        if (value is { Value: true })
                        {
                            _redirected.Add(captured);
                        }
                    }

                    // A process kept in a field or property is read and waited for elsewhere.
                    _keptInMember |= target is IFieldSymbol or IPropertySymbol && IsProcess(assignment.Right);
                    _escapes |= _keptInMember;
                    break;

                case VariableDeclaratorSyntax { Initializer.Value: { } initial } when model.GetDeclaredSymbol(node, cancellationToken) is { } local:
                    if (StreamOf(initial) is { } kept)
                    {
                        _streamLocals[local] = kept;
                    }
                    else if (initial is InvocationExpressionSyntax read && ReadBy(read) is { } started && Symbol(read) is IMethodSymbol { Name: var name } && name.EndsWith("Async", StringComparison.Ordinal))
                    {
                        _readTasks[local] = started;
                    }

                    break;

                case InvocationExpressionSyntax call when Symbol(call) is IMethodSymbol method:
                    Visit(call, method);
                    break;

                case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "EndOfStream", Expression: var stream } when StreamOf(stream) is { } peeked:
                    AddRead(node, Limit.None, peeked);
                    break;

                case SimpleNameSyntax name:
                    Visit(name);
                    break;

                case ArgumentSyntax argument:
                    _escapes |= IsProcess(argument.Expression);
                    break;

                case ReturnStatementSyntax { Expression: { } returned }:
                    _escapes |= IsProcess(returned);
                    break;

                case ArrowExpressionClauseSyntax arrow:
                    _escapes |= IsProcess(arrow.Expression);
                    break;
            }
        }

        private void Visit(SimpleNameSyntax name)
        {
            if (Symbol(name) is not { } symbol)
            {
                return;
            }

            if (_readTasks.TryGetValue(symbol, out var task))
            {
                if (BlocksOn(name, Limit.None) is { } limit)
                {
                    AddRead(name, limit, task);
                }
            }
            else if (_streamLocals.TryGetValue(symbol, out var stream))
            {
                _firstRead.TryAdd(stream, name);
            }
            else if (StreamOf(symbol) is { } direct && !name.Ancestors().TakeWhile(a => a is ExpressionSyntax or EqualsValueClauseSyntax).OfType<EqualsValueClauseSyntax>()
                         .Any(e => StreamOf(e.Value) is not null))
            {
                _firstRead.TryAdd(direct, name);
            }
        }

        private void Visit(InvocationExpressionSyntax call, IMethodSymbol method)
        {
            // A timer, watchdog or cancelled token that kills the program: a limit, but not one this can check.
            _killedAlongside |= method.Name.StartsWith("Kill", StringComparison.Ordinal)
                && call.Expression is MemberAccessExpressionSyntax { Expression: var killed } && IsProcess(killed) && RunsAlongside(call);

            if (Is(method, process))
            {
                switch (method.Name)
                {
                    case "BeginOutputReadLine":
                        _firstRead.TryAdd("Output", call);
                        break;
                    case "BeginErrorReadLine":
                        _firstRead.TryAdd("Error", call);
                        break;
                    case "WaitForExit" when !RunsAlongside(call):
                        _blocks.Add(new Block(call, LimitOf(call), IsRead: false, null));
                        break;
                    case "WaitForExitAsync" when !RunsAlongside(call):
                        // A wait that is not awaited here may be raced against a timer, which this does not follow.
                        _blocks.Add(new Block(call, BlocksOn(call, LimitOf(call)) ?? Limit.Elsewhere, IsRead: false, null));
                        break;
                }
            }
            else if (ReadBy(call) is { } stream)
            {
                var async = method.Name.EndsWith("Async", StringComparison.Ordinal);
                if ((async ? BlocksOn(call, LimitOf(call)) : Limit.None) is { } limit)
                {
                    AddRead(call, limit, stream);
                }
            }
            else if (method is { Name: "WhenAll" or "WaitAll", ContainingType.Name: "Task" }
                     && call.ArgumentList.DescendantNodes().OfType<SimpleNameSyntax>().Any(n => Symbol(n) is { } s && _readTasks.ContainsKey(s)))
            {
                var ends = method.Name == "WhenAll" ? BlocksOn(call, Limit.None)
                    : call.ArgumentList.Arguments.Select(a => LimitOf(a.Expression)).FirstOrDefault(l => l is not null) ?? Limit.None;
                if (ends is { } limit)
                {
                    AddRead(call, limit, null);
                }
            }
        }

        private void AddRead(SyntaxNode node, Limit limit, string? stream)
        {
            if (stream is not null)
            {
                _firstRead.TryAdd(stream, node);
            }

            if (!RunsAlongside(node))
            {
                _blocks.Add(new Block(node, limit, IsRead: true, stream));
            }
        }

        private List<string> Problems()
        {
            var problems = new List<string>();
            if (_redirected.Count == 0)
            {
                return problems;
            }

            foreach (var block in _blocks.Where(b => b.Limit == Limit.None && !_killedAlongside))
            {
                var limits = _blocks.Where(b => b.Limit != Limit.None && MayBothRun(b.Node, block.Node)).ToList();
                if (limits.Any(l => l.Node.SpanStart < block.Node.SpanStart))
                {
                    continue;
                }

                var problem = limits.Count > 0 && block.IsRead ? LimitTooLate
                    : _blocks.Any(b => b.Limit != Limit.None) ? NoLimitOnOnePath
                    : NoLimit;
                if (!problems.Contains(problem))
                {
                    problems.Add(problem);
                }
            }

            foreach (var stream in Streams.Where(_redirected.Contains))
            {
                var name = stream == "Output" ? "standard output" : "error output";
                if (!_firstRead.TryGetValue(stream, out var read))
                {
                    if (_blocks.Count > 0 && !_escapes)
                    {
                        problems.Add($"It captures {name} but never reads it, so a program that prints a lot blocks both sides.");
                    }
                }
                else if (_blocks.Any(b => b.IsRead && b.Stream is not null && b.Stream != stream && Precedes(b.Node, read)))
                {
                    problems.Add($"It reads {name} only after the other stream has ended, so a program that prints a lot there blocks both sides.");
                }
                else if (!_escapes && _blocks.Any(b => !b.IsRead && Precedes(b.Node, read) && (b.Node is not InvocationExpressionSyntax wait || BlocksHere(wait))))
                {
                    problems.Add($"It reads {name} only after waiting for the program to end, so a program that prints a lot cannot finish.");
                }
            }

            return problems;
        }

        private bool Precedes(SyntaxNode first, SyntaxNode second) =>
            first.SpanStart < second.SpanStart && !RunsAlongside(second) && MayBothRun(first, second);

        /// <summary>False when the two are on different branches, or the first is on a branch that always leaves the method before the second.</summary>
        private bool MayBothRun(SyntaxNode a, SyntaxNode b)
        {
            var (first, second) = a.SpanStart <= b.SpanStart ? (a, b) : (b, a);
            for (var node = first; node != _body && node.Parent is { } parent; node = parent)
            {
                var branch = parent switch
                {
                    IfStatementSyntax choice when node == choice.Statement || node == choice.Else => parent,
                    ConditionalExpressionSyntax choice when node != choice.Condition => parent,
                    SwitchSectionSyntax => parent.Parent,
                    _ => null,
                };
                if (branch is null || node.Span.Contains(second.Span) || (parent is SwitchSectionSyntax && parent.Span.Contains(second.Span)))
                {
                    continue;
                }

                var statement = node is ElseClauseSyntax otherwise ? otherwise.Statement : node as StatementSyntax;
                if (branch.Span.Contains(second.Span) || (statement is not null && AlwaysLeaves(statement)))
                {
                    return false;
                }
            }

            return true;
        }

        private bool AlwaysLeaves(StatementSyntax statement) =>
            model.AnalyzeControlFlow(statement) is { Succeeded: true, EndPointIsReachable: false } flow && flow.ExitPoints.All(e => e is ReturnStatementSyntax);

        /// <summary>Inside a lambda that does not also start the program, such as a task or an event handler: it runs beside the code around it.</summary>
        private bool RunsAlongside(SyntaxNode node) =>
            node.Ancestors().TakeWhile(a => a != _body).Any(a => a is AnonymousFunctionExpressionSyntax && !a.Span.Contains(_start.Span));

        private static bool BlocksHere(InvocationExpressionSyntax wait) => NameOf(wait) == "WaitForExit" || BlocksOn(wait, Limit.None, static _ => null) is not null;

        private Limit? BlocksOn(ExpressionSyntax task, Limit limit) => BlocksOn(task, limit, LimitOf);

        /// <summary>The limit under which the method waits for this task on the spot, or null when it only keeps or passes on the task.</summary>
        private static Limit? BlocksOn(ExpressionSyntax task, Limit limit, Func<ExpressionSyntax, Limit?> limitOf)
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
                            case "WaitAsync":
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

        /// <summary>The limit a call is given: a time, or a token.</summary>
        private Limit LimitOf(InvocationExpressionSyntax call) =>
            call.ArgumentList.Arguments.Select(a => LimitOf(a.Expression)).FirstOrDefault(l => l is not null) ?? Limit.None;

        /// <summary>Null when the argument is neither a time nor a token.</summary>
        private Limit? LimitOf(ExpressionSyntax argument)
        {
            var symbol = Symbol(argument);
            var type = model.GetTypeInfo(argument, cancellationToken).ConvertedType;
            if (type?.Name == "CancellationToken")
            {
                return argument is LiteralExpressionSyntax or DefaultExpressionSyntax || symbol is IPropertySymbol { Name: "None" } ? Limit.None
                    : _setsTimer && symbol is not IParameterSymbol ? Limit.Set
                    : Limit.Elsewhere;
            }

            return type is { SpecialType: SpecialType.System_Int32 } or { Name: "TimeSpan" }
                ? model.GetConstantValue(argument, cancellationToken) is { Value: -1 } || symbol?.Name == "InfiniteTimeSpan" ? Limit.None
                    : symbol is IParameterSymbol { HasExplicitDefaultValue: true, ExplicitDefaultValue: -1 } ? Limit.Elsewhere
                    : Limit.Set
                : null;
        }

        private bool SetsTimer(SyntaxNode node) => node switch
        {
            InvocationExpressionSyntax call => NameOf(call) == "CancelAfter",
            BaseObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: > 0 } created =>
                model.GetTypeInfo(created, cancellationToken).Type?.Name == "CancellationTokenSource",
            _ => false,
        };

        /// <summary>The stream that this call reads, when it is a read of a captured stream.</summary>
        private string? ReadBy(InvocationExpressionSyntax call) =>
            NameOf(call) is "ReadToEnd" or "ReadLine" or "Read" or "ReadBlock" or "CopyTo"
                or "ReadToEndAsync" or "ReadLineAsync" or "ReadAsync" or "ReadBlockAsync" or "ReadAllLinesAsync" or "CopyToAsync"
            && call.Expression is MemberAccessExpressionSyntax { Expression: var stream } ? StreamOf(stream) : null;

        private string? StreamOf(ExpressionSyntax expression) => expression switch
        {
            ParenthesizedExpressionSyntax parenthesized => StreamOf(parenthesized.Expression),
            MemberAccessExpressionSyntax { Name.Identifier.ValueText: "BaseStream", Expression: var reader } => StreamOf(reader),
            _ when Symbol(expression) is { } symbol => _streamLocals.TryGetValue(symbol, out var local) ? local : StreamOf(symbol),
            _ => null,
        };

        private string? StreamOf(ISymbol symbol) =>
            symbol.Name is "StandardOutput" or "StandardError" && Is(symbol, process) ? symbol.Name["Standard".Length..] : null;

        private ISymbol? Symbol(SyntaxNode node) => model.GetSymbolInfo(node, cancellationToken).Symbol;

        private bool IsProcess(ExpressionSyntax expression) =>
            SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(expression, cancellationToken).Type, process);

        private string Display(SyntaxNode body)
        {
            var symbol = body is CompilationUnitSyntax ? null : model.GetDeclaredSymbol(body, cancellationToken);
            return symbol switch
            {
                null => "top-level code",
                { ContainingType: { } type } => $"{type.Name}.{symbol.Name}",
                _ => symbol.Name,
            };
        }
    }
}
