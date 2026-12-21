using System;
using System.Collections.Immutable;
using Agoda.Analyzers.Test.Helpers;
using Microsoft.CodeAnalysis;

namespace Agoda.Analyzers.Test.AgodaCustom;

/// <summary>
/// Stand-ins for the ASP.NET Core assemblies AG0062 recognises. Each one is named like the real assembly it models and is
/// signed with the Microsoft public key (the same way <see cref="AspNetCoreStubs"/> does it), because the rule accepts a
/// framework type only from an assembly that carries the Microsoft public key token. Types are placed in the namespaces
/// the real ones use, and only the members the tests call exist. The two third-party header packages are unsigned.
/// </summary>
internal static class AG0062Stubs
{
    private static readonly Lazy<ImmutableArray<MetadataReference>> Lazy = new(Build);

    /// <summary>The runtime assemblies and all stand-ins.</summary>
    public static ImmutableArray<MetadataReference> References => Lazy.Value;

    private static ImmutableArray<MetadataReference> Build()
    {
        var references = AspNetCoreStubs.BclReferences.ToBuilder();
        var signed = AspNetCoreStubs.FrameworkPublicKey;

        void Add(string name, string source, bool sign = true) =>
            references.Add(AspNetCoreStubs.Library(name, source, sign ? signed : null, references.ToArray()));

        Add("Microsoft.Extensions.Primitives", Primitives);
        Add("Microsoft.Extensions.DependencyInjection.Abstractions", DependencyInjection);
        Add("Microsoft.AspNetCore.Http.Abstractions", HttpAbstractions);
        Add("Microsoft.Extensions.Hosting.Abstractions", HostingAbstractions);
        Add("Microsoft.AspNetCore.Hosting", WebHosting);
        Add("Microsoft.AspNetCore", AspNetCore);
        Add("Microsoft.AspNetCore.StaticFiles", StaticFiles);
        Add("Microsoft.AspNetCore.Mvc.Core", MvcCore);
        Add("Microsoft.AspNetCore.Mvc.ViewFeatures", MvcViewFeatures);
        Add("Microsoft.AspNetCore.Mvc.RazorPages", RazorPages);
        Add("Microsoft.Net.Http.Headers", HeaderNames);
        Add("NetEscapades.AspNetCore.SecurityHeaders", NetEscapades, sign: false);
        Add("NWebsec.AspNetCore.Middleware", NWebsec, sign: false);
        return references.ToImmutable();
    }

    private const string Primitives = """
        namespace Microsoft.Extensions.Primitives
        {
            public readonly struct StringValues
            {
                public static StringValues Empty => default;
                public static implicit operator StringValues(string value) => default;
                public static implicit operator StringValues(string[] values) => default;
            }
        }
        """;

    private const string DependencyInjection = """
        namespace Microsoft.Extensions.DependencyInjection
        {
            public interface IServiceCollection { }
        }
        """;

    private const string HttpAbstractions = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Microsoft.Extensions.Primitives;

        namespace Microsoft.AspNetCore.Http
        {
            public delegate Task RequestDelegate(HttpContext context);

            public interface IHeaderDictionary : IDictionary<string, StringValues>
            {
                StringValues XContentTypeOptions { get; set; }
            }

            public class HeaderDictionary : Dictionary<string, StringValues>, IHeaderDictionary
            {
                public StringValues XContentTypeOptions { get; set; }
            }

            public abstract class HttpRequest
            {
                public abstract IHeaderDictionary Headers { get; }
            }

            public abstract class HttpResponse
            {
                public abstract IHeaderDictionary Headers { get; }
                public abstract string ContentType { get; set; }
                public abstract void OnStarting(Func<Task> callback);
            }

            public abstract class HttpContext
            {
                public abstract HttpRequest Request { get; }
                public abstract HttpResponse Response { get; }
            }

            public static class HeaderDictionaryExtensions
            {
                public static void Append(this IHeaderDictionary headers, string key, StringValues value) { }
            }
        }

        namespace Microsoft.AspNetCore.Builder
        {
            using Microsoft.AspNetCore.Http;

