using Microsoft.CodeAnalysis;
using static ThisAssembly;

namespace Stunts.CodeAnalysis
{
    /// <summary>
    /// Known diagnostics reported by the Stunts analyzer.
    /// </summary>
    public static class StuntDiagnostics
    {
        const string HelpLinkBase = "https://www.devlooped.com/stunts/guide/diagnostics/#";

        static string HelpLink(string id) => HelpLinkBase + id.ToLowerInvariant();

        // Each descriptor is created in a field initializer: the release tracking of
        // AnalyzerReleases.*.md (RS2000-RS2008) only sees descriptors created there.

        /// <summary>Reports intercepted members that require runtime generic instantiation.</summary>
        public static DiagnosticDescriptor AotUnsupportedMember => AotUnsupportedMemberDescriptor;

        static readonly DiagnosticDescriptor AotUnsupportedMemberDescriptor = new DiagnosticDescriptor(
            "ST015", "Stunt member requires dynamic code",
            "This stunt has a Native AOT limitation: {0}",
            "Build", DiagnosticSeverity.Warning, true,
            helpLinkUri: HelpLink("ST015"));

        /// <summary>
        /// Reports a generic method that passes its own type parameters to a generator
        /// method without being a generator method itself, so the stunt types its
        /// callers need cannot be generated.
        /// </summary>
        public static DiagnosticDescriptor UnannotatedGenericWrapper => UnannotatedGenericWrapperDescriptor;

        static readonly DiagnosticDescriptor UnannotatedGenericWrapperDescriptor = new DiagnosticDescriptor(
            "ST016", "Generic stunt wrapper must be a generator method",
            "'{0}' passes its type parameters to '{1}', so it must be annotated with [{2}] for its callers to get compile-time stunts",
            "Build", DiagnosticSeverity.Error, true,
            helpLinkUri: HelpLink("ST016"));

        /// <summary>
        /// Reports a generator invocation that uses type parameters of a containing type,
        /// which cannot be closed at call sites.
        /// </summary>
        public static DiagnosticDescriptor ContainingTypeParameter => ContainingTypeParameterDescriptor;

        static readonly DiagnosticDescriptor ContainingTypeParameterDescriptor = new DiagnosticDescriptor(
            "ST017", "Stunt types cannot use type parameters of a containing type",
            "'{0}' uses type parameters of its containing type '{1}' to create stunts. Pass them as type parameters of a generic method annotated with [{2}] instead.",
            "Build", DiagnosticSeverity.Error, true,
            helpLinkUri: HelpLink("ST017"));

        /// <summary>
        /// Reports a virtual generic wrapper, whose actual implementation (and stunt types)
        /// cannot be known at its call sites.
        /// </summary>
        public static DiagnosticDescriptor VirtualGenericWrapper => VirtualGenericWrapperDescriptor;

        static readonly DiagnosticDescriptor VirtualGenericWrapperDescriptor = new DiagnosticDescriptor(
            "ST018", "Generic stunt wrapper cannot be virtual",
            "'{0}' passes its type parameters to other generator methods, so it cannot be virtual, abstract, an override or an interface member",
            "Build", DiagnosticSeverity.Error, true,
            helpLinkUri: HelpLink("ST018"));

        /// <summary>
        /// Reports a generic wrapper whose stunt types cannot be determined by following
        /// the wrapper chain.
        /// </summary>
        public static DiagnosticDescriptor UnboundedGenericWrapper => UnboundedGenericWrapperDescriptor;

        static readonly DiagnosticDescriptor UnboundedGenericWrapperDescriptor = new DiagnosticDescriptor(
            "ST019", "Generic stunt wrapper cannot be closed",
            "The stunt types created by '{0}' cannot be determined: {1}",
            "Build", DiagnosticSeverity.Error, true,
            helpLinkUri: HelpLink("ST019"));

        /// <summary>Reports a C# language version that cannot register compile-time stunts.</summary>
        public static DiagnosticDescriptor LanguageVersionNotSupported => LanguageVersionNotSupportedDescriptor;

        static readonly DiagnosticDescriptor LanguageVersionNotSupportedDescriptor = new DiagnosticDescriptor(
            "ST020", "Compile-time stunts require C# 9 or later",
            "Compile-time stunts require C# 9 or later to register themselves. Set LangVersion to 9 or later, or use Stunts.DynamicProxy.",
            "Build", DiagnosticSeverity.Error, true,
            helpLinkUri: HelpLink("ST020"));

