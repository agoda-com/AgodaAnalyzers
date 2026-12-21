using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Agoda.Analyzers.AgodaCustom;
using Agoda.Analyzers.Test.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using NUnit.Framework;

namespace Agoda.Analyzers.Test.AgodaCustom
{
    /// <summary>
    /// ASP.NET Core is not referenced by the test project, so the pipeline types come from signed stub assemblies named
    /// like the real ones (<c>Microsoft.AspNetCore.Http.Abstractions</c>, <c>.Routing</c>, <c>.RateLimiting</c>,
    /// <c>.Mvc.Core</c>), with the type names, namespaces and public key token of the real framework.
    /// </summary>
    [TestFixture]
    internal class AG0061UnitTests : DiagnosticVerifier
    {
        private const string Usings = @"
using System;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Support;
";

        private static readonly string UsingsWithoutRateLimiting = Usings.Replace("using Microsoft.AspNetCore.RateLimiting;", string.Empty);

        private const string HttpAbstractionsSource = @"
using System;

namespace Microsoft.AspNetCore.Http
{
    public abstract class HttpContext { }
}
namespace Microsoft.AspNetCore.Builder
{
    public interface IApplicationBuilder { IApplicationBuilder New(); }
    public interface IEndpointConventionBuilder { }
    public class ApplicationBuilder : IApplicationBuilder { public IApplicationBuilder New() => this; }
    public static class UseWhenExtensions
    {
        public static IApplicationBuilder UseWhen(this IApplicationBuilder app, Func<Microsoft.AspNetCore.Http.HttpContext, bool> predicate, Action<IApplicationBuilder> configuration) => app;
    }
}";

        private const string RoutingSource = @"
namespace Microsoft.AspNetCore.Builder
{
    public static class EndpointRoutingApplicationBuilderExtensions
    {
        public static IApplicationBuilder UseRouting(this IApplicationBuilder builder) => builder;
    }
}";

        private const string RateLimitingSource = @"
using System;

namespace Microsoft.AspNetCore.RateLimiting
{
    public sealed class RateLimiterOptions { }

    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
    public sealed class EnableRateLimitingAttribute : Attribute
    {
        public EnableRateLimitingAttribute(string policyName) { PolicyName = policyName; }
        public string PolicyName { get; }
    }

    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
    public sealed class DisableRateLimitingAttribute : Attribute { }
}
namespace Microsoft.AspNetCore.Builder
{
    public static class RateLimiterApplicationBuilderExtensions
    {
        public static IApplicationBuilder UseRateLimiter(this IApplicationBuilder app) => app;
        public static IApplicationBuilder UseRateLimiter(this IApplicationBuilder app, Microsoft.AspNetCore.RateLimiting.RateLimiterOptions options) => app;
    }

    public static class RateLimiterEndpointConventionBuilderExtensions
    {
        public static TBuilder RequireRateLimiting<TBuilder>(this TBuilder builder, string policyName) where TBuilder : IEndpointConventionBuilder => builder;
    }
}";

        private const string MvcSource = @"
using System;

namespace Microsoft.AspNetCore.Mvc
{
    public abstract class ControllerBase { }

    [AttributeUsage(AttributeTargets.Class)]
    public class ApiControllerAttribute : Attribute { }
}";

        // Application code that is not part of the framework: the usual middleware, and an endpoint builder.
        private const string SupportSource = @"
using Microsoft.AspNetCore.Builder;

namespace Support
{
    public class Endpoints : IEndpointConventionBuilder { }

    public class Holder
    {
        public IApplicationBuilder App { get; set; }
    }

    public static class PipelineExtensions
    {
        public static IApplicationBuilder UseStaticFiles(this IApplicationBuilder app) => app;
        public static IApplicationBuilder UseRequestTimeouts(this IApplicationBuilder app) => app;
        public static IApplicationBuilder UseAuthorization(this IApplicationBuilder app) => app;
        public static Endpoints MapControllers(this IApplicationBuilder app) => new Endpoints();
    }
}";

