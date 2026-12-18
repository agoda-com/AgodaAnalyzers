using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Agoda.Analyzers.Test.Helpers;

/// <summary>
/// Reference assemblies that stand in for the ASP.NET Core 8 framework assemblies the test project does not reference.
/// Each one is compiled from the inline source below and is named like the real assembly, and public-signed with the
/// public key the real ASP.NET Core and Microsoft.Extensions assemblies carry, so its public key token is the
/// Microsoft token <c>adb9793829ddae60</c>. The attribute and interface shapes mirror the real ones
/// (<c>IRouteTemplateProvider</c>, <c>IActionHttpMethodProvider</c>, <c>IAuthorizeData</c>, <c>IAllowAnonymous</c>,
/// <c>IBindingSourceMetadata</c> and the <c>Template</c>, <c>Name</c> and <c>Order</c> properties). The BCL types a
/// fixture needs (<c>TypeConverterAttribute</c>, <c>IParsable&lt;T&gt;</c>) come from the runtime.
/// </summary>
internal static class AspNetCoreStubs
{
    /// <summary>The public key token the framework assemblies carry.</summary>
    public static readonly ImmutableArray<byte> FrameworkPublicKeyToken =
        ImmutableArray.Create<byte>(0xad, 0xb9, 0x79, 0x38, 0x29, 0xdd, 0xae, 0x60);

    /// <summary>
    /// The 160 byte RSA public key blob of the Microsoft.AspNetCore.* and Microsoft.Extensions.* assemblies. A public key
    /// is public information: it is embedded in every one of those assemblies.
    /// </summary>
    public static readonly ImmutableArray<byte> FrameworkPublicKey = ImmutableArray.Create(Convert.FromHexString(
        "0024000004800000940000000602000000240000525341310004000001000100f33a29044fa9d740c9b3213a93e57c84b472c84e0b8a0e1ae48e67a9f8f6de9d5f7f3d52ac23e48ac51801f1dc950abe901da34d2a9e3baadb141a17c77ef3c565dd5ee5054b91cf63bb3c6ab83f72ab3aafe93d0fc3c2348b764fafb0b1c0733de51459aeab46580384bf9d74c4e28164b7cde247f891ba07891c9d872ad2bb"));

    private static readonly string[] BclAssemblies =
    {
        "System.Private.CoreLib", "System.Runtime", "System.Collections", "System.Collections.Immutable", "System.Linq",
        "System.ComponentModel.TypeConverter", "System.ObjectModel",
    };

    private static readonly Lazy<ImmutableArray<MetadataReference>> LazyBcl = new(LoadBcl);
    private static readonly Lazy<ImmutableArray<MetadataReference>> LazyFramework = new(BuildFramework);

    /// <summary>The runtime assemblies the stubs and the fixtures are compiled against.</summary>
    public static ImmutableArray<MetadataReference> BclReferences => LazyBcl.Value;

    /// <summary>The runtime assemblies and the signed stub assemblies.</summary>
    public static ImmutableArray<MetadataReference> FrameworkReferences => LazyFramework.Value;

    /// <summary>
    /// Compiles <paramref name="source"/> against the runtime and the stub framework, and fails when it has a compile
    /// error: a typo in a fixture must not turn into a symbol that quietly matches nothing.
    /// </summary>
    public static CSharpCompilation Compile(string source, string assemblyName = "Fixture", params MetadataReference[] extraReferences)
    {
        var compilation = CSharpCompilation.Create(
            assemblyName,
            new[] { CSharpSyntaxTree.ParseText(source) },
            FrameworkReferences.AddRange(extraReferences),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        ThrowOnErrors(compilation);
        return compilation;
    }

    /// <summary>
    /// A separate in-memory assembly. <paramref name="publicKey"/> null leaves it unsigned. It sees the runtime only, so
    /// a look-alike of a framework type does not clash with the stub framework.
    /// </summary>
    public static MetadataReference Library(string assemblyName, string source, ImmutableArray<byte>? publicKey = null, params MetadataReference[] references) =>
        Emit(assemblyName, source, publicKey, BclReferences.AddRange(references));

    public static void ThrowOnErrors(Compilation compilation)
    {
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()).ToArray();
        if (errors.Length > 0)
            throw new InvalidOperationException("The test source does not compile:" + Environment.NewLine + string.Join(Environment.NewLine, errors));
    }

