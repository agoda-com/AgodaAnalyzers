using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Agoda.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Agoda.Analyzers.AgodaCustom
{
    /// <summary>
    /// Flags MVC controller actions that allow anonymous access (<c>[AllowAnonymous]</c> on the action, on the controller or
    /// on a base controller) unless every route of the action has a segment from the configured allow-list and the action
    /// accepts only GET, HEAD and OPTIONS. Controllers only: Minimal API endpoints and SignalR hubs are out of scope.
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class AG0056AnonymousEndpointsMustBeAllowListed : DiagnosticAnalyzer
    {
        public const string DIAGNOSTIC_ID = "AG0056";

        private static readonly LocalizableString Title = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0056Title),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString MessageFormat = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0056MessageFormat),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString Description = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0056Description),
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
            .Add(AnalyzerConstants.KEY_TECH_DEBT_IN_MINUTES, "30");

        // Allow-listed anonymous routes may only answer the read-only verbs. Any other verb, including WebDAV
        // methods such as PROPPATCH, is a write the allow-list must not cover.
        private static readonly HashSet<string> ReadOnlyVerbs = new HashSet<string>(StringComparer.Ordinal)
        {
            "GET", "HEAD", "OPTIONS",
        };

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
            ImmutableArray.Create(Descriptor);

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(compilationContext =>
            {
                // An action inherited by several controllers is one declaration, so it is reported once.
                var reported = new ConcurrentDictionary<(SyntaxTree Tree, int Start, string Name), bool>();
                compilationContext.RegisterSymbolAction(
                    symbolContext => AnalyzeNamedType(symbolContext, reported),
                    SymbolKind.NamedType);
            });
        }

        private static void AnalyzeNamedType(
            SymbolAnalysisContext context,
            ConcurrentDictionary<(SyntaxTree Tree, int Start, string Name), bool> reported)
        {
            var controller = (INamedTypeSymbol)context.Symbol;
            if (!AspNetCoreSymbols.IsControllerType(controller))
                return;

            foreach (var action in AspNetCoreSymbols.GetActionMethods(controller))
            {
                context.CancellationToken.ThrowIfCancellationRequested();

                var attributes = AspNetCoreSymbols.GetEffectiveAttributes(action, controller);
                if (!attributes.Any(AspNetCoreSymbols.IsAllowAnonymous))
                    continue;

                var location = GetReportLocation(action, controller);
                if (location == null || location.SourceTree == null)
                    continue;

                var reason = GetViolation(context, action, controller, location.SourceTree);
                if (reason == null)
                    continue;

                // The key is added only for a violation, so a controller that allow-lists the inherited action's route
                // never hides the report of another controller that does not.
                if (!reported.TryAdd((location.SourceTree, location.SourceSpan.Start, action.Name), true))
                    continue;

                context.ReportDiagnostic(Diagnostic.Create(
                    Descriptor,
                    location,
                    Props,
                    $"{controller.Name}.{action.Name}",
                    reason));
            }
        }

        /// <summary>
        /// Why the anonymous action is not allowed, or null when it is an allow-listed read-only endpoint. The allow-list is
        /// read for the file the diagnostic is reported in, so a per-file .editorconfig applies to partial controllers. A
        /// malformed option is not an error here: the default list is used, and the reason says so.
        /// </summary>
        private static string GetViolation(SymbolAnalysisContext context, IMethodSymbol action, INamedTypeSymbol controller, SyntaxTree tree)
        {
            var routeAttributes = GetRouteAttributes(action);

            // The helpers read an [AcceptVerbs] whose method list is a null array as an uninitialised array and fail.
            if (routeAttributes.Any(HasNullVerbArray))
                return "its HTTP methods cannot be read from [AcceptVerbs]";

            // Each route (selector) of the action has its own verbs: a route without a verb attribute accepts every verb.
            var selectors = GetSelectors(routeAttributes);
            var verbSets = selectors.Select(selector => selector.Verbs).ToList();
            if (verbSets.Count == 0 || verbSets.Any(verbs => verbs.Count == 0))
                return "it has a route with no HTTP method constraint, so it also accepts POST, PUT, PATCH and DELETE";

            var disallowed = verbSets.SelectMany(verbs => verbs).FirstOrDefault(verb => !ReadOnlyVerbs.Contains(verb));
            if (disallowed != null)
                return $"it accepts {disallowed}, and only GET, HEAD and OPTIONS can be allow-listed";

            var templates = GetTemplates(action, controller, routeAttributes, selectors);
            if (templates.IsEmpty)
                return "its route is not declared with route attributes, so no allow-listed segment can match";

            var wellFormed = RuleOptions.TryGetList(
                context.Options,
                tree,
                RuleOptions.Keys.Ag0056AnonymousRouteAllowList,
                RuleOptions.Defaults.Ag0056AnonymousRouteAllowList,
                out var allowList,
                out var error);

            foreach (var template in templates)
            {
                if (!HasAllowListedSegment(template, allowList))
                {
                    var reason = $"route '{template}' has no segment in {RuleOptions.Keys.Ag0056AnonymousRouteAllowList}";
                    return wellFormed ? reason : $"{reason}. The option is invalid and the default list was used: {error}";
                }
            }

            return null;
        }

        // The route templates of the action. The shared helper expands the [action] token with the method name, but MVC
        // drops a trailing "Async" from an action name first (SuppressAsyncSuffixInActionNames is on by default), so
        // [HttpGet("[action]")] on HealthAsync is the route "Health". An [ActionName] is used as written. Only when a
        // template has the token and the suffix applies are the templates built here, with the shortened name substituted
        // into the token and nothing else changed; otherwise the helper's templates are used.
        private static ImmutableArray<string> GetTemplates(
            IMethodSymbol action,
            INamedTypeSymbol controller,
            ImmutableArray<AttributeData> routeAttributes,
            List<(string Template, List<string> Verbs)> selectors)
        {
            const string suffix = "Async";
            if (action.Name.Length <= suffix.Length
                || !action.Name.EndsWith(suffix, StringComparison.Ordinal)
                || HasActionName(action)
                || !UsesActionToken(routeAttributes, controller))
            {
                return AspNetCoreSymbols.GetRouteTemplates(action, controller);
            }

            var actionName = action.Name.Substring(0, action.Name.Length - suffix.Length);
            var controllerName = controller.Name;
            const string controllerSuffix = "Controller";
            if (controllerName.EndsWith(controllerSuffix, StringComparison.OrdinalIgnoreCase) && controllerName.Length > controllerSuffix.Length)
                controllerName = controllerName.Substring(0, controllerName.Length - controllerSuffix.Length);

            // The templates of the nearest class that declares any, as MVC takes them.
            var classTemplates = new List<string>();
            for (var type = controller; type != null && classTemplates.Count == 0; type = type.BaseType)
            {
                foreach (var attribute in type.GetAttributes().Where(IsRouteProvider))
                {
                    var classTemplate = TemplateOf(attribute);
                    if (classTemplate != null && !classTemplates.Contains(classTemplate))
                        classTemplates.Add(classTemplate);
                }
            }

            var result = new List<string>();
            foreach (var (selectorTemplate, _) in selectors)
            {
                var template = selectorTemplate == null ? null : ExpandTokens(selectorTemplate, controllerName, actionName);
                if (template != null && (IsAbsolute(selectorTemplate) || classTemplates.Count == 0))
                {
                    if (!result.Contains(template))
                        result.Add(template);
                    continue;
                }

                // A selector without a template is the controller prefix alone.
                foreach (var classTemplate in classTemplates)
                {
                    var prefix = ExpandTokens(classTemplate, controllerName, actionName);
                    var combined = template == null || template.Length == 0 ? prefix : prefix.Length == 0 ? template : prefix + "/" + template;
                    if (!result.Contains(combined))
                        result.Add(combined);
                }
            }

            return result.ToImmutableArray();
        }

        private static bool IsAbsolute(string template)
        {
            var trimmed = template.Trim();
            return trimmed.StartsWith("/", StringComparison.Ordinal) || trimmed.StartsWith("~/", StringComparison.Ordinal);
        }

        private static string ExpandTokens(string template, string controllerName, string actionName)
        {
            var trimmed = template.Trim();
            if (trimmed.StartsWith("~/", StringComparison.Ordinal))
                trimmed = trimmed.Substring(2);

            trimmed = Regex.Replace(trimmed, Regex.Escape("[controller]"), controllerName.Replace("$", "$$"), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            trimmed = Regex.Replace(trimmed, Regex.Escape("[action]"), actionName.Replace("$", "$$"), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return trimmed.Trim('/');
        }

        private static bool HasActionName(IMethodSymbol action)
        {
            for (var method = action; method != null; method = method.OverriddenMethod)
            {
                if (method.GetAttributes().Any(attribute => IsSelfOrBase(attribute.AttributeClass, "ActionNameAttribute")))
                    return true;
            }

            return false;
        }

        // Whether a route template that applies to the action, on the action or on its controller (or a base class), holds
        // the [action] token.
        private static bool UsesActionToken(ImmutableArray<AttributeData> routeAttributes, INamedTypeSymbol controller)
        {
            bool HasToken(AttributeData attribute) =>
                IsRouteProvider(attribute) && TemplateOf(attribute)?.IndexOf("[action]", StringComparison.OrdinalIgnoreCase) >= 0;

            if (routeAttributes.Any(HasToken))
                return true;

            for (var type = controller; type != null; type = type.BaseType)
            {
                if (type.GetAttributes().Any(HasToken))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// True when a literal segment of <paramref name="template"/> equals an allow-list entry. Segments that hold a route
        /// parameter, with or without a constraint, are not literal and never match: <c>{health}</c> is a parameter named
        /// like the entry, and the text of <c>{id:regex(^a/health$)}</c> is a pattern, not a path.
        /// </summary>
        private static bool HasAllowListedSegment(string template, ImmutableArray<string> allowList)
        {
            foreach (var segment in LiteralSegments(template))
            {
                foreach (var allowed in allowList)
                {
                    if (string.Equals(segment, allowed, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }

            return false;
        }

        // Splits a route template at the slashes outside parameters. A parameter runs from '{' to the matching '}'; inside it
        // a doubled brace is an escaped brace, and slashes belong to the constraint. Segments with a parameter are skipped.
        private static IEnumerable<string> LiteralSegments(string template)
        {
            var segment = new StringBuilder();
            var hasParameter = false;
            var inParameter = false;
            for (var i = 0; i < template.Length; i++)
            {
                var c = template[i];
                var doubled = i + 1 < template.Length && template[i + 1] == c;
                if (inParameter)
                {
                    if ((c == '{' || c == '}') && doubled)
                        i++;
                    else if (c == '}')
                        inParameter = false;
                }
                else if (c == '{' && !doubled)
                {
                    inParameter = true;
                    hasParameter = true;
                }
                else if (c == '/')
                {
                    if (!hasParameter && segment.Length > 0)
                        yield return segment.ToString();
                    segment.Clear();
                    hasParameter = false;
                }
                else
                {
                    if ((c == '{' || c == '}') && doubled)
                        i++;
                    segment.Append(c);
                }
            }

            if (!hasParameter && segment.Length > 0)
                yield return segment.ToString();
        }

        // ---- Route attributes and selectors, as the MVC application model builds them. The shared helpers expose the verbs
        // of an action only as one list, which hides a route without a verb behind the verbs of another route.

        private const string MvcNamespace = "Microsoft.AspNetCore.Mvc";

        private static readonly (string Name, string Verb)[] VerbAttributes =
        {
            ("HttpGetAttribute", "GET"),
            ("HttpPostAttribute", "POST"),
            ("HttpPutAttribute", "PUT"),
            ("HttpPatchAttribute", "PATCH"),
            ("HttpDeleteAttribute", "DELETE"),
            ("HttpHeadAttribute", "HEAD"),
            ("HttpOptionsAttribute", "OPTIONS"),
        };

        // The route attributes MVC uses for the action: its own, or those at the root of its override chain when it has none.
        private static ImmutableArray<AttributeData> GetRouteAttributes(IMethodSymbol action)
        {
            var own = action.GetAttributes().Where(IsRouteProvider).ToImmutableArray();
            if (!own.IsEmpty)
                return own;

            var root = action;
            while (root.OverriddenMethod != null)
                root = root.OverriddenMethod;

            return SymbolEqualityComparer.Default.Equals(root, action)
                ? own
                : root.GetAttributes().Where(IsRouteProvider).ToImmutableArray();
        }

        // The template and the verbs of each selector (route). An attribute with a template, an order or a name is a selector
        // of its own: a verb attribute with its own verbs, any other route attribute ([Route]) with the verbs of the
        // attributes that define nothing ([HttpGet]). When there is no route attribute of the second kind, the attributes
        // that define nothing form one selector together, without a template.
        private static List<(string Template, List<string> Verbs)> GetSelectors(ImmutableArray<AttributeData> routeAttributes)
        {
            var defining = routeAttributes.Where(attribute => !IsSilent(attribute)).ToList();
            var silentVerbs = new List<string>();
            var hasSilent = false;
            foreach (var attribute in routeAttributes.Where(IsSilent))
            {
                hasSilent = true;
                var verbs = VerbsOf(attribute);
                if (verbs != null)
                    silentVerbs.AddRange(verbs.Where(verb => !silentVerbs.Contains(verb)));
            }

            var selectors = new List<(string Template, List<string> Verbs)>();
            var hasPlainRoute = false;
            foreach (var attribute in defining)
            {
                var verbs = VerbsOf(attribute);
                hasPlainRoute |= verbs == null;
                selectors.Add((TemplateOf(attribute), verbs ?? silentVerbs));
            }

            if (hasSilent && !hasPlainRoute)
                selectors.Add((null, silentVerbs));

            return selectors;
        }

        private static bool IsRouteProvider(AttributeData attribute) =>
            attribute.AttributeClass != null
            && attribute.AttributeClass.AllInterfaces.Any(candidate =>
                IsFrameworkType(candidate, MvcNamespace + ".Routing", "IRouteTemplateProvider"));

        // A route attribute that defines nothing: no template, no order and no name.
        private static bool IsSilent(AttributeData attribute)
        {
            if (TemplateOf(attribute) != null)
                return false;

            return !attribute.NamedArguments.Any(named => (named.Key == "Order" || named.Key == "Name") && !named.Value.IsNull);
        }

        private static string TemplateOf(AttributeData attribute)
        {
            var constructor = attribute.AttributeConstructor;
            if (constructor != null)
            {
                for (var i = 0; i < constructor.Parameters.Length && i < attribute.ConstructorArguments.Length; i++)
                {
                    if (string.Equals(constructor.Parameters[i].Name, "template", StringComparison.OrdinalIgnoreCase)
                        && attribute.ConstructorArguments[i].Value is string fromConstructor)
                    {
                        return fromConstructor;
                    }
                }
            }

            var isAcceptVerbs = IsSelfOrBase(attribute.AttributeClass, "AcceptVerbsAttribute");
            foreach (var named in attribute.NamedArguments)
            {
                // [AcceptVerbs] exposes its template as Route, the other attributes as Template.
                if ((named.Key == "Template" || (isAcceptVerbs && named.Key == "Route")) && named.Value.Value is string fromProperty)
                    return fromProperty;
            }

            return null;
        }

        // The upper case verbs of a verb attribute; null when the attribute is not one ([Route]).
        private static List<string> VerbsOf(AttributeData attribute)
        {
            foreach (var (name, verb) in VerbAttributes)
            {
                if (IsSelfOrBase(attribute.AttributeClass, name))
                    return new List<string> { verb };
            }

            if (!IsSelfOrBase(attribute.AttributeClass, "AcceptVerbsAttribute"))
                return null;

            var verbs = new List<string>();
            foreach (var argument in attribute.ConstructorArguments)
            {
                foreach (var value in StringValues(argument))
                {
                    var upper = value.ToUpperInvariant();
                    if (!verbs.Contains(upper))
                        verbs.Add(upper);
                }
            }

            return verbs;
        }

        private static IEnumerable<string> StringValues(TypedConstant constant)
        {
            if (constant.Kind == TypedConstantKind.Array)
            {
                if (constant.IsNull)
                    yield break;

                foreach (var element in constant.Values)
                {
                    foreach (var value in StringValues(element))
                        yield return value;
                }
            }
            else if (constant.Value is string text && text.Length > 0)
            {
                yield return text;
            }
        }

        private static bool HasNullVerbArray(AttributeData attribute) =>
            IsSelfOrBase(attribute.AttributeClass, "AcceptVerbsAttribute")
            && attribute.ConstructorArguments.Any(argument => argument.Kind == TypedConstantKind.Array && argument.IsNull);

        private static bool IsSelfOrBase(INamedTypeSymbol type, string name)
        {
            for (var candidate = type; candidate != null; candidate = candidate.BaseType)
            {
                if (IsFrameworkType(candidate, MvcNamespace, name))
                    return true;
            }

            return false;
        }

        // A type of an ASP.NET Core assembly: the namespace and name match and the defining assembly is a Microsoft
        // ASP.NET Core or Microsoft.Extensions assembly with the Microsoft public key token.
        private static bool IsFrameworkType(INamedTypeSymbol type, string @namespace, string name) =>
            type.Name == name
            && type.ContainingNamespace?.ToDisplayString() == @namespace
            && IsFrameworkAssembly(type.ContainingAssembly);

        private static readonly string[] FrameworkAssemblyPrefixes = { "Microsoft.AspNetCore.", "Microsoft.Extensions." };
        private static readonly byte[] FrameworkPublicKeyToken = { 0xad, 0xb9, 0x79, 0x38, 0x29, 0xdd, 0xae, 0x60 };

        private static bool IsFrameworkAssembly(IAssemblySymbol assembly)
        {
            var name = assembly?.Name;
            if (name == null || !FrameworkAssemblyPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)))
                return false;

            var token = assembly.Identity.PublicKeyToken;
            return !token.IsDefault && token.SequenceEqual(FrameworkPublicKeyToken);
        }

        // The [AllowAnonymous] attribute when it is written on the action itself; otherwise the action name (the attribute
        // is on the controller or a base type, or on a method the action overrides). An action declared in metadata has no
        // source of its own, so the diagnostic goes on the controller.
        private static Location GetReportLocation(IMethodSymbol action, INamedTypeSymbol controller)
        {
            var own = action.GetAttributes().FirstOrDefault(AspNetCoreSymbols.IsAllowAnonymous);
            var attributeSyntax = own?.ApplicationSyntaxReference?.GetSyntax();
            if (attributeSyntax != null)
                return attributeSyntax.GetLocation();

            var declared = action.Locations.FirstOrDefault(location => location.IsInSource);
            return declared ?? controller.Locations.FirstOrDefault(location => location.IsInSource);
        }
    }
}
