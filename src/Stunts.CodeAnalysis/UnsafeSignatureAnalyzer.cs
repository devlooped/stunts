using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Stunts.CodeAnalysis
{
    /// <summary>
    /// Reports when a stunt signature uses a ref struct or pointer while compile-time
    /// stunts or unsafe blocks are off, and when it uses a ref struct while the project cannot
    /// use the ref-struct holders (<see cref="RefStructHolders"/>).
    /// The generated code does not compile in those cases.
    /// </summary>
    /// <remarks>
    /// It analyzes the stunts the generator creates: those of the calls to generator methods,
    /// object creations whose constructor or generic type carries the generator attribute,
    /// and those of the registration attributes of the assembly.
    /// </remarks>
    [DiagnosticAnalyzer(LanguageNames.CSharp, LanguageNames.VisualBasic)]
    public class UnsafeSignatureAnalyzer : DiagnosticAnalyzer
    {
        readonly Type generatorAttribute;
        readonly Type? registrationAttribute;

        /// <summary>
        /// Instantiates the analyzer for invocations annotated with <see cref="StuntGeneratorAttribute"/>
        /// and registrations with <see cref="StuntAttribute{T}"/>.
        /// </summary>
        public UnsafeSignatureAnalyzer() : this(typeof(StuntGeneratorAttribute)) { }

        /// <summary>
        /// Customizes the analyzer by specifying a custom generator attribute. Like the generator,
        /// it reads the registrations of <see cref="StuntAttribute{T}"/> for the
        /// <see cref="StuntGeneratorAttribute"/> only, and none for any other generator attribute.
        /// </summary>
        protected UnsafeSignatureAnalyzer(Type generatorAttribute)
            : this(generatorAttribute, StuntClosure.DefaultRegistrationAttribute(generatorAttribute)) { }

        /// <summary>
        /// Customizes the analyzer by specifying custom generator and registration attributes.
        /// </summary>
        /// <param name="generatorAttribute">The attribute that flags generator methods, constructors, or generic types.</param>
        /// <param name="registrationAttribute">The generic assembly attribute whose type arguments
        /// request stunts, or <see langword="null"/> for none, as configured on the generator.</param>
        protected UnsafeSignatureAnalyzer(Type generatorAttribute, Type? registrationAttribute)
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

                // When compile-time stunts + unsafe + ref-struct holders are all enabled,
                // neither ST009 nor ST023 can ever trigger on this compilation.
                var global = start.Options.AnalyzerConfigOptionsProvider.GlobalOptions;
                var unsafeOff = !BuildProperties.CompileTimeStuntsAndUnsafe(global);
                var holdersReferenced = RefStructHolders.Referenced(start.Compilation);
                var parseOptions = start.Compilation.SyntaxTrees.FirstOrDefault()?.Options;
                var holdersSupported = parseOptions != null &&
                    (start.Compilation.Language != LanguageNames.CSharp ||
                     (holdersReferenced && RefStructHolders.SupportedByLanguage(parseOptions)));
                if (!unsafeOff && holdersSupported)
                    return;

                start.RegisterOperationAction(operation => AnalyzeInvocation(operation, closure), OperationKind.Invocation);
                start.RegisterOperationAction(operation => AnalyzeObjectCreation(operation, closure), OperationKind.ObjectCreation);

                if (registrationAttribute == null)
                    return;

                // The stunts asked for with the registration attribute, as in [assembly: Stunt<T>].
                Dictionary<SyntaxTree, List<(ImmutableArray<ITypeSymbol> Types, SyntaxReference Syntax)>>? registrations = null;
                foreach (var attribute in start.Compilation.Assembly.GetAttributes())
                {
                    if (attribute.ApplicationSyntaxReference is SyntaxReference reference &&
                        attribute.AttributeClass is { IsGenericType: true } type &&
                        type.IsRegistrationAttribute(registrationAttribute))
                    {
                        registrations ??= new Dictionary<SyntaxTree, List<(ImmutableArray<ITypeSymbol>, SyntaxReference)>>();
                        if (!registrations.TryGetValue(reference.SyntaxTree, out var list))
                            registrations[reference.SyntaxTree] = list = new List<(ImmutableArray<ITypeSymbol>, SyntaxReference)>();
                        list.Add((type.TypeArguments, reference));
                    }
                }

                if (registrations != null)
                {
                    start.RegisterSemanticModelAction(model =>
                    {
                        if (registrations.TryGetValue(model.SemanticModel.SyntaxTree, out var list))
                        {
                            foreach (var (types, reference) in list)
                                Analyze(types, reference.GetSyntax(model.CancellationToken), model.SemanticModel.Compilation, model.Options, model.ReportDiagnostic);
                        }
                    });
                }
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

        void AnalyzeObjectCreation(OperationAnalysisContext context, StuntClosure closure)
        {
            var creation = (IObjectCreationOperation)context.Operation;
            if (creation.Constructor is { ContainingType.TypeArguments.IsEmpty: false } constructor &&
                (closure.IsGenerator(constructor) || closure.IsGenerator(constructor.ContainingType)) &&
                !StuntClosure.ContainsTypeParameter(constructor.ContainingType))
            {
                Analyze(
                    constructor.ContainingType.TypeArguments,
                    creation.Syntax, context.Compilation, context.Options, context.ReportDiagnostic);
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
            // Non-abstract virtual ref-struct members are skipped when holders are unavailable.
            var refStructHolders = holders == null;

            if (unsafeOff && Find(types, compilation.Assembly, constructors, refStructHolders, IsUnsafe) is ISymbol member)
                report(Diagnostic.Create(
                    StuntDiagnostics.UnsafeSignature,
                    source.GetLocation(),
                    member.ContainingType.Name,
                    Name(member)));

            if (holders != null && Find(types, compilation.Assembly, constructors, refStructHolders, RefStructHolders.IsRefLike) is ISymbol held)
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
            => (RefStructHolders.Referenced(compilation), RefStructHolders.SupportedByLanguage(parseOptions)) switch
            {
                (true, true) => null,
                (false, true) => "Target .NET 9 or later",
                (true, false) => "Set LangVersion to 13 or later",
                _ => "Target .NET 9 or later and set LangVersion to 13 or later",
            };

        // The first intercepted member with a type in its signature that matches.
        static ISymbol? Find(IEnumerable<INamedTypeSymbol> types, IAssemblySymbol assembly, bool constructors, bool refStructHolders, Func<ITypeSymbol, bool> matches)
            => types
                .SelectMany(type => InterceptedMembers.Of(type, assembly, constructors, refStructHolders))
                .FirstOrDefault(member => InterceptedMembers.Uses(member, matches));

        static bool IsUnsafe(ITypeSymbol type)
        {
            if (RefStructHolders.IsRefLike(type) || type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer)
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
