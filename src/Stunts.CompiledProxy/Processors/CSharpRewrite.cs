using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;
using static Stunts.SyntaxFactoryGenerator;

namespace Stunts.Processors
{
    /// <summary>
    /// Rewrites all members so they are implemented through
    /// the <see cref="BehaviorPipeline"/> field added to the
    /// class by the <see cref="CSharpStunt"/>.
    /// </summary>
    public class CSharpRewrite : ISyntaxProcessor
    {
        /// <summary>
        /// Runs in the third phase of codegen, <see cref="ProcessorPhase.Rewrite"/>.
        /// </summary>
        public ProcessorPhase Phase => ProcessorPhase.Rewrite;

        /// <summary>
        /// Rewrites all members in the document.
        /// </summary>
        public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context)
        {
            var virtualEvents = new HashSet<string>();
            var events = new EventVisitor();
            events.Visit(syntax);
            if (events.Types.Count != 0)
            {
                var semantic = context.Compilation.GetSemanticModel(syntax.SyntaxTree);

                foreach (var symbol in events.Types.Select(type => semantic
                    .GetDeclaredSymbol(type, context.CancellationToken)).OfType<INamedTypeSymbol>())
                {
                    var baseType = symbol.BaseType;
                    while (baseType != null)
                    {
                        foreach (var e in baseType.GetMembers().OfType<IEventSymbol>().Where(e => e.IsVirtual && !e.IsAbstract))
                            virtualEvents.Add(e.Name);

                        baseType = baseType.BaseType;
                    }
                }
            }

            return new CSharpRewriteVisitor(virtualEvents).Visit(syntax);
        }

        // The holder that carries a ref struct or pointer parameter through the pipeline.
        internal static ExpressionSyntax CreateHolder(ParameterSyntax parameter)
            => HolderEmitter.CreateHolder(parameter);

        // The slot of a ref struct parameter, which its holder points at.
        internal static ArgumentSyntax RefSlot(ParameterSyntax parameter)
            => HolderEmitter.RefSlot(parameter);

        internal static TypeSyntax HolderType(TypeSyntax type)
            => HolderEmitter.HolderType(type);

        class EventVisitor : CSharpSyntaxWalker
        {
            public List<TypeDeclarationSyntax> Types { get; } = new();

            public override void VisitClassDeclaration(ClassDeclarationSyntax node)
            {
                base.VisitClassDeclaration(node);
                if (node.Members.Any(member => member is EventDeclarationSyntax or EventFieldDeclarationSyntax))
                    Types.Add(node);
            }

            public override void VisitRecordDeclaration(RecordDeclarationSyntax node)
            {
                base.VisitRecordDeclaration(node);
                if (node.Members.Any(member => member is EventDeclarationSyntax or EventFieldDeclarationSyntax))
                    Types.Add(node);
            }
        }

        class CSharpRewriteVisitor : CSharpSyntaxRewriter
        {
            readonly HashSet<string> virtualEvents;
            readonly Stack<List<MemberDeclarationSyntax>> methodFields = new();
            string? contractType;
            string targetName = "_target";
            string invocationName = "_invocation";
            static ExpressionSyntax Pipeline => SyntaxFactory.MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression, ThisExpression(), IdentifierName("pipeline"));

            void BeginMember(MemberDeclarationSyntax member, IEnumerable<ParameterSyntax> parameters)
            {
                contractType = Contract(member);
                var prefix = LocalPrefix(parameters);
                targetName = prefix + prefix + "target";
                invocationName = prefix + prefix + "invocation";
            }

            // A property override can inherit one of its accessors from the class that declares it.
            void BeginAccessor(AccessorDeclarationSyntax? accessor)
            {
                if (accessor != null && Contract(accessor) is string contract)
                    contractType = contract;
            }

            static string? Contract(SyntaxNode node) => node.GetAnnotations(Annotations.ContractKind).FirstOrDefault()?.Data;

            static string LocalPrefix(IEnumerable<ParameterSyntax> parameters)
            {
                var prefix = "_";
                while (parameters.Any(parameter => parameter.Identifier.ValueText.StartsWith(prefix, StringComparison.Ordinal)))
                    prefix += "_";
                return prefix;
            }

            public CSharpRewriteVisitor(HashSet<string> virtualEvents) => this.virtualEvents = virtualEvents;

            public override SyntaxNode? VisitClassDeclaration(ClassDeclarationSyntax node)
            {
                methodFields.Push(new List<MemberDeclarationSyntax>());
                try
                {
                    var visited = (ClassDeclarationSyntax?)base.VisitClassDeclaration(PromoteEventFields(node));
                    if (visited == null)
                        return null;
                    var fields = methodFields.Peek();
                    return fields.Count == 0 ? visited : visited.AddMembers(fields.ToArray());
                }
                finally
                {
                    methodFields.Pop();
                }
            }

            public override SyntaxNode? VisitRecordDeclaration(RecordDeclarationSyntax node)
            {
                methodFields.Push(new List<MemberDeclarationSyntax>());
                try
                {
                    var visited = (RecordDeclarationSyntax?)base.VisitRecordDeclaration(PromoteEventFields(node));
                    if (visited == null)
                        return null;
                    var fields = methodFields.Peek();
                    return fields.Count == 0 ? visited : visited.AddMembers(fields.ToArray());
                }
                finally
                {
                    methodFields.Pop();
                }
            }

            static TDeclaration PromoteEventFields<TDeclaration>(TDeclaration node)
                where TDeclaration : TypeDeclarationSyntax
            {
                // Turn event fields into event declarations.
                var events = node.ChildNodes().OfType<EventFieldDeclarationSyntax>().ToArray();
                if (events.Length == 0)
                    return node;

                node = node.RemoveNodes(events, SyntaxRemoveOptions.KeepNoTrivia)!;

                return (TDeclaration)node.AddMembers(events
                    .SelectMany(x => x.Declaration.Variables.Select(variable =>
                        x.CopyAnnotationsTo(EventDeclaration(x.Declaration.Type, variable.Identifier))
                            .WithAttributeLists(x.AttributeLists)
                            .WithModifiers(x.Modifiers)))
                    .ToArray());
            }

            public override SyntaxNode? VisitConstructorDeclaration(ConstructorDeclarationSyntax node)
            {
                if (node.AttributeLists.HasAttribute("CompilerGenerated"))
                    return base.VisitConstructorDeclaration(node);

                BeginMember(node, node.ParameterList.Parameters);
                if (node.Body != null)
                    node = node.RemoveNodes(new SyntaxNode[] { node.Body }, SyntaxRemoveOptions.KeepNoTrivia)!;

                var target = LambdaExpression(
                        new[]
                        {
                            Parameter(targetName),
                            Parameter(invocationName)
                        },
                        InvocationExpression(
                            invocationName,
                            "CreateReturn"));

                var method = MethodDeclaration(PredefinedType(Token(SyntaxKind.VoidKeyword)), node.Identifier)
                    .WithParameterList(node.ParameterList);
                if (HolderEmitter.NeedsHold(method))
                {
                    var held = Hold(method, null, LocalPrefix(node.ParameterList.Parameters), target, initializeOutputs: false);
                    node = node.WithBody(held.Body).WithExpressionBody(null).WithSemicolonToken(default);
                    if (held.Modifiers.Any(SyntaxKind.UnsafeKeyword) && !node.Modifiers.Any(SyntaxKind.UnsafeKeyword))
                        node = node.AddModifiers(Token(SyntaxKind.UnsafeKeyword));
                    return base.VisitConstructorDeclaration(node);
                }

                var create = CreateMethodInvocation(node.ParameterList.Parameters, target);

                var body = InvocationExpression(
                    Pipeline,
                    nameof(BehaviorPipelineExtensions.Execute),
                    Argument(create));

                node = node.WithExpressionBody(ArrowExpressionClause(body))
                        .WithSemicolon();
                if (node.ParameterList.Parameters.Any(parameter => parameter.HasAnnotation(Annotations.PointerRef)) &&
                    !node.Modifiers.Any(SyntaxKind.UnsafeKeyword))
                    node = node.AddModifiers(Token(SyntaxKind.UnsafeKeyword));

                return base.VisitConstructorDeclaration(node);
            }

