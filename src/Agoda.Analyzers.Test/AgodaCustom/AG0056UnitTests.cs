using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Agoda.Analyzers.AgodaCustom;
using Agoda.Analyzers.Test.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using NUnit.Framework;
using Shouldly;

namespace Agoda.Analyzers.Test.AgodaCustom;

// AG0056: anonymous endpoints must be explicitly allow-listed. Controllers only.
//
// Axis                | Cases                                              | Test
// --------------------+----------------------------------------------------+------------------------------------------
// Where AllowAnonymous| action, controller, base controller, override      | AllowAnonymousOnTestRoute_Flagged,
//                     |                                                    | ClassLevel..., BaseController..., Override...
// Route               | allow-listed, other, absolute, parameter, none     | HealthRoute_NotFlagged, *Route*_Flagged
//                     | class prefix + action template, multi route        | ClassRoute..., MultipleRoutes...
// Segment match       | case-insensitive, whole segment only               | CaseInsensitive, PartialSegment, ParameterSegment
// Verb                | GET/HEAD/OPTIONS, POST/PUT/PATCH/DELETE,           | HealthRoute_NotFlagged, PostToAllowListedRoute_Flagged,
//                     | AcceptVerbs, no verb constraint                    | AcceptVerbs..., NoHttpMethodConstraint...
// Option              | default, editorconfig, empty, malformed,           | AllowListFromEditorconfig_Honoured, Empty..., Malformed...
//                     | per file of a partial controller                   | PartialController...
// Not controllers     | Minimal API, plain class, NonAction, look-alike    | MinimalApiStyle..., NonController, NonAction, LookAlike
// Report location     | attribute on action, action name                   | Location tests
// Regression          | generic rewrites of the 20 findings                | Regression_*
[TestFixture]
internal class AG0056UnitTests
{
    private const string Usings = @"
using System;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
";

    private const string OptionKey = "ag0056.anonymous_route_allow_list";

    private static readonly IReadOnlyDictionary<string, string> NoOptions = new Dictionary<string, string>();

    // ------------------------------------------------------------------------------------------ acceptance tests

