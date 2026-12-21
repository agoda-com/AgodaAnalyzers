using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Agoda.Analyzers.AgodaCustom;
using Agoda.Analyzers.Test.Helpers;
using Microsoft.AspNetCore.Http;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Microsoft.Extensions.Primitives;
using NUnit.Framework;

namespace Agoda.Analyzers.Test.AgodaCustom
{
    // AG0066: secrets and MACs are compared in constant time.
    //
    // Axis             | Cases                                              | Tests
    // -----------------+----------------------------------------------------+------------------------------------------
    // Comparison form  | == / != on strings                                 | SignatureEqualityOperator, NotEquals
    //                  | string.Equals static / instance / comparison       | StringEquals*
    //                  | string.Compare / CompareOrdinal == 0 / != 0        | StringCompare*
    //                  | Enumerable / MemoryExtensions SequenceEqual        | HashSequenceEqual, SequenceEqual*
    //                  | byte[] == byte[] (reference equality), arrays Equals| ByteArray*
    // Operand origin   | name word, property, method, parameter, key        | Name*, MethodName, HeaderKey
    //                  | hash computation (ComputeHash, HashData)           | HashComputation*
    //                  | conversion wrappers, local initializers            | Wrapper*, LocalInitializer*
    //                  | numeric index of a differently named container     | NumericIndexer_NotFlagged
    //                  | two values from the same request                   | SameRequest*
    // Exemptions       | etag / cacheKey, constants, null, string.Empty     | ETag*, Cache*, Constant*
    //                  | non-string types, non-byte/char sequences          | NonString*, SequenceOfOtherType
    // Symbol identity  | System.Linq.Enumerable / System.Convert look-alike  | LookAlike*
    // Argument binding | string.Compare offsets named like a secret          | StringCompare_OffsetNamedLikeSecret
    // Options          | ag0066.secret_name_parts replaces the list          | AG0066CustomOptionUnitTests
    //                  | malformed value fails loudly                       | AG0066MalformedOptionUnitTests
    // Regression       | config secret vs request value; decoded stored hash | Regression_*
    [TestFixture]
    internal class AG0066UnitTests : AG0066TestBase
    {
        protected override string EditorConfig => null;

        // ---------------------------------------------------------------- comparison forms

        [Test]
        public async Task AG0066_SignatureEqualityOperator_Flagged()
        {
            await VerifyFlagged(
                "public bool Verify(string computedSignature, Dto request) => [|computedSignature == request.Signature|];",
                "computedSignature");
        }

        [Test]
        public async Task AG0066_NotEqualsOperator_Flagged()
        {
            await VerifyFlagged(
                "public bool Differs(string expectedToken, string provided) => [|expectedToken != provided|];",
                "expectedToken");
        }

        [Test]
        public async Task AG0066_StringEqualsStatic_Flagged()
        {
            await VerifyFlagged(
                "public bool Verify(string computedMac, string presented) => [|string.Equals(computedMac, presented)|];",
                "computedMac");
        }

        [Test]
        public async Task AG0066_StringEqualsStaticWithComparison_Flagged()
        {
            await VerifyFlagged(
                "public bool Verify(string computedMac, string presented) => [|string.Equals(presented, computedMac, StringComparison.Ordinal)|];",
                "computedMac");
        }

        [Test]
        public async Task AG0066_StringEqualsInstance_Flagged()
        {
            await VerifyFlagged(
                """
                public bool A(string computedMac, string presented) => [|computedMac.Equals(presented)|];
                public bool B(string computedMac, string presented) => [|presented.Equals(computedMac, StringComparison.Ordinal)|];
                """,
                "computedMac",
                "computedMac");
        }

        [Test]
        public async Task AG0066_ObjectEqualsOfTwoStrings_Flagged()
        {
            await VerifyFlagged(
                "public bool Verify(string computedMac, string presented) => [|object.Equals(computedMac, presented)|];",
                "computedMac");
        }

        [Test]
        public async Task AG0066_StringCompareEqualsZero_Flagged()
        {
            await VerifyFlagged(
                """
                public bool A(string storedHash, string presented) => [|string.Compare(storedHash, presented, StringComparison.Ordinal) == 0|];
                public bool B(string apiKey, string presented) => [|string.CompareOrdinal(presented, apiKey) != 0|];
                public bool C(string storedHash, string presented) => [|0 == string.Compare(storedHash, presented)|];
                """,
                "storedHash",
                "apiKey",
                "storedHash");
        }

        [Test]
        public async Task AG0066_StringCompareWithOffsets_BoundByParameter_Flagged()
        {
            await VerifyFlagged(
                "public bool Verify(string signature, string presented) => [|string.Compare(signature, 0, presented, 0, 8, StringComparison.Ordinal) == 0|];",
                "signature");
        }

        [Test]
        public async Task AG0066_StringCompare_OffsetNamedLikeSecret_NotFlagged()
        {
            await VerifyNotFlagged(
                "public bool Verify(string first, string second, int signatureOffset) => string.Compare(first, signatureOffset, second, 0, 4, StringComparison.Ordinal) == 0;");
        }

