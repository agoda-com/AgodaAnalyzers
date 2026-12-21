using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Agoda.Analyzers.AgodaCustom
{
    /// <summary>
    /// Symbol checks for AG0062. A framework type or method is recognised by namespace, name and defining assembly, never by
    /// the spelling at the call site, so a look-alike declared in the analysed code does not count.
    /// <para>
    /// This is a private copy of the framework-assembly check in <c>AspNetCoreSymbols</c>, which keeps that check private.
    /// Unlike it, the assembly named exactly <c>Microsoft.AspNetCore</c> (where <c>WebApplication</c> and
    /// <c>WebApplicationBuilder</c> are defined) is accepted too.
    /// </para>
    /// </summary>
    internal static class AG0062HostingSymbols
    {
        private static readonly byte[] FrameworkPublicKeyToken = { 0xad, 0xb9, 0x79, 0x38, 0x29, 0xdd, 0xae, 0x60 };

        public const string BuilderNamespace = "Microsoft.AspNetCore.Builder";
        public const string DependencyInjectionNamespace = "Microsoft.Extensions.DependencyInjection";
        public const string HostingNamespace = "Microsoft.Extensions.Hosting";
        public const string WebHostingNamespace = "Microsoft.AspNetCore.Hosting";
        public const string HttpNamespace = "Microsoft.AspNetCore.Http";
        public const string HeadersNamespace = "Microsoft.Net.Http.Headers";

        // Mirrors AspNetCoreSymbols.IsFrameworkAssembly, which is private there (the Helpers files are not edited by this rule).
        /// <summary>
        /// True for an assembly named <c>Microsoft.AspNetCore</c>, <c>Microsoft.AspNetCore.*</c>, <c>Microsoft.Net.Http.Headers</c> or <c>Microsoft.Extensions.*</c>
        /// that carries the Microsoft public key token <c>adb9793829ddae60</c>.
        /// </summary>
        public static bool IsFrameworkAssembly(IAssemblySymbol assembly)
        {
            var name = assembly?.Name;
            if (name == null)
                return false;

            var nameMatches = name == "Microsoft.AspNetCore"
                              || name == "Microsoft.Net.Http.Headers"
                              || name.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal)
                              || name.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal);
            if (!nameMatches)
                return false;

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

        /// <summary>True when <paramref name="type"/> is the framework type <paramref name="namespaceName"/>.<paramref name="name"/>.</summary>
        public static bool IsFrameworkType(ITypeSymbol type, string namespaceName, string name)
        {
            return type != null
                   && type.Name == name
                   && IsFrameworkAssembly(type.ContainingAssembly)
                   && IsInNamespace(type.ContainingNamespace, namespaceName);
        }

        /// <summary>True when <paramref name="type"/> is, derives from or implements the framework type.</summary>
        public static bool IsOrInheritsFrom(ITypeSymbol type, string namespaceName, string name)
        {
            for (var t = type; t != null; t = t.BaseType)
            {
                if (IsFrameworkType(t, namespaceName, name))
                    return true;
            }

            if (type != null)
            {
                foreach (var @interface in type.AllInterfaces)
                {
                    if (IsFrameworkType(@interface, namespaceName, name))
                        return true;
                }
            }

            return false;
        }

        /// <summary>True when <paramref name="method"/> is declared in the framework, in the namespace <paramref name="namespaceName"/>.</summary>
        public static bool IsFrameworkMethodIn(IMethodSymbol method, string namespaceName)
        {
            return method != null
                   && IsFrameworkAssembly(method.ContainingAssembly)
                   && IsInNamespace(method.ContainingType?.ContainingNamespace, namespaceName);
        }

        /// <summary>True when <paramref name="method"/> is defined in the assembly named <paramref name="assemblyName"/>.</summary>
        public static bool IsFromAssembly(IMethodSymbol method, string assemblyName)
        {
            return method?.ContainingAssembly?.Name == assemblyName;
        }

        // The public key tokens of the .NET base class library assemblies (System.Private.CoreLib, System.*, netstandard, mscorlib).
        private static readonly string[] BclPublicKeyTokens = { "b03f5f7f11d50a3a", "7cec85d7bea7798e", "cc7b13ffcd2ddd51", "b77a5c561934e089" };

        /// <summary>True when <paramref name="type"/> is the base class library type <paramref name="namespaceName"/>.<paramref name="name"/>.</summary>
        public static bool IsBclType(ITypeSymbol type, string namespaceName, string name)
        {
            if (type == null || type.Name != name || !IsInNamespace(type.ContainingNamespace, namespaceName))
                return false;

            var token = type.ContainingAssembly?.Identity.PublicKeyToken ?? default(System.Collections.Immutable.ImmutableArray<byte>);
            if (token.IsDefaultOrEmpty)
                return false;

            var hex = BitConverter.ToString(token.ToArray()).Replace("-", string.Empty).ToLowerInvariant();
            return Array.IndexOf(BclPublicKeyTokens, hex) >= 0;
        }

        /// <summary>The semantic model of the operation tree <paramref name="operation"/> belongs to (set on the tree root).</summary>
        public static SemanticModel ModelOf(IOperation operation)
        {
            for (var current = operation; current != null; current = current.Parent)
            {
                if (current.SemanticModel != null)
                    return current.SemanticModel;
            }

            return null;
        }

        /// <summary>The member (or the compilation unit, for top-level statements) that contains <paramref name="node"/>.</summary>
        public static SyntaxNode ScopeOf(SyntaxNode node)
        {
            // A top-level statement is a member of its own: the scope of top-level code is the whole compilation unit.
            return node.Ancestors().FirstOrDefault(n => (n is MemberDeclarationSyntax && !(n is GlobalStatementSyntax)) || n is CompilationUnitSyntax);
        }

        /// <summary>
        /// True when the local declared by <paramref name="declarator"/> is assigned again, or passed by ref or out,
        /// anywhere in the member that declares it. Such a local is not a reliable alias.
        /// </summary>
        public static bool IsAssignedAgain(VariableDeclaratorSyntax declarator, ILocalSymbol local, SemanticModel model)
        {
            var scope = ScopeOf(declarator);
            if (scope == null)
                return true;

            foreach (var node in scope.DescendantNodes())
            {
                ExpressionSyntax target = null;
                if (node is AssignmentExpressionSyntax assignment)
                    target = assignment.Left;
                else if (node is ArgumentSyntax argument && !argument.RefOrOutKeyword.IsKind(SyntaxKind.None))
                    target = argument.Expression;

                if (target is IdentifierNameSyntax identifier
                    && identifier.Identifier.ValueText == local.Name
                    && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(identifier).Symbol, local))
                    return true;
            }

            return false;
        }

        private static bool IsInNamespace(INamespaceSymbol ns, string namespaceName)
        {
            var parts = namespaceName.Split('.');
            for (var i = parts.Length - 1; i >= 0; i--)
            {
                if (ns == null || ns.IsGlobalNamespace || ns.Name != parts[i])
                    return false;
                ns = ns.ContainingNamespace;
            }

            return ns == null || ns.IsGlobalNamespace;
        }
    }
}
