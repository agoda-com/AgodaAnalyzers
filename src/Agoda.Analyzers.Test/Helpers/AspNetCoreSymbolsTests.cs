using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using Agoda.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Shouldly;

namespace Agoda.Analyzers.Test.Helpers;

/// <summary>
/// Tests of <see cref="AspNetCoreSymbols"/>. ASP.NET Core 8 is not referenced by the test project, so the fixtures are
/// compiled against the signed stub assemblies of <see cref="AspNetCoreStubs"/>, which carry the Microsoft public key
/// token the helper requires of a framework type. The helper is called directly on symbols from the compilation.
/// </summary>
[TestFixture]
public class AspNetCoreSymbolsTests
{
    private static CSharpCompilation Compile(string source, params MetadataReference[] extraReferences) =>
        AspNetCoreStubs.Compile(source, "AspNetCoreSymbolsTests", extraReferences);

    private static INamedTypeSymbol TypeOf(Compilation compilation, string metadataName) =>
        compilation.GetTypeByMetadataName(metadataName) ?? throw new AssertionException($"Type {metadataName} not found");

    private static IMethodSymbol MethodOf(Compilation compilation, string typeName, string methodName) =>
        TypeOf(compilation, typeName).GetMembers(methodName).OfType<IMethodSymbol>().Single();

    private static ImmutableArray<AttributeData> AttributesOf(Compilation compilation, string typeName, string methodName) =>
        MethodOf(compilation, typeName, methodName).GetAttributes();

    private static string[] Names(ImmutableArray<IMethodSymbol> methods) => methods.Select(m => m.Name).ToArray();

    // ---------------------------------------------------------------- acceptance