        [Test]
        public async Task AG0066_StringCompare_NotAnEqualityCheck_NotFlagged()
        {
            await VerifyNotFlagged(
                """
                public bool A(string storedHash, string presented) => string.Compare(storedHash, presented, StringComparison.Ordinal) > 0;
                public bool B(string storedHash, string presented) => string.Compare(storedHash, presented, StringComparison.Ordinal) == 1;
                public int C(string storedHash, string presented) => string.Compare(storedHash, presented, StringComparison.Ordinal);
                """);
        }

        [Test]
        public async Task AG0066_HashSequenceEqual_Flagged()
        {
            await VerifyFlagged(
                "public bool Verify(SHA256 sha, byte[] data, byte[] expected) => [|sha.ComputeHash(data).SequenceEqual(expected)|];",
                "ComputeHash");
        }

        [Test]
        public async Task AG0066_SequenceEqualStaticAndSpan_Flagged()
        {
            await VerifyFlagged(
                """
                public bool A(byte[] computedMac, byte[] presented) => [|Enumerable.SequenceEqual(computedMac, presented)|];
                public bool B(byte[] computedMac, byte[] presented) => [|computedMac.AsSpan().SequenceEqual(presented)|];
                public bool C(string signature, string presented) => [|signature.SequenceEqual(presented)|];
                public bool D(string signature, string presented) => [|signature.AsSpan().SequenceEqual(presented.AsSpan())|];
                """,
                "computedMac",
                "computedMac",
                "signature",
                "signature");
        }

        [Test]
        public async Task AG0066_SequenceEqualOfOtherElementType_NotFlagged()
        {
            await VerifyNotFlagged(
                """
                public bool A(List<int> tokenIds, List<int> other) => tokenIds.SequenceEqual(other);
                public bool B(string[] tokens, string[] other) => tokens.SequenceEqual(other);
                public bool C(byte[] data, byte[] other) => data.SequenceEqual(other);
                """);
        }

        [Test]
        public async Task AG0066_FixedTimeEquals_NotFlagged()
        {
            await VerifyNotFlagged(
                """
                public bool A(byte[] computedMac, byte[] presented) => CryptographicOperations.FixedTimeEquals(computedMac, presented);
                public bool B(string computedSignature, string presented) =>
                    CryptographicOperations.FixedTimeEquals(Convert.FromHexString(computedSignature), Convert.FromHexString(presented));
                public bool C(string storedHash, string presented) =>
                    CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(storedHash), Encoding.UTF8.GetBytes(presented));
                """);
        }

        // ---------------------------------------------------------------- operands

        [Test]
        public async Task AG0066_SecretNamedMembers_Flagged()
        {
            await VerifyFlagged(
                """
                public string Secret { get; set; }
                private string _tokenValue;
                public bool A(Dto request, string presented) => [|request.Token == presented|];
                public bool B(string apiKey, string presented) => [|apiKey == presented|];
                public bool C(string api_key, string presented) => [|api_key == presented|];
                public bool D(string clientSecret, string presented) => [|clientSecret == presented|];
                public bool E(string presented) => [|Secret == presented|];
                public bool F(string presented) => [|_tokenValue == presented|];
                public bool G(string x509Hash, string presented) => [|x509Hash == presented|];
                """,
                "Token",
                "apiKey",
                "api_key",
                "clientSecret",
                "Secret",
                "_tokenValue",
                "x509Hash");
        }

        [Test]
        public async Task AG0066_SecretNamedMethodAndAwait_Flagged()
        {
            await VerifyFlagged(
                """
                string GetSecret() => "";
                Task<string> LoadToken() => Task.FromResult("");
                public bool A(string presented) => [|GetSecret() == presented|];
                public async Task<bool> B(string presented) => [|await LoadToken() == presented|];
                """,
                "GetSecret",
                "LoadToken");
        }

        [Test]
        public async Task AG0066_ConditionalAccess_Flagged()
        {
            await VerifyFlagged(
                "public bool Verify(Dto request, string presented) => [|request?.Signature == presented|];",
                "Signature");
        }

        [Test]
        public async Task AG0066_HeaderKeyNamesTheValue_Flagged()
        {
            await VerifyFlagged(
                """
                public bool A(string computedText) => [|Request.Headers["X-Hub-Signature-256"] == computedText|];
                public bool B(string presented) => [|Config["ApiKey"] == presented|];
                public bool C(string presented) => [|Environment.GetEnvironmentVariable("SIGNING_SECRET") == presented|];
                """,
                "X-Hub-Signature-256",
                "ApiKey",
                "SIGNING_SECRET");
        }

        [Test]
        public async Task AG0066_HashComputationResult_Flagged()
        {
            await VerifyFlagged(
                """
                public bool A(HMACSHA256 hmac, byte[] payload, string presented) =>
                    [|Convert.ToBase64String(hmac.ComputeHash(payload)) == presented|];
                public bool B(byte[] payload, string presented) =>
                    [|Convert.ToHexString(SHA256.HashData(payload)) != presented|];
                public bool C(byte[] key, byte[] payload, byte[] presentedBytes) =>
                    [|HMACSHA256.HashData(key, payload).SequenceEqual(presentedBytes)|];
                public bool D(HashAlgorithm algorithm, byte[] payload, string presented) =>
                    [|Convert.ToBase64String(algorithm.ComputeHash(payload)).ToLowerInvariant().Trim() == presented|];
                """,
                "ComputeHash",
                "HashData",
                "HashData",
                "ComputeHash");
        }

