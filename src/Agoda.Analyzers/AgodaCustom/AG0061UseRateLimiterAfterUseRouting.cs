using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Agoda.Analyzers.AgodaCustom
{
    /// <summary>
    /// Reports <c>UseRateLimiter()</c> when <c>UseRouting()</c> is called later in the same method body and the
    /// compilation uses endpoint rate-limit policies (<c>RequireRateLimiting</c> or <c>[EnableRateLimiting]</c>).
    /// Endpoint policies are only applied when the limiter runs after routing, because it needs the selected endpoint.
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class AG0061UseRateLimiterAfterUseRouting : DiagnosticAnalyzer
    {
        public const string DIAGNOSTIC_ID = "AG0061";

        private const string BuilderNamespace = "Microsoft.AspNetCore.Builder";
        private const string RateLimitingNamespace = "Microsoft.AspNetCore.RateLimiting";

        private const string UseRateLimiterName = "UseRateLimiter";
        private const string UseRoutingName = "UseRouting";
        private const string RequireRateLimitingName = "RequireRateLimiting";

        private static readonly LocalizableString Title = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0061Title),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString MessageFormat = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0061MessageFormat),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString Description = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0061Description),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly DiagnosticDescriptor Descriptor = new DiagnosticDescriptor(
            DIAGNOSTIC_ID,
            Title,
            MessageFormat,
            AnalyzerCategory.SecurityRules,
            DiagnosticSeverity.Warning,
            AnalyzerConstants.EnabledByDefault,
            Description,
            $"https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/{DIAGNOSTIC_ID}.md");

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
            ImmutableArray.Create(Descriptor);

        // The Microsoft public key token that ASP.NET Core assemblies carry. A look-alike type in the analysed code,
        // or in an assembly that only borrows the name, is not the framework type.
        private static readonly byte[] FrameworkPublicKeyToken = { 0xad, 0xb9, 0x79, 0x38, 0x29, 0xdd, 0xae, 0x60 };

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(compilationContext =>
            {
                var policies = new EndpointPolicyScan(compilationContext.Compilation);
                compilationContext.RegisterSyntaxNodeAction(
                    nodeContext => AnalyzeInvocation(nodeContext, policies),
                    SyntaxKind.InvocationExpression);
            });
        }

        private static void AnalyzeInvocation(SyntaxNodeAnalysisContext context, EndpointPolicyScan policies)
        {
            var invocation = (InvocationExpressionSyntax)context.Node;

            // The name check is only a cheap filter; the framework method is then resolved through the semantic model.
            var limiterName = GetInvokedNameToken(invocation);
            if (limiterName.ValueText != UseRateLimiterName)
                return;

            var limiterMethod = GetFrameworkMethod(context.SemanticModel, invocation, "RateLimiterApplicationBuilderExtensions", UseRateLimiterName, context.CancellationToken);
            if (limiterMethod == null)
                return;

            var limiterBuilder = GetBuilderKey(context.SemanticModel, invocation, limiterMethod);
            var body = GetBody(invocation);
            var routingAfter = false;
            var routingBefore = false;

            foreach (var candidate in body
                         .DescendantNodes(node => node == body || !IsBodyBoundary(node))
                         .OfType<InvocationExpressionSyntax>())
            {
                if (candidate == invocation || GetInvokedNameToken(candidate).ValueText != UseRoutingName)
                    continue;

                var routingMethod = GetFrameworkMethod(context.SemanticModel, candidate, "EndpointRoutingApplicationBuilderExtensions", UseRoutingName, context.CancellationToken);
                if (routingMethod == null || AreMutuallyExclusive(invocation, candidate))
                    continue;

                // Two different builders are two pipelines. When a receiver cannot be resolved the calls are assumed to
                // share one.
                var routingBuilder = GetBuilderKey(context.SemanticModel, candidate, routingMethod);
                if (limiterBuilder != null && routingBuilder != null && !AreSameBuilder(limiterBuilder, routingBuilder))
                    continue;

                // app.UseRouting(); app = fresh; app.UseRateLimiter() is a new pipeline. The symbol is the same local,
                // but the value that reaches the later call is not the builder the earlier call used.
                if (ReassignedBetween(context.SemanticModel, body, candidate, invocation, limiterBuilder))
                    continue;

                // Order is the order in which the calls finish evaluating: a receiver or an argument finishes before the
                // call that contains it, so a fluent chain and a nested static call both come out right.
                if (candidate.Span.End > invocation.Span.End)
                    routingAfter = true;
                else if (IsStraightLineBefore(candidate, invocation))
                    routingBefore = true;
            }

            // A limiter that already follows a UseRouting call sees the endpoint.
            if (!routingAfter || routingBefore)
                return;

            if (!policies.AreUsed(context.CancellationToken))
                return;

            context.ReportDiagnostic(Diagnostic.Create(
                Descriptor,
                limiterName.GetLocation(),
                properties: ImmutableDictionary<string, string>.Empty.Add(AnalyzerConstants.KEY_TECH_DEBT_IN_MINUTES, "10")));
        }

        private static SyntaxToken GetInvokedNameToken(InvocationExpressionSyntax invocation)
        {
            ExpressionSyntax expression = invocation.Expression;
            while (true)
            {
                switch (expression)
                {
                    case MemberAccessExpressionSyntax memberAccess:
                        expression = memberAccess.Name;
                        continue;
                    case MemberBindingExpressionSyntax memberBinding:
                        expression = memberBinding.Name;
                        continue;
                    case GenericNameSyntax generic:
                        return generic.Identifier;
                    case IdentifierNameSyntax identifier:
                        return identifier.Identifier;
                    default:
                        return default;
                }
            }
        }

        /// <summary>
        /// A method body here is a method, constructor, accessor, local function, lambda or anonymous method, a member
        /// initializer, or the file itself for top-level statements. Code in a nested body is not part of the pipeline
        /// of the enclosing one: <c>UseWhen</c> and <c>Map</c> branches build their own pipeline.
        /// </summary>
        private static SyntaxNode GetBody(SyntaxNode node)
        {
            for (var current = node.Parent; current != null; current = current.Parent)
            {
                if (IsBodyBoundary(current))
                    return current;
            }

            return node.SyntaxTree.GetRoot();
        }

        private static bool IsBodyBoundary(SyntaxNode node) =>
            node is AnonymousFunctionExpressionSyntax
            || node is LocalFunctionStatementSyntax
            || node is AccessorDeclarationSyntax
            || (node is MemberDeclarationSyntax && !(node is GlobalStatementSyntax));

        /// <summary>
        /// True when the two nodes are in different arms of the same if/else, conditional expression, switch statement
        /// or switch expression, so at most one of them runs.
        /// </summary>
        private static bool AreMutuallyExclusive(SyntaxNode first, SyntaxNode second)
        {
            var firstPath = first.AncestorsAndSelf().ToList();
            SyntaxNode lowestCommon = null;
            SyntaxNode secondChild = null;
            for (var current = second; current != null; secondChild = current, current = current.Parent)
            {
                if (firstPath.Contains(current))
                {
                    lowestCommon = current;
                    break;
                }
            }

            // One call nested in the other, as in a fluent chain, is not a pair of alternatives.
            if (lowestCommon == null || lowestCommon == first || lowestCommon == second)
                return false;

            var firstChild = firstPath.Last(node => node.Parent == lowestCommon);
            if (firstChild == secondChild)
                return false;

            switch (lowestCommon)
            {
                case IfStatementSyntax ifStatement:
                    return IsArm(ifStatement, firstChild) && IsArm(ifStatement, secondChild);
                case ConditionalExpressionSyntax conditional:
                    return IsArm(conditional, firstChild) && IsArm(conditional, secondChild);
                case SwitchStatementSyntax _:
                    return firstChild is SwitchSectionSyntax && secondChild is SwitchSectionSyntax;
                case SwitchExpressionSyntax _:
                    return firstChild is SwitchExpressionArmSyntax && secondChild is SwitchExpressionArmSyntax;
                default:
                    return false;
            }
        }

        private static bool IsArm(IfStatementSyntax ifStatement, SyntaxNode child) =>
            child == ifStatement.Statement || child == ifStatement.Else;

        private static bool IsArm(ConditionalExpressionSyntax conditional, SyntaxNode child) =>
            child == conditional.WhenTrue || child == conditional.WhenFalse;

        private static IMethodSymbol GetFrameworkMethod(
            SemanticModel model, InvocationExpressionSyntax invocation, string containingTypeName, string methodName, CancellationToken cancellationToken)
        {
            var method = model.GetSymbolInfo(invocation, cancellationToken).Symbol as IMethodSymbol;
            return method != null
                   && method.Name == methodName
                   && IsFrameworkType(method.ContainingType, BuilderNamespace, containingTypeName)
                ? method
                : null;
        }

        /// <summary>
        /// A routing call that always runs, before <paramref name="later"/>, whenever <paramref name="later"/> runs: only
        /// blocks and plain statements and expressions lie between it and the node that contains both. A routing call
        /// inside an if, a loop, a switch, a try, a conditional or a short-circuit expression may not run, so it does not
        /// count as an earlier call.
        /// </summary>
        private static bool IsStraightLineBefore(SyntaxNode earlier, SyntaxNode later)
        {
            var laterPath = later.AncestorsAndSelf().ToList();
            for (var current = earlier.Parent; current != null; current = current.Parent)
            {
                if (laterPath.Contains(current))
                    return true;

                if (!(current is BlockSyntax
                      || current is ExpressionStatementSyntax
                      || current is LocalDeclarationStatementSyntax
                      || current is VariableDeclarationSyntax
                      || current is VariableDeclaratorSyntax
                      || current is EqualsValueClauseSyntax
                      || current is ReturnStatementSyntax
                      || current is ArrowExpressionClauseSyntax
                      || current is AssignmentExpressionSyntax
                      || current is InvocationExpressionSyntax
                      || current is MemberAccessExpressionSyntax
                      || current is ArgumentListSyntax
                      || current is ArgumentSyntax
                      || current is ParenthesizedExpressionSyntax
                      || current is UsingStatementSyntax
                      || current is GlobalStatementSyntax))
                    return false;
            }

            return false;
        }

        /// <summary>
        /// The symbols that identify the builder a call is made on, such as the parameter <c>app</c> or the chain
        /// <c>holder.App</c>, or null when the receiver is not a local, parameter, field or property (or a chain of them).
        /// A fluent chain of <c>Use*</c> and <c>Map*</c> extension methods, which return their own receiver, has the key of
        /// its root receiver. <c>IApplicationBuilder.New()</c> starts a builder of its own.
        /// </summary>
        private static object[] GetBuilderKey(SemanticModel model, InvocationExpressionSyntax invocation, IMethodSymbol method)
        {
            var key = KeyOf(model, GetReceiver(invocation, method));
            return key == null || key.Count == 0 ? null : key.ToArray();
        }

        private static ExpressionSyntax GetReceiver(InvocationExpressionSyntax invocation, IMethodSymbol method)
        {
            // A static call of an extension method, Extensions.Method(builder), has the builder as its first argument.
            if (method.IsExtensionMethod && method.ReducedFrom == null)
            {
                var first = invocation.ArgumentList.Arguments.FirstOrDefault();
                return first != null && first.NameColon == null ? first.Expression : null;
            }

            return (invocation.Expression as MemberAccessExpressionSyntax)?.Expression;
        }

        private static List<object> KeyOf(SemanticModel model, ExpressionSyntax expression)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    return KeyOf(model, parenthesized.Expression);
                case PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                    return KeyOf(model, postfix.Operand);
                case ThisExpressionSyntax _:
                    return new List<object>();
                case InvocationExpressionSyntax inner:
                    var innerMethod = model.GetSymbolInfo(inner).Symbol as IMethodSymbol;
                    if (innerMethod == null)
                        return null;

                    // Only the Use* and Map* builder extensions return their own receiver.
                    if (innerMethod.IsExtensionMethod && (innerMethod.Name.StartsWith("Use", StringComparison.Ordinal) || innerMethod.Name.StartsWith("Map", StringComparison.Ordinal)))
                        return KeyOf(model, GetReceiver(inner, innerMethod));

                    // IApplicationBuilder.New() starts a new pipeline. Any other call is an unresolved receiver.
                    if (IsApplicationBuilderNew(innerMethod))
                        return new List<object> { inner };

                    return null;
                case IdentifierNameSyntax _:
                case MemberAccessExpressionSyntax _:
                    var symbol = model.GetSymbolInfo(expression).Symbol;
                    if (symbol is INamedTypeSymbol || symbol is INamespaceSymbol)
                        return new List<object>();
                    if (!(symbol is ILocalSymbol || symbol is IParameterSymbol || symbol is IFieldSymbol || symbol is IPropertySymbol))
                        return null;

                    var prefix = expression is MemberAccessExpressionSyntax memberAccess
                        ? KeyOf(model, memberAccess.Expression)
                        : new List<object>();
                    prefix?.Add(symbol);
                    return prefix;
                default:
                    return null;
            }
        }

        /// <summary>
        /// True for <c>IApplicationBuilder.New()</c>, called on the interface or on a type that implements it: the bound
        /// method is the framework interface member or the receiver type's implementation of it.
        /// </summary>
        private static bool IsApplicationBuilderNew(IMethodSymbol method)
        {
            if (method.Name != "New")
                return false;

            var type = method.ContainingType;
            if (IsFrameworkType(type, BuilderNamespace, "IApplicationBuilder"))
                return true;

            foreach (var @interface in type.AllInterfaces)
            {
                if (!IsFrameworkType(@interface, BuilderNamespace, "IApplicationBuilder"))
                    continue;

                foreach (var member in @interface.GetMembers("New").OfType<IMethodSymbol>())
                {
                    var implementation = type.FindImplementationForInterfaceMember(member) as IMethodSymbol;
                    if (implementation != null && SymbolEqualityComparer.Default.Equals(implementation.OriginalDefinition, method.OriginalDefinition))
                        return true;
                }
            }

            return false;
        }

        /// <summary>
        /// True when <paramref name="key"/> is one local or parameter and it is assigned between the two calls.
        /// The assignment replaces the builder, so the calls are not on one pipeline.
        /// </summary>
        private static bool ReassignedBetween(SemanticModel model, SyntaxNode body, InvocationExpressionSyntax left, InvocationExpressionSyntax right, object[] key)
        {
            if (key == null || key.Length != 1 || !(key[0] is ILocalSymbol || key[0] is IParameterSymbol))
                return false;

            var symbol = (ISymbol)key[0];

            var start = Math.Min(left.Span.End, right.Span.End);
            var end = Math.Max(left.SpanStart, right.SpanStart);
            foreach (var assignment in body.DescendantNodes().OfType<AssignmentExpressionSyntax>())
            {
                if (!assignment.IsKind(SyntaxKind.SimpleAssignmentExpression))
                    continue;
                if (assignment.SpanStart <= start || assignment.SpanStart >= end)
                    continue;
                if (left.Span.Contains(assignment.Span) || right.Span.Contains(assignment.Span))
                    continue;

                var target = model.GetSymbolInfo(assignment.Left).Symbol;
                if (SymbolEqualityComparer.Default.Equals(target, symbol))
                    return true;
            }

            return false;
        }

        private static bool AreSameBuilder(object[] first, object[] second) =>
            first.Length == second.Length
            && first.Zip(second, (a, b) => a is ISymbol symbolA && b is ISymbol symbolB
                ? SymbolEqualityComparer.Default.Equals(symbolA, symbolB)
                : ReferenceEquals(a, b)).All(equal => equal);

        private static bool IsFrameworkType(INamedTypeSymbol type, string @namespace, string name) =>
            type != null
            && type.Name == name
            && type.ContainingNamespace?.ToDisplayString() == @namespace
            && IsFrameworkAssembly(type.ContainingAssembly);

        // A private copy of the framework assembly check: the shared ASP.NET Core helper keeps its own private.
        private static bool IsFrameworkAssembly(IAssemblySymbol assembly)
        {
            var name = assembly?.Name;
            if (name == null || !name.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal))
                return false;

            var token = assembly.Identity.PublicKeyToken;
            return !token.IsDefault && token.SequenceEqual(FrameworkPublicKeyToken);
        }

        /// <summary>
        /// Whether the compilation uses endpoint rate-limit policies. The scan runs only when a misordered pipeline is
        /// found, at most once per compilation, and a cancelled scan is not cached.
        /// </summary>
        private sealed class EndpointPolicyScan
        {
            private readonly Compilation _compilation;
            private readonly object _gate = new object();
            private bool? _result;

            public EndpointPolicyScan(Compilation compilation)
            {
                _compilation = compilation;
            }

            public bool AreUsed(CancellationToken cancellationToken)
            {
                lock (_gate)
                {
                    if (!_result.HasValue)
                        _result = Scan(cancellationToken);

                    return _result.Value;
                }
            }

            private bool Scan(CancellationToken cancellationToken)
            {
                foreach (var tree in _compilation.SyntaxTrees)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var model = _compilation.GetSemanticModel(tree);

                    foreach (var node in tree.GetRoot(cancellationToken).DescendantNodes())
                    {
                        if (node is InvocationExpressionSyntax invocation)
                        {
                            if (GetInvokedNameToken(invocation).ValueText == RequireRateLimitingName &&
                                GetFrameworkMethod(model, invocation, "RateLimiterEndpointConventionBuilderExtensions", RequireRateLimitingName, cancellationToken) != null)
                                return true;
                        }
                        else if (node is AttributeSyntax attribute)
                        {
                            var symbolInfo = model.GetSymbolInfo(attribute, cancellationToken);
                            var constructor = (symbolInfo.Symbol ?? symbolInfo.CandidateSymbols.FirstOrDefault()) as IMethodSymbol;
                            if (constructor != null && IsFrameworkType(constructor.ContainingType, RateLimitingNamespace, "EnableRateLimitingAttribute"))
                                return true;
                        }
                    }
                }

                return false;
            }
        }
    }
}
