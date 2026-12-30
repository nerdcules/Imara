using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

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
/// <param name="Reason">Why it is not judged; null for every other verdict.</param>
internal sealed record ProcessSite(string File, int Line, string Method, Verdict Verdict, IReadOnlyList<string> Problems, string? Reason = null);

/// <summary>
/// Finds the methods that start a program and capture its output, and checks the two things such copies tend to
/// disagree on: a time limit that really applies, and draining both output pipes. It reads one method at a time and
/// goes by the order of the source text, apart from branches that cannot both run and lambdas that run alongside; it
/// does not follow a process into other methods, and a method that handles several programs is never called safe.
/// </summary>
internal static partial class ProcessRule
{
    private const string LimitTooLate = "The time limit starts only after all output has been read, so a stuck program is never stopped.";
    private const string NoLimit = "Nothing limits how long it waits, so a stuck program blocks it for good.";
    private const string LimitNotUsed = "When its time limit runs out, it does not stop the program, but goes on to wait for it without a limit.";
    private const string CallerDecides = "The caller decides when it stops waiting.";
    private const string NoLimitOnOnePath = "On one path, nothing limits how long it waits, so a stuck program blocks it for good.";

    /// <summary>Null when the compilation has no <c>System.Diagnostics.Process</c>: its references did not load, so silence would mean nothing.</summary>
    public static IReadOnlyList<ProcessSite>? Check(Compilation compilation, CancellationToken cancellationToken = default, MethodCatalogue? methods = null)
    {
        var known = methods ?? MethodCatalogue.BuiltIn;
        var process = compilation.GetTypeByMetadataName("System.Diagnostics.Process");
        var startInfo = compilation.GetTypeByMetadataName("System.Diagnostics.ProcessStartInfo");
        if (process is null || startInfo is null)
        {
            return null;
        }

        return [.. compilation.SyntaxTrees.AsParallel().AsOrdered().WithCancellation(cancellationToken).SelectMany(InTree)];

        List<ProcessSite> InTree(SyntaxTree tree)
        {
            var sites = new List<ProcessSite>();
            var root = tree.GetRoot(cancellationToken);
            var model = compilation.GetSemanticModel(tree);
            var calls = root.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(call => known.MayRunAProgram(NameOf(call)))
                .Select(call => (Call: call, Method: model.GetSymbolInfo(call, cancellationToken).Symbol is IMethodSymbol method ? known.Find(method) : null)).ToList();
            foreach (var group in calls.Where(c => c.Method?.Does == Does.Starts).GroupBy(c => BodyOf(c.Call)))
            {
                sites.Add(new Reader(model, process, startInfo, known, cancellationToken).Read(group.Key, group.First().Call));
            }

            foreach (var (call, method) in calls.Where(c => c.Method?.Does == Does.Runs))
            {
                sites.Add(new Reader(model, process, startInfo, known, cancellationToken).ReadRun(BodyOf(call), call, method!));
            }

            return sites;
        }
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
    /// <param name="ToEnd">False for a read of a single line or block, which does not wait for the stream to end.</param>
    /// <param name="Program">The variable that holds the program, when the call names it.</param>
    /// <param name="Waits">False when the wait is only started here, and it is not clear what waits for it.</param>
    private sealed record Block(SyntaxNode Node, Limit Limit, bool IsRead, string? Stream, bool ToEnd = true, ISymbol? Program = null, bool Waits = true);

    /// <summary>A read that was started and kept as a task.</summary>
    private sealed record ReadTask(string Stream, Limit Limit, bool ToEnd, ISymbol? Program);

    private sealed partial class Reader(SemanticModel model, INamedTypeSymbol process, INamedTypeSymbol startInfo, MethodCatalogue known, CancellationToken cancellationToken)
    {
        private static readonly string[] Streams = ["Output", "Error"];
        private static readonly string[] TimeWords = ["time", "milli", "second", "limit"];

        private readonly HashSet<string> _redirected = [];
        private readonly Dictionary<string, SyntaxNode> _firstRead = [];
        private readonly List<Block> _blocks = [];
        private readonly Dictionary<ISymbol, string> _streamLocals = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<ISymbol, ReadTask> _readTasks = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<string, List<SyntaxNode>> _reads = [];
        private readonly HashSet<string> _emptied = [];
        private readonly HashSet<ISymbol> _programs = new(SymbolEqualityComparer.Default);
        private SyntaxNode _body = null!;
        private SyntaxNode _start = null!;
        private bool _writesInput;
        private bool _handedOn;
        private bool _unclear;
        private bool _callerDecides;
        private bool _escapes;
        private bool _keptInMember;
        private bool _mayCapture;
        private bool _killedAlongside;
        private bool _onlyStoppedAlongside;

        public ProcessSite Read(SyntaxNode body, SyntaxNode start)
        {
            (_body, _start) = (body, start);
            var nodes = body.DescendantNodes(child => child == body || !IsBody(child)).ToList();
            foreach (var node in nodes)
            {
                Visit(node);
            }

            var problems = Problems();
            var reason = problems.Count > 0 ? null : WhyNotJudged();
            var verdict = _redirected.Count == 0 && !_mayCapture ? Verdict.NotApplicable
                : problems.Count > 0 ? Verdict.Unsafe
                : reason is not null ? Verdict.NotJudged
                : Verdict.Safe;
            var line = start.GetLocation().GetLineSpan();
            return new ProcessSite(line.Path, line.StartLinePosition.Line + 1, Display(body), verdict, problems, verdict == Verdict.NotJudged ? reason : null);
        }

        /// <summary>A call that does the whole job, so all that can be missing is the time limit.</summary>
        public ProcessSite ReadRun(SyntaxNode body, InvocationExpressionSyntax call, KnownMethod method)
        {
            (_body, _start) = (body, call);
            var limit = method.Limit == LimitedBy.Always ? Limit.Set : LimitOfRun(call);
            if (limit != Limit.Set && IsAsync(method.Name))
            {
                limit = BlocksOn(call, limit) ?? Limit.Elsewhere;
            }

            var line = call.GetLocation().GetLineSpan();
            return new ProcessSite(line.Path, line.StartLinePosition.Line + 1, Display(body),
                limit switch { Limit.Set => Verdict.Safe, Limit.None => Verdict.Unsafe, _ => Verdict.NotJudged },
                limit == Limit.None ? [NoLimit] : [], limit == Limit.Elsewhere ? CallerDecides : null);
        }

        private string? WhyNotJudged() =>
            _redirected.Count == 0 ? "Whether it captures the output is decided elsewhere."
            : _keptInMember ? "The program is kept in a field, so other methods read or stop it."
            : _programs.Count > 1 ? "It runs several programs."
            : _handedOn || (_escapes && !_redirected.All(_firstRead.ContainsKey)) ? "The program is handed to other code."
            : _onlyStoppedAlongside || (_killedAlongside && !_blocks.Any(b => b.Limit == Limit.Set)) ? "Something that runs alongside stops the program, which this check does not follow."
            : _blocks.Any(b => b.Limit == Limit.Set && b.Waits && WaitsAgain(b.Node)) ? "It waits again and again in a loop, and this check does not follow what ends the loop."
            : _unclear ? "It is not clear what happens when the time limit runs out."
            : _callerDecides ? CallerDecides
            : !_blocks.Any(b => b.Limit == Limit.Set) ? _blocks.All(b => HasAlreadyExited(b.Node)) ? "Nothing here waits for the program." : "It is not clear what ends the wait."
            : !_redirected.All(_emptied.Contains) ? "It stops reading before the output ends."
            : _writesInput ? "It writes input with no time limit, which can block if the program does not read it."
            : null;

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
                    else if (initial is InvocationExpressionSyntax read && ReadBy(read) is { } started && Symbol(read) is IMethodSymbol { Name: var name } && IsAsync(name))
                    {
                        _readTasks[local] = new ReadTask(started, LimitOf(read), ReadsToEnd(read), ProgramOf(read));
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
                if (BlocksOn(name, task.Limit) is { } limit)
                {
                    AddRead(name, limit, task.Stream, task.ToEnd, task.Program);
                }
            }
            else if (_streamLocals.TryGetValue(symbol, out var stream))
            {
                NoteRead(stream, name, !InSingleRead(name));
            }
            else if (StreamOf(symbol) is { } direct && !name.Ancestors().TakeWhile(a => a is ExpressionSyntax or EqualsValueClauseSyntax).OfType<EqualsValueClauseSyntax>()
                         .Any(e => StreamOf(e.Value) is not null))
            {
                NoteRead(direct, name, !InSingleRead(name));
            }
        }

        private void Visit(InvocationExpressionSyntax call, IMethodSymbol method)
        {
            // A timer, watchdog or cancelled token that kills the program: a limit, but not one this can check.
            _killedAlongside |= IsKill(call) && RunsAlongside(call);
            _writesInput |= WritesInputUnlimited(call);

            var does = known.Find(method)?.Does;
            var isRead = does is Does.ReadsOutput or Does.ReadsError or Does.ReadsBoth;
            if ((Is(method, process) || isRead || does == Does.Waits || ReadBy(call) is not null) && ProgramOf(call) is { } program)
            {
                _programs.Add(program);
            }

            if (isRead)
            {
                var streams = does switch { Does.ReadsOutput => ["Output"], Does.ReadsError => ["Error"], _ => Streams };
                if (method.Name.StartsWith("Begin", StringComparison.Ordinal))
                {
                    foreach (var begun in streams)
                    {
                        NoteRead(begun, call, true); // it only starts the reading
                    }
                }
                else if ((IsAsync(method.Name) ? BlocksOn(call, LimitOf(call)) : LimitOf(call)) is { } limit)
                {
                    foreach (var read in streams)
                    {
                        NoteRead(read, call, true);
                    }

                    AddRead(call, limit, streams.Length == 1 ? streams[0] : null, program: ProgramOf(call));
                }
            }
            else if (does == Does.Waits)
            {
                switch (IsAsync(method.Name))
                {
                    case false when !RunsAlongside(call):
                        _blocks.Add(new Block(call, LimitOf(call), IsRead: false, null, Program: ProgramOf(call)));
                        break;
                    case false when TaskAround(call) is { } run && BlocksOn(run, Limit.None) is { } limit:
                        _blocks.Add(new Block(run, limit, IsRead: false, null, Program: ProgramOf(call)));
                        break;
                    case true when !RunsAlongside(call):
                        // A wait that is not awaited here may be raced against a timer, which this does not follow.
                        var ends = BlocksOn(call, LimitOf(call));
                        _blocks.Add(new Block(call, ends ?? Limit.Elsewhere, IsRead: false, null, Program: ProgramOf(call), Waits: ends is not null));
                        break;
                }
            }
            else if (ReadBy(call) is { } stream)
            {
                if ((IsAsync(method.Name) ? BlocksOn(call, LimitOf(call)) : Limit.None) is { } limit)
                {
                    AddRead(call, limit, stream, ReadsToEnd(call), ProgramOf(call));
                }
            }
            else if (method is { Name: "WhenAll" or "WaitAll", ContainingType.Name: "Task" }
                     && call.ArgumentList.DescendantNodes().OfType<SimpleNameSyntax>().Any(n => Symbol(n) is { } s && _readTasks.ContainsKey(s)))
            {
                var ends = method.Name == "WhenAll" ? BlocksOn(call, LimitOfAll(call))
                    : call.ArgumentList.Arguments.Select(a => LimitOf(a.Expression)).FirstOrDefault(l => l is not null) ?? LimitOfAll(call);
                if (ends is { } limit)
                {
                    AddRead(call, limit, null);
                }
            }
        }

        /// <summary>When every read and wait that is waited for together has a limit, so has the whole.</summary>
        private Limit LimitOfAll(InvocationExpressionSyntax whenAll)
        {
            var parts = whenAll.ArgumentList.DescendantNodes().Select(Limit? (n) => n switch
            {
                SimpleNameSyntax name when Symbol(name) is { } s && _readTasks.TryGetValue(s, out var task) => task.Limit,
                InvocationExpressionSyntax call when ReadBy(call) is not null || DoneBy(call) is Does.Waits or Does.ReadsBoth or Does.ReadsOutput or Does.ReadsError => LimitOf(call),
                _ => null,
            }).OfType<Limit>().ToList();
            return parts.Contains(Limit.None) ? Limit.None : parts.Contains(Limit.Elsewhere) ? Limit.Elsewhere : Limit.Set;
        }

        private void NoteRead(string stream, SyntaxNode node, bool toEnd)
        {
            _firstRead.TryAdd(stream, node);
            if (!_reads.TryGetValue(stream, out var reads))
            {
                _reads[stream] = reads = [];
            }

            reads.Add(node);
            if (toEnd)
            {
                _emptied.Add(stream);
            }
        }

        /// <summary>False for one line or block read outside a loop: the rest of the stream stays unread.</summary>
        private bool ReadsToEnd(InvocationExpressionSyntax read) =>
            known.StreamRead(NameOf(read))?.Does != Does.ReadsPart
            || read.Ancestors().TakeWhile(a => a != _body).Any(a => a is WhileStatementSyntax or DoStatementSyntax or ForStatementSyntax or CommonForEachStatementSyntax);

        private bool InSingleRead(SyntaxNode name) =>
            name.Ancestors().TakeWhile(a => a is ExpressionSyntax).OfType<InvocationExpressionSyntax>().FirstOrDefault() is { } call && ReadBy(call) is not null && !ReadsToEnd(call);

        /// <summary>The variable, field or property at the start of a chain such as <c>p.StandardOutput.ReadToEnd()</c>, when it holds a program.</summary>
        private ISymbol? ProgramOf(ExpressionSyntax expression)
        {
            for (var node = expression; ;)
            {
                if (IsProcess(node) && Symbol(node) is { } symbol and (ILocalSymbol or IParameterSymbol or IFieldSymbol or IPropertySymbol))
                {
                    return symbol;
                }

                switch (node)
                {
                    case InvocationExpressionSyntax call:
                        node = call.Expression;
                        break;
                    case MemberAccessExpressionSyntax member:
                        node = member.Expression;
                        break;
                    case PostfixUnaryExpressionSyntax sure:
                        node = sure.Operand;
                        break;
                    case ParenthesizedExpressionSyntax parenthesized:
                        node = parenthesized.Expression;
                        break;
                    default:
                        return null;
                }
            }
        }

        private static bool MayBeSameProgram(Block a, Block b) =>
            a.Program is null || b.Program is null || SymbolEqualityComparer.Default.Equals(a.Program, b.Program);

        /// <summary>False when the wait is known to be for another program than the one read here.</summary>
        private bool IsOf(Block wait, SyntaxNode read) =>
            wait.Program is null || read is not InvocationExpressionSyntax call || ProgramOf(call) is not { } program || SymbolEqualityComparer.Default.Equals(wait.Program, program);

        private void AddRead(SyntaxNode node, Limit limit, string? stream, bool toEnd = true, ISymbol? program = null)
        {
            if (stream is not null)
            {
                NoteRead(stream, node, toEnd);
            }

            if (!RunsAlongside(node))
            {
                _blocks.Add(new Block(node, limit, IsRead: true, stream, toEnd, program));
            }
        }

        private List<string> Problems()
        {
            var problems = new List<string>();
            if (_redirected.Count == 0)
            {
                return problems;
            }

            _killedAlongside |= CanBeStoppedElsewhere();
            foreach (var block in _blocks.Where(b => b.Limit != Limit.Set && b.Waits && !HasAlreadyExited(b.Node)))
            {
                var limits = _blocks.Where(b => b.Limit != Limit.None && MayBeSameProgram(b, block) && MayBothRun(b.Node, block.Node)).ToList();
                var expiries = limits.Where(l => l.Waits && l.Limit == Limit.Set && l.Node.SpanStart < block.Node.SpanStart).Select(l => WhenItRunsOut(EndOf(l.Node), block.Node)).ToList();
                if (expiries.Contains(Expiry.Ends))
                {
                    continue;
                }

                if (_killedAlongside)
                {
                    _onlyStoppedAlongside = true;
                    continue;
                }

                if (block.Limit == Limit.Elsewhere)
                {
                    _callerDecides = true;
                    continue;
                }

                // Before anything that this method limits, a caller may still end the wait.
                var others = limits.Where(l => l.Limit == Limit.Elsewhere && l.Node.SpanStart < block.Node.SpanStart).Select(l => l.Waits ? WhenItRunsOut(EndOf(l.Node), block.Node) : Expiry.Unknown).ToList();
                if (expiries.Contains(Expiry.Unknown) || others.Any(o => o != Expiry.GoesOn))
                {
                    _unclear |= expiries.Contains(Expiry.Unknown);
                    _callerDecides |= others.Contains(Expiry.Ends);
                    continue;
                }

                if (HandedOnBefore(block.Node))
                {
                    _handedOn = true;
                    continue;
                }

                var problem = expiries.Count + others.Count > 0 ? LimitNotUsed
                    : limits.Count > 0 && block.IsRead ? LimitTooLate
                    : _blocks.Any(b => b.Limit != Limit.None && MayBeSameProgram(b, block)) ? NoLimitOnOnePath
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
                else if (_blocks.Any(b => b.IsRead && b.ToEnd && b.Stream is not null && b.Stream != stream && Precedes(b.Node, read)))
                {
                    problems.Add($"It reads {name} only after the other stream has ended, so a program that prints a lot there blocks both sides.");
                }
                else if (!_escapes && _blocks.Any(b => !b.IsRead && IsOf(b, read) && Precedes(b.Node, read) && (b.Node is not InvocationExpressionSyntax wait || BlocksHere(wait))))
                {
                    problems.Add($"It reads {name} only after waiting for the program to end, so a program that prints a lot cannot finish.");
                }
                else if (!_escapes && _programs.Count <= 1 && _blocks.Any(b => !b.IsRead && SkippedBefore(_reads[stream], b.Node)))
                {
                    problems.Add($"On one path, it captures {name} but never reads it, so a program that prints a lot blocks both sides.");
                }
            }

            return problems;
        }

        /// <summary>The call that gives the answer of a limited wait: for <c>task.Wait(5000)</c>, all of it.</summary>
        private static SyntaxNode EndOf(SyntaxNode wait) =>
            wait.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Wait", Parent: InvocationExpressionSyntax call } member && member.Expression == wait ? call : wait;

        /// <summary>The <c>Task.Run</c> whose lambda holds this call.</summary>
        private static InvocationExpressionSyntax? TaskAround(SyntaxNode node) =>
            node.Ancestors().OfType<AnonymousFunctionExpressionSyntax>().FirstOrDefault()?.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax run } && NameOf(run) is "Run" or "StartNew" ? run : null;