        /// <summary>Reports a stunt for a nested type that can only be generated inside a generic type.</summary>
        public static DiagnosticDescriptor GenericContainingType => GenericContainingTypeDescriptor;

        static readonly DiagnosticDescriptor GenericContainingTypeDescriptor = new DiagnosticDescriptor(
            "ST021", "Stunts cannot be nested in generic types",
            "A stunt for '{0}' must be nested in the generic type '{1}', which is not supported. Make '{0}' internal or public.",
            "Build", DiagnosticSeverity.Error, true,
            helpLinkUri: HelpLink("ST021"));

        /// <summary>
        /// Reports code in a <c>[SyntaxOnlyProcessor]</c> type that reads inputs the stunt
        /// generation cache does not track, so a cache hit would replay stale code.
        /// </summary>
        public static DiagnosticDescriptor SyntaxOnlyProcessorUsesSemantics => SyntaxOnlyProcessorUsesSemanticsDescriptor;

        static readonly DiagnosticDescriptor SyntaxOnlyProcessorUsesSemanticsDescriptor = new DiagnosticDescriptor(
            "ST022", "Syntax-only processor reads untracked inputs",
            "'{0}' is marked [SyntaxOnlyProcessor] but {1}",
            "Build", DiagnosticSeverity.Error, true,
            "The stunt generation cache reuses the output of syntax-only processors while the syntax they receive is unchanged. " +
            "They can read that syntax and ProcessorContext.Language, CancellationToken and NamingConvention. Compilations, " +
            "semantic models, symbols, operations and the other ProcessorContext members make the output depend on inputs " +
            "the cache does not track, as does code outside the processor that receives the context. Stop reading them, " +
            "or remove the attribute.",
            helpLinkUri: HelpLink("ST022"));

        /// <summary>
        /// Reports a stunt signature that uses a ref struct in a project that cannot use the
        /// generic ref-struct holders: it does not target .NET 9 or later, whose builds of
        /// Stunts.dll contain them, or its language version is before C# 13.
        /// </summary>
        public static DiagnosticDescriptor RefStructSignature => RefStructSignatureDescriptor;

        static readonly DiagnosticDescriptor RefStructSignatureDescriptor = new DiagnosticDescriptor(
            "ST023", "Ref structs require .NET 9 and C# 13",
            "'{0}.{1}' uses a ref struct, which requires .NET 9 and C# 13 or later. {2}.",
            "Build", DiagnosticSeverity.Error, true,
            "A ref struct goes through the behavior pipeline in a StructRef<T>, SpanRef<T> or ReadOnlySpanRef<T> holder. " +
            "The holders use the allows ref struct constraint, so only the .NET 9 and later builds of Stunts.dll contain them, " +
            "and passing a ref struct as their type argument needs C# 13 or later. Without them, the generated stunt does not compile.",
            helpLinkUri: HelpLink("ST023"));

        /// <summary>
        /// Diagnostic reported when an interface has a <c>static abstract</c> member that
        /// cannot be implemented through an instance behavior pipeline.
        /// </summary>
        public static DiagnosticDescriptor StaticAbstractInterfaceMember => StaticAbstractInterfaceMemberDescriptor;

        static readonly DiagnosticDescriptor StaticAbstractInterfaceMemberDescriptor = new DiagnosticDescriptor(
            "ST025",
            "Interface has static abstract members",
            "'{0}' cannot be proxied because interface member '{1}' is static abstract",
            "Build",
            DiagnosticSeverity.Error,
            true,
            "Static abstract interface members cannot be implemented through an instance behavior pipeline.",
            helpLinkUri: HelpLink("ST025"));

        /// <summary>
        /// Diagnostic reported when a stunt target or one of its type arguments is declared
        /// with the <c>file</c> modifier and therefore inaccessible from generated source files.
        /// </summary>
        public static DiagnosticDescriptor FileLocalType => FileLocalTypeDescriptor;

        static readonly DiagnosticDescriptor FileLocalTypeDescriptor = new DiagnosticDescriptor(
            "ST026",
            "File-local type cannot be proxied",
            "'{0}' cannot be proxied because it is declared file-local and is inaccessible from generated source files",
            "Build",
            DiagnosticSeverity.Error,
            true,
            "Types declared with the file modifier are only visible within their declaring file, so a compile-time stunt in a generated file cannot reference or inherit from them.",
            helpLinkUri: HelpLink("ST026"));

