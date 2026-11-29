using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Stunts.CodeAnalysis
{
    /// <summary>
    /// Helper methods for dealing with <see cref="ISymbol"/>s.
    /// </summary>
    public static class SymbolExtensions
    {
        /// <summary>
        /// Retrieves the distinct set of symbols that can be intercepted from the 
        /// given list, by inspecting each one and all its properties and methods 
        /// recursively looking for symbols that can be intercepted via codegen.
        /// </summary>
        /// <param name="symbols"></param>
        /// <returns></returns>
        public static ImmutableHashSet<INamedTypeSymbol> InterceptableRecursively(this IEnumerable<INamedTypeSymbol> symbols)
        {
            var set = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            foreach (var symbol in symbols)
            {
                CollectSymbols(symbol, set);
            }
            return set.ToImmutableHashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        }

        static void CollectSymbols(INamedTypeSymbol symbol, HashSet<INamedTypeSymbol> set)
        {
            var members = symbol.GetMembers();
            // We only collect method return types and property types.
            // TODO: collecting byref/out  method parameters would be 
            // needed too to set their default values to mocks also...
            var candidates = members
                .OfType<IMethodSymbol>()
                .Where(s => !s.ReturnsVoid && s.ReturnType.CanBeIntercepted())
                .Select(s => s.ReturnType)
                .Concat(members

                .OfType<IPropertySymbol>()
                .Where(s => s.Type.CanBeIntercepted())
                .Select(s => s.Type))
                .OfType<INamedTypeSymbol>();

            foreach (var candidate in candidates)
            {
                if (set.Add(candidate))
                    CollectSymbols(candidate, set);
            }
        }

        /// <summary>
        /// Whether the attribute class is the given registration attribute, such as
        /// <see cref="StuntAttribute{T}"/>, with any number of type arguments.
        /// </summary>
        public static bool IsRegistrationAttribute(this INamedTypeSymbol type, Type registrationAttribute)
        {
            var name = registrationAttribute.Name;
            var tick = name.IndexOf('`');
            if (tick > 0)
                name = name.Substring(0, tick);

            return type.Name == name &&
                type.ContainingType == null &&
                type.ContainingNamespace.ToDisplayString() == registrationAttribute.Namespace;
        }

        /// <summary>
        /// Sorts and validates types so that the base class is the first and the remaining 
        /// interface implementations are the rest.
        /// </summary>
        /// <exception cref="ArgumentException">The list of types is invalid for a generator invocation.</exception>
        public static (INamedTypeSymbol? baseType, ImmutableArray<INamedTypeSymbol> additionalInterfaces) ValidateGeneratorTypes(this IEnumerable<INamedTypeSymbol> types)
        {
            var symbols = types.ToArray();
            if (symbols.Length == 0)
                throw new ArgumentException(ThisAssembly.Strings.SymbolRequired);

            if (symbols.Any(symbol => symbol.TypeKind == TypeKind.Delegate))
            {
                if (symbols.Length == 1)
                    return (symbols[0], ImmutableArray<INamedTypeSymbol>.Empty);

                throw new ArgumentException(ThisAssembly.Strings.InvalidStuntTypes(string.Join(",", symbols.Select(symbol => symbol.Name))));
            }

            var baseType = default(INamedTypeSymbol);
            var additionalInterfaces = default(IEnumerable<INamedTypeSymbol>);
            if (symbols[0].TypeKind == TypeKind.Class)
            {
                baseType = symbols[0];
                if (symbols.Skip(1).Any(x => x.TypeKind == TypeKind.Class))
                    throw new ArgumentException(ThisAssembly.Strings.WrongBaseType(string.Join(",", symbols.Select(x => x.Name))));
                if (baseType.IsSealed)
                    throw new ArgumentException(ThisAssembly.Strings.InvalidSealedBaseType);
                if (symbols.Skip(1).Any(x => x.TypeKind != TypeKind.Interface))
                    throw new ArgumentException(ThisAssembly.Strings.InvalidStuntTypes(string.Join(",", symbols.Select(x => x.Name))));

                additionalInterfaces = symbols.Skip(1);
            }
            else
            {
                if (symbols.Any(x => x.TypeKind == TypeKind.Class))
                    throw new ArgumentException(ThisAssembly.Strings.WrongBaseType(string.Join(",", symbols.Select(x => x.Name))));
                if (symbols.Any(x => x.TypeKind != TypeKind.Interface))
                    throw new ArgumentException(ThisAssembly.Strings.InvalidStuntTypes(string.Join(",", symbols.Select(x => x.Name))));

                additionalInterfaces = symbols;
            }

            return (baseType, additionalInterfaces.OrderBy(x => x.Name, StringComparer.Ordinal).ToImmutableArray());
        }

        /// <summary>
        /// Validates the specified generator method type parameters, checking for base type 
        /// and implemented interfaces.
        /// </summary>
        /// <param name="types">The types in use by the generator.</param>
        /// <param name="result">The result of splitting the base type and the additional interfaces from the <paramref name="types"/>.</param>
        public static bool TryValidateGeneratorTypes(this IEnumerable<ITypeSymbol> types,
            out (INamedTypeSymbol? baseType, ImmutableArray<INamedTypeSymbol> additionalInterfaces) result)
        {
            var symbols = types.ToArray();
            result = default;
            if (symbols.Length == 0)
                return false;

            Debug.Assert(!symbols.Any(x => x.TypeKind == TypeKind.Error), "Symbol(s) contain errors.");

            if (symbols.Any(symbol => symbol.TypeKind == TypeKind.Delegate))
            {
                if (symbols.Length != 1)
                    return false;

                result = ((INamedTypeSymbol)symbols[0], ImmutableArray<INamedTypeSymbol>.Empty);
                return true;
            }

            var baseType = default(INamedTypeSymbol);
            var additionalInterfaces = default(IEnumerable<INamedTypeSymbol>);
            if (symbols[0].TypeKind == TypeKind.Class)
            {
                baseType = (INamedTypeSymbol)symbols[0];
                if (types.Skip(1).Any(x => x.TypeKind == TypeKind.Class))
                    return false;
                if (baseType.IsSealed)
                    return false;
                if (types.Skip(1).Any(x => x.TypeKind != TypeKind.Interface))
                    return false;

                additionalInterfaces = types.Skip(1).Cast<INamedTypeSymbol>();
            }
            else
            {
                if (symbols.Any(x => x.TypeKind == TypeKind.Class))
                    return false;
                if (symbols.Any(x => x.TypeKind != TypeKind.Interface))
                    return false;

                additionalInterfaces = types.Cast<INamedTypeSymbol>();
            }

            result = (baseType, additionalInterfaces.OrderBy(x => x.Name, StringComparer.Ordinal).ToImmutableArray());
            return true;
        }

        /// <summary>
        /// Whether the given type symbol is either an interface or a non-sealed class, and not a task.
        /// </summary>
        public static bool CanBeIntercepted(this ITypeSymbol symbol)
            => symbol != null &&
               symbol.CanBeReferencedByName &&
              !symbol.IsValueType &&
              !IsTaskType(symbol) &&
              (symbol.TypeKind == TypeKind.Interface ||
              (symbol.TypeKind == TypeKind.Class && symbol.IsSealed == false));

        static bool IsTaskType(ITypeSymbol symbol)
            => symbol is INamedTypeSymbol named &&
               named.ContainingType == null &&
               named.Name == "Task" &&
               named.ContainingNamespace?.ToDisplayString() == "System.Threading.Tasks";
    }
}
