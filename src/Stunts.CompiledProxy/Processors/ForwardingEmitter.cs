using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;
using static Stunts.SyntaxFactoryGenerator;

namespace Stunts.Processors
{
    /// <summary>
    /// Emits target-forwarding branches and member synthesis so behaviors such as
    /// <see cref="TargetBehavior"/> can dispatch invocations to an external target instance.
    /// </summary>
    static class ForwardingEmitter
    {
        const string UnsupportedForwardKind = "Stunts.UnsupportedForward";

        public static LambdaExpressionSyntax Branch(TypeSyntax? returnType, ExpressionSyntax? stuntCall, ExpressionSyntax targetCall, string targetName, string invocationName)
        {
            StatementSyntax Stunt()
            {
                if (stuntCall == null)
                    return ThrowNotImplemented();
                if (returnType.IsVoid())
                    return Block(
                        ExpressionStatement(stuntCall),
                        ReturnStatement(InvocationExpression(invocationName, "CreateReturn")));

                return ReturnStatement(InvocationExpression(invocationName, "CreateValueReturn", Argument(Returned(stuntCall))));
            }

            StatementSyntax Target()
            {
                if (IsUnsupported(targetCall))
                    return ThrowUnsupported();
                if (returnType.IsVoid())
                    return Block(
                        ExpressionStatement(targetCall),
                        ReturnStatement(InvocationExpression(invocationName, "CreateReturn")));

                return ReturnStatement(InvocationExpression(invocationName, "CreateValueReturn", Argument(Returned(targetCall))));
            }

            // CreateValueReturn is an extension. A dynamic result cannot select it.
            ExpressionSyntax Returned(ExpressionSyntax call)
                => IsDynamic(returnType)
                    ? CastExpression(PredefinedType(Token(SyntaxKind.ObjectKeyword)), call)
                    : call;

            return LambdaExpression(
                new[] { Parameter(targetName), Parameter(invocationName) },
                IfStatement(IsStuntTarget(targetName), Stunt(), ElseClause(Target())));
        }

        public static ExpressionSyntax? ForwardedCall(
            SyntaxNode member,
            ExpressionSyntax? baseCall,
            SyntaxTokenList modifiers,
            string targetName,
            Func<TypeSyntax, ExpressionSyntax>? synthesize)
        {
            var type = ForwardType(member);
            if (type == null)
                return null;
            if (Inaccessible(modifiers))
                return UnsupportedForward();
            if (baseCall != null)
                return Retarget(baseCall, CastTarget(type, targetName));
            // Indexers read arguments back with Arguments.Get<T>. A ref struct cannot be that
            // type argument, and the invoker delegate cannot capture it. Leave the throwing invoker.
            if (synthesize == null || !CanBoxArguments(member))
                return null;

            return synthesize.Invoke(type);
        }

        public static bool IsDynamic(TypeSyntax? type)
        {
            // Roslyn 5 represents dynamic as an identifier, not SyntaxKind.DynamicKeyword.
            if (type is IdentifierNameSyntax name)
                return name.Identifier.ValueText == "dynamic";
            return type is PredefinedTypeSyntax predefined && predefined.Keyword.ValueText == "dynamic";
        }

        static bool CanBoxArguments(SyntaxNode member)
        {
            if (member is not IndexerDeclarationSyntax indexer)
                return true;
            if (indexer.HasAnnotation(Annotations.StructRef) || indexer.HasAnnotation(Annotations.PointerRef))
                return false;

            return !indexer.ParameterList.Parameters.Any(parameter =>
                parameter.HasAnnotation(Annotations.StructRef) || parameter.HasAnnotation(Annotations.PointerRef));
        }

        public static TypeSyntax? ForwardType(SyntaxNode node)
        {
            var data = node.GetAnnotations(Annotations.ForwardKind).FirstOrDefault()?.Data;
            if (data == null || data.Length == 0)
                return null;

            return ParseTypeName(data);
        }

        public static bool Inaccessible(SyntaxTokenList modifiers)
            => modifiers.Any(SyntaxKind.ProtectedKeyword) || modifiers.Any(SyntaxKind.PrivateKeyword);

        // A public property can narrow one accessor. An accessor with no modifier keeps the member's.
        public static SyntaxTokenList EffectiveModifiers(SyntaxTokenList member, SyntaxTokenList accessor)
            => accessor.Count == 0 ? member : accessor;

        public static ExpressionSyntax CastTarget(TypeSyntax type, string targetName)
            => ParenthesizedExpression(CastExpression(type, IdentifierName(targetName)));

        public static ExpressionSyntax IsStuntTarget(string targetName)
            => InvocationExpression(
                MemberAccessExpression(
                    SyntaxKind.SimpleMemberAccessExpression,
                    PredefinedType(Token(SyntaxKind.ObjectKeyword)),
                    IdentifierName(nameof(ReferenceEquals))),
                Argument(IdentifierName(targetName)),
                Argument(ThisExpression()));

        public static ExpressionSyntax UnsupportedForward()
            => ObjectCreationExpression(
                ParseTypeName("global::System.NotSupportedException"),
                Argument(LiteralExpression("Cannot forward a protected member.")))
                .WithAdditionalAnnotations(new SyntaxAnnotation(UnsupportedForwardKind));

        public static bool IsUnsupported(ExpressionSyntax call)
            => call.GetAnnotations(UnsupportedForwardKind).Any();

        public static ThrowStatementSyntax ThrowNotImplemented()
            => ThrowStatement(ObjectCreationExpression(ParseTypeName("global::System.NotImplementedException")).WithArgumentList(ArgumentList()));

        public static ThrowStatementSyntax ThrowUnsupported()
            => ThrowStatement(ObjectCreationExpression(
                ParseTypeName("global::System.NotSupportedException"),
                Argument(LiteralExpression("Cannot forward a protected member."))));

