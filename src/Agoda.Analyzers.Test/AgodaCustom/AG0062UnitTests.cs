using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Agoda.Analyzers.AgodaCustom;
using Agoda.Analyzers.Test.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using NUnit.Framework;
using Shouldly;

namespace Agoda.Analyzers.Test.AgodaCustom;

// AG0062: an application that serves HTML sets Referrer-Policy, Permissions-Policy and X-Content-Type-Options.
// The framework is not referenced by the test project, so the fixtures compile against signed stand-ins for the framework
// assemblies (see AG0062Stubs) and the analyzer runs on the whole compilation.
//
// Axis                  | Cases                                                               | Test
// ----------------------+---------------------------------------------------------------------+--------------------------------------------
// HTML signal           | AddControllersWithViews, AddRazorPages, MapFallbackToFile           | AG0062_HtmlSignal_Flagged
//                       | UseStaticFiles + UseDefaultFiles, UseFileServer without options      | AG0062_StaticDefaultDocument_Flagged
//                       | UseStaticFiles alone, UseDefaultFiles alone, UseFileServer(options)  | AG0062_NotHtmlServing_NotFlagged
//                       | API only (AddControllers)                                            | AG0062_ApiOnlyApp_NotFlagged
// Header write          | indexer, const, any case, Append, Add, TryAdd, typed property        | AG0062_HeaderWriteForms_NotFlagged
//                       | OnStarting lambda, controller action, another file                   | AG0062_HeaderWriteLocations_NotFlagged
//                       | read, non-literal name, plain dictionary, look-alike dictionary      | AG0062_NotAHeaderWrite_StillFlagged
// Header middleware     | NetEscapades default policy, single policies, NWebsec                | AG0062_HeaderMiddleware_NotFlagged
//                       | same method names outside the packages                               | AG0062_LookAlikeMiddleware_StillFlagged
// Missing headers       | one missing (each), two missing, all three                            | AG0062_OneHeaderMissing_Flagged
// Host call             | WebApplicationBuilder, IHostBuilder, IWebHostBuilder Build()          | AG0062_HostBuilders_ReportOnBuild
//                       | Run on WebApplication, IHost, IWebHost when there is no Build()       | AG0062_RunOnly_ReportsOnRun
//                       | terminal Run(RequestDelegate), no host call at all                   | AG0062_NoHostCall_NotFlagged
//                       | Build preferred to Run, first in path and position order, once        | AG0062_ReportSite_*
// Option                | true, false, unset, malformed (read only when there is a report)      | AG0062_*Option*
// Look-alikes           | types and methods declared in the analysed code                      | AG0062_LookAlike*_NotRecognised
// Regression            | middleware that writes two headers, action that writes one header    | AG0062_Regression_*
[TestFixture]
internal class AG0062UnitTests
{
    private const string Usings = @"using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
";

    private const string AllThreeHeaders = @"
app.Use(async (context, next) =>
{
    context.Response.Headers[""Referrer-Policy""] = ""no-referrer"";
    context.Response.Headers[""Permissions-Policy""] = ""camera=()"";
    context.Response.Headers[""X-Content-Type-Options""] = ""nosniff"";
    await next();
});";

    private static string Program(string services, string pipeline, string types = "") =>
        Usings + $@"
var builder = WebApplication.CreateBuilder(args);
{services}
var app = builder.Build();
{pipeline}
app.Run();
{types}";

    // ---------------------------------------------------------------- acceptance

    [Test]
    public async Task AG0062_HtmlAppWithoutHeaders_Flagged()
    {
        var source = Program("builder.Services.AddControllersWithViews();", "app.UseStaticFiles();");

        var diagnostics = await Analyze(source);

        var diagnostic = diagnostics.ShouldHaveSingleItem();
        diagnostic.Id.ShouldBe("AG0062");
        diagnostic.Severity.ShouldBe(DiagnosticSeverity.Warning);
        LineOf(diagnostic).ShouldBe(LineOfText(source, "builder.Build()"));
        diagnostic.GetMessage().ShouldContain("Referrer-Policy, Permissions-Policy, X-Content-Type-Options");
    }

    [Test]
    public async Task AG0062_HeadersSet_NotFlagged()
    {
        var source = Program("builder.Services.AddControllersWithViews();", AllThreeHeaders);

        (await Analyze(source)).ShouldBeEmpty();
    }

    [TestCase("Referrer-Policy")]
    [TestCase("Permissions-Policy")]
    [TestCase("X-Content-Type-Options")]
    public async Task AG0062_OneHeaderMissing_Flagged(string missing)
    {
        var writes = new[] { "Referrer-Policy", "Permissions-Policy", "X-Content-Type-Options" }
            .Where(h => h != missing)
            .Select(h => $"    context.Response.Headers[\"{h}\"] = \"x\";");
        var pipeline = "app.Use(async (context, next) =>\n{\n" + string.Join("\n", writes) + "\n    await next();\n});";
        var source = Program("builder.Services.AddRazorPages();", pipeline);

        var diagnostic = (await Analyze(source)).ShouldHaveSingleItem();

        diagnostic.Id.ShouldBe("AG0062");
        diagnostic.GetMessage().ShouldContain("the " + missing + " response header(s)");
    }

    [Test]
    public async Task AG0062_ApiOnlyApp_NotFlagged()
    {
        var source = Program("builder.Services.AddControllers();", "app.UseStaticFiles();");

        (await Analyze(source)).ShouldBeEmpty();
    }

