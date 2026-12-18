using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Agoda.Analyzers.Helpers
{
    /// <summary>
    /// Semantic-model helpers for analyzers that reason about ASP.NET Core MVC controllers, their actions, routing,
    /// authorization attributes and request binding. They follow ASP.NET Core 8 MVC semantics.
    /// <para>
    /// Everything is resolved through <see cref="ISymbol"/> (namespace, type name, defining assembly, base types and
    /// interfaces), never through the spelling of an attribute in source. A framework type is recognised only when it is
    /// defined in a <c>Microsoft.AspNetCore.*</c> or <c>Microsoft.Extensions.*</c> assembly that carries the Microsoft
    /// public key token <c>adb9793829ddae60</c>, so a type with the same full name declared in the analysed code (or in an
    /// assembly that only borrows the name) is not the framework type. The one name based check is the documented legacy
    /// fallback in <see cref="IsControllerType"/>. Minimal API endpoints and SignalR hubs are out of scope.
    /// </para>
    /// <para>
    /// Known limitation: route attributes are read from the arguments written at the use site. A custom attribute
    /// class that sets <c>Template</c>, <c>Name</c> or <c>Order</c> inside its own constructor, instead of taking them as
    /// constructor or named arguments, is invisible to these helpers: its template is not reported, and it is treated as
    /// a route attribute that defines nothing.
    /// </para>
    /// </summary>
    internal static class AspNetCoreSymbols
    {
        /// <summary>How many levels of properties <see cref="GetRequestBoundTypes"/> follows below a bound type.</summary>
        private const int MaxPropertyDepth = 3;

        private sealed class KnownType
        {
            private readonly string[] _namespaceParts;
            private readonly string _name;

            /// <summary>
            /// A type is identified by namespace, name and the framework assembly that defines it: a type with the same full
            /// name declared in the code under analysis (or in any other assembly) is not the framework type.
            /// </summary>
            public KnownType(string @namespace, string name)
            {
                _namespaceParts = @namespace.Split('.');
                _name = name;
            }

            public bool Matches(ITypeSymbol type)
            {
                if (type == null || type.Name != _name || !IsFrameworkAssembly(type.ContainingAssembly))
                    return false;

                return IsInNamespace(type.ContainingNamespace, _namespaceParts);
            }

            public bool IsSelfOrBaseOf(ITypeSymbol type)
            {
                for (var t = type; t != null; t = t.BaseType)
                {
                    if (Matches(t))
                        return true;
                }

                return false;
            }

            public bool IsImplementedBy(ITypeSymbol type)
            {
                if (type == null)
                    return false;
                if (Matches(type))
                    return true;
                foreach (var @interface in type.AllInterfaces)
                {
                    if (Matches(@interface))
                        return true;
                }

                return false;
            }
        }

        // Assemblies the framework types are defined in (Microsoft.AspNetCore.Mvc.Core, Microsoft.AspNetCore.Authorization, ...).
        // They must also be signed with the Microsoft public key token, so that an assembly that only borrows the name does not count.
        private static readonly string[] FrameworkAssemblyPrefixes = { "Microsoft.AspNetCore.", "Microsoft.Extensions." };
        private static readonly byte[] FrameworkPublicKeyToken = { 0xad, 0xb9, 0x79, 0x38, 0x29, 0xdd, 0xae, 0x60 };

        private const string MvcNamespace = "Microsoft.AspNetCore.Mvc";
        private const string AuthorizationNamespace = "Microsoft.AspNetCore.Authorization";

        private static readonly KnownType ControllerBase = new KnownType(MvcNamespace, "ControllerBase");
        private static readonly KnownType ControllerAttribute = new KnownType(MvcNamespace, "ControllerAttribute");
        private static readonly KnownType NonControllerAttribute = new KnownType(MvcNamespace, "NonControllerAttribute");
        private static readonly KnownType NonActionAttribute = new KnownType(MvcNamespace, "NonActionAttribute");
        private static readonly KnownType ActionNameAttribute = new KnownType(MvcNamespace, "ActionNameAttribute");
        private static readonly KnownType AuthorizeData = new KnownType(AuthorizationNamespace, "IAuthorizeData");
        private static readonly KnownType AllowAnonymous = new KnownType(AuthorizationNamespace, "IAllowAnonymous");
        private static readonly KnownType RouteTemplateProvider = new KnownType("Microsoft.AspNetCore.Mvc.Routing", "IRouteTemplateProvider");
        private static readonly KnownType AcceptVerbsAttribute = new KnownType(MvcNamespace, "AcceptVerbsAttribute");

        private static readonly KnownType ApiControllerAttribute = new KnownType(MvcNamespace, "ApiControllerAttribute");

        private static readonly KnownType[] BodyBindingAttributes =
        {
            new KnownType(MvcNamespace, "FromBodyAttribute"),
        };

        private static readonly KnownType[] ExplicitBindingAttributes =
        {
            new KnownType(MvcNamespace, "FromBodyAttribute"),
            new KnownType(MvcNamespace, "FromQueryAttribute"),
            new KnownType(MvcNamespace, "FromFormAttribute"),
        };

        // The only binding sources that keep a complex parameter from being bound as a model (D3). Any other binding
        // attribute, [ModelBinder] included, still binds the parameter's type, so it is not listed.
        private static readonly KnownType[] OtherBindingAttributes =
        {
            new KnownType(MvcNamespace, "FromRouteAttribute"),
            new KnownType(MvcNamespace, "FromHeaderAttribute"),
            new KnownType(MvcNamespace, "FromServicesAttribute"),
            new KnownType("Microsoft.Extensions.DependencyInjection", "FromKeyedServicesAttribute"),
        };

        private static readonly (KnownType Attribute, string Verb)[] VerbAttributes =
        {
            (new KnownType(MvcNamespace, "HttpGetAttribute"), "GET"),
            (new KnownType(MvcNamespace, "HttpPostAttribute"), "POST"),
            (new KnownType(MvcNamespace, "HttpPutAttribute"), "PUT"),
            (new KnownType(MvcNamespace, "HttpPatchAttribute"), "PATCH"),
            (new KnownType(MvcNamespace, "HttpDeleteAttribute"), "DELETE"),
            (new KnownType(MvcNamespace, "HttpHeadAttribute"), "HEAD"),
            (new KnownType(MvcNamespace, "HttpOptionsAttribute"), "OPTIONS"),
        };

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

        private static bool IsInNamespace(INamespaceSymbol ns, string[] namespaceParts)
        {
            for (var i = namespaceParts.Length - 1; i >= 0; i--)
            {
                if (ns == null || ns.IsGlobalNamespace || ns.Name != namespaceParts[i])
                    return false;
                ns = ns.ContainingNamespace;
            }

            return ns == null || ns.IsGlobalNamespace;
        }

        /// <summary>
        /// True when <paramref name="type"/> is a public, non-abstract, non-static, non-nested, closed class that MVC would
        /// treat as a controller: it derives from <c>ControllerBase</c>, has <c>[Controller]</c> (including
        /// <c>[ApiController]</c>, which derives from it) on itself or a base type, or (legacy fallback, the only name
        /// based check) its name ends in <c>Controller</c>, ignoring case. <c>[NonController]</c> opts out, on the type
        /// itself or on any base type: the attribute is inherited, and MVC looks it up with <c>inherit: true</c>, so the
        /// concrete and abstract subclasses of a <c>[NonController]</c> class are not controllers either, and neither are
        /// their actions (<see cref="GetActionMethods"/> is empty for them). Abstract and non-public base classes are
        /// not controllers; their actions belong to the concrete controllers that derive from them (see
        /// <see cref="GetActionMethods"/>). The cheap shape checks run before any attribute is read.
        /// </summary>
        public static bool IsControllerType(INamedTypeSymbol type)
        {
            if (type == null
                || type.TypeKind != TypeKind.Class
                || type.DeclaredAccessibility != Accessibility.Public
                || type.IsAbstract
                || type.IsStatic
                || type.ContainingType != null
                || HasOpenGenericParameters(type))
            {
                return false;
            }

            if (!ControllerBase.IsSelfOrBaseOf(type.BaseType)
                && !type.Name.EndsWith("Controller", StringComparison.OrdinalIgnoreCase)
                && !HasControllerAttribute(type))
            {
                return false;
            }

            return !HasNonControllerAttribute(type);
        }

        /// <summary>
        /// True for a public, non-static, non-abstract, non-generic ordinary method declared on a controller type.
        /// <c>[NonAction]</c> on the method or on a method it overrides hides it, and so do <c>object</c> overrides
        /// (<c>ToString</c>, <c>Equals</c>, <c>GetHashCode</c>) and <c>IDisposable.Dispose()</c>. A method declared on
        /// an abstract base class is not an action of that class; use <see cref="GetActionMethods"/> on the concrete controller.
        /// </summary>
        public static bool IsActionMethod(IMethodSymbol method)
        {
            return method != null && IsControllerType(method.ContainingType) && IsActionCandidate(method);
        }

        /// <summary>
        /// The action methods of the concrete controller <paramref name="controller"/>, including the ones it inherits
        /// from abstract, non-public or generic base classes (a generic base is seen with its type arguments substituted).
        /// A method that is overridden further down is reported once, as the override from the most derived class; an
        /// override marked <c>[NonAction]</c> hides the method it overrides too. A base method that a derived class hides
        /// with <c>new</c> is not overridden: it stays an action of its own, as it does in MVC (reflection only drops
        /// overridden methods), so both are reported. Framework base classes such as <c>ControllerBase</c> contribute
        /// nothing. Empty when <paramref name="controller"/> is not a controller (see <see cref="IsControllerType"/>).
        /// </summary>
        public static ImmutableArray<IMethodSymbol> GetActionMethods(INamedTypeSymbol controller)
        {
            if (!IsControllerType(controller))
                return ImmutableArray<IMethodSymbol>.Empty;

            var actions = ImmutableArray.CreateBuilder<IMethodSymbol>();
            var overridden = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
            for (var type = controller; type != null && type.SpecialType != SpecialType.System_Object && !IsFrameworkAssembly(type.ContainingAssembly); type = type.BaseType)
            {
                foreach (var member in type.GetMembers())
                {
                    if (!(member is IMethodSymbol method)
                        || method.MethodKind != MethodKind.Ordinary
                        || method.DeclaredAccessibility != Accessibility.Public
                        || method.IsStatic)
                    {
                        continue;
                    }

                    if (!overridden.Contains(method) && IsActionCandidate(method))
                        actions.Add(method);

                    // Only the override chain removes a base method; a method hidden with `new` is a different method.
                    for (var baseMethod = method.OverriddenMethod; baseMethod != null; baseMethod = baseMethod.OverriddenMethod)
                        overridden.Add(baseMethod);
                }
            }

            return actions.ToImmutable();
        }

        /// <summary>
        /// The attributes on <paramref name="action"/> and on the methods it overrides, followed by the attributes of
        /// its declaring type and of every base type up to, but not including, <c>System.Object</c>. Attributes taken
        /// from an overridden method or a base type are included only when their <c>AttributeUsage.Inherited</c> is
        /// true, which is the default.
        /// </summary>
        public static ImmutableArray<AttributeData> GetEffectiveAttributes(IMethodSymbol action)
        {
            return action == null ? ImmutableArray<AttributeData>.Empty : GetEffectiveAttributes(action, action.ContainingType);
        }

        /// <summary>
        /// Like <see cref="GetEffectiveAttributes(IMethodSymbol)"/>, for an action inherited by <paramref name="controller"/>:
        /// the type attributes come from <paramref name="controller"/> and its base types, not from the class that
        /// declares the method. Use it with the methods returned by <see cref="GetActionMethods"/>.
        /// </summary>
        public static ImmutableArray<AttributeData> GetEffectiveAttributes(IMethodSymbol action, INamedTypeSymbol controller)
        {
            if (action == null)
                return ImmutableArray<AttributeData>.Empty;

            var builder = ImmutableArray.CreateBuilder<AttributeData>();
            AddAttributes(builder, action.GetAttributes(), inheritedOnly: false);
            for (var method = action.OverriddenMethod; method != null; method = method.OverriddenMethod)
                AddAttributes(builder, method.GetAttributes(), inheritedOnly: true);

            if (controller != null && controller.SpecialType != SpecialType.System_Object)
            {
                AddAttributes(builder, controller.GetAttributes(), inheritedOnly: false);
                for (var type = controller.BaseType; type != null && type.SpecialType != SpecialType.System_Object; type = type.BaseType)
                    AddAttributes(builder, type.GetAttributes(), inheritedOnly: true);
            }

            return builder.ToImmutable();
        }

        /// <summary>The attribute class implements <c>Microsoft.AspNetCore.Authorization.IAuthorizeData</c>.</summary>
        public static bool IsAuthorizeData(AttributeData attribute) =>
            AuthorizeData.IsImplementedBy(attribute?.AttributeClass);

        /// <summary>The attribute class implements <c>Microsoft.AspNetCore.Authorization.IAllowAnonymous</c>.</summary>
        public static bool IsAllowAnonymous(AttributeData attribute) =>
            AllowAnonymous.IsImplementedBy(attribute?.AttributeClass);

        /// <summary>
        /// The HTTP verbs the action responds to, upper case, in declaration order: <c>[HttpGet]</c> and friends (including
        /// attributes derived from them) and <c>[AcceptVerbs]</c>, taken from the action's effective route attributes (see
        /// <see cref="GetRouteTemplates(IMethodSymbol)"/>). Empty when there are none, which means any verb.
        /// </summary>
        public static ImmutableArray<string> GetHttpVerbs(IMethodSymbol action)
        {
            if (action == null)
                return ImmutableArray<string>.Empty;

            var verbs = new List<string>();
            foreach (var attribute in GetEffectiveRouteAttributes(action))
            {
                foreach (var verb in VerbsOf(attribute) ?? new List<string>())
                    AddDistinct(verbs, verb);
            }

            return verbs.ToImmutableArray();
        }

        /// <summary>
        /// The route templates of the action, as MVC builds them (<c>DefaultApplicationModelProvider</c>): the templates of the
        /// nearest class that declares route attributes (the declaring class, then its base classes) combined with the
        /// templates of each selector of the action. A template starting with <c>/</c> or <c>~/</c> replaces the class
        /// template. Results have no leading or trailing slash and the <c>[controller]</c> and <c>[action]</c> tokens replaced,
        /// in selector order, then class template order.
        /// <para>
        /// The action's route attributes are those declared on the method; when it declares none, those of the method it
        /// overrides at the root of the override chain. An override with no route attributes inherits them, an override with
        /// any (<c>[Route]</c>, <c>[HttpX]</c> or <c>[AcceptVerbs]</c>) replaces all of them, verbs included.
        /// </para>
        /// <para>
        /// Selectors: every attribute that defines a route (a template, an order or a name) is a selector of its own. Route
        /// attributes that define nothing (<c>[HttpGet]</c>) are grouped into the selector of a route attribute that is not a
        /// verb attribute (<c>[HttpGet]</c> with <c>[Route("search")]</c> is one selector: search, GET); otherwise they make one
        /// more selector without a template of its own (<c>[HttpGet]</c> next to <c>[HttpPost("search")]</c> is two selectors:
        /// search with POST, and the controller prefix alone with GET). Empty when neither the class nor the action declares a
        /// template.
        /// </para>
        /// </summary>
        public static ImmutableArray<string> GetRouteTemplates(IMethodSymbol action)
        {
            return action == null ? ImmutableArray<string>.Empty : GetRouteTemplates(action, action.ContainingType);
        }

        /// <summary>
        /// Like <see cref="GetRouteTemplates(IMethodSymbol)"/>, for an action inherited by <paramref name="controller"/>: the
        /// class templates are searched from <paramref name="controller"/> up through its base classes, and
        /// <c>[controller]</c> is replaced with the name of <paramref name="controller"/>. Use it with the methods returned
        /// by <see cref="GetActionMethods"/>.
        /// </summary>
        public static ImmutableArray<string> GetRouteTemplates(IMethodSymbol action, INamedTypeSymbol controller)
        {
            if (action == null)
                return ImmutableArray<string>.Empty;

            var classTemplates = new List<string>();
            for (var type = controller; type != null && classTemplates.Count == 0; type = type.BaseType)
                classTemplates.AddRange(TemplatesOf(type.GetAttributes()));

            var controllerName = controller?.Name ?? string.Empty;
            const string controllerSuffix = "Controller";
            if (controllerName.EndsWith(controllerSuffix, StringComparison.OrdinalIgnoreCase) && controllerName.Length > controllerSuffix.Length)
                controllerName = controllerName.Substring(0, controllerName.Length - controllerSuffix.Length);

            var actionName = EffectiveActionName(action);
            var result = new List<string>();
            foreach (var selectorTemplate in SelectorTemplates(GetEffectiveRouteAttributes(action)))
            {
                var template = selectorTemplate == null ? null : Normalize(selectorTemplate, controllerName, actionName);

                if (template != null && (IsAbsolute(selectorTemplate) || classTemplates.Count == 0))
                {
                    AddDistinct(result, template);
                    continue;
                }

                // A selector without a template is the controller prefix alone; without a prefix it is not attribute routed.
                foreach (var classTemplate in classTemplates)
                {
                    var prefix = Normalize(classTemplate, controllerName, actionName);
                    AddDistinct(result, template == null || template.Length == 0 ? prefix : prefix.Length == 0 ? template : prefix + "/" + template);
                }
            }

            return result.ToImmutableArray();
        }

        /// <summary>
        /// The types of the data the controllers of <paramref name="compilation"/> read from the request, for rules that
        /// need to know whether a type is reachable from the outside. It holds the type of every action parameter that is
        /// bound with <c>[FromBody]</c>, <c>[FromQuery]</c> or <c>[FromForm]</c>, and of every parameter that is a complex
        /// type without another binding attribute, plus, recursively to a depth of three levels below the bound type, the
        /// types of the public properties of those types and of their base classes.
        /// <para>
        /// A complex type is a class or struct (an interface only when it is named by an explicit binding attribute)
        /// that is neither a framework type nor a simple type. Only <c>[FromRoute]</c>, <c>[FromHeader]</c>,
        /// <c>[FromServices]</c> and <c>[FromKeyedServices]</c> keep a parameter out of the set; any other binding
        /// attribute, <c>[ModelBinder]</c> included, still binds the type of the parameter.
        /// </para>
        /// <para>
        /// Framework types are never stored and never followed, apart from what they carry. A type counts as framework
        /// when it comes from a referenced assembly (not from the compilation) and its top-level namespace is
        /// <c>System</c> or <c>Microsoft</c>. That is a namespace test only: <c>string</c>, <c>CancellationToken</c>,
        /// <c>HttpContext</c>, <c>IFormFile</c>, <c>ILogger&lt;T&gt;</c> are framework, but so is any type of a referenced
        /// third-party assembly that happens to live in a <c>System.*</c> or <c>Microsoft.*</c> namespace, while a
        /// third-party type in another namespace, such as a JSON DOM type (<c>Newtonsoft.Json.Linq.JObject</c>), is treated
        /// as a user type and stored. A type with such a namespace declared in the analysed code is the code's own type.
        /// </para>
        /// <para>
        /// Looked through, because they carry bound types: arrays, and the type arguments of every generic framework
        /// class or struct (<c>List&lt;T&gt;</c>, <c>Dictionary&lt;K, V&gt;</c>, <c>KeyValuePair&lt;K, V&gt;</c>,
        /// <c>ValueTuple&lt;...&gt;</c>, <c>Nullable&lt;T&gt;</c>, <c>JsonPatchDocument&lt;T&gt;</c>) and of every generic
        /// framework collection interface (<c>IEnumerable&lt;T&gt;</c>, ...). A generic framework interface that is not a
        /// collection (<c>ILogger&lt;T&gt;</c>) is a service, not data, and is not followed. The framework generic itself is
        /// never stored. A user type that implements <c>IEnumerable&lt;T&gt;</c> (<c>class Batch : List&lt;Item&gt;</c>,
        /// <c>PagedList&lt;T&gt; : List&lt;T&gt;</c>) is stored, and so are the element types, one level below it; its own
        /// properties are not followed, because neither MVC's collection binder nor a serializer binds them.
        /// Generic user types are stored as their <see cref="ISymbol.OriginalDefinition"/>, while the type arguments flow
        /// through their properties.
        /// </para>
        /// <para>
        /// Simple types: MVC binds a type as a single value, not as a model, when it has a type converter. A type counts as
        /// simple, is not stored and its properties are not followed, when it has <c>[TypeConverter]</c> on itself or a
        /// base type, declares a public static <c>bool TryParse(string, out T)</c> or
        /// <c>TryParse(string, IFormatProvider, out T)</c>, or implements <c>System.IParsable&lt;T&gt;</c>. This applies
        /// whenever MVC binds the type itself: a parameter without a binding attribute (an <c>[ApiController]</c> infers
        /// <c>[FromQuery]</c> for a simple type), <c>[FromQuery]</c>, <c>[FromForm]</c>, and the properties below them. It
        /// does not apply under <c>[FromBody]</c>, nor below a complex parameter of an <c>[ApiController]</c> (which infers
        /// <c>[FromBody]</c> for it), because the serializer reads the body and ignores type converters: such a type is
        /// stored with its properties. An explicit <c>[FromBody]</c> on a simple type stores it. Only the parameter type
        /// itself counts: the elements of an array, list, dictionary or pair parameter of an <c>[ApiController]</c> are
        /// read by the serializer and stay complex, while <c>Nullable&lt;T&gt;</c> is as simple as <c>T</c>.
        /// </para>
        /// <para>
        /// Known limitation: <c>[ApiController]</c> infers <c>[FromServices]</c> for a complex parameter that is registered
        /// in the dependency injection container, and type converters can be registered at runtime. An analyzer sees
        /// neither, so a parameter whose type is a registered service, without <c>[FromServices]</c> written on it, is
        /// reported as request bound.
        /// </para>
        /// <para>
        /// Only controllers declared in <paramref name="compilation"/> are inspected, including the actions they inherit
        /// (see <see cref="GetActionMethods"/>). Call it once, from a compilation start action.
        /// </para>
        /// </summary>
        public static ImmutableHashSet<INamedTypeSymbol> GetRequestBoundTypes(Compilation compilation, CancellationToken ct)
        {
            if (compilation == null)
                throw new ArgumentNullException(nameof(compilation));

            var collector = new BoundTypeCollector(compilation.Assembly, ct);
            foreach (var type in TopLevelTypes(compilation.Assembly.GlobalNamespace, ct))
            {
                var actions = GetActionMethods(type);
                if (actions.IsEmpty)
                    continue;

                var apiController = IsApiController(type, compilation.Assembly);
                foreach (var action in actions)
                {
                    foreach (var parameter in action.Parameters)
                        collector.VisitParameter(parameter, apiController);
                }
            }

            return collector.Result;
        }

        private static IEnumerable<INamedTypeSymbol> TopLevelTypes(INamespaceSymbol ns, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var type in ns.GetTypeMembers())
                yield return type;

            foreach (var child in ns.GetNamespaceMembers())
            {
                foreach (var type in TopLevelTypes(child, ct))
                    yield return type;
            }
        }

        // How the type being visited is read from the request.
        private enum BindingMode
        {
            // Model binding: a simple type is bound as a single value, a complex one property by property.
            Model,

            // A serializer reads the body: type converters are ignored, so every class and struct is complex.
            Body,

            // The implicit parameter of an [ApiController]: a simple type is inferred [FromQuery], a complex one [FromBody].
            Inferred,
        }

        private sealed class BoundTypeCollector
        {
            private readonly IAssemblySymbol _source;
            private readonly CancellationToken _ct;
            private readonly ImmutableHashSet<INamedTypeSymbol>.Builder _result =
                ImmutableHashSet.CreateBuilder<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            // The shallowest depth each type was reached at: a type found again nearer the root is followed again. Kept
            // apart per binding mode, because simple types are treated differently.
            private readonly Dictionary<INamedTypeSymbol, int>[] _depths =
            {
                new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default),
                new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default),
                new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default),
            };

            public BoundTypeCollector(IAssemblySymbol source, CancellationToken ct)
            {
                _source = source;
                _ct = ct;
            }

            public ImmutableHashSet<INamedTypeSymbol> Result => _result.ToImmutable();

            public void VisitParameter(IParameterSymbol parameter, bool apiController)
            {
                var attributes = parameter.GetAttributes();
                if (HasAnyAttribute(attributes, ExplicitBindingAttributes))
                    Visit(parameter.Type, 0, true, HasAnyAttribute(attributes, BodyBindingAttributes) ? BindingMode.Body : BindingMode.Model);
                else if (!HasAnyAttribute(attributes, OtherBindingAttributes))
                    Visit(parameter.Type, 0, false, apiController ? BindingMode.Inferred : BindingMode.Model);
            }

            private void Visit(ITypeSymbol type, int depth, bool allowInterface, BindingMode mode)
            {
                _ct.ThrowIfCancellationRequested();

                // An [ApiController] infers the source from the parameter type itself: an array, a collection or a pair is
                // complex, so its elements are read by the serializer, whatever converters they have. Only Nullable<T> stays
                // as simple as its argument.
                if (type is IArrayTypeSymbol array)
                {
                    Visit(array.ElementType, depth, allowInterface, ElementMode(mode, false));
                    return;
                }

                if (!(type is INamedTypeSymbol named))
                    return;

                if (IsLookedThrough(named))
                {
                    var argumentMode = ElementMode(mode, named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T);
                    foreach (var argument in named.TypeArguments)
                        Visit(argument, depth, allowInterface, argumentMode);
                    return;
                }

                if (!IsStorable(named, allowInterface, mode))
                    return;

                // Followed per constructed type: Envelope<A> and Envelope<B> have different property types.
                var depths = _depths[(int)mode];
                if (depths.TryGetValue(named, out var knownDepth) && knownDepth <= depth)
                    return;

                depths[named] = depth;
                _result.Add(named.OriginalDefinition);
                if (depth >= MaxPropertyDepth)
                    return;

                // What is below a complex type of an [ApiController] parameter is read by the serializer.
                var childMode = mode == BindingMode.Inferred ? BindingMode.Body : mode;

                // A collection class (class Batch : List<Item>) carries its element type, one level below it.
                var isCollection = false;
                foreach (var @interface in named.AllInterfaces)
                {
                    if (@interface.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)
                    {
                        isCollection = true;
                        Visit(@interface.TypeArguments[0], depth + 1, false, childMode);
                    }
                }

                // The properties of a collection class are not bound: MVC fills the elements and the serializer too.
                if (isCollection)
                    return;

                for (var t = named; t != null && !IsFramework(t); t = t.BaseType)
                {
                    foreach (var member in t.GetMembers())
                    {
                        if (member is IPropertySymbol property
                            && property.DeclaredAccessibility == Accessibility.Public
                            && !property.IsStatic
                            && !property.IsIndexer)
                        {
                            Visit(property.Type, depth + 1, false, childMode);
                        }
                    }
                }
            }

            private static BindingMode ElementMode(BindingMode mode, bool isNullable) =>
                mode == BindingMode.Inferred && !isNullable ? BindingMode.Body : mode;

            // Generic framework types carry bound types as type arguments (List<T>, KeyValuePair<K, V>, ValueTuple<...>,
            // Nullable<T>, JsonPatchDocument<T>). A generic framework interface is followed only when it is a collection:
            // ILogger<T> is a service.
            private bool IsLookedThrough(INamedTypeSymbol type)
            {
                if (!type.IsGenericType || !IsFramework(type))
                    return false;
                if (type.TypeKind != TypeKind.Interface)
                    return true;

                foreach (var @interface in type.AllInterfaces)
                {
                    if (@interface.SpecialType == SpecialType.System_Collections_IEnumerable)
                        return true;
                }

                return false;
            }

            private bool IsStorable(INamedTypeSymbol type, bool allowInterface, BindingMode mode)
            {
                if (IsFramework(type) || type.IsAnonymousType)
                    return false;
                if (mode != BindingMode.Body && IsSimpleType(type))
                    return false;

                return type.TypeKind == TypeKind.Class
                    || type.TypeKind == TypeKind.Struct
                    || (allowInterface && type.TypeKind == TypeKind.Interface);
            }

            // A type MVC binds as a single value (model binding treats a type with a type converter as simple). The analyzer
            // sees the [TypeConverter] attribute, and the parsing conventions that mean the same: TryParse and IParsable<T>.
            private bool IsSimpleType(INamedTypeSymbol type)
            {
                for (var t = type; t != null && t.SpecialType != SpecialType.System_Object; t = t.BaseType)
                {
                    foreach (var attribute in t.GetAttributes())
                    {
                        if (IsSystemType(attribute.AttributeClass, "System.ComponentModel", "TypeConverterAttribute"))
                            return true;
                    }
                }

                foreach (var @interface in type.AllInterfaces)
                {
                    if (@interface.IsGenericType && IsSystemType(@interface.OriginalDefinition, "System", "IParsable"))
                        return true;
                }

                foreach (var member in type.GetMembers("TryParse"))
                {
                    if (member is IMethodSymbol method && IsTryParse(method, type))
                        return true;
                }

                return false;
            }

            // public static bool TryParse(string, out T) or TryParse(string, IFormatProvider, out T), declared on the type.
            private bool IsTryParse(IMethodSymbol method, INamedTypeSymbol type)
            {
                if (!method.IsStatic
                    || method.DeclaredAccessibility != Accessibility.Public
                    || method.ReturnType.SpecialType != SpecialType.System_Boolean)
                {
                    return false;
                }

                var parameters = method.Parameters;
                if (parameters.Length != 2 && parameters.Length != 3)
                    return false;

                var last = parameters[parameters.Length - 1];
                if (parameters[0].Type.SpecialType != SpecialType.System_String
                    || parameters[0].RefKind != RefKind.None
                    || last.RefKind != RefKind.Out
                    || !SymbolEqualityComparer.Default.Equals(last.Type, type))
                {
                    return false;
                }

                return parameters.Length == 2
                    || (parameters[1].RefKind == RefKind.None && IsSystemType(parameters[1].Type, "System", "IFormatProvider"));
            }

            // A BCL type: from a referenced assembly (a type with the same name declared in the analysed code does not count).
            private bool IsSystemType(ITypeSymbol type, string @namespace, string name)
            {
                return type != null
                    && type.Name == name
                    && !SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, _source)
                    && type.ContainingNamespace != null
                    && type.ContainingNamespace.ToDisplayString() == @namespace;
            }

            // Types of the System and Microsoft namespaces that come from a referenced assembly. A type with such a name
            // declared in the analysed code is the code's own type. Only the top-level namespace is looked at, not the
            // assembly: a referenced third-party assembly with System.* or Microsoft.* types counts as framework, and a
            // third-party type in any other namespace (a JSON DOM type, say) is a user type.
            private bool IsFramework(INamedTypeSymbol type)
            {
                if (SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, _source))
                    return false;

                var ns = type.ContainingNamespace;
                while (ns != null && !ns.IsGlobalNamespace && ns.ContainingNamespace != null && !ns.ContainingNamespace.IsGlobalNamespace)
                    ns = ns.ContainingNamespace;

                return ns != null && !ns.IsGlobalNamespace && (ns.Name == "System" || ns.Name == "Microsoft");
            }
        }

        private static bool HasAnyAttribute(ImmutableArray<AttributeData> attributes, KnownType[] attributeTypes)
        {
            foreach (var attribute in attributes)
            {
                foreach (var attributeType in attributeTypes)
                {
                    if (attributeType.IsImplementedBy(attribute.AttributeClass) || attributeType.IsSelfOrBaseOf(attribute.AttributeClass))
                        return true;
                }
            }

            return false;
        }

        private static bool IsActionCandidate(IMethodSymbol method)
        {
            if (method == null
                || method.MethodKind != MethodKind.Ordinary
                || method.DeclaredAccessibility != Accessibility.Public
                || method.IsStatic
                || method.IsAbstract
                || method.IsGenericMethod
                || IsObjectMethod(method)
                || IsDisposableDispose(method))
            {
                return false;
            }

            // [NonAction] on a method that this one overrides still hides the action.
            for (var m = method; m != null; m = m.OverriddenMethod)
            {
                if (HasAttribute(m.GetAttributes(), NonActionAttribute))
                    return false;
            }

            return true;
        }

        // MVC looks for route attributes on the method itself and, when it declares none, on the root of its override chain
        // (GetBaseDefinition). The route attributes found there replace the ones MVC would otherwise inherit.
        private static ImmutableArray<AttributeData> GetEffectiveRouteAttributes(IMethodSymbol action)
        {
            var own = RouteAttributesOf(action.GetAttributes());
            if (own.Length > 0)
                return own;

            var root = action;
            while (root.OverriddenMethod != null)
                root = root.OverriddenMethod;

            return SymbolEqualityComparer.Default.Equals(root, action)
                ? ImmutableArray<AttributeData>.Empty
                : RouteAttributesOf(root.GetAttributes());
        }

        private static ImmutableArray<AttributeData> RouteAttributesOf(ImmutableArray<AttributeData> attributes)
        {
            var builder = ImmutableArray.CreateBuilder<AttributeData>();
            foreach (var attribute in attributes)
            {
                if (attribute.AttributeClass != null && RouteTemplateProvider.IsImplementedBy(attribute.AttributeClass))
                    builder.Add(attribute);
            }

            return builder.ToImmutable();
        }

        // The template of every selector MVC builds from the route attributes (CreateSelectors); null is a selector
        // without a template of its own.
        private static List<string> SelectorTemplates(ImmutableArray<AttributeData> routeAttributes)
        {
            var defining = new List<AttributeData>();
            var hasSilent = false;
            foreach (var attribute in routeAttributes)
            {
                if (IsSilentRouteAttribute(attribute))
                    hasSilent = true;
                else
                    defining.Add(attribute);
            }

            // A defining attribute that is not a verb attribute ([Route("x")]) takes the silent verb attributes with it.
            if (defining.Any(attribute => VerbsOf(attribute) == null))
                hasSilent = false;

            var templates = new List<string>();
            foreach (var attribute in defining)
                templates.Add(TemplateOf(attribute));
            // No route attribute at all is the simple case: one selector without a template, which is the controller prefix.
            if (hasSilent || defining.Count == 0)
                templates.Add(null);

            return templates;
        }

        // Template, order and name are all unset: [HttpGet] on its own.
        private static bool IsSilentRouteAttribute(AttributeData attribute)
        {
            if (TemplateOf(attribute) != null)
                return false;
            foreach (var named in attribute.NamedArguments)
            {
                if ((named.Key == "Order" || named.Key == "Name") && !named.Value.IsNull)
                    return false;
            }

            return true;
        }

        // The verbs of a verb attribute; null when the attribute is not a verb attribute (such as [Route]).
        private static List<string> VerbsOf(AttributeData attribute)
        {
            var attributeClass = attribute.AttributeClass;
            if (attributeClass == null)
                return null;

            var verbs = new List<string>();
            foreach (var (known, verb) in VerbAttributes)
            {
                if (known.IsSelfOrBaseOf(attributeClass))
                {
                    verbs.Add(verb);
                    return verbs;
                }
            }

            if (!AcceptVerbsAttribute.IsSelfOrBaseOf(attributeClass))
                return null;

            foreach (var argument in attribute.ConstructorArguments)
            {
                foreach (var value in StringValues(argument))
                    AddDistinct(verbs, value.ToUpperInvariant());
            }

            return verbs;
        }

        // [ApiController] on the controller or a base class, or on the assembly.
        private static bool IsApiController(INamedTypeSymbol type, IAssemblySymbol assembly)
        {
            for (var candidate = type; candidate != null; candidate = candidate.BaseType)
            {
                if (HasAttribute(candidate.GetAttributes(), ApiControllerAttribute))
                    return true;
            }

            return HasAttribute(assembly.GetAttributes(), ApiControllerAttribute);
        }

        // [NonController] on the type or on any base type: the attribute is sealed and AttributeUsage.Inherited is true.
        private static bool HasNonControllerAttribute(INamedTypeSymbol type)
        {
            for (var candidate = type; candidate != null && candidate.SpecialType != SpecialType.System_Object; candidate = candidate.BaseType)
            {
                if (HasAttribute(candidate.GetAttributes(), NonControllerAttribute))
                    return true;
            }

            return false;
        }

        private static bool HasControllerAttribute(INamedTypeSymbol type)
        {
            for (var candidate = type; candidate != null; candidate = candidate.BaseType)
            {
                if (HasAttribute(candidate.GetAttributes(), ControllerAttribute))
                    return true;
            }

            return false;
        }

        private static bool HasOpenGenericParameters(INamedTypeSymbol type)
        {
            if (type.IsUnboundGenericType)
                return true;

            foreach (var argument in type.TypeArguments)
            {
                if (argument.TypeKind == TypeKind.TypeParameter)
                    return true;
                if (argument is INamedTypeSymbol named && HasOpenGenericParameters(named))
                    return true;
            }

            return false;
        }

        private static bool IsObjectMethod(IMethodSymbol method)
        {
            for (var candidate = method; candidate != null; candidate = candidate.OverriddenMethod)
            {
                if (candidate.ContainingType != null && candidate.ContainingType.SpecialType == SpecialType.System_Object)
                    return true;
            }

            return false;
        }

        private static bool IsDisposableDispose(IMethodSymbol method)
        {
            if (method.Name != "Dispose" || !method.ReturnsVoid || method.Parameters.Length != 0 || method.ContainingType == null)
                return false;

            foreach (var iface in method.ContainingType.AllInterfaces)
            {
                if (iface.SpecialType != SpecialType.System_IDisposable)
                    continue;

                foreach (var member in iface.GetMembers("Dispose"))
                {
                    if (!(member is IMethodSymbol dispose) || !dispose.ReturnsVoid || dispose.Parameters.Length != 0)
                        continue;

                    var implementation = method.ContainingType.FindImplementationForInterfaceMember(dispose);
                    for (var candidate = method; candidate != null; candidate = candidate.OverriddenMethod)
                    {
                        if (SymbolEqualityComparer.Default.Equals(candidate, implementation))
                            return true;
                    }
                }
            }

            return false;
        }

        private static void AddAttributes(ImmutableArray<AttributeData>.Builder builder, ImmutableArray<AttributeData> attributes, bool inheritedOnly)
        {
            foreach (var attribute in attributes)
            {
                if (inheritedOnly && !IsInheritedAttribute(attribute))
                    continue;
                builder.Add(attribute);
            }
        }

        // AttributeUsage.Inherited of the attribute class. As in reflection, a class without an [AttributeUsage] of its own
        // takes the one of its nearest base class that has one; with none anywhere the default is true.
        private static bool IsInheritedAttribute(AttributeData attribute)
        {
            for (var attributeClass = attribute.AttributeClass; attributeClass != null; attributeClass = attributeClass.BaseType)
            {
                foreach (var usage in attributeClass.GetAttributes())
                {
                    if (usage.AttributeClass == null
                        || usage.AttributeClass.Name != "AttributeUsageAttribute"
                        || usage.AttributeClass.ContainingNamespace == null
                        || usage.AttributeClass.ContainingNamespace.ToDisplayString() != "System")
                    {
                        continue;
                    }

                    foreach (var named in usage.NamedArguments)
                    {
                        if (named.Key == "Inherited" && named.Value.Value is bool inherited)
                            return inherited;
                    }

                    return true;
                }
            }

            return true;
        }

        private static string EffectiveActionName(IMethodSymbol action)
        {
            for (var method = action; method != null; method = method.OverriddenMethod)
            {
                foreach (var attribute in method.GetAttributes())
                {
                    if (!ActionNameAttribute.IsSelfOrBaseOf(attribute.AttributeClass))
                        continue;
                    if (attribute.ConstructorArguments.Length > 0 && attribute.ConstructorArguments[0].Value is string name)
                        return name;
                }
            }

            return action.Name;
        }

        private static bool HasAttribute(ImmutableArray<AttributeData> attributes, KnownType attributeType)
        {
            foreach (var attribute in attributes)
            {
                if (attributeType.IsSelfOrBaseOf(attribute.AttributeClass))
                    return true;
            }

            return false;
        }

        private static List<string> TemplatesOf(ImmutableArray<AttributeData> attributes)
        {
            var templates = new List<string>();
            foreach (var attribute in attributes)
            {
                if (attribute.AttributeClass == null || !RouteTemplateProvider.IsImplementedBy(attribute.AttributeClass))
                    continue;

                var template = TemplateOf(attribute);
                if (template != null)
                    AddDistinct(templates, template);
            }

            return templates;
        }

        private static string TemplateOf(AttributeData attribute)
        {
            var constructor = attribute.AttributeConstructor;
            if (constructor != null)
            {
                for (var i = 0; i < constructor.Parameters.Length && i < attribute.ConstructorArguments.Length; i++)
                {
                    var parameter = constructor.Parameters[i];
                    if (string.Equals(parameter.Name, "template", StringComparison.OrdinalIgnoreCase)
                        && attribute.ConstructorArguments[i].Value is string fromConstructor)
                    {
                        return fromConstructor;
                    }
                }
            }

            var isAcceptVerbs = AcceptVerbsAttribute.IsSelfOrBaseOf(attribute.AttributeClass);
            foreach (var named in attribute.NamedArguments)
            {
                // AcceptVerbsAttribute exposes its template as Route, the others as Template.
                if ((named.Key == "Template" || (isAcceptVerbs && named.Key == "Route")) && named.Value.Value is string fromProperty)
                    return fromProperty;
            }

            return null;
        }

        private static IEnumerable<string> StringValues(TypedConstant constant)
        {
            if (constant.Kind == TypedConstantKind.Array)
            {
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

        private static bool IsAbsolute(string template)
        {
            var trimmed = template.Trim();
            return trimmed.StartsWith("/", StringComparison.Ordinal) || trimmed.StartsWith("~/", StringComparison.Ordinal);
        }

        private static string Normalize(string template, string controllerName, string actionName)
        {
            var trimmed = template.Trim();
            if (trimmed.StartsWith("~/", StringComparison.Ordinal))
                trimmed = trimmed.Substring(2);
            trimmed = ReplaceToken(trimmed, "[controller]", controllerName);
            trimmed = ReplaceToken(trimmed, "[action]", actionName);
            return trimmed.Trim('/');
        }

        private static string ReplaceToken(string template, string token, string value)
        {
            var builder = new StringBuilder(template.Length);
            var index = 0;
            while (index < template.Length)
            {
                var found = template.IndexOf(token, index, StringComparison.OrdinalIgnoreCase);
                if (found < 0)
                {
                    builder.Append(template, index, template.Length - index);
                    break;
                }

                builder.Append(template, index, found - index);
                builder.Append(value);
                index = found + token.Length;
            }

            return builder.ToString();
        }

        private static void AddDistinct(List<string> list, string value)
        {
            if (!list.Contains(value))
                list.Add(value);
        }
    }
}
