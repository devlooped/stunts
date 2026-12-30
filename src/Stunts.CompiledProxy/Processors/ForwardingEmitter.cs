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
    /// Emits target-forwarding branches and member synthesis so behaviors such as
    /// <see cref="TargetBehavior"/> can dispatch invocations to an external target instance.
    /// </summary>
    static class ForwardingEmitter
    {
        const string UnsupportedForwardKind = "Stunts.UnsupportedForward";

        // A generated invoker would box the value and silently detach it from its storage.
        // Reject the operation before calling the target. Behaviors may supply their own Ref<T>.
        public static string RefReturnInvoker(string target, string invocation)
            => $"({target}, {invocation}) => throw new global::System.NotSupportedException(\"Cannot forward a by-reference return through the object pipeline. Return a Ref<T> or use a direct call or a single TargetBehavior.\")";

        public static LambdaExpressionSyntax RefReturnLambda(string target, string invocation)
            => (LambdaExpressionSyntax)ParseExpression(RefReturnInvoker(target, invocation));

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
                    return ThrowUnsupported(targetCall);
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
                IfStatement(
                    stuntCall == null ? IsInvocationTarget(targetName, invocationName) : IsStuntTarget(targetName),
                    Stunt(),
                    ElseClause(Target())));
        }

        static ExpressionSyntax IsInvocationTarget(string targetName, string invocationName)
            => InvocationExpression(
                MemberAccessExpression(
                    SyntaxKind.SimpleMemberAccessExpression,
                    PredefinedType(Token(SyntaxKind.ObjectKeyword)),
                    IdentifierName(nameof(ReferenceEquals))),
                Argument(IdentifierName(targetName)),
                Argument(MemberAccessExpression(invocationName, nameof(IMethodInvocation.Target))));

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

            return synthesize?.Invoke(type);
        }

        public static bool IsDynamic(TypeSyntax? type)
        {
            // Roslyn 5 represents dynamic as an identifier, not SyntaxKind.DynamicKeyword.
            if (type is IdentifierNameSyntax name)
                return name.Identifier.ValueText == "dynamic";
            return type is PredefinedTypeSyntax predefined && predefined.Keyword.ValueText == "dynamic";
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

        // An inaccessible member cannot be called on another instance.
        public const string ProtectedMember = "Cannot forward a protected member.";

        // An init-only accessor can only be assigned on this or base, directly in its own body (CS8852).
        public const string InitOnlyAccessor = "Cannot forward an init-only accessor.";

        // The forward an invoker cannot make: it throws NotSupportedException with the message,
        // which the annotation carries so that every invoker throws the same one.
        public static ExpressionSyntax UnsupportedForward(string message = ProtectedMember)
            => NotSupported(message).WithAdditionalAnnotations(new SyntaxAnnotation(UnsupportedForwardKind, message));

        public static bool IsUnsupported(ExpressionSyntax call)
            => call.GetAnnotations(UnsupportedForwardKind).Any();

        public static ThrowStatementSyntax ThrowNotImplemented()
            => ThrowStatement(ObjectCreationExpression(ParseTypeName("global::System.NotImplementedException")).WithArgumentList(ArgumentList()));

        public static ThrowStatementSyntax ThrowUnsupported(string message = ProtectedMember)
            => ThrowStatement(NotSupported(message));

        // Throws the exception of an unsupported forward, with its own message.
        public static ThrowStatementSyntax ThrowUnsupported(ExpressionSyntax unsupported)
            => ThrowUnsupported(unsupported.GetAnnotations(UnsupportedForwardKind).FirstOrDefault()?.Data ?? ProtectedMember);

        static ExpressionSyntax NotSupported(string message)
            => ObjectCreationExpression(
                ParseTypeName("global::System.NotSupportedException"),
                Argument(LiteralExpression(message)));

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
                    Argument(PipelineValue(parameter, invocationName))))));
            return value == null ? access : AssignmentExpression(access, value);
        }

        public static ExpressionSyntax SynthesizeEvent(EventDeclarationSyntax declaration, TypeSyntax type, string targetName, SyntaxKind kind, ExpressionSyntax value)
            => AssignmentExpression(
                kind,
                MemberAccessExpression(CastTarget(type, targetName), IdentifierName(declaration.Identifier)),
                value);

        // What the pipeline carries for a parameter: its value, or the one in its holder.
        //
        // => invocation.Arguments.GetNullable<T>("name")!
        // => invocation.Arguments.Get<ReadOnlySpanRef<T>>("name").Value
        // => (T*)invocation.Arguments.Get<PointerRef>("name").Value
        public static ExpressionSyntax PipelineValue(ParameterSyntax parameter, string invocationName)
        {
            if (!IsHeld(parameter))
                return PipelineValue(parameter.Type!, parameter.Identifier.ValueText, invocationName);

            var held = MemberAccessExpression(
                InvocationExpression(MemberAccessExpression(invocationName, nameof(IMethodInvocation.Arguments)),
                    GenericName(nameof(ArgumentCollectionExtensions.Get), HolderEmitter.HolderType(parameter.Type!)),
                    Argument(LiteralExpression(parameter.Identifier.ValueText))),
                "Value");
            return parameter.HasAnnotation(Annotations.PointerRef) ? CastExpression(parameter.Type!, held) : held;
        }

        // A dynamic value would make a base call dynamically dispatched (CS1971): read it as object,
        // which converts to dynamic by identity.
        public static ExpressionSyntax PipelineValue(TypeSyntax type, string name, string invocationName)
            => ReadValue(MemberAccessExpression(invocationName, nameof(IMethodInvocation.Arguments)), type, name);

        // => collection.GetNullable<T>("name")!
        // GetNullable passes on a null the caller gave, where Get<T> throws for a reference type,
        // and the suppression keeps the declared nullability of the parameter (a nullable type
        // reads without it). Matches DirectStuntEmitter.ReadValue.
        public static ExpressionSyntax ReadValue(ExpressionSyntax collection, TypeSyntax type, string name)
        {
            var read = InvocationExpression(
                MemberAccessExpression(collection, GenericName(nameof(ArgumentCollectionExtensions.GetNullable),
                    IsDynamic(type) ? PredefinedType(Token(SyntaxKind.ObjectKeyword)) : type)),
                Argument(LiteralExpression(name)));

            return type.Kind() == SyntaxKind.NullableType
                ? read
                : PostfixUnaryExpression(SyntaxKind.SuppressNullableWarningExpression, read);
        }

        // The arguments of a call that proceeds to the base or default implementation, read from
        // the invocation so that a behavior that changed them reaches it. By-ref arguments and
        // holders are left to their callers, which read them into locals.
        public static InvocationExpressionSyntax ReadArguments(InvocationExpressionSyntax call, SeparatedSyntaxList<ParameterSyntax> parameters, string invocationName)
            => call.WithArgumentList(call.ArgumentList.WithArguments(SeparatedList(call.ArgumentList.Arguments.Select((argument, index) =>
                index < parameters.Count && IsByValue(parameters[index]) && !argument.IsRefOut()
                    ? argument.WithExpression(PipelineValue(parameters[index], invocationName))
                    : argument))));

        static bool IsByValue(ParameterSyntax parameter)
            => !parameter.IsRefOut() && !parameter.Modifiers.Any(SyntaxKind.InKeyword) && !parameter.Modifiers.Any(SyntaxKind.ReadOnlyKeyword)
                && !IsHeld(parameter);

        // A ref or out parameter the member can write. An in or ref readonly one cannot.
        static bool IsWritable(ParameterSyntax parameter)
            => parameter.IsRefOut() && !parameter.Modifiers.Any(SyntaxKind.ReadOnlyKeyword);

        static bool IsByRef(ParameterSyntax parameter)
            => parameter.IsRefOut() || parameter.Modifiers.Any(SyntaxKind.InKeyword);

        // A parameter, or a member by its type, that goes through the pipeline in a holder.
        public static bool IsHeld(SyntaxNode node)
            => node.HasAnnotation(Annotations.StructRef) || node.HasAnnotation(Annotations.PointerRef);

        // The object pipeline copies a by-ref value: a returned reference or a written argument would
        // reach a copy. Such a member first runs natively when the pipeline only targets an instance.
        public static bool NeedsDirectDispatch(TypeSyntax? returnType, SeparatedSyntaxList<ParameterSyntax> parameters)
            => returnType is RefTypeSyntax || parameters.Any(IsWritable);

        // The arguments of a native call: the caller's own variables, so a by-ref argument stays the
        // caller's storage. A dynamic value is passed as object, or the call would be dynamically
        // dispatched (CS1971 on a base call, and no ref return).
        public static ArgumentSyntax NativeArgument(ParameterSyntax parameter)
        {
            var name = IdentifierName(parameter.Identifier);
            if (parameter.IsOut())
                return Argument(name).WithRefKindKeyword(Token(SyntaxKind.OutKeyword));
            if (IsWritable(parameter))
                return Argument(name).WithRefKindKeyword(Token(SyntaxKind.RefKeyword));
            if (IsByRef(parameter))
                return Argument(name).WithRefKindKeyword(Token(SyntaxKind.InKeyword));

            return Argument(IsDynamic(parameter.Type)
                ? CastExpression(PredefinedType(Token(SyntaxKind.ObjectKeyword)), name)
                : (ExpressionSyntax)name);
        }

        public static SeparatedSyntaxList<ArgumentSyntax> NativeArguments(SeparatedSyntaxList<ParameterSyntax> parameters)
            => SeparatedList(parameters.Select(NativeArgument));

        // => receiver.Method<T>(arguments)
        public static InvocationExpressionSyntax NativeMethod(MethodDeclarationSyntax method, ExpressionSyntax receiver)
        {
            SimpleNameSyntax name = method.TypeParameterList == null || method.TypeParameterList.Parameters.Count == 0
                ? IdentifierName(method.Identifier)
                : SyntaxFactory.GenericName(method.Identifier).WithTypeArgumentList(TypeArgumentList(SeparatedList<TypeSyntax>(
                    method.TypeParameterList.Parameters.Select(parameter => IdentifierName(parameter.Identifier)))));

            return InvocationExpression(MemberAccessExpression(receiver, name), ArgumentList(NativeArguments(method.ParameterList.Parameters)));
        }

        // The base or default implementation call of the scaffold, with the native arguments.
        public static InvocationExpressionSyntax NativeCall(InvocationExpressionSyntax call, SeparatedSyntaxList<ParameterSyntax> parameters)
            => call.WithArgumentList(ArgumentList(NativeArguments(parameters)));

        public static ElementAccessExpressionSyntax NativeElement(ExpressionSyntax receiver, SeparatedSyntaxList<ParameterSyntax> parameters)
            => ElementAccessExpression(receiver, BracketedArgumentList(NativeArguments(parameters)));

        public static ElementAccessExpressionSyntax NativeElement(ElementAccessExpressionSyntax access, SeparatedSyntaxList<ParameterSyntax> parameters)
            => access.WithArgumentList(BracketedArgumentList(NativeArguments(parameters)));

        // When the pipeline only targets an instance (no behaviors, or a sole TargetBehavior), the member
        // runs natively, so a by-ref argument or a returned reference is the target's own storage:
        //
        // if (this.pipeline.TryGetDirectTarget(out var __direct))
        // {
        //     if (__direct != null && !object.ReferenceEquals(__direct, this))
        //         return ((T)__direct).Member(arguments);
        //     else
        //         return base.Member(arguments);
        // }
        //
        // Without a body, a null target or the stunt itself falls through to the pipeline, which
        // reports the missing implementation. A body that may be missing at run time (the
        // implementation of a delegate stunt) runs only when selfCondition holds, and falls
        // through otherwise. Returns null when there is nothing to run natively.
        public static StatementSyntax? DirectDispatch(TypeSyntax? returnType, string directName,
            ExpressionSyntax? self, ExpressionSyntax? target, bool inaccessible = false, ExpressionSyntax? selfCondition = null)
        {
            if (self == null && target == null)
                return null;

            var isTarget = IsDirectTarget(directName);

            StatementSyntax Self()
                => selfCondition == null ? Returning(returnType, self!) : IfStatement(selfCondition, Returning(returnType, self!));

            StatementSyntax dispatch;
            if (target == null)
            {
                ExpressionSyntax condition = PrefixUnaryExpression(SyntaxKind.LogicalNotExpression, ParenthesizedExpression(isTarget));
                if (selfCondition != null)
                    condition = BinaryExpression(SyntaxKind.LogicalAndExpression, condition, selfCondition);
                dispatch = IfStatement(condition, Returning(returnType, self!));
            }
            else
            {
                var forwarded = inaccessible ? ThrowUnsupported() : Returning(returnType, target);
                dispatch = self == null
                    ? IfStatement(isTarget, forwarded)
                    : IfStatement(isTarget, forwarded, ElseClause(Self()));
            }

            return IfStatement(TryGetDirectTarget(directName), Block(dispatch));
        }

        // => this.pipeline.TryGetDirectTarget(out var direct)
        public static ExpressionSyntax TryGetDirectTarget(string directName)
            => InvocationExpression(
                MemberAccessExpression(
                    MemberAccessExpression(ThisExpression(), IdentifierName("pipeline")),
                    IdentifierName("TryGetDirectTarget")),
                ArgumentList(SingletonSeparatedList(
                    Argument(DeclarationExpression(IdentifierName("var"), SingleVariableDesignation(Identifier(directName))))
                        .WithRefKindKeyword(Token(SyntaxKind.OutKeyword)))));

        // => direct != null && !object.ReferenceEquals(direct, this)
        public static ExpressionSyntax IsDirectTarget(string directName)
            => BinaryExpression(SyntaxKind.LogicalAndExpression,
                BinaryExpression(SyntaxKind.NotEqualsExpression, IdentifierName(directName), NullLiteralExpression),
                PrefixUnaryExpression(SyntaxKind.LogicalNotExpression, IsStuntTarget(directName)));

        static StatementSyntax Returning(TypeSyntax? returnType, ExpressionSyntax call)
        {
            if (returnType.IsVoid())
                return Block(ExpressionStatement(call), ReturnStatement());

            return ReturnStatement(returnType is RefTypeSyntax ? RefExpression(call) : call);
        }

        // The pipeline gives each by-ref argument its own storage, so two arguments that alias one
        // variable would not see each other's writes. Reject the call before anything runs:
        //
        // global::Stunts.Ref.SkipInit(out y);
        // global::Stunts.Ref.ThrowIfAliased(in x, in y);
        //
        // A pair is checked when one of its parameters is ref or out. Ref struct and pointer
        // parameters go through holders, and a dynamic one would dispatch the check dynamically.
        public static IEnumerable<StatementSyntax> AliasGuard(IReadOnlyList<ParameterSyntax> parameters)
        {
            var candidates = parameters.Where(parameter => IsByRef(parameter) && !IsHeld(parameter) && !IsDynamic(parameter.Type)).ToArray();
            var pairs = new List<(ParameterSyntax First, ParameterSyntax Second)>();
            for (var i = 0; i < candidates.Length; i++)
                for (var j = i + 1; j < candidates.Length; j++)
                    if (IsWritable(candidates[i]) || IsWritable(candidates[j]))
                        pairs.Add((candidates[i], candidates[j]));

            if (pairs.Count == 0)
                return Array.Empty<StatementSyntax>();

            var reference = ParseName("global::Stunts.Ref");
            ArgumentSyntax In(ParameterSyntax parameter)
                => Argument(IdentifierName(parameter.Identifier)).WithRefKindKeyword(Token(SyntaxKind.InKeyword));

            // An out parameter is unassigned on entry and cannot be read until the check assigns it.
            var outputs = candidates.Where(parameter => parameter.IsOut() &&
                pairs.Any(pair => pair.First == parameter || pair.Second == parameter));

            return outputs
                .Select(parameter => (StatementSyntax)ExpressionStatement(InvocationExpression(
                    MemberAccessExpression(reference, IdentifierName("SkipInit")),
                    ArgumentList(SingletonSeparatedList(Argument(IdentifierName(parameter.Identifier))
                        .WithRefKindKeyword(Token(SyntaxKind.OutKeyword)))))))
                .Concat(pairs.Select(pair => ExpressionStatement(InvocationExpression(
                    MemberAccessExpression(reference, IdentifierName("ThrowIfAliased")),
                    ArgumentList(SeparatedList(new[] { In(pair.First), In(pair.Second) }))))))
                .ToArray();
        }
    }
}
