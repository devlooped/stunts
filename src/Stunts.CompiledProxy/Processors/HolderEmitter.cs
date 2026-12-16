using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;
using static Stunts.SyntaxFactoryGenerator;

namespace Stunts.Processors
{
    /// <summary>
    /// Emits ref-struct (<c>StructRef&lt;T&gt;</c>, <c>SpanRef&lt;T&gt;</c>, <c>ReadOnlySpanRef&lt;T&gt;</c>)
    /// and pointer (<c>PointerRef</c>) holders and try/finally invalidation blocks for
    /// members whose signatures cannot be boxed directly through <see cref="BehaviorPipeline"/>.
    /// </summary>
    static class HolderEmitter
    {
        public static ExpressionSyntax CreateHolder(ParameterSyntax parameter)
        {
            if (parameter.HasAnnotation(Annotations.PointerRef))
            {
                return ObjectCreationExpression(
                    IdentifierName("PointerRef"),
                    Argument(CastExpression(
                        PointerType(PredefinedType(Token(SyntaxKind.VoidKeyword))),
                        IdentifierName(parameter.Identifier))));
            }

            return ObjectCreationExpression(
                HolderType(parameter.Type!),
                RefSlot(parameter));
        }

        // The slot of a ref struct parameter, which its holder points at.
        public static ArgumentSyntax RefSlot(ParameterSyntax parameter)
        {
            ExpressionSyntax target = IdentifierName(parameter.Identifier);
            if (parameter.Modifiers.Any(SyntaxKind.ReadOnlyKeyword) || parameter.Modifiers.Any(SyntaxKind.InKeyword))
            {
                target = InvocationExpression(
                    MemberAccessExpression(ParseName("global::System.Runtime.CompilerServices.Unsafe"), IdentifierName("AsRef")),
                    Argument(target).WithRefKindKeyword(Token(SyntaxKind.InKeyword)));
            }

            return Argument(target).WithRefKindKeyword(Token(SyntaxKind.RefKeyword));
        }

        public static TypeSyntax HolderType(TypeSyntax type)
        {
            var inner = type is RefTypeSyntax refType ? refType.Type : type;
            if (TrySpan(inner, "Span", out var argument))
                return GenericName("SpanRef", argument);
            if (TrySpan(inner, "ReadOnlySpan", out argument))
                return GenericName("ReadOnlySpanRef", argument);
            if (inner is PointerTypeSyntax || inner is FunctionPointerTypeSyntax)
                return IdentifierName("PointerRef");
            return GenericName("StructRef", inner);
        }

        static bool TrySpan(TypeSyntax type, string name, out TypeSyntax argument)
        {
            switch (type)
            {
                case GenericNameSyntax generic when generic.Identifier.ValueText == name && generic.TypeArgumentList.Arguments.Count == 1:
                    argument = generic.TypeArgumentList.Arguments[0];
                    return true;
                case QualifiedNameSyntax qualified:
                    return TrySpan(qualified.Right, name, out argument);
                case AliasQualifiedNameSyntax alias:
                    return TrySpan(alias.Name, name, out argument);
                default:
                    argument = type;
                    return false;
            }
        }

        public static bool NeedsHold(MethodDeclarationSyntax method)
            => method.HasAnnotation(Annotations.StructRef) || method.HasAnnotation(Annotations.PointerRef)
                || method.ParameterList.Parameters.Any(parameter =>
                    parameter.HasAnnotation(Annotations.StructRef) || parameter.HasAnnotation(Annotations.PointerRef) ||
                    parameter.Modifiers.Any(SyntaxKind.InKeyword));

        public static bool CapturedByRef(ParameterSyntax parameter)
            => parameter.IsRefOut() || parameter.Modifiers.Any(SyntaxKind.InKeyword);

        public static string HolderName(string parameter, string prefix)
            => prefix + prefix + "argument_" + parameter;

