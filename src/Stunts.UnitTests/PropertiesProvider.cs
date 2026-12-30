using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Stunts.UnitTests
{
    /// <summary>Overrides build properties of another provider.</summary>
    sealed class PropertiesProvider : AnalyzerConfigOptionsProvider
    {
        readonly AnalyzerConfigOptionsProvider original;
        readonly AnalyzerConfigOptions options;

        public PropertiesProvider(AnalyzerConfigOptionsProvider original, Dictionary<string, string> properties)
            => (this.original, options) = (original, new Options(original.GlobalOptions, properties));

        public override AnalyzerConfigOptions GlobalOptions => options;
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => original.GetOptions(tree);
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => original.GetOptions(textFile);

        sealed class Options : AnalyzerConfigOptions
        {
            readonly AnalyzerConfigOptions original;
            readonly Dictionary<string, string> properties;

            public Options(AnalyzerConfigOptions original, Dictionary<string, string> properties)
                => (this.original, this.properties) = (original, properties);

            public override bool TryGetValue(string key, out string value)
                => properties.TryGetValue(key, out value!) || original.TryGetValue(key, out value!);
        }
    }
}
