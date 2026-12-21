using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Agoda.Analyzers.AgodaCustom
{
    /// <summary>A secret or a whole request found in an argument: where it is and how to say it in the message.</summary>
    internal sealed class AG0057Finding
    {
        public AG0057Finding(SyntaxNode node, string what)
        {
            Node = node;
            What = what;
        }

        public SyntaxNode Node { get; }

        public string What { get; }
    }

    /// <summary>
    /// Walks one argument of a logger, tag or telemetry call and returns the first value that is a secret by name, a whole
    /// request object, or a whole <c>Headers</c>, <c>Cookies</c> or <c>QueryString</c> collection.
    /// </summary>
    internal sealed class AG0057ArgumentScanner
    {
        // How the value being visited is used: it reaches the sink (Value), it is the receiver of a call (Call), it is
        // indexed (Element), or only a member is read from it (Navigate, so only the member decides).
        private enum Use
        {
            Value,
            Call,
            Element,
            Navigate,
        }

        private readonly SemanticModel model;
        private readonly AG0057Symbols symbols;
        private readonly ImmutableArray<string> sensitiveParts;
        private readonly ImmutableArray<string> safeMethods;
        private readonly bool destructured;
        private readonly CancellationToken cancellationToken;

        public AG0057ArgumentScanner(
            SemanticModel model,
            AG0057Symbols symbols,
            ImmutableArray<string> sensitiveParts,
            ImmutableArray<string> safeMethods,
            bool destructured,
            CancellationToken cancellationToken)
        {
            this.model = model;
            this.symbols = symbols;
            this.sensitiveParts = sensitiveParts;
            this.safeMethods = safeMethods;
            this.destructured = destructured;
            this.cancellationToken = cancellationToken;
        }

        public AG0057Finding Scan(ExpressionSyntax expression) => Visit(expression, Use.Value);

        /// <summary>A string literal key that names a secret, for <c>SetTag("token", x)</c> and <c>Properties["token"] = x</c>.</summary>
        public AG0057Finding ScanKey(ExpressionSyntax key, ExpressionSyntax value)
        {
            if (key == null || value == null)
                return null;

            var inner = Unwrap(value);
            if (model.GetConstantValue(inner, cancellationToken).HasValue || IsSafeProjectionCall(inner) || IsHarmless(inner))
                return null;

            var constant = model.GetConstantValue(key, cancellationToken);
            if (constant.HasValue && constant.Value is string text && AG0057SensitiveNames.IsSensitive(text, sensitiveParts))
                return new AG0057Finding(key, $"the value stored under the key '{text}'");
            return null;
        }

        // Parentheses, casts, the null-forgiving operator and await do not change which value is passed on.
        private static ExpressionSyntax Unwrap(ExpressionSyntax expression)
        {
            while (true)
            {
                switch (expression)
                {
                    case ParenthesizedExpressionSyntax parenthesized:
                        expression = parenthesized.Expression;
                        break;
                    case CastExpressionSyntax cast:
                        expression = cast.Expression;
                        break;
                    case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.AsExpression):
                        expression = binary.Left;
                        break;
                    case PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                        expression = postfix.Operand;
                        break;
                    case AwaitExpressionSyntax awaited:
                        expression = awaited.Expression;
                        break;
                    case InvocationExpressionSyntax configure
                        when configure.Expression is MemberAccessExpressionSyntax access
                             && access.Name.Identifier.ValueText == "ConfigureAwait"
                             && access.Expression is InvocationExpressionSyntax task:
                        expression = task;
                        break;
                    default:
                        return expression;
                }
            }
        }

        private AG0057Finding Visit(ExpressionSyntax expression, Use use)
        {
            if (expression == null)
                return null;
            cancellationToken.ThrowIfCancellationRequested();

            if (model.GetConstantValue(expression, cancellationToken).HasValue)
                return null;

            var type = model.GetTypeInfo(expression, cancellationToken).Type;
            if (IsHarmless(expression))
                return null;

            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    return Visit(parenthesized.Expression, use);
                case CastExpressionSyntax cast:
                    return Visit(cast.Expression, use);
                case AwaitExpressionSyntax awaited:
                    return Visit(awaited.Expression, use);
                case PostfixUnaryExpressionSyntax postfix:
                    return Visit(postfix.Operand, use);
                case InterpolatedStringExpressionSyntax interpolated:
                    return interpolated.Contents.OfType<InterpolationSyntax>()
                        .Select(i => Visit(i.Expression, Use.Value)).FirstOrDefault(f => f != null);
                case IdentifierNameSyntax identifier:
                    return CheckValue(identifier, identifier.Identifier.ValueText, use, type);
                case MemberBindingExpressionSyntax binding:
                    return CheckValue(binding, binding.Name.Identifier.ValueText, use, type);
                case MemberAccessExpressionSyntax memberAccess:
                    return CheckValue(memberAccess, memberAccess.Name.Identifier.ValueText, use, type)
                           ?? CheckRawQueryString(memberAccess, use)
                           ?? Visit(memberAccess.Expression, Use.Navigate);
                case ConditionalAccessExpressionSyntax conditional:
                    return VisitConditionalAccess(conditional, use);
                case ElementAccessExpressionSyntax element:
                    return VisitElementAccess(element, use);
                case ElementBindingExpressionSyntax binding:
                    return VisitBoundElementAccess(binding, use);
                case InvocationExpressionSyntax invocation:
                    return VisitInvocation(invocation, use, type);
                case AssignmentExpressionSyntax assignment:
                    return ScanKey(KeyOf(assignment.Left), assignment.Right) ?? Visit(assignment.Right, Use.Value);
                case InitializerExpressionSyntax initializer:
                    return VisitInitializer(initializer);
                case SimpleLambdaExpressionSyntax simple:
                    return Visit(simple.Body as ExpressionSyntax, Use.Value);
                case ParenthesizedLambdaExpressionSyntax lambda:
                    return Visit(lambda.Body as ExpressionSyntax, Use.Value);
            }

            foreach (var child in expression.ChildNodes())
            {
                var finding = VisitChild(child);
                if (finding != null)
                    return finding;
            }

            return null;
        }

        private AG0057Finding VisitChild(SyntaxNode child)
        {
            switch (child)
            {
                case ExpressionSyntax expression:
                    return Visit(expression, Use.Value);
                case BaseArgumentListSyntax arguments:
                    return arguments.Arguments.Select(a => Visit(a.Expression, Use.Value)).FirstOrDefault(f => f != null);
                case AnonymousObjectMemberDeclaratorSyntax member:
                    return Visit(member.Expression, Use.Value);
                default:
                    return null;
            }
        }

        private AG0057Finding VisitElementAccess(ElementAccessExpressionSyntax element, Use use)
        {
            var receiverType = model.GetTypeInfo(element.Expression, cancellationToken).Type;
            return VisitIndexArguments(element.ArgumentList, receiverType)
                   ?? Visit(element.Expression, use == Use.Navigate ? Use.Navigate : Use.Element);
        }

        // a?.b: the member bound to the receiver is read through the receiver, so a ?[key] has the receiver's type.
        private AG0057Finding VisitConditionalAccess(ConditionalAccessExpressionSyntax conditional, Use use)
        {
            if (conditional.WhenNotNull is ElementBindingExpressionSyntax binding)
            {
                var receiverType = model.GetTypeInfo(conditional.Expression, cancellationToken).Type;
                return VisitIndexArguments(binding.ArgumentList, receiverType) ?? Visit(conditional.Expression, Use.Element);
            }

            return Visit(conditional.WhenNotNull, use) ?? Visit(conditional.Expression, Use.Navigate);
        }

        // x?.a?[key] and x?.a?[key].M(): the receiver is the expression of the nearest conditional access that holds the binding.
        private AG0057Finding VisitBoundElementAccess(ElementBindingExpressionSyntax binding, Use use)
        {
            var receiver = binding.Ancestors().OfType<ConditionalAccessExpressionSyntax>()
                .FirstOrDefault(c => c.WhenNotNull.Span.Contains(binding.Span));
            var receiverType = receiver == null ? null : model.GetTypeInfo(receiver.Expression, cancellationToken).Type;
            return VisitIndexArguments(binding.ArgumentList, receiverType);
        }

        // A constant key such as ["Authorization"] names a secret only on request and configuration lookups: a localizer
        // or a resource table indexed by "Password" holds a label, not a credential.
        private AG0057Finding VisitIndexArguments(BracketedArgumentListSyntax arguments, ITypeSymbol receiverType)
        {
            var credentialSource = IsCredentialSource(receiverType);
            foreach (var argument in arguments.Arguments)
            {
                var key = model.GetConstantValue(argument.Expression, cancellationToken);
                if (credentialSource && key.HasValue && key.Value is string text && AG0057SensitiveNames.IsSensitive(text, sensitiveParts))
                    return new AG0057Finding(argument.Expression, $"the value stored under the key '{text}'");

                var finding = Visit(argument.Expression, Use.Value);
                if (finding != null)
                    return finding;
            }

            return null;
        }

        private bool IsCredentialSource(ITypeSymbol type)
        {
            if (type == null)
                return false;
            if (IsWholeCollection(type) || Matches(type, symbols.FormCollection) || Matches(type, symbols.Configuration))
                return true;
            return type.AllInterfaces.Any(i => Matches(i, symbols.FormCollection) || Matches(i, symbols.Configuration));
        }

        private AG0057Finding VisitInitializer(InitializerExpressionSyntax initializer)
        {
            foreach (var item in initializer.Expressions)
            {
                // { "key", value } adds an entry to a dictionary.
                if (item is InitializerExpressionSyntax pair && pair.Expressions.Count == 2)
                {
                    var keyed = ScanKey(pair.Expressions[0], pair.Expressions[1]) ?? Visit(pair.Expressions[1], Use.Value);
                    if (keyed != null)
                        return keyed;
                    continue;
                }

                var finding = Visit(item, Use.Value);
                if (finding != null)
                    return finding;
            }

            return null;
        }

        private static ExpressionSyntax KeyOf(ExpressionSyntax left)
        {
            switch (left)
            {
                case ImplicitElementAccessSyntax implicitAccess:
                    return implicitAccess.ArgumentList.Arguments.FirstOrDefault()?.Expression;
                case ElementAccessExpressionSyntax element:
                    return element.ArgumentList.Arguments.FirstOrDefault()?.Expression;
                default:
                    return null;
            }
        }

        private AG0057Finding VisitInvocation(InvocationExpressionSyntax invocation, Use use, ITypeSymbol type)
        {
            var method = model.GetSymbolInfo(invocation, cancellationToken).Symbol as IMethodSymbol;
            if (method != null)
            {
                if (IsSafeProjection(method))
                    return null;

                var definition = (method.ReducedFrom ?? method).OriginalDefinition;
                if (IsEnumerableMethod(definition, "Where"))
                {
                    if (TrySensitiveAllowListedKey(invocation, out var sensitiveKey))
                        return new AG0057Finding(invocation, $"the value stored under the key '{sensitiveKey}'");
                    if (FiltersByKey(invocation))
                        return null;
                }
                if (IsEnumerableMethod(definition, "Select") && (ProjectsKeysOnly(invocation) || ProjectsExemptResult(invocation)))
                    return null;

                if (IsSerializer(definition) && invocation.ArgumentList.Arguments.Count > 0)
                {
                    var first = invocation.ArgumentList.Arguments[0].Expression;
                    var firstType = model.GetTypeInfo(Unwrap(first), cancellationToken).Type;
                    if (IsWholeRequest(firstType, false))
                        return new AG0057Finding(first, $"the serialized whole request object '{first}'");
                }

                if (use != Use.Navigate && AG0057SensitiveNames.IsSensitive(method.Name, sensitiveParts, IsNumber(method.ReturnType))
                    && (use != Use.Call || IsStringLike(type)))
                    return new AG0057Finding(invocation, $"'{method.Name}()'");
            }

            if (invocation.Expression is MemberAccessExpressionSyntax memberAccess)
            {
                var receiver = Visit(memberAccess.Expression, Use.Call);
                if (receiver != null)
                    return receiver;
            }
            else if (invocation.Expression is MemberBindingExpressionSyntax)
            {
                // the receiver of a conditional access is visited by the ConditionalAccessExpression
            }

            foreach (var argument in invocation.ArgumentList.Arguments)
            {
                var finding = Visit(argument.Expression, Use.Value);
                if (finding != null)
                    return finding;
            }

            return null;
        }

        private AG0057Finding CheckValue(ExpressionSyntax node, string name, Use use, ITypeSymbol type)
        {
            var symbol = model.GetSymbolInfo(node, cancellationToken).Symbol;
            if (!(symbol is ILocalSymbol || symbol is IParameterSymbol || symbol is IFieldSymbol || symbol is IPropertySymbol))
                return null;

            if ((use == Use.Value || use == Use.Call) && IsWholeCollection(type))
                return new AG0057Finding(node, $"the whole '{node}' collection");

            if (use == Use.Value && IsWholeRequest(type, destructured))
                return new AG0057Finding(node, $"the whole request object '{node}'");

            if (use != Use.Navigate && AG0057SensitiveNames.IsSensitive(name, sensitiveParts, IsNumber(type)) && (use != Use.Call || IsStringLike(type)))
                return new AG0057Finding(node, $"'{name}'");

            return null;
        }

        private bool IsSafeProjectionCall(ExpressionSyntax value)
        {
            value = Unwrap(value);
            return value is InvocationExpressionSyntax invocation
                   && model.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol method
                   && IsSafeProjection(method);
        }

        // Request.QueryString.Value is the raw query string, which QueryString.ToString() returns as well.
        private AG0057Finding CheckRawQueryString(MemberAccessExpressionSyntax memberAccess, Use use)
        {
            if (use == Use.Navigate || memberAccess.Name.Identifier.ValueText != "Value")
                return null;
            var receiverType = model.GetTypeInfo(memberAccess.Expression, cancellationToken).Type;
            return receiverType != null && Matches(receiverType, symbols.QueryString)
                ? new AG0057Finding(memberAccess, $"the whole '{memberAccess.Expression}' collection")
                : null;
        }

        // ag0057.safe_projection_methods lists method names, or Type.Method, or Namespace.Type.Method.
        private bool IsSafeProjection(IMethodSymbol method)
        {
            if (safeMethods.IsDefaultOrEmpty)
                return false;

            var definition = (method.ReducedFrom ?? method).OriginalDefinition;
            var typeName = definition.ContainingType?.Name;
            var qualified = definition.ContainingType?.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
            foreach (var entry in safeMethods)
            {
                if (entry == definition.Name
                    || entry == typeName + "." + definition.Name
                    || entry == qualified + "." + definition.Name)
                    return true;
            }

            return false;
        }

        private bool IsEnumerableMethod(IMethodSymbol definition, string name) =>
            definition.Name == name && symbols.Enumerable != null
            && SymbolEqualityComparer.Default.Equals(definition.ContainingType, symbols.Enumerable);

        // Only an allow-list makes a header collection safe: Where(h => h.Key == "Accept"), a || of such comparisons, or
        // Where(h => allowed.Contains(h.Key)). A block-list (!=, !Contains, StartsWith) or a filter on the value keeps
        // the entries that matter, so it does not count.
        // Where(h => h.Key == "Authorization") is an allow-list shape, but the key is sensitive, so the projection
        // that follows can still log the header value.
        private bool TrySensitiveAllowListedKey(InvocationExpressionSyntax invocation, out string key)
        {
            key = null;
            if (!TryGetLambda(invocation, out var parameter, out var body) || !(body is ExpressionSyntax expression))
                return false;

            return TrySensitiveKey(expression, parameter, out key);
        }

        private bool TrySensitiveKey(ExpressionSyntax expression, string parameter, out string key)
        {
            key = null;
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    return TrySensitiveKey(parenthesized.Expression, parameter, out key);
                case BinaryExpressionSyntax logicalOr when logicalOr.IsKind(SyntaxKind.LogicalOrExpression):
                    string left;
                    string right;
                    if (TrySensitiveKey(logicalOr.Left, parameter, out left))
                    {
                        key = left;
                        return true;
                    }

                    if (TrySensitiveKey(logicalOr.Right, parameter, out right))
                    {
                        key = right;
                        return true;
                    }

                    return false;
                case BinaryExpressionSyntax equals when equals.IsKind(SyntaxKind.EqualsExpression):
                    var constant = IsKeyOf(equals.Left, parameter) ? equals.Right
                        : IsKeyOf(equals.Right, parameter) ? equals.Left
                        : null;
                    if (constant == null)
                        return false;

                    var value = model.GetConstantValue(constant, cancellationToken);
                    if (!value.HasValue || !(value.Value is string text) || !AG0057SensitiveNames.IsSensitive(text, sensitiveParts))
                        return false;

                    key = text;
                    return true;
                default:
                    return false;
            }
        }

        private bool FiltersByKey(InvocationExpressionSyntax invocation)
        {
            if (!TryGetLambda(invocation, out var parameter, out var body))
                return false;
            return body is ExpressionSyntax expression && IsAllowList(expression, parameter);
        }

        private bool IsAllowList(ExpressionSyntax expression, string parameter)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    return IsAllowList(parenthesized.Expression, parameter);
                case BinaryExpressionSyntax logicalOr when logicalOr.IsKind(SyntaxKind.LogicalOrExpression):
                    return IsAllowList(logicalOr.Left, parameter) && IsAllowList(logicalOr.Right, parameter);
                case BinaryExpressionSyntax equals when equals.IsKind(SyntaxKind.EqualsExpression):
                    return (IsKeyOf(equals.Left, parameter) && IsConstantExpression(equals.Right))
                           || (IsKeyOf(equals.Right, parameter) && IsConstantExpression(equals.Left));
                case InvocationExpressionSyntax invocation
                    when invocation.Expression is MemberAccessExpressionSyntax access
                         && access.Name.Identifier.ValueText == "Contains"
                         && !IsKeyOf(access.Expression, parameter):
                    return invocation.ArgumentList.Arguments.Count == 1
                           && IsKeyOf(invocation.ArgumentList.Arguments[0].Expression, parameter)
                           && IsMembershipTest(invocation);
                default:
                    return false;
            }
        }

        // Contains counts only as a membership test of a collection (ICollection<T>, ISet<T> or Enumerable.Contains), so
        // "X-Authorization".Contains(h.Key), a substring test on a string, does not.
        private bool IsMembershipTest(InvocationExpressionSyntax invocation)
        {
            if (!(model.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol method))
                return false;

            var definition = (method.ReducedFrom ?? method).OriginalDefinition;
            if (IsEnumerableMethod(definition, "Contains"))
                return true;

            var collection = model.Compilation.GetTypeByMetadataName("System.Collections.Generic.ICollection`1");
            var set = model.Compilation.GetTypeByMetadataName("System.Collections.Generic.ISet`1");
            var owner = definition.ContainingType;
            if (owner == null)
                return false;

            return Implements(owner, collection) || Implements(owner, set);
        }

        private static bool Implements(INamedTypeSymbol type, INamedTypeSymbol known) =>
            known != null
            && (SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, known)
                || type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, known)));

        private static bool IsKeyOf(ExpressionSyntax expression, string parameter) =>
            expression is MemberAccessExpressionSyntax member
            && member.Name.Identifier.ValueText == "Key"
            && member.Expression is IdentifierNameSyntax receiver
            && receiver.Identifier.ValueText == parameter;

        private bool IsConstantExpression(ExpressionSyntax expression) => model.GetConstantValue(expression, cancellationToken).HasValue;

        // Select(h => h.Key) keeps only the names.
        private static bool ProjectsKeysOnly(InvocationExpressionSyntax invocation)
        {
            if (!TryGetLambda(invocation, out var parameter, out var body))
                return false;
            return body is MemberAccessExpressionSyntax member
                   && member.Name.Identifier.ValueText == "Key"
                   && member.Expression is IdentifierNameSyntax receiver
                   && receiver.Identifier.ValueText == parameter;
        }

        // A projection is judged by what its selector returns, for an expression body and for a block body alike:
        // Select(t => t.Length) and Select(t => { return t.Length; }) yield numbers, Select(t => t) yields the elements
        // and so still carries whatever the source holds.
        private bool ProjectsExemptResult(InvocationExpressionSyntax invocation)
        {
            if (!TryGetLambda(invocation, out var parameter, out var body))
                return false;

            var returned = body is ExpressionSyntax expression
                ? new List<ExpressionSyntax> { expression }
                : ReturnedExpressions(body);
            if (returned.Count == 0)
                return false;

            foreach (var value in returned)
            {
                var inner = Unwrap(value);
                if (inner is IdentifierNameSyntax identity && identity.Identifier.ValueText == parameter)
                    return false;
                var type = model.GetTypeInfo(value, cancellationToken).Type;
                if (type == null || !IsExemptType(type))
                    return false;
            }

            return true;
        }

        private static List<ExpressionSyntax> ReturnedExpressions(CSharpSyntaxNode body)
        {
            var result = new List<ExpressionSyntax>();
            foreach (var node in body.DescendantNodes(n => !(n is LambdaExpressionSyntax) && !(n is LocalFunctionStatementSyntax)))
            {
                if (node is ReturnStatementSyntax returnStatement && returnStatement.Expression != null)
                    result.Add(returnStatement.Expression);
            }

            return result;
        }

        private static bool TryGetLambda(InvocationExpressionSyntax invocation, out string parameter, out CSharpSyntaxNode body)
        {
            parameter = null;
            body = null;
            var lambda = invocation.ArgumentList.Arguments.Select(a => a.Expression).OfType<LambdaExpressionSyntax>().FirstOrDefault();
            switch (lambda)
            {
                case SimpleLambdaExpressionSyntax simple:
                    parameter = simple.Parameter.Identifier.ValueText;
                    body = simple.Body;
                    break;
                case ParenthesizedLambdaExpressionSyntax parenthesized when parenthesized.ParameterList.Parameters.Count == 1:
                    parameter = parenthesized.ParameterList.Parameters[0].Identifier.ValueText;
                    body = parenthesized.Body;
                    break;
            }

            return body != null;
        }

        private static bool ReadsMember(ExpressionSyntax body, string parameter, string member) =>
            body.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>().Any(m =>
                m.Name.Identifier.ValueText == member
                && m.Expression is IdentifierNameSyntax receiver
                && receiver.Identifier.ValueText == parameter);

        private bool IsSerializer(IMethodSymbol definition)
        {
            if (!definition.Name.StartsWith("Serialize", System.StringComparison.Ordinal))
                return false;
            var containing = definition.ContainingType;
            return (symbols.SystemTextJson != null && SymbolEqualityComparer.Default.Equals(containing, symbols.SystemTextJson))
                   || (symbols.NewtonsoftJson != null && SymbolEqualityComparer.Default.Equals(containing, symbols.NewtonsoftJson));
        }

        // Values that cannot be a secret: constants and nameof, flags, enums, dates and cancellation tokens. A number counts
        // too (token.Length, Array.IndexOf(tokens, x)) unless it is read from a symbol, because a numeric credential
        // such as a PIN is still named like one.
        private bool IsHarmless(ExpressionSyntax expression)
        {
            var type = model.GetTypeInfo(expression, cancellationToken).Type;
            if (type == null || !IsExemptType(type))
                return false;
            return !IsNumber(type) || !IsSymbolRead(Unwrap(expression));
        }

        // The result types that cannot hold a secret by themselves: numbers, flags, enums, dates, cancellation tokens.
        private bool IsExemptType(ITypeSymbol type)
        {
            if (type is INamedTypeSymbol named && named.IsGenericType && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
                type = named.TypeArguments[0];

            if (type.TypeKind == TypeKind.Enum || IsNumber(type))
                return true;
            if (type.SpecialType == SpecialType.System_Boolean || type.SpecialType == SpecialType.System_DateTime)
                return true;
            return Matches(type, symbols.CancellationToken) || Matches(type, symbols.CancellationTokenSource);
        }

        private static bool IsNumber(ITypeSymbol type)
        {
            if (type is INamedTypeSymbol named && named.IsGenericType && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
                type = named.TypeArguments[0];
            if (type == null)
                return false;

            switch (type.SpecialType)
            {
                case SpecialType.System_SByte:
                case SpecialType.System_Byte:
                case SpecialType.System_Int16:
                case SpecialType.System_UInt16:
                case SpecialType.System_Int32:
                case SpecialType.System_UInt32:
                case SpecialType.System_Int64:
                case SpecialType.System_UInt64:
                case SpecialType.System_Single:
                case SpecialType.System_Double:
                case SpecialType.System_Decimal:
                    return true;
                default:
                    return false;
            }
        }

        private static bool IsSymbolRead(ExpressionSyntax expression) =>
            expression is IdentifierNameSyntax || expression is MemberAccessExpressionSyntax || expression is MemberBindingExpressionSyntax;

        private bool IsStringLike(ITypeSymbol type)
        {
            if (type == null || type.TypeKind == TypeKind.Dynamic || Matches(type, symbols.StringValues))
                return true;
            if (type.SpecialType == SpecialType.System_String || type.SpecialType == SpecialType.System_Object)
                return true;
            // A sequence carries its elements: tokens.Select(t => t) is still the secrets, whatever their type.
            if (type is IArrayTypeSymbol array)
                return !IsFlagLike(array.ElementType);

            return type is INamedTypeSymbol sequence && sequence.IsGenericType && sequence.TypeArguments.Length == 1
                   && !IsFlagLike(sequence.TypeArguments[0]);
        }

        private static bool IsFlagLike(ITypeSymbol type) =>
            type.TypeKind == TypeKind.Enum || type.SpecialType == SpecialType.System_Boolean || type.SpecialType == SpecialType.System_DateTime;

        private bool IsWholeCollection(ITypeSymbol type)
        {
            if (type == null)
                return false;
            if (Matches(type, symbols.QueryString) || Matches(type, symbols.HeaderDictionary)
                || Matches(type, symbols.CookieCollection) || Matches(type, symbols.QueryCollection))
                return true;

            foreach (var @interface in type.AllInterfaces)
            {
                if (Matches(@interface, symbols.HeaderDictionary) || Matches(@interface, symbols.CookieCollection)
                    || Matches(@interface, symbols.QueryCollection))
                    return true;
            }

            return false;
        }

        // A whole request is the HTTP request or context, or a type ASP.NET Core model binding fills from the request
        // (also passed as is, interpolated or serialised). A class named like a request or a DTO counts only where it is
        // destructured with a {@Name} placeholder of the message template.
        private bool IsWholeRequest(ITypeSymbol type, bool inDestructuringPlaceholder)
        {
            if (type is INamedTypeSymbol nullable && nullable.IsGenericType && nullable.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
                type = nullable.TypeArguments[0];
            if (!(type is INamedTypeSymbol candidate) || candidate.SpecialType != SpecialType.None)
                return false;

            // The framework request and context, and anything derived from them, come first.
            for (var current = candidate; current != null; current = current.BaseType)
            {
                if (Matches(current, symbols.HttpRequest) || Matches(current, symbols.HttpContext))
                    return true;
            }

            // Then the types an action binds from the request, whatever their kind or namespace.
            if (symbols.RequestBoundTypes.Contains(candidate.OriginalDefinition))
                return true;

            if (!inDestructuringPlaceholder || IsSystemOrMicrosoft(candidate)
                || (candidate.TypeKind != TypeKind.Class && candidate.TypeKind != TypeKind.Struct))
                return false;

            return candidate.Name.EndsWith("Request", System.StringComparison.Ordinal)
                   || candidate.Name.EndsWith("Dto", System.StringComparison.Ordinal)
                   || candidate.Name.EndsWith("DTO", System.StringComparison.Ordinal);
        }

        private static bool IsSystemOrMicrosoft(INamedTypeSymbol type)
        {
            var root = type.ContainingNamespace;
            while (root != null && root.ContainingNamespace != null && !root.ContainingNamespace.IsGlobalNamespace)
                root = root.ContainingNamespace;
            return root != null && (root.Name == "System" || root.Name == "Microsoft");
        }

        private static bool Matches(ITypeSymbol type, INamedTypeSymbol known) =>
            known != null && SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, known);
    }
}
