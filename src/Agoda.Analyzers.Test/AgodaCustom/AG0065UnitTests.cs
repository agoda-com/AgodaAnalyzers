using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Agoda.Analyzers.AgodaCustom;
using Agoda.Analyzers.Test.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using NUnit.Framework;
using Shouldly;

namespace Agoda.Analyzers.Test.AgodaCustom
{
    // AG0065: spoofable request signals in security decisions.
    //
    // Axis                | Cases                                                    | Tests
    // --------------------+----------------------------------------------------------+------------------------------------------
    // Signal              | X-Forwarded-For/-Host, X-Real-IP, Host, User-Agent,      | *_InAuthorizationFilter_Flagged (TestCases)
    //                     | Sec-CH-*, other header                                   | *_OtherHeader_NotFlagged
    // Spelling of name    | literal, other case, HTTP_ server variable, const,       | *_Name*, *_HeaderNamesField_*
    //                     | HeaderNames field (static readonly)                      |
    // Form of the read    | indexer, TryGetValue, extension call, Host property,     | *_InAuthorizationFilter_Flagged, *_ReadForms_*
    //                     | typed accessor, NameValueCollection, HttpHeaders         |
    // Writes              | indexer assignment, Add, Remove                          | *_Write_NotFlagged
    // Context             | IAuthorizationFilter, IAsyncAuthorizationFilter,         | *_InAuthorizationFilter_*, *_InAsyncFilter_*,
    //                     | AuthorizationHandler<T>, nested lambda, other class      | *_InAuthorizationHandler_*, *_PlainClass_NotFlagged
    //                     | Is*Internal*/Is*Trusted* method, property, local function | *_IsInternalHelper_*, *_Property_*, *_LocalFunction_*
    //                     | call-site argument, via local                            | *_CallSiteArgument_*, *_ThroughLocal_*
    // Branch              | return, throw, continue, no jump, else branch, not an if | *_IfBranch_*
    // Trusted helper      | by name, Type.Name, namespace qualified, via local,      | *_TrustedProxyHelper_*
    //                     | inside the helper, unlisted helper                       |
    // Look-alikes         | filter interface, HttpRequest declared in the code       | *_LookAlike_*
    // Options             | malformed trusted_proxy_helpers                          | *_MalformedOption_*
    // Compilation         | decision member used in another file                     | *_UsedInAnotherFile_*
    // Regression          | generic rewrites of the five findings                    | *_Regression_*
    [TestFixture]
    internal class AG0065UnitTests : DiagnosticVerifier
    {
        protected override DiagnosticAnalyzer DiagnosticAnalyzer => new AG0065SpoofableRequestSignalsShouldNotDriveSecurityDecisions();

        protected override string DiagnosticId => AG0065SpoofableRequestSignalsShouldNotDriveSecurityDecisions.DIAGNOSTIC_ID;

        private const string Usings = """
            using System;
            using System.Collections.Generic;
            using System.Collections.Specialized;
            using System.Linq;
            using System.Net;
            using System.Net.Http;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Http.Features;
            using Microsoft.AspNetCore.Http.Headers;
            using Microsoft.AspNetCore.HttpOverrides;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Mvc.Filters;
            using Microsoft.Extensions.Configuration;
            using Microsoft.Net.Http.Headers;

            """;

        private const string TrustedProxyOption = "ag0065.trusted_proxy_helpers";

        // ---------------------------------------------------------------- descriptor

        [Test]
        public void AG0065_Descriptor_IsSecurityWarningEnabledByDefault()
        {
            var descriptor = new AG0065SpoofableRequestSignalsShouldNotDriveSecurityDecisions().SupportedDiagnostics.Single();

            descriptor.Id.ShouldBe("AG0065");
            descriptor.Category.ShouldBe("Agoda.CSharp.SecurityRules");
            descriptor.DefaultSeverity.ShouldBe(DiagnosticSeverity.Warning);
            descriptor.IsEnabledByDefault.ShouldBeTrue();
            descriptor.HelpLinkUri.ShouldBe("https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0065.md");
        }

        // ---------------------------------------------------------------- acceptance tests

        [Test]
        public async Task AG0065_ForwardedForInIsInternalHelper_Flagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class MfaPolicy
                {
                    private readonly IHttpContextAccessor accessor;

                    private bool IsInternalRequest()
                    {
                        var forwarded = accessor.HttpContext.Request.Headers["X-Forwarded-For"].ToString();
                        return forwarded.StartsWith("10.");
                    }

                    public bool IsMfaRequired()
                    {
                        if (IsInternalRequest())
                        {
                            return false;
                        }

                        return true;
                    }
                }
                """);

            flagged.ShouldBe(new[] { "accessor.HttpContext.Request.Headers[\"X-Forwarded-For\"]" });
        }

        [Test]
        public async Task AG0065_ForwardedForInAuthorizationFilter_Flagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class InternalOnlyFilter : IAuthorizationFilter
                {
                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        var forwarded = context.HttpContext.Request.Headers["X-Forwarded-For"].ToString();
                        if (!forwarded.StartsWith("10."))
                        {
                            context.Result = new ForbidResult();
                        }
                    }
                }
                """);