            public interface IApplicationBuilder { }

            public static class UseExtensions
            {
                public static IApplicationBuilder Use(this IApplicationBuilder app, Func<HttpContext, Func<Task>, Task> middleware) => app;
                public static IApplicationBuilder UseMiddleware<T>(this IApplicationBuilder app) => app;
            }

            public static class RunExtensions
            {
                public static void Run(this IApplicationBuilder app, RequestDelegate handler) { }
            }
        }

        namespace Microsoft.AspNetCore.Routing
        {
            public interface IEndpointRouteBuilder { }
        }
        """;

    private const string HostingAbstractions = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;

        namespace Microsoft.Extensions.Hosting
        {
            public interface IHost : IDisposable { }

            public interface IHostBuilder { IHost Build(); }

            public class HostBuilder : IHostBuilder { public IHost Build() => null; }

            public static class Host
            {
                public static IHostBuilder CreateDefaultBuilder(string[] args) => new HostBuilder();
            }

            public static class HostingAbstractionsHostExtensions
            {
                public static void Run(this IHost host) { }
                public static Task RunAsync(this IHost host, CancellationToken token = default) => Task.CompletedTask;
            }
        }
        """;

    private const string WebHosting = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;

        namespace Microsoft.AspNetCore.Hosting
        {
            public interface IWebHost : IDisposable { }

            public interface IWebHostBuilder { IWebHost Build(); }

            public static class WebHost
            {
                public static IWebHostBuilder CreateDefaultBuilder(string[] args) => null;
            }

            public static class WebHostExtensions
            {
                public static void Run(this IWebHost host) { }
                public static Task RunAsync(this IWebHost host, CancellationToken token = default) => Task.CompletedTask;
            }
        }
        """;

    private const string AspNetCore = """
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Routing;
        using Microsoft.Extensions.DependencyInjection;

        namespace Microsoft.AspNetCore.Builder
        {
            public sealed class WebApplicationBuilder
            {
                public IServiceCollection Services => null;
                public WebApplication Build() => null;
            }

            public sealed class WebApplication : IApplicationBuilder, IEndpointRouteBuilder
            {
                public static WebApplicationBuilder CreateBuilder(string[] args) => null;
                public void Run(string url = null) { }
                public Task RunAsync(string url = null) => Task.CompletedTask;
            }
        }
        """;

    private const string StaticFiles = """
        using Microsoft.AspNetCore.Routing;

        namespace Microsoft.AspNetCore.Builder
        {
            public class FileServerOptions
            {
                public bool EnableDefaultFiles { get; set; } = true;
                public bool EnableDirectoryBrowsing { get; set; }
            }

            public static class StaticFileExtensions
            {
                public static IApplicationBuilder UseStaticFiles(this IApplicationBuilder app) => app;
            }

            public static class DefaultFilesExtensions
            {
                public static IApplicationBuilder UseDefaultFiles(this IApplicationBuilder app) => app;
            }

            public static class FileServerExtensions
            {
                public static IApplicationBuilder UseFileServer(this IApplicationBuilder app) => app;
                public static IApplicationBuilder UseFileServer(this IApplicationBuilder app, bool enableDirectoryBrowsing) => app;
                public static IApplicationBuilder UseFileServer(this IApplicationBuilder app, string requestPath) => app;
                public static IApplicationBuilder UseFileServer(this IApplicationBuilder app, FileServerOptions options) => app;
            }

            public static class StaticFilesEndpointRouteBuilderExtensions
            {
                public static object MapFallbackToFile(this IEndpointRouteBuilder endpoints, string filePath) => null;
            }
        }
        """;

    private const string MvcCore = """
        namespace Microsoft.Extensions.DependencyInjection
        {
            public interface IMvcBuilder { }

