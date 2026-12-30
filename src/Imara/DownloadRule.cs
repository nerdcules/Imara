using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Imara;

/// <summary>
/// Finds downloads that can hang although they seem to have a time limit. When a request asks for its answer as a
/// stream, the client's time limit and the token given to the request end with the headers; each read after that needs
/// a limit of its own. If the method hands the answer to another method of the project, that one is read too. If the limit
/// is up to the callers, the calls to it are looked at.
/// </summary>
internal static class DownloadRule
{
    /// <param name="among">Finds the callers, also in other projects. Without it, only those in this one.</param>
    public static IReadOnlyList<CheckedMethod> Check(Compilation compilation, CancellationToken cancellationToken = default, MethodCatalogue? methods = null, Callers? among = null)
    {
        var known = methods ?? MethodCatalogue.BuiltIn;
        if (compilation.GetTypeByMetadataName("System.Net.Http.HttpClient") is null)
        {
            return [];
        }

        // Measured on .NET Framework 4.8: the time limit ends a stalled Stream.Read, but not a stalled CopyToAsync.
        var isFramework = compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly?.Name == "mscorlib";
        var isOldBrowser = IsOldBrowser([.. compilation.ReferencedAssemblyNames.Select(n => n.Name)], compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly?.Identity.Version.Major ?? 0);
        var callers = among ?? new Callers([compilation], cancellationToken);
        return [.. compilation.SyntaxTrees.AsParallel().AsOrdered().WithCancellation(cancellationToken).SelectMany(InTree)];

        List<CheckedMethod> InTree(SyntaxTree tree)
        {
            var found = new List<CheckedMethod>();
            var model = compilation.GetSemanticModel(tree);
            foreach (var call in tree.GetRoot(cancellationToken).DescendantNodes().OfType<InvocationExpressionSyntax>().Where(c => known.MayDownload(ProcessRule.NameOf(c))))
            {
                var does = model.GetSymbolInfo(call, cancellationToken).Symbol is IMethodSymbol method ? known.Find(method)?.Does : null;
                if ((does == Does.DownloadsStream && !isOldBrowser) || (does == Does.Downloads && call.ArgumentList.Arguments.Any(a => IsHeadersOnly(model, a.Expression))))
                {
                    found.Add(Judge(model, call));
                }
            }

            return found;
        }

        CheckedMethod Judge(SemanticModel model, InvocationExpressionSyntax call)
        {
            var body = ProcessRule.BodyOf(call);
            var alone = new Reader(model, known, body, call, cancellationToken).Judge(isFramework);
            if (isFramework || alone.Verdict != Verdict.NotJudged || model.GetDeclaredSymbol(body, cancellationToken) is not IMethodSymbol method
                || !method.Parameters.Any(p => p.Type.Name == "CancellationToken"))
            {
                return alone;
            }

            var callings = callers.Of(method);
            var isSafe = callings.Count > 0;
            foreach (var calling in callings.Where(c => c.Wait != Limit.Set))
            {
                var judged = new Reader(model, known, body, call, cancellationToken, calling.Tokens).Judge(isFramework);
                if (judged.Verdict == Verdict.Unsafe && calling.Wait == Limit.None)
                {
                    return judged with { Problems = [$"The call on line {Place(calling.Site, call)} gives it no time limit. {judged.Problems[0]}"] };
                }

                isSafe &= judged.Verdict == Verdict.Safe;
            }

            return isSafe && alone.Reason == CallerDecides && callers.SeesAll(method) ? alone with { Verdict = Verdict.Safe, Reason = null } : alone;
        }

        bool IsHeadersOnly(SemanticModel model, ExpressionSyntax argument) =>
            model.GetTypeInfo(argument, cancellationToken).Type?.Name == "HttpCompletionOption" && model.GetConstantValue(argument, cancellationToken) is { Value: 1 };
    }

    private const string CallerDecides = "The caller decides when it stops reading.";

    /// <summary>
    /// A Blazor app that runs in the browser, before .NET 10. Measured on .NET 8: GetStreamAsync first waits for the whole
    /// answer there, under the client's time limit. On .NET 10 it does not.
    /// </summary>
    internal static bool IsOldBrowser(IReadOnlyCollection<string> references, int version) => version < 10
        && references.Contains("Microsoft.AspNetCore.Components.WebAssembly")
        && !references.Contains("Microsoft.AspNetCore.Http"); // the server of such an app

