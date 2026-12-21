using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;

namespace Agoda.Analyzers.AgodaCustom
{
    /// <summary>
    /// Decides whether an identifier names a secret. A name is split into words at case changes, digits and
    /// separators (<c>partnerToken</c> is <c>partner</c>, <c>token</c>; <c>APIKey</c> is <c>api</c>, <c>key</c>), and a configured
    /// part matches when one or more consecutive words spell it (<c>apikey</c> matches <c>ApiKey</c> and <c>api_key</c>;
    /// a plural matches too). A part found inside a longer word (<c>tokenizer</c>) does not match, and neither does a
    /// part that is followed by a word saying the value is not the secret itself (<c>TokenType</c>, <c>tokenCount</c>).
    /// </summary>
    internal static class AG0057SensitiveNames
    {
        // Words that, straight after a sensitive word, say the value describes the secret instead of holding it
        // (TokenType, tokenCount, TokenUrl, ExpiresAt). Id is accepted only when the sensitive word starts the name (tokenId),
        // so sessionTokenId is still reported. Header, Value and the like are not here: authorizationHeader holds the secret.
        private static readonly HashSet<string> Qualifiers = new HashSet<string>
        {
            "type", "types", "count", "length", "name", "names", "url", "uri", "expiry", "expires", "expiration",
        };

        private const string IdQualifier = "id";

        // For a number, a word like these means the symbol counts or measures things (PromptTokens, tokenCount, TotalPasswords).
        private static readonly HashSet<string> NumericMeasures = new HashSet<string>
        {
            "count", "num", "total", "length", "size",
        };

        /// <summary>Lower cases the configured parts and drops everything but letters and digits, so <c>api_key</c> is <c>apikey</c>.</summary>
        public static ImmutableArray<string> Normalize(ImmutableArray<string> parts)
        {
            var builder = ImmutableArray.CreateBuilder<string>();
            foreach (var part in parts)
            {
                var sb = new StringBuilder();
                foreach (var c in part)
                {
                    if (char.IsLetterOrDigit(c))
                        sb.Append(char.ToLowerInvariant(c));
                }

                if (sb.Length > 0)
                    builder.Add(sb.ToString());
            }

            return builder.ToImmutable();
        }

        /// <param name="name">The identifier, or a string literal key.</param>
        /// <param name="normalizedParts">The parts from <see cref="Normalize"/>.</param>
        /// <param name="numeric">
        /// True when the symbol is an integral or floating point number. A number is matched on the singular form only
        /// (a plural such as PromptTokens is a count), is exempt when a Count, Num, Total, Length or Size word is part of
        /// the name, and a trailing Id does not exempt it (a numeric TokenId or Pin is still a credential).
        /// </param>
        public static bool IsSensitive(string name, ImmutableArray<string> normalizedParts, bool numeric = false)
        {
            if (string.IsNullOrEmpty(name) || normalizedParts.IsDefaultOrEmpty)
                return false;

            var words = SplitWords(name);
            if (numeric && words.Any(NumericMeasures.Contains))
                return false;

            foreach (var part in normalizedParts)
            {
                for (var start = 0; start < words.Count; start++)
                {
                    var spelled = new StringBuilder();
                    for (var end = start; end < words.Count; end++)
                    {
                        spelled.Append(words[end]);
                        var candidate = spelled.ToString();
                        if (candidate == part || (!numeric && candidate == part + "s"))
                        {
                            if (!HasQualifierAfter(words, start, end + 1, numeric))
                                return true;
                            break;
                        }

                        if (candidate.Length > part.Length + 1)
                            break;
                    }
                }
            }

            return false;
        }

        internal static List<string> SplitWords(string name)
        {
            var words = new List<string>();
            var current = new StringBuilder();
            for (var i = 0; i < name.Length; i++)
            {
                var c = name[i];
                if (!char.IsLetterOrDigit(c))
                {
                    Flush(words, current);
                    continue;
                }

                if (current.Length > 0)
                {
                    var previous = name[i - 1];
                    var next = i + 1 < name.Length ? name[i + 1] : '\0';
                    var boundary = (char.IsLower(previous) && char.IsUpper(c))
                                   || char.IsDigit(previous) != char.IsDigit(c)
                                   || (char.IsUpper(previous) && char.IsUpper(c) && char.IsLower(next));
                    if (boundary)
                        Flush(words, current);
                }

                current.Append(char.ToLowerInvariant(c));
            }

            Flush(words, current);
            return words;
        }

        private static void Flush(List<string> words, StringBuilder current)
        {
            if (current.Length == 0)
                return;
            words.Add(current.ToString());
            current.Clear();
        }

        private static bool HasQualifierAfter(List<string> words, int start, int next, bool numeric)
        {
            if (next >= words.Count)
                return false;
            var following = words[next];
            return Qualifiers.Contains(following) || (following == IdQualifier && start == 0 && !numeric);
        }
    }
}
