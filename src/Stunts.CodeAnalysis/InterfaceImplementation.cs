using System.Linq;
using Microsoft.CodeAnalysis;

namespace Stunts.CodeAnalysis;

static class InterfaceImplementation
{
    public static ISymbol? InaccessibleMember(INamedTypeSymbol type, Compilation compilation)
    {
        var interfaces = type.TypeKind == TypeKind.Interface
            ? type.AllInterfaces.Insert(0, type)
            : type.AllInterfaces;
        foreach (var iface in interfaces)
        {
            foreach (var member in iface.GetMembers())
            {
                if (member.IsStatic || !member.IsAbstract)
                    continue;
                var implementation = type.FindImplementationForInterfaceMember(member);
                if (implementation != null && !implementation.IsAbstract)
                    continue;

                var inaccessible = member switch
                {
                    IPropertySymbol property => new[] { property.GetMethod, property.SetMethod }
                        .FirstOrDefault(accessor => accessor != null && accessor.IsAbstract &&
                            !compilation.IsSymbolAccessibleWithin(accessor, compilation.Assembly)),
                    IEventSymbol ev => new[] { ev.AddMethod, ev.RemoveMethod }
                        .FirstOrDefault(accessor => accessor != null && accessor.IsAbstract &&
                            !compilation.IsSymbolAccessibleWithin(accessor, compilation.Assembly)),
                    IMethodSymbol method when method.MethodKind == MethodKind.Ordinary &&
                        !compilation.IsSymbolAccessibleWithin(method, compilation.Assembly) => method,
                    _ => null,
                };
                if (inaccessible != null)
                    return inaccessible;
            }
        }

        return null;
    }

    public static ISymbol? StaticAbstractMember(INamedTypeSymbol type)
    {
        var interfaces = type.TypeKind == TypeKind.Interface
            ? type.AllInterfaces.Insert(0, type)
            : type.AllInterfaces;
        foreach (var iface in interfaces)
        {
            foreach (var member in iface.GetMembers())
            {
                if (!member.IsStatic)
                    continue;

                var isStaticAbstract = member switch
                {
                    IPropertySymbol property => property.IsAbstract || property.GetMethod?.IsAbstract == true || property.SetMethod?.IsAbstract == true,
                    IEventSymbol ev => ev.IsAbstract || ev.AddMethod?.IsAbstract == true || ev.RemoveMethod?.IsAbstract == true,
                    IMethodSymbol method => method.IsAbstract && method.MethodKind is not (MethodKind.PropertyGet or MethodKind.PropertySet or MethodKind.EventAdd or MethodKind.EventRemove),
                    _ => false,
                };
                if (!isStaticAbstract)
                    continue;
                if (type.TypeKind != TypeKind.Interface && type.FindImplementationForInterfaceMember(member) != null)
                    continue;

                return member;
            }
        }

        return null;
    }

    public static INamedTypeSymbol? FileLocalType(ITypeSymbol type)
    {
        switch (type)
        {
            case IArrayTypeSymbol array:
                return FileLocalType(array.ElementType);
            case IPointerTypeSymbol pointer:
                return FileLocalType(pointer.PointedAtType);
            case INamedTypeSymbol named:
                if (named.IsFileLocal)
                    return named;
                if (named.ContainingType != null && FileLocalType(named.ContainingType) is INamedTypeSymbol containing)
                    return containing;
                foreach (var arg in named.TypeArguments)
                {
                    if (FileLocalType(arg) is INamedTypeSymbol argFileLocal)
                        return argFileLocal;
                }
                return null;
            default:
                return null;
        }
    }
}
