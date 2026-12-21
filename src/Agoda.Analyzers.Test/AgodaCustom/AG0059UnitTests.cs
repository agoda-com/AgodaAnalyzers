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

namespace Agoda.Analyzers.Test.AgodaCustom
{
    // AG0059: Swagger UI and OpenAPI only behind an environment check.
    //
    // Axis                  | Cases                                                  | Tests
    // ----------------------+--------------------------------------------------------+------------------------------------
    // Registration call     | UseSwagger / UseSwaggerUI / MapSwagger / MapOpenApi    | *OutsideEnvironmentCheck_Flagged, MapSwagger_*
    // Call shape            | extension, static, ?., chained                         | StaticCall_*, ConditionalAccess_*, Chained_*
    // Environment check     | IsDevelopment / IsStaging / IsEnvironment(const)       | InsideIsDevelopment_*, IsStaging_*, IsEnvironmentLocal_*
    //                       | IsProduction / IsEnvironment("Production")             | InsideIsProduction_*, IsEnvironmentProduction_*
    // Polarity              | !, &&, ||, else, else-if, ternary, no braces           | Negated*, And*, Or*, Else*, ElseIf*, Ternary*, NoBraces*
    // IsEnvironment binding | static call form, named arguments                     | StaticIsEnvironment_*, NamedArguments_*
    // Environment name      | constant, framework field, variable, parameter         | NonConstantName_*, FrameworkEnvironmentsField_*, ConstLocal_*
    // Deferred code         | callback argument, stored lambda, local function       | Callback*, StoredLambda_*, LocalFunction_*
    // Look-alikes           | user method, assembly-name prefix, unsigned OpenApi,   | UserDefined*, SwashbuckleLookAlike_*, UnsignedOpenApi_*,
    //                       | user IsDevelopment, unsigned hosting assembly          | UserDefinedIsDevelopment_*, UnsignedHosting_*
    // Option                | true / false / unset / malformed                       | Option*
    // Regression            | unconditional vs !IsProduction()                       | Regression_*
    [TestFixture]
    internal class AG0059UnitTests
    {
        private const string FlaggedMarker = "// flagged";

        // ---------------------------------------------------------------- acceptance

        [Test]
        public async Task AG0059_SwaggerOutsideEnvironmentCheck_Flagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        app.UseSwagger(); // flagged
        app.UseSwaggerUI(); // flagged"));
        }