        [Test]
        public async Task AG0066_LocalInitializersAreFollowed_Flagged()
        {
            await VerifyFlagged(
                """
                public bool A(byte[] payload, string presented)
                {
                    var digest = SHA256.HashData(payload);
                    var text = Convert.ToHexString(digest);
                    return [|text == presented|];
                }

                public bool B(string presented)
                {
                    var expected = Config["SecretToken"];
                    return [|expected == presented|];
                }
                """,
                "HashData",
                "SecretToken");
        }

        [Test]
        public async Task AG0066_StringValuesComparison_Flagged()
        {
            await VerifyFlagged(
                "public bool Verify(string computedSignature) => [|computedSignature == Request.Headers[\"X-Signature\"]|];",
                "computedSignature");
        }

        [Test]
        public async Task AG0066_InServiceClass_Flagged()
        {
            // Not an endpoint rule: a comparison anywhere in the code is in scope.
            await VerifyFlagged(
                "public bool Verify(string secret, string provided) => [|secret == provided|];",
                "secret");
        }

        // ---------------------------------------------------------------- names that are not secrets

        [Test]
        public async Task AG0066_NamesWithoutASecretWord_NotFlagged()
        {
            await VerifyNotFlagged(
                """
                public bool A(string machine, string other) => machine == other;
                public bool B(string hashtag, string other) => hashtag == other;
                public bool C(string tokenizer, string other) => tokenizer == other;
                public bool D(string name, string other) => name == other;
                public bool E(string hmacValue, string other) => hmacValue == other;
                public bool F(Dto request, string other) => request.Name == other;
                """);
        }

        [Test]
        public async Task AG0066_ETagComparison_NotFlagged()
        {
            await VerifyNotFlagged(
                """
                public bool A(string etag, string incoming) => etag == incoming;
                public bool B(string computedETag, Dto request) => computedETag == request.IfNoneMatch;
                public bool C(string ifNoneMatchETag, string token) => ifNoneMatchETag == token;
                public bool D(SHA256 sha, byte[] payload, string incoming)
                {
                    var etag = Convert.ToBase64String(sha.ComputeHash(payload));
                    return etag != incoming;
                }
                """);
        }

        [Test]
        public async Task AG0066_CacheKeyComparison_NotFlagged()
        {
            await VerifyNotFlagged(
                """
                public bool A(string cacheKey, string other) => cacheKey == other;
                public bool B(string cache_key, string hash) => string.Equals(cache_key, hash);
                public bool C(byte[] payload, string cacheKey) => Convert.ToHexString(SHA256.HashData(payload)) == cacheKey;
                """);
        }

        // ---------------------------------------------------------------- constants

        [Test]
        public async Task AG0066_ConstantNullAndEmptyOperands_NotFlagged()
        {
            await VerifyNotFlagged(
                """
                const string Bearer = "Bearer";
                public bool A(string token) => token == null;
                public bool B(string tokenType) => tokenType == "Bearer";
                public bool C(string hash) => hash == string.Empty;
                public bool D(string token) => token != "";
                public bool E(string tokenType) => string.Equals(tokenType, Bearer, StringComparison.Ordinal);
                public bool F(string token) => null != token;
                public bool G(string signature) => signature == default;
                public bool H(string storedHash) => string.Compare(storedHash, "none", StringComparison.Ordinal) == 0;
                """);
        }

        // ---------------------------------------------------------------- types

        [Test]
        public async Task AG0066_ByteArrayReferenceEquality_NotFlagged()
        {
            await VerifyNotFlagged(
                """
                public bool A(byte[] hash, byte[] other) => hash == other;
                public bool B(byte[] hash, byte[] other) => hash != other;
                public bool C(byte[] hash, byte[] other) => hash.Equals(other);
                """);
        }

        [Test]
        public async Task AG0066_NonStringOperands_NotFlagged()
        {
            await VerifyNotFlagged(
                """
                public bool A(int tokenCount, int other) => tokenCount == other;
                public bool B(Guid token, Guid other) => token == other;
                public bool C(int hashCode, int other) => hashCode == other;
                public bool D(Dto request) => request.Hash.Length == 32;
                """);
        }

        [Test]
        public async Task AG0066_NumericIndexOfNamedContainer_NotFlagged()
        {
            // The name of the container is not the name of the value: parts of a token are not secrets.
            await VerifyNotFlagged(
                """
                public bool A(string[] tokenSegments, string userId) => tokenSegments[0] == userId;
                public bool B(string encryptedToken, string userId)
                {
                    var tokenSegments = encryptedToken.Split('.');
                    return string.Equals(tokenSegments[0], userId) && tokenSegments[1] != userId;
                }
                public bool C(Dictionary<string, string> secrets, string clientId, string value) => secrets[clientId] == value;
                """);
        }

