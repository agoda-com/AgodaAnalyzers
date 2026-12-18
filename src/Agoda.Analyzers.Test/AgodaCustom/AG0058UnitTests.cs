using System;
using System.Collections.Generic;
using System.Linq;
using System.Collections.Immutable;
using System.Threading.Tasks;
using Agoda.Analyzers.AgodaCustom;
using Agoda.Analyzers.Test.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using NUnit.Framework;

namespace Agoda.Analyzers.Test.AgodaCustom
{
    // AG0058: Hangfire dashboard registration needs DashboardOptions with a non-empty Authorization collection.
    //
    // Axis               | Cases                                                       | Tests
    // -------------------+-------------------------------------------------------------+-------------------------------------------
    // Registration       | UseHangfireDashboard / MapHangfireDashboard                 | *_DashboardWithoutOptions_*, *_Map*
    // Call syntax        | extension, static call, named argument, inside lambda       | *_StaticCall*, *_NamedOptionsArgument*, *_InsideLambda*
    // Options argument   | omitted / null / new without Authorization                  | *_DashboardWithoutOptions_*, *_OptionsWithoutAuthorization_*
    // Authorization      | null / new T[0] / {} / Array.Empty / Enumerable.Empty /     | *_AuthorizationNull_*, *_EmptyAuthorization_*
    //                    | empty List; non-empty array / list / object initializer     | *_DashboardWithAuthorizationFilter_*
    // Local variable     | initializer, later assignment, Authorization assignment,    | *_OptionsViaLocalVariable_*
    //                    | escapes to another method, parameter, field, call result    | *_OptionsLocal*, *_OptionsFrom*
    // Unknown values     | Authorization from variable / method / property             | *_AuthorizationFrom*
    // Symbols            | same method name without DashboardOptions, other namespace  | *_MethodWithoutDashboardOptions_*, *_LookalikeOptionsType_*
    // Regressions        | Authorization = null in a variable; filter array            | *_Regression_*
    [TestFixture]
    internal class AG0058UnitTests : DiagnosticVerifier
    {
        private const string Marker = "/*F*/";

        protected override DiagnosticAnalyzer DiagnosticAnalyzer => new AG0058HangfireDashboardShouldRequireAuthorizationFilter();

        protected override string DiagnosticId => AG0058HangfireDashboardShouldRequireAuthorizationFilter.DIAGNOSTIC_ID;

        // Stub assemblies that mirror the public shape of ASP.NET Core and of Hangfire: the types live in assemblies named like
        // the real ones, because the rule only accepts the registration methods declared by Hangfire.AspNetCore.
        private const string BuilderSource = @"
namespace Microsoft.AspNetCore.Builder
{
    public interface IApplicationBuilder { }
    public interface IEndpointConventionBuilder { }
}

namespace Microsoft.AspNetCore.Routing
{
    public interface IEndpointRouteBuilder { }
}
";

        private const string HangfireCoreSource = @"
namespace Hangfire.Dashboard
{
    public interface IDashboardAuthorizationFilter { }
    public class LocalRequestsOnlyAuthorizationFilter : IDashboardAuthorizationFilter { }
}

namespace Hangfire
{
    using System.Collections.Generic;
    using Hangfire.Dashboard;

    public class JobStorage { }

    public class DashboardOptions
    {
        public DashboardOptions() { Authorization = new[] { new LocalRequestsOnlyAuthorizationFilter() }; }
        public string DashboardTitle { get; set; }
        public IEnumerable<IDashboardAuthorizationFilter> Authorization { get; set; }
    }
}
";

        // The overload shapes of Hangfire.AspNetCore 1.8: one registration for the application builder and two Map overloads.
        private const string HangfireAspNetCoreSource = @"
namespace Hangfire
{
    using Microsoft.AspNetCore.Builder;
    using Microsoft.AspNetCore.Routing;

    public static class HangfireApplicationBuilderExtensions
    {
        public static IApplicationBuilder UseHangfireDashboard(
            this IApplicationBuilder app, string pathMatch = ""/hangfire"", DashboardOptions options = null, JobStorage storage = null) => app;
    }

    public static class HangfireEndpointRouteBuilderExtensions
    {
        public static IEndpointConventionBuilder MapHangfireDashboard(
            this IEndpointRouteBuilder endpoints, DashboardOptions options = null, JobStorage storage = null) => null;

        public static IEndpointConventionBuilder MapHangfireDashboard(
            this IEndpointRouteBuilder endpoints, string pattern, DashboardOptions options = null, JobStorage storage = null) => null;

