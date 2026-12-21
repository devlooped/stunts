using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Stunts.CodeAnalysis;
using Stunts.Processors;

namespace Stunts
{
    /// <summary>A generated stunt, with the assemblies that request it at run time.</summary>
    sealed class GeneratedStunt
    {
        public GeneratedStunt(string name, string shortName, INamedTypeSymbol[] types, SyntaxNode source, SyntaxNode? syntax)
            => (Name, ShortName, Types, Source, Syntax) = (name, shortName, types, source, syntax);

        public string Name { get; }

        public string ShortName { get; }

        public INamedTypeSymbol[] Types { get; }

        public SyntaxNode Source { get; }

        /// <summary>The generated syntax. Null for a cached or direct-emitted stunt until registration has to bind it.</summary>
        public SyntaxNode? Syntax { get; set; }

        /// <summary>The pre-emitted text, from <see cref="StuntCache"/> or <see cref="DirectStuntEmitter"/>.</summary>
        public string? Code { get; init; }

        /// <summary>Registration nested forwarders in <see cref="Syntax"/>.</summary>
        public bool Rewritten { get; set; }

        /// <summary>The source added to the compilation.</summary>
        public string? Text { get; set; }

        public SortedSet<string> Assemblies { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// Emits the module initializer that registers the typed factories of generated stunts
    /// with the <c>CompiledStuntFactory</c>, and the stunt definitions of the externally visible
    /// generic wrappers so referencing projects can close them. A generator with its own
    /// generator attribute adds the <see cref="StuntClosure.GeneratedSuffix"/> to the names
    /// it emits and registers under its <see cref="StuntClosure.GeneratorName"/>, so it can
    /// run on the same compilation as other generators.
    /// </summary>
    static class StuntRegistrations
    {
        /// <summary>
        /// Declares the attribute where the framework lacks it. Partial and without attributes,
        /// so the declarations of several generators merge.
        /// </summary>
        internal const string ModuleInitializerPolyfill =
            "namespace System.Runtime.CompilerServices { sealed partial class ModuleInitializerAttribute : global::System.Attribute { } }";

        static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
            .WithMiscellaneousOptions(SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions & ~SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

        const int BatchSize = 256;

        /// <summary>
        /// Adds the registration of each stunt, nesting forwarders in the containing types
        /// of stunts that cannot be accessed from the top-level registration class.
        /// </summary>
        public static string? Register(ProcessorContext context, StuntClosure closure, IReadOnlyList<GeneratedStunt> stunts)
        {
            if (stunts.Count == 0)
                return null;

            var options = (CSharpParseOptions)context.ParseOptions;
            var assemblyName = context.Compilation.Assembly.Name;
            var canRegisterGeneric = SupportsGenericRegister(context.Compilation);
            var statements = new List<string>(stunts.Count);
            var fast = new List<GeneratedStunt>(stunts.Count);
            var slow = new List<GeneratedStunt>();
            // The default generator keeps the overloads without a generator name.
            var generator = closure.GeneratedSuffix.Length == 0 ? "" : SymbolDisplay.FormatLiteral(closure.GeneratorName, true) + ", ";

            // Top-level stunts can be registered from the types that were already bound.
            // Re-parsing every generated tree is most of the cost once there are thousands of them.
            for (var index = 0; index < stunts.Count; index++)
            {
                var stunt = stunts[index];
                if (NeedsGeneratedSymbols(stunt))
                    slow.Add(stunt);
                else
                    fast.Add(stunt);
            }

            var typeNames = new ConcurrentDictionary<ITypeSymbol, string>(SymbolEqualityComparer.Default);
            var requiredMembers = new ConcurrentDictionary<INamedTypeSymbol, bool>(SymbolEqualityComparer.Default);

            if (fast.Count >= 32)
            {
                var slots = new List<string>?[fast.Count];
                var parallel = new ParallelOptions { CancellationToken = context.CancellationToken };
                Parallel.For(0, fast.Count, parallel, index =>
                    slots[index] = Statements(context.Compilation, null, fast[index], assemblyName, generator, canRegisterGeneric, typeNames, requiredMembers));

                for (var index = 0; index < slots.Length; index++)
                {
                    if (slots[index] is List<string> list)
                        statements.AddRange(list);
                }
            }
            else
            {
                for (var index = 0; index < fast.Count; index++)
                {
                    if (Statements(context.Compilation, null, fast[index], assemblyName, generator, canRegisterGeneric, typeNames, requiredMembers) is List<string> list)
                        statements.AddRange(list);
                }
            }

            if (slow.Count > 0)
            {
                var trees = slow.ToDictionary(stunt => stunt, stunt => stunt.Syntax == null
                    ? CSharpSyntaxTree.ParseText(stunt.Code!, options, cancellationToken: context.CancellationToken)
                    : SyntaxTree(stunt.Syntax, options));
                var compilation = context.Compilation.AddSyntaxTrees(trees.Values);
                for (var index = 0; index < slow.Count; index++)
                    AppendBound(context, slow[index], trees[slow[index]], compilation, assemblyName, generator, canRegisterGeneric, statements,
                        closure.GeneratedSuffix.Length == 0 ? "__RegisterStunt" + index : $"__RegisterStunt{closure.GeneratedSuffix}_{index}",
                        typeNames, requiredMembers);
            }

            if (statements.Count == 0)
                return null;

            return RegistrationText(context, ClassName(closure), statements);
        }

        /// <summary>The name of the class that registers the stunts of a generator, in <c>Stunts.Generated</c>.</summary>
        public static string ClassName(StuntClosure closure) => "StuntRegistrations" + closure.GeneratedSuffix;

        static bool NeedsGeneratedSymbols(GeneratedStunt stunt)
        {
            for (var i = 0; i < stunt.Types.Length; i++)
            {
                var type = stunt.Types[i];
                if (type.TypeKind == TypeKind.Delegate || (type.TypeKind != TypeKind.Interface && NestedTypeStunt.MustNest(type)))
                    return true;
            }

            return false;
        }

        static bool SupportsGenericRegister(Compilation compilation)
        {
            if (compilation.GetTypeByMetadataName("Stunts.CompiledStuntFactory") is not INamedTypeSymbol factory)
                return false;

            var members = factory.GetMembers("Register");
            for (var i = 0; i < members.Length; i++)
            {
                if (members[i] is IMethodSymbol { IsStatic: true, Arity: 2, Parameters.Length: 2 } method &&
                    method.Parameters[1].Type.TypeKind == TypeKind.Delegate)
                    return true;
            }

            return false;
        }

        static void AppendBound(
            ProcessorContext context,
            GeneratedStunt stunt,
            SyntaxTree tree,
            Compilation compilation,
            string assemblyName,
            string generator,
            bool canRegisterGeneric,
            List<string> target,
            string method,
            ConcurrentDictionary<ITypeSymbol, string> typeNames,
            ConcurrentDictionary<INamedTypeSymbol, bool> requiredMembers)
        {
            var root = tree.GetRoot(context.CancellationToken);
            var declaration = root.DescendantNodes().OfType<TypeDeclarationSyntax>()
                .FirstOrDefault(type => type.Identifier.ValueText == stunt.ShortName && type.BaseList != null);
            if (declaration == null ||
                compilation.GetSemanticModel(tree).GetDeclaredSymbol(declaration, context.CancellationToken) is not INamedTypeSymbol symbol)
                return;

            var statements = Statements(compilation, symbol, stunt, assemblyName, generator, canRegisterGeneric, typeNames, requiredMembers);
            if (statements == null || statements.Count == 0)
                return;

            var containers = declaration.Ancestors().OfType<TypeDeclarationSyntax>().ToArray();
            if (containers.Length == 0)
            {
                target.AddRange(statements);
                return;
            }

            var updated = root.ReplaceNodes(containers, (original, rewritten) =>
            {
                var inner = Array.IndexOf(containers, original) - 1;
                var member = inner < 0
                    ? $"internal static void {method}() {{ {string.Join(" ", statements)} }}"
                    : $"internal static void {method}() => {containers[inner].Identifier.ValueText}.{method}();";
                // Cached stunts are written without re-emitting, so the member brings its own line break.
                return rewritten.AddMembers(((MemberDeclarationSyntax)SyntaxFactory.ParseMemberDeclaration(member, options: (CSharpParseOptions)context.ParseOptions)!)
                    .WithLeadingTrivia(SyntaxFactory.LineFeed));
            });

            stunt.Syntax = updated;
            stunt.Rewritten = true;
            var outermost = (INamedTypeSymbol)symbol.ContainingType!;
            while (outermost.ContainingType != null)
                outermost = outermost.ContainingType;

            target.Add(FormatType(outermost, typeNames) + "." + method + "();");
        }

        static string RegistrationText(ProcessorContext context, string className, List<string> statements)
        {
            var code = new StringBuilder(statements.Count * 220 + 512)
                .Append("// <auto-generated />\n")
                .Append("#nullable disable\n")
                .Append("#pragma warning disable CA2255\n")
                .Append("namespace Stunts.Generated\n")
                .Append("{\n")
                .Append("    static partial class ").Append(className).Append('\n')
                .Append("    {\n")
                .Append("        [global::System.Runtime.CompilerServices.ModuleInitializer]\n")
                .Append("        internal static void Initialize()\n")
                .Append("        {\n");

            if (statements.Count <= BatchSize)
            {
                AppendBatchBody(code, className, statements, 0, statements.Count);
                code.Append("        }\n");
            }
            else
            {
                var batches = (statements.Count + BatchSize - 1) / BatchSize;
                for (var batch = 0; batch < batches; batch++)
                    code.Append("            Initialize").Append(batch).Append("();\n");
                code.Append("        }\n");

                for (var batch = 0; batch < batches; batch++)
                {
                    code.Append('\n')
                        .Append("        [global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]\n")
                        .Append("        static void Initialize").Append(batch).Append("()\n")
                        .Append("        {\n");
                    var start = batch * BatchSize;
                    var end = Math.Min(start + BatchSize, statements.Count);
                    AppendBatchBody(code, className, statements, start, end);
                    code.Append("        }\n");
                }
            }

            code.Append("    }\n")
                .Append("}\n");

            if (context.Compilation.GetTypeByMetadataName(WellKnownTypes.ModuleInitializerAttribute) is not INamedTypeSymbol attribute ||
                !context.Compilation.IsSymbolAccessibleWithin(attribute, context.Compilation.Assembly))
            {
                code.Append('\n').Append(ModuleInitializerPolyfill).Append('\n');
            }

            return code.ToString();
        }

        const string SelfAssemblyToken = "__stunt_asm";

        static void AppendBatchBody(StringBuilder code, string className, List<string> statements, int start, int end)
        {
            var usesSelfAssembly = false;
            for (var i = start; i < end; i++)
            {
                if (statements[i].IndexOf(SelfAssemblyToken, StringComparison.Ordinal) >= 0)
                {
                    usesSelfAssembly = true;
                    break;
                }
            }

            if (usesSelfAssembly)
                code.Append("            var ").Append(SelfAssemblyToken).Append(" = typeof(").Append(className).Append(").Assembly;\n");

            for (var i = start; i < end; i++)
                code.Append("            ").Append(statements[i]).Append('\n');
        }

        // The scaffold already has a syntax tree. Re-parsing its normalized text just to
        // read the generated constructors dominated registration for thousands of stunts.
        static SyntaxTree SyntaxTree(SyntaxNode syntax, CSharpParseOptions options)
        {
            var tree = syntax.SyntaxTree;
            if (tree != null && tree.GetRoot() == syntax)
                return tree.Options.Equals(options) ? tree : tree.WithRootAndOptions(syntax, options);

            return CSharpSyntaxTree.Create((CSharpSyntaxNode)syntax, options);
        }

        static ImmutableArray<IMethodSymbol> BaseConstructors(Compilation compilation, GeneratedStunt stunt)
        {
            INamedTypeSymbol? classBase = null;
            for (var i = 0; i < stunt.Types.Length; i++)
            {
                if (stunt.Types[i].TypeKind is TypeKind.Class or TypeKind.Struct)
                {
                    classBase = stunt.Types[i];
                    break;
                }
            }

            var type = classBase ?? compilation.GetSpecialType(SpecialType.System_Object);
            return type.InstanceConstructors;
        }

        // MemberScaffold copies only the base constructors the generated type can call.
        static bool PublicParameter(ITypeSymbol type) => type switch
        {
            IArrayTypeSymbol array => PublicParameter(array.ElementType),
            INamedTypeSymbol named => named.DeclaredAccessibility is not (Accessibility.Protected or Accessibility.ProtectedOrInternal or Accessibility.ProtectedAndInternal or Accessibility.Private) &&
                (named.ContainingType == null || PublicParameter(named.ContainingType)) &&
                AllPublicParameters(named.TypeArguments),
            _ => true,
        };

        static bool AllPublicParameters(ImmutableArray<ITypeSymbol> args)
        {
            for (var i = 0; i < args.Length; i++)
            {
                if (!PublicParameter(args[i]))
                    return false;
            }
            return true;
        }

        static bool ScaffoldEmits(IMethodSymbol constructor, Compilation compilation)
            => constructor.DeclaredAccessibility switch
            {
                Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal => true,
                Accessibility.Internal => constructor.ContainingAssembly.GivesAccessTo(compilation.Assembly),
                Accessibility.ProtectedAndInternal => SymbolEqualityComparer.Default.Equals(constructor.ContainingAssembly, compilation.Assembly),
                _ => false,
            };

        // Binding a delegate to an Invoke method with a pointer in its signature needs an unsafe context.
        static bool HasUnsafeInvoke(ITypeSymbol type)
        {
            if (type is not INamedTypeSymbol { DelegateInvokeMethod: IMethodSymbol invoke })
                return false;
            if (MemberScaffold.Holder(invoke.ReturnType) == Annotations.PointerRef)
                return true;
            var parameters = invoke.Parameters;
            for (var i = 0; i < parameters.Length; i++)
            {
                if (MemberScaffold.Holder(parameters[i].Type) == Annotations.PointerRef)
                    return true;
            }
            return false;
        }

        static string FormatType(ITypeSymbol type, ConcurrentDictionary<ITypeSymbol, string> typeNames)
            => typeNames.GetOrAdd(type, static t => t.ToDisplayString(TypeFormat));

        static List<string>? Statements(
            Compilation compilation,
            INamedTypeSymbol? symbol,
            GeneratedStunt stunt,
            string assemblyName,
            string generator,
            bool canRegisterGeneric,
            ConcurrentDictionary<ITypeSymbol, string> typeNames,
            ConcurrentDictionary<INamedTypeSymbol, bool> requiredMembers)
        {
            var stuntName = symbol != null ? FormatType(symbol, typeNames) : "global::" + stunt.Name;
            var delegateType = stunt.Types[0].TypeKind == TypeKind.Delegate ? FormatType(stunt.Types[0], typeNames) : null;
            var unsafeInvoke = HasUnsafeInvoke(stunt.Types[0]);
            var within = (ISymbol?)symbol?.ContainingType ?? compilation.Assembly;

            var constructors = new List<string>(2);
            var singleParameterlessPublic = false;
            HashSet<string>? signatures = null;
            List<(string Signature, string Constructor)>? expanded = null;

            var ctors = symbol?.InstanceConstructors ?? BaseConstructors(compilation, stunt);
            for (var c = 0; c < ctors.Length; c++)
            {
                var constructor = ctors[c];
                if (constructor.MethodKind != MethodKind.Constructor || constructor.IsStatic)
                    continue;

                var accessibility = constructor.DeclaredAccessibility;
                if (symbol == null)
                {
                    if (!ScaffoldEmits(constructor, compilation))
                        continue;

                    // The scaffold republishes a callable base constructor as public when every
                    // parameter type is public, including a protected default constructor.
                    var allPublic = true;
                    var cp = constructor.Parameters;
                    for (var p = 0; p < cp.Length; p++)
                    {
                        if (!PublicParameter(cp[p].Type))
                        {
                            allPublic = false;
                            break;
                        }
                    }

                    accessibility = allPublic ? Accessibility.Public : Accessibility.Protected;
                }

                if (accessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal))
                    continue;

                var parameters = constructor.Parameters;
                var usable = true;
                for (var p = 0; p < parameters.Length; p++)
                {
                    var parameter = parameters[p];
                    if (parameter.RefKind is not (RefKind.None or RefKind.In) ||
                        parameter.Type.IsRefLikeType ||
                        parameter.Type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.Error ||
                        !compilation.IsSymbolAccessibleWithin(parameter.Type, within))
                    {
                        usable = false;
                        break;
                    }
                }

                if (!usable || IsObsoleteError(constructor) || RequiresMemberInitializer(constructor, requiredMembers))
                    continue;

                var parameterTypes = parameters.Length == 0 ? Array.Empty<string>() : new string[parameters.Length];
                for (var p = 0; p < parameters.Length; p++)
                    parameterTypes[p] = FormatType(parameters[p].Type, typeNames);

                var signature = parameterTypes.Length == 0 ? "" : string.Join(", ", parameterTypes);
                (signatures ??= new HashSet<string>(StringComparer.Ordinal)).Add(signature);
                if (parameters.Length == 0 && accessibility == Accessibility.Public)
                    singleParameterlessPublic = true;
                constructors.Add(BuildConstructor(stuntName, delegateType, unsafeInvoke, parameterTypes, extraArg: null));

                // Like C#, a params array can be omitted entirely, unless another constructor has that signature.
                if (parameters.Length > 0 && parameters[parameters.Length - 1] is { IsParams: true, Type: IArrayTypeSymbol array })
                {
                    var headLen = parameterTypes.Length - 1;
                    var head = headLen == 0 ? Array.Empty<string>() : new string[headLen];
                    if (headLen > 0)
                        Array.Copy(parameterTypes, head, headLen);
                    var headSig = headLen == 0 ? "" : string.Join(", ", head);
                    var emptyArray = "global::System.Array.Empty<" + FormatType(array.ElementType, typeNames) + ">()";
                    (expanded ??= new List<(string, string)>(1)).Add((headSig, BuildConstructor(stuntName, delegateType, unsafeInvoke, head, emptyArray)));
                }
            }

            if (expanded != null)
            {
                for (var i = 0; i < expanded.Count; i++)
                {
                    if (signatures!.Add(expanded[i].Signature))
                        constructors.Add(expanded[i].Constructor);
                }
            }

            if (constructors.Count == 0)
                return null;

            if (canRegisterGeneric && symbol == null && stunt.Types.Length == 1 && delegateType == null &&
                constructors.Count == 1 && singleParameterlessPublic)
            {
                var contractName = FormatType(stunt.Types[0], typeNames);
                var genericResult = new List<string>(stunt.Assemblies.Count);
                foreach (var assembly in stunt.Assemblies)
                {
                    var requester = assembly == assemblyName
                        ? SelfAssemblyToken
                        : SymbolDisplay.FormatLiteral(assembly, true);

                    genericResult.Add($"global::Stunts.CompiledStuntFactory.Register<{contractName}, {stuntName}>({generator}{requester}, static () => new {stuntName}());");
                }

                return genericResult;
            }

            var typesBuilder = new StringBuilder(64);
            typesBuilder.Append("new global::System.Type[] { ");
            for (var i = 0; i < stunt.Types.Length; i++)
            {
                if (i > 0)
                    typesBuilder.Append(", ");
                typesBuilder.Append("typeof(").Append(FormatType(stunt.Types[i], typeNames)).Append(')');
            }
            typesBuilder.Append(" }");
            var types = typesBuilder.ToString();

            var joinedConstructors = constructors.Count == 1 ? constructors[0] : string.Join(", ", constructors);
            var result = new List<string>(stunt.Assemblies.Count);
            foreach (var assembly in stunt.Assemblies)
            {
                var requester = assembly == assemblyName
                    ? (symbol == null ? SelfAssemblyToken : $"typeof({stuntName}).Assembly")
                    : SymbolDisplay.FormatLiteral(assembly, true);

                result.Add($"global::Stunts.CompiledStuntFactory.Register({generator}{requester}, typeof({stuntName}), {types}, {joinedConstructors});");
            }

            return result;
        }

        static string BuildConstructor(string stuntName, string? delegateType, bool unsafeInvoke, string[] parameterTypes, string? extraArg)
        {
            var sb = new StringBuilder(128);
            sb.Append("new global::Stunts.StuntConstructor(");
            if (parameterTypes.Length == 0)
            {
                sb.Append("global::System.Type.EmptyTypes");
            }
            else
            {
                sb.Append("new global::System.Type[] { ");
                for (var i = 0; i < parameterTypes.Length; i++)
                {
                    if (i > 0)
                        sb.Append(", ");
                    sb.Append("typeof(").Append(parameterTypes[i]).Append(')');
                }
                sb.Append(" }");
            }
            sb.Append(", args => ");
            if (unsafeInvoke)
                sb.Append("{ unsafe { return ");
            if (delegateType != null)
                sb.Append("new ").Append(delegateType).Append('(');
            sb.Append("new ").Append(stuntName).Append('(');
            for (var i = 0; i < parameterTypes.Length; i++)
            {
                if (i > 0)
                    sb.Append(", ");
                sb.Append('(').Append(parameterTypes[i]).Append(")args[").Append(i).Append(']');
            }
            if (extraArg != null)
            {
                if (parameterTypes.Length > 0)
                    sb.Append(", ");
                sb.Append(extraArg);
            }
            sb.Append(')');
            if (delegateType != null)
                sb.Append(".Invoke)");
            if (unsafeInvoke)
                sb.Append("; } }");
            sb.Append(')');
            return sb.ToString();
        }

        /// <summary>
        /// Emits the stunt definitions of the externally visible generic wrappers in the compilation,
        /// which <see cref="StuntClosure"/> reads to close them in referencing projects.
        /// </summary>
        public static string? Definitions(ProcessorContext context, StuntClosure closure, IEnumerable<IMethodSymbol> methods)
        {
            if (context.Compilation.GetTypeByMetadataName(StuntClosure.DefinitionAttributeName) == null)
                return null;

            var typeName = closure.DefinitionsTypeName;
            var separator = typeName.LastIndexOf('.');

            var assemblyName = context.Compilation.Assembly.Name;
            var members = new StringBuilder();
            var index = 0;
            foreach (var method in methods.Distinct<IMethodSymbol>(SymbolEqualityComparer.Default))
            {
                if (!method.IsGenericMethod || !IsExternallyVisible(method) ||
                    DocumentationCommentId.CreateDeclarationId(method) is not string id)
                    continue;

                var result = closure.GetDefinitions(method, context.CancellationToken);
                if (result.Error != StuntClosureError.None || result.IsLeaf)
                    continue;

                // The stunt definition of a method that just forwards its own type parameters is implied.
                if (result.Definitions.Length == 1 && result.Definitions[0].Assembly == assemblyName &&
                    result.Definitions[0].Types.SequenceEqual<ITypeSymbol>(method.TypeParameters.Cast<ITypeSymbol>(), SymbolEqualityComparer.Default))
                    continue;

                var typeParameters = string.Join(", ", method.TypeParameters.Select(parameter => parameter.Name));
                var constraints = Constraints(method.TypeParameters);
                foreach (var stuntDefinition in result.Definitions.Where(stuntDefinition => stuntDefinition.Types.All(IsPublic)))
                {
                    var parameters = string.Join(", ", stuntDefinition.Types.Select((type, i) => $"{type.ToDisplayString(TypeFormat)} p{i}"));
                    members
                        .Append("        [global::Stunts.StuntDefinition(").Append(SymbolDisplay.FormatLiteral(id, true)).Append(", ")
                        .Append(SymbolDisplay.FormatLiteral(stuntDefinition.Assembly, true)).Append(")]\n")
                        .Append("        public static void __Definition").Append(index++).Append('<').Append(typeParameters).Append(">(")
                        .Append(parameters).Append(')').Append(constraints).Append(" { }\n");
                }
            }

            if (members.Length == 0)
                return null;

            return new StringBuilder()
                .Append("// <auto-generated />\n")
                .Append("#nullable disable\n")
                .Append("namespace ").Append(typeName.Substring(0, separator)).Append('\n')
                .Append("{\n")
                .Append("    /// <summary>Describes the stunts created by the generic wrappers in this assembly.</summary>\n")
                .Append("    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]\n")
                .Append("    public static class ").Append(typeName.Substring(separator + 1)).Append('\n')
                .Append("    {\n")
                .Append(members)
                .Append("    }\n")
                .Append("}\n")
                .ToString();
        }

        static string Constraints(ImmutableArray<ITypeParameterSymbol> parameters)
        {
            var builder = new StringBuilder();
            foreach (var parameter in parameters)
            {
                var constraints = new List<string>();
                if (parameter.HasUnmanagedTypeConstraint)
                    constraints.Add("unmanaged");
                else if (parameter.HasValueTypeConstraint)
                    constraints.Add("struct");
                else if (parameter.HasReferenceTypeConstraint)
                    constraints.Add("class");
                else if (parameter.HasNotNullConstraint)
                    constraints.Add("notnull");

                // StuntDefinitions is public, so a non-public constraint type cannot appear in the clause.
                // The parameter types still carry the stunt definition.
                constraints.AddRange(parameter.ConstraintTypes.Where(IsPublic).Select(type => type.ToDisplayString(TypeFormat)));
                if (parameter.HasConstructorConstraint)
                    constraints.Add("new()");

                if (constraints.Count > 0)
                    builder.Append(" where ").Append(parameter.Name).Append(" : ").Append(string.Join(", ", constraints));
            }

            return builder.ToString();
        }

        static bool IsExternallyVisible(ISymbol symbol)
        {
            for (var current = symbol; current != null && current is not INamespaceSymbol; current = current.ContainingSymbol)
            {
                if (current.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal))
                    return false;
            }

            return true;
        }

        // An obsolete-as-error constructor can be declared, but the registration is not
        // itself obsolete, so calling it is CS0619. Required members make `new T(...)`
        // illegal unless the constructor is marked SetsRequiredMembers (CS9035).
        static bool IsObsoleteError(ISymbol symbol)
        {
            var attrs = symbol.GetAttributes();
            for (var i = 0; i < attrs.Length; i++)
            {
                var attribute = attrs[i];
                if (attribute.AttributeClass is { Name: "ObsoleteAttribute", ContainingType: null } type &&
                    type.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true } &&
                    attribute.ConstructorArguments.Length >= 2 &&
                    attribute.ConstructorArguments[1].Value is true)
                    return true;
            }

            return false;
        }

