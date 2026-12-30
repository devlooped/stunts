using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Stunts.CodeAnalysis;

namespace Stunts
{
    /// <summary>
    /// The context used when running <see cref="ISyntaxProcessor"/>
    /// in the generation pipeline.
    /// </summary>
    public sealed record ProcessorContext
    {
        readonly AnalyzerConfigOptionsProvider? analyzerConfigOptions;
        readonly Action<string, SourceText>? addSource;
        readonly Action<Diagnostic>? reportDiagnostic;

        /// <summary>
        /// Initializes the context for running <see cref="ISyntaxProcessor"/> instances.
        /// </summary>
        public ProcessorContext(
            Compilation compilation,
            ParseOptions parseOptions,
            AnalyzerConfigOptionsProvider? analyzerConfigOptions = null,
            ImmutableArray<AdditionalText> additionalFiles = default,
            Action<string, SourceText>? addSource = null,
            Action<Diagnostic>? reportDiagnostic = null,
            CancellationToken cancellationToken = default)
        {
            Compilation = compilation;
            ParseOptions = parseOptions;
            this.analyzerConfigOptions = analyzerConfigOptions;
            AdditionalFiles = additionalFiles.IsDefault ? ImmutableArray<AdditionalText>.Empty : additionalFiles;
            this.addSource = addSource;
            this.reportDiagnostic = reportDiagnostic;
            CancellationToken = cancellationToken;
        }

        /// <summary>
        /// Get the current <see cref="Compilation"/> at the time of execution.
        /// </summary>
        /// <remarks>
        /// This compilation contains only the user supplied code; other generated code is not
        /// available. As user code can depend on the results of generation, it is possible that
        /// this compilation will contain errors.
        /// </remarks>
        public Compilation Compilation { get; internal init; }

        /// <summary>
        /// The naming convention applied to generated types.
        /// </summary>
        public NamingConvention NamingConvention { get; init; } = StuntGenerator.DefaultNamingConvention;

        /// <summary>
        /// Interfaces whose default member implementations are invoked by the generated stunt,
        /// through the class named by <see cref="NamingConvention.GetDefaultImplementationName"/>.
        /// The generator emits one such class per interface.
        /// </summary>
        internal HashSet<INamedTypeSymbol> DefaultImplementations { get; init; } = new(SymbolEqualityComparer.Default);

        /// <summary>
        /// Full names of default implementation classes shared by different interfaces of
        /// the current generation, which use <see cref="NamingConvention.GetUniqueDefaultImplementationName"/> instead.
        /// </summary>
        internal ISet<string> AmbiguousDefaultImplementations { get; init; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// Treeless copy of <see cref="Compilation"/> used to bind a generated stunt whose
        /// bases all come from referenced assemblies. Rebuilding the user compilation's
        /// declaration state for every stunt dominates generation.
        /// </summary>
        internal Compilation? MetadataScaffold { get; init; }

        /// <summary>
        /// Whether the generated types get the <see cref="EmbeddedAttribute"/>.
        /// </summary>
        internal bool EmbedStunts { get; init; }

        /// <summary>
        /// Instance-scoped profiler for the current generation run, when profiling is enabled.
        /// </summary>
        internal GenProfile? Profile { get; init; }

        /// <summary>
        /// Get the <see cref="ParseOptions"/> that will be used to parse any added sources.
        /// </summary>
        public ParseOptions ParseOptions { get; }

        /// <summary>
        /// A set of additional non-code text files that can be used by generators.
        /// </summary>
        public ImmutableArray<AdditionalText> AdditionalFiles { get; }

        /// <summary>
        /// Allows access to options provided by an analyzer config.
        /// </summary>
        public AnalyzerConfigOptionsProvider AnalyzerConfigOptions
            => analyzerConfigOptions ?? throw new InvalidOperationException();

        /// <summary>
        /// A <see cref="CancellationToken"/> that can be checked to see if the generation should be cancelled.
        /// </summary>
        public CancellationToken CancellationToken { get; }

        /// <summary>
        /// The language being generated.
        /// </summary>
        public string Language => LanguageNames.CSharp;

        /// <summary>
        /// Adds source code in the form of a <see cref="string"/> to the compilation.
        /// </summary>
        /// <param name="hintName">An identifier that can be used to reference this source text,
        /// must be unique within this generator.</param>
        /// <param name="source">The source code to add to the compilation.</param>
        public void AddSource(string hintName, string source)
            => AddSource(hintName, SourceText.From(source, Encoding.UTF8));

        /// <summary>
        /// Adds a <see cref="SourceText"/> to the compilation.
        /// </summary>
        /// <param name="hintName">An identifier that can be used to reference this source text,
        /// must be unique within this generator.</param>
        /// <param name="sourceText">The <see cref="SourceText"/> to add to the compilation.</param>
        public void AddSource(string hintName, SourceText sourceText)
            => (addSource ?? throw new InvalidOperationException())(hintName, sourceText);

        /// <summary>
        /// Adds a <see cref="Diagnostic"/> to the user's compilation.
        /// </summary>
        /// <param name="diagnostic">The diagnostic that should be added to the compilation.</param>
        /// <remarks>
        /// The severity of the diagnostic may cause the compilation to fail, depending on the <see cref="Compilation"/> settings.
        /// </remarks>
        public void ReportDiagnostic(Diagnostic diagnostic)
            => (reportDiagnostic ?? throw new InvalidOperationException())(diagnostic);
    }
}
