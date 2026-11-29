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
    /// <remarks>
    /// It analyzes the stunts the generator creates: those of the calls to generator methods
    /// and those of the registration attributes of the assembly.
    /// </remarks>
    [DiagnosticAnalyzer(LanguageNames.CSharp, LanguageNames.VisualBasic)]
    public class UnsafeSignatureAnalyzer : DiagnosticAnalyzer
    {
        readonly Type generatorAttribute;
        readonly Type registrationAttribute;

        /// <summary>
        /// Instantiates the analyzer for invocations annotated with <see cref="StuntGeneratorAttribute"/>
        /// and registrations with <see cref="StuntAttribute{T}"/>.
        /// </summary>
        public UnsafeSignatureAnalyzer() : this(typeof(StuntGeneratorAttribute)) { }

        /// <summary>
        /// Customizes the analyzer by specifying a custom generator attribute.
        /// </summary>
        protected UnsafeSignatureAnalyzer(Type generatorAttribute) : this(generatorAttribute, typeof(StuntAttribute<>)) { }

        /// <summary>
        /// Customizes the analyzer by specifying custom generator and registration attributes.
        /// </summary>
        protected UnsafeSignatureAnalyzer(Type generatorAttribute, Type registrationAttribute)
            => (this.generatorAttribute, this.registrationAttribute) = (generatorAttribute, registrationAttribute);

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
                if (StuntClosure.Create(start.Compilation, generatorAttribute) is not StuntClosure closure)
                    return;

                start.RegisterOperationAction(operation => AnalyzeInvocation(operation, closure), OperationKind.Invocation);
                start.RegisterSemanticModelAction(AnalyzeRegistrations);
            });
        }

        void AnalyzeInvocation(OperationAnalysisContext context, StuntClosure closure)
        {
            var invocation = (IInvocationOperation)context.Operation;
            if (closure.IsGenerator(invocation.TargetMethod))
                Analyze(
                    closure.Close(invocation.TargetMethod, context.CancellationToken).SelectMany(stuntDefinition => stuntDefinition.Types),
                    invocation.Syntax, context.Compilation, context.Options, context.ReportDiagnostic);
        }

        // The stunts asked for with the registration attribute, as in [assembly: Stunt<T>].
        void AnalyzeRegistrations(SemanticModelAnalysisContext context)
        {
            var compilation = context.SemanticModel.Compilation;
            foreach (var attribute in compilation.Assembly.GetAttributes())
            {
                if (attribute.ApplicationSyntaxReference is SyntaxReference reference &&
                    reference.SyntaxTree == context.SemanticModel.SyntaxTree &&
                    attribute.AttributeClass is { IsGenericType: true } type &&
                    type.IsRegistrationAttribute(registrationAttribute))
                    Analyze(type.TypeArguments, reference.GetSyntax(context.CancellationToken), compilation, context.Options, context.ReportDiagnostic);
            }
        }

        // Reports at the source that asks for a stunt of the given types.
        static void Analyze(IEnumerable<ITypeSymbol> stuntTypes, SyntaxNode source, Compilation compilation, AnalyzerOptions options, Action<Diagnostic> report)
        {
            var global = options.AnalyzerConfigOptionsProvider.GlobalOptions;
            var unsafeOff = !BuildProperties.CompileTimeStuntsAndUnsafe(global);
            // Visual Basic only has run-time stunts, which the unsafe check already reports.
            var holders = source.Language == LanguageNames.CSharp
                ? HoldersFix(compilation, source.SyntaxTree.Options) : null;
            if (!unsafeOff && holders == null)
                return;

            var types = stuntTypes
                .Distinct(SymbolEqualityComparer.Default)
                .OfType<INamedTypeSymbol>()
                .Where(type => type.TypeKind != TypeKind.Error)
                .ToList();
            // Run-time stunts do not intercept constructors.
            var constructors = !BuildProperties.CompileTimeStuntsDisabled(global);

            if (unsafeOff && Find(types, compilation.Assembly, constructors, IsUnsafe) is ISymbol member)
                report(Diagnostic.Create(
                    StuntDiagnostics.UnsafeSignature,
                    source.GetLocation(),
                    member.ContainingType.Name,
                    Name(member)));

            if (holders != null && Find(types, compilation.Assembly, constructors, type => type.IsRefLikeType) is ISymbol held)
                report(Diagnostic.Create(
                    StuntDiagnostics.RefStructSignature,
                    source.GetLocation(),
                    held.ContainingType.Name,
                    Name(held),
                    holders));
        }

        // A constructor has the name of its type, as it is written.
        static string Name(ISymbol member)
            => member is IMethodSymbol { MethodKind: MethodKind.Constructor } ? member.ContainingType.Name : member.Name;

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
        static ISymbol? Find(IEnumerable<INamedTypeSymbol> types, IAssemblySymbol assembly, bool constructors, Func<ITypeSymbol, bool> matches)
            => types.Select(type => Find(type, assembly, constructors, matches)).FirstOrDefault(member => member != null);

        static ISymbol? Find(INamedTypeSymbol type, IAssemblySymbol assembly, bool constructors, Func<ITypeSymbol, bool> matches)
        {
            // A delegate stunt does not pass a ref struct or pointer through the pipeline: no
            // build property or language version makes its generated code compile.
            if (type.TypeKind == TypeKind.Delegate)
                return null;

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

            // A compile-time stunt intercepts each accessible constructor of its base class.
            if (constructors && type.InstanceConstructors.FirstOrDefault(constructor =>
                    Accessible(constructor, assembly) && Uses(constructor, matches)) is IMethodSymbol intercepted)
                return intercepted;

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
