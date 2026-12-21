using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Threading;
using System.Threading.Tasks;
using Agoda.Analyzers.AgodaCustom;
using Agoda.Analyzers.Test.Helpers;
using Microsoft.AspNetCore.Http;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using NUnit.Framework;
using Shouldly;

namespace Agoda.Analyzers.Test.AgodaCustom;

// AG0057: secrets and whole request data in logs and telemetry.
// Axis            | Cases                                                  | Tests
// ----------------+--------------------------------------------------------+------------------------------------------
// Sink            | MEL LogX / Log / BeginScope, Serilog, Activity tags,   | *Logged_*, *Serilog*, *Activity*, *Telemetry*
//                 | telemetry Properties and TelemetryClient.Track*        |
//                 | not a sink (string.Format, look-alike logger)                | NotASink_*
// Sensitive name  | local, parameter, property, method, plural, acronym    | Name_*
//                 | TokenType, tokenCount, tokenizer, cancellationToken    | *NotFlagged
// Argument shape  | plain, interpolated, concatenated, nested call, key    | Shape_*
// Whole data      | request/DTO, {@}, serialised, Headers/Cookies/Query    | Whole*
//                 | element, Count, Keys, Where filter                     | *Projection*, *NotFlagged
// Options         | custom parts, safe projection, malformed value         | Option_*
// Regression      | the shapes in the security findings, before and after  | Regression_*
[TestFixture]
internal class AG0057UnitTests : DiagnosticVerifier
{
    private const string BodyMarker = "// body";

    private const string Header = @"
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.AspNetCore.Http;
using Microsoft.ApplicationInsights;
using Microsoft.ApplicationInsights.DataContracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace Microsoft.ApplicationInsights.DataContracts
{
    public interface ISupportProperties { IDictionary<string, string> Properties { get; } }
    public class EventTelemetry : ISupportProperties
    {
        public IDictionary<string, string> Properties { get; } = new Dictionary<string, string>();
    }
}

namespace Microsoft.ApplicationInsights
{
    public class TelemetryClient
    {
        public void TrackEvent(string name, IDictionary<string, string> properties = null) { }
        public void TrackTrace(string message) { }
    }
}

namespace LookAlike
{
    public class Logger { public void LogInformation(string message, params object[] args) { } }
}

public class SaveRequest { public int PropertyId { get; set; } public string Note { get; set; } }
public class HealthCheckRequest { public string Target { get; set; } }
public class StatusDto { public string State { get; set; } }
public class HeaderBag { public StringValues Authorization; }
public abstract class DerivedRequest : HttpRequest { }
public class Localizer { public string this[string name] => name; }
public class BaseBag { public IDictionary<string, string> Properties { get; } = new Dictionary<string, string>(); }
public class DerivedBag : BaseBag, ISupportProperties { }
public class OddTelemetry : ISupportProperties
{
    IDictionary<string, string> ISupportProperties.Properties { get; } = new Dictionary<string, string>();
    public IDictionary<string, string> Properties { get; } = new Dictionary<string, string>();
}
public class OrderModel { public int Id { get; set; } }
public class TokenHolder { public string TokenType { get; set; } public string AccessToken { get; set; } public int ExpiresIn { get; set; } }

class Sample
{
    ILogger<Sample> _logger;
    Serilog.ILogger _serilog;
    HttpRequest Request;
    Activity _activity;
    EventTelemetry _telemetry;
    TelemetryClient _client;
    string GetToken() => ""t"";
    string ssnValue;
    HeaderBag bag;
    Localizer localizer;
    DerivedBag _derived;
    HashSet<string> allowed;
    static async System.Threading.Tasks.Task<string> RedactAsync(string value) => await System.Threading.Tasks.Task.FromResult(""***"");
    OddTelemetry _odd;
    static string Redact(string value) => ""***"";
    static string Mask(string value) => ""***"";
    static string Fixed(string value) => ""***"";

