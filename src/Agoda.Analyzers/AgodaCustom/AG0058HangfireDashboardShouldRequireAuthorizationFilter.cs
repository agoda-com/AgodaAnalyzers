using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Agoda.Analyzers.AgodaCustom
{
    /// <summary>
    /// Reports <c>UseHangfireDashboard(...)</c> and <c>MapHangfireDashboard(...)</c> calls that do not pass a
    /// <c>DashboardOptions</c> whose <c>Authorization</c> is set to a non-empty collection.
    /// <para>
    /// Everything is resolved through the semantic model: the dashboard methods are the ones declared by
    /// <c>Hangfire.HangfireApplicationBuilderExtensions</c> and <c>Hangfire.HangfireEndpointRouteBuilderExtensions</c> in the
    /// <c>Hangfire.AspNetCore</c> assembly, and the options argument is followed through a local variable of the same method
    /// in statement order: the initializer, then every top-level write of the local or of its <c>Authorization</c> that
    /// comes before the call (in the call's block or one enclosing it), the last write winning. Writes after the call are
    /// ignored. Whenever the options or the authorization filters cannot be determined (a parameter, a field, a method
    /// call, a write inside a branch, loop or lambda, a local that is handed to another method), the call is not reported.
    /// </para>
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class AG0058HangfireDashboardShouldRequireAuthorizationFilter : DiagnosticAnalyzer
    {
        public const string DIAGNOSTIC_ID = "AG0058";

        private const string HangfireNamespace = "Hangfire";
        private const string HangfireAspNetCoreAssembly = "Hangfire.AspNetCore";
        private const string HangfireCoreAssembly = "Hangfire.Core";
        private const string ApplicationBuilderExtensions = "HangfireApplicationBuilderExtensions";
        private const string EndpointRouteBuilderExtensions = "HangfireEndpointRouteBuilderExtensions";
        private const string UseDashboardMethod = "UseHangfireDashboard";
        private const string MapDashboardMethod = "MapHangfireDashboard";
        private const string DashboardOptionsName = "DashboardOptions";
        private const string AuthorizationPropertyName = "Authorization";

        private static readonly LocalizableString Title = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0058Title),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString MessageFormat = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0058MessageFormat),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString Description = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0058Description),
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
            .Add(AnalyzerConstants.KEY_TECH_DEBT_IN_MINUTES, "15");

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
            ImmutableArray.Create(Descriptor);

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(OnCompilationStart);
        }

        private static void OnCompilationStart(CompilationStartAnalysisContext context)
        {
            if (!context.Compilation.ReferencedAssemblyNames.Any(a => a.Name == HangfireAspNetCoreAssembly))
                return;

            var symbols = new Symbols(
                context.Compilation.GetTypeByMetadataName("System.Array"),
                context.Compilation.GetTypeByMetadataName("System.Linq.Enumerable"),
                context.Compilation.GetTypeByMetadataName("System.Collections.IEnumerable"));

            context.RegisterOperationAction(ctx => AnalyzeInvocation(ctx, symbols), OperationKind.Invocation);
        }

        private static void AnalyzeInvocation(OperationAnalysisContext context, Symbols symbols)
        {
            var invocation = (IInvocationOperation)context.Operation;
            if (!TryGetOptionsArgument(invocation, out var optionsArgument))
                return;

            if (!IsMissingAuthorization(optionsArgument.Value, invocation, symbols))
                return;

            context.ReportDiagnostic(Diagnostic.Create(
                Descriptor,
                GetLocation(invocation),
                properties: Props));
        }

        private static Location GetLocation(IInvocationOperation invocation)
        {
            if (invocation.Syntax is InvocationExpressionSyntax syntax)
            {
                return syntax.Expression is MemberAccessExpressionSyntax memberAccess
                    ? memberAccess.Name.GetLocation()
                    : syntax.Expression.GetLocation();
            }

            return invocation.Syntax.GetLocation();
        }

        /// <summary>
        /// True when the call is one of Hangfire.AspNetCore's dashboard registrations, with the argument bound to its
        /// <c>DashboardOptions</c> parameter (an omitted argument is represented by its default value).
        /// </summary>
        private static bool TryGetOptionsArgument(IInvocationOperation invocation, out IArgumentOperation optionsArgument)
        {
            optionsArgument = null;

            var method = invocation.TargetMethod;
            if (!IsHangfireDashboardMethod(method))
                return false;

            var optionsParameter = method.Parameters.FirstOrDefault(p => IsDashboardOptions(p.Type));
            if (optionsParameter == null)
                return false;

            optionsArgument = invocation.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == optionsParameter.Ordinal);
            return optionsArgument != null;
        }

        private static bool IsHangfireDashboardMethod(IMethodSymbol method)
        {
            var type = method.ContainingType;
            if (type == null || method.ContainingAssembly?.Name != HangfireAspNetCoreAssembly || !IsInNamespace(type, HangfireNamespace))
                return false;

            return (type.Name == ApplicationBuilderExtensions && method.Name == UseDashboardMethod) ||
                   (type.Name == EndpointRouteBuilderExtensions && method.Name == MapDashboardMethod);
        }

        private static bool IsDashboardOptions(ITypeSymbol type) =>
            type != null &&
            type.Name == DashboardOptionsName &&
            type.ContainingAssembly?.Name == HangfireCoreAssembly &&
            IsInNamespace(type, HangfireNamespace);

        private static bool IsInNamespace(ITypeSymbol type, string @namespace)
        {
            var ns = type.ContainingNamespace;
            return ns != null && ns.ToDisplayString() == @namespace;
        }

        private enum AuthorizationState
        {
            /// <summary>No Authorization was assigned.</summary>
            NotSet,

            /// <summary>Assigned null or a provably empty collection.</summary>
            Empty,

            /// <summary>Assigned a non-empty or unknown collection.</summary>
            Provided,
        }

        private enum OptionsKind
        {
            Unknown,
            Null,
            Created,
        }

        private struct OptionsValue
        {
            public OptionsKind Kind;
            public AuthorizationState Authorization;

            public bool IsMissingAuthorization =>
                Kind == OptionsKind.Null ||
                (Kind == OptionsKind.Created && Authorization != AuthorizationState.Provided);
        }

        /// <summary>
        /// True only when the options are provably absent or provably without a non-empty <c>Authorization</c> at the call.
        /// Anything that cannot be decided is not missing, so unknown shapes never produce a diagnostic.
        /// </summary>
        private static bool IsMissingAuthorization(IOperation options, IInvocationOperation call, Symbols symbols)
        {
            options = Unwrap(options);
            if (options is ILocalReferenceOperation local)
                return TryEvaluateLocal(local, call, symbols, out var value) && value.IsMissingAuthorization;

            return Evaluate(options, symbols).IsMissingAuthorization;
        }

        /// <summary>The state of a value that is assigned to the options: null, a plain new DashboardOptions, or unknown.</summary>
        private static OptionsValue Evaluate(IOperation value, Symbols symbols)
        {
            value = Unwrap(value);
            if (value == null)
                return default;

            if (IsNullConstant(value))
                return new OptionsValue { Kind = OptionsKind.Null };

            // Only the exact options type is understood. A derived type or a constructor argument may set Authorization itself.
            if (value is IObjectCreationOperation creation && IsDashboardOptions(creation.Type) && creation.Arguments.Length == 0)
            {
                var state = AuthorizationState.NotSet;
                if (creation.Initializer != null)
                {
                    foreach (var initializer in creation.Initializer.Initializers)
                    {
                        if (initializer is ISimpleAssignmentOperation assignment && IsAuthorizationProperty(assignment.Target))
                            state = ClassifyAuthorization(assignment.Value, symbols);
                        else if (initializer is IMemberInitializerOperation member && IsAuthorizationProperty(member.InitializedMember))
                            state = AuthorizationState.Provided; // Authorization = { filter }: adds filters
                    }
                }

                return new OptionsValue { Kind = OptionsKind.Created, Authorization = state };
            }

            return default;
        }

        private static AuthorizationState ClassifyAuthorization(IOperation value, Symbols symbols) =>
            IsEmptyCollection(value, symbols) ? AuthorizationState.Empty : AuthorizationState.Provided;

        private sealed class Write
        {
            public Write(IOperation operation, IOperation value, bool toAuthorization)
            {
                Operation = operation;
                Value = value;
                ToAuthorization = toAuthorization;
            }

            public IOperation Operation { get; }
            public IOperation Value { get; }
            public bool ToAuthorization { get; }
            public int Position => Operation.Syntax.SpanStart;
        }

        /// <summary>
        /// Evaluates the options local at the call, in statement order. Returns false when the state is undecidable:
        /// the local escapes (passed to another method, aliased, read back), or a write before the call sits in a branch,
        /// loop, lambda or any block that does not enclose the call.
        /// </summary>
        private static bool TryEvaluateLocal(ILocalReferenceOperation reference, IInvocationOperation call, Symbols symbols, out OptionsValue result)
        {
            result = default;
            var local = reference.Local;
            var writes = new List<Write>();

            // A call inside a lambda or local function runs later than the statement order says, so a local captured from
            // outside it cannot be evaluated at the call.
            if (IsCapturedByEnclosingFunction(local, call))
                return false;

            var callEnd = call.Syntax.Span.End;
            foreach (var operation in GetRoot(reference).DescendantsAndSelf())
            {
                if (operation is IVariableDeclaratorOperation declarator &&
                    SymbolEqualityComparer.Default.Equals(declarator.Symbol, local))
                {
                    if (declarator.Initializer != null)
                        writes.Add(new Write(declarator, declarator.Initializer.Value, false));
                }
                else if (operation is ILocalReferenceOperation use && SymbolEqualityComparer.Default.Equals(use.Local, local))
                {
                    // A local function may run at any point, whatever its position: a use inside one is undecidable.
                    if (IsInsideLocalFunctionDeclaredOutside(use, local))
                        return false;

                    if (use.Syntax.SpanStart < callEnd && !TryClassifyUse(use, writes))
                        return false;
                }
            }

            var callStart = call.Syntax.SpanStart;
            foreach (var write in writes.Where(w => w.Position < callStart).OrderBy(w => w.Position))
            {
                if (!IsTopLevelWriteEnclosingCall(write.Operation, call))
                    return false;

                if (!write.ToAuthorization)
                {
                    result = Evaluate(write.Value, symbols);
                }
                else if (result.Kind == OptionsKind.Created)
                {
                    result.Authorization = ClassifyAuthorization(write.Value, symbols);
                }
                else
                {
                    return false;
                }
            }

            return result.Kind != OptionsKind.Unknown;
        }

        private static bool IsInsideLocalFunctionDeclaredOutside(ILocalReferenceOperation use, ILocalSymbol local)
        {
            for (var ancestor = use.Parent; ancestor != null; ancestor = ancestor.Parent)
            {
                if (ancestor is ILocalFunctionOperation)
                {
                    var declaration = local.Locations.FirstOrDefault(l => l.IsInSource && l.SourceTree == ancestor.Syntax.SyntaxTree);
                    return declaration == null || !ancestor.Syntax.Span.Contains(declaration.SourceSpan);
                }
            }

            return false;
        }

        private static bool IsCapturedByEnclosingFunction(ILocalSymbol local, IInvocationOperation call)
        {
            for (var ancestor = call.Parent; ancestor != null; ancestor = ancestor.Parent)
            {
                if (ancestor is IAnonymousFunctionOperation || ancestor is ILocalFunctionOperation)
                {
                    var declaration = local.Locations.FirstOrDefault(l => l.IsInSource && l.SourceTree == ancestor.Syntax.SyntaxTree);
                    return declaration == null || !ancestor.Syntax.Span.Contains(declaration.SourceSpan);
                }
            }

            return false;
        }

        /// <summary>
        /// Classifies one use of the options local that comes before the end of the call (later uses cannot change what the
        /// call registered, as far as this rule decides). Returns false when the use lets the options escape or change in a
        /// way that is not analysed (passed to another method, returned, captured by reference, aliased, read back...).
        /// </summary>
        private static bool TryClassifyUse(ILocalReferenceOperation use, List<Write> writes)
        {
            var parent = use.Parent;

            if (parent is ISimpleAssignmentOperation assignment && assignment.Target == use)
            {
                writes.Add(new Write(assignment, assignment.Value, false));
                return true;
            }

            if (parent is IPropertyReferenceOperation property && property.Instance == use)
            {
                if (property.Property.Name != AuthorizationPropertyName)
                    return true;

                if (property.Parent is ISimpleAssignmentOperation authorizationAssignment && authorizationAssignment.Target == property)
                {
                    writes.Add(new Write(authorizationAssignment, authorizationAssignment.Value, true));
                    return true;
                }

                return false;
            }

            // Handing the local to a dashboard registration is fine: that is a call being analysed.
            return Unwrap(parent, upwards: true) is IArgumentOperation argument &&
                   argument.Parent is IInvocationOperation invocation &&
                   TryGetOptionsArgument(invocation, out var optionsArgument) &&
                   optionsArgument == argument;
        }

        /// <summary>
        /// True when the write is a statement of its own (<c>x = ...;</c> or <c>var x = ...;</c>) directly inside a block that
        /// is the call's block or encloses it, so it has certainly run when the call runs.
        /// </summary>
        private static bool IsTopLevelWriteEnclosingCall(IOperation write, IInvocationOperation call)
        {
            IOperation statement;
            if (write is IVariableDeclaratorOperation)
            {
                statement = write.Parent?.Parent as IVariableDeclarationGroupOperation;
            }
            else
            {
                statement = write.Parent as IExpressionStatementOperation;
            }

            if (!(statement?.Parent is IBlockOperation block))
                return false;

            for (var ancestor = call.Parent; ancestor != null; ancestor = ancestor.Parent)
            {
                if (ancestor == block)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// True when the value is provably an empty collection: null, an empty collection expression, an empty array,
        /// <c>Array.Empty</c>, <c>Enumerable.Empty</c> or an empty <c>System.Collections</c> collection (including
        /// the capacity and comparer constructors).
        /// </summary>
        private static bool IsEmptyCollection(IOperation value, Symbols symbols)
        {
            value = Unwrap(value);
            if (value == null)
                return false;

            if (IsNullConstant(value))
                return true;

            switch (value)
            {
                case IArrayCreationOperation array:
                    if (array.Initializer != null)
                        return array.Initializer.ElementValues.Length == 0;
                    return array.DimensionSizes.Length == 1 &&
                           array.DimensionSizes[0].ConstantValue.HasValue &&
                           array.DimensionSizes[0].ConstantValue.Value is int size &&
                           size == 0;

                case IInvocationOperation invocation:
                    var method = invocation.TargetMethod;
                    return method.Name == "Empty" &&
                           method.TypeArguments.Length == 1 &&
                           invocation.Arguments.Length == 0 &&
                           (SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.Array) ||
                            SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.Enumerable));

                case IObjectCreationOperation creation:
                    return (creation.Initializer == null || creation.Initializer.Initializers.Length == 0) &&
                           IsBclCollection(creation.Type, symbols) &&
                           creation.Arguments.All(argument => !CopiesElements(argument, symbols));

                default:
                    return IsEmptyCollectionExpression(value);
            }
        }

        /// <summary>
        /// A C# 12 collection expression with no elements, <c>[]</c>. The operation interface for it does not exist in the
        /// Roslyn version this analyzer compiles against, so it is recognised by its syntax: nothing but the two brackets.
        /// </summary>
        private static bool IsEmptyCollectionExpression(IOperation value)
        {
            var syntax = value.Syntax;
            if (syntax == null || syntax is ArrayCreationExpressionSyntax || syntax is ImplicitArrayCreationExpressionSyntax)
                return false;

            var tokens = syntax.DescendantTokens().ToList();
            return tokens.Count == 2 &&
                   tokens[0].IsKind(SyntaxKind.OpenBracketToken) &&
                   tokens[1].IsKind(SyntaxKind.CloseBracketToken);
        }

        /// <summary>True when the constructor argument is a sequence (or unknown) the collection would be filled from.</summary>
        private static bool CopiesElements(IArgumentOperation argument, Symbols symbols)
        {
            var type = Unwrap(argument.Value)?.Type;
            if (type == null)
                return true;

            return SymbolEqualityComparer.Default.Equals(type, symbols.NonGenericEnumerable) ||
                   type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, symbols.NonGenericEnumerable));
        }

        private static bool IsBclCollection(ITypeSymbol type, Symbols symbols)
        {
            if (type == null || symbols.NonGenericEnumerable == null)
                return false;

            var ns = type.ContainingNamespace?.ToDisplayString();
            if (ns == null || (ns != "System.Collections" && !ns.StartsWith("System.Collections.", System.StringComparison.Ordinal)))
                return false;

            return type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, symbols.NonGenericEnumerable));
        }

        private static bool IsAuthorizationProperty(IOperation target) =>
            target is IPropertyReferenceOperation property && property.Property.Name == AuthorizationPropertyName;

        private static bool IsNullConstant(IOperation operation) =>
            operation.ConstantValue.HasValue && operation.ConstantValue.Value == null;

        private static IOperation GetRoot(IOperation operation)
        {
            while (operation.Parent != null)
                operation = operation.Parent;
            return operation;
        }

        private static IOperation Unwrap(IOperation operation, bool upwards = false)
        {
            if (upwards)
            {
                while (operation is IConversionOperation || operation is IParenthesizedOperation)
                {
                    operation = operation.Parent;
                    if (operation == null)
                        return null;
                }
                return operation;
            }

            while (true)
            {
                switch (operation)
                {
                    case IConversionOperation conversion:
                        operation = conversion.Operand;
                        break;
                    case IParenthesizedOperation parenthesized:
                        operation = parenthesized.Operand;
                        break;
                    default:
                        return operation;
                }
            }
        }

        private sealed class Symbols
        {
            public Symbols(INamedTypeSymbol array, INamedTypeSymbol enumerable, INamedTypeSymbol nonGenericEnumerable)
            {
                Array = array;
                Enumerable = enumerable;
                NonGenericEnumerable = nonGenericEnumerable;
            }

            public INamedTypeSymbol Array { get; }
            public INamedTypeSymbol Enumerable { get; }
            public INamedTypeSymbol NonGenericEnumerable { get; }
        }
    }
}