        public static MethodDeclarationSyntax Hold(
            MethodDeclarationSyntax method,
            ExpressionSyntax? baseCall,
            string prefix,
            string targetName,
            string invocationName,
            ExpressionSyntax pipeline,
            Func<IReadOnlyList<ParameterSyntax>, IReadOnlyList<ExpressionSyntax>, LambdaExpressionSyntax?, TypeParameterListSyntax?, bool, ExpressionSyntax> createInvocation,
            Func<IReadOnlyList<ParameterSyntax>, IReadOnlyList<ExpressionSyntax>, ExpressionSyntax, ExpressionSyntax> argumentValues,
            LambdaExpressionSyntax? target = null,
            bool initializeOutputs = true,
            TypeSyntax? forwardType = null,
            bool inaccessible = false,
            Func<TypeSyntax, ExpressionSyntax>? synthesize = null)
        {
            var parameters = method.ParameterList.Parameters;
            var statements = new List<StatementSyntax>();
            var finallyStatements = new List<StatementSyntax>();
            if (initializeOutputs)
                statements.AddRange(parameters.Where(parameter => parameter.IsOut()).Select(parameter =>
                    ExpressionStatement(AssignmentExpression(IdentifierName(parameter.Identifier), DefaultLiteralExpression))));
            var hasOutputs = parameters.Any(parameter => parameter.IsRefOut() && !parameter.Modifiers.Any(SyntaxKind.ReadOnlyKeyword));
            foreach (var parameter in parameters)
            {
                if (!parameter.HasAnnotation(Annotations.StructRef) && !parameter.HasAnnotation(Annotations.PointerRef))
                    continue;

                var name = HolderName(parameter.Identifier.ValueText, prefix);
                statements.Add(LocalDeclarationStatement(VariableDeclaration(name, CreateHolder(parameter))));
                if (parameter.HasAnnotation(Annotations.StructRef))
                {
                    finallyStatements.Add(ExpressionStatement(InvocationExpression(
                        IdentifierName(name),
                        IdentifierName("Invalidate"),
                        RefSlot(parameter))));
                }
            }

            var returnType = method.ReturnType;
            var innerReturn = returnType is RefTypeSyntax refType ? refType.Type : returnType;
            var returnIsStruct = method.HasAnnotation(Annotations.StructRef);
            var returnIsPointer = method.HasAnnotation(Annotations.PointerRef);
            var returned = prefix + prefix + "returned";
            var returnedRef = prefix + prefix + "returnedRef";
            if (returnIsStruct)
            {
                statements.Add(LocalDeclarationStatement(VariableDeclaration(returned, innerReturn, DefaultLiteralExpression)));
                statements.Add(LocalDeclarationStatement(VariableDeclaration(
                    returnedRef,
                    ObjectCreationExpression(
                        HolderType(innerReturn),
                        Argument(IdentifierName(returned)).WithRefKindKeyword(Token(SyntaxKind.RefKeyword))))));
                finallyStatements.Add(ExpressionStatement(InvocationExpression(
                    IdentifierName(returnedRef),
                    IdentifierName("Invalidate"),
                    Argument(IdentifierName(returned)).WithRefKindKeyword(Token(SyntaxKind.RefKeyword)))));
            }

            if (baseCall is InvocationExpressionSyntax invocation)
                baseCall = RewriteCall(invocation, parameters, prefix, invocationName);

            ExpressionSyntax? forwarded = null;
            if (forwardType != null)
            {
                if (inaccessible)
                    forwarded = ForwardingEmitter.UnsupportedForward();
                else if (baseCall != null)
                    forwarded = ForwardingEmitter.Retarget(baseCall, ForwardingEmitter.CastTarget(forwardType, targetName));
                else if (synthesize != null)
                    forwarded = synthesize(forwardType);
            }

            var targetLambda = target ?? Target(baseCall, returnType, returnIsStruct, returnIsPointer, returnedRef, parameters.ToArray(), prefix, targetName, invocationName, argumentValues, forwarded);
            var create = createInvocation(
                parameters.ToArray(),
                parameters.Select(parameter => (ExpressionSyntax)IdentifierName(
                    parameter.HasAnnotation(Annotations.StructRef) || parameter.HasAnnotation(Annotations.PointerRef)
                        ? HolderName(parameter.Identifier.ValueText, prefix)
                        : parameter.Identifier.Text)).ToArray(),
                targetLambda,
                method.TypeParameterList,
                baseCall != null || target != null);

            ExpressionSyntax pipelineCall = returnIsStruct || returnIsPointer || returnType.IsVoid()
                ? InvocationExpression(pipeline, IdentifierName("Execute"), Argument(create))
                : returnType is RefTypeSyntax refReturn
                    ? InvocationExpression(pipeline, GenericName("ExecuteRef", refReturn.Type), Argument(create))
                    : InvocationExpression(pipeline, GenericName("Execute", returnType), Argument(create));

            var attempt = new List<StatementSyntax>();
            if (hasOutputs)
            {
                attempt.Add(LocalDeclarationStatement(VariableDeclaration(prefix + prefix + "outputs",
                    InvocationExpression(pipeline, "Invoke", Argument(create), Argument(TrueLiteralExpression)))));
                foreach (var parameter in parameters.Where(parameter => parameter.IsRefOut() &&
                    !parameter.Modifiers.Any(SyntaxKind.ReadOnlyKeyword) && !parameter.HasAnnotation(Annotations.StructRef)))
                {
                    ExpressionSyntax output = parameter.HasAnnotation(Annotations.PointerRef)
                        ? CastExpression(parameter.Type!, MemberAccessExpression(
                            InvocationExpression(MemberAccessExpression(prefix + prefix + "outputs", nameof(IMethodReturn.Outputs)),
                                GenericName(nameof(ArgumentCollectionExtensions.Get), IdentifierName("PointerRef")),
                                Argument(LiteralExpression(parameter.Identifier.ValueText))), "Value"))
                        : InvocationExpression(MemberAccessExpression(prefix + prefix + "outputs", nameof(IMethodReturn.Outputs)),
                            GenericName(parameter.Type!.Kind() == SyntaxKind.NullableType
                                ? nameof(ArgumentCollectionExtensions.GetNullable) : nameof(ArgumentCollectionExtensions.Get), parameter.Type!),
                            Argument(LiteralExpression(parameter.Identifier.ValueText)));
                    attempt.Add(ExpressionStatement(AssignmentExpression(IdentifierName(parameter.Identifier), output)));
                }
                pipelineCall = IdentifierName(prefix + prefix + "outputs");
            }
            if (returnType.IsVoid())
            {
                if (!hasOutputs)
                    attempt.Add(ExpressionStatement(pipelineCall));
            }
            else if (returnIsStruct)
            {
                attempt.Add(LocalDeclarationStatement(VariableDeclaration(prefix + prefix + "result", pipelineCall)));
                attempt.Add(ExpressionStatement(AssignmentExpression(
                    IdentifierName(returned),
                    MemberAccessExpression(
                        ParenthesizedExpression(CastExpression(
                            HolderType(innerReturn),
                            PostfixUnaryExpression(
                                SyntaxKind.SuppressNullableWarningExpression,
                                InvocationExpression(
                                    prefix + prefix + "result",
                                    nameof(MethodReturnExtensions.GetReturnValue),
                                    Argument(TypeOfExpression(innerReturn)))))),
                        "Value"))));
                attempt.Add(ReturnStatement(IdentifierName(returned)));
            }
            else if (returnIsPointer)
            {
                attempt.Add(LocalDeclarationStatement(VariableDeclaration(prefix + prefix + "result", pipelineCall)));
                attempt.Add(ReturnStatement(CastExpression(
                    innerReturn,
                    MemberAccessExpression(
                        ParenthesizedExpression(CastExpression(
                            IdentifierName("PointerRef"),
                            PostfixUnaryExpression(
                                SyntaxKind.SuppressNullableWarningExpression,
                                InvocationExpression(
                                    prefix + prefix + "result",
                                    nameof(MethodReturnExtensions.GetReturnValue),
                                    Argument(TypeOfExpression(innerReturn)))))),
                        "Value"))));
            }
            else if (returnType is RefTypeSyntax refReturnType)
                attempt.Add(ReturnStatement(RefExpression(MemberAccessExpression(hasOutputs
                    ? InvocationExpression(pipelineCall, GenericName("AsRef", refReturnType.Type))
                    : pipelineCall, "Value"))));
            else
                attempt.Add(ReturnStatement(hasOutputs
                    ? CastExpression(returnType, InvocationExpression(pipelineCall, nameof(MethodReturnExtensions.GetReturnValue),
                        Argument(TypeOfExpression(returnType)))) : pipelineCall));

            if (finallyStatements.Count == 0)
                statements.AddRange(attempt);
            else
                statements.Add(TryStatement(Block(attempt), default, FinallyClause(Block(finallyStatements))));

            if ((returnIsPointer || parameters.Any(parameter => parameter.HasAnnotation(Annotations.PointerRef))) &&
                !method.Modifiers.Any(SyntaxKind.UnsafeKeyword))
                method = method.AddModifiers(Token(SyntaxKind.UnsafeKeyword));

            return method
                .WithExpressionBody(null)
                .WithSemicolonToken(default)
                .WithBody(Block(statements));
        }

