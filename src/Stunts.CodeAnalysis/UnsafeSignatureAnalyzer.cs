using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Stunts.CodeAnalysis;

namespace Stunts
{
    /// <summary>
    /// Reports when a stunt signature uses a ref struct or pointer while compile-time
    /// stunts or unsafe blocks are off, and when it uses a ref struct while the language
    /// version or the runtime lacks the ref-struct holders (<see cref="RefStructHolders"/>).
    /// The generated code does not compile in those cases.
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp, LanguageNames.VisualBasic)]
    public class UnsafeSignatureAnalyzer : DiagnosticAnalyzer
    {
        readonly Type generatorAttribute;

        /// <summary>
        /// Instantiates the analyzer for invocations annotated with <see cref="StuntGeneratorAttribute"/>.
        /// </summary>
        public UnsafeSignatureAnalyzer() : this(typeof(StuntGeneratorAttribute)) { }

        /// <summary>
        /// Customizes the analyzer by specifying a custom generator attribute.
        /// </summary>
        protected UnsafeSignatureAnalyzer(Type generatorAttribute)
            => this.generatorAttribute = generatorAttribute;

        /// <inheritdoc/>
        public sealed override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; }
            = ImmutableArray.Create(StuntDiagnostics.UnsafeSignature, StuntDiagnostics.RefStructSignature);

        /// <inheritdoc/>
        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterCompilationStartAction(start =>
            {
                if (StuntClosure.Create(start.Compilation, generatorAttribute) is StuntClosure closure)
                    start.RegisterOperationAction(operation => AnalyzeOperation(operation, closure), OperationKind.Invocation);
            });
        }

        void AnalyzeOperation(OperationAnalysisContext context, StuntClosure closure)
        {
            var invocation = (IInvocationOperation)context.Operation;
            if (!closure.IsGenerator(invocation.TargetMethod))
                return;

            var unsafeOff = !BuildProperties.CompileTimeStuntsAndUnsafe(context.Options.AnalyzerConfigOptionsProvider.GlobalOptions);
            // Visual Basic only has run-time stunts, which the unsafe check already reports.
            var holders = invocation.Language == LanguageNames.CSharp
                ? HoldersFix(context.Compilation, invocation.Syntax.SyntaxTree.Options) : null;
            if (!unsafeOff && holders == null)
                return;

            var types = closure.Close(invocation.TargetMethod, context.CancellationToken)
                .SelectMany(stuntDefinition => stuntDefinition.Types)
                .Distinct(SymbolEqualityComparer.Default)
                .OfType<INamedTypeSymbol>()
                .Where(type => type.TypeKind != TypeKind.Error)
                .ToList();

            if (unsafeOff && Find(types, context.Compilation.Assembly, IsUnsafe) is ISymbol member)
                context.ReportDiagnostic(Diagnostic.Create(
                    StuntDiagnostics.UnsafeSignature,
                    invocation.Syntax.GetLocation(),
                    member.ContainingType.Name,
                    member.Name));

            if (holders != null && Find(types, context.Compilation.Assembly, type => type.IsRefLikeType) is ISymbol held)
                context.ReportDiagnostic(Diagnostic.Create(
                    StuntDiagnostics.RefStructSignature,
                    invocation.Syntax.GetLocation(),
                    held.ContainingType.Name,
                    held.Name,
                    holders));
        }

        // What to change for the ref-struct holders to exist, or null when they are supported.
        static string? HoldersFix(Compilation compilation, ParseOptions parseOptions)
            => (RefStructHolders.SupportedByRuntime(compilation), RefStructHolders.SupportedByLanguage(parseOptions)) switch
            {
                (true, true) => null,
                (false, true) => "Target .NET 9 or later",
                (true, false) => "Set LangVersion to 13 or later",
                _ => "Target .NET 9 or later and set LangVersion to 13 or later",
            };

        // The first intercepted member with a type in its signature that matches.
        static ISymbol? Find(IEnumerable<INamedTypeSymbol> types, IAssemblySymbol assembly, Func<ITypeSymbol, bool> matches)
            => types.Select(type => Find(type, assembly, matches)).FirstOrDefault(member => member != null);

        static ISymbol? Find(INamedTypeSymbol type, IAssemblySymbol assembly, Func<ITypeSymbol, bool> matches)
        {
            if (type.TypeKind == TypeKind.Interface)
            {
                foreach (var current in new[] { type }.Concat(type.AllInterfaces))
                {
                    foreach (var member in current.GetMembers())
                    {
                        if (IsInterfaceMember(member) && Uses(member, matches))
                            return member;
                    }
                }

                return null;
            }

            var overridden = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            for (var current = type; current != null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
            {
                foreach (var member in current.GetMembers())
                {
                    if (Overridden(member) is ISymbol previous)
                        overridden.Add(previous);
                    if (overridden.Contains(member))
                        continue;
                    if (IsOverridable(member, assembly) && Uses(member, matches))
                        return member;
                }
            }

            foreach (var iface in type.AllInterfaces)
            {
                foreach (var member in iface.GetMembers())
                {
                    if (!IsInterfaceMember(member) || !Uses(member, matches))
                        continue;

                    var implementation = type.FindImplementationForInterfaceMember(member);
                    if (implementation == null || implementation.ContainingType.TypeKind == TypeKind.Interface)
                        return member;
                }
            }

            return null;
        }

        static bool IsOverridable(ISymbol member, IAssemblySymbol assembly)
            => IsCallable(member) &&
               !member.IsSealed &&
               (member.IsAbstract || member.IsVirtual || member.IsOverride) &&
               Accessible(member, assembly);

        static bool IsInterfaceMember(ISymbol member)
            => IsCallable(member) && !IsExplicit(member);

        static bool IsCallable(ISymbol member)
        {
            if (member.IsStatic || member.IsImplicitlyDeclared)
                return false;

            if (member is IMethodSymbol method)
                return method.MethodKind == MethodKind.Ordinary && method.CanBeReferencedByName;

            return member is IPropertySymbol or IEventSymbol;
        }

        static bool IsExplicit(ISymbol member) => member switch
        {
            IMethodSymbol method => method.ExplicitInterfaceImplementations.Length > 0,
            IPropertySymbol property => property.ExplicitInterfaceImplementations.Length > 0,
            IEventSymbol symbol => symbol.ExplicitInterfaceImplementations.Length > 0,
            _ => false,
        };

        static bool Accessible(ISymbol member, IAssemblySymbol assembly)
        {
            switch (member.DeclaredAccessibility)
            {
                case Accessibility.Public:
                case Accessibility.Protected:
                case Accessibility.ProtectedOrInternal:
                    return true;
                case Accessibility.Internal:
                    return member.ContainingAssembly.GivesAccessTo(assembly);
                case Accessibility.ProtectedAndInternal:
                    return SymbolEqualityComparer.Default.Equals(member.ContainingAssembly, assembly);
                default:
                    return false;
            }
        }

        static ISymbol? Overridden(ISymbol member) => member switch
        {
            IMethodSymbol method => method.OverriddenMethod,
            IPropertySymbol property => property.OverriddenProperty,
            IEventSymbol symbol => symbol.OverriddenEvent,
            _ => null,
        };

        static bool Uses(ISymbol member, Func<ITypeSymbol, bool> matches) => member switch
        {
            IMethodSymbol method => matches(method.ReturnType) || method.Parameters.Any(parameter => matches(parameter.Type)),
            IPropertySymbol property => matches(property.Type) || property.Parameters.Any(parameter => matches(parameter.Type)),
            IEventSymbol symbol => matches(symbol.Type),
            _ => false,
        };

        static bool IsUnsafe(ITypeSymbol type)
        {
            if (type.IsRefLikeType || type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer)
                return true;

            if (type is IArrayTypeSymbol array)
                return IsUnsafe(array.ElementType);

            if (type is INamedTypeSymbol named)
            {
                foreach (var argument in named.TypeArguments)
                {
                    if (IsUnsafe(argument))
                        return true;
                }
            }

            return false;
        }
    }
}
