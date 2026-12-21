using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Agoda.Analyzers.AgodaCustom
{
    /// <summary>
    /// Reports <c>AddSwaggerGen</c> when its options never call <c>AddSecurityDefinition</c> while the same compilation
    /// registers JWT bearer authentication.
    /// </summary>
    /// <remarks>
    /// The check runs when the compilation ends, because the bearer registration and the Swagger registration usually
    /// sit in different files. Symbols are matched through the semantic model, including the assembly that defines them:
    /// Swashbuckle by assembly name, the ASP.NET Core authentication types by assembly name prefix plus the Microsoft
    /// public key token. Types with the same names declared in the analysed source never count.
    /// </remarks>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class AG0060SwaggerGenShouldDeclareSecurityDefinitionWhenBearerAuthIsUsed : DiagnosticAnalyzer
    {
        public const string DIAGNOSTIC_ID = "AG0060";

        private static readonly LocalizableString Title = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0060Title),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString MessageFormat = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0060MessageFormat),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString Description = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0060Description),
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
            { AnalyzerConstants.KEY_TECH_DEBT_IN_MINUTES, "15" }
        };

        // The framework assemblies carry the Microsoft public key token. A private copy of the check in AspNetCoreSymbols,
        // which keeps its own private.
        private static readonly string[] FrameworkAssemblyPrefixes = { "Microsoft.AspNetCore.", "Microsoft.Extensions." };
        private static readonly byte[] FrameworkPublicKeyToken = { 0xad, 0xb9, 0x79, 0x38, 0x29, 0xdd, 0xae, 0x60 };

        private const string SwashbuckleAssemblyPrefix = "Swashbuckle.AspNetCore";
        private const string BearerScheme = "Bearer";
        private const int MaxHelperDepth = 4;

        private static readonly string[] DefaultSchemeProperties =
        {
            "DefaultScheme",
            "DefaultAuthenticateScheme",
            "DefaultChallengeScheme",
        };

        private static readonly string[] OptionsConfiguratorInterfaces =
        {
            "IConfigureOptions",
            "IConfigureNamedOptions",
            "IPostConfigureOptions",
        };

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(AnalyzeCompilationStart);
        }

        private static void AnalyzeCompilationStart(CompilationStartAnalysisContext context)
        {
            // Nothing to report in a compilation that cannot call AddSwaggerGen.
            if (!context.Compilation.ReferencedAssemblyNames.Any(name =>
                    name.Name.StartsWith(SwashbuckleAssemblyPrefix, StringComparison.Ordinal)))
            {
                return;
            }

            var state = new CompilationState();
            context.RegisterSyntaxNodeAction(nodeContext => AnalyzeInvocation(nodeContext, state), SyntaxKind.InvocationExpression);
            context.RegisterSymbolAction(symbolContext => AnalyzeNamedType(symbolContext, state), SymbolKind.NamedType);
            context.RegisterCompilationEndAction(endContext => ReportCandidates(endContext, state));
        }

        private sealed class CompilationState
        {
            /// <summary>AddSwaggerGen calls whose options declare no security definition.</summary>
            public readonly ConcurrentBag<Location> Candidates = new ConcurrentBag<Location>();

            public volatile bool BearerRegistered;

            /// <summary>A definition is added outside AddSwaggerGen, for example through ConfigureSwaggerGen.</summary>
            public volatile bool DefinitionConfiguredElsewhere;
        }

        private static void ReportCandidates(CompilationAnalysisContext context, CompilationState state)
        {
            if (!state.BearerRegistered || state.DefinitionConfiguredElsewhere)
                return;

            foreach (var location in state.Candidates)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    Descriptor,
                    location,
                    properties: _props.ToImmutableDictionary()));
            }
        }

        private static void AnalyzeInvocation(SyntaxNodeAnalysisContext context, CompilationState state)
        {
            var invocation = (InvocationExpressionSyntax)context.Node;
            var name = GetInvokedName(invocation.Expression);
            if (name == null)
                return;

            switch (name.Identifier.ValueText)
            {
                case "AddSwaggerGen":
                case "AddJwtBearer":
                case "AddAuthentication":
                case "ConfigureSwaggerGen":
                case "Configure":
                case "PostConfigure":
                case "ConfigureAll":
                case "PostConfigureAll":
                    break;
                default:
                    return;
            }

            var operation = context.SemanticModel.GetOperation(invocation, context.CancellationToken) as IInvocationOperation;
            if (operation == null)
                return;

            var method = operation.TargetMethod.ReducedFrom ?? operation.TargetMethod;
            var inspector = new OptionsInspector(context.Compilation, context.CancellationToken);

            if (IsAddSwaggerGen(method))
            {
                if (LacksSecurityDefinition(operation, inspector))
                    state.Candidates.Add(name.Identifier.GetLocation());
            }
            else if (IsAddJwtBearer(method))
            {
                state.BearerRegistered = true;
            }
            else if (IsAddAuthentication(method))
            {
                if (SelectsBearerScheme(operation))
                    state.BearerRegistered = true;
            }
            else if (IsOptionsConfiguration(method))
            {
                // services.ConfigureSwaggerGen(o => o.AddSecurityDefinition(...)) and services.Configure<SwaggerGenOptions>(...).
                // A named-options overload configures another options instance than the one AddSwaggerGen uses, unless
                // the name is the default one: "", Options.DefaultName or null.
                if (operation.Arguments.Any(a => a.Parameter != null
                                                 && a.Parameter.Type.SpecialType == SpecialType.System_String
                                                 && !IsDefaultOptionsName(a.Value))
                    || !IsBuilderOfDefaultOptions(operation, method))
                {
                    return;
                }

                foreach (var argument in operation.Arguments)
                {
                    if (inspector.InspectDelegateArgument(argument.Value) == InspectionResult.Quiet)
                        state.DefinitionConfiguredElsewhere = true;
                }
            }
        }

        private static void AnalyzeNamedType(SymbolAnalysisContext context, CompilationState state)
        {
            var type = (INamedTypeSymbol)context.Symbol;
            if (type.TypeKind != TypeKind.Class && type.TypeKind != TypeKind.Struct)
                return;

            OptionsInspector inspector = null;
            foreach (var @interface in type.AllInterfaces)
            {
                if (!IsSwaggerGenOptionsConfigurator(@interface))
                    continue;

                foreach (var interfaceMethod in @interface.GetMembers().OfType<IMethodSymbol>())
                {
                    var implementation = type.FindImplementationForInterfaceMember(interfaceMethod) as IMethodSymbol;
                    var optionsParameter = implementation?.Parameters.FirstOrDefault(p => IsSwaggerGenOptions(p.Type));
                    if (optionsParameter == null)
                        continue;

                    inspector = inspector ?? new OptionsInspector(context.Compilation, context.CancellationToken);
                    if (inspector.InspectMethod(implementation, optionsParameter) == InspectionResult.Quiet)
                        state.DefinitionConfiguredElsewhere = true;
                }
            }
        }

        // ---------------------------------------------------------------- AddSwaggerGen

        private static bool LacksSecurityDefinition(IInvocationOperation addSwaggerGen, OptionsInspector inspector)
        {
            var callback = addSwaggerGen.Arguments.FirstOrDefault(a => a.Parameter?.Type?.TypeKind == TypeKind.Delegate);
            if (callback == null || callback.ArgumentKind == ArgumentKind.DefaultValue || IsNullConstant(callback.Value))
                return true;

            return inspector.InspectDelegateArgument(callback.Value) == InspectionResult.NoDefinition;
        }

        // ---------------------------------------------------------------- bearer authentication

        private static bool SelectsBearerScheme(IInvocationOperation addAuthentication)
        {
            foreach (var argument in addAuthentication.Arguments)
            {
                var value = Unwrap(argument.Value);
                if (IsBearerConstant(value))
                    return true;

                var function = (value as IDelegateCreationOperation)?.Target as IAnonymousFunctionOperation;
                if (function != null && function.Symbol.Parameters.Length == 1
                    && AssignsBearerDefaultScheme(function, function.Symbol.Parameters[0]))
                {
                    return true;
                }
            }

            return false;
        }

        // options.DefaultScheme = "Bearer", where options is the parameter of the callback itself.
        private static bool AssignsBearerDefaultScheme(IAnonymousFunctionOperation function, IParameterSymbol options)
        {
            foreach (var operation in function.DescendantsAndSelf())
            {
                var assignment = operation as ISimpleAssignmentOperation;
                var property = (assignment?.Target as IPropertyReferenceOperation);
                if (property == null
                    || Array.IndexOf(DefaultSchemeProperties, property.Property.Name) < 0
                    || property.Property.ContainingType?.Name != "AuthenticationOptions"
                    || !IsFrameworkAssembly(property.Property.ContainingAssembly))
                {
                    continue;
                }

                var receiver = Unwrap(property.Instance) as IParameterReferenceOperation;
                if (receiver != null
                    && SymbolEqualityComparer.Default.Equals(receiver.Parameter, options)
                    && IsBearerConstant(Unwrap(assignment.Value)))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsBearerConstant(IOperation operation) =>
            operation != null
            && operation.ConstantValue.HasValue
            && string.Equals(operation.ConstantValue.Value as string, BearerScheme, StringComparison.Ordinal);

        // ---------------------------------------------------------------- symbol identity

        private static SimpleNameSyntax GetInvokedName(ExpressionSyntax expression)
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

        private static bool IsAddSwaggerGen(IMethodSymbol method) =>
            method.Name == "AddSwaggerGen"
            && IsSwashbuckleAssembly(method.ContainingAssembly)
            && method.IsExtensionMethod;

        private static bool IsAddSecurityDefinition(IMethodSymbol method) =>
            method.Name == "AddSecurityDefinition"
            && IsSwashbuckleAssembly(method.ContainingAssembly)
            && method.Parameters.Length > 0
            && IsSwaggerGenOptions(method.Parameters[0].Type);

        private static bool IsAddJwtBearer(IMethodSymbol method) =>
            method.Name == "AddJwtBearer"
            && method.ContainingType?.Name == "JwtBearerExtensions"
            && IsFrameworkAssembly(method.ContainingAssembly);

        private static bool IsAddAuthentication(IMethodSymbol method) =>
            method.Name == "AddAuthentication"
            && method.ContainingType?.Name == "AuthenticationServiceCollectionExtensions"
            && IsFrameworkAssembly(method.ContainingAssembly);

        private static bool IsOptionsConfiguration(IMethodSymbol method)
        {
            switch (method.Name)
            {
                case "ConfigureSwaggerGen":
                    return IsSwashbuckleAssembly(method.ContainingAssembly);
                case "Configure":
                case "PostConfigure":
                case "ConfigureAll":
                case "PostConfigureAll":
                    return IsFrameworkAssembly(method.ContainingAssembly);
                default:
                    return false;
            }
        }

        // services.AddOptions<T>(name).Configure(...): the name is read from the AddOptions call at the start of the chain.
        // A builder that does not come from an AddOptions call in the same expression has a name that cannot be resolved.
        private static bool IsBuilderOfDefaultOptions(IInvocationOperation configure, IMethodSymbol method)
        {
            if (method.ContainingType?.Name != "OptionsBuilder")
                return true;

            var receiver = Unwrap(configure.Instance);
            while (receiver is IInvocationOperation call)
            {
                if (call.TargetMethod.Name == "AddOptions")
                {
                    return call.Arguments.All(a => a.Parameter == null
                                                   || a.Parameter.Type.SpecialType != SpecialType.System_String
                                                   || IsDefaultOptionsName(a.Value));
                }

                receiver = Unwrap(call.Instance);
            }

            return false;
        }

        private static bool IsDefaultOptionsName(IOperation name)
        {
            var value = Unwrap(name);
            if (value == null)
                return false;

            if (value.ConstantValue.HasValue)
            {
                var text = value.ConstantValue.Value as string;
                return value.ConstantValue.Value == null || text == string.Empty;
            }

            var field = value as IFieldReferenceOperation;
            return field != null
                && field.Field.Name == "DefaultName"
                && field.Field.ContainingType?.Name == "Options"
                && IsFrameworkAssembly(field.Field.ContainingAssembly);
        }

        private static bool IsSwaggerGenOptionsConfigurator(INamedTypeSymbol @interface) =>
            @interface.IsGenericType
            && @interface.TypeArguments.Length == 1
            && IsSwaggerGenOptions(@interface.TypeArguments[0])
            && Array.IndexOf(OptionsConfiguratorInterfaces, @interface.Name) >= 0
            && IsFrameworkAssembly(@interface.ContainingAssembly);

        private static bool IsSwaggerGenOptions(ITypeSymbol type) =>
            type != null
            && type.Name == "SwaggerGenOptions"
            && IsSwashbuckleAssembly(type.ContainingAssembly);

        private static bool IsSwashbuckleAssembly(IAssemblySymbol assembly) =>
            assembly != null && assembly.Name.StartsWith(SwashbuckleAssemblyPrefix, StringComparison.Ordinal);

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

        // ---------------------------------------------------------------- operations

        private static IOperation Unwrap(IOperation operation)
        {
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

        private static bool IsNullConstant(IOperation operation)
        {
            var unwrapped = Unwrap(operation);
            return (operation != null && operation.ConstantValue.HasValue && operation.ConstantValue.Value == null)
                || (unwrapped != null && unwrapped.ConstantValue.HasValue && unwrapped.ConstantValue.Value == null)
                || unwrapped is IDefaultValueOperation;
        }

        private enum InspectionResult
        {
            /// <summary>The options are followed to the end and no security definition is added.</summary>
            NoDefinition,

            /// <summary>A definition is added, or the options go somewhere the analyzer cannot follow.</summary>
            Quiet,

            /// <summary>A definition was seen. Scanning continues, so a later <c>Clear()</c> can remove it.</summary>
            Defined,

            /// <summary><c>SecuritySchemes.Clear()</c> removed every definition seen so far.</summary>
            Cleared,
        }

        /// <summary>
        /// Follows an options parameter through a callback and through the source methods it is passed to. A definition
        /// only counts when <c>AddSecurityDefinition</c> is called on the parameter itself (or a local copy of it): a
        /// call on an unrelated <c>SwaggerGenOptions</c> instance does not. Anything that cannot be followed keeps the
        /// rule quiet, so it never reports a callback it did not read: a delegate variable, a method without a body,
        /// options that are stored or returned, and helpers nested more than three levels deep (<see cref="MaxHelperDepth"/>). Methods in
        /// referenced assemblies are not followed and do not count as a definition.
        /// </summary>
        private sealed class OptionsInspector
        {
            private readonly Compilation _compilation;
            private readonly CancellationToken _cancellationToken;
            // Methods already read, per options parameter: the same helper can receive the options as another parameter.
            private readonly Dictionary<IMethodSymbol, HashSet<int>> _visited =
                new Dictionary<IMethodSymbol, HashSet<int>>(SymbolEqualityComparer.Default);

            public OptionsInspector(Compilation compilation, CancellationToken cancellationToken)
            {
                _compilation = compilation;
                _cancellationToken = cancellationToken;
            }

            /// <summary>An argument that should be an <c>Action&lt;SwaggerGenOptions&gt;</c>: a lambda or a method group.</summary>
            public InspectionResult InspectDelegateArgument(IOperation argumentValue)
            {
                var creation = Unwrap(argumentValue) as IDelegateCreationOperation;
                if (creation == null)
                {
                    // A delegate variable, a call result, a field: the callback cannot be read.
                    return TakesSwaggerGenOptions(argumentValue?.Type) ? InspectionResult.Quiet : InspectionResult.NoDefinition;
                }

                var function = creation.Target as IAnonymousFunctionOperation;
                if (function != null)
                {
                    var optionsParameter = function.Symbol.Parameters.FirstOrDefault(p => IsSwaggerGenOptions(p.Type));
                    return optionsParameter == null
                        ? InspectionResult.NoDefinition
                        : Inspect(function, optionsParameter, 1);
                }

                var methodReference = creation.Target as IMethodReferenceOperation;
                if (methodReference != null)
                {
                    var method = (methodReference.Method.ReducedFrom ?? methodReference.Method).OriginalDefinition;
                    var optionsParameter = method.Parameters.FirstOrDefault(p => IsSwaggerGenOptions(p.Type));
                    if (optionsParameter == null)
                        return InspectionResult.NoDefinition;

                    return InspectMethod(method, optionsParameter);
                }

                return InspectionResult.Quiet;
            }

            public InspectionResult InspectMethod(IMethodSymbol method, IParameterSymbol optionsParameter)
            {
                var definition = method.OriginalDefinition;
                if (definition.DeclaringSyntaxReferences.Length == 0)
                    return InspectionResult.NoDefinition; // referenced assembly

                if (!MarkVisited(definition, optionsParameter.Ordinal))
                    return InspectionResult.NoDefinition;

                var body = GetBody(definition);
                if (body == null)
                    return InspectionResult.Quiet; // abstract, partial or extern: no body to read

                var parameter = definition.Parameters[optionsParameter.Ordinal];
                return Inspect(body, parameter, 1);
            }

            private bool MarkVisited(IMethodSymbol definition, int parameterOrdinal)
            {
                HashSet<int> ordinals;
                if (!_visited.TryGetValue(definition, out ordinals))
                {
                    ordinals = new HashSet<int>();
                    _visited.Add(definition, ordinals);
                }

                return ordinals.Add(parameterOrdinal);
            }

            private InspectionResult Inspect(IOperation root, IParameterSymbol optionsParameter, int depth)
            {
                var tracked = new HashSet<ISymbol>(SymbolEqualityComparer.Default) { optionsParameter };
                var defined = false;

                foreach (var operation in root.DescendantsAndSelf())
                {
                    switch (operation)
                    {
                        case IVariableDeclaratorOperation declarator
                            when declarator.Initializer != null && IsTracked(declarator.Initializer.Value, tracked):
                            tracked.Add(declarator.Symbol);
                            break;

                        case ISimpleAssignmentOperation assignment when IsTracked(assignment.Value, tracked):
                            var local = Unwrap(assignment.Target) as ILocalReferenceOperation;
                            if (local == null)
                                return InspectionResult.Quiet; // stored in a field, property or element
                            tracked.Add(local.Local);
                            break;

                        case IReturnOperation returned when IsTracked(returned.ReturnedValue, tracked):
                            return InspectionResult.Quiet;

                        case ISimpleAssignmentOperation schemeAssignment
                            when IsSecuritySchemesIndexer(schemeAssignment.Target, tracked):
                            // options.SwaggerGeneratorOptions.SecuritySchemes["name"] = scheme is a definition too.
                            defined = true;
                            break;

                        case ISimpleAssignmentOperation dictionaryAssignment
                            when IsTrackedSecuritySchemes(dictionaryAssignment.Target, tracked)
                                 && !IsEmptyNewDictionary(dictionaryAssignment.Value):
                            // options.SwaggerGeneratorOptions.SecuritySchemes = new Dictionary<...> { ["name"] = scheme }.
                            // An empty new dictionary adds nothing; any other value cannot be read and keeps the rule quiet.
                            return InspectionResult.Quiet;

                        case IInvocationOperation invocation:
                            switch (InspectInvocation(invocation, tracked, depth))
                            {
                                case InspectionResult.Defined:
                                    defined = true;
                                    break;
                                case InspectionResult.Cleared:
                                    defined = false;
                                    break;
                                case InspectionResult.Quiet:
                                    return InspectionResult.Quiet;
                            }

                            break;
                    }
                }

                return defined ? InspectionResult.Quiet : InspectionResult.NoDefinition;
            }

            private InspectionResult InspectInvocation(IInvocationOperation invocation, HashSet<ISymbol> tracked, int depth)
            {
                var method = invocation.TargetMethod.ReducedFrom ?? invocation.TargetMethod;

                // options.SwaggerGeneratorOptions.SecuritySchemes.Add("name", scheme). A later Clear() removes it again.
                var schemes = invocation.Instance ?? invocation.Arguments.FirstOrDefault(a => a.Parameter != null && a.Parameter.Ordinal == 0)?.Value;
                if (IsTrackedSecuritySchemes(schemes, tracked))
                {
                    if (IsDictionaryAddition(method))
                        return InspectionResult.Defined;
                    if (IsDictionaryClear(method))
                        return InspectionResult.Cleared;
                }

                if (IsAddSecurityDefinition(method))
                {
                    var receiver = invocation.Arguments.FirstOrDefault(a => a.Parameter != null && a.Parameter.Ordinal == 0);
                    return receiver != null && IsTracked(receiver.Value, tracked)
                        ? InspectionResult.Defined
                        : InspectionResult.NoDefinition;
                }

                foreach (var argument in invocation.Arguments)
                {
                    if (argument.Parameter == null || !IsTracked(argument.Value, tracked))
                        continue;

                    if (method.MethodKind == MethodKind.DelegateInvoke)
                        return InspectionResult.Quiet; // helper(options) through a delegate variable

                    var definition = method.OriginalDefinition;
                    if (definition.DeclaringSyntaxReferences.Length == 0)
                        continue; // a method in a referenced assembly does not count

                    if (depth >= MaxHelperDepth)
                        return InspectionResult.Quiet;

                    if (!MarkVisited(definition, argument.Parameter.Ordinal))
                        continue;

                    var body = GetBody(definition);
                    if (body == null)
                        return InspectionResult.Quiet;

                    var parameter = definition.Parameters[argument.Parameter.Ordinal];
                    if (Inspect(body, parameter, depth + 1) == InspectionResult.Quiet)
                        return InspectionResult.Quiet;
                }

                return InspectionResult.NoDefinition;
            }

            private static readonly string[] CollectionTypeNames = { "IDictionary", "Dictionary", "ICollection", "CollectionExtensions" };
            private static readonly string[] CoreLibraryNames = { "System.Private.CoreLib", "System.Collections", "System.Runtime", "mscorlib", "netstandard" };

            // Add and TryAdd of the BCL dictionary types and CollectionExtensions.TryAdd. A method of the same name
            // declared in the analysed source or in another library does not count.
            private static bool IsDictionaryClear(IMethodSymbol method) =>
                method.Name == "Clear"
                && method.Parameters.Length == 0
                && IsDictionaryType(method.ContainingType);

            private static bool IsDictionaryAddition(IMethodSymbol method)
            {
                var type = method.ContainingType;
                return (method.Name == "Add" || method.Name == "TryAdd")
                    && IsDictionaryType(type)
                    && method.ContainingAssembly != null
                    && Array.IndexOf(CoreLibraryNames, method.ContainingAssembly.Name) >= 0;
            }

            private static bool IsDictionaryType(INamedTypeSymbol type) =>
                type != null
                && Array.IndexOf(CollectionTypeNames, type.Name) >= 0
                && type.ContainingNamespace?.ToDisplayString() == "System.Collections.Generic";

            // new Dictionary<,>(), (comparer), (capacity) and (capacity, comparer) without entries, matched by the bound constructor.
            // Copy constructors and any other value cannot be judged and keep the rule quiet.
            private static bool IsEmptyNewDictionary(IOperation value)
            {
                var creation = Unwrap(value) as IObjectCreationOperation;
                var constructor = creation?.Constructor;
                if (constructor == null
                    || constructor.ContainingType.Name != "Dictionary"
                    || constructor.ContainingType.ContainingNamespace?.ToDisplayString() != "System.Collections.Generic"
                    || constructor.ContainingAssembly == null
                    || Array.IndexOf(CoreLibraryNames, constructor.ContainingAssembly.Name) < 0
                    || (creation.Initializer != null && creation.Initializer.Initializers.Length > 0))
                {
                    return false;
                }

                return constructor.Parameters.All(p =>
                    p.Type.SpecialType == SpecialType.System_Int32
                    || (p.Type.Name == "IEqualityComparer" && p.Type.ContainingNamespace?.ToDisplayString() == "System.Collections.Generic"));
            }

            private static bool IsSecuritySchemesIndexer(IOperation target, HashSet<ISymbol> tracked)
            {
                var indexer = Unwrap(target) as IPropertyReferenceOperation;
                return indexer != null && indexer.Property.IsIndexer && IsTrackedSecuritySchemes(indexer.Instance, tracked);
            }

            // options.SwaggerGeneratorOptions.SecuritySchemes, rooted at the tracked options.
            private static bool IsTrackedSecuritySchemes(IOperation operation, HashSet<ISymbol> tracked)
            {
                var schemes = Unwrap(operation) as IPropertyReferenceOperation;
                if (schemes == null
                    || schemes.Property.Name != "SecuritySchemes"
                    || !IsSwashbuckleAssembly(schemes.Property.ContainingAssembly))
                {
                    return false;
                }

                var generatorOptions = Unwrap(schemes.Instance) as IPropertyReferenceOperation;
                return generatorOptions != null
                    && generatorOptions.Property.Name == "SwaggerGeneratorOptions"
                    && IsSwashbuckleAssembly(generatorOptions.Property.ContainingAssembly)
                    && IsTracked(generatorOptions.Instance, tracked);
            }

            private static bool IsTracked(IOperation operation, HashSet<ISymbol> tracked)
            {
                switch (Unwrap(operation))
                {
                    case IParameterReferenceOperation parameter:
                        return tracked.Contains(parameter.Parameter);
                    case ILocalReferenceOperation local:
                        return tracked.Contains(local.Local);
                    default:
                        return false;
                }
            }

            private static bool TakesSwaggerGenOptions(ITypeSymbol type)
            {
                var invoke = (type as INamedTypeSymbol)?.DelegateInvokeMethod;
                return invoke != null && invoke.Parameters.Any(p => IsSwaggerGenOptions(p.Type));
            }

            private IOperation GetBody(IMethodSymbol definition)
            {
                foreach (var reference in definition.DeclaringSyntaxReferences)
                {
                    var node = reference.GetSyntax(_cancellationToken);
                    var hasBody = (node is MethodDeclarationSyntax method && (method.Body != null || method.ExpressionBody != null))
                                  || (node is LocalFunctionStatementSyntax local && (local.Body != null || local.ExpressionBody != null));
                    if (!hasBody)
                        continue;

                    var operation = _compilation.GetSemanticModel(node.SyntaxTree).GetOperation(node, _cancellationToken);
                    if (operation != null)
                        return operation;
                }

                return null;
            }
        }
    }
}