        static bool RequiresMemberInitializer(IMethodSymbol constructor, ConcurrentDictionary<INamedTypeSymbol, bool> cache)
        {
            if (HasSetsRequiredMembers(constructor))
                return false;

            return TypeHasRequiredMember(constructor.ContainingType, cache);
        }

        static bool TypeHasRequiredMember(INamedTypeSymbol? type, ConcurrentDictionary<INamedTypeSymbol, bool> cache)
        {
            if (type == null || type.SpecialType == SpecialType.System_Object)
                return false;

            return cache.GetOrAdd(type, t =>
            {
                var members = t.GetMembers();
                for (var i = 0; i < members.Length; i++)
                {
                    var member = members[i];
                    if (!member.IsStatic && IsRequiredMember(member))
                        return true;
                }

                return TypeHasRequiredMember(t.BaseType, cache);
            });
        }

        // `required` is a modifier. Source symbols expose it as IsRequired, while
        // metadata symbols also carry RequiredMemberAttribute.
        static bool IsRequiredMember(ISymbol member) => member switch
        {
            IFieldSymbol field => field.IsRequired || HasRequiredMemberAttribute(field),
            IPropertySymbol property => property.IsRequired || HasRequiredMemberAttribute(property),
            _ => false,
        };

        static bool HasSetsRequiredMembers(ISymbol symbol)
        {
            var attrs = symbol.GetAttributes();
            for (var i = 0; i < attrs.Length; i++)
            {
                if (attrs[i].AttributeClass is { Name: "SetsRequiredMembersAttribute", ContainingType: null } type &&
                    (IsNamespace(type.ContainingNamespace, "System", "Runtime", "CompilerServices") ||
                     IsNamespace(type.ContainingNamespace, "System", "Diagnostics", "CodeAnalysis")))
                    return true;
            }

            return false;
        }

