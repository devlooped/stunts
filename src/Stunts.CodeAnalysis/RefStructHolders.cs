using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis;

namespace Stunts
{
    /// <summary>
    /// What a stunt with a ref struct in a signature needs from a project: <c>StructRef&lt;T&gt;</c>,
    /// <c>SpanRef&lt;T&gt;</c> and <c>ReadOnlySpanRef&lt;T&gt;</c>, which the .NET 9 and later builds of
    /// Stunts.dll contain, and C# 13 or later, to pass a ref struct as their type argument.
    /// The generated stunt does not compile without both.
    /// </summary>
    static class RefStructHolders
    {
        // LanguageVersion.CSharp13, the first version with the allows ref struct constraint.
        const int AllowsRefStruct = 1300;
        static readonly ConcurrentDictionary<Type, PropertyInfo?> languageVersionProperty = new();

        /// <summary>The compilation references the holders and its language version can use them.</summary>
        public static bool Supported(Compilation compilation, ParseOptions parseOptions)
            => SupportedByLanguage(parseOptions) && Referenced(compilation);

        /// <summary>The language version is C# 13 or later.</summary>
        public static bool SupportedByLanguage(ParseOptions parseOptions)
            => LanguageVersion(parseOptions) >= AllowsRefStruct;

        /// <summary>
        /// The compilation targets a runtime with by-ref-like generics (.NET 9 or later) and sees
        /// <c>Stunts.StructRef&lt;T&gt;</c>, <c>Stunts.SpanRef&lt;T&gt;</c> and
        /// <c>Stunts.ReadOnlySpanRef&lt;T&gt;</c>.
        /// </summary>
        public static bool Referenced(Compilation compilation)
            => compilation.SupportsRuntimeCapability(RuntimeCapability.ByRefLikeGenerics) &&
               compilation.GetTypeByMetadataName("Stunts.StructRef`1") is not null &&
               compilation.GetTypeByMetadataName("Stunts.SpanRef`1") is not null &&
               compilation.GetTypeByMetadataName("Stunts.ReadOnlySpanRef`1") is not null;

        // The effective C# version, as the number of its LanguageVersion value. This assembly
        // cannot reference the C# compiler assembly (RS1038), so the property of
        // CSharpParseOptions is read by name.
        static int LanguageVersion(ParseOptions parseOptions)
            => languageVersionProperty.GetOrAdd(parseOptions.GetType(), type => type.GetProperty("LanguageVersion"))?.GetValue(parseOptions) is Enum version
                ? Convert.ToInt32(version, CultureInfo.InvariantCulture) : 0;
    }
}
