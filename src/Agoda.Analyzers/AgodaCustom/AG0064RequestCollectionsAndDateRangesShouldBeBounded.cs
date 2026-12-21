using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Agoda.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Agoda.Analyzers.AgodaCustom
{
    /// <summary>
    /// Flags collection members of request-bound types that have no maximum size, and start/end date pairs that have no
    /// maximum span. A bound is a DataAnnotations attribute with an explicit maximum, a span attribute named in
    /// <c>ag0064.max_span_attribute_names</c>, or a FluentValidation rule for the type found anywhere in the compilation,
    /// so the diagnostics are reported when the compilation ends. When a bound is unclear the rule does not credit it.
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class AG0064RequestCollectionsAndDateRangesShouldBeBounded : DiagnosticAnalyzer
    {
        public const string DIAGNOSTIC_ID = "AG0064";

        private const string FluentValidationAssemblyName = "FluentValidation";
        private const int MaxPropertyDepth = 3;

        private static readonly LocalizableString Title = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0064Title),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString MessageFormat = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0064MessageFormat),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString Description = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0064Description),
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
            $"https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/{DIAGNOSTIC_ID}.md",
            WellKnownDiagnosticTags.CompilationEnd);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
            ImmutableArray.Create(Descriptor);

        private static readonly Dictionary<string, string> _props = new Dictionary<string, string>
        {
            { AnalyzerConstants.KEY_TECH_DEBT_IN_MINUTES, "30" }
        };

        private static readonly HashSet<string> DateAddMethods = new HashSet<string>
        {
            "Add",
            "AddDays",
            "AddHours",
            "AddMinutes",
            "AddSeconds",
            "AddMilliseconds",
            "AddTicks",
            "AddMonths",
            "AddYears",
        };

        // The members of a TimeSpan that read a whole span back as a number: (To - From).TotalDays <= 31.
        // Days, Hours and the other components only read one part of it and are not bounds.
        private static readonly HashSet<string> TotalSpanMembers = new HashSet<string>
        {
            "TotalDays",
            "TotalHours",
            "TotalMinutes",
            "TotalSeconds",
            "TotalMilliseconds",
            "TotalMicroseconds",
            "TotalNanoseconds",
        };

        // Calls on a rule chain that change a validator but are not validators themselves.
        private static readonly HashSet<string> ChainModifiers = new HashSet<string>
        {
            "WithMessage",
            "WithName",
            "WithErrorCode",
            "WithSeverity",
            "WithState",
            "OverridePropertyName",
            "Cascade",
        };

        // FluentValidation calls whose lambda argument holds rules that run only under a condition.
        private static readonly HashSet<string> ConditionalBlocks = new HashSet<string>
        {
            "When",
            "Unless",
            "WhenAsync",
            "UnlessAsync",
            "Otherwise",
            "RuleSet",
        };

        private static readonly HashSet<string> ChainConditions = new HashSet<string>
        {
            "When",
            "Unless",
            "WhenAsync",
            "UnlessAsync",
        };

        private static readonly string[] StartPrefixes = { "Start", "From" };
        private static readonly string[] EndPrefixes = { "End", "To" };

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(AnalyzeCompilationStart);
        }

        private static void AnalyzeCompilationStart(CompilationStartAnalysisContext context)
        {
            var boundTypes = AspNetCoreSymbols.GetRequestBoundTypes(context.Compilation, context.CancellationToken);
            if (boundTypes.IsEmpty)
                return;

            var state = new AnalysisState(context.Compilation, boundTypes);
            if (state.ValidatorBase != null)
                context.RegisterSyntaxNodeAction(state.AnalyzeInvocation, SyntaxKind.InvocationExpression);

            context.RegisterCompilationEndAction(state.Report);
        }

        // The ways a request type is read: from a JSON body, or by model binding (query, form).
        [Flags]
        private enum BindingPaths
        {
            None = 0,
            Body = 1,
            Model = 2,
        }

        // A bound found in a validator: collection member A of Type, or date pair (start A, end B) of Type.
        // Type is the constructed type, so Request<SearchFilter> and Request<ExportFilter> stay apart.
        private sealed class Fact
        {
            public INamedTypeSymbol Type { get; set; }

            public IPropertySymbol A { get; set; }

            public IPropertySymbol B { get; set; }
        }

        // What a rule is validating while its predicate is read.
        private sealed class EvalContext
        {
            public SemanticModel Model { get; set; }

            // The type the rule is written for: the T of AbstractValidator<T>, or the element type of RuleForEach.
            public INamedTypeSymbol ValidatedType { get; set; }

            // The member selected by RuleFor(x => x.Member), when it is a property.
            public IPropertySymbol RuleMember { get; set; }

            // The value a Must predicate receives for the selected member.
            public IParameterSymbol ValueParameter { get; set; }

            // The lambda or method whose parameters and locals depend on the request.
            public SyntaxNode Scope { get; set; }

            // The parameters that stand for the validated object itself.
            public List<IParameterSymbol> RequestParameters { get; set; } = new List<IParameterSymbol>();

            // True when the value of the rule is the validated object (RuleFor(x => x), RuleForEach).
            public bool ValueIsObject { get; set; }

            // True while a lambda argument is read next to the selector: both parameters are the validated object.
            public bool ArgumentLambda { get; set; }

            public EvalContext With(IParameterSymbol valueParameter, SyntaxNode scope, bool argumentLambda, params IParameterSymbol[] requestParameters)
            {
                var copy = new EvalContext
                {
                    Model = Model,
                    ValidatedType = ValidatedType,
                    RuleMember = RuleMember,
                    ValueParameter = valueParameter,
                    Scope = scope,
                    ValueIsObject = ValueIsObject,
                    ArgumentLambda = argumentLambda,
                    RequestParameters = new List<IParameterSymbol>(RequestParameters),
                };
                copy.RequestParameters.AddRange(requestParameters.Where(p => p != null));
                return copy;
            }
        }

        private sealed class AnalysisState
        {
            private readonly Compilation _compilation;
            private readonly ImmutableHashSet<INamedTypeSymbol> _boundTypes;
            private readonly ConcurrentBag<Fact> _facts = new ConcurrentBag<Fact>();

            // Resolved once per compilation. Any of them can be null when the compilation does not reference the type.
            private readonly INamedTypeSymbol _maxLength;
            private readonly INamedTypeSymbol _length;
            private readonly INamedTypeSymbol _jsonIgnoreSystem;
            private readonly INamedTypeSymbol _jsonIgnoreNewtonsoft;
            private readonly INamedTypeSymbol _bindNever;
            private readonly INamedTypeSymbol _dateTimeOffset;
            private readonly INamedTypeSymbol _dateOnly;
            private readonly INamedTypeSymbol _timeSpan;
            private readonly INamedTypeSymbol _apiController;
            private readonly INamedTypeSymbol _fromBody;
            private readonly INamedTypeSymbol _fromQuery;
            private readonly INamedTypeSymbol _fromForm;
            private readonly INamedTypeSymbol _modelBinder;
            private readonly INamedTypeSymbol _fromRoute;
            private readonly INamedTypeSymbol _fromHeader;
            private readonly INamedTypeSymbol _fromServices;
            private readonly INamedTypeSymbol _fromKeyedServices;
            private readonly IAssemblySymbol _fluentValidation;

            public AnalysisState(Compilation compilation, ImmutableHashSet<INamedTypeSymbol> boundTypes)
            {
                _compilation = compilation;
                _boundTypes = boundTypes;
                _maxLength = compilation.GetTypeByMetadataName("System.ComponentModel.DataAnnotations.MaxLengthAttribute");
                _length = compilation.GetTypeByMetadataName("System.ComponentModel.DataAnnotations.LengthAttribute");
                _jsonIgnoreSystem = compilation.GetTypeByMetadataName("System.Text.Json.Serialization.JsonIgnoreAttribute");
                _jsonIgnoreNewtonsoft = compilation.GetTypeByMetadataName("Newtonsoft.Json.JsonIgnoreAttribute");
                _bindNever = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.ModelBinding.BindNeverAttribute");
                _dateTimeOffset = compilation.GetTypeByMetadataName("System.DateTimeOffset");
                _dateOnly = compilation.GetTypeByMetadataName("System.DateOnly");
                _timeSpan = compilation.GetTypeByMetadataName("System.TimeSpan");
                _apiController = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.ApiControllerAttribute");
                _fromBody = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.FromBodyAttribute");
                _fromQuery = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.FromQueryAttribute");
                _fromForm = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.FromFormAttribute");
                _modelBinder = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.ModelBinderAttribute");
                _fromRoute = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.FromRouteAttribute");
                _fromHeader = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.FromHeaderAttribute");
                _fromServices = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.FromServicesAttribute");
                _fromKeyedServices = compilation.GetTypeByMetadataName("Microsoft.Extensions.DependencyInjection.FromKeyedServicesAttribute");

                // FluentValidation is the referenced assembly of that name: a type with the same name in the analysed code
                // is not the library.
                foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
                {
                    if (assembly.Name != FluentValidationAssemblyName)
                        continue;

                    var validator = assembly.GetTypeByMetadataName("FluentValidation.AbstractValidator`1");
                    if (validator != null)
                    {
                        ValidatorBase = validator;
                        _fluentValidation = assembly;
                        break;
                    }
                }
            }

            public INamedTypeSymbol ValidatorBase { get; }

            // ------------------------------------------------------------------ validator rules

            public void AnalyzeInvocation(SyntaxNodeAnalysisContext context)
            {
                var invocation = (InvocationExpressionSyntax)context.Node;

                // Only the outermost call of a rule chain: RuleFor(x => x.Items).NotEmpty().Must(...)
                if (invocation.Parent is MemberAccessExpressionSyntax parent && parent.Expression == invocation)
                    return;

                var chain = GetChain(invocation);
                var root = chain[chain.Count - 1];
                var rootName = InvokedName(root);
                if (rootName != "RuleFor" && rootName != "RuleForEach")
                    return;

                var model = context.SemanticModel;
                var rootMethod = model.GetSymbolInfo(root, context.CancellationToken).Symbol as IMethodSymbol;
                if (rootMethod == null
                    || !IsFluentValidation(rootMethod)
                    || !SymbolEqualityComparer.Default.Equals(rootMethod.ContainingType.OriginalDefinition, ValidatorBase)
                    || root.ArgumentList.Arguments.Count == 0)
                {
                    return;
                }

                // A rule inside When, Unless, Otherwise or RuleSet only runs under a condition.
                if (IsInsideCondition(root, model, context.CancellationToken))
                    return;

                var forEach = rootName == "RuleForEach";
                var validatedType = (forEach ? rootMethod.TypeArguments[0] : rootMethod.ContainingType.TypeArguments[0]) as INamedTypeSymbol;
                if (validatedType == null)
                    return;

                var selector = root.ArgumentList.Arguments[0].Expression as LambdaExpressionSyntax;
                var selectorBody = selector?.ExpressionBody;
                if (selectorBody == null)
                    return;

                var selectorParameterSyntax = selector is SimpleLambdaExpressionSyntax simple
                    ? simple.Parameter
                    : (selector as ParenthesizedLambdaExpressionSyntax)?.ParameterList.Parameters.FirstOrDefault();
                var selectorParameter = selectorParameterSyntax == null ? null : model.GetDeclaredSymbol(selectorParameterSyntax) as IParameterSymbol;

                var ruleContext = new EvalContext
                {
                    Model = model,
                    ValidatedType = validatedType,
                    RuleMember = forEach ? null : MemberOf(selectorBody, selectorParameter, model),
                    Scope = selector,
                };
                if (selectorParameter != null)
                    ruleContext.RequestParameters.Add(selectorParameter);

                // RuleFor(x => x) validates the object itself, and so does each element of RuleForEach.
                var wholeObject = SkipParentheses(selectorBody) is IdentifierNameSyntax identifier
                    && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(identifier).Symbol, selectorParameter);
                ruleContext.ValueIsObject = forEach || wholeObject;

                var facts = new List<Fact>();
                List<Fact> previous = null;
                for (var i = chain.Count - 2; i >= 0; i--)
                {
                    var call = chain[i];
                    var method = model.GetSymbolInfo(call, context.CancellationToken).Symbol as IMethodSymbol;
                    if (method == null || !IsFluentValidation(method))
                        continue;

                    if (ChainConditions.Contains(method.Name))
                    {
                        // When(..., ApplyConditionTo.CurrentValidator) conditions the validator right before it only.
                        // By default a condition applies to every validator of the chain.
                        if (!AppliesToCurrentValidatorOnly(call, model))
                            return;

                        if (previous != null)
                        {
                            foreach (var fact in previous)
                                facts.Remove(fact);
                        }

                        previous = null;
                        continue;
                    }

                    var callFacts = new List<Fact>();
                    AnalyzeCall(call, method, selectorBody, ruleContext, callFacts);
                    facts.AddRange(callFacts);
                    if (!ChainModifiers.Contains(method.Name))
                        previous = callFacts;
                }

                foreach (var fact in facts)
                    _facts.Add(fact);
            }

            // The argument is read by its constant value, so a const field or local that equals CurrentValidator counts.
            // An argument that is not a constant of ApplyConditionTo is taken to condition the whole chain.
            private bool AppliesToCurrentValidatorOnly(InvocationExpressionSyntax call, SemanticModel model)
            {
                var conditionType = _fluentValidation?.GetTypeByMetadataName("FluentValidation.ApplyConditionTo");
                var current = conditionType?.GetMembers("CurrentValidator").OfType<IFieldSymbol>().FirstOrDefault();
                if (current == null || !current.HasConstantValue)
                    return false;

                var arguments = call.ArgumentList.Arguments;
                for (var i = 0; i < arguments.Count; i++)
                {
                    var argument = arguments[i];
                    var named = argument.NameColon?.Name.Identifier.Text == "applyConditionTo";
                    if (!named && (i != 1 || argument.NameColon != null))
                        continue;

                    var value = model.GetConstantValue(argument.Expression);
                    return value.HasValue
                        && SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(argument.Expression).Type, conditionType)
                        && Equals(value.Value, current.ConstantValue);
                }

                return false;
            }

            private void AnalyzeCall(InvocationExpressionSyntax call, IMethodSymbol method, ExpressionSyntax selectorBody, EvalContext c, List<Fact> facts)
            {
                var arguments = call.ArgumentList.Arguments;
                if (arguments.Count == 0)
                    return;

                // Length and MaximumLength of FluentValidation apply to strings only: they never bound a collection.
                // The collection extensions (ListMaxLength and the like) are matched by symbol: the method must belong to
                // the FluentValidation assembly, which the caller has checked.
                switch (method.Name)
                {
                    case "Must":
                        facts.AddRange(EvalMust(arguments[0].Expression, c));
                        break;

                    case "LessThan":
                    case "LessThanOrEqualTo":
                        facts.AddRange(BoundByArgument(selectorBody, arguments[0].Expression, c));
                        break;

                    case "InclusiveBetween":
                    case "ExclusiveBetween":
                        if (arguments.Count >= 2)
                            facts.AddRange(BoundByArgument(selectorBody, arguments[1].Expression, c));
                        break;

                    case "ListMaxLength":
                    case "ListLength":
                    case "MaxCount":
                    case "MaximumCount":
                    case "MaxItems":
                    case "MaximumItems":
                        // A collection extension of FluentValidation: the last argument is the maximum count.
                        if (c.RuleMember != null
                            && IsCollectionType(c.RuleMember.Type)
                            && IsCeiling(arguments[arguments.Count - 1].Expression, c.Model, null))
                        {
                            facts.Add(new Fact { Type = c.ValidatedType, A = c.RuleMember.OriginalDefinition });
                        }

                        break;
                }
            }

            // LessThanOrEqualTo(200) on a count or a span selector, or LessThanOrEqualTo(x => x.From.AddDays(31)) on the end date.
            private IEnumerable<Fact> BoundByArgument(ExpressionSyntax selectorBody, ExpressionSyntax argument, EvalContext c)
            {
                var lambda = argument as LambdaExpressionSyntax;
                if (lambda == null)
                    return Bound(selectorBody, argument, c);

                if (lambda.ExpressionBody == null)
                    return Enumerable.Empty<Fact>();

                var parameterSyntax = lambda is SimpleLambdaExpressionSyntax simple
                    ? simple.Parameter
                    : (lambda as ParenthesizedLambdaExpressionSyntax)?.ParameterList.Parameters.FirstOrDefault();
                var parameter = parameterSyntax == null ? null : c.Model.GetDeclaredSymbol(parameterSyntax) as IParameterSymbol;
                return Bound(selectorBody, lambda.ExpressionBody, c.With(null, lambda, true, parameter));
            }

            private IEnumerable<Fact> EvalMust(ExpressionSyntax argument, EvalContext c)
            {
                SyntaxNode body;
                ImmutableArray<ParameterSyntax> parameters;
                SyntaxNode scope;

                if (argument is LambdaExpressionSyntax lambda)
                {
                    scope = lambda;
                    body = (SyntaxNode)lambda.ExpressionBody ?? lambda.Block;
                    parameters = lambda is SimpleLambdaExpressionSyntax simple
                        ? ImmutableArray.Create(simple.Parameter)
                        : ((ParenthesizedLambdaExpressionSyntax)lambda).ParameterList.Parameters.ToImmutableArray();
                }
                else if (argument is IdentifierNameSyntax || argument is MemberAccessExpressionSyntax)
                {
                    // A method group declared in the same file: its body is read with the same semantic model.
                    var method = c.Model.GetSymbolInfo(argument).Symbol as IMethodSymbol;
                    var declaration = method?.DeclaringSyntaxReferences
                        .Where(r => r.SyntaxTree == argument.SyntaxTree)
                        .Select(r => r.GetSyntax())
                        .OfType<MethodDeclarationSyntax>()
                        .FirstOrDefault();
                    if (declaration == null)
                        return Enumerable.Empty<Fact>();

                    scope = declaration;
                    body = (SyntaxNode)declaration.ExpressionBody?.Expression ?? declaration.Body;
                    parameters = declaration.ParameterList.Parameters.ToImmutableArray();
                }
                else
                {
                    return Enumerable.Empty<Fact>();
                }

                if (body == null || parameters.Length == 0 || parameters.Length > 2)
                    return Enumerable.Empty<Fact>();

                // Must(value => ...) and Must((request, value) => ...)
                var valueParameter = c.Model.GetDeclaredSymbol(parameters[parameters.Length - 1]) as IParameterSymbol;
                var requestParameter = parameters.Length == 2 ? c.Model.GetDeclaredSymbol(parameters[0]) as IParameterSymbol : null;
                return EvalBody(body, c.With(valueParameter, scope, false, requestParameter, c.ValueIsObject ? valueParameter : null));
            }

            // ------------------------------------------------------------------ reading a predicate

            private List<Fact> EvalBody(SyntaxNode body, EvalContext c)
            {
                if (body is ExpressionSyntax expression)
                    return Eval(expression, false, c);

                // A block: every path that can succeed must bound. A path that returns false is a failure path.
                List<Fact> result = null;
                var returns = body.DescendantNodes(n => !(n is LambdaExpressionSyntax) && !(n is LocalFunctionStatementSyntax))
                    .OfType<ReturnStatementSyntax>();
                foreach (var statement in returns)
                {
                    if (statement.Expression == null || statement.Expression.IsKind(SyntaxKind.FalseLiteralExpression))
                        continue;

                    var facts = Eval(statement.Expression, false, c);
                    result = result == null ? facts : Intersect(result, facts);
                }

                return result ?? new List<Fact>();
            }

            // The facts that hold whenever the expression is true (or false, when negated).
            private List<Fact> Eval(ExpressionSyntax expression, bool negated, EvalContext c)
            {
                expression = SkipParentheses(expression);
                switch (expression.Kind())
                {
                    case SyntaxKind.LogicalNotExpression:
                        return Eval(((PrefixUnaryExpressionSyntax)expression).Operand, !negated, c);

                    case SyntaxKind.LogicalAndExpression:
                    case SyntaxKind.LogicalOrExpression:
                    {
                        var binary = (BinaryExpressionSyntax)expression;
                        var left = Eval(binary.Left, negated, c);
                        var right = Eval(binary.Right, negated, c);

                        // a && b needs both; a || b needs either branch to bound on its own. Negation swaps them.
                        var both = expression.IsKind(SyntaxKind.LogicalAndExpression) != negated;
                        return both ? Union(left, right) : Intersect(left, right);
                    }

                    case SyntaxKind.ConditionalExpression:
                    {
                        var conditional = (ConditionalExpressionSyntax)expression;
                        return Intersect(Eval(conditional.WhenTrue, negated, c), Eval(conditional.WhenFalse, negated, c));
                    }

                    case SyntaxKind.LessThanExpression:
                    case SyntaxKind.LessThanOrEqualExpression:
                    case SyntaxKind.GreaterThanExpression:
                    case SyntaxKind.GreaterThanOrEqualExpression:
                    case SyntaxKind.EqualsExpression:
                    case SyntaxKind.NotEqualsExpression:
                        return Compare((BinaryExpressionSyntax)expression, negated, c);

                    default:
                        return new List<Fact>();
                }
            }

            private List<Fact> Compare(BinaryExpressionSyntax comparison, bool negated, EvalContext c)
            {
                var kind = comparison.Kind();
                if (negated)
                    kind = Negate(kind);

                switch (kind)
                {
                    case SyntaxKind.LessThanExpression:
                    case SyntaxKind.LessThanOrEqualExpression:
                        return Bound(comparison.Left, comparison.Right, c).ToList();

                    case SyntaxKind.GreaterThanExpression:
                    case SyntaxKind.GreaterThanOrEqualExpression:
                        return Bound(comparison.Right, comparison.Left, c).ToList();

                    case SyntaxKind.EqualsExpression:
                        return Bound(comparison.Left, comparison.Right, c).Concat(Bound(comparison.Right, comparison.Left, c)).ToList();

                    default:
                        return new List<Fact>();
                }
            }

            private static SyntaxKind Negate(SyntaxKind kind)
            {
                switch (kind)
                {
                    case SyntaxKind.LessThanExpression: return SyntaxKind.GreaterThanOrEqualExpression;
                    case SyntaxKind.LessThanOrEqualExpression: return SyntaxKind.GreaterThanExpression;
                    case SyntaxKind.GreaterThanExpression: return SyntaxKind.LessThanOrEqualExpression;
                    case SyntaxKind.GreaterThanOrEqualExpression: return SyntaxKind.LessThanExpression;
                    case SyntaxKind.EqualsExpression: return SyntaxKind.NotEqualsExpression;
                    default: return SyntaxKind.EqualsExpression;
                }
            }

            // "smaller is at most ceiling": the facts that follow when this comparison holds.
            private IEnumerable<Fact> Bound(ExpressionSyntax smaller, ExpressionSyntax ceiling, EvalContext c)
            {
                var result = new List<Fact>();

                // a count of the whole collection: list.Count <= 200, request.Items.Length < 5
                var counted = CountedMember(smaller, c, out var countedType);
                if (counted != null && IsCeiling(ceiling, c.Model, c.Scope))
                    result.Add(new Fact { Type = countedType ?? c.ValidatedType, A = counted.OriginalDefinition });

                // a span: (To - From).TotalDays <= 31, To - From <= TimeSpan.FromDays(31)
                SpanFact(smaller, ceiling, c, result);

                // an offset: To <= From.AddDays(31)
                var end = MainProperty(smaller, c.Model, out var endReceiver);
                if (end != null && IsDateType(end.Type))
                    OffsetFact(end, endReceiver, ceiling, c, result);

                return result;
            }

            // The count of the whole collection, resolved by symbol: Array.Length, ICollection<T>.Count or IReadOnlyCollection<T>.Count
            // (and what implements them), Enumerable.Count() without a predicate. It must be called on the member itself.
            private IPropertySymbol CountedMember(ExpressionSyntax expression, EvalContext c, out INamedTypeSymbol receiverType)
            {
                receiverType = null;
                expression = SkipParentheses(expression);

                ExpressionSyntax receiver = null;
                if (expression is ConditionalAccessExpressionSyntax conditional)
                {
                    // list?.Count, list?.Count()
                    var whenNotNull = conditional.WhenNotNull;
                    if (whenNotNull is MemberBindingExpressionSyntax binding
                        && IsWholeCollectionCount(c.Model.GetSymbolInfo(binding).Symbol as IPropertySymbol))
                    {
                        receiver = conditional.Expression;
                    }
                    else if (whenNotNull is InvocationExpressionSyntax call
                        && call.Expression is MemberBindingExpressionSyntax
                        && IsEnumerableCount(c.Model.GetSymbolInfo(call).Symbol as IMethodSymbol))
                    {
                        receiver = conditional.Expression;
                    }
                }
                else if (expression is MemberAccessExpressionSyntax access
                    && IsWholeCollectionCount(c.Model.GetSymbolInfo(access).Symbol as IPropertySymbol))
                {
                    receiver = access.Expression;
                }
                else if (expression is InvocationExpressionSyntax invocation
                    && invocation.Expression is MemberAccessExpressionSyntax countCall
                    && c.Model.GetSymbolInfo(invocation).Symbol is IMethodSymbol countMethod
                    && IsEnumerableCount(countMethod))
                {
                    // list.Count() has the source before the dot; Enumerable.Count(list) has it as the first argument.
                    if (countMethod.ReducedFrom != null)
                        receiver = countCall.Expression;
                    else if (invocation.ArgumentList.Arguments.Count == 1)
                        receiver = invocation.ArgumentList.Arguments[0].Expression;
                }

                if (receiver == null)
                    return null;

                // The member itself: no Take, Skip, Where or copy in between.
                receiver = SkipParentheses(receiver);
                var symbol = c.Model.GetSymbolInfo(receiver).Symbol;
                if (symbol is IParameterSymbol parameter)
                {
                    if (c.ValueParameter == null || !SymbolEqualityComparer.Default.Equals(parameter, c.ValueParameter))
                        return null;

                    receiverType = c.ValidatedType;
                    return c.RuleMember;
                }

                if (symbol is IPropertySymbol property
                    && receiver is MemberAccessExpressionSyntax propertyAccess
                    && GetRequestObject(propertyAccess.Expression, c) != null)
                {
                    receiverType = c.Model.GetTypeInfo(propertyAccess.Expression).Type as INamedTypeSymbol;
                    return property;
                }

                return null;
            }

            private static bool IsWholeCollectionCount(IPropertySymbol property)
            {
                if (property == null || property.IsIndexer)
                    return false;

                var type = property.ContainingType;
                if ((property.Name == "Length" || property.Name == "LongLength") && type.SpecialType == SpecialType.System_Array)
                    return true;

                if (property.Name != "Count")
                    return false;

                if (IsCollectionInterface(type))
                    return true;

                foreach (var @interface in type.AllInterfaces)
                {
                    if (!IsCollectionInterface(@interface))
                        continue;

                    foreach (var member in @interface.GetMembers("Count").OfType<IPropertySymbol>())
                    {
                        var implementation = type.FindImplementationForInterfaceMember(member);
                        if (implementation != null
                            && SymbolEqualityComparer.Default.Equals(implementation.OriginalDefinition, property.OriginalDefinition))
                        {
                            return true;
                        }
                    }
                }

                return false;
            }

            private static bool IsCollectionInterface(INamedTypeSymbol type)
            {
                var special = type.OriginalDefinition.SpecialType;
                return special == SpecialType.System_Collections_Generic_ICollection_T
                    || special == SpecialType.System_Collections_Generic_IReadOnlyCollection_T;
            }

            // System.Linq.Enumerable.Count(source) and LongCount(source): the overloads with a predicate count a subset.
            private bool IsEnumerableCount(IMethodSymbol method)
            {
                if (method == null || (method.Name != "Count" && method.Name != "LongCount"))
                    return false;

                var definition = method.ReducedFrom ?? method;
                return definition.Parameters.Length == 1
                    && definition.ContainingType != null
                    && definition.ContainingType.Name == "Enumerable"
                    && definition.ContainingType.ContainingNamespace?.ToDisplayString() == "System.Linq"
                    && !SymbolEqualityComparer.Default.Equals(definition.ContainingAssembly, _compilation.Assembly);
            }

            private void SpanFact(ExpressionSyntax smaller, ExpressionSyntax ceiling, EvalContext c, List<Fact> result)
            {
                var span = SkipParentheses(smaller);

                // (To - From).TotalDays: only the Total members read the whole span. Days, Hours and the like do not.
                if (span is MemberAccessExpressionSyntax unit
                    && c.Model.GetSymbolInfo(unit).Symbol is IPropertySymbol total
                    && SymbolEqualityComparer.Default.Equals(total.ContainingType, _timeSpan)
                    && TotalSpanMembers.Contains(total.Name))
                {
                    span = SkipParentheses(unit.Expression);
                }

                ExpressionSyntax endOperand;
                ExpressionSyntax startOperand;
                if (span.IsKind(SyntaxKind.SubtractExpression))
                {
                    var subtraction = (BinaryExpressionSyntax)span;
                    var type = c.Model.GetTypeInfo(span).Type;
                    if (SymbolEqualityComparer.Default.Equals(type, _timeSpan))
                    {
                        // To - From <= TimeSpan.FromDays(31)
                        endOperand = subtraction.Left;
                        startOperand = subtraction.Right;
                    }
                    else if (type != null && type.SpecialType == SpecialType.System_Int32)
                    {
                        // To.DayNumber - From.DayNumber <= 31
                        endOperand = DayNumberOwner(subtraction.Left, c.Model);
                        startOperand = DayNumberOwner(subtraction.Right, c.Model);
                        if (endOperand == null || startOperand == null)
                            return;
                    }
                    else
                    {
                        return;
                    }
                }
                else if (span is InvocationExpressionSyntax call
                    && call.Expression is MemberAccessExpressionSyntax subtract
                    && call.ArgumentList.Arguments.Count == 1
                    && IsDateSubtract(c.Model.GetSymbolInfo(call).Symbol as IMethodSymbol))
                {
                    endOperand = subtract.Expression;
                    startOperand = call.ArgumentList.Arguments[0].Expression;
                }
                else
                {
                    return;
                }

                var end = MainProperty(endOperand, c.Model, out var endReceiver);
                var start = MainProperty(startOperand, c.Model, out var startReceiver);
                if (end == null || start == null || !IsDateType(end.Type) || !IsDateType(start.Type) || !IsCeiling(ceiling, c.Model, c.Scope))
                    return;

                // Both dates are read from the same validated object: x.To - x.From, never x.Other.From.
                var endObject = GetRequestObject(endReceiver, c);
                var startObject = GetRequestObject(startReceiver, c);
                if (endObject == null || !SymbolEqualityComparer.Default.Equals(endObject, startObject))
                    return;

                result.Add(new Fact
                {
                    Type = c.Model.GetTypeInfo(endReceiver).Type as INamedTypeSymbol ?? c.ValidatedType,
                    A = start.OriginalDefinition,
                    B = end.OriginalDefinition,
                });
            }

            // end <= start.AddDays(31): the ceiling is an offset of the start member by an amount that does not depend on the request.
            private void OffsetFact(IPropertySymbol end, ExpressionSyntax endReceiver, ExpressionSyntax ceiling, EvalContext c, List<Fact> result)
            {
                var offset = SkipParentheses(ceiling) as InvocationExpressionSyntax;
                if (offset == null
                    || !(offset.Expression is MemberAccessExpressionSyntax add)
                    || !IsDateAdd(c.Model.GetSymbolInfo(offset).Symbol as IMethodSymbol))
                {
                    return;
                }

                var start = MainProperty(add.Expression, c.Model, out var startReceiver);
                if (start == null || !IsDateType(start.Type))
                    return;

                if (offset.ArgumentList.Arguments.Any(a => !IsCeiling(a.Expression, c.Model, c.Scope)))
                    return;

                var endObject = GetRequestObject(endReceiver, c);
                var startObject = GetRequestObject(startReceiver, c);
                if (endObject == null || startObject == null)
                    return;

                // Next to the selector (LessThanOrEqualTo(x => x.From.AddDays(31))) the two lambdas have their own parameter.
                if (!c.ArgumentLambda && !SymbolEqualityComparer.Default.Equals(endObject, startObject))
                    return;

                result.Add(new Fact
                {
                    Type = c.Model.GetTypeInfo(endReceiver).Type as INamedTypeSymbol ?? c.ValidatedType,
                    A = start.OriginalDefinition,
                    B = end.OriginalDefinition,
                });
            }

            // A parameter that stands for the validated object: the selector parameter, the request parameter of a predicate.
            private IParameterSymbol GetRequestObject(ExpressionSyntax expression, EvalContext c)
            {
                if (expression == null)
                    return null;

                expression = SkipParentheses(expression);
                if (!(expression is IdentifierNameSyntax))
                    return null;

                var parameter = c.Model.GetSymbolInfo(expression).Symbol as IParameterSymbol;
                return parameter != null && c.RequestParameters.Any(p => SymbolEqualityComparer.Default.Equals(p, parameter))
                    ? parameter
                    : null;
            }

            private ExpressionSyntax DayNumberOwner(ExpressionSyntax operand, SemanticModel model)
            {
                operand = SkipParentheses(operand);
                return operand is MemberAccessExpressionSyntax access
                    && model.GetSymbolInfo(access).Symbol is IPropertySymbol property
                    && property.Name == "DayNumber"
                    && SymbolEqualityComparer.Default.Equals(property.ContainingType, _dateOnly)
                    ? access.Expression
                    : null;
            }

            // DateTime.Subtract(DateTime) and DateTimeOffset.Subtract(DateTimeOffset), which return a TimeSpan.
            private bool IsDateSubtract(IMethodSymbol method) =>
                method != null
                && method.Name == "Subtract"
                && SymbolEqualityComparer.Default.Equals(method.ReturnType, _timeSpan)
                && IsDateTimeType(method.ContainingType);

            private bool IsDateAdd(IMethodSymbol method) =>
                method != null
                && DateAddMethods.Contains(method.Name)
                && (IsDateTimeType(method.ContainingType) || SymbolEqualityComparer.Default.Equals(method.ContainingType, _dateOnly));

            private bool IsDateTimeType(INamedTypeSymbol type) =>
                type != null
                && (type.SpecialType == SpecialType.System_DateTime || SymbolEqualityComparer.Default.Equals(type, _dateTimeOffset));

            // x.To, x.To.Value, x.To.Date, (x.To): the property that holds the date, and the expression it was read from.
            private IPropertySymbol MainProperty(ExpressionSyntax expression, SemanticModel model, out ExpressionSyntax receiver)
            {
                receiver = null;
                for (;;)
                {
                    expression = SkipParentheses(expression);
                    var property = model.GetSymbolInfo(expression).Symbol as IPropertySymbol;
                    if (property == null)
                        return null;

                    var access = expression as MemberAccessExpressionSyntax;
                    if (access != null && IsDateWrapper(property))
                    {
                        expression = access.Expression;
                        continue;
                    }

                    receiver = access?.Expression;
                    return property;
                }
            }

            // Nullable<DateTime>.Value, DateTime.Date: they read the date they are called on.
            private bool IsDateWrapper(IPropertySymbol property)
            {
                if (property.Name != "Value" && property.Name != "Date")
                    return false;

                var type = property.ContainingType;
                return type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
                    || IsDateTimeType(type)
                    || SymbolEqualityComparer.Default.Equals(type, _dateOnly);
            }

            // The member a rule is written on: x.Items or x.Items.Count, read from the selector's own parameter. A selector that
            // reads another object (_ => other.Items) selects no member of the validated one.
            private IPropertySymbol MemberOf(ExpressionSyntax selectorBody, IParameterSymbol selectorParameter, SemanticModel model)
            {
                if (selectorParameter == null)
                    return null;

                var body = SkipParentheses(selectorBody);
                var context = new EvalContext { Model = model };
                context.RequestParameters.Add(selectorParameter);
                var counted = CountedMember(body, context, out _);
                if (counted != null)
                    return counted;

                return body is MemberAccessExpressionSyntax access
                    && SkipParentheses(access.Expression) is IdentifierNameSyntax receiver
                    && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(receiver).Symbol, selectorParameter)
                    ? model.GetSymbolInfo(body).Symbol as IPropertySymbol
                    : null;
            }

            // A ceiling does not depend on the request: a literal, a constant, a static field, an option, a call that does not
            // read the request. It must not read a parameter or local of the predicate, or a member of a request type.
            private bool IsCeiling(ExpressionSyntax expression, SemanticModel model, SyntaxNode scope)
            {
                if (expression == null || expression is LambdaExpressionSyntax)
                    return false;

                if (model.GetConstantValue(expression).HasValue)
                    return true;

                foreach (var node in expression.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
                {
                    var symbol = model.GetSymbolInfo(node).Symbol;
                    if (symbol is IParameterSymbol || symbol is ILocalSymbol)
                    {
                        if (scope != null && symbol.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == scope.SyntaxTree && scope.Span.Contains(r.Span)))
                            return false;
                    }
                    else if ((symbol is IPropertySymbol || symbol is IFieldSymbol) && !symbol.IsStatic && IsRequestType(symbol.ContainingType))
                    {
                        return false;
                    }
                }

                return true;
            }

            private bool IsRequestType(INamedTypeSymbol type)
            {
                for (var t = type; t != null; t = t.BaseType)
                {
                    if (_boundTypes.Contains(t.OriginalDefinition))
                        return true;
                }

                return false;
            }

            private bool IsFluentValidation(IMethodSymbol method) =>
                SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, _fluentValidation);

            // Rules written inside When, Unless, Otherwise or RuleSet blocks, or inside a C# if or switch in the
            // validator, run only under a condition. An if inside a rule's own lambda is not an ancestor of the rule.
            private bool IsInsideCondition(InvocationExpressionSyntax root, SemanticModel model, CancellationToken ct)
            {
                if (root.Ancestors().Any(ancestor => ancestor is IfStatementSyntax || ancestor is SwitchStatementSyntax))
                    return true;

                foreach (var ancestor in root.Ancestors().OfType<LambdaExpressionSyntax>())
                {
                    if (ancestor.Parent is ArgumentSyntax argument
                        && argument.Parent is ArgumentListSyntax list
                        && list.Parent is InvocationExpressionSyntax owner
                        && ConditionalBlocks.Contains(InvokedName(owner) ?? string.Empty)
                        && model.GetSymbolInfo(owner, ct).Symbol is IMethodSymbol method
                        && IsFluentValidation(method))
                    {
                        return true;
                    }
                }

                return false;
            }

            private static List<Fact> Union(List<Fact> left, List<Fact> right) => left.Concat(right).ToList();

            private static List<Fact> Intersect(List<Fact> left, List<Fact> right) =>
                left.Where(l => right.Any(r => SameFact(l, r))).ToList();

            private static bool SameFact(Fact a, Fact b) =>
                SymbolEqualityComparer.Default.Equals(a.Type, b.Type)
                && SymbolEqualityComparer.Default.Equals(a.A, b.A)
                && SymbolEqualityComparer.Default.Equals(a.B, b.B);

            private static List<InvocationExpressionSyntax> GetChain(InvocationExpressionSyntax outermost)
            {
                var chain = new List<InvocationExpressionSyntax> { outermost };
                var current = outermost;
                while (current.Expression is MemberAccessExpressionSyntax access
                    && access.Expression is InvocationExpressionSyntax inner)
                {
                    chain.Add(inner);
                    current = inner;
                }

                return chain;
            }

            private static ExpressionSyntax SkipParentheses(ExpressionSyntax expression)
            {
                while (true)
                {
                    if (expression is ParenthesizedExpressionSyntax parenthesized)
                        expression = parenthesized.Expression;
                    else if (expression is PostfixUnaryExpressionSyntax postfix && postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression))
                        expression = postfix.Operand;
                    else
                        return expression;
                }
            }

            private static string InvokedName(InvocationExpressionSyntax invocation)
            {
                switch (invocation.Expression)
                {
                    case IdentifierNameSyntax identifier:
                        return identifier.Identifier.Text;
                    case GenericNameSyntax generic:
                        return generic.Identifier.Text;
                    case MemberAccessExpressionSyntax access:
                        return access.Name.Identifier.Text;
                    default:
                        return null;
                }
            }

            // ------------------------------------------------------------------ binding paths

            // For every request type of the project, constructed as the actions use it: read from a JSON body, by model
            // binding, or both. The members a serializer or a binder skips are judged against these.
            private Dictionary<INamedTypeSymbol, BindingPaths> ComputeBindingPaths(CancellationToken ct)
            {
                var result = new Dictionary<INamedTypeSymbol, BindingPaths>(SymbolEqualityComparer.Default);
                var excluded = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
                var seen = new[]
                {
                    new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default),
                    new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default),
                    new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default),
                };

                foreach (var controller in TopLevelTypes(_compilation.Assembly.GlobalNamespace, ct))
                {
                    var actions = AspNetCoreSymbols.GetActionMethods(controller);
                    if (actions.IsEmpty)
                        continue;

                    var apiController = IsApiController(controller);
                    foreach (var action in actions)
                    {
                        foreach (var parameter in action.Parameters)
                        {
                            var paths = ParameterPaths(parameter, apiController);
                            if (paths != BindingPaths.None)
                                VisitType(parameter.Type, paths, 0, result, excluded, seen, ct);
                        }
                    }
                }

                // A request type the walk did not reach is checked for both paths, unless it sits behind a member that the
                // serializer or the binder skips: nothing restores a type that was left out on purpose.
                foreach (var type in _boundTypes)
                {
                    if (IsInSource(type)
                        && !excluded.Contains(type)
                        && !result.Keys.Any(k => SymbolEqualityComparer.Default.Equals(k.OriginalDefinition, type)))
                    {
                        result[type] = BindingPaths.Body | BindingPaths.Model;
                    }
                }

                return result;
            }

            // paths None walks below a member that is left out of the path: the types there are noted as excluded.
            private void VisitType(
                ITypeSymbol type,
                BindingPaths paths,
                int depth,
                Dictionary<INamedTypeSymbol, BindingPaths> result,
                HashSet<INamedTypeSymbol> excluded,
                Dictionary<INamedTypeSymbol, int>[] seen,
                CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();

                if (type is IArrayTypeSymbol array)
                {
                    VisitType(array.ElementType, paths, depth, result, excluded, seen, ct);
                    return;
                }

                var named = type as INamedTypeSymbol;
                if (named == null)
                    return;

                if (!_boundTypes.Contains(named.OriginalDefinition))
                {
                    // List<T>, Nullable<T>, Dictionary<K, V>: the request types are in the type arguments.
                    foreach (var argument in named.TypeArguments)
                        VisitType(argument, paths, depth, result, excluded, seen, ct);

                    return;
                }

                var bit = paths == BindingPaths.Body ? 0 : paths == BindingPaths.Model ? 1 : 2;
                if (seen[bit].TryGetValue(named, out var knownDepth) && knownDepth <= depth)
                    return;

                seen[bit][named] = depth;
                if (paths == BindingPaths.None)
                    excluded.Add(named.OriginalDefinition);
                else
                    result[named] = (result.TryGetValue(named, out var current) ? current : BindingPaths.None) | paths;

                if (depth >= MaxPropertyDepth)
                    return;

                for (var t = named; t != null && t.SpecialType != SpecialType.System_Object; t = t.BaseType)
                {
                    foreach (var property in t.GetMembers().OfType<IPropertySymbol>())
                    {
                        if (property.DeclaredAccessibility != Accessibility.Public || property.IsStatic || property.IsIndexer)
                            continue;

                        // [JsonIgnore] and [BindNever] are applied before descending: what is below such a member is not read.
                        var below = paths != BindingPaths.None && IsOutOfPath(property, paths) ? BindingPaths.None : paths;
                        VisitType(property.Type, below, depth + 1, result, excluded, seen, ct);
                    }
                }
            }

            // [JsonIgnore] (no condition, or Always) keeps a member out of a JSON body, [BindNever] out of model binding.
            private bool IsOutOfPath(IPropertySymbol property, BindingPaths path)
            {
                foreach (var attribute in property.GetAttributes())
                {
                    var attributeClass = attribute.AttributeClass;
                    if (path == BindingPaths.Model && IsOrDerivesFrom(attributeClass, _bindNever))
                        return true;

                    if (path == BindingPaths.Body
                        && (IsOrDerivesFrom(attributeClass, _jsonIgnoreSystem) || IsOrDerivesFrom(attributeClass, _jsonIgnoreNewtonsoft))
                        && IgnoresAlways(attribute))
                    {
                        return true;
                    }
                }

                return false;
            }

            private BindingPaths ParameterPaths(IParameterSymbol parameter, bool apiController)
            {
                var attributes = parameter.GetAttributes();
                if (HasAttribute(attributes, _fromBody))
                    return BindingPaths.Body;

                if (HasAttribute(attributes, _fromQuery) || HasAttribute(attributes, _fromForm) || HasAttribute(attributes, _modelBinder))
                    return BindingPaths.Model;

                if (HasAttribute(attributes, _fromRoute)
                    || HasAttribute(attributes, _fromHeader)
                    || HasAttribute(attributes, _fromServices)
                    || HasAttribute(attributes, _fromKeyedServices))
                {
                    return BindingPaths.None;
                }

                // No binding attribute: an [ApiController] reads a complex type from the body, other controllers bind the model.
                return apiController ? BindingPaths.Body : BindingPaths.Model;
            }

            private static bool HasAttribute(ImmutableArray<AttributeData> attributes, INamedTypeSymbol expected) =>
                expected != null && attributes.Any(a => IsOrDerivesFrom(a.AttributeClass, expected));

            private bool IsApiController(INamedTypeSymbol controller)
            {
                if (_apiController == null)
                    return false;

                for (var t = controller; t != null; t = t.BaseType)
                {
                    if (HasAttribute(t.GetAttributes(), _apiController))
                        return true;
                }

                return HasAttribute(_compilation.Assembly.GetAttributes(), _apiController);
            }

            private static IEnumerable<INamedTypeSymbol> TopLevelTypes(INamespaceSymbol ns, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                foreach (var type in ns.GetTypeMembers())
                    yield return type;

                foreach (var child in ns.GetNamespaceMembers())
                {
                    foreach (var type in TopLevelTypes(child, ct))
                        yield return type;
                }
            }

            // ------------------------------------------------------------------ reporting

            public void Report(CompilationAnalysisContext context)
            {
                var spanAttributeNames = new Dictionary<SyntaxTree, HashSet<string>>();
                var reportedMembers = new HashSet<IPropertySymbol>(SymbolEqualityComparer.Default);
                var reportedPairs = new HashSet<string>();

                // A stable order, so that the diagnostics come out the same on every run.
                var types = ComputeBindingPaths(context.CancellationToken)
                    .Where(e => IsInSource(e.Key) && (e.Key.TypeKind == TypeKind.Class || e.Key.TypeKind == TypeKind.Struct))
                    .OrderBy(e => e.Key.ToDisplayString(), StringComparer.Ordinal);

                foreach (var entry in types)
                {
                    context.CancellationToken.ThrowIfCancellationRequested();

                    var type = entry.Key;
                    var hierarchy = GetHierarchy(type);
                    var members = GetEffectiveMembers(hierarchy, entry.Value);

                    foreach (var property in members)
                    {
                        if (IsUnboundedCollection(property, hierarchy) && reportedMembers.Add(property.OriginalDefinition))
                            ReportMember(context, property, type, "item count");
                    }

                    ReportDateRanges(context, members, hierarchy, type, spanAttributeNames, reportedPairs);
                }
            }

            private bool IsInSource(INamedTypeSymbol type) =>
                SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, _compilation.Assembly)
                && type.Locations.Any(l => l.IsInSource);

            // The type and its base types written in this compilation, most derived first.
            private List<INamedTypeSymbol> GetHierarchy(INamedTypeSymbol type)
            {
                var result = new List<INamedTypeSymbol>();
                for (var t = type; t != null && IsInSource(t); t = t.BaseType)
                    result.Add(t);

                return result;
            }

            // Every property a client can set on the type, inherited ones included, once. An override replaces the property it
            // overrides. The base type's members come first, so that the diagnostics read in declaration order.
            private List<IPropertySymbol> GetEffectiveMembers(List<INamedTypeSymbol> hierarchy, BindingPaths paths)
            {
                var perType = new List<List<IPropertySymbol>>();
                var overridden = new HashSet<IPropertySymbol>(SymbolEqualityComparer.Default);
                foreach (var t in hierarchy)
                {
                    var list = new List<IPropertySymbol>();
                    foreach (var property in t.GetMembers().OfType<IPropertySymbol>())
                    {
                        if (overridden.Contains(property.OriginalDefinition) || !IsCheckedMember(property, paths))
                            continue;

                        list.Add(property);
                        for (var o = property.OverriddenProperty; o != null; o = o.OverriddenProperty)
                            overridden.Add(o.OriginalDefinition);
                    }

                    perType.Add(list);
                }

                perType.Reverse();
                return perType.SelectMany(l => l).ToList();
            }

            private void ReportDateRanges(
                CompilationAnalysisContext context,
                List<IPropertySymbol> members,
                List<INamedTypeSymbol> hierarchy,
                INamedTypeSymbol type,
                Dictionary<SyntaxTree, HashSet<string>> spanAttributeNames,
                HashSet<string> reportedPairs)
            {
                var dates = members.Where(m => IsDateType(m.Type)).ToList();
                foreach (var end in dates)
                {
                    foreach (var start in dates)
                    {
                        if (!IsDatePair(start.Name, end.Name))
                            continue;

                        var tree = end.Locations.First(l => l.IsInSource).SourceTree;
                        var names = GetSpanAttributeNames(context, tree, spanAttributeNames);
                        if (HasSpanAttribute(start, hierarchy, names)
                            || HasSpanAttribute(end, hierarchy, names)
                            || HasSpanFact(start, end, hierarchy))
                        {
                            continue;
                        }

                        var key = start.OriginalDefinition.ToDisplayString() + "|" + end.OriginalDefinition.ToDisplayString();
                        if (reportedPairs.Add(key))
                            ReportMember(context, end, type, "date span from '" + start.Name + "'");
                    }
                }
            }

            private static HashSet<string> GetSpanAttributeNames(
                CompilationAnalysisContext context,
                SyntaxTree tree,
                Dictionary<SyntaxTree, HashSet<string>> cache)
            {
                if (cache.TryGetValue(tree, out var names))
                    return names;

                // A malformed value is not fatal: the default names are used and the rule keeps reporting.
                RuleOptions.TryGetList(
                    context.Options,
                    tree,
                    RuleOptions.Keys.Ag0064MaxSpanAttributeNames,
                    RuleOptions.Defaults.Ag0064MaxSpanAttributeNames,
                    out var configured,
                    out _);
                names = new HashSet<string>(configured.Select(TrimAttributeSuffix), StringComparer.OrdinalIgnoreCase);
                cache[tree] = names;
                return names;
            }

            private static void ReportMember(CompilationAnalysisContext context, IPropertySymbol property, INamedTypeSymbol type, string missing)
            {
                var location = property.Locations.First(l => l.IsInSource);
                context.ReportDiagnostic(Diagnostic.Create(
                    Descriptor,
                    location,
                    _props.ToImmutableDictionary(),
                    property.Name,
                    type.Name,
                    missing));
            }

            // A public property a client can set, written in this compilation. A property is skipped only when every way the
            // type is read leaves it out: [JsonIgnore] (no condition, or Always) keeps it out of a JSON body, and [BindNever]
            // keeps it out of model binding.
            private bool IsCheckedMember(IPropertySymbol property, BindingPaths paths)
            {
                if (property.DeclaredAccessibility != Accessibility.Public
                    || property.IsStatic
                    || property.IsIndexer
                    || property.SetMethod == null
                    || property.SetMethod.DeclaredAccessibility != Accessibility.Public
                    || !property.Locations.Any(l => l.IsInSource))
                {
                    return false;
                }

                var readFromBody = (paths & BindingPaths.Body) != 0 && !IsOutOfPath(property, BindingPaths.Body);
                var readFromModel = (paths & BindingPaths.Model) != 0 && !IsOutOfPath(property, BindingPaths.Model);
                return readFromBody || readFromModel;
            }

            // [JsonIgnore] and [JsonIgnore(Condition = JsonIgnoreCondition.Always)]. Never, WhenWritingNull and WhenWritingDefault
            // still read the value from the body.
            private static bool IgnoresAlways(AttributeData attribute)
            {
                foreach (var argument in attribute.NamedArguments)
                {
                    if (argument.Key != "Condition" || !(argument.Value.Value is int condition) || condition != 1)
                        return false;
                }

                return true;
            }

            private bool IsUnboundedCollection(IPropertySymbol property, List<INamedTypeSymbol> hierarchy)
            {
                if (!IsCollectionType(property.Type))
                    return false;

                if (AttributesOf(property).Any(IsMaximumAttribute))
                    return false;

                for (var p = property; p != null; p = p.OverriddenProperty)
                {
                    var definition = p.OriginalDefinition;
                    if (_facts.Any(f => f.B == null
                        && SymbolEqualityComparer.Default.Equals(f.A, definition)
                        && IsInHierarchy(f.Type, hierarchy)))
                    {
                        return false;
                    }
                }

                return true;
            }

            private bool HasSpanFact(IPropertySymbol start, IPropertySymbol end, List<INamedTypeSymbol> hierarchy)
            {
                var a = start.OriginalDefinition;
                var b = end.OriginalDefinition;
                return _facts.Any(f => f.B != null
                    && SymbolEqualityComparer.Default.Equals(f.A, a)
                    && SymbolEqualityComparer.Default.Equals(f.B, b)
                    && IsInHierarchy(f.Type, hierarchy));
            }

            // A validator for a constructed type also validates the types that derive from it, never its siblings.
            private static bool IsInHierarchy(INamedTypeSymbol validated, List<INamedTypeSymbol> hierarchy) =>
                hierarchy.Any(t => SymbolEqualityComparer.Default.Equals(t, validated));

            // An attribute on either member, or on the type (or a base type) the pair is read from.
            private static bool HasSpanAttribute(IPropertySymbol property, List<INamedTypeSymbol> hierarchy, HashSet<string> names)
            {
                if (names.Count == 0)
                    return false;

                if (AttributesOf(property).Any(a => IsAttributeNamed(a, names)))
                    return true;

                return hierarchy.Any(t => t.GetAttributes().Any(a => IsAttributeNamed(a, names)));
            }

            private static bool IsAttributeNamed(AttributeData attribute, HashSet<string> names)
            {
                for (var c = attribute.AttributeClass; c != null; c = c.BaseType)
                {
                    if (names.Contains(TrimAttributeSuffix(c.Name)))
                        return true;
                }

                return false;
            }

            private static string TrimAttributeSuffix(string name)
            {
                const string suffix = "Attribute";
                return name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal)
                    ? name.Substring(0, name.Length - suffix.Length)
                    : name;
            }

            private static bool IsOrDerivesFrom(INamedTypeSymbol type, INamedTypeSymbol expected)
            {
                if (expected == null)
                    return false;

                for (var c = type; c != null; c = c.BaseType)
                {
                    if (SymbolEqualityComparer.Default.Equals(c, expected))
                        return true;
                }

                return false;
            }

            // [MaxLength(n)] and [Length(min, max)] with an explicit maximum. [MaxLength] alone means the storage maximum, and
            // [Range] validates a value, not the number of items.
            private bool IsMaximumAttribute(AttributeData attribute)
            {
                var arguments = attribute.ConstructorArguments;
                if (IsOrDerivesFrom(attribute.AttributeClass, _maxLength))
                    return arguments.Length >= 1 && IsNonNegativeInt(arguments[0]);

                if (IsOrDerivesFrom(attribute.AttributeClass, _length))
                    return arguments.Length >= 2 && IsNonNegativeInt(arguments[1]);

                return false;
            }

            private static bool IsNonNegativeInt(TypedConstant constant) =>
                constant.Kind == TypedConstantKind.Primitive && constant.Value is int value && value >= 0;

            // The attributes of a property, of the properties it overrides, and, for a positional record, of the primary
            // constructor parameter it is made from (MVC and DataAnnotations read those too).
            private static List<AttributeData> AttributesOf(IPropertySymbol property)
            {
                var result = new List<AttributeData>();
                for (var p = property; p != null; p = p.OverriddenProperty)
                {
                    result.AddRange(p.GetAttributes());

                    var reference = p.DeclaringSyntaxReferences.FirstOrDefault();
                    if (reference == null || !(reference.GetSyntax() is ParameterSyntax))
                        continue;

                    foreach (var constructor in p.ContainingType.InstanceConstructors)
                    {
                        foreach (var parameter in constructor.Parameters)
                        {
                            if (parameter.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == reference.SyntaxTree && r.Span == reference.Span))
                                result.AddRange(parameter.GetAttributes());
                        }
                    }
                }

                return result;
            }

            // An array or a type that enumerates, apart from strings, byte buffers and framework or JSON document types.
            private static bool IsCollectionType(ITypeSymbol type)
            {
                if (type is IArrayTypeSymbol array)
                    return array.ElementType.SpecialType != SpecialType.System_Byte;

                var named = type as INamedTypeSymbol;
                if (named == null || named.SpecialType == SpecialType.System_String || IsExcludedNamespace(named))
                    return false;

                var isEnumerable = named.SpecialType == SpecialType.System_Collections_IEnumerable;
                foreach (var @interface in named.AllInterfaces)
                {
                    if (@interface.SpecialType == SpecialType.System_Collections_IEnumerable)
                        isEnumerable = true;

                    if (@interface.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T
                        && @interface.TypeArguments[0].SpecialType == SpecialType.System_Byte)
                    {
                        return false;
                    }
                }

                return isEnumerable;
            }

            // Uploaded files, string values and JSON documents enumerate, but they are not lists of items a client sizes.
            private static bool IsExcludedNamespace(INamedTypeSymbol type)
            {
                var ns = type.ContainingNamespace?.ToDisplayString() ?? string.Empty;
                return ns == "Microsoft" || ns.StartsWith("Microsoft.", StringComparison.Ordinal)
                    || ns == "Newtonsoft.Json" || ns.StartsWith("Newtonsoft.Json.", StringComparison.Ordinal)
                    || ns == "System.Text.Json" || ns.StartsWith("System.Text.Json.", StringComparison.Ordinal);
            }

            private bool IsDateType(ITypeSymbol type)
            {
                if (type is INamedTypeSymbol nullable && nullable.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
                    type = nullable.TypeArguments[0];

                return type.SpecialType == SpecialType.System_DateTime
                    || SymbolEqualityComparer.Default.Equals(type, _dateTimeOffset)
                    || SymbolEqualityComparer.Default.Equals(type, _dateOnly);
            }

            // From/To, Start/End, StartDate/EndDate, FromDate/ToDate, CheckInFrom/CheckInTo, PeriodStart/PeriodEnd.
            private static bool IsDatePair(string startName, string endName)
            {
                return TryGetPairKey(startName, StartPrefixes, out var startKey)
                    && TryGetPairKey(endName, EndPrefixes, out var endKey)
                    && startKey == endKey;
            }

            private static bool TryGetPairKey(string name, string[] words, out string key)
            {
                foreach (var word in words)
                {
                    if (name == word)
                    {
                        key = string.Empty;
                        return true;
                    }

                    if (name.Length > word.Length && name.StartsWith(word, StringComparison.Ordinal) && char.IsUpper(name[word.Length]))
                    {
                        key = "prefix:" + name.Substring(word.Length);
                        return true;
                    }

                    if (name.Length > word.Length && name.EndsWith(word, StringComparison.Ordinal) && char.IsUpper(name[name.Length - word.Length]))
                    {
                        key = "suffix:" + name.Substring(0, name.Length - word.Length);
                        return true;
                    }
                }

                key = null;
                return false;
            }
        }
    }
}
