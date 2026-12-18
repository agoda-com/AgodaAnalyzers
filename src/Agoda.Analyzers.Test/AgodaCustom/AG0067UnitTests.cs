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

namespace Agoda.Analyzers.Test.AgodaCustom
{
    // AG0067 - CsvWriter must be created with CSV injection protection.
    //
    // Axis                 | Cases                                                        | Tests
    // ---------------------+--------------------------------------------------------------+-----------------------------------------
    // Overload             | CultureInfo (cannot set the option), with leaveOpen          | CultureOverload_*
    //                      | IWriterConfiguration                                         | everything else
    // Option value         | unset, None                                                  | DefaultConfig_*, InjectionNone_*
    //                      | Escape, Strip, Exception                                     | InjectionEscape_NotFlagged
    //                      | constant (const field, cast), run-time value                 | ConstantFromLocalConst_*, RuntimeValue_*
    // Configuration source | inline new, target-typed new                                 | DefaultConfig_*, TargetTypedNew_*
    //                      | cast to the interface, named arguments                       | CastToInterface_*, NamedArguments_*
    //                      | local: initialiser, declared then assigned, later property   | ConfigViaLocalVariable_*, LocalDeclared*
    //                      | local: assignment after, conditional, reset, shared          | LocalAssignedAfter_*, LocalConditional_*, ...
    //                      | local: escapes, captured, reassigned conditionally           | LocalPassedToMethod_*, LocalCaptured_*, ...
    //                      | parameter, field, property, method result, derived type      | Unseen*_NotFlagged
    // Name forms           | alias, fully qualified, using static not applicable          | Alias_*, FullyQualified_*
    // Look-alikes          | source-defined CsvHelper, other assembly, no CsvHelper       | LookAlike_*, NoCsvHelperReference_*
    // Context              | top-level statements                                         | TopLevel_*
    // Regression           | hand-rolled CSV, culture overload with a type converter      | Regression_*
    [TestFixture]
    internal class AG0067UnitTests
    {
        private const string CsvHelperStub = """
            using System;
            using System.Collections.Generic;
            using System.Globalization;
            using System.IO;

            namespace CsvHelper.Configuration
            {
                public enum InjectionOptions { None, Escape, Strip, Exception }

                public interface IWriterConfiguration
                {
                    CultureInfo CultureInfo { get; }
                    InjectionOptions InjectionOptions { get; }
                }

                public interface IReaderConfiguration
                {
                    string Delimiter { get; }
                }

                public class CsvConfiguration : IWriterConfiguration, IReaderConfiguration
                {
                    public CsvConfiguration(CultureInfo cultureInfo) { CultureInfo = cultureInfo; }
                    public CultureInfo CultureInfo { get; }
                    public InjectionOptions InjectionOptions { get; set; }
                    public string Delimiter { get; set; } = ",";
                    public void Validate() { }
                }
            }

            namespace CsvHelper
            {
                using CsvHelper.Configuration;

                public class TypeConverterCache
                {
                    public void AddConverter<T>(object converter) { }
                }

                public class CsvContext
                {
                    public TypeConverterCache TypeConverterCache { get; } = new TypeConverterCache();
                    public object TypeConverterOptionsCache { get; set; }
                }

                public class CsvWriter : IDisposable
                {
                    public CsvContext Context { get; } = new CsvContext();
                    public CsvWriter(TextWriter writer, CultureInfo culture, bool leaveOpen = false) { }
                    public CsvWriter(TextWriter writer, IWriterConfiguration configuration, bool leaveOpen = false) { }
                    public void WriteRecords<T>(IEnumerable<T> records) { }
                    public void Dispose() { }
                }

                public class CsvReader : IDisposable
                {
                    public CsvReader(TextReader reader, IReaderConfiguration configuration, bool leaveOpen = false) { }
                    public void Dispose() { }
                }
            }
            """;

        private const string Usings = """
            using System;
            using System.Collections.Generic;
            using System.Globalization;
            using System.IO;
            using CsvHelper;
            using CsvHelper.Configuration;

            """;

        private static readonly Lazy<MetadataReference> CsvHelperReference =
            new Lazy<MetadataReference>(() => AspNetCoreStubs.Library("CsvHelper", CsvHelperStub));

        private static string Class(string members) =>
            Usings + "class Exporter\n{\n    public const InjectionOptions Safe = InjectionOptions.Escape;\n    private CsvConfiguration field = new CsvConfiguration(CultureInfo.InvariantCulture);\n    public CsvConfiguration Property { get; set; }\n    private CsvConfiguration Create() => new CsvConfiguration(CultureInfo.InvariantCulture);\n    private static void Configure(CsvConfiguration configuration) { }\n"
            + members + "\n}\n";

        private static string Method(string body) =>
            Class("    public void Export(TextWriter writer, CsvConfiguration parameter, bool flag, IEnumerable<int> records)\n    {\n" + body + "\n    }");

