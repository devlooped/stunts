using System;
using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Stunts.Processors;

namespace Stunts
{
    // Registrations reference obsolete APIs outside the obsolete constructor or member
    // that exposed them. Suppress just their warning IDs for the generated registration.
    struct RegistrationWarnings
    {
        SortedSet<string>? ids;

        public static bool IsError(AttributeData? attribute)
            => attribute is { ConstructorArguments.Length: >= 2 } && attribute.ConstructorArguments[1].Value is true;

        public static string? WarningId(AttributeData? attribute)
        {
            if (attribute == null || IsError(attribute))
                return null;

            foreach (var argument in attribute.NamedArguments)
            {
                // Never interpolate arbitrary attribute text into a directive.
                if (argument.Key == "DiagnosticId" && argument.Value.Value is string id && id.Length > 0)
                    return SyntaxFacts.IsValidIdentifier(id) ? id : null;
            }

            return attribute.ConstructorArguments.IsEmpty || attribute.ConstructorArguments[0].Value == null ? "CS0612" : "CS0618";
        }

        public void Add(AttributeData? attribute)
        {
            if (WarningId(attribute) is string id)
                (ids ??= new SortedSet<string>(StringComparer.Ordinal)).Add(id);
        }

        public static RegistrationWarnings ForDefaults(HashSet<ITypeSymbol> types)
        {
            var warnings = new RegistrationWarnings();
            foreach (var type in types)
                if (type is INamedTypeSymbol)
                    warnings.Add(AttributeReplication.ObsoleteAttribute(type));
            return warnings;
        }

        public string? Disable => ids == null ? null : "#pragma warning disable " + string.Join(", ", ids) + "\n";
        public string? Restore => ids == null ? null : "#pragma warning restore " + string.Join(", ", ids) + "\n";

        public BlockSyntax ApplyTo(BlockSyntax block)
        {
            if (ids == null)
                return block;

            // ExplicitWhitespace replaces leading trivia when laying out the statements.
            return block
                .WithOpenBraceToken(block.OpenBraceToken.WithTrailingTrivia(SyntaxFactory.ParseLeadingTrivia("\n" + Disable)))
                .WithCloseBraceToken(block.CloseBraceToken.WithTrailingTrivia(SyntaxFactory.ParseLeadingTrivia("\n" + Restore)));
        }
    }
}
