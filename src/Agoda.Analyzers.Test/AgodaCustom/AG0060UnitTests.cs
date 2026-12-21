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
using Shouldly;

namespace Agoda.Analyzers.Test.AgodaCustom
{
    // AG0060 flags AddSwaggerGen whose options never call AddSecurityDefinition, when the compilation registers JWT bearer
    // authentication. Swashbuckle and ASP.NET Core are not referenced by the test project, so the fixtures compile against
    // stub assemblies: the authentication stubs carry the Microsoft public key token, the Swashbuckle stub is unsigned.
    // A fixture marks the line that must be reported with a trailing "// flagged" comment; any other line must not be.
    //
    // Axis                   | Cases                                              | Tests
    // -----------------------+----------------------------------------------------+---------------------------------------
    // Acceptance             | flagged / definition / no bearer                   | the three AG0060_* acceptance tests
    // Callback               | omitted, null, default, cast null                  | OmittedCallback, NullCallback, ...
    //                        | lambda, anonymous method, method group, variable   | AnonymousMethod, MethodGroup, DelegateVariable
    //                        | static call form                                   | StaticCallForm
    // Definition reaches     | direct, alias, SecuritySchemes                     | AliasOfOptions, SecuritySchemes
    //                        | helper, extension, local function, nested, cycle   | Helper*, ExtensionHelper, LocalFunction
    //                        | unrelated instance, stored, returned               | UnrelatedOptions*, StoredOptions, ReturnedOptions
    //                        | referenced assembly, requirement only, ApiKey only | ReferencedAssemblyHelper, SecurityRequirementOnly
    //                        | SecuritySchemes add / indexer vs read, Clear      | SecuritySchemes*
    // Defined elsewhere      | ConfigureSwaggerGen, Configure<T>, IConfigure*     | ConfigureSwaggerGen*, ConfigureOptions*, *Configurator*
    // Bearer registration    | AddJwtBearer, scheme constant, option properties   | Bearer*, AddAuthentication*
    //                        | look-alike types, unrelated options instance       | LookAlike*, UnrelatedAuthenticationOptions
    // Compilation            | other file, generated code, no Swashbuckle         | BearerInOtherFile, GeneratedCode, NoSwashbuckle
    // Regression             | bearer definition and requirement; API key only    | Issue_*
    [TestFixture]
    internal class AG0060UnitTests
    {
        private const string BearerRegistration = "        services.AddAuthentication().AddJwtBearer();";
        private const string DefinitionCall = "c.AddSecurityDefinition(\"Bearer\", new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = \"bearer\" });";

        // ---------------------------------------------------------------- acceptance

        [Test]
        public async Task AG0060_SwaggerGenWithoutSecurityDefinitionWithBearer_Flagged()
        {
            await Verify(Fixture(@"
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o => { o.Authority = ""https://issuer.example""; });
        services.AddSwaggerGen(c => c.CustomSchemaIds(t => t.Name)); // flagged"));
        }

        [Test]
        public async Task AG0060_SwaggerGenWithSecurityDefinition_NotFlagged()
        {
            await Verify(Fixture($@"
{BearerRegistration}
        services.AddSwaggerGen(c =>
        {{
            {DefinitionCall}
            c.AddSecurityRequirement(new OpenApiSecurityRequirement());
        }});"));
        }

        [Test]
        public async Task AG0060_NoBearerRegistered_NotFlagged()
        {
            await Verify(Fixture(@"
        services.AddAuthentication(""Cookies"");
        services.AddSwaggerGen(c => c.CustomSchemaIds(t => t.Name));"));
        }

        // ---------------------------------------------------------------- the callback

        [Test]
        public async Task AG0060_OmittedCallback_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(); // flagged"));

        [Test]
        public async Task AG0060_NullCallback_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(null); // flagged"));

        [Test]
        public async Task AG0060_DefaultLiteralCallback_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(default); // flagged"));

        [Test]
        public async Task AG0060_TypedDefaultCallback_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(default(Action<SwaggerGenOptions>)); // flagged"));

        [Test]
        public async Task AG0060_CastNullCallback_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen((Action<SwaggerGenOptions>)null); // flagged"));

        [Test]
        public async Task AG0060_EmptyLambda_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { }); // flagged"));

        [Test]
        public async Task AG0060_AnonymousMethodWithoutDefinition_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(delegate (SwaggerGenOptions c) { c.CustomSchemaIds(t => t.Name); }); // flagged"));

        [Test]
        public async Task AG0060_AnonymousMethodWithDefinition_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + $"\n        services.AddSwaggerGen(delegate (SwaggerGenOptions c) {{ {DefinitionCall} }});"));

        [Test]
        public async Task AG0060_MethodGroupWithDefinition_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(AddBearer);", Helpers));

        [Test]
        public async Task AG0060_MethodGroupWithoutDefinition_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(Noop); // flagged", Helpers));

        [Test]
        public async Task AG0060_DelegateVariable_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + "\n        Action<SwaggerGenOptions> setup = c => { };\n        services.AddSwaggerGen(setup);"));

        [Test]
        public async Task AG0060_StaticCallFormWithoutDefinition_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        SwaggerGenServiceCollectionExtensions.AddSwaggerGen(services, c => { }); // flagged"));

        [Test]
        public async Task AG0060_StaticCallFormWithDefinition_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + "\n        SwaggerGenServiceCollectionExtensions.AddSwaggerGen(services, c => SwaggerGenOptionsExtensions.AddSecurityDefinition(c, \"Bearer\", new OpenApiSecurityScheme()));"));

