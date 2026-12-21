using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Linq.Expressions;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Agoda.Analyzers.AgodaCustom;
using Agoda.Analyzers.Test.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using NUnit.Framework;
using Shouldly;

namespace Agoda.Analyzers.Test.AgodaCustom
{
    /// <summary>
    /// ASP.NET Core and FluentValidation are not referenced by the test project, so the fixtures are compiled against the
    /// signed ASP.NET Core stubs of <see cref="AspNetCoreStubs"/> and a small stub assembly named FluentValidation. The
    /// analyzer runs on that compilation with the .editorconfig options a test supplies.
    /// </summary>
    [TestFixture]
    internal class AG0064UnitTests
    {
        private static readonly MetadataReference AnnotationsReference =
            MetadataReference.CreateFromFile(typeof(MaxLengthAttribute).Assembly.Location);

        private static readonly MetadataReference ExpressionsReference =
            MetadataReference.CreateFromFile(typeof(Expression).Assembly.Location);

        private static readonly Lazy<MetadataReference> FluentValidationReference = new Lazy<MetadataReference>(
            () => AspNetCoreStubs.Library("FluentValidation", FluentValidationStub, null, ExpressionsReference));

        private const string Header = """
            using System;
            using System.Collections.Generic;
            using System.ComponentModel.DataAnnotations;
            using System.Linq;
            using System.Text.Json.Serialization;
            using FluentValidation;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Mvc.ModelBinding;

            """;

        // The attributes a serializer and a model binder read, named like the framework's.
        private const string FrameworkAttributeStubs = """

            namespace System.Text.Json.Serialization
            {
                public enum JsonIgnoreCondition { Never = 0, Always = 1, WhenWritingDefault = 2, WhenWritingNull = 3 }

                [System.AttributeUsage(System.AttributeTargets.Property)]
                public class JsonIgnoreAttribute : System.Attribute
                {
                    public JsonIgnoreCondition Condition { get; set; } = JsonIgnoreCondition.Always;
                }
            }

            namespace Microsoft.AspNetCore.Mvc.ModelBinding
            {
                [System.AttributeUsage(System.AttributeTargets.Property)]
                public class BindNeverAttribute : System.Attribute { }
            }
            """;

        // Only the members the fixtures call. The shapes follow FluentValidation: rules are written in a validator's
        // constructor on a chain that starts with RuleFor or RuleForEach.
        private const string FluentValidationStub = """
            namespace FluentValidation
            {
                using System;
                using System.Collections.Generic;
                using System.Linq.Expressions;

                public enum ApplyConditionTo { AllValidators, CurrentValidator }

                public interface IRuleBuilder<T, out TProperty> { }

                public interface IRuleBuilderOptions<T, out TProperty> : IRuleBuilder<T, TProperty> { }

                public interface IRuleBuilderInitial<T, out TProperty> : IRuleBuilder<T, TProperty> { }

                public interface IRuleBuilderInitialCollection<T, TElement> : IRuleBuilder<T, TElement> { }

                public interface IConditionBuilder
                {
                    void Otherwise(Action action);
                }

                // The signatures of FluentValidation 11: Length and MaximumLength are for strings only.
                public static class DefaultValidatorExtensions
                {
                    public static IRuleBuilderOptions<T, TProperty> NotEmpty<T, TProperty>(this IRuleBuilder<T, TProperty> ruleBuilder) => null;

                    public static IRuleBuilderOptions<T, TProperty> Must<T, TProperty>(this IRuleBuilder<T, TProperty> ruleBuilder, Func<TProperty, bool> predicate) => null;

                    public static IRuleBuilderOptions<T, TProperty> Must<T, TProperty>(this IRuleBuilder<T, TProperty> ruleBuilder, Func<T, TProperty, bool> predicate) => null;

                    public static IRuleBuilderOptions<T, TProperty> WithMessage<T, TProperty>(this IRuleBuilderOptions<T, TProperty> rule, string errorMessage) => null;

                    public static IRuleBuilderOptions<T, TProperty> When<T, TProperty>(
                        this IRuleBuilderOptions<T, TProperty> rule, Func<T, bool> predicate, ApplyConditionTo applyConditionTo = ApplyConditionTo.AllValidators) => null;

                    public static IRuleBuilderOptions<T, TProperty> Unless<T, TProperty>(
                        this IRuleBuilderOptions<T, TProperty> rule, Func<T, bool> predicate, ApplyConditionTo applyConditionTo = ApplyConditionTo.AllValidators) => null;

                    public static IRuleBuilderOptions<T, TProperty> GreaterThan<T, TProperty>(this IRuleBuilder<T, TProperty> ruleBuilder, TProperty valueToCompare)
                        where TProperty : IComparable<TProperty>, IComparable => null;

                    public static IRuleBuilderOptions<T, TProperty> GreaterThan<T, TProperty>(this IRuleBuilder<T, TProperty> ruleBuilder, Expression<Func<T, TProperty>> expression)
                        where TProperty : IComparable<TProperty>, IComparable => null;

                    public static IRuleBuilderOptions<T, TProperty> LessThan<T, TProperty>(this IRuleBuilder<T, TProperty> ruleBuilder, TProperty valueToCompare)
                        where TProperty : IComparable<TProperty>, IComparable => null;

                    public static IRuleBuilderOptions<T, TProperty> LessThan<T, TProperty>(this IRuleBuilder<T, TProperty> ruleBuilder, Expression<Func<T, TProperty>> expression)
                        where TProperty : IComparable<TProperty>, IComparable => null;

                    public static IRuleBuilderOptions<T, TProperty> LessThanOrEqualTo<T, TProperty>(this IRuleBuilder<T, TProperty> ruleBuilder, TProperty valueToCompare)
                        where TProperty : IComparable<TProperty>, IComparable => null;

                    public static IRuleBuilderOptions<T, TProperty> LessThanOrEqualTo<T, TProperty>(this IRuleBuilder<T, TProperty> ruleBuilder, Expression<Func<T, TProperty>> expression)
                        where TProperty : IComparable<TProperty>, IComparable => null;

                    public static IRuleBuilderOptions<T, TProperty> InclusiveBetween<T, TProperty>(this IRuleBuilder<T, TProperty> ruleBuilder, TProperty from, TProperty to)
                        where TProperty : IComparable<TProperty>, IComparable => null;

                    public static IRuleBuilderOptions<T, TProperty> ExclusiveBetween<T, TProperty>(this IRuleBuilder<T, TProperty> ruleBuilder, TProperty from, TProperty to)
                        where TProperty : IComparable<TProperty>, IComparable => null;

                    // A collection extension in the style of FluentValidation add-ons: the maximum number of items.
                    public static IRuleBuilderOptions<T, TCollection> ListMaxLength<T, TCollection>(this IRuleBuilder<T, TCollection> ruleBuilder, int max)
                        where TCollection : System.Collections.IEnumerable => null;

                    public static IRuleBuilderOptions<T, string> MaximumLength<T>(this IRuleBuilder<T, string> ruleBuilder, int max) => null;

                    public static IRuleBuilderOptions<T, string> Length<T>(this IRuleBuilder<T, string> ruleBuilder, int min, int max) => null;
                }

                public abstract class AbstractValidator<T>
                {
                    public IRuleBuilderInitial<T, TProperty> RuleFor<TProperty>(Expression<Func<T, TProperty>> expression) => null;

                    public IRuleBuilderInitialCollection<T, TElement> RuleForEach<TElement>(Expression<Func<T, IEnumerable<TElement>>> expression) => null;

                    public IConditionBuilder When(Func<T, bool> predicate, Action action) => null;

                    public IConditionBuilder Unless(Func<T, bool> predicate, Action action) => null;

                    public void RuleSet(string ruleSetName, Action action) { }
                }
            }
            """;

        private const string BulkController = """

            namespace Fixture
            {
                [ApiController]
                public class ItemsController : ControllerBase
                {
                    [HttpPost]
                    public int Add([FromBody] BulkRequest request) => 0;
                }
            }
            """;

        private const string SearchController = """

            namespace Fixture
            {
                [ApiController]
                public class SearchController : ControllerBase
                {
                    [HttpPost]
                    public int Search([FromBody] SearchRequest request) => 0;
                }
            }
            """;

        private static string Source(string types, string controller = BulkController) =>
            Header + "namespace Fixture\n{\n" + types + "\n}\n" + controller + FrameworkAttributeStubs;

        private static async Task<List<Diagnostic>> RunAsync(string source, Dictionary<string, string> options = null, bool fluentValidation = true)
        {
            var references = fluentValidation
                ? new[] { AnnotationsReference, ExpressionsReference, FluentValidationReference.Value }
                : new[] { AnnotationsReference, ExpressionsReference };
            var compilation = AspNetCoreStubs.Compile(source, "AG0064Tests", references);
            var analyzerOptions = new AnalyzerOptions(
                ImmutableArray<AdditionalText>.Empty,
                new FakeOptionsProvider(options ?? new Dictionary<string, string>()));

            var all = await compilation
                .WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new AG0064RequestCollectionsAndDateRangesShouldBeBounded()), analyzerOptions)
                .GetAllDiagnosticsAsync();