        public static ExpressionSyntax Retarget(ExpressionSyntax call, ExpressionSyntax receiver)
            => ReplaceReceiver(call, receiver);

        static ExpressionSyntax ReplaceReceiver(ExpressionSyntax expression, ExpressionSyntax receiver)
        {
            switch (expression)
            {
                case InvocationExpressionSyntax invocation when invocation.Expression is MemberAccessExpressionSyntax access:
                    return invocation.WithExpression(access.WithExpression(receiver));
                case MemberAccessExpressionSyntax access:
                    return access.WithExpression(receiver);
                case ElementAccessExpressionSyntax element:
                    return element.WithExpression(receiver);
                case AssignmentExpressionSyntax assignment:
                    return assignment.WithLeft(ReplaceReceiver(assignment.Left, receiver));
                case RefExpressionSyntax reference:
                    return reference.WithExpression(ReplaceReceiver(reference.Expression, receiver));
                default:
                    return expression;
            }
        }

        public static ExpressionSyntax SynthesizeMethod(MethodDeclarationSyntax method, TypeSyntax type, string targetName, string invocationName, string? localPrefix)
        {
            SimpleNameSyntax name = method.TypeParameterList == null || method.TypeParameterList.Parameters.Count == 0
                ? IdentifierName(method.Identifier)
                : SyntaxFactory.GenericName(method.Identifier).WithTypeArgumentList(TypeArgumentList(SeparatedList<TypeSyntax>(
                    method.TypeParameterList.Parameters.Select(parameter => IdentifierName(parameter.Identifier)))));

            var arguments = method.ParameterList.Parameters.Select(parameter =>
            {
                var useLocal = localPrefix != null && (parameter.IsRefOut() || parameter.Modifiers.Any(SyntaxKind.ReadOnlyKeyword));
                var argument = Argument(useLocal
                    ? IdentifierName(localPrefix + parameter.Identifier.ValueText)
                    : IdentifierName(parameter.Identifier));
                var kind = parameter.Modifiers.FirstOrDefault(token =>
                    token.IsKind(SyntaxKind.RefKeyword) || token.IsKind(SyntaxKind.OutKeyword) || token.IsKind(SyntaxKind.InKeyword));
                return kind.RawKind == 0 ? argument : argument.WithRefKindKeyword(Token(kind.Kind()));
            });

            return ReadArguments(
                InvocationExpression(MemberAccessExpression(CastTarget(type, targetName), name), arguments),
                method.ParameterList.Parameters, invocationName);
        }

        public static ExpressionSyntax SynthesizeProperty(PropertyDeclarationSyntax property, TypeSyntax type, string targetName, ExpressionSyntax? value)
        {
            ExpressionSyntax access = MemberAccessExpression(CastTarget(type, targetName), IdentifierName(property.Identifier));
            return value == null ? access : AssignmentExpression(access, value);
        }

        public static ExpressionSyntax SynthesizeIndexer(IndexerDeclarationSyntax indexer, TypeSyntax type, string targetName, string invocationName, ExpressionSyntax? value)
        {
            ExpressionSyntax access = ElementAccessExpression(
                CastTarget(type, targetName),
                BracketedArgumentList(SeparatedList(indexer.ParameterList.Parameters.Select(parameter =>
                    Argument(PipelineValue(parameter.Type!, parameter.Identifier.ValueText, invocationName))))));
            return value == null ? access : AssignmentExpression(access, value);
        }

        public static ExpressionSyntax SynthesizeEvent(EventDeclarationSyntax declaration, TypeSyntax type, string targetName, SyntaxKind kind, ExpressionSyntax value)
            => AssignmentExpression(
                kind,
                MemberAccessExpression(CastTarget(type, targetName), IdentifierName(declaration.Identifier)),
                value);

        // A dynamic value would make a base call dynamically dispatched (CS1971): read it as object,
        // which converts to dynamic by identity.
        public static ExpressionSyntax PipelineValue(TypeSyntax type, string name, string invocationName)
            => InvocationExpression(
                MemberAccessExpression(
                    MemberAccessExpression(invocationName, nameof(IMethodInvocation.Arguments)),
                    type.Kind() == SyntaxKind.NullableType
                        ? GenericName(nameof(ArgumentCollectionExtensions.GetNullable), type)
                        : GenericName(nameof(ArgumentCollectionExtensions.Get), IsDynamic(type) ? PredefinedType(Token(SyntaxKind.ObjectKeyword)) : type)),
                Argument(LiteralExpression(name)));

        // The arguments of a call that proceeds to the base or default implementation, read from
        // the invocation so that a behavior that changed them reaches it. By-ref arguments and
        // holders are left to their callers, which read them into locals.
        public static InvocationExpressionSyntax ReadArguments(InvocationExpressionSyntax call, SeparatedSyntaxList<ParameterSyntax> parameters, string invocationName)
            => call.WithArgumentList(call.ArgumentList.WithArguments(SeparatedList(call.ArgumentList.Arguments.Select((argument, index) =>
                index < parameters.Count && IsByValue(parameters[index]) && !argument.IsRefOut()
                    ? argument.WithExpression(PipelineValue(parameters[index].Type!, parameters[index].Identifier.ValueText, invocationName))
                    : argument))));

        static bool IsByValue(ParameterSyntax parameter)
            => !parameter.IsRefOut() && !parameter.Modifiers.Any(SyntaxKind.InKeyword) && !parameter.Modifiers.Any(SyntaxKind.ReadOnlyKeyword)
                && !parameter.HasAnnotation(Annotations.StructRef) && !parameter.HasAnnotation(Annotations.PointerRef);
    }
}