    private static ImmutableArray<MetadataReference> LoadBcl()
    {
        // The shared runtime's own assemblies: the test project's package references bring older System.* assemblies too.
        var runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location);
        return BclAssemblies
            .Select(name => (MetadataReference)MetadataReference.CreateFromFile(Path.Combine(runtimeDirectory, name + ".dll")))
            .ToImmutableArray();
    }

    private static ImmutableArray<MetadataReference> BuildFramework()
    {
        var references = BclReferences.ToBuilder();
        foreach (var (name, source) in Sources)
            references.Add(Emit(name, source, FrameworkPublicKey, BclReferences));
        return references.ToImmutable();
    }

    private static MetadataReference Emit(string assemblyName, string source, ImmutableArray<byte>? publicKey, ImmutableArray<MetadataReference> references)
    {
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);
        if (publicKey.HasValue)
            options = options.WithCryptoPublicKey(publicKey.Value).WithPublicSign(true);

        var compilation = CSharpCompilation.Create(assemblyName, new[] { CSharpSyntaxTree.ParseText(source) }, references, options);
        using var image = new MemoryStream();
        var result = compilation.Emit(image);
        if (!result.Success)
        {
            throw new InvalidOperationException(
                $"The stub assembly {assemblyName} does not compile:" + Environment.NewLine
                + string.Join(Environment.NewLine, result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        }

        return MetadataReference.CreateFromImage(image.ToArray());
    }

    private static readonly (string Name, string Source)[] Sources =
    {
        ("Microsoft.AspNetCore.Authorization", AuthorizationSource),
        ("Microsoft.AspNetCore.Mvc.Core", MvcCoreSource),
        ("Microsoft.AspNetCore.Http.Abstractions", HttpAbstractionsSource),
        ("Microsoft.AspNetCore.Http.Features", HttpFeaturesSource),
        ("Microsoft.AspNetCore.JsonPatch", JsonPatchSource),
        ("Microsoft.Extensions.Logging.Abstractions", LoggingSource),
        ("Microsoft.Extensions.DependencyInjection.Abstractions", DependencyInjectionSource),
    };

    private const string AuthorizationSource = """
        using System;

        namespace Microsoft.AspNetCore.Authorization
        {
            public interface IAuthorizeData
            {
                string Policy { get; set; }
                string Roles { get; set; }
                string AuthenticationSchemes { get; set; }
            }

            public interface IAllowAnonymous { }

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
            public class AuthorizeAttribute : Attribute, IAuthorizeData
            {
                public AuthorizeAttribute() { }
                public AuthorizeAttribute(string policy) { Policy = policy; }
                public string Policy { get; set; }
                public string Roles { get; set; }
                public string AuthenticationSchemes { get; set; }
            }

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
            public class AllowAnonymousAttribute : Attribute, IAllowAnonymous { }
        }
        """;

    private const string MvcCoreSource = """
        using System;
        using System.Collections.Generic;

        namespace Microsoft.AspNetCore.Mvc.Routing
        {
            public interface IRouteTemplateProvider
            {
                string Template { get; }
                int? Order { get; }
                string Name { get; }
            }

            public interface IActionHttpMethodProvider
            {
                IEnumerable<string> HttpMethods { get; }
            }

            public abstract class HttpMethodAttribute : Attribute, IActionHttpMethodProvider, IRouteTemplateProvider
            {
                private int? _order;

                public HttpMethodAttribute(IEnumerable<string> httpMethods) : this(httpMethods, null) { }

                public HttpMethodAttribute(IEnumerable<string> httpMethods, string template)
                {
                    HttpMethods = httpMethods;
                    Template = template;
                }

                public IEnumerable<string> HttpMethods { get; }
                public string Template { get; }
                int? IRouteTemplateProvider.Order => _order;
                public int Order { get { return _order ?? 0; } set { _order = value; } }
                public string Name { get; set; }
            }
        }

        namespace Microsoft.AspNetCore.Mvc.ModelBinding
        {
            public class BindingSource
            {
                public BindingSource(string id) { Id = id; }
                public string Id { get; }
            }

            public interface IBindingSourceMetadata
            {
                BindingSource BindingSource { get; }
            }
        }

        namespace Microsoft.AspNetCore.Mvc
        {
            using Microsoft.AspNetCore.Mvc.ModelBinding;
            using Microsoft.AspNetCore.Mvc.Routing;

            [AttributeUsage(AttributeTargets.Class, Inherited = true)]
            public class ControllerAttribute : Attribute { }

            [AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
            public class ApiControllerAttribute : ControllerAttribute { }

            [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
            public class NonControllerAttribute : Attribute { }

            [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
            public class NonActionAttribute : Attribute { }

            [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
            public sealed class ActionNameAttribute : Attribute
            {
                public ActionNameAttribute(string name) { Name = name; }
                public string Name { get; }
            }

            [Controller]
            public abstract class ControllerBase { }

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
            public class RouteAttribute : Attribute, IRouteTemplateProvider
            {
                private int? _order;

                public RouteAttribute(string template) { Template = template; }

                public string Template { get; }
                int? IRouteTemplateProvider.Order => _order;
                public int Order { get { return _order ?? 0; } set { _order = value; } }
                public string Name { get; set; }
            }

            [AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
            public class HttpGetAttribute : HttpMethodAttribute
            {
                private static readonly IEnumerable<string> Methods = new[] { "GET" };
                public HttpGetAttribute() : base(Methods) { }
                public HttpGetAttribute(string template) : base(Methods, template) { }
            }

            [AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
            public class HttpPostAttribute : HttpMethodAttribute
            {
                private static readonly IEnumerable<string> Methods = new[] { "POST" };
                public HttpPostAttribute() : base(Methods) { }
                public HttpPostAttribute(string template) : base(Methods, template) { }
            }

            [AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
            public class HttpPutAttribute : HttpMethodAttribute
            {
                private static readonly IEnumerable<string> Methods = new[] { "PUT" };
                public HttpPutAttribute() : base(Methods) { }
                public HttpPutAttribute(string template) : base(Methods, template) { }
            }

            [AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
            public class HttpPatchAttribute : HttpMethodAttribute
            {
                private static readonly IEnumerable<string> Methods = new[] { "PATCH" };
                public HttpPatchAttribute() : base(Methods) { }
                public HttpPatchAttribute(string template) : base(Methods, template) { }
            }

            [AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
            public class HttpDeleteAttribute : HttpMethodAttribute
            {
                private static readonly IEnumerable<string> Methods = new[] { "DELETE" };
                public HttpDeleteAttribute() : base(Methods) { }
                public HttpDeleteAttribute(string template) : base(Methods, template) { }
            }

            [AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
            public class HttpHeadAttribute : HttpMethodAttribute
            {
                private static readonly IEnumerable<string> Methods = new[] { "HEAD" };
                public HttpHeadAttribute() : base(Methods) { }
                public HttpHeadAttribute(string template) : base(Methods, template) { }
            }

            [AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
            public class HttpOptionsAttribute : HttpMethodAttribute
            {
                private static readonly IEnumerable<string> Methods = new[] { "OPTIONS" };
                public HttpOptionsAttribute() : base(Methods) { }
                public HttpOptionsAttribute(string template) : base(Methods, template) { }
            }

            [AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
            public class AcceptVerbsAttribute : Attribute, IActionHttpMethodProvider, IRouteTemplateProvider
            {
                private int? _order;

                public AcceptVerbsAttribute(string method) : this(new[] { method }) { }
                public AcceptVerbsAttribute(params string[] methods) { HttpMethods = methods; }

                public IEnumerable<string> HttpMethods { get; }
                public string Route { get; set; }
                string IRouteTemplateProvider.Template => Route;
                int? IRouteTemplateProvider.Order => _order;
                public int Order { get { return _order ?? 0; } set { _order = value; } }
                public string Name { get; set; }
            }

            [AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
            public class FromBodyAttribute : Attribute, IBindingSourceMetadata
            {
                public BindingSource BindingSource => new BindingSource("Body");
            }

            [AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
            public class FromQueryAttribute : Attribute, IBindingSourceMetadata
            {
                public string Name { get; set; }
                public BindingSource BindingSource => new BindingSource("Query");
            }

            [AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
            public class FromFormAttribute : Attribute, IBindingSourceMetadata
            {
                public string Name { get; set; }
                public BindingSource BindingSource => new BindingSource("Form");
            }

            [AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
            public class FromRouteAttribute : Attribute, IBindingSourceMetadata
            {
                public string Name { get; set; }
                public BindingSource BindingSource => new BindingSource("Path");
            }

            [AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
            public class FromHeaderAttribute : Attribute, IBindingSourceMetadata
            {
                public string Name { get; set; }
                public BindingSource BindingSource => new BindingSource("Header");
            }

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Enum | AttributeTargets.Parameter | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
            public class ModelBinderAttribute : Attribute, IBindingSourceMetadata
            {
                public ModelBinderAttribute() { }
                public ModelBinderAttribute(Type binderType) { BinderType = binderType; }
                public Type BinderType { get; }
                public string Name { get; set; }
                public BindingSource BindingSource => null;
            }

            [AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
            public class FromServicesAttribute : Attribute, IBindingSourceMetadata
            {
                public BindingSource BindingSource => new BindingSource("Services");
            }
        }
        """;

    private const string HttpAbstractionsSource = """
        namespace Microsoft.AspNetCore.Http
        {
            public abstract class HttpContext { }
        }
        """;

    private const string HttpFeaturesSource = """
        using System.Collections.Generic;

        namespace Microsoft.AspNetCore.Http
        {
            public interface IFormFile { string FileName { get; } }
            public interface IFormFileCollection : IReadOnlyList<IFormFile> { }
        }
        """;

    private const string JsonPatchSource = """
        namespace Microsoft.AspNetCore.JsonPatch
        {
            public class JsonPatchDocument<TModel> where TModel : class { }
        }
        """;

    private const string LoggingSource = """
        namespace Microsoft.Extensions.Logging
        {
            public interface ILogger { }
            public interface ILogger<out TCategoryName> : ILogger { }
        }
        """;

    private const string DependencyInjectionSource = """
        using System;

        namespace Microsoft.Extensions.DependencyInjection
        {
            [AttributeUsage(AttributeTargets.Parameter, AllowMultiple = false)]
            public class FromKeyedServicesAttribute : Attribute
            {
                public FromKeyedServicesAttribute(object key) { Key = key; }
                public object Key { get; }
            }
        }
        """;
}