            return all.Where(d => d.Id == AG0064RequestCollectionsAndDateRangesShouldBeBounded.DIAGNOSTIC_ID || d.Id == "AD0001").ToList();
        }

        // "Type.Member" of every AG0064 diagnostic, in source order. An analyzer failure (AD0001) fails the test.
        private static async Task<string[]> FlaggedAsync(string types, string controller = BulkController, Dictionary<string, string> options = null)
        {
            var diagnostics = await RunAsync(Source(types, controller), options);
            diagnostics.Where(d => d.Id == "AD0001").ShouldBeEmpty();
            return diagnostics
                .OrderBy(d => d.Location.SourceSpan.Start)
                .Select(d =>
                {
                    var match = Regex.Match(d.GetMessage(), "member '(?<member>[^']*)' of '(?<type>[^']*)'");
                    return match.Groups["type"].Value + "." + match.Groups["member"].Value;
                })
                .ToArray();
        }

        private static int LineOf(string source, string text) =>
            source.Split('\n').ToList().FindIndex(line => line.Contains(text));

        // ---------------------------------------------------------------- acceptance

        [Test]
        public async Task AG0064_UnboundedListOnFromBodyDto_Flagged()
        {
            var source = Source("""
                public class BulkRequest
                {
                    public List<long> RoomIds { get; set; }
                }
                """);
            var diagnostics = await RunAsync(source);

            diagnostics.Count.ShouldBe(1);
            diagnostics[0].Id.ShouldBe("AG0064");
            diagnostics[0].Severity.ShouldBe(DiagnosticSeverity.Warning);
            diagnostics[0].GetMessage().ShouldBe("Request member 'RoomIds' of 'BulkRequest' has no maximum item count, so a single request can make the service do an unbounded amount of work and slow it down or take it down for everyone. Set an upper bound with a validation attribute (for example [MaxLength] on a collection) or a validator rule. For more information, see https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0064.md");
            diagnostics[0].Location.GetLineSpan().StartLinePosition.Line.ShouldBe(LineOf(source, "RoomIds"));
            diagnostics[0].Descriptor.Category.ShouldBe("Agoda.CSharp.SecurityRules");
            diagnostics[0].Descriptor.IsEnabledByDefault.ShouldBeTrue();
            diagnostics[0].Descriptor.HelpLinkUri.ShouldBe("https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0064.md");
            diagnostics[0].Properties.ContainsKey(AnalyzerConstants.KEY_TECH_DEBT_IN_MINUTES).ShouldBeTrue();
        }

        [Test]
        public async Task AG0064_MaxLengthAttribute_NotFlagged()
        {
            (await FlaggedAsync("""
                public class BulkRequest
                {
                    [MaxLength(200)]
                    public List<long> RoomIds { get; set; }
                }
                """)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0064_FluentValidatorBound_NotFlagged()
        {
            (await FlaggedAsync("""
                public class BulkRequest
                {
                    public List<long> RoomIds { get; set; }
                }

                public class BulkRequestValidator : AbstractValidator<BulkRequest>
                {
                    public BulkRequestValidator()
                    {
                        RuleFor(x => x.RoomIds).NotEmpty().Must(list => list.Count <= 200);
                    }
                }
                """)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0064_DateRangeWithoutSpan_Flagged()
        {
            var source = Source("""
                public class SearchRequest
                {
                    public DateTime From { get; set; }
                    public DateTime To { get; set; }
                }
                """, SearchController);
            var diagnostics = await RunAsync(source);

            diagnostics.Count.ShouldBe(1);
            diagnostics[0].GetMessage().ShouldBe("Request member 'To' of 'SearchRequest' has no maximum date span from 'From', so a single request can make the service do an unbounded amount of work and slow it down or take it down for everyone. Set an upper bound with a validation attribute (for example [MaxLength] on a collection) or a validator rule. For more information, see https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0064.md");
            diagnostics[0].Location.GetLineSpan().StartLinePosition.Line.ShouldBe(LineOf(source, "DateTime To"));
        }

        [Test]
        public async Task AG0064_DateRangeWithValidatorSpan_NotFlagged()
        {
            (await FlaggedAsync("""
                public class SearchRequest
                {
                    public DateTime From { get; set; }
                    public DateTime To { get; set; }
                }

                public class SearchRequestValidator : AbstractValidator<SearchRequest>
                {
                    public SearchRequestValidator()
                    {
                        RuleFor(x => x).Must(x => (x.To - x.From).TotalDays <= 31);
                    }
                }
                """, SearchController)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0064_NonRequestType_NotFlagged()
        {
            (await FlaggedAsync("""
                public class BulkRequest
                {
                    public int Id { get; set; }
                }

                public class ExportModel
                {
                    public List<long> RoomIds { get; set; }
                    public DateTime From { get; set; }
                    public DateTime To { get; set; }
                }
                """)).ShouldBeEmpty();
        }

        // ---------------------------------------------------------------- collections: what is flagged

        [Test]
        public async Task AG0064_CollectionShapes_Flagged()
        {
            (await FlaggedAsync("""
                public class BulkRequest
                {
                    public int[] A { get; set; }
                    public IEnumerable<string> B { get; set; }
                    public IReadOnlyList<int> C { get; init; }
                    public HashSet<int> D { get; set; }
                    public Dictionary<string, int> E { get; set; }
                    public ISet<int> F { get; set; }
                    public ICollection<Row> G { get; set; }
                }

                public class Row { public int Id { get; set; } }
                """)).ShouldBe(new[]
            {
                "BulkRequest.A", "BulkRequest.B", "BulkRequest.C", "BulkRequest.D", "BulkRequest.E", "BulkRequest.F", "BulkRequest.G",
            });
        }

        [Test]
        public async Task AG0064_NotCollections_NotFlagged()
        {
            (await FlaggedAsync("""
                public class BulkRequest
                {
                    public string Name { get; set; }
                    public byte[] Payload { get; set; }
                    public int Count { get; set; }
                    public Row Single { get; set; }
                    public Microsoft.AspNetCore.Http.IFormFileCollection Files { get; set; }
                }

                public class Row { public int Id { get; set; } }
                """)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0064_MembersAClientCannotSet_NotFlagged()
        {
            (await FlaggedAsync("""
                public class BulkRequest
                {
                    public List<int> GetOnly { get; } = new List<int>();
                    public List<int> PrivateSet { get; private set; }
                    internal List<int> Internal { get; set; }
                    public static List<int> Static { get; set; }
                    public List<int> Field;
                }
                """)).ShouldBeEmpty();
        }

        private static string RequestWithAttribute(string attribute) => """
            public class BulkRequest
            {
                ATTRIBUTE
                public List<int> Ids { get; set; }
            }
            """.Replace("ATTRIBUTE", attribute);

        private static string ControllerFor(string source) => source switch
        {
            "body" => """

                namespace Fixture
                {
                    [ApiController]
                    public class ItemsController : ControllerBase
                    {
                        [HttpPost] public int Add([FromBody] BulkRequest request) => 0;
                    }
                }
                """,
            "inferred" => """

                namespace Fixture
                {
                    [ApiController]
                    public class ItemsController : ControllerBase
                    {
                        [HttpPost] public int Add(BulkRequest request) => 0;
                    }
                }
                """,
            "query" => """

                namespace Fixture
                {
                    [ApiController]
                    public class ItemsController : ControllerBase
                    {
                        [HttpGet] public int Get([FromQuery] BulkRequest request) => 0;
                    }
                }
                """,
            "form" => """

                namespace Fixture
                {
                    public class ItemsController : ControllerBase
                    {
                        public int Post([FromForm] BulkRequest request) => 0;
                    }
                }
                """,
            "plain" => """

                namespace Fixture
                {
                    public class ItemsController : ControllerBase
                    {
                        public int Post(BulkRequest request) => 0;
                    }
                }
                """,
            _ => """

                namespace Fixture
                {
                    [ApiController]
                    public class ItemsController : ControllerBase
                    {
                        [HttpPost] public int Add([FromBody] BulkRequest request) => 0;
                        [HttpGet] public int Get([FromQuery] BulkRequest request) => 0;
                    }
                }
                """,
        };

        // [JsonIgnore] keeps a member out of the JSON body only, and only without a condition or with Always.
        // [BindNever] keeps it out of model binding (query, form) only. A type read both ways needs both.
        [TestCase("[JsonIgnore]", "body", false)]
        [TestCase("[JsonIgnore(Condition = JsonIgnoreCondition.Always)]", "body", false)]
        [TestCase("[JsonIgnore]", "inferred", false)]
        [TestCase("[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]", "body", true)]
        [TestCase("[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]", "body", true)]
        [TestCase("[JsonIgnore(Condition = JsonIgnoreCondition.Never)]", "body", true)]
        [TestCase("[BindNever]", "body", true)]
        [TestCase("[BindNever]", "inferred", true)]
        [TestCase("[JsonIgnore, BindNever]", "body", false)]
        [TestCase("[JsonIgnore]", "query", true)]
        [TestCase("[JsonIgnore(Condition = JsonIgnoreCondition.Always)]", "query", true)]
        [TestCase("[BindNever]", "query", false)]
        [TestCase("[BindNever]", "form", false)]
        [TestCase("[BindNever]", "plain", false)]
        [TestCase("[JsonIgnore]", "plain", true)]
        [TestCase("[JsonIgnore, BindNever]", "query", false)]
        [TestCase("[JsonIgnore]", "both", true)]
        [TestCase("[JsonIgnore(Condition = JsonIgnoreCondition.Always)]", "both", true)]
        [TestCase("[BindNever]", "both", true)]
        [TestCase("[JsonIgnore, BindNever]", "both", false)]
        [TestCase("[JsonIgnore(Condition = JsonIgnoreCondition.Always), BindNever]", "both", false)]
        [TestCase("[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), BindNever]", "both", true)]
        public async Task AG0064_IgnoreAttributes_JudgedPerBindingSource(string attribute, string source, bool flagged)
        {
            var result = await FlaggedAsync(RequestWithAttribute(attribute), ControllerFor(source));

            result.ShouldBe(flagged ? new[] { "BulkRequest.Ids" } : new string[0]);
        }

        [Test]
        public async Task AG0064_LookAlikeIgnoreAttributes_StillFlagged()
        {
            // Attributes are matched by symbol: a type with the same name in the analysed code is not the framework's.
            (await FlaggedAsync("""
                public class JsonIgnoreAttribute : Attribute { }
                public class BindNeverAttribute : Attribute { }

                public class BulkRequest
                {
                    [JsonIgnore] public List<int> A { get; set; }
                    [BindNever] public List<int> B { get; set; }
                }
                """)).ShouldBe(new[] { "BulkRequest.A", "BulkRequest.B" });
        }

        [Test]
        public async Task AG0064_InitAccessorAndPositionalRecord_Flagged()
        {
            (await FlaggedAsync("""
                public record BulkRequest(List<int> Ids, int Page)
                {
                    public List<string> Names { get; init; }
                }
                """)).ShouldBe(new[] { "BulkRequest.Ids", "BulkRequest.Names" });
        }

        [Test]
        public async Task AG0064_PositionalRecordParameterWithMaxLength_NotFlagged()
        {
            (await FlaggedAsync("""
                public record BulkRequest([property: MaxLength(5)] List<int> Ids, [MaxLength(5)] List<int> Other);
                """)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0064_NestedAndInheritedMembers_Flagged()
        {
            (await FlaggedAsync("""
                public class BaseRequest
                {
                    public List<int> Inherited { get; set; }
                }

                public class BulkRequest : BaseRequest
                {
                    public Nested Inner { get; set; }
                    public List<Nested> Many { get; set; }
                }

                public class Nested
                {
                    public List<string> Tags { get; set; }
                }
                """)).ShouldBe(new[] { "BulkRequest.Inherited", "BulkRequest.Many", "Nested.Tags" });
        }

        [Test]
        public async Task AG0064_OverriddenMember_ReportedOnTheOverride()
        {
            (await FlaggedAsync("""
                public class BaseRequest
                {
                    public virtual List<int> Ids { get; set; }
                }

                public class BulkRequest : BaseRequest
                {
                    public override List<int> Ids { get; set; }
                }
                """)).ShouldBe(new[] { "BulkRequest.Ids" });
        }

        [Test]
        public async Task AG0064_FromQueryCollection_Flagged()
        {
            (await FlaggedAsync("""
                public class ListQuery
                {
                    public List<int> Ids { get; set; }
                }
                """, """

                namespace Fixture
                {
                    public class ItemsController : ControllerBase
                    {
                        public int Get([FromQuery] ListQuery query) => 0;
                    }
                }
                """)).ShouldBe(new[] { "ListQuery.Ids" });
        }

        [Test]
        public async Task AG0064_TypeSharedByTwoActions_ReportedOnce()
        {
            (await FlaggedAsync("""
                public class BulkRequest
                {
                    public List<int> Ids { get; set; }
                }
                """, """

                namespace Fixture
                {
                    [ApiController]
                    public class ItemsController : ControllerBase
                    {
                        [HttpPost] public int Add([FromBody] BulkRequest request) => 0;
                        [HttpPut] public int Replace([FromBody] BulkRequest request) => 0;
                    }

                    [ApiController]
                    public class OtherController : ControllerBase
                    {
                        [HttpPost] public int Add([FromBody] List<BulkRequest> requests) => 0;
                    }
                }
                """)).ShouldBe(new[] { "BulkRequest.Ids" });
        }

        [Test]
        public async Task AG0064_ServiceParameter_NotFlagged()
        {
            (await FlaggedAsync("""
                public class ItemService
                {
                    public List<int> Ids { get; set; }
                }

                public class BulkRequest
                {
                    public int Id { get; set; }
                }
                """, """

                namespace Fixture
                {
                    [ApiController]
                    public class ItemsController : ControllerBase
                    {
                        [HttpPost] public int Add([FromBody] BulkRequest request, [FromServices] ItemService service) => 0;
                    }
                }
                """)).ShouldBeEmpty();
        }

        // ---------------------------------------------------------------- collections: DataAnnotations bounds

        [TestCase("[Length(1, 50)]")]
        [TestCase("[MaxLength(50)]")]
        [TestCase("[MaxLength(0)]")]
        [TestCase("[Required, MaxLength(50)]")]
        [TestCase("[LimitedLength(50)]")]
        public async Task AG0064_DataAnnotationsMaximum_NotFlagged(string attribute)
        {
            (await FlaggedAsync("""
                public class LimitedLengthAttribute : MaxLengthAttribute
                {
                    public LimitedLengthAttribute(int length) : base(length) { }
                }

                public class BulkRequest
                {
                    ATTRIBUTE
                    public List<long> RoomIds { get; set; }
                }
                """.Replace("ATTRIBUTE", attribute))).ShouldBeEmpty();
        }

        [TestCase("[MaxLength]")]
        [TestCase("[MaxLength(-1)]")]
        [TestCase("[Range(1, 50)]")]
        [TestCase("[Range(0, 50)]")]
        [TestCase("[Required]")]
        [TestCase("[StringLength(5)]")]
        [TestCase("[MinLength(5)]")]
        public async Task AG0064_AttributeWithoutAMaximumCount_Flagged(string attribute)
        {
            (await FlaggedAsync("""
                public class BulkRequest
                {
                    ATTRIBUTE
                    public List<long> RoomIds { get; set; }
                }
                """.Replace("ATTRIBUTE", attribute))).ShouldBe(new[] { "BulkRequest.RoomIds" });
        }

        [Test]
        public async Task AG0064_LookAlikeMaxLength_Flagged()
        {
            // A MaxLength attribute that is not the DataAnnotations one is not a bound.
            (await FlaggedAsync("""
                public class MaxLengthAttribute : Attribute
                {
                    public MaxLengthAttribute(int length) { }
                }

                public class BulkRequest
                {
                    [MaxLength(5)] public List<long> B { get; set; }
                }
                """)).ShouldBe(new[] { "BulkRequest.B" });
        }

        // ---------------------------------------------------------------- collections: validator bounds

        private static string BulkWith(string rules, string members = "") => $$"""
            public class BulkRequest
            {
                public List<long> RoomIds { get; set; }
                public List<long> Other { get; set; }
                public int MaxCount { get; set; }
                public bool Flag { get; set; }
            }

            public class BulkRequestValidator : AbstractValidator<BulkRequest>
            {
                private const int Limit = 200;
                private static readonly int MaxItems = 200;
                private readonly int _max = 200;

                public BulkRequestValidator()
                {
                    {{rules}}
                }

                private static bool WithinLimit(List<long> list) => list.Count <= 100;
                private static bool NotEmptyList(List<long> list) => list.Count > 0;
                {{members}}
            }
            """;

        [TestCase("RuleFor(x => x.RoomIds).NotEmpty().Must(list => list.Count <= 200);")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Count() <= 200);")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => 200 >= list.Count);")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Count < 201);")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Count <= 1);")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Count < 2);")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Count == 0);")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => !(list.Count > 200));")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Count <= 200 && list.All(i => i > 0));")]
        [TestCase("RuleFor(x => x.RoomIds).Must((request, list) => list.Count <= Math.Max(Limit, 10));")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Count <= MaxItems);")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Count <= _max);")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => { return list.Count <= 200; });")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => { if (list.Count > 200) return false; return list.Count < 100; });")]
        [TestCase("RuleFor(x => x.RoomIds).Must(WithinLimit);")]
        [TestCase("RuleFor(x => x.RoomIds).Must((request, list) => request.RoomIds.Count <= 200);")]
        [TestCase("RuleFor(x => x.RoomIds.Count).LessThanOrEqualTo(200);")]
        [TestCase("RuleFor(x => x.RoomIds.Count()).InclusiveBetween(1, 200);")]
        [TestCase("RuleFor(x => x.RoomIds.Count).LessThan(Limit);")]
        [TestCase("RuleFor(x => x.RoomIds.Count).ExclusiveBetween(0, 201);")]
        [TestCase("this.RuleFor(x => x.RoomIds).Must(list => list.Count <= 200).WithMessage(\"too many\");")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Count <= 200).NotEmpty().When(x => x.Flag, ApplyConditionTo.CurrentValidator);")]
        public async Task AG0064_ValidatorCeilingOnTheTotalCount_NotFlagged(string rule)
        {
            // Other has no rule: it is the only member that is reported.
            (await FlaggedAsync(BulkWith(rule))).ShouldBe(new[] { "BulkRequest.Other" });
        }

        [TestCase("RuleFor(x => x.RoomIds).NotEmpty();")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Take(201).Count() <= 200);")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Take(200).Count() <= 200);")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Skip(1).Count() <= 200);")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.ToList().Count <= 200);")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Count <= 200).When(x => x.Flag, ApplyConditionTo.CurrentValidator);")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Count <= 200).WithMessage(\"too many\").When(x => x.Flag, ApplyConditionTo.CurrentValidator);")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Count <= 200).When(x => x.Flag, ApplyConditionTo.AllValidators);")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Count <= 200).Unless(x => x.Flag);")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Count <= 200).Unless(x => x.Flag, ApplyConditionTo.CurrentValidator);")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Count <= 200).NotEmpty().When(x => x.Flag);")]
        [TestCase("Unless(x => x.Flag, () => { RuleFor(x => x.RoomIds).Must(list => list.Count <= 200); });")]
        [TestCase("RuleSet(\"strict\", () => { RuleFor(x => x.RoomIds).Must(list => list.Count <= 200); });")]
        [TestCase("When(x => x.Flag, () => { }).Otherwise(() => { RuleFor(x => x.RoomIds).Must(list => list.Count <= 200); });")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Count > 0);")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Count >= 1);")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Count(i => i > 0) <= 200);")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Where(i => i > 0).Count() <= 200);")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Distinct().Count() == list.Count);")]
        [TestCase("RuleFor(x => x.RoomIds).Must((request, list) => list.Count <= request.Other.Count);")]
        [TestCase("RuleFor(x => x.RoomIds).Must((request, list) => list.Count <= Math.Max(request.Other.Count, 10));")]
        [TestCase("RuleFor(x => x.RoomIds).Must((request, list) => list.Count <= request.MaxCount);")]
        [TestCase("RuleFor(x => x.RoomIds).Must((request, list) => list.Count <= 200 || request.Flag);")]
        [TestCase("RuleFor(x => x.RoomIds).Must((request, list) => request.Flag ? list.Count <= 200 : true);")]
        [TestCase("RuleFor(x => x.RoomIds).Must((request, list) => { if (request.Flag) return true; return list.Count <= 200; });")]
        [TestCase("RuleFor(x => x.RoomIds).Must(NotEmptyList);")]
        [TestCase("RuleFor(x => x.RoomIds.Count).GreaterThan(0);")]
        [TestCase("RuleFor(x => x.RoomIds.Count).LessThanOrEqualTo(x => x.Other.Count);")]
        [TestCase("RuleFor(x => x.RoomIds.Count).LessThanOrEqualTo(x => x.MaxCount);")]
        [TestCase("RuleForEach(x => x.RoomIds).Must(id => id > 0);")]
        [TestCase("RuleFor(x => x.Other).Must(list => list.Count <= 200);")]
        [TestCase("RuleFor(x => x.RoomIds).Must(list => list.Count <= 200).When(x => x.Flag);")]
        [TestCase("When(x => x.Flag, () => { RuleFor(x => x.RoomIds).Must(list => list.Count <= 200); });")]
        [TestCase("if (_max > 0) { RuleFor(x => x.RoomIds).Must(list => list.Count <= 200); }")]
        [TestCase("if (_max > 0) { } else { RuleFor(x => x.RoomIds).Must(list => list.Count <= 200); }")]
        public async Task AG0064_ValidatorWithoutACeilingOnTheTotalCount_Flagged(string rule)
        {
            (await FlaggedAsync(BulkWith(rule))).ShouldContain("BulkRequest.RoomIds");
        }

        [Test]
        public async Task AG0064_ValidatorBoundOnAnotherMember_OnlyThatMemberNotFlagged()
        {
            (await FlaggedAsync(BulkWith("RuleFor(x => x.Other).Must(list => list.Count <= 200);")))
                .ShouldBe(new[] { "BulkRequest.RoomIds" });
        }

        [Test]
        public async Task AG0064_ValidatorOfAnotherType_DoesNotBoundTheMember()
        {
            (await FlaggedAsync("""
                public class BulkRequest
                {
                    public List<long> RoomIds { get; set; }
                }

                public class OtherRequest
                {
                    public List<long> RoomIds { get; set; }
                }

                public class OtherRequestValidator : AbstractValidator<OtherRequest>
                {
                    public OtherRequestValidator()
                    {
                        RuleFor(x => x.RoomIds).Must(list => list.Count <= 200);
                    }
                }
                """)).ShouldBe(new[] { "BulkRequest.RoomIds" });
        }

        [Test]
        public async Task AG0064_ValidatorForOneSibling_DoesNotSilenceTheOtherThatInheritsTheMember()
        {
            const string types = """
                public class BaseRequest
                {
                    public List<int> Items { get; set; }
                }

                public class SearchRequest : BaseRequest { }

                public class ExportRequest : BaseRequest { }

                public class SearchRequestValidator : AbstractValidator<SearchRequest>
                {
                    public SearchRequestValidator()
                    {
                        RuleFor(x => x.Items).Must(list => list.Count <= 100);
                    }
                }
                """;

            const string controller = """

                namespace Fixture
                {
                    [ApiController]
                    public class ItemsController : ControllerBase
                    {
                        [HttpPost] public int Search([FromBody] SearchRequest request) => 0;
                        [HttpPut] public int Export([FromBody] ExportRequest request) => 0;
                    }
                }
                """;

            (await FlaggedAsync(types, controller)).ShouldBe(new[] { "ExportRequest.Items" });

            (await FlaggedAsync(types + """

                public class ExportRequestValidator : AbstractValidator<ExportRequest>
                {
                    public ExportRequestValidator()
                    {
                        RuleFor(x => x.Items).Must(list => list.Count <= 100);
                    }
                }
                """, controller)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0064_ValidatorForTheBaseType_BoundsTheTypesThatDeriveFromIt()
        {
            (await FlaggedAsync("""
                public class BaseRequest
                {
                    public List<int> Items { get; set; }
                }

                public class SearchRequest : BaseRequest { }

                public class BaseRequestValidator : AbstractValidator<BaseRequest>
                {
                    public BaseRequestValidator()
                    {
                        RuleFor(x => x.Items).Must(list => list.Count <= 100);
                    }
                }
                """, """

                namespace Fixture
                {
                    [ApiController]
                    public class ItemsController : ControllerBase
                    {
                        [HttpPost] public int Search([FromBody] SearchRequest request) => 0;
                    }
                }
                """)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0064_CountCheckOutsideAValidator_StillFlagged()
        {
            // A check inside the action or a service is not recognised: the rule asks for a declared bound.
            (await FlaggedAsync("""
                public class BulkRequest
                {
                    public List<long> RoomIds { get; set; }
                }
                """, """

                namespace Fixture
                {
                    [ApiController]
                    public class ItemsController : ControllerBase
                    {
                        [HttpPost]
                        public int Add([FromBody] BulkRequest request)
                        {
                            if (request.RoomIds?.Count() > 100)
                                return 400;
                            return 0;
                        }
                    }
                }
                """)).ShouldBe(new[] { "BulkRequest.RoomIds" });
        }

        [Test]
        public async Task AG0064_ValidatorInheritedFromAnotherValidator_Recognised()
        {
            (await FlaggedAsync("""
                public class BulkRequest
                {
                    public List<long> RoomIds { get; set; }
                }

                public abstract class BaseValidator<T> : AbstractValidator<T> { }

                public class BulkRequestValidator : BaseValidator<BulkRequest>
                {
                    public BulkRequestValidator()
                    {
                        RuleFor(x => x.RoomIds).Must(list => list.Count <= 200);
                    }
                }
                """)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0064_LookAlikeChainMethodsAfterTheRealRuleFor_DoNotCount()
        {
            // FluentValidation's Length and MaximumLength are for strings. Methods with the same names declared in the
            // analysed code are not FluentValidation's, and a collection is not bounded by them.
            var types = BulkWith("""
                RuleFor(x => x.RoomIds).Length(1, 5);
                RuleFor(x => x.Other).MaximumLength(5);
                """) + """

                public static class LookAlikeExtensions
                {
                    public static IRuleBuilderOptions<T, P> Length<T, P>(this IRuleBuilder<T, P> builder, int minimum, int maximum) => null;
                    public static IRuleBuilderOptions<T, P> MaximumLength<T, P>(this IRuleBuilder<T, P> builder, int maximum) => null;
                }
                """;

            (await FlaggedAsync(types)).ShouldBe(new[] { "BulkRequest.RoomIds", "BulkRequest.Other" });
        }

        [Test]
        public async Task AG0064_RuleForHiddenWithNewOnAValidatorSubtype_DoesNotCount()
        {
            // A real AbstractValidator<T> subtype that hides RuleFor: the rule chain starts at the hiding method, which is not
            // FluentValidation's, so neither its Must nor its own Length and MaximumLength bound anything.
            (await FlaggedAsync("""
                public class BulkRequest
                {
                    public List<long> RoomIds { get; set; }
                    public List<long> Other { get; set; }
                }

                public class CustomBuilder<T, P>
                {
                    public CustomBuilder<T, P> Must(Func<P, bool> predicate) => this;
                    public CustomBuilder<T, P> Length(int minimum, int maximum) => this;
                    public CustomBuilder<T, P> MaximumLength(int maximum) => this;
                }

                public abstract class HidingValidator<T> : AbstractValidator<T>
                {
                    public new CustomBuilder<T, P> RuleFor<P>(System.Linq.Expressions.Expression<Func<T, P>> expression) => new CustomBuilder<T, P>();
                }

                public class BulkRequestValidator : HidingValidator<BulkRequest>
                {
                    public BulkRequestValidator()
                    {
                        RuleFor(x => x.RoomIds).Must(list => list.Count <= 200);
                        RuleFor(x => x.Other).Length(1, 5).MaximumLength(5);
                    }
                }
                """)).ShouldBe(new[] { "BulkRequest.RoomIds", "BulkRequest.Other" });
        }

        [Test]
        public async Task AG0064_CountsOfCustomCollectionTypes_JudgedBySymbol()
        {
            // Array.Length, ICollection<T>.Count and IReadOnlyCollection<T>.Count (and what implements them) and
            // Enumerable.Count() bound a collection. A Count or Length property of a type that is not a collection does not.
            (await FlaggedAsync("""
                public class Bag : IEnumerable<int>
                {
                    public int Count => 0;
                    public int Length => 0;
                    public IEnumerator<int> GetEnumerator() => null;
                    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => null;
                }

                public class Counted : IReadOnlyCollection<int>
                {
                    public int Count => 0;
                    public IEnumerator<int> GetEnumerator() => null;
                    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => null;
                }

                public class ShapeRequest
                {
                    public int[] Array { get; set; }
                    public IReadOnlyList<int> ReadOnly { get; set; }
                    public IEnumerable<int> Sequence { get; set; }
                    public Counted Implementing { get; set; }
                    public Bag CustomCount { get; set; }
                    public Bag CustomLength { get; set; }
                    public HashSet<int> Set { get; set; }
                }

                public class ShapeRequestValidator : AbstractValidator<ShapeRequest>
                {
                    public ShapeRequestValidator()
                    {
                        RuleFor(x => x.Array).Must(a => a.Length <= 5);
                        RuleFor(x => x.ReadOnly).Must(l => l.Count <= 5);
                        RuleFor(x => x.Sequence).Must(s => s.Count() <= 5);
                        RuleFor(x => x.Implementing).Must(c => c.Count <= 5);
                        RuleFor(x => x.CustomCount).Must(b => b.Count <= 5);
                        RuleFor(x => x.CustomLength).Must(b => b.Length <= 5);
                        RuleFor(x => x.Set).Must(s => s.Count <= 5);
                    }
                }
                """, """

                namespace Fixture
                {
                    [ApiController]
                    public class ItemsController : ControllerBase
                    {
                        [HttpPost] public int Add([FromBody] ShapeRequest request) => 0;
                    }
                }
                """)).ShouldBe(new[] { "ShapeRequest.CustomCount", "ShapeRequest.CustomLength" });
        }

        [Test]
        public async Task AG0064_ValidatorForOneConstructedType_DoesNotSilenceAnotherConstruction()
        {
            const string types = """
                public class Envelope<TFilter>
                {
                    public List<int> Ids { get; set; }
                    public TFilter Filter { get; set; }
                }

                public class SearchFilter { public int Page { get; set; } }

                public class ExportFilter { public int Page { get; set; } }

                public class SearchValidator : AbstractValidator<Envelope<SearchFilter>>
                {
                    public SearchValidator()
                    {
                        RuleFor(x => x.Ids).Must(list => list.Count <= 100);
                    }
                }
                """;

            const string controller = """

                namespace Fixture
                {
                    [ApiController]
                    public class ItemsController : ControllerBase
                    {
                        [HttpPost] public int Search([FromBody] Envelope<SearchFilter> request) => 0;
                        [HttpPut] public int Export([FromBody] Envelope<ExportFilter> request) => 0;
                    }
                }
                """;

            // Ids of Envelope<ExportFilter> has no bound.
            (await FlaggedAsync(types, controller)).ShouldBe(new[] { "Envelope.Ids" });

            (await FlaggedAsync(types, controller.Replace("Envelope<ExportFilter> request", "Envelope<SearchFilter> other")))
                .ShouldBeEmpty();

            (await FlaggedAsync(types + """

                public class ExportValidator : AbstractValidator<Envelope<ExportFilter>>
                {
                    public ExportValidator()
                    {
                        RuleFor(x => x.Ids).Must(list => list.Count <= 100);
                    }
                }
                """, controller)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0064_StaticEnumerableCount_NotFlagged()
        {
            // Enumerable.Count(list): the source is the first argument, not the type before the dot.
            (await FlaggedAsync("""
                public class BulkRequest
                {
                    public List<long> RoomIds { get; set; }
                }

                public class BulkRequestValidator : AbstractValidator<BulkRequest>
                {
                    public BulkRequestValidator()
                    {
                        RuleFor(x => x.RoomIds).Must(list => Enumerable.Count(list) <= 200);
                    }
                }
                """)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0064_SelectorReadingAnotherObject_DoesNotCreditTheRequest()
        {
            // The selector's parameter is not the receiver: the rule is about the field, not about the validated request.
            (await FlaggedAsync("""
                public class BulkRequest
                {
                    public List<long> RoomIds { get; set; }
                }

                public class BulkRequestValidator : AbstractValidator<BulkRequest>
                {
                    private readonly BulkRequest other = new BulkRequest();

                    public BulkRequestValidator()
                    {
                        RuleFor(_ => other.RoomIds).Must(list => list.Count <= 200);
                    }
                }
                """)).ShouldBe(new[] { "BulkRequest.RoomIds" });
        }

        [Test]
        public async Task AG0064_TypeBehindAnIgnoredMember_IsNotChecked()
        {
            // Child is below a member the serializer skips, and so is Grandchild below it: neither is read from the body.
            (await FlaggedAsync("""
                public class BulkRequest
                {
                    [JsonIgnore] public Child Child { get; set; }
                }

                public class Child
                {
                    public List<int> Items { get; set; }
                    public Grandchild Grandchild { get; set; }
                }

                public class Grandchild
                {
                    public List<int> Tags { get; set; }
                }
                """)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0064_ConditionPassedAsAConstant_IsReadByValue()
        {
            // A const field and a const local that equal ApplyConditionTo.CurrentValidator condition the last validator only.
            (await FlaggedAsync("""
                public class BulkRequest
                {
                    public List<long> RoomIds { get; set; }
                    public List<long> Other { get; set; }
                    public bool Flag { get; set; }
                }

                public class BulkRequestValidator : AbstractValidator<BulkRequest>
                {
                    private const ApplyConditionTo FieldMode = ApplyConditionTo.CurrentValidator;

                    public BulkRequestValidator()
                    {
                        const ApplyConditionTo localMode = ApplyConditionTo.CurrentValidator;
                        RuleFor(x => x.RoomIds).Must(list => list.Count <= 200).NotEmpty().When(x => x.Flag, FieldMode);
                        RuleFor(x => x.Other).Must(list => list.Count <= 200).NotEmpty().When(x => x.Flag, localMode);
                    }
                }
                """)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0064_ListMaxLengthExtension_BoundsTheCollection()
        {
            // A FluentValidation collection extension, matched by symbol, with a ceiling that does not depend on the request.
            (await FlaggedAsync(BulkWith("""
                RuleFor(x => x.RoomIds).ListMaxLength(200);
                RuleFor(x => x.Other).ListMaxLength(MaxItems);
                """))).ShouldBeEmpty();

            // A maximum read from a request is not a ceiling.
            (await FlaggedAsync(BulkWith("""
                RuleFor(x => x.RoomIds).ListMaxLength(200);
                RuleFor(x => x.Other).ListMaxLength(new BulkRequest().MaxCount);
                """))).ShouldBe(new[] { "BulkRequest.Other" });
        }

        [Test]
        public async Task AG0064_RuleForOnAnotherBaseClass_DoesNotCount()
        {
            (await FlaggedAsync("""
                public class BulkRequest
                {
                    public List<long> RoomIds { get; set; }
                }

                public abstract class OtherValidator<T>
                {
                    protected IRuleBuilder<T, P> RuleFor<P>(System.Linq.Expressions.Expression<Func<T, P>> expression) => null;
                }

                public class BulkRequestValidator : OtherValidator<BulkRequest>
                {
                    public BulkRequestValidator()
                    {
                        RuleFor(x => x.RoomIds).Must(list => list.Count <= 200);
                    }
                }
                """)).ShouldBe(new[] { "BulkRequest.RoomIds" });
        }

        [Test]
        public async Task AG0064_ValidatorBaseDeclaredInTheAnalysedCode_DoesNotCount()
        {
            (await FlaggedAsync("""
                public class BulkRequest
                {
                    public List<long> RoomIds { get; set; }
                }

                public abstract class AbstractValidator<T>
                {
                    protected IRuleBuilder<T, P> RuleFor<P>(System.Linq.Expressions.Expression<Func<T, P>> expression) => null;
                }

                public class BulkRequestValidator : AbstractValidator<BulkRequest>
                {
                    public BulkRequestValidator()
                    {
                        RuleFor(x => x.RoomIds).Must(list => list.Count <= 200);
                    }
                }
                """)).ShouldBe(new[] { "BulkRequest.RoomIds" });
        }

        [Test]
        public async Task AG0064_NoFluentValidationInTheCompilation_StillFlagsAndAcceptsAttributes()
        {
            var source = (Header + """
                namespace Fixture
                {
                    public class BulkRequest
                    {
                        public List<long> Unbounded { get; set; }
                        [MaxLength(5)] public List<long> Bounded { get; set; }
                    }

                    [ApiController]
                    public class ItemsController : ControllerBase
                    {
                        [HttpPost]
                        public int Add([FromBody] BulkRequest request) => 0;
                    }
                }
                """ + FrameworkAttributeStubs).Replace("using FluentValidation;", "");

            var diagnostics = await RunAsync(source, fluentValidation: false);

            diagnostics.Select(d => d.GetMessage()).ShouldBe(new[] { "Request member 'Unbounded' of 'BulkRequest' has no maximum item count, so a single request can make the service do an unbounded amount of work and slow it down or take it down for everyone. Set an upper bound with a validation attribute (for example [MaxLength] on a collection) or a validator rule. For more information, see https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0064.md" });
        }

        // ---------------------------------------------------------------- date ranges

        private const string DatesFixture = """
            public class SearchRequest
            {
                public DATE From { get; set; }
                public DATE To { get; set; }
            }
            """;

        [TestCase("DateTime")]
        [TestCase("DateTime?")]
        [TestCase("DateTimeOffset")]
        [TestCase("DateOnly")]
        [TestCase("DateOnly?")]
        public async Task AG0064_DatePairTypes_Flagged(string type)
        {
            (await FlaggedAsync(DatesFixture.Replace("DATE", type), SearchController)).ShouldBe(new[] { "SearchRequest.To" });
        }

        [Test]
        public async Task AG0064_LookAlikeDateType_NotAPair()
        {
            (await FlaggedAsync("""
                public struct DateOnly { }

                public class SearchRequest
                {
                    public DateOnly From { get; set; }
                    public DateOnly To { get; set; }
                }
                """, SearchController)).ShouldBeEmpty();
        }

        [TestCase("From", "To")]
        [TestCase("Start", "End")]
        [TestCase("StartDate", "EndDate")]
        [TestCase("FromDate", "ToDate")]
        [TestCase("CheckInFrom", "CheckInTo")]
        [TestCase("PeriodStart", "PeriodEnd")]
        public async Task AG0064_DatePairNames_Flagged(string start, string end)
        {
            (await FlaggedAsync($$"""
                public class SearchRequest
                {
                    public DateTime {{start}} { get; set; }
                    public DateTime {{end}} { get; set; }
                }
                """, SearchController)).ShouldBe(new[] { "SearchRequest." + end });
        }

        [TestCase("Created", "Updated")]
        [TestCase("StartDate", "EndTime")]
        [TestCase("From", "TotalDays")]
        [TestCase("Weekend", "Weekstart")]
        public async Task AG0064_DatesThatAreNotAPair_NotFlagged(string first, string second)
        {
            (await FlaggedAsync($$"""
                public class SearchRequest
                {
                    public DateTime {{first}} { get; set; }
                    public DateTime {{second}} { get; set; }
                }
                """, SearchController)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0064_SingleDateAndNonDateStartEnd_NotFlagged()
        {
            (await FlaggedAsync("""
                public class SearchRequest
                {
                    public DateTime From { get; set; }
                    public int Start { get; set; }
                    public int End { get; set; }
                    public string To { get; set; }
                }
                """, SearchController)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0064_DatePairOnAMemberAttribute_NotFlagged()
        {
            (await FlaggedAsync("""
                public class MaxDateSpanAttribute : Attribute
                {
                    public MaxDateSpanAttribute(int days) { }
                }

                public class SearchRequest
                {
                    public DateTime From { get; set; }
                    [MaxDateSpan(31)] public DateTime To { get; set; }
                }
                """, SearchController)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0064_DatePairOnATypeAttributeOrDerivedAttribute_NotFlagged()
        {
            (await FlaggedAsync("""
                public class MaxDateSpanAttribute : Attribute { }
                public class MonthSpanAttribute : MaxDateSpanAttribute { }

                [MaxDateSpan]
                public class SearchRequest
                {
                    public DateTime From { get; set; }
                    public DateTime To { get; set; }
                }

                [MonthSpan]
                public class OtherRequest
                {
                    public DateTime Start { get; set; }
                    public DateTime End { get; set; }
                }
                """, """

                namespace Fixture
                {
                    [ApiController]
                    public class SearchController : ControllerBase
                    {
                        [HttpPost] public int Search([FromBody] SearchRequest request) => 0;
                        [HttpPut] public int Other([FromBody] OtherRequest request) => 0;
                    }
                }
                """)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0064_ConfiguredSpanAttributeName_Recognised()
        {
            const string types = """
                public class WithinAttribute : Attribute { }

                public class SearchRequest
                {
                    public DateTime From { get; set; }
                    [Within] public DateTime To { get; set; }
                }
                """;

            (await FlaggedAsync(types, SearchController)).ShouldBe(new[] { "SearchRequest.To" });
            (await FlaggedAsync(types, SearchController, new Dictionary<string, string> { ["ag0064.max_span_attribute_names"] = "MaxDateSpan, Within" }))
                .ShouldBeEmpty();
            (await FlaggedAsync(types, SearchController, new Dictionary<string, string> { ["ag0064.max_span_attribute_names"] = "WithinAttribute" }))
                .ShouldBeEmpty();
        }

        [Test]
        public async Task AG0064_MalformedSpanAttributeOption_FallsBackToTheDefaultAndKeepsReporting()
        {
            var diagnostics = await RunAsync(
                Source("""
                    public class MaxDateSpanAttribute : Attribute { }
                    public class WithinAttribute : Attribute { }

                    public class SearchRequest
                    {
                        public DateTime From { get; set; }
                        public DateTime To { get; set; }
                    }

                    public class OtherRequest
                    {
                        public DateTime Start { get; set; }
                        [MaxDateSpan] public DateTime End { get; set; }
                        public DateTime CheckInFrom { get; set; }
                        [Within] public DateTime CheckInTo { get; set; }
                    }
                    """,
                    """

                    namespace Fixture
                    {
                        [ApiController]
                        public class SearchController : ControllerBase
                        {
                            [HttpPost] public int Search([FromBody] SearchRequest request) => 0;
                            [HttpPut] public int Other([FromBody] OtherRequest request) => 0;
                        }
                    }
                    """),
                new Dictionary<string, string> { ["ag0064.max_span_attribute_names"] = "Within,,Other" });

            diagnostics.Count(d => d.Id == "AD0001").ShouldBe(0);

            // The default name (MaxDateSpan) is used: only the pair with that attribute is accepted.
            diagnostics.Select(d => Regex.Match(d.GetMessage(), "member '(?<member>[^']*)'").Groups["member"].Value)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ShouldBe(new[] { "CheckInTo", "To" });
        }

        private static string SearchWith(string rules) => $$"""
            public class SearchRequest
            {
                public DateTime From { get; set; }
                public DateTime To { get; set; }
                public int MaxDays { get; set; }
                public bool IsAdmin { get; set; }
                public DateHolder Holder { get; set; }
            }

            public class DateHolder
            {
                public DateTime From { get; set; }
            }

            public class SearchRequestValidator : AbstractValidator<SearchRequest>
            {
                private const int MaxSpanDays = 31;
                private readonly int _maxDays = 31;

                public SearchRequestValidator()
                {
                    {{rules}}
                }

                private static bool HasShortSpan(SearchRequest request) => (request.To - request.From).TotalDays <= 31;
                private static bool IsWithinSpan(DateTime from, DateTime to) => (to - from).TotalDays <= 31;
            }
            """;

        [TestCase("RuleFor(x => x).Must(x => (x.To - x.From).TotalDays <= 31);")]
        [TestCase("RuleFor(x => x).Must(x => (x.To - x.From).TotalDays < 32);")]
        [TestCase("RuleFor(x => x).Must(x => x.To - x.From <= TimeSpan.FromDays(31));")]
        [TestCase("RuleFor(x => x).Must(x => x.To.Subtract(x.From).TotalDays <= 31);")]
        [TestCase("RuleFor(x => x).Must(x => (x.To.Date - x.From.Date).TotalDays <= MaxSpanDays);")]
        [TestCase("RuleFor(x => x).Must(x => (x.To - x.From).TotalHours <= 744);")]
        [TestCase("RuleFor(x => x).Must(x => x.To.Subtract(x.From) <= TimeSpan.FromDays(31));")]
        [TestCase("RuleFor(x => x).Must(x => 31 >= (x.To - x.From).TotalDays);")]
        [TestCase("RuleFor(x => x).Must(x => !((x.To - x.From).TotalDays > 31));")]
        [TestCase("RuleFor(x => x).Must(x => (x.To - x.From).TotalDays <= _maxDays);")]
        [TestCase("RuleFor(x => x).Must(x => (x.To - x.From).TotalDays <= 31 && !x.IsAdmin);")]
        [TestCase("RuleFor(x => x).Must(x => x.IsAdmin ? (x.To - x.From).TotalDays <= 31 : (x.To - x.From).TotalDays <= 7);")]
        [TestCase("RuleFor(x => x).Must(x => { return (x.To - x.From).TotalDays <= 31; });")]
        [TestCase("RuleFor(x => x).Must(HasShortSpan);")]
        [TestCase("RuleFor(x => x).Must(x => x.To <= x.From.AddDays(31));")]
        [TestCase("RuleFor(x => x).Must(x => x.From.AddMonths(1) >= x.To);")]
        [TestCase("RuleFor(x => x).Must(x => x.To < x.From.AddDays(MaxSpanDays));")]
        [TestCase("RuleFor(x => x.To).LessThanOrEqualTo(x => x.From.AddDays(31));")]
        [TestCase("RuleFor(x => x.To).LessThan(x => x.From.AddDays(31));")]
        [TestCase("RuleFor(x => x.To - x.From).LessThanOrEqualTo(TimeSpan.FromDays(31));")]
        public async Task AG0064_ValidatorUpperBoundOnTheSpan_NotFlagged(string rule)
        {
            (await FlaggedAsync(SearchWith(rule), SearchController)).ShouldBeEmpty();
        }

        [TestCase("RuleFor(x => x).Must(x => x.To - x.From > TimeSpan.Zero);")]
        [TestCase("RuleFor(x => x).Must(x => (x.To - x.From).Days <= 31);")]
        [TestCase("RuleFor(x => x).Must(x => (x.To - x.From).Hours < 5);")]
        [TestCase("RuleFor(x => x).Must(x => (x.To - x.From).Minutes <= 59);")]
        [TestCase("RuleFor(x => x).Must(x => (x.To.Date - x.From.Date).Days < MaxSpanDays);")]
        [TestCase("RuleFor(x => x).Must(x => (x.To - x.Holder.From).TotalDays <= 31);")]
        [TestCase("RuleFor(x => x).Must(x => x.To <= x.Holder.From.AddDays(31));")]
        [TestCase("RuleFor(x => x).Must(x => (x.To - x.From).TotalDays >= 1);")]
        [TestCase("RuleFor(x => x).Must(x => x.To > x.From);")]
        [TestCase("RuleFor(x => x).Must(x => x.To >= x.From);")]
        [TestCase("RuleFor(x => x).Must(x => x.To > x.From.AddDays(31));")]
        [TestCase("RuleFor(x => x).Must(x => x.To.Subtract(x.From) > TimeSpan.FromDays(31));")]
        [TestCase("RuleFor(x => x).Must(x => !((x.To - x.From).TotalDays <= 31));")]
        [TestCase("RuleFor(x => x).Must(x => (x.From - x.To).TotalDays <= 31);")]
        [TestCase("RuleFor(x => x).Must(x => x.From <= x.To.AddDays(31));")]
        [TestCase("RuleFor(x => x).Must(x => (x.To - x.From).TotalDays <= x.MaxDays);")]
        [TestCase("RuleFor(x => x).Must(x => (x.To - x.From).TotalDays <= 31 || x.IsAdmin);")]
        [TestCase("RuleFor(x => x).Must(x => { if (x.IsAdmin) return true; return (x.To - x.From).TotalDays <= 31; });")]
        [TestCase("RuleFor(x => x).Must(x => IsWithinSpan(x.From, x.To));")]
        [TestCase("RuleFor(x => x).Must(x => (x.To - x.From).TotalDays <= 31).When(x => x.IsAdmin);")]
        [TestCase("When(x => x.IsAdmin, () => { RuleFor(x => x).Must(x => (x.To - x.From).TotalDays <= 31); });")]
        [TestCase("RuleFor(x => x.To).GreaterThan(x => x.From.AddDays(1));")]
        [TestCase("RuleFor(x => x.To).GreaterThan(x => x.From);")]
        [TestCase("RuleFor(x => x.To).LessThanOrEqualTo(x => x.From.AddDays(x.MaxDays));")]
        [TestCase("RuleFor(x => x.To - x.From).GreaterThan(TimeSpan.Zero);")]
        [TestCase("RuleFor(x => x.To).NotEmpty();")]
        public async Task AG0064_ValidatorWithoutAnUpperBoundOnTheSpan_Flagged(string rule)
        {
            // The helpers in the fixture are declared but only the rule above can bound the pair.
            (await FlaggedAsync(SearchWith(rule), SearchController)).ShouldBe(new[] { "SearchRequest.To" });
        }

        [Test]
        public async Task AG0064_SpanCheckOutsideAValidator_StillFlagged()
        {
            (await FlaggedAsync("""
                public class SearchRequest
                {
                    public DateTime From { get; set; }
                    public DateTime To { get; set; }
                }
                """, """

                namespace Fixture
                {
                    [ApiController]
                    public class SearchController : ControllerBase
                    {
                        [HttpPost]
                        public int Search([FromBody] SearchRequest request)
                        {
                            if ((request.To - request.From).TotalDays > 31)
                                return 400;
                            return 0;
                        }
                    }
                }
                """)).ShouldBe(new[] { "SearchRequest.To" });
        }

        [Test]
        public async Task AG0064_DateRangesAndListInOneRequest_AllReported()
        {
            (await FlaggedAsync("""
                public class SearchRequest
                {
                    public List<int> Ids { get; set; }
                    public DateTime From { get; set; }
                    public DateTime To { get; set; }
                    public DateOnly CheckInStart { get; set; }
                    public DateOnly CheckInEnd { get; set; }
                }
                """, SearchController)).ShouldBe(new[] { "SearchRequest.Ids", "SearchRequest.To", "SearchRequest.CheckInEnd" });
        }

        private static string DaysWith(string rule) => $$"""
            public class DayRequest
            {
                public DateOnly CheckInStart { get; set; }
                public DateOnly CheckInEnd { get; set; }
            }

            public class DayRequestValidator : AbstractValidator<DayRequest>
            {
                public DayRequestValidator()
                {
                    {{rule}}
                }
            }
            """;

        private const string DayController = """

            namespace Fixture
            {
                [ApiController]
                public class DayController : ControllerBase
                {
                    [HttpPost] public int Search([FromBody] DayRequest request) => 0;
                }
            }
            """;

        [TestCase("RuleFor(x => x).Must(x => x.CheckInEnd.DayNumber - x.CheckInStart.DayNumber <= 31);")]
        [TestCase("RuleFor(x => x).Must(x => (x.CheckInEnd.DayNumber - x.CheckInStart.DayNumber) < 32);")]
        [TestCase("RuleFor(x => x).Must(x => 31 >= x.CheckInEnd.DayNumber - x.CheckInStart.DayNumber);")]
        [TestCase("RuleFor(x => x).Must(x => x.CheckInEnd <= x.CheckInStart.AddDays(31));")]
        public async Task AG0064_DateOnlyUpperBound_NotFlagged(string rule)
        {
            (await FlaggedAsync(DaysWith(rule), DayController)).ShouldBeEmpty();
        }

        [TestCase("RuleFor(x => x).Must(x => x.CheckInEnd.DayNumber - x.CheckInStart.DayNumber >= 1);")]
        [TestCase("RuleFor(x => x).Must(x => x.CheckInStart.DayNumber - x.CheckInEnd.DayNumber <= 31);")]
        [TestCase("RuleFor(x => x).Must(x => x.CheckInEnd.DayNumber <= 31);")]
        [TestCase("RuleFor(x => x).Must(x => x.CheckInEnd >= x.CheckInStart.AddDays(31));")]
        public async Task AG0064_DateOnlyWithoutAnUpperBound_Flagged(string rule)
        {
            (await FlaggedAsync(DaysWith(rule), DayController)).ShouldBe(new[] { "DayRequest.CheckInEnd" });
        }

        // ---------------------------------------------------------------- date ranges across a hierarchy

        private const string HierarchyController = """

            namespace Fixture
            {
                [ApiController]
                public class SearchController : ControllerBase
                {
                    [HttpPost] public int Search([FromBody] SearchRequest request) => 0;
                    [HttpPut] public int Export([FromBody] ExportRequest request) => 0;
                }
            }
            """;

        [Test]
        public async Task AG0064_DatePairSplitAcrossBaseAndDerived_Flagged()
        {
            (await FlaggedAsync("""
                public class BaseRequest
                {
                    public DateTime From { get; set; }
                }

                public class SearchRequest : BaseRequest
                {
                    public DateTime To { get; set; }
                }

                public class ExportRequest { public int Id { get; set; } }
                """, HierarchyController)).ShouldBe(new[] { "SearchRequest.To" });
        }

        [Test]
        public async Task AG0064_DatePairSplitAcrossBaseAndDerived_BoundedByAValidatorOfTheDerivedType()
        {
            (await FlaggedAsync("""
                public class BaseRequest
                {
                    public DateTime From { get; set; }
                }

                public class SearchRequest : BaseRequest
                {
                    public DateTime To { get; set; }
                }

                public class ExportRequest { public int Id { get; set; } }

                public class SearchRequestValidator : AbstractValidator<SearchRequest>
                {
                    public SearchRequestValidator()
                    {
                        RuleFor(x => x).Must(x => (x.To - x.From).TotalDays <= 31);
                    }
                }
                """, HierarchyController)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0064_InheritedPair_BoundedByASpanAttributeOnTheDerivedType()
        {
            const string types = """
                public class MaxDateSpanAttribute : Attribute { }

                public class BaseRequest
                {
                    public DateTime From { get; set; }
                    public DateTime To { get; set; }
                }

                [MaxDateSpan]
                public class SearchRequest : BaseRequest { }

                public class ExportRequest : BaseRequest { }
                """;

            // The attribute of one derived type bounds that type only: the sibling still reads an unbounded pair.
            (await FlaggedAsync(types, HierarchyController)).ShouldBe(new[] { "ExportRequest.To" });
        }

        [Test]
        public async Task AG0064_InheritedPair_BoundedByASpanAttributeOnTheBaseType()
        {
            (await FlaggedAsync("""
                public class MaxDateSpanAttribute : Attribute { }

                [MaxDateSpan]
                public class BaseRequest
                {
                    public DateTime From { get; set; }
                    public DateTime To { get; set; }
                }

                public class SearchRequest : BaseRequest { }

                public class ExportRequest : BaseRequest { }
                """, HierarchyController)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0064_ValidatorSpanForOneSibling_DoesNotSilenceTheOther()
        {
            (await FlaggedAsync("""
                public class BaseRequest
                {
                    public DateTime From { get; set; }
                    public DateTime To { get; set; }
                }

                public class SearchRequest : BaseRequest { }

                public class ExportRequest : BaseRequest { }

                public class SearchRequestValidator : AbstractValidator<SearchRequest>
                {
                    public SearchRequestValidator()
                    {
                        RuleFor(x => x).Must(x => (x.To - x.From).TotalDays <= 31);
                    }
                }
                """, HierarchyController)).ShouldBe(new[] { "ExportRequest.To" });
        }

        // ---------------------------------------------------------------- regression shapes (generic rewrites)

        [Test]
        public async Task AG0064_Regression_RequestRecordWithEnumerableMember_FlaggedBeforeAndAcceptedAfter()
        {
            // before: an IEnumerable member on a request record with no bound
            (await FlaggedAsync("""
                public record BulkRequest
                {
                    public required IEnumerable<int> Ids { get; init; }
                }
                """)).ShouldBe(new[] { "BulkRequest.Ids" });

            // after: an array with [Required] and [MaxLength]
            (await FlaggedAsync("""
                public record BulkRequest
                {
                    public const int MaximumIds = 200;

                    [Required]
                    [MaxLength(MaximumIds)]
                    public required int[] Ids { get; init; }
                }
                """)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0064_Regression_ValidatorItemList_FlaggedBeforeAndAcceptedAfter()
        {
            const string request = """
                public class BulkRequest
                {
                    public List<long> Items { get; set; }
                }
                """;

            (await FlaggedAsync(request + """

                public class BulkRequestValidator : AbstractValidator<BulkRequest>
                {
                    public BulkRequestValidator()
                    {
                        RuleFor(x => x.Items).NotEmpty();
                    }
                }
                """)).ShouldBe(new[] { "BulkRequest.Items" });

            // The count of the member itself, against a constant.
            (await FlaggedAsync(request + """

                public class BulkRequestValidator : AbstractValidator<BulkRequest>
                {
                    private const int MaxItems = 500;

                    public BulkRequestValidator()
                    {
                        RuleFor(x => x.Items)
                            .NotEmpty()
                            .Must(list => list.Count <= MaxItems)
                            .WithMessage("must not contain more than 500 items");
                    }
                }
                """)).ShouldBeEmpty();

            // A count taken after Take(n + 1) is never credited: Take is not modelled and the rule keeps warning.
            (await FlaggedAsync(request + """

                public class BulkRequestValidator : AbstractValidator<BulkRequest>
                {
                    private const int MaxItems = 500;

                    public BulkRequestValidator()
                    {
                        RuleFor(x => x.Items).Must(list => list.Take(MaxItems + 1).Count() <= MaxItems);
                    }
                }
                """)).ShouldBe(new[] { "BulkRequest.Items" });
        }

        [Test]
        public async Task AG0064_Regression_RepeatedDateRangesValidator_FlaggedBeforeAndAcceptedAfter()
        {
            const string request = """
                public class DateRange
                {
                    public DateTime Start { get; set; }
                    public DateTime End { get; set; }
                }

                public class BulkRequest
                {
                    [MaxLength(10)]
                    public List<DateRange> DateRanges { get; set; }
                }
                """;

            const string before = """

                public class BulkRequestValidator : AbstractValidator<BulkRequest>
                {
                    public BulkRequestValidator()
                    {
                        RuleForEach(x => x.DateRanges).Must(IsStartEndDateValid);
                    }

                    private static bool IsStartEndDateValid(DateRange range) => range.Start < range.End;
                }
                """;

            const string after = """

                public class BulkRequestValidator : AbstractValidator<BulkRequest>
                {
                    public BulkRequestValidator()
                    {
                        RuleForEach(x => x.DateRanges)
                            .Must(IsDateRangeSpanWithinLimit)
                            .WithMessage("Each date range must not span more than 31 days");
                    }

                    private static bool IsDateRangeSpanWithinLimit(DateRange range) => (range.End - range.Start).TotalDays <= 31;
                }
                """;

            (await FlaggedAsync(request + before)).ShouldBe(new[] { "DateRange.End" });
            (await FlaggedAsync(request + after)).ShouldBeEmpty();
        }

        [Test]
        public async Task AG0064_Regression_CountCheckInTheAction_StaysFlagged()
        {
            // The check lives in the action, not in a declared bound, so the member is still reported (by design).
            (await FlaggedAsync("""
                public class PromotionRequest
                {
                    public List<int> Promotions { get; set; }
                }
                """, """

                namespace Fixture
                {
                    [ApiController]
                    public class PromotionController : ControllerBase
                    {
                        private const int MaxCount = 20;

                        [HttpPost]
                        public int Update([FromBody] PromotionRequest request)
                        {
                            if (request.Promotions?.Count() > MaxCount)
                                return 400;
                            return 0;
                        }
                    }
                }
                """)).ShouldBe(new[] { "PromotionRequest.Promotions" });
        }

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
