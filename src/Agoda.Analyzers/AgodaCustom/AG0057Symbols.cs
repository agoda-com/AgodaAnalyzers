using System;
using System.Collections.Immutable;
using System.Threading;
using Agoda.Analyzers.Helpers;
using Microsoft.CodeAnalysis;

namespace Agoda.Analyzers.AgodaCustom
{
    /// <summary>The types AG0057 recognises, resolved once per compilation. A type that is missing or ambiguous is null.</summary>
    internal sealed class AG0057Symbols
    {
        // TODO: replace this private copy with the shared framework-assembly check once Helpers exposes one.
        private static readonly string[] FrameworkAssemblyPrefixes = { "Microsoft.AspNetCore.", "Microsoft.Extensions." };
        private static readonly byte[] FrameworkPublicKeyToken = { 0xad, 0xb9, 0x79, 0x38, 0x29, 0xdd, 0xae, 0x60 };

        private readonly Compilation compilation;
        private readonly CancellationToken cancellationToken;
        private readonly Lazy<ImmutableHashSet<INamedTypeSymbol>> requestBoundTypes;

        private AG0057Symbols(Compilation compilation, CancellationToken cancellationToken)
        {
            this.compilation = compilation;
            this.cancellationToken = cancellationToken;
            requestBoundTypes = new Lazy<ImmutableHashSet<INamedTypeSymbol>>(
                () => AspNetCoreSymbols.GetRequestBoundTypes(compilation, cancellationToken));

            MelLogger = Resolve("Microsoft.Extensions.Logging.ILogger", true);
            MelLoggerExtensions = Resolve("Microsoft.Extensions.Logging.LoggerExtensions", true);
            SerilogLogger = Resolve("Serilog.ILogger", false);
            SerilogLog = Resolve("Serilog.Log", false);
            SerilogCoreLogger = Resolve("Serilog.Core.Logger", false);
            Activity = Resolve("System.Diagnostics.Activity", false);
            TelemetryClient = Resolve("Microsoft.ApplicationInsights.TelemetryClient", false);
            SupportProperties = Resolve("Microsoft.ApplicationInsights.DataContracts.ISupportProperties", false);
            HttpRequest = Resolve("Microsoft.AspNetCore.Http.HttpRequest", true);
            HttpContext = Resolve("Microsoft.AspNetCore.Http.HttpContext", true);
            HeaderDictionary = Resolve("Microsoft.AspNetCore.Http.IHeaderDictionary", true);
            CookieCollection = Resolve("Microsoft.AspNetCore.Http.IRequestCookieCollection", true);
            QueryCollection = Resolve("Microsoft.AspNetCore.Http.IQueryCollection", true);
            QueryString = Resolve("Microsoft.AspNetCore.Http.QueryString", true);
            SystemTextJson = Resolve("System.Text.Json.JsonSerializer", false);
            NewtonsoftJson = Resolve("Newtonsoft.Json.JsonConvert", false);
            CancellationToken = Resolve("System.Threading.CancellationToken", false);
            CancellationTokenSource = Resolve("System.Threading.CancellationTokenSource", false);
            Enumerable = Resolve("System.Linq.Enumerable", false);
            FormCollection = Resolve("Microsoft.AspNetCore.Http.IFormCollection", true);
            Configuration = Resolve("Microsoft.Extensions.Configuration.IConfiguration", true);
            StringValues = Resolve("Microsoft.Extensions.Primitives.StringValues", true);
        }

        public INamedTypeSymbol MelLogger { get; }

        public INamedTypeSymbol MelLoggerExtensions { get; }

        public INamedTypeSymbol SerilogLogger { get; }

        public INamedTypeSymbol SerilogLog { get; }

        public INamedTypeSymbol SerilogCoreLogger { get; }

        public INamedTypeSymbol Activity { get; }

        public INamedTypeSymbol TelemetryClient { get; }

        public INamedTypeSymbol SupportProperties { get; }

        public INamedTypeSymbol HttpRequest { get; }

        public INamedTypeSymbol HttpContext { get; }

        public INamedTypeSymbol HeaderDictionary { get; }

        public INamedTypeSymbol CookieCollection { get; }

        public INamedTypeSymbol QueryCollection { get; }

        public INamedTypeSymbol QueryString { get; }

        public INamedTypeSymbol SystemTextJson { get; }

        public INamedTypeSymbol NewtonsoftJson { get; }

        public INamedTypeSymbol CancellationToken { get; }

        public INamedTypeSymbol CancellationTokenSource { get; }

        public INamedTypeSymbol Enumerable { get; }

        public INamedTypeSymbol StringValues { get; }

        public INamedTypeSymbol FormCollection { get; }

        public INamedTypeSymbol Configuration { get; }

        /// <summary>The types ASP.NET Core model binding fills from the request, found once and only when asked.</summary>
        public ImmutableHashSet<INamedTypeSymbol> RequestBoundTypes => requestBoundTypes.Value;

        /// <summary>Null when the compilation references no logger, tracing or telemetry API this rule watches.</summary>
        public static AG0057Symbols Create(Compilation compilation, CancellationToken cancellationToken)
        {
            var symbols = new AG0057Symbols(compilation, cancellationToken);
            var hasSink = symbols.MelLogger != null || symbols.MelLoggerExtensions != null || symbols.SerilogLogger != null
                          || symbols.SerilogLog != null || symbols.SerilogCoreLogger != null || symbols.Activity != null
                          || symbols.TelemetryClient != null || symbols.SupportProperties != null;
            return hasSink ? symbols : null;
        }

        private INamedTypeSymbol Resolve(string metadataName, bool framework)
        {
            var type = compilation.GetTypeByMetadataName(metadataName);
            if (type == null)
                return null;
            return framework && !IsFrameworkAssembly(type.ContainingAssembly) ? null : type;
        }

        // A framework type is defined in a Microsoft.AspNetCore.* or Microsoft.Extensions.* assembly that carries the
        // Microsoft public key token, so an assembly or a source file that only borrows the name does not count.
        private static bool IsFrameworkAssembly(IAssemblySymbol assembly)
        {
            var name = assembly?.Name;
            if (name == null)
                return false;

            foreach (var prefix in FrameworkAssemblyPrefixes)
            {
                if (!name.StartsWith(prefix, StringComparison.Ordinal))
                    continue;

                var token = assembly.Identity.PublicKeyToken;
                if (token.IsDefault || token.Length != FrameworkPublicKeyToken.Length)
                    return false;
                for (var i = 0; i < token.Length; i++)
                {
                    if (token[i] != FrameworkPublicKeyToken[i])
                        return false;
                }

                return true;
            }

            return false;
        }
    }
}
