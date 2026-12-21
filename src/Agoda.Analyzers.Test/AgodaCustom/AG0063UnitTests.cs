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
    /// <summary>
    /// The fixtures are compiled against signed stand-ins for the MVC and header assemblies, because the shared
    /// <see cref="AspNetCoreStubs"/> have no file results. A line that must be reported ends with <c>// flagged</c>.
    /// </summary>
    [TestFixture]
    internal class AG0063UnitTests
    {
        private const string Flagged = "// flagged";

        private static readonly Lazy<ImmutableArray<MetadataReference>> References = new Lazy<ImmutableArray<MetadataReference>>(() =>
        {
            var headers = AspNetCoreStubs.Library("Microsoft.Net.Http.Headers", HeadersSource, AspNetCoreStubs.FrameworkPublicKey);
            var mvc = AspNetCoreStubs.Library("Microsoft.AspNetCore.Mvc.Core", MvcSource, AspNetCoreStubs.FrameworkPublicKey, headers);
            return AspNetCoreStubs.BclReferences.Add(headers).Add(mvc);
        });

        private const string HeadersSource = """
            namespace Microsoft.Extensions.Primitives
            {
                public readonly struct StringSegment
                {
                    public StringSegment(string value) { Value = value; }
                    public string Value { get; }
                    public static implicit operator StringSegment(string value) => new StringSegment(value);
                }
            }

            namespace Microsoft.Net.Http.Headers
            {
                using Microsoft.Extensions.Primitives;

                public class MediaTypeHeaderValue
                {
                    public MediaTypeHeaderValue(StringSegment mediaType) { MediaType = mediaType; }
                    public MediaTypeHeaderValue(StringSegment mediaType, double quality) { MediaType = mediaType; }
                    public StringSegment MediaType { get; set; }
                }
            }
            """;

        private const string MvcSource = """
            using System;
            using System.IO;
            using Microsoft.Net.Http.Headers;

            namespace Microsoft.AspNetCore.Mvc
            {
                public interface IActionResult { }

                [AttributeUsage(AttributeTargets.Method)]
                public sealed class NonActionAttribute : Attribute { }

                public abstract class ActionResult : IActionResult { }

                public abstract class FileResult : ActionResult
                {
                    protected FileResult(string contentType) { ContentType = contentType; }
                    public string ContentType { get; }
                    public string FileDownloadName { get; set; }
                }

                public class FileStreamResult : FileResult
                {
                    public FileStreamResult(Stream fileStream, string contentType) : base(contentType) { FileStream = fileStream; }
                    public FileStreamResult(Stream fileStream, MediaTypeHeaderValue contentType) : base("x") { FileStream = fileStream; }
                    public Stream FileStream { get; set; }
                }

                public class FileContentResult : FileResult
                {
                    public FileContentResult(byte[] fileContents, string contentType) : base(contentType) { }
                }

                public class VirtualFileResult : FileResult
                {
                    public VirtualFileResult(string fileName, string contentType) : base(contentType) { }
                }

                public abstract class ControllerBase
                {
                    public virtual FileContentResult File(byte[] fileContents, string contentType) => null;
                    public virtual FileContentResult File(byte[] fileContents, string contentType, bool enableRangeProcessing) => null;
                    public virtual FileContentResult File(byte[] fileContents, string contentType, string fileDownloadName) => null;
                    public virtual FileContentResult File(byte[] fileContents, string contentType, string fileDownloadName, bool enableRangeProcessing) => null;
                    public virtual FileStreamResult File(Stream fileStream, string contentType) => null;
                    public virtual FileStreamResult File(Stream fileStream, string contentType, bool enableRangeProcessing) => null;
                    public virtual FileStreamResult File(Stream fileStream, string contentType, string fileDownloadName) => null;
                    public virtual FileStreamResult File(Stream fileStream, string contentType, string fileDownloadName, bool enableRangeProcessing) => null;
                    public virtual VirtualFileResult File(string virtualPath, string contentType) => null;
                    public virtual VirtualFileResult File(string virtualPath, string contentType, string fileDownloadName) => null;
                    public virtual IActionResult Ok() => null;
                }
            }
            """;

        private const string Header = """
            using System;
            using System.Collections.Generic;
            using System.IO;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Net.Http.Headers;

            public class UpstreamResponse
            {
                public Stream Data { get; set; }
                public Dictionary<string, string[]> Headers { get; set; }
                public string ContentType { get; set; }
            }

            public class Upload
            {
                public string ContentType { get; set; }
                public string FileName { get; set; }
                public byte[] Content { get; set; }
            }

            public static class Names
            {
                public const string Pdf = "application/pdf";
                public static readonly string ReadonlyPdf = "application/pdf";
                public static string Mutable = "application/pdf";
            }

            public class FilesController : ControllerBase
            {
            """;

        private static string Controller(string members) => Header + Environment.NewLine + members + Environment.NewLine + "}" + Environment.NewLine;

        private static async Task<int[]> ReportedLines(string source, ImmutableArray<MetadataReference>? references = null)
        {
            var compilation = CSharpCompilation.Create(
                "Fixture",
                new[] { CSharpSyntaxTree.ParseText(source) },
                references ?? References.Value,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            AspNetCoreStubs.ThrowOnErrors(compilation);

            var analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(new AG0063FileDownloadsShouldUseConstantContentTypeOrDownloadName());
            var diagnostics = await compilation.WithAnalyzers(analyzers).GetAnalyzerDiagnosticsAsync();

            diagnostics.Where(d => d.Id != AG0063FileDownloadsShouldUseConstantContentTypeOrDownloadName.DIAGNOSTIC_ID)
                .ShouldBeEmpty("an analyzer exception or an unexpected diagnostic was produced");
            return diagnostics.Select(d => d.Location.GetLineSpan().StartLinePosition.Line + 1).OrderBy(l => l).ToArray();
        }

        private static int[] FlaggedLines(string source) => source.Split('\n')
            .Select((line, index) => (line, number: index + 1))
            .Where(x => x.line.Contains(Flagged))
            .Select(x => x.number)
            .ToArray();

        private static async Task AssertReportedAsMarked(string source)
        {
            FlaggedLines(source).ShouldNotBeEmpty("the fixture marks no flagged line");
            (await ReportedLines(source)).ShouldBe(FlaggedLines(source));
        }

        private static async Task AssertNothingReported(string source) =>
            (await ReportedLines(source)).ShouldBeEmpty();

        [Test]
        public async Task AG0063_FileWithUserContentTypeNoName_Flagged()
        {
            await AssertReportedAsMarked(Controller("""
                public IActionResult FromUpload(Upload upload) => File(upload.Content, upload.ContentType); // flagged
                public IActionResult FromStream(Stream data, string contentType) => File(data, contentType); // flagged
                public IActionResult FromVirtualPath(string path, string contentType) => File(path, contentType); // flagged
                public IActionResult RangeOnly(Stream data, string contentType) => File(data, contentType, true); // flagged
                public IActionResult RangeOnlyBytes(byte[] data, string contentType) => File(data, contentType, enableRangeProcessing: true); // flagged
                public IActionResult NullName(byte[] data, string contentType) => File(data, contentType, null); // flagged
                public IActionResult EmptyName(byte[] data, string contentType) => File(data, contentType, ""); // flagged
                public IActionResult StringEmptyName(byte[] data, string contentType) => File(data, contentType, string.Empty); // flagged
                public IActionResult EmptyNamedArgument(byte[] data, string contentType) => File(data, contentType: contentType, fileDownloadName: ""); // flagged
                public IActionResult Reordered(byte[] data, string contentType) => File(contentType: contentType, fileContents: data); // flagged
                """));
        }

        [Test]
        public async Task AG0063_FileStreamResultWithHeaderContentType_Flagged()
        {
            await AssertReportedAsMarked(Controller("""
                public IActionResult FromHeader(UpstreamResponse response)
                {
                    var contentType = response.Headers["Content-Type"][0];
                    return new FileStreamResult(response.Data, contentType); // flagged
                }

                public IActionResult TargetTyped(UpstreamResponse response)
                {
                    FileStreamResult result = new(response.Data, response.ContentType); // flagged
                    return result;
                }

                public IActionResult Inline(UpstreamResponse response) =>
                    new FileStreamResult(response.Data, response.Headers["Content-Type"][0]); // flagged

                public IActionResult WithHeaderValue(UpstreamResponse response) =>
                    new FileStreamResult(response.Data, new MediaTypeHeaderValue(response.ContentType)); // flagged

                public IActionResult WithHeaderVariable(UpstreamResponse response, MediaTypeHeaderValue mediaType) =>
                    new FileStreamResult(response.Data, mediaType); // flagged
                """));
        }

        [Test]
        public async Task AG0063_ConstantContentType_NotFlagged()
        {
            await AssertNothingReported(Controller("""
                private const string Local = "text/csv";
                public IActionResult Literal(byte[] data) => File(data, "application/pdf");
                public IActionResult ConstField(byte[] data) => File(data, Names.Pdf);
                public IActionResult LocalConst(byte[] data) => File(data, Local);
                public IActionResult Interpolation(byte[] data) => File(data, $"{Names.Pdf}");
                public IActionResult Concatenation(byte[] data) => File(data, Names.Pdf + "; charset=utf-8");
                public IActionResult StreamLiteral(Stream data) => File(data, "image/png");
                public IActionResult VirtualLiteral(string path) => File(path, "text/plain");
                public IActionResult Ternary(byte[] data, bool csv) => File(data, csv ? "text/csv" : "application/pdf");
                public IActionResult NestedTernary(byte[] data, int kind) => File(data, kind == 0 ? "text/csv" : kind == 1 ? Names.Pdf : "application/zip");
                public IActionResult NamedArgument(byte[] data) => File(fileContents: data, contentType: "application/pdf");
                public IActionResult StreamResult(Stream data) => new FileStreamResult(data, "application/pdf");
                public IActionResult StreamResultTernary(Stream data, bool csv) => new FileStreamResult(data, csv ? "text/csv" : "application/pdf");
                public IActionResult HeaderValue(Stream data) => new FileStreamResult(data, new MediaTypeHeaderValue("application/pdf"));
                public IActionResult HeaderValueConst(Stream data) => new FileStreamResult(data, new MediaTypeHeaderValue(Names.Pdf));
                public IActionResult HeaderValueQuality(Stream data) => new FileStreamResult(data, new MediaTypeHeaderValue("application/pdf", 0.5));
                """));
        }

        [Test]
        public async Task AG0063_DownloadNameGiven_NotFlagged()
        {
            await AssertNothingReported(Controller("""
                public IActionResult Literal(Upload upload) => File(upload.Content, upload.ContentType, "export.bin");
                public IActionResult Variable(Upload upload) => File(upload.Content, upload.ContentType, upload.FileName);
                public IActionResult Named(Upload upload) => File(upload.Content, upload.ContentType, fileDownloadName: upload.FileName);
                public IActionResult WithRange(Stream data, string contentType, string name) => File(data, contentType, name, true);
                public IActionResult VirtualPath(string path, string contentType) => File(path, contentType, "report.txt");
                public IActionResult Initializer(UpstreamResponse response, string name) =>
                    new FileStreamResult(response.Data, response.ContentType) { FileDownloadName = name };
                public IActionResult InitializerLiteral(UpstreamResponse response) =>
                    new FileStreamResult(response.Data, response.ContentType) { FileDownloadName = "file_123" };
                public IActionResult AssignedToLocal(UpstreamResponse response, string name)
                {
                    var result = new FileStreamResult(response.Data, response.ContentType);
                    result.FileDownloadName = name;
                    return result;
                }

                public IActionResult AssignedAfterTargetTypedNew(UpstreamResponse response)
                {
                    FileStreamResult result;
                    result = new(response.Data, response.ContentType);
                    result.FileDownloadName = "download.bin";
                    return result;
                }
                """));
        }

        [Test]
        public async Task AG0063_NonConstantContentTypeShapes_Flagged()
        {
            await AssertReportedAsMarked(Controller("""
                public IActionResult StaticReadonly(byte[] data) => File(data, Names.ReadonlyPdf); // flagged
                public IActionResult StaticMutable(byte[] data) => File(data, Names.Mutable); // flagged
                public IActionResult TernaryWithVariable(byte[] data, bool csv, string other) => File(data, csv ? "text/csv" : other); // flagged
                public IActionResult TernaryWithVariableFirst(byte[] data, bool csv, string other) => File(data, csv ? other : "text/csv"); // flagged
                public IActionResult Coalesce(byte[] data, string other) => File(data, other ?? "application/octet-stream"); // flagged
                public IActionResult Method(byte[] data, Upload upload) => File(data, upload.ContentType.Trim()); // flagged
                public IActionResult Interpolated(byte[] data, string other) => File(data, $"{other}; charset=utf-8"); // flagged
                public IActionResult HeaderValueWithVariable(Stream data, string other) => new FileStreamResult(data, new MediaTypeHeaderValue("text/plain", Quality(other))); // flagged
                private static double Quality(string value) => value.Length;
                """));
        }

        [Test]
        public async Task AG0063_DownloadNameThatIsEmpty_StillFlagged()
        {
            await AssertReportedAsMarked(Controller("""
                public IActionResult NullInitializer(UpstreamResponse response) =>
                    new FileStreamResult(response.Data, response.ContentType) { FileDownloadName = null }; // flagged

                public IActionResult EmptyInitializer(UpstreamResponse response) =>
                    new FileStreamResult(response.Data, response.ContentType) { FileDownloadName = string.Empty }; // flagged

                public IActionResult NullAssignment(UpstreamResponse response)
                {
                    var result = new FileStreamResult(response.Data, response.ContentType); // flagged
                    result.FileDownloadName = null;
                    return result;
                }

                public IActionResult OtherLocalGetsTheName(UpstreamResponse response)
                {
                    var first = new FileStreamResult(response.Data, response.ContentType); // flagged
                    var second = new FileStreamResult(response.Data, "application/pdf");
                    second.FileDownloadName = "report.pdf";
                    return first;
                }
                """));
        }

        [Test]
        public async Task AG0063_DownloadNameSetOnStoredResultBeforeReturn_NotFlagged()
        {
            await AssertNothingReported(Controller("""
                public IActionResult File1(byte[] data, string contentType)
                {
                    var result = File(data, contentType);
                    result.FileDownloadName = "export.bin";
                    return result;
                }

                public IActionResult File2(Stream data, string contentType, string name)
                {
                    var result = File(data, contentType);
                    result.FileDownloadName = name;
                    return result;
                }

                public IActionResult EnclosingBlock(byte[] data, string contentType, bool ready)
                {
                    var result = File(data, contentType);
                    result.FileDownloadName = "export.bin";
                    if (!ready)
                        return Ok();
                    {
                        return result;
                    }
                }

                public IActionResult TwoReturns(Stream data, string contentType, bool first)
                {
                    var result = new FileStreamResult(data, contentType);
                    result.FileDownloadName = "export.bin";
                    if (first)
                        return result;
                    return result;
                }

                public IActionResult InitialNameStored(byte[] data, string contentType)
                {
                    var result = File(data, contentType, "a.pdf");
                    return result;
                }

                public IActionResult InitialInitializerNameRenamed(Stream data, string contentType, string name)
                {
                    var result = new FileStreamResult(data, contentType) { FileDownloadName = "a.pdf" };
                    result.FileDownloadName = name;
                    return result;
                }

                public IActionResult CoalesceOverVariable(byte[] data, string contentType, string name) =>
                    File(data, contentType, (name?.Trim()) ?? "r.pdf");

                public IActionResult Conditional(Stream data, string contentType, bool pdf) =>
                    new FileStreamResult(data, contentType) { FileDownloadName = pdf ? "a.pdf" : "a.txt" };

                public IActionResult Coalesce(byte[] data, string contentType, string name) =>
                    File(data, contentType, name ?? "download.bin");

                public IActionResult ConditionalArgument(byte[] data, string contentType, bool pdf) =>
                    File(data, contentType, pdf ? "a.pdf" : "a.txt");
                """));
        }

        [Test]
        public async Task AG0063_DownloadNameThatCannotBeFollowed_Flagged()
        {
            await AssertReportedAsMarked(Controller("""
                public IActionResult InBranch(Stream data, string contentType, bool named)
                {
                    var result = new FileStreamResult(data, contentType); // flagged
                    if (named)
                        result.FileDownloadName = "export.bin";
                    return result;
                }

                public IActionResult InBranchBlock(byte[] data, string contentType, bool named)
                {
                    var result = File(data, contentType); // flagged
                    if (named)
                    {
                        result.FileDownloadName = "export.bin";
                    }
                    return result;
                }

                public IActionResult InLoop(byte[] data, string contentType, string[] names)
                {
                    var result = File(data, contentType); // flagged
                    foreach (var name in names)
                        result.FileDownloadName = name;
                    return result;
                }

                public IActionResult InLambda(Stream data, string contentType)
                {
                    var result = new FileStreamResult(data, contentType); // flagged
                    Action named = () => result.FileDownloadName = "export.bin";
                    return result;
                }

                public IActionResult InLocalFunction(Stream data, string contentType)
                {
                    var result = new FileStreamResult(data, contentType); // flagged
                    void Name() { result.FileDownloadName = "export.bin"; }
                    return result;
                }

                public IActionResult NameOnlyBeforeReCreation(Stream data, string contentType)
                {
                    var result = new FileStreamResult(data, contentType); // flagged
                    result.FileDownloadName = "export.bin";
                    result = new FileStreamResult(data, contentType); // flagged
                    return result;
                }

                public IActionResult NameCleared(byte[] data, string contentType)
                {
                    var result = File(data, contentType); // flagged
                    result.FileDownloadName = "export.bin";
                    result.FileDownloadName = "";
                    return result;
                }

                public IActionResult NameClearedInBranch(byte[] data, string contentType, bool clear)
                {
                    var result = File(data, contentType); // flagged
                    result.FileDownloadName = "export.bin";
                    if (clear)
                        result.FileDownloadName = null;
                    return result;
                }

                public IActionResult ResultReassigned(Stream data, string contentType, FileStreamResult other)
                {
                    var result = new FileStreamResult(data, contentType); // flagged
                    result.FileDownloadName = "export.bin";
                    result = other;
                    return result;
                }

                public IActionResult NameAfterFirstReturn(byte[] data, string contentType, bool early)
                {
                    var result = File(data, contentType); // flagged
                    if (early)
                        return result;
                    result.FileDownloadName = "export.bin";
                    return result;
                }

                public IActionResult Aliased(Stream data, string contentType)
                {
                    var result = new FileStreamResult(data, contentType); // flagged
                    var alias = result;
                    result.FileDownloadName = "export.bin";
                    return alias;
                }

                private static void Keep(FileResult result) { }

                public IActionResult Escapes(Stream data, string contentType)
                {
                    var result = new FileStreamResult(data, contentType); // flagged
                    Keep(result);
                    result.FileDownloadName = "export.bin";
                    return result;
                }

                public IActionResult NeverReturned(byte[] data, string contentType)
                {
                    var result = File(data, contentType); // flagged
                    result.FileDownloadName = "export.bin";
                    return Ok();
                }

                public IActionResult ConditionalNull(byte[] data, string contentType, bool named) =>
                    File(data, contentType, named ? "a.pdf" : null); // flagged

                public IActionResult ConditionalEmpty(byte[] data, string contentType, bool named) =>
                    File(data, contentType, named ? "" : "a.pdf"); // flagged

                public IActionResult CoalesceNull(byte[] data, string contentType, string name) =>
                    File(data, contentType, name ?? null); // flagged

                public IActionResult ConditionalInitializer(Stream data, string contentType, bool named) =>
                    new FileStreamResult(data, contentType) { FileDownloadName = named ? "a.pdf" : null }; // flagged

                public IActionResult InitialArgumentNameClearedInBranch(byte[] data, string contentType, bool clear)
                {
                    var result = File(data, contentType, "a.pdf"); // flagged
                    if (clear)
                        result.FileDownloadName = null;
                    return result;
                }

                public IActionResult InitialInitializerNameClearedInBranch(Stream data, string contentType, bool clear)
                {
                    var result = new FileStreamResult(data, contentType) { FileDownloadName = "a.pdf" }; // flagged
                    if (clear)
                        result.FileDownloadName = "";
                    return result;
                }

                public IActionResult InitialNameThenAliasEscapes(byte[] data, string contentType)
                {
                    var result = File(data, contentType, "a.pdf"); // flagged
                    var alias = result;
                    alias.FileDownloadName = null;
                    return result;
                }

                public IActionResult CoalesceOverEmptyConditional(byte[] data, string contentType, bool preview, string name) =>
                    File(data, contentType, (preview ? "" : name) ?? "r.pdf"); // flagged

                public IActionResult CoalesceOverStringEmpty(byte[] data, string contentType) =>
                    File(data, contentType, string.Empty ?? "r.pdf"); // flagged

                public IActionResult CoalesceOverBlankLiteral(byte[] data, string contentType) =>
                    File(data, contentType, "  " ?? "r.pdf"); // flagged

                public IActionResult NameWrittenInMutuallyExclusiveBranches(Stream data, string contentType, bool csv)
                {
                    // Known limit: the rule does no per-path analysis, so each assignment is overridden by the other one.
                    var result = new FileStreamResult(data, contentType); // flagged
                    if (csv)
                    {
                        result.FileDownloadName = "a.csv";
                        return result;
                    }

                    result.FileDownloadName = "b.pdf";
                    return result;
                }

                public IActionResult ConditionalAssignment(Stream data, string contentType, bool named)
                {
                    var result = new FileStreamResult(data, contentType); // flagged
                    result.FileDownloadName = named ? "a.pdf" : string.Empty;
                    return result;
                }
                """));
        }

        [Test]
        public async Task AG0063_InitialNameRewrittenWithConstantNamesInBranches_NotFlagged()
        {
            await AssertNothingReported(Controller("""
                public IActionResult Report(byte[] data, string contentType, bool csv)
                {
                    var result = File(data, contentType, "report.pdf");
                    if (csv)
                        result.FileDownloadName = "report.csv";
                    return result;
                }
                """));
        }

        [Test]
        public async Task AG0063_SwitchExpressionWithNullArm_Flagged()
        {
            await AssertReportedAsMarked(Controller("""
                public IActionResult Report(byte[] data, string contentType, int kind) =>
                    File(data, contentType, kind switch { 0 => "report.csv", _ => null }); // flagged
                """));
        }

        [Test]
        public async Task AG0063_SwitchExpressionWithEmptyArm_Flagged()
        {
            await AssertReportedAsMarked(Controller("""
                public IActionResult Report(byte[] data, string contentType, int kind, string name) =>
                    File(data, contentType, kind switch { 0 => "", _ => name }); // flagged
                """));
        }

        [Test]
        public async Task AG0063_SwitchExpressionWhoseArmsAreNames_NotFlagged()
        {
            await AssertNothingReported(Controller("""
                public IActionResult Report(byte[] data, string contentType, int kind, string name) =>
                    File(data, contentType, kind switch { 0 => "report.csv", _ => name });
                """));
        }

        [Test]
        public async Task AG0063_CoalesceOverSwitchArmThatIsEmpty_Flagged()
        {
            await AssertReportedAsMarked(Controller("""
                public IActionResult Report(byte[] data, string contentType, int kind, string name) =>
                    File(data, contentType, (kind switch { 0 => "", _ => name }) ?? "x"); // flagged
                """));
        }

        [Test]
        public async Task AG0063_FileStreamResultOutsideControllerAction_NotFlagged()
        {
            const string Source = """
                using System.IO;
                using Microsoft.AspNetCore.Mvc;

                public class FileService
                {
                    public FileStreamResult Download(Stream data, string contentType) => new FileStreamResult(data, contentType);
                }

                public class FilesController : ControllerBase
                {
                    private static FileStreamResult Helper(Stream data, string contentType) => new FileStreamResult(data, contentType);

                    [NonAction]
                    public FileStreamResult NotAnAction(Stream data, string contentType) => new FileStreamResult(data, contentType);
                }
                """;
            (await ReportedLines(Source)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0063_InsideLambdaAndLocalFunctionAndBaseController_Flagged()
        {
            const string Source = """
                using System;
                using System.IO;
                using Microsoft.AspNetCore.Mvc;

                public abstract class ApiBase : ControllerBase { }

                public class FilesController : ApiBase
                {
                    public Func<string, IActionResult> Lambda(byte[] data) =>
                        contentType => File(data, contentType); // flagged

                    public IActionResult LocalFunction(Stream data, string contentType)
                    {
                        IActionResult Serve() => File(data, contentType); // flagged
                        return Serve();
                    }

                    public IActionResult Block(Stream data, string contentType)
                    {
                        if (data == null)
                            return Ok();
                        return this.File(data, contentType); // flagged
                    }
                }
                """;
            await AssertReportedAsMarked(Source);
        }

        [Test]
        public async Task AG0063_CallAndConstructorInOneStatement_ReportedSeparately()
        {
            var source = Controller("""
                private static IActionResult Pair(IActionResult x, IActionResult y) => x;

                public IActionResult Both(Stream data, string a, string b) =>
                    Pair(File(data, a), new FileStreamResult(data, b)); // both
                """);

            var line = source.Split('\n').Select((text, index) => (text, index)).Single(x => x.text.Contains("// both")).index + 1;
            (await ReportedLines(source)).ShouldBe(new[] { line, line });
        }

        [Test]
        public async Task AG0063_OtherFileApisAndLookAlikes_NotFlagged()
        {
            await AssertNothingReported(Controller("""
                public byte[] BclFile(string path) => System.IO.File.ReadAllBytes(path);
                public IActionResult Content(string text, string contentType) => new FileContentResult(new byte[0], contentType);
                public IActionResult Virtual(string path, string contentType) => new VirtualFileResult(path, contentType);
                public IActionResult Ok2() => Ok();
                """));
        }

        [Test]
        public async Task AG0063_FileMethodOnLookAlikeControllerBase_NotFlagged()
        {
            const string Source = """
                using System.IO;

                namespace Microsoft.AspNetCore.Mvc
                {
                    public class FileStreamResult
                    {
                        public FileStreamResult(Stream stream, string contentType) { }
                        public string FileDownloadName { get; set; }
                    }

                    public abstract class ControllerBase
                    {
                        public FileStreamResult File(Stream stream, string contentType) => null;
                    }
                }

                public class FilesController : Microsoft.AspNetCore.Mvc.ControllerBase
                {
                    public object Serve(Stream stream, string contentType) => File(stream, contentType);
                    public object Create(Stream stream, string contentType) => new Microsoft.AspNetCore.Mvc.FileStreamResult(stream, contentType);
                }
                """;
            (await ReportedLines(Source, AspNetCoreStubs.BclReferences)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0063_MvcAssemblyWithoutFrameworkPublicKey_NotFlagged()
        {
            var headers = AspNetCoreStubs.Library("Microsoft.Net.Http.Headers", HeadersSource, AspNetCoreStubs.FrameworkPublicKey);
            var unsignedMvc = AspNetCoreStubs.Library("Microsoft.AspNetCore.Mvc.Core", MvcSource, null, headers);
            var references = AspNetCoreStubs.BclReferences.Add(headers).Add(unsignedMvc);

            var source = Controller("""
                public IActionResult Serve(Upload upload) => File(upload.Content, upload.ContentType);
                public IActionResult Create(UpstreamResponse response) => new FileStreamResult(response.Data, response.ContentType);
                """);
            (await ReportedLines(source, references)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0063_FileMethodOnUnrelatedType_NotFlagged()
        {
            const string Source = """
                using System.IO;

                public class Storage
                {
                    public object File(Stream stream, string contentType) => null;
                    public object Use(Stream stream, string contentType) => File(stream, contentType);
                }
                """;
            (await ReportedLines(Source, AspNetCoreStubs.BclReferences)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0063_RegressionUpstreamContentTypeServedInline_Flagged()
        {
            await AssertReportedAsMarked(Controller("""
                public IActionResult Download(UpstreamResponse response)
                {
                    var contentType = response.Headers["Content-Type"][0];
                    return new FileStreamResult(response.Data, contentType); // flagged
                }
                """));
        }

        [Test]
        public async Task AG0063_RegressionFallbackWithConstantTypeAndDownloadName_NotFlagged()
        {
            // The allow-list guard is not followed: the call it protects is still reported, and only the
            // fallback (constant type plus a download name) is accepted.
            await AssertReportedAsMarked(Controller("""
                private static readonly HashSet<string> InlineSafeContentTypes = new HashSet<string> { "image/png", "image/jpeg" };

                public IActionResult Download(UpstreamResponse response)
                {
                    var contentType = response.Headers["Content-Type"][0];
                    var mediaType = contentType?.Split(';')[0].Trim();
                    if (mediaType is not null && InlineSafeContentTypes.Contains(mediaType))
                        return new FileStreamResult(response.Data, contentType); // flagged
                    return new FileStreamResult(response.Data, "application/octet-stream")
                    { FileDownloadName = "file_123" };
                }
                """));
        }
    }
}