    void M(string token, string tokenX, string partnerToken, string apiKey, string connectionString, string password,
        string tokenType, int tokenCount, string userId, string tokenizer, string[] tokens, SaveRequest request,
        OrderModel order, int[] pins, DerivedRequest derived, HealthCheckRequest health, StatusDto status, string authorizationHeader, string sessionTokenId,
        string apiKeyHeaderValue, string tokenId, string tokenUrl, string tokenExpiresAt, int pin, TokenHolder holder, Exception ex, CancellationToken cancellationToken, LookAlike.Logger lookAlike)
    {
        " + BodyMarker + @"
";

    private static readonly Assembly[] References =
    {
        typeof(ILogger<>).Assembly,
        typeof(ILoggerFactory).Assembly,
        typeof(Serilog.ILogger).Assembly,
        typeof(HttpRequest).Assembly,
        typeof(IHeaderDictionary).Assembly,
        typeof(StringValues).Assembly,
        typeof(System.Diagnostics.Activity).Assembly,
        typeof(System.Text.Json.JsonSerializer).Assembly,
        typeof(Enumerable).Assembly,
        typeof(System.Collections.Generic.List<>).Assembly,
        Assembly.Load("Microsoft.AspNetCore.Http.Features"),
    };

    protected override DiagnosticAnalyzer DiagnosticAnalyzer => new AG0057DoNotLogSecretsOrWholeRequestData();

    protected override string DiagnosticId => AG0057DoNotLogSecretsOrWholeRequestData.DIAGNOSTIC_ID;

    private static string Wrap(string body) => Header + body + "\n    }\n}\n";

    private sealed class Found
    {
        public Found(int line, string message)
        {
            Line = line;
            Message = message;
        }

        public int Line { get; }

        public string Message { get; }
    }

    private Project CreateFixtureProject(string code) =>
        CreateProject(new[] { code })
            .AddMetadataReferences(References.Distinct().Select(a => MetadataReference.CreateFromFile(a.Location)))
            .AddMetadataReference(MetadataReference.CreateFromFile(typeof(Type).GetTypeInfo().Assembly.Location.Replace("System.Private.CoreLib", "netstandard")))
            .AddMetadataReference(MetadataReference.CreateFromFile(typeof(Type).GetTypeInfo().Assembly.Location.Replace("System.Private.CoreLib", "System.Runtime")))
            .AddMetadataReference(MetadataReference.CreateFromFile(typeof(Type).GetTypeInfo().Assembly.Location.Replace("System.Private.CoreLib", "System.ObjectModel")))
            .AddMetadataReference(MetadataReference.CreateFromFile(typeof(Type).GetTypeInfo().Assembly.Location.Replace("System.Private.CoreLib", "System.Collections")))
            .AddMetadataReference(MetadataReference.CreateFromFile(typeof(Type).GetTypeInfo().Assembly.Location.Replace("System.Private.CoreLib", "System.Linq")));

    // Runs the analyzer with the given .editorconfig style options (key, value, key, value, ...) and returns everything
    // the compilation reports: compiler errors, the rule's diagnostics and AD0001 when the analyzer throws.
    private async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string code, params string[] options)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < options.Length; i += 2)
            values[options[i]] = options[i + 1];

