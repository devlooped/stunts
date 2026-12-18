using Microsoft.CodeAnalysis;
using Stunts.CodeAnalysis;

namespace Stunts
{
    static class StreamRegistration
    {
        // A legacy consumer can reference IAsyncEnumerable<T> without the stream APIs in Stunts.dll.
        public static INamedTypeSymbol? FindDefinition(Compilation compilation)
        {
            var registry = compilation.GetTypeByMetadataName("Stunts.AsyncRegistry");
            if (registry == null || registry.GetMembers("RegisterStream").IsEmpty)
                return null;

            return compilation.GetTypeByMetadataName("System.Collections.Generic.IAsyncEnumerable`1");
        }

        public static ITypeSymbol? GetElement(INamedTypeSymbol? definition, ITypeSymbol type)
            => definition != null && type is INamedTypeSymbol named &&
                SymbolEqualityComparer.Default.Equals(definition, named.OriginalDefinition) &&
                !StuntClosure.ContainsTypeParameter(named)
                ? named.TypeArguments[0]
                : null;
    }
}