        // ---------------------------------------------------------------- the same request

        [Test]
        public async Task AG0066_TwoValuesFromTheSameRequest_NotFlagged()
        {
            await VerifyNotFlagged(
                """
                public bool A() => Request.Cookies["tokenX"] != Request.Cookies["token"];
                public bool B()
                {
                    var tokenX = Request.Cookies["tokenX"];
                    var token = Request.Cookies["token"];
                    return tokenX != token;
                }
                """);
        }

        [Test]
        public async Task AG0066_RequestValueAgainstAServerValue_Flagged()
        {
            await VerifyFlagged(
                """
                string storedToken = "";
                public bool A() => [|Request.Cookies["token"] != storedToken|];
                """,
                "token");
        }

        // ---------------------------------------------------------------- symbol identity

        [Test]
        public async Task AG0066_SourceDefinedEnumerableLookAlike_NotFlagged()
        {
            await VerifyNotFlagged(
                "public bool Verify(byte[] computedMac, byte[] presented) => System.Linq.Enumerable.SequenceEqual(computedMac, presented);",
                """
                namespace System.Linq
                {
                    public static class Enumerable
                    {
                        public static bool SequenceEqual<T>(this System.Collections.Generic.IEnumerable<T> first, System.Collections.Generic.IEnumerable<T> second) => true;
                    }
                }
                """);
        }

        [Test]
        public async Task AG0066_SourceDefinedConvertLookAlike_NotFlagged()
        {
            // The look-alike is not a conversion that keeps the value, so the name of its result is all there is.
            await VerifyNotFlagged(
                "public bool Verify(string payload, string presented) => System.Convert.ToBase64String(payload) == presented;",
                """
                namespace System
                {
                    public static class Convert
                    {
                        public static string ToBase64String(string value) => value;
                    }
                }
                """);
        }

        [Test]
        public async Task AG0066_SourceDefinedStringValuesLookAlike_NotFlagged()
        {
            await VerifyNotFlagged(
                "public bool Verify(Microsoft.Extensions.Primitives.StringValues token, string presented) => token == presented;",
                """
                namespace Microsoft.Extensions.Primitives
                {
                    public struct StringValues
                    {
                        public static bool operator ==(StringValues left, string right) => true;
                        public static bool operator !=(StringValues left, string right) => false;
                        public override bool Equals(object obj) => true;
                        public override int GetHashCode() => 0;
                    }
                }
                """,
                useRealPrimitives: false);
        }

        // ---------------------------------------------------------------- regression shapes (generic rewrites)

        [Test]
        public async Task AG0066_Regression_ConfigSecretComparedToRequestValue_Flagged()
        {
            await VerifyFlagged(
                """
                public bool Authorize()
                {
                    var expected = Config["SecretToken"];
                    var provided = Request.Headers["Token"];
                    return [|expected == provided|];
                }
                """,
                "SecretToken");
        }

        [Test]
        public async Task AG0066_Regression_ConfigSecretComparedToRequestValue_FixedTime_NotFlagged()
        {
            await VerifyNotFlagged(
                """
                public bool Authorize()
                {
                    string expected = Config["SecretToken"];
                    string provided = Request.Headers["Token"];
                    if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(provided)) return false;
                    return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(provided));
                }
                """);
        }

        [Test]
        public async Task AG0066_Regression_StoredHashDecodedToTextAndCompared_Flagged()
        {
            await VerifyFlagged(
                """
                public bool Verify(string value)
                {
                    byte[] storedHash = Convert.FromBase64String(value);
                    byte[] calcHash = ComputeHash(value);
                    if ([|Encoding.UTF8.GetString(storedHash) == Encoding.UTF8.GetString(calcHash)|])
                    {
                        return true;
                    }

                    return false;
                }

                private static byte[] ComputeHash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
                """,
                "storedHash");
        }

        [Test]
        public async Task AG0066_Regression_StoredHashDecodedToTextAndCompared_FixedTime_NotFlagged()
        {
            await VerifyNotFlagged(
                """
                public bool Verify(string value)
                {
                    byte[] storedHash = Convert.FromBase64String(value);
                    byte[] calcHash = ComputeHash(value);
                    if (CryptographicOperations.FixedTimeEquals(storedHash, calcHash))
                    {
                        return true;
                    }

                    return false;
                }

                private static byte[] ComputeHash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
                """);
        }

        // ---------------------------------------------------------------- operands of string.Equals

        [Test]
        public async Task AG0066_StringEquals_StringValuesArgument_Flagged()
        {
            // The StringValues argument converts to the string parameter; the operand is taken as bound, then classified.
            await VerifyFlagged(
                """
                public bool A() => [|string.Equals(Config["SecretToken"], Request.Headers["Token"], StringComparison.Ordinal)|];
                public bool B() => [|string.Equals(Request.Headers["Token"], Config["SecretToken"])|];
                """,
                "SecretToken",
                "Token");
        }

        // ---------------------------------------------------------------- reference equality

