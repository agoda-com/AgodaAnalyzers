using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Agoda.Analyzers.Helpers
{
    /// <summary>
    /// Reads rule options from <c>.editorconfig</c> through <see cref="AnalyzerOptions.AnalyzerConfigOptionsProvider"/>.
    /// Values are comma separated lists, or comma separated <c>key:value</c> maps.
    /// A malformed value is never silently replaced by the default: <see cref="GetList"/>, <see cref="GetMap"/>,
    /// <see cref="GetBool"/>, <see cref="ParseList"/> and <see cref="ParseMap"/> throw a <see cref="FormatException"/>
    /// that names the option. The <c>TryGet*</c> methods do not throw: a malformed value returns false and an error
    /// string a rule can report as its own diagnostic, because an exception thrown from an analyzer callback becomes
    /// <c>AD0001</c> and drops the rule's diagnostics. A key set to <c>unset</c> (any case) is treated as missing,
    /// which is what an <c>.editorconfig</c> uses to clear a value.
    /// </summary>
    internal static class RuleOptions
    {
        /// <summary>The <c>.editorconfig</c> keys.</summary>
        public static class Keys
        {
            public const string Ag0056AnonymousRouteAllowList = "ag0056.anonymous_route_allow_list";
            public const string Ag0057SensitiveNameParts = "ag0057.sensitive_name_parts";
            public const string Ag0057SafeProjectionMethods = "ag0057.safe_projection_methods";
            public const string Ag0059AllowPublicSwagger = "ag0059.allow_public_swagger";
            public const string Ag0062HeadersSetAtIngress = "ag0062.headers_set_at_ingress";
            public const string Ag0064MaxSpanAttributeNames = "ag0064.max_span_attribute_names";
            public const string Ag0065TrustedProxyHelpers = "ag0065.trusted_proxy_helpers";
            public const string Ag0066SecretNameParts = "ag0066.secret_name_parts";
        }

        /// <summary>The value used when the key is not set. Lists are in their <c>.editorconfig</c> form.</summary>
        public static class Defaults
        {
            public const string Ag0056AnonymousRouteAllowList = "health,healthz,ready,readiness,live,liveness,ping,version";
            public const string Ag0057SensitiveNameParts = "token,password,secret,apikey,connectionstring,cookie,authorization";
            public const string Ag0057SafeProjectionMethods = "";
            public const bool Ag0059AllowPublicSwagger = false;
            public const bool Ag0062HeadersSetAtIngress = false;
            public const string Ag0064MaxSpanAttributeNames = "MaxDateSpan";
            public const string Ag0065TrustedProxyHelpers = "";
            public const string Ag0066SecretNameParts = "hash,mac,signature,token,secret,apikey";
        }

        /// <summary>
        /// The trimmed value of <paramref name="key"/> for <paramref name="tree"/>, or null when the key is not set.
        /// A key that is set to nothing returns an empty string. A key set to <c>unset</c> (any case) returns null,
        /// the same as a missing key.
        /// </summary>
        public static string Get(AnalyzerOptions options, SyntaxTree tree, string key)
        {
            if (options == null)
                throw new ArgumentNullException(nameof(options));
            if (tree == null)
                throw new ArgumentNullException(nameof(tree));
            if (key == null)
                throw new ArgumentNullException(nameof(key));

            if (!options.AnalyzerConfigOptionsProvider.GetOptions(tree).TryGetValue(key, out var value) || value == null)
                return null;

            var trimmed = value.Trim();
            return trimmed.Equals("unset", StringComparison.OrdinalIgnoreCase) ? null : trimmed;
        }

        /// <summary>
        /// The list in <paramref name="key"/>, or the list in <paramref name="defaultValue"/> when the key is not set.
        /// Throws a <see cref="FormatException"/> naming the key when the value is malformed.
        /// Rules that report a bad value as a diagnostic use <see cref="TryGetList"/>.
        /// </summary>
        public static ImmutableArray<string> GetList(AnalyzerOptions options, SyntaxTree tree, string key, string defaultValue)
        {
            var raw = Get(options, tree, key);
            return raw == null ? ParseList(defaultValue, "default of " + key) : ParseList(raw, key);
        }

        /// <summary>
        /// The map in <paramref name="key"/>, or the map in <paramref name="defaultValue"/> when the key is not set.
        /// Throws a <see cref="FormatException"/> naming the key when the value is malformed.
        /// Rules that report a bad value as a diagnostic use <see cref="TryGetMap"/>.
        /// </summary>
        public static ImmutableDictionary<string, string> GetMap(AnalyzerOptions options, SyntaxTree tree, string key, string defaultValue)
        {
            var raw = Get(options, tree, key);
            return raw == null ? ParseMap(defaultValue, "default of " + key) : ParseMap(raw, key);
        }

        /// <summary>
        /// The boolean in <paramref name="key"/> (<c>true</c> or <c>false</c>, any case), or <paramref name="defaultValue"/>
        /// when the key is not set. Throws a <see cref="FormatException"/> naming the key and the value when the value is
        /// not a boolean. Rules that report a bad value as a diagnostic use <see cref="TryGetBool"/>.
        /// </summary>
        public static bool GetBool(AnalyzerOptions options, SyntaxTree tree, string key, bool defaultValue)
        {
            if (!TryGetBool(options, tree, key, defaultValue, out var value, out var error))
                throw new FormatException(error);
            return value;
        }

        /// <summary>
        /// The list in <paramref name="key"/>. Returns false when the value is present but malformed;
        /// <paramref name="value"/> is then the default and <paramref name="error"/> names the option.
        /// A missing key or <c>unset</c> returns true with the default and a null error.
        /// </summary>
        public static bool TryGetList(AnalyzerOptions options, SyntaxTree tree, string key, string defaultValue, out ImmutableArray<string> value, out string error)
        {
            return TryParse(Get(options, tree, key), key, defaultValue, ParseList, out value, out error);
        }

        /// <summary>
        /// The map in <paramref name="key"/>. Returns false when the value is present but malformed;
        /// <paramref name="value"/> is then the default and <paramref name="error"/> names the option.
        /// A missing key or <c>unset</c> returns true with the default and a null error.
        /// </summary>
        public static bool TryGetMap(AnalyzerOptions options, SyntaxTree tree, string key, string defaultValue, out ImmutableDictionary<string, string> value, out string error)
        {
            return TryParse(Get(options, tree, key), key, defaultValue, ParseMap, out value, out error);
        }

        /// <summary>
        /// The boolean in <paramref name="key"/>. Returns false when the value is present but not <c>true</c> or <c>false</c>;
        /// <paramref name="value"/> is then <paramref name="defaultValue"/> and <paramref name="error"/> names the option.
        /// A missing key or <c>unset</c> returns true with the default and a null error.
        /// </summary>
        public static bool TryGetBool(AnalyzerOptions options, SyntaxTree tree, string key, bool defaultValue, out bool value, out string error)
        {
            var raw = Get(options, tree, key);
            if (raw == null)
            {
                value = defaultValue;
                error = null;
                return true;
            }

            if (bool.TryParse(raw, out value))
            {
                error = null;
                return true;
            }

            value = defaultValue;
            error = $"Option '{key}' must be 'true' or 'false', but is '{raw}'.";
            return false;
        }

        private delegate T Parse<T>(string value, string optionName);

        private static bool TryParse<T>(string raw, string key, string defaultValue, Parse<T> parse, out T value, out string error)
        {
            if (raw == null)
            {
                value = parse(defaultValue, "default of " + key);
                error = null;
                return true;
            }

            try
            {
                value = parse(raw, key);
                error = null;
                return true;
            }
            catch (FormatException ex)
            {
                value = parse(defaultValue, "default of " + key);
                error = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Splits a comma separated list. Entries are trimmed and repeated entries are kept once, in first-seen order.
        /// Null or whitespace gives an empty list. In any other value an empty entry (<c>a,,b</c>, <c>a,b,</c>) is a typo and
        /// throws a <see cref="FormatException"/>.
        /// </summary>
        /// <param name="value">The option value.</param>
        /// <param name="optionName">The option name, used in the exception message.</param>
        public static ImmutableArray<string> ParseList(string value, string optionName = null)
        {
            if (string.IsNullOrWhiteSpace(value))
                return ImmutableArray<string>.Empty;

            var option = optionName == null ? "option" : $"option '{optionName}'";
            var builder = ImmutableArray.CreateBuilder<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var part in value.Split(','))
            {
                var entry = part.Trim();
                if (entry.Length == 0)
                    throw new FormatException($"The value '{value}' of {option} has an empty entry; remove the extra comma.");
                if (seen.Add(entry))
                    builder.Add(entry);
            }

            return builder.ToImmutable();
        }

        /// <summary>
        /// Splits a comma separated list of <c>key:value</c> pairs, split at the first colon and trimmed. Keys compare
        /// case-insensitively. Null or whitespace gives an empty map. An empty entry (<c>a:b,,c:d</c>), an entry without a colon, with an
        /// empty key or value, or a repeated key throws a <see cref="FormatException"/>.
        /// </summary>
        /// <param name="value">The option value.</param>
        /// <param name="optionName">The option name, used in the exception message.</param>
        public static ImmutableDictionary<string, string> ParseMap(string value, string optionName = null)
        {
            var map = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(value))
                return map.ToImmutable();

            var option = optionName == null ? "option" : $"option '{optionName}'";
            foreach (var part in value.Split(','))
            {
                var entry = part.Trim();
                if (entry.Length == 0)
                    throw new FormatException($"The value '{value}' of {option} has an empty entry; remove the extra comma.");

                var colon = entry.IndexOf(':');
                var entryKey = colon < 0 ? string.Empty : entry.Substring(0, colon).Trim();
                var entryValue = colon < 0 ? string.Empty : entry.Substring(colon + 1).Trim();
                if (entryKey.Length == 0 || entryValue.Length == 0)
                    throw new FormatException($"Entry '{entry}' of {option} must have the form 'name:value'.");
                if (map.ContainsKey(entryKey))
                    throw new FormatException($"Entry '{entryKey}' is repeated in {option}.");

                map.Add(entryKey, entryValue);
            }

            return map.ToImmutable();
        }
    }
}
