using System;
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
    /// Reports <c>new CsvHelper.CsvWriter(...)</c> when the writer is provably created without CSV injection protection:
    /// the overload that takes a <c>CultureInfo</c> (it cannot set the option), or a <c>CsvConfiguration</c> whose
    /// <c>InjectionOptions</c> is not <c>Escape</c>, <c>Strip</c> or <c>Exception</c>.
    /// A configuration that the analyzer cannot see (a parameter, a field, a method result, a derived type, a local that is
    /// passed on or reassigned in a way the analyzer does not follow) is never reported.
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class AG0067CsvWriterMustEnableInjectionProtection : DiagnosticAnalyzer
    {
        public const string DIAGNOSTIC_ID = "AG0067";

        private const string CsvHelperAssemblyName = "CsvHelper";

        private static readonly LocalizableString Title = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0067Title),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString MessageFormat = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0067MessageFormat),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString Description = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0067Description),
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
            context.RegisterCompilationStartAction(compilationContext =>
            {
                var symbols = CsvHelperSymbols.TryCreate(compilationContext.Compilation);
                if (symbols == null)
                    return;

                compilationContext.RegisterOperationAction(
                    operationContext => AnalyzeObjectCreation(operationContext, symbols),
                    OperationKind.ObjectCreation);
            });
        }

        private static void AnalyzeObjectCreation(OperationAnalysisContext context, CsvHelperSymbols symbols)
        {
            var creation = (IObjectCreationOperation)context.Operation;
            var constructor = creation.Constructor;
            if (constructor == null || !SymbolEqualityComparer.Default.Equals(constructor.ContainingType, symbols.Writer))
                return;

            foreach (var argument in creation.Arguments)
            {
                var parameterType = argument.Parameter?.Type;
                if (parameterType == null)
                    continue;

                if (SymbolEqualityComparer.Default.Equals(parameterType, symbols.Culture))
                {
                    Report(context, creation);
                    return;
                }

                if (SymbolEqualityComparer.Default.Equals(parameterType, symbols.WriterConfiguration))
                {
                    if (GetConfigurationState(argument.Value, creation, symbols, context) == ConfigurationState.Unprotected)
                        Report(context, creation);

                    return;
                }
            }
        }

        private static void Report(OperationAnalysisContext context, IObjectCreationOperation creation)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptor, creation.Syntax.GetLocation(), Props));
        }

        private static ConfigurationState GetConfigurationState(
            IOperation configuration,
            IObjectCreationOperation writerCreation,
            CsvHelperSymbols symbols,
            OperationAnalysisContext context)
        {
            configuration = Unwrap(configuration);

            if (configuration is ILocalReferenceOperation localReference)
            {
                var semanticModel = writerCreation.SemanticModel;
                if (semanticModel == null)
                    return ConfigurationState.Unknown;

                return new LocalTracker(symbols, semanticModel, context.CancellationToken)
                    .GetStateAtConstruction(localReference.Local, writerCreation.Syntax);
            }

            return GetStateOfCreation(configuration, symbols);
        }

        private static IOperation Unwrap(IOperation operation)
        {
            while (operation is IConversionOperation conversion)
                operation = conversion.Operand;

            return operation;
        }

        /// <summary>
        /// The state of a <c>new CsvConfiguration(...)</c> expression with its object initializer. Any other expression,
        /// including a derived configuration type, is unknown.
        /// </summary>
        private static ConfigurationState GetStateOfCreation(IOperation operation, CsvHelperSymbols symbols)
        {
            if (!(Unwrap(operation) is IObjectCreationOperation creation) ||
                !SymbolEqualityComparer.Default.Equals(creation.Type, symbols.Configuration))
            {
                return ConfigurationState.Unknown;
            }

            // The option defaults to None, which does not protect.
            var state = ConfigurationState.Unprotected;
            if (creation.Initializer == null)
                return state;

            foreach (var initializer in creation.Initializer.Initializers)
            {
                if (initializer is ISimpleAssignmentOperation assignment &&
                    assignment.Target is IPropertyReferenceOperation property &&
                    symbols.IsInjectionOptions(property.Property))
                {
                    state = symbols.Classify(assignment.Value.ConstantValue);
                }
            }

            return state;
        }

        private enum ConfigurationState
        {
            /// <summary>The configuration is not visible, or the analyzer does not follow how it is built.</summary>
            Unknown,

            /// <summary>The option is None (set explicitly or left at its default).</summary>
            Unprotected,

            /// <summary>The option is Escape, Strip or Exception, or a value that is only known at run time.</summary>
            Protected,
        }

        /// <summary>
        /// Follows a local variable through the method that declares it. Only statements that come before the writer is
        /// constructed count. A statement turns protection on only when it sits in the block that contains the construction,
        /// or in a block that encloses it. A conditional or looping assignment of <c>None</c> still turns protection off,
        /// because that path can run before the writer is built. There is no data flow beyond that.
        /// </summary>
        private sealed class LocalTracker
        {
            private readonly CsvHelperSymbols symbols;
            private readonly SemanticModel semanticModel;
            private readonly CancellationToken cancellationToken;

            public LocalTracker(CsvHelperSymbols symbols, SemanticModel semanticModel, CancellationToken cancellationToken)
            {
                this.symbols = symbols;
                this.semanticModel = semanticModel;
                this.cancellationToken = cancellationToken;
            }

            public ConfigurationState GetStateAtConstruction(ILocalSymbol local, SyntaxNode construction)
            {
                if (local.IsRef || local.DeclaringSyntaxReferences.Length != 1)
                    return ConfigurationState.Unknown;

                var declarator = local.DeclaringSyntaxReferences[0].GetSyntax(cancellationToken) as VariableDeclaratorSyntax;
                if (declarator == null)
                    return ConfigurationState.Unknown;

                var function = GetFunction(declarator);
                if (function != GetFunction(construction))
                    return ConfigurationState.Unknown;

                var state = declarator.Initializer == null
                    ? ConfigurationState.Unknown
                    : StateOfExpression(declarator.Initializer.Value);

                var references = function.DescendantNodes()
                    .OfType<IdentifierNameSyntax>()
                    .Where(id => id.Identifier.ValueText == local.Name)
                    .Where(id => SymbolEqualityComparer.Default.Equals(semanticModel.GetSymbolInfo(id, cancellationToken).Symbol, local))
                    .OrderBy(GetOrderKey)
                    .ToList();

                foreach (var reference in references)
                {
                    // A lambda or local function that touches the local may run at any time.
                    if (GetFunction(reference) != function)
                        return ConfigurationState.Unknown;
                }

                foreach (var reference in references)
                {
                    if (reference.SpanStart >= construction.SpanStart)
                    {
                        // Any other use of the local inside the writer's own arguments, such as OpenOutput(configuration),
                        // may change it before the writer reads it.
                        if (IsInArguments(construction, reference))
                        {
                            Step(reference, construction, state, out var understoodInArguments);
                            if (!understoodInArguments)
                                state = ConfigurationState.Unknown;
                        }

                        continue;
                    }

                    // A step the tracker does not follow makes the value unknown, but scanning goes on: a later
                    // unconditional assignment of a new configuration gives it a definite value again.
                    var next = Step(reference, construction, state, out var understood);
                    state = understood ? next : ConfigurationState.Unknown;
                }

                return state;
            }

            /// <summary>True when the reference is inside the argument list of the construction, not in its object initializer.</summary>
            private static bool IsInArguments(SyntaxNode construction, SyntaxNode reference)
            {
                var arguments = (construction as BaseObjectCreationExpressionSyntax)?.ArgumentList;
                return arguments != null && arguments.Span.Contains(reference.Span);
            }

            /// <summary>
            /// Where a reference takes effect. <c>configuration = expression;</c> takes effect after the expression has
            /// run, so the uses of the local inside the expression come first.
            /// </summary>
            private static int GetOrderKey(IdentifierNameSyntax reference)
            {
                return reference.Parent is AssignmentExpressionSyntax assignment && assignment.Left == reference
                    ? assignment.Span.End
                    : reference.SpanStart;
            }

            private ConfigurationState Step(IdentifierNameSyntax reference, SyntaxNode construction, ConfigurationState state, out bool understood)
            {
                understood = true;
                var parent = reference.Parent;

                // local = <expression>;
                if (parent is AssignmentExpressionSyntax assignment && assignment.Left == reference)
                {
                    if (!assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) ||
                        !(assignment.Parent is ExpressionStatementSyntax statement) ||
                        !Dominates(statement, construction))
                    {
                        // A conditional or compound reassignment: the value that reaches the construction is unknown.
                        understood = false;
                        return state;
                    }

                    return StateOfExpression(assignment.Right);
                }

                if (parent is MemberAccessExpressionSyntax memberAccess && memberAccess.Expression == reference)
                {
                    var member = semanticModel.GetSymbolInfo(memberAccess, cancellationToken).Symbol;
                    if (member is IPropertySymbol property)
                    {
                        if (!symbols.IsInjectionOptions(property))
                            return state;

                        if (memberAccess.Parent is AssignmentExpressionSyntax propertyAssignment && propertyAssignment.Left == memberAccess)
                        {
                            if (!propertyAssignment.IsKind(SyntaxKind.SimpleAssignmentExpression) ||
                                !(propertyAssignment.Parent is ExpressionStatementSyntax propertyStatement))
                            {
                                understood = false;
                                return state;
                            }

                            // A conditional or looping assignment cannot be relied on to turn protection on. One that sets
                            // None can run before the writer is built, so that path leaves the writer unprotected.
                            if (!Dominates(propertyStatement, construction))
                            {
                                var onBranch = symbols.Classify(semanticModel.GetConstantValue(propertyAssignment.Right, cancellationToken));
                                if (onBranch == ConfigurationState.Unprotected && state == ConfigurationState.Protected)
                                    return ConfigurationState.Unprotected;
                                return state;
                            }

                            if (state == ConfigurationState.Unknown)
                                return state;

                            return symbols.Classify(semanticModel.GetConstantValue(propertyAssignment.Right, cancellationToken));
                        }

                        if (IsWriteContext(memberAccess))
                            understood = false;

                        return state;
                    }

                    if (member is IFieldSymbol)
                        return state;

                    understood = false;
                    return state;
                }

                // Handed to another CsvHelper constructor (a second writer or a reader): it does not change the option.
                if (SkipReferenceConversions(reference) is ArgumentSyntax argument &&
                    argument.RefKindKeyword.IsKind(SyntaxKind.None) &&
                    argument.Parent is ArgumentListSyntax argumentList &&
                    argumentList.Parent is BaseObjectCreationExpressionSyntax otherCreation &&
                    semanticModel.GetSymbolInfo(otherCreation, cancellationToken).Symbol is IMethodSymbol otherConstructor &&
                    SymbolEqualityComparer.Default.Equals(otherConstructor.ContainingAssembly, symbols.Assembly))
                {
                    return state;
                }

                // Passed on, returned, aliased, captured: anything could happen to it.
                understood = false;
                return state;
            }

            /// <summary>
            /// The nearest ancestor that is not a parenthesis, and not a cast that keeps the same object
            /// (an identity or implicit reference conversion, such as <c>(IWriterConfiguration)configuration</c>).
            /// </summary>
            private SyntaxNode SkipReferenceConversions(ExpressionSyntax expression)
            {
                SyntaxNode current = expression;
                while (true)
                {
                    var parent = current.Parent;
                    if (parent is ParenthesizedExpressionSyntax || parent.IsKind(SyntaxKind.SuppressNullableWarningExpression))
                    {
                        current = parent;
                        continue;
                    }

                    if (parent is CastExpressionSyntax cast &&
                        semanticModel.GetTypeInfo(cast, cancellationToken).Type is ITypeSymbol castType)
                    {
                        var conversion = semanticModel.ClassifyConversion(cast.Expression, castType);
                        if (conversion.IsIdentity || (conversion.Exists && conversion.IsImplicit && conversion.IsReference && !conversion.IsUserDefined))
                        {
                            current = parent;
                            continue;
                        }
                    }

                    return parent;
                }
            }

            private ConfigurationState StateOfExpression(ExpressionSyntax expression)
            {
                var operation = semanticModel.GetOperation(expression, cancellationToken);
                return operation == null ? ConfigurationState.Unknown : GetStateOfCreation(operation, symbols);
            }

            private static bool IsWriteContext(MemberAccessExpressionSyntax memberAccess)
            {
                var parent = memberAccess.Parent;
                if (parent is AssignmentExpressionSyntax assignment)
                    return assignment.Left == memberAccess;

                if (parent is ArgumentSyntax argument)
                    return !argument.RefKindKeyword.IsKind(SyntaxKind.None);

                return parent is PrefixUnaryExpressionSyntax prefix && (prefix.IsKind(SyntaxKind.PreIncrementExpression) || prefix.IsKind(SyntaxKind.PreDecrementExpression))
                    || parent is PostfixUnaryExpressionSyntax;
            }

            /// <summary>
            /// True when <paramref name="statement"/> runs unconditionally before <paramref name="construction"/>:
            /// it is a direct child of a block (or switch section, or the top level) that contains the construction.
            /// </summary>
            private static bool Dominates(StatementSyntax statement, SyntaxNode construction)
            {
                var container = statement.Parent;
                if (container is GlobalStatementSyntax)
                    return true;

                return (container is BlockSyntax || container is SwitchSectionSyntax) &&
                       container.Span.Contains(construction.Span);
            }

            /// <summary>The nearest member, accessor, lambda, local function, or the compilation unit for top-level statements.</summary>
            private static SyntaxNode GetFunction(SyntaxNode node)
            {
                return node.AncestorsAndSelf().First(n =>
                    n is AnonymousFunctionExpressionSyntax ||
                    n is LocalFunctionStatementSyntax ||
                    n is AccessorDeclarationSyntax ||
                    n is CompilationUnitSyntax ||
                    (n is MemberDeclarationSyntax && !(n is GlobalStatementSyntax)));
            }
        }

        /// <summary>
        /// The CsvHelper types the rule needs, taken from the referenced CsvHelper assembly. A type of the same name that
        /// the compilation defines itself is not CsvHelper.
        /// </summary>
        private sealed class CsvHelperSymbols
        {
            private readonly ImmutableArray<IPropertySymbol> injectionOptionsProperties;
            private readonly ImmutableArray<long> protectiveValues;

            private CsvHelperSymbols(
                INamedTypeSymbol writer,
                INamedTypeSymbol configuration,
                INamedTypeSymbol writerConfiguration,
                INamedTypeSymbol culture,
                ImmutableArray<IPropertySymbol> injectionOptionsProperties,
                ImmutableArray<long> protectiveValues)
            {
                Writer = writer;
                Configuration = configuration;
                WriterConfiguration = writerConfiguration;
                Culture = culture;
                this.injectionOptionsProperties = injectionOptionsProperties;
                this.protectiveValues = protectiveValues;
            }

            public INamedTypeSymbol Writer { get; }

            public INamedTypeSymbol Configuration { get; }

            public INamedTypeSymbol WriterConfiguration { get; }

            public INamedTypeSymbol Culture { get; }

            public IAssemblySymbol Assembly => Writer.ContainingAssembly;

            public static CsvHelperSymbols TryCreate(Compilation compilation)
            {
                var writer = FindCsvHelperType(compilation, "CsvHelper.CsvWriter", null);
                if (writer == null)
                    return null;

                var assembly = writer.ContainingAssembly;
                var configuration = FindCsvHelperType(compilation, "CsvHelper.Configuration.CsvConfiguration", assembly);
                var writerConfiguration = FindCsvHelperType(compilation, "CsvHelper.Configuration.IWriterConfiguration", assembly);
                var culture = compilation.GetTypeByMetadataName("System.Globalization.CultureInfo");
                if (configuration == null || writerConfiguration == null || culture == null)
                    return null;

                var properties = ImmutableArray.CreateBuilder<IPropertySymbol>();
                foreach (var type in new[] { configuration, writerConfiguration })
                {
                    properties.AddRange(type.GetMembers("InjectionOptions").OfType<IPropertySymbol>());
                }

                var optionsType = properties.Select(p => p.Type).OfType<INamedTypeSymbol>().FirstOrDefault(t => t.TypeKind == TypeKind.Enum);
                if (optionsType == null)
                    return null;

                var protective = ImmutableArray.CreateBuilder<long>();
                foreach (var field in optionsType.GetMembers().OfType<IFieldSymbol>())
                {
                    if (field.HasConstantValue && (field.Name == "Escape" || field.Name == "Strip" || field.Name == "Exception") &&
                        TryGetInteger(field.ConstantValue, out var number))
                    {
                        protective.Add(number);
                    }
                }

                if (protective.Count == 0)
                    return null;

                return new CsvHelperSymbols(writer, configuration, writerConfiguration, culture, properties.ToImmutable(), protective.ToImmutable());
            }

            public bool IsInjectionOptions(IPropertySymbol property) =>
                injectionOptionsProperties.Any(p => SymbolEqualityComparer.Default.Equals(p, property.OriginalDefinition));

            /// <summary>A constant is judged by its value; a value only known at run time is taken to be a deliberate choice.</summary>
            public ConfigurationState Classify(Optional<object> value)
            {
                if (!value.HasValue || value.Value == null)
                    return ConfigurationState.Protected;

                // Only an integral constant (an enum constant is one) can be compared. Anything else, such as a string
                // the compiler already rejects, is not judged.
                return TryGetInteger(value.Value, out var number)
                    ? (protectiveValues.Contains(number) ? ConfigurationState.Protected : ConfigurationState.Unprotected)
                    : ConfigurationState.Unknown;
            }

            private static bool TryGetInteger(object value, out long number)
            {
                switch (value)
                {
                    case sbyte v: number = v; return true;
                    case byte v: number = v; return true;
                    case short v: number = v; return true;
                    case ushort v: number = v; return true;
                    case int v: number = v; return true;
                    case uint v: number = v; return true;
                    case long v: number = v; return true;
                    case ulong v: number = unchecked((long)v); return true;
                    default: number = 0; return false;
                }
            }

            private static INamedTypeSymbol FindCsvHelperType(Compilation compilation, string metadataName, IAssemblySymbol assembly)
            {
                var candidates = compilation.GetTypesByMetadataName(metadataName)
                    .Where(t => t.ContainingAssembly.Name == CsvHelperAssemblyName &&
                                !SymbolEqualityComparer.Default.Equals(t.ContainingAssembly, compilation.Assembly) &&
                                (assembly == null || SymbolEqualityComparer.Default.Equals(t.ContainingAssembly, assembly)))
                    .ToList();

                return candidates.Count == 1 ? candidates[0] : null;
            }
        }
    }
}