    /// <summary>The tree may be in a project that this one refers to. Null if it is in neither.</summary>
    private static SemanticModel? ModelOf(SyntaxTree tree, Compilation compilation)
    {
        var seen = new HashSet<Compilation> { compilation };
        var next = new Queue<Compilation>(seen);
        while (next.TryDequeue(out var current))
        {
            if (current.ContainsSyntaxTree(tree))
            {
                return current.GetSemanticModel(tree);
            }

            foreach (var reference in current.References.OfType<CompilationReference>().Where(r => seen.Add(r.Compilation)))
            {
                next.Enqueue(reference.Compilation);
            }
        }

        return null;
    }

    private static string Place(SyntaxNode node, SyntaxNode from) => node.SyntaxTree == from.SyntaxTree ? $"{LineOf(node)}" : $"{LineOf(node)} of {Path.GetFileName(node.SyntaxTree.FilePath)}";

    private static int LineOf(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    /// <summary>A callback on a token, or a race against a timer.</summary>
    internal static bool EndedAlongside(IEnumerable<SyntaxNode> nodes, SemanticModel model, CancellationToken cancellationToken) => nodes.OfType<InvocationExpressionSyntax>().Any(c =>
        ProcessRule.NameOf(c) is "Register" or "UnsafeRegister" or "WhenAny" && model.GetSymbolInfo(c, cancellationToken).Symbol?.ContainingType?.Name is "CancellationToken" or "Task");

    /// <param name="Node">The read itself, which may be in a method that this one calls.</param>
    /// <param name="At">Where this method reads, or calls the method that does.</param>
    private sealed record BodyRead(SyntaxNode Node, SyntaxNode At, Limit Limit);

    /// <summary>Reads one method that starts a download, or one that is given the answer by its caller.</summary>
    /// <param name="start">The request, or null in a method that is given the answer.</param>
    private sealed class Reader(SemanticModel model, MethodCatalogue known, SyntaxNode body, InvocationExpressionSyntax? start, CancellationToken cancellationToken, IReadOnlyDictionary<ISymbol, Limit>? given = null, int depth = 0)
    {
        private const int MaxDepth = 3;

        private readonly HashSet<ISymbol> _holders = new(SymbolEqualityComparer.Default);
        private readonly List<BodyRead> _reads = [];
        private readonly Dictionary<InvocationExpressionSyntax, Reader?> _followed = [];
        private readonly TimeLimits _limits = new(model, body, cancellationToken, given);
        private bool _handedOn;
        private bool _returned;
        private bool _endedAlongside;
        private bool _isEventStream;

        private void Read()
        {
            var nodes = body.DescendantNodes().ToList();
            FindHolders(nodes);
            foreach (var node in nodes)
            {
                Visit(node);
            }

            // What was read into memory is read again without waiting.
            if (_reads.FirstOrDefault(r => r.At is InvocationExpressionSyntax c && ProcessRule.NameOf(c) == "LoadIntoBufferAsync") is { } loaded)
            {
                _reads.RemoveAll(r => r.At.SpanStart > loaded.At.SpanStart);
            }

            _endedAlongside |= EndedAlongside(nodes, model, cancellationToken);
            _isEventStream |= IsEventStream(nodes);
        }

        public CheckedMethod Judge(bool isFramework)
        {
            Read();
            _handedOn |= _returned;
            var unlimited = _reads.Where(r => r.Limit == Limit.None).Select(r => r.Node).FirstOrDefault();
            var (verdict, reason) =
                _reads.Count == 0 && !_handedOn ? (Verdict.NotApplicable, null)
                : isFramework ? (Verdict.NotJudged, "On .NET Framework the client's time limit covers some reads and not others, which this check does not tell apart.")
                : unlimited is not null && _endedAlongside ? (Verdict.NotJudged, "Something that runs alongside may end the download, which this check does not follow.")
                : unlimited is not null && _isEventStream ? (Verdict.NotJudged, "It listens to a stream of events, which may be meant to stay open.")
                : unlimited is not null ? (Verdict.Unsafe, null)
                : _handedOn ? (Verdict.NotJudged, "The answer is handed to other code, which reads it.")
                : _reads.Any(r => r.Limit == Limit.Elsewhere) ? (Verdict.NotJudged, CallerDecides)
                : (Verdict.Safe, (string?)null);
            return new CheckedMethod(start!.SyntaxTree.FilePath, LineOf(start), ProcessRule.Display(model, body, cancellationToken), verdict,
                verdict == Verdict.Unsafe ? [Problem(unlimited!)] : [], reason, Job.Download);
        }

        private string Problem(SyntaxNode read) => start!.ArgumentList.Arguments.Any(a => IsToken(a.Expression))
            ? $"The token is given to the request but not to the read on line {Place(read, start)}. Once the headers are in, neither the token nor the client's time limit applies, so a server that stops sending blocks it for good."
            : $"The client's time limit ends when the headers are in. The read on line {Place(read, start)} has none, so a server that stops sending blocks it for good.";

        /// <summary>The variables that hold the answer, its stream, or a reader of it.</summary>
        private void FindHolders(List<SyntaxNode> nodes)
        {
            for (var before = -1; before != _holders.Count;)
            {
                before = _holders.Count;
                foreach (var node in nodes)
                {
                    var (holder, value) = node switch
                    {
                        VariableDeclaratorSyntax { Initializer.Value: var initial } => (model.GetDeclaredSymbol(node, cancellationToken), initial),
                        AssignmentExpressionSyntax assignment => (Symbol(assignment.Left), assignment.Right),
                        _ => (null, null),
                    };
                    if (holder is ILocalSymbol or IParameterSymbol && IsAnswer(value!))
                    {
                        _holders.Add(holder);
                    }
                }
            }
        }

        private void Visit(SyntaxNode node)
        {
            switch (node)
            {
                case InvocationExpressionSyntax call when Symbol(call) is IMethodSymbol method:
                    var does = known.Find(method)?.Does;
                    var on = (call.Expression as MemberAccessExpressionSyntax)?.Expression;
                    if ((on is not null && (does == Does.ReadsBody || known.StreamRead(method.Name) is not null) && IsAnswer(on))
                        || (does == Does.ReadsArgument && call.ArgumentList.Arguments.Any(a => IsAnswer(a.Expression))))
                    {
                        _reads.Add(new BodyRead(call, call, LimitOf(call)));
                    }
                    else if (does is null && Follow(call) is { } followed)
                    {
                        Take(followed, call);
                    }

                    break;

                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: var from } } call when Symbol(call) is null && IsAnswer(from):
                    _handedOn = true; // it cannot be told what this does, for example because a library is missing
                    break;

                case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "EndOfStream", Expression: var peeked } when IsAnswer(peeked):
                    _reads.Add(new BodyRead(node, node, Limit.None)); // it reads ahead, and takes no token
                    break;

                case ArgumentSyntax { Parent.Parent: { } taker } argument when IsAnswer(argument.Expression):
                    // A stream of the project's own may not pass the token on, so with it no read is called safe.
                    _handedOn |= (taker is BaseObjectCreationExpressionSyntax made && !IsFromSystem(model.GetTypeInfo(made, cancellationToken).Type)) || (!(taker is ExpressionSyntax wrapped && IsAnswer(wrapped))
                        && !(taker is InvocationExpressionSyntax reads && (DoneBy(reads) == Does.ReadsArgument || Follow(reads) is not null)));
                    break;

                case AssignmentExpressionSyntax { Left: var kept } assignment when Symbol(kept) is IFieldSymbol or IPropertySymbol:
                    _handedOn |= IsAnswer(assignment.Right);
                    break;

                case ReturnStatementSyntax { Expression: { } returned }:
                    _returned |= IsAnswer(returned);
                    break;

                case ArrowExpressionClauseSyntax arrow:
                    _returned |= IsAnswer(arrow.Expression);
                    break;

                case AnonymousFunctionExpressionSyntax { ExpressionBody: { } result } lambda when IsAnswer(result):
                    _handedOn |= !(lambda.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax through } && IsAnswer(through));
                    break;
            }
        }

        /// <summary>
        /// The method of this project that the call hands the answer to, already read; or null if there is none, or if it is
        /// not certain which code runs.
        /// </summary>
        private Reader? Follow(InvocationExpressionSyntax call)
        {
            if (_followed.TryGetValue(call, out var before))
            {
                return before;
            }

            _followed[call] = null; // while this call is looked at, it hands on nothing
            if (depth == MaxDepth || model.GetOperation(call, cancellationToken) is not IInvocationOperation operation
                || operation.TargetMethod.OriginalDefinition is not { IsAbstract: false, IsVirtual: false, IsOverride: false, MethodKind: not MethodKind.DelegateInvoke } called)
            {
                return null;
            }

            called = called.PartialImplementationPart ?? called;
            var answers = operation.Arguments.Where(a => a.Value.Syntax is ExpressionSyntax value && a.ArgumentKind == ArgumentKind.Explicit && IsAnswer(value)).ToList();
            if (answers.Count == 0 || called.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken) is not { } declaration
                || ModelOf(declaration.SyntaxTree, model.Compilation) is not { } there || there.GetDeclaredSymbol(declaration, cancellationToken) is not IMethodSymbol declared)
            {
                return null;
            }

            var tokens = new Dictionary<ISymbol, Limit>(SymbolEqualityComparer.Default);
            foreach (var argument in operation.Arguments.Where(a => a.Parameter?.Type.Name == "CancellationToken"))
            {
                tokens[declared.Parameters[argument.Parameter!.Ordinal]] = argument is { ArgumentKind: ArgumentKind.Explicit, Value.Syntax: ExpressionSyntax token } ? _limits.Of(token) ?? Limit.Elsewhere : Limit.None;
            }

            var reader = new Reader(there, known, declaration, null, cancellationToken, tokens, depth + 1);
            reader._holders.UnionWith(answers.Select(a => declared.Parameters[a.Parameter!.Ordinal]));
            reader.Read();
            return _followed[call] = reader;
        }

        /// <summary>What the called method does with the answer is done by this one, under the limit that this one waits with.</summary>
        private void Take(Reader followed, InvocationExpressionSyntax call)
        {
            var wait = Waits(call, Limit.None);
            _reads.AddRange(followed._reads.Select(r => new BodyRead(r.Node, call, wait == Limit.Set || r.Limit == Limit.None ? wait : r.Limit)));
            _handedOn |= followed._handedOn;
            _endedAlongside |= followed._endedAlongside;
            _isEventStream |= followed._isEventStream;
        }

        /// <summary>The answer, its content or stream, a reader around that stream, or a task of one of these.</summary>
        private bool IsAnswer(ExpressionSyntax expression) => expression switch
        {
            _ when expression == start => true,
            ParenthesizedExpressionSyntax inner => IsAnswer(inner.Expression),
            AwaitExpressionSyntax inner => IsAnswer(inner.Expression),
            PostfixUnaryExpressionSyntax inner => IsAnswer(inner.Operand),
            CastExpressionSyntax inner => IsAnswer(inner.Expression),
            BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AsExpression or (int)SyntaxKind.CoalesceExpression } either => IsAnswer(either.Left),
            ConditionalExpressionSyntax choice => IsAnswer(choice.WhenTrue) || IsAnswer(choice.WhenFalse),
            MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Content" or "Result" or "BaseStream" } part => IsAnswer(part.Expression),
            BaseObjectCreationExpressionSyntax { ArgumentList.Arguments: { Count: > 0 } given } made => IsStreamOrReader(model.GetTypeInfo(made, cancellationToken).Type) && given.Any(a => IsAnswer(a.Expression)),
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } call =>
                ((member.Name.Identifier.ValueText is "ConfigureAwait" or "GetAwaiter" or "GetResult" or "WaitAsync" or "EnsureSuccessStatusCode" || DoneBy(call) == Does.OpensBody) && IsAnswer(member.Expression))
                || IsRunBy(call) || Follow(call)?._returned == true,
            InvocationExpressionSyntax call => IsRunBy(call) || Follow(call)?._returned == true,
            IdentifierNameSyntax name => Symbol(name) is { } symbol && _holders.Contains(symbol),
            _ => false,
        };

        /// <summary><c>retry.ExecuteAsync(() => client.GetAsync(…))</c>, which returns what the lambda does.</summary>
        private bool IsRunBy(InvocationExpressionSyntax call) =>
            start is not null && call.Span.Contains(start.Span) && call.ArgumentList.Arguments.Any(a => a.Expression is AnonymousFunctionExpressionSyntax { ExpressionBody: { } result } && IsAnswer(result))
            && Unwrapped(model.GetTypeInfo(call, cancellationToken).Type)?.Name is "HttpResponseMessage" or "Stream";

        private static ITypeSymbol? Unwrapped(ITypeSymbol? type) => type is INamedTypeSymbol { Name: "Task" or "ValueTask", TypeArguments: [var inner] } ? inner : type;

        /// <summary>One of .NET's own, or one of this project that has nothing to do with time.</summary>
        private bool IsStreamOrReader(ITypeSymbol? type)
        {
            while (!IsFromSystem(type))
            {
                if (type is null || type.DeclaringSyntaxReferences.IsEmpty || type.DeclaringSyntaxReferences.Any(r => MaySetALimit(r.GetSyntax(cancellationToken))))
                {
                    return false;
                }

                type = type.BaseType;
            }

            for (; type is not null; type = type.BaseType)
            {
                if (type.Name is "Stream" or "TextReader" && type.ContainingNamespace?.ToDisplayString() == "System.IO")
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>It names a time or a timer, or calls code that is neither its own nor .NET's.</summary>
        private bool MaySetALimit(SyntaxNode type)
        {
            return ModelOf(type.SyntaxTree, model.Compilation) is not { } there || type.DescendantNodes().Any(n => n switch
            {
                InvocationExpressionSyntax call => there.GetSymbolInfo(call, cancellationToken).Symbol is not { } called
                    || !(IsFromSystem(called.ContainingType) || called.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == type.SyntaxTree && type.Span.Contains(r.Span))),
                SimpleNameSyntax { Identifier.ValueText: var name } => name is "TimeSpan" or "CancellationTokenSource" or "CancelAfter" or "WaitAsync" or "WhenAny" or "Delay" or "Register" or "DateTime" or "DateTimeOffset" or "TickCount64" or "TickCount"
                    || name.Contains("Timer", StringComparison.OrdinalIgnoreCase) || name.Contains("Stopwatch", StringComparison.OrdinalIgnoreCase) || name.Contains("Deadline", StringComparison.OrdinalIgnoreCase),
                _ => false,
            });
        }

        private static bool IsFromSystem(ITypeSymbol? type)
        {
            var outermost = type?.ContainingNamespace;
            while (outermost is { ContainingNamespace.IsGlobalNamespace: false })
            {
                outermost = outermost.ContainingNamespace;
            }

            return outermost?.Name == "System";
        }

        private Limit LimitOf(InvocationExpressionSyntax read)
        {
            var token = read.ArgumentList.Arguments.Where(a => IsToken(a.Expression)).Select(a => _limits.Of(a.Expression)).FirstOrDefault(l => l is not null) ?? Limit.None;
            return Waits(read, token);
        }

        /// <summary>The limit under which this method, or the one that called it, waits for the call.</summary>
        private Limit Waits(InvocationExpressionSyntax call, Limit limit) =>
            !IsTask(call) ? limit
            : TimeLimits.BlocksOn(call, limit, _limits.Of) is { } wait ? wait
            : limit == Limit.Set || (start is null && call.Parent is (ReturnStatementSyntax or ArrowExpressionClauseSyntax)) ? limit
            : Limit.Elsewhere;

        private bool IsTask(InvocationExpressionSyntax call) =>
            model.GetTypeInfo(call, cancellationToken).Type?.Name is "Task" or "ValueTask" or "IAsyncEnumerable" or "ConfiguredCancelableAsyncEnumerable";

        /// <summary>It says so, or it switches the client's own limit off and then reads line by line.</summary>
        private static bool IsEventStream(List<SyntaxNode> nodes) => nodes.OfType<LiteralExpressionSyntax>().Any(l => l.Token.Value is "text/event-stream")
            || (nodes.OfType<IdentifierNameSyntax>().Any(n => n.Identifier.ValueText == "InfiniteTimeSpan")
                && nodes.OfType<InvocationExpressionSyntax>().Any(c => ProcessRule.NameOf(c) is "ReadLine" or "ReadLineAsync" && c.Ancestors().Any(a => a is WhileStatementSyntax or ForStatementSyntax or DoStatementSyntax)));

        private bool IsToken(ExpressionSyntax argument) => model.GetTypeInfo(argument, cancellationToken).ConvertedType?.Name == "CancellationToken";

        private Does? DoneBy(InvocationExpressionSyntax call) => Symbol(call) is IMethodSymbol method ? known.Find(method)?.Does : null;

        private ISymbol? Symbol(SyntaxNode node) => model.GetSymbolInfo(node, cancellationToken).Symbol;
    }
}