        private static readonly Lazy<MetadataReference> HttpAbstractions = new Lazy<MetadataReference>(() =>
            AspNetCoreStubs.Library("Microsoft.AspNetCore.Http.Abstractions", HttpAbstractionsSource, AspNetCoreStubs.FrameworkPublicKey));

        private static readonly Lazy<MetadataReference> Routing = new Lazy<MetadataReference>(() =>
            AspNetCoreStubs.Library("Microsoft.AspNetCore.Routing", RoutingSource, AspNetCoreStubs.FrameworkPublicKey, HttpAbstractions.Value));

        private static readonly Lazy<MetadataReference> RateLimiting = new Lazy<MetadataReference>(() =>
            AspNetCoreStubs.Library("Microsoft.AspNetCore.RateLimiting", RateLimitingSource, AspNetCoreStubs.FrameworkPublicKey, HttpAbstractions.Value));

        // Same names and namespaces as the framework assembly, but without its public key token.
        private static readonly Lazy<MetadataReference> UnsignedRateLimiting = new Lazy<MetadataReference>(() =>
            AspNetCoreStubs.Library("Microsoft.AspNetCore.RateLimiting", RateLimitingSource, null, HttpAbstractions.Value));

        private static readonly Lazy<MetadataReference> Mvc = new Lazy<MetadataReference>(() =>
            AspNetCoreStubs.Library("Microsoft.AspNetCore.Mvc.Core", MvcSource, AspNetCoreStubs.FrameworkPublicKey));

        private static readonly Lazy<MetadataReference> Support = new Lazy<MetadataReference>(() =>
            AspNetCoreStubs.Library("Support", SupportSource, null, HttpAbstractions.Value));

        private bool _useUnsignedRateLimiting;
        private bool _withoutRateLimiting;
        private bool _executable;

        [SetUp]
        public void ResetFixture()
        {
            _useUnsignedRateLimiting = false;
            _withoutRateLimiting = false;
            _executable = false;
        }

        protected override DiagnosticAnalyzer DiagnosticAnalyzer => new AG0061UseRateLimiterAfterUseRouting();

        protected override string DiagnosticId => AG0061UseRateLimiterAfterUseRouting.DIAGNOSTIC_ID;

        protected override Solution CreateSolution(ProjectId projectId, string language)
        {
            var solution = base.CreateSolution(projectId, language);

            var references = new[] { HttpAbstractions.Value, Routing.Value, Mvc.Value, Support.Value }.AsEnumerable();
            if (!_withoutRateLimiting)
                references = references.Append(_useUnsignedRateLimiting ? UnsignedRateLimiting.Value : RateLimiting.Value);

            solution = solution.AddMetadataReferences(projectId, references);

            if (_executable)
            {
                var options = (CSharpCompilationOptions)solution.GetProject(projectId).CompilationOptions;
                solution = solution.WithProjectCompilationOptions(projectId, options.WithOutputKind(OutputKind.ConsoleApplication));
            }

            return solution;
        }

        /// <summary>The location of the <paramref name="occurrence"/>th <paramref name="token"/> in the source.</summary>
        private static DiagnosticLocation At(string code, string token, int occurrence = 1)
        {
            var index = -1;
            for (var i = 0; i < occurrence; i++)
            {
                index = code.IndexOf(token, index + 1, StringComparison.Ordinal);
                Assert.That(index, Is.GreaterThanOrEqualTo(0), $"'{token}' occurrence {occurrence} not found in the test source");
            }

            var line = 1 + code.Take(index).Count(c => c == '\n');
            var column = index - code.LastIndexOf('\n', Math.Max(index - 1, 0));
            return new DiagnosticLocation(line, column);
        }

        // ------------------------------------------------------------------ acceptance