        /// <summary>
        /// Diagnostic reported when generating a specific stunt fails unexpectedly, isolating
        /// the failure so other stunts in the compilation can still be generated.
        /// </summary>
        public static DiagnosticDescriptor GenerationFailed => GenerationFailedDescriptor;

        static readonly DiagnosticDescriptor GenerationFailedDescriptor = new DiagnosticDescriptor(
            "ST027",
            "Stunt generation failed",
            "Failed to generate stunt for '{0}': {1}",
            "Build",
            DiagnosticSeverity.Error,
            true,
            "An unexpected error occurred while generating the stunt for this type combination.",
            helpLinkUri: HelpLink("ST027"));

        /// <summary>
        /// Diagnostic reported whenever type parameters specified for a
        /// <see cref="StuntGeneratorAttribute"/>-annotated method contain a base
        /// type but it is not the first provided type parameter. This matches
        /// the compiler requirement of having the base class as the first type too.
        /// </summary>
        public static DiagnosticDescriptor BaseTypeNotFirst => BaseTypeNotFirstDescriptor;

        static readonly DiagnosticDescriptor BaseTypeNotFirstDescriptor = new DiagnosticDescriptor(
            "ST001",
            Strings.BaseTypeNotFirst.Title,
            Resources.BaseTypeNotFirst_Message,
            "Build",
            DiagnosticSeverity.Error,
            true,
            Strings.BaseTypeNotFirst.Description,
            helpLinkUri: HelpLink("ST001"));

        /// <summary>
        /// Diagnostic reported whenever the base type specified for a
        /// <see cref="StuntGeneratorAttribute"/>-annotated method is duplicated.
        /// </summary>
        public static DiagnosticDescriptor DuplicateBaseType => DuplicateBaseTypeDescriptor;

        static readonly DiagnosticDescriptor DuplicateBaseTypeDescriptor = new DiagnosticDescriptor(
            "ST002",
            Strings.DuplicateBaseType.Title,
            Resources.DuplicateBaseType_Message,
            "Build",
            DiagnosticSeverity.Error,
            true,
            Strings.DuplicateBaseType.Description,
            helpLinkUri: HelpLink("ST002"));

        /// <summary>
        /// Diagnostic reported whenever the specified base type for a
        /// <see cref="StuntGeneratorAttribute"/>-annotated method is sealed.
        /// </summary>
        public static DiagnosticDescriptor SealedBaseType => SealedBaseTypeDescriptor;

        static readonly DiagnosticDescriptor SealedBaseTypeDescriptor = new DiagnosticDescriptor(
            "ST003",
            Strings.SealedBaseType.Title,
            Resources.SealedBaseType_Message,
            "Build",
            DiagnosticSeverity.Error,
            true,
            Strings.SealedBaseType.Description,
            helpLinkUri: HelpLink("ST003"));

        /// <summary>
        /// Diagnostic reported whenever the specified base type for a
        /// <see cref="StuntGeneratorAttribute"/>-annotated method is an enum.
        /// </summary>
        public static DiagnosticDescriptor EnumType => EnumTypeDescriptor;

        static readonly DiagnosticDescriptor EnumTypeDescriptor = new DiagnosticDescriptor(
            "ST004",
            Strings.EnumType.Title,
            Resources.EnumType_Message,
            "Build",
            DiagnosticSeverity.Error,
            true,
            Strings.EnumType.Description,
            helpLinkUri: HelpLink("ST004"));

        /// <summary>
        /// Diagnostic reported whenever the specified base type for a
        /// <see cref="StuntGeneratorAttribute"/>-annotated method has no accessible constructor.
        /// </summary>
        public static DiagnosticDescriptor BaseTypeNoConstructor => BaseTypeNoConstructorDescriptor;

        static readonly DiagnosticDescriptor BaseTypeNoConstructorDescriptor = new DiagnosticDescriptor(
            "ST006",
            Strings.BaseTypeNoCtor.Title,
            Resources.BaseTypeNoCtor_Message,
            "Build",
            DiagnosticSeverity.Error,
            true,
            Strings.BaseTypeNoCtor.Description,
            helpLinkUri: HelpLink("ST006"));

        /// <summary>
        /// Diagnostic reported when a delegate type argument is combined with any other type.
        /// A delegate stunt is only <c>Stunt.Of&lt;SomeDelegate&gt;()</c>.
        /// </summary>
        public static DiagnosticDescriptor DelegateWithOtherTypes => DelegateWithOtherTypesDescriptor;

