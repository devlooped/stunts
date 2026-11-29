using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis;

namespace Stunts
{
    /// <summary>
    /// What <c>StructRef&lt;T&gt;</c>, <c>SpanRef&lt;T&gt;</c> and <c>ReadOnlySpanRef&lt;T&gt;</c> need from a
    /// project: the <c>allows ref struct</c> constraint, in the language and in the runtime.
    /// </summary>
    /// <remarks>
    /// <see cref="SignatureRefGenerator"/> adds the holders only when both are supported, and a
    /// stunt with a ref struct in a signature does not compile without them.
    /// </remarks>
    static class RefStructHolders
    {
        // LanguageVersion.CSharp13, the first version with the allows ref struct constraint.
        const int AllowsRefStruct = 1300;
        static readonly ConcurrentDictionary<Type, PropertyInfo?> languageVersionProperty = new();

        /// <summary>Both the language version and the runtime support the holders.</summary>
        public static bool Supported(Compilation compilation, ParseOptions parseOptions)
            => SupportedByLanguage(parseOptions) && SupportedByRuntime(compilation);

        /// <summary>The language version is C# 13 or later.</summary>
        public static bool SupportedByLanguage(ParseOptions parseOptions)
            => LanguageVersion(parseOptions) >= AllowsRefStruct;

        /// <summary>The target runtime has by-ref-like generics (.NET 9 or later).</summary>
        public static bool SupportedByRuntime(Compilation compilation)
            => compilation.SupportsRuntimeCapability(RuntimeCapability.ByRefLikeGenerics);

        // The effective C# version, as the number of its LanguageVersion value. This assembly
        // cannot reference the C# compiler assembly (RS1038), so the property of
        // CSharpParseOptions is read by name.
        static int LanguageVersion(ParseOptions parseOptions)
            => languageVersionProperty.GetOrAdd(parseOptions.GetType(), type => type.GetProperty("LanguageVersion"))?.GetValue(parseOptions) is Enum version
                ? Convert.ToInt32(version, CultureInfo.InvariantCulture) : 0;
    }
}
