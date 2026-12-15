using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Stunts.CodeAnalysis;
using Stunts.Processors;

namespace Stunts
{
    sealed class GeneratedSource : IEquatable<GeneratedSource>
    {
        public GeneratedSource(string hintName, string text)
            => (HintName, Text) = (hintName, text);

        public string HintName { get; }

        public string Text { get; }

        public bool Equals(GeneratedSource? other)
        {
            if (ReferenceEquals(this, other))
                return true;
            if (other is null || HintName != other.HintName || Text.Length != other.Text.Length)
                return false;
            return ReferenceEquals(Text, other.Text) || string.Equals(Text, other.Text, StringComparison.Ordinal);
        }

        public override bool Equals(object? obj) => Equals(obj as GeneratedSource);

        public override int GetHashCode()
            => unchecked((StringComparer.Ordinal.GetHashCode(HintName) * 397) ^ Text.Length);
    }

    sealed class GeneratedOutput : IEquatable<GeneratedOutput>
    {
        public static readonly GeneratedOutput Empty = new(ImmutableArray<GeneratedSource>.Empty, ImmutableArray<Diagnostic>.Empty);

        public GeneratedOutput(ImmutableArray<GeneratedSource> sources, ImmutableArray<Diagnostic> diagnostics)
            => (Sources, Diagnostics) = (sources, diagnostics);

        public ImmutableArray<GeneratedSource> Sources { get; }

        public ImmutableArray<Diagnostic> Diagnostics { get; }

        public bool Equals(GeneratedOutput? other)
        {
            if (ReferenceEquals(this, other))
                return true;
            if (other is null || Sources.Length != other.Sources.Length || Diagnostics.Length != other.Diagnostics.Length)
                return false;

            for (var i = 0; i < Sources.Length; i++)
            {
                if (!Sources[i].Equals(other.Sources[i]))
                    return false;
            }

            for (var i = 0; i < Diagnostics.Length; i++)
            {
                if (!Diagnostics[i].Equals(other.Diagnostics[i]))
                    return false;
            }

            return true;
        }

        public override bool Equals(object? obj) => Equals(obj as GeneratedOutput);

        public override int GetHashCode()
            => unchecked((Sources.Length * 397) ^ Diagnostics.Length);
    }

    sealed class EquatableDiagnostics : IEquatable<EquatableDiagnostics>
    {
        public EquatableDiagnostics(ImmutableArray<Diagnostic> items) => Items = items;

        public ImmutableArray<Diagnostic> Items { get; }

        public bool Equals(EquatableDiagnostics? other)
        {
            if (ReferenceEquals(this, other))
                return true;
            if (other is null || Items.Length != other.Items.Length)
                return false;
            for (var i = 0; i < Items.Length; i++)
            {
                if (!Items[i].Equals(other.Items[i]))
                    return false;
            }
            return true;
        }

        public override bool Equals(object? obj) => Equals(obj as EquatableDiagnostics);

        public override int GetHashCode() => Items.Length;
    }

    /// <summary>
    /// Main incremental source generator for stunts. Can also be consumed from within other
    /// source generators that wish to customize the process for their own flavors of stunts.
    /// </summary>
    [Generator(LanguageNames.CSharp)]
    public sealed record StuntGenerator : IIncrementalGenerator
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
            get => registrationAttribute ?? StuntClosure.DefaultRegistrationAttribute(GeneratorAttribute);
            init => registrationAttribute = value;
        }

        /// <inheritdoc/>
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var providers = candidateProviders;
            var hasRegistrationAttribute = RegistrationAttribute != null;

            var discovered = context.SyntaxProvider.CreateSyntaxProvider(
                predicate: static (node, _) => node is CompilationUnitSyntax,
                transform: (syntaxContext, cancellationToken) => StuntDiscovery.DiscoverTree(
                    (CompilationUnitSyntax)syntaxContext.Node, hasRegistrationAttribute, cancellationToken))
                .Where(static item => !item.IsEmpty)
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

            var generated = inputs
                .Select(Execute)
                .WithTrackingName("StuntGeneration");

            var sources = generated
                .SelectMany(static (output, _) => output.Sources)
                .WithTrackingName("StuntSources");

            context.RegisterSourceOutput(sources, static (ctx, source) =>
                ctx.AddSource(source.HintName, SourceText.From(source.Text, Encoding.UTF8)));

            var diagnostics = generated
                .Select(static (output, _) => new EquatableDiagnostics(output.Diagnostics))
                .WithTrackingName("StuntDiagnostics");

            context.RegisterSourceOutput(diagnostics, static (ctx, batch) =>
            {
                var items = batch.Items;
                for (var i = 0; i < items.Length; i++)
                    ctx.ReportDiagnostic(items[i]);
            });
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
        GeneratedOutput Execute(
            (((((Compilation Compilation, ParseOptions ParseOptions) Left, AnalyzerConfigOptionsProvider Options) Left, ImmutableArray<AdditionalText> AdditionalFiles) Left, ImmutableArray<DiscoveredTree> Discovered) Left, ImmutableArray<DiscoveredProviderNode> ProviderNodes) input,
            CancellationToken cancellationToken)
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

            return ExecutePipeline(compilation, parseOptions, options, additionalFiles, discovered, providerNodes, cancellationToken);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        GeneratedOutput ExecutePipeline(
            Compilation compilation,
            ParseOptions parseOptions,
            AnalyzerConfigOptionsProvider options,
            ImmutableArray<AdditionalText> additionalFiles,
            ImmutableArray<DiscoveredTree> discovered,
            ImmutableArray<DiscoveredProviderNode> providerNodes,
            CancellationToken cancellationToken)
        {
            var generatorAttr = compilation.GetTypeByMetadataName(GeneratorAttribute.FullName);
            if (generatorAttr == null)
            {
                return new GeneratedOutput(
                    ImmutableArray<GeneratedSource>.Empty,
                    ImmutableArray.Create(Diagnostic.Create(
                        StuntDiagnostics.GeneratorAttributeNotFound,
                        null,
                        GeneratorAttribute.FullName)));
            }

            var sources = ImmutableArray.CreateBuilder<GeneratedSource>();
            var diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();

            var processorContext = new ProcessorContext(
                compilation,
                parseOptions,
                options,
                additionalFiles,
                (hintName, sourceText) => sources.Add(new GeneratedSource(hintName, sourceText.ToString())),
                diagnostics.Add,
                cancellationToken)
            {
                NamingConvention = NamingConvention,
            };

            StuntPipeline.Execute(this, processorContext, discovered, providerNodes, candidateProviders);

            return new GeneratedOutput(sources.ToImmutable(), diagnostics.ToImmutable());
        }
    }
}