        static LambdaExpressionSyntax? Target(
            ExpressionSyntax? baseCall,
            TypeSyntax returnType,
            bool returnIsStruct,
            bool returnIsPointer,
            string returnedRef,
            IReadOnlyList<ParameterSyntax> signature,
            string prefix,
            string targetName,
            string invocationName,
            Func<IReadOnlyList<ParameterSyntax>, IReadOnlyList<ExpressionSyntax>, ExpressionSyntax, ExpressionSyntax> argumentValues,
            ExpressionSyntax? forwarded = null)
        {
            if (baseCall == null && forwarded == null)
                return null;

            if (returnType is RefTypeSyntax)
                return ForwardingEmitter.RefReturnLambda(targetName, invocationName);

            var body = new List<StatementSyntax>();
            foreach (var parameter in signature.Where(parameter => CapturedByRef(parameter) && !parameter.HasAnnotation(Annotations.StructRef)))
            {
                ExpressionSyntax initial = parameter.HasAnnotation(Annotations.PointerRef)
                    ? CastExpression(parameter.Type!, MemberAccessExpression(IdentifierName(HolderName(parameter.Identifier.ValueText, prefix)), "Value"))
                    : InvocationExpression(MemberAccessExpression(invocationName, nameof(IMethodInvocation.Arguments)),
                        GenericName(parameter.Type!.Kind() == SyntaxKind.NullableType
                            ? nameof(ArgumentCollectionExtensions.GetNullable) : nameof(ArgumentCollectionExtensions.Get), parameter.Type!),
                        Argument(LiteralExpression(parameter.Identifier.ValueText)));
                body.Add(LocalDeclarationStatement(VariableDeclaration(prefix + parameter.Identifier.ValueText, initial)));
            }

            ExpressionSyntax value = NullLiteralExpression;
            if (forwarded == null)
            {
                if (returnIsStruct)
                {
                    body.Add(ExpressionStatement(AssignmentExpression(MemberAccessExpression(IdentifierName(returnedRef), "Value"), baseCall!)));
                    value = IdentifierName(returnedRef);
                }
                else if (returnType.IsVoid())
                    body.Add(ExpressionStatement(baseCall!));
                else
                {
                    value = returnIsPointer
                        ? ObjectCreationExpression(IdentifierName("PointerRef"), Argument(CastExpression(
                            PointerType(PredefinedType(Token(SyntaxKind.VoidKeyword))), baseCall!)))
                        : baseCall!;
                    body.Add(LocalDeclarationStatement(VariableDeclaration(prefix + prefix + "value", value)));
                    value = IdentifierName(prefix + prefix + "value");
                }
            }
            else
            {
                StatementSyntax InvokeOn(ExpressionSyntax? call)
                {
                    if (call == null)
                        return ForwardingEmitter.ThrowNotImplemented();
                    if (ForwardingEmitter.IsUnsupported(call))
                        return ForwardingEmitter.ThrowUnsupported(call);
                    if (returnIsStruct)
                        return ExpressionStatement(AssignmentExpression(MemberAccessExpression(IdentifierName(returnedRef), "Value"), call));
                    if (returnType.IsVoid())
                        return ExpressionStatement(call);

                    ExpressionSyntax stored = returnIsPointer
                        ? ObjectCreationExpression(IdentifierName("PointerRef"), Argument(CastExpression(
                            PointerType(PredefinedType(Token(SyntaxKind.VoidKeyword))), call)))
                        : call;
                    return ExpressionStatement(AssignmentExpression(IdentifierName(prefix + prefix + "value"), stored));
                }

                if (returnIsStruct)
                    value = IdentifierName(returnedRef);
                else if (!returnType.IsVoid())
                {
                    TypeSyntax valueType = returnIsPointer ? IdentifierName("PointerRef") :
                        returnType is RefTypeSyntax refType ? refType.Type :
                        ForwardingEmitter.IsDynamic(returnType) ? PredefinedType(Token(SyntaxKind.ObjectKeyword)) : returnType;
                    body.Add(LocalDeclarationStatement(VariableDeclaration(prefix + prefix + "value", valueType, null)));
                    value = IdentifierName(prefix + prefix + "value");
                }

                body.Add(IfStatement(ForwardingEmitter.IsStuntTarget(targetName), InvokeOn(baseCall), ElseClause(InvokeOn(forwarded))));
            }

            foreach (var parameter in signature.Where(parameter => CapturedByRef(parameter) && parameter.HasAnnotation(Annotations.PointerRef)))
                body.Add(ExpressionStatement(AssignmentExpression(
                    MemberAccessExpression(IdentifierName(HolderName(parameter.Identifier.ValueText, prefix)), "Value"),
                    CastExpression(PointerType(PredefinedType(Token(SyntaxKind.VoidKeyword))), IdentifierName(prefix + parameter.Identifier.ValueText)))));

            var outputs = argumentValues(signature, signature.Select(parameter =>
                parameter.HasAnnotation(Annotations.StructRef) || parameter.HasAnnotation(Annotations.PointerRef)
                    ? (ExpressionSyntax)IdentifierName(HolderName(parameter.Identifier.ValueText, prefix))
                    : IdentifierName(CapturedByRef(parameter) ? prefix + parameter.Identifier.ValueText : parameter.Identifier.Text)).ToArray(),
                MemberAccessExpression(invocationName, nameof(IMethodInvocation.MethodBase)));
            body.Add(ReturnStatement(InvocationExpression(invocationName, "CreateValueReturn", Argument(value), Argument(outputs))));
            return LambdaExpression(new[] { Parameter(targetName), Parameter(invocationName) }, body);
        }