        private bool Precedes(SyntaxNode first, SyntaxNode second) =>
            first.SpanStart < second.SpanStart && !RunsAlongside(second) && MayBothRun(first, second);

        /// <summary>True when all these reads are inside one <c>if</c> without a matching <c>else</c>, and the wait comes after it.</summary>
        private bool SkippedBefore(List<SyntaxNode> reads, SyntaxNode wait)
        {
            var choice = reads[0].Ancestors().TakeWhile(a => a != _body).OfType<IfStatementSyntax>()
                .LastOrDefault(i => i.Statement.Span.Contains(reads[0].Span) && !i.Span.Contains(wait.Span) && i.SpanStart < wait.SpanStart);
            return choice is not null && MayBothRun(choice, wait) && reads.All(r => choice.Statement.Span.Contains(r.Span))
                && !(choice.Else is null && AlwaysLeaves(choice.Statement));
        }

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

        private static bool IsAsync(string? name) => name?.EndsWith("Async", StringComparison.Ordinal) == true;

        private Does? DoneBy(InvocationExpressionSyntax call) => Symbol(call) is IMethodSymbol method ? known.Find(method)?.Does : null;

        private bool BlocksHere(InvocationExpressionSyntax wait) => (DoneBy(wait) == Does.Waits && !IsAsync(NameOf(wait))) || BlocksOn(wait, Limit.None, static _ => null) is not null;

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

