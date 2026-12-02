using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Stunts
{
    /// <summary>
    /// Provides additional stunt generation candidates to <see cref="StuntGenerator"/>
    /// via <see cref="StuntGenerator.WithCandidateProvider(IStuntCandidatesProvider)"/>,
    /// where each candidate has at least one <see cref="INamedTypeSymbol"/> (interface or base class).
    /// </summary>
    public interface IStuntCandidatesProvider
    {
        /// <summary>
        /// Fast syntactic filter evaluated incrementally per syntax node to decide whether
        /// <see cref="GetCandidates"/> should inspect <paramref name="node"/>.
        /// </summary>
        bool IsCandidate(SyntaxNode node);

        /// <summary>
        /// Resolves candidates for stunt generation from a node matched by <see cref="IsCandidate"/>,
        /// consisting of one <see cref="INamedTypeSymbol"/> (interface or base class) plus any extra
        /// interfaces to implement for it.
        /// </summary>
        /// <param name="node">The syntax node previously matched by <see cref="IsCandidate"/>.</param>
        /// <param name="context">The current generation context, from which the compilation and symbols can be resolved.</param>
        /// <returns>
        /// Pairs of the <see cref="SyntaxNode"/> that caused the nomination of a candidate
        /// for stunt generation, and the <see cref="INamedTypeSymbol"/> symbols to implement.
        /// </returns>
        IEnumerable<(SyntaxNode Source, ImmutableArray<INamedTypeSymbol> Types)> GetCandidates(SyntaxNode node, ProcessorContext context);
    }
}
