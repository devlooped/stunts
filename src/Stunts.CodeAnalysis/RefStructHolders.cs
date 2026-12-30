using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Stunts.CodeAnalysis;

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
        public static bool Supported(Compilation compilation, ParseOptions? parseOptions)
            => parseOptions != null && SupportedByLanguage(parseOptions) && Referenced(compilation);

        /// <summary>
        /// The compilation references the holders and its own language version, the one of its syntax
        /// trees, can use them.
        /// </summary>
        public static bool Supported(Compilation compilation)
            => LanguageVersion(compilation) >= AllowsRefStruct && Referenced(compilation);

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

        /// <summary>Whether <paramref name="type"/> goes through a ref-struct holder in the pipeline.</summary>
        public static bool IsRefLike(ITypeSymbol type)
            => type.IsRefLikeType || type is ITypeParameterSymbol { AllowsRefLikeType: true };

        /// <summary>Whether the signature of <paramref name="member"/> requires a ref-struct holder.</summary>
        public static bool UsesRefStruct(ISymbol member)
            => InterceptedMembers.Uses(member, IsRefLike);

        /// <summary>
        /// Whether an overridable class member uses a ref struct and has a base implementation, so a
        /// stunt can inherit it instead of overriding it when ref-struct holders are unavailable.
        /// </summary>
        public static bool IsSkippableVirtual(ISymbol member)
            => member.ContainingType?.TypeKind == TypeKind.Class &&
               !IsAbstractOverride(member) &&
               UsesRefStruct(member);

        /// <summary>
        /// Whether <paramref name="type"/> has an intercepted member that requires ref-struct holders
        /// even when non-abstract virtual overrides are skipped (an abstract class member, interface
        /// member, delegate <c>Invoke</c>, or accessible constructor when <paramref name="constructors"/> is true).
        /// </summary>
        public static bool RequiresHolders(INamedTypeSymbol type, IAssemblySymbol assembly, bool constructors)
            => InterceptedMembers.Of(type, assembly, constructors, refStructHolders: false)
                .Any(UsesRefStruct);

        static bool IsAbstractOverride(ISymbol member)
        {
            if (member.IsAbstract)
                return true;

            if (member is IPropertySymbol property)
                return IsAbstractAccessor(property, static p => p.GetMethod) ||
                       IsAbstractAccessor(property, static p => p.SetMethod);

            return false;
        }

        static bool IsAbstractAccessor(IPropertySymbol property, Func<IPropertySymbol, IMethodSymbol?> accessor)
        {
            for (var current = property; current != null; current = current.OverriddenProperty)
            {
                if (accessor(current) is IMethodSymbol method)
                    return method.IsAbstract;
            }

            return false;
        }

        // The effective C# version, as the number of its LanguageVersion value. This assembly
        // cannot reference the C# compiler assembly (RS1038), so the property of
        // CSharpParseOptions or CSharpCompilation is read by name.
        static int LanguageVersion(object source)
            => languageVersionProperty.GetOrAdd(source.GetType(), type => type.GetProperty("LanguageVersion"))?.GetValue(source) is Enum version
                ? Convert.ToInt32(version, CultureInfo.InvariantCulture) : 0;
    }
}
