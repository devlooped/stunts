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
        internal static IEnumerable<MemberDeclarationSyntax> Members(TypeDeclarationSyntax declaration, SemanticModel model)
        {
            var field = declaration.Members.OfType<FieldDeclarationSyntax>()
                .FirstOrDefault(candidate => candidate.Declaration.Variables.Any(variable => variable.Identifier.ValueText == "implementation"));
            if (field == null)
                yield break;

            if (model.GetTypeInfo(field.Declaration.Type).Type is not INamedTypeSymbol delegateType ||
                delegateType.TypeKind != TypeKind.Delegate ||
                delegateType.DelegateInvokeMethod is not IMethodSymbol invoke)
                yield break;

            yield return ImplementationConstructor(declaration.Identifier.ValueText, field.Declaration.Type);
            yield return InvokeMethod(invoke, model.Compilation.Assembly, LocalPrefix(invoke));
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

        static MethodDeclarationSyntax InvokeMethod(IMethodSymbol invoke, IAssemblySymbol assembly, string prefix)
        {
            var parameters = invoke.Parameters;
            var signature = parameters.Select(parameter => MemberScaffold.Parameter(parameter, assembly)).ToArray();
            var returned = MemberScaffold.Holder(invoke.ReturnType);
            var writesBack = parameters.Any(WritesBack);
            var method = prefix + "method";
            var statements = new List<StatementSyntax>
            {
                Var(method, Call(Dot(IdentifierName("MethodBase"), "GetCurrentMethod"))),
            };

            foreach (var parameter in parameters.Where(parameter => parameter.RefKind == RefKind.Out))
            {
                statements.Add(Assign(
                    IdentifierName(parameter.Name),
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

            var body = new List<StatementSyntax>();
            if (!writesBack && returned == null)
            {
                body.Add(IfStatement(
                    ImplementationIsNull(),
                    Block(PipelineCall(invoke, withImplementation: false, method, prefix)),
                    ElseClause(Block(PipelineCall(invoke, withImplementation: true, method, prefix)))));
            }
            else
            {
                var result = prefix + "result";
                body.Add(Var(result, ConditionalExpression(
                    ImplementationIsNull(),
                    PipelineInvoke(invoke, withImplementation: false, method, prefix),
                    PipelineInvoke(invoke, withImplementation: true, method, prefix))));

                foreach (var parameter in parameters.Where(WritesBack))
                {
                    var holder = MemberScaffold.Holder(parameter.Type);
                    // A ref struct holder points at the caller's own variable.
                    if (holder == Annotations.StructRef)
                        continue;

                    var output = Read(result, "Outputs", parameter);
                    body.Add(Assign(
                        IdentifierName(parameter.Name),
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

            var returnType = invoke.ReturnsVoid
                ? (TypeSyntax)PredefinedType(Token(SyntaxKind.VoidKeyword))
                : MemberScaffold.TypeName(invoke.ReturnType);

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

        static StatementSyntax PipelineCall(IMethodSymbol invoke, bool withImplementation, string method, string prefix)
        {
            var create = CreateInvocation(invoke, withImplementation, method, prefix);
            ExpressionSyntax execute = invoke.ReturnsVoid
                ? Call(Dot(Dot(ThisExpression(), "pipeline"), "Execute"), Argument(create))
                : Call(
                    MemberAccessExpression(
                        SyntaxKind.SimpleMemberAccessExpression,
                        Dot(ThisExpression(), "pipeline"),
                        GenericName("Execute").WithTypeArgumentList(TypeArgumentList(SingletonSeparatedList(MemberScaffold.TypeName(invoke.ReturnType))))),
                    Argument(create));

            return invoke.ReturnsVoid ? ExpressionStatement(execute) : ReturnStatement(execute);
        }

        static ExpressionSyntax PipelineInvoke(IMethodSymbol invoke, bool withImplementation, string method, string prefix)
            => Call(
                Dot(Dot(ThisExpression(), "pipeline"), "Invoke"),
                Argument(CreateInvocation(invoke, withImplementation, method, prefix)),
                Argument(LiteralExpression(SyntaxKind.TrueLiteralExpression)));

        static InvocationExpressionSyntax CreateInvocation(IMethodSymbol invoke, bool withImplementation, string method, string prefix)
        {
            var arguments = new List<ArgumentSyntax>
            {
                Argument(ThisExpression()),
                Argument(IdentifierName(method)),
            };
            if (withImplementation)
                arguments.Add(Argument(ImplementationLambda(invoke, method, prefix)));
            arguments.AddRange(invoke.Parameters.Select((parameter, index) => Argument(IdentifierName(
                MemberScaffold.Holder(parameter.Type) == null ? parameter.Name : HolderName(prefix, index)))));
            return Call(Dot(IdentifierName("MethodInvocation"), "Create"), arguments.ToArray());
        }

        static LambdaExpressionSyntax ImplementationLambda(IMethodSymbol invoke, string method, string prefix)
        {
            var statements = new List<StatementSyntax>();
            var arguments = new List<ArgumentSyntax>();
            var copyBack = new List<StatementSyntax>();
            var writesBack = invoke.Parameters.Any(WritesBack);
            for (var index = 0; index < invoke.Parameters.Length; index++)
            {
                var parameter = invoke.Parameters[index];
                var local = prefix + "p" + index;
                statements.Add(Typed(CarriedType(parameter.Type), local, Read("invocation", "Arguments", parameter)));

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
            ExpressionSyntax call = Call(Dot(ThisExpression(), "implementation"), arguments.ToArray());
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
                    statements.Add(Typed(CarriedType(invoke.ReturnType), prefix + "returned", call));
                    call = IdentifierName(prefix + "returned");
                }
            }

            statements.AddRange(copyBack);

            if (invoke.ReturnsVoid && !writesBack)
            {
                statements.Add(ReturnStatement(Call(Dot(IdentifierName("invocation"), "CreateReturn"))));
            }
            else if (!writesBack)
            {
                statements.Add(ReturnStatement(Call(
                    Dot(IdentifierName("invocation"), "CreateValueReturn"),
                    Argument(call),
                    Argument(Dot(IdentifierName("invocation"), "Arguments")))));
            }
            else
            {
                var value = invoke.ReturnsVoid
                    ? LiteralExpression(SyntaxKind.NullLiteralExpression)
                    : call;
                statements.Add(ReturnStatement(Call(
                    Dot(IdentifierName("invocation"), "CreateValueReturn"),
                    Argument(value),
                    Argument(UpdatedArguments(invoke, method, prefix)))));
            }

            return ParenthesizedLambdaExpression()
                .WithParameterList(ParameterList(SeparatedList(new[]
                {
                    Parameter(Identifier("target")),
                    Parameter(Identifier("invocation")),
                })))
                .WithBody(Block(statements));
        }

        static ExpressionSyntax UpdatedArguments(IMethodSymbol invoke, string method, string prefix)
        {
            var elements = new List<ExpressionSyntax>();
            for (var index = 0; index < invoke.Parameters.Length; index++)
            {
                elements.Add(InitializerExpression(
                    SyntaxKind.ComplexElementInitializerExpression,
                    SeparatedList<ExpressionSyntax>(new ExpressionSyntax[]
                    {
                        LiteralExpression(SyntaxKind.StringLiteralExpression, Literal(invoke.Parameters[index].Name)),
                        IdentifierName(prefix + "p" + index),
                    })));
            }

            return ObjectCreationExpression(IdentifierName("ArgumentCollection"))
                .WithArgumentList(ArgumentList(SingletonSeparatedList(Argument(
                    Call(Dot(IdentifierName(method), "GetParameters"))))))
                .WithInitializer(InitializerExpression(
                    SyntaxKind.CollectionInitializerExpression,
                    SeparatedList(elements)));
        }

        // Reads what the pipeline carries for a parameter.
        static ExpressionSyntax Read(string target, string arguments, IParameterSymbol parameter)
            => Call(
                MemberAccessExpression(
                    SyntaxKind.SimpleMemberAccessExpression,
                    Dot(IdentifierName(target), arguments),
                    GenericName(IsNullableValue(parameter.Type) ? "GetNullable" : "Get")
                        .WithTypeArgumentList(TypeArgumentList(SingletonSeparatedList(CarriedType(parameter.Type))))),
                Argument(LiteralExpression(SyntaxKind.StringLiteralExpression, Literal(parameter.Name))));

        // => result.GetReturnValue(typeof(T))
        static ExpressionSyntax ReturnValue(string result, ITypeSymbol type)
            => Call(
                Dot(IdentifierName(result), nameof(MethodReturnExtensions.GetReturnValue)),
                Argument(TypeOfExpression(MemberScaffold.TypeName(type))));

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

        // The type the pipeline carries a value as: the holder of a ref struct or pointer.
        static TypeSyntax CarriedType(ITypeSymbol type)
            => MemberScaffold.Holder(type) == null
                ? ValueType(type)
                : CSharpRewrite.HolderType(MemberScaffold.TypeName(type));

        static TypeSyntax ValueType(ITypeSymbol type)
        {
            if (type is INamedTypeSymbol named && IsNullableValue(type))
                return MemberScaffold.TypeName(named.TypeArguments[0]);
            return MemberScaffold.TypeName(type.WithNullableAnnotation(NullableAnnotation.None));
        }

        static bool IsNullableValue(ITypeSymbol type)
            => type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;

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