    [Test]
    public async Task AG0056_AllowAnonymousOnTestRoute_Flagged()
    {
        var diagnostics = await Analyze(@"
public class TestController : ControllerBase
{
    [HttpGet(""test""), AllowAnonymous]
    public string Test() => ""x"";
}");

        diagnostics.Select(Subject).ShouldBe(new[] { "TestController.Test" });
        diagnostics.Single().GetMessage().ShouldContain("route 'test' has no segment in ag0056.anonymous_route_allow_list");
    }

    [Test]
    public async Task AG0056_ClassLevelAllowAnonymous_FlagsNonAllowListedActionsOnly()
    {
        var diagnostics = await Analyze(@"
[AllowAnonymous]
public class HealthCheckController : ControllerBase
{
    [HttpGet(""/api/health"")] public string Health() => ""ok"";
    [HttpGet(""/api/routes"")] public string Routes() => ""x"";
    [HttpGet(""/api/version"")] public string Version() => ""1"";
}");

        diagnostics.Select(Subject).ShouldBe(new[] { "HealthCheckController.Routes" });
    }

    [TestCase("health")]
    [TestCase("healthz")]
    [TestCase("ready")]
    [TestCase("readiness")]
    [TestCase("live")]
    [TestCase("liveness")]
    [TestCase("ping")]
    [TestCase("version")]
    [TestCase("api/health")]
    [TestCase("/api/v1/health/details")]
    public async Task AG0056_HealthRoute_NotFlagged(string route)
    {
        var diagnostics = await Analyze($@"
public class StatusController : ControllerBase
{{
    [HttpGet(""{route}""), AllowAnonymous]
    public string Probe() => ""ok"";
}}");

        diagnostics.ShouldBeEmpty();
    }

    [TestCase("HttpPost")]
    [TestCase("HttpPut")]
    [TestCase("HttpPatch")]
    [TestCase("HttpDelete")]
    public async Task AG0056_PostToAllowListedRoute_Flagged(string verbAttribute)
    {
        var diagnostics = await Analyze($@"
public class StatusController : ControllerBase
{{
    [{verbAttribute}(""health""), AllowAnonymous]
    public string Probe() => ""ok"";
}}");

        diagnostics.Select(Subject).ShouldBe(new[] { "StatusController.Probe" });
        diagnostics.Single().GetMessage().ShouldContain("only GET, HEAD and OPTIONS can be allow-listed");
    }

    // The brief asked for a Minimal API test; Minimal API endpoints are out of scope (controllers only), so this test
    // pins that only controllers are inspected.
    [Test]
    public async Task AG0056_MinimalApiStyleAllowAnonymousCall_NotFlagged()
    {
        var diagnostics = await Analyze(@"
public static class EndpointExtensions
{
    public static T AllowAnonymous<T>(this T builder) => builder;
    public static T MapGet<T>(this T app, string route, Func<string> handler) => app;
}

public class Startup
{
    public void Configure(object app)
    {
        app.MapGet(""/api/test"", () => ""x"").AllowAnonymous();
    }
}");

        diagnostics.ShouldBeEmpty();
    }

    [Test]
    public async Task AG0056_AllowListFromEditorconfig_Honoured()
    {
        const string source = @"
public class StatusController : ControllerBase
{
    [HttpGet(""health""), AllowAnonymous] public string Health() => ""ok"";
    [HttpGet(""login/callback""), AllowAnonymous] public string Callback() => ""ok"";
}";

        (await Analyze(source)).Select(Subject).ShouldBe(new[] { "StatusController.Callback" });

        var custom = Options("callback, Spa-Index");
        (await Analyze(source, custom)).Select(Subject).ShouldBe(new[] { "StatusController.Health" });
    }

    // ------------------------------------------------------------------------------------------ allow-list option

    [Test]
    public async Task AG0056_EmptyAllowList_FlagsEveryAnonymousAction()
    {
        var diagnostics = await Analyze(@"
public class StatusController : ControllerBase
{
    [HttpGet(""health""), AllowAnonymous] public string Health() => ""ok"";
}", Options(string.Empty));

        diagnostics.Select(Subject).ShouldBe(new[] { "StatusController.Health" });
    }

    [TestCase("health,,ping")]
    [TestCase("health,")]
    [TestCase(",health")]
    public async Task AG0056_MalformedAllowList_UsesTheDefaultListAndKeepsReporting(string value)
    {
        var diagnostics = await Analyze(@"
public class StatusController : ControllerBase
{
    [HttpGet(""health""), AllowAnonymous] public string Health() => ""ok"";
    [HttpGet(""debug""), AllowAnonymous] public string Debug() => ""x"";
    [HttpPost(""health""), AllowAnonymous] public string Trigger() => ""x"";
}", Options(value));

        // 'health' is in the default list, so it passes; the others are reported, and the message names the bad option.
        diagnostics.Select(Subject).ShouldBe(new[] { "StatusController.Debug", "StatusController.Trigger" });
        diagnostics[0].GetMessage().ShouldContain(OptionKey);
        diagnostics[0].GetMessage().ShouldContain("default list was used");
    }

    [Test]
    public async Task AG0056_PartialController_AllowListIsReadFromTheFileOfTheAction()
    {
        var firstFile = ("/src/First.cs", Usings + @"
public partial class StatusController : ControllerBase
{
    [HttpGet(""status""), AllowAnonymous] public string First() => ""ok"";
}");
        var secondFile = ("/src/Second.cs", Usings + @"
public partial class StatusController
{
    [HttpGet(""status""), AllowAnonymous] public string Second() => ""ok"";
}");

        // The second file lives in a folder that allow-lists the route; the first one (the first declaration) does not.
        var diagnostics = await AnalyzeFiles(
            new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["/src/First.cs"] = NoOptions,
                ["/src/Second.cs"] = Options("status"),
            },
            firstFile,
            secondFile);

        diagnostics.Select(Subject).ShouldBe(new[] { "StatusController.First" });

        // And the other way round.
        diagnostics = await AnalyzeFiles(
            new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["/src/First.cs"] = Options("status"),
                ["/src/Second.cs"] = NoOptions,
            },
            firstFile,
            secondFile);

        diagnostics.Select(Subject).ShouldBe(new[] { "StatusController.Second" });
    }

    // ------------------------------------------------------------------------------------------ segments and routes

    [Test]
    public async Task AG0056_SegmentMatchIsCaseInsensitive()
    {
        var diagnostics = await Analyze(@"
public class StatusController : ControllerBase
{
    [HttpGet(""API/Health""), AllowAnonymous] public string Probe() => ""ok"";
}");

        diagnostics.ShouldBeEmpty();
    }

    [TestCase("healthcheck")]
    [TestCase("health-details")]
    [TestCase("unhealthy")]
    [TestCase("api/versions")]
    public async Task AG0056_PartialSegmentMatch_Flagged(string route)
    {
        var diagnostics = await Analyze($@"
public class StatusController : ControllerBase
{{
    [HttpGet(""{route}""), AllowAnonymous] public string Probe() => ""ok"";
}}");

        diagnostics.Select(Subject).ShouldBe(new[] { "StatusController.Probe" });
    }

    [Test]
    public async Task AG0056_RouteParameterNamedLikeAnAllowListEntry_Flagged()
    {
        var diagnostics = await Analyze(@"
public class StatusController : ControllerBase
{
    [HttpGet(""api/{health}""), AllowAnonymous] public string Probe(string health) => ""ok"";
}");

        diagnostics.Select(Subject).ShouldBe(new[] { "StatusController.Probe" });
    }

    [Test]
    public async Task AG0056_ClassRoutePrefixCountsTowardsTheRoute()
    {
        var diagnostics = await Analyze(@"
[Route(""api/health"")]
public class StatusController : ControllerBase
{
    [HttpGet, AllowAnonymous] public string Overall() => ""ok"";
    [HttpGet(""details""), AllowAnonymous] public string Details() => ""ok"";
}

[Route(""api/debug"")]
public class DebugController : ControllerBase
{
    [HttpGet(""ping""), AllowAnonymous] public string Ping() => ""ok"";
    [HttpGet, AllowAnonymous] public string Dump() => ""x"";
}");

        // api/health and api/health/details contain 'health'; api/debug/ping contains 'ping'; api/debug does not match.
        diagnostics.Select(Subject).ShouldBe(new[] { "DebugController.Dump" });
    }

    [Test]
    public async Task AG0056_MultipleRoutes_EveryRouteMustBeAllowListed()
    {
        var diagnostics = await Analyze(@"
public class StatusController : ControllerBase
{
    [HttpGet(""health""), HttpGet(""debug/dump""), AllowAnonymous] public string Mixed() => ""ok"";
    [HttpGet(""health""), HttpGet(""ping""), AllowAnonymous] public string Both() => ""ok"";
}");

        diagnostics.Select(Subject).ShouldBe(new[] { "StatusController.Mixed" });
        diagnostics.Single().GetMessage().ShouldContain("route 'debug/dump'");
    }

    [Test]
    public async Task AG0056_ActionWithoutRouteAttribute_Flagged()
    {
        var diagnostics = await Analyze(@"
public class StatusController : ControllerBase
{
    [AllowAnonymous]
    [HttpGet]
    public string Health() => ""ok"";
}");

        diagnostics.Select(Subject).ShouldBe(new[] { "StatusController.Health" });
        diagnostics.Single().GetMessage().ShouldContain("route is not declared with route attributes");
    }

    // ------------------------------------------------------------------------------------------ verbs

    [Test]
    public async Task AG0056_NoHttpMethodConstraint_FlaggedEvenOnAllowListedRoute()
    {
        var diagnostics = await Analyze(@"
public class StatusController : ControllerBase
{
    [Route(""health""), AllowAnonymous] public string Probe() => ""ok"";
}");

        diagnostics.Select(Subject).ShouldBe(new[] { "StatusController.Probe" });
        diagnostics.Single().GetMessage().ShouldContain("no HTTP method constraint");
    }

    [Test]
    public async Task AG0056_NoHttpMethodConstraintOnControllerRoute_FlaggedEvenOnAllowListedRoute()
    {
        var diagnostics = await Analyze(@"
[Route(""health"")]
public class StatusController : ControllerBase
{
    [AllowAnonymous] public string Probe() => ""ok"";
}");

        diagnostics.Select(Subject).ShouldBe(new[] { "StatusController.Probe" });
    }

    [TestCase("HttpGet(\"health\")")]
    [TestCase("HttpHead(\"health\")")]
    [TestCase("HttpOptions(\"health\")")]
    [TestCase("AcceptVerbs(\"GET\", \"HEAD\", Route = \"health\")")]
    [TestCase("HttpGet(\"health\"), HttpGet(\"ping\")")]
    public async Task AG0056_ReadOnlyVerbsOnAllowListedRoute_NotFlagged(string attributes)
    {
        var diagnostics = await Analyze($@"
public class StatusController : ControllerBase
{{
    [{attributes}, AllowAnonymous] public string Probe() => ""ok"";
}}");

        diagnostics.ShouldBeEmpty();
    }

    [Test]
    public async Task AG0056_AcceptVerbsWithMutatingVerb_FlaggedEvenOnAllowListedRoute()
    {
        var diagnostics = await Analyze(@"
public class StatusController : ControllerBase
{
    [AcceptVerbs(""GET"", ""post"", Route = ""health""), AllowAnonymous] public string Probe() => ""ok"";
}");

        diagnostics.Select(Subject).ShouldBe(new[] { "StatusController.Probe" });
        diagnostics.Single().GetMessage().ShouldContain("accepts POST");
    }

    [Test]
    public async Task AG0056_AcceptVerbsWithWebDavWrite_FlaggedEvenOnAllowListedRoute()
    {
        var diagnostics = await Analyze(@"
public class StatusController : ControllerBase
{
    [AcceptVerbs(""PROPPATCH"", Route = ""health""), AllowAnonymous] public string Probe() => ""ok"";
}");

        diagnostics.Select(Subject).ShouldBe(new[] { "StatusController.Probe" });
        diagnostics.Single().GetMessage().ShouldContain("accepts PROPPATCH");
        diagnostics.Single().GetMessage().ShouldContain("only GET, HEAD and OPTIONS can be allow-listed");
    }

    // ------------------------------------------------------------------------------------------ selectors and segments

    [Test]
    public async Task AG0056_VerbLessRouteNextToVerbRoute_FlaggedPerSelector()
    {
        var diagnostics = await Analyze(@"
public class StatusController : ControllerBase
{
    [Route(""health""), HttpGet(""health/details""), AllowAnonymous] public string RouteWithoutVerb() => ""ok"";
    [HttpGet(""health""), Route(""ping""), AllowAnonymous] public string PingWithoutVerb() => ""ok"";
    [HttpGet(""health""), HttpPost(""jobs""), AllowAnonymous] public string PostRoute() => ""ok"";
    [Route(""health""), HttpGet, AllowAnonymous] public string VerbJoinsRoute() => ""ok"";
    [HttpGet(""health""), HttpHead(""ping""), AllowAnonymous] public string TwoVerbRoutes() => ""ok"";
}");

        diagnostics.Select(Subject).ShouldBe(new[]
        {
            "StatusController.RouteWithoutVerb",
            "StatusController.PingWithoutVerb",
            "StatusController.PostRoute",
        });
        diagnostics[0].GetMessage().ShouldContain("no HTTP method constraint");
        diagnostics[2].GetMessage().ShouldContain("accepts POST");
    }

    [TestCase("api/{id:regex(^a/health/b$)}")]
    [TestCase("api/{id:regex(^ping/$)}")]
    [TestCase("api/{health}")]
    [TestCase("api/{health:int}")]
    [TestCase("{**ping}")]
    public async Task AG0056_ParameterAndConstraintText_IsNotAnAllowListedSegment(string route)
    {
        var diagnostics = await Analyze($@"
public class StatusController : ControllerBase
{{
    [HttpGet(""{route}""), AllowAnonymous] public string Probe(string id) => ""ok"";
}}");

        diagnostics.Select(Subject).ShouldBe(new[] { "StatusController.Probe" });
    }

    [TestCase("{lang:regex(^\\\\w{{2}}-\\\\w{{2}}$)}/health")]
    [TestCase("api/{id:regex(^a/b$)}/ping")]
    [TestCase("health/{id}")]
    public async Task AG0056_LiteralSegmentBesideParameters_IsAllowListed(string route)
    {
        var diagnostics = await Analyze($@"
public class StatusController : ControllerBase
{{
    [HttpGet(""{route}""), AllowAnonymous] public string Probe(string id) => ""ok"";
}}");

        diagnostics.ShouldBeEmpty();
    }

    [Test]
    public async Task AG0056_ActionTokenOnAsyncAction_UsesTheNameWithoutAsyncSuffix()
    {
        var diagnostics = await Analyze(@"
public class StatusController : ControllerBase
{
    [HttpGet(""[action]""), AllowAnonymous] public string HealthAsync() => ""ok"";
    [HttpGet(""[action]""), AllowAnonymous] public string DebugAsync() => ""x"";
    [HttpGet(""healthAsync""), AllowAnonymous] public string LiteralAsync() => ""x"";
}

[Route(""api/[action]"")]
public class PingController : ControllerBase
{
    [HttpGet, AllowAnonymous] public string PingAsync() => ""ok"";
}");

        // The token drops the suffix (HealthAsync is /Health, PingAsync is /api/Ping); a literal route is not rewritten.
        diagnostics.Select(Subject).ShouldBe(new[] { "StatusController.DebugAsync", "StatusController.LiteralAsync" });
        diagnostics[0].GetMessage().ShouldContain("route 'Debug'");
    }

    [Test]
    public async Task AG0056_ActionTokenWithActionName_UsesTheActionNameAsWritten()
    {
        var diagnostics = await Analyze(@"
public class StatusController : ControllerBase
{
    [HttpGet(""[action]""), ActionName(""x""), AllowAnonymous] public string HealthAsync() => ""ok"";
    [HttpGet(""[action]""), ActionName(""ping""), AllowAnonymous] public string Renamed() => ""ok"";
    [HttpGet(""[action]""), ActionName(""healthAsync""), AllowAnonymous] public string KeepsSuffix() => ""x"";
}");

        diagnostics.Select(Subject).ShouldBe(new[] { "StatusController.HealthAsync", "StatusController.KeepsSuffix" });
        diagnostics[0].GetMessage().ShouldContain("route 'x'");
        diagnostics[1].GetMessage().ShouldContain("route 'healthAsync'");
    }

    [Test]
    public async Task AG0056_ActionToken_StripsAsyncOnlyFromTheSubstitutedName()
    {
        // The token gives "Health"; the literal template next to it is not touched, although it equals the method name.
        var diagnostics = await Analyze(@"
public class StatusController : ControllerBase
{
    [HttpGet(""[action]""), HttpGet(""healthAsync""), AllowAnonymous] public string HealthAsync() => ""ok"";
}");

        diagnostics.Select(Subject).ShouldBe(new[] { "StatusController.HealthAsync" });
        diagnostics.Single().GetMessage().ShouldContain("route 'healthAsync'");

        // [action] on FooAsync is "Foo", also behind a class prefix.
        (await Analyze(@"
[Route(""api/[controller]"")]
public class FooController : ControllerBase
{
    [HttpGet(""[action]""), AllowAnonymous] public string FooAsync() => ""x"";
}", Options("foo"))).ShouldBeEmpty();
    }

    [Test]
    public async Task AG0056_AcceptVerbsWithNullArray_ReportedWithoutAnalyzerFailure()
    {
        // AnalyzeFiles fails the test on AD0001, so a crash in a helper cannot pass as "no diagnostics".
        var diagnostics = await Analyze(@"
public class StatusController : ControllerBase
{
    [AcceptVerbs((string[])null, Route = ""health""), AllowAnonymous] public string FromAttributeRoute() => ""ok"";
    [AcceptVerbs((string[])null), Route(""health""), AllowAnonymous] public string WithRouteAttribute() => ""ok"";
}");

        diagnostics.Select(Subject).ShouldBe(new[] { "StatusController.FromAttributeRoute", "StatusController.WithRouteAttribute" });
        diagnostics.Select(d => d.GetMessage()).ShouldAllBe(message => message.Contains("HTTP methods cannot be read", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------ where AllowAnonymous is

    [Test]
    public async Task AG0056_AllowAnonymousOnBaseController_FlagsTheInheritedActionOnce()
    {
        var diagnostics = await Analyze(@"
[AllowAnonymous]
public abstract class PublicControllerBase : ControllerBase
{
    [HttpGet(""dump"")] public string Dump() => ""x"";
    [HttpGet(""health"")] public string Health() => ""ok"";
}

[Route(""a"")] public class FirstController : PublicControllerBase { }
[Route(""b"")] public class SecondController : PublicControllerBase { }");

        // One report for the declaration of Dump, whichever controller is analysed first; Health is allow-listed in both.
        diagnostics.Length.ShouldBe(1);
        Subject(diagnostics.Single()).ShouldEndWith(".Dump");
    }

    [Test]
    public async Task AG0056_InheritedActionAllowListedInOneControllerOnly_Flagged()
    {
        var diagnostics = await Analyze(@"
[AllowAnonymous]
public abstract class PublicControllerBase : ControllerBase
{
    [HttpGet] public string Index() => ""x"";
}

[Route(""health"")] public class FirstController : PublicControllerBase { }
[Route(""reports"")] public class SecondController : PublicControllerBase { }");

        diagnostics.Length.ShouldBe(1);
        Subject(diagnostics.Single()).ShouldBe("SecondController.Index");
    }

    [Test]
    public async Task AG0056_OverrideInheritsAllowAnonymousFromTheBaseAction()
    {
        var diagnostics = await Analyze(@"
public abstract class BaseController : ControllerBase
{
    [AllowAnonymous]
    public virtual string Dump() => ""x"";
}

public class DerivedController : BaseController
{
    [HttpGet(""dump"")]
    public override string Dump() => ""y"";
}");

        diagnostics.Select(Subject).ShouldBe(new[] { "DerivedController.Dump" });
    }

    [Test]
    public async Task AG0056_AllowAnonymousInsideAuthorizeController_Flagged()
    {
        var diagnostics = await Analyze(@"
[Authorize]
public class DiagnosticController : ControllerBase
{
    [HttpGet(""secret""), AllowAnonymous] public string GetSecret() => ""x"";
    [HttpGet(""other"")] public string Other() => ""x"";
}");

        diagnostics.Select(Subject).ShouldBe(new[] { "DiagnosticController.GetSecret" });
    }

    [Test]
    public async Task AG0056_CustomAttributeImplementingIAllowAnonymous_Flagged()
    {
        var diagnostics = await Analyze(@"
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public class PublicEndpointAttribute : Attribute, IAllowAnonymous { }

public class DiagnosticController : ControllerBase
{
    [HttpGet(""dump""), PublicEndpoint] public string Dump() => ""x"";
}");

        diagnostics.Select(Subject).ShouldBe(new[] { "DiagnosticController.Dump" });
    }

    // ------------------------------------------------------------------------------------------ not reported

    [Test]
    public async Task AG0056_ControllerWithoutAllowAnonymous_NotFlagged()
    {
        var diagnostics = await Analyze(@"
[Authorize]
public class DiagnosticController : ControllerBase
{
    [HttpGet(""dump"")] public string Dump() => ""x"";
    [HttpPost(""run"")] public string Run() => ""x"";
}");

        diagnostics.ShouldBeEmpty();
    }

    [Test]
    public async Task AG0056_AllowAnonymousLookAlikeFromAnotherNamespace_NotFlagged()
    {
        var diagnostics = await Analyze(@"
namespace Other
{
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
    public class AllowAnonymousAttribute : Attribute { }

    public class DiagnosticController : ControllerBase
    {
        [HttpGet(""dump""), AllowAnonymous] public string Dump() => ""x"";
    }
}");

        diagnostics.ShouldBeEmpty();
    }

    [Test]
    public async Task AG0056_AllowAnonymousOnNonControllerClassAndNonAction_NotFlagged()
    {
        var diagnostics = await Analyze(@"
[AllowAnonymous]
public class Helper
{
    [HttpGet(""dump"")] public string Dump() => ""x"";
}

[NonController, AllowAnonymous]
public class HiddenController : ControllerBase
{
    [HttpGet(""dump"")] public string Dump() => ""x"";
}

public class DiagnosticController : ControllerBase
{
    [NonAction, HttpGet(""dump""), AllowAnonymous] public string Dump() => ""x"";
    [AllowAnonymous] private string Private() => ""x"";
    [AllowAnonymous] public static string Static() => ""x"";
}");

        diagnostics.ShouldBeEmpty();
    }

    // ------------------------------------------------------------------------------------------ report location

    [Test]
    public async Task AG0056_AttributeOnTheAction_ReportedOnTheAttribute()
    {
        var diagnostics = await Analyze(@"
public class DiagnosticController : ControllerBase
{
    [HttpGet(""dump"")]
    [AllowAnonymous]
    public string Dump() => ""x"";
}");

        var location = diagnostics.Single().Location;
        location.SourceTree.GetText().ToString(location.SourceSpan).ShouldBe("AllowAnonymous");
    }

    [Test]
    public async Task AG0056_AllowAnonymousOnTheController_ReportedOnTheAction()
    {
        var diagnostics = await Analyze(@"
[AllowAnonymous]
public class DiagnosticController : ControllerBase
{
    [HttpGet(""dump"")]
    public string Dump() => ""x"";
}");

        var location = diagnostics.Single().Location;
        location.SourceTree.GetText().ToString(location.SourceSpan).ShouldBe("Dump");
    }

    [Test]
    public void AG0056_Descriptor_IsSecurityWarningEnabledByDefault()
    {
        var descriptor = new AG0056AnonymousEndpointsMustBeAllowListed().SupportedDiagnostics.Single();

        descriptor.Id.ShouldBe("AG0056");
        descriptor.Category.ShouldBe("Agoda.CSharp.SecurityRules");
        descriptor.DefaultSeverity.ShouldBe(DiagnosticSeverity.Warning);
        descriptor.IsEnabledByDefault.ShouldBeTrue();
        descriptor.HelpLinkUri.ShouldBe("https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0056.md");
    }

    // ------------------------------------------------------------------------------------------ regression shapes
    // Generic rewrites of the findings of the security review. Each test has the flagged shape and the fixed shape.

    // Action without any route attribute, anonymous by mistake; fixed with an authorization attribute.
    [Test]
    public async Task AG0056_Regression_ActionWithoutRoute_AnonymousFlagged_AuthorizedAccepted()
    {
        (await Analyze(@"
public class ScheduleController : ControllerBase
{
    [AllowAnonymous]
    public string Revert(string value) => ""x"";
}")).Select(Subject).ShouldBe(new[] { "ScheduleController.Revert" });

        (await Analyze(@"
[AttributeUsage(AttributeTargets.Method)]
public class AdminKeyAttribute : Attribute { }

public class ScheduleController : ControllerBase
{
    [AdminKey]
    public string Revert(string value) => ""x"";
}")).ShouldBeEmpty();
    }

    // A test action under a class route.
    [Test]
    public async Task AG0056_Regression_TestActionUnderClassRoute_Flagged()
    {
        (await Analyze(@"
[Route(""api/test"")]
public class TestController : ControllerBase
{
    [HttpGet(""send""), AllowAnonymous]
    public string Test() => ""x"";
}")).Select(Subject).ShouldBe(new[] { "TestController.Test" });
    }

    // A verb attribute with no template and no class route.
    [Test]
    public async Task AG0056_Regression_VerbAttributeWithoutTemplate_AnonymousFlagged_AcceptedWithoutAnonymous()
    {
        (await Analyze(@"
public class ExperimentController : ControllerBase
{
    [HttpGet]
    [AllowAnonymous]
    public string Allocate(string value) => ""x"";
}")).Select(Subject).ShouldBe(new[] { "ExperimentController.Allocate" });

        (await Analyze(@"
public class ExperimentController : ControllerBase
{
    [HttpGet]
    public string Allocate(string value) => ""x"";
}")).ShouldBeEmpty();
    }

    // An absolute debug route; fixed by [Authorize].
    [Test]
    public async Task AG0056_Regression_AbsoluteDebugRoute_AnonymousFlagged_AuthorizeAccepted()
    {
        (await Analyze(@"
public class DiagnosticController : ControllerBase
{
    [AllowAnonymous]
    [HttpGet(""/api/debug/info"")]
    public string GetInfo() => ""x"";
}")).Select(Subject).ShouldBe(new[] { "DiagnosticController.GetInfo" });

        (await Analyze(@"
public class DiagnosticController : ControllerBase
{
    [HttpGet(""/api/debug/info"")]
    [Authorize]
    public string GetInfo() => ""x"";
}")).ShouldBeEmpty();
    }

    // POST actions under a jobs route; fixed by [Authorize].
    [Test]
    public async Task AG0056_Regression_AnonymousPost_Flagged_AuthorizeAccepted()
    {
        (await Analyze(@"
[ApiController]
[Route(""jobs/run"")]
public class JobsController : ControllerBase
{
    [HttpPost]
    [AllowAnonymous]
    public string Run() => ""x"";

    [HttpPost(""run"")]
    [AllowAnonymous]
    public string RunNamed([FromBody] string options = null) => ""x"";
}")).Select(Subject).ShouldBe(new[] { "JobsController.Run", "JobsController.RunNamed" });

        (await Analyze(@"
[ApiController]
[Route(""jobs/run"")]
public class JobsController : ControllerBase
{
    [HttpPost]
    [Authorize]
    public string Run() => ""x"";
}")).ShouldBeEmpty();
    }

    // [AllowAnonymous] on an action inside an [Authorize] class; fixed by removing it.
    [Test]
    public async Task AG0056_Regression_AllowAnonymousInsideAuthorizeClass_Flagged_RemovedAccepted()
    {
        (await Analyze(@"
[Authorize]
public class FlagsController : ControllerBase
{
    [HttpGet]
    [AllowAnonymous]
    public string GetFlags(string value) => ""x"";
}")).Select(Subject).ShouldBe(new[] { "FlagsController.GetFlags" });

        (await Analyze(@"
[Authorize]
public class FlagsController : ControllerBase
{
    [HttpGet]
    public string GetFlags(string value) => ""x"";
}")).ShouldBeEmpty();
    }

    // [HttpGet] and [Route] written as separate attributes.
    [Test]
    public async Task AG0056_Regression_SeparateRouteAndVerbAttributes_Flagged()
    {
        (await Analyze(@"
public class DiagnosticController : ControllerBase
{
    [HttpGet]
    [Route(""metadata"")]
    [AllowAnonymous]
    public string GetMetadata() => ""x"";
}")).Select(Subject).ShouldBe(new[] { "DiagnosticController.GetMetadata" });
    }

    // A route listing exposed from a controller that is anonymous as a whole; only the health action is allow-listed.
    [Test]
    public async Task AG0056_Regression_RouteListingOnAnonymousHealthController()
    {
        (await Analyze(@"
[AllowAnonymous]
public class HealthCheckController : ControllerBase
{
    [HttpGet(""/api/health"")] public string Health() => ""ok"";
    [HttpGet] public string Routes() => ""x"";
}")).Select(Subject).ShouldBe(new[] { "HealthCheckController.Routes" });

        (await Analyze(@"
public class HealthCheckController : ControllerBase
{
    [HttpGet(""/api/health""), AllowAnonymous] public string Health() => ""ok"";
    [Authorize]
    [HttpGet(""/api/routes"")] public string Routes() => ""x"";
}")).ShouldBeEmpty();
    }

    // An anonymous action whose only route segment is a scope parameter; fixed with a scope attribute.
    [Test]
    public async Task AG0056_Regression_RouteParameterOnly_AnonymousFlagged_ScopeAttributeAccepted()
    {
        (await Analyze(@"
public class ExperimentController : ControllerBase
{
    [AllowAnonymous]
    [Route(""{scopeId}"")]
    public string GetExperiment(int scopeId, string name) => ""x"";
}")).Select(Subject).ShouldBe(new[] { "ExperimentController.GetExperiment" });

        (await Analyze(@"
[AttributeUsage(AttributeTargets.Method)]
public class ScopeAuthorizeAttribute : Attribute { }

public class ExperimentController : ControllerBase
{
    [Route(""{scopeId}"")]
    [ScopeAuthorize]
    public string GetExperiment(int scopeId, string name) => ""x"";
}")).ShouldBeEmpty();
    }

    // ------------------------------------------------------------------------------------------ harness

    private static IReadOnlyDictionary<string, string> Options(string allowList) =>
        new Dictionary<string, string> { [OptionKey] = allowList };

    private static string Subject(Diagnostic diagnostic)
    {
        var message = diagnostic.GetMessage();
        var start = message.IndexOf('\'') + 1;
        return message.Substring(start, message.IndexOf('\'', start) - start);
    }

    private static Task<ImmutableArray<Diagnostic>> Analyze(string source, IReadOnlyDictionary<string, string> options = null) =>
        AnalyzeFiles(
            new Dictionary<string, IReadOnlyDictionary<string, string>> { ["/src/Test.cs"] = options ?? NoOptions },
            ("/src/Test.cs", Usings + source));

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeFiles(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> optionsByPath,
        params (string Path, string Source)[] files)
    {
        var trees = files.Select(file => CSharpSyntaxTree.ParseText(file.Source, path: file.Path)).ToArray();
        var compilation = CSharpCompilation.Create(
            "Fixture",
            trees,
            AspNetCoreStubs.FrameworkReferences,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        AspNetCoreStubs.ThrowOnErrors(compilation);

        var provider = new PerFileOptionsProvider(optionsByPath);
        var analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(new AG0056AnonymousEndpointsMustBeAllowListed());
        var withAnalyzers = compilation.WithAnalyzers(analyzers, new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty, provider));
        var all = await withAnalyzers.GetAnalyzerDiagnosticsAsync();

        // A crashing analyzer shows up as AD0001; it must fail the test instead of looking like "no diagnostics".
        var failures = (await withAnalyzers.GetAllDiagnosticsAsync()).Where(d => d.Id == "AD0001").ToArray();
        failures.ShouldBeEmpty(string.Join(Environment.NewLine, failures.Select(d => d.ToString())));

        return all
            .Where(d => d.Id == AG0056AnonymousEndpointsMustBeAllowListed.DIAGNOSTIC_ID)
            .OrderBy(d => d.Location.SourceTree?.FilePath, StringComparer.Ordinal)
            .ThenBy(d => d.Location.SourceSpan.Start)
            .ToImmutableArray();
    }

    private sealed class PerFileOptionsProvider : AnalyzerConfigOptionsProvider
    {
        private readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> optionsByPath;

        public PerFileOptionsProvider(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> optionsByPath)
        {
            this.optionsByPath = optionsByPath;
        }

        public override AnalyzerConfigOptions GlobalOptions => new FileOptions(NoOptions);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) =>
            new FileOptions(optionsByPath.TryGetValue(tree.FilePath, out var values) ? values : NoOptions);

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => new FileOptions(NoOptions);
    }

    private sealed class FileOptions : AnalyzerConfigOptions
    {
        private readonly IReadOnlyDictionary<string, string> values;

        public FileOptions(IReadOnlyDictionary<string, string> values)
        {
            this.values = values;
        }

        public override bool TryGetValue(string key, out string value) => values.TryGetValue(key, out value);
    }
}
