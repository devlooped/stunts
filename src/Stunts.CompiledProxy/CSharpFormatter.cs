using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Stunts
{
    sealed class CSharpFormatter : CSharpSyntaxRewriter
    {
        static SyntaxTrivia NewLine => SyntaxFactory.SyntaxTrivia(SyntaxKind.WhitespaceTrivia, "\n");
        static SyntaxTrivia Tab => SyntaxFactory.SyntaxTrivia(SyntaxKind.WhitespaceTrivia, "    ");

        public override SyntaxNode? VisitConstructorDeclaration(ConstructorDeclarationSyntax node)
            // Ctor is always replaced, so it needs whitespace
            => base.VisitConstructorDeclaration(node)!
                .WithTrailingTrivia(node.GetTrailingTrivia().Add(NewLine));

        public override SyntaxNode? VisitPropertyDeclaration(PropertyDeclarationSyntax node)
        {
            var canRead = node.AccessorList?.Accessors.Any(SyntaxKind.GetAccessorDeclaration) == true;
            var canWrite = node.AccessorList?.Accessors.Any(a => a.IsKind(SyntaxKind.SetAccessorDeclaration) || a.IsKind(SyntaxKind.InitAccessorDeclaration)) == true;

            // If there's get+set, the property declaration is preserved from scaffold
            if (canRead && canWrite)
                return base.VisitPropertyDeclaration(node);

            return base.VisitPropertyDeclaration(node)!
                .WithTrailingTrivia(node.GetTrailingTrivia().Add(NewLine));
        }

        public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node)
        {
            // ref/out already get proper whitespace from scaffold
            if (!node.ParameterList.Parameters.Any(x => x.IsRefOut()))
                return base.VisitMethodDeclaration(node)!
                    .WithTrailingTrivia(node.GetTrailingTrivia().Add(NewLine));

            return base.VisitMethodDeclaration(node);
        }

        public override SyntaxNode? VisitFieldDeclaration(FieldDeclarationSyntax node)
            => base.VisitFieldDeclaration(node)!
                .WithTrailingTrivia(node.GetTrailingTrivia().Add(NewLine));

        SyntaxTriviaList? indent;

        public override SyntaxNode? VisitObjectCreationExpression(ObjectCreationExpressionSyntax node)
        {
            indent = node.Initializer?.GetLeadingTrivia();

            return base.VisitObjectCreationExpression(node);
        }

        public override SyntaxNode? VisitInitializerExpression(InitializerExpressionSyntax node)
        {
            if (node.Kind() == SyntaxKind.ComplexElementInitializerExpression)
                return base.VisitInitializerExpression(node)!.WithLeadingTrivia(indent?.Insert(0, NewLine).Add(Tab));

            if (node.Kind() == SyntaxKind.CollectionInitializerExpression)
            {
                var last = node.Expressions.Count - 1;
                return base.VisitInitializerExpression(node
                    .WithExpressions(SyntaxFactory.SeparatedList(
                        node.Expressions.Select((e, i) => i != last ? e : e.WithTrailingTrivia(indent?.Insert(0, NewLine))))));
            }

            return base.VisitInitializerExpression(node);
        }
    }
}