    [Test]
    public void AspNetCoreSymbols_DetectsControllersActionsVerbsAndCombinedRoutes()
    {
        var compilation = Compile(@"
using Microsoft.AspNetCore.Mvc;

namespace Fixture
{
    [Route(""api/{propertyId}"")]
    public class RoomsController : ControllerBase
    {
        [HttpPost(""rooms"")] public string Post() => ""x"";
        [HttpGet(""rooms/{roomId}""), HttpDelete(""rooms/{roomId}"")] public string TwoVerbs() => ""x"";
        [AcceptVerbs(""get"", ""head"")] public string AcceptVerbsMany() => ""x"";
        [HttpGet(""/health"")] public string Absolute() => ""x"";
        [NonAction] public string Hidden() => ""x"";
        private string PrivateMethod() => ""x"";
    }

    [ApiController]
    public class PlainApi { public string Index() => ""x""; }

    public class PlainService { public string Index() => ""x""; }
}");

        AspNetCoreSymbols.IsControllerType(TypeOf(compilation, "Fixture.RoomsController")).ShouldBeTrue();
        AspNetCoreSymbols.IsControllerType(TypeOf(compilation, "Fixture.PlainApi")).ShouldBeTrue();
        AspNetCoreSymbols.IsControllerType(TypeOf(compilation, "Fixture.PlainService")).ShouldBeFalse();

        AspNetCoreSymbols.IsActionMethod(MethodOf(compilation, "Fixture.RoomsController", "Post")).ShouldBeTrue();
        AspNetCoreSymbols.IsActionMethod(MethodOf(compilation, "Fixture.RoomsController", "Hidden")).ShouldBeFalse();
        AspNetCoreSymbols.IsActionMethod(MethodOf(compilation, "Fixture.RoomsController", "PrivateMethod")).ShouldBeFalse();
        AspNetCoreSymbols.IsActionMethod(MethodOf(compilation, "Fixture.PlainService", "Index")).ShouldBeFalse();

        string[] Verbs(string method) => AspNetCoreSymbols.GetHttpVerbs(MethodOf(compilation, "Fixture.RoomsController", method)).ToArray();
        string[] Routes(string method) => AspNetCoreSymbols.GetRouteTemplates(MethodOf(compilation, "Fixture.RoomsController", method)).ToArray();

        Verbs("Post").ShouldBe(new[] { "POST" });
        Routes("Post").ShouldBe(new[] { "api/{propertyId}/rooms" });
        Verbs("TwoVerbs").ShouldBe(new[] { "GET", "DELETE" });
        Routes("TwoVerbs").ShouldBe(new[] { "api/{propertyId}/rooms/{roomId}" });
        Verbs("AcceptVerbsMany").ShouldBe(new[] { "GET", "HEAD" });
        Routes("AcceptVerbsMany").ShouldBe(new[] { "api/{propertyId}" });
        Routes("Absolute").ShouldBe(new[] { "health" });
    }

    // ---------------------------------------------------------------- controllers and actions

    [Test]
    public void AspNetCoreSymbols_ControllerDetection_CoversBaseTypeApiControllerAndLegacySuffix()
    {
        var compilation = Compile(@"
using Microsoft.AspNetCore.Mvc;

namespace Fixture
{
    public class Level1 : ControllerBase { }
    public class Level2 : Level1 { }
    public class Level3 : Level2 { }

    [ApiController]
    public class WithApiController { }

    [ApiController]
    public class ApiControllerBaseOnly { }
    public class ApiControllerOnBase : ApiControllerBaseOnly { }
    public class ApiControllerTwoLevelsDown : ApiControllerOnBase { }

    public class OrdersController { }
    public class InternalNamedController { }
    internal class HiddenController { }
    public abstract class AbstractController { }
    public class bookingscontroller { }

    [Controller]
    public class PocoController { }
    [Controller]
    public class MarkedBase { }
    public class DerivedFromMarked : MarkedBase { }

    [NonController]
    public class HiddenBaseController : ControllerBase { }
    [NonController]
    public class HiddenNamedController { }

    public abstract class AbstractBase : ControllerBase { }
    internal class InternalBase : ControllerBase { }
    public class OpenBase<T> : ControllerBase { }
    public class Outer
    {
        public class NestedController : ControllerBase { }
    }

    public class Helper { }
    public class ControllerHelper { }
    public interface IThingController { }
    public struct StructController { }
}

namespace Other
{
    public class ControllerBase { }
    public class ApiControllerAttribute : System.Attribute { }
    public class LookAlikeBase : ControllerBase { }
    [ApiController]
    public class LookAlikeAttribute { }
}");

        void Check(string name, bool expected) =>
            AspNetCoreSymbols.IsControllerType(TypeOf(compilation, name)).ShouldBe(expected, name);

        // derives from ControllerBase, at any depth
        Check("Fixture.Level1", true);
        Check("Fixture.Level2", true);
        Check("Fixture.Level3", true);

        // [ApiController] on the type or on a base
        Check("Fixture.WithApiController", true);
        Check("Fixture.ApiControllerOnBase", true);
        Check("Fixture.ApiControllerTwoLevelsDown", true);

        // legacy fallback: public, non-abstract, name ends in Controller
        Check("Fixture.OrdersController", true);
        Check("Fixture.InternalNamedController", true);
        Check("Fixture.HiddenController", false);
        Check("Fixture.AbstractController", false);
        Check("Fixture.bookingscontroller", true);

        // [Controller] covers POCOs, including [ApiController] via the base attribute, on the type or a base
        Check("Fixture.PocoController", true);
        Check("Fixture.MarkedBase", true);
        Check("Fixture.DerivedFromMarked", true);

        // [NonController] opts out, and the public / concrete / top-level / closed-type guards apply to every path
        Check("Fixture.HiddenBaseController", false);
        Check("Fixture.HiddenNamedController", false);
        Check("Fixture.AbstractBase", false);
        Check("Fixture.InternalBase", false);
        Check("Fixture.OpenBase`1", false);
        Check("Fixture.Outer+NestedController", false);
        Check("Fixture.Helper", false);
        Check("Fixture.ControllerHelper", false);
        Check("Fixture.IThingController", false);
        Check("Fixture.StructController", false);

        // same names in another namespace do not count: resolved by symbol, not by name
        Check("Other.ControllerBase", false);
        Check("Other.LookAlikeBase", false);
        Check("Other.LookAlikeAttribute", false);

        AspNetCoreSymbols.IsControllerType(null).ShouldBeFalse();
    }

    [Test]
    public void AspNetCoreSymbols_ActionMethod_PublicInstanceOrdinaryNotNonAction()
    {
        var compilation = Compile(@"
using Microsoft.AspNetCore.Mvc;

namespace Fixture
{
    public class ItemsController : ControllerBase
    {
        public ItemsController() { }
        public string Index() => ""x"";
        public static string StaticMethod() => ""x"";
        private string PrivateMethod() => ""x"";
        protected string ProtectedMethod() => ""x"";
        internal string InternalMethod() => ""x"";
        [NonAction] public string NotAnAction() => ""x"";
        public string Property { get; set; }
        public override string ToString() => ""x"";
        public override bool Equals(object obj) => false;
        public override int GetHashCode() => 0;
        public string Echo<T>(T value) => ""x"";
    }

    public class DisposableController : ControllerBase, System.IDisposable
    {
        public void Dispose() { }
    }

    public abstract class AbstractItemsController : ControllerBase
    {
        public abstract string Index();
    }

    public class PlainService
    {
        public string Index() => ""x"";
    }

    public class BaseItemsController : ControllerBase
    {
        [NonAction] public virtual string Hidden() => ""x"";
        public virtual string Shown() => ""x"";
    }

    public class ChildItemsController : BaseItemsController
    {
        public override string Hidden() => ""x"";
        public override string Shown() => ""x"";
    }

    public class GrandChildItemsController : ChildItemsController
    {
        public override string Hidden() => ""x"";
    }
}");

        bool IsAction(string type, string method) => AspNetCoreSymbols.IsActionMethod(MethodOf(compilation, type, method));

        IsAction("Fixture.ItemsController", "Index").ShouldBeTrue();
        IsAction("Fixture.ItemsController", "ToString").ShouldBeFalse();
        IsAction("Fixture.ItemsController", "Equals").ShouldBeFalse();
        IsAction("Fixture.ItemsController", "GetHashCode").ShouldBeFalse();
        IsAction("Fixture.ItemsController", "Echo").ShouldBeFalse();
        IsAction("Fixture.DisposableController", "Dispose").ShouldBeFalse();
        IsAction("Fixture.AbstractItemsController", "Index").ShouldBeFalse();
        IsAction("Fixture.ItemsController", "StaticMethod").ShouldBeFalse();
        IsAction("Fixture.ItemsController", "PrivateMethod").ShouldBeFalse();
        IsAction("Fixture.ItemsController", "ProtectedMethod").ShouldBeFalse();
        IsAction("Fixture.ItemsController", "InternalMethod").ShouldBeFalse();
        IsAction("Fixture.ItemsController", "NotAnAction").ShouldBeFalse();
        IsAction("Fixture.PlainService", "Index").ShouldBeFalse();

        // [NonAction] on a method that is overridden hides the override too, at any depth
        IsAction("Fixture.BaseItemsController", "Hidden").ShouldBeFalse();
        IsAction("Fixture.ChildItemsController", "Hidden").ShouldBeFalse();
        IsAction("Fixture.GrandChildItemsController", "Hidden").ShouldBeFalse();
        IsAction("Fixture.BaseItemsController", "Shown").ShouldBeTrue();
        IsAction("Fixture.ChildItemsController", "Shown").ShouldBeTrue();

        var controller = TypeOf(compilation, "Fixture.ItemsController");
        AspNetCoreSymbols.IsActionMethod(controller.Constructors.Single(c => !c.IsStatic)).ShouldBeFalse();
        AspNetCoreSymbols.IsActionMethod(controller.GetMembers("get_Property").OfType<IMethodSymbol>().Single()).ShouldBeFalse();
        AspNetCoreSymbols.IsActionMethod(null).ShouldBeFalse();
    }

    // ---------------------------------------------------------------- attributes

    [Test]
    public void AspNetCoreSymbols_EffectiveAttributes_IncludeBaseClasses()
    {
        var compilation = Compile(@"
using System;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Fixture
{
    [AttributeUsage(AttributeTargets.All)] public class OnMethodAttribute : Attribute { }
    [AttributeUsage(AttributeTargets.All)] public class OnDerivedAttribute : Attribute { }
    [AttributeUsage(AttributeTargets.All)] public class OnMiddleAttribute : Attribute { }
    [AttributeUsage(AttributeTargets.All)] public class OnRootAttribute : Attribute { }
    [AttributeUsage(AttributeTargets.All)] public class OnOtherClassAttribute : Attribute { }

    [OnRoot, Authorize]
    public class RootController { }

    [OnMiddle]
    public class MiddleController : RootController { }

    [OnDerived, AllowAnonymous]
    public class DerivedController : MiddleController
    {
        [OnMethod, HttpGet]
        public string Index() => ""x"";

        public string Plain() => ""x"";
    }

    [OnOtherClass]
    public class OtherController
    {
        public string Index() => ""x"";
    }
}");

        // ControllerBase contributes its own [Controller] at the end; only the user-declared prefix is compared.
        string[] Names(string type, string method, int count) => AspNetCoreSymbols
            .GetEffectiveAttributes(MethodOf(compilation, type, method))
            .Select(a => a.AttributeClass.Name)
            .Take(count)
            .ToArray();

        // method first, then the declaring type, then every base type from the nearest to the root;
        // the order of the attributes within one declaration is not part of the contract
        void CheckGroups(string type, string method, params string[][] groups)
        {
            var actual = Names(type, method, groups.Sum(g => g.Length));
            var offset = 0;
            foreach (var group in groups)
            {
                actual.Skip(offset).Take(group.Length).ShouldBe(group, ignoreOrder: true);
                offset += group.Length;
            }
        }

        CheckGroups("Fixture.DerivedController", "Index",
            new[] { "OnMethodAttribute", "HttpGetAttribute" },
            new[] { "OnDerivedAttribute", "AllowAnonymousAttribute" },
            new[] { "OnMiddleAttribute" },
            new[] { "OnRootAttribute", "AuthorizeAttribute" });
        CheckGroups("Fixture.DerivedController", "Plain",
            new[] { "OnDerivedAttribute", "AllowAnonymousAttribute" },
            new[] { "OnMiddleAttribute" },
            new[] { "OnRootAttribute", "AuthorizeAttribute" });
        Names("Fixture.OtherController", "Index", 1).ShouldBe(new[] { "OnOtherClassAttribute" });

        // an unrelated class contributes nothing
        Names("Fixture.DerivedController", "Index", 100).ShouldNotContain("OnOtherClassAttribute");

        AspNetCoreSymbols.GetEffectiveAttributes(null).ShouldBeEmpty();
    }

    [Test]
    public void AspNetCoreSymbols_EffectiveAttributes_StopBeforeSystemObject()
    {
        var compilation = Compile(@"
using Microsoft.AspNetCore.Mvc;

namespace Fixture
{
    public class ItemsController : ControllerBase
    {
        public string Index() => ""x"";
    }
}");

        // the test is only meaningful while System.Object carries attributes of its own
        compilation.GetSpecialType(SpecialType.System_Object).GetAttributes().Select(a => a.AttributeClass.Name).ShouldContain("ComVisibleAttribute");

        AspNetCoreSymbols.GetEffectiveAttributes(MethodOf(compilation, "Fixture.ItemsController", "Index"))
            .Select(a => a.AttributeClass.Name)
            .ShouldNotContain("ComVisibleAttribute");
    }

    [Test]
    public void AspNetCoreSymbols_EffectiveAttributes_FollowOverrideChainAndAttributeUsage()
    {
        var compilation = Compile(@"
using System;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Fixture
{
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    public class NotInheritedAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Method, Inherited = true)]
    public class InheritedMethodAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public class NotInheritedClassAttribute : Attribute { }

    [NotInheritedClass, Authorize]
    public class BaseController : ControllerBase
    {
        [AllowAnonymous, NotInherited, InheritedMethod]
        public virtual string Index() => ""x"";
    }

    public class ChildController : BaseController
    {
        public override string Index() => ""x"";
    }
}");

        var names = AspNetCoreSymbols.GetEffectiveAttributes(MethodOf(compilation, "Fixture.ChildController", "Index"))
            .Select(a => a.AttributeClass.Name)
            .ToArray();

        names.ShouldContain("AllowAnonymousAttribute");
        names.ShouldContain("InheritedMethodAttribute");
        names.ShouldContain("AuthorizeAttribute");
        names.ShouldNotContain("NotInheritedAttribute");
        names.ShouldNotContain("NotInheritedClassAttribute");
    }

    // ---------------------------------------------------------------- verbs and routes

    [Test]
    public void AspNetCoreSymbols_VerbsAndRouteTemplates_CombineClassAndMethodTemplatesInDetail()
    {
        var compilation = Compile(@"
using Microsoft.AspNetCore.Mvc;

namespace Fixture
{
    [Route(""api/{propertyId}"")]
    public class RoomsController : ControllerBase
    {
        [HttpPost(""rooms"")] public string Post() => ""x"";
        [HttpGet] public string GetNoTemplate() => ""x"";
        [HttpGet(""rooms/{roomId}""), HttpDelete(""rooms/{roomId}"")] public string TwoVerbs() => ""x"";
        [HttpPut, Route(""rooms/{roomId}/rates"")] public string RouteAndVerb() => ""x"";
        [HttpGet(""/health"")] public string AbsoluteSlash() => ""x"";
        [HttpGet(""~/status"")] public string AbsoluteTilde() => ""x"";
        [HttpGet("" /health"")] public string PaddedAbsolute() => ""x"";
        [HttpGet("" ~/status"")] public string PaddedTilde() => ""x"";
        [AcceptVerbs(""get"", ""head"")] public string AcceptVerbsMany() => ""x"";
        [AcceptVerbs(""patch"")] public string AcceptVerbsOne() => ""x"";
        [AcceptVerbs(""GET"", Route = ""rooms/{roomId}/history"")] public string AcceptVerbsRoute() => ""x"";
        [AcceptVerbs(""POST"", ""PUT"", Route = ""/absolute/{id}"")] public string AcceptVerbsAbsoluteRoute() => ""x"";
        [HttpPatch(""x""), HttpPatch(""y"")] public string RepeatedVerb() => ""x"";
        [HttpHead] public string Head() => ""x"";
        [HttpOptions] public string Options() => ""x"";
        public string NoAttributes() => ""x"";
    }

    [Route(""api/[controller]"")]
    public class TokensController : ControllerBase
    {
        [HttpGet(""[action]/{id}"")] public string Lookup() => ""x"";
        [HttpGet] public string Index() => ""x"";
    }

    [Route(""v1""), Route(""v2/"")]
    public class TwoRoutesController : ControllerBase
    {
        [HttpGet(""items"")] public string Items() => ""x"";
        [HttpGet(""a""), HttpPost(""b"")] public string Both() => ""x"";
    }

    [Route(""base"")]
    public class BaseRouteController : ControllerBase { }
    public class InheritsRouteController : BaseRouteController
    {
        [HttpGet(""child"")] public string Child() => ""x"";
    }

    [Route(""inner"")]
    public class OverridesRouteController : BaseRouteController
    {
        [HttpGet(""child"")] public string Child() => ""x"";
    }

    public class NoClassRouteController : ControllerBase
    {
        [HttpGet(""solo/{id}"")] public string Solo() => ""x"";
        [HttpGet] public string Bare() => ""x"";
        public string Nothing() => ""x"";
    }

    [Route(""api/[Controller]"")]
    public class CaseTokensController : ControllerBase
    {
        [HttpGet(""[Action]/{id}""), ActionName(""Find"")] public string Lookup() => ""x"";
    }

    public class CustomVerbAttribute : HttpPostAttribute
    {
        public CustomVerbAttribute() : base(""custom"") { }
    }

    public class CustomVerbController : ControllerBase
    {
        [CustomVerb] public string Custom() => ""x"";
    }
}");

        string[] Verbs(string type, string method) => AspNetCoreSymbols.GetHttpVerbs(MethodOf(compilation, type, method)).ToArray();
        string[] Routes(string type, string method) => AspNetCoreSymbols.GetRouteTemplates(MethodOf(compilation, type, method)).ToArray();

        // the contract example: [Route("api/{propertyId}")] on the class plus [HttpPost("rooms")]
        Verbs("Fixture.RoomsController", "Post").ShouldBe(new[] { "POST" });
        Routes("Fixture.RoomsController", "Post").ShouldBe(new[] { "api/{propertyId}/rooms" });

        // verb without template: the class template alone
        Verbs("Fixture.RoomsController", "GetNoTemplate").ShouldBe(new[] { "GET" });
        Routes("Fixture.RoomsController", "GetNoTemplate").ShouldBe(new[] { "api/{propertyId}" });

        Verbs("Fixture.RoomsController", "TwoVerbs").ShouldBe(new[] { "GET", "DELETE" });
        Routes("Fixture.RoomsController", "TwoVerbs").ShouldBe(new[] { "api/{propertyId}/rooms/{roomId}" });

        Verbs("Fixture.RoomsController", "RouteAndVerb").ShouldBe(new[] { "PUT" });
        Routes("Fixture.RoomsController", "RouteAndVerb").ShouldBe(new[] { "api/{propertyId}/rooms/{roomId}/rates" });

        // a template starting with / or ~/ replaces the class template
        Routes("Fixture.RoomsController", "AbsoluteSlash").ShouldBe(new[] { "health" });
        Routes("Fixture.RoomsController", "AbsoluteTilde").ShouldBe(new[] { "status" });
        Routes("Fixture.RoomsController", "PaddedAbsolute").ShouldBe(new[] { "health" });
        Routes("Fixture.RoomsController", "PaddedTilde").ShouldBe(new[] { "status" });

        Verbs("Fixture.RoomsController", "AcceptVerbsMany").ShouldBe(new[] { "GET", "HEAD" });
        Verbs("Fixture.RoomsController", "AcceptVerbsOne").ShouldBe(new[] { "PATCH" });
        Routes("Fixture.RoomsController", "AcceptVerbsOne").ShouldBe(new[] { "api/{propertyId}" });

        // AcceptVerbs carries its template in Route: it combines with the controller prefix like [HttpX("...")]
        Verbs("Fixture.RoomsController", "AcceptVerbsRoute").ShouldBe(new[] { "GET" });
        Routes("Fixture.RoomsController", "AcceptVerbsRoute").ShouldBe(new[] { "api/{propertyId}/rooms/{roomId}/history" });
        Verbs("Fixture.RoomsController", "AcceptVerbsAbsoluteRoute").ShouldBe(new[] { "POST", "PUT" });
        Routes("Fixture.RoomsController", "AcceptVerbsAbsoluteRoute").ShouldBe(new[] { "absolute/{id}" });
        Verbs("Fixture.RoomsController", "RepeatedVerb").ShouldBe(new[] { "PATCH" });
        Routes("Fixture.RoomsController", "RepeatedVerb").ShouldBe(new[] { "api/{propertyId}/x", "api/{propertyId}/y" });
        Verbs("Fixture.RoomsController", "Head").ShouldBe(new[] { "HEAD" });
        Verbs("Fixture.RoomsController", "Options").ShouldBe(new[] { "OPTIONS" });

        // no attributes on the action: no verbs, and the class template is all there is
        Verbs("Fixture.RoomsController", "NoAttributes").ShouldBeEmpty();
        Routes("Fixture.RoomsController", "NoAttributes").ShouldBe(new[] { "api/{propertyId}" });

        // [controller] and [action] tokens
        Routes("Fixture.TokensController", "Lookup").ShouldBe(new[] { "api/Tokens/Lookup/{id}" });
        Routes("Fixture.TokensController", "Index").ShouldBe(new[] { "api/Tokens" });
        Routes("Fixture.CaseTokensController", "Lookup").ShouldBe(new[] { "api/CaseTokens/Find/{id}" });

        // several class templates times several method templates
        Routes("Fixture.TwoRoutesController", "Items").ShouldBe(new[] { "v1/items", "v2/items" });
        Routes("Fixture.TwoRoutesController", "Both").ShouldBe(new[] { "v1/a", "v2/a", "v1/b", "v2/b" });
        Verbs("Fixture.TwoRoutesController", "Both").ShouldBe(new[] { "GET", "POST" });

        // the nearest class that declares a route wins
        Routes("Fixture.InheritsRouteController", "Child").ShouldBe(new[] { "base/child" });
        Routes("Fixture.OverridesRouteController", "Child").ShouldBe(new[] { "inner/child" });

        // no class template
        Routes("Fixture.NoClassRouteController", "Solo").ShouldBe(new[] { "solo/{id}" });
        Routes("Fixture.NoClassRouteController", "Bare").ShouldBeEmpty();
        Routes("Fixture.NoClassRouteController", "Nothing").ShouldBeEmpty();
        Verbs("Fixture.NoClassRouteController", "Nothing").ShouldBeEmpty();

        // an attribute derived from HttpPostAttribute
        Verbs("Fixture.CustomVerbController", "Custom").ShouldBe(new[] { "POST" });
        Routes("Fixture.CustomVerbController", "Custom").ShouldBeEmpty();

        AspNetCoreSymbols.GetHttpVerbs(null).ShouldBeEmpty();
        AspNetCoreSymbols.GetRouteTemplates(null).ShouldBeEmpty();
    }

    [Test]
    public void AspNetCoreSymbols_RouteAttributesOnOverrides_FollowTheMvcOverrideChain()
    {
        var compilation = Compile(@"
using Microsoft.AspNetCore.Mvc;

namespace Fixture
{
    [Route(""api/properties"")]
    public class BaseController : ControllerBase
    {
        [HttpPost(""{propertyId}"")] public virtual string Update() => ""x"";
        [HttpPost(""{propertyId}"")] public virtual string Replace() => ""x"";
        [HttpGet(""{propertyId}"")] public virtual string Fetch() => ""x"";
        [HttpGet] public virtual string Chain() => ""x"";
    }

    public class InheritingController : BaseController
    {
        public override string Update() => ""x"";
        [Route(""own"")] public override string Replace() => ""x"";
        [HttpPost] public override string Fetch() => ""x"";
        [HttpPost(""middle"")] public override string Chain() => ""x"";
    }

    public class GrandChildController : InheritingController
    {
        public override string Update() => ""x"";
        public override string Chain() => ""x"";
    }
}");

        string[] Verbs(string type, string method) => AspNetCoreSymbols.GetHttpVerbs(MethodOf(compilation, type, method)).ToArray();
        string[] Routes(string type, string method) => AspNetCoreSymbols.GetRouteTemplates(MethodOf(compilation, type, method)).ToArray();

        // an override without route attributes inherits the base's: overriding [HttpPost(""{propertyId}"")] keeps POST and the template
        Verbs("Fixture.BaseController", "Update").ShouldBe(new[] { "POST" });
        Verbs("Fixture.InheritingController", "Update").ShouldBe(new[] { "POST" });
        Routes("Fixture.InheritingController", "Update").ShouldBe(new[] { "api/properties/{propertyId}" });
        Verbs("Fixture.GrandChildController", "Update").ShouldBe(new[] { "POST" });
        Routes("Fixture.GrandChildController", "Update").ShouldBe(new[] { "api/properties/{propertyId}" });

        // an override that declares only [Route] drops the inherited [HttpPost]: no verb constraint
        Verbs("Fixture.InheritingController", "Replace").ShouldBeEmpty();
        Routes("Fixture.InheritingController", "Replace").ShouldBe(new[] { "api/properties/own" });

        // an override with only [HttpPost] yields POST and the controller prefix, not the inherited [HttpGet(""{propertyId}"")]
        Verbs("Fixture.InheritingController", "Fetch").ShouldBe(new[] { "POST" });
        Routes("Fixture.InheritingController", "Fetch").ShouldBe(new[] { "api/properties" });

        // MVC looks at the method, then at the root definition of the chain (GetBaseDefinition): the middle override is skipped
        Verbs("Fixture.InheritingController", "Chain").ShouldBe(new[] { "POST" });
        Routes("Fixture.InheritingController", "Chain").ShouldBe(new[] { "api/properties/middle" });
        Verbs("Fixture.GrandChildController", "Chain").ShouldBe(new[] { "GET" });
        Routes("Fixture.GrandChildController", "Chain").ShouldBe(new[] { "api/properties" });
    }

    [Test]
    public void AspNetCoreSymbols_Selectors_SilentVerbAttributesFollowMvcGrouping()
    {
        var compilation = Compile(@"
using Microsoft.AspNetCore.Mvc;

namespace Fixture
{
    [Route(""items"")]
    public class ItemsController : ControllerBase
    {
        [HttpGet, HttpPost(""search"")] public string SilentAndDefining() => ""x"";
        [HttpGet, Route(""search"")] public string SilentWithRoute() => ""x"";
        [HttpGet, HttpPost(""a""), Route(""b"")] public string Mixed() => ""x"";
        [HttpGet, HttpDelete] public string TwoSilent() => ""x"";
        [HttpGet(Name = ""list"")] public string NamedWithoutTemplate() => ""x"";
        [HttpGet(Name = ""list""), Route(""search"")] public string NamedWithRoute() => ""x"";
        [HttpGet(Order = 1), Route(""search"")] public string OrderedWithRoute() => ""x"";
        [AcceptVerbs(""GET"", ""HEAD""), HttpPost(""new"")] public string AcceptVerbsSilent() => ""x"";
        [HttpGet(""one""), HttpPost(""two"")] public string TwoDefining() => ""x"";
    }

    public class NoPrefixController : ControllerBase
    {
        [HttpGet, HttpPost(""search"")] public string SilentAndDefining() => ""x"";
        [HttpGet] public string OnlySilent() => ""x"";
    }
}");

        string[] Verbs(string type, string method) => AspNetCoreSymbols.GetHttpVerbs(MethodOf(compilation, type, method)).ToArray();
        string[] Routes(string type, string method) => AspNetCoreSymbols.GetRouteTemplates(MethodOf(compilation, type, method)).ToArray();

        // [HttpGet] next to [HttpPost(""search"")]: two selectors, search with POST and the controller prefix with GET
        Routes("Fixture.ItemsController", "SilentAndDefining").ShouldBe(new[] { "items/search", "items" });
        Verbs("Fixture.ItemsController", "SilentAndDefining").ShouldBe(new[] { "GET", "POST" });

        // [HttpGet] with [Route(""search"")]: one selector, search with GET
        Routes("Fixture.ItemsController", "SilentWithRoute").ShouldBe(new[] { "items/search" });
        Verbs("Fixture.ItemsController", "SilentWithRoute").ShouldBe(new[] { "GET" });

        // a [Route] that is not a verb attribute takes the silent [HttpGet] with it: no selector at the prefix
        Routes("Fixture.ItemsController", "Mixed").ShouldBe(new[] { "items/a", "items/b" });
        Verbs("Fixture.ItemsController", "Mixed").ShouldBe(new[] { "GET", "POST" });

        // silent verb attributes alone: one selector at the prefix
        Routes("Fixture.ItemsController", "TwoSilent").ShouldBe(new[] { "items" });
        Verbs("Fixture.ItemsController", "TwoSilent").ShouldBe(new[] { "GET", "DELETE" });

        // a name defines the route without a template: the prefix alone
        Routes("Fixture.ItemsController", "NamedWithoutTemplate").ShouldBe(new[] { "items" });
        Verbs("Fixture.ItemsController", "NamedWithoutTemplate").ShouldBe(new[] { "GET" });

        // a name or an order defines a route even without a template (IsSilentRouteAttribute), so it is a selector of its own
        // at the prefix and is not folded into [Route("search")]'s selector
        Routes("Fixture.ItemsController", "NamedWithRoute").ShouldBe(new[] { "items", "items/search" });
        Verbs("Fixture.ItemsController", "NamedWithRoute").ShouldBe(new[] { "GET" });
        Routes("Fixture.ItemsController", "OrderedWithRoute").ShouldBe(new[] { "items", "items/search" });
        Verbs("Fixture.ItemsController", "OrderedWithRoute").ShouldBe(new[] { "GET" });

        Routes("Fixture.ItemsController", "AcceptVerbsSilent").ShouldBe(new[] { "items/new", "items" });
        Verbs("Fixture.ItemsController", "AcceptVerbsSilent").ShouldBe(new[] { "GET", "HEAD", "POST" });

        Routes("Fixture.ItemsController", "TwoDefining").ShouldBe(new[] { "items/one", "items/two" });
        Verbs("Fixture.ItemsController", "TwoDefining").ShouldBe(new[] { "GET", "POST" });

        // without a controller prefix only the defining selector is attribute routed
        Routes("Fixture.NoPrefixController", "SilentAndDefining").ShouldBe(new[] { "search" });
        Verbs("Fixture.NoPrefixController", "SilentAndDefining").ShouldBe(new[] { "GET", "POST" });
        Routes("Fixture.NoPrefixController", "OnlySilent").ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- authorization attributes

    [Test]
    public void AspNetCoreSymbols_AuthorizationKinds_ResolveInterfaces()
    {
        var compilation = Compile(@"
using System;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Fixture
{
    // implements the interface without using the framework's attribute
    public class ScopeAttribute : Attribute, IAuthorizeData
    {
        public string Policy { get; set; }
        public string Roles { get; set; }
        public string AuthenticationSchemes { get; set; }
    }

    public class OpenAttribute : Attribute, IAllowAnonymous { }

    public class StrictAttribute : AuthorizeAttribute { }

    public class ItemsController : ControllerBase
    {
        [Authorize] public string FrameworkAuthorize() => ""x"";
        [Authorize(Roles = ""Admin"")] public string FrameworkAuthorizeRoles() => ""x"";
        [Scope] public string CustomAuthorizeData() => ""x"";
        [Strict] public string DerivedAuthorize() => ""x"";
        [AllowAnonymous] public string FrameworkAllowAnonymous() => ""x"";
        [Open] public string CustomAllowAnonymous() => ""x"";
        [HttpGet] public string HttpGetOnly() => ""x"";
    }
}

namespace Lookalike
{
    public class AuthorizeAttribute : System.Attribute { }
    public class AllowAnonymousAttribute : System.Attribute { }

    public class OtherController
    {
        [Authorize] public string FakeAuthorize() => ""x"";
        [AllowAnonymous] public string FakeAllowAnonymous() => ""x"";
    }
}");

        // (isAuthorizeData, isAllowAnonymous) for the first attribute of each method
        void Check(string type, string method, bool authorizeData, bool allowAnonymous)
        {
            var attribute = AttributesOf(compilation, type, method).First();
            var label = $"{type}.{method}";
            AspNetCoreSymbols.IsAuthorizeData(attribute).ShouldBe(authorizeData, label + " IsAuthorizeData");
            AspNetCoreSymbols.IsAllowAnonymous(attribute).ShouldBe(allowAnonymous, label + " IsAllowAnonymous");
        }

        const string items = "Fixture.ItemsController";

        Check(items, "FrameworkAuthorize", true, false);
        Check(items, "FrameworkAuthorizeRoles", true, false);
        Check(items, "CustomAuthorizeData", true, false);
        Check(items, "DerivedAuthorize", true, false);
        Check(items, "FrameworkAllowAnonymous", false, true);
        Check(items, "CustomAllowAnonymous", false, true);
        Check(items, "HttpGetOnly", false, false);

        // same names, other namespace: nothing matches
        Check("Lookalike.OtherController", "FakeAuthorize", false, false);
        Check("Lookalike.OtherController", "FakeAllowAnonymous", false, false);

        AspNetCoreSymbols.IsAuthorizeData(null).ShouldBeFalse();
        AspNetCoreSymbols.IsAllowAnonymous(null).ShouldBeFalse();
    }

    [Test]
    public void AspNetCoreSymbols_SourceDeclaredTypesWithFrameworkNames_AreNotTheFrameworkTypes()
    {
        // Types with the exact full names of the framework types, declared in the analysed code, must not be accepted.
        var compilation = Compile(@"
using System;

namespace Microsoft.AspNetCore.Mvc
{
    public class ControllerBase { }
    public class ApiControllerAttribute : Attribute { }
    public class NonActionAttribute : Attribute { }
    public class HttpGetAttribute : Attribute, Microsoft.AspNetCore.Mvc.Routing.IRouteTemplateProvider
    {
        public HttpGetAttribute(string template) { Template = template; }
        public string Template { get; }
    }
}

namespace Microsoft.AspNetCore.Mvc.Routing
{
    public interface IRouteTemplateProvider { string Template { get; } }
}

namespace Microsoft.AspNetCore.Authorization
{
    public interface IAuthorizeData { }
    public interface IAllowAnonymous { }
}

namespace Fixture
{
    public class FakeControllerBaseDerived : Microsoft.AspNetCore.Mvc.ControllerBase { }

    [Microsoft.AspNetCore.Mvc.ApiController]
    public class FakeApiType { }

    public class FakeAuthorizeDataAttribute : Attribute, Microsoft.AspNetCore.Authorization.IAuthorizeData { }
    public class FakeAllowAnonymousAttribute : Attribute, Microsoft.AspNetCore.Authorization.IAllowAnonymous { }

    public class ItemsController
    {
        [FakeAuthorizeData] public string AuthorizeData() => ""x"";
        [FakeAllowAnonymous] public string AllowAnonymous() => ""x"";
        [Microsoft.AspNetCore.Mvc.NonAction] public string FakeNonAction() => ""x"";
        [Microsoft.AspNetCore.Mvc.HttpGet(""fake"")] public string FakeVerb() => ""x"";
    }
}");

        AspNetCoreSymbols.IsControllerType(TypeOf(compilation, "Fixture.FakeControllerBaseDerived")).ShouldBeFalse();
        AspNetCoreSymbols.IsControllerType(TypeOf(compilation, "Fixture.FakeApiType")).ShouldBeFalse();

        AttributeData First(string method) => AttributesOf(compilation, "Fixture.ItemsController", method).First();
        AspNetCoreSymbols.IsAuthorizeData(First("AuthorizeData")).ShouldBeFalse();
        AspNetCoreSymbols.IsAllowAnonymous(First("AllowAnonymous")).ShouldBeFalse();

        // a look-alike [NonAction] does not hide the action, and a look-alike [HttpGet] adds neither verb nor route
        AspNetCoreSymbols.IsActionMethod(MethodOf(compilation, "Fixture.ItemsController", "FakeNonAction")).ShouldBeTrue();
        var fakeVerb = MethodOf(compilation, "Fixture.ItemsController", "FakeVerb");
        AspNetCoreSymbols.GetHttpVerbs(fakeVerb).ShouldBeEmpty();
        AspNetCoreSymbols.GetRouteTemplates(fakeVerb).ShouldBeEmpty();
    }

    [Test]
    public void AspNetCoreSymbols_CustomAttributeSettingItsTemplateInItsConstructor_IsNotSeen()
    {
        var compilation = Compile(@"
using System;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;

namespace Fixture
{
    // a documented limitation: the template is written in the attribute's own constructor, not at the use site
    public class FixedRouteAttribute : Attribute, IRouteTemplateProvider
    {
        public string Template => ""fixed"";
        public int? Order => null;
        public string Name => null;
    }

    [Route(""api"")]
    public class ItemsController : ControllerBase
    {
        [FixedRoute] public string Index() => ""x"";
    }
}");

        var index = MethodOf(compilation, "Fixture.ItemsController", "Index");
        AspNetCoreSymbols.GetRouteTemplates(index).ShouldBe(new[] { "api" });
        AspNetCoreSymbols.GetHttpVerbs(index).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- framework identity

    [Test]
    public void AspNetCoreSymbols_StubAssemblies_CarryTheMicrosoftPublicKeyToken()
    {
        // the token is derived from the public key the way the runtime does it: SHA-1 of the key, last 8 bytes, reversed
        var hash = SHA1.Create().ComputeHash(AspNetCoreStubs.FrameworkPublicKey.ToArray());
        var computed = hash.Skip(hash.Length - 8).Reverse().ToArray();
        computed.ShouldBe(AspNetCoreStubs.FrameworkPublicKeyToken.ToArray());
        BitConverter.ToString(computed).Replace("-", string.Empty).ToLowerInvariant().ShouldBe("adb9793829ddae60");

        var compilation = Compile("namespace Fixture { public class C { } }");
        var stubs = compilation.References
            .OfType<PortableExecutableReference>()
            .Select(r => (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(r))
            .Where(a => a.Name.StartsWith("Microsoft.", StringComparison.Ordinal))
            .ToArray();

        stubs.Select(a => a.Name).ShouldBe(
            new[]
            {
                "Microsoft.AspNetCore.Authorization",
                "Microsoft.AspNetCore.Mvc.Core",
                "Microsoft.AspNetCore.Http.Abstractions",
                "Microsoft.AspNetCore.Http.Features",
                "Microsoft.AspNetCore.JsonPatch",
                "Microsoft.Extensions.Logging.Abstractions",
                "Microsoft.Extensions.DependencyInjection.Abstractions",
            },
            ignoreOrder: true);
        foreach (var stub in stubs)
            stub.Identity.PublicKeyToken.ToArray().ShouldBe(AspNetCoreStubs.FrameworkPublicKeyToken.ToArray(), stub.Name);
    }

    [Test]
    public void AspNetCoreSymbols_FrameworkTypes_NeedTheMicrosoftPublicKeyToken()
    {
        // Assemblies that borrow the name Microsoft.AspNetCore.Mvc.Core but are unsigned, signed with another key, or have
        // another name. They are compiled against the runtime only, so the types are not ambiguous with the stub framework.
        const string lookalikeSource = @"namespace Microsoft.AspNetCore.Mvc
{
    public class ControllerBase { }
    public class NonActionAttribute : System.Attribute { }
}";

        // a well-formed public key blob with another modulus
        var otherKey = AspNetCoreStubs.FrameworkPublicKey.ToArray();
        otherKey[otherKey.Length - 1] ^= 0xff;

        var cases = new (string Label, MetadataReference Reference)[]
        {
            ("unsigned", AspNetCoreStubs.Library("Microsoft.AspNetCore.Mvc.Core", lookalikeSource)),
            ("other key", AspNetCoreStubs.Library("Microsoft.AspNetCore.Mvc.Core", lookalikeSource, ImmutableArray.Create(otherKey))),
            ("other name", AspNetCoreStubs.Library("Some.Other.Assembly", lookalikeSource, AspNetCoreStubs.FrameworkPublicKey)),
        };

        foreach (var (label, reference) in cases)
        {
            var compilation = CSharpCompilation.Create(
                "Analysed",
                new[]
                {
                    CSharpSyntaxTree.ParseText(@"namespace Fixture
{
    public class Derived : Microsoft.AspNetCore.Mvc.ControllerBase { }

    public class OrdersController
    {
        [Microsoft.AspNetCore.Mvc.NonAction] public string Index() => ""x"";
    }
}"),
                },
                AspNetCoreStubs.BclReferences.Add(reference),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            AspNetCoreStubs.ThrowOnErrors(compilation);

            AspNetCoreSymbols.IsControllerType(TypeOf(compilation, "Fixture.Derived")).ShouldBeFalse(label);
            AspNetCoreSymbols.IsActionMethod(MethodOf(compilation, "Fixture.OrdersController", "Index"))
                .ShouldBeTrue(label + ": the look-alike [NonAction] must not hide the action");
        }

        // the signed stub assemblies carry the token the helper requires
        var real = Compile("namespace Fixture { public class Real : Microsoft.AspNetCore.Mvc.ControllerBase { } }");
        real.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.ControllerBase").ContainingAssembly.Identity.PublicKeyToken.ToArray()
            .ShouldBe(AspNetCoreStubs.FrameworkPublicKeyToken.ToArray());
        AspNetCoreSymbols.IsControllerType(TypeOf(real, "Fixture.Real")).ShouldBeTrue();
    }

    // ---------------------------------------------------------------- inherited actions

    private const string InheritedActionsSource = @"
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Fixture
{
    public class Dto { }

    [Authorize]
    [Route(""api/[controller]"")]
    public abstract class BaseController<T> : ControllerBase
    {
        [HttpGet(""{id}"")] public virtual T Get(int id) => default(T);
        [HttpPost] public virtual void Create([FromBody] T item) { }
        [NonAction] public virtual void Hidden() { }
        public static void StaticOne() { }
        protected void Protected() { }
        public void Plain() { }
    }

    public class OrdersController : BaseController<Dto>
    {
        public override Dto Get(int id) => null;
        public void Own() { }
        public new void Plain() { }
    }

    [AllowAnonymous]
    public class OpenController : BaseController<Dto> { }

    [Route(""api/other"")]
    public class RoutedController : BaseController<Dto> { }

    public abstract class AbstractController : ControllerBase
    {
        public string FromAbstract() => ""x"";
    }

    public class ConcreteController : AbstractController { }
}";

    [Test]
    public void AspNetCoreSymbols_GetActionMethods_IncludesInheritedActionsOfAbstractAndGenericBases()
    {
        var compilation = Compile(InheritedActionsSource);

        // most derived first; an override is not reported twice, but a base method hidden with `new` is another method
        // and stays; [NonAction], static and non-public methods and the framework base class contribute nothing
        var orders = AspNetCoreSymbols.GetActionMethods(TypeOf(compilation, "Fixture.OrdersController"));
        Names(orders).ShouldBe(new[] { "Get", "Own", "Plain", "Create", "Plain" });
        orders.Select(m => m.ContainingType.OriginalDefinition.Name).ShouldBe(
            new[] { "OrdersController", "OrdersController", "OrdersController", "BaseController", "BaseController" });
        Names(AspNetCoreSymbols.GetActionMethods(TypeOf(compilation, "Fixture.OpenController"))).ShouldBe(new[] { "Get", "Create", "Plain" });
        Names(AspNetCoreSymbols.GetActionMethods(TypeOf(compilation, "Fixture.ConcreteController"))).ShouldBe(new[] { "FromAbstract" });

        // not controllers: no actions
        AspNetCoreSymbols.GetActionMethods(TypeOf(compilation, "Fixture.AbstractController")).ShouldBeEmpty();
        AspNetCoreSymbols.GetActionMethods(TypeOf(compilation, "Fixture.BaseController`1")).ShouldBeEmpty();
        AspNetCoreSymbols.GetActionMethods(TypeOf(compilation, "Fixture.Dto")).ShouldBeEmpty();
        AspNetCoreSymbols.GetActionMethods(null).ShouldBeEmpty();

        // a generic base is seen with its type arguments substituted
        var create = AspNetCoreSymbols.GetActionMethods(TypeOf(compilation, "Fixture.OpenController")).Single(m => m.Name == "Create");
        create.Parameters.Single().Type.Name.ShouldBe("Dto");

        // the method of an abstract base is not an action of the base itself
        AspNetCoreSymbols.IsActionMethod(create).ShouldBeFalse();
        AspNetCoreSymbols.IsActionMethod(MethodOf(compilation, "Fixture.AbstractController", "FromAbstract")).ShouldBeFalse();
    }

    [Test]
    public void AspNetCoreSymbols_ControllerOverloads_UseTheConcreteControllerForAttributesAndRoutes()
    {
        var compilation = Compile(InheritedActionsSource);

        IMethodSymbol Action(string controller, string method) =>
            AspNetCoreSymbols.GetActionMethods(TypeOf(compilation, controller)).First(m => m.Name == method);
        string[] Routes(string controller, string method) =>
            AspNetCoreSymbols.GetRouteTemplates(Action(controller, method), TypeOf(compilation, controller)).ToArray();

        // the class template is searched from the concrete controller, and [controller] is its name
        Routes("Fixture.OpenController", "Create").ShouldBe(new[] { "api/Open" });
        Routes("Fixture.OpenController", "Get").ShouldBe(new[] { "api/Open/{id}" });
        Routes("Fixture.RoutedController", "Create").ShouldBe(new[] { "api/other" });
        Routes("Fixture.RoutedController", "Get").ShouldBe(new[] { "api/other/{id}" });

        // an override takes the route attributes of the root of its chain, with the concrete controller's prefix
        Routes("Fixture.OrdersController", "Get").ShouldBe(new[] { "api/Orders/{id}" });
        AspNetCoreSymbols.GetHttpVerbs(Action("Fixture.OrdersController", "Get")).ShouldBe(new[] { "GET" });

        // without the controller the method's own declaring class is used
        AspNetCoreSymbols.GetRouteTemplates(Action("Fixture.OpenController", "Create")).ShouldBe(new[] { "api/Base" });
        AspNetCoreSymbols.GetRouteTemplates(Action("Fixture.OpenController", "Create"), null).ShouldBeEmpty();

        // attributes: the type attributes come from the concrete controller and its bases
        string[] AttributeNames(ImmutableArray<AttributeData> attributes) => attributes.Select(a => a.AttributeClass.Name).ToArray();
        var open = AttributeNames(AspNetCoreSymbols.GetEffectiveAttributes(Action("Fixture.OpenController", "Create"), TypeOf(compilation, "Fixture.OpenController")));
        open.ShouldContain("AllowAnonymousAttribute");
        open.ShouldContain("AuthorizeAttribute");
        open.ShouldContain("HttpPostAttribute");

        var declaring = AttributeNames(AspNetCoreSymbols.GetEffectiveAttributes(Action("Fixture.OpenController", "Create")));
        declaring.ShouldContain("AuthorizeAttribute");
        declaring.ShouldNotContain("AllowAnonymousAttribute");

        AspNetCoreSymbols.GetEffectiveAttributes(null, null).ShouldBeEmpty();
        AspNetCoreSymbols.GetRouteTemplates(null, null).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- request bound types

    private static string[] BoundTypeNames(Compilation compilation) =>
        AspNetCoreSymbols.GetRequestBoundTypes(compilation, CancellationToken.None)
            .Select(t => t.ToDisplayString())
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

    [Test]
    public void AspNetCoreSymbols_GetRequestBoundTypes_FromBodyFromQueryFromFormComplexAndNestedProperties()
    {
        var compilation = Compile(@"
using System.Collections.Generic;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Fixture
{
    public class BodyDto
    {
        public string Name { get; set; }
        public AddressDto Address { get; set; }
        public List<LineDto> Lines { get; set; }
    }

    public class AddressDto { public GeoDto Geo { get; set; } }
    public class GeoDto { public CityDto City { get; set; } }
    public class CityDto { public DeepDto Deep { get; set; } }
    public class DeepDto { public string Value { get; set; } }
    public class LineDto { public int Quantity { get; set; } }

    public class QueryDto { public int Page { get; set; } }
    public class FormDto { public string Title { get; set; } }

    public class ComplexDto { public Envelope<PayloadDto> Wrapped { get; set; } }
    public class Envelope<T> { public T Payload { get; set; } }
    public class PayloadDto { public string Value { get; set; } }
    public struct RangeDto { public int From { get; set; } }

    public class OrdersController : ControllerBase
    {
        [HttpPost] public void Post([FromBody] BodyDto body) { }
        [HttpGet] public void Get([FromQuery] QueryDto query, int page) { }
        [HttpPost(""form"")] public void Form([FromForm] FormDto form, IFormFile file) { }
        [HttpPost(""implicit"")] public void Implicit(ComplexDto dto, RangeDto range, HttpContext context) { }
    }
}");

        // properties are followed three levels below the bound type: Address, Geo and City are stored, Deep is not
        BoundTypeNames(compilation).ShouldBe(new[]
        {
            "Fixture.AddressDto",
            "Fixture.BodyDto",
            "Fixture.CityDto",
            "Fixture.ComplexDto",
            "Fixture.Envelope<T>",
            "Fixture.FormDto",
            "Fixture.GeoDto",
            "Fixture.LineDto",
            "Fixture.PayloadDto",
            "Fixture.QueryDto",
            "Fixture.RangeDto",
        });
    }

    [Test]
    public void AspNetCoreSymbols_GetRequestBoundTypes_IgnoresTypesNotBoundByAnyAction()
    {
        var compilation = Compile(@"
using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Fixture
{
    public class UnusedDto { public OrphanChild Child { get; set; } }
    public class OrphanChild { }
    public class RouteDto { }
    public class HeaderDto { }
    public class ServiceType { }
    public class KeyedService { }
    public class NotAnActionDto { }
    public class StaticDto { }
    public class ProtectedDto { }
    public class ServiceMethodDto { }
    public class AbstractOnlyDto { }
    public class InternalDto { }
    public interface IShape { }
    public enum Kind { A, B }

    public class ItemsController : ControllerBase
    {
        [HttpGet] public void Bindings(
            [FromRoute] RouteDto route,
            [FromHeader] HeaderDto header,
            [FromServices] ServiceType service,
            [FromKeyedServices(""k"")] KeyedService keyed) { }

        [HttpGet(""framework"")] public void Framework(
            string text, int number, Guid id, DateTime when, Kind kind, IShape shape,
            CancellationToken cancellation, HttpContext context, IFormFile file, IFormFileCollection files,
            ILogger<ServiceType> logger, int[] numbers, List<string> names, Dictionary<string, int> map, IEnumerable<Guid> ids, int? maybe) { }

        [NonAction] public void Hidden(NotAnActionDto dto) { }
        public static void Static(StaticDto dto) { }
        protected void Protected(ProtectedDto dto) { }
        public void Generic<T>(T value) { }
    }

    public class PlainService
    {
        public void Handle(ServiceMethodDto dto) { }
    }

    internal class InternalController : ControllerBase
    {
        public void Handle(InternalDto dto) { }
    }

    public abstract class AbstractController : ControllerBase
    {
        public void Handle(AbstractOnlyDto dto) { }
    }
}");

        BoundTypeNames(compilation).ShouldBeEmpty();
    }

    [Test]
    public void AspNetCoreSymbols_GetRequestBoundTypes_LooksThroughCollectionsArraysAndNullable()
    {
        var compilation = Compile(@"
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.AspNetCore.Mvc;

namespace Fixture
{
    public class ListItem { }
    public class ArrayItem { }
    public class EnumerableItem { }
    public class DictionaryValue { }
    public class ImmutableItem { }
    public class ImplicitListItem { }
    public class PropertyItem { }
    public struct NullableItem { }
    public class Holder { public IReadOnlyList<PropertyItem> Items { get; set; } }

    public class ItemsController : ControllerBase
    {
        [HttpPost] public void Post(
            [FromBody] List<ListItem> list,
            [FromBody] ArrayItem[] array,
            [FromBody] IEnumerable<EnumerableItem> sequence,
            [FromBody] Dictionary<string, DictionaryValue> map,
            [FromBody] ImmutableArray<ImmutableItem> immutable,
            [FromQuery] NullableItem? maybe,
            [FromBody] int[] numbers,
            [FromBody] List<string> names) { }

        [HttpPost(""implicit"")] public void Implicit(List<ImplicitListItem> items, Holder holder) { }
    }
}");

        BoundTypeNames(compilation).ShouldBe(new[]
        {
            "Fixture.ArrayItem",
            "Fixture.DictionaryValue",
            "Fixture.EnumerableItem",
            "Fixture.Holder",
            "Fixture.ImmutableItem",
            "Fixture.ImplicitListItem",
            "Fixture.ListItem",
            "Fixture.NullableItem",
            "Fixture.PropertyItem",
        });
    }

    [Test]
    public void AspNetCoreSymbols_GetRequestBoundTypes_StoresGenericsAsOriginalDefinition()
    {
        var compilation = Compile(@"
using Microsoft.AspNetCore.Mvc;

namespace Fixture
{
    public class First { }
    public class Second { }
    public class Envelope<T> { public T Payload { get; set; } }

    public class ItemsController : ControllerBase
    {
        [HttpPost] public void One([FromBody] Envelope<First> envelope) { }
        [HttpPost(""two"")] public void Two([FromBody] Envelope<Second> envelope) { }
    }
}");

        var bound = AspNetCoreSymbols.GetRequestBoundTypes(compilation, CancellationToken.None);
        bound.Count.ShouldBe(3);
        bound.ShouldContain(TypeOf(compilation, "Fixture.Envelope`1"));
        bound.ShouldContain(TypeOf(compilation, "Fixture.First"));
        bound.ShouldContain(TypeOf(compilation, "Fixture.Second"));
        bound.All(t => SymbolEqualityComparer.Default.Equals(t, t.OriginalDefinition)).ShouldBeTrue();

        // the set compares symbols, so the open generic definition is found by its own symbol
        bound.Contains(TypeOf(compilation, "Fixture.Envelope`1").Construct(TypeOf(compilation, "Fixture.First"))).ShouldBeFalse();
    }

    [Test]
    public void AspNetCoreSymbols_GetRequestBoundTypes_FollowsPropertiesOfBaseClassesAndSurvivesCycles()
    {
        var compilation = Compile(@"
using Microsoft.AspNetCore.Mvc;

namespace Fixture
{
    public class FromBase { }
    public class HiddenType { }
    public class StaticType { }
    public class BaseDto { public FromBase Inherited { get; set; } private HiddenType Hidden { get; set; } }
    public class Derived : BaseDto { public static StaticType StaticProperty { get; set; } }

    public class CycleA { public CycleB B { get; set; } }
    public class CycleB { public CycleA A { get; set; } }

    // Chain3 is reached at depth 3 through Long, and at depth 1 through Direct: its Tail must still be followed
    public class Tail { }
    public class Chain3 { public Tail Tail { get; set; } }
    public class Chain2 { public Chain3 Next { get; set; } }
    public class Chain1 { public Chain2 Next { get; set; } }
    public class Root { public Chain1 Long { get; set; } public Chain3 Direct { get; set; } }

    public class ItemsController : ControllerBase
    {
        [HttpPost] public void One([FromBody] Derived dto) { }
        [HttpPost(""cycle"")] public void Two([FromBody] CycleA dto) { }
        [HttpPost(""root"")] public void Three([FromBody] Root dto) { }
    }
}");

        BoundTypeNames(compilation).ShouldBe(new[]
        {
            "Fixture.Chain1",
            "Fixture.Chain2",
            "Fixture.Chain3",
            "Fixture.CycleA",
            "Fixture.CycleB",
            "Fixture.Derived",
            "Fixture.FromBase",
            "Fixture.Root",
            "Fixture.Tail",
        });
    }

    [Test]
    public void AspNetCoreSymbols_GetRequestBoundTypes_FollowsInheritedActionsOfGenericBaseControllers()
    {
        var compilation = Compile(@"
using Microsoft.AspNetCore.Mvc;

namespace Fixture
{
    public class Order { public Line Line { get; set; } }
    public class Line { }
    public class Unused { }

    public abstract class CrudController<T> : ControllerBase
    {
        [HttpPost] public virtual void Create([FromBody] T item) { }
        [HttpPut] public virtual void Update(T item, [FromQuery] int id) { }
    }

    public class OrdersController : CrudController<Order>
    {
        public override void Update(Order item, int id) { }
    }
}");

        // the type argument is bound through the concrete controller; the open base itself contributes nothing
        BoundTypeNames(compilation).ShouldBe(new[] { "Fixture.Line", "Fixture.Order" });
    }

    [Test]
    public void AspNetCoreSymbols_GetRequestBoundTypes_IgnoresLookalikesOfFrameworkTypesDeclaredInUserCode()
    {
        var compilation = Compile(@"
using System;

namespace Fake
{
    // not the framework's attributes, controller base or HttpContext: they are declared in the analysed code
    [AttributeUsage(AttributeTargets.Parameter)] public class FromServicesAttribute : Attribute { }
    [AttributeUsage(AttributeTargets.Parameter)] public class FromBodyAttribute : Attribute { }
    public abstract class ControllerBase { }
}

namespace Microsoft.AspNetCore.Http
{
    public class LookalikeContext { }
}

namespace Fixture
{
    public class ServicesDto { }
    public class ContextDto { }
    public class NotControllerDto { }
    public interface ILookalikeBody { }
    public interface IRealBody { }

    public class ItemsController : Microsoft.AspNetCore.Mvc.ControllerBase
    {
        // a look-alike [FromServices] does not suppress binding, so the parameter is a complex type
        [Microsoft.AspNetCore.Mvc.HttpPost] public void One([Fake.FromServices] ServicesDto dto) { }

        // An interface is stored only when the framework's [FromBody] names it. The look-alike must not, and the same
        // parameter with the real attribute is the control that makes this assertion able to fail.
        [Microsoft.AspNetCore.Mvc.HttpPost(""lookalike"")] public void Lookalike([Fake.FromBody] ILookalikeBody body) { }
        [Microsoft.AspNetCore.Mvc.HttpPost(""real"")] public void Real([Microsoft.AspNetCore.Mvc.FromBody] IRealBody body) { }

        // a user type in a Microsoft namespace is the code's own type, not the framework's
        [Microsoft.AspNetCore.Mvc.HttpPost(""two"")] public void Two(Microsoft.AspNetCore.Http.LookalikeContext context) { }
    }

    public class Lookalike : Fake.ControllerBase
    {
        public void Handle(NotControllerDto dto) { }
    }
}");

        BoundTypeNames(compilation).ShouldBe(new[]
        {
            "Fixture.IRealBody",
            "Fixture.ServicesDto",
            "Microsoft.AspNetCore.Http.LookalikeContext",
        });
    }

    [Test]
    public void AspNetCoreSymbols_GetRequestBoundTypes_OnlyInspectsTheCompilationsOwnControllersAndHonoursCancellation()
    {
        var library = AspNetCoreStubs.Library("ControllerLibrary", @"
namespace Library
{
    public class LibraryDto { }
    public class LibraryController : Microsoft.AspNetCore.Mvc.ControllerBase
    {
        public void Handle([Microsoft.AspNetCore.Mvc.FromBody] LibraryDto dto) { }
    }
}", publicKey: null, references: AspNetCoreStubs.FrameworkReferences.Except(AspNetCoreStubs.BclReferences).ToArray());

        var compilation = Compile(@"
using Library;
using Microsoft.AspNetCore.Mvc;

namespace Fixture
{
    public class OwnDto { }
    public class OwnController : ControllerBase
    {
        public void Handle([FromBody] OwnDto dto, [FromBody] LibraryDto fromLibrary) { }
    }
}", library);

        // the library's controller is not part of this compilation; its DTO is bound here by the compilation's own controller
        BoundTypeNames(compilation).ShouldBe(new[] { "Fixture.OwnDto", "Library.LibraryDto" });

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Should.Throw<OperationCanceledException>(() => AspNetCoreSymbols.GetRequestBoundTypes(compilation, cancelled.Token));
        Should.Throw<ArgumentNullException>(() => AspNetCoreSymbols.GetRequestBoundTypes(null, CancellationToken.None));
    }

    // ---------------------------------------------------------------- review findings

    [Test]
    public void AspNetCoreSymbols_NonControllerOnABaseType_IsInheritedByEveryDerivedController()
    {
        var compilation = Compile("""
            using Microsoft.AspNetCore.Mvc;

            namespace Fixture
            {
                public class ConcreteBodyDto { }
                public class AbstractBodyDto { }

                [NonController]
                public class ConcreteHiddenBase : ControllerBase
                {
                    [HttpGet("base")] public string FromBase() => "x";
                }

                public class FromConcreteController : ConcreteHiddenBase
                {
                    [HttpPost("derived")] public void Own([FromBody] ConcreteBodyDto dto) { }
                }

                public class FarDescendantController : FromConcreteController { }

                [NonController]
                public abstract class AbstractHiddenBase : ControllerBase { }

                public class FromAbstractController : AbstractHiddenBase
                {
                    [HttpPost("derived")] public void Own([FromBody] AbstractBodyDto dto) { }
                }

                public class VisibleController : ControllerBase
                {
                    public string Index() => "x";
                }
            }
            """);

        foreach (var name in new[] { "ConcreteHiddenBase", "FromConcreteController", "FarDescendantController", "AbstractHiddenBase", "FromAbstractController" })
        {
            var type = TypeOf(compilation, "Fixture." + name);
            AspNetCoreSymbols.IsControllerType(type).ShouldBeFalse(name);
            AspNetCoreSymbols.GetActionMethods(type).ShouldBeEmpty(name);
        }

        AspNetCoreSymbols.IsActionMethod(MethodOf(compilation, "Fixture.FromConcreteController", "Own")).ShouldBeFalse();
        AspNetCoreSymbols.IsControllerType(TypeOf(compilation, "Fixture.VisibleController")).ShouldBeTrue();

        // the actions of the opted-out classes are not seen by the request binding walk either
        BoundTypeNames(compilation).ShouldBeEmpty();
    }

    [Test]
    public void AspNetCoreSymbols_StaticClass_IsNotAController()
    {
        var compilation = Compile("""
            using Microsoft.AspNetCore.Mvc;

            namespace Fixture
            {
                public class ParameterDto { }

                public static class StaticController
                {
                    public static string Index() => "x";
                }

                [ApiController]
                public static class StaticApi { }

                public class RealController : ControllerBase
                {
                    public string Index(ParameterDto dto) => "x";
                }
            }
            """);

        AspNetCoreSymbols.IsControllerType(TypeOf(compilation, "Fixture.StaticController")).ShouldBeFalse();
        AspNetCoreSymbols.IsControllerType(TypeOf(compilation, "Fixture.StaticApi")).ShouldBeFalse();
        AspNetCoreSymbols.GetActionMethods(TypeOf(compilation, "Fixture.StaticController")).ShouldBeEmpty();
        AspNetCoreSymbols.IsControllerType(TypeOf(compilation, "Fixture.RealController")).ShouldBeTrue();
    }

    [Test]
    public void AspNetCoreSymbols_GetActionMethods_KeepsABaseMethodHiddenWithNew_ButDropsOverriddenOnes()
    {
        var compilation = Compile("""
            using Microsoft.AspNetCore.Mvc;

            namespace Fixture
            {
                public abstract class HideBase : ControllerBase
                {
                    [HttpGet("hide/base")] public string M() => "b";
                }

                public class HideController : HideBase
                {
                    [HttpGet("hide/derived")] public new string M() => "d";
                }

                public abstract class VirtualBase : ControllerBase
                {
                    [HttpGet("v/ov")] public virtual string Ov() => "b";
                    [HttpGet("v/na")] public virtual string Na() => "b";
                }

                public class VirtualController : VirtualBase
                {
                    public override string Ov() => "d";
                    [NonAction] public override string Na() => "d";
                }
            }
            """);

        // `new` does not remove the base method: reflection, and so MVC, still sees both
        var hide = TypeOf(compilation, "Fixture.HideController");
        var hidden = AspNetCoreSymbols.GetActionMethods(hide);
        hidden.Select(m => m.ContainingType.Name).ShouldBe(new[] { "HideController", "HideBase" });
        hidden.Select(m => string.Join(",", AspNetCoreSymbols.GetRouteTemplates(m, hide))).ShouldBe(new[] { "hide/derived", "hide/base" });

        // an override replaces the method it overrides, and an overriding [NonAction] hides both
        var overrides = AspNetCoreSymbols.GetActionMethods(TypeOf(compilation, "Fixture.VirtualController"));
        Names(overrides).ShouldBe(new[] { "Ov" });
        overrides.Single().ContainingType.Name.ShouldBe("VirtualController");
    }

    [Test]
    public void AspNetCoreSymbols_EffectiveAttributes_AttributeUsageIsTakenFromTheNearestBaseAttributeClass()
    {
        var compilation = Compile("""
            using System;
            using Microsoft.AspNetCore.Mvc;

            namespace Fixture
            {
                [AttributeUsage(AttributeTargets.All, Inherited = false)]
                public class NotInheritedBaseAttribute : Attribute { }

                // no AttributeUsage of its own: reflection takes the one of NotInheritedBaseAttribute, so not inherited
                public class NoUsageDerivedAttribute : NotInheritedBaseAttribute { }
                public class NoUsageGrandchildAttribute : NoUsageDerivedAttribute { }

                // its own AttributeUsage wins over the base's
                [AttributeUsage(AttributeTargets.All, Inherited = true)]
                public class InheritedAgainAttribute : NotInheritedBaseAttribute { }

                [AttributeUsage(AttributeTargets.All)]
                public class InheritedBaseAttribute : Attribute { }
                public class InheritedDerivedAttribute : InheritedBaseAttribute { }

                public class NoUsageAnywhereBaseAttribute : Attribute { }
                public class NoUsageAnywhereDerivedAttribute : NoUsageAnywhereBaseAttribute { }

                [NoUsageDerived, NoUsageGrandchild, InheritedAgain, InheritedDerived, NoUsageAnywhereDerived]
                public abstract class BaseController : ControllerBase
                {
                    [NoUsageDerived, NoUsageGrandchild, InheritedAgain, InheritedDerived, NoUsageAnywhereDerived]
                    public virtual string Index() => "x";
                }

                public class ChildController : BaseController
                {
                    public override string Index() => "x";
                }
            }
            """);

        var names = AspNetCoreSymbols.GetEffectiveAttributes(MethodOf(compilation, "Fixture.ChildController", "Index"))
            .Select(a => a.AttributeClass.Name)
            .ToArray();

        // from the overridden method and from the base class
        names.ShouldNotContain("NoUsageDerivedAttribute");
        names.ShouldNotContain("NoUsageGrandchildAttribute");
        names.Count(n => n == "InheritedAgainAttribute").ShouldBe(2);
        names.Count(n => n == "InheritedDerivedAttribute").ShouldBe(2);
        names.Count(n => n == "NoUsageAnywhereDerivedAttribute").ShouldBe(2);
    }

    [Test]
    public void AspNetCoreSymbols_GetRequestBoundTypes_VisitsTypeArgumentsOfEveryFrameworkGeneric()
    {
        var compilation = Compile("""
            using System.Collections.Generic;
            using Microsoft.AspNetCore.JsonPatch;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.Logging;

            namespace Fixture
            {
                public class KvDto { }
                public class TupleDto { }
                public class PatchDto { }
                public class LoggerCategory { }

                public class ItemsController : ControllerBase
                {
                    [HttpPost("kv")] public void Kv(List<KeyValuePair<string, KvDto>> pairs) { }
                    [HttpPost("tuple")] public void Tuple((TupleDto, int) tuple) { }
                    [HttpPatch("patch")] public void Patch([FromBody] JsonPatchDocument<PatchDto> patch) { }
                    [HttpGet("logger")] public void Logger(ILogger<LoggerCategory> logger) { }
                }
            }
            """);

        // the framework generics themselves are never stored; ILogger<T> is a service, not data
        BoundTypeNames(compilation).ShouldBe(new[] { "Fixture.KvDto", "Fixture.PatchDto", "Fixture.TupleDto" });
    }

    [Test]
    public void AspNetCoreSymbols_GetRequestBoundTypes_FollowsTheElementTypesOfUserCollectionClasses()
    {
        var compilation = Compile("""
            using System.Collections.Generic;
            using Microsoft.AspNetCore.Mvc;

            namespace Fixture
            {
                public class BatchItem { public BatchChild Child { get; set; } }
                public class BatchChild { }
                public class MetaDto { }
                public class Batch : List<BatchItem> { public string Name { get; set; } public MetaDto Meta { get; set; } }

                public class Item { }
                public class PagedList<T> : List<T> { public int Page { get; set; } }

                public class MapValue { }
                public class Map : Dictionary<string, MapValue> { }

                public class ItemsController : ControllerBase
                {
                    [HttpPost("batch")] public void Post(Batch batch) { }
                    [HttpPost("paged")] public void Paged(PagedList<Item> items) { }
                    [HttpPost("map")] public void Map([FromBody] Map map) { }
                }
            }
            """);

        BoundTypeNames(compilation).ShouldBe(new[]
        {
            "Fixture.Batch",
            "Fixture.BatchChild",
            "Fixture.BatchItem",
            "Fixture.Item",
            "Fixture.Map",
            "Fixture.MapValue",
            "Fixture.PagedList<T>",
        });
    }

    [Test]
    public void AspNetCoreSymbols_GetRequestBoundTypes_OnlyRouteHeaderServicesAndKeyedServicesSuppressBinding()
    {
        var compilation = Compile("""
            using System;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Mvc.ModelBinding;
            using Microsoft.Extensions.DependencyInjection;

            namespace Fixture
            {
                public class RouteDto { }
                public class HeaderDto { }
                public class ServiceDto { }
                public class KeyedDto { }
                public class BinderDto { }
                public class BinderTypeDto { }
                public class CustomSourceDto { }

                public class CustomSourceAttribute : Attribute, IBindingSourceMetadata
                {
                    public BindingSource BindingSource => null;
                }

                public class ItemsController : ControllerBase
                {
                    [HttpGet("suppressed")] public void Suppressed(
                        [FromRoute] RouteDto route,
                        [FromHeader] HeaderDto header,
                        [FromServices] ServiceDto service,
                        [FromKeyedServices("k")] KeyedDto keyed) { }

                    [HttpPost("bound")] public void Bound(
                        [ModelBinder(Name = "x")] BinderDto named,
                        [ModelBinder(typeof(object))] BinderTypeDto typed,
                        [CustomSource] CustomSourceDto custom) { }
                }
            }
            """);

        BoundTypeNames(compilation).ShouldBe(new[] { "Fixture.BinderDto", "Fixture.BinderTypeDto", "Fixture.CustomSourceDto" });
    }

    [Test]
    public void AspNetCoreSymbols_GetRequestBoundTypes_ExplicitBodyStoresInterfacesAndImplicitBindingDoesNot()
    {
        var compilation = Compile("""
            using Microsoft.AspNetCore.Mvc;

            namespace Fixture
            {
                public class PayloadItem { }
                public interface IUserPayload { PayloadItem Item { get; } }
                public class ShapeItem { }
                public interface IImplicitShape { ShapeItem Item { get; } }

                public class ItemsController : ControllerBase
                {
                    [HttpPost] public void Post([FromBody] IUserPayload payload, IImplicitShape shape) { }
                }
            }
            """);

        BoundTypeNames(compilation).ShouldBe(new[] { "Fixture.IUserPayload", "Fixture.PayloadItem" });
    }

    private const string SimpleTypesDeclarations = """
        using System;
        using System.Collections.Generic;
        using System.ComponentModel;
        using Microsoft.AspNetCore.Mvc;

        namespace Fixture
        {
            public class ConvertibleInner { }
            public class ConvertibleConverter : TypeConverter { }

            [TypeConverter(typeof(ConvertibleConverter))]
            public class Convertible { public ConvertibleInner Inner { get; set; } }

            public class DerivedInner { }
            public class DerivedConvertible : Convertible { public DerivedInner Extra { get; set; } }

            public readonly struct ParsableId
            {
                public static bool TryParse(string text, out ParsableId result) { result = default; return true; }
            }

            public class CultureInner { }
            public class ParsableWithCulture
            {
                public CultureInner Inner { get; set; }
                public static bool TryParse(string text, IFormatProvider provider, out ParsableWithCulture result) { result = null; return true; }
            }

            public readonly struct InterfaceParsable : IParsable<InterfaceParsable>
            {
                public static InterfaceParsable Parse(string text, IFormatProvider provider) => default;
                static bool IParsable<InterfaceParsable>.TryParse(string text, IFormatProvider provider, out InterfaceParsable result) { result = default; return true; }
            }

            public class NotParsableInner { }
            public class NotParsable
            {
                public NotParsableInner Inner { get; set; }
                public bool TryParse(string text, out NotParsable result) { result = null; return true; }
                internal static bool TryParse(string text, int number, out NotParsable result) { result = null; return true; }
                public static bool TryParse(string text, out int result) { result = 0; return true; }
                public static bool TryParse(int number, out NotParsable result) { result = null; return true; }
                public static void TryParse(string text, string other, out NotParsable result) { result = null; }
            }

            public class Holder
            {
                public ParsableId Id { get; set; }
                public Convertible Converted { get; set; }
            }

            public class ArrayInner { }
            public readonly struct ParsableInArray
            {
                public ArrayInner Inner { get; }
                public static bool TryParse(string text, out ParsableInArray result) { result = default; return true; }
            }

            public class ListInner { }
            [TypeConverter(typeof(ConvertibleConverter))]
            public class ConvertibleInList { public ListInner Inner { get; set; } }

            public class DictionaryInner { }
            [TypeConverter(typeof(ConvertibleConverter))]
            public class ConvertibleInDictionary { public DictionaryInner Inner { get; set; } }

            public class PairInner { }
            [TypeConverter(typeof(ConvertibleConverter))]
            public class ConvertibleInPair { public PairInner Inner { get; set; } }

            public class NullableInner { }
            public readonly struct ParsableNullable
            {
                public NullableInner Inner { get; }
                public static bool TryParse(string text, out ParsableNullable result) { result = default; return true; }
            }

        """;

    private static CSharpCompilation CompileSimpleTypes(string controllers) => Compile(SimpleTypesDeclarations + controllers + "\n}");

    [Test]
    public void AspNetCoreSymbols_GetRequestBoundTypes_TypeConverterTryParseAndIParsableTypesAreSimple()
    {
        var compilation = CompileSimpleTypes("""
                public class ItemsController : ControllerBase
                {
                    [HttpGet("a")] public void A(
                        Convertible convertible, DerivedConvertible derived, ParsableId id, ParsableWithCulture culture,
                        InterfaceParsable parsable, List<ParsableId> ids, [FromQuery] Convertible query, [FromForm] ParsableId form) { }

                    [HttpGet("b")] public void B(NotParsable notParsable, Holder holder) { }
                }
            """);

        // not even their properties are followed; the look-alike TryParse shapes do not make a type simple, and a simple
        // property of a complex model is no more complex than a simple parameter
        BoundTypeNames(compilation).ShouldBe(new[] { "Fixture.Holder", "Fixture.NotParsable", "Fixture.NotParsableInner" });
    }

    [Test]
    public void AspNetCoreSymbols_GetRequestBoundTypes_SimpleTypesBoundByTheSerializerAreStillStored()
    {
        var compilation = CompileSimpleTypes("""
                public class ItemsController : ControllerBase
                {
                    [HttpPost("a")] public void A([FromBody] Convertible convertible, [FromBody] ParsableId id, [FromBody] InterfaceParsable parsable) { }
                    [HttpPost("b")] public void B([FromBody] ParsableWithCulture culture, [FromBody] Holder holder) { }
                }
            """);

        // the serializer reads the body and ignores type converters, so these are complex with their properties
        BoundTypeNames(compilation).ShouldBe(new[]
        {
            "Fixture.Convertible",
            "Fixture.ConvertibleInner",
            "Fixture.CultureInner",
            "Fixture.Holder",
            "Fixture.InterfaceParsable",
            "Fixture.ParsableId",
            "Fixture.ParsableWithCulture",
        });
    }

    [Test]
    public void AspNetCoreSymbols_GetRequestBoundTypes_ApiControllerInfersBodyForComplexParametersOnly()
    {
        var compilation = CompileSimpleTypes("""
                [ApiController]
                public class ItemsController : ControllerBase
                {
                    // a simple parameter is inferred [FromQuery], a complex one [FromBody]
                    [HttpGet("a")] public void A(Convertible convertible, ParsableId id, ParsableWithCulture culture) { }
                    [HttpPost("b")] public void B(Holder holder) { }
                }
            """);

        // below the complex Holder the serializer reads the properties, so its simple-looking properties are stored
        BoundTypeNames(compilation).ShouldBe(new[]
        {
            "Fixture.Convertible",
            "Fixture.ConvertibleInner",
            "Fixture.Holder",
            "Fixture.ParsableId",
        });
    }

    [Test]
    public void AspNetCoreSymbols_GetRequestBoundTypes_ApiControllerReadsCollectionsAndPairsOfSimpleTypesAsBody()
    {
        var compilation = CompileSimpleTypes("""
                [ApiController]
                public class ItemsController : ControllerBase
                {
                    // the parameter type itself decides: an array, a list, a dictionary or a pair is complex and read by
                    // the serializer, which fills the elements as objects; Nullable<T> is the one wrapper that stays simple
                    [HttpPost("a")] public void A(
                        ParsableInArray[] array,
                        List<ConvertibleInList> list,
                        Dictionary<string, ConvertibleInDictionary> map,
                        KeyValuePair<string, ConvertibleInPair> pair,
                        ParsableNullable? nullable) { }
                }
            """);

        BoundTypeNames(compilation).ShouldBe(new[]
        {
            "Fixture.ArrayInner",
            "Fixture.ConvertibleInDictionary",
            "Fixture.ConvertibleInList",
            "Fixture.ConvertibleInPair",
            "Fixture.DictionaryInner",
            "Fixture.ListInner",
            "Fixture.PairInner",
            "Fixture.ParsableInArray",
        });
    }

    [Test]
    public void AspNetCoreSymbols_GetRequestBoundTypes_ApiControllerOnABaseClassOrOnTheAssemblyInfersBody()
    {
        const string declarations = """
            using System;
            using System.ComponentModel;
            using Microsoft.AspNetCore.Mvc;

            namespace Fixture
            {
                public class ConvertedInner { }
                public class ConvertedConverter : TypeConverter { }
                [TypeConverter(typeof(ConvertedConverter))]
                public class Converted { public ConvertedInner Inner { get; set; } }
                public class Holder { public Converted C { get; set; } }
            """;

        string[] Bound(string source) => BoundTypeNames(Compile(declarations + source));

        // Converted is read by the serializer, so stored, only under an API controller
        var stored = new[] { "Fixture.Converted", "Fixture.ConvertedInner", "Fixture.Holder" };

        Bound("""
                public class ItemsController : ControllerBase
                {
                    [HttpPost] public void Post(Holder holder) { }
                }
            }
            """).ShouldBe(new[] { "Fixture.Holder" });

        Bound("""
                [ApiController]
                public abstract class ApiBase : ControllerBase { }

                public class ItemsController : ApiBase
                {
                    [HttpPost] public void Post(Holder holder) { }
                }
            }
            """).ShouldBe(stored);

        // an assembly level [ApiController] applies to every controller of the assembly
        BoundTypeNames(Compile(
            declarations.Replace("namespace Fixture", "[assembly: ApiController]\n\nnamespace Fixture") + """
                public class ItemsController : ControllerBase
                {
                    [HttpPost] public void Post(Holder holder) { }
                }
            }
            """)).ShouldBe(stored);
    }

    [Test]
    public void AspNetCoreSymbols_GetRequestBoundTypes_ATypeConverterAttributeDeclaredInUserCodeDoesNotMakeATypeSimple()
    {
        var compilation = Compile("""
            using System;
            using Microsoft.AspNetCore.Mvc;

            namespace System.ComponentModel
            {
                public class TypeConverterAttribute : Attribute
                {
                    public TypeConverterAttribute(Type type) { }
                }
            }

            namespace Fixture
            {
                [System.ComponentModel.TypeConverter(typeof(object))]
                public class LookalikeConvertible { }

                public class ItemsController : ControllerBase
                {
                    [HttpGet] public void Get(LookalikeConvertible value) { }
                }
            }
            """);

        BoundTypeNames(compilation).ShouldBe(new[] { "Fixture.LookalikeConvertible" });
    }
}