        static bool HasRequiredMemberAttribute(ISymbol symbol)
        {
            var attrs = symbol.GetAttributes();
            for (var i = 0; i < attrs.Length; i++)
            {
                if (attrs[i].AttributeClass is { Name: "RequiredMemberAttribute", ContainingType: null } type &&
                    IsNamespace(type.ContainingNamespace, "System", "Runtime", "CompilerServices"))
                    return true;
            }

            return false;
        }

        static bool IsNamespace(INamespaceSymbol? ns, string a, string b, string c)
            => ns != null && ns.Name == c &&
               ns.ContainingNamespace is { Name: var mid } midNs && mid == b &&
               midNs.ContainingNamespace is { Name: var top, ContainingNamespace.IsGlobalNamespace: true } && top == a;

        static bool IsPublic(ITypeSymbol type) => type switch
        {
            ITypeParameterSymbol => true,
            IArrayTypeSymbol array => IsPublic(array.ElementType),
            IPointerTypeSymbol => false,
            INamedTypeSymbol named => named.TypeKind != TypeKind.Error &&
                named.DeclaredAccessibility == Accessibility.Public &&
                (named.ContainingType == null || IsPublic(named.ContainingType)) &&
                named.TypeArguments.All(IsPublic),
            _ => false,
        };
    }
}
