using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Agoda.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using NUnit.Framework;
using Shouldly;

namespace Agoda.Analyzers.Test.Helpers
{
    [TestFixture]
    internal class RuleOptionsTests
    {
        private static readonly SyntaxTree Tree = CSharpSyntaxTree.ParseText("class C { }");

        private static AnalyzerOptions OptionsWith(params string[] keyValuePairs)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < keyValuePairs.Length; i += 2)
                values[keyValuePairs[i]] = keyValuePairs[i + 1];

            return new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty, new FakeOptionsProvider(values));
        }

        // ---------------------------------------------------------------- keys and defaults of the contract

        [Test]
        public void RuleOptions_MissingKey_ReturnsContractDefault()
        {
            var options = OptionsWith();

            RuleOptions.GetList(options, Tree, RuleOptions.Keys.Ag0056AnonymousRouteAllowList, RuleOptions.Defaults.Ag0056AnonymousRouteAllowList)
                .ShouldBe(new[] { "health", "healthz", "ready", "readiness", "live", "liveness", "ping", "version" });
            RuleOptions.GetList(options, Tree, RuleOptions.Keys.Ag0057SensitiveNameParts, RuleOptions.Defaults.Ag0057SensitiveNameParts)
                .ShouldBe(new[] { "token", "password", "secret", "apikey", "connectionstring", "cookie", "authorization" });
            RuleOptions.GetList(options, Tree, RuleOptions.Keys.Ag0057SafeProjectionMethods, RuleOptions.Defaults.Ag0057SafeProjectionMethods)
                .ShouldBeEmpty();
            RuleOptions.GetBool(options, Tree, RuleOptions.Keys.Ag0059AllowPublicSwagger, RuleOptions.Defaults.Ag0059AllowPublicSwagger)
                .ShouldBeFalse();
            RuleOptions.GetBool(options, Tree, RuleOptions.Keys.Ag0062HeadersSetAtIngress, RuleOptions.Defaults.Ag0062HeadersSetAtIngress)
                .ShouldBeFalse();
            RuleOptions.GetList(options, Tree, RuleOptions.Keys.Ag0064MaxSpanAttributeNames, RuleOptions.Defaults.Ag0064MaxSpanAttributeNames)
                .ShouldBe(new[] { "MaxDateSpan" });
            RuleOptions.GetList(options, Tree, RuleOptions.Keys.Ag0065TrustedProxyHelpers, RuleOptions.Defaults.Ag0065TrustedProxyHelpers)
                .ShouldBeEmpty();
            RuleOptions.GetList(options, Tree, RuleOptions.Keys.Ag0066SecretNameParts, RuleOptions.Defaults.Ag0066SecretNameParts)
                .ShouldBe(new[] { "hash", "mac", "signature", "token", "secret", "apikey" });
        }

        [Test]
        public void RuleOptions_ParsesListsAndDefaults()
        {
            // keys: the exact .editorconfig names of the contract
            RuleOptions.Keys.Ag0056AnonymousRouteAllowList.ShouldBe("ag0056.anonymous_route_allow_list");
            RuleOptions.Keys.Ag0057SensitiveNameParts.ShouldBe("ag0057.sensitive_name_parts");
            RuleOptions.Keys.Ag0057SafeProjectionMethods.ShouldBe("ag0057.safe_projection_methods");
            RuleOptions.Keys.Ag0059AllowPublicSwagger.ShouldBe("ag0059.allow_public_swagger");
            RuleOptions.Keys.Ag0062HeadersSetAtIngress.ShouldBe("ag0062.headers_set_at_ingress");
            RuleOptions.Keys.Ag0064MaxSpanAttributeNames.ShouldBe("ag0064.max_span_attribute_names");
            RuleOptions.Keys.Ag0065TrustedProxyHelpers.ShouldBe("ag0065.trusted_proxy_helpers");
            RuleOptions.Keys.Ag0066SecretNameParts.ShouldBe("ag0066.secret_name_parts");

            // defaults: the exact contract values, in their .editorconfig form
            RuleOptions.Defaults.Ag0056AnonymousRouteAllowList.ShouldBe("health,healthz,ready,readiness,live,liveness,ping,version");
            RuleOptions.Defaults.Ag0057SensitiveNameParts.ShouldBe("token,password,secret,apikey,connectionstring,cookie,authorization");
            RuleOptions.Defaults.Ag0057SafeProjectionMethods.ShouldBe(string.Empty);
            RuleOptions.Defaults.Ag0059AllowPublicSwagger.ShouldBeFalse();
            RuleOptions.Defaults.Ag0062HeadersSetAtIngress.ShouldBeFalse();
            RuleOptions.Defaults.Ag0064MaxSpanAttributeNames.ShouldBe("MaxDateSpan");
            RuleOptions.Defaults.Ag0065TrustedProxyHelpers.ShouldBe(string.Empty);
            RuleOptions.Defaults.Ag0066SecretNameParts.ShouldBe("hash,mac,signature,token,secret,apikey");

            // every default parses
            RuleOptions.ParseList(RuleOptions.Defaults.Ag0056AnonymousRouteAllowList).Length.ShouldBe(8);
            RuleOptions.ParseList(RuleOptions.Defaults.Ag0057SensitiveNameParts).Length.ShouldBe(7);
            RuleOptions.ParseList(RuleOptions.Defaults.Ag0057SafeProjectionMethods).ShouldBeEmpty();
            RuleOptions.ParseList(RuleOptions.Defaults.Ag0064MaxSpanAttributeNames).Length.ShouldBe(1);
            RuleOptions.ParseList(RuleOptions.Defaults.Ag0065TrustedProxyHelpers).ShouldBeEmpty();
            RuleOptions.ParseList(RuleOptions.Defaults.Ag0066SecretNameParts).Length.ShouldBe(6);

            // set keys: lists with whitespace and repeated entries, bools in any case
            var options = OptionsWith(
                RuleOptions.Keys.Ag0056AnonymousRouteAllowList, " status , health,status ,metrics",
                RuleOptions.Keys.Ag0057SensitiveNameParts, "pin",
                RuleOptions.Keys.Ag0057SafeProjectionMethods, "Mask,Redact",
                RuleOptions.Keys.Ag0059AllowPublicSwagger, "True",
                RuleOptions.Keys.Ag0062HeadersSetAtIngress, "TRUE",
                RuleOptions.Keys.Ag0064MaxSpanAttributeNames, "MaxDateSpan,MaxRange",
                RuleOptions.Keys.Ag0065TrustedProxyHelpers, "My.Proxy.GetClientIp",
                RuleOptions.Keys.Ag0066SecretNameParts, "key");

            RuleOptions.GetList(options, Tree, RuleOptions.Keys.Ag0056AnonymousRouteAllowList, RuleOptions.Defaults.Ag0056AnonymousRouteAllowList)
                .ShouldBe(new[] { "status", "health", "metrics" });
            RuleOptions.GetList(options, Tree, RuleOptions.Keys.Ag0057SensitiveNameParts, RuleOptions.Defaults.Ag0057SensitiveNameParts)
                .ShouldBe(new[] { "pin" });
            RuleOptions.GetList(options, Tree, RuleOptions.Keys.Ag0057SafeProjectionMethods, RuleOptions.Defaults.Ag0057SafeProjectionMethods)
                .ShouldBe(new[] { "Mask", "Redact" });
            RuleOptions.GetBool(options, Tree, RuleOptions.Keys.Ag0059AllowPublicSwagger, RuleOptions.Defaults.Ag0059AllowPublicSwagger)
                .ShouldBeTrue();
            RuleOptions.GetBool(options, Tree, RuleOptions.Keys.Ag0062HeadersSetAtIngress, RuleOptions.Defaults.Ag0062HeadersSetAtIngress)
                .ShouldBeTrue();
            RuleOptions.GetList(options, Tree, RuleOptions.Keys.Ag0064MaxSpanAttributeNames, RuleOptions.Defaults.Ag0064MaxSpanAttributeNames)
                .ShouldBe(new[] { "MaxDateSpan", "MaxRange" });
            RuleOptions.GetList(options, Tree, RuleOptions.Keys.Ag0065TrustedProxyHelpers, RuleOptions.Defaults.Ag0065TrustedProxyHelpers)
                .ShouldBe(new[] { "My.Proxy.GetClientIp" });
            RuleOptions.GetList(options, Tree, RuleOptions.Keys.Ag0066SecretNameParts, RuleOptions.Defaults.Ag0066SecretNameParts)
                .ShouldBe(new[] { "key" });
        }

        [Test]
        public void RuleOptions_KeySetToNothing_IsAnEmptyListNotTheDefault()
        {
            var options = OptionsWith(
                RuleOptions.Keys.Ag0056AnonymousRouteAllowList, string.Empty,
                RuleOptions.Keys.Ag0066SecretNameParts, "   ");

            RuleOptions.GetList(options, Tree, RuleOptions.Keys.Ag0056AnonymousRouteAllowList, RuleOptions.Defaults.Ag0056AnonymousRouteAllowList)
                .ShouldBeEmpty();
            RuleOptions.GetList(options, Tree, RuleOptions.Keys.Ag0066SecretNameParts, RuleOptions.Defaults.Ag0066SecretNameParts)
                .ShouldBeEmpty();
        }

        [Test]
        public void RuleOptions_Unset_RevertsToTheDefault()
        {
            var options = OptionsWith(
                RuleOptions.Keys.Ag0056AnonymousRouteAllowList, "UNSET",
                RuleOptions.Keys.Ag0059AllowPublicSwagger, "Unset");

            RuleOptions.Get(options, Tree, RuleOptions.Keys.Ag0059AllowPublicSwagger).ShouldBeNull();
            RuleOptions.GetList(options, Tree, RuleOptions.Keys.Ag0056AnonymousRouteAllowList, RuleOptions.Defaults.Ag0056AnonymousRouteAllowList)
                .ShouldBe(new[] { "health", "healthz", "ready", "readiness", "live", "liveness", "ping", "version" });
            RuleOptions.GetBool(options, Tree, RuleOptions.Keys.Ag0059AllowPublicSwagger, true).ShouldBeTrue();
            RuleOptions.TryGetBool(options, Tree, RuleOptions.Keys.Ag0059AllowPublicSwagger, false, out var value, out var error).ShouldBeTrue();
            value.ShouldBeFalse();
            error.ShouldBeNull();
        }

        // ---------------------------------------------------------------- malformed values fail loudly

        [TestCase("yes")]
        [TestCase("1")]
        [TestCase("tru")]
        [TestCase("true,false")]
        public void RuleOptions_GetBool_MalformedValueThrowsAndNamesKeyAndValue(string value)
        {
            var options = OptionsWith(RuleOptions.Keys.Ag0059AllowPublicSwagger, value);

            var exception = Should.Throw<FormatException>(
                () => RuleOptions.GetBool(options, Tree, RuleOptions.Keys.Ag0059AllowPublicSwagger, RuleOptions.Defaults.Ag0059AllowPublicSwagger));
            exception.Message.ShouldContain(RuleOptions.Keys.Ag0059AllowPublicSwagger);
            exception.Message.ShouldContain(value);
        }

        [Test]
        public void RuleOptions_GetList_MalformedValueThrowsAndNamesTheKey()
        {
            var options = OptionsWith(RuleOptions.Keys.Ag0056AnonymousRouteAllowList, "health,,ping");

            var exception = Should.Throw<FormatException>(
                () => RuleOptions.GetList(options, Tree, RuleOptions.Keys.Ag0056AnonymousRouteAllowList, RuleOptions.Defaults.Ag0056AnonymousRouteAllowList));
            exception.Message.ShouldContain(RuleOptions.Keys.Ag0056AnonymousRouteAllowList);
            exception.Message.ShouldContain("empty entry");
        }

        [Test]
        public void RuleOptions_GetMap_MalformedValueThrowsAndNamesTheKey()
        {
            var options = OptionsWith("ag0099.map", "a:b,c");

            var exception = Should.Throw<FormatException>(() => RuleOptions.GetMap(options, Tree, "ag0099.map", string.Empty));
            exception.Message.ShouldContain("ag0099.map");
        }

        [Test]
        public void RuleOptions_GetMap_MissingKeyReturnsTheDefaultMap()
        {
            var map = RuleOptions.GetMap(OptionsWith(), Tree, "ag0099.map", "a:b,C:d");

            map.Count.ShouldBe(2);
            map["a"].ShouldBe("b");
            map["c"].ShouldBe("d");
        }

        [Test]
        public void RuleOptions_TryGetBool_MalformedValueReportsErrorAndKeepsTheDefault()
        {
            var options = OptionsWith(RuleOptions.Keys.Ag0062HeadersSetAtIngress, "yes");

            RuleOptions.TryGetBool(options, Tree, RuleOptions.Keys.Ag0062HeadersSetAtIngress, false, out var value, out var error).ShouldBeFalse();
            value.ShouldBeFalse();
            error.ShouldContain(RuleOptions.Keys.Ag0062HeadersSetAtIngress);
            error.ShouldContain("yes");
        }

        [Test]
        public void RuleOptions_TryGetList_MalformedValueReportsErrorAndReturnsTheDefaultList()
        {
            var options = OptionsWith(RuleOptions.Keys.Ag0064MaxSpanAttributeNames, "A,,B");

            RuleOptions.TryGetList(options, Tree, RuleOptions.Keys.Ag0064MaxSpanAttributeNames, RuleOptions.Defaults.Ag0064MaxSpanAttributeNames, out var value, out var error).ShouldBeFalse();
            value.ShouldBe(new[] { "MaxDateSpan" });
            error.ShouldContain(RuleOptions.Keys.Ag0064MaxSpanAttributeNames);

            RuleOptions.TryGetList(OptionsWith(), Tree, RuleOptions.Keys.Ag0064MaxSpanAttributeNames, RuleOptions.Defaults.Ag0064MaxSpanAttributeNames, out value, out error).ShouldBeTrue();
            value.ShouldBe(new[] { "MaxDateSpan" });
            error.ShouldBeNull();
        }

        [Test]
        public void RuleOptions_TryGetMap_MalformedValueReportsErrorAndReturnsTheDefaultMap()
        {
            var options = OptionsWith("ag0099.map", "a:b,,c:d");

            RuleOptions.TryGetMap(options, Tree, "ag0099.map", "x:y", out var value, out var error).ShouldBeFalse();
            value.Count.ShouldBe(1);
            value["x"].ShouldBe("y");
            error.ShouldContain("ag0099.map");
        }

        // ---------------------------------------------------------------- the parsers

        [Test]
        public void RuleOptions_ParseList_TrimsAndKeepsRepeatedEntriesOnce()
        {
            RuleOptions.ParseList("a,b,c").ShouldBe(new[] { "a", "b", "c" });
            RuleOptions.ParseList("  a , b ,c  ").ShouldBe(new[] { "a", "b", "c" });
            RuleOptions.ParseList("a,b,a,B").ShouldBe(new[] { "a", "b", "B" });
            RuleOptions.ParseList("single").ShouldBe(new[] { "single" });
            RuleOptions.ParseList(string.Empty).ShouldBeEmpty();
            RuleOptions.ParseList("   ").ShouldBeEmpty();
            RuleOptions.ParseList(null).ShouldBeEmpty();
        }

        [TestCase("a,,b")]
        [TestCase("a,b,")]
        [TestCase(",a,b")]
        [TestCase("a, ,b")]
        [TestCase(",,")]
        [TestCase(",")]
        public void RuleOptions_ParseList_EmptyEntryInANonBlankValueThrowsAndNamesTheOption(string value)
        {
            var exception = Should.Throw<FormatException>(() => RuleOptions.ParseList(value, RuleOptions.Keys.Ag0057SensitiveNameParts));
            exception.Message.ShouldContain(RuleOptions.Keys.Ag0057SensitiveNameParts);
            exception.Message.ShouldContain("empty entry");
        }

        [Test]
        public void RuleOptions_ParseMap_SplitsAtTheFirstColonAndIgnoresKeyCase()
        {
            var map = RuleOptions.ParseMap(" name : First , other:Second:Part ");

            map.Count.ShouldBe(2);
            map["name"].ShouldBe("First");
            map["NAME"].ShouldBe("First");
            map["other"].ShouldBe("Second:Part");

            RuleOptions.ParseMap(string.Empty).ShouldBeEmpty();
            RuleOptions.ParseMap("  ").ShouldBeEmpty();
            RuleOptions.ParseMap(null).ShouldBeEmpty();
        }

        [TestCase("a:b,,c:d")]
        [TestCase("a:b,")]
        [TestCase(",a:b")]
        [TestCase(",,")]
        [TestCase("name")]
        [TestCase("name:")]
        [TestCase(":value")]
        [TestCase("a:b,c")]
        [TestCase("a:b,A:c")]
        public void RuleOptions_ParseMap_MalformedValueThrowsAndNamesTheOption(string value)
        {
            var exception = Should.Throw<FormatException>(() => RuleOptions.ParseMap(value, "ag0099.map"));
            exception.Message.ShouldContain("ag0099.map");
        }

        // ---------------------------------------------------------------- argument checks

        [Test]
        public void RuleOptions_Get_NullArgumentsThrow()
        {
            var options = OptionsWith();

            Should.Throw<ArgumentNullException>(() => RuleOptions.Get(null, Tree, "k"));
            Should.Throw<ArgumentNullException>(() => RuleOptions.Get(options, null, "k"));
            Should.Throw<ArgumentNullException>(() => RuleOptions.Get(options, Tree, null));
        }

        [Test]
        public void RuleOptions_Get_TrimsTheValue()
        {
            var options = OptionsWith("ag0099.key", "  value  ");

            RuleOptions.Get(options, Tree, "ag0099.key").ShouldBe("value");
        }

        /// <summary>Options provider backed by a fixed set of key/value pairs, for tests that do not run an analyzer.</summary>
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
    }
}
