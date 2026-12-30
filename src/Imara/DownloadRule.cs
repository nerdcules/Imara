using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Imara;

/// <summary>
/// Finds downloads that can hang although they seem to have a time limit. When a request asks for its answer as a
/// stream, the client's time limit and the token given to the request end with the headers; each read after that needs
/// a limit of its own. Like <see cref="ProcessRule"/>, it reads one method at a time.
/// </summary>
internal static class DownloadRule
{
    public static IReadOnlyList<CheckedMethod> Check(Compilation compilation, CancellationToken cancellationToken = default, MethodCatalogue? methods = null)
    {
        var known = methods ?? MethodCatalogue.BuiltIn;
        if (compilation.GetTypeByMetadataName("System.Net.Http.HttpClient") is null)
        {
            return [];
        }

        // Measured on .NET Framework 4.8: the time limit ends a stalled Stream.Read, but not a stalled CopyToAsync.
        var isFramework = compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly?.Name == "mscorlib";
        return [.. compilation.SyntaxTrees.AsParallel().AsOrdered().WithCancellation(cancellationToken).SelectMany(InTree)];

        List<CheckedMethod> InTree(SyntaxTree tree)
        {
            var found = new List<CheckedMethod>();
            var model = compilation.GetSemanticModel(tree);
            foreach (var call in tree.GetRoot(cancellationToken).DescendantNodes().OfType<InvocationExpressionSyntax>().Where(c => known.MayDownload(ProcessRule.NameOf(c))))
            {
                var does = model.GetSymbolInfo(call, cancellationToken).Symbol is IMethodSymbol method ? known.Find(method)?.Does : null;
                if (does == Does.DownloadsStream || (does == Does.Downloads && call.ArgumentList.Arguments.Any(a => IsHeadersOnly(model, a.Expression))))
                {
                    found.Add(new Reader(model, known, call, cancellationToken).Read(isFramework));
                }
            }

            return found;
        }

        bool IsHeadersOnly(SemanticModel model, ExpressionSyntax argument) =>
            model.GetTypeInfo(argument, cancellationToken).Type?.Name == "HttpCompletionOption" && model.GetConstantValue(argument, cancellationToken) is { Value: 1 };
    }

    private sealed class Reader(SemanticModel model, MethodCatalogue known, InvocationExpressionSyntax start, CancellationToken cancellationToken)
    {
        private readonly SyntaxNode _body = ProcessRule.BodyOf(start);
        private readonly HashSet<ISymbol> _holders = new(SymbolEqualityComparer.Default);
        private readonly List<(SyntaxNode Node, Limit Limit)> _reads = [];
        private TimeLimits _limits = null!;
        private bool _handedOn;

        public CheckedMethod Read(bool isFramework)
        {
            _limits = new TimeLimits(model, _body, cancellationToken);
            var nodes = _body.DescendantNodes().ToList();
            FindHolders(nodes);
            foreach (var node in nodes)
            {
                Visit(node);
            }

            // What was read into memory is read again without waiting.
            var loaded = _reads.FirstOrDefault(r => r.Node is InvocationExpressionSyntax c && ProcessRule.NameOf(c) == "LoadIntoBufferAsync");
            if (loaded.Node is not null)
            {
                _reads.RemoveAll(r => r.Node.SpanStart > loaded.Node.SpanStart);
            }

            var unlimited = _reads.Where(r => r.Limit == Limit.None).Select(r => r.Node).FirstOrDefault();
            var (verdict, reason) =
                _reads.Count == 0 && !_handedOn ? (Verdict.NotApplicable, null)
                : isFramework ? (Verdict.NotJudged, "On .NET Framework the client's time limit covers some reads and not others, which this check does not tell apart.")
                : unlimited is not null && EndedAlongside(nodes) ? (Verdict.NotJudged, "Something that runs alongside may end the download, which this check does not follow.")
                : unlimited is not null && IsEventStream(nodes) ? (Verdict.NotJudged, "It listens to a stream of events, which may be meant to stay open.")
                : unlimited is not null ? (Verdict.Unsafe, null)
                : _handedOn ? (Verdict.NotJudged, "The answer is handed to other code, which reads it.")
                : _reads.Any(r => r.Limit == Limit.Elsewhere) ? (Verdict.NotJudged, "The caller decides when it stops reading.")
                : (Verdict.Safe, (string?)null);
            return new CheckedMethod(start.SyntaxTree.FilePath, LineOf(start), ProcessRule.Display(model, _body, cancellationToken), verdict,
                verdict == Verdict.Unsafe ? [Problem(unlimited!)] : [], reason, Job.Download);
        }