            public static class MvcCoreServiceCollectionExtensions
            {
                public static IMvcBuilder AddControllers(this IServiceCollection services) => null;
            }
        }
        """;

    private const string MvcViewFeatures = """
        namespace Microsoft.Extensions.DependencyInjection
        {
            public static class MvcViewFeaturesServiceCollectionExtensions
            {
                public static IMvcBuilder AddControllersWithViews(this IServiceCollection services) => null;
            }
        }
        """;

    private const string RazorPages = """
        namespace Microsoft.Extensions.DependencyInjection
        {
            public static class RazorPagesServiceCollectionExtensions
            {
                public static IMvcBuilder AddRazorPages(this IServiceCollection services) => null;
            }
        }
        """;

    private const string HeaderNames = """
        namespace Microsoft.Net.Http.Headers
        {
            public static class HeaderNames
            {
                // static readonly, not const, as in ASP.NET Core
                public static readonly string XContentTypeOptions = "X-Content-Type-Options";
            }
        }
        """;

    private const string NetEscapades = """
        using System;
        using Microsoft.AspNetCore.Builder;

        namespace NetEscapades.AspNetCore.SecurityHeaders
        {
            public class HeaderPolicyCollection { }

            public static class HeaderPolicyCollectionExtensions
            {
                public static HeaderPolicyCollection AddDefaultSecurityHeaders(this HeaderPolicyCollection policies) => policies;
                public static HeaderPolicyCollection AddDefaultApiSecurityHeaders(this HeaderPolicyCollection policies) => policies;
                public static HeaderPolicyCollection AddFrameOptionsDeny(this HeaderPolicyCollection policies) => policies;
                public static HeaderPolicyCollection AddXssProtectionBlock(this HeaderPolicyCollection policies) => policies;
                public static HeaderPolicyCollection AddCrossOriginOpenerPolicy(this HeaderPolicyCollection policies) => policies;
                public static HeaderPolicyCollection AddCustomHeader(this HeaderPolicyCollection policies, string name, string value) => policies;
                public static HeaderPolicyCollection AddPermissionsPolicyWithDefaultSecureDirectives(this HeaderPolicyCollection policies) => policies;
                public static HeaderPolicyCollection AddReferrerPolicyStrictOriginWhenCrossOrigin(this HeaderPolicyCollection policies) => policies;
                public static HeaderPolicyCollection AddContentTypeOptionsNoSniff(this HeaderPolicyCollection policies) => policies;
                public static HeaderPolicyCollection AddPermissionsPolicy(this HeaderPolicyCollection policies, string value) => policies;
            }

            public class SecurityHeaderPolicyBuilder
            {
                public SecurityHeaderPolicyBuilder SetDefaultPolicy(HeaderPolicyCollection policy) => this;
                public SecurityHeaderPolicyBuilder SetDefaultPolicy(Action<HeaderPolicyCollection> configure) => this;
                public SecurityHeaderPolicyBuilder AddPolicy(string name, HeaderPolicyCollection policy) => this;
                public SecurityHeaderPolicyBuilder AddPolicy(string name, Action<HeaderPolicyCollection> configure) => this;
            }

            public static class SecurityHeaderPolicyServiceCollectionExtensions
            {
                public static SecurityHeaderPolicyBuilder AddSecurityHeaderPolicies(this Microsoft.Extensions.DependencyInjection.IServiceCollection services) => new SecurityHeaderPolicyBuilder();
            }

            public static class SecurityHeadersMiddlewareExtensions
            {
                public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) => app;
                public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app, string policyName) => app;
                public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app, HeaderPolicyCollection policies) => app;
                public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app, Action<HeaderPolicyCollection> configure) => app;
            }
        }
        """;

    // Defined in the Microsoft.AspNetCore.Builder namespace, so only the assembly name identifies the package.
    private const string NWebsec = """
        using System;
        using Microsoft.AspNetCore.Builder;

        namespace NWebsec.AspNetCore.Middleware
        {
            public class ReferrerPolicyOptions { public void NoReferrer() { } }
        }

        namespace Microsoft.AspNetCore.Builder
        {
            public static class NWebsecApplicationBuilderExtensions
            {
                public static IApplicationBuilder UseReferrerPolicy(this IApplicationBuilder app, Action<NWebsec.AspNetCore.Middleware.ReferrerPolicyOptions> configure) => app;
                public static IApplicationBuilder UseXContentTypeOptions(this IApplicationBuilder app) => app;
            }
        }
        """;
}