        [Test]
        public async Task AG0066_ObjectCastOperands_ReferenceEquality_NotFlagged()
        {
            await VerifyNotFlagged(
                """
                public bool A(string token, string presented) => (object)token == (object)presented;
                public bool B(string token, string presented) => (object)token != (object)presented;
                public bool C(string token, string presented) => (object)token == presented;
                """);
        }

        // ---------------------------------------------------------------- ?? branches

        [Test]
        public async Task AG0066_CoalesceWithAServerSecretBranch_Flagged()
        {
            await VerifyFlagged(
                """
                public bool A()
                {
                    var expected = Request.Cookies["override"] ?? Config["SecretToken"];
                    return [|expected == Request.Cookies["token"]|];
                }
                """,
                "SecretToken");
        }

        [Test]
        public async Task AG0066_CoalesceOfRequestValuesOnly_NotFlagged()
        {
            await VerifyNotFlagged(
                """
                public bool A()
                {
                    var current = Request.Cookies["tokenA"] ?? Request.Cookies["tokenB"];
                    return current != Request.Cookies["token"];
                }
                public bool B() => (Request.Cookies["tokenA"] ?? "") != Request.Cookies["token"];
                """);
        }

        // ---------------------------------------------------------------- reassigned locals

        [Test]
        public async Task AG0066_ReassignedLocal_UsesTheReachingAssignment_Flagged()
        {
            await VerifyFlagged(
                """
                public bool A()
                {
                    var expected = Request.Cookies["token"];
                    expected = Config["SecretToken"];
                    return [|expected == Request.Cookies["presented"]|];
                }
                """,
                "SecretToken");
        }

        [Test]
        public async Task AG0066_ReassignedLocal_NotDecidable_NotExempt_Flagged()
        {
            await VerifyFlagged(
                """
                void Refresh(out string value) { value = null; }
                public bool A(bool flag)
                {
                    var current = Request.Cookies["token"];
                    if (flag) { current = Config["other"]; }
                    return [|current == Request.Cookies["tokenX"]|];
                }
                public bool B()
                {
                    var current = Request.Cookies["token"];
                    Refresh(out current);
                    return [|current == Request.Cookies["tokenX"]|];
                }
                public bool C(string[] values)
                {
                    var current = Request.Cookies["token"];
                    foreach (var value in values) { current = value; }
                    return [|current == Request.Cookies["tokenX"]|];
                }
                """,
                "tokenX",
                "tokenX",
                "tokenX");
        }

        [Test]
        public async Task AG0066_ReassignedLocal_ReachingAssignmentFromRequest_NotFlagged()
        {
            await VerifyNotFlagged(
                """
                public bool A()
                {
                    var token = Config["x"];
                    token = Request.Cookies["a"];
                    return token != Request.Cookies["b"];
                }
                """);
        }

        // ---------------------------------------------------------------- constant byte sequences

        [Test]
        public async Task AG0066_ComparisonWithConstantBytes_NotFlagged()
        {
            await VerifyNotFlagged(
                """
                static readonly byte[] PngSignature = { 0x89, 0x50 };
                static readonly Dictionary<string, List<byte[]>> FileSignatures = new Dictionary<string, List<byte[]>>
                {
                    { ".png", new List<byte[]> { new byte[] { 0x89, 0x50 } } },
                };
                public bool A(byte[] signatureBytes) => signatureBytes.SequenceEqual(new byte[] { 0x89, 0x50 });
                public bool B(byte[] signatureBytes) => signatureBytes.SequenceEqual(new[] { (byte)0x89, (byte)0x50 });
                public bool C(byte[] data) => data.Take(2).SequenceEqual(PngSignature);
                public bool D(byte[] signatureBytes) => signatureBytes.AsSpan().SequenceEqual("PNG"u8);
                public bool E(string ext, byte[] header)
                {
                    var signatures = FileSignatures[ext];
                    return signatures.Any(signature => header.Take(signature.Length).SequenceEqual(signature));
                }
                public bool F(byte[] header)
                {
                    foreach (var signature in FileSignatures[".png"])
                    {
                        if (header.SequenceEqual(signature)) return true;
                    }

                    return false;
                }
                """);
        }

        [Test]
        public async Task AG0066_StaticReadonlyArrayFilledLater_NotFixedData_Flagged()
        {
            await VerifyFlagged(
                """
                static readonly byte[] ExpectedMac = { 0x01, 0x02 };
                public void Load(byte secretByte) => ExpectedMac[0] = secretByte;
                public bool A(byte[] presentedMac) => [|ExpectedMac.SequenceEqual(presentedMac)|];
                """,
                "ExpectedMac");
        }

        [Test]
        public async Task AG0066_ComparisonWithComputedBytes_Flagged()
        {
            await VerifyFlagged(
                """
                static byte[] Computed() => new byte[0];
                static readonly byte[] Mac = { (byte)DateTime.Now.Second };
                static readonly byte[] CurrentSignature = Computed();
                static byte[] KnownSignature = { 0x89 };
                public bool A(byte[] data) => [|data.SequenceEqual(Mac)|];
                public bool B(byte[] data) => [|data.SequenceEqual(CurrentSignature)|];
                public bool C(byte[] data) => [|data.SequenceEqual(KnownSignature)|];
                public bool D(byte[] header, List<byte[]> signatures) => signatures.Any(signature => [|header.SequenceEqual(signature)|]);
                """,
                "Mac",
                "CurrentSignature",
                "KnownSignature",
                "signature");
        }

