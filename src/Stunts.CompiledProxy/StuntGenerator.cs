using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Stunts.CodeAnalysis;
using Stunts.Processors;

namespace Stunts
{
    /// <summary>
    /// Main incremental source generator for stunts. Can also be consumed from within other
    /// source generators that wish to customize the process for their own flavors of stunts.
    /// </summary>
    [Generator(LanguageNames.CSharp)]
    public record StuntGenerator : IIncrementalGenerator
    {
        ImmutableArray<IStuntCandidatesProvider> candidateProviders = ImmutableArray<IStuntCandidatesProvider>.Empty;
        Type? registrationAttribute;

        /// <summary>
        /// Default naming convention used when generating documents, unless overridden
        /// via the corresponding constructor argument.
        /// </summary>
        public static NamingConvention DefaultNamingConvention { get; } = new NamingConvention();

        /// <summary>
        /// Default method attribute used to flag a generic method as stunt-generating,
        /// meaning invocations to that method are used to trigger source generation.
        /// </summary>
        public static Type DefaultGeneratorAttribute { get; } = typeof(StuntGeneratorAttribute);

        /// <summary>
        /// Instantiates the set of default <see cref="ISyntaxProcessor"/> for the generator.
        /// </summary>
        public static ISyntaxProcessor[] DefaultProcessors => new ISyntaxProcessor[]
        {
            new DefaultImports(),
            new CSharpRewrite(),
            new CSharpStunt(),
            new CSharpAot(),
            new CSharpGenerated(),
            new FixupImports(),
            new CSharpFileHeader(),
            new CSharpPragmas(),
        };

        /// <summary>
        /// Creates a default stunt generator, using <see cref="DefaultNamingConvention"/>,
        /// <see cref="DefaultGeneratorAttribute"/> and <see cref="DefaultProcessors"/>.
        /// </summary>
        public StuntGenerator() : this(DefaultNamingConvention, DefaultGeneratorAttribute, DefaultProcessors) { }

        /// <summary>
        /// Creates a new instance of the <see cref="StuntGenerator"/>.
        /// </summary>
        /// <param name="naming">The naming convention to apply to generated code.</param>
        /// <param name="generatorAttribute">The attribute used to flag generic methods that
        /// should trigger stunt generation. The generic type arguments of invocations of
        /// those methods are the base type and interfaces of the stunts to generate.
        /// </param>
        /// <param name="processors">Processors to use during source generation.</param>
        public StuntGenerator(NamingConvention naming, Type generatorAttribute, params ISyntaxProcessor[] processors)
            => (NamingConvention, GeneratorAttribute, Processors)
            = (naming, generatorAttribute, processors.ToImmutableArray());

        /// <summary>
        /// Creates a new instance of the <see cref="StuntGenerator"/>.
        /// </summary>
        /// <param name="naming">The naming convention to apply to generated code.</param>
        /// <param name="generatorAttribute">The attribute used to flag generic methods that
        /// should trigger stunt generation. The generic type arguments of invocations of
        /// those methods are the base type and interfaces of the stunts to generate.
        /// </param>
        /// <param name="processors">Processors to use during source generation.</param>
        public StuntGenerator(NamingConvention naming, Type generatorAttribute, IEnumerable<ISyntaxProcessor> processors)
            => (NamingConvention, GeneratorAttribute, Processors)
            = (naming, generatorAttribute, processors.ToImmutableArray());

        /// <summary>
        /// Naming convention used for generated types.
        /// </summary>
        public NamingConvention NamingConvention { get; init; }

        /// <summary>
        /// The attribute used to flag generic methods that
        /// should trigger stunt generation.
        /// </summary>
        public Type GeneratorAttribute { get; init; }

        /// <summary>
        /// Registered <see cref="ISyntaxProcessor"/> that are applied when the generator
        /// executes.
        /// </summary>
        public ImmutableArray<ISyntaxProcessor> Processors { get; init; }

        /// <summary>
        /// Default assembly attribute used to explicitly request generated stunts,
        /// such as <c>[assembly: Stunt&lt;IFoo&gt;]</c>.
        /// </summary>
        public static Type DefaultRegistrationAttribute { get; } = typeof(StuntAttribute<>);

        /// <summary>
        /// The generic assembly attribute whose type arguments request generated stunts.
        /// Attributes with the same namespace and name and any arity are considered too,
        /// so the stunt can implement additional interfaces.
        /// </summary>
        /// <remarks>
        /// Unless set, it is the <see cref="DefaultRegistrationAttribute"/> for the
        /// <see cref="DefaultGeneratorAttribute"/> and <see langword="null"/> (none) for any other
        /// generator attribute: <c>[assembly: Stunt&lt;IFoo&gt;]</c> requests a stunt, which the
        /// default generator creates.
        /// </remarks>
        public Type? RegistrationAttribute
        {
            get => registrationAttribute ?? (GeneratorAttribute == DefaultGeneratorAttribute ? DefaultRegistrationAttribute : null);
            init => registrationAttribute = value;
        }

        /// <inheritdoc/>
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var providers = candidateProviders;
            var hasRegistrationAttribute = RegistrationAttribute != null;