        [Test]
        public async Task AG0059_SwaggerInsideIsDevelopment_NotFlagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (env.IsDevelopment())
        {
            app.UseSwagger();
            app.UseSwaggerUI();
        }"));
        }

        [Test]
        public async Task AG0059_MapOpenApiOutsideCheck_Flagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        endpoints.MapOpenApi(); // flagged"));
        }

        [Test]
        public async Task AG0059_OptionAllowsPublicSwagger_NotFlagged()
        {
            var source = Startup(@"
        app.UseSwagger();
        app.UseSwaggerUI();
        endpoints.MapOpenApi();
        endpoints.MapSwagger();");

            var diagnostics = await AnalyzeAsync(source, Option(RuleOptionKey, "true"));

            diagnostics.ShouldBeEmpty();
        }

        // ---------------------------------------------------------------- registration calls

        [Test]
        public async Task AG0059_MapSwaggerOutsideCheck_Flagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        endpoints.MapSwagger(); // flagged"));
        }

        [Test]
        public async Task AG0059_MapOpenApiInsideIsDevelopment_NotFlagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (env.IsDevelopment())
        {
            endpoints.MapOpenApi();
            endpoints.MapSwagger();
        }"));
        }

        [Test]
        public async Task AG0059_UseSwaggerUIWithSetupLambda_Flagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        app.UseSwaggerUI(c => { c.RoutePrefix = string.Empty; }); // flagged
        app.UseSwagger(o => { }); // flagged"));
        }

        [Test]
        public async Task AG0059_StaticCall_Flagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        SwaggerBuilderExtensions.UseSwagger(app); // flagged
        OpenApiEndpointRouteBuilderExtensions.MapOpenApi(endpoints); // flagged"));
        }

        [Test]
        public async Task AG0059_ConditionalAccess_Flagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        app?.UseSwagger(); // flagged"));
        }

        [Test]
        public async Task AG0059_Chained_ReportsEachCall()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        app.UseSwagger() // flagged
           .UseSwaggerUI(); // flagged"));
        }

        [Test]
        public async Task AG0059_UnrelatedExtensionOnTheBuilder_NotFlagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        app.UseHttpsRedirection();
        endpoints.MapHealth();"));
        }

        [Test]
        public async Task AG0059_ReportsOnTheMethodName()
        {
            var source = Startup(@"
        app.UseSwaggerUI();");

            var diagnostics = await AnalyzeAsync(source);

            diagnostics.Length.ShouldBe(1);
            diagnostics[0].Id.ShouldBe(AG0059SwaggerAndOpenApiOnlyBehindEnvironmentCheck.DIAGNOSTIC_ID);
            diagnostics[0].Severity.ShouldBe(DiagnosticSeverity.Warning);
            diagnostics[0].GetMessage().ShouldContain("UseSwaggerUI");
            source.Substring(diagnostics[0].Location.SourceSpan.Start, diagnostics[0].Location.SourceSpan.Length).ShouldBe("UseSwaggerUI");
        }

        // ---------------------------------------------------------------- environment checks and polarity

        [Test]
        public async Task AG0059_InsideIsStaging_NotFlagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (env.IsStaging()) { app.UseSwagger(); }"));
        }

        [Test]
        public async Task AG0059_IsEnvironmentLocal_NotFlagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (env.IsEnvironment(""Local"")) { app.UseSwagger(); }"));
        }

        [Test]
        public async Task AG0059_IsEnvironmentProduction_Flagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (env.IsEnvironment(""Production"")) { app.UseSwagger(); // flagged
        }
        if (env.IsEnvironment(""production"")) { app.UseSwaggerUI(); // flagged
        }"));
        }

        [Test]
        public async Task AG0059_NegatedIsEnvironmentProduction_NotFlagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (!env.IsEnvironment(""Production"")) { app.UseSwagger(); }"));
        }

        [Test]
        public async Task AG0059_InsideIsProduction_Flagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (env.IsProduction()) { app.UseSwagger(); // flagged
        }"));
        }

        [Test]
        public async Task AG0059_NegatedIsProduction_NotFlagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (!env.IsProduction()) { app.UseSwagger(); }"));
        }

        [Test]
        public async Task AG0059_ElseOfIsProduction_NotFlagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (env.IsProduction()) { }
        else { app.UseSwagger(); }"));
        }

        [Test]
        public async Task AG0059_ElseOfIsDevelopment_Flagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (env.IsDevelopment()) { }
        else { app.UseSwagger(); // flagged
        }"));
        }

        [Test]
        public async Task AG0059_NegatedIsDevelopment_Flagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (!env.IsDevelopment()) { app.UseSwagger(); // flagged
        }"));
        }

        [Test]
        public async Task AG0059_ElseOfNegatedIsDevelopment_NotFlagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (!env.IsDevelopment()) { }
        else { app.UseSwagger(); }"));
        }

        [Test]
        public async Task AG0059_IsDevelopmentOrUnknownFlag_Flagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (env.IsDevelopment() || flag) { app.UseSwagger(); // flagged
        }"));
        }

        [Test]
        public async Task AG0059_IsDevelopmentAndUnknownFlag_NotFlagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (env.IsDevelopment() && flag) { app.UseSwagger(); }
        if (flag && (env.IsStaging())) { app.UseSwaggerUI(); }"));
        }

        [Test]
        public async Task AG0059_IsDevelopmentOrIsStaging_NotFlagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (env.IsDevelopment() || env.IsStaging()) { app.UseSwagger(); }"));
        }

        [Test]
        public async Task AG0059_ElseOfIsProductionOrFlag_Flagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (env.IsProduction() && flag) { }
        else { app.UseSwagger(); // flagged
        }"));
        }

        [Test]
        public async Task AG0059_ElseIfChain_UsesTheConditionOfTheMatchingBranch()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (flag) { app.UseSwagger(); // flagged
        }
        else if (env.IsDevelopment()) { app.UseSwaggerUI(); }
        else { endpoints.MapOpenApi(); // flagged
        }"));
        }

        [Test]
        public async Task AG0059_NestedInsideUnrelatedBlocksOfAGuard_NotFlagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (env.IsDevelopment())
        {
            if (flag)
            {
                foreach (var i in new[] { 1 }) { app.UseSwagger(); }
            }
        }"));
        }

        [Test]
        public async Task AG0059_NoBraces_NotFlaggedInsideGuardAndFlaggedAfterIt()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (env.IsDevelopment())
            app.UseSwagger();
        app.UseSwaggerUI(); // flagged"));
        }

        [Test]
        public async Task AG0059_Ternary_UsesThePolarityOfTheBranch()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        var a = env.IsDevelopment() ? app.UseSwagger() : app;
        var b = env.IsDevelopment() ? app : app.UseSwaggerUI(); // flagged"));
        }

        [Test]
        public async Task AG0059_UnrelatedConditionAroundTheCall_Flagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (flag) { app.UseSwagger(); // flagged
        }
        if (env.EnvironmentName == ""Development"") { app.UseSwaggerUI(); // flagged
        }"));
        }

        [Test]
        public async Task AG0059_EnvironmentCheckOnTheApplicationEnvironmentProperty_NotFlagged()
        {
            await AssertFlaggedMarkersAsync(Program(@"
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
app.MapOpenApi(); // flagged"));
        }

        // ---------------------------------------------------------------- IsEnvironment argument binding

        [Test]
        public async Task AG0059_StaticIsEnvironmentProduction_Flagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (HostEnvironmentEnvExtensions.IsEnvironment(env, ""Production"")) { app.UseSwagger(); // flagged
        }"));
        }

        [Test]
        public async Task AG0059_NegatedStaticIsEnvironmentProduction_NotFlagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (!HostEnvironmentEnvExtensions.IsEnvironment(env, ""Production"")) { app.UseSwagger(); }"));
        }

        [Test]
        public async Task AG0059_StaticIsEnvironmentDevelopment_NotFlagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (HostEnvironmentEnvExtensions.IsEnvironment(env, ""Development"")) { app.UseSwagger(); }"));
        }

        [Test]
        public async Task AG0059_StaticIsEnvironmentWithVariableName_Flagged()
        {
            // the first syntax argument is the receiver, which is not a constant: it must not be read as the name
            await AssertFlaggedMarkersAsync(Startup(@"
        if (HostEnvironmentEnvExtensions.IsEnvironment(env, name)) { app.UseSwagger(); // flagged
        }"));
        }

        [Test]
        public async Task AG0059_NamedArgumentsInAnyOrder_BindByParameterName()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (HostEnvironmentEnvExtensions.IsEnvironment(environmentName: ""Production"", hostEnvironment: env)) { app.UseSwagger(); // flagged
        }
        if (HostEnvironmentEnvExtensions.IsEnvironment(environmentName: ""Local"", hostEnvironment: env)) { app.UseSwaggerUI(); }
        if (env.IsEnvironment(environmentName: ""Production"")) { endpoints.MapOpenApi(); // flagged
        }
        if (env.IsEnvironment(environmentName: ""Staging"")) { endpoints.MapSwagger(); }"));
        }

        // ---------------------------------------------------------------- environment name values

        [Test]
        public async Task AG0059_NonConstantEnvironmentName_ReportedAsUnproven()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        var local = Environments.Production;
        if (env.IsEnvironment(local)) { app.UseSwagger(); // flagged
        }
        if (env.IsEnvironment(name)) { app.UseSwaggerUI(); // flagged
        }
        if (env.IsEnvironment(Name())) { endpoints.MapOpenApi(); // flagged
        }"));
        }

        [Test]
        public async Task AG0059_NonConstantEnvironmentNameNegated_StillReported()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        var local = ""Production"";
        if (!env.IsEnvironment(name)) { app.UseSwagger(); // flagged
        }"));
        }

        [Test]
        public async Task AG0059_FrameworkEnvironmentsField_UsesTheFieldName()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (env.IsEnvironment(Environments.Staging)) { app.UseSwagger(); }
        if (env.IsEnvironment(Environments.Production)) { app.UseSwaggerUI(); // flagged
        }
        if (!env.IsEnvironment(Environments.Production)) { endpoints.MapOpenApi(); }"));
        }

        [Test]
        public async Task AG0059_ConstLocalAndConstField_AreConstants()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        const string dev = ""Development"";
        if (env.IsEnvironment(dev)) { app.UseSwagger(); }
        if (env.IsEnvironment(ProductionName)) { app.UseSwaggerUI(); // flagged
        }"));
        }

        [Test]
        public async Task AG0059_EmptyEnvironmentName_Flagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (env.IsEnvironment("""")) { app.UseSwagger(); // flagged
        }"));
        }

        // ---------------------------------------------------------------- deferred code

        [Test]
        public async Task AG0059_CallbackArgumentInsideGuard_NotFlagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (env.IsDevelopment())
        {
            Run(builder => { builder.UseSwagger(); });
            Run(builder => builder.UseSwaggerUI());
            Run(delegate (IApplicationBuilder builder) { builder.UseSwagger(); });
        }"));
        }

        [Test]
        public async Task AG0059_CallbackArgumentOutsideGuard_Flagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        Run(builder => { builder.UseSwagger(); // flagged
        });
        Run(builder =>
        {
            if (env.IsDevelopment()) { builder.UseSwaggerUI(); }
        });"));
        }

        [Test]
        public async Task AG0059_GuardInsideTheCallbackItself_NotFlagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        Run(builder =>
        {
            if (env.IsDevelopment()) { builder.UseSwagger(); }
        });"));
        }

        [Test]
        public async Task AG0059_StoredLambdaInsideGuard_Flagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (env.IsDevelopment())
        {
            register = () => app.UseSwagger(); // flagged
        }
        register();"));
        }

        [Test]
        public async Task AG0059_LocalFunctionInsideGuard_Flagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (env.IsDevelopment())
        {
            void Add() { app.UseSwagger(); // flagged
            }
            Add();
        }"));
        }

        [Test]
        public async Task AG0059_StoredLambdaInsideACallbackInsideGuard_Flagged()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        if (env.IsDevelopment())
        {
            Run(builder =>
            {
                Action later = () => builder.UseSwagger(); // flagged
                later();
            });
        }"));
        }

        [Test]
        public async Task AG0059_HelperMethodCalledUnderGuard_FlaggedInTheHelper()
        {
            await AssertFlaggedMarkersAsync(Startup(
                @"
        if (env.IsDevelopment()) { AddSwagger(app); }",
                @"
    private static void AddSwagger(IApplicationBuilder app) { app.UseSwagger(); // flagged
    }"));
        }

        // ---------------------------------------------------------------- look-alikes

        [Test]
        public async Task AG0059_UserDefinedSwaggerExtension_NotFlagged()
        {
            await AssertFlaggedMarkersAsync($@"
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace Microsoft.AspNetCore.Builder
{{
    public static class MySwaggerExtensions
    {{
        public static IApplicationBuilder UseSwagger(this IApplicationBuilder app, string title) => app;
        public static IApplicationBuilder UseSwaggerUI(this IApplicationBuilder app, int version) => app;
        public static IEndpointRouteBuilder MapOpenApi(this IEndpointRouteBuilder endpoints, bool flag) => endpoints;
    }}
}}

public class Startup
{{
    public void Configure(IApplicationBuilder app, IEndpointRouteBuilder endpoints)
    {{
        app.UseSwagger(""title"");
        app.UseSwaggerUI(2);
        endpoints.MapOpenApi(true);
    }}
}}");
        }

        [Test]
        public async Task AG0059_SwashbuckleLookAlikeAssemblyWithTheSamePrefix_NotFlagged()
        {
            var stubs = BuildStubs(swaggerAssemblyName: "Swashbuckle.AspNetCore.Example");

            var source = Startup(@"
        app.UseSwagger();
        endpoints.MapSwagger();
        app.UseSwaggerUI(); // flagged");

            var diagnostics = await AnalyzeAsync(source, stubs: stubs);

            FlaggedLines(diagnostics).ShouldBe(MarkerLines(source));
        }

        [Test]
        public async Task AG0059_OpenApiAssemblyWithoutTheMicrosoftKey_NotFlagged()
        {
            var stubs = BuildStubs(signedOpenApi: false);

            var source = Startup(@"
        endpoints.MapOpenApi();
        app.UseSwagger(); // flagged");

            var diagnostics = await AnalyzeAsync(source, stubs: stubs);

            FlaggedLines(diagnostics).ShouldBe(MarkerLines(source));
        }

        [Test]
        public async Task AG0059_UserDefinedIsDevelopment_IsNotAnEnvironmentCheck()
        {
            await AssertFlaggedMarkersAsync(Startup(@"
        var mine = new MyEnvironment();
        if (mine.IsDevelopment()) { app.UseSwagger(); // flagged
        }
        if (mine.IsEnvironment(""Local"")) { app.UseSwaggerUI(); // flagged
        }"));
        }

        [Test]
        public async Task AG0059_HostingAssemblyWithoutTheMicrosoftKey_IsNotAnEnvironmentCheck()
        {
            var stubs = BuildStubs(signedHosting: false);

            var source = Startup(@"
        if (env.IsDevelopment()) { app.UseSwagger(); // flagged
        }");

            var diagnostics = await AnalyzeAsync(source, stubs: stubs);

            FlaggedLines(diagnostics).ShouldBe(MarkerLines(source));
        }

        // ---------------------------------------------------------------- the option

        [Test]
        public async Task AG0059_OptionFalse_StillFlagged()
        {
            var source = Startup(@"
        app.UseSwagger(); // flagged");

            var diagnostics = await AnalyzeAsync(source, Option(RuleOptionKey, "false"));

            FlaggedLines(diagnostics).ShouldBe(MarkerLines(source));
        }

        [Test]
        public async Task AG0059_OptionUnset_StillFlagged()
        {
            var source = Startup(@"
        app.UseSwagger(); // flagged");

            var diagnostics = await AnalyzeAsync(source, Option(RuleOptionKey, "unset"));

            FlaggedLines(diagnostics).ShouldBe(MarkerLines(source));
        }

        [Test]
        public async Task AG0059_OptionIsCaseInsensitiveBoolean()
        {
            var diagnostics = await AnalyzeAsync(Startup(@"
        app.UseSwagger();"), Option(RuleOptionKey, "True"));

            diagnostics.ShouldBeEmpty();
        }

        [Test]
        public async Task AG0059_OptionMalformed_CountsAsFalseAndKeepsReporting()
        {
            var source = Startup(@"
        app.UseSwagger(); // flagged");

            var diagnostics = await AnalyzeAsync(source, Option(RuleOptionKey, "yes"));

            FlaggedLines(diagnostics).ShouldBe(MarkerLines(source));
            diagnostics.Any(d => d.Id == "AD0001").ShouldBeFalse();
        }

        [Test]
        public async Task AG0059_OptionMalformedButCallGuarded_NotFlagged()
        {
            var diagnostics = await AnalyzeAsync(Startup(@"
        if (env.IsDevelopment()) { app.UseSwagger(); }"), Option(RuleOptionKey, "yes"));

            diagnostics.ShouldBeEmpty();
        }

        // ---------------------------------------------------------------- which application the guard is about

        [Test]
        public async Task AG0059_GuardOnAnotherApplicationOfTheSameType_Flagged()
        {
            await AssertFlaggedMarkersAsync(Program(@"
var builder = WebApplication.CreateBuilder(args);
var devApp = builder.Build();
var prodApp = builder.Build();
if (devApp.Environment.IsDevelopment())
    prodApp.UseSwagger(); // flagged
if (devApp.Environment.IsDevelopment())
    devApp.UseSwaggerUI();
if (!prodApp.Environment.IsProduction())
    prodApp.MapOpenApi();
if (devApp.Environment.IsDevelopment())
    prodApp.MapOpenApi(); // flagged"));
        }

        [Test]
        public async Task AG0059_GuardOnAnotherApplicationTypedAsIApplicationBuilder_Flagged()
        {
            await AssertFlaggedMarkersAsync(Program(@"
var builder = WebApplication.CreateBuilder(args);
var devApp = builder.Build();
IApplicationBuilder prodApp = builder.Build();
if (devApp.Environment.IsDevelopment())
    prodApp.UseSwagger(); // flagged
if (devApp.Environment.IsDevelopment())
    devApp.UseSwagger();"));
        }

        [Test]
        public async Task AG0059_GuardOnTheBuilderEnvironment_AcceptedForTheApplication()
        {
            await AssertFlaggedMarkersAsync(Program(@"
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
if (builder.Environment.IsDevelopment())
{
    app.UseSwagger();
}"));
        }

        [Test]
        public async Task AG0059_ApplicationGuardAndFluentCall_UsesTheRootOfTheChain()
        {
            await AssertFlaggedMarkersAsync(Program(@"
var builder = WebApplication.CreateBuilder(args);
var devApp = builder.Build();
var prodApp = builder.Build();
if (devApp.Environment.IsDevelopment())
{
    devApp.UseHttpsRedirection().UseSwagger();
    prodApp.UseHttpsRedirection().UseSwaggerUI(); // flagged
}"));
        }

        [Test]
        public async Task AG0059_ApplicationGuardAndCallbackParameter_Accepted()
        {
            await AssertFlaggedMarkersAsync(Program(@"
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
if (app.Environment.IsDevelopment())
{
    app.UseEndpoints(endpoints => endpoints.MapOpenApi());
}"));
        }

        [Test]
        public async Task AG0059_StaticCallOnAnotherApplication_UsesTheArgumentAsTheReceiver()
        {
            await AssertFlaggedMarkersAsync(Program(@"
var builder = WebApplication.CreateBuilder(args);
var devApp = builder.Build();
var prodApp = builder.Build();
if (devApp.Environment.IsDevelopment())
{
    SwaggerBuilderExtensions.UseSwagger(prodApp); // flagged
    SwaggerBuilderExtensions.UseSwagger(app: prodApp); // flagged
    OpenApiEndpointRouteBuilderExtensions.MapOpenApi(endpoints: prodApp); // flagged
    SwaggerUIBuilderExtensions.UseSwaggerUI(devApp);
    SwaggerUIBuilderExtensions.UseSwaggerUI(app: devApp);
    SwaggerEndpointRouteBuilderExtensions.MapSwagger(pattern: ""/x"", endpoints: devApp);
}"));
        }

        [Test]
        public async Task AG0059_GuardOnAnotherHolderOfTheSameProperty_Flagged()
        {
            await AssertFlaggedMarkersAsync(Program(@"
var builder = WebApplication.CreateBuilder(args);
var devHost = new Holder { App = builder.Build() };
var prodHost = new Holder { App = builder.Build() };
if (devHost.App.Environment.IsDevelopment())
{
    prodHost.App.MapOpenApi(); // flagged
    prodHost.App.UseHttpsRedirection().UseSwagger(); // flagged
    devHost.App.MapOpenApi();
}
if (!prodHost.App.Environment.IsProduction())
    prodHost.App.UseSwaggerUI();

public class Holder
{
    public WebApplication App { get; set; }
}"));
        }

        [Test]
        public async Task AG0059_AliasOfTheGuardedHolder_IsTheSameApplicationUnlessReassigned()
        {
            await AssertFlaggedMarkersAsync(Program(@"
var builder = WebApplication.CreateBuilder(args);
var host = new Holder { App = builder.Build() };
var other = new Holder { App = builder.Build() };
var alias = host;
var moved = host;
moved = other;
var copy = other;
if (host.App.Environment.IsDevelopment())
{
    alias.App.MapOpenApi();
    moved.App.MapOpenApi();
    copy.App.MapOpenApi(); // flagged
}

public class Holder
{
    public WebApplication App { get; set; }
}"));
        }

        [Test]
        public async Task AG0059_GuardThroughAnUnresolvedChain_KeepsAssumingTheSameApplication()
        {
            await AssertFlaggedMarkersAsync(Program(@"
var builder = WebApplication.CreateBuilder(args);
WebApplication Pick(int index) => builder.Build();
if (Pick(1).Environment.IsDevelopment())
{
    Pick(2).MapOpenApi();
}"));
        }

        [Test]
        public async Task AG0059_HostEnvironmentParameterGuard_AcceptedForAnyApplication()
        {
            await AssertFlaggedMarkersAsync(Program(@"
var builder = WebApplication.CreateBuilder(args);
IWebHostEnvironment environment = builder.Environment;
var prodApp = builder.Build();
if (environment.IsDevelopment())
    prodApp.UseSwagger();"));
        }

        // ---------------------------------------------------------------- regression: unconditional Swagger in a minimal-hosting Program

        [Test]
        public async Task AG0059_Regression_SwaggerRegisteredUnconditionally_Flagged()
        {
            await AssertFlaggedMarkersAsync(Program(@"
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
app.UseSwagger(); // flagged
app.UseSwaggerUI(c => // flagged
{
    c.RoutePrefix = string.Empty;
});
app.Run();"));
        }

        [Test]
        public async Task AG0059_Regression_SwaggerBehindNotProductionCheck_NotFlagged()
        {
            await AssertFlaggedMarkersAsync(Program(@"
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
if (!app.Environment.IsProduction())
{
    app.UseSwagger();
    app.UseSwaggerUI(c =>
    {
        c.RoutePrefix = string.Empty;
    });
}
app.Run();"));
        }

        // ---------------------------------------------------------------- the analyzer itself

        [Test]
        public void AG0059_DescriptorIsASecurityWarningEnabledByDefault()
        {
            var descriptor = new AG0059SwaggerAndOpenApiOnlyBehindEnvironmentCheck().SupportedDiagnostics.Single();

            descriptor.Id.ShouldBe("AG0059");
            descriptor.Category.ShouldBe("Agoda.CSharp.SecurityRules");
            descriptor.DefaultSeverity.ShouldBe(DiagnosticSeverity.Warning);
            descriptor.IsEnabledByDefault.ShouldBeTrue();
            descriptor.Title.ToString().ShouldNotBeEmpty();
            descriptor.HelpLinkUri.ShouldBe("https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0059.md");
        }

        // ---------------------------------------------------------------- fixtures and helpers

        private const string RuleOptionKey = "ag0059.allow_public_swagger";

        private static KeyValuePair<string, string> Option(string key, string value) => new KeyValuePair<string, string>(key, value);

        /// <summary>A class with a Configure method; <paramref name="body"/> is the body of the method.</summary>
        private static string Startup(string body, string members = "")
        {
            return $@"
using System;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;

public static class LookAlikeExtensions
{{
    public static bool IsDevelopment(this MyEnvironment environment) => true;
    public static bool IsEnvironment(this MyEnvironment environment, string name) => true;
    public static IApplicationBuilder UseHttpsRedirection(this IApplicationBuilder app) => app;
    public static IEndpointRouteBuilder MapHealth(this IEndpointRouteBuilder endpoints) => endpoints;
}}

public class MyEnvironment {{ }}

public class Startup
{{
    private bool flag;
    private string name;
    private Action register;
    private const string ProductionName = ""Production"";
    private static string Name() => ""Production"";
    private static void Run(Action<IApplicationBuilder> configure) {{ }}
{members}
    public void Configure(IApplicationBuilder app, IWebHostEnvironment env, IEndpointRouteBuilder endpoints)
    {{
{body}
    }}
}}";
        }

        /// <summary>Top-level statements in the style of a minimal hosting Program.cs.</summary>
        private static string Program(string statements)
        {
            return $@"
using System;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
{statements}

public static class PipelineExtensions
{{
    public static IApplicationBuilder UseHttpsRedirection(this IApplicationBuilder app) => app;
    public static IApplicationBuilder UseEndpoints(this IApplicationBuilder app, Action<IEndpointRouteBuilder> configure) => app;
}}

public class WebApplicationBuilder
{{
    public IWebHostEnvironment Environment => null;
    public WebApplication Build() => new WebApplication();
}}

public class WebApplication : IApplicationBuilder, IEndpointRouteBuilder
{{
    public IWebHostEnvironment Environment => null;
    public static WebApplicationBuilder CreateBuilder(string[] args) => new WebApplicationBuilder();
    public void Run() {{ }}
}}";
        }

        private static async Task AssertFlaggedMarkersAsync(string source)
        {
            var diagnostics = await AnalyzeAsync(source);

            FlaggedLines(diagnostics).ShouldBe(MarkerLines(source));
        }

        private static int[] FlaggedLines(IEnumerable<Diagnostic> diagnostics) =>
            // an analyzer crash (AD0001) must fail the test, not look like "no warning"
            AssertOnlyAg0059(diagnostics)
                .Where(d => d.Id == AG0059SwaggerAndOpenApiOnlyBehindEnvironmentCheck.DIAGNOSTIC_ID)
                .Select(d => d.Location.GetLineSpan().StartLinePosition.Line + 1)
                .OrderBy(line => line)
                .ToArray();

        private static IEnumerable<Diagnostic> AssertOnlyAg0059(IEnumerable<Diagnostic> diagnostics)
        {
            var all = diagnostics.ToArray();
            all.Where(d => d.Id != AG0059SwaggerAndOpenApiOnlyBehindEnvironmentCheck.DIAGNOSTIC_ID)
                .Select(d => d.ToString())
                .ShouldBeEmpty();
            return all;
        }

        private static int[] MarkerLines(string source)
        {
            var lines = source.Split('\n');
            return Enumerable.Range(0, lines.Length).Where(i => lines[i].Contains(FlaggedMarker)).Select(i => i + 1).ToArray();
        }

        private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(
            string source,
            KeyValuePair<string, string> option = default,
            ImmutableArray<MetadataReference>? stubs = null)
        {
            var isProgram = source.Contains("WebApplication.CreateBuilder(args)");
            var compilation = CSharpCompilation.Create(
                "Fixture",
                new[] { CSharpSyntaxTree.ParseText(source) },
                AspNetCoreStubs.FrameworkReferences.AddRange(stubs ?? DefaultStubs.Value),
                new CSharpCompilationOptions(isProgram ? OutputKind.ConsoleApplication : OutputKind.DynamicallyLinkedLibrary));
            AspNetCoreStubs.ThrowOnErrors(compilation);

            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (option.Key != null)
                values[option.Key] = option.Value;
            var options = new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty, new FakeOptionsProvider(values));

            var analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(new AG0059SwaggerAndOpenApiOnlyBehindEnvironmentCheck());
            return await compilation.WithAnalyzers(analyzers, options).GetAnalyzerDiagnosticsAsync();
        }

        private static readonly Lazy<ImmutableArray<MetadataReference>> DefaultStubs = new Lazy<ImmutableArray<MetadataReference>>(() => BuildStubs());

        /// <summary>
        /// Stand-ins for the hosting, routing, Swashbuckle and OpenApi assemblies. The framework ones carry the Microsoft
        /// public key token; the parameters swap in look-alikes that do not.
        /// </summary>
        private static ImmutableArray<MetadataReference> BuildStubs(
            bool signedHosting = true,
            string swaggerAssemblyName = "Swashbuckle.AspNetCore.Swagger",
            bool signedOpenApi = true)
        {
            ImmutableArray<byte>? hostingKey = signedHosting ? AspNetCoreStubs.FrameworkPublicKey : (ImmutableArray<byte>?)null;
            ImmutableArray<byte>? openApiKey = signedOpenApi ? AspNetCoreStubs.FrameworkPublicKey : (ImmutableArray<byte>?)null;

            var routing = AspNetCoreStubs.Library("Microsoft.AspNetCore.Routing", RoutingSource, AspNetCoreStubs.FrameworkPublicKey);
            var hostAbstractions = AspNetCoreStubs.Library("Microsoft.Extensions.Hosting.Abstractions", HostAbstractionsSource, hostingKey);
            var webHost = AspNetCoreStubs.Library("Microsoft.AspNetCore.Hosting.Abstractions", WebHostSource, hostingKey, hostAbstractions);
            var swagger = AspNetCoreStubs.Library(swaggerAssemblyName, SwaggerSource, null, routing);
            var swaggerUi = AspNetCoreStubs.Library("Swashbuckle.AspNetCore.SwaggerUI", SwaggerUiSource, null, routing);
            var openApi = AspNetCoreStubs.Library("Microsoft.AspNetCore.OpenApi", OpenApiSource, openApiKey, routing);

            return ImmutableArray.Create(routing, hostAbstractions, webHost, swagger, swaggerUi, openApi);
        }

        private const string RoutingSource = @"
namespace Microsoft.AspNetCore.Builder { public interface IApplicationBuilder { } }
namespace Microsoft.AspNetCore.Routing { public interface IEndpointRouteBuilder { } }";

        private const string HostAbstractionsSource = @"
using System;
namespace Microsoft.Extensions.Hosting
{
    public interface IHostEnvironment { string EnvironmentName { get; } }

    public static class Environments
    {
        public static readonly string Development = ""Development"";
        public static readonly string Staging = ""Staging"";
        public static readonly string Production = ""Production"";
    }

    public static class HostEnvironmentEnvExtensions
    {
        public static bool IsDevelopment(this IHostEnvironment hostEnvironment) => hostEnvironment.IsEnvironment(Environments.Development);
        public static bool IsStaging(this IHostEnvironment hostEnvironment) => hostEnvironment.IsEnvironment(Environments.Staging);
        public static bool IsProduction(this IHostEnvironment hostEnvironment) => hostEnvironment.IsEnvironment(Environments.Production);
        public static bool IsEnvironment(this IHostEnvironment hostEnvironment, string environmentName) =>
            string.Equals(hostEnvironment.EnvironmentName, environmentName, StringComparison.OrdinalIgnoreCase);
    }
}";

        private const string WebHostSource = @"
namespace Microsoft.AspNetCore.Hosting
{
    public interface IWebHostEnvironment : Microsoft.Extensions.Hosting.IHostEnvironment { }
}";

        private const string SwaggerSource = @"
using System;
using Microsoft.AspNetCore.Routing;
namespace Microsoft.AspNetCore.Builder
{
    public class SwaggerOptions { }

    public static class SwaggerBuilderExtensions
    {
        public static IApplicationBuilder UseSwagger(this IApplicationBuilder app) => app;
        public static IApplicationBuilder UseSwagger(this IApplicationBuilder app, Action<SwaggerOptions> setupAction) => app;
    }

    public static class SwaggerEndpointRouteBuilderExtensions
    {
        public static IEndpointRouteBuilder MapSwagger(this IEndpointRouteBuilder endpoints, string pattern = ""/swagger/{documentName}/swagger.json"") => endpoints;
    }
}";

        private const string SwaggerUiSource = @"
using System;
namespace Microsoft.AspNetCore.Builder
{
    public class SwaggerUIOptions { public string RoutePrefix { get; set; } }

    public static class SwaggerUIBuilderExtensions
    {
        public static IApplicationBuilder UseSwaggerUI(this IApplicationBuilder app) => app;
        public static IApplicationBuilder UseSwaggerUI(this IApplicationBuilder app, Action<SwaggerUIOptions> setupAction) => app;
    }
}";

        private const string OpenApiSource = @"
using Microsoft.AspNetCore.Routing;
namespace Microsoft.AspNetCore.Builder
{
    public static class OpenApiEndpointRouteBuilderExtensions
    {
        public static IEndpointRouteBuilder MapOpenApi(this IEndpointRouteBuilder endpoints, string pattern = ""/openapi/{documentName}.json"") => endpoints;
    }
}";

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
}
