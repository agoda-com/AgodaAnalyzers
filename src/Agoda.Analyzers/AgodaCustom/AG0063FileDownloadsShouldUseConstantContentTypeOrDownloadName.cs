using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Agoda.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Agoda.Analyzers.AgodaCustom
{
    /// <summary>
    /// Reports a file response whose content type is not a compile-time constant and that sets no download name.
    /// A response like that is served inline with the content type chosen by the caller, so the browser may render
    /// attacker supplied HTML or script from the application's own origin.
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class AG0063FileDownloadsShouldUseConstantContentTypeOrDownloadName : DiagnosticAnalyzer
    {
        public const string DIAGNOSTIC_ID = "AG0063";

        private static readonly LocalizableString Title = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0063Title),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString MessageFormat = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0063MessageFormat),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString Description = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0063Description),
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

        // The framework types are matched by namespace, name, defining assembly name and the Microsoft public key token,
        // so a type with the same full name declared in the analysed code is not mistaken for the framework one.
        private const string MvcNamespace = "Microsoft.AspNetCore.Mvc";
        private const string HeadersNamespace = "Microsoft.Net.Http.Headers";
        private static readonly byte[] FrameworkPublicKeyToken = { 0xad, 0xb9, 0x79, 0x38, 0x29, 0xdd, 0xae, 0x60 };

        private const string FileMethodName = "File";
        private const string ContentTypeParameter = "contentType";
        private const string FileDownloadNameParameter = "fileDownloadName";
        private const string FileDownloadNameProperty = "FileDownloadName";

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
            ImmutableArray.Create(Descriptor);

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterOperationAction(AnalyzeInvocation, OperationKind.Invocation);
            context.RegisterOperationAction(AnalyzeObjectCreation, OperationKind.ObjectCreation);
        }

        /// <summary>A call to one of the <c>ControllerBase.File</c> overloads.</summary>
        private static void AnalyzeInvocation(OperationAnalysisContext context)
        {
            var invocation = (IInvocationOperation)context.Operation;
            var method = invocation.TargetMethod;
            if (method.Name != FileMethodName || !IsFrameworkType(method.ContainingType, MvcNamespace, "ControllerBase"))
                return;

            var contentType = FindArgument(invocation.Arguments, ContentTypeParameter);
            if (contentType == null || IsConstantContentType(contentType.Value))
                return;

            var downloadName = FindArgument(invocation.Arguments, FileDownloadNameParameter);
            var initialName = downloadName != null && IsDownloadName(downloadName.Value);
            if (SetsDownloadNameOnStoredResult(invocation, initialName))
                return;

            Report(context, invocation.Syntax);
        }

        /// <summary>A <c>new FileStreamResult(stream, contentType)</c> expression in an action method of a controller.</summary>
        private static void AnalyzeObjectCreation(OperationAnalysisContext context)
        {
            var creation = (IObjectCreationOperation)context.Operation;
            var constructor = creation.Constructor;
            if (constructor == null || !IsFrameworkType(constructor.ContainingType, MvcNamespace, "FileStreamResult"))
                return;

            var contentType = FindArgument(creation.Arguments, ContentTypeParameter);
            if (contentType == null || IsConstantContentType(contentType.Value))
                return;

            if (!IsInControllerAction(context.ContainingSymbol))
                return;

            if (SetsDownloadNameOnStoredResult(creation, SetsDownloadNameInInitializer(creation)))
                return;

            Report(context, creation.Syntax);
        }

        private static bool IsInControllerAction(ISymbol symbol)
        {
            while (symbol is IMethodSymbol method
                   && (method.MethodKind == MethodKind.AnonymousFunction || method.MethodKind == MethodKind.LocalFunction))
            {
                symbol = method.ContainingSymbol;
            }

            return symbol is IMethodSymbol action && AspNetCoreSymbols.IsActionMethod(action);
        }

        private static void Report(OperationAnalysisContext context, SyntaxNode node) =>
            context.ReportDiagnostic(Diagnostic.Create(Descriptor, node.GetLocation(), properties: Props));

        private static IArgumentOperation FindArgument(ImmutableArray<IArgumentOperation> arguments, string parameterName) =>
            arguments.FirstOrDefault(a => a.Parameter != null && a.Parameter.Name == parameterName);

        /// <summary>
        /// A content type is constant when the compiler can evaluate it (a literal, a const, a constant interpolation or
        /// concatenation), when it is a conditional whose branches are all constant, or when it is a media type header built
        /// from constants. A <c>static readonly</c> field is not a constant.
        /// </summary>
        private static bool IsConstantContentType(IOperation value)
        {
            if (value == null)
                return false;
            if (value.ConstantValue.HasValue)
                return true;

            switch (value)
            {
                case IConversionOperation conversion:
                    return IsConstantContentType(conversion.Operand);
                case IConditionalOperation conditional:
                    return IsConstantContentType(conditional.WhenTrue) && IsConstantContentType(conditional.WhenFalse);
                case IObjectCreationOperation creation:
                    return creation.Constructor != null
                        && IsFrameworkType(creation.Constructor.ContainingType, HeadersNamespace, "MediaTypeHeaderValue")
                        && creation.Arguments.Length > 0
                        && creation.Arguments.All(a => IsConstantContentType(a.Value))
                        && creation.Initializer == null;
                default:
                    return false;
            }
        }

        /// <summary>
        /// A download name is anything except a null, empty or <c>string.Empty</c> value. A conditional is a name only when
        /// both branches are, a <c>switch</c> expression only when every arm is, and <c>a ?? b</c> only when <c>b</c> is.
        /// </summary>
        private static bool IsDownloadName(IOperation value)
        {
            while (value is IConversionOperation conversion)
                value = conversion.Operand;

            if (value.ConstantValue.HasValue)
                return !(value.ConstantValue.Value is null || (value.ConstantValue.Value is string text && text.Length == 0));

            switch (value)
            {
                case IConditionalOperation conditional:
                    return conditional.WhenFalse != null && IsDownloadName(conditional.WhenTrue) && IsDownloadName(conditional.WhenFalse);
                case ISwitchExpressionOperation switchExpression:
                    return switchExpression.Arms.All(arm => IsDownloadName(arm.Value));
                case ICoalesceOperation coalesce:
                    return IsDownloadName(coalesce.WhenNull) && !CanYieldEmptyOrBlank(coalesce.Value);
                case IFieldReferenceOperation field:
                    return !(field.Field.Name == nameof(string.Empty) && field.Field.ContainingType.SpecialType == SpecialType.System_String);
                default:
                    return true;
            }
        }

        /// <summary>
        /// True when the value can be an explicit empty or blank string, which <c>??</c> keeps instead of falling back to
        /// its right side: a blank literal, <c>string.Empty</c>, or a conditional or coalesce with such a branch.
        /// </summary>
        private static bool CanYieldEmptyOrBlank(IOperation value)
        {
            while (value is IConversionOperation conversion)
                value = conversion.Operand;

            if (value.ConstantValue.HasValue)
                return value.ConstantValue.Value is string text && string.IsNullOrWhiteSpace(text);

            switch (value)
            {
                case IConditionalOperation conditional:
                    return CanYieldEmptyOrBlank(conditional.WhenTrue) || (conditional.WhenFalse != null && CanYieldEmptyOrBlank(conditional.WhenFalse));
                case ICoalesceOperation coalesce:
                    return CanYieldEmptyOrBlank(coalesce.Value) || CanYieldEmptyOrBlank(coalesce.WhenNull);
                case ISwitchExpressionOperation switchExpression:
                    return switchExpression.Arms.Any(arm => CanYieldEmptyOrBlank(arm.Value));
                case IFieldReferenceOperation field:
                    return field.Field.Name == nameof(string.Empty) && field.Field.ContainingType.SpecialType == SpecialType.System_String;
                default:
                    return false;
            }
        }

        /// <summary>The creation sets <c>FileDownloadName</c> in its object initializer.</summary>
        private static bool SetsDownloadNameInInitializer(IObjectCreationOperation creation)
        {
            if (creation.Initializer == null)
                return false;

            foreach (var initializer in creation.Initializer.Initializers)
            {
                if (initializer is ISimpleAssignmentOperation assignment
                    && assignment.Target is IPropertyReferenceOperation property
                    && property.Property.Name == FileDownloadNameProperty
                    && IsDownloadName(assignment.Value))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// The result is stored in a local and every <c>return</c> of that local is preceded by a statement
        /// <c>local.FileDownloadName = name;</c> that sits in the block of the return or in a block that encloses it.
        /// Anything the rule cannot follow without data-flow analysis is not accepted: the assignment in a branch, a loop,
        /// a lambda or a local function; the local passed on, aliased or captured; the local or its name written again
        /// after the assignment; a result that is never returned from the member. A name given at creation (an argument of
        /// <c>File</c> or the object initializer) is the initial name of the local: it stands only while the local is not
        /// passed on or aliased and every later write of its <c>FileDownloadName</c>, in any branch, is a constant valid name,
        /// or each later write is accepted by the rules above.
        /// </summary>
        private static bool SetsDownloadNameOnStoredResult(IOperation result, bool initialName)
        {
            var local = StoredLocal(result, out var statement);
            if (local == null || statement == null)
                return initialName;

            var root = result;
            while (root.Parent != null)
                root = root.Parent;

            var function = NearestFunction(result);
            var returns = new List<IReturnOperation>();
            var nameAssignments = new List<IAssignmentOperation>();
            var otherWrites = new List<IOperation>();

            foreach (var operation in root.DescendantsAndSelf())
            {
                if (operation is IAssignmentOperation assignment)
                {
                    if (IsNameOf(assignment.Target, local))
                        nameAssignments.Add(assignment);
                    else if (assignment.Target is ILocalReferenceOperation target
                             && SymbolEqualityComparer.Default.Equals(target.Local, local)
                             && !Contains(assignment, result))
                        otherWrites.Add(assignment);
                }

                if (!(operation is ILocalReferenceOperation reference)
                    || !SymbolEqualityComparer.Default.Equals(reference.Local, local))
                    continue;

                if (NearestFunction(reference) != function)
                    return false;

                var use = reference.Parent;
                while (use is IConversionOperation)
                    use = use.Parent;

                if (use is IReturnOperation @return)
                    returns.Add(@return);
                else if (!(use is IPropertyReferenceOperation property && property.Instance == reference)
                         && !(use is IAssignmentOperation target && target.Target == reference))
                    return false; // passed on, aliased, or used in a way the rule does not follow
            }

            var created = statement.Syntax.Span.End;
            if (otherWrites.Any(w => w.Syntax.SpanStart >= statement.Syntax.SpanStart))
                return false;

            // A name given at creation (an argument or the initializer) stands until the local's name is written again:
            // those later writes are held to the same rules as a name that is only assigned afterwards.
            if (initialName && nameAssignments.Where(a => a.Syntax.SpanStart >= created).All(IsConstantNameAssignment))
                return true;

            if (returns.Count == 0)
                return false;

            return returns.All(@return => nameAssignments.Any(assignment =>
                IsAcceptedNameStatement(assignment, @return, created)
                && !nameAssignments.Any(other => other != assignment && other.Syntax.SpanStart > assignment.Syntax.SpanStart)));
        }

        /// <summary>A plain assignment of a compile-time constant that is a valid download name.</summary>
        private static bool IsConstantNameAssignment(IAssignmentOperation assignment)
        {
            if (!(assignment is ISimpleAssignmentOperation simple))
                return false;

            var value = simple.Value;
            while (value is IConversionOperation conversion)
                value = conversion.Operand;

            return value.ConstantValue.HasValue && IsDownloadName(value);
        }

        private static bool IsAcceptedNameStatement(IAssignmentOperation assignment, IReturnOperation @return, int createdEnd)
        {
            if (!(assignment is ISimpleAssignmentOperation simple)
                || !IsDownloadName(simple.Value)
                || !(assignment.Parent is IExpressionStatementOperation statement)
                || !(statement.Parent is IBlockOperation block)
                || assignment.Syntax.SpanStart < createdEnd
                || assignment.Syntax.SpanStart >= @return.Syntax.SpanStart)
                return false;

            return Contains(block, @return);
        }

        private static bool IsNameOf(IOperation target, ILocalSymbol local) =>
            target is IPropertyReferenceOperation property
            && property.Property.Name == FileDownloadNameProperty
            && property.Instance is ILocalReferenceOperation instance
            && SymbolEqualityComparer.Default.Equals(instance.Local, local);

        private static bool Contains(IOperation outer, IOperation inner)
        {
            for (var current = inner; current != null; current = current.Parent)
            {
                if (current == outer)
                    return true;
            }

            return false;
        }

        private static IOperation NearestFunction(IOperation operation)
        {
            for (var current = operation.Parent; current != null; current = current.Parent)
            {
                if (current is IAnonymousFunctionOperation || current is ILocalFunctionOperation)
                    return current;
            }

            return null;
        }

        /// <summary>
        /// The local the result is stored in, <c>var r = X(..)</c> or <c>r = X(..)</c>, and the statement that does it.
        /// </summary>
        private static ILocalSymbol StoredLocal(IOperation result, out IOperation statement)
        {
            statement = null;
            var current = result;
            while (current.Parent is IConversionOperation conversion)
                current = conversion;

            ILocalSymbol local = null;
            switch (current.Parent)
            {
                case IVariableInitializerOperation initializer when initializer.Parent is IVariableDeclaratorOperation declarator:
                    local = declarator.Symbol;
                    break;
                case ISimpleAssignmentOperation assignment when assignment.Value == current
                                                                && assignment.Target is ILocalReferenceOperation target:
                    local = target.Local;
                    break;
            }

            if (local == null)
                return null;

            for (var parent = current.Parent; parent != null; parent = parent.Parent)
            {
                if (parent is IExpressionStatementOperation || parent is IVariableDeclarationGroupOperation)
                {
                    statement = parent;
                    break;
                }
            }

            return local;
        }

        private static bool IsFrameworkType(ITypeSymbol type, string @namespace, string name)
        {
            if (type == null || type.Name != name || !IsFrameworkAssembly(type.ContainingAssembly))
                return false;

            var parts = @namespace.Split('.');
            var ns = type.ContainingNamespace;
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
            if (!name.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal) && name != HeadersNamespace)
                return false;

            var token = assembly.Identity.PublicKeyToken;
            return !token.IsDefault && token.SequenceEqual(FrameworkPublicKeyToken);
        }
    }
}
