using System;
using System.Collections.Immutable;
using System.Linq;
using Agoda.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Agoda.Analyzers.AgodaCustom
{
    /// <summary>
    /// Reports <c>UseSwagger</c>, <c>UseSwaggerUI</c>, <c>MapSwagger</c> and <c>MapOpenApi</c> calls that are not inside an
    /// <c>if</c> (or conditional expression) whose condition proves the host is not running in Production.
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class AG0059SwaggerAndOpenApiOnlyBehindEnvironmentCheck : DiagnosticAnalyzer
    {
        public const string DIAGNOSTIC_ID = "AG0059";

        private static readonly LocalizableString Title = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0059Title),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString MessageFormat = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0059MessageFormat),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString Description = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0059Description),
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

        private static readonly ImmutableDictionary<string, string> Props = ImmutableDictionary<string, string>.Empty
            .Add(AnalyzerConstants.KEY_TECH_DEBT_IN_MINUTES, "15");

        private const string BuilderNamespace = "Microsoft.AspNetCore.Builder";
        private const string SwaggerAssembly = "Swashbuckle.AspNetCore.Swagger";
        private const string SwaggerUiAssembly = "Swashbuckle.AspNetCore.SwaggerUI";
        private const string OpenApiAssembly = "Microsoft.AspNetCore.OpenApi";
        private const string ProductionEnvironment = "Production";

        // The same rule as AspNetCoreSymbols: a framework type is one that is defined in a Microsoft.AspNetCore.* or
        // Microsoft.Extensions.* assembly carrying the Microsoft public key token.
        private static readonly string[] FrameworkAssemblyPrefixes = { "Microsoft.AspNetCore.", "Microsoft.Extensions." };
        private static readonly byte[] FrameworkPublicKeyToken = { 0xad, 0xb9, 0x79, 0x38, 0x29, 0xdd, 0xae, 0x60 };

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterSyntaxNodeAction(AnalyzeInvocation, SyntaxKind.InvocationExpression);
        }

        private static void AnalyzeInvocation(SyntaxNodeAnalysisContext context)
        {
            var invocation = (InvocationExpressionSyntax)context.Node;

            var name = GetSimpleName(invocation.Expression);
            if (name == null || !IsCandidateName(name.Identifier.ValueText))
                return;

            if (!(context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is IMethodSymbol method)
                || !IsSwaggerOrOpenApiMethod(method))
            {
                return;
            }

            if (IsBehindEnvironmentCheck(invocation, context.SemanticModel, context.CancellationToken))
                return;

            // Read last. A malformed value counts as the default (false), so the rule keeps reporting: the safe direction.
            if (RuleOptions.TryGetBool(
                    context.Options,
                    invocation.SyntaxTree,
                    RuleOptions.Keys.Ag0059AllowPublicSwagger,
                    RuleOptions.Defaults.Ag0059AllowPublicSwagger,
                    out var allowPublicSwagger,
                    out _)
                && allowPublicSwagger)
            {
                return;
            }

            context.ReportDiagnostic(Diagnostic.Create(Descriptor, name.GetLocation(), Props, name.Identifier.ValueText));
        }

        private static SimpleNameSyntax GetSimpleName(ExpressionSyntax expression)
        {
            switch (expression)
            {
                case SimpleNameSyntax simple:
                    return simple;
                case MemberAccessExpressionSyntax memberAccess:
                    return memberAccess.Name;
                case MemberBindingExpressionSyntax memberBinding:
                    return memberBinding.Name;
                default:
                    return null;
            }
        }

        private static bool IsCandidateName(string name)
        {
            return name == "UseSwagger" || name == "UseSwaggerUI" || name == "MapSwagger" || name == "MapOpenApi";
        }

        // ---------------------------------------------------------------- the registration calls

        /// <summary>
        /// The call binds to an extension method of the real Swashbuckle assemblies (matched by their exact assembly name)
        /// or of the framework's OpenApi assembly (matched by name and the Microsoft public key token), declared in the
        /// <c>Microsoft.AspNetCore.Builder</c> namespace, on a framework <c>IApplicationBuilder</c> or
        /// <c>IEndpointRouteBuilder</c>. A method with the same name in the analysed code, or in an assembly whose name only
        /// starts with the same words, is not reported.
        /// </summary>
        private static bool IsSwaggerOrOpenApiMethod(IMethodSymbol method)
        {
            var definition = (method.ReducedFrom ?? method).OriginalDefinition;
            if (!definition.IsExtensionMethod
                || definition.Parameters.Length == 0
                || !IsNamespace(definition.ContainingNamespace, BuilderNamespace))
            {
                return false;
            }

            var assembly = definition.ContainingAssembly;
            var receiver = definition.Parameters[0].Type;
            switch (definition.Name)
            {
                case "UseSwagger":
                    return assembly?.Name == SwaggerAssembly && IsFrameworkType(receiver, "IApplicationBuilder");
                case "MapSwagger":
                    return assembly?.Name == SwaggerAssembly && IsFrameworkType(receiver, "IEndpointRouteBuilder");
                case "UseSwaggerUI":
                    return assembly?.Name == SwaggerUiAssembly && IsFrameworkType(receiver, "IApplicationBuilder");
                case "MapOpenApi":
                    return assembly?.Name == OpenApiAssembly
                        && IsFrameworkAssembly(assembly)
                        && IsFrameworkType(receiver, "IEndpointRouteBuilder");
                default:
                    return false;
            }
        }

        private static bool IsFrameworkType(ITypeSymbol type, string name)
        {
            return type != null && type.Name == name && IsFrameworkAssembly(type.ContainingAssembly);
        }

        private static bool IsNamespace(INamespaceSymbol ns, string dottedName)
        {
            var parts = dottedName.Split('.');
            for (var i = parts.Length - 1; i >= 0; i--)
            {
                if (ns == null || ns.IsGlobalNamespace || ns.Name != parts[i])
                    return false;
                ns = ns.ContainingNamespace;
            }

            return ns == null || ns.IsGlobalNamespace;
        }

        private static bool IsFrameworkAssembly(IAssemblySymbol assembly)
        {
            var name = assembly?.Name;
            if (name == null)
                return false;

            foreach (var prefix in FrameworkAssemblyPrefixes)
            {
                if (name.StartsWith(prefix, StringComparison.Ordinal))
                    return HasFrameworkPublicKeyToken(assembly);
            }

            return false;
        }

        private static bool HasFrameworkPublicKeyToken(IAssemblySymbol assembly)
        {
            var token = assembly.Identity.PublicKeyToken;
            if (token.IsDefault || token.Length != FrameworkPublicKeyToken.Length)
                return false;

            for (var i = 0; i < token.Length; i++)
            {
                if (token[i] != FrameworkPublicKeyToken[i])
                    return false;
            }

            return true;
        }

        // ---------------------------------------------------------------- the environment guard

        /// <summary>
        /// Walks up from the call. Any enclosing <c>if</c> or conditional expression whose condition proves "not Production"
        /// for the branch the call is in counts as a guard. The walk crosses a lambda only when the lambda is passed directly
        /// as an argument of an invocation (a configure callback). It stops at a lambda or local function that is stored,
        /// returned or otherwise deferred, and at the enclosing member.
        /// </summary>
        private static bool IsBehindEnvironmentCheck(SyntaxNode call, SemanticModel model, System.Threading.CancellationToken token)
        {
            var child = call;
            for (var node = call.Parent; node != null; child = node, node = node.Parent)
            {
                switch (node)
                {
                    case IfStatementSyntax ifStatement:
                        if (child == ifStatement.Statement && ProvesNotProduction(ifStatement.Condition, true, model, token, call))
                            return true;
                        if (ifStatement.Else != null && child == ifStatement.Else && ProvesNotProduction(ifStatement.Condition, false, model, token, call))
                            return true;
                        break;

                    case ConditionalExpressionSyntax conditional:
                        if (child == conditional.WhenTrue && ProvesNotProduction(conditional.Condition, true, model, token, call))
                            return true;
                        if (child == conditional.WhenFalse && ProvesNotProduction(conditional.Condition, false, model, token, call))
                            return true;
                        break;

                    case SimpleLambdaExpressionSyntax _:
                    case ParenthesizedLambdaExpressionSyntax _:
                    case AnonymousMethodExpressionSyntax _:
                        if (!IsDirectInvocationArgument(node))
                            return false;
                        break;

                    case LocalFunctionStatementSyntax _:
                    case BaseMethodDeclarationSyntax _:
                    case AccessorDeclarationSyntax _:
                    case BaseTypeDeclarationSyntax _:
                        return false;
                }
            }

            return false;
        }

        private static bool IsDirectInvocationArgument(SyntaxNode lambda)
        {
            return lambda.Parent is ArgumentSyntax argument
                && argument.Parent is ArgumentListSyntax argumentList
                && argumentList.Parent is InvocationExpressionSyntax;
        }

        /// <summary>
        /// True when, if <paramref name="condition"/> evaluates to <paramref name="whenValue"/>, the host environment is
        /// known not to be Production. Negation, <c>&amp;&amp;</c> and <c>||</c> are followed by polarity. Anything that is
        /// not a recognised environment check proves nothing.
        /// </summary>
        private static bool ProvesNotProduction(ExpressionSyntax condition, bool whenValue, SemanticModel model, System.Threading.CancellationToken token, SyntaxNode call)
        {
            switch (condition)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    return ProvesNotProduction(parenthesized.Expression, whenValue, model, token, call);

                case PrefixUnaryExpressionSyntax prefix when prefix.IsKind(SyntaxKind.LogicalNotExpression):
                    return ProvesNotProduction(prefix.Operand, !whenValue, model, token, call);

                case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.LogicalAndExpression):
                    // a && b is true only when both are true; it is false when either is false.
                    return whenValue
                        ? ProvesNotProduction(binary.Left, true, model, token, call) || ProvesNotProduction(binary.Right, true, model, token, call)
                        : ProvesNotProduction(binary.Left, false, model, token, call) && ProvesNotProduction(binary.Right, false, model, token, call);

                case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.LogicalOrExpression):
                    // a || b is false only when both are false; it is true when either is true.
                    return whenValue
                        ? ProvesNotProduction(binary.Left, true, model, token, call) && ProvesNotProduction(binary.Right, true, model, token, call)
                        : ProvesNotProduction(binary.Left, false, model, token, call) || ProvesNotProduction(binary.Right, false, model, token, call);

                case InvocationExpressionSyntax invocation:
                    switch (ClassifyEnvironmentCheck(invocation, model, token, call))
                    {
                        case EnvironmentCheck.NotProductionWhenTrue:
                            return whenValue;
                        case EnvironmentCheck.NotProductionWhenFalse:
                            return !whenValue;
                        default:
                            return false;
                    }

                default:
                    return false;
            }
        }

        private enum EnvironmentCheck
        {
            Unknown,
            NotProductionWhenTrue,
            NotProductionWhenFalse,
        }

        private static EnvironmentCheck ClassifyEnvironmentCheck(InvocationExpressionSyntax invocation, SemanticModel model, System.Threading.CancellationToken token, SyntaxNode call)
        {
            var name = GetSimpleName(invocation.Expression)?.Identifier.ValueText;
            if (name != "IsDevelopment" && name != "IsStaging" && name != "IsProduction" && name != "IsEnvironment")
                return EnvironmentCheck.Unknown;

            if (!(model.GetSymbolInfo(invocation, token).Symbol is IMethodSymbol method) || !IsHostEnvironmentExtension(method))
                return EnvironmentCheck.Unknown;

            if (!EnvironmentBelongsToTheCall(invocation, method, call, model, token))
                return EnvironmentCheck.Unknown;

            switch (method.Name)
            {
                case "IsDevelopment":
                case "IsStaging":
                    return EnvironmentCheck.NotProductionWhenTrue;
                case "IsProduction":
                    return EnvironmentCheck.NotProductionWhenFalse;
                default:
                    return ClassifyEnvironmentName(invocation, method, model, token);
            }
        }

        /// <summary>
        /// When the environment is read from an application or builder (<c>x.Environment.IsDevelopment()</c>), the guard
        /// says something about <c>x</c> only. If the registration call is on another variable
        /// (<c>if (devApp.Environment.IsDevelopment()) prodApp.UseSwagger();</c>) it does not guard the call, even when the
        /// other variable is typed as <c>IApplicationBuilder</c>. A guard on an <c>IHostEnvironment</c> variable or parameter,
        /// on the builder whose <c>Build()</c> created that app, on a proven alias of that app, a receiver that is a lambda
        /// parameter, or one that cannot be resolved is accepted.
        /// </summary>
        private static bool EnvironmentBelongsToTheCall(InvocationExpressionSyntax check, IMethodSymbol method, SyntaxNode call, SemanticModel model, System.Threading.CancellationToken token)
        {
            var environment = GetCheckReceiver(check, method);
            while (environment is ParenthesizedExpressionSyntax parenthesized)
                environment = parenthesized.Expression;
            if (!(environment is MemberAccessExpressionSyntax access) || access.Name.Identifier.ValueText != "Environment")
                return true;

            var callReceiver = GetCallReceiver(call as InvocationExpressionSyntax, model, token);
            if (callReceiver == null)
                return true;

            var owner = RootChain(access.Expression, model, token, true, out _);
            var target = RootChain(callReceiver, model, token, true, out _);
            if (owner == null || target == null || owner.Count == 0 || target.Count == 0 || ChainsEqual(owner, target))
                return true;
            if (target[0] is IParameterSymbol parameter && parameter.ContainingSymbol is IMethodSymbol container
                && container.MethodKind == MethodKind.AnonymousFunction)
            {
                return true;
            }

            return CreatedBy(owner, target, model, token);
        }

        /// <summary>
        /// True when the call's app is <c>builder.Build()</c> and the guard is on that builder
        /// (<c>var app = builder.Build(); if (builder.Environment.IsDevelopment()) app.UseSwagger();</c>).
        /// A different type, such as <c>IApplicationBuilder</c>, is not enough on its own.
        /// </summary>
        private static bool CreatedBy(System.Collections.Generic.List<ISymbol> owner, System.Collections.Generic.List<ISymbol> target, SemanticModel model, System.Threading.CancellationToken token)
        {
            if (owner == null || target == null || target.Count != 1 || !(target[0] is ILocalSymbol local))
                return false;
            if (local.DeclaringSyntaxReferences.Length != 1
                || !(local.DeclaringSyntaxReferences[0].GetSyntax(token) is VariableDeclaratorSyntax declarator)
                || declarator.Initializer == null)
            {
                return false;
            }

            var value = declarator.Initializer.Value;
            while (value is ParenthesizedExpressionSyntax parenthesized)
                value = parenthesized.Expression;
            if (!(value is InvocationExpressionSyntax invocation) || !(invocation.Expression is MemberAccessExpressionSyntax access))
                return false;
            if (access.Name.Identifier.ValueText != "Build")
                return false;

            var builtFrom = RootChain(access.Expression, model, token, false, out _);
            return builtFrom != null && ChainsEqual(owner, builtFrom);
        }

        private static bool ChainsEqual(System.Collections.Generic.List<ISymbol> left, System.Collections.Generic.List<ISymbol> right)
        {
            if (left.Count != right.Count)
                return false;
            for (var i = 0; i < left.Count; i++)
            {
                if (!SymbolEqualityComparer.Default.Equals(left[i], right[i]))
                    return false;
            }

            return true;
        }

        private static ExpressionSyntax GetCheckReceiver(InvocationExpressionSyntax check, IMethodSymbol method)
        {
            if (method.ReducedFrom != null)
                return (check.Expression as MemberAccessExpressionSyntax)?.Expression;

            return method.Parameters.Length > 0 ? GetArgumentForParameter(check, method, method.Parameters[0].Name) : null;
        }

        private static ExpressionSyntax GetCallReceiver(InvocationExpressionSyntax call, SemanticModel model, System.Threading.CancellationToken token)
        {
            if (call == null)
                return null;

            // an extension method called as a static method (SwaggerBuilderExtensions.UseSwagger(app)): the receiver is the
            // argument bound to the first parameter, which may also be named
            if (model.GetSymbolInfo(call, token).Symbol is IMethodSymbol method
                && method.ReducedFrom == null
                && method.IsExtensionMethod
                && method.Parameters.Length > 0)
            {
                return GetArgumentForParameter(call, method, method.Parameters[0].Name);
            }

            if (call.Expression is MemberAccessExpressionSyntax access)
                return access.Expression;

            if (call.Expression is MemberBindingExpressionSyntax)
                return call.Ancestors().OfType<ConditionalAccessExpressionSyntax>().FirstOrDefault()?.Expression;

            return null;
        }

        /// <summary>
        /// The symbols an expression is read through, from the root variable to the last member
        /// (<c>devHost.App</c> is [devHost, App]). Fluent calls at the top are followed
        /// (<c>app.UseRouting().UseSwagger()</c> starts from <c>app</c>). A static member ends the chain. Null when any part
        /// cannot be resolved; <paramref name="type"/> is the type of the outermost expression.
        /// </summary>
        private static System.Collections.Generic.List<ISymbol> RootChain(ExpressionSyntax expression, SemanticModel model, System.Threading.CancellationToken token, bool followCalls, out ITypeSymbol type)
        {
            type = null;
            while (true)
            {
                if (expression is ParenthesizedExpressionSyntax parenthesized)
                {
                    expression = parenthesized.Expression;
                    continue;
                }

                if (followCalls && expression is InvocationExpressionSyntax invocation && invocation.Expression is MemberAccessExpressionSyntax inner)
                {
                    expression = inner.Expression;
                    continue;
                }

                break;
            }

            switch (expression)
            {
                case ThisExpressionSyntax _:
                    type = model.GetTypeInfo(expression, token).Type;
                    return new System.Collections.Generic.List<ISymbol>();

                case IdentifierNameSyntax _:
                case MemberAccessExpressionSyntax _:
                    var symbol = model.GetSymbolInfo(expression, token).Symbol;
                    if (!(symbol is ILocalSymbol || symbol is IParameterSymbol || symbol is IFieldSymbol || symbol is IPropertySymbol))
                        return null;

                    type = model.GetTypeInfo(expression, token).Type;
                    if (symbol is ILocalSymbol local && TryGetAliasInitializer(local, model, token, out var initializer, out var reassigned))
                    {
                        // a reassigned alias cannot be resolved: the caller then assumes the same application
                        return reassigned ? null : RootChain(initializer, model, token, false, out _);
                    }

                    if (!(expression is MemberAccessExpressionSyntax access) || symbol.IsStatic)
                        return new System.Collections.Generic.List<ISymbol> { symbol };

                    var parent = RootChain(access.Expression, model, token, false, out _);
                    if (parent == null)
                        return null;

                    parent.Add(symbol);
                    return parent;

                default:
                    return null;
            }
        }

        /// <summary>
        /// True when <paramref name="local"/> is declared with an initializer that is a plain variable or member access
        /// (<c>var alias = host;</c>). <paramref name="reassigned"/> says whether the local is assigned again, or passed by
        /// reference, anywhere in the enclosing member or file.
        /// </summary>
        private static bool TryGetAliasInitializer(ILocalSymbol local, SemanticModel model, System.Threading.CancellationToken token, out ExpressionSyntax initializer, out bool reassigned)
        {
            initializer = null;
            reassigned = false;
            if (local.DeclaringSyntaxReferences.Length != 1
                || !(local.DeclaringSyntaxReferences[0].GetSyntax(token) is VariableDeclaratorSyntax declarator)
                || declarator.SyntaxTree != model.SyntaxTree)
            {
                return false;
            }

            var value = declarator.Initializer?.Value;
            while (value is ParenthesizedExpressionSyntax parenthesized)
                value = parenthesized.Expression;
            if (!(value is IdentifierNameSyntax) && !(value is MemberAccessExpressionSyntax))
                return false;

            initializer = value;
            var container = declarator.Ancestors().FirstOrDefault(n => n is BaseMethodDeclarationSyntax || n is AccessorDeclarationSyntax || n is CompilationUnitSyntax);
            foreach (var node in (container ?? declarator.SyntaxTree.GetRoot(token)).DescendantNodes())
            {
                if (IsWriteTo(node, local, model, token))
                {
                    reassigned = true;
                    break;
                }
            }

            return true;
        }

        private static bool IsWriteTo(SyntaxNode node, ILocalSymbol local, SemanticModel model, System.Threading.CancellationToken token)
        {
            ExpressionSyntax target = null;
            switch (node)
            {
                case AssignmentExpressionSyntax assignment:
                    target = assignment.Left;
                    break;
                case PrefixUnaryExpressionSyntax prefix when prefix.IsKind(SyntaxKind.PreIncrementExpression) || prefix.IsKind(SyntaxKind.PreDecrementExpression):
                    target = prefix.Operand;
                    break;
                case PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.PostIncrementExpression) || postfix.IsKind(SyntaxKind.PostDecrementExpression):
                    target = postfix.Operand;
                    break;
                case ArgumentSyntax argument when argument.RefKindKeyword.IsKind(SyntaxKind.RefKeyword) || argument.RefKindKeyword.IsKind(SyntaxKind.OutKeyword):
                    target = argument.Expression;
                    break;
            }

            if (target == null)
                return false;

            // a deconstruction target such as (a, b) = pair has several variables
            return target.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(
                name => name.Identifier.ValueText == local.Name
                    && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name, token).Symbol, local));
        }

        /// <summary>
        /// <c>IsEnvironment(name)</c>: the argument is bound to the <c>environmentName</c> parameter, so the static call
        /// form (where the first syntax argument is the host environment) and named arguments are read correctly.
        /// The name must be a compile-time constant or one of the framework's own environment name fields. Any other
        /// value (a variable, a method result) is unproven.
        /// </summary>
        private static EnvironmentCheck ClassifyEnvironmentName(InvocationExpressionSyntax invocation, IMethodSymbol method, SemanticModel model, System.Threading.CancellationToken token)
        {
            var argument = GetEnvironmentNameArgument(invocation, method);
            if (argument == null)
                return EnvironmentCheck.Unknown;

            string value = null;
            var constant = model.GetConstantValue(argument, token);
            if (constant.HasValue)
                value = constant.Value as string;
            else if (model.GetSymbolInfo(argument, token).Symbol is IFieldSymbol field && IsFrameworkEnvironmentNameField(field))
                value = field.Name;

            if (string.IsNullOrWhiteSpace(value))
                return EnvironmentCheck.Unknown;

            return string.Equals(value, ProductionEnvironment, StringComparison.OrdinalIgnoreCase)
                ? EnvironmentCheck.NotProductionWhenFalse
                : EnvironmentCheck.NotProductionWhenTrue;
        }

        private static ExpressionSyntax GetEnvironmentNameArgument(InvocationExpressionSyntax invocation, IMethodSymbol method)
        {
            return GetArgumentForParameter(invocation, method, "environmentName");
        }

        private static ExpressionSyntax GetArgumentForParameter(InvocationExpressionSyntax invocation, IMethodSymbol method, string parameterName)
        {
            var arguments = invocation.ArgumentList.Arguments;
            for (var i = 0; i < arguments.Count; i++)
            {
                var argument = arguments[i];
                IParameterSymbol parameter;
                if (argument.NameColon != null)
                {
                    var namedParameter = argument.NameColon.Name.Identifier.ValueText;
                    parameter = method.Parameters.FirstOrDefault(p => p.Name == namedParameter);
                }
                else
                {
                    parameter = i < method.Parameters.Length ? method.Parameters[i] : null;
                }

                if (parameter != null && parameter.Name == parameterName)
                    return argument.Expression;
            }

            return null;
        }

        /// <summary>
        /// The environment check is one of the framework's host-environment extension methods (for example
        /// <c>HostEnvironmentEnvExtensions.IsDevelopment</c>), not a method with the same name in the analysed code.
        /// </summary>
        private static bool IsHostEnvironmentExtension(IMethodSymbol method)
        {
            var definition = (method.ReducedFrom ?? method).OriginalDefinition;
            return definition.IsExtensionMethod
                && IsFrameworkAssembly(definition.ContainingAssembly)
                && (IsNamespace(definition.ContainingNamespace, "Microsoft.Extensions.Hosting")
                    || IsNamespace(definition.ContainingNamespace, "Microsoft.AspNetCore.Hosting"));
        }

        /// <summary>
        /// <c>Environments.Development</c> (<c>Microsoft.Extensions.Hosting</c>) and <c>EnvironmentName.Development</c>
        /// (<c>Microsoft.AspNetCore.Hosting</c>) hold the environment names as fields.
        /// </summary>
        private static bool IsFrameworkEnvironmentNameField(IFieldSymbol field)
        {
            var type = field.ContainingType;
            if (type == null || !IsFrameworkAssembly(type.ContainingAssembly))
                return false;

            if (field.Name != "Development" && field.Name != "Staging" && field.Name != "Production")
                return false;

            return (type.Name == "Environments" && IsNamespace(type.ContainingNamespace, "Microsoft.Extensions.Hosting"))
                || (type.Name == "EnvironmentName" && IsNamespace(type.ContainingNamespace, "Microsoft.AspNetCore.Hosting"));
        }
    }
}
