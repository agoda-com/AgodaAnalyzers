using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Agoda.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Agoda.Analyzers.AgodaCustom
{
    /// <summary>
    /// Reports ordinary equality checks (<c>==</c>, <c>!=</c>, <c>string.Equals</c>, <c>string.Compare(...) == 0</c>,
    /// <c>SequenceEqual</c>) on values that look like secrets or MACs: a name that contains an
    /// <c>ag0066.secret_name_parts</c> word, or the result of a hash computation. Those comparisons stop at the first
    /// differing character, so their run time tells an attacker how much of a guess was right.
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class AG0066CompareSecretsInConstantTime : DiagnosticAnalyzer
    {
        public const string DIAGNOSTIC_ID = "AG0066";

        /// <summary>How many local variable initializers are followed to find where a compared value comes from.</summary>
        private const int MaxLocalSteps = 3;

        private static readonly LocalizableString Title = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0066Title),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString MessageFormat = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0066MessageFormat),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString Description = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0066Description),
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

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
            ImmutableArray.Create(Descriptor);

        private static readonly Dictionary<string, string> _props = new Dictionary<string, string>
        {
            { AnalyzerConstants.KEY_TECH_DEBT_IN_MINUTES, "15" }
        };

        // Values that are public identifiers, not secrets: an ETag or a cache key is compared with ==, and that is fine.
        // The list is fixed: the contract defines only ag0066.secret_name_parts.
        private static readonly string[] ExcludedNameParts = { "etag", "cachekey" };

        private static readonly string[] ConvertMethods =
        {
            "ToHexString", "ToHexStringLower", "ToBase64String", "FromHexString", "FromBase64String",
        };

        private static readonly string[] StringPassThroughMethods =
        {
            "ToLower", "ToUpper", "ToLowerInvariant", "ToUpperInvariant", "Trim", "TrimStart", "TrimEnd", "Normalize",
            "ToString", "ToCharArray",
        };

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(compilationContext =>
            {
                var optionsByTree = new ConcurrentDictionary<SyntaxTree, ImmutableArray<string>>();

                compilationContext.RegisterOperationAction(
                    operationContext => AnalyzeBinary(operationContext, optionsByTree), OperationKind.Binary);
                compilationContext.RegisterOperationAction(
                    operationContext => AnalyzeInvocation(operationContext, optionsByTree), OperationKind.Invocation);
            });
        }

        private static void AnalyzeBinary(OperationAnalysisContext context, ConcurrentDictionary<SyntaxTree, ImmutableArray<string>> optionsByTree)
        {
            var binary = (IBinaryOperation)context.Operation;
            if (binary.OperatorKind != BinaryOperatorKind.Equals && binary.OperatorKind != BinaryOperatorKind.NotEquals)
                return;

            var left = Unwrap(binary.LeftOperand);
            var right = Unwrap(binary.RightOperand);

            // string.Compare(a, b) == 0
            if (TryGetCompareInvocation(left, right, out var compare) || TryGetCompareInvocation(right, left, out compare))
            {
                var operands = new List<IOperation>();
                foreach (var argument in compare.Arguments)
                {
                    // The overloads with offsets are bound by parameter: strA and strB are the strings, the rest are
                    // indexes, a length, a comparison or a culture.
                    var parameterName = argument.Parameter?.Name;
                    if (parameterName == "strA" || parameterName == "strB")
                        operands.Add(argument.Value);
                }

                Check(context, binary, operands, optionsByTree);
                return;
            }

            // string == string (Roslyn reports no operator method for the built-in string comparison), or the StringValues
            // operators that header and query reads bind to. byte[] == byte[] compares references, so FixedTimeEquals would
            // change its result.
            var method = binary.OperatorMethod;
            if (method != null)
            {
                if ((method.Name != "op_Equality" && method.Name != "op_Inequality")
                    || !(method.ContainingType?.SpecialType == SpecialType.System_String || IsStringValues(method.ContainingType)))
                    return;
            }
            else if (binary.LeftOperand.Type?.SpecialType != SpecialType.System_String
                     || binary.RightOperand.Type?.SpecialType != SpecialType.System_String)
            {
                // Checked on the operands as bound, before any conversion is looked through: (object)a == (object)b is
                // reference equality.
                return;
            }

            Check(context, binary, new[] { binary.LeftOperand, binary.RightOperand }, optionsByTree);
        }

        private static void AnalyzeInvocation(OperationAnalysisContext context, ConcurrentDictionary<SyntaxTree, ImmutableArray<string>> optionsByTree)
        {
            var invocation = (IInvocationOperation)context.Operation;
            var method = invocation.TargetMethod;

            if (method.Name == "Equals" && IsStringEquals(method))
            {
                // Bound through the call: the receiver of an instance call plus the arguments of the string parameters,
                // whatever their position. A StringComparison or culture argument is not a string. The argument of an
                // object parameter (object.Equals, string.Equals(object)) counts only when its value is a string. The
                // argument is kept as written, so a StringValues converted to the string parameter is still an operand.
                var operands = new List<IOperation>();
                if (invocation.Instance != null)
                    operands.Add(invocation.Instance);
                foreach (var argument in invocation.Arguments)
                {
                    var parameterType = argument.Parameter?.Type?.SpecialType;
                    if (parameterType == SpecialType.System_String
                        || (parameterType == SpecialType.System_Object && Unwrap(argument.Value).Type?.SpecialType == SpecialType.System_String))
                    {
                        operands.Add(argument.Value);
                    }
                }

                if (operands.Count == 2)
                    Check(context, invocation, operands, optionsByTree);
                return;
            }

            if (method.Name == "SequenceEqual" && IsSequenceEqual(method) && IsByteOrCharSequence(method))
            {
                var operands = new List<IOperation>();
                foreach (var argument in invocation.Arguments)
                {
                    // Enumerable.SequenceEqual(first, second[, comparer]) and MemoryExtensions.SequenceEqual(span, other[, comparer])
                    // take the two sequences first, whether the call is written as an extension call or a static call.
                    if (argument.Parameter != null && argument.Parameter.Ordinal < 2)
                        operands.Add(argument.Value);
                }

                if (operands.Count == 2)
                    Check(context, invocation, operands, optionsByTree);
            }
        }

        private static void Check(
            OperationAnalysisContext context,
            IOperation comparison,
            IReadOnlyList<IOperation> operands,
            ConcurrentDictionary<SyntaxTree, ImmutableArray<string>> optionsByTree)
        {
            if (operands.Count != 2)
                return;

            // A constant, null or string.Empty operand classifies a value (token == null, kind == "Bearer"); it is not
            // a comparison of two secrets. A hard-coded secret is a different problem.
            if (IsConstant(operands[0]) || IsConstant(operands[1]))
                return;

            // The same for a literal or constant byte sequence (new byte[] { 0x89, 0x50 }, a static readonly array of
            // constants whose elements are never written, "PNG"u8): comparing with fixed data is a format check, not a
            // comparison of two secrets.
            if (IsConstantData(operands[0], 0) || IsConstantData(operands[1], 0))
                return;

            var tree = comparison.Syntax.SyntaxTree;
            var secretParts = optionsByTree.GetOrAdd(tree, t => ReadSecretParts(context.Options, t));

            var first = Classify(operands[0], secretParts);
            var second = Classify(operands[1], secretParts);

            if (first.IsExcluded || second.IsExcluded)
                return;

            var secret = first.SecretName != null ? first : second;
            if (secret.SecretName == null)
                return;

            // Two values the caller sent in the same request: nothing is held server side, so there is no secret to leak.
            if (first.FromRequest && second.FromRequest)
                return;

            context.ReportDiagnostic(Diagnostic.Create(
                Descriptor,
                comparison.Syntax.GetLocation(),
                properties: _props.ToImmutableDictionary(),
                secret.SecretName));
        }

        private static ImmutableArray<string> ReadSecretParts(AnalyzerOptions options, SyntaxTree tree)
        {
            // A malformed value (token,,secret) must not switch the rule off or crash the analyzer: the default list
            // stays in force. The contract has no second diagnostic ID to report the typo with.
            RuleOptions.TryGetList(
                options,
                tree,
                RuleOptions.Keys.Ag0066SecretNameParts,
                RuleOptions.Defaults.Ag0066SecretNameParts,
                out var parts,
                out _);
            return parts.Select(Normalize).Where(p => p.Length > 0).ToImmutableArray();
        }

        // ---------------------------------------------------------------- operand classification

        private sealed class Operand
        {
            public string SecretName;
            public bool IsExcluded;

            /// <summary>True only when every value the operand can take was read from the incoming request.</summary>
            public bool FromRequest;
        }

        private static Operand Classify(IOperation operation, ImmutableArray<string> secretParts)
        {
            var operand = new Operand();
            operand.FromRequest = Visit(operation, secretParts, operand, 0);
            return operand;
        }

        private static void AddName(string name, ImmutableArray<string> secretParts, Operand operand)
        {
            var words = SplitWords(name);
            if (ContainsAny(words, ExcludedNameParts))
                operand.IsExcluded = true;
            if (operand.SecretName == null && ContainsAny(words, secretParts))
                operand.SecretName = name;
        }

        /// <summary>
        /// Collects the names that describe the value into <paramref name="operand"/> (every branch of a <c>??</c>
        /// counts) and returns whether the value is provably read from the request on every path.
        /// </summary>
        private static bool Visit(IOperation operation, ImmutableArray<string> secretParts, Operand operand, int localSteps)
        {
            operation = Unwrap(operation);
            if (operation == null)
                return false;

            switch (operation)
            {
                case ILocalReferenceOperation local:
                    AddName(local.Local.Name, secretParts, operand);
                    if (localSteps >= MaxLocalSteps)
                        return false;

                    var value = ResolveLocalValue(local);
                    return value != null && Visit(value, secretParts, operand, localSteps + 1);

                case IParameterReferenceOperation parameter:
                    AddName(parameter.Parameter.Name, secretParts, operand);
                    return false;

                case IFieldReferenceOperation field:
                    AddName(field.Field.Name, secretParts, operand);
                    return IsReadFromRequest(field.Instance);

                case IPropertyReferenceOperation property:
                    var fromRequest = IsReadFromRequest(property.Instance);
                    if (!property.Property.IsIndexer)
                    {
                        AddName(property.Property.Name, secretParts, operand);
                        return fromRequest;
                    }

                    // headers["X-Signature"] is named by its key. The name of the collection is not the name of the value:
                    // parts[0] of something called tokenSegments is not a token.
                    if (property.Arguments.Length == 1
                        && Unwrap(property.Arguments[0].Value).ConstantValue is var key
                        && key.HasValue
                        && key.Value is string keyText)
                    {
                        AddName(keyText, secretParts, operand);
                    }

                    return fromRequest;

                case IConditionalAccessOperation conditional:
                    return Visit(conditional.WhenNotNull, secretParts, operand, localSteps);

                case ICoalesceOperation coalesce:
                    // Both branches are visited (a secret on either path counts), and the value is from the request only
                    // when both are. A constant fallback carries no secret and does not change that.
                    var first = Visit(coalesce.Value, secretParts, operand, localSteps);
                    var second = IsConstant(coalesce.WhenNull) || Visit(coalesce.WhenNull, secretParts, operand, localSteps);
                    return first && second;

                case IAwaitOperation awaited:
                    return Visit(awaited.Operation, secretParts, operand, localSteps);

                case IInvocationOperation invocation:
                    return VisitInvocation(invocation, secretParts, operand, localSteps);

                default:
                    return false;
            }
        }

        private static bool VisitInvocation(IInvocationOperation invocation, ImmutableArray<string> secretParts, Operand operand, int localSteps)
        {
            var method = invocation.TargetMethod;

            if (IsHashComputation(method))
            {
                if (operand.SecretName == null)
                    operand.SecretName = method.Name;
                return false;
            }

            // Conversions that keep the value: the compared text is as secret as what it was made from.
            var passThrough = GetPassThroughOperand(invocation);
            if (passThrough != null)
                return Visit(passThrough, secretParts, operand, localSteps);

            AddName(method.Name, secretParts, operand);

            // GetEnvironmentVariable("SIGNING_SECRET"), GetValue<string>("ApiKey"): the key names the value.
            if (method.Name.StartsWith("Get", StringComparison.Ordinal)
                && invocation.Arguments.Length >= 1
                && Unwrap(invocation.Arguments[0].Value).ConstantValue is var key
                && key.HasValue
                && key.Value is string keyText)
            {
                AddName(keyText, secretParts, operand);
            }

            return IsReadFromRequest(invocation.Instance);
        }

        private static IOperation GetPassThroughOperand(IInvocationOperation invocation)
        {
            var method = invocation.TargetMethod;
            var containing = method.ContainingType;
            if (containing == null)
                return null;

            if (containing.SpecialType == SpecialType.System_String && StringPassThroughMethods.Contains(method.Name))
                return invocation.Instance;

            if (method.Name == "ToString" && method.Parameters.Length == 0 && invocation.Instance != null)
                return invocation.Instance;

            if (IsBclType(containing, "System", "Convert") && ConvertMethods.Contains(method.Name))
                return FirstArgument(invocation);

            if (IsBclType(containing, "System.Text", "Encoding") && (method.Name == "GetString" || method.Name == "GetBytes"))
                return FirstArgument(invocation);

            if (IsBclType(containing, "System", "MemoryExtensions") && (method.Name == "AsSpan" || method.Name == "AsMemory" || method.Name == "ToArray"))
                return FirstArgument(invocation);

            if (IsBclType(containing, "System.Linq", "Enumerable") && method.Name == "ToArray")
                return FirstArgument(invocation);

            return null;
        }

        private static IOperation FirstArgument(IInvocationOperation invocation)
        {
            // Arguments are in parameter order, and an extension call includes its receiver.
            return invocation.Arguments.FirstOrDefault(a => a.Parameter != null && a.Parameter.Ordinal == 0)?.Value;
        }

        // ---------------------------------------------------------------- locals

        /// <summary>
        /// The value a local holds where it is read, or null when that is not decidable. Only straight-line code is
        /// followed: the value is the latest plain assignment statement before the read that sits in the same block as
        /// the read or in a block that encloses it, and the initializer when no write comes before the read. Writes after
        /// the read are ignored, unless the read and the write are in the same loop. A write before the read in a branch,
        /// a loop or a lambda, a compound assignment, ref/out and a deconstruction make the value unknown, and an unknown
        /// value is never exempt.
        /// </summary>
        private static IOperation ResolveLocalValue(ILocalReferenceOperation reference)
        {
            IOperation top = reference;
            while (top.Parent != null)
                top = top.Parent;

            var readStart = reference.Syntax.SpanStart;
            var assignmentsBefore = new List<ISimpleAssignmentOperation>();
            var anyWriteBefore = false;
            foreach (var other in top.DescendantsAndSelf().OfType<ILocalReferenceOperation>())
            {
                if (other == reference || !SymbolEqualityComparer.Default.Equals(other.Local, reference.Local))
                    continue;

                var parent = other.Parent;
                var plainAssignment = parent as ISimpleAssignmentOperation;
                var isPlain = plainAssignment != null && plainAssignment.Target == other;
                var isOtherWrite = !isPlain
                    && ((parent is ICompoundAssignmentOperation compound && compound.Target == other)
                        || parent is IIncrementOrDecrementOperation
                        || (parent is IArgumentOperation argument && (argument.Parameter?.RefKind == RefKind.Out || argument.Parameter?.RefKind == RefKind.Ref))
                        || (parent is ITupleOperation tuple && tuple.Parent is IDeconstructionAssignmentOperation deconstruction && deconstruction.Target == tuple));
                if (!isPlain && !isOtherWrite)
                    continue;

                // A read in the right-hand side of the assignment is evaluated before the write.
                var writeValue = plainAssignment != null && isPlain ? plainAssignment.Value
                    : (parent as ICompoundAssignmentOperation)?.Value;
                if (other.Syntax.SpanStart >= readStart || (writeValue != null && IsWithin(reference, writeValue)))
                {
                    // After the read: only a write that the read can see again through a loop matters.
                    if (SharesLoop(reference, other))
                        return null;
                    continue;
                }

                anyWriteBefore = true;
                if (isOtherWrite)
                    return null;
                assignmentsBefore.Add(plainAssignment);
            }

            if (!anyWriteBefore)
                return GetInitializer(reference.Local, reference.SemanticModel);

            ISimpleAssignmentOperation reaching = null;
            foreach (var assignment in assignmentsBefore)
            {
                if (!IsStraightLineBefore(assignment, reference))
                    return null;
                if (reaching == null || assignment.Syntax.SpanStart > reaching.Syntax.SpanStart)
                    reaching = assignment;
            }

            return reaching?.Value;
        }

        /// <summary>
        /// True when the assignment is an expression statement of a block that encloses the read, comes before the
        /// statement of that block that contains the read, and no lambda or local function lies between them.
        /// </summary>
        private static bool IsStraightLineBefore(ISimpleAssignmentOperation assignment, IOperation read)
        {
            var block = (assignment.Parent as IExpressionStatementOperation)?.Parent as IBlockOperation;
            if (block == null)
                return false;

            var statement = read;
            while (statement.Parent != null && statement.Parent != block)
            {
                if (statement.Parent is IAnonymousFunctionOperation || statement.Parent is ILocalFunctionOperation)
                    return false;
                statement = statement.Parent;
            }

            return statement.Parent == block && assignment.Syntax.SpanStart < statement.Syntax.SpanStart;
        }

        private static bool IsWithin(IOperation operation, IOperation container)
        {
            for (var current = operation; current != null; current = current.Parent)
            {
                if (current == container)
                    return true;
            }

            return false;
        }

        private static bool SharesLoop(IOperation read, IOperation write)
        {
            for (var loop = read.Parent; loop != null; loop = loop.Parent)
            {
                if (!(loop is ILoopOperation))
                    continue;
                for (var other = write.Parent; other != null; other = other.Parent)
                {
                    if (other == loop)
                        return true;
                }
            }

            return false;
        }

        private static IOperation GetInitializer(ILocalSymbol local, SemanticModel model)
        {
            foreach (var reference in local.DeclaringSyntaxReferences)
            {
                if (reference.GetSyntax() is VariableDeclaratorSyntax declarator && declarator.Initializer != null)
                    return GetInitializerValue(declarator, model);
            }

            return null;
        }

        private static IOperation GetInitializerValue(VariableDeclaratorSyntax declarator, SemanticModel model)
        {
            if (model == null || declarator.SyntaxTree != model.SyntaxTree)
                return null;

            // The initializer clause gives the bound value for both `x = expr` and the array shorthand `x = { a, b }`.
            if (model.GetOperation(declarator.Initializer) is ISymbolInitializerOperation initializer)
                return initializer.Value;
            return model.GetOperation(declarator.Initializer.Value);
        }

        // ---------------------------------------------------------------- where a value comes from

        private static bool IsReadFromRequest(IOperation receiver)
        {
            // Walks the receivers of x.A.B["k"] up to its root. The value came from the request when the chain goes through
            // the request object (Request.Headers, Request.Query, ...), or when it starts at an action parameter of a
            // request collection type (a bound IFormCollection, IQueryCollection or IRequestCookieCollection). A
            // collection such as IHeaderDictionary is not enough by itself: Response.Headers has the same type. The walk
            // stops at a response member (HttpContext.Response, Response.Headers), even when the chain began at the request.
            IOperation last = null;
            for (var current = receiver; current != null; current = Unwrap((current as IMemberReferenceOperation)?.Instance))
            {
                if (IsResponseObjectType(current.Type))
                    return false;
                if (IsRequestObjectType(current.Type))
                    return true;
                last = current;
            }

            // The parameter must be bound by MVC: a parameter of an action of a controller, not of a service method.
            return last is IParameterReferenceOperation parameter
                   && IsBoundRequestCollectionType(parameter.Type)
                   && parameter.Parameter.ContainingSymbol is IMethodSymbol method
                   && AspNetCoreSymbols.IsActionMethod(method);
        }

        private static bool IsResponseObjectType(ITypeSymbol type)
        {
            if (type == null)
                return false;

            var ns = FullNamespace(type.ContainingNamespace);
            if (ns == "Microsoft.AspNetCore.Http" && IsAspNetCoreAssembly(type.ContainingAssembly))
                return type.Name == "HttpResponse";

            return ns == "System.Web" && IsBclAssembly(type.ContainingAssembly)
                   && (type.Name == "HttpResponse" || type.Name == "HttpResponseBase" || type.Name == "HttpResponseWrapper");
        }

        private static bool IsRequestObjectType(ITypeSymbol type)
        {
            if (type == null)
                return false;

            var ns = FullNamespace(type.ContainingNamespace);
            if (ns == "Microsoft.AspNetCore.Http" && IsAspNetCoreAssembly(type.ContainingAssembly))
                return type.Name == "HttpRequest";

            return ns == "System.Web" && IsBclAssembly(type.ContainingAssembly)
                   && (type.Name == "HttpRequest" || type.Name == "HttpRequestBase" || type.Name == "HttpRequestWrapper");
        }

        private static bool IsBoundRequestCollectionType(ITypeSymbol type)
        {
            return type != null
                   && FullNamespace(type.ContainingNamespace) == "Microsoft.AspNetCore.Http"
                   && IsAspNetCoreAssembly(type.ContainingAssembly)
                   && (type.Name == "IFormCollection" || type.Name == "FormCollection"
                       || type.Name == "IQueryCollection" || type.Name == "QueryCollection"
                       || type.Name == "IRequestCookieCollection");
        }

        // ---------------------------------------------------------------- constant data

        private const int MaxConstantDepth = 12;

        private static readonly string[] ElementLambdaMethods =
        {
            "Any", "All", "Where", "First", "FirstOrDefault", "Single", "SingleOrDefault", "Last", "LastOrDefault",
            "Count", "TakeWhile", "SkipWhile", "Exists", "Find", "FindAll", "ForEach", "TrueForAll",
        };

        /// <summary>
        /// True when the operand is fixed data written in the source: an array or collection of constants, a static
        /// readonly field initialised with one, an element of one, a UTF-8 literal, a collection expression of constants,
        /// or the element a lambda or foreach takes from one. A static readonly array counts only while nothing writes
        /// its elements: the field is readonly, the array is not. A local counts when it holds such a value where it is read.
        /// </summary>
        private static bool IsConstantData(IOperation operation, int depth)
        {
            operation = Unwrap(operation);
            if (operation == null || depth > MaxConstantDepth)
                return false;

            if (operation.ConstantValue.HasValue || IsConstantSyntax(operation))
                return true;

            switch (operation)
            {
                case IFieldReferenceOperation field:
                    return field.Field.IsStatic
                           && field.Field.IsReadOnly
                           && !(field.Field.Type is IArrayTypeSymbol && IsFieldContentsWritten(field.Field, operation.SemanticModel))
                           && IsConstantData(GetFieldInitializer(field.Field, operation.SemanticModel), depth + 1);

                case IArrayCreationOperation array:
                    return array.Initializer != null
                           && array.Initializer.ElementValues.All(element => IsConstantData(element, depth + 1));

                case IObjectCreationOperation creation:
                    return creation.Initializer != null
                           && creation.Arguments.All(argument => IsConstantData(argument.Value, depth + 1))
                           && creation.Initializer.Initializers.All(initializer => IsConstantInitializer(initializer, depth + 1));

                case IPropertyReferenceOperation property when property.Property.IsIndexer:
                    return IsConstantData(property.Instance, depth + 1);

                case IArrayElementReferenceOperation element:
                    return IsConstantData(element.ArrayReference, depth + 1);

                case ILocalReferenceOperation local:
                    var loop = GetForEachLoop(local);
                    if (loop != null)
                        return IsConstantData(loop.Collection, depth + 1);
                    if (local.Local.Type is IArrayTypeSymbol && IsWrittenThrough(local))
                        return false;
                    var value = ResolveLocalValue(local);
                    return value != null && IsConstantData(value, depth + 1);

                case IParameterReferenceOperation parameter:
                    var source = GetLambdaElementSource(parameter);
                    return source != null && IsConstantData(source, depth + 1);

                default:
                    return false;
            }
        }

        private static readonly string[] ArrayReadMethods =
        {
            "SequenceEqual", "SequenceCompareTo", "IndexOf", "Contains", "StartsWith", "EndsWith", "ToHexString",
            "ToHexStringLower", "ToBase64String", "GetString", "Take", "Skip", "Any", "All", "Count", "First", "Last",
        };

        /// <summary>
        /// True when anything in the method may write to the array held by <paramref name="reference"/>: an element
        /// assignment, ++, ref/out, a writable Span or Memory over it, an alias, or any use other than a plain read
        /// (element read, Length, or an argument of a framework method that only reads).
        /// </summary>
        private static bool IsWrittenThrough(ILocalReferenceOperation reference)
        {
            IOperation top = reference;
            while (top.Parent != null)
                top = top.Parent;

            foreach (var other in top.DescendantsAndSelf().OfType<ILocalReferenceOperation>())
            {
                if (!SymbolEqualityComparer.Default.Equals(other.Local, reference.Local))
                    continue;

                // Rebinding the local (magic = new byte[] { ... }) writes no element: ResolveLocalValue handles it.
                if (other.Parent is ISimpleAssignmentOperation rebinding && rebinding.Target == other && !rebinding.IsRef)
                    continue;

                if (!IsPlainArrayRead(other))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// True when any use of the static readonly array writes an element or hands out a writable view.
        /// The field initializer assigns the array; it is not a write of an element. Only the file that holds the
        /// comparison is searched, which is the file the field has to be declared in.
        /// </summary>
        private static bool IsFieldContentsWritten(IFieldSymbol field, SemanticModel model)
        {
            if (model == null)
                return false;

            var root = model.SyntaxTree.GetRoot();
            foreach (var declaration in root.DescendantNodesAndSelf())
            {
                if (!(declaration is BaseMethodDeclarationSyntax
                      || declaration is AccessorDeclarationSyntax
                      || declaration is AnonymousFunctionExpressionSyntax
                      || declaration is LocalFunctionStatementSyntax))
                    continue;

                var operation = model.GetOperation(declaration);
                if (operation == null)
                    continue;

                foreach (var reference in operation.DescendantsAndSelf().OfType<IFieldReferenceOperation>())
                {
                    if (SymbolEqualityComparer.Default.Equals(reference.Field, field) && !IsPlainArrayRead(reference))
                        return true;
                }
            }

            return false;
        }

        private static bool IsPlainArrayRead(IOperation use)
        {
            IOperation current = use;
            var parent = current.Parent;
            while (parent is IConversionOperation conversion)
            {
                // A conversion to Span<T> or Memory<T> gives a writable view.
                var target = conversion.Type as INamedTypeSymbol;
                if (target != null && (target.Name == "Span" || target.Name == "Memory") && IsBclAssembly(target.ContainingAssembly))
                    return false;
                current = parent;
                parent = parent.Parent;
            }

            switch (parent)
            {
                case IArrayElementReferenceOperation element when element.ArrayReference == current:
                    return !IsWriteTarget(element);
                case IPropertyReferenceOperation _:
                    return true;
                case IBinaryOperation _:
                    return true;
                case IArgumentOperation argument:
                    var invocation = argument.Parent as IInvocationOperation;
                    return invocation != null
                           && argument.Parameter?.RefKind != RefKind.Out
                           && argument.Parameter?.RefKind != RefKind.Ref
                           && IsBclAssembly(invocation.TargetMethod.ContainingAssembly)
                           && ArrayReadMethods.Contains(invocation.TargetMethod.Name)
                           && !(invocation.TargetMethod.Name == "AsSpan" || invocation.TargetMethod.Name == "AsMemory");
                default:
                    return false;
            }
        }

        private static bool IsWriteTarget(IOperation target)
        {
            var parent = target.Parent;

            // ref byte first = ref expected[0]; first = 1; and  alias = ref expected[0];  hand out a writable reference.
            if (parent is IVariableInitializerOperation initializer
                && initializer.Parent is IVariableDeclaratorOperation declarator
                && declarator.Symbol.RefKind != RefKind.None)
                return true;
            if (parent is ISimpleAssignmentOperation reference && reference.IsRef && reference.Value == target)
                return true;

            return (parent is ISimpleAssignmentOperation simple && simple.Target == target)
                   || (parent is ICompoundAssignmentOperation compound && compound.Target == target)
                   || parent is IIncrementOrDecrementOperation
                   || (parent is IArgumentOperation argument && (argument.Parameter?.RefKind == RefKind.Out || argument.Parameter?.RefKind == RefKind.Ref))
                   || (parent is ITupleOperation tuple && tuple.Parent is IDeconstructionAssignmentOperation deconstruction && deconstruction.Target == tuple);
        }

        private static bool IsConstantInitializer(IOperation initializer, int depth)
        {
            switch (initializer)
            {
                case IInvocationOperation add:
                    return add.Arguments.All(argument => IsConstantData(argument.Value, depth));
                case ISimpleAssignmentOperation assignment:
                    return IsConstantData(assignment.Value, depth);
                default:
                    return false;
            }
        }

        private static bool IsConstantSyntax(IOperation operation)
        {
            var node = operation.Syntax;
            if (node is LiteralExpressionSyntax literal && literal.Token.IsKind(SyntaxKind.Utf8StringLiteralToken))
                return true;

            // A collection expression ([0x89, 0x50]) is a C# 12 construct that the Roslyn this analyzer is built
            // against does not know, so it is recognised by the shape of its syntax and its elements are checked with
            // the semantic model.
            if (node.Kind().ToString() != "CollectionExpression" || operation.SemanticModel == null)
                return false;

            foreach (var child in node.ChildNodes())
            {
                var expression = child.Kind().ToString() == "ExpressionElement" ? child.ChildNodes().FirstOrDefault() : null;
                if (expression == null || !operation.SemanticModel.GetConstantValue(expression).HasValue)
                    return false;
            }

            return true;
        }

        private static IOperation GetFieldInitializer(IFieldSymbol field, SemanticModel model)
        {
            if (model == null)
                return null;

            foreach (var reference in field.DeclaringSyntaxReferences)
            {
                if (reference.GetSyntax() is VariableDeclaratorSyntax declarator && declarator.Initializer != null)
                    return GetInitializerValue(declarator, model); // a field declared in another file is not followed
            }

            return null;
        }

        private static IForEachLoopOperation GetForEachLoop(ILocalReferenceOperation local)
        {
            foreach (var reference in local.Local.DeclaringSyntaxReferences)
            {
                if (reference.GetSyntax() is ForEachStatementSyntax statement && statement.SyntaxTree == local.SemanticModel?.SyntaxTree)
                    return local.SemanticModel.GetOperation(statement) as IForEachLoopOperation;
            }

            return null;
        }

        /// <summary>
        /// The sequence a lambda parameter is an element of: <c>signatures.Any(signature => ...)</c> gives
        /// <c>signatures</c>. Only the framework methods that hand each element to the lambda are followed.
        /// </summary>
        private static IOperation GetLambdaElementSource(IParameterReferenceOperation reference)
        {
            if (!(reference.Parameter.ContainingSymbol is IMethodSymbol lambdaMethod) || lambdaMethod.MethodKind != MethodKind.LambdaMethod)
                return null;

            IAnonymousFunctionOperation lambda = null;
            for (var current = reference.Parent; current != null; current = current.Parent)
            {
                if (current is IAnonymousFunctionOperation function && SymbolEqualityComparer.Default.Equals(function.Symbol, lambdaMethod))
                {
                    lambda = function;
                    break;
                }
            }

            if (lambda == null)
                return null;

            var parent = lambda.Parent;
            for (var hops = 0; hops < 3 && parent != null && !(parent is IArgumentOperation); hops++)
                parent = parent.Parent;

            if (!(parent is IArgumentOperation argument) || !(argument.Parent is IInvocationOperation invocation))
                return null;

            var method = invocation.TargetMethod;
            if (!ElementLambdaMethods.Contains(method.Name) || !IsBclAssembly(method.ContainingAssembly))
                return null;

            return invocation.Instance ?? FirstArgument(invocation);
        }

        // ---------------------------------------------------------------- symbols

        private static bool IsStringEquals(IMethodSymbol method)
        {
            var containing = method.ContainingType;
            if (containing == null)
                return false;

            // string.Equals(string), string.Equals(string, StringComparison), static string.Equals(string, string[, StringComparison]),
            // and static object.Equals(object, object) written with two strings.
            return containing.SpecialType == SpecialType.System_String
                   || (containing.SpecialType == SpecialType.System_Object && method.IsStatic);
        }

        private static bool IsStringValues(INamedTypeSymbol type)
        {
            return type != null
                   && type.Name == "StringValues"
                   && FullNamespace(type.ContainingNamespace) == "Microsoft.Extensions.Primitives"
                   && IsAspNetCoreAssembly(type.ContainingAssembly);
        }

        private static bool IsSequenceEqual(IMethodSymbol method)
        {
            var containing = method.ContainingType;
            return IsBclType(containing, "System.Linq", "Enumerable") || IsBclType(containing, "System", "MemoryExtensions");
        }

        private static bool IsByteOrCharSequence(IMethodSymbol method)
        {
            if (method.TypeArguments.Length != 1)
                return false;

            var element = method.TypeArguments[0].SpecialType;
            return element == SpecialType.System_Byte || element == SpecialType.System_Char;
        }

        private static bool IsHashComputation(IMethodSymbol method)
        {
            var containing = method.ContainingType;
            if (containing == null)
                return false;

            switch (method.Name)
            {
                case "ComputeHash":
                case "ComputeHashAsync":
                    // The framework method or an override of it: an overload that the code under analysis declares on its
                    // own HashAlgorithm subclass is some other method.
                    for (var overridden = method; overridden != null; overridden = overridden.OverriddenMethod)
                    {
                        if (IsBclAssembly(overridden.ContainingAssembly)
                            && DerivesFromBclType(overridden.ContainingType, "System.Security.Cryptography", "HashAlgorithm"))
                            return true;
                    }

                    return false;
                case "HashData":
                case "TryHashData":
                case "Pbkdf2":
                    return method.IsStatic && FullNamespace(containing.ContainingNamespace) == "System.Security.Cryptography"
                           && IsBclAssembly(containing.ContainingAssembly);
                default:
                    return false;
            }
        }

        private static bool TryGetCompareInvocation(IOperation candidate, IOperation other, out IInvocationOperation compare)
        {
            compare = null;
            if (!(candidate is IInvocationOperation invocation))
                return false;

            var method = invocation.TargetMethod;
            if (method.ContainingType?.SpecialType != SpecialType.System_String
                || (method.Name != "Compare" && method.Name != "CompareOrdinal")
                || !method.IsStatic)
                return false;

            if (!(other.ConstantValue.HasValue && other.ConstantValue.Value is int zero && zero == 0))
                return false;

            compare = invocation;
            return true;
        }

        private static bool IsConstant(IOperation operation)
        {
            var value = Unwrap(operation);
            if (value == null)
                return true;
            if (value.ConstantValue.HasValue)
                return true;

            return value is IFieldReferenceOperation field
                   && field.Field.Name == "Empty"
                   && field.Field.IsStatic
                   && field.Field.ContainingType?.SpecialType == SpecialType.System_String;
        }

        private static IOperation Unwrap(IOperation operation)
        {
            while (operation != null)
            {
                if (operation is IConversionOperation conversion)
                    operation = conversion.Operand;
                else if (operation is IParenthesizedOperation parenthesized)
                    operation = parenthesized.Operand;
                else
                    break;
            }

            return operation;
        }

        private static bool IsBclType(INamedTypeSymbol type, string ns, string name)
        {
            return type != null
                   && type.Name == name
                   && FullNamespace(type.ContainingNamespace) == ns
                   && IsBclAssembly(type.ContainingAssembly);
        }

        private static bool DerivesFromBclType(INamedTypeSymbol type, string ns, string name)
        {
            for (var current = type; current != null; current = current.BaseType)
            {
                if (IsBclType(current, ns, name))
                    return true;
            }

            return false;
        }

        private static string FullNamespace(INamespaceSymbol ns)
        {
            if (ns == null || ns.IsGlobalNamespace)
                return string.Empty;

            var parts = new List<string>();
            for (var current = ns; current != null && !current.IsGlobalNamespace; current = current.ContainingNamespace)
                parts.Insert(0, current.Name);
            return string.Join(".", parts);
        }

        // A type is the framework type only when its assembly is a Microsoft one: the name and the public key token are
        // both checked, so a type with the same full name declared in the analysed code (or in another assembly that only
        // borrows the name) is not the BCL type. This is a private copy of the check in AspNetCoreSymbols (a shared
        // helper is a follow-up).
        private static readonly string[] BclPublicKeyTokens =
        {
            "b77a5c561934e089", // mscorlib, System, System.Core, System.Web (.NET Framework)
            "b03f5f7f11d50a3a", // System.* (.NET Core and later)
            "7cec85d7bea7798e", // System.Private.CoreLib
            "cc7b13ffcd2ddd51", // netstandard, System.Memory (netstandard 2.0 packages)
        };

        private const string AspNetCorePublicKeyToken = "adb9793829ddae60";

        private static bool IsBclAssembly(IAssemblySymbol assembly)
        {
            var name = assembly?.Name;
            if (name == null)
                return false;

            var knownName = name == "mscorlib" || name == "netstandard" || name == "System" || name.StartsWith("System.", StringComparison.Ordinal);
            return knownName && BclPublicKeyTokens.Contains(TokenOf(assembly));
        }

        private static bool IsAspNetCoreAssembly(IAssemblySymbol assembly)
        {
            var name = assembly?.Name;
            if (name == null)
                return false;

            return (name.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal) || name.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal))
                   && TokenOf(assembly) == AspNetCorePublicKeyToken;
        }

        private static string TokenOf(IAssemblySymbol assembly)
        {
            var token = assembly.Identity.PublicKeyToken;
            if (token.IsDefaultOrEmpty)
                return string.Empty;

            var builder = new StringBuilder(token.Length * 2);
            foreach (var b in token)
                builder.Append(b.ToString("x2"));
            return builder.ToString();
        }

        // ---------------------------------------------------------------- name words

        /// <summary>
        /// Splits an identifier or a header key into lower case words: at separators, at a lower to upper case change, at
        /// the end of an upper case run (<c>HMACKey</c> is <c>hmac</c>, <c>key</c>) and between letters and digits.
        /// </summary>
        private static List<string> SplitWords(string name)
        {
            var words = new List<string>();
            if (string.IsNullOrEmpty(name))
                return words;

            var current = new StringBuilder();
            for (var i = 0; i < name.Length; i++)
            {
                var c = name[i];
                if (!char.IsLetterOrDigit(c))
                {
                    Flush(words, current);
                    continue;
                }

                if (current.Length > 0)
                {
                    var previous = name[i - 1];
                    var startsWord =
                        (char.IsUpper(c) && char.IsLower(previous))
                        || (char.IsUpper(c) && char.IsUpper(previous) && i + 1 < name.Length && char.IsLower(name[i + 1]))
                        || (char.IsDigit(c) != char.IsDigit(previous));
                    if (startsWord)
                        Flush(words, current);
                }

                current.Append(char.ToLowerInvariant(c));
            }

            Flush(words, current);
            return words;
        }

        private static void Flush(List<string> words, StringBuilder current)
        {
            if (current.Length == 0)
                return;
            words.Add(current.ToString());
            current.Clear();
        }

        private static string Normalize(string part)
        {
            var builder = new StringBuilder(part.Length);
            foreach (var c in part)
            {
                if (char.IsLetterOrDigit(c))
                    builder.Append(char.ToLowerInvariant(c));
            }

            return builder.ToString();
        }

        private static bool ContainsAny(List<string> words, IEnumerable<string> parts)
        {
            // A part matches a run of whole words, so "apikey" matches apiKey and API_KEY, "mac" matches MacValue but not Machine.
            foreach (var part in parts)
            {
                for (var start = 0; start < words.Count; start++)
                {
                    var joined = new StringBuilder();
                    for (var end = start; end < words.Count; end++)
                    {
                        joined.Append(words[end]);
                        if (joined.Length > part.Length)
                            break;
                        if (joined.Length == part.Length && string.Equals(joined.ToString(), part, StringComparison.Ordinal))
                            return true;
                    }
                }
            }

            return false;
        }
    }
}
