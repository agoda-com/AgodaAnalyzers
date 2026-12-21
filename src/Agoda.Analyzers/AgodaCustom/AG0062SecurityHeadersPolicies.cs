using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Agoda.Analyzers.AgodaCustom
{
    /// <summary>
    /// Reads the headers that a <c>NetEscapades.AspNetCore.SecurityHeaders</c> policy sets. A policy only counts when
    /// it can be followed to the call that applies it: an inline builder chain, a lambda, or a straight-line local that
    /// is initialised from a builder. Everything else is unresolved and credits nothing.
    /// </summary>
    internal static class AG0062SecurityHeadersPolicies
    {
        public const string Package = "NetEscapades.AspNetCore.SecurityHeaders";
        private const string CollectionType = "HeaderPolicyCollection";

        public const int ReferrerPolicy = 1;
        public const int PermissionsPolicy = 2;
        public const int ContentTypeOptions = 4;
        public const int AllHeaders = ReferrerPolicy | PermissionsPolicy | ContentTypeOptions;

        /// <summary>The headers the package defaults set when <c>UseSecurityHeaders()</c> has no policy (no Permissions-Policy).</summary>
        public const int PackageDefaults = ReferrerPolicy | ContentTypeOptions;

        /// <summary>The headers a builder method sets, 0 for a builder method that sets none of the three.</summary>
        public static int MethodFlags(string name)
        {
            if (name == "AddDefaultSecurityHeaders")
                return PackageDefaults;
            if (name == "AddDefaultApiSecurityHeaders")
                return AllHeaders;
            if (name.StartsWith("AddReferrerPolicy", StringComparison.Ordinal))
                return ReferrerPolicy;
            if (name == "AddContentTypeOptionsNoSniff")
                return ContentTypeOptions;
            if (name.StartsWith("AddPermissionsPolicy", StringComparison.Ordinal))
                return PermissionsPolicy;
            return 0;
        }

        /// <summary>A method of the package that extends <c>HeaderPolicyCollection</c>.</summary>
        public static bool IsPolicyMethod(IMethodSymbol method)
        {
            var definition = method.ReducedFrom ?? method;
            return AG0062HostingSymbols.IsFromAssembly(definition, Package)
                   && definition.IsExtensionMethod
                   && definition.Parameters.Length > 0
                   && IsCollection(definition.Parameters[0].Type);
        }

        /// <summary>The headers set by the policy passed as <paramref name="argument"/> (a builder, a local or a lambda), or null when it cannot be resolved.</summary>
        public static int? ResolveArgument(IOperation argument)
        {
            var value = Unwrap(argument);
            if (value is IDelegateCreationOperation delegateCreation)
                value = Unwrap(delegateCreation.Target);

            var lambda = value as IAnonymousFunctionOperation;
            if (lambda != null)
                return ResolveLambda(lambda);

            return Resolve(value, null, new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default));
        }

        // policies => policies.AddX().AddY(): every builder call in the body that starts at the lambda parameter counts.
        private static int? ResolveLambda(IAnonymousFunctionOperation lambda)
        {
            if (lambda.Symbol.Parameters.Length != 1 || !IsCollection(lambda.Symbol.Parameters[0].Type))
                return null;

            var parameter = lambda.Symbol.Parameters[0];
            var flags = 0;
            foreach (var invocation in lambda.Body.Descendants().OfType<IInvocationOperation>())
            {
                if (!IsPolicyMethod(invocation.TargetMethod))
                    continue;
                var resolved = Resolve(invocation, parameter, new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default));
                if (resolved.HasValue)
                    flags |= resolved.Value;
            }

            return flags;
        }

        // The fluent chain is walked iteratively, so its length does not matter. Only locals can lead back to an
        // expression already seen, so the locals visited so far are tracked to stop a cycle.
        private static int? Resolve(IOperation operation, IParameterSymbol lambdaParameter, ISet<ILocalSymbol> visited)
        {
            var flags = 0;
            operation = Unwrap(operation);
            while (operation is IInvocationOperation invocation)
            {
                if (!IsPolicyMethod(invocation.TargetMethod))
                    return null;

                flags |= MethodFlags(invocation.TargetMethod.Name);
                operation = Unwrap(ReceiverOf(invocation));
            }

            switch (operation)
            {
                case IObjectCreationOperation creation:
                    return IsCollection(creation.Type) ? flags : (int?)null;

                case IParameterReferenceOperation reference:
                    return lambdaParameter != null && SymbolEqualityComparer.Default.Equals(reference.Parameter, lambdaParameter) ? flags : (int?)null;

                case ILocalReferenceOperation local:
                {
                    var resolved = ResolveLocal(local, lambdaParameter, visited);
                    return resolved.HasValue ? flags | resolved.Value : (int?)null;
                }

                default:
                    return null;
            }
        }

        // var policies = new HeaderPolicyCollection(); policies.AddX(); ... UseSecurityHeaders(policies)
        private static int? ResolveLocal(ILocalReferenceOperation reference, IParameterSymbol lambdaParameter, ISet<ILocalSymbol> visited)
        {
            var local = reference.Local;
            if (local.DeclaringSyntaxReferences.Length != 1 || !visited.Add(local))
                return null;

            var declarator = local.DeclaringSyntaxReferences[0].GetSyntax() as VariableDeclaratorSyntax;
            var initializer = declarator?.Initializer?.Value;
            var model = AG0062HostingSymbols.ModelOf(reference);
            if (initializer == null || model == null || model.SyntaxTree != declarator.SyntaxTree
                || AG0062HostingSymbols.IsAssignedAgain(declarator, local, model))
                return null;

            var initial = Resolve(model.GetOperation(initializer), lambdaParameter, visited);
            if (!initial.HasValue)
                return null;

            // Builder calls made on the local after its declaration (a conditional call counts as well).
            var flags = initial.Value;
            var scope = AG0062HostingSymbols.ScopeOf(declarator);
            foreach (var node in scope.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                var invocation = model.GetOperation(node) as IInvocationOperation;
                if (invocation != null && IsPolicyMethod(invocation.TargetMethod) && ChainStartsAtLocal(invocation, local))
                    flags |= MethodFlags(invocation.TargetMethod.Name);
            }

            return flags;
        }

        private static bool ChainStartsAtLocal(IInvocationOperation invocation, ILocalSymbol local)
        {
            var current = Unwrap(ReceiverOf(invocation));
            while (current is IInvocationOperation inner && IsPolicyMethod(inner.TargetMethod))
                current = Unwrap(ReceiverOf(inner));

            return current is ILocalReferenceOperation reference && SymbolEqualityComparer.Default.Equals(reference.Local, local);
        }

        private static IOperation ReceiverOf(IInvocationOperation invocation)
        {
            if (invocation.Instance != null)
                return invocation.Instance;

            foreach (var argument in invocation.Arguments)
            {
                if (argument.Parameter != null && argument.Parameter.Ordinal == 0)
                    return argument.Value;
            }

            return null;
        }

        private static bool IsCollection(ITypeSymbol type)
        {
            return type != null && type.Name == CollectionType && type.ContainingAssembly?.Name == Package;
        }

        private static IOperation Unwrap(IOperation operation)
        {
            while (operation is IConversionOperation conversion)
                operation = conversion.Operand;
            return operation;
        }
    }
}
