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
    /// Reports secrets and whole request data passed to loggers, trace tags and telemetry property dictionaries.
    /// Options: <c>ag0057.sensitive_name_parts</c> and <c>ag0057.safe_projection_methods</c>. A malformed option value counts as
    /// the option's default and the rule keeps reporting; the analyzer never throws for it.
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class AG0057DoNotLogSecretsOrWholeRequestData : DiagnosticAnalyzer
    {
        public const string DIAGNOSTIC_ID = "AG0057";

        private static readonly LocalizableString Title = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0057Title),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString MessageFormat = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0057MessageFormat),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString Description = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0057Description),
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
            WellKnownDiagnosticTags.EditAndContinue);

        private static readonly Dictionary<string, string> _props = new Dictionary<string, string>
        {
            { AnalyzerConstants.KEY_TECH_DEBT_IN_MINUTES, "15" }
        };

        private static readonly HashSet<string> SerilogMethods = new HashSet<string>
        {
            "Verbose", "Debug", "Information", "Warning", "Error", "Fatal", "Write",
        };

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptor);

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(OnCompilationStart);
        }

        private static void OnCompilationStart(CompilationStartAnalysisContext start)
        {
            var symbols = AG0057Symbols.Create(start.Compilation, start.CancellationToken);
            if (symbols == null)
                return;

            var settings = new ConcurrentDictionary<SyntaxTree, Settings>();
            start.RegisterSyntaxNodeAction(
                context => AnalyzeInvocation(context, symbols, settings), SyntaxKind.InvocationExpression);
            start.RegisterSyntaxNodeAction(
                context => AnalyzeAssignment(context, symbols, settings), SyntaxKind.SimpleAssignmentExpression);
        }

        private static void AnalyzeInvocation(
            SyntaxNodeAnalysisContext context,
            AG0057Symbols symbols,
            ConcurrentDictionary<SyntaxTree, Settings> settings)
        {
            var invocation = (InvocationExpressionSyntax)context.Node;
            if (!(context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is IMethodSymbol method))
                return;

            var definition = (method.ReducedFrom ?? method).OriginalDefinition;
            var keyed = false;
            if (!IsLoggerOrTagOrTelemetryCall(definition, symbols, out keyed)
                && !IsTelemetryPropertiesAdd(invocation, definition, context.SemanticModel, symbols, context.CancellationToken, out keyed))
                return;

            if (!(context.SemanticModel.GetOperation(invocation, context.CancellationToken) is IInvocationOperation operation))
                return;

            var arguments = GetArguments(operation, invocation);
            if (arguments.Count == 0)
                return;

            var config = settings.GetOrAdd(invocation.SyntaxTree, tree => Settings.Read(context.Options, tree));
            var marks = GetDestructuringMarks(context.SemanticModel, arguments, context.CancellationToken);
            var key = keyed ? arguments.FirstOrDefault(a => a.Parameter?.Name == "key") : null;
            var value = keyed ? arguments.FirstOrDefault(a => a.Parameter?.Name == "value") : null;
            for (var i = 0; i < arguments.Count; i++)
            {
                var scanner = new AG0057ArgumentScanner(
                    context.SemanticModel, symbols, config.SensitiveParts, config.SafeMethods, marks[i], context.CancellationToken);

                var finding = scanner.Scan(arguments[i].Expression);
                if (finding == null && key != null && value != null && arguments[i] == key)
                    finding = scanner.ScanKey(key.Expression, value.Expression);

                if (finding != null)
                    Report(context, finding, definition.Name);
            }
        }

        private static void AnalyzeAssignment(
            SyntaxNodeAnalysisContext context,
            AG0057Symbols symbols,
            ConcurrentDictionary<SyntaxTree, Settings> settings)
        {
            if (symbols.SupportProperties == null)
                return;

            var assignment = (AssignmentExpressionSyntax)context.Node;
            if (!(assignment.Left is ElementAccessExpressionSyntax element)
                || !IsTelemetryProperties(element.Expression, context.SemanticModel, symbols, context.CancellationToken))
                return;

            var config = settings.GetOrAdd(assignment.SyntaxTree, tree => Settings.Read(context.Options, tree));
            var scanner = new AG0057ArgumentScanner(
                context.SemanticModel, symbols, config.SensitiveParts, config.SafeMethods, false, context.CancellationToken);

            var finding = scanner.ScanKey(element.ArgumentList.Arguments.FirstOrDefault()?.Expression, assignment.Right)
                          ?? scanner.Scan(assignment.Right);
            if (finding != null)
                Report(context, finding, "Properties");
        }

        private static void Report(SyntaxNodeAnalysisContext context, AG0057Finding finding, string sink)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                Descriptor,
                finding.Node.GetLocation(),
                _props.ToImmutableDictionary(),
                finding.What,
                sink));
        }

        // keyed: the first two arguments are a key and a value (Activity.SetTag, Activity.AddTag).
        private static bool IsLoggerOrTagOrTelemetryCall(IMethodSymbol definition, AG0057Symbols symbols, out bool keyed)
        {
            keyed = false;
            var type = definition.ContainingType;
            if (type == null)
                return false;

            var isLog = definition.Name.StartsWith("Log", System.StringComparison.Ordinal);
            if (Is(type, symbols.MelLoggerExtensions) && isLog)
                return true;
            if (Is(type, symbols.MelLogger) && (isLog || definition.Name == "BeginScope"))
                return true;
            if (Is(type, symbols.MelLoggerExtensions) && definition.Name == "BeginScope")
                return true;

            if ((Is(type, symbols.SerilogLogger) || Is(type, symbols.SerilogLog) || Is(type, symbols.SerilogCoreLogger))
                && SerilogMethods.Contains(definition.Name))
                return true;

            if (Is(type, symbols.Activity) && (definition.Name == "SetTag" || definition.Name == "AddTag"))
            {
                keyed = true;
                return true;
            }

            return Is(type, symbols.TelemetryClient) && definition.Name.StartsWith("Track", System.StringComparison.Ordinal);
        }

        // telemetry.Properties.Add("key", value) and TryAdd
        private static bool IsTelemetryPropertiesAdd(
            InvocationExpressionSyntax invocation,
            IMethodSymbol definition,
            SemanticModel model,
            AG0057Symbols symbols,
            System.Threading.CancellationToken cancellationToken,
            out bool keyed)
        {
            keyed = false;
            if ((definition.Name != "Add" && definition.Name != "TryAdd") || symbols.SupportProperties == null)
                return false;
            if (!(invocation.Expression is MemberAccessExpressionSyntax memberAccess)
                || !IsTelemetryProperties(memberAccess.Expression, model, symbols, cancellationToken))
                return false;

            keyed = true;
            return true;
        }

        // The Properties member of ISupportProperties, or the property that implements it for the type the dictionary is read
        // from. The getter is resolved on that type, so a property inherited from a base class counts when only the derived
        // class declares the interface, and a property that merely has the same name next to an explicit implementation does not.
        private static bool IsTelemetryProperties(
            ExpressionSyntax expression,
            SemanticModel model,
            AG0057Symbols symbols,
            System.Threading.CancellationToken cancellationToken)
        {
            if (symbols.SupportProperties == null
                || !(model.GetSymbolInfo(expression, cancellationToken).Symbol is IPropertySymbol property))
                return false;

            var member = symbols.SupportProperties.GetMembers("Properties").OfType<IPropertySymbol>().FirstOrDefault();
            if (member == null)
                return false;

            var definition = property.OriginalDefinition;
            if (SymbolEqualityComparer.Default.Equals(definition, member))
                return true;

            var receiver = expression is MemberAccessExpressionSyntax access
                ? model.GetTypeInfo(access.Expression, cancellationToken).Type
                : model.GetEnclosingSymbol(expression.SpanStart, cancellationToken)?.ContainingType;
            receiver = receiver ?? property.ContainingType;
            if (receiver == null || !receiver.AllInterfaces.Any(i => Is(i, symbols.SupportProperties)))
                return false;

            var implementation = receiver.FindImplementationForInterfaceMember(member);
            return implementation != null && SymbolEqualityComparer.Default.Equals(implementation.OriginalDefinition, definition);
        }

        private static bool Is(INamedTypeSymbol type, INamedTypeSymbol known) =>
            known != null && type != null && SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, known);

        // The arguments written inside the parentheses, in parameter order, with params arrays expanded. Named arguments in
        // any order are bound to their parameters. The extension receiver and the arguments the compiler filled in are not
        // written there, so they are left out.
        private static List<ArgumentInfo> GetArguments(IInvocationOperation operation, InvocationExpressionSyntax invocation)
        {
            var result = new List<ArgumentInfo>();
            foreach (var argument in operation.Arguments)
            {
                if (argument.Parameter != null && argument.Parameter.IsParams
                    && argument.Value is IArrayCreationOperation array
                    && array.Initializer != null)
                {
                    foreach (var element in array.Initializer?.ElementValues ?? ImmutableArray<IOperation>.Empty)
                        Add(result, element.Syntax, argument.Parameter, invocation);
                    continue;
                }

                Add(result, argument.Value.Syntax, argument.Parameter, invocation);
            }

            return result;
        }

        private static void Add(List<ArgumentInfo> result, SyntaxNode syntax, IParameterSymbol parameter, InvocationExpressionSyntax invocation)
        {
            var expression = (syntax as ArgumentSyntax)?.Expression ?? syntax as ExpressionSyntax;
            if (expression != null && invocation.ArgumentList.Span.Contains(expression.Span))
                result.Add(new ArgumentInfo(expression, parameter));
        }

        // For each argument, whether it fills a {@name} placeholder of the constant message template. The template is the
        // argument bound to the message, messageTemplate or messageFormat parameter. Its placeholders are filled, in order,
        // by the values of the params parameter (args) or of the propertyValue0, propertyValue1, ... parameters, taken in
        // parameter ordinal order. Position in the call does not matter: named arguments are bound to their parameters.
        private static List<bool> GetDestructuringMarks(SemanticModel model, List<ArgumentInfo> arguments, System.Threading.CancellationToken cancellationToken)
        {
            var marks = Enumerable.Repeat(false, arguments.Count).ToList();
            var template = arguments.FirstOrDefault(a =>
                a.Parameter != null
                && (a.Parameter.Name == "message" || a.Parameter.Name == "messageTemplate" || a.Parameter.Name == "messageFormat"));
            if (template == null)
                return marks;

            var constant = model.GetConstantValue(template.Expression, cancellationToken);
            if (!constant.HasValue || !(constant.Value is string text))
                return marks;

            var values = arguments
                .Select((argument, index) => new { argument, index })
                .Where(a => a.argument.Parameter != null
                            && (a.argument.Parameter.IsParams || a.argument.Parameter.Name.StartsWith("propertyValue", System.StringComparison.Ordinal)))
                .OrderBy(a => a.argument.Parameter.Ordinal)
                .ThenBy(a => a.index)
                .ToList();
            var placeholder = 0;
            foreach (var destructure in ParsePlaceholders(text))
            {
                if (placeholder >= values.Count)
                    break;
                marks[values[placeholder++].index] = destructure;
            }

            return marks;
        }

        private static IEnumerable<bool> ParsePlaceholders(string template)
        {
            for (var i = 0; i < template.Length; i++)
            {
                if (template[i] != '{')
                    continue;
                if (i + 1 < template.Length && template[i + 1] == '{')
                {
                    i++;
                    continue;
                }

                var close = template.IndexOf('}', i + 1);
                if (close < 0)
                    yield break;

                yield return close > i + 1 && template[i + 1] == '@';
                i = close;
            }
        }

        private sealed class ArgumentInfo
        {
            public ArgumentInfo(ExpressionSyntax expression, IParameterSymbol parameter)
            {
                Expression = expression;
                Parameter = parameter;
            }

            public ExpressionSyntax Expression { get; }

            public IParameterSymbol Parameter { get; }
        }

        private sealed class Settings
        {
            private Settings(ImmutableArray<string> sensitiveParts, ImmutableArray<string> safeMethods)
            {
                SensitiveParts = sensitiveParts;
                SafeMethods = safeMethods;
            }

            public ImmutableArray<string> SensitiveParts { get; }

            public ImmutableArray<string> SafeMethods { get; }

            public static Settings Read(AnalyzerOptions options, SyntaxTree tree)
            {
                // A malformed value gives the default list (TryGetList returns it with an error text we do not raise).
                RuleOptions.TryGetList(
                    options, tree, RuleOptions.Keys.Ag0057SensitiveNameParts, RuleOptions.Defaults.Ag0057SensitiveNameParts, out var parts, out _);
                RuleOptions.TryGetList(
                    options, tree, RuleOptions.Keys.Ag0057SafeProjectionMethods, RuleOptions.Defaults.Ag0057SafeProjectionMethods, out var safe, out _);
                return new Settings(AG0057SensitiveNames.Normalize(parts), safe);
            }
        }
    }
}