        internal static InvocationExpressionSyntax RewriteCall(InvocationExpressionSyntax call, SeparatedSyntaxList<ParameterSyntax> parameters, string prefix, string invocationName)
        {
            var args = call.ArgumentList.Arguments;
            var rewritten = new List<ArgumentSyntax>(args.Count);
            for (var i = 0; i < args.Count; i++)
            {
                var arg = args[i];
                if (i >= parameters.Count)
                {
                    rewritten.Add(arg);
                    continue;
                }

                var parameter = parameters[i];
                // A by-value holder is read from the invocation, where a behavior may have replaced it.
                // A by-ref one stays the local the caller's slot is bound to.
                ExpressionSyntax Held() => CapturedByRef(parameter) || arg.IsRefOut()
                    ? IdentifierName(HolderName(parameter.Identifier.ValueText, prefix))
                    : InvocationExpression(MemberAccessExpression(invocationName, nameof(IMethodInvocation.Arguments)),
                        GenericName(nameof(ArgumentCollectionExtensions.Get), HolderType(parameter.Type!)),
                        Argument(LiteralExpression(parameter.Identifier.ValueText)));
                if (parameter.HasAnnotation(Annotations.PointerRef) && !arg.IsRefOut())
                {
                    rewritten.Add(arg.WithExpression(CastExpression(
                        parameter.Type!,
                        MemberAccessExpression(Held(), "Value"))));
                }
                else if (parameter.HasAnnotation(Annotations.StructRef))
                    rewritten.Add(arg.WithExpression(MemberAccessExpression(Held(), "Value")));
                else if (CapturedByRef(parameter))
                    rewritten.Add(arg.WithExpression(IdentifierName(prefix + parameter.Identifier.ValueText)));
                else
                    rewritten.Add(arg);
            }

            return call.WithArgumentList(ArgumentList(SeparatedList(rewritten)));
        }
    }
}