        // ---------------------------------------------------------------- request provenance

        [Test]
        public async Task AG0066_ResponseHeaderComparedWithRequestHeader_Flagged()
        {
            // IHeaderDictionary is the type of both: only the request object makes a read request data.
            await VerifyFlagged(
                """
                public bool A() => [|Response.Headers["X-Signature"] == Request.Headers["X-Signature"]|];
                public bool B(IHeaderDictionary headers) => [|headers["X-Token"] != Request.Headers["X-Token"]|];
                """,
                "X-Signature",
                "X-Token");
        }

        [Test]
        public async Task AG0066_RequestHeadersAndBoundCollectionParameters_NotFlagged()
        {
            // The bound collection parameters are parameters of controller actions, so MVC binds them from the request.
            await VerifyNotFlagged(
                "public bool A() => Request.Headers[\"X-Signature\"] != Request.Headers[\"X-Token\"];",
                """
                public class ItemsController
                {
                    public HttpRequest Request => null;
                    public bool B(IFormCollection form) => form["tokenA"] != form["tokenB"];
                    public bool C(IQueryCollection query) => query["tokenA"] != Request.Query["tokenB"];
                }
                """);
        }

        [Test]
        public async Task AG0066_HttpContextResponseHeader_IsNotRequestData_Flagged()
        {
            await VerifyFlagged(
                "public bool A() => [|Request.HttpContext.Response.Headers[\"X-Signature\"] == Request.Headers[\"X-Signature\"]|];",
                "X-Signature");
        }

        [Test]
        public async Task AG0066_CollectionParameterOfAServiceMethod_IsNotRequestData_Flagged()
        {
            await VerifyFlagged(
                "public bool A(IQueryCollection query) => [|query[\"tokenA\"] != Request.Query[\"tokenB\"]|];",
                "tokenA");
        }

        [Test]
        public async Task AG0066_ArrayElementEscapesThroughRefLocal_NotFixedData_Flagged()
        {
            await VerifyFlagged(
                """
                public bool A(byte[] presentedMac)
                {
                    var expected = new byte[] { 0x01, 0x02 };
                    ref byte first = ref expected[0];
                    first = 0x03;
                    return [|expected.SequenceEqual(presentedMac)|];
                }
                """,
                "presentedMac");
        }

        [Test]
        public async Task AG0066_ArrayLocalRebinding_IsNotAMutation_NotFlagged()
        {
            await VerifyNotFlagged(
                """
                public bool A(byte[] signature)
                {
                    byte[] magic;
                    magic = new byte[] { 0x89, 0x50 };
                    return magic.SequenceEqual(signature);
                }
                """);
        }

        [Test]
        public async Task AG0066_ReadInTheRightHandSideComesBeforeTheWrite_Flagged()
        {
            await VerifyFlagged(
                """
                public string A(string presented)
                {
                    var expected = Config["SecretToken"];
                    expected = [|expected == presented|] ? "" : "x";
                    return expected;
                }
                """,
                "SecretToken");
        }

        // ---------------------------------------------------------------- arrays that are written

        [Test]
        public async Task AG0066_LocalArrayWrittenBeforeTheRead_NotFixedData_Flagged()
        {
            await VerifyFlagged(
                """
                public bool A(byte secretByte, byte[] presentedMac)
                {
                    var expected = new byte[] { 0x01, 0x02 };
                    expected[0] = secretByte;
                    return [|expected.SequenceEqual(presentedMac)|];
                }
                public bool B(byte[] presentedMac)
                {
                    var expected = new byte[] { 0x01, 0x02 };
                    System.Security.Cryptography.RandomNumberGenerator.Fill(expected);
                    return [|expected.SequenceEqual(presentedMac)|];
                }
                public bool C(byte[] presentedMac, byte[] source)
                {
                    var expected = new byte[] { 0x01, 0x02 };
                    source.AsSpan().CopyTo(expected);
                    return [|expected.SequenceEqual(presentedMac)|];
                }
                public bool D(byte[] presentedMac)
                {
                    var expected = new byte[] { 0x01, 0x02 };
                    var view = expected.AsSpan();
                    view[0] = 0x03;
                    return [|expected.SequenceEqual(presentedMac)|];
                }
                public bool E(byte[] presentedMac)
                {
                    var expected = new byte[] { 0x01, 0x02 };
                    expected[1]++;
                    return [|expected.SequenceEqual(presentedMac)|];
                }
                """,
                "presentedMac",
                "presentedMac",
                "presentedMac",
                "presentedMac",
                "presentedMac");
        }

        [Test]
        public async Task AG0066_LocalArrayNeverWritten_FixedData_NotFlagged()
        {
            await VerifyNotFlagged(
                """
                public bool A(byte[] presentedMac)
                {
                    var expected = new byte[] { 0x01, 0x02 };
                    return expected[0] == presentedMac[0] && expected.Length == 2 && expected.SequenceEqual(presentedMac);
                }
                """);
        }