        [Test]
        public Task AG0067_DefaultConfig_Flagged() => Flagged(Method(@"
            using (var csv = [|new CsvWriter(writer, new CsvConfiguration(CultureInfo.InvariantCulture))|])
            {
                csv.WriteRecords(records);
            }"));

        [Test]
        public Task AG0067_CultureOverload_Flagged() => Flagged(Method(@"
            using (var csv = [|new CsvWriter(writer, CultureInfo.InvariantCulture)|])
            {
                csv.WriteRecords(records);
            }"));

        [Test]
        public Task AG0067_InjectionEscape_NotFlagged() => NotFlagged(Method(@"
            using (var csv = new CsvWriter(writer, new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = InjectionOptions.Escape }))
            {
                csv.WriteRecords(records);
            }"));

        [Test]
        public Task AG0067_ConfigViaLocalVariable_NotFlagged() => NotFlagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = InjectionOptions.Escape };
            using (var csv = new CsvWriter(writer, configuration))
            {
                csv.WriteRecords(records);
            }"));

        [TestCase("Escape")]
        [TestCase("Strip")]
        [TestCase("Exception")]
        public Task AG0067_InjectionProtective_NotFlagged(string option) => NotFlagged(Method(@"
            var csv = new CsvWriter(writer, new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = InjectionOptions." + option + " });"));

        [Test]
        public Task AG0067_InjectionNone_Flagged() => Flagged(Method(@"
            var csv = [|new CsvWriter(writer, new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = InjectionOptions.None })|];"));

        [Test]
        public Task AG0067_OtherOptionsOnly_Flagged() => Flagged(Method(@"
            var csv = [|new CsvWriter(writer, new CsvConfiguration(CultureInfo.InvariantCulture) { Delimiter = "";"" })|];"));

        [Test]
        public Task AG0067_CultureOverloadWithLeaveOpen_Flagged() => Flagged(Method(@"
            var csv = [|new CsvWriter(writer, CultureInfo.CurrentCulture, true)|];"));

        [Test]
        public Task AG0067_TargetTypedNew_Flagged() => Flagged(Method(@"
            CsvWriter csv = [|new(writer, new CsvConfiguration(CultureInfo.InvariantCulture))|];"));

        [Test]
        public Task AG0067_TargetTypedConfiguration_Flagged() => Flagged(Method(@"
            CsvConfiguration configuration = new(CultureInfo.InvariantCulture);
            var csv = [|new CsvWriter(writer, configuration)|];"));

        [Test]
        public Task AG0067_TargetTypedConfigurationWithEscape_NotFlagged() => NotFlagged(Method(@"
            CsvConfiguration configuration = new(CultureInfo.InvariantCulture) { InjectionOptions = InjectionOptions.Strip };
            var csv = new CsvWriter(writer, configuration);"));

        [Test]
        public Task AG0067_NamedArguments_Flagged() => Flagged(Method(@"
            var csv = [|new CsvWriter(leaveOpen: true, configuration: new CsvConfiguration(CultureInfo.InvariantCulture), writer: writer)|];"));

        [Test]
        public Task AG0067_NamedArgumentsWithEscape_NotFlagged() => NotFlagged(Method(@"
            var csv = new CsvWriter(leaveOpen: true, configuration: new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = InjectionOptions.Escape }, writer: writer);"));

        [Test]
        public Task AG0067_CastToInterface_Flagged() => Flagged(Method(@"
            var csv = [|new CsvWriter(writer, (IWriterConfiguration)new CsvConfiguration(CultureInfo.InvariantCulture))|];"));

        [Test]
        public Task AG0067_CastToInterfaceWithEscape_NotFlagged() => NotFlagged(Method(@"
            var csv = new CsvWriter(writer, (IWriterConfiguration)new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = InjectionOptions.Escape });"));

        [Test]
        public Task AG0067_FieldInitialiserWriter_Flagged() => Flagged(Class(@"
            private readonly CsvWriter shared = [|new CsvWriter(TextWriter.Null, CultureInfo.InvariantCulture)|];"));

        [Test]
        public Task AG0067_ExpressionBodiedMember_Flagged() => Flagged(Class(@"
            public CsvWriter Open(TextWriter writer) => [|new CsvWriter(writer, new CsvConfiguration(CultureInfo.InvariantCulture))|];"));

        [Test]
        public Task AG0067_LambdaBody_Flagged() => Flagged(Class(@"
            public Func<TextWriter, CsvWriter> Factory = writer => [|new CsvWriter(writer, CultureInfo.InvariantCulture)|];"));

        // A constant, whichever way it is written.

        [Test]
        public Task AG0067_ConstantFromConstField_NotFlagged() => NotFlagged(Method(@"
            var csv = new CsvWriter(writer, new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = Safe });"));

        [Test]
        public Task AG0067_ConstantFromLocalConst_NotFlagged() => NotFlagged(Method(@"
            const InjectionOptions safe = InjectionOptions.Escape;
            var csv = new CsvWriter(writer, new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = safe });"));

        [Test]
        public Task AG0067_ConstantFromLocalConstNone_Flagged() => Flagged(Method(@"
            const InjectionOptions unsafeOption = InjectionOptions.None;
            var csv = [|new CsvWriter(writer, new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = unsafeOption })|];"));

        [Test]
        public Task AG0067_ConstantFromCast_NotFlagged() => NotFlagged(Method(@"
            var csv = new CsvWriter(writer, new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = (InjectionOptions)1 });"));

        [Test]
        public Task AG0067_ConstantZeroCast_Flagged() => Flagged(Method(@"
            var csv = [|new CsvWriter(writer, new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = (InjectionOptions)0 })|];"));

        [Test]
        public Task AG0067_RuntimeValue_NotFlagged() => NotFlagged(Method(@"
            var csv = new CsvWriter(writer, new CsvConfiguration(CultureInfo.InvariantCulture)
            {
                InjectionOptions = flag ? InjectionOptions.Escape : InjectionOptions.Strip,
            });"));

        // Locals: only statements before the construction count, and only unconditional ones.

        [Test]
        public Task AG0067_LocalWithoutProtection_Flagged() => Flagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            var csv = [|new CsvWriter(writer, configuration)|];"));

        [Test]
        public Task AG0067_LocalPropertyAssignedBefore_NotFlagged() => NotFlagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            configuration.InjectionOptions = InjectionOptions.Escape;
            var csv = new CsvWriter(writer, configuration);"));

        [Test]
        public Task AG0067_LocalPropertyAssignedAfter_Flagged() => Flagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            var csv = [|new CsvWriter(writer, configuration)|];
            configuration.InjectionOptions = InjectionOptions.Escape;"));

        [Test]
        public Task AG0067_LocalPropertyResetToNone_Flagged() => Flagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = InjectionOptions.Escape };
            configuration.InjectionOptions = InjectionOptions.None;
            var csv = [|new CsvWriter(writer, configuration)|];"));

        [Test]
        public Task AG0067_LocalPropertyResetThenProtected_NotFlagged() => NotFlagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = InjectionOptions.None };
            configuration.InjectionOptions = InjectionOptions.Exception;
            var csv = new CsvWriter(writer, configuration);"));

        [Test]
        public Task AG0067_LocalPropertyAssignedConditionally_Flagged() => Flagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            if (flag)
            {
                configuration.InjectionOptions = InjectionOptions.Escape;
            }
            var csv = [|new CsvWriter(writer, configuration)|];"));

        [Test]
        public Task AG0067_LocalPropertyAssignedConditionallyWithoutBlock_Flagged() => Flagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            if (flag) configuration.InjectionOptions = InjectionOptions.Escape;
            var csv = [|new CsvWriter(writer, configuration)|];"));

        [Test]
        public Task AG0067_LocalConditionalResetToNone_NotChangingProtectedValue_NotFlagged() => NotFlagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = InjectionOptions.Escape };
            if (flag)
            {
                configuration.InjectionOptions = InjectionOptions.None;
            }
            var csv = new CsvWriter(writer, configuration);"));

        [Test]
        public Task AG0067_LocalPropertyAssignedInEnclosingBlock_NotFlagged() => NotFlagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            configuration.InjectionOptions = InjectionOptions.Escape;
            if (flag)
            {
                var csv = new CsvWriter(writer, configuration);
            }"));

        [Test]
        public Task AG0067_LocalPropertyAssignedInSameInnerBlock_NotFlagged() => NotFlagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            if (flag)
            {
                configuration.InjectionOptions = InjectionOptions.Escape;
                var csv = new CsvWriter(writer, configuration);
            }"));

        [Test]
        public Task AG0067_LocalPropertyAssignedInSiblingBlock_Flagged() => Flagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            if (flag)
            {
                configuration.InjectionOptions = InjectionOptions.Escape;
            }
            else
            {
                var csv = [|new CsvWriter(writer, configuration)|];
            }"));

        [Test]
        public Task AG0067_LocalPropertyAssignedInLoop_Flagged() => Flagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            foreach (var record in records)
            {
                configuration.InjectionOptions = InjectionOptions.Escape;
            }
            var csv = [|new CsvWriter(writer, configuration)|];"));

        [Test]
        public Task AG0067_LocalPropertyAssignedWithRuntimeValue_NotFlagged() => NotFlagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            configuration.InjectionOptions = flag ? InjectionOptions.Escape : InjectionOptions.Strip;
            var csv = new CsvWriter(writer, configuration);"));

        [Test]
        public Task AG0067_LocalOtherPropertiesTouched_StillFlagged() => Flagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            configuration.Delimiter = "";"";
            var delimiter = configuration.Delimiter;
            var csv = [|new CsvWriter(writer, configuration)|];"));

        [Test]
        public Task AG0067_LocalDeclaredThenAssigned_Flagged() => Flagged(Method(@"
            CsvConfiguration configuration;
            configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            var csv = [|new CsvWriter(writer, configuration)|];"));

        [Test]
        public Task AG0067_LocalDeclaredThenAssignedWithEscape_NotFlagged() => NotFlagged(Method(@"
            CsvConfiguration configuration;
            configuration = new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = InjectionOptions.Escape };
            var csv = new CsvWriter(writer, configuration);"));

        [Test]
        public Task AG0067_LocalDeclaredThenAssignedAfterConstruction_NotFlagged() => NotFlagged(Method(@"
            CsvConfiguration configuration = null;
            var csv = new CsvWriter(writer, configuration);
            configuration = new CsvConfiguration(CultureInfo.InvariantCulture);"));

        [Test]
        public Task AG0067_LocalReassignedToProtected_NotFlagged() => NotFlagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            configuration = new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = InjectionOptions.Escape };
            var csv = new CsvWriter(writer, configuration);"));

        [Test]
        public Task AG0067_LocalReassignedToUnprotected_Flagged() => Flagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = InjectionOptions.Escape };
            configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            var csv = [|new CsvWriter(writer, configuration)|];"));

        [Test]
        public Task AG0067_LocalReassignedToUnseenValue_NotFlagged() => NotFlagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            configuration = Create();
            var csv = new CsvWriter(writer, configuration);"));

        [Test]
        public Task AG0067_LocalReassignedConditionally_NotFlagged() => NotFlagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            if (flag)
            {
                configuration = parameter;
            }
            var csv = new CsvWriter(writer, configuration);"));

        [Test]
        public Task AG0067_LocalInitialisedFromUnseenValue_NotFlagged() => NotFlagged(Method(@"
            var configuration = Create();
            var csv = new CsvWriter(writer, configuration);"));

        [Test]
        public Task AG0067_LocalPassedToMethod_NotFlagged() => NotFlagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            Configure(configuration);
            var csv = new CsvWriter(writer, configuration);"));

        [Test]
        public Task AG0067_LocalPassedToMethodAfterConstruction_Flagged() => Flagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            var csv = [|new CsvWriter(writer, configuration)|];
            Configure(configuration);"));

        [Test]
        public Task AG0067_LocalMethodCalled_NotFlagged() => NotFlagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            configuration.Validate();
            var csv = new CsvWriter(writer, configuration);"));

        [Test]
        public Task AG0067_LocalStoredInField_NotFlagged() => NotFlagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            Property = configuration;
            var csv = new CsvWriter(writer, configuration);"));

        [Test]
        public Task AG0067_LocalCapturedByLambda_NotFlagged() => NotFlagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            Action enable = () => configuration.InjectionOptions = InjectionOptions.Escape;
            enable();
            var csv = new CsvWriter(writer, configuration);"));

        [Test]
        public Task AG0067_LocalCapturedByLocalFunction_NotFlagged() => NotFlagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            enable();
            var csv = new CsvWriter(writer, configuration);
            void enable() { configuration.InjectionOptions = InjectionOptions.Escape; }"));

        [Test]
        public Task AG0067_WriterBuiltInsideLambdaFromOuterLocal_NotFlagged() => NotFlagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            Func<CsvWriter> factory = () => new CsvWriter(writer, configuration);"));

        [Test]
        public Task AG0067_LocalPassedByRef_NotFlagged() => NotFlagged(Class(@"
            private static void Reset(ref CsvConfiguration configuration) { }
            public void Export(TextWriter writer)
            {
                var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
                Reset(ref configuration);
                var csv = new CsvWriter(writer, configuration);
            }"));

        [Test]
        public Task AG0067_LocalTypedAsInterfaceAssignedEscape_NotFlagged() => NotFlagged(Method(@"
            IWriterConfiguration configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            var concrete = new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = InjectionOptions.Escape };
            configuration = concrete;
            var csv = new CsvWriter(writer, configuration);"));

        [Test]
        public Task AG0067_LocalTypedAsInterface_Flagged() => Flagged(Method(@"
            IWriterConfiguration configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            var csv = [|new CsvWriter(writer, configuration)|];"));

        [Test]
        public Task AG0067_ShadowedByLambdaParameter_Flagged() => Flagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            Func<CsvConfiguration, int> unrelated = (CsvConfiguration other) => other.Delimiter.Length;
            var csv = [|new CsvWriter(writer, configuration)|];"));

        // Two writers sharing one unprotected configuration are both reported: handing the configuration to a CsvHelper
        // constructor does not hide it.

        [Test]
        public Task AG0067_TwoWritersShareUnprotectedConfig_BothFlagged() => Flagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            var first = [|new CsvWriter(writer, configuration)|];
            var second = [|new CsvWriter(writer, configuration)|];"));

        [Test]
        public Task AG0067_ReaderAndWriterShareUnprotectedConfig_WriterFlagged() => Flagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
            var reader = new CsvReader(new StringReader(string.Empty), configuration);
            var csv = [|new CsvWriter(writer, configuration)|];"));

        [Test]
        public Task AG0067_TwoWritersShareProtectedConfig_NotFlagged() => NotFlagged(Method(@"
            var configuration = new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = InjectionOptions.Strip };
            var first = new CsvWriter(writer, configuration);
            var second = new CsvWriter(writer, configuration);"));

        [Test]
        public Task AG0067_TwoWritersDifferentConfigs_OnlyUnprotectedFlagged() => Flagged(Method(@"
            var protectedConfiguration = new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = InjectionOptions.Strip };
            var plainConfiguration = new CsvConfiguration(CultureInfo.InvariantCulture);
            var first = new CsvWriter(writer, protectedConfiguration);
            var second = [|new CsvWriter(writer, plainConfiguration)|];"));

        [Test]
        public Task AG0067_ConfigurationLocalInOtherMethod_NotMixedUp() => Flagged(Class(@"
            public void First(TextWriter writer)
            {
                var configuration = new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = InjectionOptions.Escape };
                var csv = new CsvWriter(writer, configuration);
            }

            public void Second(TextWriter writer)
            {
                var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
                var csv = [|new CsvWriter(writer, configuration)|];
            }"));

        // A configuration the rule cannot see is not reported.

        [Test]
        public Task AG0067_UnseenParameter_NotFlagged() => NotFlagged(Method(@"
            var csv = new CsvWriter(writer, parameter);"));

        [Test]
        public Task AG0067_UnseenField_NotFlagged() => NotFlagged(Method(@"
            var csv = new CsvWriter(writer, field);"));

        [Test]
        public Task AG0067_UnseenProperty_NotFlagged() => NotFlagged(Method(@"
            var csv = new CsvWriter(writer, Property);"));

        [Test]
        public Task AG0067_UnseenMethodResult_NotFlagged() => NotFlagged(Method(@"
            var csv = new CsvWriter(writer, Create());"));

        [Test]
        public Task AG0067_UnseenConditional_NotFlagged() => NotFlagged(Method(@"
            var csv = new CsvWriter(writer, flag ? parameter : field);"));

        [Test]
        public Task AG0067_UnseenDerivedConfiguration_NotFlagged() => NotFlagged(Class(@"
            private class Derived : CsvConfiguration
            {
                public Derived() : base(CultureInfo.InvariantCulture) { InjectionOptions = InjectionOptions.Escape; }
            }

            public void Export(TextWriter writer)
            {
                var csv = new CsvWriter(writer, new Derived());
                var local = new Derived();
                var other = new CsvWriter(writer, local);
            }"));

        [Test]
        public Task AG0067_ConfigurationFromLocalDeconstructionOrOutVariable_NotFlagged() => NotFlagged(Class(@"
            private static bool TryCreate(out CsvConfiguration configuration) { configuration = null; return false; }

            public void Export(TextWriter writer)
            {
                if (TryCreate(out var configuration))
                {
                    var csv = new CsvWriter(writer, configuration);
                }
            }"));

        [Test]
        public Task AG0067_ForeachVariable_NotFlagged() => NotFlagged(Class(@"
            public void Export(TextWriter writer, List<CsvConfiguration> configurations)
            {
                foreach (var configuration in configurations)
                {
                    var csv = new CsvWriter(writer, configuration);
                }
            }"));

        [Test]
        public Task AG0067_CsvWriterSubclassConstruction_NotFlagged() => NotFlagged(Class(@"
            private class MyWriter : CsvWriter
            {
                public MyWriter(TextWriter writer) : base(writer, CultureInfo.InvariantCulture) { }
            }

            public void Export(TextWriter writer)
            {
                var csv = new MyWriter(writer);
            }"));

        // Name forms.

        [Test]
        public Task AG0067_Alias_Flagged() => Flagged(
            "using System.Globalization;\nusing System.IO;\nusing Csv = CsvHelper.CsvWriter;\nclass Exporter\n{\n    void Export(TextWriter writer)\n    {\n        var csv = [|new Csv(writer, CultureInfo.InvariantCulture)|];\n    }\n}\n");

        [Test]
        public Task AG0067_FullyQualified_Flagged() => Flagged(
            "class Exporter\n{\n    void Export(System.IO.TextWriter writer)\n    {\n        var csv = [|new global::CsvHelper.CsvWriter(writer, new global::CsvHelper.Configuration.CsvConfiguration(System.Globalization.CultureInfo.InvariantCulture))|];\n    }\n}\n");

        [Test]
        public Task AG0067_FullyQualifiedWithEscape_NotFlagged() => NotFlagged(
            "class Exporter\n{\n    void Export(System.IO.TextWriter writer)\n    {\n        var csv = new global::CsvHelper.CsvWriter(writer, new global::CsvHelper.Configuration.CsvConfiguration(System.Globalization.CultureInfo.InvariantCulture) { InjectionOptions = global::CsvHelper.Configuration.InjectionOptions.Escape });\n    }\n}\n");

        // Look-alikes and a missing reference.

        [Test]
        public async Task AG0067_NoCsvHelperReference_NotFlagged()
        {
            const string source = "using System.IO;\nclass Exporter { void Export(TextWriter writer) { var w = writer; } }\n";
            Assert.That(await Analyze(source, withCsvHelper: false), Is.Empty);
        }

        [Test]
        public async Task AG0067_SourceDefinedLookAlikeWithoutCsvHelper_NotFlagged()
        {
            Assert.That(await Analyze(LookAlikeSource, withCsvHelper: false), Is.Empty);
        }

        [Test]
        public async Task AG0067_SourceDefinedLookAlikeShadowingCsvHelper_NotFlagged()
        {
            Assert.That(await Analyze(LookAlikeSource, withCsvHelper: true), Is.Empty);
        }

        [Test]
        public async Task AG0067_LookAlikeInOtherAssembly_NotFlagged()
        {
            var lookAlike = AspNetCoreStubs.Library("NotCsvHelper", CsvHelperStub);
            var source = Usings + "class Exporter { void Export(TextWriter writer) { var csv = new CsvWriter(writer, CultureInfo.InvariantCulture); } }\n";
            Assert.That(await Analyze(source, withCsvHelper: false, extraReferences: lookAlike), Is.Empty);
        }

        [Test]
        public async Task AG0067_SourceDefinedLookAlikeNextToCsvHelper_RealWriterStillFlagged()
        {
            const string source = @"
using System.Globalization;
using System.IO;
namespace Other
{
    namespace CsvHelper
    {
        public class CsvWriter { public CsvWriter(TextWriter writer, CultureInfo culture) { } }
    }

    class Exporter
    {
        void Export(TextWriter writer)
        {
            var a = new CsvHelper.CsvWriter(writer, CultureInfo.InvariantCulture);
            var b = [|new global::CsvHelper.CsvWriter(writer, CultureInfo.InvariantCulture)|];
        }
    }
}";
            await Flagged(source);
        }

        private const string LookAlikeSource = @"
using System.Globalization;
using System.IO;
namespace CsvHelper
{
    public class CsvWriter
    {
        public CsvWriter(TextWriter writer, CultureInfo culture) { }
    }
}

class Exporter
{
    void Export(TextWriter writer)
    {
        var csv = new CsvHelper.CsvWriter(writer, CultureInfo.InvariantCulture);
    }
}";

        // Top-level statements.

        [Test]
        public async Task AG0067_TopLevelStatements_LocalWithoutProtection_Flagged()
        {
            await Flagged(Usings + @"
var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
var csv = [|new CsvWriter(TextWriter.Null, configuration)|];
", OutputKind.ConsoleApplication);
        }

        [Test]
        public async Task AG0067_TopLevelStatements_LocalWithEscapeBefore_NotFlagged()
        {
            await NotFlagged(Usings + @"
var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
configuration.InjectionOptions = InjectionOptions.Escape;
var csv = new CsvWriter(TextWriter.Null, configuration);

class Unrelated
{
    void Run()
    {
        var configuration = new CsvConfiguration(CultureInfo.InvariantCulture);
    }
}
", OutputKind.ConsoleApplication);
        }

        // Regression shapes. The first is not recognised by design: a hand-rolled CSV builder has no CsvWriter.
        // The second is the CultureInfo overload: it stays flagged even when a string converter is registered, because
        // the option cannot be set on that overload and a converter is not something the rule can recognise.

        [Test]
        public Task AG0067_Regression_HandRolledCsvBuilder_NotFlagged() => NotFlagged(Usings + @"
using System.Text;
class Exporter
{
    private static string Escape(string value) => ""\"""" + value.Replace(""\"""", ""\""\"""") + ""\"""";

    public string Export(string value, string description, string code)
    {
        var csv = new StringBuilder();
        csv.Append(Escape(value)).Append(',');
        csv.Append(Escape(description)).Append(',');
        csv.Append(Escape(code)).Append(',');
        return csv.ToString();
    }
}");

        [Test]
        public Task AG0067_Regression_CultureOverloadBefore_Flagged() => Flagged(Usings + @"
using System.Threading.Tasks;
class Exporter
{
    public async Task Export(StreamWriter streamWriter, IEnumerable<int> records)
    {
        CsvWriter csvWriter;
        csvWriter = [|new CsvWriter(streamWriter, CultureInfo.CurrentCulture)|];
        csvWriter.WriteRecords(records);
        await Task.CompletedTask;
    }
}");

        [Test]
        public Task AG0067_Regression_CultureOverloadWithRegisteredConverter_StillFlagged() => Flagged(Usings + @"
class Exporter
{
    private class FormulaSafeStringConverter { }

    public void Export(StreamWriter streamWriter, IEnumerable<int> records)
    {
        var csvWriter = [|new CsvWriter(streamWriter, CultureInfo.CurrentCulture)|];
        csvWriter.Context.TypeConverterCache.AddConverter<string>(new FormulaSafeStringConverter());
        csvWriter.WriteRecords(records);
    }
}");

        [Test]
        public Task AG0067_Regression_CultureOverloadFixed_NotFlagged() => NotFlagged(Usings + @"
class Exporter
{
    public void Export(StreamWriter streamWriter, IEnumerable<int> records)
    {
        var configuration = new CsvConfiguration(CultureInfo.CurrentCulture) { InjectionOptions = InjectionOptions.Escape };
        var csvWriter = new CsvWriter(streamWriter, configuration);
        csvWriter.WriteRecords(records);
    }
}");

        // A value that is not an InjectionOptions constant must not crash the analyzer (the compiler rejects it, but
        // analyzers still run on code that does not compile) and is not judged.

        [TestCase("config.InjectionOptions = \"Escape\";")]
        [TestCase("config.InjectionOptions = 'x';")]
        [TestCase("config.InjectionOptions = 1.5;")]
        [TestCase("config.InjectionOptions = true;")]
        [TestCase("config.InjectionOptions = null;")]
        public async Task AG0067_NonEnumConstantAssigned_NoCrashAndNotFlagged(string assignment)
        {
            var source = Method(@"
            var config = new CsvConfiguration(CultureInfo.InvariantCulture);
            " + assignment + @"
            var csv = new CsvWriter(writer, config);");

            Assert.That(await Analyze(source, withCsvHelper: true, allowCompileErrors: true), Is.Empty);
        }

        [Test]
        public async Task AG0067_NonEnumConstantInInitializer_NoCrashAndNotFlagged()
        {
            var source = Method(@"
            var csv = new CsvWriter(writer, new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = ""Escape"" });");

            Assert.That(await Analyze(source, withCsvHelper: true, allowCompileErrors: true), Is.Empty);
        }

        [Test]
        public Task AG0067_IntegerConstantForOption_Judged() => NotFlagged(Method(@"
            var config = new CsvConfiguration(CultureInfo.InvariantCulture);
            config.InjectionOptions = (InjectionOptions)2;
            var csv = new CsvWriter(writer, config);"));

        // An earlier step the rule does not follow makes the value unknown, but a later unconditional new configuration
        // before the writer gives it a definite value again.

        [Test]
        public Task AG0067_EscapedThenReplacedWithUnprotected_Flagged() => Flagged(Method(@"
            var config = new CsvConfiguration(CultureInfo.InvariantCulture);
            Configure(config);
            config = new CsvConfiguration(CultureInfo.InvariantCulture);
            var csv = [|new CsvWriter(writer, config)|];"));

        [Test]
        public Task AG0067_EscapedThenReplacedWithProtected_NotFlagged() => NotFlagged(Method(@"
            var config = new CsvConfiguration(CultureInfo.InvariantCulture);
            Configure(config);
            config = new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = InjectionOptions.Escape };
            var csv = new CsvWriter(writer, config);"));

        [Test]
        public Task AG0067_ConditionallyReassignedThenReplacedWithUnprotected_Flagged() => Flagged(Method(@"
            var config = new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = InjectionOptions.Escape };
            if (flag)
            {
                config = parameter;
            }
            config = new CsvConfiguration(CultureInfo.InvariantCulture);
            var csv = [|new CsvWriter(writer, config)|];"));

        [Test]
        public Task AG0067_EscapedThenPropertyAssigned_StillUnknown_NotFlagged() => NotFlagged(Method(@"
            var config = new CsvConfiguration(CultureInfo.InvariantCulture);
            Configure(config);
            config.InjectionOptions = InjectionOptions.None;
            var csv = new CsvWriter(writer, config);"));

        // A cast that keeps the same object, or parentheses, around the configuration handed to another CsvHelper
        // constructor does not hide the configuration.

        [Test]
        public Task AG0067_SecondWriterWithInterfaceCast_BothFlagged() => Flagged(Method(@"
            var config = new CsvConfiguration(CultureInfo.InvariantCulture);
            var first = [|new CsvWriter(writer, (IWriterConfiguration)config)|];
            var second = [|new CsvWriter(writer, config)|];"));

        [Test]
        public Task AG0067_SecondWriterWithParentheses_BothFlagged() => Flagged(Method(@"
            var config = new CsvConfiguration(CultureInfo.InvariantCulture);
            var first = [|new CsvWriter(writer, ((config)))|];
            var second = [|new CsvWriter(writer, (IWriterConfiguration)(config))|];"));

        [Test]
        public Task AG0067_ReaderWithInterfaceCastThenWriter_WriterFlagged() => Flagged(Method(@"
            var config = new CsvConfiguration(CultureInfo.InvariantCulture);
            var reader = new CsvReader(new StringReader(string.Empty), (IReaderConfiguration)config);
            var csv = [|new CsvWriter(writer, config)|];"));

        [Test]
        public Task AG0067_CastToObjectPassedToMethod_NotFlagged() => NotFlagged(Class(@"
            private static void Use(object value) { }
            public void Export(TextWriter writer)
            {
                var config = new CsvConfiguration(CultureInfo.InvariantCulture);
                Use((object)config);
                var csv = new CsvWriter(writer, config);
            }"));

        // Round 3.

        [Test]
        public Task AG0067_ConfigUsedInOtherWriterArgument_NotFlagged() => NotFlagged(Class(@"
            private static TextWriter OpenOutput(CsvConfiguration configuration) => TextWriter.Null;
            public void Export()
            {
                var config = new CsvConfiguration(CultureInfo.InvariantCulture);
                var csv = new CsvWriter(OpenOutput(config), config);
            }"));

        [Test]
        public Task AG0067_ReplacementUsesLocalInItsOwnExpression_Flagged() => Flagged(Class(@"
            private static CultureInfo SelectCulture(CsvConfiguration configuration) => CultureInfo.InvariantCulture;
            public void Export(TextWriter writer)
            {
                var config = new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = InjectionOptions.Escape };
                config = new CsvConfiguration(SelectCulture(config));
                var csv = [|new CsvWriter(writer, config)|];
            }"));

        [Test]
        public Task AG0067_ConfigUsedInWriterObjectInitializer_Flagged() => Flagged(Class(@"
            private static object BuildOptions(CsvConfiguration configuration) => null;
            public void Export(TextWriter writer)
            {
                var config = new CsvConfiguration(CultureInfo.InvariantCulture);
                var csv = [|new CsvWriter(writer, config) { Context = { TypeConverterOptionsCache = BuildOptions(config) } }|];
            }"));

        [Test]
        public Task AG0067_SecondWriterWithNullForgivingOperator_BothFlagged() => Flagged(Method(@"
            var config = new CsvConfiguration(CultureInfo.InvariantCulture);
            var first = [|new CsvWriter(writer, config!)|];
            var second = [|new CsvWriter(writer, config)|];"));

        [Test]
        public void AG0067_Descriptor_IsSecurityWarningEnabledByDefault()
        {
            var descriptor = new AG0067CsvWriterMustEnableInjectionProtection().SupportedDiagnostics.Single();

            Assert.That(descriptor.Id, Is.EqualTo("AG0067"));
            Assert.That(descriptor.Category, Is.EqualTo("Agoda.CSharp.SecurityRules"));
            Assert.That(descriptor.DefaultSeverity, Is.EqualTo(DiagnosticSeverity.Warning));
            Assert.That(descriptor.IsEnabledByDefault, Is.True);
            Assert.That(descriptor.HelpLinkUri, Does.EndWith("/doc/AG0067.md"));
        }

        private static Task Flagged(string markedSource, OutputKind outputKind = OutputKind.DynamicallyLinkedLibrary) =>
            Verify(markedSource, expectDiagnostics: true, outputKind);

        private static Task NotFlagged(string source, OutputKind outputKind = OutputKind.DynamicallyLinkedLibrary) =>
            Verify(source, expectDiagnostics: false, outputKind);

        private static async Task Verify(string markedSource, bool expectDiagnostics, OutputKind outputKind)
        {
            var (source, expected) = ParseMarkup(markedSource);
            Assert.That(expected.Count > 0, Is.EqualTo(expectDiagnostics), "The fixture's [| |] markers must match the test's expectation.");

            var diagnostics = await Analyze(source, withCsvHelper: true, outputKind: outputKind);
            var actual = diagnostics
                .Select(d => d.Location.SourceSpan)
                .OrderBy(s => s.Start)
                .ToList();

            Assert.That(
                actual,
                Is.EqualTo(expected),
                "Reported: " + string.Join(", ", diagnostics.Select(d => d.Location.GetLineSpan().StartLinePosition)));
        }

        private static async Task<ImmutableArray<Diagnostic>> Analyze(
            string source,
            bool withCsvHelper,
            OutputKind outputKind = OutputKind.DynamicallyLinkedLibrary,
            bool allowCompileErrors = false,
            params MetadataReference[] extraReferences)
        {
            var references = AspNetCoreStubs.BclReferences.AddRange(extraReferences);
            if (withCsvHelper)
                references = references.Add(CsvHelperReference.Value);

            var compilation = CSharpCompilation.Create(
                "Fixture",
                new[] { CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)) },
                references,
                new CSharpCompilationOptions(outputKind));

            var compilationErrors = compilation.GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.ToString())
                .ToArray();
            if (!allowCompileErrors)
                Assert.That(compilationErrors, Is.Empty, "The fixture does not compile.");

            var analyzerDiagnostics = await compilation
                .WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new AG0067CsvWriterMustEnableInjectionProtection()))
                .GetAllDiagnosticsAsync();

            Assert.That(analyzerDiagnostics.Where(d => d.Id == "AD0001"), Is.Empty, "The analyzer threw.");
            return analyzerDiagnostics.Where(d => d.Id == AG0067CsvWriterMustEnableInjectionProtection.DIAGNOSTIC_ID).ToImmutableArray();
        }

        private static (string Source, List<Microsoft.CodeAnalysis.Text.TextSpan> Spans) ParseMarkup(string markedSource)
        {
            var spans = new List<Microsoft.CodeAnalysis.Text.TextSpan>();
            var builder = new System.Text.StringBuilder();
            var starts = new Stack<int>();
            for (var i = 0; i < markedSource.Length; i++)
            {
                if (i + 1 < markedSource.Length && markedSource[i] == '[' && markedSource[i + 1] == '|')
                {
                    starts.Push(builder.Length);
                    i++;
                }
                else if (i + 1 < markedSource.Length && markedSource[i] == '|' && markedSource[i + 1] == ']')
                {
                    var start = starts.Pop();
                    spans.Add(Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(start, builder.Length));
                    i++;
                }
                else
                {
                    builder.Append(markedSource[i]);
                }
            }

            spans.Sort((a, b) => a.Start.CompareTo(b.Start));
            return (builder.ToString(), spans);
        }
    }
}