    [Test]
    public async Task AG0062_HeadersSetAtIngressOption_NotFlagged()
    {
        var source = Program("builder.Services.AddControllersWithViews();", "");

        (await Analyze(source, ("ag0062.headers_set_at_ingress", "true"))).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- what serves HTML

    [TestCase("builder.Services.AddControllersWithViews();", "")]
    [TestCase("builder.Services.AddRazorPages();", "")]
    [TestCase("", "app.MapFallbackToFile(\"index.html\");")]
    public async Task AG0062_HtmlSignal_Flagged(string services, string pipeline)
    {
        var source = Program(services, pipeline);

        (await Analyze(source)).ShouldHaveSingleItem().Id.ShouldBe("AG0062");
    }

    [TestCase("app.UseDefaultFiles(); app.UseStaticFiles();")]
    [TestCase("app.UseStaticFiles(); app.UseDefaultFiles();")]
    [TestCase("app.UseFileServer();")]
    [TestCase("app.UseFileServer(enableDirectoryBrowsing: true);")]
    [TestCase("app.UseFileServer(\"/files\");")]
    public async Task AG0062_StaticDefaultDocument_Flagged(string pipeline)
    {
        var source = Program("", pipeline);

        (await Analyze(source)).ShouldHaveSingleItem().Id.ShouldBe("AG0062");
    }

    [TestCase("app.UseStaticFiles();")]
    [TestCase("app.UseDefaultFiles();")]
    [TestCase("")]
    public async Task AG0062_NotHtmlServing_NotFlagged(string pipeline)
    {
        var source = Program("", pipeline);

        (await Analyze(source)).ShouldBeEmpty();
    }

    // UseFileServer serves the default document unless FileServerOptions.EnableDefaultFiles is set to false.
    [TestCase("app.UseFileServer(new FileServerOptions());")]
    [TestCase("app.UseFileServer(new FileServerOptions { EnableDefaultFiles = true });")]
    [TestCase("app.UseFileServer(new FileServerOptions { EnableDirectoryBrowsing = true });")]
    public async Task AG0062_FileServerWithDefaultFilesEnabled_Flagged(string pipeline)
    {
        var source = Program("", pipeline);

        (await Analyze(source)).ShouldHaveSingleItem().Id.ShouldBe("AG0062");
    }

    [TestCase("app.UseFileServer(new FileServerOptions { EnableDefaultFiles = false });")]
    [TestCase("app.UseFileServer(new FileServerOptions { EnableDirectoryBrowsing = true, EnableDefaultFiles = false });")]
    [TestCase("app.UseFileServer(new FileServerOptions { EnableDefaultFiles = false, EnableDirectoryBrowsing = true });")]
    public async Task AG0062_FileServerWithDefaultFilesDisabled_NotFlagged(string pipeline)
    {
        var source = Program("", pipeline);

        (await Analyze(source)).ShouldBeEmpty();
    }

    [Test]
    public async Task AG0062_StaticFilesAndDefaultFilesInDifferentFiles_Flagged()
    {
        var a = Program("", "app.UseStaticFiles();");
        var b = Usings + "static class Extra { public static void Configure(IApplicationBuilder app) { app.UseDefaultFiles(); } }";

        (await Analyze(("a.cs", a), ("b.cs", b))).ShouldHaveSingleItem().Id.ShouldBe("AG0062");
    }

    // ---------------------------------------------------------------- what sets a header

    [Test]
    public async Task AG0062_HeaderWriteForms_NotFlagged()
    {
        var types = @"
static class Headers
{
    const string Referrer = ""Referrer-Policy"";
    public static void Write(HttpContext context)
    {
        context.Response.Headers[Referrer] = ""no-referrer"";                       // a constant
        context.Response.Headers[""permissions-policy""] = ""camera=()"";            // any case
        context.Response.Headers.XContentTypeOptions = ""nosniff"";                  // the typed property
    }
}";
        (await Analyze(Program("builder.Services.AddRazorPages();", "app.Use((c, n) => { Headers.Write(c); return n(); });", types))).ShouldBeEmpty();

        var append = @"
app.Use(async (context, next) =>
{
    context.Response.Headers.Append(""Referrer-Policy"", ""no-referrer"");
    context.Response.Headers.Add(""Permissions-Policy"", ""camera=()"");
    context.Response.Headers.TryAdd(""X-Content-Type-Options"", ""nosniff"");
    await next();
});";
        (await Analyze(Program("builder.Services.AddRazorPages();", append))).ShouldBeEmpty();

        var constants = @"
app.Use(async (context, next) =>
{
    context.Response.Headers[Microsoft.Net.Http.Headers.HeaderNames.XContentTypeOptions] = ""nosniff"";
    context.Response.Headers[Constants.Referrer + ""-Policy""] = ""no-referrer"";
    context.Response.Headers[Constants.Permissions] = ""camera=()"";
    await next();
});";
        (await Analyze(Program("builder.Services.AddRazorPages();", constants,
            "static class Constants { public const string Referrer = \"Referrer\"; public const string Permissions = \"permissions-POLICY\"; }"))).ShouldBeEmpty();
    }

    [Test]
    public async Task AG0062_HeaderWriteLocations_NotFlagged()
    {
        // OnStarting callback, a controller-like action and another file all count: the whole compilation is searched.
        var source = Program("builder.Services.AddControllersWithViews();", @"
app.Use(async (context, next) =>
{
    context.Response.OnStarting(() =>
    {
        context.Response.Headers[""Referrer-Policy""] = ""no-referrer"";
        return Task.CompletedTask;
    });
    await next();
});");
        var other = Usings + @"
public class FilesController
{
    public HttpContext HttpContext { get; set; }
    public HttpResponse Response => HttpContext.Response;
    public string Get() { Response.Headers[""Permissions-Policy""] = ""camera=()""; Response.Headers.XContentTypeOptions = ""nosniff""; return ""x""; }
}";

        (await Analyze(("Program.cs", source), ("FilesController.cs", other))).ShouldBeEmpty();
    }

    [Test]
    public async Task AG0062_EmptyHeaderAssignment_DoesNotCount()
    {
        var pipeline = @"
app.Use(async (context, next) =>
{
    context.Response.Headers[""Referrer-Policy""] = Microsoft.Extensions.Primitives.StringValues.Empty;
    context.Response.Headers[""Permissions-Policy""] = """";
    context.Response.Headers[""X-Content-Type-Options""] = default;
    await next();
});";
        var diagnostic = (await Analyze(Program("builder.Services.AddRazorPages();", pipeline))).ShouldHaveSingleItem();
        diagnostic.GetMessage().ShouldContain("Referrer-Policy, Permissions-Policy, X-Content-Type-Options");
    }

    [Test]
    public async Task AG0062_EmptyAssignmentClearsOnlyThatHeader()
    {
        var pipeline = @"
app.Use(async (context, next) =>
{
    context.Response.Headers[""Referrer-Policy""] = ""no-referrer"";
    context.Response.Headers[""Permissions-Policy""] = Microsoft.Extensions.Primitives.StringValues.Empty;
    context.Response.Headers[""X-Content-Type-Options""] = ""nosniff"";
    await next();
});";
        var diagnostic = (await Analyze(Program("builder.Services.AddRazorPages();", pipeline))).ShouldHaveSingleItem();
        diagnostic.GetMessage().ShouldContain("Permissions-Policy");
        diagnostic.GetMessage().ShouldNotContain("Referrer-Policy");
        diagnostic.GetMessage().ShouldNotContain("X-Content-Type-Options");
    }

    [Test]
    public async Task AG0062_NotAHeaderWrite_StillFlagged()
    {
        var types = @"
static class NotWrites
{
    public static void Run(HttpContext context, string name)
    {
        var read = context.Response.Headers[""Referrer-Policy""];                    // a read
        context.Response.Headers[name] = ""x"";                                      // not a literal
        var plain = new Dictionary<string, string>();
        plain[""Permissions-Policy""] = ""camera=()"";                                // not a header dictionary
        plain.Add(""X-Content-Type-Options"", ""nosniff"");
        context.Response.Headers[""X-Frame-Options""] = ""DENY"";                     // another header
    }
}";
        var source = Program("builder.Services.AddRazorPages();", "app.Use((c, n) => { NotWrites.Run(c, \"Referrer-Policy\"); return n(); });", types);

        var diagnostic = (await Analyze(source)).ShouldHaveSingleItem();

        diagnostic.GetMessage().ShouldContain("Referrer-Policy, Permissions-Policy, X-Content-Type-Options");
    }

    [Test]
    public async Task AG0062_HeaderMiddleware_NotFlagged()
    {
        // The API default policy sets all three headers; the default policy sets only two of them (no Permissions-Policy).
        var apiPolicy = Program("builder.Services.AddRazorPages();",
            "app.UseSecurityHeaders(new HeaderPolicyCollection().AddDefaultApiSecurityHeaders());");
        (await Analyze(NetEscapadesUsing(apiPolicy))).ShouldBeEmpty();

        var defaultPlusPermissions = Program("builder.Services.AddRazorPages();",
            "app.UseSecurityHeaders(new HeaderPolicyCollection().AddDefaultSecurityHeaders().AddPermissionsPolicyWithDefaultSecureDirectives());");
        (await Analyze(NetEscapadesUsing(defaultPlusPermissions))).ShouldBeEmpty();

        var singlePolicies = Program("builder.Services.AddRazorPages();",
            "app.UseSecurityHeaders(new HeaderPolicyCollection().AddReferrerPolicyStrictOriginWhenCrossOrigin().AddContentTypeOptionsNoSniff().AddPermissionsPolicy(\"camera=()\"));");
        (await Analyze(NetEscapadesUsing(singlePolicies))).ShouldBeEmpty();

        var nwebsec = Program("builder.Services.AddRazorPages();", @"
app.UseReferrerPolicy(options => options.NoReferrer());
app.UseXContentTypeOptions();
app.Use(async (context, next) => { context.Response.Headers[""Permissions-Policy""] = ""camera=()""; await next(); });");
        (await Analyze(nwebsec)).ShouldBeEmpty();
    }

    [Test]
    public async Task AG0062_DefaultSecurityHeadersPolicy_StillMissesPermissionsPolicy()
    {
        var source = NetEscapadesUsing(Program("builder.Services.AddRazorPages();",
            "app.UseSecurityHeaders(new HeaderPolicyCollection().AddDefaultSecurityHeaders());"));

        var diagnostic = (await Analyze(source)).ShouldHaveSingleItem();

        diagnostic.GetMessage().ShouldContain("the Permissions-Policy response header(s)");
    }

    [Test]
    public async Task AG0062_PlainUseSecurityHeaders_CoversTheDefaults()
    {
        // The package defaults include X-Content-Type-Options and Referrer-Policy, but not Permissions-Policy.
        var source = NetEscapadesUsing(Program("builder.Services.AddRazorPages();", "app.UseSecurityHeaders();"));

        var diagnostic = (await Analyze(source)).ShouldHaveSingleItem();

        diagnostic.GetMessage().ShouldContain("the Permissions-Policy response header(s)");
    }

    [Test]
    public async Task AG0062_PolicyBuiltInTheSameMethodAsUseSecurityHeaders_Counts_AlsoInsideALambda()
    {
        var withLambda = NetEscapadesUsing(Program("builder.Services.AddRazorPages();",
            "app.UseSecurityHeaders(policies => policies.AddDefaultApiSecurityHeaders());"));
        (await Analyze(withLambda)).ShouldBeEmpty();

        var withCollection = NetEscapadesUsing(Program("builder.Services.AddRazorPages();", @"
var policies = new HeaderPolicyCollection();
policies.AddDefaultSecurityHeaders();
policies.AddPermissionsPolicyWithDefaultSecureDirectives();
app.UseSecurityHeaders(policies);"));
        (await Analyze(withCollection)).ShouldBeEmpty();
    }

    [Test]
    public async Task AG0062_PolicyBuiltButUseSecurityHeadersNeverCalled_StillFlagged()
    {
        var source = NetEscapadesUsing(Program("builder.Services.AddRazorPages();",
            "var policies = new HeaderPolicyCollection().AddDefaultApiSecurityHeaders();"));

        var diagnostic = (await Analyze(source)).ShouldHaveSingleItem();

        diagnostic.GetMessage().ShouldContain("Referrer-Policy, Permissions-Policy, X-Content-Type-Options");
    }

    [Test]
    public async Task AG0062_PolicyBuiltInAnotherMethodThanUseSecurityHeaders_StillFlagged()
    {
        // Only the policy part is built elsewhere: UseSecurityHeaders(policies) in this method applies nothing it can see.
        var types = @"
static class Policies
{
    public static HeaderPolicyCollection Build() => new HeaderPolicyCollection().AddDefaultApiSecurityHeaders();
}";
        var source = NetEscapadesUsing(Program("builder.Services.AddRazorPages();", "app.UseSecurityHeaders(Policies.Build());", types));

        (await Analyze(source)).ShouldHaveSingleItem().GetMessage()
            .ShouldContain("Referrer-Policy, Permissions-Policy, X-Content-Type-Options");
    }

    [Test]
    public async Task AG0062_PartialHeaderMiddleware_Flagged()
    {
        var source = NetEscapadesUsing(Program("builder.Services.AddRazorPages();",
            "app.UseSecurityHeaders(new HeaderPolicyCollection().AddContentTypeOptionsNoSniff());"));

        var diagnostic = (await Analyze(source)).ShouldHaveSingleItem();

        diagnostic.GetMessage().ShouldContain("the Referrer-Policy, Permissions-Policy response header(s)");
    }

    [Test]
    public async Task AG0062_UnusedPolicyNextToPlainUseSecurityHeaders_CreditsOnlyTheDefaults()
    {
        // The API policy is built but never applied: only what the plain UseSecurityHeaders() applies counts.
        var source = NetEscapadesUsing(Program("builder.Services.AddRazorPages();", @"
var unused = new HeaderPolicyCollection().AddDefaultApiSecurityHeaders();
new HeaderPolicyCollection().AddPermissionsPolicyWithDefaultSecureDirectives();
app.UseSecurityHeaders();"));

        var diagnostic = (await Analyze(source)).ShouldHaveSingleItem();

        diagnostic.GetMessage().ShouldContain("the Permissions-Policy response header(s)");
    }

    [Test]
    public async Task AG0062_SetDefaultPolicyOverride_IsWhatPlainUseSecurityHeadersApplies()
    {
        // The default policy is replaced by one without X-Content-Type-Options, so the package defaults no longer apply.
        var missingNosniff = NetEscapadesUsing(Program(
            @"builder.Services.AddRazorPages();
builder.Services.AddSecurityHeaderPolicies().SetDefaultPolicy(policy => policy.AddReferrerPolicyStrictOriginWhenCrossOrigin().AddPermissionsPolicy(""camera=()""));",
            "app.UseSecurityHeaders();"));
        (await Analyze(missingNosniff)).ShouldHaveSingleItem().GetMessage().ShouldContain("the X-Content-Type-Options response header(s)");

        // A complete override, given as an inline builder or as a straight-line local.
        var complete = NetEscapadesUsing(Program(
            @"builder.Services.AddRazorPages();
builder.Services.AddSecurityHeaderPolicies().SetDefaultPolicy(new HeaderPolicyCollection().AddDefaultApiSecurityHeaders());",
            "app.UseSecurityHeaders();"));
        (await Analyze(complete)).ShouldBeEmpty();

        var viaLocal = NetEscapadesUsing(Program(
            @"builder.Services.AddRazorPages();
var defaultPolicy = new HeaderPolicyCollection().AddDefaultApiSecurityHeaders();
builder.Services.AddSecurityHeaderPolicies().SetDefaultPolicy(defaultPolicy);",
            "app.UseSecurityHeaders();"));
        (await Analyze(viaLocal)).ShouldBeEmpty();
    }

    [Test]
    public async Task AG0062_SetDefaultPolicyThatCannotBeResolved_CreditsNothing()
    {
        var types = @"
static class Policies
{
    public static HeaderPolicyCollection Build() => new HeaderPolicyCollection().AddDefaultApiSecurityHeaders();
}";
        var source = NetEscapadesUsing(Program(
            @"builder.Services.AddRazorPages();
builder.Services.AddSecurityHeaderPolicies().SetDefaultPolicy(Policies.Build());",
            "app.UseSecurityHeaders();", types));

        (await Analyze(source)).ShouldHaveSingleItem().GetMessage()
            .ShouldContain("Referrer-Policy, Permissions-Policy, X-Content-Type-Options");
    }

    [Test]
    public async Task AG0062_PolicyPassedAsALocal_CountsOnlyWhenItIsStraightLine()
    {
        var straight = NetEscapadesUsing(Program("builder.Services.AddRazorPages();", @"
var policy = new HeaderPolicyCollection().AddDefaultApiSecurityHeaders();
app.UseSecurityHeaders(policy);"));
        (await Analyze(straight)).ShouldBeEmpty();

        var reassigned = NetEscapadesUsing(Program("builder.Services.AddRazorPages();", @"
var policy = new HeaderPolicyCollection().AddDefaultApiSecurityHeaders();
policy = new HeaderPolicyCollection();
app.UseSecurityHeaders(policy);"));
        (await Analyze(reassigned)).ShouldHaveSingleItem().GetMessage()
            .ShouldContain("Referrer-Policy, Permissions-Policy, X-Content-Type-Options");
    }

    [Test]
    public async Task AG0062_LongPolicyChain_IsResolved()
    {
        // The API policy is at the start of a chain with four more customisations after it.
        var source = NetEscapadesUsing(Program("builder.Services.AddRazorPages();", @"
app.UseSecurityHeaders(new HeaderPolicyCollection()
    .AddDefaultApiSecurityHeaders()
    .AddFrameOptionsDeny()
    .AddCustomHeader(""X-Custom"", ""value"")
    .AddXssProtectionBlock()
    .AddCrossOriginOpenerPolicy());"));

        (await Analyze(source)).ShouldBeEmpty();
    }

    [Test]
    public async Task AG0062_NamedPolicy_IsResolvedFromAddPolicyInTheSameMethod()
    {
        var registered = NetEscapadesUsing(Program(
            @"builder.Services.AddRazorPages();
builder.Services.AddSecurityHeaderPolicies().AddPolicy(""html"", policy => policy.AddDefaultApiSecurityHeaders());",
            @"app.UseSecurityHeaders(""html"");"));
        (await Analyze(registered)).ShouldBeEmpty();

        // An unknown name credits nothing.
        var unknown = NetEscapadesUsing(Program(
            @"builder.Services.AddRazorPages();
builder.Services.AddSecurityHeaderPolicies().AddPolicy(""html"", policy => policy.AddDefaultApiSecurityHeaders());",
            @"app.UseSecurityHeaders(""other"");"));
        (await Analyze(unknown)).ShouldHaveSingleItem().GetMessage()
            .ShouldContain("Referrer-Policy, Permissions-Policy, X-Content-Type-Options");
    }

    [Test]
    public async Task AG0062_ProjectLocalAppendExtension_DoesNotSetAHeader()
    {
        var types = @"
static class LocalHeaderExtensions
{
    public static void Append(this IHeaderDictionary headers, string key, string value) { }
}";
        var pipeline = @"
app.Use(async (context, next) =>
{
    context.Response.Headers.Append(""Referrer-Policy"", ""no-referrer"");
    context.Response.Headers.Append(""Permissions-Policy"", ""camera=()"");
    context.Response.Headers.Append(""X-Content-Type-Options"", ""nosniff"");
    await next();
});";
        var source = Program("builder.Services.AddRazorPages();", pipeline, types);

        (await Analyze(source)).ShouldHaveSingleItem().GetMessage()
            .ShouldContain("Referrer-Policy, Permissions-Policy, X-Content-Type-Options");
    }

    [Test]
    public async Task AG0062_HeaderNamesFieldOfTheFramework_CountsByTheFieldSymbol()
    {
        // HeaderNames.XContentTypeOptions is static readonly (not a constant), so it is matched as a field of the framework type.
        var framework = Program("builder.Services.AddRazorPages();", @"
app.Use(async (context, next) =>
{
    context.Response.Headers[Microsoft.Net.Http.Headers.HeaderNames.XContentTypeOptions] = ""nosniff"";
    context.Response.Headers[""Referrer-Policy""] = ""no-referrer"";
    context.Response.Headers[""Permissions-Policy""] = ""camera=()"";
    await next();
});");
        (await Analyze(framework)).ShouldBeEmpty();

        // The same shape with a type declared in the analysed code is not the framework field.
        var lookAlike = Program("builder.Services.AddRazorPages();", @"
app.Use(async (context, next) =>
{
    context.Response.Headers[LookAlike.HeaderNames.XContentTypeOptions] = ""nosniff"";
    context.Response.Headers[""Referrer-Policy""] = ""no-referrer"";
    context.Response.Headers[""Permissions-Policy""] = ""camera=()"";
    await next();
});", @"
namespace LookAlike
{
    public static class HeaderNames { public static readonly string XContentTypeOptions = ""X-Content-Type-Options""; }
}");
        (await Analyze(lookAlike)).ShouldHaveSingleItem().GetMessage().ShouldContain("the X-Content-Type-Options response header(s)");

        // Constants stay a separate path: a string constant of any origin still counts.
        var constant = Program("builder.Services.AddRazorPages();", @"
app.Use(async (context, next) =>
{
    context.Response.Headers[LookAlike.Names.Nosniff] = ""nosniff"";
    context.Response.Headers[""Referrer-Policy""] = ""no-referrer"";
    context.Response.Headers[""Permissions-Policy""] = ""camera=()"";
    await next();
});", @"
namespace LookAlike
{
    public static class Names { public const string Nosniff = ""X-Content-Type-Options""; }
}");
        (await Analyze(constant)).ShouldBeEmpty();
    }

    [Test]
    public async Task AG0062_LookAlikeMiddleware_StillFlagged()
    {
        var types = @"
namespace Elsewhere
{
    public static class FakeHeaders
    {
        public static void AddDefaultSecurityHeaders(this IApplicationBuilder app) { }
        public static void UseReferrerPolicy(this IApplicationBuilder app) { }
        public static void UseXContentTypeOptions(this IApplicationBuilder app) { }
    }
}";
        var source = Program("builder.Services.AddRazorPages();",
            "Elsewhere.FakeHeaders.AddDefaultSecurityHeaders(app); Elsewhere.FakeHeaders.UseReferrerPolicy(app); Elsewhere.FakeHeaders.UseXContentTypeOptions(app);", types);

        (await Analyze(source)).ShouldHaveSingleItem().Id.ShouldBe("AG0062");
    }

    [Test]
    public async Task AG0062_ReorderedNamedArguments_AreReadByParameter_NotFlagged()
    {
        var pipeline = @"
app.Use(async (context, next) =>
{
    context.Response.Headers.Append(value: ""no-referrer"", key: ""Referrer-Policy"");
    context.Response.Headers.Add(value: ""camera=()"", key: ""Permissions-Policy"");
    context.Response.Headers.TryAdd(value: ""nosniff"", key: ""X-Content-Type-Options"");
    await next();
});";

        (await Analyze(Program("builder.Services.AddRazorPages();", pipeline))).ShouldBeEmpty();
    }

    [Test]
    public async Task AG0062_ValueThatLooksLikeAHeaderName_IsNotTheKey_StillFlagged()
    {
        // The header name sits in the value parameter and the key is another header: nothing is set.
        var pipeline = @"
app.Use(async (context, next) =>
{
    context.Response.Headers.Append(value: ""Referrer-Policy"", key: ""X-Other"");
    context.Response.Headers.Add(value: ""Permissions-Policy"", key: ""X-Another"");
    await next();
});";

        var diagnostic = (await Analyze(Program("builder.Services.AddRazorPages();", pipeline))).ShouldHaveSingleItem();

        diagnostic.GetMessage().ShouldContain("Referrer-Policy, Permissions-Policy, X-Content-Type-Options");
    }

    [Test]
    public async Task AG0062_RequestHeadersAndUnrelatedDictionaries_DoNotSuppress()
    {
        var types = @"
static class NotResponse
{
    public static void Run(HttpContext context)
    {
        context.Request.Headers[""Referrer-Policy""] = ""x"";                         // the request, not the response
        context.Request.Headers.Append(""Permissions-Policy"", ""x"");
        context.Request.Headers.XContentTypeOptions = ""nosniff"";
        IDictionary<string, Microsoft.Extensions.Primitives.StringValues> other = new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>();
        other[""Referrer-Policy""] = ""x"";                                           // an unrelated dictionary
        other.Add(""Permissions-Policy"", ""x"");
        var local = new HeaderDictionary();
        local[""X-Content-Type-Options""] = ""nosniff"";
        local.Append(""Referrer-Policy"", ""x"");
    }
}";
        var source = Program("builder.Services.AddRazorPages();", "app.Use((c, n) => { NotResponse.Run(c); return n(); });", types);

        var diagnostic = (await Analyze(source)).ShouldHaveSingleItem();

        diagnostic.GetMessage().ShouldContain("Referrer-Policy, Permissions-Policy, X-Content-Type-Options");
    }

    [Test]
    public async Task AG0062_LocalAliasAndInterfaceCastOfResponseHeaders_NotFlagged()
    {
        var types = @"
static class Aliases
{
    public static void Write(HttpContext context)
    {
        var headers = context.Response.Headers;                                      // a straight-line alias
        headers[""Referrer-Policy""] = ""no-referrer"";
        var asDictionary = (IDictionary<string, Microsoft.Extensions.Primitives.StringValues>)context.Response.Headers;
        asDictionary[""Permissions-Policy""] = ""camera=()"";                       // the interface cast of the same expression
        IDictionary<string, Microsoft.Extensions.Primitives.StringValues> typed = context.Response.Headers;
        typed.Add(""X-Content-Type-Options"", ""nosniff"");
    }
}";
        var source = Program("builder.Services.AddRazorPages();", "app.Use((c, n) => { Aliases.Write(c); return n(); });", types);

        (await Analyze(source)).ShouldBeEmpty();
    }

    [Test]
    public async Task AG0062_InlineInterfaceCastOfResponseHeaders_NotFlagged()
    {
        var pipeline = @"
app.Use(async (context, next) =>
{
    ((IDictionary<string, Microsoft.Extensions.Primitives.StringValues>)context.Response.Headers)[""Referrer-Policy""] = ""no-referrer"";
    (context.Response.Headers as IDictionary<string, Microsoft.Extensions.Primitives.StringValues>).Add(""Permissions-Policy"", ""camera=()"");
    context.Response.Headers.XContentTypeOptions = ""nosniff"";
    await next();
});";

        (await Analyze(Program("builder.Services.AddRazorPages();", pipeline))).ShouldBeEmpty();
    }

    [Test]
    public async Task AG0062_AliasOfRequestHeaders_OrReassignedAlias_OrParameterAlias_StillFlagged()
    {
        // Documented limits: an alias of the request, a local that is assigned again, and an alias that crosses methods
        // (a parameter) are not followed, so they do not count as a response header write.
        var types = @"
static class Limits
{
    public static void Write(HttpContext context, IHeaderDictionary parameter)
    {
        var request = context.Request.Headers;
        request[""Referrer-Policy""] = ""x"";
        var reassigned = context.Response.Headers;
        reassigned = new HeaderDictionary();
        reassigned[""Permissions-Policy""] = ""x"";
        parameter[""X-Content-Type-Options""] = ""nosniff"";
    }
}";
        var source = Program("builder.Services.AddRazorPages();", "app.Use((c, n) => { Limits.Write(c, c.Response.Headers); return n(); });", types);

        (await Analyze(source)).ShouldHaveSingleItem().GetMessage()
            .ShouldContain("Referrer-Policy, Permissions-Policy, X-Content-Type-Options");
    }

    // ---------------------------------------------------------------- where it is reported

    [Test]
    public async Task AG0062_HostBuilders_ReportOnBuild()
    {
        var generic = Usings + @"using Microsoft.Extensions.Hosting;
class Startup
{
    public static void Main(string[] args)
    {
        var services = (IServiceCollection)null;
        services.AddControllersWithViews();
        var host = Host.CreateDefaultBuilder(args).Build();
        host.Run();
    }
}";
        var web = Usings + @"using Microsoft.AspNetCore.Hosting;
class Startup
{
    public static void Main(string[] args)
    {
        var services = (IServiceCollection)null;
        services.AddRazorPages();
        var host = WebHost.CreateDefaultBuilder(args).Build();
        host.Run();
    }
}";
        var concrete = Usings + @"using Microsoft.Extensions.Hosting;
class Startup
{
    public static void Main(string[] args)
    {
        var services = (IServiceCollection)null;
        services.AddRazorPages();
        new HostBuilder().Build().Run();
    }
}";

        foreach (var source in new[] { generic, web, concrete })
        {
            var diagnostic = (await Analyze(source)).ShouldHaveSingleItem();

            LineOf(diagnostic).ShouldBe(LineOfText(source, "Build()"));
            // the diagnostic is on the method name, not on the whole chain
            diagnostic.Location.SourceTree.GetText().ToString(diagnostic.Location.SourceSpan).ShouldBe("Build");
        }
    }

    [Test]
    public async Task AG0062_RunOnly_ReportsOnRun()
    {
        var webApplication = Usings + @"
class Startup
{
    public static void Main(WebApplication app)
    {
        app.MapFallbackToFile(""index.html"");
        app.Run();
    }
}";
        var host = Usings + @"using Microsoft.Extensions.Hosting;
class Startup
{
    public static async Task Main(IHost host, IServiceCollection services)
    {
        services.AddRazorPages();
        await host.RunAsync();
    }
}";
        var webHost = Usings + @"using Microsoft.AspNetCore.Hosting;
class Startup
{
    public static void Main(IWebHost host, IServiceCollection services)
    {
        services.AddRazorPages();
        host.Run();
    }
}";

        foreach (var (source, run) in new[] { (webApplication, "app.Run()"), (host, "host.RunAsync()"), (webHost, "host.Run()") })
        {
            var diagnostic = (await Analyze(source)).ShouldHaveSingleItem();

            LineOf(diagnostic).ShouldBe(LineOfText(source, run));
        }
    }

    [Test]
    public async Task AG0062_NoHostCall_NotFlagged()
    {
        // A library registering HTML services, and a terminal Run(RequestDelegate) that is a pipeline step.
        var library = Usings + @"
static class Registration { public static void Add(IServiceCollection services) { services.AddControllersWithViews(); } }";
        var terminal = Usings + @"
static class Pipeline { public static void Configure(IApplicationBuilder app, IServiceCollection services)
{
    services.AddRazorPages();
    app.Run(context => Task.CompletedTask);
} }";

        (await Analyze(library)).ShouldBeEmpty();
        (await Analyze(terminal)).ShouldBeEmpty();
    }

    [Test]
    public async Task AG0062_ReportSite_BuildIsPreferredToRun()
    {
        var source = Usings + @"
class Startup
{
    public static void Main(WebApplication first, WebApplicationBuilder builder)
    {
        builder.Services.AddRazorPages();
        first.Run();
        var second = builder.Build();
    }
}";

        var diagnostic = (await Analyze(source)).ShouldHaveSingleItem();

        LineOf(diagnostic).ShouldBe(LineOfText(source, "builder.Build()"));
    }

    [Test]
    public async Task AG0062_ReportSite_FirstInPathThenPositionOrder_Once()
    {
        var first = Usings + @"
class A { public static void Main(WebApplicationBuilder builder) { builder.Services.AddRazorPages(); builder.Services.AddControllersWithViews();
    builder.Build();
    builder.Build(); } }";
        var second = Usings + @"
class B { public static void Run(WebApplicationBuilder builder) { builder.Build(); } }";

        // The files are given in reverse order: the path decides, not the order of the trees.
        var diagnostic = (await Analyze(("b/Second.cs", second), ("a/First.cs", first))).ShouldHaveSingleItem();

        diagnostic.Location.SourceTree.FilePath.ShouldBe("a/First.cs");
        LineOf(diagnostic).ShouldBe(LineOfText(first, "builder.Build();"));
    }

    [Test]
    public async Task AG0062_AnalysisOrderOfFilesDoesNotMatter()
    {
        var a = Usings + "class A { public static void Main(WebApplicationBuilder builder) { builder.Services.AddRazorPages(); builder.Build(); } }";
        var b = Usings + "class B { public static void Other(WebApplicationBuilder builder) { builder.Build(); } }";

        var one = (await Analyze(("a.cs", a), ("b.cs", b))).ShouldHaveSingleItem();
        var other = (await Analyze(("b.cs", b), ("a.cs", a))).ShouldHaveSingleItem();

        one.Location.SourceTree.FilePath.ShouldBe("a.cs");
        other.Location.SourceTree.FilePath.ShouldBe("a.cs");
    }

    // ---------------------------------------------------------------- the option

    [Test]
    public async Task AG0062_OptionFalseOrUnset_StillFlagged()
    {
        var source = Program("builder.Services.AddRazorPages();", "");

        (await Analyze(source, ("ag0062.headers_set_at_ingress", "false"))).ShouldHaveSingleItem().Id.ShouldBe("AG0062");
        (await Analyze(source, ("ag0062.headers_set_at_ingress", "unset"))).ShouldHaveSingleItem().Id.ShouldBe("AG0062");
        (await Analyze(source, ("ag0062.headers_set_at_ingress", "TRUE"))).ShouldBeEmpty();
    }

    [TestCase("maybe")]
    [TestCase("")]
    [TestCase("1")]
    public async Task AG0062_MalformedOption_IsIgnoredAndTheRuleStillReports(string value)
    {
        var source = Program("builder.Services.AddRazorPages();", "");

        // No filtering: the result is exactly one AG0062, with no AD0001 and no other diagnostic.
        var diagnostics = await Analyze(source, ("ag0062.headers_set_at_ingress", value));

        var diagnostic = diagnostics.ShouldHaveSingleItem();
        diagnostic.Id.ShouldBe("AG0062");
        diagnostic.Severity.ShouldBe(DiagnosticSeverity.Warning);
    }

    [Test]
    public async Task AG0062_MalformedOption_NotReadWhenNothingToReport()
    {
        var source = Program("builder.Services.AddRazorPages();", AllThreeHeaders);

        (await Analyze(source, ("ag0062.headers_set_at_ingress", "maybe"))).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- look-alikes declared in the analysed code

    [Test]
    public async Task AG0062_LookAlikeSignals_NotRecognised()
    {
        // The HTML signals and the header dictionary are declared in the code under analysis, not in the framework.
        var source = Usings + @"
namespace Elsewhere
{
    public static class MvcExtensions { public static void AddControllersWithViews(this IServiceCollection services) { } }
    public interface IHeaderDictionary { string this[string name] { get; set; } }
}
class Startup
{
    public static void Main(WebApplicationBuilder builder, Elsewhere.IHeaderDictionary headers)
    {
        Elsewhere.MvcExtensions.AddControllersWithViews(builder.Services);
        headers[""Referrer-Policy""] = ""x"";
        builder.Build();
    }
}";

        (await Analyze(source)).ShouldBeEmpty();
    }

    [Test]
    public async Task AG0062_LookAlikeHeaderDictionary_NotRecognised()
    {
        var source = Program("builder.Services.AddRazorPages();", "Elsewhere.Writer.Write();", @"
namespace Elsewhere
{
    public interface IHeaderDictionary { string this[string name] { get; set; } }
    public static class Writer
    {
        public static void Write()
        {
            IHeaderDictionary headers = null;
            headers[""Referrer-Policy""] = ""x"";
            headers[""Permissions-Policy""] = ""x"";
            headers[""X-Content-Type-Options""] = ""x"";
        }
    }
}");

        (await Analyze(source)).ShouldHaveSingleItem().Id.ShouldBe("AG0062");
    }

    [Test]
    public async Task AG0062_LookAlikeHostBuilder_NotRecognised()
    {
        var source = Usings + @"
namespace Microsoft.AspNetCore.Builder
{
    public class WebApplicationBuilder { public object Build() => null; }
}
class Startup
{
    public static void Main(IServiceCollection services)
    {
        services.AddRazorPages();
        var lookAlike = new Microsoft.AspNetCore.Builder.WebApplicationBuilder();
        lookAlike.Build();
    }
}";

        (await Analyze(source)).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- regression shapes (generic rewrites)

    [Test]
    public async Task AG0062_Regression_MiddlewareThatSetsNoHeaders_Flagged()
    {
        // Before: a middleware for HTML responses that never writes a security header.
        var before = Program("builder.Services.AddControllersWithViews();", @"
app.UseMiddleware<HtmlHeadersMiddleware>();", @"
public class HtmlHeadersMiddleware
{
    public Task Invoke(HttpContext context, Func<Task> next)
    {
        if (context.Response.ContentType == ""text/html"")
        {
            // no security headers added
        }
        return next();
    }
}");

        (await Analyze(before)).ShouldHaveSingleItem().GetMessage()
            .ShouldContain("Referrer-Policy, Permissions-Policy, X-Content-Type-Options");
    }

    [Test]
    public async Task AG0062_Regression_MiddlewareThatSetsTwoHeaders_ReportsTheThirdAndAcceptsAllThree()
    {
        string Middleware(string extra) => @"
public class HtmlHeadersMiddleware
{
    public Task Invoke(HttpContext context, Func<Task> next)
    {
        var response = context.Response;
        if (response.ContentType == ""text/html"")
        {
            response.Headers[""Referrer-Policy""] = ""strict-origin-when-cross-origin"";
            response.Headers[""Permissions-Policy""] = ""camera=(), microphone=(), geolocation=()"";" + extra + @"
        }
        return next();
    }
}";
        var twoHeaders = Program("builder.Services.AddControllersWithViews();", "app.UseMiddleware<HtmlHeadersMiddleware>();", Middleware(""));
        var threeHeaders = Program("builder.Services.AddControllersWithViews();", "app.UseMiddleware<HtmlHeadersMiddleware>();",
            Middleware(@"
            response.Headers[""X-Content-Type-Options""] = ""nosniff"";"));

        (await Analyze(twoHeaders)).ShouldHaveSingleItem().GetMessage().ShouldContain("the X-Content-Type-Options response header(s)");
        (await Analyze(threeHeaders)).ShouldBeEmpty();
    }

    [Test]
    public async Task AG0062_Regression_ActionThatReturnsAFileWithoutNoSniff_Flagged_AndAcceptsTheHeader()
    {
        string Controller(string nosniff) => @"
public class DocumentsController
{
    private readonly HttpContext _context;
    public DocumentsController(HttpContext context) { _context = context; }
    public HttpResponse Response => _context.Response;
    public async Task<string> GetFile()
    {" + nosniff + @"
        return await Task.FromResult(""file"");
    }
}";
        // The other two headers are set in both cases, so the only difference is the action.
        var before = Program("builder.Services.AddControllersWithViews();", AllThreeHeadersWithoutNoSniff, Controller(""));
        var after = Program("builder.Services.AddControllersWithViews();", AllThreeHeadersWithoutNoSniff, Controller(@"
        Response.Headers.XContentTypeOptions = ""nosniff"";"));

        var diagnostic = (await Analyze(before)).ShouldHaveSingleItem();

        diagnostic.Id.ShouldBe("AG0062");
        diagnostic.GetMessage().ShouldContain("the X-Content-Type-Options response header(s)");
        diagnostic.GetMessage().ShouldNotContain("Referrer-Policy");
        diagnostic.GetMessage().ShouldNotContain("Permissions-Policy");
        (await Analyze(after)).ShouldBeEmpty();
    }

    private const string AllThreeHeadersWithoutNoSniff = @"
app.Use(async (context, next) =>
{
    context.Response.Headers[""Referrer-Policy""] = ""no-referrer"";
    context.Response.Headers[""Permissions-Policy""] = ""camera=()"";
    await next();
});";

    // ---------------------------------------------------------------- the descriptor

    [Test]
    public void AG0062_Descriptor_IsAWarningInTheSecurityCategory()
    {
        var descriptor = new AG0062HtmlAppsShouldSetSecurityHeaders().SupportedDiagnostics.ShouldHaveSingleItem();

        descriptor.Id.ShouldBe("AG0062");
        descriptor.Category.ShouldBe("Agoda.CSharp.SecurityRules");
        descriptor.DefaultSeverity.ShouldBe(DiagnosticSeverity.Warning);
        descriptor.IsEnabledByDefault.ShouldBeTrue();
        descriptor.HelpLinkUri.ShouldBe("https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0062.md");
        descriptor.Title.ToString().ShouldNotBeNullOrEmpty();
    }

    // ---------------------------------------------------------------- harness

    private static string NetEscapadesUsing(string source) =>
        "using NetEscapades.AspNetCore.SecurityHeaders;\nusing NWebsec.AspNetCore.Middleware;\n" + source;

    private static int LineOf(Diagnostic diagnostic) => diagnostic.Location.GetLineSpan().StartLinePosition.Line;

    private static int LineOfText(string source, string text)
    {
        var lines = source.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].Contains(text))
                return i;
        }

        throw new AssertionException($"'{text}' is not in the source.");
    }

    private static Task<ImmutableArray<Diagnostic>> Analyze(string source, params (string Key, string Value)[] options) =>
        Analyze(new[] { ("Program.cs", source) }, options);

    private static Task<ImmutableArray<Diagnostic>> Analyze(params (string Path, string Source)[] files) =>
        Analyze(files, Array.Empty<(string, string)>());

    private static async Task<ImmutableArray<Diagnostic>> Analyze((string Path, string Source)[] files, (string Key, string Value)[] options)
    {
        var trees = files.Select(f => CSharpSyntaxTree.ParseText(f.Source, path: f.Path)).ToArray();

        // Top-level statements need an executable, everything else is compiled as a library.
        var hasTopLevelStatements = trees.Any(t => t.GetRoot().DescendantNodes().OfType<GlobalStatementSyntax>().Any());
        var compilation = CSharpCompilation.Create(
            "App",
            trees,
            AG0062Stubs.References,
            new CSharpCompilationOptions(hasTopLevelStatements ? OutputKind.ConsoleApplication : OutputKind.DynamicallyLinkedLibrary));
        AspNetCoreStubs.ThrowOnErrors(compilation);

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in options)
            values[key] = value;
        var analyzerOptions = new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty, new FakeOptionsProvider(values));

        var analyzer = new AG0062HtmlAppsShouldSetSecurityHeaders();
        var withAnalyzers = compilation.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(analyzer), analyzerOptions);
        return await withAnalyzers.GetAnalyzerDiagnosticsAsync();
    }

    private sealed class FakeOptionsProvider : AnalyzerConfigOptionsProvider
    {
        private readonly AnalyzerConfigOptions _options;

        public FakeOptionsProvider(Dictionary<string, string> values)
        {
            _options = new FakeOptions(values);
        }

        public override AnalyzerConfigOptions GlobalOptions => _options;

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => _options;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => _options;
    }

    private sealed class FakeOptions : AnalyzerConfigOptions
    {
        private readonly Dictionary<string, string> _values;

        public FakeOptions(Dictionary<string, string> values)
        {
            _values = values;
        }

        public override bool TryGetValue(string key, out string value) => _values.TryGetValue(key, out value);
    }
}
