using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Stunts.CodeAnalysis
{
    /// <summary>
    /// Adds the <c>partial</c> modifier required by <see cref="StuntDiagnostics.ContainingTypeNotPartial"/>.
    /// </summary>
    [ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(AddPartialCodeFix))]
    [Shared]
    public class AddPartialCodeFix : CodeFixProvider
    {
        /// <inheritdoc/>
        public override ImmutableArray<string> FixableDiagnosticIds { get; }
            = ImmutableArray.Create(StuntDiagnostics.ContainingTypeNotPartial.Id);

        /// <inheritdoc/>
        public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

        /// <inheritdoc/>
        public override async Task RegisterCodeFixesAsync(CodeFixContext context)
        {
            var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
            if (root == null)
                return;

            var diagnostic = context.Diagnostics[0];
            var node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
            var model = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
            if (model == null)
                return;

            IInvocationOperation? invocation = null;
            for (SyntaxNode? current = node; current != null && invocation == null; current = current.Parent)
                invocation = model.GetOperation(current, context.CancellationToken) as IInvocationOperation;

            INamedTypeSymbol? type = null;
            if (invocation != null)
            {
                if (StuntClosure.Create(model.Compilation) is StuntClosure closure &&
                    closure.IsGenerator(invocation.TargetMethod))
                {
                    type = closure.Close(invocation.TargetMethod, context.CancellationToken)
                        .SelectMany(closed => closed.Types)
                        .OfType<INamedTypeSymbol>()
                        .FirstOrDefault(NestedTypeStunt.MustNest);
                }

                type ??= invocation.TargetMethod.TypeArguments.OfType<INamedTypeSymbol>().FirstOrDefault(NestedTypeStunt.MustNest);
            }

            var containers = type == null
                ? ImmutableArray<INamedTypeSymbol>.Empty
                : NestedTypeStunt.NonPartialContainers(type).Where(c => !c.DeclaringSyntaxReferences.IsEmpty).ToImmutableArray();
            if (containers.IsEmpty)
                return;

            var title = containers.Length == 1
                ? $"Make '{containers[0].Name}' partial"
                : $"Make containing types partial";

            context.RegisterCodeFix(
                CodeAction.Create(
                    title,
                    cancellationToken => AddPartialAsync(context.Document.Project.Solution, containers, cancellationToken),
                    nameof(AddPartialCodeFix)),
                diagnostic);
        }

        static async Task<Solution> AddPartialAsync(Solution solution, ImmutableArray<INamedTypeSymbol> containers, CancellationToken cancellationToken)
        {
            var nodesByTree = new System.Collections.Generic.Dictionary<SyntaxTree, System.Collections.Generic.HashSet<TypeDeclarationSyntax>>();
            foreach (var container in containers)
            {
                foreach (var reference in container.DeclaringSyntaxReferences)
                {
                    if (await reference.GetSyntaxAsync(cancellationToken).ConfigureAwait(false) is not TypeDeclarationSyntax declaration)
                        continue;
                    if (NestedTypeStunt.HasPartialModifier(declaration))
                        continue;

                    if (!nodesByTree.TryGetValue(reference.SyntaxTree, out var set))
                        nodesByTree[reference.SyntaxTree] = set = new System.Collections.Generic.HashSet<TypeDeclarationSyntax>();
                    set.Add(declaration);
                }
            }

            foreach (var pair in nodesByTree)
            {
                var document = solution.GetDocument(pair.Key);
                if (document == null)
                    continue;

                var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
                if (root == null)
                    continue;

                var updatedRoot = root.ReplaceNodes(
                    pair.Value,
                    static (_, rewritten) => rewritten.WithModifiers(rewritten.Modifiers.Add(Token(SyntaxKind.PartialKeyword))));
                solution = document.WithSyntaxRoot(updatedRoot).Project.Solution;
            }

            return solution;
        }
    }
}