        [Test]
        public async Task AG0060_TwoCalls_OnlyTheOneWithoutDefinitionIsFlagged() =>
            await Verify(Fixture(BearerRegistration + $"\n        services.AddSwaggerGen(c => {{ {DefinitionCall} }});\n        services.AddSwaggerGen(c => {{ }}); // flagged"));

        // ---------------------------------------------------------------- where the definition is added

        [Test]
        public async Task AG0060_DefinitionInHelperMethod_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { AddBearer(c); });", Helpers));

        [Test]
        public async Task AG0060_HelperWithoutDefinition_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { Noop(c); }); // flagged", Helpers));

        [Test]
        public async Task AG0060_DefinitionTwoHelpersDeep_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => Outer(c));", Helpers));

        [Test]
        public async Task AG0060_HelperChainWithoutDefinition_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => OuterNoop(c)); // flagged", Helpers));

        [Test]
        public async Task AG0060_HelpersCallingEachOther_TerminateAndAreFlagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => Ping(c)); // flagged", Helpers));

        [Test]
        public async Task AG0060_HelperChainDeeperThanTheLimit_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => Level1(c));", Helpers));

        [Test]
        public async Task AG0060_DefinitionInExtensionMethodHelper_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => c.AddBearerScheme());", types: HelperExtensions));

        [Test]
        public async Task AG0060_ExtensionMethodHelperWithoutDefinition_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => c.AddNothing()); // flagged", types: HelperExtensions));

        [Test]
        public async Task AG0060_DefinitionInLocalFunction_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + @"
        services.AddSwaggerGen(c =>
        {
            void Add(SwaggerGenOptions options) { options.AddSecurityDefinition(""Bearer"", new OpenApiSecurityScheme()); }
            Add(c);
        });"));

        [Test]
        public async Task AG0060_LocalFunctionWithoutDefinition_Flagged() =>
            await Verify(Fixture(BearerRegistration + @"
        services.AddSwaggerGen(c => // flagged
        {
            void Add(SwaggerGenOptions options) { options.CustomSchemaIds(t => t.Name); }
            Add(c);
        });"));

        [Test]
        public async Task AG0060_DefinitionThroughLocalAlias_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { var options = c; options.AddSecurityDefinition(\"Bearer\", new OpenApiSecurityScheme()); });"));

        [Test]
        public async Task AG0060_DefinitionOnUnrelatedOptionsInstance_Flagged() =>
            await Verify(Fixture(BearerRegistration + @"
        services.AddSwaggerGen(c => // flagged
        {
            var other = new SwaggerGenOptions();
            other.AddSecurityDefinition(""Bearer"", new OpenApiSecurityScheme());
        });"));

        [Test]
        public async Task AG0060_HelperGivenUnrelatedOptions_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { AddBearer(new SwaggerGenOptions()); }); // flagged", Helpers));

        [Test]
        public async Task AG0060_OptionsStoredInField_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { Stored = c; });", "    static SwaggerGenOptions Stored;"));

        [Test]
        public async Task AG0060_OptionsReturnedByHelper_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => Pass(c));", Helpers));

        [Test]
        public async Task AG0060_OptionsPassedThroughDelegateVariable_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + "\n        Action<SwaggerGenOptions> add = o => { };\n        services.AddSwaggerGen(c => add(c));"));

        [Test]
        public async Task AG0060_SecuritySchemesIndexerAssigned_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { c.SwaggerGeneratorOptions.SecuritySchemes[\"Bearer\"] = new OpenApiSecurityScheme(); });"));

        [Test]
        public async Task AG0060_SecuritySchemesAdded_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { c.SwaggerGeneratorOptions.SecuritySchemes.Add(\"Bearer\", new OpenApiSecurityScheme()); });"));

        [Test]
        public async Task AG0060_SecuritySchemesAddedThroughHelper_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => AddScheme(c));", "    static void AddScheme(SwaggerGenOptions o) { o.SwaggerGeneratorOptions.SecuritySchemes.Add(\"Bearer\", new OpenApiSecurityScheme()); }"));

        [Test]
        public async Task AG0060_SecuritySchemesRead_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { var count = c.SwaggerGeneratorOptions.SecuritySchemes.Count; }); // flagged"));

        [Test]
        public async Task AG0060_SecuritySchemesCleared_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { c.SwaggerGeneratorOptions.SecuritySchemes.Clear(); }); // flagged"));

        [Test]
        public async Task AG0060_SecurityDefinitionThenClear_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { c.AddSecurityDefinition(\"Bearer\", new OpenApiSecurityScheme()); c.SwaggerGeneratorOptions.SecuritySchemes.Clear(); }); // flagged"));

        [Test]
        public async Task AG0060_ClearThenSecurityDefinition_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { c.SwaggerGeneratorOptions.SecuritySchemes.Clear(); c.AddSecurityDefinition(\"Bearer\", new OpenApiSecurityScheme()); });"));

        [Test]
        public async Task AG0060_SecuritySchemesOfUnrelatedOptions_Flagged() =>
            await Verify(Fixture(BearerRegistration + @"
        services.AddSwaggerGen(c => // flagged
        {
            var other = new SwaggerGenOptions();
            other.SwaggerGeneratorOptions.SecuritySchemes.Add(""Bearer"", new OpenApiSecurityScheme());
            other.SwaggerGeneratorOptions.SecuritySchemes[""Bearer""] = new OpenApiSecurityScheme();
        });"));

        [Test]
        public async Task AG0060_OptionsPassedAsTwoParameters_ChecksEachParameter() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => Pair(c, c));", "    static void Pair(SwaggerGenOptions first, SwaggerGenOptions second) { second.AddSecurityDefinition(\"Bearer\", new OpenApiSecurityScheme()); }"));

        [Test]
        public async Task AG0060_NamedOptionsConfiguration_DoesNotSilence_Flagged() =>
            await Verify(Fixture(BearerRegistration + $"\n        services.AddSwaggerGen(); // flagged\n        services.Configure<SwaggerGenOptions>(\"other\", c => {{ {DefinitionCall} }});"));

        [Test]
        public async Task AG0060_HelperFromReferencedAssembly_DoesNotCountAsDefinition()
        {
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { c.EnableAnnotations(); c.AddCorporateDefaults(); }); // flagged"));
        }

        [Test]
        public async Task AG0060_SecurityRequirementWithoutDefinition_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { c.AddSecurityRequirement(new OpenApiSecurityRequirement()); }); // flagged"));

        // ---------------------------------------------------------------- a definition configured outside AddSwaggerGen

        [Test]
        public async Task AG0060_ConfigureSwaggerGenWithDefinition_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + $"\n        services.AddSwaggerGen(c => {{ }});\n        services.ConfigureSwaggerGen(c => {{ {DefinitionCall} }});"));

        [Test]
        public async Task AG0060_ConfigureSwaggerGenWithoutDefinition_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { }); // flagged\n        services.ConfigureSwaggerGen(c => c.CustomSchemaIds(t => t.Name));"));

        [Test]
        public async Task AG0060_ConfigureOptionsOfSwaggerGenWithDefinition_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + $"\n        services.AddSwaggerGen();\n        services.Configure<SwaggerGenOptions>(c => {{ {DefinitionCall} }});"));

        [Test]
        public async Task AG0060_PostConfigureOptionsOfSwaggerGenWithDefinition_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + $"\n        services.AddSwaggerGen();\n        services.PostConfigure<SwaggerGenOptions>(c => {{ {DefinitionCall} }});"));

        [Test]
        public async Task AG0060_ConfigureOfOtherOptions_DoesNotSilence_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        Action<OtherOptions> other = o => { };\n        services.AddSwaggerGen(); // flagged\n        services.Configure<OtherOptions>(other);\n        services.Configure<OtherOptions>(o => { });", types: "public class OtherOptions { }"));

        [TestCase("\"\"")]
        [TestCase("Options.DefaultName")]
        [TestCase("(string)null")]
        public async Task AG0060_ConfigureForDefaultOptionsName_NotFlagged(string name) =>
            await Verify(Fixture(BearerRegistration + $"\n        services.AddSwaggerGen();\n        services.Configure<SwaggerGenOptions>({name}, c => {{ {DefinitionCall} }});"));

        [TestCase("\"Other\"")]
        [TestCase("otherName")]
        public async Task AG0060_ConfigureForOtherOptionsName_Flagged(string name) =>
            await Verify(Fixture(BearerRegistration + $"\n        var otherName = \"Other\";\n        services.AddSwaggerGen(); // flagged\n        services.Configure<SwaggerGenOptions>({name}, c => {{ {DefinitionCall} }});"));

        [Test]
        public async Task AG0060_PostConfigureForOtherOptionsName_Flagged() =>
            await Verify(Fixture(BearerRegistration + $"\n        services.AddSwaggerGen(); // flagged\n        services.PostConfigure<SwaggerGenOptions>(\"Other\", c => {{ {DefinitionCall} }});"));

        [Test]
        public async Task AG0060_ConfigureAllWithDefinition_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + $"\n        services.AddSwaggerGen();\n        services.ConfigureAll<SwaggerGenOptions>(c => {{ {DefinitionCall} }});"));

        [Test]
        public async Task AG0060_SecuritySchemesAssignedNewDictionaryWithEntries_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { c.SwaggerGeneratorOptions.SecuritySchemes = new Dictionary<string, OpenApiSecurityScheme> { [\"Bearer\"] = new OpenApiSecurityScheme() }; });"));

        [Test]
        public async Task AG0060_SecuritySchemesAssignedEmptyDictionary_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { c.SwaggerGeneratorOptions.SecuritySchemes = new Dictionary<string, OpenApiSecurityScheme>(); }); // flagged"));

        [Test]
        public async Task AG0060_SecuritySchemesAssignedEmptyDictionaryWithComparer_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { c.SwaggerGeneratorOptions.SecuritySchemes = new Dictionary<string, OpenApiSecurityScheme>(StringComparer.OrdinalIgnoreCase); }); // flagged"));

        [Test]
        public async Task AG0060_SecuritySchemesTryAddWithReorderedNamedArguments_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { CollectionExtensions.TryAdd(key: \"Bearer\", value: new OpenApiSecurityScheme(), dictionary: c.SwaggerGeneratorOptions.SecuritySchemes); });"));

        [Test]
        public async Task AG0060_OptionsBuilderForOtherOptionsName_Flagged() =>
            await Verify(Fixture(BearerRegistration + $"\n        services.AddSwaggerGen(); // flagged\n        services.AddOptions<SwaggerGenOptions>(\"Other\").Configure(c => {{ {DefinitionCall} }});"));

        [Test]
        public async Task AG0060_SecuritySchemesAssignedOnUnrelatedOptions_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => // flagged\n        {\n            var other = new SwaggerGenOptions();\n            other.SwaggerGeneratorOptions.SecuritySchemes = new Dictionary<string, OpenApiSecurityScheme> { [\"Bearer\"] = new OpenApiSecurityScheme() };\n        });"));

        [Test]
        public async Task AG0060_SecuritySchemesTryAddFromCollectionExtensions_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { c.SwaggerGeneratorOptions.SecuritySchemes.TryAdd(\"Bearer\", new OpenApiSecurityScheme()); });"));

        [Test]
        public async Task AG0060_SecuritySchemesTryAddDeclaredInSource_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { c.SwaggerGeneratorOptions.SecuritySchemes.TryAdd(\"Bearer\", new OpenApiSecurityScheme()); }); // flagged", types: @"
public static class SchemeDictionaryExtensions
{
    public static bool TryAdd(this IDictionary<string, OpenApiSecurityScheme> schemes, string name, OpenApiSecurityScheme scheme) => false;
}"));

        [Test]
        public async Task AG0060_ConfigureOptionsClassWithDefinition_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen();", types: @"
public class SwaggerSetup : IConfigureOptions<SwaggerGenOptions>
{
    public void Configure(SwaggerGenOptions c) { c.AddSecurityDefinition(""Bearer"", new OpenApiSecurityScheme()); }
}"));

        [Test]
        public async Task AG0060_ConfigureOptionsClassWithoutDefinition_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(); // flagged", types: @"
public class SwaggerSetup : IConfigureOptions<SwaggerGenOptions>
{
    public void Configure(SwaggerGenOptions c) { c.CustomSchemaIds(t => t.Name); }
}"));

        [Test]
        public async Task AG0060_ConfigureNamedOptionsClassWithDefinition_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen();", types: @"
public class SwaggerSetup : IConfigureNamedOptions<SwaggerGenOptions>
{
    public void Configure(SwaggerGenOptions c) { Configure(null, c); }
    public void Configure(string name, SwaggerGenOptions c) { c.AddSecurityDefinition(""Bearer"", new OpenApiSecurityScheme()); }
}"));

        [Test]
        public async Task AG0060_PostConfigureOptionsClassWithDefinition_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen();", types: @"
public class SwaggerSetup : IPostConfigureOptions<SwaggerGenOptions>
{
    public void PostConfigure(string name, SwaggerGenOptions c) { c.AddSecurityDefinition(""Bearer"", new OpenApiSecurityScheme()); }
}"));

        [Test]
        public async Task AG0060_OptionsClassForOtherOptions_DoesNotSilence_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(); // flagged", types: @"
public class OtherOptions { }
public class OtherSetup : IConfigureOptions<OtherOptions>
{
    public void Configure(OtherOptions o) { }
}"));

        // ---------------------------------------------------------------- bearer registration

        [Test]
        public async Task AG0060_AddJwtBearerWithOptions_CountsAsBearer() =>
            await Verify(Fixture("        services.AddAuthentication().AddJwtBearer(o => { o.Authority = \"x\"; });\n        services.AddSwaggerGen(c => { }); // flagged"));

        [Test]
        public async Task AG0060_AddJwtBearerWithSchemeName_CountsAsBearer() =>
            await Verify(Fixture("        services.AddAuthentication().AddJwtBearer(\"Custom\", o => { });\n        services.AddSwaggerGen(c => { }); // flagged"));

        [Test]
        public async Task AG0060_AddAuthenticationWithBearerLiteral_CountsAsBearer() =>
            await Verify(Fixture("        services.AddAuthentication(\"Bearer\");\n        services.AddSwaggerGen(c => { }); // flagged"));

        [Test]
        public async Task AG0060_AddAuthenticationWithBearerDefaultsConstant_CountsAsBearer() =>
            await Verify(Fixture("        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme);\n        services.AddSwaggerGen(c => { }); // flagged"));

        [Test]
        public async Task AG0060_AddAuthenticationWithLocalConstant_CountsAsBearer() =>
            await Verify(Fixture("        const string scheme = \"Bearer\";\n        services.AddAuthentication(scheme);\n        services.AddSwaggerGen(c => { }); // flagged"));

        [TestCase("DefaultScheme")]
        [TestCase("DefaultAuthenticateScheme")]
        [TestCase("DefaultChallengeScheme")]
        public async Task AG0060_DefaultSchemeAssignedBearer_CountsAsBearer(string property) =>
            await Verify(Fixture($"        services.AddAuthentication(o => {{ o.{property} = JwtBearerDefaults.AuthenticationScheme; }});\n        services.AddSwaggerGen(c => {{ }}); // flagged"));

        [Test]
        public async Task AG0060_SignInSchemeAssignedBearer_IsNotBearer() =>
            await Verify(Fixture("        services.AddAuthentication(o => { o.DefaultSignInScheme = \"Bearer\"; });\n        services.AddSwaggerGen(c => { });"));

        [Test]
        public async Task AG0060_OtherSchemeAssigned_IsNotBearer() =>
            await Verify(Fixture("        services.AddAuthentication(o => { o.DefaultScheme = \"Cookies\"; });\n        services.AddSwaggerGen(c => { });"));

        [Test]
        public async Task AG0060_BearerAssignedOnUnrelatedAuthenticationOptions_IsNotBearer() =>
            await Verify(Fixture(@"
        services.AddAuthentication(o =>
        {
            var other = new AuthenticationOptions();
            other.DefaultScheme = ""Bearer"";
        });
        services.AddSwaggerGen(c => { });"));

        [Test]
        public async Task AG0060_AddAuthenticationWithoutScheme_IsNotBearer() =>
            await Verify(Fixture("        services.AddAuthentication();\n        services.AddSwaggerGen(c => { });"));

        [Test]
        public async Task AG0060_AddAuthenticationWithSchemeVariable_IsNotBearer() =>
            await Verify(Fixture("        var scheme = \"Bearer\";\n        services.AddAuthentication(scheme);\n        services.AddSwaggerGen(c => { });"));

        [Test]
        public async Task AG0060_LookAlikeAddJwtBearerDeclaredInSource_IsNotBearer() =>
            await Verify(
                new[]
                {
                    Fixture("        services.AddAuthentication().AddJwtBearer();\n        services.AddSwaggerGen(c => { });",
                        types: @"
namespace Microsoft.AspNetCore.Authentication.JwtBearer
{
    public static class JwtBearerDefaults { public const string AuthenticationScheme = ""Bearer""; }
}
namespace Microsoft.Extensions.DependencyInjection
{
    public static class JwtBearerExtensions
    {
        public static AuthenticationBuilder AddJwtBearer(this AuthenticationBuilder builder) => builder;
    }
}"),
                },
                StubSet.WithoutJwtBearer);

        [Test]
        public async Task AG0060_LookAlikeAddAuthenticationDeclaredInSource_IsNotBearer() =>
            await Verify(
                new[]
                {
                    Fixture("        new LocalServices().AddAuthentication(\"Bearer\");\n        services.AddSwaggerGen(c => { });",
                        types: @"
public class LocalServices { }
public static class AuthenticationServiceCollectionExtensions
{
    public static void AddAuthentication(this LocalServices services, string scheme) { }
}"),
                });

        [Test]
        public async Task AG0060_LookAlikeAddSwaggerGenDeclaredInSource_IsNotFlagged() =>
            await Verify(Fixture(BearerRegistration + "\n        new LocalServices().AddSwaggerGen(c => { });", types: @"
public class LocalServices : IServiceCollection { }
public static class LocalSwaggerExtensions
{
    public static void AddSwaggerGen(this LocalServices services, Action<SwaggerGenOptions> setup) { }
}"));

        [Test]
        public async Task AG0060_LookAlikeAddSecurityDefinitionDeclaredInSource_DoesNotCountAsDefinition() =>
            await Verify(Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { c.AddSecurityDefinition(1); }); // flagged", types: @"
public static class LocalDefinitionExtensions
{
    public static void AddSecurityDefinition(this SwaggerGenOptions options, int value) { }
}"));

        // ---------------------------------------------------------------- the compilation

        [Test]
        public async Task AG0060_BearerRegisteredInAnotherFile_Flagged() =>
            await Verify(
                Fixture("        services.AddSwaggerGen(c => { }); // flagged", className: "SwaggerStartup"),
                Fixture("        services.AddAuthentication().AddJwtBearer();", className: "AuthStartup"));

        [Test]
        public async Task AG0060_NoSwashbuckleReferenced_NotFlagged() =>
            await Verify(
                new[]
                {
                    Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { });", types: @"
public class SwaggerGenOptions { }
public static class LocalSwaggerExtensions
{
    public static void AddSwaggerGen(this IServiceCollection services, Action<SwaggerGenOptions> setup) { }
}", withSwashbuckleUsings: false),
                },
                StubSet.WithoutSwashbuckle);

        [Test]
        public async Task AG0060_GeneratedCode_NotFlagged() =>
            await Verify(
                "// <auto-generated>\n// generated\n// </auto-generated>\n" + Fixture(BearerRegistration + "\n        services.AddSwaggerGen(c => { });"),
                Fixture("        services.AddAuthentication().AddJwtBearer();", className: "AuthStartup"));

        [Test]
        public async Task AG0060_ConditionalAccessCall_Flagged() =>
            await Verify(Fixture(BearerRegistration + "\n        services?.AddSwaggerGen(c => { }); // flagged"));

        // ---------------------------------------------------------------- regression: Swagger security definitions

        [Test]
        public async Task AG0060_Issue_BearerDefinitionAndRequirementDeclared_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + @"
        var bearerScheme = new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = ""bearer"", BearerFormat = ""JWT"" };
        services.AddSwaggerGen(c =>
        {
            c.AddSecurityDefinition(""Bearer"", bearerScheme);
            c.AddSecurityRequirement(new OpenApiSecurityRequirement
            {
                { bearerScheme, Array.Empty<string>() }
            });
        });"));

        // The old shape declared only API key schemes while bearer authentication was registered. The rule asks for a
        // security definition, not a bearer one, so this shape is outside it and is pinned as not reported.
        [Test]
        public async Task AG0060_Issue_OnlyApiKeyDefinitionsWhileBearerRegistered_NotFlagged() =>
            await Verify(Fixture(BearerRegistration + @"
        services.AddSwaggerGen(c =>
        {
            c.AddSecurityDefinition(""ApiKey"", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, Name = ""ApiKey"" });
            c.AddSecurityDefinition(""ClientId"", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, Name = ""ClientId"" });
        });"));

        // ---------------------------------------------------------------- fixtures

        private const string Helpers = @"
    static void AddBearer(SwaggerGenOptions options) { options.AddSecurityDefinition(""Bearer"", new OpenApiSecurityScheme()); }
    static void Noop(SwaggerGenOptions options) { options.CustomSchemaIds(t => t.Name); }
    static void Outer(SwaggerGenOptions options) { Middle(options); }
    static void Middle(SwaggerGenOptions options) { AddBearer(options); }
    static void OuterNoop(SwaggerGenOptions options) { MiddleNoop(options); }
    static void MiddleNoop(SwaggerGenOptions options) { Noop(options); }
    static void Ping(SwaggerGenOptions options) { Pong(options); }
    static void Pong(SwaggerGenOptions options) { Ping(options); }
    static SwaggerGenOptions Pass(SwaggerGenOptions options) => options;
    static void Level1(SwaggerGenOptions options) { Level2(options); }
    static void Level2(SwaggerGenOptions options) { Level3(options); }
    static void Level3(SwaggerGenOptions options) { Level4(options); }
    static void Level4(SwaggerGenOptions options) { Level5(options); }
    static void Level5(SwaggerGenOptions options) { }";

        private const string HelperExtensions = @"
public static class HelperExtensions
{
    public static void AddBearerScheme(this SwaggerGenOptions options) { options.AddSecurityDefinition(""Bearer"", new OpenApiSecurityScheme()); }
    public static void AddNothing(this SwaggerGenOptions options) { options.CustomSchemaIds(t => t.Name); }
}";

        private static string Fixture(string body, string members = "", string types = "", string className = "Startup", bool withSwashbuckleUsings = true) =>
            "using System;\nusing System.Collections.Generic;\n"
            + "using Microsoft.AspNetCore.Authentication;\n"
            + "using Microsoft.AspNetCore.Authentication.JwtBearer;\n"
            + "using Microsoft.Extensions.DependencyInjection;\n"
            + "using Microsoft.Extensions.Options;\n"
            + (withSwashbuckleUsings ? "using Microsoft.OpenApi.Models;\nusing Swashbuckle.AspNetCore.SwaggerGen;\nusing Contoso.Swagger;\n" : string.Empty)
            + "public class " + className + "\n{\n"
            + "    public void ConfigureServices(IServiceCollection services)\n    {\n"
            + body + "\n"
            + "    }\n"
            + members + "\n"
            + "}\n"
            + types + "\n";

        private enum StubSet
        {
            Full,
            WithoutJwtBearer,
            WithoutSwashbuckle,
        }

        private static Task Verify(params string[] sources) => Verify(sources, StubSet.Full);

        private static async Task Verify(string[] sources, StubSet stubs)
        {
            var references = Stubs.References(stubs);
            var trees = sources.Select((source, index) => CSharpSyntaxTree.ParseText(source, path: $"File{index}.cs")).ToArray();
            var compilation = CSharpCompilation.Create("Fixture", trees, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            AspNetCoreStubs.ThrowOnErrors(compilation);

            var analyzer = new AG0060SwaggerGenShouldDeclareSecurityDefinitionWhenBearerAuthIsUsed();
            var diagnostics = await compilation
                .WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(analyzer))
                .GetAllDiagnosticsAsync();

            diagnostics.Where(d => d.Id == "AD0001").Select(d => d.GetMessage()).ShouldBeEmpty("the analyzer threw");

            var actual = diagnostics
                .Where(d => d.Id == AG0060SwaggerGenShouldDeclareSecurityDefinitionWhenBearerAuthIsUsed.DIAGNOSTIC_ID)
                .Select(d => $"{System.IO.Path.GetFileName(d.Location.GetLineSpan().Path)}:{d.Location.GetLineSpan().StartLinePosition.Line + 1}")
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToArray();

            var expected = sources
                .SelectMany((source, index) => source.Split('\n')
                    .Select((line, number) => (line, number))
                    .Where(x => x.line.Contains("// flagged"))
                    .Select(x => $"File{index}.cs:{x.number + 1}"))
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToArray();

            actual.ShouldBe(expected);
        }

        /// <summary>The stub assemblies the fixtures compile against.</summary>
        private static class Stubs
        {
            private static readonly Lazy<ImmutableArray<MetadataReference>> Full = new Lazy<ImmutableArray<MetadataReference>>(() => Build(true, true));
            private static readonly Lazy<ImmutableArray<MetadataReference>> WithoutJwtBearer = new Lazy<ImmutableArray<MetadataReference>>(() => Build(false, true));
            private static readonly Lazy<ImmutableArray<MetadataReference>> WithoutSwashbuckle = new Lazy<ImmutableArray<MetadataReference>>(() => Build(true, false));

            public static ImmutableArray<MetadataReference> References(StubSet set)
            {
                switch (set)
                {
                    case StubSet.WithoutJwtBearer:
                        return WithoutJwtBearer.Value;
                    case StubSet.WithoutSwashbuckle:
                        return WithoutSwashbuckle.Value;
                    default:
                        return Full.Value;
                }
            }

            private static ImmutableArray<MetadataReference> Build(bool jwtBearer, bool swashbuckle)
            {
                var key = AspNetCoreStubs.FrameworkPublicKey;
                var di = AspNetCoreStubs.Library("Microsoft.Extensions.DependencyInjection.Abstractions", DependencyInjection, key);
                var options = AspNetCoreStubs.Library("Microsoft.Extensions.Options", Options, key, di);
                var authentication = AspNetCoreStubs.Library("Microsoft.AspNetCore.Authentication", Authentication, key, di);

                var references = AspNetCoreStubs.BclReferences.ToBuilder();
                references.AddRange(new[] { di, options, authentication });

                if (jwtBearer)
                    references.Add(AspNetCoreStubs.Library("Microsoft.AspNetCore.Authentication.JwtBearer", JwtBearer, key, di, authentication));

                if (swashbuckle)
                {
                    var swagger = AspNetCoreStubs.Library("Swashbuckle.AspNetCore.SwaggerGen", Swashbuckle, null, di);
                    references.Add(swagger);
                    references.Add(AspNetCoreStubs.Library("Contoso.Swagger", Corporate, null, di, swagger));
                }

                return references.ToImmutable();
            }

            private const string DependencyInjection = @"
namespace Microsoft.Extensions.DependencyInjection
{
    public interface IServiceCollection { }
}";

            private const string Options = @"
using System;
using Microsoft.Extensions.DependencyInjection;

namespace Microsoft.Extensions.Options
{
    public interface IConfigureOptions<in TOptions> where TOptions : class { void Configure(TOptions options); }
    public interface IConfigureNamedOptions<in TOptions> : IConfigureOptions<TOptions> where TOptions : class { void Configure(string name, TOptions options); }
    public interface IPostConfigureOptions<in TOptions> where TOptions : class { void PostConfigure(string name, TOptions options); }
    public static class Options { public static readonly string DefaultName = string.Empty; }
    public class OptionsBuilder<TOptions> where TOptions : class
    {
        public string Name { get; set; }
        public OptionsBuilder<TOptions> Configure(Action<TOptions> configureOptions) => this;
    }
}

namespace Microsoft.Extensions.DependencyInjection
{
    public static class OptionsServiceCollectionExtensions
    {
        public static IServiceCollection Configure<TOptions>(this IServiceCollection services, Action<TOptions> configureOptions) where TOptions : class => services;
        public static IServiceCollection Configure<TOptions>(this IServiceCollection services, string name, Action<TOptions> configureOptions) where TOptions : class => services;
        public static IServiceCollection PostConfigure<TOptions>(this IServiceCollection services, Action<TOptions> configureOptions) where TOptions : class => services;
        public static IServiceCollection PostConfigure<TOptions>(this IServiceCollection services, string name, Action<TOptions> configureOptions) where TOptions : class => services;
        public static Microsoft.Extensions.Options.OptionsBuilder<TOptions> AddOptions<TOptions>(this IServiceCollection services) where TOptions : class => new Microsoft.Extensions.Options.OptionsBuilder<TOptions>();
        public static Microsoft.Extensions.Options.OptionsBuilder<TOptions> AddOptions<TOptions>(this IServiceCollection services, string name) where TOptions : class => new Microsoft.Extensions.Options.OptionsBuilder<TOptions> { Name = name };
        public static IServiceCollection ConfigureAll<TOptions>(this IServiceCollection services, Action<TOptions> configureOptions) where TOptions : class => services;
    }
}";

            private const string Authentication = @"
using System;
using Microsoft.AspNetCore.Authentication;

namespace Microsoft.AspNetCore.Authentication
{
    public class AuthenticationOptions
    {
        public string DefaultScheme { get; set; }
        public string DefaultAuthenticateScheme { get; set; }
        public string DefaultChallengeScheme { get; set; }
        public string DefaultSignInScheme { get; set; }
    }

    public class AuthenticationBuilder
    {
        public AuthenticationBuilder(Microsoft.Extensions.DependencyInjection.IServiceCollection services) { Services = services; }
        public Microsoft.Extensions.DependencyInjection.IServiceCollection Services { get; }
    }
}

namespace Microsoft.Extensions.DependencyInjection
{
    public static class AuthenticationServiceCollectionExtensions
    {
        public static AuthenticationBuilder AddAuthentication(this IServiceCollection services) => new AuthenticationBuilder(services);
        public static AuthenticationBuilder AddAuthentication(this IServiceCollection services, string defaultScheme) => new AuthenticationBuilder(services);
        public static AuthenticationBuilder AddAuthentication(this IServiceCollection services, Action<AuthenticationOptions> configureOptions) => new AuthenticationBuilder(services);
    }
}";

            private const string JwtBearer = @"
using System;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;

namespace Microsoft.AspNetCore.Authentication.JwtBearer
{
    public static class JwtBearerDefaults { public const string AuthenticationScheme = ""Bearer""; }
    public class JwtBearerOptions { public string Authority { get; set; } }
}

namespace Microsoft.Extensions.DependencyInjection
{
    public static class JwtBearerExtensions
    {
        public static AuthenticationBuilder AddJwtBearer(this AuthenticationBuilder builder) => builder;
        public static AuthenticationBuilder AddJwtBearer(this AuthenticationBuilder builder, Action<JwtBearerOptions> configureOptions) => builder;
        public static AuthenticationBuilder AddJwtBearer(this AuthenticationBuilder builder, string authenticationScheme, Action<JwtBearerOptions> configureOptions) => builder;
    }
}";

            private const string Swashbuckle = @"
using System;
using System.Collections.Generic;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Microsoft.OpenApi.Models
{
    public enum SecuritySchemeType { ApiKey, Http, OAuth2, OpenIdConnect }

    public class OpenApiSecurityScheme
    {
        public SecuritySchemeType Type { get; set; }
        public string Name { get; set; }
        public string Scheme { get; set; }
        public string BearerFormat { get; set; }
    }

    public class OpenApiSecurityRequirement : Dictionary<OpenApiSecurityScheme, IList<string>> { }
}

namespace Swashbuckle.AspNetCore.SwaggerGen
{
    public class SwaggerGeneratorOptions
    {
        public IDictionary<string, OpenApiSecurityScheme> SecuritySchemes { get; set; } = new Dictionary<string, OpenApiSecurityScheme>();
    }

    public class SwaggerGenOptions
    {
        public SwaggerGeneratorOptions SwaggerGeneratorOptions { get; } = new SwaggerGeneratorOptions();
    }
}

namespace Microsoft.Extensions.DependencyInjection
{
    public static class SwaggerGenServiceCollectionExtensions
    {
        public static IServiceCollection AddSwaggerGen(this IServiceCollection services, Action<SwaggerGenOptions> setupAction = null) => services;
        public static IServiceCollection ConfigureSwaggerGen(this IServiceCollection services, Action<SwaggerGenOptions> setupAction) => services;
    }

    public static class SwaggerGenOptionsExtensions
    {
        public static void AddSecurityDefinition(this SwaggerGenOptions options, string name, OpenApiSecurityScheme securityScheme) { }
        public static void AddSecurityRequirement(this SwaggerGenOptions options, OpenApiSecurityRequirement securityRequirement) { }
        public static void CustomSchemaIds(this SwaggerGenOptions options, Func<Type, string> schemaIdSelector) { }
        public static void EnableAnnotations(this SwaggerGenOptions options) { }
    }
}";

            private const string Corporate = @"
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Contoso.Swagger
{
    public static class CorporateSwaggerExtensions
    {
        public static void AddCorporateDefaults(this SwaggerGenOptions options) { }
    }
}";
        }
    }
}