        [Test]
        public async Task AG0061_RateLimiterBeforeRoutingWithEndpointPolicies_Flagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app)
    {
        app.UseRateLimiter();
        app.UseRouting();
        app.UseAuthorization();
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, At(code, "UseRateLimiter()"));
        }

        [Test]
        public async Task AG0061_RateLimiterAfterRouting_NotFlagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app)
    {
        app.UseRouting();
        app.UseRateLimiter();
        app.UseAuthorization();
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, EmptyDiagnosticResults);
        }

        [Test]
        public async Task AG0061_NoEndpointPolicies_NotFlagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app)
    {
        app.UseRateLimiter();
        app.UseRouting();
        app.UseAuthorization();
        app.MapControllers();
    }
}

[ApiController]
[DisableRateLimiting]
public class ItemsController : ControllerBase { }";

            await VerifyDiagnosticsAsync(code, EmptyDiagnosticResults);
        }

        // ------------------------------------------------------------------ what counts as an endpoint policy

        [Test]
        public async Task AG0061_RateLimiterBeforeRoutingWithEnableRateLimitingOnController_Flagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app)
    {
        app.UseRateLimiter();
        app.UseRouting();
    }
}

[ApiController]
[EnableRateLimiting(""fixed"")]
public class ItemsController : ControllerBase { }";

            await VerifyDiagnosticsAsync(code, At(code, "UseRateLimiter()"));
        }

        [Test]
        public async Task AG0061_RateLimiterBeforeRoutingWithEnableRateLimitingOnAction_Flagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app)
    {
        app.UseRateLimiter();
        app.UseRouting();
    }
}

[ApiController]
public class ItemsController : ControllerBase
{
    [EnableRateLimiting(""fixed"")]
    public string Get() => ""items"";
}";

            await VerifyDiagnosticsAsync(code, At(code, "UseRateLimiter()"));
        }

        [Test]
        public async Task AG0061_RateLimiterBeforeRoutingWithOnlyDisableRateLimiting_NotFlagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app)
    {
        app.UseRateLimiter();
        app.UseRouting();
    }
}

[ApiController]
public class HealthController : ControllerBase
{
    [DisableRateLimiting]
    public string Get() => ""ok"";
}";

            await VerifyDiagnosticsAsync(code, EmptyDiagnosticResults);
        }

        // ------------------------------------------------------------------ regression shapes

        [Test]
        public async Task AG0061_RegressionShape_RateLimiterBeforeRoutingInFluentChain_Flagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app)
    {
        app.UseStaticFiles()
           .UseRateLimiter()
           .UseRouting()
           .UseRequestTimeouts();
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, At(code, "UseRateLimiter()"));
        }

        [Test]
        public async Task AG0061_RegressionShape_RateLimiterInUseWhenBranchAfterRouting_NotFlagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app, bool isTest)
    {
        app.UseStaticFiles()
           .UseRouting()
           .UseWhen(_ => !isTest, branch => branch.UseRateLimiter())
           .UseRequestTimeouts();
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, EmptyDiagnosticResults);
        }

        // ------------------------------------------------------------------ which builder, and in what order

        [Test]
        public async Task AG0061_RegressionShape_RateLimiterAfterRoutingInFluentChain_NotFlagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app)
    {
        app.UseStaticFiles()
           .UseRouting()
           .UseRateLimiter()
           .UseRequestTimeouts();
    }
}

