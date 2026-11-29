using System;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Stunts
{
    /// <summary>
    /// Adds <c>StructRef&lt;T&gt;</c>, <c>SpanRef&lt;T&gt;</c> and <c>ReadOnlySpanRef&lt;T&gt;</c>
    /// when compile-time stunts and unsafe blocks are enabled, the language version and the runtime
    /// support <c>allows ref struct</c>, the compilation does not already define them, and it can
    /// reference <c>Span&lt;T&gt;</c>.
    /// </summary>
    /// <remarks>
    /// These types have to be visible in the IDE. The compile-time stunt generator
    /// is not registered for design-time builds, so this generator lives with the analyzers.
    /// <c>EnableCompileTimeStunts</c> and <c>AllowUnsafeBlocks</c> are read from the compiler-visible MSBuild properties.
    /// The source is added only when both are true.
    /// </remarks>
    [Generator(LanguageNames.CSharp)]
    public sealed class SignatureRefGenerator : IIncrementalGenerator
    {
        // LanguageVersion.CSharp13, the first version with the allows ref struct constraint.
        const int AllowsRefStruct = 1300;

        /// <inheritdoc/>
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var supported = context.CompilationProvider
                .Combine(context.AnalyzerConfigOptionsProvider)
                .Combine(context.ParseOptionsProvider)
                .Select(static (inputs, _) => ShouldEmit(inputs.Left.Left, inputs.Left.Right, inputs.Right));

            context.RegisterSourceOutput(supported, static (source, emit) =>
            {
                if (!emit)
                    return;

                source.AddSource(
                    "SignatureRef.cs",
                    SourceText.From(ThisAssembly.Resources.SignatureRef.Text, Encoding.UTF8));
            });
        }

        static bool ShouldEmit(Compilation compilation, AnalyzerConfigOptionsProvider options, ParseOptions parseOptions)
            => BuildProperties.CompileTimeStuntsAndUnsafe(options.GlobalOptions) &&
               LanguageVersion(parseOptions) >= AllowsRefStruct &&
               compilation.SupportsRuntimeCapability(RuntimeCapability.ByRefLikeGenerics) &&
               compilation.GetTypeByMetadataName("System.Span`1") is not null &&
               compilation.GetTypeByMetadataName("System.ReadOnlySpan`1") is not null &&
               compilation.GetTypeByMetadataName("Stunts.StructRef`1") is null &&
               compilation.GetTypeByMetadataName("Stunts.SpanRef`1") is null &&
               compilation.GetTypeByMetadataName("Stunts.ReadOnlySpanRef`1") is null;

        // The effective C# version the added source is parsed with, as the number of its
        // LanguageVersion value. This assembly cannot reference the C# compiler assembly
        // (RS1038), so the property of CSharpParseOptions is read by name.
        static int LanguageVersion(ParseOptions parseOptions)
            => parseOptions.GetType().GetProperty("LanguageVersion")?.GetValue(parseOptions) is Enum version
                ? Convert.ToInt32(version, CultureInfo.InvariantCulture) : 0;
    }
}
