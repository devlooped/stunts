using System;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Stunts.CodeAnalysis
{
    /// <summary>
    /// Analyzes source code looking for method invocations to methods annotated with 
    /// the <see cref="StuntGeneratorAttribute"/> and reports unsupported scenarios.
    /// </summary>
    // TODO: F#
    [DiagnosticAnalyzer(LanguageNames.CSharp, LanguageNames.VisualBasic)]
    public class ValidateTypesAnalyzer : DiagnosticAnalyzer
    {
        Type generatorAttribute;

        /// <summary>
        /// Instantiates the analyzer to validate invocations to methods 
        /// annotated with <see cref="StuntGeneratorAttribute"/>.
        /// </summary>
        public ValidateTypesAnalyzer() : this(typeof(StuntGeneratorAttribute)) { }

        /// <summary>
        /// Customizes the analyzer by specifying a custom <see cref="generatorAttribute"/> 
        /// to lookup in method invocations.
        /// </summary>
        protected ValidateTypesAnalyzer(Type generatorAttribute)
            => this.generatorAttribute = generatorAttribute;

        /// <summary>
        /// Returns the stunt type validation diagnostics this analyzer supports.
        /// </summary>
        public sealed override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; }
            = ImmutableArray.Create(
                StuntDiagnostics.BaseTypeNotFirst,
                StuntDiagnostics.DuplicateBaseType,
                StuntDiagnostics.SealedBaseType,
                StuntDiagnostics.EnumType,
                StuntDiagnostics.ContainingTypeNotPartial,
                StuntDiagnostics.DelegateWithOtherTypes,
                StuntDiagnostics.InaccessibleInterfaceMember,
                StuntDiagnostics.UnsupportedRuntimeSignature,
                StuntDiagnostics.StaticAbstractInterfaceMember,
                StuntDiagnostics.FileLocalType);

        /// <summary>
        /// Registers the analyzer to take action on method invocation expressions.
        /// </summary>
        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterCompilationStartAction(start =>
            {
                if (StuntClosure.Create(start.Compilation, generatorAttribute) is StuntClosure closure)
                {
                    var compileTimeDisabled = BuildProperties.CompileTimeStuntsDisabled(start.Options.AnalyzerConfigOptionsProvider.GlobalOptions);
                    var parseOptions = start.Compilation.SyntaxTrees.FirstOrDefault()?.Options;
                    var refStructHolders = parseOptions != null &&
                        (start.Compilation.Language != LanguageNames.CSharp || RefStructHolders.Supported(start.Compilation, parseOptions));
                    var cache = new ConcurrentDictionary<INamedTypeSymbol, TypeIssues>(SymbolEqualityComparer.Default);
                    start.RegisterOperationAction(operation => AnalyzeOperation(operation, closure, compileTimeDisabled, refStructHolders, cache), OperationKind.Invocation);
                }
            });
        }

        sealed class TypeIssues
        {
            public ISymbol? Inaccessible;
            public ISymbol? StaticAbstract;
            public INamedTypeSymbol? FileLocal;
            public (string Member, string Reason)? UnsupportedSignature;
        }

        void AnalyzeOperation(OperationAnalysisContext context, StuntClosure closure, bool compileTimeDisabled, bool refStructHolders, ConcurrentDictionary<INamedTypeSymbol, TypeIssues> cache)
        {
            var invocation = (IInvocationOperation)context.Operation;
            if (!closure.IsGenerator(invocation.TargetMethod))
                return;

            // Generic wrappers are validated with the stunt types they create, not their type arguments.
            foreach (var (types, _) in closure.Close(invocation.TargetMethod, context.CancellationToken))
                Validate(context, invocation, types, compileTimeDisabled, refStructHolders, cache);
        }

        static void Validate(OperationAnalysisContext context, IInvocationOperation invocation, ImmutableArray<ITypeSymbol> types, bool compileTimeDisabled, bool refStructHolders, ConcurrentDictionary<INamedTypeSymbol, TypeIssues> cache)
        {
            var namedTypes = types.OfType<INamedTypeSymbol>().ToArray();
            var multiType = namedTypes.Length > 1;
            foreach (var type in namedTypes)
            {
                var issues = cache.GetOrAdd(type, symbol =>
                {
                    var result = new TypeIssues();
                    if (!compileTimeDisabled)
                    {
                        result.Inaccessible = InterfaceImplementation.InaccessibleMember(symbol, context.Compilation);
                        result.StaticAbstract = InterfaceImplementation.StaticAbstractMember(symbol);
                        result.FileLocal = InterfaceImplementation.FileLocalType(symbol);
                    }

                    result.UnsupportedSignature = RuntimeSignature.UnsupportedInfo(symbol, context.Compilation, constructors: !compileTimeDisabled, refStructHolders: refStructHolders);
                    return result;
                });

                if (issues.Inaccessible != null)
                    context.ReportDiagnostic(Diagnostic.Create(
                        StuntDiagnostics.InaccessibleInterfaceMember,
                        invocation.Syntax.GetLocation(),
                        type.Name,
                        issues.Inaccessible.ToDisplayString()));
                if (!multiType && issues.StaticAbstract != null)
                    context.ReportDiagnostic(Diagnostic.Create(
                        StuntDiagnostics.StaticAbstractInterfaceMember,
                        invocation.Syntax.GetLocation(),
                        type.Name,
                        issues.StaticAbstract.ToDisplayString()));
                if (issues.FileLocal != null)
                    context.ReportDiagnostic(Diagnostic.Create(
                        StuntDiagnostics.FileLocalType,
                        invocation.Syntax.GetLocation(),
                        issues.FileLocal.Name));
                if (issues.UnsupportedSignature is (string member, string reason))
                    context.ReportDiagnostic(Diagnostic.Create(
                        StuntDiagnostics.UnsupportedRuntimeSignature,
                        invocation.Syntax.GetLocation(),
                        type.Name,
                        member,
                        reason));
            }

            if (!compileTimeDisabled && multiType &&
                InterfaceImplementation.StaticAbstractMember(namedTypes) is (INamedTypeSymbol staticAbstractType, ISymbol staticAbstractMember))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    StuntDiagnostics.StaticAbstractInterfaceMember,
                    invocation.Syntax.GetLocation(),
                    staticAbstractType.Name,
                    staticAbstractMember.ToDisplayString()));
            }

            foreach (var enumType in types.Where(x => x.TypeKind == TypeKind.Enum))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    StuntDiagnostics.EnumType,
                    invocation.Syntax.GetLocation(),
                    enumType.Name));
            }

            var delegateTypes = types.Where(x => x.TypeKind == TypeKind.Delegate).ToArray();
            if (delegateTypes.Length > 0 && types.Length != 1)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    StuntDiagnostics.DelegateWithOtherTypes,
                    invocation.Syntax.GetLocation(),
                    delegateTypes[0].Name));
            }
            else if (!compileTimeDisabled &&
                delegateTypes.Length == 1 &&
                delegateTypes[0] is INamedTypeSymbol delegateType &&
                NestedTypeStunt.NonPartialContainer(delegateType) is INamedTypeSymbol delegateContainer)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    StuntDiagnostics.ContainingTypeNotPartial,
                    invocation.Syntax.GetLocation(),
                    delegateType.Name,
                    delegateContainer.Name));
            }

            var classes = types.Where(x => x.TypeKind == TypeKind.Class).ToArray();
            if (classes.Length > 1)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    StuntDiagnostics.DuplicateBaseType,
                    invocation.Syntax.GetLocation()));
            }
            if (classes.Length == 1)
            {
                if (classes[0].IsSealed)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        StuntDiagnostics.SealedBaseType,
                        invocation.Syntax.GetLocation(),
                        classes[0].Name));
                }
                else if (types.IndexOf(classes[0]) != 0)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        StuntDiagnostics.BaseTypeNotFirst,
                        invocation.Syntax.GetLocation(),
                        classes[0].Name));
                }
                else if (!compileTimeDisabled &&
                    classes[0] is INamedTypeSymbol named &&
                    NestedTypeStunt.NonPartialContainer(named) is INamedTypeSymbol container)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        StuntDiagnostics.ContainingTypeNotPartial,
                        invocation.Syntax.GetLocation(),
                        named.Name,
                        container.Name));
                }
            }
        }
    }
}
