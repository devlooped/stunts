using Microsoft.CodeAnalysis;

namespace Stunts.CodeAnalysis;

/// <summary>
/// Finds the signatures the behavior pipeline cannot carry under any build setting, in boxed
/// arguments or in holders.
/// </summary>
static class RuntimeSignature
{
    /// <summary>
    /// The <see cref="StuntDiagnostics.UnsupportedRuntimeSignature"/> of the first member the
    /// stunt of the type intercepts with such a signature, or null when it has none.
    /// </summary>
    public static Diagnostic? Unsupported(INamedTypeSymbol type, Compilation compilation, Location location, bool constructors = true, bool refStructHolders = true)
        => UnsupportedInfo(type, compilation, constructors, refStructHolders) is (string member, string reason)
            ? Diagnostic.Create(StuntDiagnostics.UnsupportedRuntimeSignature, location, type.Name, member, reason)
            : null;

    public static (string Member, string Reason)? UnsupportedInfo(INamedTypeSymbol type, Compilation compilation, bool constructors = true, bool refStructHolders = true)
    {
        foreach (var member in InterceptedMembers.Of(type, compilation.Assembly, constructors, refStructHolders))
        {
            var reason =
                InterceptedMembers.Uses(member, IsSpecial) ? "uses TypedReference, ArgIterator, or RuntimeArgumentHandle" :
                ReturnsHeldByRef(member) ? "returns a ref struct or pointer by reference" :
                null;
            if (reason != null)
                return (member.ToDisplayString(), reason);
        }

        return null;
    }

    static bool IsSpecial(ITypeSymbol type)
        => type.SpecialType is SpecialType.System_TypedReference or SpecialType.System_ArgIterator or SpecialType.System_RuntimeArgumentHandle;

    // A ref return goes through Ref<T>, which cannot take as T the types that go through a
    // holder: ref structs and pointers.
    static bool ReturnsHeldByRef(ISymbol member) => member switch
    {
        IMethodSymbol method => (method.ReturnsByRef || method.ReturnsByRefReadonly) && IsHeld(method.ReturnType),
        IPropertySymbol property => (property.ReturnsByRef || property.ReturnsByRefReadonly) && IsHeld(property.Type),
        _ => false,
    };

    static bool IsHeld(ITypeSymbol type)
        => type.IsRefLikeType || type is ITypeParameterSymbol { AllowsRefLikeType: true } || type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer;
}