[ApiController]
[EnableRateLimiting(""fixed"")]
public class ItemsController : ControllerBase { }";

            await VerifyDiagnosticsAsync(code, EmptyDiagnosticResults);
        }

        [Test]
        public async Task AG0061_RoutingNestedInsideStaticRateLimiterCall_NotFlagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app)
    {
        RateLimiterApplicationBuilderExtensions.UseRateLimiter(app.UseRouting());
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, EmptyDiagnosticResults);
        }

        [Test]
        public async Task AG0061_RateLimiterNestedInsideStaticRoutingCall_Flagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app)
    {
        EndpointRoutingApplicationBuilderExtensions.UseRouting(app.UseRateLimiter());
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, At(code, "UseRateLimiter()"));
        }

        [Test]
        public async Task AG0061_RoutingOnAnotherBuilderBeforeRateLimiter_Flagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app, IApplicationBuilder other)
    {
        other.UseRouting();
        app.UseRateLimiter();
        app.UseRouting();
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, At(code, "UseRateLimiter()"));
        }

        [Test]
        public async Task AG0061_RoutingOnAnotherBuilderAfterRateLimiter_NotFlagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app, IApplicationBuilder other)
    {
        app.UseRouting();
        app.UseRateLimiter();
        other.UseRouting();
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, EmptyDiagnosticResults);
        }

        [Test]
        public async Task AG0061_BuildersReachedThroughPropertyChains_AreComparedBySymbol()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(Holder first, Holder second)
    {
        first.App.UseRouting();
        second.App.UseRateLimiter();
        second.App.UseRouting();
        second.App.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, At(code, "UseRateLimiter()"));
        }

        [Test]
        public async Task AG0061_RoutingOnTheSameBuilderThroughAPropertyChain_NotFlagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(Holder holder)
    {
        holder.App.UseRouting();
        holder.App.UseRateLimiter();
        holder.App.UseRouting();
        holder.App.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, EmptyDiagnosticResults);
        }

        [Test]
        public async Task AG0061_RoutingOnAnUnresolvedBuilderBeforeRateLimiter_AssumedToBeTheSamePipeline_NotFlagged()
        {
            var code = Usings + @"
public class Startup
{
    private IApplicationBuilder Current() => null;

    public void Configure(IApplicationBuilder app)
    {
        Current().UseRouting();
        app.UseRateLimiter();
        app.UseRouting();
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, EmptyDiagnosticResults);
        }

        [Test]
        public async Task AG0061_RoutingOnABranchBuilderFromNewBeforeRateLimiter_Flagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app)
    {
        app.New().UseRouting();
        app.UseRateLimiter();
        app.UseRouting();
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, At(code, "UseRateLimiter()"));
        }

        [Test]
        public async Task AG0061_RoutingOnABranchBuilderFromNewOnConcreteReceiverBeforeRateLimiter_Flagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(ApplicationBuilder app)
    {
        app.New().UseRouting();
        app.UseRateLimiter();
        app.UseRouting();
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, At(code, "UseRateLimiter()"));
        }

        [Test]
        public async Task AG0061_RoutingInsideUsingStatementBeforeRateLimiter_NotFlagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app)
    {
        using (System.IO.Stream.Null)
        {
            app.UseRouting();
        }
        app.UseRateLimiter();
        app.UseRouting();
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, EmptyDiagnosticResults);
        }

        [Test]
        public async Task AG0061_VerbatimIdentifierNames_Flagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app)
    {
        app.@UseRateLimiter();
        app.@UseRouting();
        app.MapControllers().@RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, At(code, "@UseRateLimiter()"));
        }

        [Test]
        public async Task AG0061_RoutingCalledOnAnAliasOfTheLimiterResult_NotFlaggedKnownLimit()
        {
            // The alias is a different local from the builder it came from, so the two calls are not compared.
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app)
    {
        var pipeline = app.UseRateLimiter();
        pipeline.UseRouting();
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, EmptyDiagnosticResults);
        }

        [Test]
        public async Task AG0061_ConditionalRoutingBeforeRateLimiter_DoesNotCountAsEarlier_Flagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app, bool route)
    {
        if (route)
        {
            app.UseRouting();
        }
        app.UseRateLimiter();
        app.UseRouting();
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, At(code, "UseRateLimiter()"));
        }

        [Test]
        public async Task AG0061_RoutingBeforeRateLimiterInTheSameBlock_NotFlagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app, bool pipeline)
    {
        if (pipeline)
        {
            app.UseRouting();
            app.UseRateLimiter();
        }
        app.UseRouting();
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, EmptyDiagnosticResults);
        }

        // ------------------------------------------------------------------ what one pipeline is

        [Test]
        public async Task AG0061_RateLimiterInBranchPipelineBeforeRouting_NotFlagged()
        {
            // A UseWhen branch is a pipeline of its own, so it is not compared with the routing of the enclosing method.
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app, bool isTest)
    {
        app.UseWhen(_ => !isTest, branch => branch.UseRateLimiter());
        app.UseRouting();
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, EmptyDiagnosticResults);
        }

        [Test]
        public async Task AG0061_RateLimiterAndRoutingInDifferentMethods_NotFlagged()
        {
            var code = Usings + @"
public class Startup
{
    public void ConfigureLimits(IApplicationBuilder app)
    {
        app.UseRateLimiter();
    }

    public void ConfigureRouting(IApplicationBuilder app)
    {
        app.UseRouting();
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, EmptyDiagnosticResults);
        }

        [Test]
        public async Task AG0061_EarlierRoutingOnAReassignedLocal_DoesNotSuppress_Flagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app, IApplicationBuilder fresh)
    {
        app.UseRouting();
        app = fresh;
        app.UseRateLimiter();
        app.UseRouting();
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, At(code, "UseRateLimiter()"));
        }

        [Test]
        public async Task AG0061_RoutingAfterReassignmentBeforeRateLimiter_NotFlagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app, IApplicationBuilder fresh)
    {
        app.UseRouting();
        app = fresh;
        app.UseRouting();
        app.UseRateLimiter();
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, EmptyDiagnosticResults);
        }

        [Test]
        public async Task AG0061_RoutingBeforeAndAfterRateLimiter_NotFlagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app)
    {
        app.UseRouting();
        app.UseRateLimiter();
        app.UseRouting();
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, EmptyDiagnosticResults);
        }

        [Test]
        public async Task AG0061_RateLimiterAndRoutingInDifferentIfArms_NotFlagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app, bool limitFirst)
    {
        if (limitFirst)
        {
            app.UseRateLimiter();
        }
        else
        {
            app.UseRouting();
        }
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, EmptyDiagnosticResults);
        }

        [Test]
        public async Task AG0061_RateLimiterInIfWithRoutingAfterTheIf_Flagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app, bool limit)
    {
        if (limit)
        {
            app.UseRateLimiter();
        }
        app.UseRouting();
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, At(code, "UseRateLimiter()"));
        }

        [Test]
        public async Task AG0061_RateLimiterAndRoutingInDifferentConditionalArms_NotFlagged()
        {
            var code = Usings + @"
public class Startup
{
    public IApplicationBuilder Configure(IApplicationBuilder app, bool limitFirst)
    {
        app.MapControllers().RequireRateLimiting(""fixed"");
        return limitFirst ? app.UseRateLimiter() : app.UseRouting();
    }
}";

            await VerifyDiagnosticsAsync(code, EmptyDiagnosticResults);
        }

        [Test]
        public async Task AG0061_RateLimiterAndRoutingInDifferentSwitchSections_NotFlagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app, int mode)
    {
        switch (mode)
        {
            case 1:
                app.UseRateLimiter();
                break;
            default:
                app.UseRouting();
                break;
        }
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, EmptyDiagnosticResults);
        }

        [Test]
        public async Task AG0061_RateLimiterAndRoutingInTheSameSwitchSection_Flagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app, int mode)
    {
        switch (mode)
        {
            case 1:
                app.UseRateLimiter();
                app.UseRouting();
                break;
        }
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, At(code, "UseRateLimiter()"));
        }

        // ------------------------------------------------------------------ method bodies and call shapes

        [Test]
        public async Task AG0061_InTopLevelStatements_Flagged()
        {
            _executable = true;
            var code = Usings + @"
IApplicationBuilder app = null;
app.UseRateLimiter();
app.UseRouting();
app.MapControllers().RequireRateLimiting(""fixed"");";

            await VerifyDiagnosticsAsync(code, At(code, "UseRateLimiter()"));
        }

        [Test]
        public async Task AG0061_InLambda_Flagged()
        {
            var code = Usings + @"
public class Startup
{
    public Action<IApplicationBuilder> Configure { get; } = app =>
    {
        app.UseRateLimiter();
        app.UseRouting();
        app.MapControllers().RequireRateLimiting(""fixed"");
    };
}";

            await VerifyDiagnosticsAsync(code, At(code, "UseRateLimiter()"));
        }

        [Test]
        public async Task AG0061_InLocalFunction_Flagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app)
    {
        Pipeline(app);

        void Pipeline(IApplicationBuilder builder)
        {
            builder.UseRateLimiter();
            builder.UseRouting();
            builder.MapControllers().RequireRateLimiting(""fixed"");
        }
    }
}";

            await VerifyDiagnosticsAsync(code, At(code, "UseRateLimiter()"));
        }

        [Test]
        public async Task AG0061_RateLimiterWithOptionsOverloadAndStaticCall_Flagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app)
    {
        RateLimiterApplicationBuilderExtensions.UseRateLimiter(app, new RateLimiterOptions());
        EndpointRoutingApplicationBuilderExtensions.UseRouting(app);
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, At(code, "UseRateLimiter(app"));
        }

        [Test]
        public async Task AG0061_EveryRateLimiterCallBeforeRouting_Flagged()
        {
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app)
    {
        app.UseRateLimiter();
        app.UseRateLimiter();
        app.UseRouting();
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, new[] { At(code, "UseRateLimiter()"), At(code, "UseRateLimiter()", 2) });
        }

        // ------------------------------------------------------------------ only the framework types count

        [Test]
        public async Task AG0061_RateLimiterDeclaredInSourceWithFrameworkNames_NotFlagged()
        {
            _withoutRateLimiting = true;
            var code = UsingsWithoutRateLimiting + @"
namespace Microsoft.AspNetCore.Builder
{
    public static class RateLimiterApplicationBuilderExtensions
    {
        public static IApplicationBuilder UseRateLimiter(this IApplicationBuilder app) => app;
    }

    public static class RateLimiterEndpointConventionBuilderExtensions
    {
        public static TBuilder RequireRateLimiting<TBuilder>(this TBuilder builder, string policyName) where TBuilder : IEndpointConventionBuilder => builder;
    }
}

public class Startup
{
    public void Configure(IApplicationBuilder app)
    {
        app.UseRateLimiter();
        app.UseRouting();
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, EmptyDiagnosticResults);
        }

        [Test]
        public async Task AG0061_RateLimiterFromAssemblyWithoutFrameworkKey_NotFlagged()
        {
            _useUnsignedRateLimiting = true;
            var code = Usings + @"
public class Startup
{
    public void Configure(IApplicationBuilder app)
    {
        app.UseRateLimiter();
        app.UseRouting();
        app.MapControllers().RequireRateLimiting(""fixed"");
    }
}";

            await VerifyDiagnosticsAsync(code, EmptyDiagnosticResults);
        }

        [Test]
        public async Task AG0061_PolicyAttributeDeclaredInSourceWithFrameworkName_NotFlagged()
        {
            // The only "policy" is a type of the analysed code that happens to share the framework attribute name.
            var code = Usings + @"
namespace Other
{
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
    public sealed class EnableRateLimitingAttribute : Attribute
    {
        public EnableRateLimitingAttribute(string policyName) { }
    }
}

public class Startup
{
    public void Configure(IApplicationBuilder app)
    {
        app.UseRateLimiter();
        app.UseRouting();
    }
}

[ApiController]
[Other.EnableRateLimiting(""fixed"")]
public class ItemsController : ControllerBase { }";

            await VerifyDiagnosticsAsync(code, EmptyDiagnosticResults);
        }

        [Test]
        public async Task AG0061_WithoutRateLimitingReference_NotFlagged()
        {
            _withoutRateLimiting = true;
            var code = UsingsWithoutRateLimiting + @"
public class Startup
{
    public void Configure(IApplicationBuilder app)
    {
        app.UseRouting();
        app.UseAuthorization();
    }
}";

            await VerifyDiagnosticsAsync(code, EmptyDiagnosticResults);
        }
    }
}