            flagged.ShouldBe(new[] { "context.HttpContext.Request.Headers[\"X-Forwarded-For\"]" });
        }

        [Test]
        public async Task AG0065_RemoteIpAddress_NotFlagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class InternalOnlyFilter : IAuthorizationFilter
                {
                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        if (!IsInternalIp(context.HttpContext.Connection.RemoteIpAddress))
                        {
                            context.Result = new ForbidResult();
                        }
                    }

                    private static bool IsInternalIp(IPAddress address) => address != null && address.ToString().StartsWith("10.");
                }
                """);

            flagged.ShouldBeEmpty();
        }

        [Test]
        public async Task AG0065_TrustedProxyHelper_NotFlagged()
        {
            const string source = """
                static class TrustedProxy
                {
                    public static IPAddress ResolveClientIp(string forwardedFor, IPAddress remote) => remote;
                }

                class InternalOnlyFilter : IAuthorizationFilter
                {
                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        var client = TrustedProxy.ResolveClientIp(
                            context.HttpContext.Request.Headers["X-Forwarded-For"],
                            context.HttpContext.Connection.RemoteIpAddress);
                        if (client == null)
                        {
                            context.Result = new ForbidResult();
                        }
                    }
                }
                """;

            (await FlaggedAsync(Usings + source, TrustedProxyOption, "TrustedProxy.ResolveClientIp")).ShouldBeEmpty();
            (await FlaggedAsync(Usings + source)).Length.ShouldBe(1, "without the option the same code is flagged");
        }

        // ---------------------------------------------------------------- signals in an authorization filter

        [TestCase("X-Forwarded-For", "context.HttpContext.Request.Headers[\"X-Forwarded-For\"]")]
        [TestCase("X-Forwarded-Host", "context.HttpContext.Request.Headers[\"X-Forwarded-Host\"]")]
        [TestCase("X-Real-IP", "context.HttpContext.Request.Headers[\"X-Real-IP\"]")]
        [TestCase("Host", "context.HttpContext.Request.Headers[\"Host\"]")]
        [TestCase("X-Forwarded-For", "context.HttpContext.Request.Headers[\"x-forwarded-for\"]")]
        [TestCase("X-Forwarded-For", "context.HttpContext.Request.Headers[\"X-FORWARDED-FOR\"]")]
        [TestCase("Host", "context.HttpContext.Request.Host")]
        [TestCase("Host", "context.HttpContext.Request.Headers.Host")]
        [TestCase("Host", "context.HttpContext.Request.GetTypedHeaders().Host")]
        [TestCase("X-Forwarded-For", "context.HttpContext.Request.GetTypedHeaders().Get<string>(\"X-Forwarded-For\")")]
        [TestCase("X-Real-IP", "context.HttpContext.Request.GetTypedHeaders().GetList<string>(\"x-real-ip\")")]
        [TestCase("X-Forwarded-For", "context.HttpContext.Features.Get<IHttpRequestFeature>().Headers[\"X-Forwarded-For\"]")]
        [TestCase("X-Forwarded-For", "context.HttpContext.Request.Headers.TryGetValue(\"X-Forwarded-For\", out var values)")]
        [TestCase("X-Forwarded-For", "context.HttpContext.Request.Headers.ContainsKey(\"X-Forwarded-For\")")]
        [TestCase("X-Forwarded-For", "context.HttpContext.Request.Headers.GetCommaSeparatedValues(\"X-Forwarded-For\")")]
        [TestCase("X-Forwarded-For", "context.HttpContext.Request.Headers[HeaderNames.XForwardedFor]")]
        [TestCase("Host", "context.HttpContext.Request.Headers[HeaderNames.Host]")]
        [TestCase("X-Forwarded-For", "context.HttpContext.Request.Headers[ForwardedForHeader]")]
        public async Task AG0065_InAuthorizationFilter_Flagged(string signal, string read)
        {
            var source = Usings + $$"""
                class SignalFilter : IAuthorizationFilter
                {
                    private const string ForwardedForHeader = "X-Forwarded-For";

                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        var seen = {{read}};
                    }
                }
                """;

            var diagnostics = await RunAsync(source);

            diagnostics.Select(d => d.Id).ShouldBe(new[] { DiagnosticId });
            TextOf(diagnostics[0]).ShouldBe(read);
            diagnostics[0].GetMessage().ShouldContain($"'{signal}'");
        }

        [Test]
        public async Task AG0065_ServerVariableSpelling_Flagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class ServerVariableFilter : IAuthorizationFilter
                {
                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        System.Web.HttpRequestBase request = null;
                        var forwarded = request.ServerVariables["HTTP_X_FORWARDED_FOR"];
                        var host = request.Headers.Get("HOST");
                    }
                }
                """);

            flagged.ShouldBe(new[] { "request.ServerVariables[\"HTTP_X_FORWARDED_FOR\"]", "request.Headers.Get(\"HOST\")" });
        }

        [Test]
        public async Task AG0065_LocalAssignedFromRequestHeaders_Flagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class AliasFilter : IAuthorizationFilter
                {
                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        IHeaderDictionary headers;
                        headers = context.HttpContext.Request.Headers;
                        var forwarded = headers["X-Forwarded-For"];
                        var nullable = context.HttpContext?.Request?.Headers;
                        var host = nullable?["Host"];
                    }
                }
                """);

            flagged.ShouldBe(new[] { "headers[\"X-Forwarded-For\"]", "[\"Host\"]" });
        }

        [Test]
        public async Task AG0065_NotRequestHeaders_NotFlagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class OtherSourcesFilter : IAuthorizationFilter
                {
                    private readonly IConfiguration configuration;

                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        var setting = configuration["Host"];
                        var responseHost = context.HttpContext.Response.Headers["Host"];
                        var responseUserAgent = context.HttpContext.Response.Headers.Host;
                        var local = new Dictionary<string, string>();
                        var copy = local["X-Forwarded-For"];
                        var collection = new NameValueCollection();
                        var sameName = collection["X-Real-IP"];
                        var message = new HttpRequestMessage();
                        message.Headers.TryGetValues("X-Real-IP", out var outgoing);
                        var mixed = context.HttpContext.Request.Headers;
                        mixed = context.HttpContext.Response.Headers;
                        var either = mixed["Host"];
                    }

                    private static string FromParameter(IHeaderDictionary headers) => headers["X-Forwarded-For"];
                }
                """);

            flagged.ShouldBeEmpty();
        }

        [Test]
        public async Task AG0065_HostOnRequestSubclass_Flagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class CustomRequest : HttpRequest
                {
                    public override IHeaderDictionary Headers => null;
                    public override HostString Host { get; set; }
                    public override string Method { get; set; }
                }

                class SubclassFilter : IAuthorizationFilter
                {
                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        var request = new CustomRequest();
                        var host = request.Host;
                        var forwarded = request.Headers["X-Forwarded-For"];
                    }
                }
                """);

            flagged.ShouldBe(new[] { "request.Host", "request.Headers[\"X-Forwarded-For\"]" });
        }

        [TestCase("context.HttpContext.Request.Headers[\"User-Agent\"].ToString().Contains(\"Bot\")", "User-Agent")]
        [TestCase("context.HttpContext.Request.Headers.UserAgent.ToString().Contains(\"Bot\")", "User-Agent")]
        [TestCase("context.HttpContext.Request.Headers[HeaderNames.UserAgent].ToString().Contains(\"Bot\")", "User-Agent")]
        [TestCase("context.HttpContext.Request.Headers[\"Sec-CH-UA-Mobile\"].ToString() == \"?1\"", "Sec-CH-UA-Mobile")]
        public async Task AG0065_DeviceSignalDecidesIf_Flagged(string condition, string signal)
        {
            var read = condition.Substring(0, condition.IndexOf(".ToString()", StringComparison.Ordinal));
            var diagnostics = await RunAsync(Usings + $$"""
                class DeviceFilter : IAuthorizationFilter
                {
                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        if ({{condition}})
                        {
                            context.Result = new ForbidResult();
                        }
                    }
                }
                """);

            diagnostics.Select(d => d.Id).ShouldBe(new[] { DiagnosticId });
            TextOf(diagnostics[0]).ShouldBe(read);
            diagnostics[0].GetMessage().ShouldContain($"'{signal}'");
        }

        [TestCase("var agent = UA; if (agent.ToString().Contains(\"Bot\")) { context.Result = new ForbidResult(); }", true)]
        [TestCase("var isBot = UA.ToString().Contains(\"Bot\"); if (isBot) { context.Result = new ForbidResult(); }", true)]
        [TestCase("var agent = UA; if (Classify(agent)) { context.Result = new ForbidResult(); }", true)]
        [TestCase("var kind = UA.ToString().Contains(\"Bot\") ? 1 : 2; kinds.Add(kind);", true)]
        [TestCase("switch (UA.ToString()) { case \"x\": break; }", true)]
        [TestCase("while (UA.ToString().Length > 100) { break; }", true)]
        [TestCase("var mobile = UA.ToString() == \"?1\"; if (mobile) { context.Result = new ForbidResult(); }", true)]
        [TestCase("var mobile = UA.ToString() == \"?1\"; logger.Log(mobile.ToString());", false)]
        [TestCase("var agent = UA; logger.Log(agent);", false)]
        [TestCase("logger.Log(\"agent \" + UA);", false)]
        [TestCase("var agent = UA; audit.Agent = agent;", false)]
        [TestCase("var agent = UA; var length = agent.ToString().Length; audit.Length = length;", false)]
        [TestCase("var unused = UA;", false)]
        public async Task AG0065_UserAgentFlow(string body, bool expectFlagged)
        {
            var flagged = await FlaggedAsync(Usings + $$"""
                class Audit { public string Agent; public int Length; }

                class Logger { public void Log(string text) { } }

                class FlowFilter : IAuthorizationFilter
                {
                    private readonly Logger logger = new Logger();
                    private readonly Audit audit = new Audit();
                    private readonly List<int> kinds = new List<int>();

                    private static bool Classify(string agent) => agent.Length > 10;

                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        {{body.Replace("UA", "context.HttpContext.Request.Headers[\"User-Agent\"]")}}
                    }
                }
                """);

            flagged.Length.ShouldBe(expectFlagged ? 1 : 0);
        }

        [Test]
        public async Task AG0065_UserAgentReturnedAsString_NotFlagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class AuditFilter : IAuthorizationFilter
                {
                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        var agent = Describe(context.HttpContext);
                    }

                    private static string Describe(HttpContext http) => http.Request.Headers["User-Agent"];

                    private static bool IsMobile(HttpContext http) => http.Request.Headers["User-Agent"].ToString().Contains("Mobile");
                }
                """);

            flagged.ShouldBe(new[] { "http.Request.Headers[\"User-Agent\"]" }, "only the helper that returns a bool classification");
        }

        [Test]
        public async Task AG0065_OtherHeader_NotFlagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class TokenFilter : IAuthorizationFilter
                {
                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        var headers = context.HttpContext.Request.Headers;
                        var token = headers["Authorization"];
                        var type = headers["Content-Type"];
                        var custom = headers["X-Api-Key"];
                        var method = context.HttpContext.Request.Method;
                        var list = new List<string>();
                        var first = list[0];
                    }
                }
                """);

            flagged.ShouldBeEmpty();
        }

        [Test]
        public async Task AG0065_Write_NotFlagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class WritingFilter : IAuthorizationFilter
                {
                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        var headers = context.HttpContext.Request.Headers;
                        headers["X-Forwarded-For"] = "10.0.0.1";
                        headers.Host = "example.org";
                        headers.Remove("X-Real-IP");
                    }
                }
                """);

            flagged.ShouldBeEmpty();
        }

        [Test]
        public async Task AG0065_InAsyncFilter_Flagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class AsyncFilter : IAsyncAuthorizationFilter
                {
                    public Task OnAuthorizationAsync(AuthorizationFilterContext context)
                    {
                        var host = context.HttpContext.Request.Host;
                        return Task.CompletedTask;
                    }
                }
                """);

            flagged.ShouldBe(new[] { "context.HttpContext.Request.Host" });
        }

        [Test]
        public async Task AG0065_InFilterBaseClassAndNestedLambda_Flagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                abstract class FilterBase : IAuthorizationFilter
                {
                    public abstract void OnAuthorization(AuthorizationFilterContext context);
                }

                class DerivedFilter : FilterBase
                {
                    public override void OnAuthorization(AuthorizationFilterContext context)
                    {
                        Func<string> read = () => context.HttpContext.Request.Headers["X-Forwarded-Host"];
                        read();
                    }

                    private static string Helper(HttpContext http) => http.Request.Headers["X-Real-IP"];
                }
                """);

            flagged.ShouldBe(new[] { "context.HttpContext.Request.Headers[\"X-Forwarded-Host\"]", "http.Request.Headers[\"X-Real-IP\"]" });
        }

        [Test]
        public async Task AG0065_InAuthorizationHandler_Flagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class OfficeRequirement : IAuthorizationRequirement { }

                class OfficeHandler : AuthorizationHandler<OfficeRequirement>
                {
                    private readonly IHttpContextAccessor accessor;

                    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, OfficeRequirement requirement)
                    {
                        var forwarded = accessor.HttpContext.Request.Headers["X-Forwarded-For"];
                        if (forwarded.ToString().StartsWith("10."))
                        {
                            context.Succeed(requirement);
                        }

                        return Task.CompletedTask;
                    }
                }
                """);

            flagged.ShouldBe(new[] { "accessor.HttpContext.Request.Headers[\"X-Forwarded-For\"]" });
        }

        [Test]
        public async Task AG0065_FilterAttributeAppliedToAction_ReportsTheFilterNotTheUse()
        {
            var diagnostics = await RunAsync(Usings + """
                [AttributeUsage(AttributeTargets.Method)]
                class OnlyInternalAttribute : Attribute, IAuthorizationFilter
                {
                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        var forwarded = context.HttpContext.Request.Headers["X-Forwarded-For"];
                    }
                }

                class ComplianceController : ControllerBase
                {
                    [OnlyInternal]
                    public object UpdateItem() => null;
                }
                """);

            diagnostics.Select(d => d.Id).ShouldBe(new[] { DiagnosticId });
            TextOf(diagnostics[0]).ShouldBe("context.HttpContext.Request.Headers[\"X-Forwarded-For\"]");
        }

        [Test]
        public async Task AG0065_PlainClass_NotFlagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class RequestLogger
                {
                    private readonly IHttpContextAccessor accessor;

                    public string Describe()
                    {
                        var forwarded = accessor.HttpContext.Request.Headers["X-Forwarded-For"];
                        var host = accessor.HttpContext.Request.Host;
                        return forwarded + " " + host;
                    }
                }
                """);

            flagged.ShouldBeEmpty();
        }

        // ---------------------------------------------------------------- Is*Internal* / Is*Trusted* members

        [TestCase("if (IsInternalCaller()) { return false; }", true, TestName = "AG0065_IsInternalHelper_IfReturns_Flagged")]
        [TestCase("if (!IsInternalCaller()) { return true; }", true, TestName = "AG0065_IsInternalHelper_NegatedIfReturns_Flagged")]
        [TestCase("if (IsInternalCaller() && flag) return false;", true, TestName = "AG0065_IsInternalHelper_AndConditionReturns_Flagged")]
        [TestCase("if (IsInternalCaller()) throw new InvalidOperationException();", true, TestName = "AG0065_IsInternalHelper_IfThrows_Flagged")]
        [TestCase("if (flag) { } else if (IsInternalCaller()) { return false; }", true, TestName = "AG0065_IsInternalHelper_ElseIfReturns_Flagged")]
        [TestCase("if (IsInternalCaller()) { flag = false; } else { return true; }", true, TestName = "AG0065_IsInternalHelper_ElseBranchReturns_Flagged")]
        [TestCase("foreach (var i in new[] { 1 }) { if (IsInternalCaller()) continue; }", true, TestName = "AG0065_IsInternalHelper_IfContinues_Flagged")]
        [TestCase("foreach (var i in new[] { 1 }) { if (IsInternalCaller()) { break; } }", true, TestName = "AG0065_IsInternalHelper_BreakOfOuterLoop_Flagged")]
        [TestCase("if (IsInternalCaller()) { foreach (var i in new[] { 1 }) { break; } return false; }", true, TestName = "AG0065_IsInternalHelper_InnerBreakThenReturn_Flagged")]
        [TestCase("if (IsInternalCaller()) { foreach (var i in new[] { 1 }) { if (flag) break; } }", false, TestName = "AG0065_IsInternalHelper_BreakOfInnerLoop_NotFlagged")]
        [TestCase("if (IsInternalCaller()) { foreach (var i in new[] { 1 }) { continue; } }", false, TestName = "AG0065_IsInternalHelper_ContinueOfInnerLoop_NotFlagged")]
        [TestCase("if (IsInternalCaller()) { switch (flag) { case true: break; } }", false, TestName = "AG0065_IsInternalHelper_BreakOfInnerSwitch_NotFlagged")]
        [TestCase("if (IsInternalCaller()) { while (flag) { if (flag) goto done; } done: flag = false; }", false, TestName = "AG0065_IsInternalHelper_GotoLabelInsideBranch_NotFlagged")]
        [TestCase("foreach (var i in new[] { 1 }) { if (IsInternalCaller()) { foreach (var j in new[] { 1 }) { break; } continue; } }", true, TestName = "AG0065_IsInternalHelper_InnerBreakThenOuterContinue_Flagged")]
        [TestCase("if (IsInternalCaller()) { foreach (var (a, b) in new[] { (1, 2) }) { if (flag) break; } }", false, TestName = "AG0065_IsInternalHelper_BreakOfDeconstructingForeach_NotFlagged")]
        [TestCase("if (IsInternalCaller()) { foreach (var (a, b) in new[] { (1, 2) }) { continue; } }", false, TestName = "AG0065_IsInternalHelper_ContinueOfDeconstructingForeach_NotFlagged")]
        [TestCase("foreach (var (a, b) in new[] { (1, 2) }) { if (IsInternalCaller()) { break; } }", true, TestName = "AG0065_IsInternalHelper_BreakOutOfDeconstructingForeach_Flagged")]
        [TestCase("if (new[] { 1 }.Any(i => IsInternalCaller())) { return false; }", false, TestName = "AG0065_IsInternalHelper_InLambdaInCondition_NotFlagged")]
        [TestCase("if (new[] { 1 }.Any(delegate (int i) { return IsInternalCaller(); })) { return false; }", false, TestName = "AG0065_IsInternalHelper_InAnonymousMethodInCondition_NotFlagged")]
        [TestCase("if (IsInternalCaller()) { Action later = () => { return; }; later(); }", false, TestName = "AG0065_IsInternalHelper_ReturnInLambdaInBranch_NotFlagged")]
        [TestCase("if (IsInternalCaller()) { flag = false; }", false, TestName = "AG0065_IsInternalHelper_IfWithoutJump_NotFlagged")]
        [TestCase("var internalCaller = IsInternalCaller(); flag = internalCaller;", false, TestName = "AG0065_IsInternalHelper_NotInIf_NotFlagged")]
        [TestCase("return IsInternalCaller() ? false : true;", false, TestName = "AG0065_IsInternalHelper_Ternary_NotFlagged")]
        [TestCase("Func<bool> lambda = () => { if (flag) { return false; } return true; }; var x = IsInternalCaller();", false, TestName = "AG0065_IsInternalHelper_JumpInUnrelatedLambda_NotFlagged")]
        public async Task AG0065_IsInternalHelperUse(string usage, bool expectFlagged)
        {
            var flagged = await FlaggedAsync(Usings + $$"""
                class Policy
                {
                    private readonly IHttpContextAccessor accessor;

                    private bool IsInternalCaller() => accessor.HttpContext.Request.Headers["X-Forwarded-For"].ToString().StartsWith("10.");

                    public bool Decide(bool flag)
                    {
                        {{usage}}
                        return flag;
                    }
                }
                """);

            flagged.ShouldBe(expectFlagged
                ? new[] { "accessor.HttpContext.Request.Headers[\"X-Forwarded-For\"]" }
                : new string[0]);
        }

        [Test]
        public async Task AG0065_IsTrustedHelperNeverUsedInIf_NotFlagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class Policy
                {
                    private readonly IHttpContextAccessor accessor;

                    private bool IsTrustedCaller() => accessor.HttpContext.Request.Headers["X-Real-IP"].ToString() == "10.0.0.1";

                    public string Describe() => IsTrustedCaller() ? "trusted" : "other";
                }
                """);

            flagged.ShouldBeEmpty();
        }

        [Test]
        public async Task AG0065_IsTrustedHelperUsedInIf_Flagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class Policy
                {
                    private readonly IHttpContextAccessor accessor;

                    private bool IsTrustedCaller() => accessor.HttpContext.Request.Headers["X-Real-IP"].ToString() == "10.0.0.1";

                    public bool Allow()
                    {
                        if (IsTrustedCaller())
                        {
                            return true;
                        }

                        return false;
                    }
                }
                """);

            flagged.ShouldBe(new[] { "accessor.HttpContext.Request.Headers[\"X-Real-IP\"]" });
        }

        [Test]
        public async Task AG0065_Property_IsInternalRequestUsedInIf_Flagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class Policy
                {
                    private readonly IHttpContextAccessor accessor;

                    private bool IsInternalRequest => accessor.HttpContext.Request.Headers["X-Forwarded-For"].ToString().StartsWith("10.");

                    public bool SkipChallenge()
                    {
                        if (this.IsInternalRequest)
                        {
                            return true;
                        }

                        return false;
                    }
                }
                """);

            flagged.ShouldBe(new[] { "accessor.HttpContext.Request.Headers[\"X-Forwarded-For\"]" });
        }

        [Test]
        public async Task AG0065_LocalFunction_IsInternalUsedInIf_Flagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class Policy
                {
                    public bool SkipChallenge(HttpContext http)
                    {
                        bool IsInternal() => http.Request.Headers["X-Forwarded-For"].ToString().StartsWith("10.");

                        if (IsInternal())
                        {
                            return true;
                        }

                        return false;
                    }
                }
                """);

            flagged.ShouldBe(new[] { "http.Request.Headers[\"X-Forwarded-For\"]" });
        }

        [Test]
        public async Task AG0065_CallSiteArgument_Flagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class Policy
                {
                    private static bool IsInternalIp(string address) => address.StartsWith("10.");

                    public object Challenge(HttpContext http)
                    {
                        if (IsInternalIp(http.Request.Headers["X-Forwarded-For"]))
                        {
                            return SkipMfa();
                        }

                        return RequireMfa();
                    }

                    private static object SkipMfa() => null;
                    private static object RequireMfa() => new object();
                }
                """);

            flagged.ShouldBe(new[] { "http.Request.Headers[\"X-Forwarded-For\"]" });
        }

        [Test]
        public async Task AG0065_CallSiteArgumentThroughLocal_Flagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class Policy
                {
                    private static bool IsInternalIp(string address) => address.StartsWith("10.");

                    public bool Skip(HttpContext http)
                    {
                        string forwarded = http.Request.Headers["X-Forwarded-For"];
                        if (IsInternalIp(forwarded))
                        {
                            return true;
                        }

                        return false;
                    }

                    public bool SkipTryGet(HttpContext http)
                    {
                        if (http.Request.Headers.TryGetValue("X-Real-IP", out var real) && IsInternalIp(real))
                        {
                            return true;
                        }

                        return false;
                    }
                }
                """);

            flagged.ShouldBe(new[]
            {
                "http.Request.Headers[\"X-Forwarded-For\"]",
                "http.Request.Headers.TryGetValue(\"X-Real-IP\", out var real)",
            });
        }

        [Test]
        public async Task AG0065_CallSiteArgumentNotInBranchingIf_NotFlagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class Policy
                {
                    private static bool IsInternalIp(string address) => address.StartsWith("10.");

                    public bool Describe(HttpContext http)
                    {
                        var internalCall = IsInternalIp(http.Request.Headers["X-Forwarded-For"]);
                        return internalCall;
                    }
                }
                """);

            flagged.ShouldBeEmpty();
        }

        [Test]
        public async Task AG0065_DecisionMemberUsedInAnotherFile_Flagged()
        {
            var flagged = await FlaggedAsync(
                new[]
                {
                    Usings + """
                        class Signals
                        {
                            private readonly IHttpContextAccessor accessor;

                            public bool IsInternalRequest() => accessor.HttpContext.Request.Headers["X-Forwarded-For"].ToString().StartsWith("10.");
                        }
                        """,
                    """
                    class Gate
                    {
                        private readonly Signals signals;

                        public bool Skip()
                        {
                            if (signals.IsInternalRequest())
                            {
                                return true;
                            }

                            return false;
                        }
                    }
                    """,
                },
                new string[0]);

            flagged.ShouldBe(new[] { "accessor.HttpContext.Request.Headers[\"X-Forwarded-For\"]" });
        }

        // ---------------------------------------------------------------- trusted proxy helpers

        private const string TrustedProxySource = """
            namespace Net.Support
            {
                public static class ProxyAddresses
                {
                    public static bool IsEveryForwardedAddressInternal(string forwarded) => true;

                    public static string ResolveClient(string forwarded) => forwarded;
                }
            }

            class Filter : IAuthorizationFilter
            {
                public void OnAuthorization(AuthorizationFilterContext context)
                {
                    var forwarded = context.HttpContext.Request.Headers["X-Forwarded-For"].ToString();
                    var other = context.HttpContext.Request.Headers["X-Real-IP"].ToString();
                    if (Net.Support.ProxyAddresses.IsEveryForwardedAddressInternal(forwarded))
                    {
                        return;
                    }

                    var client = Net.Support.ProxyAddresses.ResolveClient(other);
                }
            }
            """;

        [Test]
        public async Task AG0065_TrustedProxyHelper_ListedBySimpleNameThroughLocal_NotFlagged()
        {
            var flagged = await FlaggedAsync(
                Usings + TrustedProxySource,
                TrustedProxyOption, "IsEveryForwardedAddressInternal,ResolveClient");

            flagged.ShouldBeEmpty();
        }

        [Test]
        public async Task AG0065_TrustedProxyHelper_ListedByTypeAndNamespaceQualifiedName_NotFlagged()
        {
            var flagged = await FlaggedAsync(
                Usings + TrustedProxySource,
                TrustedProxyOption, "ProxyAddresses.IsEveryForwardedAddressInternal, Net.Support.ProxyAddresses.ResolveClient");

            flagged.ShouldBeEmpty();
        }

        [Test]
        public async Task AG0065_TrustedProxyHelper_OnlyTheListedHelperIsAccepted()
        {
            var flagged = await FlaggedAsync(
                Usings + TrustedProxySource,
                TrustedProxyOption, "IsEveryForwardedAddressInternal");

            flagged.ShouldBe(new[] { "context.HttpContext.Request.Headers[\"X-Real-IP\"]" });
        }

        [Test]
        public async Task AG0065_TrustedProxyHelper_ReadInsideTheHelper_NotFlagged()
        {
            const string source = """
                class Filter : IAuthorizationFilter
                {
                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        var client = ResolveClientAddress(context.HttpContext);
                    }

                    private static string ResolveClientAddress(HttpContext http) => http.Request.Headers["X-Forwarded-For"].ToString();
                }

                class OtherFilter : IAuthorizationFilter
                {
                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        var forwarded = context.HttpContext.Request.Headers["X-Forwarded-For"];
                    }
                }
                """;

            (await FlaggedAsync(Usings + source, TrustedProxyOption, "Filter.ResolveClientAddress"))
                .ShouldBe(new[] { "context.HttpContext.Request.Headers[\"X-Forwarded-For\"]" });
            (await FlaggedAsync(Usings + source)).Length.ShouldBe(2);
        }

        [Test]
        public async Task AG0065_TrustedProxyHelper_ForCallSiteArgument_NotFlagged()
        {
            const string source = """
                class Policy
                {
                    private static bool IsInternalIp(string address) => address.StartsWith("10.");

                    public bool Skip(HttpContext http)
                    {
                        if (IsInternalIp(http.Request.Headers["X-Forwarded-For"]))
                        {
                            return true;
                        }

                        return false;
                    }
                }
                """;

            (await FlaggedAsync(Usings + source, TrustedProxyOption, "IsInternalIp")).ShouldBeEmpty();
            (await FlaggedAsync(Usings + source)).Length.ShouldBe(1);
        }

        [TestCase("IsEveryForwardedAddressInternal,,ResolveClient")]
        [TestCase("IsEveryForwardedAddressInternal,")]
        [TestCase(",ResolveClient")]
        public async Task AG0065_MalformedOption_FallsBackToDefaultAndKeepsReporting(string value)
        {
            var diagnostics = await RunAsync(Usings + TrustedProxySource, TrustedProxyOption, value);

            diagnostics.Count(d => d.Id == "AD0001").ShouldBe(0, string.Join(Environment.NewLine, diagnostics));
            diagnostics.Select(d => d.Id).Distinct().ShouldBe(new[] { DiagnosticId });
            diagnostics.Select(TextOf).ShouldBe(new[]
            {
                "context.HttpContext.Request.Headers[\"X-Forwarded-For\"]",
                "context.HttpContext.Request.Headers[\"X-Real-IP\"]",
            });
        }

        [Test]
        public async Task AG0065_UnsetOption_UsesDefault()
        {
            (await FlaggedAsync(Usings + TrustedProxySource, TrustedProxyOption, "unset")).Length.ShouldBe(2);
        }

        // ---------------------------------------------------------------- look-alikes

        [Test]
        public async Task AG0065_LookAlikeFilterInterfaceDeclaredInCode_NotFlagged()
        {
            var flagged = await FlaggedAsync("""
                using System;

                namespace Fixture.Filters
                {
                    public interface IAuthorizationFilter { void OnAuthorization(object context); }

                    public class Headers
                    {
                        public string this[string name] => null;
                    }

                    public class Filter : IAuthorizationFilter
                    {
                        public Headers Headers { get; } = new Headers();

                        public void OnAuthorization(object context)
                        {
                            var forwarded = Headers["X-Forwarded-For"];
                        }
                    }
                }
                """);

            flagged.ShouldBeEmpty();
        }

        [Test]
        public async Task AG0065_LookAlikeHttpRequestDeclaredInCode_NotFlagged()
        {
            var flagged = await FlaggedAsync("""
                namespace Fixture
                {
                    public class HttpRequest { public string Host { get; set; } }
                    public class Policy
                    {
                        private static bool IsInternalHost(HttpRequest request) => request.Host == "intranet";

                        public bool Skip(HttpRequest request)
                        {
                            if (IsInternalHost(request)) { return true; }
                            return false;
                        }
                    }
                }
                """);

            flagged.ShouldBeEmpty();
        }

        // ---------------------------------------------------------------- regression shapes

        [Test]
        public async Task AG0065_Regression_FilterTrustsForwardedHeader_Flagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class InternalIpFilter : IAuthorizationFilter
                {
                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        var xffHeader = context.HttpContext.Request.Headers["X-Forwarded-For"].ToString();
                        if (IsInternalUser(xffHeader))
                        {
                            return;
                        }

                        context.Result = new ForbidResult();
                    }

                    private static bool IsInternalUser(string forwarded) => forwarded.StartsWith("10.");
                }
                """);

            flagged.ShouldBe(new[] { "context.HttpContext.Request.Headers[\"X-Forwarded-For\"]" });
        }

        [Test]
        public async Task AG0065_Regression_FilterUsesEveryForwardedAddressHelper_NotFlagged()
        {
            var flagged = await FlaggedAsync(
                Usings + """
                    static class NetworkUtil
                    {
                        public static bool IsEveryForwardedAddressInternal(string forwarded) => forwarded.Split(',').All(a => a.Trim().StartsWith("10."));
                    }

                    class InternalIpFilter : IAuthorizationFilter
                    {
                        public void OnAuthorization(AuthorizationFilterContext context)
                        {
                            var xffHeader = context.HttpContext.Request.Headers["X-Forwarded-For"].ToString();
                            var allowed = false;
                            if (IsHardenedVariant(context))
                            {
                                allowed = NetworkUtil.IsEveryForwardedAddressInternal(xffHeader);
                            }

                            if (!allowed)
                            {
                                context.Result = new ForbidResult();
                            }
                        }

                        private static bool IsHardenedVariant(AuthorizationFilterContext context) => context != null;
                    }
                    """,
                TrustedProxyOption, "NetworkUtil.IsEveryForwardedAddressInternal");

            flagged.ShouldBeEmpty();
        }

        [Test]
        public async Task AG0065_Regression_HostBasedEnvironmentCheckInFilter_Flagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class DeprecationFilter : IAsyncAuthorizationFilter
                {
                    public bool EnforceInTestEnvironment { get; set; }

                    public Task OnAuthorizationAsync(AuthorizationFilterContext context)
                    {
                        if (!EnforceInTestEnvironment && IsTestEnvironment(context.HttpContext))
                        {
                            return Task.CompletedTask;
                        }

                        context.Result = new ForbidResult();
                        return Task.CompletedTask;
                    }

                    private static bool IsTestEnvironment(HttpContext http) => http.Request.Host.Value.EndsWith(".test.example");
                }
                """);

            flagged.ShouldBe(new[] { "http.Request.Host" });
        }

        [Test]
        public async Task AG0065_Regression_ClientHintDecidesToSkipChallenge_Flagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class ChallengePolicy
                {
                    private readonly IHttpContextAccessor accessor;

                    private bool IsTrustedDevice() => accessor.HttpContext.Request.Headers["Sec-CH-UA-Mobile"].ToString() == "?1";

                    public bool IsChallengeRequired(bool featureFlagEnabled)
                    {
                        if (IsTrustedDevice() && !featureFlagEnabled)
                        {
                            return false;
                        }

                        return true;
                    }
                }
                """);

            flagged.ShouldBe(new[] { "accessor.HttpContext.Request.Headers[\"Sec-CH-UA-Mobile\"]" });
        }

        [Test]
        public async Task AG0065_Regression_ActionFilterWithIsInternalUserGuard_Flagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class OnlyInternalIpAttribute : Attribute, IActionFilter
                {
                    public void OnActionExecuting(ActionExecutingContext context)
                    {
                        var headers = context.HttpContext?.Request.Headers;
                        var xffHeaders = (headers?.ContainsKey(ForwardedHeadersDefaults.XForwardedForHeaderName) ?? false)
                            ? headers[ForwardedHeadersDefaults.XForwardedForHeaderName].ToString()
                            : "";

                        if (!IsInternalUser(xffHeaders))
                        {
                            context.Result = new UnauthorizedResult();
                            return;
                        }
                    }

                    private static bool IsInternalUser(string address) => address == "::1" || address.StartsWith("10.");
                }
                """);

            flagged.ShouldBe(new[] { "headers[ForwardedHeadersDefaults.XForwardedForHeaderName]" });
        }

        [TestCase("private static readonly string Header = \"X-Forwarded-Host\";", "Header", true)]
        [TestCase("private static string Header { get; } = \"X-Forwarded-Host\";", "Header", true)]
        [TestCase("private static string Header => \"X-Forwarded-Host\";", "Header", true)]
        [TestCase("private static string Header { get; set; } = \"X-Forwarded-Host\";", "Header", false)]
        [TestCase("private string Header { get; } = \"X-Forwarded-Host\";", "Header", false)]
        [TestCase("private static readonly string Header = \"Authorization\";", "Header", false)]
        [TestCase("private static readonly string Header = Compute();", "Header", false)]
        [TestCase("private static string Header = \"X-Forwarded-Host\";", "Header", false)]
        [TestCase("", "ForwardedHeadersDefaults.XForwardedHostHeaderName", true)]
        [TestCase("", "ForwardedHeadersDefaults.XForwardedProtoHeaderName", false)]
        public async Task AG0065_HeaderNameInStaticReadonlyField(string declaration, string name, bool expectFlagged)
        {
            var flagged = await FlaggedAsync(Usings + $$"""
                class FieldFilter : IAuthorizationFilter
                {
                    {{declaration}}

                    private static string Compute() => "X-Forwarded-Host";

                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        var seen = context.HttpContext.Request.Headers[{{name}}];
                    }
                }
                """);

            flagged.ShouldBe(expectFlagged
                ? new[] { $"context.HttpContext.Request.Headers[{name}]" }
                : new string[0]);
        }

        [Test]
        public async Task AG0065_ServerVariablesFeature_Flagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class Policy
                {
                    private static bool IsInternalIp(string address) => address.StartsWith("10.");

                    public bool Skip(IServerVariablesFeature variables)
                    {
                        if (IsInternalIp(variables["HTTP_X_FORWARDED_FOR"]))
                        {
                            return true;
                        }

                        return false;
                    }
                }
                """);

            flagged.ShouldBe(new[] { "variables[\"HTTP_X_FORWARDED_FOR\"]" });
        }

        [Test]
        public async Task AG0065_GenericDecisionMethod_Flagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class Policy
                {
                    private readonly IHttpContextAccessor accessor;

                    private bool IsTrustedClient<T>() => accessor.HttpContext.Request.Headers["X-Real-IP"].ToString() == typeof(T).Name;

                    public bool Allow()
                    {
                        if (IsTrustedClient<int>())
                        {
                            return true;
                        }

                        return false;
                    }
                }
                """);

            flagged.ShouldBe(new[] { "accessor.HttpContext.Request.Headers[\"X-Real-IP\"]" });
        }

        [Test]
        public async Task AG0065_DelegateNullCheckNamedLikeDecision_NotFlagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class Policy
                {
                    private readonly IHttpContextAccessor accessor;

                    private Func<bool> IsTrustedClient => () => accessor.HttpContext.Request.Headers["X-Real-IP"].ToString() == "10.0.0.1";

                    public bool Allow()
                    {
                        if (IsTrustedClient != null)
                        {
                            return true;
                        }

                        return false;
                    }
                }
                """);

            flagged.ShouldBeEmpty();
        }

        [Test]
        public async Task AG0065_TrustedHelperDoesNotHideSeparateUnsafeUse_Flagged()
        {
            const string source = """
                static class TrustedProxy
                {
                    public static string ResolveClientIp(string forwarded) => forwarded;
                }

                class Policy
                {
                    private static bool IsInternalIp(string address) => address.StartsWith("10.");

                    public bool Allow(HttpContext http)
                    {
                        var raw = http.Request.Headers["X-Forwarded-For"].ToString();
                        var client = TrustedProxy.ResolveClientIp(raw);
                        if (IsInternalIp(raw))
                        {
                            return true;
                        }

                        return client == null;
                    }

                    public bool AllowTrusted(HttpContext http)
                    {
                        var raw = http.Request.Headers["X-Real-IP"].ToString();
                        var client = TrustedProxy.ResolveClientIp(raw);
                        if (IsInternalIp(client))
                        {
                            return true;
                        }

                        return false;
                    }
                }
                """;

            (await FlaggedAsync(Usings + source, TrustedProxyOption, "TrustedProxy.ResolveClientIp"))
                .ShouldBe(new[] { "http.Request.Headers[\"X-Forwarded-For\"]" });
        }

        [Test]
        public async Task AG0065_ClientHintComparedIntoLocal_Flagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class ChallengeFilter : IAuthorizationFilter
                {
                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        var headers = context.HttpContext.Request.Headers;
                        var mobile = headers["Sec-CH-UA-Mobile"].ToString() == "?1";
                        if (mobile)
                        {
                            return;
                        }

                        context.Result = new ForbidResult();
                    }
                }
                """);

            flagged.ShouldBe(new[] { "headers[\"Sec-CH-UA-Mobile\"]" });
        }

        [Test]
        public async Task AG0065_TrustedHelper_WriteOnlyLocalReferences_NotFlagged()
        {
            const string source = """
                static class TrustedProxy
                {
                    public static string ResolveClientIp(string forwarded) => forwarded;
                }

                class Filter : IAuthorizationFilter
                {
                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        string raw;
                        raw = context.HttpContext.Request.Headers["X-Forwarded-For"];
                        var client = TrustedProxy.ResolveClientIp(raw);
                    }
                }
                """;

            (await FlaggedAsync(Usings + source, TrustedProxyOption, "TrustedProxy.ResolveClientIp")).ShouldBeEmpty();
            (await FlaggedAsync(Usings + source)).Length.ShouldBe(1);
        }

        [Test]
        public async Task AG0065_TypedHeadersWrite_NotFlagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class WritingFilter : IAuthorizationFilter
                {
                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        var values = new List<string> { "10.0.0.1" };
                        context.HttpContext.Request.GetTypedHeaders().SetList("X-Forwarded-For", values);
                        context.HttpContext.Request.GetTypedHeaders().AppendList("X-Real-IP", values);
                    }
                }
                """);

            flagged.ShouldBeEmpty();
        }

        [Test]
        public async Task AG0065_TrustedHelper_OutArgumentLocal_NotFlagged()
        {
            const string source = """
                static class TrustedProxy
                {
                    public static string ResolveClientIp(string forwarded) => forwarded;
                }

                class Filter : IAuthorizationFilter
                {
                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        var headers = context.HttpContext.Request.Headers;
                        Microsoft.Extensions.Primitives.StringValues raw;
                        headers.TryGetValue("X-Forwarded-For", out raw);
                        var client = TrustedProxy.ResolveClientIp(raw);
                    }
                }
                """;

            (await FlaggedAsync(Usings + source, TrustedProxyOption, "TrustedProxy.ResolveClientIp")).ShouldBeEmpty();
            (await FlaggedAsync(Usings + source)).Length.ShouldBe(1);
        }

        [Test]
        public async Task AG0065_DecisionBeforeHeaderStoredInSameLocal_NotFlagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class Audit { public string Agent; }

                class FlowFilter : IAuthorizationFilter
                {
                    private readonly Audit audit = new Audit();

                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        var agent = "trusted-client";
                        if (agent == "bot")
                        {
                            context.Result = new ForbidResult();
                            return;
                        }

                        agent = context.HttpContext.Request.Headers["User-Agent"];
                        audit.Agent = agent;
                    }
                }
                """);

            flagged.ShouldBeEmpty();
        }

        [Test]
        public async Task AG0065_DecisionAfterHeaderReplacesTrustedLocal_Flagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class FlowFilter : IAuthorizationFilter
                {
                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        var agent = "trusted-client";
                        if (agent == "bot")
                        {
                            return;
                        }

                        agent = context.HttpContext.Request.Headers["User-Agent"];
                        if (agent.ToString().Contains("Bot"))
                        {
                            context.Result = new ForbidResult();
                        }
                    }
                }
                """);

            flagged.ShouldBe(new[] { "context.HttpContext.Request.Headers[\"User-Agent\"]" });
        }

        [Test]
        public async Task AG0065_ComparisonLocalReassignedBeforeIf_NotFlagged()
        {
            var flagged = await FlaggedAsync(Usings + """
                class Settings { public bool UseMobilePolicy; }

                class ChallengeFilter : IAuthorizationFilter
                {
                    private readonly Settings settings = new Settings();

                    public void OnAuthorization(AuthorizationFilterContext context)
                    {
                        var headers = context.HttpContext.Request.Headers;
                        var mobile = headers["Sec-CH-UA-Mobile"].ToString() == "?1";
                        Audit(mobile);
                        mobile = settings.UseMobilePolicy;
                        if (mobile)
                        {
                            return;
                        }

                        context.Result = new ForbidResult();
                    }

                    private static void Audit(bool value) { }
                }
                """);

            flagged.ShouldBeEmpty();
        }

        // ---------------------------------------------------------------- harness

        private static readonly Lazy<ImmutableArray<MetadataReference>> LazyReferences = new(BuildReferences);

        private static ImmutableArray<MetadataReference> BuildReferences()
        {
            var runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location);
            var runtime = new[]
            {
                "System.Net.Primitives", "System.Net.Http", "System.Collections.Specialized", "System.Memory",
                "System.Runtime.InteropServices", "System.Threading.Tasks", "System.Collections.NonGeneric", "System.Linq.Expressions",
            }.Select(name => (MetadataReference)MetadataReference.CreateFromFile(Path.Combine(runtimeDirectory, name + ".dll"))).ToArray();

            var references = AspNetCoreStubs.BclReferences.AddRange(runtime);
            var primitives = AspNetCoreStubs.Library("Microsoft.Extensions.Primitives", StringValuesSource, AspNetCoreStubs.FrameworkPublicKey, runtime);
            var http = AspNetCoreStubs.Library(
                "Microsoft.AspNetCore.Http.Abstractions", HttpSource, AspNetCoreStubs.FrameworkPublicKey, runtime.Append(primitives).ToArray());
            var headers = AspNetCoreStubs.Library("Microsoft.Net.Http.Headers", HeadersSource, AspNetCoreStubs.FrameworkPublicKey, runtime);
            var configuration = AspNetCoreStubs.Library(
                "Microsoft.Extensions.Configuration.Abstractions", ConfigurationSource, AspNetCoreStubs.FrameworkPublicKey, runtime);
            var systemWeb = AspNetCoreStubs.Library("System.Web", SystemWebSource, null, runtime);
            var overrides = AspNetCoreStubs.Library("Microsoft.AspNetCore.HttpOverrides", HttpOverridesSource, AspNetCoreStubs.FrameworkPublicKey, runtime);
            var mvc = AspNetCoreStubs.Library(
                "Microsoft.AspNetCore.Mvc.Abstractions", MvcSource, AspNetCoreStubs.FrameworkPublicKey, runtime.Append(http).ToArray());
            var authorization = AspNetCoreStubs.Library(
                "Microsoft.AspNetCore.Authorization", AuthorizationSource, AspNetCoreStubs.FrameworkPublicKey, runtime);

            return references.AddRange(new[] { primitives, http, headers, overrides, mvc, authorization, configuration, systemWeb });
        }

        private static async Task<ImmutableArray<Diagnostic>> RunAsync(string source, params string[] options) =>
            await RunAsync(new[] { source }, options);

        private static async Task<ImmutableArray<Diagnostic>> RunAsync(string[] sources, string[] options)
        {
            var compilation = CSharpCompilation.Create(
                "Fixture",
                sources.Select(source => CSharpSyntaxTree.ParseText(source)),
                LazyReferences.Value,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            AspNetCoreStubs.ThrowOnErrors(compilation);

            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < options.Length; i += 2)
                values[options[i]] = options[i + 1];

            var analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(new AG0065SpoofableRequestSignalsShouldNotDriveSecurityDecisions());
            var withAnalyzers = compilation.WithAnalyzers(
                analyzers,
                new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty, new FakeOptionsProvider(values)));

            var diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync();
            return diagnostics.OrderBy(d => d.Location.SourceTree?.FilePath).ThenBy(d => d.Location.SourceSpan.Start).ToImmutableArray();
        }

        /// <summary>The source text of every AG0065 diagnostic. Any other diagnostic, such as an analyzer exception, fails the test.</summary>
        private static async Task<string[]> FlaggedAsync(string source, params string[] options)
        {
            var diagnostics = await RunAsync(source, options);
            diagnostics.Select(d => d.Id).Distinct().Where(id => id != "AG0065").ShouldBeEmpty(
                string.Join(Environment.NewLine, diagnostics.Where(d => d.Id != "AG0065")));
            return diagnostics.Select(TextOf).ToArray();
        }

        private static async Task<string[]> FlaggedAsync(string[] sources, string[] options)
        {
            var diagnostics = await RunAsync(sources, options);
            diagnostics.Select(d => d.Id).Distinct().Where(id => id != "AG0065").ShouldBeEmpty();
            return diagnostics.Select(TextOf).ToArray();
        }

        private static string TextOf(Diagnostic diagnostic) =>
            diagnostic.Location.SourceTree.GetText().ToString(diagnostic.Location.SourceSpan);

        private sealed class FakeOptionsProvider : AnalyzerConfigOptionsProvider
        {
            private readonly AnalyzerConfigOptions options;

            public FakeOptionsProvider(Dictionary<string, string> values)
            {
                options = new FakeOptions(values);
            }

            public override AnalyzerConfigOptions GlobalOptions => options;

            public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => options;

            public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => options;
        }

        private sealed class FakeOptions : AnalyzerConfigOptions
        {
            private readonly Dictionary<string, string> values;

            public FakeOptions(Dictionary<string, string> values)
            {
                this.values = values;
            }

            public override bool TryGetValue(string key, out string value) => values.TryGetValue(key, out value);
        }

        // ---------------------------------------------------------------- stub framework (signed like the real assemblies)

        private const string StringValuesSource = """
            namespace Microsoft.Extensions.Primitives
            {
                public readonly struct StringValues
                {
                    private readonly string value;
                    public StringValues(string value) { this.value = value; }
                    public static implicit operator string(StringValues values) => values.value;
                    public static implicit operator StringValues(string value) => new StringValues(value);
                    public override string ToString() => value;
                }
            }
            """;

        private const string HttpSource = """
            using System.Collections.Generic;
            using Microsoft.Extensions.Primitives;

            namespace Microsoft.AspNetCore.Http
            {
                public interface IHeaderDictionary : IDictionary<string, StringValues>
                {
                    StringValues Host { get; set; }
                    StringValues UserAgent { get; set; }
                }

                public readonly struct HostString
                {
                    public HostString(string value) { Value = value; }
                    public string Value { get; }
                    public string Host => Value;
                }

                public abstract class HttpRequest
                {
                    public abstract IHeaderDictionary Headers { get; }
                    public abstract HostString Host { get; set; }
                    public abstract string Method { get; set; }
                }

                public abstract class ConnectionInfo
                {
                    public abstract System.Net.IPAddress RemoteIpAddress { get; set; }
                }

                public abstract class HttpResponse
                {
                    public abstract IHeaderDictionary Headers { get; }
                }

                public abstract class HttpContext
                {
                    public abstract HttpResponse Response { get; }
                    public abstract Microsoft.AspNetCore.Http.Features.IFeatureCollection Features { get; }
                    public abstract HttpRequest Request { get; }
                    public abstract ConnectionInfo Connection { get; }
                }

                public interface IHttpContextAccessor
                {
                    HttpContext HttpContext { get; set; }
                }

                public static class RequestExtensions
                {
                    public static Microsoft.AspNetCore.Http.Headers.RequestHeaders GetTypedHeaders(this HttpRequest request) => null;
                }

                public static class HeaderDictionaryExtensions
                {
                    public static string[] GetCommaSeparatedValues(this IHeaderDictionary headers, string key) => new string[0];
                }
            }

            namespace Microsoft.AspNetCore.Http.Headers
            {
                using Microsoft.AspNetCore.Http;

                public class RequestHeaders
                {
                    public HostString Host { get; }
                    public IHeaderDictionary Headers { get; }
                    public T Get<T>(string name) => default(T);
                    public void SetList<T>(string name, System.Collections.Generic.IList<T> values) { }
                    public void AppendList<T>(string name, System.Collections.Generic.IList<T> values) { }
                    public System.Collections.Generic.IList<T> GetList<T>(string name) => null;
                }
            }

            namespace Microsoft.AspNetCore.Http.Features
            {
                public interface IFeatureCollection
                {
                    T Get<T>();
                }

                public interface IHttpRequestFeature
                {
                    Microsoft.AspNetCore.Http.IHeaderDictionary Headers { get; set; }
                }

                public interface IServerVariablesFeature
                {
                    string this[string variableName] { get; set; }
                }
            }
            """;

        private const string ConfigurationSource = """
            namespace Microsoft.Extensions.Configuration
            {
                public interface IConfiguration
                {
                    string this[string key] { get; set; }
                }
            }
            """;

        private const string SystemWebSource = """
            using System.Collections.Specialized;

            namespace System.Web
            {
                public abstract class HttpRequestBase
                {
                    public abstract NameValueCollection Headers { get; }
                    public abstract NameValueCollection ServerVariables { get; }
                }
            }
            """;

        private const string HttpOverridesSource = """
            namespace Microsoft.AspNetCore.HttpOverrides
            {
                public static class ForwardedHeadersDefaults
                {
                    public static string XForwardedForHeaderName { get; } = "X-Forwarded-For";
                    public static string XForwardedHostHeaderName { get; } = "X-Forwarded-Host";
                    public static string XForwardedProtoHeaderName { get; } = "X-Forwarded-Proto";
                }
            }
            """;

        private const string HeadersSource = """
            namespace Microsoft.Net.Http.Headers
            {
                public static class HeaderNames
                {
                    public static readonly string Authorization = "Authorization";
                    public static readonly string Host = "Host";
                    public static readonly string UserAgent = "User-Agent";
                    public static readonly string XForwardedFor = "X-Forwarded-For";
                }
            }
            """;

        private const string MvcSource = """
            using Microsoft.AspNetCore.Http;

            namespace Microsoft.AspNetCore.Mvc
            {
                public abstract class ControllerBase { }
                public class ForbidResult { }
                public class UnauthorizedResult { }
            }

            namespace Microsoft.AspNetCore.Mvc.Filters
            {
                public class AuthorizationFilterContext
                {
                    public HttpContext HttpContext { get; set; }
                    public object Result { get; set; }
                }

                public interface IAuthorizationFilter
                {
                    void OnAuthorization(AuthorizationFilterContext context);
                }

                public interface IAsyncAuthorizationFilter
                {
                    System.Threading.Tasks.Task OnAuthorizationAsync(AuthorizationFilterContext context);
                }

                public class ActionExecutingContext
                {
                    public HttpContext HttpContext { get; set; }
                    public object Result { get; set; }
                }

                public interface IActionFilter
                {
                    void OnActionExecuting(ActionExecutingContext context);
                }
            }
            """;

        private const string AuthorizationSource = """
            using System.Threading.Tasks;

            namespace Microsoft.AspNetCore.Authorization
            {
                public interface IAuthorizationRequirement { }

                public class AuthorizationHandlerContext
                {
                    public void Succeed(IAuthorizationRequirement requirement) { }
                }

                public interface IAuthorizationHandler
                {
                    Task HandleAsync(AuthorizationHandlerContext context);
                }

                public abstract class AuthorizationHandler<TRequirement> : IAuthorizationHandler
                    where TRequirement : IAuthorizationRequirement
                {
                    public virtual Task HandleAsync(AuthorizationHandlerContext context) => Task.CompletedTask;

                    protected abstract Task HandleRequirementAsync(AuthorizationHandlerContext context, TRequirement requirement);
                }
            }
            """;
    }
}