        /// <summary>The limit a call is given: a time, or a token. The numbers given to a read are sizes.</summary>
        private Limit LimitOf(InvocationExpressionSyntax call) =>
            call.ArgumentList.Arguments.Where(a => ReadBy(call) is null || IsToken(a.Expression))
                .Select(a => LimitOf(a.Expression)).FirstOrDefault(l => l is not null) ?? Limit.None;

        /// <summary>A bare number is a limit only if its parameter says so: it may as well be a number of retries.</summary>
        private Limit LimitOfRun(InvocationExpressionSyntax call) =>
            call.ArgumentList.Arguments.Where(a => model.GetTypeInfo(a.Expression, cancellationToken).ConvertedType?.SpecialType != SpecialType.System_Int32
                    || (model.GetOperation(a, cancellationToken) is IArgumentOperation { Parameter.Name: var name } && TimeWords.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase))))
                .Select(a => LimitOf(a.Expression)).FirstOrDefault(l => l is not null) ?? Limit.None;

        /// <summary>Null when the argument is neither a time nor a token.</summary>
        private Limit? LimitOf(ExpressionSyntax argument)
        {
            var symbol = Symbol(argument);
            var type = model.GetTypeInfo(argument, cancellationToken).ConvertedType;
            if (type?.Name == "CancellationToken")
            {
                return LimitOfToken(argument);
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

        /// <summary>The stream that this call reads, when it is a read of a captured stream.</summary>
        private string? ReadBy(InvocationExpressionSyntax call) =>
            known.StreamRead(NameOf(call)) is not null && call.Expression is MemberAccessExpressionSyntax { Expression: var stream } ? StreamOf(stream) : null;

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
