using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Agoda.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Agoda.Analyzers.AgodaCustom
{
    /// <summary>
    /// AG0062: a compilation that serves HTML (MVC views, Razor Pages, a static default document or a file fallback) should
    /// set the <c>Referrer-Policy</c>, <c>Permissions-Policy</c> and <c>X-Content-Type-Options</c> response headers.
    /// The diagnostic is reported once per compilation, on the first host <c>Build()</c> call (else the first <c>Run()</c>),
    /// and only when the headers are not set at the ingress (<c>ag0062.headers_set_at_ingress</c>).
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class AG0062HtmlAppsShouldSetSecurityHeaders : DiagnosticAnalyzer
    {
        public const string DIAGNOSTIC_ID = "AG0062";

        private const string NWebsecPackage = "NWebsec.AspNetCore.Middleware";

        private static readonly LocalizableString Title = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0062Title),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString MessageFormat = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0062MessageFormat),
            CustomRulesResources.ResourceManager,
            typeof(CustomRulesResources));

        private static readonly LocalizableString Description = new LocalizableResourceString(
            nameof(CustomRulesResources.AG0062Description),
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

        private static readonly Dictionary<string, string> _props = new Dictionary<string, string>
        {
            { AnalyzerConstants.KEY_TECH_DEBT_IN_MINUTES, "15" }
        };

        // The headers the rule requires, as bit flags.
        private const int ReferrerPolicy = AG0062SecurityHeadersPolicies.ReferrerPolicy;
        private const int PermissionsPolicy = AG0062SecurityHeadersPolicies.PermissionsPolicy;
        private const int ContentTypeOptions = AG0062SecurityHeadersPolicies.ContentTypeOptions;
        private const int AllHeaders = AG0062SecurityHeadersPolicies.AllHeaders;

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
            ImmutableArray.Create(Descriptor);

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(OnCompilationStart);
        }

        private static void OnCompilationStart(CompilationStartAnalysisContext context)
        {
            var state = new CompilationState(
                context.Compilation,
                context.Compilation.GetTypeByMetadataName("System.Collections.Generic.IDictionary`2"));
            context.RegisterOperationAction(ctx => AnalyzeInvocation(ctx, state), OperationKind.Invocation);
            context.RegisterOperationAction(ctx => AnalyzeAssignment(ctx, state), OperationKind.SimpleAssignment);
            context.RegisterCompilationEndAction(ctx => Report(ctx, state));
        }

        private static void Report(CompilationAnalysisContext context, CompilationState state)
        {
            var missing = state.MissingHeaders();
            if (missing == 0 || !state.ServesHtml)
                return;

            var site = state.ReportSite();
            if (site == null)
                return;

            // A malformed value must never break the build: it is reported as not set, so the rule keeps reporting.
            // The option is read only when there is something to report.
            bool setAtIngress;
            string optionError;
            if (RuleOptions.TryGetBool(
                    context.Options,
                    site.SourceTree,
                    RuleOptions.Keys.Ag0062HeadersSetAtIngress,
                    RuleOptions.Defaults.Ag0062HeadersSetAtIngress,
                    out setAtIngress,
                    out optionError)
                && setAtIngress)
                return;

            var names = new List<string>();
            if ((missing & ReferrerPolicy) != 0)
                names.Add("Referrer-Policy");
            if ((missing & PermissionsPolicy) != 0)
                names.Add("Permissions-Policy");
            if ((missing & ContentTypeOptions) != 0)
                names.Add("X-Content-Type-Options");

            context.ReportDiagnostic(Diagnostic.Create(
                Descriptor,
                site,
                properties: _props.ToImmutableDictionary(),
                messageArgs: string.Join(", ", names)));
        }

        private static void AnalyzeInvocation(OperationAnalysisContext context, CompilationState state)
        {
            var invocation = (IInvocationOperation)context.Operation;
            var method = invocation.TargetMethod;

            switch (method.Name)
            {
                case "Build":
                    if (method.Parameters.Length == 0 && IsHostBuilderMethod(method))
                        state.AddBuild(NameLocation(invocation));
                    return;
                case "Run":
                case "RunAsync":
                    if (IsHostRun(method))
                        state.AddRun(NameLocation(invocation));
                    return;
                case "AddControllersWithViews":
                case "AddRazorPages":
                    if (AG0062HostingSymbols.IsFrameworkMethodIn(method.ReducedFrom ?? method, AG0062HostingSymbols.DependencyInjectionNamespace))
                        state.MarkHtml();
                    return;
                case "MapFallbackToFile":
                    if (AG0062HostingSymbols.IsFrameworkMethodIn(method.ReducedFrom ?? method, AG0062HostingSymbols.BuilderNamespace))
                        state.MarkHtml();
                    return;
                case "UseStaticFiles":
                    if (AG0062HostingSymbols.IsFrameworkMethodIn(method.ReducedFrom ?? method, AG0062HostingSymbols.BuilderNamespace))
                        state.MarkStaticFiles();
                    return;
                case "UseDefaultFiles":
                    if (AG0062HostingSymbols.IsFrameworkMethodIn(method.ReducedFrom ?? method, AG0062HostingSymbols.BuilderNamespace))
                        state.MarkDefaultFiles();
                    return;
                case "UseFileServer":
                    // The default document is served unless FileServerOptions.EnableDefaultFiles is set to false.
                    if (AG0062HostingSymbols.IsFrameworkMethodIn(method.ReducedFrom ?? method, AG0062HostingSymbols.BuilderNamespace)
                        && !DisablesDefaultFiles(invocation))
                        state.MarkHtml();
                    return;
                case "Add":
                case "Append":
                case "TryAdd":
                case "SetCommaSeparatedValues":
                case "AppendCommaSeparatedValues":
                    AnalyzeHeaderWrite(invocation, state);
                    return;
            }

            if (method.Name.StartsWith("Use", StringComparison.Ordinal) || method.Name == "SetDefaultPolicy" || method.Name == "AddPolicy")
                AnalyzeHeaderMiddleware(invocation, context.ContainingSymbol, state);
        }

        private static void AnalyzeAssignment(OperationAnalysisContext context, CompilationState state)
        {
            var assignment = (ISimpleAssignmentOperation)context.Operation;
            var property = assignment.Target as IPropertyReferenceOperation;
            if (property == null || property.Instance == null || !IsResponseHeaders(property.Instance, state, 0))
                return;

            if (property.Property.IsIndexer)
            {
                // The indexer has a single bound parameter: the header name. It must be the framework indexer.
                if (property.Arguments.Length == 1
                    && IsFrameworkHeaderContainer(property.Property.ContainingType, state)
                    && !RemovesHeader(assignment.Value))
                    state.AddHeader(HeaderFlag(property.Arguments[0].Value));
                return;
            }

            // The only typed IHeaderDictionary property of the three: Response.Headers.XContentTypeOptions = "nosniff".
            if (property.Property.Name == "XContentTypeOptions"
                && AG0062HostingSymbols.IsFrameworkType(property.Property.ContainingType, AG0062HostingSymbols.HttpNamespace, "IHeaderDictionary")
                && !RemovesHeader(assignment.Value))
                state.AddHeader(ContentTypeOptions);
        }

        // StringValues.Empty, default(StringValues), null and "" remove the header. IHeaderDictionary's indexer setter
        // deletes the entry when the value is empty, so those writes must not be credited.
        private static bool RemovesHeader(IOperation value)
        {
            if (value == null)
                return false;

            while (value is IConversionOperation conversion)
                value = conversion.Operand;

            if (value is IDefaultValueOperation)
                return true;

            if (value.ConstantValue.HasValue)
            {
                var constant = value.ConstantValue.Value;
                if (constant == null || (constant is string text && text.Length == 0))
                    return true;
            }

            if (value is IObjectCreationOperation creation
                && creation.Arguments.Length == 0
                && creation.Initializer == null
                && IsStringValues(creation.Type))
                return true;

            ITypeSymbol type = null;
            var memberName = "";
            switch (value)
            {
                case IFieldReferenceOperation field:
                    type = field.Field.ContainingType;
                    memberName = field.Field.Name;
                    break;
                case IPropertyReferenceOperation propertyReference:
                    type = propertyReference.Property.ContainingType;
                    memberName = propertyReference.Property.Name;
                    break;
            }

            return memberName == "Empty" && IsStringValues(type);
        }

        private static bool IsStringValues(ITypeSymbol type) =>
            AG0062HostingSymbols.IsFrameworkType(type as INamedTypeSymbol, "Microsoft.Extensions.Primitives", "StringValues");

        // Headers.Add("name", v), Headers.Append("name", v), Headers.TryAdd("name", v) and the extension methods on IHeaderDictionary.
        // The receiver and the header name are found by the parameter each argument is bound to, not by its position,
        // so named arguments in any order are read correctly. The bound method must be the framework or base class
        // library member: a look-alike method declared in the analysed code does not set a header.
        private static void AnalyzeHeaderWrite(IInvocationOperation invocation, CompilationState state)
        {
            var definition = invocation.TargetMethod.ReducedFrom ?? invocation.TargetMethod;
            if (!IsFrameworkHeaderWriteMethod(definition, state))
                return;

            var receiver = invocation.Instance;
            IOperation key = null;
            foreach (var argument in invocation.Arguments)
            {
                var parameter = argument.Parameter;
                if (parameter == null)
                    continue;

                if (receiver == null && definition.IsExtensionMethod && parameter.Ordinal == 0)
                    receiver = argument.Value;
                else if (parameter.Name == "key")
                    key = argument.Value;
            }

            if (receiver == null || key == null || !IsResponseHeaders(receiver, state, 0))
                return;

            state.AddHeader(HeaderFlag(key));
        }

        // IHeaderDictionary or IDictionary<string, StringValues> members, the HeaderDictionaryExtensions extension methods,
        // and CollectionExtensions.TryAdd from the base class library.
        private static bool IsFrameworkHeaderWriteMethod(IMethodSymbol definition, CompilationState state)
        {
            switch (definition.Name)
            {
                case "Add":
                    return !definition.IsStatic && IsFrameworkHeaderContainer(definition.ContainingType, state);
                case "Append":
                case "SetCommaSeparatedValues":
                case "AppendCommaSeparatedValues":
                    return definition.IsExtensionMethod
                           && AG0062HostingSymbols.IsFrameworkType(definition.ContainingType, AG0062HostingSymbols.HttpNamespace, "HeaderDictionaryExtensions")
                           && definition.Parameters.Length > 0
                           && AG0062HostingSymbols.IsFrameworkType(definition.Parameters[0].Type, AG0062HostingSymbols.HttpNamespace, "IHeaderDictionary");
                case "TryAdd":
                    return definition.IsExtensionMethod
                           && AG0062HostingSymbols.IsBclType(definition.ContainingType, "System.Collections.Generic", "CollectionExtensions");
                default:
                    return false;
            }
        }

        // The framework IHeaderDictionary, or the base class library IDictionary<string, StringValues>.
        private static bool IsFrameworkHeaderContainer(INamedTypeSymbol type, CompilationState state)
        {
            return AG0062HostingSymbols.IsFrameworkType(type, AG0062HostingSymbols.HttpNamespace, "IHeaderDictionary")
                   || IsStringValuesDictionary(type, state.DictionaryDefinition);
        }

        private static bool IsStringValuesDictionary(INamedTypeSymbol type, INamedTypeSymbol dictionaryDefinition)
        {
            return dictionaryDefinition != null
                   && type != null
                   && SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, dictionaryDefinition)
                   && type.TypeArguments[0].SpecialType == SpecialType.System_String
                   && AG0062HostingSymbols.IsFrameworkType(type.TypeArguments[1], "Microsoft.Extensions.Primitives", "StringValues");
        }

        // True when the expression is HttpResponse.Headers: read straight from an HttpResponse, through a conversion
        // (for example a cast to IDictionary<string, StringValues>), or through a local that is initialised from such an
        // expression and never assigned again. Aliases that cross methods (parameters, fields) are not followed.
        private static bool IsResponseHeaders(IOperation receiver, CompilationState state, int depth)
        {
            if (receiver == null || depth > 4 || !IsHeaderDictionary(receiver.Type, state.DictionaryDefinition))
                return false;

            var operation = receiver;
            while (operation is IConversionOperation conversion)
                operation = conversion.Operand;

            return IsResponseHeadersCore(operation, state, depth);
        }

        private static bool IsResponseHeadersCore(IOperation operation, CompilationState state, int depth)
        {
            switch (operation)
            {
                case IPropertyReferenceOperation property:
                    return !property.Property.IsIndexer
                           && property.Property.Name == "Headers"
                           && AG0062HostingSymbols.IsOrInheritsFrom(property.Instance?.Type, AG0062HostingSymbols.HttpNamespace, "HttpResponse");
                case ILocalReferenceOperation local:
                    return IsAliasOfResponseHeaders(local, state, depth);
                default:
                    return false;
            }
        }

        private static bool IsAliasOfResponseHeaders(ILocalReferenceOperation reference, CompilationState state, int depth)
        {
            var local = reference.Local;
            if (local.DeclaringSyntaxReferences.Length != 1)
                return false;

            var declarator = local.DeclaringSyntaxReferences[0].GetSyntax() as VariableDeclaratorSyntax;
            var initializer = declarator?.Initializer?.Value;
            if (initializer == null)
                return false;

            // The semantic model of the operation tree the reference belongs to (the declaration is in the same member).
            var model = AG0062HostingSymbols.ModelOf(reference);
            if (model == null || model.SyntaxTree != declarator.SyntaxTree || AG0062HostingSymbols.IsAssignedAgain(declarator, local, model))
                return false;

            var value = model.GetOperation(initializer);
            return value != null && IsResponseHeaders(value, state, depth + 1);
        }

        // Header middleware of the supported packages, matched by the assembly that defines the method and by method name.
        // A NetEscapades policy counts only through the call that applies it:
        //  - UseSecurityHeaders(policy) credits the policy when it is an inline builder, a lambda or a straight-line local;
        //  - UseSecurityHeaders() credits the package defaults, unless SetDefaultPolicy is called in the same method, in
        //    which case it credits that policy when it can be resolved (and nothing otherwise);
        //  - a policy that is never passed to either call credits nothing.
        private static void AnalyzeHeaderMiddleware(IInvocationOperation invocation, ISymbol containingSymbol, CompilationState state)
        {
            var definition = invocation.TargetMethod.ReducedFrom ?? invocation.TargetMethod;
            if (AG0062HostingSymbols.IsFromAssembly(definition, AG0062SecurityHeadersPolicies.Package))
            {
                if (definition.Name == "UseSecurityHeaders")
                {
                    var policy = PolicyArgument(invocation);
                    if (policy == null)
                        state.AddPlainSecurityHeaders(containingSymbol);
                    else if (policy.Type?.SpecialType == SpecialType.System_String)
                        state.AddNamedUse(containingSymbol, policy.ConstantValue.Value as string);
                    else
                        state.AddSecurityHeadersPolicy(containingSymbol, AG0062SecurityHeadersPolicies.ResolveArgument(policy) ?? 0);
                }
                else if (definition.Name == "AddPolicy")
                {
                    // AddPolicy("name", policy): a named policy that UseSecurityHeaders("name") can apply.
                    string name = null;
                    IOperation policy = null;
                    foreach (var argument in invocation.Arguments)
                    {
                        if (argument.Parameter?.Type.SpecialType == SpecialType.System_String)
                            name = argument.Value.ConstantValue.Value as string;
                        else if (argument.Parameter != null)
                            policy = argument.Value;
                    }

                    if (name != null && policy != null)
                        state.AddNamedPolicy(containingSymbol, name, AG0062SecurityHeadersPolicies.ResolveArgument(policy) ?? 0);
                }
                else if (definition.Name == "SetDefaultPolicy")
                {
                    var policy = PolicyArgument(invocation);
                    state.AddDefaultPolicy(containingSymbol, policy == null ? 0 : AG0062SecurityHeadersPolicies.ResolveArgument(policy) ?? 0);
                }
            }
            else if (AG0062HostingSymbols.IsFromAssembly(definition, NWebsecPackage))
            {
                if (definition.Name == "UseReferrerPolicy")
                    state.AddHeader(ReferrerPolicy);
                else if (definition.Name == "UseXContentTypeOptions")
                    state.AddHeader(ContentTypeOptions);
            }
        }

        // The argument that is not the extension receiver (an instance method such as SetDefaultPolicy has none).
        private static IOperation PolicyArgument(IInvocationOperation invocation)
        {
            var definition = invocation.TargetMethod.ReducedFrom ?? invocation.TargetMethod;
            foreach (var argument in invocation.Arguments)
            {
                if (argument.Parameter != null && !(definition.IsExtensionMethod && argument.Parameter.Ordinal == 0))
                    return argument.Value;
            }

            return null;
        }

        // The header a name argument stands for: a constant string, or a HeaderNames field of the framework (those are
        // static readonly, not constants, in ASP.NET Core).
        private static int HeaderFlag(IOperation name)
        {
            if (name == null)
                return 0;

            var constant = name.ConstantValue;
            if (constant.HasValue)
                return constant.Value is string text ? HeaderFlagOfName(text) : 0;

            while (name is IConversionOperation conversion)
                name = conversion.Operand;

            var field = (name as IFieldReferenceOperation)?.Field;
            if (field == null || !field.IsStatic
                || !AG0062HostingSymbols.IsFrameworkType(field.ContainingType, AG0062HostingSymbols.HeadersNamespace, "HeaderNames"))
                return 0;

            switch (field.Name)
            {
                case "ReferrerPolicy":
                    return ReferrerPolicy;
                case "PermissionsPolicy":
                    return PermissionsPolicy;
                case "XContentTypeOptions":
                    return ContentTypeOptions;
                default:
                    return 0;
            }
        }

        private static int HeaderFlagOfName(string name)
        {
            if (name.Equals("Referrer-Policy", StringComparison.OrdinalIgnoreCase))
                return ReferrerPolicy;
            if (name.Equals("Permissions-Policy", StringComparison.OrdinalIgnoreCase))
                return PermissionsPolicy;
            if (name.Equals("X-Content-Type-Options", StringComparison.OrdinalIgnoreCase))
                return ContentTypeOptions;
            return 0;
        }

        // IHeaderDictionary, or a type that is an IDictionary<string, StringValues>.
        private static bool IsHeaderDictionary(ITypeSymbol type, INamedTypeSymbol dictionaryDefinition)
        {
            if (type == null)
                return false;
            if (AG0062HostingSymbols.IsOrInheritsFrom(type, AG0062HostingSymbols.HttpNamespace, "IHeaderDictionary"))
                return true;

            foreach (var @interface in new[] { type }.Concat(type.AllInterfaces).OfType<INamedTypeSymbol>())
            {
                if (IsStringValuesDictionary(@interface, dictionaryDefinition))
                    return true;
            }

            return false;
        }

        // WebApplicationBuilder.Build(), IHostBuilder.Build() and IWebHostBuilder.Build().
        private static bool IsHostBuilderMethod(IMethodSymbol method)
        {
            var type = method.ContainingType;
            return AG0062HostingSymbols.IsOrInheritsFrom(type, AG0062HostingSymbols.BuilderNamespace, "WebApplicationBuilder")
                   || AG0062HostingSymbols.IsOrInheritsFrom(type, AG0062HostingSymbols.HostingNamespace, "IHostBuilder")
                   || AG0062HostingSymbols.IsOrInheritsFrom(type, AG0062HostingSymbols.WebHostingNamespace, "IWebHostBuilder");
        }

        // WebApplication.Run()/RunAsync() and the Run()/RunAsync() extensions on IHost and IWebHost.
        // The terminal Run(IApplicationBuilder, RequestDelegate) is a pipeline step, not a host call.
        private static bool IsHostRun(IMethodSymbol method)
        {
            var definition = method.ReducedFrom ?? method;
            if (!AG0062HostingSymbols.IsFrameworkAssembly(definition.ContainingAssembly))
                return false;

            var receiver = definition.IsExtensionMethod ? definition.Parameters[0].Type : definition.ContainingType;
            return AG0062HostingSymbols.IsFrameworkType(receiver, AG0062HostingSymbols.BuilderNamespace, "WebApplication")
                   || AG0062HostingSymbols.IsFrameworkType(receiver, AG0062HostingSymbols.HostingNamespace, "IHost")
                   || AG0062HostingSymbols.IsFrameworkType(receiver, AG0062HostingSymbols.WebHostingNamespace, "IWebHost");
        }

        // UseFileServer(new FileServerOptions { EnableDefaultFiles = false }): the only form that turns the default document off.
        // Options held in a variable or changed after construction are not followed.
        private static bool DisablesDefaultFiles(IInvocationOperation invocation)
        {
            foreach (var argument in invocation.Arguments)
            {
                if (argument.Parameter?.Type.Name != "FileServerOptions")
                    continue;

                var value = argument.Value;
                while (value is IConversionOperation conversion)
                    value = conversion.Operand;

                var creation = value as IObjectCreationOperation;
                if (creation?.Initializer == null)
                    return false;

                foreach (var initializer in creation.Initializer.Initializers)
                {
                    var assignment = initializer as ISimpleAssignmentOperation;
                    var target = assignment?.Target as IPropertyReferenceOperation;
                    if (target?.Property.Name == "EnableDefaultFiles"
                        && assignment.Value.ConstantValue.HasValue
                        && false.Equals(assignment.Value.ConstantValue.Value))
                        return true;
                }
            }

            return false;
        }

        // The method name of the call (not the whole call chain), so the diagnostic points at Build or Run.
        private static Location NameLocation(IInvocationOperation invocation)
        {
            var syntax = (invocation.Syntax as InvocationExpressionSyntax)?.Expression;
            switch (syntax)
            {
                case MemberAccessExpressionSyntax memberAccess:
                    return memberAccess.Name.GetLocation();
                case MemberBindingExpressionSyntax memberBinding:
                    return memberBinding.Name.GetLocation();
                default:
                    return (syntax ?? invocation.Syntax).GetLocation();
            }
        }

        private sealed class MemberHeaders
        {
            public int Policy;
            public bool Plain;
            public bool HasDefaultPolicy;
            public int DefaultPolicy;
            public readonly Dictionary<string, int> NamedPolicies = new Dictionary<string, int>(StringComparer.Ordinal);
            public readonly List<string> NamedUses = new List<string>();
        }

        private sealed class CompilationState
        {
            private readonly object _gate = new object();
            private readonly List<Location> _builds = new List<Location>();
            private readonly List<Location> _runs = new List<Location>();
            private readonly Dictionary<ISymbol, MemberHeaders> _members = new Dictionary<ISymbol, MemberHeaders>(SymbolEqualityComparer.Default);
            private bool _html;
            private bool _staticFiles;
            private bool _defaultFiles;
            private int _headers;

            public CompilationState(Compilation compilation, INamedTypeSymbol dictionaryDefinition)
            {
                Compilation = compilation;
                DictionaryDefinition = dictionaryDefinition;
            }

            public Compilation Compilation { get; }

            public INamedTypeSymbol DictionaryDefinition { get; }

            public bool ServesHtml
            {
                get
                {
                    lock (_gate)
                        return _html || (_staticFiles && _defaultFiles);
                }
            }

            public int MissingHeaders()
            {
                lock (_gate)
                {
                    var set = _headers;

                    // What UseSecurityHeaders applies, per member that builds the pipeline.
                    foreach (var member in _members.Values)
                    {
                        set |= member.Policy;
                        foreach (var name in member.NamedUses)
                        {
                            // UseSecurityHeaders("name") applies the policy registered with AddPolicy in the same method; an unknown name credits nothing.
                            int named;
                            if (name != null && member.NamedPolicies.TryGetValue(name, out named))
                                set |= named;
                        }

                        if (member.Plain)
                            set |= member.HasDefaultPolicy ? member.DefaultPolicy : AG0062SecurityHeadersPolicies.PackageDefaults;
                    }

                    return AllHeaders & ~set;
                }
            }

            public void AddBuild(Location location)
            {
                lock (_gate)
                    _builds.Add(location);
            }

            public void AddRun(Location location)
            {
                lock (_gate)
                    _runs.Add(location);
            }

            public void MarkHtml()
            {
                lock (_gate)
                    _html = true;
            }

            public void MarkStaticFiles()
            {
                lock (_gate)
                    _staticFiles = true;
            }

            public void MarkDefaultFiles()
            {
                lock (_gate)
                    _defaultFiles = true;
            }

            public void AddHeader(int flags)
            {
                if (flags == 0)
                    return;
                lock (_gate)
                    _headers |= flags;
            }

            // UseSecurityHeaders(policy): the headers of the policy that could be resolved.
            public void AddSecurityHeadersPolicy(ISymbol member, int flags)
            {
                lock (_gate)
                    MembersOf(member).Policy |= flags;
            }

            // UseSecurityHeaders("name"): the name is null when it is not a constant.
            public void AddNamedUse(ISymbol member, string name)
            {
                lock (_gate)
                    MembersOf(member).NamedUses.Add(name);
            }

            // AddPolicy("name", policy): the headers of the policy that could be resolved, 0 when it could not.
            public void AddNamedPolicy(ISymbol member, string name, int flags)
            {
                lock (_gate)
                {
                    var policies = MembersOf(member).NamedPolicies;
                    int current;
                    policies.TryGetValue(name, out current);
                    policies[name] = current | flags;
                }
            }

            // UseSecurityHeaders() without a policy.
            public void AddPlainSecurityHeaders(ISymbol member)
            {
                lock (_gate)
                    MembersOf(member).Plain = true;
            }

            // SetDefaultPolicy(policy): the headers of the policy that could be resolved, 0 when it could not.
            public void AddDefaultPolicy(ISymbol member, int flags)
            {
                lock (_gate)
                {
                    var headers = MembersOf(member);
                    headers.HasDefaultPolicy = true;
                    headers.DefaultPolicy |= flags;
                }
            }

            private MemberHeaders MembersOf(ISymbol member)
            {
                MemberHeaders headers;
                if (!_members.TryGetValue(member, out headers))
                {
                    headers = new MemberHeaders();
                    _members[member] = headers;
                }

                return headers;
            }

            /// <summary>The first Build() call, else the first Run() call, in file path and position order.</summary>
            public Location ReportSite()
            {
                lock (_gate)
                {
                    var candidates = _builds.Count > 0 ? _builds : _runs;
                    return candidates
                        .OrderBy(l => l.SourceTree?.FilePath ?? string.Empty, StringComparer.Ordinal)
                        .ThenBy(l => l.SourceSpan.Start)
                        .FirstOrDefault();
                }
            }
        }
    }
}