        public static IEndpointConventionBuilder MapHangfireDashboardWithAuthorizationPolicy(
            this IEndpointRouteBuilder endpoints, string authorizationPolicyName, string pattern = ""/hangfire"", DashboardOptions options = null, JobStorage storage = null) => null;
    }
}
";

        private static readonly Lazy<MetadataReference[]> HangfireReferences = new(() =>
        {
            var builder = AspNetCoreStubs.Library("Microsoft.AspNetCore.Http.Abstractions", BuilderSource);
            var core = AspNetCoreStubs.Library("Hangfire.Core", HangfireCoreSource);
            var aspNetCore = AspNetCoreStubs.Library("Hangfire.AspNetCore", HangfireAspNetCoreSource, null, builder, core);
            return new[] { builder, core, aspNetCore };
        });

        // Code of the application under analysis: filters, same-named wrappers and look-alike types that must not match.
        private const string SampleSource = @"
namespace Sample
{
    using Hangfire.Dashboard;

    public class AdminOnlyDashboardFilter : IDashboardAuthorizationFilter { }
    public class AllowAllDashboardFilter : IDashboardAuthorizationFilter { }
    public static class FilterFactory
    {
        public static Hangfire.DashboardOptions Create() => new Hangfire.DashboardOptions();
        public static System.Collections.Generic.IEnumerable<IDashboardAuthorizationFilter> Filters() => new IDashboardAuthorizationFilter[] { new AdminOnlyDashboardFilter() };
        public static void Configure(Hangfire.DashboardOptions options) { }
    }
}

namespace Unrelated
{
    using Microsoft.AspNetCore.Builder;
    using Microsoft.AspNetCore.Routing;

    public static class Extensions
    {
        public static IApplicationBuilder UseHangfireDashboard(this IApplicationBuilder app, string path, int port) => app;
        public static IEndpointConventionBuilder MapHangfireDashboard(this IEndpointRouteBuilder endpoints, string pattern, string title) => null;
        public static IApplicationBuilder UseSomethingElse(this IApplicationBuilder app, string path, Hangfire.DashboardOptions options = null) => app;
    }
}

namespace Wrappers
{
    using Microsoft.AspNetCore.Builder;
    using Microsoft.AspNetCore.Routing;

    // Same method names and a DashboardOptions parameter, but not the Hangfire registrations.
    public static class Extensions
    {
        public static IApplicationBuilder UseHangfireDashboard(this IApplicationBuilder app, string path, Hangfire.DashboardOptions options = null) => app;
        public static IEndpointConventionBuilder MapHangfireDashboard(this IEndpointRouteBuilder endpoints, string pattern, Hangfire.DashboardOptions options = null) => null;
    }
}

namespace Lookalike
{
    using Microsoft.AspNetCore.Builder;

    public class DashboardOptions { public System.Collections.Generic.IEnumerable<object> Authorization { get; set; } }

    public static class Extensions
    {
        public static IApplicationBuilder UseHangfireDashboard(this IApplicationBuilder app, string path, DashboardOptions options = null) => app;
    }
}
";

        private const string Usings = "using System;\nusing System.Collections.Generic;\nusing System.Linq;\nusing Hangfire;\nusing Hangfire.Dashboard;\nusing Microsoft.AspNetCore.Builder;\nusing Microsoft.AspNetCore.Routing;\nusing Sample;\n\n";

        /// <summary>
        /// Wraps the statements in a method. Each <c>/*F*/</c> marker sits where a diagnostic is expected.
        /// </summary>
        private async Task VerifyBodyAsync(string body, string members = "")
        {
            var source = Usings
                         + "class Startup\n{\n"
                         + members
                         + "    void Configure(IApplicationBuilder app, IEndpointRouteBuilder endpoints, DashboardOptions parameterOptions)\n    {\n"
                         + body
                         + "\n    }\n}\n"
                         + SampleSource;
            await VerifySourceAsync(source);
        }

        /// <summary>Top-level statements, as in a minimal hosting Program.cs.</summary>
        private async Task VerifyTopLevelAsync(string body)
        {
            var source = Usings
                         + "IApplicationBuilder app = null;\nIEndpointRouteBuilder endpoints = null;\n"
                         + body
                         + "\n"
                         + SampleSource;
            await VerifySourceAsync(source, OutputKind.ConsoleApplication);
        }