        static readonly DiagnosticDescriptor DelegateWithOtherTypesDescriptor = new DiagnosticDescriptor(
            "ST010",
            "Delegate type combined with other types",
            "Delegate type '{0}' must be the only type argument",
            "Build",
            DiagnosticSeverity.Error,
            true,
            "A delegate stunt is created with Stunt.Of<T>() where T is the delegate. It cannot be combined with a class or additional interfaces.",
            helpLinkUri: HelpLink("ST010"));

        /// <summary>
        /// Diagnostic reported when a nested type can only be inherited from inside its
        /// containing type, and that type is not partial in this compilation.
        /// </summary>
        public static DiagnosticDescriptor ContainingTypeNotPartial => ContainingTypeNotPartialDescriptor;

        static readonly DiagnosticDescriptor ContainingTypeNotPartialDescriptor = new DiagnosticDescriptor(
            "ST008",
            "Containing type is not partial",
            "'{0}' can only be inherited from inside '{1}', which must be partial",
            "Build",
            DiagnosticSeverity.Error,
            true,
            "Private, protected, and private protected nested types are proxied by a stunt nested in the containing type. That type has to be declared partial.",
            helpLinkUri: HelpLink("ST008"));

        /// <summary>
        /// Diagnostic reported when a stunt signature uses a ref struct or pointer
        /// and compile-time stunts or unsafe blocks are not enabled.
        /// </summary>
        public static DiagnosticDescriptor UnsafeSignature => UnsafeSignatureDescriptor;

        static readonly DiagnosticDescriptor UnsafeSignatureDescriptor = new DiagnosticDescriptor(
            "ST009",
            "Ref structs and pointers require compile-time stunts",
            "'{0}.{1}' uses a ref struct or pointer and requires compile-time stunts and AllowUnsafeBlocks",
            "Build",
            DiagnosticSeverity.Error,
            true,
            "Proxying ref structs and pointers generates unsafe code. EnableCompileTimeStunts and AllowUnsafeBlocks must both be true, or that code does not compile.",
            helpLinkUri: HelpLink("ST009"));

        /// <summary>
        /// Diagnostic reported whenever the specified generator attribute to use to flag
        /// stunt-generating invocations cannot be located in the current compilation for some
        /// reason.
        /// </summary>
        public static DiagnosticDescriptor GeneratorAttributeNotFound => GeneratorAttributeNotFoundDescriptor;

        static readonly DiagnosticDescriptor GeneratorAttributeNotFoundDescriptor = new DiagnosticDescriptor(
            "ST007",
            Strings.GeneratorAttributeNotFound.Title,
            Resources.GeneratorAttributeNotFound_Message,
            "Build",
            DiagnosticSeverity.Error,
            true,
            Strings.GeneratorAttributeNotFound.Description,
            helpLinkUri: HelpLink("ST007"));

        /// <summary>
        /// Diagnostic reported when an abstract interface member cannot be implemented
        /// from the assembly containing the stunt.
        /// </summary>
        public static DiagnosticDescriptor InaccessibleInterfaceMember => InaccessibleInterfaceMemberDescriptor;

        static readonly DiagnosticDescriptor InaccessibleInterfaceMemberDescriptor = new DiagnosticDescriptor(
            "ST012",
            "Interface member is inaccessible",
            "'{0}' cannot be proxied because abstract interface member '{1}' is inaccessible to this assembly",
            "Build",
            DiagnosticSeverity.Error,
            true,
            "All abstract interface members, including property and event accessors, must be accessible to the generated implementation.",
            helpLinkUri: HelpLink("ST012"));

        /// <summary>
        /// Diagnostic reported when a signature cannot go through the behavior pipeline under
        /// any build setting: it uses a special CLR type that cannot be stored in invocation
        /// arguments or ref-struct holders, or it returns a ref struct or pointer by reference.
        /// </summary>
        public static DiagnosticDescriptor UnsupportedRuntimeSignature => UnsupportedRuntimeSignatureDescriptor;

        static readonly DiagnosticDescriptor UnsupportedRuntimeSignatureDescriptor = new DiagnosticDescriptor(
            "ST013",
            "Unsupported CLR signature",
            "'{0}' cannot be proxied because '{1}' {2}",
            "Build",
            DiagnosticSeverity.Error,
            true,
            "TypedReference, ArgIterator and RuntimeArgumentHandle cannot be boxed or used as generic arguments, and a ref struct " +
            "or pointer returned by reference cannot be the type argument of Ref<T>, so the behavior pipeline cannot intercept them.",
            helpLinkUri: HelpLink("ST013"));
    }
}