            var discovered = context.SyntaxProvider.CreateSyntaxProvider(
                predicate: (node, _) => StuntDiscovery.IsInterestingNode(node, hasRegistrationAttribute),
                transform: (syntaxContext, _) => StuntDiscovery.Discover(syntaxContext.Node, hasRegistrationAttribute))
                .Where(static item => item.Kind != DiscoveredNodeKind.None)
                .WithTrackingName("StuntDiscovery")
                .Collect();

            var providerNodes = providers.IsEmpty
                ? context.CompilationProvider.Select(static (_, _) => ImmutableArray<DiscoveredProviderNode>.Empty)
                : context.SyntaxProvider.CreateSyntaxProvider(
                    predicate: (node, _) => StuntDiscovery.IsProviderCandidate(node, providers),
                    transform: (syntaxContext, _) => StuntDiscovery.DiscoverProviderNodes(syntaxContext.Node, providers))
                    .SelectMany(static (items, _) => items)
                    .WithTrackingName("StuntProviderDiscovery")
                    .Collect();

            var inputs = context.CompilationProvider
                .Combine(context.ParseOptionsProvider)
                .Combine(context.AnalyzerConfigOptionsProvider)
                .Combine(context.AdditionalTextsProvider.Collect())
                .Combine(discovered)
                .Combine(providerNodes);

            context.RegisterSourceOutput(inputs, Execute);
        }

        /// <summary>
        /// Replaces the <see cref="GeneratorAttribute"/> in use.
        /// </summary>
        public StuntGenerator WithGeneratorAttribute(Type generatorAttribute)
            => this with { GeneratorAttribute = generatorAttribute };

        /// <summary>
        /// Replaces the <see cref="RegistrationAttribute"/> in use.
        /// </summary>
        public StuntGenerator WithRegistrationAttribute(Type? registrationAttribute)
            => this with { RegistrationAttribute = registrationAttribute };

        /// <summary>
        /// Replaces the <see cref="NamingConvention"/> in use.
        /// </summary>
        public StuntGenerator WithNamingConvention(NamingConvention naming)
            => this with { NamingConvention = naming };

        /// <summary>
        /// Registers an additional <see cref="ISyntaxProcessor"/> to use during the generation phase.
        /// </summary>
        public StuntGenerator WithProcessor(ISyntaxProcessor processor)
            => this with { Processors = Processors.Add(processor) };

        /// <summary>
        /// Replaces all previously registered processors with the given <paramref name="processors"/>.
        /// </summary>
        public StuntGenerator WithProcessors(params ISyntaxProcessor[] processors)
            => this with { Processors = processors.ToImmutableArray() };

        /// <summary>
        /// Registers an additional <see cref="IStuntCandidatesProvider"/> that can nominate
        /// syntax nodes as stunt generation candidates incrementally.
        /// </summary>
        public StuntGenerator WithCandidateProvider(IStuntCandidatesProvider provider)
        {
            if (provider == null)
                throw new ArgumentNullException(nameof(provider));

            return this with { candidateProviders = candidateProviders.Add(provider) };
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void Execute(
            SourceProductionContext context,
            (((((Compilation Compilation, ParseOptions ParseOptions) Left, AnalyzerConfigOptionsProvider Options) Left, ImmutableArray<AdditionalText> AdditionalFiles) Left, ImmutableArray<DiscoveredNode> Discovered) Left, ImmutableArray<DiscoveredProviderNode> ProviderNodes) input)
        {
            var compilation = input.Left.Left.Left.Left.Compilation;
            var parseOptions = input.Left.Left.Left.Left.ParseOptions;
            var options = input.Left.Left.Left.Options;
            var additionalFiles = input.Left.Left.AdditionalFiles;
            var discovered = input.Left.Discovered;
            var providerNodes = input.ProviderNodes;

            options.CheckDebugger(nameof(StuntGenerator));

            if (BuildProperties.StuntsAnalyzerDir(options.GlobalOptions) is string analyzerDir)
                DependencyResolver.AddSearchPath(analyzerDir);

            ExecutePipeline(context, compilation, parseOptions, options, additionalFiles, discovered, providerNodes);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void ExecutePipeline(
            SourceProductionContext context,
            Compilation compilation,
            ParseOptions parseOptions,
            AnalyzerConfigOptionsProvider options,
            ImmutableArray<AdditionalText> additionalFiles,
            ImmutableArray<DiscoveredNode> discovered,
            ImmutableArray<DiscoveredProviderNode> providerNodes)
        {
            var generatorAttr = compilation.GetTypeByMetadataName(GeneratorAttribute.FullName);
            if (generatorAttr == null)
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        StuntDiagnostics.GeneratorAttributeNotFound,
                        null,
                        GeneratorAttribute.FullName));
                return;
            }

            var processorContext = new ProcessorContext(
                compilation,
                parseOptions,
                options,
                additionalFiles,
                context.AddSource,
                context.ReportDiagnostic,
                context.CancellationToken)
            {
                NamingConvention = NamingConvention,
            };

            StuntPipeline.Execute(this, processorContext, discovered, providerNodes, candidateProviders);
        }
    }
}