        private async Task VerifySourceAsync(string source, OutputKind outputKind = OutputKind.DynamicallyLinkedLibrary, MetadataReference[] extraReferences = null)
        {
            var expected = new List<(int Line, int Column)>();
            var lines = source.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var column = lines[i].IndexOf(Marker, StringComparison.Ordinal);
                while (column >= 0)
                {
                    lines[i] = lines[i].Remove(column, Marker.Length);
                    expected.Add((i + 1, column + 1));
                    column = lines[i].IndexOf(Marker, StringComparison.Ordinal);
                }
            }

            var compilation = CSharpCompilation.Create(
                "Fixture",
                new[] { CSharpSyntaxTree.ParseText(string.Join("\n", lines), new CSharpParseOptions(LanguageVersion.Preview)) },
                AspNetCoreStubs.BclReferences.AddRange(HangfireReferences.Value).AddRange(extraReferences ?? Array.Empty<MetadataReference>()),
                new CSharpCompilationOptions(outputKind));
            AspNetCoreStubs.ThrowOnErrors(compilation);

            var diagnostics = await compilation
                .WithAnalyzers(ImmutableArray.Create(DiagnosticAnalyzer))
                .GetAnalyzerDiagnosticsAsync();

            var actual = diagnostics
                .Where(d => d.Id == DiagnosticId)
                .Select(d => d.Location.GetLineSpan().StartLinePosition)
                .Select(p => (Line: p.Line + 1, Column: p.Character + 1))
                .OrderBy(p => p.Line).ThenBy(p => p.Column)
                .ToList();

            Assert.That(actual, Is.EqualTo(expected.OrderBy(p => p.Line).ThenBy(p => p.Column).ToList()));
            Assert.That(diagnostics.Where(d => d.Id != DiagnosticId), Is.Empty);
        }

        // ---- Flagged: no options -------------------------------------------------------------------------------