        private string Problem(SyntaxNode read) => start.ArgumentList.Arguments.Any(a => IsToken(a.Expression))
            ? $"The token is given to the request but not to the read on line {LineOf(read)}. Once the headers are in, neither the token nor the client's time limit applies, so a server that stops sending blocks it for good."
            : $"The client's time limit ends when the headers are in. The read on line {LineOf(read)} has none, so a server that stops sending blocks it for good.";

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
                        _reads.Add((call, LimitOf(call)));
                    }

                    break;

                case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "EndOfStream", Expression: var peeked } when IsAnswer(peeked):
                    _reads.Add((node, Limit.None)); // it reads ahead, and takes no token
                    break;

                case ArgumentSyntax { Parent.Parent: { } taker } argument when IsAnswer(argument.Expression):
                    _handedOn |= !(taker is ExpressionSyntax wrapped && IsAnswer(wrapped))
                        && !(taker is InvocationExpressionSyntax reads && Symbol(reads) is IMethodSymbol reader && known.Find(reader)?.Does == Does.ReadsArgument);
                    break;

                case AssignmentExpressionSyntax { Left: var kept } assignment when Symbol(kept) is IFieldSymbol or IPropertySymbol:
                    _handedOn |= IsAnswer(assignment.Right);
                    break;

                case ReturnStatementSyntax { Expression: { } returned }:
                    _handedOn |= IsAnswer(returned);
                    break;

                case ArrowExpressionClauseSyntax arrow:
                    _handedOn |= IsAnswer(arrow.Expression);
                    break;

                case AnonymousFunctionExpressionSyntax { ExpressionBody: { } result } lambda when IsAnswer(result):
                    _handedOn |= !(lambda.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax through } && IsAnswer(through));
                    break;
            }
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
                || IsRunBy(call),
            InvocationExpressionSyntax call => IsRunBy(call),
            IdentifierNameSyntax name => Symbol(name) is { } symbol && _holders.Contains(symbol),
            _ => false,
        };

        /// <summary><c>retry.ExecuteAsync(() => client.GetAsync(…))</c>, which returns what the lambda does.</summary>
        private bool IsRunBy(InvocationExpressionSyntax call) =>
            call.Span.Contains(start.Span) && call.ArgumentList.Arguments.Any(a => a.Expression is AnonymousFunctionExpressionSyntax { ExpressionBody: { } result } && IsAnswer(result))
            && Unwrapped(model.GetTypeInfo(call, cancellationToken).Type)?.Name is "HttpResponseMessage" or "Stream";

        private static ITypeSymbol? Unwrapped(ITypeSymbol? type) => type is INamedTypeSymbol { Name: "Task" or "ValueTask", TypeArguments: [var inner] } ? inner : type;

        private static bool IsStreamOrReader(ITypeSymbol? type)
        {
            for (; type is not null; type = type.BaseType)
            {
                if (type.Name is "Stream" or "TextReader" && type.ContainingNamespace?.ToDisplayString() == "System.IO")
                {
                    return true;
                }
            }

            return false;
        }

        private Limit LimitOf(InvocationExpressionSyntax read)
        {
            var token = read.ArgumentList.Arguments.Where(a => IsToken(a.Expression)).Select(a => _limits.Of(a.Expression)).FirstOrDefault(l => l is not null) ?? Limit.None;
            return model.GetTypeInfo(read, cancellationToken).Type?.Name is "Task" or "ValueTask" or "IAsyncEnumerable" or "ConfiguredCancelableAsyncEnumerable"
                ? TimeLimits.BlocksOn(read, token, _limits.Of) ?? (token == Limit.Set ? Limit.Set : Limit.Elsewhere)
                : token;
        }

        /// <summary>A callback on a token, or a race against a timer.</summary>
        private bool EndedAlongside(List<SyntaxNode> nodes) => nodes.OfType<InvocationExpressionSyntax>().Any(c =>
            ProcessRule.NameOf(c) is "Register" or "UnsafeRegister" or "WhenAny" && Symbol(c)?.ContainingType?.Name is "CancellationToken" or "Task");

        private static bool IsEventStream(List<SyntaxNode> nodes) => nodes.OfType<LiteralExpressionSyntax>().Any(l => l.Token.Value is "text/event-stream");

        private bool IsToken(ExpressionSyntax argument) => model.GetTypeInfo(argument, cancellationToken).ConvertedType?.Name == "CancellationToken";

        private Does? DoneBy(InvocationExpressionSyntax call) => Symbol(call) is IMethodSymbol method ? known.Find(method)?.Does : null;

        private ISymbol? Symbol(SyntaxNode node) => model.GetSymbolInfo(node, cancellationToken).Symbol;

        private static int LineOf(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
    }
}
