using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Stunts.Processors
{
    /// <summary>
    /// Adds the constructor and <c>Invoke</c> method for a delegate stunt.
    /// The blank class carries a readonly <c>implementation</c> field whose type is the delegate.
    /// </summary>
    static class DelegateScaffold
    {
        internal static IEnumerable<MemberDeclarationSyntax> Members(TypeDeclarationSyntax declaration, SemanticModel model, LanguageVersion languageVersion = LanguageVersion.Default)
        {
            var field = declaration.Members.OfType<FieldDeclarationSyntax>()
                .FirstOrDefault(candidate => candidate.Declaration.Variables.Any(variable => variable.Identifier.ValueText == "implementation"));
            if (field == null)
                yield break;

            if (model.GetTypeInfo(field.Declaration.Type).Type is not INamedTypeSymbol delegateType ||
                delegateType.TypeKind != TypeKind.Delegate ||
                delegateType.DelegateInvokeMethod is not IMethodSymbol invoke)
                yield break;

            var prefix = LocalPrefix(invoke);
            var methodField = prefix + "invokeMethod";
            yield return FieldDeclaration(
                    VariableDeclaration(IdentifierName("MethodBase"))
                        .WithVariables(SingletonSeparatedList(VariableDeclarator(Identifier(methodField)))))
                .WithModifiers(TokenList(Token(SyntaxKind.PrivateKeyword), Token(SyntaxKind.StaticKeyword)));
            yield return ImplementationConstructor(declaration.Identifier.ValueText, field.Declaration.Type);
            yield return InvokeMethod(invoke, field.Declaration.Type, model.Compilation.Assembly, prefix, methodField, languageVersion);
        }

        static string LocalPrefix(IMethodSymbol invoke)
        {
            var prefix = "_";
            while (invoke.Parameters.Any(parameter => parameter.Name.StartsWith(prefix, StringComparison.Ordinal)))
                prefix += "_";
            return prefix;
        }

        static ConstructorDeclarationSyntax ImplementationConstructor(string name, TypeSyntax type)
            => ConstructorDeclaration(name)
                .WithAttributeLists(GeneratedAttribute())
                .WithModifiers(TokenList(Token(SyntaxKind.PublicKeyword)))
                .WithParameterList(ParameterList(SingletonSeparatedList(
                    Parameter(Identifier("implementation")).WithType(type))))
                .WithExpressionBody(ArrowExpressionClause(
                    AssignmentExpression(
                        SyntaxKind.SimpleAssignmentExpression,
                        Dot(ThisExpression(), "implementation"),
                        IdentifierName("implementation"))))
                .WithSemicolonToken(Token(SyntaxKind.SemicolonToken));

        static MethodDeclarationSyntax InvokeMethod(IMethodSymbol invoke, TypeSyntax delegateType, IAssemblySymbol assembly, string prefix, string methodField, LanguageVersion languageVersion)
        {
            var parameters = invoke.Parameters;
            var signature = parameters.Select(parameter => MemberScaffold.Parameter(parameter, assembly, languageVersion)).ToArray();
            var returned = MemberScaffold.Holder(invoke.ReturnType);
            var writesBack = parameters.Any(WritesBack);
            var method = prefix + "method";
            var returnType = invoke.ReturnsVoid
                ? PredefinedType(Token(SyntaxKind.VoidKeyword))
                : MemberScaffold.ReturnType(invoke.ReturnType, invoke);
            var statements = new List<StatementSyntax>();

            // Runs natively when the pipeline only targets an instance: the target delegate, or the
            // implementation, which a by-ref argument or a returned reference then reaches as is.
            var list = SeparatedList(signature);
            if (ForwardingEmitter.NeedsDirectDispatch(returnType, list))
            {
                var direct = prefix + "direct";
                var arguments = ArgumentList(ForwardingEmitter.NativeArguments(list));
                if (ForwardingEmitter.DirectDispatch(returnType, direct,
                    self: InvocationExpression(Dot(ThisExpression(), "implementation"), arguments),
                    target: InvocationExpression(ForwardingEmitter.CastTarget(delegateType, direct), arguments),
                    selfCondition: BinaryExpression(SyntaxKind.NotEqualsExpression,
                        Dot(ThisExpression(), "implementation"), LiteralExpression(SyntaxKind.NullLiteralExpression))) is StatementSyntax dispatch)
                    statements.Add(dispatch);
            }

            // Aliased by-ref arguments would each get their own storage in the pipeline.
            statements.AddRange(ForwardingEmitter.AliasGuard(signature));

            statements.Add(Var(method, ParenthesizedExpression(AssignmentExpression(
                SyntaxKind.CoalesceAssignmentExpression,
                IdentifierName(methodField),
                Call(Dot(IdentifierName("MethodInvocation"), "WithContract"),
                    Argument(Call(Dot(IdentifierName("MethodBase"), "GetCurrentMethod"))),
                    Argument(TypeOfExpression(delegateType)))))));

            foreach (var parameter in parameters.Where(parameter => parameter.RefKind == RefKind.Out))
            {
                statements.Add(Assign(
                    Name(parameter),
                    LiteralExpression(SyntaxKind.DefaultLiteralExpression)));
            }

            // A ref struct or pointer goes through the pipeline in a holder, as in CSharpRewrite.
            // A ref struct holder points at a slot of this call, and is invalidated when it ends.
            var invalidate = new List<StatementSyntax>();
            for (var index = 0; index < parameters.Length; index++)
            {
                var holder = MemberScaffold.Holder(parameters[index].Type);
                if (holder == null)
                    continue;

                statements.Add(Var(HolderName(prefix, index), CSharpRewrite.CreateHolder(signature[index])));
                if (holder == Annotations.StructRef)
                    invalidate.Add(Invalidate(HolderName(prefix, index), CSharpRewrite.RefSlot(signature[index])));
            }

            // The implementation stores a returned ref struct in a slot of this call.
            var slot = prefix + "slot";
            if (returned == Annotations.StructRef)
            {
                var slotRef = Argument(IdentifierName(slot)).WithRefKindKeyword(Token(SyntaxKind.RefKeyword));
                statements.Add(Typed(MemberScaffold.TypeName(invoke.ReturnType), slot, LiteralExpression(SyntaxKind.DefaultLiteralExpression)));
                statements.Add(Var(slot + "Ref", ObjectCreationExpression(CarriedType(invoke.ReturnType))
                    .WithArgumentList(ArgumentList(SingletonSeparatedList(slotRef)))));
                invalidate.Add(Invalidate(slot + "Ref", slotRef));
            }

            // The invoker runs the implementation on the stunt and the target delegate on any other
            // target, so it goes with the invocation whether the stunt has an implementation or not.
            // It is declared after the return slot, which it captures.
            var invoker = prefix + "invoker";
            var body = new List<StatementSyntax>
            {
                Typed(ParseTypeName("global::Stunts.InvokeHandler"), invoker, ReturnsByRef(invoke)
                    ? ForwardingEmitter.RefReturnLambda(prefix + "target", prefix + "invocation")
                    : ImplementationLambda(invoke, delegateType, method, prefix)),
            };
            if (!writesBack && returned == null)
            {
                body.Add(IfStatement(
                    ImplementationIsNull(),
                    Block(PipelineCall(invoke, hasImplementation: false, method, prefix, invoker)),
                    ElseClause(Block(PipelineCall(invoke, hasImplementation: true, method, prefix, invoker)))));
            }
            else
            {
                var result = prefix + "result";
                body.Add(Var(result, ConditionalExpression(
                    ImplementationIsNull(),
                    PipelineInvoke(invoke, hasImplementation: false, method, prefix, invoker),
                    PipelineInvoke(invoke, hasImplementation: true, method, prefix, invoker))));

                foreach (var parameter in parameters.Where(WritesBack))
                {
                    var holder = MemberScaffold.Holder(parameter.Type);
                    // A ref struct holder points at the caller's own variable.
                    if (holder == Annotations.StructRef)
                        continue;

                    var output = Read(result, "Outputs", parameter);
                    body.Add(Assign(
                        Name(parameter),
                        holder == null ? output : Pointer(parameter.Type, output)));
                }

                if (returned == Annotations.StructRef)
                {
                    body.Add(Assign(IdentifierName(slot), Dot(HeldReturn(result, invoke.ReturnType), "Value")));
                    body.Add(ReturnStatement(IdentifierName(slot)));
                }
                else if (returned == Annotations.PointerRef)
                {
                    body.Add(ReturnStatement(Pointer(invoke.ReturnType, HeldReturn(result, invoke.ReturnType))));
                }
                else if (ReturnsByRef(invoke))
                {
                    // => return ref result.AsRef<T>().Value;
                    body.Add(ReturnStatement(RefValue(Call(
                        Generic(IdentifierName(result), nameof(MethodReturnExtensions.AsRef), MemberScaffold.TypeName(invoke.ReturnType))))));
                }
                else if (!invoke.ReturnsVoid)
                {
                    body.Add(ReturnStatement(CastExpression(
                        MemberScaffold.TypeName(invoke.ReturnType),
                        ReturnValue(result, invoke.ReturnType))));
                }
            }

            if (invalidate.Count == 0)
                statements.AddRange(body);
            else
                statements.Add(TryStatement(Block(body), default, FinallyClause(Block(invalidate))));

            var modifiers = TokenList(Token(SyntaxKind.PublicKeyword));
            if (returned == Annotations.PointerRef ||
                parameters.Any(parameter => MemberScaffold.Holder(parameter.Type) == Annotations.PointerRef))
                modifiers = modifiers.Add(Token(SyntaxKind.UnsafeKeyword));

            return MethodDeclaration(returnType, "Invoke")
                .WithAttributeLists(GeneratedAttribute())
                .WithModifiers(modifiers)
                .WithParameterList(ParameterList(SeparatedList(signature)))
                .WithBody(Block(statements));
        }

        static StatementSyntax PipelineCall(IMethodSymbol invoke, bool hasImplementation, string method, string prefix, string invoker)
        {
            var create = Argument(CreateInvocation(invoke, hasImplementation, method, prefix, invoker));
            var pipeline = Dot(ThisExpression(), "pipeline");
            if (invoke.ReturnsVoid)
                return ExpressionStatement(Call(Dot(pipeline, "Execute"), create));

            var type = MemberScaffold.TypeName(invoke.ReturnType);
            // => return ref this.pipeline.ExecuteRef<T>(...).Value;
            return ReturnStatement(ReturnsByRef(invoke)
                ? RefValue(Call(Generic(pipeline, nameof(BehaviorPipelineExtensions.ExecuteRef), type), create))
                : Call(Generic(pipeline, "Execute", type), create));
        }

        static ExpressionSyntax PipelineInvoke(IMethodSymbol invoke, bool hasImplementation, string method, string prefix, string invoker)
            => Call(
                Dot(Dot(ThisExpression(), "pipeline"), "Invoke"),
                Argument(CreateInvocation(invoke, hasImplementation, method, prefix, invoker)),
                Argument(LiteralExpression(SyntaxKind.TrueLiteralExpression)));

        // Without an implementation, the invocation says so through the constructor that takes
        // hasImplementation, which the Create overloads do not have, as in CSharpRewrite.
        static ExpressionSyntax CreateInvocation(IMethodSymbol invoke, bool hasImplementation, string method, string prefix, string invoker)
        {
            var arguments = new List<ArgumentSyntax>
            {
                Argument(ThisExpression()),
                Argument(IdentifierName(method)),
                Argument(IdentifierName(invoker)),
            };

            var values = invoke.Parameters.Select((parameter, index) => Value(parameter, index, prefix)).ToArray();
            if (!hasImplementation)
            {
                // => new ArgumentCollection(), ArgumentCollection.Create(method.GetParameters(), ...),
                // or new ArgumentCollection(method.GetParameters()) { ... } past 16 arguments.
                arguments.Add(Argument(values.Length switch
                {
                    0 => ObjectCreationExpression(IdentifierName("ArgumentCollection")).WithArgumentList(ArgumentList()),
                    > 16 => ArgumentValues(invoke, method, values),
                    _ => Call(Dot(IdentifierName("ArgumentCollection"), "Create"),
                        new[] { Argument(Call(Dot(IdentifierName(method), "GetParameters"))) }
                            .Concat(values.Select(value => Argument(value))).ToArray()),
                }));
                arguments.Add(Argument(LiteralExpression(SyntaxKind.FalseLiteralExpression)));
                return ObjectCreationExpression(IdentifierName("MethodInvocation"))
                    .WithArgumentList(ArgumentList(SeparatedList(arguments)));
            }

            // MethodInvocation.Create has no overload past 16 arguments, as in CSharpRewrite.
            if (values.Length > 16)
            {
                arguments.Add(Argument(ArgumentValues(invoke, method, values)));
                return ObjectCreationExpression(IdentifierName("MethodInvocation"))
                    .WithArgumentList(ArgumentList(SeparatedList(arguments)));
            }

            arguments.AddRange(values.Select(value => Argument(value)));
            return Call(Dot(IdentifierName("MethodInvocation"), "Create"), arguments.ToArray());
        }

        // What the invocation carries for a parameter: its holder, or its value. A dynamic value
        // goes as object, or the call that receives it would be dynamically dispatched (CS1973).
        static ExpressionSyntax Value(IParameterSymbol parameter, int index, string prefix)
        {
            if (MemberScaffold.Holder(parameter.Type) != null)
                return IdentifierName(HolderName(prefix, index));

            return parameter.Type.TypeKind == TypeKind.Dynamic
                ? CastExpression(PredefinedType(Token(SyntaxKind.ObjectKeyword)), Name(parameter))
                : Name(parameter);
        }

        // Runs the member on the invocation target: the implementation on the stunt itself, which
        // throws when there is none, and the target delegate on any other target.
        // The arguments come from the invocation, where a behavior may have changed them.
        static LambdaExpressionSyntax ImplementationLambda(IMethodSymbol invoke, TypeSyntax delegateType, string method, string prefix)
        {
            var target = prefix + "target";
            var invocation = prefix + "invocation";
            var callee = prefix + "callee";

            // => var callee = object.ReferenceEquals(target, this)
            //        ? (this.implementation ?? throw new NotImplementedException()) : (TDelegate)target;
            var statements = new List<StatementSyntax>
            {
                Var(callee, ConditionalExpression(
                    ForwardingEmitter.IsStuntTarget(target),
                    ParenthesizedExpression(BinaryExpression(
                        SyntaxKind.CoalesceExpression,
                        Dot(ThisExpression(), "implementation"),
                        ThrowExpression(ObjectCreationExpression(ParseTypeName("global::System.NotImplementedException"))
                            .WithArgumentList(ArgumentList())))),
                    CastExpression(delegateType, IdentifierName(target)))),
            };
            var arguments = new List<ArgumentSyntax>();
            var copyBack = new List<StatementSyntax>();
            var writesBack = invoke.Parameters.Any(WritesBack);
            for (var index = 0; index < invoke.Parameters.Length; index++)
            {
                var parameter = invoke.Parameters[index];
                var local = prefix + "p" + index;
                statements.Add(Typed(CarriedType(parameter.Type), local, Read(invocation, "Arguments", parameter)));

                var holder = MemberScaffold.Holder(parameter.Type);
                ExpressionSyntax value = IdentifierName(local);
                if (holder == Annotations.StructRef)
                {
                    value = Dot(value, "Value");
                }
                else if (holder == Annotations.PointerRef)
                {
                    value = Pointer(parameter.Type, value);
                    if (parameter.RefKind != RefKind.None)
                    {
                        // A pointer passed by reference needs a variable of its own.
                        var pointer = prefix + "v" + index;
                        statements.Add(Typed(MemberScaffold.TypeName(parameter.Type), pointer, value));
                        if (WritesBack(parameter))
                            copyBack.Add(Assign(Dot(IdentifierName(local), "Value"), VoidPointer(IdentifierName(pointer))));
                        value = IdentifierName(pointer);
                    }
                }

                var argument = Argument(value);
                var keyword = RefKeyword(parameter.RefKind);
                if (keyword != null)
                    argument = argument.WithRefKindKeyword(keyword.Value);
                arguments.Add(argument);
            }

            var returned = MemberScaffold.Holder(invoke.ReturnType);
            ExpressionSyntax call = Call(IdentifierName(callee), arguments.ToArray());
            // CreateValueReturn is an extension: a dynamic result cannot select it (CS1973).
            if (invoke.ReturnType.TypeKind == TypeKind.Dynamic)
                call = CastExpression(PredefinedType(Token(SyntaxKind.ObjectKeyword)), call);

            if (invoke.ReturnsVoid)
            {
                statements.Add(ExpressionStatement(call));
            }
            else if (returned == Annotations.StructRef)
            {
                statements.Add(Assign(Dot(IdentifierName(prefix + "slotRef"), "Value"), call));
                call = IdentifierName(prefix + "slotRef");
            }
            else
            {
                if (returned == Annotations.PointerRef)
                    call = ObjectCreationExpression(IdentifierName("PointerRef"))
                        .WithArgumentList(ArgumentList(SingletonSeparatedList(Argument(VoidPointer(call)))));
                if (writesBack)
                {
                    statements.Add(Var(prefix + "returned", call));
                    call = IdentifierName(prefix + "returned");
                }
            }

            statements.AddRange(copyBack);

            if (invoke.ReturnsVoid && !writesBack)
            {
                statements.Add(ReturnStatement(Call(Dot(IdentifierName(invocation), "CreateReturn"))));
            }
            else if (!writesBack)
            {
                statements.Add(ReturnStatement(Call(
                    Dot(IdentifierName(invocation), "CreateValueReturn"),
                    Argument(call),
                    Argument(Dot(IdentifierName(invocation), "Arguments")))));
            }
            else
            {
                var value = invoke.ReturnsVoid
                    ? LiteralExpression(SyntaxKind.NullLiteralExpression)
                    : call;
                statements.Add(ReturnStatement(Call(
                    Dot(IdentifierName(invocation), "CreateValueReturn"),
                    Argument(value),
                    Argument(ArgumentValues(invoke, method, invoke.Parameters.Select((_, index) => IdentifierName(prefix + "p" + index)).ToArray())))));
            }

            return ParenthesizedLambdaExpression()
                .WithParameterList(ParameterList(SeparatedList(new[]
                {
                    Parameter(Identifier(target)),
                    Parameter(Identifier(invocation)),
                })))
                .WithBody(Block(statements));
        }

        // => new ArgumentCollection(method.GetParameters()) { { "name", value }, ... }
        static ExpressionSyntax ArgumentValues(IMethodSymbol invoke, string method, IReadOnlyList<ExpressionSyntax> values)
        {
            var elements = new List<ExpressionSyntax>();
            for (var index = 0; index < invoke.Parameters.Length; index++)
            {
                elements.Add(InitializerExpression(
                    SyntaxKind.ComplexElementInitializerExpression,
                    SeparatedList<ExpressionSyntax>(new ExpressionSyntax[]
                    {
                        LiteralExpression(SyntaxKind.StringLiteralExpression, Literal(invoke.Parameters[index].Name)),
                        values[index],
                    })));
            }

            return ObjectCreationExpression(IdentifierName("ArgumentCollection"))
                .WithArgumentList(ArgumentList(SingletonSeparatedList(Argument(
                    Call(Dot(IdentifierName(method), "GetParameters"))))))
                .WithInitializer(InitializerExpression(
                    SyntaxKind.CollectionInitializerExpression,
                    SeparatedList(elements)));
        }

        // Reads what the pipeline carries for a parameter (see ForwardingEmitter.ReadValue).
        static ExpressionSyntax Read(string target, string arguments, IParameterSymbol parameter)
            => ForwardingEmitter.ReadValue(Dot(IdentifierName(target), arguments), CarriedType(parameter.Type), parameter.Name);

        // => result.GetReturnValue(typeof(T))
        static ExpressionSyntax ReturnValue(string result, ITypeSymbol type)
            => Call(
                Dot(IdentifierName(result), nameof(MethodReturnExtensions.GetReturnValue)),
                Argument(TypeOfExpression(ValueType(type))));

        // => ((Holder)result.GetReturnValue(typeof(T))!)
        static ExpressionSyntax HeldReturn(string result, ITypeSymbol type)
            => ParenthesizedExpression(CastExpression(
                CarriedType(type),
                PostfixUnaryExpression(SyntaxKind.SuppressNullableWarningExpression, ReturnValue(result, type))));

        // => (T*)holder.Value
        static ExpressionSyntax Pointer(ITypeSymbol type, ExpressionSyntax holder)
            => CastExpression(MemberScaffold.TypeName(type), Dot(holder, "Value"));

        // => (void*)pointer
        static ExpressionSyntax VoidPointer(ExpressionSyntax pointer)
            => CastExpression(PointerType(PredefinedType(Token(SyntaxKind.VoidKeyword))), pointer);

        // => holder.Invalidate(ref slot);
        static StatementSyntax Invalidate(string holder, ArgumentSyntax slot)
            => ExpressionStatement(Call(Dot(IdentifierName(holder), "Invalidate"), slot));

        static string HolderName(string prefix, int index) => prefix + "h" + index;

        // A parameter of Invoke, escaped when its name is a keyword (@class).
        static IdentifierNameSyntax Name(IParameterSymbol parameter)
            => IdentifierName(MemberScaffold.IdentifierToken(parameter.Name));

        // The type the pipeline carries a value as: the holder of a ref struct or pointer.
        static TypeSyntax CarriedType(ITypeSymbol type)
            => MemberScaffold.Holder(type) == null
                ? ValueType(type)
                : CSharpRewrite.HolderType(MemberScaffold.TypeName(type));

        // A nullable value type stays as declared: a local of the underlying type cannot hold null,
        // or go to a ref or out parameter. A nullable reference type loses its annotation. A dynamic
        // value is carried as object, which converts by identity and passes to a dynamic parameter
        // (by reference too) without dispatching the call dynamically.
        static TypeSyntax ValueType(ITypeSymbol type)
            => type.TypeKind == TypeKind.Dynamic
                ? PredefinedType(Token(SyntaxKind.ObjectKeyword))
                : MemberScaffold.TypeName(IsNullableValue(type) ? type : type.WithNullableAnnotation(NullableAnnotation.None));

        static bool IsNullableValue(ITypeSymbol type)
            => type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;

        static bool ReturnsByRef(IMethodSymbol invoke)
            => invoke.ReturnsByRef || invoke.ReturnsByRefReadonly;

        static bool WritesBack(IParameterSymbol parameter)
            => parameter.RefKind is RefKind.Ref or RefKind.Out;

        static SyntaxToken? RefKeyword(RefKind kind) => kind switch
        {
            RefKind.Ref => Token(SyntaxKind.RefKeyword),
            RefKind.Out => Token(SyntaxKind.OutKeyword),
            RefKind.In => Token(SyntaxKind.InKeyword),
            RefKind.RefReadOnlyParameter => Token(SyntaxKind.InKeyword),
            _ => null,
        };

        static ExpressionSyntax ImplementationIsNull()
            => BinaryExpression(
                SyntaxKind.EqualsExpression,
                Dot(ThisExpression(), "implementation"),
                LiteralExpression(SyntaxKind.NullLiteralExpression));

        static SyntaxList<AttributeListSyntax> GeneratedAttribute()
            => SingletonList(AttributeList(SingletonSeparatedList(Attribute(IdentifierName("CompilerGenerated")))));

        static MemberAccessExpressionSyntax Dot(ExpressionSyntax expression, string name)
            => MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, expression, IdentifierName(name));

        // => expression.name<type>
        static MemberAccessExpressionSyntax Generic(ExpressionSyntax expression, string name, TypeSyntax type)
            => MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                expression,
                GenericName(name).WithTypeArgumentList(TypeArgumentList(SingletonSeparatedList(type))));

        // => ref holder.Value
        static ExpressionSyntax RefValue(ExpressionSyntax holder)
            => RefExpression(Dot(holder, "Value"));

        static InvocationExpressionSyntax Call(ExpressionSyntax expression, params ArgumentSyntax[] arguments)
            => InvocationExpression(expression, ArgumentList(SeparatedList(arguments)));

        static StatementSyntax Assign(ExpressionSyntax left, ExpressionSyntax right)
            => ExpressionStatement(AssignmentExpression(SyntaxKind.SimpleAssignmentExpression, left, right));

        static LocalDeclarationStatementSyntax Var(string name, ExpressionSyntax initializer)
            => LocalDeclarationStatement(
                VariableDeclaration(IdentifierName("var"))
                    .WithVariables(SingletonSeparatedList(
                        VariableDeclarator(Identifier(name)).WithInitializer(EqualsValueClause(initializer)))));

        static LocalDeclarationStatementSyntax Typed(TypeSyntax type, string name, ExpressionSyntax initializer)
            => LocalDeclarationStatement(
                VariableDeclaration(type)
                    .WithVariables(SingletonSeparatedList(
                        VariableDeclarator(Identifier(name)).WithInitializer(EqualsValueClause(initializer)))));
    }
}