        // ---------------------------------------------------------------- latest write before the read

        [Test]
        public async Task AG0066_WriteAfterTheRead_IsIgnored_Flagged()
        {
            await VerifyFlagged(
                """
                public bool A(string presented)
                {
                    var expected = Config["SecretToken"];
                    var matches = [|expected == presented|];
                    expected = null;
                    return matches;
                }
                """,
                "SecretToken");
        }

        [Test]
        public async Task AG0066_WriteAfterTheReadInTheSameLoop_Unknown_NotExempt_Flagged()
        {
            await VerifyFlagged(
                """
                public bool A(string[] items)
                {
                    var expected = Request.Cookies["a"];
                    var result = false;
                    foreach (var item in items)
                    {
                        result |= [|expected == Request.Cookies["token"]|];
                        expected = Config["SecretToken"];
                    }

                    return result;
                }
                """,
                "token");
        }

        [Test]
        public async Task AG0066_LatestStraightLineWriteWins_NotFlagged()
        {
            await VerifyNotFlagged(
                """
                public bool A()
                {
                    var token = Request.Cookies["a"];
                    token = Config["x"];
                    token = Request.Cookies["b"];
                    return token != Request.Cookies["c"];
                }
                """);
        }

        [Test]
        public async Task AG0066_HashAssignedInABranch_IsUnknown_NotFlagged()
        {
            // A known limit: a write in a branch makes the value unknown, and an unknown value has no secret name.
            await VerifyNotFlagged(
                """
                public bool A(bool flag, byte[] data, string presented)
                {
                    string value = null;
                    if (flag) { value = Convert.ToHexString(SHA256.HashData(data)); }
                    return value == presented;
                }
                """);
        }
    }

    [TestFixture]
    internal class AG0066CustomOptionUnitTests : AG0066TestBase
    {
        protected override string EditorConfig => "ag0066.secret_name_parts = pin, otp";

        [Test]
        public async Task AG0066_CustomPartsReplaceTheDefaultList_Flagged()
        {
            await VerifyFlagged(
                """
                public bool A(string pin, string presented) => [|pin == presented|];
                public bool B(string oneTimeOtp, string presented) => [|string.Equals(presented, oneTimeOtp)|];
                """,
                "pin",
                "oneTimeOtp");
        }

        [Test]
        public async Task AG0066_CustomPartsReplaceTheDefaultList_DefaultWordsNotFlagged()
        {
            await VerifyNotFlagged(
                """
                public bool A(string token, string presented) => token == presented;
                public bool B(string computedSignature, string presented) => computedSignature == presented;
                """);
        }

        [Test]
        public async Task AG0066_ComputeHashOverloadDeclaredInSource_NotAHashComputation()
        {
            // With the option set to "pin" no name says hash, so only a real framework hash computation can be reported.
            await VerifyFlaggedWithTypes(
                """
                public bool A(MyHash hash, string text, string other) => hash.ComputeHash(text) == other;
                public bool B(MyHash hash, byte[] data, byte[] other) => [|hash.ComputeHash(data).SequenceEqual(other)|];
                """,
                """
                public sealed class MyHash : HashAlgorithm
                {
                    protected override void HashCore(byte[] array, int ibStart, int cbSize) { }
                    protected override byte[] HashFinal() => new byte[0];
                    public override void Initialize() { }
                    public string ComputeHash(string text) => text;
                }
                """,
                "ComputeHash");
        }

        [Test]
        public async Task AG0066_CustomParts_HashComputationStillFlagged()
        {
            await VerifyFlagged(
                "public bool Verify(SHA256 sha, byte[] data, byte[] expected) => [|sha.ComputeHash(data).SequenceEqual(expected)|];",
                "ComputeHash");
        }
    }

    [TestFixture]
    internal class AG0066EmptyOptionUnitTests : AG0066TestBase
    {
        protected override string EditorConfig => "ag0066.secret_name_parts =";

        [Test]
        public async Task AG0066_EmptyPartsList_NamesAreNotChecked()
        {
            await VerifyNotFlagged("public bool Verify(string token, string presented) => token == presented;");
        }
    }

    [TestFixture]
    internal class AG0066MalformedOptionUnitTests : AG0066TestBase
    {
        protected override string EditorConfig => "ag0066.secret_name_parts = token,,secret";

        [Test]
        public async Task AG0066_MalformedOption_DefaultListStaysInForce_NoAnalyzerFailure()
        {
            // The verifier counts AD0001 as a diagnostic, so one AG0066 and nothing else means the analyzer did not fail.
            await VerifyFlagged(
                """
                public bool A(string token, string presented) => [|token == presented|];
                public bool B(string signature, string presented) => [|signature == presented|];
                public bool C(string name, string presented) => name == presented;
                """,
                "token",
                "signature");
        }
    }

