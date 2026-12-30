namespace Stunts
{
    /// <summary>
    /// Well-known metadata type names shared by built-in processors, registration
    /// emission, and <see cref="StuntFingerprint"/> so compilation lookups stay in sync.
    /// </summary>
    static class WellKnownTypes
    {
        public const string UnconditionalSuppressMessageAttribute = "System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessageAttribute";
        public const string IStunt = "Stunts.IStunt";
        public const string StuntDispatch = "Stunts.StuntDispatch";
        public const string StructRef = "Stunts.StructRef`1";
        public const string SpanRef = "Stunts.SpanRef`1";
        public const string ReadOnlySpanRef = "Stunts.ReadOnlySpanRef`1";
        public const string ModuleInitializerAttribute = "System.Runtime.CompilerServices.ModuleInitializerAttribute";

        /// <summary>
        /// Optional framework and runtime types whose presence or accessibility changes
        /// the generated code of a stunt, tracked by <see cref="StuntFingerprint"/>.
        /// </summary>
        public static readonly string[] CompilationLookups =
        {
            UnconditionalSuppressMessageAttribute,
            IStunt,
            StuntDispatch,
            StructRef,
            SpanRef,
            ReadOnlySpanRef,
        };
    }
}
