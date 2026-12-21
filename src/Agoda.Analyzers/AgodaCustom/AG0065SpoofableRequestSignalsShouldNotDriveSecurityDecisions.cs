using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Agoda.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Agoda.Analyzers.AgodaCustom
{
    /// <summary>
    /// Flags reads of request signals that the client (or any hop in front of the app) controls, when the value takes
    /// part in a security decision: <c>X-Forwarded-For</c>, <c>X-Forwarded-Host</c>, <c>X-Real-IP</c>, <c>Host</c>,
    /// <c>User-Agent</c> and the <c>Sec-CH-*</c> client hints.
    /// <para>
    /// A read is part of a security decision when it is made (1) inside an authorization filter or authorization handler,
    /// (2) inside a member named <c>Is*Internal*</c> or <c>Is*Trusted*</c> whose result is the condition of an <c>if</c> that
    /// returns, skips or throws, or (3) in the arguments of a call to such a member in that kind of condition.
    /// A read that is handed to a method listed in <c>ag0065.trusted_proxy_helpers</c>, or that is made inside such a
    /// method, is accepted. <c>HttpContext.Connection.RemoteIpAddress</c> is never a spoofable signal.
    /// </para>
    /// Framework types are recognised through the semantic model: a type is the ASP.NET Core type only when it comes from a
    /// <c>Microsoft.AspNetCore.*</c> or <c>Microsoft.Extensions.*</c> assembly signed with the Microsoft public key token.
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class AG0065SpoofableRequestSignalsShouldNotDriveSecurityDecisions : DiagnosticAnalyzer
    {
        public const string DIAGNOSTIC_ID = "AG0065";

        private static readonly LocalizableString Title = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0065Title),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString MessageFormat = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0065MessageFormat),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString Description = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0065Description),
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

        private static readonly ImmutableDictionary<string, string> Props = ImmutableDictionary<string, string>.Empty
            .Add(AnalyzerConstants.KEY_TECH_DEBT_IN_MINUTES, "30");

        // The framework identity check (namespace, type name, assembly name prefix and the Microsoft public key token) mirrors
        // AspNetCoreSymbols.IsFrameworkAssembly in Helpers/, which is private. Keep it in sync, and replace it with the shared
        // helper once that is exposed.
        private static readonly string[] FrameworkAssemblyPrefixes = { "Microsoft.AspNetCore.", "Microsoft.Extensions." };
        private static readonly byte[] FrameworkPublicKeyToken = { 0xad, 0xb9, 0x79, 0x38, 0x29, 0xdd, 0xae, 0x60 };

        private const string HttpNamespace = "Microsoft.AspNetCore.Http";
        private const string FiltersNamespace = "Microsoft.AspNetCore.Mvc.Filters";
        private const string AuthorizationNamespace = "Microsoft.AspNetCore.Authorization";

        // Calls on a header collection that write or remove a header instead of reading it.
        private static readonly HashSet<string> WritingMethods = new HashSet<string>(StringComparer.Ordinal)
        {
            "Add", "Append", "AppendCommaSeparatedValues", "Remove", "Set", "SetCommaSeparatedValues", "TryAdd", "Clear",
        };

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptor);

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(OnCompilationStart);
        }

        private static void OnCompilationStart(CompilationStartAnalysisContext context)
        {
            var analysis = new CompilationAnalysis(context.Compilation);
            context.RegisterOperationAction(analysis.AnalyzeInvocation, OperationKind.Invocation);
            context.RegisterOperationAction(analysis.AnalyzePropertyReference, OperationKind.PropertyReference);
        }

        /// <summary>
        /// The signal a header name stands for, or null when the name is not a spoofable signal. Names compare case
        /// insensitively. <c>HTTP_X_FORWARDED_FOR</c> (the server variable spelling) is the same signal as
        /// <c>X-Forwarded-For</c>.
        /// </summary>
        private static string GetSignal(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;

            var trimmed = name.Trim();
            var normalized = trimmed.Replace('_', '-').ToLowerInvariant();
            if (normalized.StartsWith("http-", StringComparison.Ordinal))
                normalized = normalized.Substring("http-".Length);

            switch (normalized)
            {
                case "x-forwarded-for": return "X-Forwarded-For";
                case "x-forwarded-host": return "X-Forwarded-Host";
                case "x-real-ip": return "X-Real-IP";
                case "host": return "Host";
                case "user-agent": return "User-Agent";
            }

            return normalized.StartsWith("sec-ch-", StringComparison.Ordinal) && normalized.Length > "sec-ch-".Length
                ? trimmed
                : null;
        }

        private static bool IsDecisionName(string name)
        {
            if (name == null || !name.StartsWith("Is", StringComparison.Ordinal))
                return false;
            if (name.Length > 2 && char.IsLower(name[2]))
                return false;

            return name.IndexOf("Internal", 2, StringComparison.Ordinal) >= 0
                || name.IndexOf("Trusted", 2, StringComparison.Ordinal) >= 0;
        }

        private static bool IsFrameworkAssembly(IAssemblySymbol assembly)
        {
            var name = assembly?.Name;
            return name != null
                && FrameworkAssemblyPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal))
                && HasFrameworkPublicKeyToken(assembly);
        }

        private static bool HasFrameworkPublicKeyToken(IAssemblySymbol assembly)
        {
            var token = assembly?.Identity.PublicKeyToken ?? default(ImmutableArray<byte>);
            return !token.IsDefault && token.SequenceEqual(FrameworkPublicKeyToken);
        }

        /// <summary>
        /// The header name an argument stands for: a constant string; a field of
        /// <c>Microsoft.Net.Http.Headers.HeaderNames</c>, whose fields are <c>static readonly</c> and so not constants
        /// (<c>XForwardedFor</c> is <c>X-Forwarded-For</c>); a property of <c>ForwardedHeadersDefaults</c>; or a static
        /// readonly field or get-only property of the analysed code that is initialised with a string literal.
        /// </summary>
        private static bool TryGetHeaderName(IOperation value, out string name)
        {
            name = null;
            while (value is IConversionOperation conversion)
                value = conversion.Operand;

            var constant = value.ConstantValue;
            if (constant.HasValue && constant.Value is string text)
            {
                name = text;
                return true;
            }

            ISymbol member;
            if (value is IFieldReferenceOperation field)
                member = field.Field;
            else if (value is IPropertyReferenceOperation property && !property.Property.IsIndexer)
                member = property.Property;
            else
                return false;

            var type = member.ContainingType;
            if (type != null && type.ContainingNamespace != null && HasFrameworkPublicKeyToken(type.ContainingAssembly))
            {
                var @namespace = type.ContainingNamespace.ToDisplayString();
                if (type.Name == "HeaderNames" && @namespace == "Microsoft.Net.Http.Headers"
                    && type.ContainingAssembly.Name == "Microsoft.Net.Http.Headers")
                {
                    var builder = new System.Text.StringBuilder();
                    foreach (var c in member.Name)
                    {
                        if (char.IsUpper(c) && builder.Length > 0)
                            builder.Append('-');
                        builder.Append(c);
                    }

                    name = builder.ToString();
                    return true;
                }

                if (type.Name == "ForwardedHeadersDefaults" && @namespace == "Microsoft.AspNetCore.HttpOverrides"
                    && type.ContainingAssembly.Name == "Microsoft.AspNetCore.HttpOverrides")
                {
                    switch (member.Name)
                    {
                        case "XForwardedForHeaderName": name = "X-Forwarded-For"; return true;
                        case "XForwardedHostHeaderName": name = "X-Forwarded-Host"; return true;
                    }

                    return false;
                }
            }

            if (member.IsStatic && IsReadOnlyString(member))
            {
                foreach (var declaration in member.DeclaringSyntaxReferences)
                {
                    var initializer = GetInitializer(declaration.GetSyntax());
                    if (initializer is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression))
                    {
                        name = literal.Token.ValueText;
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsReadOnlyString(ISymbol member)
        {
            var field = member as IFieldSymbol;
            if (field != null)
                return field.IsReadOnly && field.Type.SpecialType == SpecialType.System_String;

            var property = member as IPropertySymbol;
            return property != null && property.SetMethod == null && property.Type.SpecialType == SpecialType.System_String;
        }

        private static ExpressionSyntax GetInitializer(SyntaxNode declaration)
        {
            var variable = declaration as VariableDeclaratorSyntax;
            if (variable != null)
                return variable.Initializer?.Value;

            var property = declaration as PropertyDeclarationSyntax;
            return property?.Initializer?.Value ?? property?.ExpressionBody?.Expression;
        }

        private static bool IsFrameworkType(ITypeSymbol type, string @namespace, string name) =>
            type != null
            && type.Name == name
            && type.ContainingNamespace != null
            && type.ContainingNamespace.ToDisplayString() == @namespace
            && IsFrameworkAssembly(type.ContainingAssembly);

        /// <summary>
        /// True when a branch of the <c>if</c> leaves the statement: it returns, throws, or breaks, continues or jumps to a
        /// target outside that branch. A <c>break</c> that ends an inner loop or <c>switch</c> inside the branch does not count.
        /// Nested lambdas and local functions are not looked into.
        /// </summary>
        private static bool BranchesAway(IfStatementSyntax statement)
        {
            return Leaves(statement.Statement) || (statement.Else != null && Leaves(statement.Else.Statement));
        }

        private static bool Leaves(StatementSyntax branch)
        {
            return branch
                .DescendantNodesAndSelf(node => !(node is AnonymousFunctionExpressionSyntax) && !(node is LocalFunctionStatementSyntax))
                .Any(node => LeavesBranch(node, branch));
        }

        private static bool LeavesBranch(SyntaxNode node, StatementSyntax branch)
        {
            if (node is ReturnStatementSyntax || node is ThrowStatementSyntax)
                return true;
            if (node is ContinueStatementSyntax)
                return !HasTargetInside(node, branch, loopsOnly: true);
            if (node is BreakStatementSyntax)
                return !HasTargetInside(node, branch, loopsOnly: false);
            if (node is GotoStatementSyntax jump)
            {
                if (jump.IsKind(SyntaxKind.GotoStatement))
                {
                    var label = (jump.Expression as IdentifierNameSyntax)?.Identifier.ValueText;
                    return label == null || !branch.DescendantNodes().OfType<LabeledStatementSyntax>().Any(l => l.Identifier.ValueText == label);
                }

                // goto case / goto default: the target is the enclosing switch.
                return !HasTargetInside(node, branch, loopsOnly: false, switchOnly: true);
            }

            return false;
        }

        /// <summary>True when the innermost loop (or switch, for break) around <paramref name="jump"/> lies inside <paramref name="branch"/>.</summary>
        private static bool HasTargetInside(SyntaxNode jump, StatementSyntax branch, bool loopsOnly, bool switchOnly = false)
        {
            for (var current = jump.Parent; current != null; current = current.Parent)
            {
                var isLoop = current is ForStatementSyntax || current is CommonForEachStatementSyntax
                    || current is WhileStatementSyntax || current is DoStatementSyntax;
                var isSwitch = current is SwitchStatementSyntax;
                var isTarget = switchOnly ? isSwitch : (isLoop || (!loopsOnly && isSwitch));
                if (isTarget)
                    return branch.Span.Contains(current.Span);
                if (current == branch)
                    return false;
            }

            return false;
        }

        /// <summary>True when <paramref name="node"/> is part of the condition of an <c>if</c> that returns, skips or throws.</summary>
        private static bool IsInConditionOfBranchingIf(SyntaxNode node)
        {
            for (var current = node; current != null; current = current.Parent)
            {
                if (current.Parent is IfStatementSyntax statement && statement.Condition == current && BranchesAway(statement))
                    return true;
                // A lambda or anonymous method in the condition runs later, not as part of the decision.
                if (current is MemberDeclarationSyntax || current is LocalFunctionStatementSyntax || current is AnonymousFunctionExpressionSyntax)
                    return false;
            }

            return false;
        }

        private static bool HasMethodLikeName(ISymbol symbol, ImmutableArray<string> names)
        {
            var method = symbol as IMethodSymbol;
            if (method == null)
                return false;

            method = method.ReducedFrom ?? method;
            var type = method.ContainingType;
            foreach (var name in names)
            {
                if (name == method.Name)
                    return true;
                if (type != null && (name == type.Name + "." + method.Name || name == type.ToDisplayString() + "." + method.Name))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Identifies a member by where it is declared. Local functions are bound again by every semantic model, so symbols
        /// found through different models are not equal; their declarations are.
        /// </summary>
        private struct DeclarationKey : IEquatable<DeclarationKey>
        {
            private readonly SyntaxTree tree;
            private readonly int start;

            private DeclarationKey(SyntaxTree tree, int start)
            {
                this.tree = tree;
                this.start = start;
            }

            public static IEnumerable<DeclarationKey> Of(ISymbol symbol) =>
                symbol.OriginalDefinition.DeclaringSyntaxReferences.Select(r => new DeclarationKey(r.SyntaxTree, r.Span.Start));

            public bool Equals(DeclarationKey other) => tree == other.tree && start == other.start;

            public override bool Equals(object obj) => obj is DeclarationKey other && Equals(other);

            public override int GetHashCode() => (tree?.GetHashCode() ?? 0) * 397 + start;
        }

        private sealed class CompilationAnalysis
        {
            private readonly Compilation compilation;
            private readonly ConcurrentDictionary<SyntaxTree, ImmutableArray<string>> trustedHelpers =
                new ConcurrentDictionary<SyntaxTree, ImmutableArray<string>>();
            private readonly ConcurrentDictionary<INamedTypeSymbol, bool> authorizationTypes =
                new ConcurrentDictionary<INamedTypeSymbol, bool>(SymbolEqualityComparer.Default);
            private readonly object decisionLock = new object();
            private HashSet<DeclarationKey> branchingDecisions;

            public CompilationAnalysis(Compilation compilation)
            {
                this.compilation = compilation;
            }

            public void AnalyzeInvocation(OperationAnalysisContext context)
            {
                var invocation = (IInvocationOperation)context.Operation;
                if (WritingMethods.Contains(invocation.TargetMethod.Name))
                    return;

                var receiver = invocation.Instance;
                if (receiver == null && invocation.TargetMethod.IsExtensionMethod && invocation.Arguments.Length > 0)
                    receiver = invocation.Arguments[0].Value;
                if (receiver == null)
                    return;

                string signal = null;
                foreach (var argument in invocation.Arguments)
                {
                    if (argument.Value != receiver && TryGetHeaderName(argument.Value, out var text))
                    {
                        signal = GetSignal(text);
                        if (signal != null)
                            break;
                    }
                }

                if (signal == null || !IsRequestHeaderCollection(receiver, 0))
                    return;

                // On the typed headers only Get<T> and GetList<T> read a header; SetList and AppendList write one.
                if (IsFrameworkType(receiver.Type, "Microsoft.AspNetCore.Http.Headers", "RequestHeaders")
                    && !IsTypedHeaderRead(invocation.TargetMethod.OriginalDefinition))
                {
                    return;
                }

                Analyze(context, invocation, signal);
            }

            private static bool IsTypedHeaderRead(IMethodSymbol method) =>
                (method.Name == "Get" || method.Name == "GetList")
                && IsFrameworkType(method.ContainingType, "Microsoft.AspNetCore.Http.Headers", "RequestHeaders");

            public void AnalyzePropertyReference(OperationAnalysisContext context)
            {
                var reference = (IPropertyReferenceOperation)context.Operation;
                var property = reference.Property;
                if (IsAssignmentTarget(reference))
                    return;

                if (property.IsIndexer)
                {
                    foreach (var argument in reference.Arguments)
                    {
                        var signal = TryGetHeaderName(argument.Value, out var text) ? GetSignal(text) : null;
                        if (signal != null && reference.Instance != null && IsRequestHeaderCollection(reference.Instance, 0))
                        {
                            Analyze(context, reference, signal);
                            return;
                        }
                    }

                    return;
                }

                // HttpRequest.Host and RequestHeaders.Host are the Host header. IHeaderDictionary.Host and
                // IHeaderDictionary.UserAgent are typed accessors of the header collection.
                if (property.Name == "Host")
                {
                    if (IsDeclaredBy(property, HttpNamespace, "HttpRequest")
                        || IsDeclaredBy(property, "Microsoft.AspNetCore.Http.Headers", "RequestHeaders")
                        || (IsDeclaredBy(property, HttpNamespace, "IHeaderDictionary") && IsRequestHeaderCollection(reference.Instance, 0)))
                    {
                        Analyze(context, reference, "Host");
                    }
                }
                else if (property.Name == "UserAgent" && IsDeclaredBy(property, HttpNamespace, "IHeaderDictionary")
                         && IsRequestHeaderCollection(reference.Instance, 0))
                {
                    Analyze(context, reference, "User-Agent");
                }
            }

            private static bool IsAssignmentTarget(IOperation operation) =>
                operation.Parent is ISimpleAssignmentOperation assignment && assignment.Target == operation;

            /// <summary>True when the property, or the property it overrides, is declared by the framework type.</summary>
            private static bool IsDeclaredBy(IPropertySymbol property, string @namespace, string typeName)
            {
                for (var current = property; current != null; current = current.OverriddenProperty)
                {
                    if (IsFrameworkType(current.ContainingType, @namespace, typeName))
                        return true;
                }

                return false;
            }

            /// <summary>
            /// True when <paramref name="source"/> is the header collection of the incoming request: <c>HttpRequest.Headers</c>,
            /// <c>IHttpRequestFeature.Headers</c>, <c>RequestHeaders.Headers</c>, an <c>IServerVariablesFeature</c>, or on the
            /// old stack <c>HttpRequest[Base].Headers</c> and <c>ServerVariables</c>. A local counts when everything assigned to
            /// it is such a collection. Response headers, configuration and other dictionaries do not count.
            /// </summary>
            private static bool IsRequestHeaderCollection(IOperation source, int depth)
            {
                while (source is IConversionOperation conversion)
                    source = conversion.Operand;
                if (source == null || depth > 6)
                    return false;

                if (IsFrameworkType(source.Type, "Microsoft.AspNetCore.Http.Features", "IServerVariablesFeature")
                    || IsFrameworkType(source.Type, "Microsoft.AspNetCore.Http.Headers", "RequestHeaders"))
                {
                    return true;
                }

                switch (source)
                {
                    case IConditionalAccessInstanceOperation _:
                        for (var parent = source.Parent; parent != null; parent = parent.Parent)
                        {
                            if (parent is IConditionalAccessOperation access)
                                return IsRequestHeaderCollection(access.Operation, depth + 1);
                        }

                        return false;
                    case IConditionalAccessOperation conditionalAccess:
                        return IsRequestHeaderCollection(conditionalAccess.WhenNotNull, depth + 1);
                    case IPropertyReferenceOperation reference:
                        return IsRequestHeadersProperty(reference.Property);
                    case ILocalReferenceOperation local:
                        return IsLocalAssignedFromRequest(local, depth);
                    default:
                        return false;
                }
            }

            private static bool IsRequestHeadersProperty(IPropertySymbol property)
            {
                for (var current = property; current != null; current = current.OverriddenProperty)
                {
                    var type = current.ContainingType;
                    if (current.Name == "Headers"
                        && (IsFrameworkType(type, HttpNamespace, "HttpRequest")
                            || IsFrameworkType(type, "Microsoft.AspNetCore.Http.Features", "IHttpRequestFeature")
                            || IsFrameworkType(type, "Microsoft.AspNetCore.Http.Headers", "RequestHeaders")
                            || IsSystemWebRequest(type)))
                    {
                        return true;
                    }

                    if (current.Name == "ServerVariables" && IsSystemWebRequest(type))
                        return true;
                }

                return false;
            }

            private static bool IsSystemWebRequest(INamedTypeSymbol type) =>
                type != null
                && (type.Name == "HttpRequest" || type.Name == "HttpRequestBase")
                && type.ContainingNamespace?.ToDisplayString() == "System.Web"
                && type.ContainingAssembly?.Name == "System.Web";

            private static bool IsLocalAssignedFromRequest(ILocalReferenceOperation reference, int depth)
            {
                var root = reference.Parent == null ? reference : GetRoot(reference);
                var values = new List<IOperation>();
                foreach (var operation in root.Descendants())
                {
                    if (operation is IVariableDeclaratorOperation declarator
                        && SymbolEqualityComparer.Default.Equals(declarator.Symbol, reference.Local)
                        && declarator.Initializer != null)
                    {
                        values.Add(declarator.Initializer.Value);
                    }
                    else if (operation is ISimpleAssignmentOperation assignment
                             && assignment.Target is ILocalReferenceOperation target
                             && SymbolEqualityComparer.Default.Equals(target.Local, reference.Local))
                    {
                        values.Add(assignment.Value);
                    }
                }

                return values.Count > 0 && values.All(value => IsRequestHeaderCollection(value, depth + 1));
            }

            private static IOperation GetRoot(IOperation operation)
            {
                while (operation.Parent != null)
                    operation = operation.Parent;
                return operation;
            }

            private void Analyze(OperationAnalysisContext context, IOperation read, string signal)
            {
                bool stored;
                var useSites = GetUseSites(read, out stored);

                // A User-Agent or client hint is only a security signal when it decides something: logging it is not a defect.
                if (IsDeviceSignal(signal) && !useSites.Any(ReachesDecision))
                    return;

                var containingCalls = useSites.SelectMany(GetCallsTakingValueAsArgument).Distinct().ToList();
                if (!IsInSecurityDecision(context, read, containingCalls))
                    return;

                var trusted = GetTrustedHelpers(context.Options, read.Syntax.SyntaxTree);
                if (!trusted.IsDefaultOrEmpty)
                {
                    if (GetEnclosingMembers(read, context.ContainingSymbol).Any(member => HasMethodLikeName(member, trusted)))
                        return;

                    // Every use of the value must go through a trusted helper: a separate unsafe use is still reported.
                    var uses = stored ? useSites.Where(site => site != read).ToList() : useSites;
                    if (uses.Count > 0 && uses.All(site => GetCallsTakingValueAsArgument(site).Any(call => HasMethodLikeName(call.TargetMethod, trusted))))
                        return;
                }

                context.ReportDiagnostic(Diagnostic.Create(Descriptor, read.Syntax.GetLocation(), Props, signal));
            }

            private static bool IsDeviceSignal(string signal) =>
                signal == "User-Agent" || signal.StartsWith("Sec-CH-", StringComparison.OrdinalIgnoreCase);

            /// <summary>
            /// True when the value ends up in the condition of an <c>if</c>, <c>while</c> or conditional expression, in the
            /// governing value of a <c>switch</c>, or in the <c>return</c> of a <c>bool</c>, directly or through the calls around it.
            /// </summary>
            private static bool ReachesDecision(IOperation site)
            {
                for (var child = site; child.Parent != null; child = child.Parent)
                {
                    var parent = child.Parent;
                    if ((parent is IConditionalOperation conditional && conditional.Condition == child)
                        || (parent is IWhileLoopOperation loop && loop.Condition == child)
                        || (parent is ISwitchOperation statement && statement.Value == child)
                        || (parent is ISwitchExpressionOperation expression && expression.Value == child)
                        || (parent is IReturnOperation && child.Type?.SpecialType == SpecialType.System_Boolean))
                    {
                        return true;
                    }

                    if (parent is IExpressionStatementOperation || parent is IBlockOperation
                        || parent is IVariableInitializerOperation || parent is ISimpleAssignmentOperation)
                    {
                        return false;
                    }
                }

                return false;
            }

            private ImmutableArray<string> GetTrustedHelpers(AnalyzerOptions options, SyntaxTree tree)
            {
                // A malformed value never throws: TryGetList returns the default (no trusted helpers), so the rule keeps reporting.
                return trustedHelpers.GetOrAdd(tree, t =>
                {
                    RuleOptions.TryGetList(
                        options, t, RuleOptions.Keys.Ag0065TrustedProxyHelpers, RuleOptions.Defaults.Ag0065TrustedProxyHelpers, out var helpers, out _);
                    return helpers;
                });
            }

            private bool IsInSecurityDecision(OperationAnalysisContext context, IOperation read, List<IInvocationOperation> containingCalls)
            {
                // (1) inside an authorization filter or handler
                for (var type = context.ContainingSymbol as INamedTypeSymbol ?? context.ContainingSymbol?.ContainingType;
                     type != null;
                     type = type.ContainingType)
                {
                    if (IsAuthorizationType(type))
                        return true;
                }

                // (3) in the arguments of an Is*Internal* / Is*Trusted* call in the condition of a branching if
                if (containingCalls.Any(call => IsDecisionName(call.TargetMethod.Name) && IsInConditionOfBranchingIf(call.Syntax)))
                    return true;

                // (2) inside an Is*Internal* / Is*Trusted* member that is used as the condition of a branching if
                foreach (var member in GetEnclosingMembers(read, context.ContainingSymbol))
                {
                    if (IsDecisionName(member.Name) && DeclarationKey.Of(member).Any(GetBranchingDecisions().Contains))
                        return true;
                }

                return false;
            }

            /// <summary>
            /// The members around the read, innermost first: local functions (the analyzer driver reports the member that
            /// contains them as the containing symbol), lambdas, the member itself, and its property when it is an accessor.
            /// </summary>
            private static IEnumerable<ISymbol> GetEnclosingMembers(IOperation read, ISymbol containingSymbol)
            {
                foreach (var function in read.Syntax.Ancestors().OfType<LocalFunctionStatementSyntax>())
                {
                    var symbol = read.SemanticModel?.GetDeclaredSymbol(function);
                    if (symbol != null)
                        yield return symbol;
                }

                for (var current = containingSymbol; current != null && !(current is INamedTypeSymbol); current = current.ContainingSymbol)
                {
                    var method = current as IMethodSymbol;
                    yield return method?.AssociatedSymbol ?? current;
                }
            }

            private bool IsAuthorizationType(INamedTypeSymbol type)
            {
                return authorizationTypes.GetOrAdd(type, t =>
                    IsAuthorizationInterface(t) || t.AllInterfaces.Any(IsAuthorizationInterface));
            }

            private static bool IsAuthorizationInterface(ITypeSymbol type) =>
                IsFrameworkType(type, FiltersNamespace, "IAuthorizationFilter")
                || IsFrameworkType(type, FiltersNamespace, "IAsyncAuthorizationFilter")
                || IsFrameworkType(type, AuthorizationNamespace, "IAuthorizationHandler");

            /// <summary>
            /// The operations whose value is the read: the read itself and, when it is stored in a local (<c>var xff = ...</c>,
            /// <c>x = ...</c>, <c>TryGetValue(name, out var xff)</c>), every use of that local in the same member.
            /// </summary>
            private static List<IOperation> GetUseSites(IOperation read, out bool stored)
            {
                var sites = new List<IOperation> { read };
                var locals = new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default);
                var storeEnd = read.Syntax.Span.End;

                if (read is IInvocationOperation invocation)
                {
                    foreach (var argument in invocation.Arguments)
                    {
                        if (argument.Parameter?.RefKind != RefKind.Out)
                            continue;

                        var value = argument.Value;
                        if (value is IDeclarationExpressionOperation declaration)
                            value = declaration.Expression;
                        if (value is ILocalReferenceOperation outLocal)
                            locals.Add(outLocal.Local);
                    }
                }

                var current = read;
                for (var depth = 0; depth < 8 && current.Parent != null; depth++)
                {
                    var parent = current.Parent;
                    if (parent is IConversionOperation || parent is IParenthesizedOperation
                        || (parent is IConditionalOperation conditional && conditional.Condition != current)
                        || (parent is ICoalesceOperation coalesce && coalesce.Value == current)
                        || parent is IBinaryOperation
                        || parent is IUnaryOperation
                        || (parent is IIsPatternOperation pattern && pattern.Value == current)
                        || (parent is IInvocationOperation call && call.Instance == current)
                        || (parent is IPropertyReferenceOperation property && property.Instance == current)
                        || (parent is IConditionalAccessOperation access && access.Operation == current))
                    {
                        current = parent;
                        continue;
                    }

                    if (parent is IVariableInitializerOperation && parent.Parent is IVariableDeclaratorOperation declarator)
                    {
                        locals.Add(declarator.Symbol);
                        storeEnd = Math.Max(storeEnd, declarator.Syntax.Span.End);
                    }
                    else if (parent is ISimpleAssignmentOperation assignment && assignment.Value == current
                             && assignment.Target is ILocalReferenceOperation target)
                    {
                        locals.Add(target.Local);
                        storeEnd = Math.Max(storeEnd, assignment.Syntax.Span.End);
                    }

                    break;
                }

                stored = locals.Count > 0;
                if (stored)
                {
                    var root = read;
                    while (root.Parent != null)
                        root = root.Parent;

                    var references = root.Descendants().OfType<ILocalReferenceOperation>().Where(reference => locals.Contains(reference.Local)).ToList();
                    var cutoff = GetReassignmentCutoff(read, references);
                    // Uses before this assignment still hold the previous value. A later audit of the header must not
                    // be tied to an authorization decision that ran while the local was trusted.
                    var storedAt = storeEnd;
                    sites.AddRange(references.Where(reference =>
                        !reference.IsDeclaration
                        && !IsAssignmentTarget(reference)
                        && !IsOutArgument(reference)
                        && reference.Syntax.SpanStart >= storedAt
                        && reference.Syntax.SpanStart < cutoff));
                }

                return sites;
            }

            private static bool IsOutArgument(IOperation operation) =>
                operation.Parent is IArgumentOperation argument && argument.Parameter?.RefKind == RefKind.Out;

            /// <summary>
            /// Where the local stops holding the read: the end of the first later statement, in the same block as the statement
            /// that stored the read, that assigns the local a new value which does not use the local. Uses after it are not uses
            /// of the read. int.MaxValue when there is no such statement.
            /// </summary>
            private static int GetReassignmentCutoff(IOperation read, List<ILocalReferenceOperation> references)
            {
                var storing = read.Syntax.AncestorsAndSelf().OfType<StatementSyntax>().FirstOrDefault();
                if (storing == null || storing.Parent == null)
                    return int.MaxValue;

                var cutoff = int.MaxValue;
                foreach (var target in references.Where(IsAssignmentTarget))
                {
                    var assignment = (ISimpleAssignmentOperation)target.Parent;
                    var statement = assignment.Syntax.Parent as ExpressionStatementSyntax;
                    if (statement == null || statement.Parent != storing.Parent || statement.SpanStart <= storing.Span.End)
                        continue;

                    var valueUsesLocal = assignment.Value.DescendantsAndSelf().OfType<ILocalReferenceOperation>()
                        .Any(use => SymbolEqualityComparer.Default.Equals(use.Local, target.Local));
                    if (!valueUsesLocal)
                        cutoff = Math.Min(cutoff, statement.Span.End);
                }

                return cutoff;
            }

            private static IEnumerable<IInvocationOperation> GetCallsTakingValueAsArgument(IOperation site)
            {
                for (var current = site; current != null; current = current.Parent)
                {
                    if (current is IArgumentOperation argument && argument.Parent is IInvocationOperation invocation)
                        yield return invocation;
                }
            }

            /// <summary>
            /// The members that are named like a decision and are used in the condition of an <c>if</c> that returns,
            /// skips or throws, anywhere in the compilation. Built the first time a read inside such a member needs it.
            /// </summary>
            private HashSet<DeclarationKey> GetBranchingDecisions()
            {
                var result = branchingDecisions;
                if (result != null)
                    return result;

                lock (decisionLock)
                {
                    if (branchingDecisions == null)
                        branchingDecisions = BuildBranchingDecisions();

                    return branchingDecisions;
                }
            }

            private static IEnumerable<IOperation> ConditionOperations(IOperation operation)
            {
                if (operation is IAnonymousFunctionOperation)
                    yield break;

                yield return operation;
                foreach (var child in operation.Children)
                {
                    foreach (var descendant in ConditionOperations(child))
                        yield return descendant;
                }
            }

            private HashSet<DeclarationKey> BuildBranchingDecisions()
            {
                var decisions = new HashSet<DeclarationKey>();
                foreach (var tree in compilation.SyntaxTrees)
                {
                    SemanticModel model = null;
                    foreach (var statement in tree.GetRoot().DescendantNodes().OfType<IfStatementSyntax>())
                    {
                        if (!BranchesAway(statement)
                            || !statement.Condition.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().Any(name => IsDecisionName(name.Identifier.ValueText)))
                        {
                            continue;
                        }

                        model = model ?? compilation.GetSemanticModel(tree);
                        var condition = model.GetOperation(statement.Condition);
                        if (condition == null)
                            continue;

                        // Bound operations, not names: a generic call counts, a delegate compared with null does not.
                        // Lambdas and anonymous methods in the condition are deferred, so they are not entered.
                        foreach (var operation in ConditionOperations(condition))
                        {
                            if (operation is IInvocationOperation invocation && IsDecisionName(invocation.TargetMethod.Name))
                                decisions.UnionWith(DeclarationKey.Of((invocation.TargetMethod.ReducedFrom ?? invocation.TargetMethod).OriginalDefinition));
                            else if (operation is IPropertyReferenceOperation reference && IsDecisionName(reference.Property.Name)
                                     && reference.Property.Type.SpecialType == SpecialType.System_Boolean)
                                decisions.UnionWith(DeclarationKey.Of(reference.Property.OriginalDefinition));
                        }
                    }
                }

                return decisions;
            }
        }
    }
}