    /// <summary>The fixture shape shared by the AG0066 tests: a source template, location markers and an editorconfig.</summary>
    internal abstract class AG0066TestBase : DiagnosticVerifier
    {
        private const string Prelude = """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Security.Cryptography;
            using System.Text;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Http;

            public class AppConfig { public string this[string key] => key; }

            public class Dto
            {
                public string Token { get; set; }
                public string Signature { get; set; }
                public string Name { get; set; }
                public string IfNoneMatch { get; set; }
                public byte[] Hash { get; set; }
            }

            """;

        protected override DiagnosticAnalyzer DiagnosticAnalyzer => new AG0066CompareSecretsInConstantTime();

        protected override string DiagnosticId => AG0066CompareSecretsInConstantTime.DIAGNOSTIC_ID;

        /// <summary>The <c>.editorconfig</c> lines for the test project, or null for none.</summary>
        protected abstract string EditorConfig { get; }

        // The shared harness gives its documents no path, so no analyzer config applies to them. This keeps the shared
        // helper untouched: the documents get a path, and the options come from a global analyzer config.
        protected override Project CreateProjectImpl(string[] sources, string language, string[] filenames)
        {
            var projectId = ProjectId.CreateNewId(debugName: "TestProject");
            var solution = CreateSolution(projectId, language);

            if (EditorConfig != null)
            {
                solution = solution.AddAnalyzerConfigDocument(
                    DocumentId.CreateNewId(projectId),
                    ".globalconfig",
                    SourceText.From("is_global = true\n" + EditorConfig + "\n"),
                    filePath: "/.globalconfig");
            }

            for (var i = 0; i < sources.Length; i++)
            {
                var name = filenames?[i] ?? "Test" + i + ".cs";
                solution = solution.AddDocument(
                    DocumentId.CreateNewId(projectId, debugName: name),
                    name,
                    SourceText.From(sources[i]),
                    filePath: name);
            }

            return solution.GetProject(projectId);
        }

        /// <summary>
        /// Wraps <paramref name="members"/> in a class. <c>[|</c> and <c>|]</c> mark the expression the diagnostic is
        /// reported on. Returns the source and the locations of the markers.
        /// </summary>
        protected static string Wrap(string members, string extraTypes, bool stripMarkers)
        {
            var source = Prelude + extraTypes + "\npublic class Subject\n{\n    public AppConfig Config = new AppConfig();\n    public HttpRequest Request => null;\n    public HttpResponse Response => null;\n\n"
                         + string.Join("\n", members.Split('\n').Select(l => "    " + l)) + "\n}\n";
            return stripMarkers ? source.Replace("[|", string.Empty).Replace("|]", string.Empty) : source;
        }

        private static CodeDescriptor Descriptor(string source) => new CodeDescriptor
        {
            Code = source,
            References = new[]
            {
                typeof(HMACSHA256).Assembly,
                typeof(HttpRequest).Assembly,
                typeof(IHeaderDictionary).Assembly,
                typeof(StringValues).Assembly,
            },
        };

        protected async Task VerifyFlagged(string members, params string[] operandNames)
        {
            await VerifyFlaggedWithTypes(members, string.Empty, operandNames);
        }

        protected async Task VerifyFlaggedWithTypes(string members, string extraTypes, params string[] operandNames)
        {
            var marked = Wrap(members, extraTypes, false);
            var locations = new List<DiagnosticLocation>();
            var builder = new StringBuilder();
            var line = 1;
            var column = 1;
            for (var i = 0; i < marked.Length; i++)
            {
                if (marked[i] == '[' && i + 1 < marked.Length && marked[i + 1] == '|')
                {
                    if (locations.Count >= operandNames.Length)
                        Assert.Fail("More [| markers than operand names.");
                    locations.Add(new DiagnosticLocation(line, column, operandNames[locations.Count]));
                    i++;
                    continue;
                }

                if (marked[i] == '|' && i + 1 < marked.Length && marked[i + 1] == ']')
                {
                    i++;
                    continue;
                }

                builder.Append(marked[i]);
                if (marked[i] == '\n')
                {
                    line++;
                    column = 1;
                }
                else
                {
                    column++;
                }
            }

            Assert.That(locations.Count, Is.EqualTo(operandNames.Length), "Every operand name needs a [| marker.");
            await VerifyDiagnosticsAsync(Descriptor(builder.ToString()), locations.ToArray());
        }

        protected async Task VerifyNotFlagged(string members, string extraTypes = "", bool useRealPrimitives = true)
        {
            var source = Wrap(members, extraTypes, true);
            if (!useRealPrimitives)
            {
                // The fixture declares its own Microsoft.Extensions.Primitives; it must not meet the real assembly.
                var descriptor = new CodeDescriptor
                {
                    Code = source.Replace("using Microsoft.AspNetCore.Http;", string.Empty).Replace("public HttpRequest Request => null;", string.Empty).Replace("public HttpResponse Response => null;", string.Empty),
                    References = new[] { typeof(HMACSHA256).Assembly },
                };
                await VerifyDiagnosticsAsync(descriptor, EmptyDiagnosticResults);
                return;
            }

            await VerifyDiagnosticsAsync(Descriptor(source), EmptyDiagnosticResults);
        }
    }
}