        var compilation = await CreateFixtureProject(code).GetCompilationAsync();
        var withAnalyzers = compilation.WithAnalyzers(
            ImmutableArray.Create(DiagnosticAnalyzer),
            new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty, new FixedOptionsProvider(values)));
        return await withAnalyzers.GetAllDiagnosticsAsync();
    }

    // Runs the analyzer on `body` placed inside Sample.M. Returns the AG0057 diagnostics with lines counted from the
    // first line of the body. A compile error in the fixture fails the test.
    private async Task<List<Found>> RunAsync(string body, params string[] options)
    {
        var code = Wrap(body);
        var diagnostics = await AnalyzeAsync(code, options);

        var bodyLine = code.Split('\n').ToList().FindIndex(l => l.Contains(BodyMarker) && !l.Contains("BodyMarker")) + 2;
        var other = diagnostics.Where(d => d.Id != DiagnosticId && (d.Severity == DiagnosticSeverity.Error || d.Id == "AD0001"))
            .Select(d => d.ToString()).ToList();
        other.ShouldBeEmpty("the fixture has compile errors or the analyzer failed");

        return diagnostics
            .Where(d => d.Id == DiagnosticId)
            .OrderBy(d => d.Location.SourceSpan.Start)
            .Select(d => new Found(d.Location.GetLineSpan().StartLinePosition.Line + 1 - bodyLine + 1, d.GetMessage()))
            .ToList();
    }

    private async Task AssertFlaggedAsync(string body, params string[] whats)
    {
        var found = await RunAsync(body);
        found.Count.ShouldBe(whats.Length, string.Join(Environment.NewLine, found.Select(f => $"{f.Line}: {f.Message}")));
        for (var i = 0; i < whats.Length; i++)
            found[i].Message.ShouldContain(whats[i]);
    }

    private async Task AssertNotFlaggedAsync(string body, params string[] options)
    {
        var found = await RunAsync(body, options);
        found.ShouldBeEmpty(string.Join(Environment.NewLine, found.Select(f => $"{f.Line}: {f.Message}")));
    }

    // ---------------------------------------------------------------- acceptance

    [Test]
    public async Task AG0057_TokenLogged_Flagged()
    {
        var found = await RunAsync(@"_logger.LogInformation(""Calling partner with {Token}"", token);");

        found.Count.ShouldBe(1);
        found[0].Line.ShouldBe(1);
        found[0].Message.ShouldBe("This call passes 'token' to LogInformation, which can write a secret or whole request data to logs and telemetry. Logs are stored in plain text and read by many people and systems, so credentials and personal data in them can leak. Log only the identifiers, counts and flags that explain the event, or pass a non-sensitive projection of the value. For more information, see https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0057.md");
    }

    [Test]
    public async Task AG0057_TokenTypeLogged_NotFlagged()
    {
        await AssertNotFlaggedAsync(@"
_logger.LogInformation(""Type {TokenType} count {TokenCount}"", tokenType, tokenCount);
_logger.LogInformation(""Type {TokenType}"", holder.TokenType);
_logger.LogInformation(""Expires {ExpiresIn}"", holder.ExpiresIn);");
    }

    [Test]
    public async Task AG0057_DestructuredRequest_Flagged()
    {
        await AssertFlaggedAsync(
            @"_logger.LogInformation(""Request {@Request}"", request);",
            "the whole request object 'request'");
    }

    [Test]
    public async Task AG0057_WholeHeadersInTelemetry_Flagged()
    {
        await AssertFlaggedAsync(
            @"_telemetry.Properties[""headers""] = string.Join("";"", Request.Headers.Select(h => $""{h.Key}={h.Value}""));",
            "the whole 'Request.Headers' collection");
    }

    [Test]
    public async Task AG0057_SafeProjection_NotFlagged()
    {
        await AssertNotFlaggedAsync(
            @"_logger.LogInformation(""Calling partner with {Token}"", Redact(token));",
            "ag0057.safe_projection_methods", "Redact");
    }

    // ---------------------------------------------------------------- sinks

    [Test]
    public async Task AG0057_EveryLevelOfLoggerExtensionsAndBeginScope_Flagged()
    {
        await AssertFlaggedAsync(@"
_logger.LogTrace(""a {T}"", token);
_logger.LogDebug(""a {T}"", token);
_logger.LogWarning(""a {T}"", token);
_logger.LogError(ex, ""a {T}"", token);
_logger.LogCritical(""a {T}"", token);
_logger.Log(LogLevel.Information, ""a {T}"", token);
_logger.BeginScope(""scope {T}"", token);",
            "LogTrace", "LogDebug", "LogWarning", "LogError", "LogCritical", "Log", "BeginScope");
    }

    [Test]
    public async Task AG0057_LoggerInterfaceMethods_Flagged()
    {
        await AssertFlaggedAsync(
            @"((ILogger)_logger).Log(LogLevel.Information, new EventId(1), token, null, (s, e) => s);",
            "'token'");
    }

    [Test]
    public async Task AG0057_Serilog_Flagged()
    {
        await AssertFlaggedAsync(@"
_serilog.Information(""a {T}"", token);
_serilog.Error(ex, ""Failure. {UserId}, {tokenX}, {Token}"", userId, tokenX, partnerToken);
Serilog.Log.Information(""[DB] GetServer {0}"", connectionString);",
            "'token'", "'tokenX'", "'partnerToken'", "'connectionString'");
    }

    [Test]
    public async Task AG0057_SerilogNonSecretArguments_NotFlagged()
    {
        await AssertNotFlaggedAsync(@"
_serilog.Error(ex, ""Failure. {UserId}"", userId);
Serilog.Log.Information(""Server {DataSource}"", userId);");
    }

    [Test]
    public async Task AG0057_ActivityTags_FlaggedByValueAndByKey()
    {
        await AssertFlaggedAsync(@"
_activity.SetTag(""user.credential"", token);
_activity.AddTag(""api_key"", userId);
_activity.SetTag(""user.id"", userId);",
            "'token'", "the value stored under the key 'api_key'");
    }

    [Test]
    public async Task AG0057_TelemetryProperties_FlaggedByValueByKeyAndAdd()
    {
        await AssertFlaggedAsync(@"
_telemetry.Properties[""caller""] = token;
_telemetry.Properties[""apiKey""] = userId;
_telemetry.Properties.Add(""password"", userId);
_telemetry.Properties.Add(""caller"", partnerToken);
_telemetry.Properties[""tokenType""] = userId;
_telemetry.Properties[""caller""] = userId;",
            "'token'", "the key 'apiKey'", "the key 'password'", "'partnerToken'");
    }

    [Test]
    public async Task AG0057_TelemetryClientTrack_FlaggedInPropertyDictionaries()
    {
        await AssertFlaggedAsync(@"
_client.TrackEvent(""login"", new Dictionary<string, string> { [""user""] = userId, [""secret""] = ""x"" + userId });
_client.TrackEvent(""login"", new Dictionary<string, string> { { ""user"", userId }, { ""k"", password } });
_client.TrackTrace($""credential {password}"");
_client.TrackEvent(""login"", new Dictionary<string, string> { [""user""] = userId });",
            "the key 'secret'", "'password'", "'password'");
    }

    [Test]
    public async Task AG0057_NotASink_NotFlagged()
    {
        await AssertNotFlaggedAsync(@"
string.Format(""{0}"", token);
lookAlike.LogInformation(""a {T}"", token);
var copy = token;");
    }

    // ---------------------------------------------------------------- names

    [Test]
    public async Task AG0057_SensitiveNameForms_Flagged()
    {
        await AssertFlaggedAsync(@"
_logger.LogInformation(""a"", apiKey);
_logger.LogInformation(""a"", password);
_logger.LogInformation(""a"", connectionString);
_logger.LogInformation(""a"", tokens);
_logger.LogInformation(""a"", holder.AccessToken);
_logger.LogInformation(""a"", GetToken());
_logger.LogInformation(""a"", partnerToken);
_logger.LogInformation(""a"", tokenX);",
            "'apiKey'", "'password'", "'connectionString'", "'tokens'", "'AccessToken'", "'GetToken()'", "'partnerToken'", "'tokenX'");
    }

    [Test]
    public async Task AG0057_NamesThatOnlyContainASensitiveWord_NotFlagged()
    {
        await AssertNotFlaggedAsync(@"
_logger.LogInformation(""a"", tokenizer);
_logger.LogInformation(""a"", cancellationToken);
_logger.LogInformation(""a"", tokenCount);
_logger.LogInformation(""a"", token.Length);
_logger.LogInformation(""a"", token != null);
_logger.LogInformation(""a"", nameof(token));
_logger.LogInformation(""token"");
_logger.LogInformation(""a"", userId);");
    }

    // ---------------------------------------------------------------- argument shapes

    [Test]
    public async Task AG0057_ArgumentShapes_Flagged()
    {
        await AssertFlaggedAsync(@"
_logger.LogInformation($""Calling with {token}"");
_logger.LogInformation(""Calling with "" + token);
_logger.LogInformation(""a"", token.Trim());
_logger.LogInformation(""a"", (token ?? ""none""));
_logger.LogInformation(""a"", new { Id = userId, Value = password });
_logger.LogInformation(""a"", string.Join("","", new[] { userId, password }));
_logger.LogInformation(""a"", new Dictionary<string, string> { [""value""] = partnerToken });",
            "'token'", "'token'", "'token'", "'token'", "'password'", "'password'", "'partnerToken'");
    }

    // ---------------------------------------------------------------- whole request data

    [Test]
    public async Task AG0057_WholeRequestInEveryForm_Flagged()
    {
        await AssertFlaggedAsync(@"
_logger.LogInformation(""a {Request}"", Request);
_logger.LogInformation($""Operation failed for {Request}"");
_logger.LogInformation(""a {@Request}"", request);
_logger.LogInformation(""a {@Status}"", status);
_logger.LogInformation(""a"", JsonSerializer.Serialize(Request));",
            "the whole request object 'Request'", "the whole request object 'Request'", "the whole request object 'request'",
            "the whole request object 'status'", "the serialized whole request object 'Request'");
    }

    [Test]
    public async Task AG0057_RequestOrDtoNamedTypesPassedPlainly_NotFlagged()
    {
        await AssertNotFlaggedAsync(@"
_logger.LogInformation(""Checking {Target}"", health);
_logger.LogInformation($""Checking {health}"");
_logger.LogInformation(""Status {Status}"", status);
_logger.LogInformation(""a {Request}"", request);
_logger.LogInformation(""a"", JsonSerializer.Serialize(request));
_logger.LogInformation(""a {@Order}"", order);");
    }

    [Test]
    public async Task AG0057_RequestMembersAndNonRequestObjects_NotFlagged()
    {
        await AssertNotFlaggedAsync(@"
_logger.LogInformation(""Calling partner for {PropertyId}"", request.PropertyId);
_logger.LogInformation(""a"", request.Note);
_logger.LogInformation(""a"", Request.Path);
_logger.LogInformation(""a {@Order}"", order);
_logger.LogInformation(""a"", JsonSerializer.Serialize(new { request.PropertyId }));
_logger.LogInformation(""a"", ex.GetType().Name);");
    }

    [Test]
    public async Task AG0057_WholeCookiesQueryStringAndHeaders_Flagged()
    {
        await AssertFlaggedAsync(@"
_logger.LogInformation(""a {Cookies}"", Request.Cookies);
_logger.LogInformation(""a {Query}"", Request.QueryString);
_logger.LogInformation(""a {Query}"", Request.Query);
_logger.LogInformation(""a"", Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString()));
_logger.LogInformation(""a"", Request.Headers.ToString());
_logger.LogInformation(""a"", Request.Headers);",
            "the whole 'Request.Cookies' collection", "the whole 'Request.QueryString' collection", "the whole 'Request.Query' collection",
            "the whole 'Request.Headers' collection", "the whole 'Request.Headers' collection", "the whole 'Request.Headers' collection");
    }

    [Test]
    public async Task AG0057_HeaderProjections_NotFlagged()
    {
        await AssertNotFlaggedAsync(@"
_logger.LogInformation(""a"", Request.Headers[""Referer""].ToString());
_logger.LogInformation(""a"", Request.Headers.Count);
_logger.LogInformation(""a"", string.Join("","", Request.Headers.Keys));
_logger.LogInformation(""a"", Request.Headers.ContainsKey(""X""));
_logger.LogInformation(""a"", Request.Cookies.Keys.Count());
_logger.LogInformation(""a"", string.Join("","", Request.Headers.Where(h => h.Key == ""Accept"").Select(h => h.Key)));");
    }

    [Test]
    public async Task AG0057_SensitiveHeaderAndCookieKeys_Flagged()
    {
        await AssertFlaggedAsync(@"
_logger.LogInformation(""a"", Request.Headers[""Authorization""].ToString());
_logger.LogInformation(""a"", Request.Cookies[""session_token""]);",
            "the value stored under the key 'Authorization'", "the value stored under the key 'session_token'");
    }

    [Test]
    public async Task AG0057_TypeBoundFromTheRequestByAController_Flagged()
    {
        // The stub framework carries a logger interface without the extension methods, so the real logging assembly replaces it.
        var references = AspNetCoreStubs.FrameworkReferences
            .Where(r => !IsAssembly(r, "Microsoft.Extensions.Logging.Abstractions"))
            .Append(MetadataReference.CreateFromFile(typeof(ILogger).Assembly.Location));
        var compilation = CSharpCompilation.Create(
            "Fixture",
            new[]
            {
                CSharpSyntaxTree.ParseText(@"
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
public class OrderPayload { public int Id { get; set; } }
public class UnboundPayload { public int Id { get; set; } }
namespace Microsoft.Fixture { public class SourcePayload { public int Id { get; set; } } }
public class OrdersController : ControllerBase
{
    private ILogger<OrdersController> _logger;
    private UnboundPayload _other;
    [HttpPost]
    public void Post([FromBody] OrderPayload payload, [FromBody] Microsoft.Fixture.SourcePayload source)
    {
        _logger.LogInformation(""Saving {Payload}"", source);
        _logger.LogInformation(""Saving {Payload}"", payload);
        _logger.LogInformation(""Saving {Payload}"", _other);
        _logger.LogInformation(""Saving {Id}"", payload.Id);
    }
}"),
            },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();

        var diagnostics = await compilation
            .WithAnalyzers(
                ImmutableArray.Create(DiagnosticAnalyzer),
                new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty, new FixedOptionsProvider(new Dictionary<string, string>())))
            .GetAnalyzerDiagnosticsAsync();
        diagnostics = diagnostics.OrderBy(d => d.Location.SourceSpan.Start).ToImmutableArray();

        diagnostics.Length.ShouldBe(2);
        diagnostics[0].GetMessage().ShouldContain("the whole request object 'source'");
        diagnostics[1].GetMessage().ShouldContain("the whole request object 'payload'");
    }

    [Test]
    public async Task AG0057_FilterThatReadsTheValueOrNoKey_StillReported()
    {
        await AssertFlaggedAsync(@"
_logger.LogInformation(""a"", Request.Headers.Where(h => h.Value.Count > 0).ToDictionary(h => h.Key, h => h.Value.ToString()));
_logger.LogInformation(""a"", Request.Headers.Where(h => h.Key != ""Cookie"" && h.Value.Count > 0).ToDictionary(h => h.Key, h => h.Value.ToString()));",
            "the whole 'Request.Headers' collection", "the whole 'Request.Headers' collection");
    }

    [Test]
    public async Task AG0057_KeyFiltersAndKeyOnlyProjections_NotFlagged()
    {
        await AssertNotFlaggedAsync(@"
_logger.LogInformation(""a"", string.Join("","", Request.Headers.Select(h => h.Key)));
_logger.LogInformation(""a"", string.Join("","", Request.Query.Where(q => q.Key == ""page"").Select(q => q.Key + ""="" + q.Value)));
_logger.LogInformation(""a"", Array.IndexOf(tokens, userId));
_logger.LogInformation(""a"", tokens.Length);
_logger.LogInformation(""a"", tokens.Any());
_logger.LogInformation(""a"", Request.Headers.Count);");
    }

    [Test]
    public async Task AG0057_RawQueryStringAndAuthorizationValue_Flagged()
    {
        await AssertFlaggedAsync(@"
_logger.LogInformation(""a"", Request.QueryString.Value);
_logger.LogInformation(""a"", Request.QueryString.ToString());
_logger.LogInformation(""a"", bag.Authorization);
_logger.LogInformation(""a"", bag.Authorization.ToString());",
            "the whole 'Request.QueryString' collection", "the whole 'Request.QueryString' collection", "'Authorization'", "'Authorization'");
    }

    [Test]
    public async Task AG0057_SecretNamesWithMisleadingSuffixes_Flagged()
    {
        await AssertFlaggedAsync(@"
_logger.LogInformation(""a"", authorizationHeader);
_logger.LogInformation(""a"", sessionTokenId);
_logger.LogInformation(""a"", apiKeyHeaderValue);",
            "'authorizationHeader'", "'sessionTokenId'", "'apiKeyHeaderValue'");
    }

    [Test]
    public async Task AG0057_NonSecretSuffixes_NotFlagged()
    {
        await AssertNotFlaggedAsync(@"
_logger.LogInformation(""a"", tokenType);
_logger.LogInformation(""a"", tokenId);
_logger.LogInformation(""a"", tokenUrl);
_logger.LogInformation(""a"", tokenExpiresAt);
_logger.LogInformation(""a"", holder.TokenType);");
    }

    [Test]
    public async Task AG0057_NumericSecretSymbol_ReportedByName()
    {
        var found = await RunAsync(@"
_logger.LogInformation(""a"", pin);
_logger.LogInformation(""a"", tokens.Length);", "ag0057.sensitive_name_parts", "pin");
        found.Select(f => f.Line).ShouldBe(new[] { 2 });
    }

    [Test]
    public async Task AG0057_NumericPluralAndCountNames_NotFlagged()
    {
        await AssertNotFlaggedAsync(@"
int PromptTokens = 1;
int? completionTokens = 2;
int TokenCount = 3;
long numTokens = 4;
double totalPasswords = 5;
int secretLength = 6;
_logger.LogInformation(""a {A} {B} {C} {D} {E} {F}"", PromptTokens, completionTokens, TokenCount, numTokens, totalPasswords, secretLength);");
    }

    [Test]
    public async Task AG0057_NumericSingularNames_StillFlagged()
    {
        var found = await RunAsync(@"
int TokenId = 3;
long Pin = 4;
int? token2 = 5;
int PromptTokens = 6;
_logger.LogInformation(""a"", TokenId);
_logger.LogInformation(""a"", Pin);
_logger.LogInformation(""a"", PromptTokens);", "ag0057.sensitive_name_parts", "token,pin");
        found.Select(f => f.Line).ShouldBe(new[] { 6, 7 });
        found[0].Message.ShouldContain("'TokenId'");
        found[1].Message.ShouldContain("'Pin'");
    }

    [Test]
    public async Task AG0057_StringNamedLikeAPluralToken_StillFlagged()
    {
        await AssertFlaggedAsync(@"_logger.LogInformation(""a"", tokens);", "'tokens'");
    }

    // ---------------------------------------------------------------- review round 2

    [Test]
    public async Task AG0057_BlockListFilters_StillReported()
    {
        await AssertFlaggedAsync(@"
_logger.LogInformation(""a"", Request.Headers.Where(h => h.Key != ""Authorization"").ToDictionary(h => h.Key, h => h.Value.ToString()));
_logger.LogInformation(""a"", Request.Headers.Where(h => !allowed.Contains(h.Key)).ToDictionary(h => h.Key, h => h.Value.ToString()));
_logger.LogInformation(""a"", Request.Headers.Where(h => h.Key.StartsWith(""X-"")).ToDictionary(h => h.Key, h => h.Value.ToString()));",
            "the whole 'Request.Headers' collection", "the whole 'Request.Headers' collection", "the whole 'Request.Headers' collection");
    }

    [Test]
    public async Task AG0057_AllowListOfASensitiveKey_Flagged()
    {
        await AssertFlaggedAsync(@"
_logger.LogInformation(""a"", Request.Headers.Where(h => h.Key == ""Authorization"").Select(h => h.Value.ToString()));
_logger.LogInformation(""a"", Request.Headers.Where(h => h.Key == ""Accept"" || h.Key == ""Authorization"").Select(h => h.Value));",
            "the value stored under the key 'Authorization'", "the value stored under the key 'Authorization'");
    }

    [Test]
    public async Task AG0057_AllowListFilters_NotFlagged()
    {
        await AssertNotFlaggedAsync(@"
_logger.LogInformation(""a"", Request.Headers.Where(h => allowed.Contains(h.Key)).ToDictionary(h => h.Key, h => h.Value.ToString()));
_logger.LogInformation(""a"", Request.Headers.Where(h => h.Key == ""Accept"" || h.Key == ""Host"").ToDictionary(h => h.Key, h => h.Value.ToString()));
_logger.LogInformation(""a"", Request.Headers.Where(h => (""Accept"" == h.Key)).ToDictionary(h => h.Key, h => h.Value.ToString()));");
    }

    [Test]
    public async Task AG0057_TemplateAndArgsBoundByParameterNotPosition_Flagged()
    {
        await AssertFlaggedAsync(
            @"_logger.LogInformation(args: new object[] { request }, message: ""{@Request}"");",
            "the whole request object 'request'");
        await AssertNotFlaggedAsync(@"_logger.LogInformation(args: new object[] { request }, message: ""{Request}"");");
    }

    [Test]
    public async Task AG0057_SubclassOfHttpRequest_Flagged()
    {
        await AssertFlaggedAsync(@"_logger.LogInformation(""a"", derived);", "the whole request object 'derived'");
    }

    [Test]
    public async Task AG0057_ConditionalAccess_Flagged()
    {
        await AssertFlaggedAsync(@"
_logger.LogInformation(""a"", Request?.QueryString.Value);
_logger.LogInformation(""a"", Request?.QueryString.ToString());
_logger.LogInformation(""a"", Request.Headers?[""Authorization""]);
_logger.LogInformation(""a"", Request.Headers?[""Referer""]);",
            "the whole '.QueryString' collection", "the whole '.QueryString' collection",
            "the value stored under the key 'Authorization'");
    }

    [Test]
    public async Task AG0057_NumericConversionOfASecretSymbol_Flagged()
    {
        var found = await RunAsync(@"
_logger.LogInformation(""a"", (long)pin);
_logger.LogInformation(""a"", ((long)pin));
_logger.LogInformation(""a"", (long)tokens.Length);", "ag0057.sensitive_name_parts", "pin");
        found.Select(f => f.Line).ShouldBe(new[] { 2, 3 });
        found[0].Message.ShouldContain("'pin'");
    }

    [Test]
    public async Task AG0057_ConstantKeysOnlyNameSecretsOnRequestAndConfigurationLookups()
    {
        await AssertFlaggedAsync(@"
_logger.LogInformation(""a"", Request.Cookies[""password""]);
_logger.LogInformation(""a"", Request.Query[""secret""]);",
            "the value stored under the key 'password'", "the value stored under the key 'secret'");
        await AssertNotFlaggedAsync(@"
_logger.LogInformation(""a"", localizer[""Password""]);
_logger.LogInformation(""a"", localizer[""Token""]);");
    }

    [Test]
    public async Task AG0057_ProjectionIsJudgedByItsOutput()
    {
        await AssertNotFlaggedAsync(@"
_logger.LogInformation(""a"", tokens.Select(t => t.Length).ToList());
_logger.LogInformation(""a"", tokens.Select(t => t != null).ToList());
_logger.LogInformation(""a"", Request.Headers.Select(h => h.Value.Count).ToList());");
        await AssertFlaggedAsync(@"_logger.LogInformation(""a"", tokens.Select(t => t).ToList());", "'tokens'");
    }

    [Test]
    public async Task AG0057_AwaitedSafeProjectionInATagValue_NotFlagged()
    {
        await AssertNotFlaggedAsync(
            @"
Func<System.Threading.Tasks.Task> run = async () =>
{
    _activity.SetTag(""token"", await RedactAsync(token));
    _activity.SetTag(""token"", await RedactAsync(token).ConfigureAwait(false));
};",
            "ag0057.safe_projection_methods", "RedactAsync");
        await AssertFlaggedAsync(@"
Func<System.Threading.Tasks.Task> run = async () =>
{
    _activity.SetTag(""token"", await RedactAsync(token));
};", "the value stored under the key 'token'", "'token'");
    }

    [Test]
    public async Task AG0057_PropertiesGetterInheritedFromABaseClass_IsTheTelemetryDictionary()
    {
        await AssertFlaggedAsync(@"_derived.Properties[""caller""] = token;", "'token'");
    }

    // ---------------------------------------------------------------- final fix

    [Test]
    public async Task AG0057_ChainedCallOnAConditionalElementBinding_Flagged()
    {
        await AssertFlaggedAsync(
            @"_logger.LogInformation(""a"", Request.Headers?[""Authorization""].ToString());",
            "the value stored under the key 'Authorization'");
    }

    [Test]
    public async Task AG0057_ContainsOnAStringIsNotAnAllowList_Reported()
    {
        await AssertFlaggedAsync(
            @"_logger.LogInformation(""a"", Request.Headers.Where(h => ""X-Authorization"".Contains(h.Key)).ToDictionary(h => h.Key, h => h.Value.ToString()));",
            "the whole 'Request.Headers' collection");
    }

    [Test]
    public async Task AG0057_SelectorsAreJudgedByTheirReturnOperations()
    {
        await AssertNotFlaggedAsync(@"_logger.LogInformation(""a"", tokens.Select(t => { return t.Length; }).ToList());");
        var found = await RunAsync(@"_logger.LogInformation(""a"", pins.Select(p => p).ToList());", "ag0057.sensitive_name_parts", "pin");
        found.Count.ShouldBe(1);
        found[0].Message.ShouldContain("'pins'");
    }

    [Test]
    public async Task AG0057_SerilogFixedArityOverloadsAreMappedByParameterOrdinal()
    {
        await AssertFlaggedAsync(
            @"_serilog.Information(propertyValue1: status, propertyValue0: userId, messageTemplate: ""{Id} {@Status}"");",
            "the whole request object 'status'");
    }

    [Test]
    public async Task AG0057_ActivityTagWithNamedArgumentsInAnyOrder_BoundByParameter()
    {
        await AssertFlaggedAsync(@"
_activity.SetTag(value: userId, key: ""api_key"");
_activity.SetTag(value: token, key: ""caller"");
_activity.SetTag(value: userId, key: ""caller"");",
            "the value stored under the key 'api_key'", "'token'");
    }

    [Test]
    public async Task AG0057_SafeProjectionBehindACastInATagValue_NotFlagged()
    {
        await AssertNotFlaggedAsync(
            @"
_activity.SetTag(""token"", (object)Redact(token));
_activity.SetTag(""token"", ((object)Redact(token)));
_activity.SetTag(""token.present"", token != null);",
            "ag0057.safe_projection_methods", "Redact");
    }

    [Test]
    public async Task AG0057_OnlyTheInterfaceMemberOfTheTelemetryDictionaryIsATelemetrySink()
    {
        await AssertFlaggedAsync(@"
_odd.Properties[""caller""] = token;
((ISupportProperties)_odd).Properties[""caller""] = token;
((ISupportProperties)_odd).Properties.Add(""caller"", token);",
            "'token'", "'token'");
    }

    // ---------------------------------------------------------------- options

    [Test]
    public async Task AG0057_CustomSensitiveNameParts_ReplaceTheDefaults()
    {
        var found = await RunAsync(@"
_logger.LogInformation(""a"", token);
_logger.LogInformation(""a"", ssnValue);", "ag0057.sensitive_name_parts", "ssn");
        found.Select(f => f.Line).ShouldBe(new[] { 3 });
        found[0].Message.ShouldContain("'ssnValue'");
    }

    [Test]
    public async Task AG0057_EmptySensitiveNameParts_OnlyWholeDataIsReported()
    {
        var found = await RunAsync(@"
_logger.LogInformation(""a"", token);
_logger.LogInformation(""a {@Request}"", request);", "ag0057.sensitive_name_parts", "");
        found.Select(f => f.Line).ShouldBe(new[] { 3 });
    }

    [Test]
    public async Task AG0057_SafeProjectionByQualifiedName_NotFlagged()
    {
        await AssertNotFlaggedAsync(
            @"
_logger.LogInformation(""a"", Redact(token));
_logger.LogInformation(""a"", Mask(password));
_logger.LogInformation(""a"", Sample.Fixed(token));",
            "ag0057.safe_projection_methods", "Redact, Sample.Mask, Sample.Fixed");
    }

    [Test]
    public async Task AG0057_MalformedOption_UsesTheDefaultAndKeepsReporting()
    {
        var diagnostics = await AnalyzeAsync(
            Wrap(@"_logger.LogInformation(""a"", token);" + "\n" + @"_logger.LogInformation(""a"", userId);"),
            "ag0057.sensitive_name_parts", "ssn,,secret",
            "ag0057.safe_projection_methods", "Redact,,Mask");

        diagnostics.Count(d => d.Id == "AD0001").ShouldBe(0);
        diagnostics.Where(d => d.Id == DiagnosticId).Select(d => d.GetMessage()).ShouldHaveSingleItem().ShouldContain("'token'");
    }

    [Test]
    public async Task AG0057_MalformedSafeProjectionOption_UsesTheDefaultEmptyList()
    {
        var found = await RunAsync(@"_logger.LogInformation(""a"", Redact(token));", "ag0057.safe_projection_methods", "Redact,,Mask");

        found.Count.ShouldBe(1);
    }

    // ---------------------------------------------------------------- regression shapes (generic rewrites)

    [Test]
    public async Task AG0057_Regression_SerialisedRequestInExceptionLog_BeforeFlaggedAfterAccepted()
    {
        await AssertFlaggedAsync(
            @"_logger.LogError(ex, ""Call failed. request={@Request}"", request);",
            "the whole request object 'request'");
        await AssertNotFlaggedAsync(@"_logger.LogError(""Call failed. operation=GetAccount, exceptionType={ExceptionType}"", ex.GetType().Name);");
    }

    [Test]
    public async Task AG0057_Regression_SecretInDictionaryArgument_BeforeFlaggedAfterAccepted()
    {
        await AssertFlaggedAsync(
            @"_serilog.Error(""check failed"", new Dictionary<string, string> { [""purpose""] = userId, [""keyId""] = userId, [""value""] = password });",
            "'password'");
        await AssertNotFlaggedAsync(
            @"_serilog.Error(""check failed"", new Dictionary<string, string> { [""purpose""] = userId, [""reason""] = userId, [""keyId""] = userId });");
    }

    [Test]
    public async Task AG0057_Regression_WholeRequestInWarning_BeforeFlaggedAfterAccepted()
    {
        await AssertFlaggedAsync(@"_logger.LogWarning(ex, ""Operation failed for request: {@Request}"", request);", "the whole request object 'request'");
        await AssertNotFlaggedAsync(@"_logger.LogWarning(""Operation failed ({ExceptionType})."", ex.GetType().Name);");
    }

    [Test]
    public async Task AG0057_Regression_ConnectionStringInLog_BeforeFlaggedAfterAccepted()
    {
        await AssertFlaggedAsync(@"Serilog.Log.Information(""[DB] GetServer {0}"", connectionString);", "'connectionString'");
        await AssertNotFlaggedAsync(@"
var (dataSource, database) = (userId, userId);
Serilog.Log.Information(""[DB] GetServer DataSource={DataSource} Database={Database}"", dataSource, database);");
    }

    [Test]
    public async Task AG0057_Regression_TokensInExceptionLog_BeforeFlaggedAfterAccepted()
    {
        await AssertFlaggedAsync(
            @"_serilog.Error(ex, ""Failure. UserId {UserId}, tokenX {tokenX}, Token {Token}"", userId, tokenX, partnerToken);",
            "'tokenX'", "'partnerToken'");
        await AssertNotFlaggedAsync(@"_serilog.Error(ex, ""Failure. UserId {UserId}"", userId);");
    }

    [Test]
    public async Task AG0057_Regression_HeadersInTelemetryProperty_BeforeFlaggedAfterAccepted()
    {
        await AssertFlaggedAsync(
            @"_telemetry.Properties[""headers""] = string.Join("","", Request.Headers.Select(h => h.Key + ""="" + h.Value));",
            "the whole 'Request.Headers' collection");
        await AssertNotFlaggedAsync(
            @"_telemetry.Properties[""headers""] = string.Join("","", Request.Headers.Where(h => h.Key == ""Accept"").Select(h => h.Key + ""="" + h.Value));");
    }

    private static bool IsAssembly(MetadataReference reference, string name)
    {
        if (!(reference is PortableExecutableReference peReference) || !(peReference.GetMetadata() is AssemblyMetadata metadata))
            return false;
        var reader = metadata.GetModules()[0].GetMetadataReader();
        return reader.GetString(reader.GetAssemblyDefinition().Name) == name;
    }

    private sealed class FixedOptionsProvider : AnalyzerConfigOptionsProvider
    {
        private readonly FixedOptions options;

        public FixedOptionsProvider(Dictionary<string, string> values)
        {
            options = new FixedOptions(values);
        }

        public override AnalyzerConfigOptions GlobalOptions => options;

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => options;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => options;
    }

    private sealed class FixedOptions : AnalyzerConfigOptions
    {
        private readonly Dictionary<string, string> values;

        public FixedOptions(Dictionary<string, string> values)
        {
            this.values = values;
        }

        public override bool TryGetValue(string key, out string value) => values.TryGetValue(key, out value);
    }
}
