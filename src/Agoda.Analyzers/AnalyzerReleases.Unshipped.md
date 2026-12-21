; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
AG0002 | Agoda.CSharp.CustomQualityRules | Warning | AG0002PrivateMethodsShouldNotBeTested
AG0003 | Agoda.CSharp.CustomQualityRules | Warning | AG0003HttpContextCannotBePassedAsMethodArgument, [Documentation](https://agoda-com.github.io/standards-c-sharp/services/framework-abstractions.html)
AG0004 | Agoda.CSharp.CustomQualityRules | Warning | AG0004DoNotUseHardCodedStringsToIdentifyTypes, [Documentation](https://agoda-com.github.io/standards-c-sharp/reflection/hard-coded-strings.html)
AG0005 | Agoda.CSharp.CustomQualityRules | Warning | AG0005TestMethodNamesMustFollowConvention, [Documentation](https://agoda-com.github.io/standards-c-sharp/testing/test-method-names-should-clearly-indicate-what-they-are-testing.html)
AG0006 | Agoda.CSharp.CustomQualityRules | Warning | AG0006RegisteredComponentShouldHaveExactlyOnePublicConstructor
AG0009 | Agoda.CSharp.CustomQualityRules | Warning | AG0009IHttpContextAccessorCannotBePassedAsMethodArgument
AG0010 | Agoda.CSharp.CustomQualityRules | Warning | AG0010PreventTestFixtureInheritance, [Documentation](https://agoda-com.github.io/standards-c-sharp/unit-testing/be-wary-of-refactoring-tests.html)
AG0012 | Agoda.CSharp.CustomQualityRules | Warning | AG0012TestMethodMustContainAtLeastOneAssertion, [Documentation](https://agoda-com.github.io/standards-c-sharp/testing/tests-as-a-specification.html)
AG0018 | Agoda.CSharp.CustomQualityRules | Warning | AG0018PermitOnlyCertainPubliclyExposedEnumerables, [Documentation](https://agoda-com.github.io/standards-c-sharp/collections/choosing-collection-implementation.html)
AG0020 | Agoda.CSharp.CustomQualityRules | Warning | AG0020AvoidReturningNullEnumerables, [Documentation](https://agoda-com.github.io/standards-c-sharp/collections/null-empty-enumerables.html)
AG0021 | Agoda.CSharp.CustomQualityRules | Info | AG0021PreferAsyncMethods, [Documentation](https://agoda-com.github.io/standards-c-sharp/async/consume-async-method.html)
AG0022 | Agoda.CSharp.CustomQualityRules | Warning | AG0022DoNotExposeBothSyncAndAsyncVersionsOfMethods, [Documentation](https://agoda-com.github.io/standards-c-sharp/async/expose-async-method.html)
AG0027 | Agoda.CSharp.CustomQualityRules | Warning | AG0027EnsureOnlyDataSeleniumIsUsedToFindElements, [Documentation](https://agoda-com.github.io/standards-c-sharp/gui-testing/data-selenium.html)
AG0030 | Agoda.CSharp.CustomQualityRules | Warning | AG0030PreventUseOfDynamics, [Documentation](https://agoda-com.github.io/standards-c-sharp/code-style/dynamics.html)
AG0037 | Agoda.CSharp.CustomQualityRules | Error | AG0037EnsureSeleniumTestHasOwnedByAttribute
AG0038 | Agoda.CSharp.CustomQualityRules | Warning | AG0038PreventUseOfRegionPreprocessorDirective, [Documentation](https://agoda-com.github.io/standards-c-sharp/code-style/regions.html)
AG0039 | Documentation | Hidden | AG0039MethodLineLengthAnalyzer, [Documentation](https://github.com/agoda-com/AgodaAnalyzers/blob/master/src/Agoda.Analyzers/RuleContent/AG0039MethodLineLengthAnalyzer.html)
AG0041 | Best Practices | Warning | AG0041LogTemplateAnalyzer, [Documentation](https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0041.md)
AG0042 | Agoda.CSharp.CustomQualityRules | Warning | AG0042QuerySelectorShouldNotBeUsed, [Documentation](https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0042.md)
AG0043 | Agoda.CSharp.CustomQualityRules | Error | AG0043NoBuildServiceProvider, [Documentation](https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0043.md)
AG0044 | Usage | Warning | AG0044ForceOptionShouldNotBeUsed
AG0045 | Agoda.CSharp.CustomQualityRules | Warning | AG0045XPathShouldNotBeUsedInPlaywrightLocators, [Documentation](https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0045.md)
AG0046 | Agoda.CSharp.CustomQualityRules | Warning | AG0046EnforceGetByTestIdUsageInPlaywright, [Documentation](https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0046.md)
AG0047 | Agoda.CSharp.CustomQualityRules | Error | AG0047TestContainerBuildOrderAnalyzer
AG0048 | Agoda.CSharp.CustomQualityRules | Warning | AG0048LoggerExceptionParameterAnalyzer, [Documentation](https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0048.md)
AG0049 | Agoda.CSharp.CustomQualityRules | Warning | AG0049AvoidWaitForResponseAsync, [Documentation](https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0049.md)
AG0051 | Agoda.CSharp.CustomQualityRules | Warning | AG0051DetectHardcodedDateLiterals, [Documentation](https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0051.md)
AG0052 | Agoda.CSharp.CustomQualityRules | Warning | AG0052PreventHardcodedTaskDelayInTests, [Documentation](https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0052.md)
AG0054 | Agoda.CSharp.CustomQualityRules | Warning | AG0054DetectSplitBindingStepDefinitions, [Documentation](https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0054.md)
AG0056 | Agoda.CSharp.SecurityRules | Warning | AG0056AnonymousEndpointsMustBeAllowListed, [Documentation](https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0056.md)
AG0057 | Agoda.CSharp.SecurityRules | Warning | AG0057DoNotLogSecretsOrWholeRequestData, [Documentation](https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0057.md)
AG0059 | Agoda.CSharp.SecurityRules | Warning | AG0059SwaggerAndOpenApiOnlyBehindEnvironmentCheck, [Documentation](https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0059.md)
AG0060 | Agoda.CSharp.SecurityRules | Warning | AG0060SwaggerGenShouldDeclareSecurityDefinitionWhenBearerAuthIsUsed, [Documentation](https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0060.md)
AG0061 | Agoda.CSharp.SecurityRules | Warning | AG0061UseRateLimiterAfterUseRouting, [Documentation](https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0061.md)
AG0062 | Agoda.CSharp.SecurityRules | Warning | AG0062HtmlAppsShouldSetSecurityHeaders, [Documentation](https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0062.md)
AG0063 | Agoda.CSharp.SecurityRules | Warning | AG0063FileDownloadsShouldUseConstantContentTypeOrDownloadName, [Documentation](https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0063.md)
AG0064 | Agoda.CSharp.SecurityRules | Warning | AG0064RequestCollectionsAndDateRangesShouldBeBounded, [Documentation](https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0064.md)
AG0065 | Agoda.CSharp.SecurityRules | Warning | AG0065SpoofableRequestSignalsShouldNotDriveSecurityDecisions, [Documentation](https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0065.md)
AG0066 | Agoda.CSharp.SecurityRules | Warning | AG0066CompareSecretsInConstantTime, [Documentation](https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0066.md)
AG0067 | Agoda.CSharp.SecurityRules | Warning | AG0067CsvWriterMustEnableInjectionProtection, [Documentation](https://github.com/agoda-com/AgodaAnalyzers/blob/master/doc/AG0067.md)
SA1106 | StyleCop.CSharp.ReadabilityRules | Warning | SA1106CodeMustNotContainEmptyStatements
SA1107 | StyleCop.CSharp.ReadabilityRules | Warning | SA1107CodeMustNotContainMultipleStatementsOnOneLine
SA1123 | StyleCop.CSharp.ReadabilityRules | Warning | SA1123DoNotPlaceRegionsWithinElements