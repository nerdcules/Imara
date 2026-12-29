using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Imara;

internal enum Verdict
{
    /// <summary>Captures output, within a limit that holds.</summary>
    Safe,

    Unsafe,

    /// <summary>The process goes to other code, or nothing waits for it, so this method alone does not show whether it is safe.</summary>
    NotJudged,

    /// <summary>Captures no output, so the pipe rules do not apply (a program run in the foreground may run as long as it likes).</summary>
    NotApplicable,
}

/// <summary>One method that starts a program, and what is wrong with how it does so.</summary>
internal sealed record ProcessSite(string File, int Line, string Method, Verdict Verdict, IReadOnlyList<string> Problems);

/// <summary>
/// Finds the methods that start a program and capture its output, and checks the two things such copies tend to
/// disagree on: a time limit that really applies, and draining both output pipes. It reads one method at a time and
/// goes by the order of the source text; it does not follow a process into other methods.
/// </summary>
internal static class ProcessRule
{
    private const string LimitTooLate = "The time limit starts only after all output has been read, so a stuck program is never stopped.";
    private const string NoLimit = "Nothing limits how long it waits, so a stuck program blocks it for good.";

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

    private sealed class Reader(SemanticModel model, INamedTypeSymbol process, INamedTypeSymbol startInfo, CancellationToken cancellationToken)
    {
        private static readonly string[] Streams = ["Output", "Error"];

        private readonly HashSet<string> _redirected = [];
        private readonly Dictionary<string, int> _firstRead = [];
        private readonly Dictionary<string, int> _blockingRead = [];
        private int? _limitedWait;
        private bool _unlimitedWait;
        private bool _escapes;

        public ProcessSite Read(SyntaxNode body, SyntaxNode start)
        {
            foreach (var node in body.DescendantNodes(child => child == body || !IsBody(child)))
            {
                Visit(node);
            }

            var problems = Problems();
            var waits = _limitedWait is not null || _unlimitedWait || _blockingRead.Count > 0;
            var verdict = _redirected.Count == 0 ? Verdict.NotApplicable
                : problems.Count > 0 ? Verdict.Unsafe
                : !waits || (_escapes && !HandlesItAll) ? Verdict.NotJudged
                : Verdict.Safe;
            var line = start.GetLocation().GetLineSpan();
            return new ProcessSite(line.Path, line.StartLinePosition.Line + 1, Display(body), verdict, problems);
        }

        /// <summary>This method applies the limit and reads every captured stream itself, so it does not matter who else sees the process.</summary>
        private bool HandlesItAll => _limitedWait is not null && _redirected.All(_firstRead.ContainsKey);

        private void Visit(SyntaxNode node)
        {
            switch (node)
            {
                case AssignmentExpressionSyntax assignment:
                    var target = model.GetSymbolInfo(assignment.Left, cancellationToken).Symbol;
                    if (Is(target, startInfo) && model.GetConstantValue(assignment.Right, cancellationToken) is { Value: true })
                    {
                        foreach (var stream in Streams.Where(s => target!.Name == "RedirectStandard" + s))
                        {
                            _redirected.Add(stream);
                        }
                    }

                    // A process kept in a field or property is read and waited for elsewhere.
                    _escapes |= target is IFieldSymbol or IPropertySymbol && IsProcess(assignment.Right);
                    break;

                case InvocationExpressionSyntax call when model.GetSymbolInfo(call, cancellationToken).Symbol is IMethodSymbol method:
                    Visit(call, method);
                    break;

                case SimpleNameSyntax name when name.Identifier.ValueText is "StandardOutput" or "StandardError"
                                                && Is(model.GetSymbolInfo(name, cancellationToken).Symbol, process):
                    _firstRead.TryAdd(name.Identifier.ValueText["Standard".Length..], name.SpanStart);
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

        private void Visit(InvocationExpressionSyntax call, IMethodSymbol method)
        {
            if (Is(method, process))
            {
                switch (method.Name)
                {
                    case "BeginOutputReadLine":
                        _firstRead.TryAdd("Output", call.SpanStart);
                        break;
                    case "BeginErrorReadLine":
                        _firstRead.TryAdd("Error", call.SpanStart);
                        break;
                    case "WaitForExit" or "WaitForExitAsync" when call.ArgumentList.Arguments.Count == 0:
                        _unlimitedWait = true;
                        break;
                    case "WaitForExit" or "WaitForExitAsync":
                        _limitedWait ??= call.SpanStart;
                        break;
                }
            }
            else if (method.Name == "ReadToEnd" && call.Expression is MemberAccessExpressionSyntax { Expression: var stream }
                     && model.GetSymbolInfo(stream, cancellationToken).Symbol is { Name: "StandardOutput" or "StandardError" } property && Is(property, process))
            {
                _blockingRead.TryAdd(property.Name["Standard".Length..], call.SpanStart);
            }
        }

        private List<string> Problems()
        {
            var problems = new List<string>();
            if (_redirected.Count == 0)
            {
                return problems;
            }

            int? firstBlock = _blockingRead.Count > 0 ? _blockingRead.Values.Min() : null;
            if (_limitedWait is { } wait && firstBlock < wait)
            {
                problems.Add(LimitTooLate);
            }
            else if (_limitedWait is null && (_unlimitedWait || firstBlock is not null))
            {
                problems.Add(NoLimit);
            }

            var waits = _limitedWait is not null || _unlimitedWait || firstBlock is not null;
            foreach (var stream in Streams.Where(_redirected.Contains))
            {
                var name = stream == "Output" ? "standard output" : "error output";
                if (!_firstRead.TryGetValue(stream, out var read))
                {
                    if (waits && !_escapes)
                    {
                        problems.Add($"It captures {name} but never reads it, so a program that prints a lot blocks both sides.");
                    }
                }
                else if (_blockingRead.Any(other => other.Key != stream && other.Value < read))
                {
                    problems.Add($"It reads {name} only after the other stream has ended, so a program that prints a lot there blocks both sides.");
                }
            }

            return problems;
        }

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