            public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax method)
            {
                if (method.AttributeLists.HasAttribute("CompilerGenerated"))
                    return base.VisitMethodDeclaration(method);

                BeginMember(method, method.ParameterList.Parameters);
                var baseCall = GetBaseInvocation(method);
                var prefix = LocalPrefix(method.ParameterList.Parameters);
                // Runs natively when the pipeline only targets an instance, then rejects aliased
                // by-ref arguments the pipeline would split, before any output is initialized.
                var preamble = Preamble(method, baseCall, prefix);
                // The base or default implementation gets the arguments the pipeline carries,
                // which a behavior may have changed.
                if (baseCall != null)
                    baseCall = ForwardingEmitter.ReadArguments(baseCall, method.ParameterList.Parameters, invocationName);

                if (HolderEmitter.NeedsHold(method))
                {
                    var original = method;
                    method = Hold(method, baseCall, prefix,
                        forwardType: ForwardingEmitter.ForwardType(method),
                        inaccessible: ForwardingEmitter.Inaccessible(method.Modifiers),
                        synthesize: type => HolderEmitter.RewriteCall(
                            (InvocationExpressionSyntax)ForwardingEmitter.SynthesizeMethod(original, type, targetName, invocationName, prefix),
                            original.ParameterList.Parameters, prefix, invocationName));
                    if (preamble.Count != 0)
                        method = method.WithBody(method.Body!.WithStatements(method.Body.Statements.InsertRange(0, preamble)));
                    return base.VisitMethodDeclaration(method);
                }

                if (method.ParameterList.Parameters.Any(x => x.IsRefOut()))
                {
                    var body = Block(preamble.Append(
                        // var method = MethodBase.GetCurrentMethod();
                        LocalDeclarationStatement(
                            VariableDeclaration(
                                prefix + prefix + "method",
                                CurrentMethod(method.TypeParameterList)))));

                    body = body.AddStatements(
                        // outParam = default;
                        method.ParameterList.Parameters
                            .Where(x => x.IsOut())
                            .Select(x => ExpressionStatement(
                                AssignmentExpression(
                                    x.Identifier,
                                    DefaultLiteralExpression)))
                            .ToArray());

                    var args = RefOutArguments(method, baseCall, prefix);

                    body = body.AddStatements(
                        // var _result = pipeline.Invoke(...)
                        LocalDeclarationStatement(
                            VariableDeclaration(
                                prefix + prefix + "result",
                                InvocationExpression(Pipeline, "Invoke", args))));

                    body = body.AddStatements(
                        // x = _result.Outputs.GetNullable<int>("x")!;
                        method.ParameterList.Parameters.Where(prm => prm.IsRefOut() && !prm.Modifiers.Any(SyntaxKind.ReadOnlyKeyword)).Select(x => ExpressionStatement(
                            AssignmentExpression(
                                x.Identifier,
                                ForwardingEmitter.ReadValue(
                                    MemberAccessExpression(prefix + prefix + "result", nameof(IMethodReturn.Outputs)),
                                    x.Type!, x.Identifier.ValueText))))
                        .ToArray());

                    if (method.ReturnType.IsKind(SyntaxKind.RefType))
                    {
                        method = method
                            .WithExpressionBody(null)
                            .WithSemicolonToken(default)
                            .WithBody(body.AddStatements(
                                // return ref _result.AsRef<T>().Value;
                                ReturnStatement(
                                    RefExpression(
                                        MemberAccessExpression(
                                            InvocationExpression(
                                                prefix + prefix + "result",
                                                GenericName("AsRef", ((RefTypeSyntax)method.ReturnType).Type)),
                                            "Value")))));
                    }
                    else if (!method.ReturnType.IsVoid())
                    {
                        method = method
                            .WithExpressionBody(null)
                            .WithSemicolonToken(default)
                            .WithBody(body.AddStatements(
                                // return (T)_result.GetReturnValue(typeof(T));
                                ReturnStatement(
                                    CastExpression(
                                        method.ReturnType,
                                        InvocationExpression(
                                            prefix + prefix + "result",
                                            nameof(MethodReturnExtensions.GetReturnValue),
                                            Argument(TypeOfExpression(method.ReturnType)))))));
                    }
                    else
                    {
                        method = method
                            .WithExpressionBody(null)
                            .WithSemicolonToken(default)
                            .WithBody(body);
                    }
                }
                else
                {
                    var body = Execute(method.ReturnType, method.ParameterList.Parameters, baseCall, method.TypeParameterList,
                        ForwardingEmitter.ForwardedCall(method, baseCall, method.Modifiers, targetName,
                            type => ForwardingEmitter.SynthesizeMethod(method, type, targetName, invocationName, null)));

                    if (method.ReturnType.IsKind(SyntaxKind.RefType))
                        body = RefExpression(
                            MemberAccessExpression(
                                body,
                                "Value"));

                    // Only a ref return gets a preamble here: by-ref parameters take the paths above.
                    method = preamble.Count == 0
                        ? method
                            .WithBody(null)
                            .WithExpressionBody(ArrowExpressionClause(body))
                            .WithSemicolon()
                        : method
                            .WithExpressionBody(null)
                            .WithSemicolonToken(default)
                            .WithBody(Block(preamble.Append(ReturnStatement(body))));
                }

                return base.VisitMethodDeclaration(method);
            }

            // The statements a method runs before it creates the invocation: native dispatch for a
            // by-ref signature, then the alias guard of its by-ref parameters.
            List<StatementSyntax> Preamble(MethodDeclarationSyntax method, InvocationExpressionSyntax? baseCall, string prefix)
            {
                var statements = new List<StatementSyntax>();
                var parameters = method.ParameterList.Parameters;
                if (ForwardingEmitter.NeedsDirectDispatch(method.ReturnType, parameters))
                {
                    var direct = prefix + prefix + "direct";
                    var self = baseCall == null ? null : ForwardingEmitter.NativeCall(baseCall, parameters);
                    var type = ForwardingEmitter.ForwardType(method);
                    ExpressionSyntax? target = type == null ? null : self != null
                        ? ForwardingEmitter.Retarget(self, ForwardingEmitter.CastTarget(type, direct))
                        : ForwardingEmitter.NativeMethod(method, ForwardingEmitter.CastTarget(type, direct));
                    if (ForwardingEmitter.DirectDispatch(method.ReturnType, direct, self, target,
                        ForwardingEmitter.Inaccessible(method.Modifiers)) is StatementSyntax dispatch)
                        statements.Add(dispatch);
                }

                statements.AddRange(ForwardingEmitter.AliasGuard(parameters));
                return statements;
            }

            // A ref getter runs natively when the pipeline only targets an instance, so the caller
            // gets the target's own storage: get { if (TryGetDirectTarget(...)) ...; return ref ...; }
            // A member without a base call is accessed on the target by `access`, given the receiver.
            static AccessorListSyntax RefGetter(BasePropertyDeclarationSyntax member, AccessorDeclarationSyntax? getter, ExpressionSyntax executed,
                ExpressionSyntax? self, Func<ExpressionSyntax, ExpressionSyntax> access, string direct)
            {
                var statements = new List<StatementSyntax>();
                if (RefDispatch(member, getter, self, access, direct) is StatementSyntax dispatch)
                    statements.Add(dispatch);
                statements.Add(ReturnStatement(executed));

                var accessor = AccessorDeclaration(SyntaxKind.GetAccessorDeclaration);
                if (getter != null)
                    accessor = accessor.WithAttributeLists(getter.AttributeLists).WithModifiers(getter.Modifiers);

                return AccessorList(SingletonList(accessor.WithBody(Block(statements))));
            }

            // The native dispatch of a ref getter, or null when there is nothing to run natively.
            static StatementSyntax? RefDispatch(BasePropertyDeclarationSyntax member, AccessorDeclarationSyntax? getter,
                ExpressionSyntax? self, Func<ExpressionSyntax, ExpressionSyntax> access, string direct)
            {
                var forwardType = ForwardingEmitter.ForwardType(member);
                var forwarded = forwardType == null ? null : self != null
                    ? ForwardingEmitter.Retarget(self, ForwardingEmitter.CastTarget(forwardType, direct))
                    : access(ForwardingEmitter.CastTarget(forwardType, direct));
                var modifiers = ForwardingEmitter.EffectiveModifiers(member.Modifiers, getter?.Modifiers ?? default);
                return ForwardingEmitter.DirectDispatch(member.Type, direct, self, forwarded, ForwardingEmitter.Inaccessible(modifiers));
            }

            public override SyntaxNode? VisitPropertyDeclaration(PropertyDeclarationSyntax node)
            {
                if (node.AttributeLists.HasAttribute("CompilerGenerated"))
                    return base.VisitPropertyDeclaration(node);

                BeginMember(node, Array.Empty<ParameterSyntax>());
                var getter = Accessor(node, SyntaxKind.GetAccessorDeclaration);
                var setter = Accessor(node, SyntaxKind.SetAccessorDeclaration, SyntaxKind.InitAccessorDeclaration);
                var canRead = getter != null || node.ExpressionBody != null;

                if (ForwardingEmitter.IsHeld(node))
                {
                    if (!node.Modifiers.Any(SyntaxKind.UnsafeKeyword))
                        node = node.AddModifiers(Token(SyntaxKind.UnsafeKeyword));
                    return node.WithAccessorList(AccessorList(List(node.AccessorList!.Accessors.Select(accessor => HeldAccessor(node, accessor)))));
                }

                var prop = node;
                BeginAccessor(getter);

                if (node.ExpressionBody != null)
                    node = node.RemoveNode(node.ExpressionBody, SyntaxRemoveOptions.KeepNoTrivia)!;

                node = node.WithAccessorList(null);

                // A ref property has only a getter, which may run natively.
                if (canRead && node.Type is RefTypeSyntax)
                {
                    var baseCall = GetBaseCall(prop, SyntaxKind.GetAccessorDeclaration);
                    var executed = Executed(
                        node.Type, Enumerable.Empty<ParameterSyntax>(), baseCall, forwarded: ForwardingEmitter.ForwardedCall(
                            prop, baseCall, ForwardingEmitter.EffectiveModifiers(prop.Modifiers, getter?.Modifiers ?? default), targetName,
                            type => ForwardingEmitter.SynthesizeProperty(prop, type, targetName, null)));
                    node = node
                        .WithSemicolonToken(default)
                        .WithAccessorList(RefGetter(prop, getter, executed, baseCall,
                            receiver => MemberAccessExpression(receiver, IdentifierName(prop.Identifier)), "__direct"));
                    return base.VisitPropertyDeclaration(node);
                }

                // A get-only property becomes an expression body, which cannot carry accessor attributes.
                if (canRead && setter == null && getter?.AttributeLists.Count is not > 0)
                {
                    var baseCall = GetBaseCall(prop, SyntaxKind.GetAccessorDeclaration);
                    node = node
                        .WithExpressionBody(ArrowExpressionClause(Executed(
                            node.Type, Enumerable.Empty<ParameterSyntax>(), baseCall, forwarded: ForwardingEmitter.ForwardedCall(
                                prop, baseCall, ForwardingEmitter.EffectiveModifiers(prop.Modifiers, getter?.Modifiers ?? default), targetName,
                                type => ForwardingEmitter.SynthesizeProperty(prop, type, targetName, null)))))
                        .WithSemicolon();
                }
                else
                {
                    if (getter != null)
                    {
                        var baseCall = GetBaseCall(prop, SyntaxKind.GetAccessorDeclaration);
                        node = node.AddAccessorListAccessors(WithBody(getter, Executed(
                            node.Type, Enumerable.Empty<ParameterSyntax>(), baseCall, forwarded: ForwardingEmitter.ForwardedCall(
                                prop, baseCall, ForwardingEmitter.EffectiveModifiers(prop.Modifiers, getter.Modifiers), targetName,
                                type => ForwardingEmitter.SynthesizeProperty(prop, type, targetName, null)))));
                    }
                    BeginAccessor(setter);
                    if (setter != null && setter.IsKind(SyntaxKind.InitAccessorDeclaration))
                    {
                        node = node.AddAccessorListAccessors(InitAccessor(prop, setter, default,
                            (AssignmentExpressionSyntax?)GetBaseCall(prop, setter.Kind()), "_"));
                    }
                    else if (setter != null)
                    {
                        var baseCall = (AssignmentExpressionSyntax?)GetBaseCall(prop, setter.Kind());
                        // We must use the value in the invocation arguments received from the pipeline for the setter
                        // => base.Prop = invocation.Arguments.Get<T>();
                        if (baseCall != null)
                            baseCall = baseCall.WithRight(ForwardingEmitter.PipelineValue(node.Type, "value", invocationName));

                        node = node.AddAccessorListAccessors(WithBody(setter,
                            // NOTE: we always append the implicit "value" parameter for setters.
                            Execute(null, new[] { Parameter(Identifier("value")).WithType(node.Type) }, baseCall, forwarded: ForwardingEmitter.ForwardedCall(
                                prop, baseCall, ForwardingEmitter.EffectiveModifiers(prop.Modifiers, setter.Modifiers), targetName,
                                type => ForwardingEmitter.SynthesizeProperty(prop, type, targetName, ForwardingEmitter.PipelineValue(node.Type, "value", invocationName))))));
                    }
                }

                return base.VisitPropertyDeclaration(node);
            }

            public override SyntaxNode? VisitIndexerDeclaration(IndexerDeclarationSyntax node)
            {
                if (node.AttributeLists.HasAttribute("CompilerGenerated"))
                    return base.VisitIndexerDeclaration(node);

                BeginMember(node, node.ParameterList.Parameters);
                var trivia = node.GetTrailingTrivia();

                // NOTE: Most of this code could be shared with VisitPropertyDeclaration but the mutating With* 
                // and props like ExpressionBody aren't available in the shared base BasePropertyDeclarationSyntax type :(

                var getter = Accessor(node, SyntaxKind.GetAccessorDeclaration);
                var setter = Accessor(node, SyntaxKind.SetAccessorDeclaration, SyntaxKind.InitAccessorDeclaration);
                var canRead = getter != null || node.ExpressionBody != null;

                if (ForwardingEmitter.IsHeld(node) || node.ParameterList.Parameters.Any(ForwardingEmitter.IsHeld))
                    return node.WithAccessorList(AccessorList(List(node.AccessorList!.Accessors.Select(accessor => HeldAccessor(node, accessor)))));

                var prop = node;
                BeginAccessor(getter);

                if (node.ExpressionBody != null)
                    node = node.RemoveNode(node.ExpressionBody, SyntaxRemoveOptions.KeepNoTrivia)!;

                node = node.WithAccessorList(null);

                // A ref indexer has only a getter, which may run natively.
                if (canRead && node.Type is RefTypeSyntax)
                {
                    var rawCall = (ElementAccessExpressionSyntax?)GetBaseCall(prop, SyntaxKind.GetAccessorDeclaration);
                    var baseCall = FixBaseCall(prop, rawCall);
                    var executed = Executed(
                        node.Type, node.ParameterList.Parameters, baseCall, forwarded: ForwardingEmitter.ForwardedCall(
                            prop, baseCall, ForwardingEmitter.EffectiveModifiers(prop.Modifiers, getter?.Modifiers ?? default), targetName,
                            type => ForwardingEmitter.SynthesizeIndexer(prop, type, targetName, invocationName, null)));
                    var parameters = prop.ParameterList.Parameters;
                    var self = rawCall == null ? null : ForwardingEmitter.NativeElement(rawCall, parameters);
                    var prefix = LocalPrefix(parameters);
                    node = node
                        .WithSemicolonToken(default)
                        .WithAccessorList(RefGetter(prop, getter, executed, self,
                            receiver => ForwardingEmitter.NativeElement(receiver, parameters), prefix + prefix + "direct"));
                    return base.VisitIndexerDeclaration(node.WithTrailingTrivia(trivia));
                }

                if (canRead && setter == null && getter?.AttributeLists.Count is not > 0)
                {
                    var baseCall = FixBaseCall(prop, (ElementAccessExpressionSyntax?)GetBaseCall(prop, SyntaxKind.GetAccessorDeclaration));
                    return node.WithExpressionBody(
                        ArrowExpressionClause(
                            Executed(
                                node.Type, node.ParameterList.Parameters, baseCall, forwarded: ForwardingEmitter.ForwardedCall(
                                    prop, baseCall, ForwardingEmitter.EffectiveModifiers(prop.Modifiers, getter?.Modifiers ?? default), targetName,
                                    type => ForwardingEmitter.SynthesizeIndexer(prop, type, targetName, invocationName, null)))))
                        .WithSemicolon();
                }
                else
                {
                    if (getter != null)
                    {
                        var baseCall = FixBaseCall(prop, (ElementAccessExpressionSyntax?)GetBaseCall(prop, SyntaxKind.GetAccessorDeclaration));
                        node = node.AddAccessorListAccessors(WithBody(getter, Executed(
                            node.Type, node.ParameterList.Parameters, baseCall, forwarded: ForwardingEmitter.ForwardedCall(
                                prop, baseCall, ForwardingEmitter.EffectiveModifiers(prop.Modifiers, getter.Modifiers), targetName,
                                type => ForwardingEmitter.SynthesizeIndexer(prop, type, targetName, invocationName, null)))));
                    }

                    BeginAccessor(setter);
                    if (setter != null && setter.IsKind(SyntaxKind.InitAccessorDeclaration))
                    {
                        node = node.AddAccessorListAccessors(InitAccessor(prop, setter, prop.ParameterList.Parameters,
                            (AssignmentExpressionSyntax?)GetBaseCall(prop, setter.Kind()), LocalPrefix(prop.ParameterList.Parameters)));
                    }
                    else if (setter != null)
                    {
                        var baseCall = (AssignmentExpressionSyntax?)GetBaseCall(prop, setter.Kind());
                        // Replace base indexer call args with references to pipeline invocation args
                        if (baseCall != null)
                            baseCall = baseCall
                                .WithLeft(FixBaseCall(prop, (ElementAccessExpressionSyntax)baseCall.Left)!)
                                .WithRight(ForwardingEmitter.PipelineValue(node.Type, "value", invocationName));

                        node = node.AddAccessorListAccessors(WithBody(setter,
                            Execute(null, node.ParameterList.Parameters.Concat(new[] { Parameter(Identifier("value")).WithType(node.Type) }),
                            baseCall, forwarded: ForwardingEmitter.ForwardedCall(
                                prop, baseCall, ForwardingEmitter.EffectiveModifiers(prop.Modifiers, setter.Modifiers), targetName,
                                type => ForwardingEmitter.SynthesizeIndexer(prop, type, targetName, invocationName, ForwardingEmitter.PipelineValue(node.Type, "value", invocationName))))));
                    }
                }

                return base.VisitIndexerDeclaration(node.WithTrailingTrivia(trivia));
            }

            public override SyntaxNode? VisitEventDeclaration(EventDeclarationSyntax node)
            {
                if (node.AttributeLists.HasAttribute("CompilerGenerated"))
                    return base.VisitEventDeclaration(node);

                var value = Parameter("value", node.Type);
                var parameters = new[] { value };
                BeginMember(node, parameters);
                var handler = ForwardingEmitter.PipelineValue(node.Type, "value", invocationName);

                // The default implementation gets the handler the pipeline carries.
                ExpressionSyntax? DefaultCall(SyntaxKind kind)
                    => GetDefaultCall(node.AccessorList?.Accessors.FirstOrDefault(x => x.IsKind(kind))) is AssignmentExpressionSyntax call
                        ? call.WithRight(handler) : null;

                var defaultAdd = DefaultCall(SyntaxKind.AddAccessorDeclaration);
                var defaultRemove = DefaultCall(SyntaxKind.RemoveAccessorDeclaration);

                if (defaultAdd != null && defaultRemove != null)
                {
                    node = node.WithAccessorList(AccessorList(List(new AccessorDeclarationSyntax[]
                    {
                        EventAccessor(node.AccessorList, SyntaxKind.AddAccessorDeclaration, ArrowExpressionClause(
                            Execute(null, parameters, defaultAdd, forwarded: ForwardingEmitter.ForwardedCall(node, defaultAdd, node.Modifiers, targetName, null)))),
                        EventAccessor(node.AccessorList, SyntaxKind.RemoveAccessorDeclaration, ArrowExpressionClause(
                            Execute(null, parameters, defaultRemove, forwarded: ForwardingEmitter.ForwardedCall(node, defaultRemove, node.Modifiers, targetName, null)))),
                    })));
                }
                else if (virtualEvents.Contains(node.Identifier.ValueText))
                {
                    ArrowExpressionClauseSyntax body(SyntaxKind kind)
                    {
                        var assignment = AssignmentExpression(
                            kind,
                            MemberAccessExpression(
                                SyntaxKind.SimpleMemberAccessExpression,
                                BaseExpression(),
                                IdentifierName(node.Identifier)),
                            handler);
                        return ArrowExpressionClause(Execute(null, parameters!, assignment,
                            forwarded: ForwardingEmitter.ForwardedCall(node, assignment, node.Modifiers, targetName, null)));
                    }

                    var add = body(SyntaxKind.AddAssignmentExpression);
                    var remove = body(SyntaxKind.SubtractAssignmentExpression);

                    node = node.WithAccessorList(AccessorList(List(new AccessorDeclarationSyntax[]
                    {
                        EventAccessor(node.AccessorList, SyntaxKind.AddAccessorDeclaration, add),
                        EventAccessor(node.AccessorList, SyntaxKind.RemoveAccessorDeclaration, remove),
                    })));
                }
                else
                {
                    ExpressionSyntax AccessorBody(SyntaxKind kind)
                    {
                        var forwarded = ForwardingEmitter.ForwardedCall(node, null, node.Modifiers, targetName,
                            type => ForwardingEmitter.SynthesizeEvent(node, type, targetName, kind, handler));
                        return forwarded == null
                            ? CreatePipelineInvocation(null, parameters)
                            : Execute(null, parameters, forwarded: forwarded);
                    }

                    node = node.WithAccessorList(AccessorList(List(new AccessorDeclarationSyntax[]
                    {
                        EventAccessor(node.AccessorList, SyntaxKind.AddAccessorDeclaration, ArrowExpressionClause(AccessorBody(SyntaxKind.AddAssignmentExpression))),
                        EventAccessor(node.AccessorList, SyntaxKind.RemoveAccessorDeclaration, ArrowExpressionClause(AccessorBody(SyntaxKind.SubtractAssignmentExpression))),
                    })));
                }

                return base.VisitEventDeclaration(node);
            }

            MethodDeclarationSyntax Hold(MethodDeclarationSyntax method, ExpressionSyntax? baseCall, string prefix,
                LambdaExpressionSyntax? target = null, bool initializeOutputs = true, TypeSyntax? forwardType = null, bool inaccessible = false,
                Func<TypeSyntax, ExpressionSyntax>? synthesize = null)
                => HolderEmitter.Hold(
                    method,
                    baseCall,
                    prefix,
                    targetName,
                    invocationName,
                    Pipeline,
                    (parameters, values, targetLambda, typeParameters, hasImplementation) => CreateInvocation(parameters, values, targetLambda, typeParameters, hasImplementation: hasImplementation),
                    ArgumentValues,
                    target,
                    initializeOutputs,
                    forwardType,
                    inaccessible,
                    synthesize);

            // The implicit value parameter of a setter, in the holder of the member's type.
            static ParameterSyntax ValueParameter(BasePropertyDeclarationSyntax member)
                => AnnotateHeld(Parameter("value", member.Type), member);

            static TNode AnnotateHeld<TNode>(TNode node, BasePropertyDeclarationSyntax member) where TNode : SyntaxNode
                => !ForwardingEmitter.IsHeld(member) ? node : node.WithAdditionalAnnotations(
                    member.HasAnnotation(Annotations.PointerRef) ? Annotations.PointerRef : Annotations.StructRef);

            AccessorDeclarationSyntax HeldAccessor(PropertyDeclarationSyntax property, AccessorDeclarationSyntax accessor)
            {
                BeginAccessor(accessor);
                var baseCall = GetBaseCall(property, accessor.Kind());
                if (accessor.IsKind(SyntaxKind.InitAccessorDeclaration) && baseCall is AssignmentExpressionSyntax initCall)
                    return InitAccessor(property, accessor, default, initCall, "_");

                var value = accessor.IsKind(SyntaxKind.GetAccessorDeclaration)
                    ? null : ForwardingEmitter.PipelineValue(ValueParameter(property), invocationName);
                if (baseCall is AssignmentExpressionSyntax assignment)
                    baseCall = assignment.WithRight(value!);

                return HoldAccessor(property, accessor, default, "_", baseCall,
                    type => ForwardingEmitter.SynthesizeProperty(property, type, targetName, value));
            }

            // An indexer whose index or value goes through a holder.
            AccessorDeclarationSyntax HeldAccessor(IndexerDeclarationSyntax indexer, AccessorDeclarationSyntax accessor)
            {
                BeginAccessor(accessor);
                var index = indexer.ParameterList.Parameters;
                var prefix = LocalPrefix(index);
                var rawCall = GetBaseCall(indexer, accessor.Kind());
                if (accessor.IsKind(SyntaxKind.InitAccessorDeclaration) && rawCall is AssignmentExpressionSyntax initCall)
                    return InitAccessor(indexer, accessor, index, initCall, prefix);

                var value = accessor.IsKind(SyntaxKind.GetAccessorDeclaration)
                    ? null : ForwardingEmitter.PipelineValue(ValueParameter(indexer), invocationName);
                ExpressionSyntax? baseCall = rawCall is AssignmentExpressionSyntax assignment
                    ? assignment.WithLeft(FixBaseCall(indexer, (ElementAccessExpressionSyntax)assignment.Left)!).WithRight(value!)
                    : FixBaseCall(indexer, (ElementAccessExpressionSyntax?)rawCall);
                var held = HoldAccessor(indexer, accessor, index, prefix, baseCall,
                    type => ForwardingEmitter.SynthesizeIndexer(indexer, type, targetName, invocationName, value));

                // A ref indexer has only a getter, which may run natively.
                if (indexer.Type is not RefTypeSyntax)
                    return held;

                var self = rawCall == null ? null : ForwardingEmitter.NativeElement((ElementAccessExpressionSyntax)rawCall, index);
                return RefDispatch(indexer, accessor, self, receiver => ForwardingEmitter.NativeElement(receiver, index), prefix + prefix + "direct")
                    is StatementSyntax dispatch
                        ? held.WithBody(held.Body!.WithStatements(held.Body.Statements.Insert(0, dispatch)))
                        : held;
            }

            // Holds an accessor as the method it is: the index, then the value of a setter.
            AccessorDeclarationSyntax HoldAccessor(BasePropertyDeclarationSyntax member, AccessorDeclarationSyntax accessor,
                SeparatedSyntaxList<ParameterSyntax> index, string prefix, ExpressionSyntax? baseCall, Func<TypeSyntax, ExpressionSyntax> synthesize)
            {
                var method = accessor.IsKind(SyntaxKind.GetAccessorDeclaration)
                    ? AnnotateHeld(MethodDeclaration(member.Type, "accessor").WithParameterList(ParameterList(index)), member)
                    : MethodDeclaration(PredefinedType(Token(SyntaxKind.VoidKeyword)), "accessor")
                        .WithParameterList(ParameterList(index.Add(ValueParameter(member))));
                // Without a body, an init accessor has nothing to run, on this instance or another.
                var isInit = accessor.IsKind(SyntaxKind.InitAccessorDeclaration);
                if (isInit)
                    synthesize = _ => ForwardingEmitter.UnsupportedForward(ForwardingEmitter.InitOnlyAccessor);

                var held = Hold(method, baseCall, prefix,
                    forwardType: ForwardingEmitter.ForwardType(member),
                    inaccessible: !isInit && ForwardingEmitter.Inaccessible(ForwardingEmitter.EffectiveModifiers(member.Modifiers, accessor.Modifiers)),
                    synthesize: synthesize);
                return accessor.WithExpressionBody(null).WithSemicolonToken(default).WithBody(held.Body);
            }

            static AccessorDeclarationSyntax? Accessor(BasePropertyDeclarationSyntax node, params SyntaxKind[] kinds)
                => node.AccessorList?.Accessors.FirstOrDefault(accessor => kinds.Contains(accessor.Kind()));

            // Keeps a narrowed accessor (protected set, internal get) and its attributes on the override.
            static AccessorDeclarationSyntax WithBody(AccessorDeclarationSyntax accessor, ExpressionSyntax body)
                => AccessorDeclaration(accessor.Kind())
                    .WithAttributeLists(accessor.AttributeLists)
                    .WithModifiers(accessor.Modifiers)
                    .WithExpressionBody(ArrowExpressionClause(body))
                    .WithSemicolon();

            static AccessorDeclarationSyntax WithBlock(AccessorDeclarationSyntax accessor, IEnumerable<StatementSyntax> statements)
                => AccessorDeclaration(accessor.Kind())
                    .WithAttributeLists(accessor.AttributeLists)
                    .WithModifiers(accessor.Modifiers)
                    .WithBody(Block(statements));

            // An init-only property or indexer can only be assigned on this or base, and only directly
            // in its own init accessor, not in a lambda (CS8852). So the invoker cannot run the base
            // accessor, nor forward to another instance: it records the call and the values the pipeline
            // carries, and the accessor assigns base after the pipeline. Without a base accessor, the
            // invoker has nothing to run.
            //
            // init
            // {
            //     if (this.pipeline.TryGetDirectTarget(out var __direct))
            //     {
            //         if (__direct != null && !object.ReferenceEquals(__direct, this))
            //             throw new NotSupportedException("Cannot forward an init-only accessor.");
            //         base.Name = value;
            //         return;
            //     }
            //     var __called = false;
            //     string __value = default!;
            //     this.pipeline.Execute(MethodInvocation.Create(this, method, (__target, __invocation) =>
            //     {
            //         if (!object.ReferenceEquals(__target, this))
            //             throw new NotSupportedException("Cannot forward an init-only accessor.");
            //         __called = true;
            //         __value = __invocation.Arguments.Get<string>("value");
            //         return __invocation.CreateReturn();
            //     }, value));
            //     if (__called)
            //         base.Name = __value;
            // }
            //
            // A ref struct goes in a holder that points at the parameter, which base gets. The lambda cannot
            // capture the parameter, so it copies the value of a holder a behavior replaced through the one
            // bound to it, unless the parameter is by-ref, which is the caller's own variable. The holder is
            // invalidated in a finally. A pointer is read back from the holder the invocation carries, as
            // any other value.
            AccessorDeclarationSyntax InitAccessor(BasePropertyDeclarationSyntax member, AccessorDeclarationSyntax setter,
                SeparatedSyntaxList<ParameterSyntax> indexParameters, AssignmentExpressionSyntax? baseCall, string prefix)
            {
                var parameters = indexParameters.Append(ValueParameter(member)).ToArray();
                if (baseCall == null)
                {
                    var unsupported = ForwardingEmitter.ForwardType(member) == null
                        ? null : ForwardingEmitter.UnsupportedForward(ForwardingEmitter.InitOnlyAccessor);
                    return WithBody(setter, Execute(null, parameters, forwarded: unsupported));
                }

                var direct = prefix + prefix + "direct";
                var called = prefix + prefix + "called";
                // => base.Name = value; or base[index] = value;
                var native = baseCall.Left is ElementAccessExpressionSyntax element
                    ? baseCall.WithLeft(ForwardingEmitter.NativeElement(element, indexParameters)).WithRight(IdentifierName("value"))
                    : baseCall.WithRight(IdentifierName("value"));

                var statements = new List<StatementSyntax>
                {
                    InitDirectDispatch(direct, native),
                    LocalDeclarationStatement(VariableDeclaration(called, FalseLiteralExpression)),
                };
                var holders = new List<StatementSyntax>();
                var reads = new List<StatementSyntax>();
                var invalidates = new List<StatementSyntax>();
                var arguments = new List<ExpressionSyntax>();
                var stored = new List<ExpressionSyntax>();
                for (var i = 0; i < parameters.Length; i++)
                {
                    var parameter = parameters[i];
                    var name = IdentifierName(parameter.Identifier);
                    var holder = HolderEmitter.HolderName(parameter.Identifier.ValueText, prefix);
                    var isHeld = ForwardingEmitter.IsHeld(parameter);
                    arguments.Add(isHeld ? IdentifierName(holder) : name);
                    if (isHeld)
                        holders.Add(LocalDeclarationStatement(VariableDeclaration(holder, HolderEmitter.CreateHolder(parameter))));

                    if (parameter.HasAnnotation(Annotations.StructRef))
                    {
                        invalidates.Add(ExpressionStatement(InvocationExpression(
                            IdentifierName(holder), IdentifierName("Invalidate"), HolderEmitter.RefSlot(parameter))));
                        // => __argument_value.Value = __invocation.Arguments.Get<SpanRef<T>>("value").Value;
                        if (!HolderEmitter.CapturedByRef(parameter))
                            reads.Add(ExpressionStatement(AssignmentExpression(
                                MemberAccessExpression(IdentifierName(holder), "Value"),
                                ForwardingEmitter.PipelineValue(parameter, invocationName))));
                        stored.Add(name);
                        continue;
                    }

                    // A dynamic value is read as object, which converts to dynamic by identity.
                    var local = i == indexParameters.Count ? prefix + prefix + "value" : prefix + prefix + "p" + i;
                    statements.Add(LocalDeclarationStatement(VariableDeclaration(
                        local,
                        ForwardingEmitter.IsDynamic(parameter.Type) ? PredefinedType(Token(SyntaxKind.ObjectKeyword)) : parameter.Type!,
                        PostfixUnaryExpression(SyntaxKind.SuppressNullableWarningExpression, DefaultLiteralExpression))));
                    reads.Add(ExpressionStatement(AssignmentExpression(
                        IdentifierName(local), ForwardingEmitter.PipelineValue(parameter, invocationName))));
                    stored.Add(IdentifierName(local));
                }
                statements.AddRange(holders);

                StatementSyntax execute = ExpressionStatement(InvocationExpression(Pipeline, IdentifierName("Execute"),
                    Argument(CreateInvocation(parameters, arguments, InitInvoker(called, reads), null))));
                statements.Add(invalidates.Count == 0 ? execute : TryStatement(Block(execute), default, FinallyClause(Block(invalidates))));

                // => base.Name = __value; or base[__p0] = __value;
                var assigned = baseCall.WithRight(stored[indexParameters.Count]);
                if (baseCall.Left is ElementAccessExpressionSyntax indexed)
                    assigned = assigned.WithLeft(indexed.WithArgumentList(BracketedArgumentList(SeparatedList(
                        stored.Take(indexParameters.Count).Select(value => SyntaxFactory.Argument(value))))));
                statements.Add(IfStatement(IdentifierName(called), ExpressionStatement(assigned)));
                return WithBlock(setter, statements);
            }

            // => if (this.pipeline.TryGetDirectTarget(out var __direct)) { if (__direct is another instance) throw ...; base.Name = value; return; }
            static StatementSyntax InitDirectDispatch(string direct, ExpressionSyntax native)
                => IfStatement(ForwardingEmitter.TryGetDirectTarget(direct), Block(
                    IfStatement(ForwardingEmitter.IsDirectTarget(direct), ForwardingEmitter.ThrowUnsupported(ForwardingEmitter.InitOnlyAccessor)),
                    ExpressionStatement(native),
                    ReturnStatement()));

            // The invoker of an init accessor with a base accessor: it records the call on the stunt,
            // with the values the pipeline carries, and rejects any other target.
            LambdaExpressionSyntax InitInvoker(string called, IEnumerable<StatementSyntax> reads)
                => LambdaExpression(
                    new[] { Parameter(targetName), Parameter(invocationName) },
                    new StatementSyntax[]
                    {
                        IfStatement(
                            PrefixUnaryExpression(SyntaxKind.LogicalNotExpression, ForwardingEmitter.IsStuntTarget(targetName)),
                            ForwardingEmitter.ThrowUnsupported(ForwardingEmitter.InitOnlyAccessor)),
                        ExpressionStatement(AssignmentExpression(IdentifierName(called), TrueLiteralExpression)),
                    }
                    .Concat(reads)
                    .Append(ReturnStatement(InvocationExpression(invocationName, "CreateReturn"))));

            static AccessorDeclarationSyntax EventAccessor(AccessorListSyntax? list, SyntaxKind kind, ArrowExpressionClauseSyntax body)
            {
                var accessor = AccessorDeclaration(kind)
                    .WithExpressionBody(body)
                    .WithSemicolon();
                var source = list?.Accessors.FirstOrDefault(candidate => candidate.IsKind(kind));
                return source == null || source.AttributeLists.Count == 0
                    ? accessor
                    : accessor.WithAttributeLists(source.AttributeLists);
            }

            ElementAccessExpressionSyntax? FixBaseCall(IndexerDeclarationSyntax indexer, ElementAccessExpressionSyntax? baseCall)
                // Replace base indexer call args with references to pipeline invocation args
                => baseCall?.WithArgumentList(
                    indexer.ParameterList.Parameters.Select(prm =>
                        Argument(ForwardingEmitter.PipelineValue(prm, invocationName))));

            static ExpressionSyntax? GetBaseCall(BasePropertyDeclarationSyntax node, SyntaxKind kind)
            {
                if (node.AccessorList == null)
                    return null;

                var accessor = node.DescendantNodes().OfType<AccessorDeclarationSyntax>().FirstOrDefault(x => x.IsKind(kind));
                if (accessor == null)
                    return null;

                // An init accessor cannot assign the property of the default implementation (CS8852).
                if (GetDefaultCall(accessor) is ExpressionSyntax defaultCall)
                    return kind == SyntaxKind.InitAccessorDeclaration ? null : defaultCall;

                if (!node.Modifiers.Any(SyntaxKind.OverrideKeyword))
                    return null;

                var baseCall = accessor
                    .DescendantNodes()
                    .OfType<BaseExpressionSyntax>()
                    .Select(x => x.Parent).FirstOrDefault();

                // In the setter case, we'll want the parent of the member access, that
                // is, the entire assignment expression.
                if (kind is SyntaxKind.SetAccessorDeclaration or SyntaxKind.InitAccessorDeclaration)
                    baseCall = baseCall?.Parent;

                return (ExpressionSyntax?)baseCall;
            }

            static InvocationExpressionSyntax? GetBaseInvocation(SyntaxNode? syntax)
                => syntax?.DescendantNodes().OfType<InvocationExpressionSyntax>().FirstOrDefault(i =>
                        i.HasAnnotation(Annotations.DefaultImplementation) ||
                        i.DescendantNodes().OfType<BaseExpressionSyntax>().Any());

            // The scaffold flags calls to a default interface implementation, which 
            // proceed like base calls do for class members.
            static ExpressionSyntax? GetDefaultCall(SyntaxNode? syntax)
                => syntax?.DescendantNodes().OfType<ExpressionSyntax>().FirstOrDefault(x =>
                        x.HasAnnotation(Annotations.DefaultImplementation));

            ExpressionSyntax Execute(TypeSyntax? returnType, IEnumerable<ParameterSyntax> parameters, ExpressionSyntax? baseCall = null, TypeParameterListSyntax? typeParameters = null, ExpressionSyntax? forwarded = null)
            {
                if (baseCall == null && forwarded == null)
                    return CreatePipelineInvocation(returnType.IsVoid() ? null : returnType, parameters, typeParameters: typeParameters);

                if (returnType is RefTypeSyntax)
                    return CreatePipelineInvocation(returnType, parameters, ForwardingEmitter.RefReturnLambda(targetName, invocationName),
                        typeParameters, hasImplementation: baseCall != null);

                if (forwarded == null)
                {
                    if (!returnType.IsVoid())
                        return CreatePipelineInvocation(returnType, parameters,
                            LambdaExpression(
                                new[]
                                {
                                    Parameter(targetName),
                                    Parameter(invocationName)
                                },
                                InvocationExpression(
                                    invocationName,
                                    "CreateValueReturn",
                                    Argument(baseCall!))),
                            typeParameters);

                    return CreatePipelineInvocation(null, parameters,
                            LambdaExpression(
                                new[]
                                {
                                    Parameter(targetName),
                                    Parameter(invocationName)
                                },
                                ExpressionStatement(baseCall!),
                                ReturnStatement(
                                    InvocationExpression(
                                        invocationName,
                                        "CreateReturn"))),
                            typeParameters);
                }

                // Without a base call the stunt has no body: the invoker only runs the member on other targets.
                return CreatePipelineInvocation(returnType.IsVoid() ? null : returnType, parameters,
                    ForwardingEmitter.Branch(returnType, baseCall, forwarded, targetName, invocationName), typeParameters,
                    hasImplementation: baseCall != null);
            }

            InvocationExpressionSyntax CreatePipelineInvocation(TypeSyntax? returnType, IEnumerable<ParameterSyntax> parameters, LambdaExpressionSyntax? target = null, TypeParameterListSyntax? typeParameters = null, bool hasImplementation = true)
            {
                SimpleNameSyntax execute = returnType.IsVoid() ?
                    IdentifierName("Execute") :
                    returnType.IsKind(SyntaxKind.RefType) ?
                    GenericName("ExecuteRef", ((RefTypeSyntax)returnType).Type) :
                    GenericName("Execute", returnType!);

                var create = CreateMethodInvocation(parameters, target, typeParameters, hasImplementation: hasImplementation);

                return InvocationExpression(
                        Pipeline,
                        execute,
                        Argument(create));
            }

            ExpressionSyntax CurrentMethod(TypeParameterListSyntax? typeParameters)
            {
                if (typeParameters?.GetAnnotations(Annotations.ClosedMethodKind).FirstOrDefault()?.Data is string closedMethod &&
                    methodFields.Count > 0)
                {
                    var fields = methodFields.Peek();
                    var cached = ClosedMethod.Cache(closedMethod, contractType, fields.Count,
                        typeParameters.Parameters.Select(t => t.Identifier.Text), out var declaration, out _);
                    fields.Add(ParseMemberDeclaration(declaration)!);
                    return ParseExpression(cached);
                }

                // GetCurrentMethod returns the generic definition. Register its contract before
                // closing it for signatures that cannot use a compiler-emitted token.
                ExpressionSyntax current = InvocationExpression(
                    nameof(MethodBase),
                    nameof(MethodBase.GetCurrentMethod));
                if (contractType != null)
                    current = InvocationExpression(nameof(MethodInvocation), nameof(MethodInvocation.WithContract),
                        Argument(current), Argument(TypeOfExpression(ParseTypeName(contractType))));

                if (methodFields.Count > 0)
                {
                    var fields = methodFields.Peek();
                    var fieldName = "__stunt_m" + fields.Count;
                    fields.Add(FieldDeclaration(
                            VariableDeclaration(IdentifierName(nameof(MethodBase)))
                                .WithVariables(SingletonSeparatedList(VariableDeclarator(Identifier(fieldName)))))
                        .WithModifiers(TokenList(Token(SyntaxKind.PrivateKeyword), Token(SyntaxKind.StaticKeyword))));
                    current = ParenthesizedExpression(SyntaxFactory.AssignmentExpression(
                        SyntaxKind.CoalesceAssignmentExpression,
                        IdentifierName(fieldName),
                        current));
                }

                if (typeParameters == null || typeParameters.Parameters.Count == 0)
                    return current;

                return InvocationExpression(
                    ParenthesizedExpression(CastExpression(IdentifierName(nameof(MethodInfo)), current)),
                    nameof(MethodInfo.MakeGenericMethod),
                    typeParameters.Parameters
                        .Select(x => Argument(TypeOfExpression(IdentifierName(x.Identifier))))
                        .ToArray());
            }

            ExpressionSyntax CreateMethodInvocation(IEnumerable<ParameterSyntax> parameters, LambdaExpressionSyntax? target = null, TypeParameterListSyntax? typeParameters = null, ExpressionSyntax? method = null, bool hasImplementation = true)
                => CreateInvocation(parameters.ToArray(), parameters.Select(parameter =>
                    parameter.HasAnnotation(Annotations.PointerRef) || parameter.HasAnnotation(Annotations.StructRef)
                        ? HolderEmitter.CreateHolder(parameter) : (ExpressionSyntax)IdentifierName(parameter.Identifier)).ToArray(), target, typeParameters, method, hasImplementation);

            ExpressionSyntax CreateInvocation(IReadOnlyList<ParameterSyntax> parameters, IReadOnlyList<ExpressionSyntax> values, LambdaExpressionSyntax? target, TypeParameterListSyntax? typeParameters, ExpressionSyntax? method = null, bool hasImplementation = true)
            {
                method ??= CurrentMethod(typeParameters);
                // A dynamic value would make the whole pipeline call dynamically dispatched (CS1973).
                values = values.Select((value, index) => ForwardingEmitter.IsDynamic(parameters[index].Type)
                    ? CastExpression(PredefinedType(Token(SyntaxKind.ObjectKeyword)), value)
                    : value).ToArray();
                var arguments = new List<ArgumentSyntax>
                {
                    Argument(ThisExpression()),
                    Argument(method)
                };

                if (target != null)
                    arguments.Add(Argument(target));

                // An invoker that only runs the member on other targets says so through the constructor
                // that takes hasImplementation: the Create overloads have no such parameter.
                if (target != null && !hasImplementation)
                {
                    arguments.Add(Argument(parameters.Count switch
                    {
                        0 => ObjectCreationExpression(nameof(ArgumentCollection)),
                        > 16 => ArgumentValues(parameters, values, method),
                        _ => InvocationExpression(
                            IdentifierName(nameof(ArgumentCollection)),
                            GenericName(nameof(ArgumentCollection.Create), parameters.Select(ArgumentType)),
                            new[] { Argument(InvocationExpression(method, nameof(MethodBase.GetParameters))) }
                                .Concat(values.Select(value => SyntaxFactory.Argument(value))).ToArray()),
                    }));
                    arguments.Add(Argument(FalseLiteralExpression));
                    return ObjectCreationExpression(nameof(MethodInvocation), arguments);
                }

                if (parameters.Count > 16)
                {
                    arguments.Add(Argument(ArgumentValues(parameters, values, method)));
                    return ObjectCreationExpression(nameof(MethodInvocation), arguments);
                }

                arguments.AddRange(values.Select(value => SyntaxFactory.Argument(value)));

                SimpleNameSyntax factory = parameters.Count == 0 ? IdentifierName(nameof(MethodInvocation.Create)) :
                    GenericName(nameof(MethodInvocation.Create), parameters.Select(ArgumentType));
                return InvocationExpression(IdentifierName(nameof(MethodInvocation)), factory, arguments.ToArray());
            }

            static TypeSyntax ArgumentType(ParameterSyntax parameter)
                => parameter.HasAnnotation(Annotations.StructRef) || parameter.HasAnnotation(Annotations.PointerRef)
                    ? HolderEmitter.HolderType(parameter.Type!) : parameter.Type!;

            static ExpressionSyntax ArgumentValues(IReadOnlyList<ParameterSyntax> parameters, IReadOnlyList<ExpressionSyntax> values, ExpressionSyntax method)
                => ObjectCreationExpression(nameof(ArgumentCollection), Argument(InvocationExpression(method, nameof(MethodBase.GetParameters))))
                    .WithInitializer(InitializerExpression(SyntaxKind.CollectionInitializerExpression,
                        parameters.Select((parameter, index) => InitializerExpression(SyntaxKind.ComplexElementInitializerExpression,
                            LiteralExpression(parameter.Identifier.ValueText), values[index]))));

            ExpressionSyntax Executed(TypeSyntax type, IEnumerable<ParameterSyntax> parameters, ExpressionSyntax? baseCall, TypeParameterListSyntax? typeParameters = null, ExpressionSyntax? forwarded = null)
            {
                var body = Execute(type, parameters, baseCall, typeParameters, forwarded);
                return type is RefTypeSyntax ? RefExpression(MemberAccessExpression(body, "Value")) : body;
            }

            // The stunt target keeps the base body (or throws when there is none). Any other instance runs the same member.
            ArgumentSyntax[] RefOutArguments(MethodDeclarationSyntax method, InvocationExpressionSyntax? baseCall, string prefix)
            {
                if (baseCall != null)
                {
                    var captured = method.ParameterList.Parameters;
                    baseCall = baseCall.WithArguments(baseCall.ArgumentList.Arguments.Select((arg, index) =>
                        arg.IsRefOut() || (index < captured.Count && captured[index].Modifiers.Any(SyntaxKind.ReadOnlyKeyword))
                            ? arg.WithExpression(IdentifierName(prefix + captured[index].Identifier.ValueText))
                            : arg));
                }

                var forwarded = ForwardingEmitter.ForwardedCall(method, baseCall, method.Modifiers, targetName,
                    type => ForwardingEmitter.SynthesizeMethod(method, type, targetName, invocationName, prefix));
                if (baseCall == null && forwarded == null)
                {
                    return new[]
                    {
                        Argument(CreateMethodInvocation(method.ParameterList.Parameters, typeParameters: method.TypeParameterList, method: IdentifierName(prefix + prefix + "method")))
                    };
                }

                StatementSyntax InitLocal(ParameterSyntax parameter) =>
                    LocalDeclarationStatement(VariableDeclaration(
                        prefix + parameter.Identifier.ValueText,
                        ForwardingEmitter.PipelineValue(parameter.Type!, parameter.Identifier.ValueText, invocationName)));

                var initials = method.ParameterList.Parameters.Where(parameter => parameter.IsRefOut()).Select(InitLocal);
                LambdaExpressionSyntax lambda;
                if (method.ReturnType is RefTypeSyntax)
                    lambda = ForwardingEmitter.RefReturnLambda(targetName, invocationName);
                else if (forwarded == null)
                {
                    ExpressionSyntax value = method.ReturnType.IsVoid() ? NullLiteralExpression : baseCall!;
                    lambda = LambdaExpression(
                        new[] { Parameter(Identifier(targetName)), Parameter(Identifier(invocationName)) },
                        initials.Concat(method.ReturnType.IsVoid()
                                ? new[] { ExpressionStatement(baseCall!) }
                                : Array.Empty<StatementSyntax>())
                            .Concat(new StatementSyntax[]
                            {
                                ReturnStatement(InvocationExpression(
                                    invocationName,
                                    "CreateValueReturn",
                                    Argument(value),
                                    Argument(RefOutOutputs(method, prefix, locals: true))))
                            }));
                }
                else
                {
                    StatementSyntax Call(ExpressionSyntax? call)
                    {
                        if (call == null)
                            return ForwardingEmitter.ThrowNotImplemented();
                        if (ForwardingEmitter.IsUnsupported(call))
                            return ForwardingEmitter.ThrowUnsupported(call);

                        var result = method.ReturnType.IsVoid() ? (ExpressionSyntax)NullLiteralExpression : call;
                        var returning = ReturnStatement(InvocationExpression(
                            invocationName,
                            "CreateValueReturn",
                            Argument(result),
                            Argument(RefOutOutputs(method, prefix, locals: true))));
                        return method.ReturnType.IsVoid() ? Block(ExpressionStatement(call), returning) : returning;
                    }

                    lambda = LambdaExpression(
                        new[] { Parameter(Identifier(targetName)), Parameter(Identifier(invocationName)) },
                        initials.Append(IfStatement(ForwardingEmitter.IsStuntTarget(targetName), Call(baseCall), ElseClause(Call(forwarded)))));
                }

                return new[]
                {
                    Argument(ObjectCreationExpression(
                        nameof(MethodInvocation),
                        new[]
                        {
                            Argument(ThisExpression()),
                            Argument(prefix + prefix + "method"),
                            Argument(lambda),
                            Argument(RefOutOutputs(method, prefix, locals: false))
                        // Without a base call the stunt has no body: the invoker only runs the member on other targets.
                        }.Concat(baseCall == null ? new[] { Argument(FalseLiteralExpression) } : Array.Empty<ArgumentSyntax>()))),
                    Argument(TrueLiteralExpression)
                };
            }

            static ExpressionSyntax RefOutOutputs(MethodDeclarationSyntax method, string prefix, bool locals)
                => ObjectCreationExpression(
                    nameof(ArgumentCollection),
                    Argument(InvocationExpression(prefix + prefix + "method", nameof(MethodBase.GetParameters))))
                    .WithInitializer(InitializerExpression(
                        SyntaxKind.CollectionInitializerExpression,
                        method.ParameterList.Parameters.Select(parameter =>
                            InitializerExpression(
                                SyntaxKind.ComplexElementInitializerExpression,
                                LiteralExpression(parameter.Identifier.ValueText),
                                locals && parameter.IsRefOut()
                                    ? IdentifierName(prefix + parameter.Identifier.ValueText)
                                    : IdentifierName(parameter.Identifier)))));
        }
    }
}