        [Test]
        public async Task AG0058_DashboardWithoutOptions_Flagged()
        {
            await VerifyBodyAsync(@"
        app./*F*/UseHangfireDashboard();
        app./*F*/UseHangfireDashboard(""/jobs"");");
        }

        [Test]
        public async Task AG0058_MapDashboardWithoutOptions_Flagged()
        {
            await VerifyBodyAsync(@"
        endpoints./*F*/MapHangfireDashboard();
        endpoints./*F*/MapHangfireDashboard(""/jobs"");");
        }

        [Test]
        public async Task AG0058_OptionsNullLiteral_Flagged()
        {
            await VerifyBodyAsync(@"
        app./*F*/UseHangfireDashboard(""/jobs"", null);
        endpoints./*F*/MapHangfireDashboard(""/jobs"", options: null);");
        }

        [Test]
        public async Task AG0058_OptionsDefaultLiteral_Flagged()
        {
            await VerifyBodyAsync(@"
        app./*F*/UseHangfireDashboard(""/jobs"", default(DashboardOptions));");
        }

        [Test]
        public async Task AG0058_StorageOnly_Flagged()
        {
            await VerifyBodyAsync(@"
        app./*F*/UseHangfireDashboard(storage: new JobStorage());");
        }

        [Test]
        public async Task AG0058_StaticCall_Flagged()
        {
            await VerifyBodyAsync(@"
        HangfireApplicationBuilderExtensions./*F*/UseHangfireDashboard(app, ""/jobs"");
        HangfireEndpointRouteBuilderExtensions./*F*/MapHangfireDashboard(endpoints);");
        }

        [Test]
        public async Task AG0058_InsideLambdaAndLocalFunction_Flagged()
        {
            await VerifyBodyAsync(@"
        Action<IApplicationBuilder> register = b => b./*F*/UseHangfireDashboard(""/jobs"");
        void Local() { app./*F*/UseHangfireDashboard(); }");
        }

        [Test]
        public async Task AG0058_ChainedCall_ReportsOnTheDashboardCallOnly()
        {
            await VerifyBodyAsync(@"
        app./*F*/UseHangfireDashboard(""/jobs"").ToString();");
        }

        // ---- Flagged: options without a non-empty Authorization ------------------------------------------------

        [Test]
        public async Task AG0058_OptionsWithoutAuthorization_Flagged()
        {
            await VerifyBodyAsync(@"
        app./*F*/UseHangfireDashboard(""/jobs"", new DashboardOptions());
        app./*F*/UseHangfireDashboard(""/jobs"", new DashboardOptions { DashboardTitle = ""Jobs"" });
        app./*F*/UseHangfireDashboard(""/jobs"", options: new DashboardOptions(), storage: new JobStorage());");
        }

        [Test]
        public async Task AG0058_AuthorizationNull_Flagged()
        {
            await VerifyBodyAsync(@"
        app./*F*/UseHangfireDashboard(""/jobs"", new DashboardOptions { Authorization = null });
        endpoints./*F*/MapHangfireDashboard(""/jobs"", new DashboardOptions { Authorization = (IEnumerable<IDashboardAuthorizationFilter>)null });");
        }

        [Test]
        public async Task AG0058_EmptyAuthorization_Flagged()
        {
            await VerifyBodyAsync(@"
        app./*F*/UseHangfireDashboard(""/a"", new DashboardOptions { Authorization = new IDashboardAuthorizationFilter[0] });
        app./*F*/UseHangfireDashboard(""/b"", new DashboardOptions { Authorization = new IDashboardAuthorizationFilter[] { } });
        app./*F*/UseHangfireDashboard(""/d"", new DashboardOptions { Authorization = Array.Empty<IDashboardAuthorizationFilter>() });
        app./*F*/UseHangfireDashboard(""/e"", new DashboardOptions { Authorization = Enumerable.Empty<IDashboardAuthorizationFilter>() });
        app./*F*/UseHangfireDashboard(""/f"", new DashboardOptions { Authorization = new List<IDashboardAuthorizationFilter>() });
        app./*F*/UseHangfireDashboard(""/g"", new DashboardOptions { Authorization = new List<IDashboardAuthorizationFilter> { } });");
        }

        // ---- Flagged through a local variable ------------------------------------------------------------------

        [Test]
        public async Task AG0058_OptionsLocalWithoutAuthorization_Flagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions { DashboardTitle = ""Jobs"" };
        options.DashboardTitle = ""Other"";
        app./*F*/UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_OptionsLocalWithNullAuthorization_Flagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions
        {
            Authorization = null
        };
        app./*F*/UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_OptionsLocalAuthorizationAssignedNull_Flagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions();
        options.Authorization = null;
        app./*F*/UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_OptionsLocalNull_Flagged()
        {
            await VerifyBodyAsync(@"
        DashboardOptions options = null;
        endpoints./*F*/MapHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_OptionsLocalReassignedToNull_Flagged()
        {
            await VerifyBodyAsync(@"
        DashboardOptions options;
        options = new DashboardOptions { Authorization = null };
        app./*F*/UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_OptionsLocalUsedByTwoRegistrations_BothFlagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions { Authorization = null };
        app./*F*/UseHangfireDashboard(""/a"", options);
        app./*F*/UseHangfireDashboard(""/b"", options);");
        }

        // ---- Not flagged: explicit authorization filters --------------------------------------------------------

        [Test]
        public async Task AG0058_DashboardWithAuthorizationFilter_NotFlagged()
        {
            await VerifyBodyAsync(@"
        app.UseHangfireDashboard(""/a"", new DashboardOptions { Authorization = new[] { new AdminOnlyDashboardFilter() } });
        app.UseHangfireDashboard(""/b"", new DashboardOptions { Authorization = new IDashboardAuthorizationFilter[] { new AdminOnlyDashboardFilter() } });
        app.UseHangfireDashboard(""/c"", new DashboardOptions { Authorization = new List<IDashboardAuthorizationFilter> { new AdminOnlyDashboardFilter() } });
        endpoints.MapHangfireDashboard(""/d"", new DashboardOptions { DashboardTitle = ""Jobs"", Authorization = new[] { new AdminOnlyDashboardFilter() } });
        HangfireApplicationBuilderExtensions.UseHangfireDashboard(app, ""/e"", options: new DashboardOptions { Authorization = new[] { new AdminOnlyDashboardFilter() } });");
        }

        [Test]
        public async Task AG0058_OptionsViaLocalVariable_NotFlagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions
        {
            Authorization = new[] { new AdminOnlyDashboardFilter() }
        };
        app.UseHangfireDashboard(""/jobs"", options);
        endpoints.MapHangfireDashboard(""/other"", options);");
        }

        [Test]
        public async Task AG0058_OptionsViaLocalVariableAssignedLater_NotFlagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions();
        options.Authorization = new[] { new AdminOnlyDashboardFilter() };
        app.UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_OptionsViaLocalVariableDeclaredFirst_NotFlagged()
        {
            await VerifyBodyAsync(@"
        DashboardOptions options;
        options = new DashboardOptions { Authorization = new[] { new AdminOnlyDashboardFilter() } };
        app.UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_OptionsViaLocalVariableInsideLambda_NotFlagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions { Authorization = new[] { new AdminOnlyDashboardFilter() } };
        Action<IApplicationBuilder> register = b => b.UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_OptionsLocalWithTwoValues_OneAuthorized_NotFlagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions { Authorization = null };
        if (app == null) options = new DashboardOptions { Authorization = new[] { new AdminOnlyDashboardFilter() } };
        app.UseHangfireDashboard(""/jobs"", options);");
        }

        // ---- Not flagged: shapes the rule cannot decide --------------------------------------------------------

        [Test]
        public async Task AG0058_OptionsFromParameterFieldPropertyOrCall_NotFlagged()
        {
            await VerifyBodyAsync(@"
        app.UseHangfireDashboard(""/a"", parameterOptions);
        app.UseHangfireDashboard(""/b"", _fieldOptions);
        app.UseHangfireDashboard(""/c"", PropertyOptions);
        app.UseHangfireDashboard(""/d"", FilterFactory.Create());
        app.UseHangfireDashboard(""/e"", parameterOptions ?? new DashboardOptions());",
                @"    DashboardOptions _fieldOptions = new DashboardOptions();
    DashboardOptions PropertyOptions { get; } = new DashboardOptions();
");
        }

        [Test]
        public async Task AG0058_OptionsLocalHandedToAnotherMethod_NotFlagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions();
        FilterFactory.Configure(options);
        app.UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_OptionsLocalFromCall_NotFlagged()
        {
            await VerifyBodyAsync(@"
        var options = FilterFactory.Create();
        app.UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_OptionsLocalAliasedToAnotherLocal_NotFlagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions();
        var alias = options;
        alias.Authorization = new[] { new AdminOnlyDashboardFilter() };
        app.UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_AuthorizationFromVariableOrCall_NotFlagged()
        {
            await VerifyBodyAsync(@"
        var filters = new List<IDashboardAuthorizationFilter>();
        app.UseHangfireDashboard(""/a"", new DashboardOptions { Authorization = filters });
        app.UseHangfireDashboard(""/b"", new DashboardOptions { Authorization = FilterFactory.Filters() });
        app.UseHangfireDashboard(""/c"", new DashboardOptions { Authorization = parameterOptions.Authorization });
        app.UseHangfireDashboard(""/d"", new DashboardOptions { Authorization = Enumerable.Empty<IDashboardAuthorizationFilter>().Concat(FilterFactory.Filters()) });");
        }

        [Test]
        public async Task AG0058_AllowAllFilter_NotFlagged()
        {
            // The rule only requires a non-empty collection. It does not judge what the filter does.
            await VerifyBodyAsync(@"
        app.UseHangfireDashboard(""/admin"", new DashboardOptions { Authorization = new[] { new AllowAllDashboardFilter() } });");
        }

        // ---- Statement order, as the options are at the call ---------------------------------------------------

        [Test]
        public async Task AG0058_OptionsLocalReplacedAfterTheCall_Flagged()
        {
            await VerifyBodyAsync(@"
        var secure = new DashboardOptions { Authorization = new[] { new AdminOnlyDashboardFilter() } };
        var options = new DashboardOptions();
        app./*F*/UseHangfireDashboard(""/jobs"", options);
        options = secure;");
        }

        [Test]
        public async Task AG0058_AuthorizationAssignedAfterTheCall_Flagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions();
        app./*F*/UseHangfireDashboard(""/jobs"", options);
        options.Authorization = new[] { new AdminOnlyDashboardFilter() };");
        }

        [Test]
        public async Task AG0058_InitializerFilterThenEmptyAuthorizationBeforeTheCall_Flagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions { Authorization = new[] { new AdminOnlyDashboardFilter() } };
        options.Authorization = Array.Empty<IDashboardAuthorizationFilter>();
        app./*F*/UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_InitializerFilterThenNullAuthorizationBeforeTheCall_Flagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions { Authorization = new[] { new AdminOnlyDashboardFilter() } };
        options.Authorization = null;
        app./*F*/UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_LastWriteWins_EmptyThenFilter_NotFlagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions();
        options.Authorization = null;
        options.Authorization = new[] { new AdminOnlyDashboardFilter() };
        app.UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_LastWriteWins_OptionsReplacedBySecureOptions_NotFlagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions();
        options = new DashboardOptions { Authorization = new[] { new AdminOnlyDashboardFilter() } };
        app.UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_LastWriteWins_OptionsReplacedByInsecureOptions_Flagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions { Authorization = new[] { new AdminOnlyDashboardFilter() } };
        options = new DashboardOptions();
        app./*F*/UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_OptionsReplacedByUnknownValueBeforeTheCall_NotFlagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions();
        options = parameterOptions;
        app.UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_WriteInBranchBeforeTheCall_NotFlagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions();
        if (app != null)
        {
            options.Authorization = new[] { new AdminOnlyDashboardFilter() };
        }
        app.UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_WriteInEmbeddedStatementBeforeTheCall_NotFlagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions();
        if (app != null) options = new DashboardOptions { Authorization = new[] { new AdminOnlyDashboardFilter() } };
        app.UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_WriteInLoopBeforeTheCall_NotFlagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions();
        foreach (var filter in FilterFactory.Filters())
        {
            options.Authorization = new[] { filter };
        }
        app.UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_WriteInLambdaBeforeTheCall_NotFlagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions();
        Action configure = () => options.Authorization = new[] { new AdminOnlyDashboardFilter() };
        configure();
        app.UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_WriteInTryBlockBeforeTheCall_NotFlagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions();
        try
        {
            options.Authorization = new[] { new AdminOnlyDashboardFilter() };
        }
        catch (Exception)
        {
        }
        app.UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_WriteInBlockThatEnclosesTheCall_Flagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions();
        if (app != null)
        {
            options.Authorization = null;
            app./*F*/UseHangfireDashboard(""/jobs"", options);
        }");
        }

        [Test]
        public async Task AG0058_WriteInEnclosingBlockOfNestedCall_NotFlaggedWhenAuthorized()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions();
        options.Authorization = new[] { new AdminOnlyDashboardFilter() };
        if (app != null)
        {
            foreach (var path in new[] { ""/a"", ""/b"" })
            {
                app.UseHangfireDashboard(path, options);
            }
        }");
        }

        [Test]
        public async Task AG0058_AssignmentInsideLargerExpression_NotFlagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions { Authorization = null };
        var copy = options.DashboardTitle = ""Jobs"";
        var other = (options = new DashboardOptions { Authorization = new[] { new AdminOnlyDashboardFilter() } });
        app.UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_LocalDeclaredWithoutInitializer_NotFlagged()
        {
            await VerifyBodyAsync(@"
        DashboardOptions options;
        options = FilterFactory.Create();
        app.UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_EscapeOrReadAfterTheCall_StillFlagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions { Authorization = null };
        app./*F*/UseHangfireDashboard(""/jobs"", options);
        FilterFactory.Configure(options);
        var alias = options;
        var read = options.Authorization;");
        }

        [Test]
        public async Task AG0058_EscapeBeforeTheCall_NotFlagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions { Authorization = null };
        FilterFactory.Configure(options);
        app.UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_CallInLambdaWithCapturedOptionsWrittenLater_NotFlagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions();
        Action register = () => app.UseHangfireDashboard(""/jobs"", options);
        options.Authorization = new[] { new AdminOnlyDashboardFilter() };
        register();");
        }

        [Test]
        public async Task AG0058_CallInLocalFunctionWithCapturedOptions_NotFlagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions { Authorization = null };
        void Register() { app.UseHangfireDashboard(""/jobs"", options); }
        options.Authorization = new[] { new AdminOnlyDashboardFilter() };
        Register();");
        }

        [Test]
        public async Task AG0058_OptionsUsedInLocalFunctionDeclaredAfterTheCall_NotFlagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions();
        Configure();
        app.UseHangfireDashboard(""/jobs"", options);
        void Configure() { options.Authorization = new[] { new AdminOnlyDashboardFilter() }; }");
        }

        [Test]
        public async Task AG0058_CallInLambdaWithOptionsDeclaredInsideIt_Flagged()
        {
            await VerifyBodyAsync(@"
        Action register = () =>
        {
            var options = new DashboardOptions { Authorization = null };
            app./*F*/UseHangfireDashboard(""/jobs"", options);
        };");
        }

        // ---- Empty collection shapes ---------------------------------------------------------------------------

        [Test]
        public async Task AG0058_EmptyCollectionExpression_Flagged()
        {
            IgnoreWhenCompilerCannotParseCollectionExpressions();
            await VerifyBodyAsync(@"
        app./*F*/UseHangfireDashboard(""/a"", new DashboardOptions { Authorization = [] });");
        }

        [Test]
        public async Task AG0058_NonEmptyCollectionExpression_NotFlagged()
        {
            IgnoreWhenCompilerCannotParseCollectionExpressions();
            await VerifyBodyAsync(@"
        app.UseHangfireDashboard(""/a"", new DashboardOptions { Authorization = [new AdminOnlyDashboardFilter()] });
        app.UseHangfireDashboard(""/b"", new DashboardOptions { Authorization = [.. FilterFactory.Filters()] });");
        }

        [Test]
        public async Task AG0058_EmptyCollectionConstructorsWithCapacityOrComparer_Flagged()
        {
            await VerifyBodyAsync(@"
        app./*F*/UseHangfireDashboard(""/a"", new DashboardOptions { Authorization = new List<IDashboardAuthorizationFilter>(capacity: 4) });
        app./*F*/UseHangfireDashboard(""/b"", new DashboardOptions { Authorization = new List<IDashboardAuthorizationFilter>(4) });
        app./*F*/UseHangfireDashboard(""/c"", new DashboardOptions { Authorization = new HashSet<IDashboardAuthorizationFilter>(EqualityComparer<IDashboardAuthorizationFilter>.Default) });
        app./*F*/UseHangfireDashboard(""/d"", new DashboardOptions { Authorization = new List<IDashboardAuthorizationFilter>(4) { } });");
        }

        [Test]
        public async Task AG0058_CollectionConstructorsThatCopyOrAddElements_NotFlagged()
        {
            await VerifyBodyAsync(@"
        app.UseHangfireDashboard(""/a"", new DashboardOptions { Authorization = new List<IDashboardAuthorizationFilter>(FilterFactory.Filters()) });
        app.UseHangfireDashboard(""/b"", new DashboardOptions { Authorization = new List<IDashboardAuthorizationFilter>(4) { new AdminOnlyDashboardFilter() } });
        app.UseHangfireDashboard(""/c"", new DashboardOptions { Authorization = new HashSet<IDashboardAuthorizationFilter>(new[] { new AdminOnlyDashboardFilter() }) });");
        }

        // The Roslyn the test project loads predates C# 12. The collection expression cases run where the compiler has it,
        // and are exercised against the SDK compiler by a real build in any case.
        private static void IgnoreWhenCompilerCannotParseCollectionExpressions()
        {
            var tree = CSharpSyntaxTree.ParseText("class C { object F() { System.Collections.Generic.List<int> x = []; return x; } }", new CSharpParseOptions(LanguageVersion.Preview));
            if (tree.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error))
                Assert.Ignore("The Roslyn version loaded by the test project cannot parse C# 12 collection expressions.");
        }

        // ---- Registration shapes ---------------------------------------------------------------------------------

        [Test]
        public async Task AG0058_MapOverloadWithOptionsFirst_Flagged()
        {
            await VerifyBodyAsync(@"
        endpoints./*F*/MapHangfireDashboard(new DashboardOptions());
        endpoints./*F*/MapHangfireDashboard(new DashboardOptions { Authorization = null }, new JobStorage());
        endpoints.MapHangfireDashboard(new DashboardOptions { Authorization = new[] { new AdminOnlyDashboardFilter() } });");
        }

        [Test]
        public async Task AG0058_TopLevelStatements_Flagged()
        {
            await VerifyTopLevelAsync(@"
var options = new DashboardOptions { Authorization = null };
app./*F*/UseHangfireDashboard(""/jobs"", options);
endpoints./*F*/MapHangfireDashboard();");
        }

        [Test]
        public async Task AG0058_TopLevelStatements_NotFlagged()
        {
            await VerifyTopLevelAsync(@"
var options = new DashboardOptions();
options.Authorization = new[] { new AdminOnlyDashboardFilter() };
app.UseHangfireDashboard(""/jobs"", options);
endpoints.MapHangfireDashboard(""/other"", options);");
        }

        [Test]
        public async Task AG0058_TopLevelStatements_WriteInBranch_NotFlagged()
        {
            await VerifyTopLevelAsync(@"
var options = new DashboardOptions();
if (app != null)
{
    options.Authorization = new[] { new AdminOnlyDashboardFilter() };
}
app.UseHangfireDashboard(""/jobs"", options);");
        }

        // ---- Symbol identity -----------------------------------------------------------------------------------

        [Test]
        public async Task AG0058_MethodWithoutDashboardOptions_NotFlagged()
        {
            await VerifyBodyAsync(@"
        Unrelated.Extensions.UseHangfireDashboard(app, ""/jobs"", 5);
        Unrelated.Extensions.MapHangfireDashboard(endpoints, ""/jobs"", ""title"");");
        }

        [Test]
        public async Task AG0058_LookalikeOptionsType_NotFlagged()
        {
            await VerifyBodyAsync(@"
        Lookalike.Extensions.UseHangfireDashboard(app, ""/jobs"", new Lookalike.DashboardOptions());");
        }

        [Test]
        public async Task AG0058_OtherMethodNames_NotFlagged()
        {
            await VerifyBodyAsync(@"
        Unrelated.Extensions.UseSomethingElse(app, ""/jobs"", new DashboardOptions());");
        }

        [Test]
        public async Task AG0058_SameNamedWrapperTakingDashboardOptions_NotFlagged()
        {
            await VerifyBodyAsync(@"
        Wrappers.Extensions.UseHangfireDashboard(app, ""/jobs"");
        Wrappers.Extensions.UseHangfireDashboard(app, ""/jobs"", new DashboardOptions());
        Wrappers.Extensions.MapHangfireDashboard(endpoints, ""/jobs"", null);");
        }

        [Test]
        public async Task AG0058_SameNamedMethodInAnotherAssemblyOfTheSameType_NotFlagged()
        {
            // Same type and method names in the Hangfire namespace, but not declared by the Hangfire.AspNetCore assembly.
            var lookalike = AspNetCoreStubs.Library(
                "Some.Other.Assembly",
                @"
namespace Hangfire
{
    using Microsoft.AspNetCore.Builder;

    public static class HangfireApplicationBuilderExtensions
    {
        public static IApplicationBuilder UseHangfireDashboard(this IApplicationBuilder app, int port, DashboardOptions options = null) => app;
    }
}",
                null,
                HangfireReferences.Value[0],
                HangfireReferences.Value[1]);

            await VerifySourceAsync(
                Usings + @"
class Startup
{
    void Configure(IApplicationBuilder app)
    {
        app.UseHangfireDashboard(8080);
    }
}
" + SampleSource,
                extraReferences: new[] { lookalike });
        }

        [Test]
        public async Task AG0058_AuthorizationPolicyRegistration_NotFlagged()
        {
            await VerifyBodyAsync(@"
        endpoints.MapHangfireDashboardWithAuthorizationPolicy(""Operators"");");
        }

        [Test]
        public async Task AG0058_HangfireNotReferenced_NotFlagged()
        {
            await VerifySourceAsync(@"
class Startup
{
    void Configure(Builder app)
    {
        app.UseHangfireDashboard(""/jobs"");
    }
}

class Builder
{
    public Builder UseHangfireDashboard(string path = ""/hangfire"") => this;
}");
        }

        // ---- Regression shapes (generic rewrites) -------------------------------------------------------------

        [Test]
        public async Task AG0058_Regression_AuthorizationNullInOptionsVariable_Flagged()
        {
            await VerifyBodyAsync(@"
        var options = new DashboardOptions
        {
            Authorization = null
        };
        app./*F*/UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_Regression_AuthorizationFilterInOptionsVariable_NotFlagged()
        {
            await VerifyBodyAsync(@"
        var allowAccess = true;
        var options = new DashboardOptions
        {
            Authorization = new[] { new AdminOnlyDashboardFilter() }
        };
        app.UseHangfireDashboard(""/jobs"", options);");
        }

        [Test]
        public async Task AG0058_Regression_InlineFilterArray_NotFlagged()
        {
            await VerifyBodyAsync(@"
        app.UseHangfireDashboard(""/admin"", new DashboardOptions
        {
            Authorization = new[] { new AdminOnlyDashboardFilter() }
        });");
        }

        // ---- Diagnostic metadata -------------------------------------------------------------------------------

        [Test]
        public void AG0058_Descriptor_IsSecurityWarningEnabledByDefault()
        {
            var descriptor = new AG0058HangfireDashboardShouldRequireAuthorizationFilter().SupportedDiagnostics.Single();

            Assert.That(descriptor.Id, Is.EqualTo("AG0058"));
            Assert.That(descriptor.Category, Is.EqualTo("Agoda.CSharp.SecurityRules"));
            Assert.That(descriptor.DefaultSeverity, Is.EqualTo(Microsoft.CodeAnalysis.DiagnosticSeverity.Warning));
            Assert.That(descriptor.IsEnabledByDefault, Is.True);
            Assert.That(descriptor.HelpLinkUri, Does.EndWith("/doc/AG0058.md"));
        }
    }
}
