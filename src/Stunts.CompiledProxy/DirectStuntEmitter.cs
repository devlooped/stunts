using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Stunts.CodeAnalysis;
using Stunts.Processors;

namespace Stunts
{
    readonly struct DirectEmitResult
    {
        public DirectEmitResult(string? code, StuntCacheFlags flags, HashSet<INamedTypeSymbol> defaults)
            => (Code, Flags, Defaults) = (code, flags, defaults);

        public string? Code { get; }

        public StuntCacheFlags Flags { get; }

        public HashSet<INamedTypeSymbol> Defaults { get; }
    }

    sealed class DirectEmitCache
    {
        public readonly ConcurrentDictionary<ITypeSymbol, string> TypeNames = new(SymbolEqualityComparer.IncludeNullability);
        public readonly ConcurrentDictionary<ITypeSymbol, string> RuntimeTypeNames = new(SymbolEqualityComparer.Default);
        public readonly ConcurrentDictionary<ITypeSymbol, string> AotTypeNames = new(SymbolEqualityComparer.Default);
        public readonly ConcurrentDictionary<ITypeSymbol, string> BaseTypeNames = new(SymbolEqualityComparer.IncludeNullability);
        public readonly ConcurrentDictionary<INamedTypeSymbol, AttributeClassInfo> AttrInfo = new(SymbolEqualityComparer.Default);
    }

    readonly struct AttributeClassInfo
    {
        public AttributeClassInfo(bool skip, bool inherited, AttributeTargets validOn, bool isUnscopedRef, bool isParamArray, bool isIn, bool isOut, string formattedName)
            => (Skip, Inherited, ValidOn, IsUnscopedRef, IsParamArray, IsIn, IsOut, FormattedName)
             = (skip, inherited, validOn, isUnscopedRef, isParamArray, isIn, isOut, formattedName);

        public bool Skip { get; }
        public bool Inherited { get; }
        public AttributeTargets ValidOn { get; }
        public bool IsUnscopedRef { get; }
        public bool IsParamArray { get; }
        public bool IsIn { get; }
        public bool IsOut { get; }
        public string FormattedName { get; }
    }

    /// <summary>
    /// Emits complete stunt C# source text directly from Roslyn symbols for the standard
    /// built-in processor pipeline, avoiding intermediate syntax tree construction, derived
    /// compilation creation, semantic re-binding, and multiple AST rewrite passes.
    /// </summary>
    static class DirectStuntEmitter
    {
        enum HolderKind : byte
        {
            None = 0,
            StructRef = 1,
            PointerRef = 2,
        }

        const string PragmasText =
            "#nullable enable\n" +
            "#pragma warning disable CS8600, CS8601, CS8602, CS8603, CS8604, CS8605, CS8618, CS8619, CS8625, CS8765\n";

        const string SuppressTrimmingAttr =
            "[global::System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage(\"Trimming\", \"IL2026\", Justification = \"CompiledStuntFactory.Register preserves all members of registered stunts.\")]";

        static readonly SymbolDisplayFormat TypeFormat = new SymbolDisplayFormat(
            globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Included,
            typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
            genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
            miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

        static readonly SymbolDisplayFormat RuntimeTypeFormat = new SymbolDisplayFormat(
            globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Included,
            typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
            genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
            miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

        static readonly SymbolDisplayFormat BaseTypeFormat = new SymbolDisplayFormat(
            globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Included,
            typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
            genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
            miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

        static readonly SymbolDisplayFormat AotTypeFormat = SymbolDisplayFormat.FullyQualifiedFormat;

        static readonly HashSet<string> SkipAttributes = new HashSet<string>(StringComparer.Ordinal)
        {
            "System.ParamArrayAttribute",
            "System.Reflection.DefaultMemberAttribute",
            "System.Runtime.CompilerServices.AsyncStateMachineAttribute",
            "System.Runtime.CompilerServices.CompilerGeneratedAttribute",
            "System.Runtime.CompilerServices.DynamicAttribute",
            "System.Runtime.CompilerServices.ExtensionAttribute",
            "System.Runtime.CompilerServices.ExtensionMarkerAttribute",
            "System.Runtime.CompilerServices.IsByRefLikeAttribute",
            "System.Runtime.CompilerServices.IsReadOnlyAttribute",
            "System.Runtime.CompilerServices.IsUnmanagedAttribute",
            "System.Runtime.CompilerServices.IndexerNameAttribute",
            "System.Runtime.CompilerServices.IteratorStateMachineAttribute",
            "System.Runtime.CompilerServices.NativeIntegerAttribute",
            "System.Runtime.CompilerServices.NullableAttribute",
            "System.Runtime.CompilerServices.NullableContextAttribute",
            "System.Runtime.CompilerServices.ParamCollectionAttribute",
            "System.Runtime.CompilerServices.PreserveBaseOverridesAttribute",
            "System.Runtime.CompilerServices.RefSafetyRulesAttribute",
            "System.Runtime.CompilerServices.RequiredMemberAttribute",
            "System.Runtime.CompilerServices.RequiresLocationAttribute",
            "System.Runtime.CompilerServices.ScopedRefAttribute",
            "System.Runtime.CompilerServices.TupleElementNamesAttribute",
            "System.Runtime.InteropServices.ComImportAttribute",
            "System.Runtime.InteropServices.TypeIdentifierAttribute",
        };

        [ThreadStatic]
        static StringBuilder? cachedBuilder;

        [ThreadStatic]
        static DirectEmitCache? activeCache;

        static string? FastSpecialType(ITypeSymbol type, bool includeNullability)
        {
            if (includeNullability && type.NullableAnnotation == NullableAnnotation.Annotated && type.IsReferenceType)
            {
                return type.SpecialType switch
                {
                    SpecialType.System_Object => "object?",
                    SpecialType.System_String => "string?",
                    _ => null,
                };
            }

            return type.SpecialType switch
            {
                SpecialType.System_Object => "object",
                SpecialType.System_Void => "void",
                SpecialType.System_Boolean => "bool",
                SpecialType.System_Char => "char",
                SpecialType.System_SByte => "sbyte",
                SpecialType.System_Byte => "byte",
                SpecialType.System_Int16 => "short",
                SpecialType.System_UInt16 => "ushort",
                SpecialType.System_Int32 => "int",
                SpecialType.System_UInt32 => "uint",
                SpecialType.System_Int64 => "long",
                SpecialType.System_UInt64 => "ulong",
                SpecialType.System_Decimal => "decimal",
                SpecialType.System_Single => "float",
                SpecialType.System_Double => "double",
                SpecialType.System_String => "string",
                _ => null,
            };
        }

        static string FmtType(this ITypeSymbol type)
        {
            if (FastSpecialType(type, includeNullability: true) is string special)
                return special;
            var cache = activeCache;
            return cache != null
                ? cache.TypeNames.GetOrAdd(type, static t => SymbolDisplay.ToDisplayString(t, TypeFormat))
                : SymbolDisplay.ToDisplayString(type, TypeFormat);
        }

        static string FmtRuntime(this ITypeSymbol type)
        {
            if (FastSpecialType(type, includeNullability: false) is string special)
                return special;
            var cache = activeCache;
            return cache != null
                ? cache.RuntimeTypeNames.GetOrAdd(type, static t => SymbolDisplay.ToDisplayString(t, RuntimeTypeFormat))
                : SymbolDisplay.ToDisplayString(type, RuntimeTypeFormat);
        }

        static string FmtAot(this ITypeSymbol type)
        {
            if (FastSpecialType(type, includeNullability: false) is string special)
                return special;
            var cache = activeCache;
            return cache != null
                ? cache.AotTypeNames.GetOrAdd(type, static t => SymbolDisplay.ToDisplayString(t, AotTypeFormat))
                : SymbolDisplay.ToDisplayString(type, AotTypeFormat);
        }

        static string FmtBase(this ITypeSymbol type)
        {
            var cache = activeCache;
            return cache != null
                ? cache.BaseTypeNames.GetOrAdd(type, static t => SymbolDisplay.ToDisplayString(t, BaseTypeFormat))
                : SymbolDisplay.ToDisplayString(type, BaseTypeFormat);
        }

        static bool IsNamespace(INamespaceSymbol? ns, string a)
            => ns is { Name: var name, ContainingNamespace.IsGlobalNamespace: true } && name == a;

        static bool IsNamespace(INamespaceSymbol? ns, string a, string b)
            => ns is { Name: var leaf } && leaf == b && IsNamespace(ns.ContainingNamespace, a);

        static bool IsNamespace(INamespaceSymbol? ns, string a, string b, string c)
            => ns is { Name: var leaf } && leaf == c && IsNamespace(ns.ContainingNamespace, a, b);

        static StringBuilder AcquireBuilder()
        {
            var sb = cachedBuilder;
            if (sb != null)
            {
                cachedBuilder = null;
                sb.Clear();
                return sb;
            }

            return new StringBuilder(4096);
        }

        static string ReleaseBuilder(StringBuilder sb)
        {
            var text = sb.ToString();
            if (sb.Capacity <= 256 * 1024)
            {
                sb.Clear();
                cachedBuilder = sb;
            }

            return text;
        }

        const int BuiltInFixupMask = (1 << 3) | (1 << 4) | (1 << 5) | (1 << 6) | (1 << 7) | (1 << 8);
        const int AllBuiltInsMask = (1 << 9) - 1;

        /// <summary>
        /// Checks whether <paramref name="processors"/> is the standard built-in pipeline,
        /// optionally with additional <see cref="DefaultImports"/> processors and trailing
        /// <see cref="SyntaxOnlyProcessorAttribute"/> processors in <see cref="ProcessorPhase.Fixup"/>,
        /// that <see cref="DirectStuntEmitter"/> can emit without running the full AST pipeline.
        /// </summary>
        public static bool CanEmit(
            ImmutableArray<ISyntaxProcessor> processors,
            out string[] defaultImports,
            out ImmutableArray<ISyntaxProcessor> postFixups)
        {
            defaultImports = Array.Empty<string>();
            postFixups = ImmutableArray<ISyntaxProcessor>.Empty;
            if (processors.Length < 9)
                return false;

            var mask = 0;
            List<string>? mergedImports = null;
            ImmutableArray<ISyntaxProcessor>.Builder? extraFixups = null;

            foreach (var processor in processors)
            {
                var type = processor.GetType();
                if (type == typeof(DefaultImports))
                {
                    var namespaces = ((DefaultImports)processor).Namespaces;
                    if ((mask & (1 << 0)) == 0)
                    {
                        mask |= 1 << 0;
                        defaultImports = namespaces;
                    }
                    else if (namespaces is { Length: > 0 })
                    {
                        if (mergedImports == null)
                        {
                            mergedImports = new List<string>(defaultImports.Length + namespaces.Length);
                            mergedImports.AddRange(defaultImports);
                        }
                        mergedImports.AddRange(namespaces);
                    }

                    continue;
                }

                int bit;
                if (type == typeof(MemberScaffold))
                    bit = 1 << 1;
                else if (type == typeof(CSharpRewrite))
                    bit = 1 << 2;
                else if (type == typeof(CSharpStunt))
                    bit = 1 << 3;
                else if (type == typeof(CSharpAot))
                    bit = 1 << 4;
                else if (type == typeof(CSharpGenerated))
                    bit = 1 << 5;
                else if (type == typeof(FixupImports))
                    bit = 1 << 6;
                else if (type == typeof(CSharpFileHeader))
                    bit = 1 << 7;
                else if (type == typeof(CSharpPragmas))
                    bit = 1 << 8;
                else
                {
                    if (processor.Phase != ProcessorPhase.Fixup ||
                        (mask & BuiltInFixupMask) != BuiltInFixupMask ||
                        !type.IsDefined(typeof(SyntaxOnlyProcessorAttribute), inherit: false))
                    {
                        defaultImports = Array.Empty<string>();
                        postFixups = ImmutableArray<ISyntaxProcessor>.Empty;
                        return false;
                    }

                    (extraFixups ??= ImmutableArray.CreateBuilder<ISyntaxProcessor>()).Add(processor);
                    continue;
                }

                if ((mask & bit) != 0)
                {
                    defaultImports = Array.Empty<string>();
                    postFixups = ImmutableArray<ISyntaxProcessor>.Empty;
                    return false;
                }

                mask |= bit;
            }

            if (mask != AllBuiltInsMask)
            {
                defaultImports = Array.Empty<string>();
                postFixups = ImmutableArray<ISyntaxProcessor>.Empty;
                return false;
            }

            if (mergedImports != null)
                defaultImports = mergedImports.ToArray();
            if (extraFixups != null)
                postFixups = extraFixups.ToImmutable();

            return true;
        }

        /// <summary>
        /// Emits a stunt directly from symbols, or returns <see langword="null"/> when a rare
        /// edge case (such as ambiguous diamond DIMs or base-class implicit interface matching)
        /// should fall back to <see cref="SyntaxProcessorDriver"/>.
        /// </summary>
        public static DirectEmitResult? TryEmit(
            ProcessorContext context,
            NamingConvention naming,
            INamedTypeSymbol[] candidate,
            string shortName,
            string[] defaultImports,
            bool canAnnotateAot,
            LanguageVersion languageVersion,
            INamedTypeSymbol objectType,
            DirectEmitCache? emitCache = null)
        {
            var prevCache = activeCache;
            activeCache = emitCache;
            try
            {
                var assembly = context.Compilation.Assembly;
                var (baseType, implementedInterfaces) = candidate.ValidateGeneratorTypes();
                var delegateStunt = baseType?.TypeKind == TypeKind.Delegate;
                var effectiveBase = delegateStunt ? objectType : (baseType ?? objectType);

                // Accessible instance constructors.
                var constructors = new List<IMethodSymbol>();
                foreach (var ctor in effectiveBase.InstanceConstructors)
                {
                    if (ctor.MethodKind == MethodKind.Constructor && !ctor.IsStatic && Accessible(ctor, assembly))
                        constructors.Add(ctor);
                }

                if (!delegateStunt && constructors.Count == 0)
                    return new DirectEmitResult(null, StuntCacheFlags.NoConstructor, new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default));

                // Discover overridable members and virtual events from effectiveBase.
                var overridables = GetOverridableMembers(effectiveBase, assembly, out var virtualEvents);

                // Discover unimplemented interface members and default interface implementations.
                var unimplemented = new List<ISymbol>();
                var defaultImplMembers = new List<(ISymbol Member, INamedTypeSymbol Provider)>();
                if (!delegateStunt)
                {
                    if (!TryResolveInterfaces(baseType, implementedInterfaces, unimplemented, defaultImplMembers))
                        return null;
                }

                // Bail to SyntaxProcessorDriver if an indexer uses ref-struct/pointer/ref/out/in
                // so its rare edge-case semantics match CSharpRewrite identically.
                if (HasComplexIndexer(overridables) || HasComplexIndexer(unimplemented) ||
                    defaultImplMembers.Any(pair => pair.Member is IPropertySymbol { IsIndexer: true } prop && IsComplexIndexer(prop)))
                    return null;

                var stuntDispatch = !delegateStunt
                    ? context.Compilation.GetTypeByMetadataName(WellKnownTypes.StuntDispatch)
                    : null;
                var hasCompactDispatch = stuntDispatch != null &&
                    context.Compilation.IsSymbolAccessibleWithin(stuntDispatch, assembly);
                var canUseCompactRefOut = hasCompactDispatch && stuntDispatch!.GetMembers("Invoke").Length > 0;
                var canUseCompactForwardHelpers = hasCompactDispatch && stuntDispatch!.GetMembers("Arg0").Length > 0;
                var canUseCompactExtract = hasCompactDispatch && stuntDispatch!.GetMembers("ExtractValue").Length > 0;
                var behaviorPipeline = hasCompactDispatch
                    ? context.Compilation.GetTypeByMetadataName("Stunts.BehaviorPipeline")
                    : null;
                var canUseDirectTarget = behaviorPipeline != null &&
                    behaviorPipeline.GetMembers("DirectTarget").Length > 0 &&
                    behaviorPipeline.GetMembers("GetDirectTarget").Length > 0;
                var canUseCompactClass = hasCompactDispatch && baseType != null &&
                    context.Compilation.GetTypeByMetadataName("Stunts.StuntMethod") is INamedTypeSymbol stuntMethod &&
                    context.Compilation.IsSymbolAccessibleWithin(stuntMethod, assembly) &&
                    stuntMethod.GetMembers("Create").OfType<IMethodSymbol>()
                        .Any(m => m.Parameters.Length >= 5 && m.Parameters[3].Type.SpecialType == SpecialType.System_Boolean);
                var canUseCompactDispatch = hasCompactDispatch && (baseType == null || canUseCompactClass);

                var emitter = new Emitter(
                    context, naming, candidate, baseType, implementedInterfaces, delegateStunt,
                    canUseCompactDispatch, canUseCompactRefOut, canUseCompactForwardHelpers, canUseCompactExtract, canUseDirectTarget,
                    effectiveBase, shortName, defaultImports, canAnnotateAot, languageVersion,
                    constructors, overridables, virtualEvents, unimplemented, defaultImplMembers);
                return emitter.Emit();
            }
            finally
            {
                activeCache = prevCache;
            }
        }

        /// <summary>
        /// Emits a <c>DefaultIFoo</c> default-interface-implementation helper directly from
        /// symbols, or returns <see langword="null"/> if it should fall back to
        /// <see cref="DefaultImplementation.Driver"/>.
        /// </summary>
        public static string? TryEmitDefaultImplementation(
            ProcessorContext context,
            INamedTypeSymbol iface,
            LanguageVersion languageVersion,
            DirectEmitCache? emitCache = null)
        {
            var prevCache = activeCache;
            activeCache = emitCache;
            try
            {
                var unimplemented = new List<ISymbol>();
                var defaultImplMembers = new List<(ISymbol Member, INamedTypeSymbol Provider)>();
                if (!TryResolveInterfaces(null, ImmutableArray.Create(iface), unimplemented, defaultImplMembers))
                    return null;

                var assembly = context.Compilation.Assembly;
                var naming = context.NamingConvention;
                var ns = naming.GetNamespace(new[] { iface });
                var name = DefaultImplementation.Name(context, iface);
                var fullName = ns + "." + name;
                var ifaceType = iface.FmtType();

                var sb = AcquireBuilder();
                sb.Append(CSharpFileHeader.HeaderText);
                sb.Append(PragmasText);
                sb.Append("using System.Runtime.CompilerServices;\n");
                sb.Append("namespace ").Append(ns).Append("\n{\n");
                sb.Append("    [CompilerGenerated]\n    ");
                sb.Append(IsPublicType(iface) ? "public" : "internal");
                sb.Append(" class ").Append(name).Append(" : ").Append(ifaceType).Append("\n    {\n");
                sb.Append("        [CompilerGenerated]\n        public static ").Append(ifaceType)
                    .Append(" ").Append(DefaultImplementation.InstanceName)
                    .Append(" { get; } = new global::").Append(fullName).Append("();\n");

                var generated = new Dictionary<string, ISymbol>(StringComparer.Ordinal);
                foreach (var member in unimplemented)
                {
                    var explicitIface = Collides(member, generated);
                    EmitThrowStub(sb, member, explicitIface, assembly, languageVersion);
                }

                sb.Append("    }\n}\n");
                return ReleaseBuilder(sb);
            }
            finally
            {
                activeCache = prevCache;
            }
        }

        static void EmitThrowStub(StringBuilder sb, ISymbol member, INamedTypeSymbol? explicitInterface, IAssemblySymbol assembly, LanguageVersion languageVersion)
        {
            if (member is IMethodSymbol method)
            {
                EmitMemberAttributes(sb, "        ", method, AttributeTargets.Method, assembly, includeInherited: true);
                EmitReturnAttributes(sb, "        ", method, assembly);
                sb.Append("        [CompilerGenerated]\n        ");
                var isUnsafe = UsesPointerType(method.ReturnType) || method.Parameters.Any(p => UsesPointerType(p.Type));
                EmitModifiers(sb, method, isOverride: false, explicitInterface != null, assembly, isUnsafe);
                EmitReturnType(sb, method.ReturnType, method);
                sb.Append(' ');
                if (explicitInterface != null)
                    sb.Append(explicitInterface.FmtType()).Append('.');
                sb.Append(EscapeIdentifier(method.Name));
                if (method.TypeParameters.Length > 0)
                {
                    sb.Append('<');
                    for (var i = 0; i < method.TypeParameters.Length; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        sb.Append(EscapeIdentifier(method.TypeParameters[i].Name));
                    }
                    sb.Append('>');
                }
                sb.Append('(');
                EmitParameterList(sb, method.Parameters, assembly, languageVersion);
                sb.Append(')');
                if (method.TypeParameters.Length > 0)
                    EmitConstraints(sb, method, inherited: explicitInterface != null, languageVersion);
                sb.Append(" => throw new global::System.NotImplementedException();\n");
            }
            else if (member is IPropertySymbol property)
            {
                EmitPropertyAttributes(sb, "        ", property, stuntAssembly: assembly, assembly);
                if (property.IsIndexer && property.MetadataName != "Item" && explicitInterface == null)
                    sb.Append("        [global::System.Runtime.CompilerServices.IndexerNameAttribute(")
                        .Append(SymbolDisplay.FormatLiteral(property.MetadataName, true)).Append(")]\n");
                sb.Append("        [CompilerGenerated]\n        ");
                var isUnsafe = UsesPointerType(property.Type) || property.Parameters.Any(p => UsesPointerType(p.Type));
                EmitModifiers(sb, property, isOverride: false, explicitInterface != null, assembly, isUnsafe);
                EmitReturnType(sb, property.Type, property.GetMethod);
                sb.Append(' ');
                if (explicitInterface != null)
                    sb.Append(explicitInterface.FmtType()).Append('.');
                if (property.IsIndexer)
                {
                    sb.Append("this[");
                    EmitParameterList(sb, property.Parameters, assembly, languageVersion);
                    sb.Append(']');
                }
                else
                {
                    sb.Append(EscapeIdentifier(property.Name));
                }
                sb.Append(" { ");
                if (property.GetMethod != null && ImplementableAccessor(property.GetMethod, assembly))
                {
                    EmitInlineAttributes(sb, property.GetMethod, AttributeTargets.Method, assembly, includeInherited: true);
                    sb.Append("get => ");
                    if (property.GetMethod.ReturnsByRef || property.GetMethod.ReturnsByRefReadonly)
                        sb.Append("ref ");
                    sb.Append("throw new global::System.NotImplementedException(); ");
                }
                if (property.SetMethod != null && ImplementableAccessor(property.SetMethod, assembly))
                {
                    EmitInlineAttributes(sb, property.SetMethod, AttributeTargets.Method, assembly, includeInherited: true);
                    sb.Append(property.SetMethod.IsInitOnly ? "init" : "set");
                    sb.Append(" => throw new global::System.NotImplementedException(); ");
                }
                sb.Append("}\n");
            }
            else if (member is IEventSymbol ev)
            {
                EmitMemberAttributes(sb, "        ", ev, AttributeTargets.Event, assembly, includeInherited: true);
                sb.Append("        [CompilerGenerated]\n        ");
                EmitModifiers(sb, ev, isOverride: false, explicitInterface != null, assembly, UsesPointerType(ev.Type));
                sb.Append("event ").Append(ev.Type.FmtType()).Append(' ');
                if (explicitInterface != null)
                    sb.Append(explicitInterface.FmtType()).Append('.');
                sb.Append(EscapeIdentifier(ev.Name)).Append(" { ");
                if (ev.AddMethod != null)
                    EmitInlineAttributes(sb, ev.AddMethod, AttributeTargets.Method, assembly, includeInherited: true);
                sb.Append("add { } ");
                if (ev.RemoveMethod != null)
                    EmitInlineAttributes(sb, ev.RemoveMethod, AttributeTargets.Method, assembly, includeInherited: true);
                sb.Append("remove { } }\n");
            }
        }

        static bool HasComplexIndexer(List<ISymbol> members)
        {
            for (var i = 0; i < members.Count; i++)
            {
                if (members[i] is IPropertySymbol { IsIndexer: true } prop && IsComplexIndexer(prop))
                    return true;
            }
            return false;
        }

        static bool IsComplexIndexer(IPropertySymbol prop)
        {
            if (GetHolder(prop.Type) != HolderKind.None)
                return true;
            foreach (var p in prop.Parameters)
            {
                if (GetHolder(p.Type) != HolderKind.None || p.RefKind != RefKind.None)
                    return true;
            }
            return false;
        }

        static bool TryResolveInterfaces(
            INamedTypeSymbol? baseType,
            ImmutableArray<INamedTypeSymbol> implementedInterfaces,
            List<ISymbol> unimplemented,
            List<(ISymbol Member, INamedTypeSymbol Provider)> defaults)
        {
            // Case 1: Single class stunt with no extra interfaces.
            if (baseType != null && implementedInterfaces.Length == 0)
            {
                if (baseType.AllInterfaces.IsEmpty)
                    return true;

                // Only interfaces explicitly listed on the stunt contribute DIMs, so defaults is empty.
                // For abstract classes (or unusual IL), check for any unimplemented interface members.
                if (!baseType.IsAbstract)
                    return true;

                var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
                var ifaces = baseType.AllInterfaces.Length <= 1
                    ? (IEnumerable<INamedTypeSymbol>)baseType.AllInterfaces
                    : baseType.AllInterfaces.OrderByDescending(i => i.AllInterfaces.Length);
                foreach (var iface in ifaces)
                {
                    foreach (var member in iface.GetMembers())
                    {
                        if (!IsImplementableInterfaceMember(member))
                            continue;
                        if (baseType.FindImplementationForInterfaceMember(member) != null)
                            continue;
                        if (seen.Add(member))
                            unimplemented.Add(member);
                    }
                }
                return true;
            }

            // Case 2: Class base + additional interfaces.
            if (baseType != null && implementedInterfaces.Length > 0)
            {
                // If any added interface is already on baseType, or baseType has a public member
                // that might implicitly implement an added interface member, fall back to Roslyn:
                // only FindImplementationForInterfaceMember on the scaffolded stunt decides whether the
                // base keeps the mapping or MemberScaffold implements the member explicitly because the
                // base member cannot be overridden (GetInterfaceMembersOverBase). Only public instance
                // members implement interface members implicitly, so every such mapping falls back.
                var baseIfaces = new HashSet<INamedTypeSymbol>(baseType.AllInterfaces, SymbolEqualityComparer.Default);
                var addedAll = CollectInterfaces(implementedInterfaces);
                foreach (var iface in addedAll)
                {
                    if (baseIfaces.Contains(iface))
                        return false;
                }

                var basePublicMemberNames = new HashSet<string>(StringComparer.Ordinal);
                for (var cur = baseType; cur != null; cur = cur.BaseType)
                {
                    foreach (var m in cur.GetMembers())
                    {
                        if (!m.IsStatic && m.DeclaredAccessibility == Accessibility.Public)
                            basePublicMemberNames.Add(m.Name);
                    }
                }

                foreach (var iface in addedAll)
                {
                    foreach (var m in iface.GetMembers())
                    {
                        if (IsImplementableInterfaceMember(m) && basePublicMemberNames.Contains(m.Name))
                            return false;
                    }
                }

                // Resolve unimplemented on baseType itself (if abstract) + all added interfaces.
                var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
                if (baseType.IsAbstract && !baseType.AllInterfaces.IsEmpty)
                {
                    foreach (var iface in baseType.AllInterfaces.OrderByDescending(i => i.AllInterfaces.Length))
                    {
                        foreach (var member in iface.GetMembers())
                        {
                            if (IsImplementableInterfaceMember(member) &&
                                baseType.FindImplementationForInterfaceMember(member) == null &&
                                seen.Add(member))
                                unimplemented.Add(member);
                        }
                    }
                }

                return ResolvePureInterfaces(addedAll, unimplemented, defaults, seen);
            }

            // Case 3: Pure interface stunt (baseType == null).
            var allIfaces = CollectInterfaces(implementedInterfaces);
            return ResolvePureInterfaces(allIfaces, unimplemented, defaults, new HashSet<ISymbol>(SymbolEqualityComparer.Default));
        }

        static List<INamedTypeSymbol> CollectInterfaces(ImmutableArray<INamedTypeSymbol> roots)
        {
            if (roots.Length == 1 && roots[0].AllInterfaces.IsEmpty)
                return new List<INamedTypeSymbol>(1) { roots[0] };

            var set = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            var list = new List<INamedTypeSymbol>();
            foreach (var root in roots)
            {
                if (set.Add(root))
                    list.Add(root);
                foreach (var inherited in root.AllInterfaces)
                {
                    if (set.Add(inherited))
                        list.Add(inherited);
                }
            }

            if (list.Count > 1)
                list.Sort(static (a, b) => b.AllInterfaces.Length.CompareTo(a.AllInterfaces.Length));

            return list;
        }

        static bool ResolvePureInterfaces(
            List<INamedTypeSymbol> allIfaces,
            List<ISymbol> unimplemented,
            List<(ISymbol Member, INamedTypeSymbol Provider)> defaults,
            HashSet<ISymbol> seenUnimplemented)
        {
            Dictionary<ISymbol, List<(ISymbol Impl, INamedTypeSymbol Declaring)>>? explicitOverrides = null;
            for (var i = 0; i < allIfaces.Count; i++)
            {
                var iface = allIfaces[i];
                foreach (var member in iface.GetMembers())
                {
                    if (member.IsStatic || member.IsImplicitlyDeclared)
                        continue;

                    var targets = ExplicitImplementations(member);
                    if (targets.IsDefaultOrEmpty)
                        continue;

                    explicitOverrides ??= new Dictionary<ISymbol, List<(ISymbol, INamedTypeSymbol)>>(SymbolEqualityComparer.Default);
                    foreach (var target in targets)
                    {
                        if (!explicitOverrides.TryGetValue(target, out var list))
                            explicitOverrides[target] = list = new List<(ISymbol, INamedTypeSymbol)>(1);
                        list.Add((member, iface));
                    }
                }
            }

            var seenDefaults = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            for (var i = 0; i < allIfaces.Count; i++)
            {
                var iface = allIfaces[i];
                foreach (var member in iface.GetMembers())
                {
                    if (!IsImplementableInterfaceMember(member))
                        continue;

                    if (IsImplementedByObject(member))
                    {
                        if (!member.IsAbstract || (explicitOverrides != null && explicitOverrides.ContainsKey(member)))
                            return false;
                        continue;
                    }

                    // Partially abstract properties/events (one accessor has a default, the other is abstract)
                    // fall back to Roslyn so FindImplementationForInterfaceMember decides cleanly.
                    if (member is IPropertySymbol prop && prop.IsAbstract &&
                        (prop.GetMethod is { IsAbstract: false } || prop.SetMethod is { IsAbstract: false }))
                        return false;
                    if (member is IEventSymbol ev && ev.IsAbstract &&
                        (ev.AddMethod is { IsAbstract: false } || ev.RemoveMethod is { IsAbstract: false }))
                        return false;

                    if (explicitOverrides != null && explicitOverrides.TryGetValue(member, out var overrides))
                    {
                        if (!TryPickMostDerived(overrides, out var winner))
                            return false;

                        if (winner.Impl.IsAbstract)
                            return false;

                        if (member.DeclaredAccessibility == Accessibility.Public && (member.IsVirtual || member.IsAbstract) &&
                            seenDefaults.Add(member))
                            defaults.Add((member, winner.Declaring));
                        continue;
                    }

                    if (!member.IsAbstract)
                    {
                        if (member.DeclaredAccessibility == Accessibility.Public && member.IsVirtual &&
                            seenDefaults.Add(member))
                            defaults.Add((member, iface));
                    }
                    else if (seenUnimplemented.Add(member))
                    {
                        unimplemented.Add(member);
                    }
                }
            }

            return true;
        }

        static bool TryPickMostDerived(List<(ISymbol Impl, INamedTypeSymbol Declaring)> overrides, out (ISymbol Impl, INamedTypeSymbol Declaring) winner)
        {
            if (overrides.Count == 1)
            {
                winner = overrides[0];
                return true;
            }

            for (var i = 0; i < overrides.Count; i++)
            {
                var candidate = overrides[i].Declaring;
                var dominatesAll = true;
                for (var j = 0; j < overrides.Count; j++)
                {
                    if (i == j)
                        continue;
                    if (!candidate.AllInterfaces.Contains(overrides[j].Declaring, SymbolEqualityComparer.Default))
                    {
                        dominatesAll = false;
                        break;
                    }
                }

                if (dominatesAll)
                {
                    winner = overrides[i];
                    return true;
                }
            }

            winner = default;
            return false;
        }

        static bool IsImplementedByObject(ISymbol member)
        {
            if (member is not IMethodSymbol { Arity: 0, DeclaredAccessibility: Accessibility.Public } method)
                return false;

            return method.Name switch
            {
                nameof(object.Equals) => method.ReturnType.SpecialType == SpecialType.System_Boolean &&
                    method.Parameters.Length == 1 &&
                    method.Parameters[0].RefKind == RefKind.None &&
                    method.Parameters[0].Type.SpecialType == SpecialType.System_Object,
                nameof(object.GetHashCode) => method.ReturnType.SpecialType == SpecialType.System_Int32 &&
                    method.Parameters.Length == 0,
                nameof(object.ToString) => method.ReturnType.SpecialType == SpecialType.System_String &&
                    method.Parameters.Length == 0,
                nameof(object.GetType) => method.Parameters.Length == 0 &&
                    method.ReturnType is INamedTypeSymbol { Name: "Type", Arity: 0, ContainingType: null } ret &&
                    ret.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true },
                _ => false,
            };
        }

        static bool IsImplementableInterfaceMember(ISymbol member)
        {
            if (member is not (IMethodSymbol or IPropertySymbol or IEventSymbol) ||
                member.IsStatic || member.IsImplicitlyDeclared || !ExplicitImplementations(member).IsDefaultOrEmpty)
                return false;
            if (member is IMethodSymbol method && method.MethodKind != MethodKind.Ordinary)
                return false;
            return true;
        }

        static ImmutableArray<ISymbol> ExplicitImplementations(ISymbol member) => member switch
        {
            IMethodSymbol m when m.ExplicitInterfaceImplementations.Length > 0 => m.ExplicitInterfaceImplementations.CastArray<ISymbol>(),
            IPropertySymbol p when p.ExplicitInterfaceImplementations.Length > 0 => p.ExplicitInterfaceImplementations.CastArray<ISymbol>(),
            IEventSymbol e when e.ExplicitInterfaceImplementations.Length > 0 => e.ExplicitInterfaceImplementations.CastArray<ISymbol>(),
            _ => default,
        };

        // Mirrors INamedTypeSymbolExtensions.GetOverridableMembers without needing a derived stunt symbol.
        static List<ISymbol> GetOverridableMembers(INamedTypeSymbol baseType, IAssemblySymbol assembly, out HashSet<string>? virtualEvents)
        {
            virtualEvents = null;
            var bases = new List<INamedTypeSymbol>();
            for (var current = baseType; current != null; current = current.BaseType)
                bases.Add(current);

            var ordered = new List<ISymbol>();
            var active = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            var byName = new Dictionary<string, List<ISymbol>>(StringComparer.Ordinal);

            for (var i = bases.Count - 1; i >= 0; i--)
            {
                var type = bases[i];
                RemoveOverridden(active, byName, type);
                RemoveCollisions(active, byName, type);
                foreach (var member in type.GetMembers())
                {
                    if (member is IEventSymbol ev && ev.IsVirtual && !ev.IsAbstract)
                        (virtualEvents ??= new HashSet<string>(StringComparer.Ordinal)).Add(ev.Name);

                    if (!IsOverridable(member, assembly) || !active.Add(member))
                        continue;

                    ordered.Add(member);
                    if (!byName.TryGetValue(member.Name, out var list))
                        byName[member.Name] = list = new List<ISymbol>(1);
                    list.Add(member);
                }
            }

            var isRecord = baseType.IsRecord;
            var result = new List<ISymbol>(active.Count);
            for (var i = 0; i < ordered.Count; i++)
            {
                var member = ordered[i];
                if (active.Contains(member) && (!isRecord || !IsRecordSynthesizedMember(member, bases)))
                    result.Add(member);
            }

            return result;
        }

        // Derived record classes automatically synthesize overrides for these members;
        // emitting them again would collide with CS0111.
        static bool IsRecordSynthesizedMember(ISymbol member, List<INamedTypeSymbol> bases)
        {
            if (member is IPropertySymbol prop)
                return prop.Name == "EqualityContract" && prop.Parameters.Length == 0;

            if (member is not IMethodSymbol { Arity: 0 } method)
                return false;

            switch (method.Name)
            {
                case nameof(object.GetHashCode):
                case nameof(object.ToString):
                    return method.Parameters.Length == 0;
                case "PrintMembers":
                    return method.Parameters.Length == 1 &&
                        method.Parameters[0].Type is INamedTypeSymbol { Name: "StringBuilder", Arity: 0, ContainingType: null } sb &&
                        IsNamespace(sb.ContainingNamespace, "System", "Text");
                case nameof(object.Equals):
                    if (method.Parameters.Length != 1)
                        return false;
                    var paramType = method.Parameters[0].Type;
                    if (paramType.SpecialType == SpecialType.System_Object)
                        return true;
                    for (var i = 0; i < bases.Count; i++)
                    {
                        if (bases[i].IsRecord && SymbolEqualityComparer.Default.Equals(bases[i], paramType))
                            return true;
                    }
                    return false;
                default:
                    return false;
            }
        }

        static bool IsOverridable(ISymbol member, IAssemblySymbol assembly)
        {
            if (member.IsStatic || member.IsSealed)
                return false;
            if (!member.IsAbstract && !member.IsVirtual && !member.IsOverride)
                return false;
            if (!Accessible(member, assembly))
                return false;
            if (member is IMethodSymbol method)
                return method.MethodKind == MethodKind.Ordinary && method.CanBeReferencedByName;
            return member is IPropertySymbol or IEventSymbol;
        }

        static void RemoveOverridden(HashSet<ISymbol> active, Dictionary<string, List<ISymbol>> byName, INamedTypeSymbol type)
        {
            foreach (var member in type.GetMembers())
            {
                var overridden = member switch
                {
                    IMethodSymbol m => (ISymbol?)m.OverriddenMethod,
                    IPropertySymbol p => p.OverriddenProperty,
                    IEventSymbol e => e.OverriddenEvent,
                    _ => null,
                };
                if (overridden != null && active.Remove(overridden) &&
                    byName.TryGetValue(overridden.Name, out var list))
                    list.Remove(overridden);
            }
        }

        static void RemoveCollisions(HashSet<ISymbol> active, Dictionary<string, List<ISymbol>> byName, INamedTypeSymbol type)
        {
            foreach (var member in type.GetMembers())
            {
                if (member.IsImplicitlyDeclared || !byName.TryGetValue(member.Name, out var candidates))
                    continue;
                for (var i = candidates.Count - 1; i >= 0; i--)
                {
                    if (SameSignature(member, candidates[i]) && active.Remove(candidates[i]))
                        candidates.RemoveAt(i);
                }
            }
        }

        static bool SameSignature(ISymbol left, ISymbol right)
        {
            if (left.Name != right.Name)
                return false;
            if (left.Kind != right.Kind)
                return true;
            if (left is IPropertySymbol lp && right is IPropertySymbol rp)
            {
                if (!lp.IsIndexer && !rp.IsIndexer)
                    return true;
                if (lp.IsIndexer != rp.IsIndexer)
                    return false;
                return SameParameters(lp.Parameters, rp.Parameters);
            }
            if (left is not IMethodSymbol lm || right is not IMethodSymbol rm)
                return true;
            if (lm.TypeParameters.Length != rm.TypeParameters.Length)
                return false;
            return SameParameters(lm.Parameters, rm.Parameters);
        }

        static bool SameParameters(ImmutableArray<IParameterSymbol> left, ImmutableArray<IParameterSymbol> right)
        {
            if (left.Length != right.Length)
                return false;
            for (var i = 0; i < left.Length; i++)
            {
                if ((left[i].RefKind == RefKind.None) != (right[i].RefKind == RefKind.None))
                    return false;
                if (!SymbolEqualityComparer.Default.Equals(left[i].Type, right[i].Type))
                    return false;
            }
            return true;
        }

        static bool Accessible(ISymbol member, IAssemblySymbol assembly)
            => member.DeclaredAccessibility switch
            {
                Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal => true,
                Accessibility.Internal => member.ContainingAssembly.GivesAccessTo(assembly),
                Accessibility.ProtectedAndInternal => SymbolEqualityComparer.Default.Equals(member.ContainingAssembly, assembly),
                _ => false,
            };

        static bool ImplementableAccessor(IMethodSymbol accessor, IAssemblySymbol assembly)
            => accessor.ContainingType.TypeKind == TypeKind.Interface && accessor.IsAbstract || OverridableAccessor(accessor, assembly);

        static bool OverridableAccessor(IMethodSymbol accessor, IAssemblySymbol assembly)
            => accessor.DeclaredAccessibility switch
            {
                Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal => true,
                Accessibility.Internal or Accessibility.ProtectedAndInternal => SymbolEqualityComparer.Default.Equals(accessor.ContainingAssembly, assembly),
                _ => false,
            };

        static bool IsPublicType(ITypeSymbol type) => type switch
        {
            IArrayTypeSymbol array => IsPublicType(array.ElementType),
            INamedTypeSymbol named => named.DeclaredAccessibility == Accessibility.Public &&
                (named.ContainingType == null || IsPublicType(named.ContainingType)) &&
                named.TypeArguments.All(IsPublicType),
            _ => true,
        };

        static bool PublicConstructorParameter(ITypeSymbol type) => type switch
        {
            IArrayTypeSymbol array => PublicConstructorParameter(array.ElementType),
            INamedTypeSymbol named => named.DeclaredAccessibility is not (Accessibility.Protected or Accessibility.ProtectedOrInternal or Accessibility.ProtectedAndInternal or Accessibility.Private) &&
                (named.ContainingType == null || PublicConstructorParameter(named.ContainingType)) &&
                named.TypeArguments.All(PublicConstructorParameter),
            _ => true,
        };

        static bool UsesPointerType(ITypeSymbol type) => type switch
        {
            IPointerTypeSymbol or IFunctionPointerTypeSymbol => true,
            IArrayTypeSymbol array => UsesPointerType(array.ElementType),
            _ => false,
        };

        static HolderKind GetHolder(ITypeSymbol type)
        {
            if (type.IsRefLikeType || type is ITypeParameterSymbol { AllowsRefLikeType: true })
                return HolderKind.StructRef;
            if (type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer)
                return HolderKind.PointerRef;
            return HolderKind.None;
        }

        static string HolderTypeName(ITypeSymbol type)
        {
            if (type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer)
                return "PointerRef";
            if (type is INamedTypeSymbol { Arity: 1 } named)
            {
                if (named.Name == "Span" && IsNamespace(named.ContainingNamespace, "System"))
                    return "SpanRef<" + named.TypeArguments[0].FmtType() + ">";
                if (named.Name == "ReadOnlySpan" && IsNamespace(named.ContainingNamespace, "System"))
                    return "ReadOnlySpanRef<" + named.TypeArguments[0].FmtType() + ">";
            }
            return "StructRef<" + type.FmtType() + ">";
        }

        static INamedTypeSymbol? Collides(ISymbol member, Dictionary<string, ISymbol> generated)
        {
            if (member is IPropertySymbol property &&
                (property.GetMethod is { IsAbstract: true } getter && getter.DeclaredAccessibility != Accessibility.Public ||
                 property.SetMethod is { IsAbstract: true } setter && setter.DeclaredAccessibility != Accessibility.Public))
                return member.ContainingType;

            var key = ParameterSignature(member);
            if (generated.ContainsKey(key) || MemberScaffold.CollidesByName(generated, member))
                return member.ContainingType;

            generated.Add(key, member);
            MemberScaffold.ClaimName(generated, member);
            return null;
        }

        static string ParameterSignature(ISymbol member)
        {
            if (member is IMethodSymbol method)
                return method.Name + "`" + method.Arity + "(" + string.Join(",", method.Parameters.Select(ParameterKey)) + ")";
            if (member is IPropertySymbol property && property.IsIndexer)
                return "this(" + string.Join(",", property.Parameters.Select(ParameterKey)) + ")";
            return member.Kind + ":" + member.Name;
        }

        static string ParameterKey(IParameterSymbol parameter)
            => (parameter.RefKind == RefKind.None ? "" : "ref ") + TypeSignature(parameter.Type);

        static string TypeSignature(ITypeSymbol type) => type switch
        {
            ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Method } tp => "!!" + tp.Ordinal,
            IArrayTypeSymbol array => TypeSignature(array.ElementType) + "[" + new string(',', array.Rank - 1) + "]",
            IPointerTypeSymbol pointer => TypeSignature(pointer.PointedAtType) + "*",
            INamedTypeSymbol named when named.IsGenericType =>
                named.OriginalDefinition.FmtRuntime() + "<" + string.Join(",", named.TypeArguments.Select(TypeSignature)) + ">",
            _ => type.WithNullableAnnotation(NullableAnnotation.None).FmtRuntime(),
        };

        static string EscapeIdentifier(string name)
            => SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None ? name : "@" + name;

        static void EmitReturnType(StringBuilder sb, ITypeSymbol type, IMethodSymbol? accessor)
        {
            if (accessor != null)
            {
                if (accessor.ReturnsByRefReadonly)
                    sb.Append("ref readonly ");
                else if (accessor.ReturnsByRef)
                    sb.Append("ref ");
            }

            sb.Append(type.FmtType());
        }

        static void EmitModifiers(StringBuilder sb, ISymbol symbol, bool isOverride, bool explicitInterface, IAssemblySymbol assembly, bool isUnsafe = false)
        {
            if (!explicitInterface)
            {
                switch (symbol.DeclaredAccessibility)
                {
                    case Accessibility.Protected:
                        sb.Append("protected ");
                        break;
                    case Accessibility.Internal:
                        sb.Append("internal ");
                        break;
                    case Accessibility.ProtectedOrInternal:
                        sb.Append(!isOverride || symbol.ContainingAssembly.GivesAccessTo(assembly)
                            ? "protected internal "
                            : "protected ");
                        break;
                    case Accessibility.ProtectedAndInternal:
                        sb.Append("private protected ");
                        break;
                    default:
                        sb.Append("public ");
                        break;
                }

                if (isOverride)
                    sb.Append("override ");
            }

            if (isUnsafe)
                sb.Append("unsafe ");
        }

        static void EmitNarrowedModifiers(StringBuilder sb, ISymbol property, IMethodSymbol accessor, IAssemblySymbol assembly)
        {
            if (accessor.DeclaredAccessibility == property.DeclaredAccessibility)
                return;

            switch (accessor.DeclaredAccessibility)
            {
                case Accessibility.Protected:
                    sb.Append("protected ");
                    break;
                case Accessibility.Internal:
                    sb.Append("internal ");
                    break;
                case Accessibility.ProtectedOrInternal:
                    sb.Append(accessor.ContainingAssembly.GivesAccessTo(assembly)
                        ? "protected internal "
                        : "protected ");
                    break;
                case Accessibility.ProtectedAndInternal:
                    sb.Append("private protected ");
                    break;
            }
        }

        static void EmitParameterList(StringBuilder sb, ImmutableArray<IParameterSymbol> parameters, IAssemblySymbol assembly, LanguageVersion languageVersion)
        {
            for (var i = 0; i < parameters.Length; i++)
            {
                if (i > 0)
                    sb.Append(", ");
                EmitParameter(sb, parameters[i], assembly, languageVersion);
            }
        }

        static void EmitParameter(StringBuilder sb, IParameterSymbol parameter, IAssemblySymbol assembly, LanguageVersion languageVersion)
        {
            EmitInlineAttributes(sb, parameter, AttributeTargets.Parameter, assembly, includeInherited: true);
            var defaultExpr = FormatDefaultValue(parameter);
            if (defaultExpr == null)
                EmitParameterDefaultAttributes(sb, parameter);

            if (parameter.IsParams)
                sb.Append("params ");
            if (parameter.ScopedKind != ScopedKind.None && languageVersion >= LanguageVersion.CSharp11)
                sb.Append("scoped ");
            switch (parameter.RefKind)
            {
                case RefKind.Ref:
                    sb.Append("ref ");
                    break;
                case RefKind.Out:
                    sb.Append("out ");
                    break;
                case RefKind.In:
                    sb.Append("in ");
                    break;
                case RefKind.RefReadOnlyParameter:
                    sb.Append("ref readonly ");
                    break;
            }

            sb.Append(parameter.Type.FmtType()).Append(' ').Append(EscapeIdentifier(parameter.Name));
            if (defaultExpr != null)
                sb.Append(" = ").Append(defaultExpr);
        }

        static void EmitConstraints(StringBuilder sb, IMethodSymbol method, bool inherited, LanguageVersion languageVersion)
        {
            foreach (var parameter in method.TypeParameters)
            {
                List<string>? constraints = null;
                void Add(string c) => (constraints ??= new List<string>(2)).Add(c);

                if (inherited)
                {
                    if (parameter.HasValueTypeConstraint)
                        Add("struct");
                    else if (parameter.HasReferenceTypeConstraint)
                        Add("class");
                    else if (parameter.ConstraintTypes.Length == 0 && !parameter.HasNotNullConstraint &&
                        (UsesNullableParameter(method.ReturnType, parameter) || method.Parameters.Any(p => UsesNullableParameter(p.Type, parameter))))
                        Add("default");
                }
                else
                {
                    if (parameter.HasUnmanagedTypeConstraint)
                        Add("unmanaged");
                    else if (parameter.HasValueTypeConstraint)
                        Add("struct");
                    else if (parameter.HasReferenceTypeConstraint)
                        Add("class");
                    else if (parameter.HasNotNullConstraint)
                        Add("notnull");

                    foreach (var type in parameter.ConstraintTypes)
                        Add(type.FmtType());
                    if (parameter.HasConstructorConstraint)
                        Add("new()");
                    if (parameter.AllowsRefLikeType && languageVersion >= LanguageVersion.CSharp13)
                        Add("allows ref struct");
                }

                if (constraints != null)
                {
                    sb.Append(" where ").Append(EscapeIdentifier(parameter.Name)).Append(" : ");
                    for (var i = 0; i < constraints.Count; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        sb.Append(constraints[i]);
                    }
                }
            }

            static bool UsesNullableParameter(ITypeSymbol type, ITypeParameterSymbol parameter)
                => type.NullableAnnotation == NullableAnnotation.Annotated && SymbolEqualityComparer.Default.Equals(type, parameter) ||
                    type is IArrayTypeSymbol array && UsesNullableParameter(array.ElementType, parameter) ||
                    type is INamedTypeSymbol named && named.TypeArguments.Any(argument => UsesNullableParameter(argument, parameter));
        }

        // --- Direct Attribute Replication ---

        static void EmitMemberAttributes(StringBuilder sb, string indent, ISymbol symbol, AttributeTargets target, IAssemblySymbol assembly, bool includeInherited)
        {
            foreach (var attr in symbol.GetAttributes())
            {
                if (TryFormatAttribute(attr, symbol, target, assembly, includeInherited, targetPrefix: null, out var text))
                    sb.Append(indent).Append(text).Append('\n');
            }
        }

        static void EmitReturnAttributes(StringBuilder sb, string indent, IMethodSymbol method, IAssemblySymbol assembly)
        {
            foreach (var attr in method.GetReturnTypeAttributes())
            {
                if (TryFormatAttribute(attr, method, AttributeTargets.ReturnValue, assembly, includeInherited: true, targetPrefix: "return: ", out var text))
                    sb.Append(indent).Append(text).Append('\n');
            }
        }

        static void EmitPropertyAttributes(StringBuilder sb, string indent, IPropertySymbol property, IAssemblySymbol stuntAssembly, IAssemblySymbol assembly)
        {
            EmitMemberAttributes(sb, indent, property, AttributeTargets.Property, assembly, includeInherited: true);
            if (property.GetMethod != null && OverridableAccessor(property.GetMethod, stuntAssembly))
                EmitReturnAttributes(sb, indent, property.GetMethod, assembly);
        }

        static void EmitInlineAttributes(StringBuilder sb, ISymbol symbol, AttributeTargets target, IAssemblySymbol assembly, bool includeInherited)
        {
            foreach (var attr in symbol.GetAttributes())
            {
                if (TryFormatAttribute(attr, symbol, target, assembly, includeInherited, targetPrefix: null, out var text))
                    sb.Append(text).Append(' ');
            }
        }

        static AttributeClassInfo GetAttrInfo(INamedTypeSymbol attributeClass, IAssemblySymbol assembly)
        {
            var cache = activeCache;
            if (cache != null && cache.AttrInfo.TryGetValue(attributeClass, out var info))
                return info;

            var metaName = MetadataName(attributeClass);
            var skip = SkipAttributes.Contains(metaName) ||
                IsSecurityAttribute(attributeClass) ||
                !IsSymbolAccessible(attributeClass, assembly);
            var inherited = true;
            var validOn = AttributeTargets.All;
            if (!skip)
            {
                var usage = FindAttributeUsage(attributeClass);
                if (usage != null)
                {
                    if (usage.ConstructorArguments.Length > 0 && usage.ConstructorArguments[0].Value != null)
                        validOn = (AttributeTargets)Convert.ToInt32(usage.ConstructorArguments[0].Value, CultureInfo.InvariantCulture);
                    foreach (var named in usage.NamedArguments)
                    {
                        if (named.Key == nameof(AttributeUsageAttribute.Inherited) && named.Value.Value is bool inh)
                        {
                            inherited = inh;
                            break;
                        }
                    }
                }
            }

            info = new AttributeClassInfo(
                skip,
                inherited,
                validOn,
                metaName == "System.Diagnostics.CodeAnalysis.UnscopedRefAttribute",
                metaName == "System.ParamArrayAttribute",
                metaName == "System.Runtime.InteropServices.InAttribute",
                metaName == "System.Runtime.InteropServices.OutAttribute",
                skip ? "" : attributeClass.FmtRuntime());

            return cache != null ? cache.AttrInfo.GetOrAdd(attributeClass, info) : info;
        }

        static bool TryFormatAttribute(AttributeData attribute, ISymbol owner, AttributeTargets target, IAssemblySymbol assembly, bool includeInherited, string? targetPrefix, out string text)
        {
            text = "";
            if (attribute.AttributeClass is not INamedTypeSymbol attributeClass || attributeClass.TypeKind == TypeKind.Error)
                return false;
            if (attribute.AttributeConstructor == null)
                return false;
            var info = GetAttrInfo(attributeClass, assembly);
            if (info.Skip)
                return false;
            if (!includeInherited && info.Inherited)
                return false;
            if ((info.ValidOn & target) == 0)
                return false;
            if (info.IsUnscopedRef && owner.ContainingType?.TypeKind == TypeKind.Interface)
                return false;
            if (owner is IParameterSymbol parameter &&
                (info.IsParamArray ||
                 (info.IsIn && parameter.RefKind == RefKind.In) ||
                 (info.IsOut && parameter.RefKind == RefKind.Out)))
                return false;
            if (!IsSymbolAccessible(attribute.AttributeConstructor, assembly))
                return false;

            var args = new List<string>(attribute.ConstructorArguments.Length + attribute.NamedArguments.Length);
            foreach (var constant in attribute.ConstructorArguments)
            {
                if (!TryFormatTypedConstant(constant, assembly, out var value))
                    return false;
                args.Add(value);
            }

            foreach (var named in attribute.NamedArguments)
            {
                if (!IsNamedAccessible(attributeClass, named.Key, assembly))
                    return false;
                if (!TryFormatTypedConstant(named.Value, assembly, out var value))
                    return false;
                args.Add(named.Key + " = " + value);
            }

            var attrSb = new StringBuilder();
            attrSb.Append('[');
            if (targetPrefix != null)
                attrSb.Append(targetPrefix);
            attrSb.Append(info.FormattedName);
            if (args.Count > 0)
            {
                attrSb.Append('(');
                for (var i = 0; i < args.Count; i++)
                {
                    if (i > 0) attrSb.Append(", ");
                    attrSb.Append(args[i]);
                }
                attrSb.Append(')');
            }
            attrSb.Append(']');
            text = attrSb.ToString();
            return true;
        }

        static string? FormatDefaultValue(IParameterSymbol parameter)
        {
            if (!parameter.HasExplicitDefaultValue || parameter.IsParams || HasDefaultAttribute(parameter))
                return null;
            if (parameter.Type.SpecialType == SpecialType.System_DateTime && parameter.ExplicitDefaultValue is DateTime)
                return null;
            if (parameter.ExplicitDefaultValue == null && (parameter.Type.IsValueType || parameter.Type.TypeKind == TypeKind.TypeParameter))
                return "default";
            return FormatConstant(parameter.ExplicitDefaultValue, parameter.Type);
        }

        static void EmitParameterDefaultAttributes(StringBuilder sb, IParameterSymbol parameter)
        {
            if (!parameter.HasExplicitDefaultValue || parameter.IsParams || HasDefaultAttribute(parameter) ||
                parameter.ExplicitDefaultValue == null && parameter.Type.IsValueType)
                return;

            sb.Append("[global::System.Runtime.InteropServices.OptionalAttribute] ");
            var type = parameter.Type;
            var value = parameter.ExplicitDefaultValue;
            if (type.SpecialType == SpecialType.System_Decimal && value is decimal number)
            {
                var bits = decimal.GetBits(number);
                var scale = (byte)((bits[3] >> 16) & 0x7F);
                var sign = (bits[3] & int.MinValue) != 0 ? (byte)1 : (byte)0;
                sb.Append("[global::System.Runtime.CompilerServices.DecimalConstantAttribute((byte)").Append(scale)
                    .Append(", (byte)").Append(sign)
                    .Append(", ").Append(bits[2].ToString(CultureInfo.InvariantCulture))
                    .Append(", ").Append(bits[1].ToString(CultureInfo.InvariantCulture))
                    .Append(", ").Append(bits[0].ToString(CultureInfo.InvariantCulture)).Append(")] ");
                return;
            }
            if (type.SpecialType == SpecialType.System_DateTime && value is DateTime time)
            {
                sb.Append("[global::System.Runtime.CompilerServices.DateTimeConstantAttribute(")
                    .Append(time.Ticks.ToString(CultureInfo.InvariantCulture)).Append("L)] ");
                return;
            }
            if (FormatConstant(value, type) is string expr)
                sb.Append("[global::System.Runtime.InteropServices.DefaultParameterValueAttribute(").Append(expr).Append(")] ");
        }

        static bool HasDefaultAttribute(IParameterSymbol parameter)
        {
            foreach (var attr in parameter.GetAttributes())
            {
                if (attr.AttributeClass == null)
                    continue;
                switch (MetadataName(attr.AttributeClass))
                {
                    case "System.Runtime.InteropServices.OptionalAttribute":
                    case "System.Runtime.InteropServices.DefaultParameterValueAttribute":
                    case "System.Runtime.CompilerServices.DecimalConstantAttribute":
                    case "System.Runtime.CompilerServices.DateTimeConstantAttribute":
                        return true;
                }
            }
            return false;
        }

        static AttributeData? FindAttributeUsage(INamedTypeSymbol attributeClass)
        {
            for (var type = attributeClass; type != null; type = type.BaseType)
            {
                foreach (var attr in type.GetAttributes())
                {
                    if (attr.AttributeClass is { Name: "AttributeUsageAttribute", ContainingType: null } cls &&
                        IsNamespace(cls.ContainingNamespace, "System"))
                        return attr;
                }
            }
            return null;
        }

        static bool IsSecurityAttribute(INamedTypeSymbol attributeClass)
        {
            for (var type = attributeClass; type != null; type = type.BaseType)
            {
                if (type.Name == "SecurityAttribute" && type.ContainingType == null &&
                    IsNamespace(type.ContainingNamespace, "System", "Security", "Permissions"))
                    return true;
            }
            return false;
        }

        static bool IsNamedAccessible(INamedTypeSymbol attributeClass, string name, IAssemblySymbol assembly)
        {
            for (var type = attributeClass; type != null; type = type.BaseType)
            {
                foreach (var member in type.GetMembers(name))
                {
                    if (member is IPropertySymbol property)
                        return property.SetMethod != null && IsSymbolAccessible(property.SetMethod, assembly);
                    if (member is IFieldSymbol field)
                        return IsSymbolAccessible(field, assembly);
                }
            }
            return false;
        }

        static bool IsSymbolAccessible(ISymbol symbol, IAssemblySymbol from)
        {
            for (ISymbol? current = symbol; current != null && current is not INamespaceSymbol; current = current.ContainingSymbol)
            {
                switch (current.DeclaredAccessibility)
                {
                    case Accessibility.Public:
                        continue;
                    case Accessibility.Internal:
                    case Accessibility.ProtectedOrInternal:
                        if (SymbolEqualityComparer.Default.Equals(current.ContainingAssembly, from) ||
                            current.ContainingAssembly.GivesAccessTo(from))
                            continue;
                        return false;
                    default:
                        return false;
                }
            }
            return true;
        }

        static string MetadataName(INamedTypeSymbol type)
        {
            var name = type.ContainingType != null ? MetadataName(type.ContainingType) + "+" + type.Name : type.Name;
            var ns = type.ContainingNamespace;
            if (type.ContainingType != null || ns == null || ns.IsGlobalNamespace)
                return name;
            return ns.ToDisplayString() + "." + name;
        }

        static bool TryFormatTypedConstant(TypedConstant constant, IAssemblySymbol assembly, out string result)
        {
            result = "";
            if (constant.Type == null || constant.Type.TypeKind == TypeKind.Error || constant.Kind == TypedConstantKind.Error)
                return false;
            if (constant.IsNull)
            {
                result = "null";
                return true;
            }

            switch (constant.Kind)
            {
                case TypedConstantKind.Primitive:
                    if (FormatPrimitive(constant.Value, constant.Type) is string prim)
                    {
                        result = prim;
                        return true;
                    }
                    return false;
                case TypedConstantKind.Enum:
                    if (constant.Type is not INamedTypeSymbol enumType || enumType.EnumUnderlyingType == null)
                        return false;
                    if (FormatPrimitive(constant.Value, enumType.EnumUnderlyingType) is not string enumLit)
                        return false;
                    result = "(" + enumType.FmtRuntime() + ")(" + enumLit + ")";
                    return true;
                case TypedConstantKind.Type:
                    if (constant.Value is ITypeSymbol type && type.TypeKind != TypeKind.Error && IsSymbolAccessible(type, assembly))
                    {
                        result = "typeof(" + type.FmtRuntime() + ")";
                        return true;
                    }
                    return false;
                case TypedConstantKind.Array:
                    if (constant.Type is not IArrayTypeSymbol array)
                        return false;
                    var arrSb = new StringBuilder();
                    arrSb.Append("new ").Append(array.ElementType.FmtRuntime()).Append("[] { ");
                    for (var i = 0; i < constant.Values.Length; i++)
                    {
                        if (i > 0) arrSb.Append(", ");
                        if (!TryFormatTypedConstant(constant.Values[i], assembly, out var elem))
                            return false;
                        arrSb.Append(elem);
                    }
                    arrSb.Append(" }");
                    result = arrSb.ToString();
                    return true;
                default:
                    return false;
            }
        }

        static string? FormatConstant(object? value, ITypeSymbol type)
        {
            if (value == null)
                return "null";
            if (type.TypeKind == TypeKind.Enum && type is INamedTypeSymbol enumType && enumType.EnumUnderlyingType != null)
            {
                var lit = FormatPrimitive(value, enumType.EnumUnderlyingType);
                return lit == null ? null : "(" + enumType.FmtRuntime() + ")(" + lit + ")";
            }
            if (type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T && named.TypeArguments.Length == 1)
                type = named.TypeArguments[0];
            return FormatPrimitive(value, type);
        }

        static string? FormatPrimitive(object? value, ITypeSymbol type)
        {
            if (value == null)
                return null;
            switch (type.SpecialType)
            {
                case SpecialType.System_Boolean:
                    return Convert.ToBoolean(value, CultureInfo.InvariantCulture) ? "true" : "false";
                case SpecialType.System_String:
                    return SymbolDisplay.FormatLiteral((string)value, true);
                case SpecialType.System_Char:
                    return SymbolDisplay.FormatLiteral(Convert.ToChar(value, CultureInfo.InvariantCulture), true);
                case SpecialType.System_SByte:
                    return "(sbyte)(" + Convert.ToInt32(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) + ")";
                case SpecialType.System_Byte:
                    return "(byte)" + Convert.ToInt32(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                case SpecialType.System_Int16:
                    return "(short)(" + Convert.ToInt32(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) + ")";
                case SpecialType.System_UInt16:
                    return "(ushort)" + Convert.ToInt32(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                case SpecialType.System_Int32:
                    return Convert.ToInt32(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                case SpecialType.System_UInt32:
                    return Convert.ToUInt32(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) + "U";
                case SpecialType.System_Int64:
                    return Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) + "L";
                case SpecialType.System_UInt64:
                    return Convert.ToUInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) + "UL";
                case SpecialType.System_Single:
                    var f = Convert.ToSingle(value, CultureInfo.InvariantCulture);
                    if (float.IsNaN(f)) return "global::System.Single.NaN";
                    if (float.IsPositiveInfinity(f)) return "global::System.Single.PositiveInfinity";
                    if (float.IsNegativeInfinity(f)) return "global::System.Single.NegativeInfinity";
                    return f.ToString("R", CultureInfo.InvariantCulture) + "F";
                case SpecialType.System_Double:
                    var d = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    if (double.IsNaN(d)) return "global::System.Double.NaN";
                    if (double.IsPositiveInfinity(d)) return "global::System.Double.PositiveInfinity";
                    if (double.IsNegativeInfinity(d)) return "global::System.Double.NegativeInfinity";
                    return d.ToString("R", CultureInfo.InvariantCulture) + "D";
                case SpecialType.System_Decimal:
                    return Convert.ToDecimal(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) + "M";
                default:
                    return null;
            }
        }

        sealed class Emitter
        {
            readonly struct CompactSlot
            {
                public CompactSlot(string clrName, string contractType, string forwardType, string forwardBody, string? baseBody = null)
                    => (ClrName, ContractType, ForwardType, ForwardBody, BaseBody)
                     = (clrName, contractType, forwardType, forwardBody, baseBody);

                public string ClrName { get; }
                public string ContractType { get; }
                public string ForwardType { get; }
                public string ForwardBody { get; }
                public string? BaseBody { get; }
            }

            readonly ProcessorContext context;
            readonly NamingConvention naming;
            readonly INamedTypeSymbol[] candidate;
            readonly INamedTypeSymbol? baseType;
            readonly ImmutableArray<INamedTypeSymbol> implementedInterfaces;
            readonly bool delegateStunt;
            readonly bool useCompactDispatch;
            readonly bool canUseCompactRefOut;
            readonly bool canUseCompactForwardHelpers;
            readonly bool canUseCompactExtract;
            readonly bool canUseDirectTarget;
            readonly bool singleDirectContract;
            readonly INamedTypeSymbol effectiveBase;
            readonly string shortName;
            readonly string[] defaultImports;
            readonly bool canAnnotateAot;
            readonly LanguageVersion languageVersion;
            readonly List<IMethodSymbol> constructors;
            readonly List<ISymbol> overridables;
            readonly HashSet<string>? virtualEvents;
            readonly List<ISymbol> unimplemented;
            readonly List<(ISymbol Member, INamedTypeSymbol Provider)> defaultImplMembers;
            readonly IAssemblySymbol assembly;
            readonly HashSet<INamedTypeSymbol> defaults = new(SymbolEqualityComparer.Default);
            readonly HashSet<ITypeSymbol> aotTypes = new(SymbolEqualityComparer.Default);
            readonly INamedTypeSymbol? streamDefinition;
            readonly HashSet<string> asyncAdapters = new(StringComparer.Ordinal);
            readonly List<string> aotRegistrations = new();
            readonly Dictionary<string, int>? clrNameCounts;
            readonly List<CompactSlot> compactSlots = new();

            int methodFieldCount;
            // Constructors are emitted before the first member and have no declaring contract.
            string? contractType;
            StuntCacheFlags flags;

            public Emitter(
                ProcessorContext context,
                NamingConvention naming,
                INamedTypeSymbol[] candidate,
                INamedTypeSymbol? baseType,
                ImmutableArray<INamedTypeSymbol> implementedInterfaces,
                bool delegateStunt,
                bool useCompactDispatch,
                bool canUseCompactRefOut,
                bool canUseCompactForwardHelpers,
                bool canUseCompactExtract,
                bool canUseDirectTarget,
                INamedTypeSymbol effectiveBase,
                string shortName,
                string[] defaultImports,
                bool canAnnotateAot,
                LanguageVersion languageVersion,
                List<IMethodSymbol> constructors,
                List<ISymbol> overridables,
                HashSet<string>? virtualEvents,
                List<ISymbol> unimplemented,
                List<(ISymbol Member, INamedTypeSymbol Provider)> defaultImplMembers)
            {
                this.context = context;
                this.naming = naming;
                this.candidate = candidate;
                this.baseType = baseType;
                this.implementedInterfaces = implementedInterfaces;
                this.delegateStunt = delegateStunt;
                this.canUseCompactRefOut = canUseCompactRefOut;
                this.canUseCompactForwardHelpers = canUseCompactForwardHelpers;
                this.canUseCompactExtract = canUseCompactExtract;
                this.canUseDirectTarget = canUseDirectTarget;
                singleDirectContract = baseType == null && implementedInterfaces.Length == 1 && implementedInterfaces[0].AllInterfaces.IsEmpty;
                this.effectiveBase = effectiveBase;
                this.shortName = shortName;
                this.defaultImports = defaultImports;
                this.canAnnotateAot = canAnnotateAot;
                this.languageVersion = languageVersion;
                this.constructors = constructors;
                this.overridables = overridables;
                this.virtualEvents = virtualEvents;
                this.unimplemented = unimplemented;
                this.defaultImplMembers = defaultImplMembers;
                assembly = context.Compilation.Assembly;
                streamDefinition = StreamRegistration.FindDefinition(context.Compilation);

                if (useCompactDispatch)
                {
                    clrNameCounts = new Dictionary<string, int>(StringComparer.Ordinal);
                    static bool ShadowsHelper(string name)
                        => name.StartsWith("__stunt_", StringComparison.Ordinal)
                            || name is "StuntDispatch" or "StuntMethod" or "StuntForwardHandler";

                    void CountName(string name)
                        => clrNameCounts[name] = clrNameCounts.TryGetValue(name, out var count) ? count + 1 : 1;
                    void CountMember(ISymbol member)
                    {
                        // A contract member or a parameter can shadow a helper
                        // used in the generated dispatch expression.
                        if (ShadowsHelper(member.Name))
                            useCompactDispatch = false;
                        if (member is IMethodSymbol m)
                        {
                            CountName(m.Name);
                            foreach (var parameter in m.Parameters)
                                if (parameter.Name is "__stunt_m" or "__stunt_init" or "StuntDispatch")
                                    useCompactDispatch = false;
                        }
                        else if (member is IPropertySymbol p)
                        {
                            if (p.GetMethod != null && ImplementableAccessor(p.GetMethod, assembly))
                                CountName(p.GetMethod.Name);
                            if (p.SetMethod != null && ImplementableAccessor(p.SetMethod, assembly))
                                CountName(p.SetMethod.Name);
                        }
                        else if (member is IEventSymbol e)
                        {
                            if (e.AddMethod != null)
                                CountName(e.AddMethod.Name);
                            if (e.RemoveMethod != null)
                                CountName(e.RemoveMethod.Name);
                        }
                    }

                    if (baseType != null)
                    {
                        for (var current = baseType; current != null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
                        {
                            foreach (var member in current.GetMembers())
                            {
                                if (ShadowsHelper(member.Name))
                                    useCompactDispatch = false;
                            }
                        }
                    }

                    for (var i = 0; i < overridables.Count; i++)
                        CountMember(overridables[i]);
                    for (var i = 0; i < unimplemented.Count; i++)
                        CountMember(unimplemented[i]);
                    for (var i = 0; i < defaultImplMembers.Count; i++)
                        CountMember(defaultImplMembers[i].Member);
                }
                this.useCompactDispatch = useCompactDispatch;
            }

            bool IsUniqueClrName(string name)
                => clrNameCounts != null &&
                   clrNameCounts.TryGetValue(name, out var count) &&
                   count == 1 &&
                   name is not (nameof(object.Equals) or nameof(object.GetHashCode) or nameof(object.ToString));

            public DirectEmitResult Emit()
            {
                var sb = AcquireBuilder();
                sb.Append(CSharpFileHeader.HeaderText);
                sb.Append(PragmasText);

                EmitUsings(sb);

                var mustNest = baseType != null && NestedTypeStunt.MustNest(baseType);
                var ns = mustNest
                    ? (baseType!.ContainingNamespace is { IsGlobalNamespace: false } c ? c.ToDisplayString() : null)
                    : naming.GetNamespace(candidate);

                var indent = "";
                if (ns != null)
                {
                    sb.Append("namespace ").Append(ns).Append("\n{\n");
                    indent = "    ";
                }

                // Enclosing partial containers for inaccessible nested types.
                List<INamedTypeSymbol>? containers = null;
                if (mustNest)
                {
                    containers = new List<INamedTypeSymbol>();
                    for (var cur = baseType!.ContainingType; cur != null; cur = cur.ContainingType)
                        containers.Add(cur);
                    for (var i = containers.Count - 1; i >= 0; i--)
                    {
                        EmitPartialShellOpen(sb, indent, containers[i]);
                        indent += "    ";
                    }
                }

                // Class attributes (from primary proxied type, not for delegate stunts whose base is object).
                if (!delegateStunt)
                {
                    var proxied = candidate[0];
                    EmitMemberAttributes(sb, indent, proxied, AttributeTargets.Class, assembly, includeInherited: proxied.TypeKind == TypeKind.Interface);
                }

                sb.Append(indent).Append("[CompilerGenerated]\n");
                sb.Append(indent).Append(mustNest ? "private partial " : "partial ");
                sb.Append(!delegateStunt && baseType?.IsRecord == true ? "record " : "class ");
                sb.Append(shortName).Append(" : ");

                var hasIStunt = false;
                if (delegateStunt)
                {
                    sb.Append("object");
                }
                else
                {
                    for (var i = 0; i < candidate.Length; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        var name = candidate[i].FmtBase();
                        sb.Append(name);
                        if (candidate[i].Name == nameof(IStunt) && candidate[i].ContainingNamespace?.ToDisplayString() == "Stunts")
                            hasIStunt = true;
                    }
                }

                if (!hasIStunt)
                    sb.Append(", IStunt");

                sb.Append('\n').Append(indent).Append("{\n");
                var mIndent = indent + "    ";

                sb.Append(mIndent).Append("readonly BehaviorPipeline pipeline = BehaviorPipelineFactory.Default.CreatePipeline<")
                    .Append(shortName).Append(">();\n");

                if (delegateStunt)
                    sb.Append(mIndent).Append("readonly ").Append(baseType!.FmtBase()).Append(" implementation;\n");

                sb.Append(mIndent).Append("[CompilerGenerated]\n")
                    .Append(mIndent).Append("IList<IStuntBehavior> IStunt.Behaviors => pipeline.Behaviors;\n");

                // Constructors
                foreach (var ctor in constructors)
                    EmitConstructor(sb, mIndent, ctor);

                // Members
                var generated = new Dictionary<string, ISymbol>(StringComparer.Ordinal);
                MemberScaffold.SeedBaseMembers(generated, baseType, assembly);
                foreach (var member in overridables)
                {
                    var key = ParameterSignature(member);
                    if (generated.ContainsKey(key))
                        continue;
                    generated.Add(key, member);
                    MemberScaffold.ClaimName(generated, member);
                    EmitMember(sb, mIndent, member, isOverride: true, explicitInterface: null, defaultInstance: null);
                }

                foreach (var member in unimplemented)
                    EmitMember(sb, mIndent, member, isOverride: false, explicitInterface: Collides(member, generated), defaultInstance: null);

                foreach (var (member, provider) in defaultImplMembers)
                {
                    defaults.Add(provider);
                    var defaultInstance = DefaultInstanceExpr(provider, member.ContainingType);
                    EmitMember(sb, mIndent, member, isOverride: false, explicitInterface: Collides(member, generated), defaultInstance: defaultInstance);
                }

                if (delegateStunt && baseType!.DelegateInvokeMethod is IMethodSymbol invoke)
                    EmitDelegateMembers(sb, mIndent, baseType, invoke);

                if (compactSlots.Count > 0)
                    EmitCompactSupport(sb, mIndent);

                for (var i = 0; i < methodFieldCount; i++)
                    sb.Append(mIndent).Append("private static MethodBase __stunt_m").Append(i).Append(";\n");

                if (aotRegistrations.Count > 0)
                {
                    sb.Append(mIndent).Append("[CompilerGenerated]\n")
                        .Append(mIndent).Append("static ").Append(shortName).Append("()\n")
                        .Append(mIndent).Append("{\n");
                    var sIndent = mIndent + "    ";
                    for (var i = 0; i < aotRegistrations.Count; i++)
                        sb.Append(sIndent).Append(aotRegistrations[i]).Append('\n');
                    sb.Append(mIndent).Append("}\n");
                }

                sb.Append(indent).Append("}\n");

                if (containers != null)
                {
                    for (var i = 0; i < containers.Count; i++)
                    {
                        indent = indent.Substring(0, indent.Length - 4);
                        sb.Append(indent).Append("}\n");
                    }
                }

                if (ns != null)
                    sb.Append("}\n");

                return new DirectEmitResult(ReleaseBuilder(sb), flags, defaults);
            }

            void EmitCompactSupport(StringBuilder sb, string indent)
            {
                var anyHasImpl = false;
                var allHasImpl = true;
                for (var i = 0; i < compactSlots.Count; i++)
                {
                    if (compactSlots[i].BaseBody != null)
                        anyHasImpl = true;
                    else
                        allHasImpl = false;
                }

                var bIndent = indent + "    ";
                var cIndent = bIndent + "    ";
                if (anyHasImpl)
                {
                    sb.Append(indent).Append("[CompilerGenerated]\n")
                        .Append(indent).Append("private IMethodReturn __stunt_base(int __id, IMethodInvocation __invocation)\n")
                        .Append(indent).Append("{\n")
                        .Append(bIndent).Append("switch (__id)\n")
                        .Append(bIndent).Append("{\n");
                    for (var i = 0; i < compactSlots.Count; i++)
                    {
                        if (compactSlots[i].BaseBody is { } baseBody)
                            sb.Append(cIndent).Append("case ").Append(i).Append(": ").Append(baseBody).Append('\n');
                    }
                    sb.Append(cIndent).Append("default: throw new global::System.NotImplementedException();\n")
                        .Append(bIndent).Append("}\n")
                        .Append(indent).Append("}\n");
                }

                sb.Append(indent).Append("private static StuntMethod[]? __stunt_m;\n");

                // Check if all compact slots share the same ContractType.
                var firstContract = compactSlots[0].ContractType;
                var singleContract = true;
                for (var i = 1; i < compactSlots.Count; i++)
                {
                    if (!string.Equals(compactSlots[i].ContractType, firstContract, StringComparison.Ordinal))
                    {
                        singleContract = false;
                        break;
                    }
                }

                sb.Append(indent).Append("private static StuntMethod[] __stunt_init() => StuntMethod.Create(typeof(")
                    .Append(shortName).Append("), ");
                if (singleContract && (!anyHasImpl || allHasImpl))
                {
                    sb.Append("typeof(").Append(firstContract).Append("), new StuntForwardHandler(__stunt_fwd)");
                    if (allHasImpl)
                        sb.Append(", true");
                }
                else
                {
                    var contracts = new List<string>(4);
                    var contractMap = new Dictionary<string, int>(StringComparer.Ordinal);
                    var indices = new int[compactSlots.Count];
                    for (var i = 0; i < compactSlots.Count; i++)
                    {
                        var c = compactSlots[i].ContractType;
                        if (!contractMap.TryGetValue(c, out var idx))
                        {
                            idx = contracts.Count;
                            contractMap[c] = idx;
                            contracts.Add(c);
                        }
                        indices[i] = idx;
                    }

                    sb.Append("new global::System.Type[] { ");
                    for (var i = 0; i < contracts.Count; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        sb.Append("typeof(").Append(contracts[i]).Append(')');
                    }
                    sb.Append(" }, new int[] { ");
                    for (var i = 0; i < indices.Length; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        sb.Append(indices[i]);
                    }
                    sb.Append(" }, ");
                    if (anyHasImpl)
                    {
                        sb.Append("new bool[] { ");
                        for (var i = 0; i < compactSlots.Count; i++)
                        {
                            if (i > 0) sb.Append(", ");
                            sb.Append(compactSlots[i].BaseBody != null ? "true" : "false");
                        }
                        sb.Append(" }, ");
                    }
                    sb.Append("new StuntForwardHandler(__stunt_fwd)");
                }

                for (var i = 0; i < compactSlots.Count; i++)
                    sb.Append(", ").Append(SymbolDisplay.FormatLiteral(compactSlots[i].ClrName, true));
                sb.Append(");\n");

                var firstForward = compactSlots[0].ForwardType;
                var singleForward = firstForward != UnsupportedForwardSentinel;
                if (singleForward)
                {
                    for (var i = 1; i < compactSlots.Count; i++)
                    {
                        if (compactSlots[i].ForwardType == UnsupportedForwardSentinel ||
                            !string.Equals(compactSlots[i].ForwardType, firstForward, StringComparison.Ordinal))
                        {
                            singleForward = false;
                            break;
                        }
                    }
                }

                var isSelfExpr = canUseCompactForwardHelpers
                    ? "StuntDispatch.IsSelf(__target, __invocation)"
                    : "object.ReferenceEquals(__target, __invocation.Target)";

                sb.Append(indent).Append("private static IMethodReturn __stunt_fwd(int __id, object __target, IMethodInvocation __invocation)\n")
                    .Append(indent).Append("{\n");
                if (!anyHasImpl)
                {
                    sb.Append(bIndent).Append("if (").Append(isSelfExpr).Append(") throw new global::System.NotImplementedException();\n");
                }
                else
                {
                    sb.Append(bIndent).Append("if (").Append(isSelfExpr).Append(") return ((").Append(shortName)
                        .Append(")__target).__stunt_base(__id, __invocation);\n");
                }

                if (singleForward)
                    sb.Append(bIndent).Append("var __t = (").Append(firstForward).Append(")__target;\n");
                sb.Append(bIndent).Append("switch (__id)\n")
                    .Append(bIndent).Append("{\n");
                for (var i = 0; i < compactSlots.Count; i++)
                {
                    var slot = compactSlots[i];
                    if (slot.ForwardType == UnsupportedForwardSentinel)
                    {
                        sb.Append(cIndent).Append("case ").Append(i).Append(": throw new global::System.NotSupportedException(\"Cannot forward a protected member.\");\n");
                    }
                    else
                    {
                        var receiver = singleForward ? "__t" : "((" + slot.ForwardType + ")__target)";
                        sb.Append(cIndent).Append("case ").Append(i).Append(": ")
                            .Append(slot.ForwardBody.Replace("{0}", receiver)).Append('\n');
                    }
                }
                sb.Append(cIndent).Append("default: throw new global::System.NotImplementedException();\n")
                    .Append(bIndent).Append("}\n")
                    .Append(indent).Append("}\n");
            }

            string ReadIndexValue(ITypeSymbol type, int index)
            {
                var typeStr = type.TypeKind == TypeKind.Dynamic ? "object" : type.FmtType();
                var suffix = typeStr.EndsWith("?", StringComparison.Ordinal) ? "" : "!";
                if (canUseCompactForwardHelpers && index < 4)
                    return "StuntDispatch.Arg" + index + "<" + typeStr + ">(__invocation)" + suffix;
                return "__invocation.Arguments.GetNullable<" + typeStr + ">(" + index + ")" + suffix;
            }

            string ReturnVoidStmt()
                => canUseCompactForwardHelpers
                    ? "return StuntDispatch.ReturnVoid(__invocation);"
                    : "return __invocation.CreateReturn();";

            string ReturnValueStmt(string expr)
                => canUseCompactForwardHelpers
                    ? "return StuntDispatch.Return(__invocation, " + expr + ");"
                    : "return __invocation.CreateValueReturn(" + expr + ");";

            static bool IsDisposeMethod(IMethodSymbol method)
                => method.Parameters.Length == 0 && method.Name is "Dispose" or "DisposeAsync";

            string DirectTargetExpr()
                => singleDirectContract
                    ? "this.pipeline.DirectTarget"
                    : "this.pipeline.GetDirectTarget(typeof(" + contractType + "))";

            static bool HasObsoleteAttribute(ISymbol symbol)
            {
                foreach (var attr in symbol.GetAttributes())
                {
                    if (attr.AttributeClass is { Name: "ObsoleteAttribute" } cls && IsNamespace(cls.ContainingNamespace, "System"))
                        return true;
                }
                return false;
            }

            string BuildCompactRefOutBody(IMethodSymbol method, ITypeSymbol? returnType, string callReceiverAndMethod)
            {
                var sb = new StringBuilder();
                sb.Append("{ ");
                var writeBackCount = 0;
                for (var i = 0; i < method.Parameters.Length; i++)
                {
                    var p = method.Parameters[i];
                    if (p.RefKind == RefKind.Ref)
                        sb.Append("var __p").Append(i).Append(" = ").Append(ReadIndexValue(p.Type, i)).Append("; ");
                    if (WritesBack(p))
                        writeBackCount++;
                }

                if (returnType != null)
                    sb.Append("var __r = ");
                sb.Append(callReceiverAndMethod).Append('(');
                for (var i = 0; i < method.Parameters.Length; i++)
                {
                    if (i > 0) sb.Append(", ");
                    var p = method.Parameters[i];
                    if (p.RefKind == RefKind.Ref)
                        sb.Append("ref __p").Append(i);
                    else if (p.RefKind == RefKind.Out)
                        sb.Append("out ").Append(p.Type.FmtType()).Append(" __p").Append(i);
                    else
                        sb.Append(ReadIndexValue(p.Type, i));
                }
                sb.Append("); return ");
                if (canUseCompactForwardHelpers && writeBackCount is >= 1 and <= 4)
                {
                    if (returnType != null)
                    {
                        sb.Append("StuntDispatch.ReturnValueOutputs(__invocation, ")
                            .Append(returnType.TypeKind == TypeKind.Dynamic ? "(object)__r" : "__r");
                        for (var i = 0; i < method.Parameters.Length; i++)
                        {
                            if (WritesBack(method.Parameters[i]))
                                sb.Append(", __p").Append(i);
                        }
                        sb.Append("); }");
                    }
                    else
                    {
                        sb.Append("StuntDispatch.ReturnVoidOutputs(__invocation");
                        for (var i = 0; i < method.Parameters.Length; i++)
                        {
                            if (WritesBack(method.Parameters[i]))
                                sb.Append(", __p").Append(i);
                        }
                        sb.Append("); }");
                    }

                    return sb.ToString();
                }

                sb.Append("__invocation.");
                if (returnType != null)
                {
                    sb.Append("CreateValueReturn(")
                        .Append(returnType.TypeKind == TypeKind.Dynamic ? "(object)__r" : "__r");
                    for (var i = 0; i < method.Parameters.Length; i++)
                    {
                        if (WritesBack(method.Parameters[i]))
                            sb.Append(", __p").Append(i);
                    }
                    sb.Append("); }");
                }
                else
                {
                    sb.Append("CreateReturn(");
                    var first = true;
                    for (var i = 0; i < method.Parameters.Length; i++)
                    {
                        if (WritesBack(method.Parameters[i]))
                        {
                            if (!first) sb.Append(", ");
                            first = false;
                            sb.Append("__p").Append(i);
                        }
                    }
                    sb.Append("); }");
                }

                return sb.ToString();
            }

            static void EmitCompactDispatchCall(StringBuilder sb, ITypeSymbol? returnType, ImmutableArray<IParameterSymbol> parameters, int slotIndex, string dispatchMethod = "Execute")
            {
                sb.Append("StuntDispatch.").Append(dispatchMethod);
                if (returnType != null || parameters.Length > 0)
                {
                    sb.Append('<');
                    var first = true;
                    if (returnType != null)
                    {
                        sb.Append(returnType.TypeKind == TypeKind.Dynamic ? "object" : returnType.FmtType());
                        first = false;
                    }
                    for (var i = 0; i < parameters.Length; i++)
                    {
                        if (!first) sb.Append(", ");
                        first = false;
                        var pt = parameters[i].Type;
                        sb.Append(pt.TypeKind == TypeKind.Dynamic ? "object" : pt.FmtType());
                    }
                    sb.Append('>');
                }
                sb.Append("(this.pipeline, this, __stunt_m ??= __stunt_init(), ").Append(slotIndex);
                for (var i = 0; i < parameters.Length; i++)
                {
                    sb.Append(", ");
                    var p = parameters[i];
                    if (p.Type.TypeKind == TypeKind.Dynamic)
                        sb.Append("(object)");
                    sb.Append(EscapeIdentifier(p.Name));
                }
                sb.Append(')');
            }

            void EmitUsings(StringBuilder sb)
            {
                var imports = new HashSet<string>(StringComparer.Ordinal);
                foreach (var ns in defaultImports)
                    imports.Add(ns);
                if (baseType != null)
                    AddImports(imports, baseType);
                foreach (var iface in implementedInterfaces)
                    AddImports(imports, iface);

                var sorted = imports.ToArray();
                Array.Sort(sorted, StringComparer.Ordinal);
                for (var i = 0; i < sorted.Length; i++)
                    sb.Append("using ").Append(sorted[i]).Append(";\n");
            }

            static void AddImports(HashSet<string> imports, ITypeSymbol symbol)
            {
                if (symbol.ContainingNamespace is { CanBeReferencedByName: true } ns)
                    imports.Add(ns.ToDisplayString());
                if (symbol is INamedTypeSymbol { IsGenericType: true } named)
                {
                    foreach (var arg in named.TypeArguments)
                        AddImports(imports, arg);
                }
            }

            static void EmitPartialShellOpen(StringBuilder sb, string indent, INamedTypeSymbol type)
            {
                sb.Append(indent);
                switch (type.DeclaredAccessibility)
                {
                    case Accessibility.Public: sb.Append("public "); break;
                    case Accessibility.Internal: sb.Append("internal "); break;
                    case Accessibility.Protected: sb.Append("protected "); break;
                    case Accessibility.Private: sb.Append("private "); break;
                    case Accessibility.ProtectedOrInternal: sb.Append("protected internal "); break;
                    case Accessibility.ProtectedAndInternal: sb.Append("private protected "); break;
                }
                sb.Append("partial ");
                if (type.TypeKind == TypeKind.Struct && type.IsRecord)
                    sb.Append("record struct ");
                else if (type.TypeKind == TypeKind.Struct)
                    sb.Append("struct ");
                else if (type.IsRecord)
                    sb.Append("record ");
                else
                    sb.Append("class ");
                sb.Append(type.Name).Append('\n').Append(indent).Append("{\n");
            }

            string DefaultInstanceExpr(INamedTypeSymbol provider, INamedTypeSymbol iface)
            {
                var fullName = DefaultImplementation.FullName(context, provider);
                var instance = "global::" + fullName + "." + DefaultImplementation.InstanceName;
                return SymbolEqualityComparer.Default.Equals(provider, iface)
                    ? instance
                    : "((" + iface.FmtType() + ")" + instance + ")";
            }

            static string CurrentMethodInitializer(string? contract)
                => contract == null ? "MethodBase.GetCurrentMethod()" :
                    "MethodInvocation.WithContract(MethodBase.GetCurrentMethod()!, typeof(" + contract + "))";

            string NextMethodField() => "__stunt_m" + methodFieldCount++;

            string CurrentMethodExpr(ImmutableArray<ITypeParameterSymbol> typeParameters, out string? cachedFieldName)
            {
                var field = NextMethodField();
                cachedFieldName = field;
                var expr = "(" + field + " ??= " + CurrentMethodInitializer(contractType) + ")";
                if (typeParameters.IsDefaultOrEmpty)
                    return expr;

                var sb = new StringBuilder();
                sb.Append("((MethodInfo)").Append(expr).Append(").MakeGenericMethod(");
                for (var i = 0; i < typeParameters.Length; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append("typeof(").Append(EscapeIdentifier(typeParameters[i].Name)).Append(')');
                }
                sb.Append(')');
                cachedFieldName = null;
                return sb.ToString();
            }

            static string LocalPrefix(ImmutableArray<IParameterSymbol> parameters)
            {
                var prefix = "_";
                while (HasPrefix(parameters, prefix))
                    prefix += "_";
                return prefix;

                static bool HasPrefix(ImmutableArray<IParameterSymbol> prms, string pfx)
                {
                    for (var i = 0; i < prms.Length; i++)
                    {
                        if (prms[i].Name.StartsWith(pfx, StringComparison.Ordinal))
                            return true;
                    }
                    return false;
                }
            }

            void EmitConstructor(StringBuilder sb, string indent, IMethodSymbol ctor)
            {
                // Register out parameters for AOT (same as CSharpAot walking non-static methods/ctors).
                foreach (var p in ctor.Parameters)
                {
                    if (p.RefKind == RefKind.Out)
                        RegisterAot(p.Type);
                }

                var isUnsafe = ctor.Parameters.Any(p => UsesPointerType(p.Type));
                var needsHold = ctor.Parameters.Any(p => GetHolder(p.Type) != HolderKind.None || p.RefKind == RefKind.In);
                var prefix = LocalPrefix(ctor.Parameters);
                var targetName = prefix + prefix + "target";
                var invocationName = prefix + prefix + "invocation";

                EmitMemberAttributes(sb, indent, ctor, AttributeTargets.Constructor, assembly, includeInherited: true);
                if (useCompactDispatch && ctor.Parameters.Length == 0 && !isUnsafe && !needsHold)
                {
                    sb.Append(indent).Append("[CompilerGenerated]\n")
                        .Append(indent).Append("public ").Append(shortName)
                        .Append(baseType != null ? "() : base() => StuntDispatch.ExecuteConstructor(this.pipeline, this);\n"
                            : "() => StuntDispatch.ExecuteConstructor(this.pipeline, this);\n");
                    return;
                }

                if (canAnnotateAot)
                    sb.Append(indent).Append(SuppressTrimmingAttr).Append('\n');
                sb.Append(indent).Append("[CompilerGenerated]\n");
                sb.Append(indent).Append(ctor.Parameters.All(p => PublicConstructorParameter(p.Type)) ? "public " : "protected ");
                if (isUnsafe)
                    sb.Append("unsafe ");
                sb.Append(shortName).Append('(');
                EmitParameterList(sb, ctor.Parameters, assembly, languageVersion);
                sb.Append(") : base(");
                EmitForwardArguments(sb, ctor.Parameters);
                sb.Append(')');

                var targetLambda = "(" + targetName + ", " + invocationName + ") => " + invocationName + ".CreateReturn()";
                if (needsHold)
                {
                    sb.Append('\n');
                    EmitHoldBody(sb, indent, ctor.Parameters, returnType: null, returnsByRef: false,
                        typeParameters: default, baseCall: null, forwarded: null,
                        prefix: prefix, targetName: targetName, invocationName: invocationName,
                        overrideTargetLambda: targetLambda, initializeOutputs: false, isAccessor: false);
                }
                else
                {
                    sb.Append(" => this.pipeline.Execute(");
                    EmitCreateInvocation(sb, ctor.Parameters, null, targetLambda, default, null, hasImplementation: true);
                    sb.Append(");\n");
                }
            }

            static void EmitForwardArguments(StringBuilder sb, ImmutableArray<IParameterSymbol> parameters)
            {
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (i > 0) sb.Append(", ");
                    switch (parameters[i].RefKind)
                    {
                        case RefKind.Ref: sb.Append("ref "); break;
                        case RefKind.Out: sb.Append("out "); break;
                        case RefKind.In:
                        case RefKind.RefReadOnlyParameter: sb.Append("in "); break;
                    }
                    if (parameters[i].RefKind == RefKind.None && parameters[i].Type.TypeKind == TypeKind.Dynamic)
                        sb.Append("(object)");
                    sb.Append(EscapeIdentifier(parameters[i].Name));
                }
            }

            // Invoke the actual member before initializing out parameters or making pipeline
            // copies. Only a native call can preserve aliases and writes on exceptional exits.
            void EmitReferenceDispatch(StringBuilder sb, string indent, IMethodSymbol method,
                string? receiver, string? forwardType, string prefix)
            {
                var direct = prefix + prefix + "direct";
                var byRef = method.ReturnsByRef || method.ReturnsByRefReadonly;
                var parameters = method.Parameters;
                if (!byRef && !parameters.Any(WritesBack))
                    return;

                void Call(string instance)
                {
                    sb.Append("{ ");
                    if (!method.ReturnsVoid)
                        sb.Append(byRef ? "return ref " : "return ");
                    sb.Append(instance);
                    if (method.AssociatedSymbol is IPropertySymbol property)
                    {
                        if (property.IsIndexer)
                        {
                            sb.Append('[');
                            EmitForwardArguments(sb, parameters);
                            sb.Append(']');
                        }
                        else
                            sb.Append('.').Append(EscapeIdentifier(property.Name));
                    }
                    else
                    {
                        sb.Append('.').Append(EscapeIdentifier(method.Name));
                        if (method.TypeParameters.Length > 0)
                            sb.Append('<').Append(string.Join(", ", method.TypeParameters.Select(t => EscapeIdentifier(t.Name)))).Append('>');
                        sb.Append('(');
                        EmitForwardArguments(sb, parameters);
                        sb.Append(')');
                    }
                    sb.Append(method.ReturnsVoid ? "; return; }\n" : "; }\n");
                }

                if (receiver != null || forwardType != null)
                {
                    sb.Append(indent).Append("if (this.pipeline.TryGetDirectTarget(out var ").Append(direct).Append("))\n")
                        .Append(indent).Append("{\n");
                    if (forwardType != null)
                    {
                        sb.Append(indent).Append("    if (").Append(direct).Append(" != null && !object.ReferenceEquals(")
                            .Append(direct).Append(", this)) ");
                        if (forwardType == UnsupportedForwardSentinel)
                            sb.Append("throw new global::System.NotSupportedException(\"Cannot forward a protected member.\");\n");
                        else
                            Call("((" + forwardType + ")" + direct + ")");
                    }
                    if (receiver != null)
                    {
                        sb.Append(indent).Append("    if (").Append(direct).Append(" == null || object.ReferenceEquals(")
                            .Append(direct).Append(", this)) ");
                        if (method.MethodKind == MethodKind.DelegateInvoke)
                            sb.Append("if (this.implementation != null) ");
                        Call(receiver);
                    }
                    sb.Append(indent).Append("}\n");
                }

                if (parameters.Length < 2)
                    return;
                var slots = parameters.Where(p => CapturedByRef(p) && GetHolder(p.Type) == HolderKind.None && p.Type.TypeKind != TypeKind.Dynamic).ToArray();
                if (slots.Length < 2 || !slots.Any(WritesBack))
                    return;
                foreach (var slot in slots)
                    if (slot.RefKind == RefKind.Out)
                        sb.Append(indent).Append("global::Stunts.Ref.SkipInit(out ").Append(EscapeIdentifier(slot.Name)).Append(");\n");
                for (var i = 0; i < slots.Length; i++)
                    for (var j = i + 1; j < slots.Length; j++)
                        if (WritesBack(slots[i]) || WritesBack(slots[j]))
                            sb.Append(indent).Append("global::Stunts.Ref.ThrowIfAliased(in ").Append(EscapeIdentifier(slots[i].Name))
                                .Append(", in ").Append(EscapeIdentifier(slots[j].Name)).Append(");\n");
            }

            void EmitMember(StringBuilder sb, string indent, ISymbol member, bool isOverride, INamedTypeSymbol? explicitInterface, string? defaultInstance)
            {
                contractType = member.ContainingType.FmtRuntime();
                var forwardType = ForwardTypeName(member, explicitInterface);
                if (member is IMethodSymbol method)
                    EmitMethod(sb, indent, method, isOverride, explicitInterface, defaultInstance, forwardType);
                else if (member is IPropertySymbol property)
                    EmitPropertyOrIndexer(sb, indent, property, isOverride, explicitInterface, defaultInstance, forwardType);
                else if (member is IEventSymbol ev)
                    EmitEvent(sb, indent, ev, isOverride, explicitInterface, defaultInstance, forwardType);
            }

            string? ForwardTypeName(ISymbol member, INamedTypeSymbol? explicitInterface)
            {
                var type = explicitInterface ??
                    (member.ContainingType.TypeKind == TypeKind.Interface ? member.ContainingType : effectiveBase);
                if (type == null)
                    return null;
                return type.SpecialType == SpecialType.System_Object
                    ? "global::System.Object"
                    : type.FmtType();
            }

            void EmitMethod(StringBuilder sb, string indent, IMethodSymbol method, bool isOverride, INamedTypeSymbol? explicitInterface, string? defaultInstance, string? forwardType)
            {
                if (method.TypeParameters.Length > 0)
                {
                    flags |= StuntCacheFlags.GenericMethods;
                    if (StreamRegistration.GetElement(streamDefinition, method.ReturnType) != null)
                        RegisterAot(method.ReturnType);
                }
                else
                {
                    RegisterAot(method.ReturnType);
                    RegisterAwaitable(method.ReturnType);
                    foreach (var p in method.Parameters)
                    {
                        if (p.RefKind == RefKind.Out)
                            RegisterAot(p.Type);
                    }
                }

                var returnHolder = GetHolder(method.ReturnType);
                var isUnsafe = UsesPointerType(method.ReturnType) ||
                    method.Parameters.Any(p => UsesPointerType(p.Type));
                var needsHold = returnHolder != HolderKind.None ||
                    method.Parameters.Any(p => GetHolder(p.Type) != HolderKind.None || p.RefKind == RefKind.In);
                var hasRefOut = !needsHold && method.Parameters.Any(IsRefOut);
                var returnsByRef = method.ReturnsByRef || method.ReturnsByRefReadonly;
                var returnType = method.ReturnsVoid ? null : method.ReturnType;
                var receiver = defaultInstance ?? (isOverride && !method.IsAbstract ? "base" : null);
                var inaccessible = explicitInterface == null && IsProtectedOrPrivate(method.DeclaredAccessibility);
                var compactObjectHelper = useCompactDispatch && baseType == null && isOverride && method.ContainingType.SpecialType == SpecialType.System_Object
                    ? method.Name switch
                    {
                        nameof(object.Equals) when method.Parameters.Length == 1 && method.Parameters[0].Type.SpecialType == SpecialType.System_Object
                            => "StuntDispatch.ExecuteEquals(this.pipeline, this, " + EscapeIdentifier(method.Parameters[0].Name) + ")",
                        nameof(object.GetHashCode) when method.Parameters.Length == 0
                            => "StuntDispatch.ExecuteGetHashCode(this.pipeline, this)",
                        nameof(object.ToString) when method.Parameters.Length == 0
                            => "StuntDispatch.ExecuteToString(this.pipeline, this)",
                        _ => null,
                    }
                    : null;

                var compactEligibleBase = !isOverride
                    ? receiver == null && !inaccessible
                    : defaultInstance == null && !method.IsImplicitlyDeclared && method.MethodKind == MethodKind.Ordinary && !HasObsoleteAttribute(method);

                var canCompact = useCompactDispatch &&
                    compactEligibleBase &&
                    explicitInterface == null &&
                    method.TypeParameters.Length == 0 &&
                    !returnsByRef &&
                    !needsHold &&
                    !hasRefOut &&
                    !isUnsafe &&
                    method.Parameters.Length <= 16 &&
                    forwardType != null &&
                    IsUniqueClrName(method.Name);

                var canCompactRefOut = useCompactDispatch &&
                    canUseCompactRefOut &&
                    compactEligibleBase &&
                    explicitInterface == null &&
                    method.TypeParameters.Length == 0 &&
                    !returnsByRef &&
                    !needsHold &&
                    hasRefOut &&
                    !isUnsafe &&
                    method.Parameters.Length is >= 1 and <= 4 &&
                    forwardType != null &&
                    IsUniqueClrName(method.Name) &&
                    !method.Parameters.Any(p => p.RefKind == RefKind.RefReadOnlyParameter || (p.Type.TypeKind == TypeKind.Dynamic && WritesBack(p)));

                EmitMemberAttributes(sb, indent, method, AttributeTargets.Method, assembly, includeInherited: !isOverride);
                EmitReturnAttributes(sb, indent, method, assembly);
                if (canAnnotateAot && method.TypeParameters.Length == 0 && !canCompact && !canCompactRefOut && compactObjectHelper == null)
                    sb.Append(indent).Append(SuppressTrimmingAttr).Append('\n');
                sb.Append(indent).Append("[CompilerGenerated]\n");
                sb.Append(indent);
                EmitModifiers(sb, method, isOverride, explicitInterface != null, assembly, isUnsafe);
                EmitReturnType(sb, method.ReturnType, method);
                sb.Append(' ');
                if (explicitInterface != null)
                    sb.Append(explicitInterface.FmtType()).Append('.');
                sb.Append(EscapeIdentifier(method.Name));
                if (method.TypeParameters.Length > 0)
                {
                    sb.Append('<');
                    for (var i = 0; i < method.TypeParameters.Length; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        sb.Append(EscapeIdentifier(method.TypeParameters[i].Name));
                    }
                    sb.Append('>');
                }
                sb.Append('(');
                EmitParameterList(sb, method.Parameters, assembly, languageVersion);
                sb.Append(')');
                if (method.TypeParameters.Length > 0)
                    EmitConstraints(sb, method, inherited: isOverride || explicitInterface != null, languageVersion);

                if (compactObjectHelper != null)
                {
                    sb.Append(" => ").Append(compactObjectHelper).Append(";\n");
                    return;
                }

                if (canCompact)
                {
                    var slotIndex = compactSlots.Count;
                    var argsSb = new StringBuilder();
                    argsSb.Append('(');
                    for (var i = 0; i < method.Parameters.Length; i++)
                    {
                        if (i > 0) argsSb.Append(", ");
                        argsSb.Append(ReadIndexValue(method.Parameters[i].Type, i));
                    }
                    argsSb.Append(')');
                    var argsExpr = argsSb.ToString();
                    var callExpr = "{0}." + EscapeIdentifier(method.Name) + argsExpr;
                    var forwardBody = returnType == null
                        ? callExpr + "; " + ReturnVoidStmt()
                        : ReturnValueStmt(returnType.TypeKind == TypeKind.Dynamic ? "(object)" + callExpr : callExpr);

                    string? baseBody = null;
                    if (isOverride && !method.IsAbstract)
                    {
                        var baseExpr = "base." + EscapeIdentifier(method.Name) + argsExpr;
                        baseBody = returnType == null
                            ? baseExpr + "; " + ReturnVoidStmt()
                            : ReturnValueStmt(returnType.TypeKind == TypeKind.Dynamic ? "(object)" + baseExpr : baseExpr);
                    }

                    compactSlots.Add(new CompactSlot(method.Name, contractType!, inaccessible ? UnsupportedForwardSentinel : forwardType!, forwardBody, baseBody));

                    if (canUseDirectTarget && !isOverride && baseType == null && !inaccessible && !IsDisposeMethod(method))
                    {
                        var dtPrefix = LocalPrefix(method.Parameters);
                        var dtVar = dtPrefix + dtPrefix + "dt";
                        var directCallSb = new StringBuilder();
                        directCallSb.Append("((").Append(forwardType).Append(')').Append(dtVar).Append(").").Append(EscapeIdentifier(method.Name)).Append('(');
                        for (var i = 0; i < method.Parameters.Length; i++)
                        {
                            if (i > 0) directCallSb.Append(", ");
                            directCallSb.Append(EscapeIdentifier(method.Parameters[i].Name));
                        }
                        directCallSb.Append(')');

                        if (returnType != null)
                        {
                            sb.Append(" => ").Append(DirectTargetExpr()).Append(" is { } ").Append(dtVar)
                                .Append(" ? ").Append(directCallSb).Append(" : ");
                            EmitCompactDispatchCall(sb, returnType, method.Parameters, slotIndex);
                            sb.Append(";\n");
                        }
                        else
                        {
                            sb.Append(" { if (").Append(DirectTargetExpr()).Append(" is { } ").Append(dtVar)
                                .Append(") { ").Append(directCallSb).Append("; return; } ");
                            EmitCompactDispatchCall(sb, returnType, method.Parameters, slotIndex);
                            sb.Append("; }\n");
                        }
                        return;
                    }

                    sb.Append(" => ");
                    EmitCompactDispatchCall(sb, returnType, method.Parameters, slotIndex);
                    sb.Append(";\n");
                    return;
                }

                if (canCompactRefOut)
                {
                    var slotIndex = compactSlots.Count;
                    var forwardBody = BuildCompactRefOutBody(method, returnType, "{0}." + EscapeIdentifier(method.Name));
                    string? baseBody = null;
                    if (isOverride && !method.IsAbstract)
                        baseBody = BuildCompactRefOutBody(method, returnType, "base." + EscapeIdentifier(method.Name));

                    compactSlots.Add(new CompactSlot(method.Name, contractType!, inaccessible ? UnsupportedForwardSentinel : forwardType!, forwardBody, baseBody));

                    var refPrefix = LocalPrefix(method.Parameters);
                    var refResultVar = refPrefix + refPrefix + "result";
                    var refOutputsVar = refPrefix + refPrefix + "outputs";
                    var refDirectForward = inaccessible ? UnsupportedForwardSentinel : forwardType;
                    var sIndent = indent + "    ";

                    sb.Append('\n').Append(indent).Append("{\n");
                    EmitReferenceDispatch(sb, sIndent, method, receiver, refDirectForward, refPrefix);
                    foreach (var p in method.Parameters)
                    {
                        if (p.RefKind == RefKind.Out)
                            sb.Append(sIndent).Append(EscapeIdentifier(p.Name)).Append(" = default;\n");
                    }

                    sb.Append(sIndent).Append("var ").Append(refResultVar).Append(" = ");
                    EmitCompactDispatchCall(sb, returnType, method.Parameters, slotIndex, "Invoke");
                    sb.Append(";\n");

                    var writeBacks = new List<IParameterSymbol>(4);
                    foreach (var p in method.Parameters)
                    {
                        if (WritesBack(p))
                            writeBacks.Add(p);
                    }

                    if (canUseCompactExtract && writeBacks.Count is >= 1 and <= 4)
                    {
                        if (returnType != null)
                        {
                            var retTypeStr = returnType.TypeKind == TypeKind.Dynamic ? "object" : returnType.FmtType();
                            sb.Append(sIndent).Append("return StuntDispatch.ExtractValue<").Append(retTypeStr);
                            for (var i = 0; i < writeBacks.Count; i++)
                                sb.Append(", ").Append(writeBacks[i].Type.FmtType());
                            sb.Append(">(").Append(refResultVar);
                            for (var i = 0; i < writeBacks.Count; i++)
                                sb.Append(", out ").Append(EscapeIdentifier(writeBacks[i].Name));
                            sb.Append(')');
                            if (!retTypeStr.EndsWith("?", StringComparison.Ordinal))
                                sb.Append('!');
                            sb.Append(";\n");
                        }
                        else
                        {
                            sb.Append(sIndent).Append("StuntDispatch.ExtractVoid<");
                            for (var i = 0; i < writeBacks.Count; i++)
                            {
                                if (i > 0) sb.Append(", ");
                                sb.Append(writeBacks[i].Type.FmtType());
                            }
                            sb.Append(">(").Append(refResultVar);
                            for (var i = 0; i < writeBacks.Count; i++)
                                sb.Append(", out ").Append(EscapeIdentifier(writeBacks[i].Name));
                            sb.Append(");\n");
                        }
                    }
                    else
                    {
                        sb.Append(sIndent).Append("var ").Append(refOutputsVar).Append(" = ").Append(refResultVar).Append(".Outputs;\n");

                        for (var outSlot = 0; outSlot < writeBacks.Count; outSlot++)
                        {
                            var p = writeBacks[outSlot];
                            var typeStr = p.Type.FmtType();
                            sb.Append(sIndent).Append(EscapeIdentifier(p.Name)).Append(" = ")
                                .Append(refOutputsVar).Append(".GetNullable<").Append(typeStr).Append(">(").Append(outSlot).Append(')')
                                .Append(typeStr.EndsWith("?", StringComparison.Ordinal) ? "" : "!")
                                .Append(";\n");
                        }

                        if (returnType != null)
                        {
                            var retTypeStr = returnType.TypeKind == TypeKind.Dynamic ? "object" : returnType.FmtType();
                            sb.Append(sIndent).Append("return ").Append(refResultVar).Append(".GetReturnValue<").Append(retTypeStr).Append(">()");
                            if (!retTypeStr.EndsWith("?", StringComparison.Ordinal))
                                sb.Append('!');
                            sb.Append(";\n");
                        }
                    }

                    sb.Append(indent).Append("}\n");
                    return;
                }

                var prefix = LocalPrefix(method.Parameters);
                var targetName = prefix + prefix + "target";
                var invocationName = prefix + prefix + "invocation";
                var directForward = forwardType == null ? null : inaccessible ? UnsupportedForwardSentinel : forwardType;

                if (needsHold)
                {
                    var baseCall = receiver == null ? null : FormatMethodCall(receiver, method, invocationName, prefix, forHold: true, forRefOut: false);
                    var forwarded = forwardType == null ? null
                        : inaccessible ? UnsupportedForwardSentinel
                        : FormatMethodCall("((" + forwardType + ")" + targetName + ")", method, invocationName, prefix, forHold: true, forRefOut: false);
                    sb.Append('\n');
                    EmitHoldBody(sb, indent, method.Parameters, returnType, returnsByRef, method.TypeParameters,
                        baseCall, forwarded, prefix, targetName, invocationName,
                        overrideTargetLambda: null, initializeOutputs: true, isAccessor: false,
                        method: method, receiver: receiver, forwardType: directForward);
                }
                else if (hasRefOut)
                {
                    var baseCall = receiver == null ? null : FormatMethodCall(receiver, method, invocationName, prefix, forHold: false, forRefOut: true);
                    var forwarded = forwardType == null ? null
                        : inaccessible ? UnsupportedForwardSentinel
                        : FormatMethodCall("((" + forwardType + ")" + targetName + ")", method, invocationName, prefix, forHold: false, forRefOut: true);
                    sb.Append('\n').Append(indent).Append("{\n");
                    EmitReferenceDispatch(sb, indent + "    ", method, receiver, directForward, prefix);
                    EmitRefOutMethodBody(sb, indent, method, returnType, returnsByRef, baseCall, forwarded, prefix, targetName, invocationName);
                }
                else
                {
                    var baseCall = receiver == null ? null : FormatMethodCall(receiver, method, invocationName, prefix, forHold: false, forRefOut: false);
                    var forwarded = forwardType == null ? null
                        : inaccessible ? UnsupportedForwardSentinel
                        : FormatMethodCall("((" + forwardType + ")" + targetName + ")", method, invocationName, prefix, forHold: false, forRefOut: false);

                    if (returnsByRef)
                    {
                        sb.Append('\n').Append(indent).Append("{\n");
                        EmitReferenceDispatch(sb, indent + "    ", method, receiver, directForward, prefix);
                        sb.Append(indent).Append("    return ref ");
                    }
                    else
                        sb.Append(" => ");
                    EmitExecuteExpression(sb, returnType, returnsByRef, method.Parameters, baseCall, forwarded, method.TypeParameters, targetName, invocationName);
                    if (returnsByRef)
                        sb.Append(".Value;\n").Append(indent).Append("}\n");
                    else
                        sb.Append(";\n");
                }
            }

            const string UnsupportedForwardSentinel = "__UNSUPPORTED__";
            const string UnsupportedInitForwardSentinel = "__UNSUPPORTED_INIT__";

            static bool IsProtectedOrPrivate(Accessibility acc)
                => acc is Accessibility.Protected or Accessibility.ProtectedOrInternal or Accessibility.ProtectedAndInternal or Accessibility.Private;

            static bool IsRefOut(IParameterSymbol p)
                => p.RefKind is RefKind.Ref or RefKind.Out or RefKind.RefReadOnlyParameter;

            static bool WritesBack(IParameterSymbol p)
                => p.RefKind is RefKind.Ref or RefKind.Out;

            static bool CapturedByRef(IParameterSymbol p)
                => p.RefKind is RefKind.Ref or RefKind.Out or RefKind.In or RefKind.RefReadOnlyParameter;

            static string PipelineValueExpr(ITypeSymbol type, string paramName, string invocationName)
                => ReadValue(invocationName + ".Arguments", type.TypeKind == TypeKind.Dynamic ? "object" : type.FmtType(), paramName);

            // Reads what the pipeline carries for a parameter (matches ForwardingEmitter.ReadValue).
            // GetNullable passes on a null the caller gave, where Get<T> throws for a reference type,
            // and the suppression keeps the declared nullability of the parameter.
            static string ReadValue(string collection, string typeStr, string name)
                => collection + ".GetNullable<" + typeStr + ">(" + SymbolDisplay.FormatLiteral(name, true) + ")" +
                    (typeStr.EndsWith("?", StringComparison.Ordinal) ? "" : "!");

            static string FormatMethodCall(string receiver, IMethodSymbol method, string invocationName, string prefix, bool forHold, bool forRefOut)
            {
                var sb = new StringBuilder();
                sb.Append(receiver).Append('.').Append(EscapeIdentifier(method.Name));
                if (method.TypeParameters.Length > 0)
                {
                    sb.Append('<');
                    for (var i = 0; i < method.TypeParameters.Length; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        sb.Append(EscapeIdentifier(method.TypeParameters[i].Name));
                    }
                    sb.Append('>');
                }
                sb.Append('(');
                for (var i = 0; i < method.Parameters.Length; i++)
                {
                    if (i > 0) sb.Append(", ");
                    var p = method.Parameters[i];
                    var holder = GetHolder(p.Type);
                    switch (p.RefKind)
                    {
                        case RefKind.Ref: sb.Append("ref "); break;
                        case RefKind.Out: sb.Append("out "); break;
                        case RefKind.In: sb.Append("in "); break;
                        case RefKind.RefReadOnlyParameter: sb.Append(forHold || receiver == "base" ? "in " : "ref "); break;
                    }

                    if (forHold)
                    {
                        if (holder == HolderKind.PointerRef && !IsRefOut(p))
                        {
                            var held = CapturedByRef(p)
                                ? HolderLocalName(p.Name, prefix)
                                : invocationName + ".Arguments.Get<PointerRef>(" + SymbolDisplay.FormatLiteral(p.Name, true) + ")";
                            sb.Append('(').Append(p.Type.FmtType()).Append(')').Append(held).Append(".Value");
                        }
                        else if (holder == HolderKind.StructRef)
                        {
                            var held = CapturedByRef(p)
                                ? HolderLocalName(p.Name, prefix)
                                : invocationName + ".Arguments.Get<" + HolderTypeName(p.Type) + ">(" + SymbolDisplay.FormatLiteral(p.Name, true) + ")";
                            sb.Append(held).Append(".Value");
                        }
                        else if (CapturedByRef(p))
                        {
                            sb.Append(prefix).Append(p.Name);
                        }
                        else
                        {
                            sb.Append(PipelineValueExpr(p.Type, p.Name, invocationName));
                        }
                    }
                    else if (forRefOut)
                    {
                        if (IsRefOut(p))
                            sb.Append(prefix).Append(p.Name);
                        else
                            sb.Append(PipelineValueExpr(p.Type, p.Name, invocationName));
                    }
                    else
                    {
                        sb.Append(PipelineValueExpr(p.Type, p.Name, invocationName));
                    }
                }
                sb.Append(')');
                return sb.ToString();
            }

            static string HolderLocalName(string parameterName, string prefix)
                => prefix + prefix + "argument_" + parameterName;

            void EmitExecuteExpression(
                StringBuilder sb,
                ITypeSymbol? returnType,
                bool returnsByRef,
                ImmutableArray<IParameterSymbol> parameters,
                string? baseCall,
                string? forwarded,
                ImmutableArray<ITypeParameterSymbol> typeParameters,
                string targetName,
                string invocationName)
            {
                sb.Append("this.pipeline.");
                if (returnType == null)
                    sb.Append("Execute(");
                else if (returnsByRef)
                    sb.Append("ExecuteRef<").Append(returnType.FmtType()).Append(">(");
                else
                    sb.Append("Execute<").Append(returnType.FmtType()).Append(">(");

                string? targetLambda = null;
                var hasImplementation = true;
                if (baseCall != null || forwarded != null)
                {
                    if (returnsByRef)
                    {
                        hasImplementation = baseCall != null;
                        targetLambda = ForwardingEmitter.RefReturnInvoker(targetName, invocationName);
                    }
                    else if (forwarded == null)
                    {
                        if (returnType != null)
                        {
                            var retExpr = returnType.TypeKind == TypeKind.Dynamic ? "(object)" + baseCall : baseCall!;
                            targetLambda = "(" + targetName + ", " + invocationName + ") => " + invocationName + ".CreateValueReturn(" + retExpr + ")";
                        }
                        else
                        {
                            targetLambda = "(" + targetName + ", " + invocationName + ") => { " + baseCall + "; return " + invocationName + ".CreateReturn(); }";
                        }
                    }
                    else
                    {
                        hasImplementation = baseCall != null;
                        targetLambda = FormatBranchLambda(returnType, baseCall, forwarded, targetName, invocationName);
                    }
                }

                EmitCreateInvocation(sb, parameters, null, targetLambda, typeParameters, null, hasImplementation);
                sb.Append(')');
            }

            static string FormatBranchLambda(ITypeSymbol? returnType, string? stuntCall, string targetCall, string targetName, string invocationName)
            {
                var isDynamic = returnType?.TypeKind == TypeKind.Dynamic;
                string StuntBranch()
                {
                    if (stuntCall == null)
                        return "throw new global::System.NotImplementedException();";
                    if (returnType == null)
                        return "{ " + stuntCall + "; return " + invocationName + ".CreateReturn(); }";
                    return "return " + invocationName + ".CreateValueReturn(" + (isDynamic ? "(object)" + stuntCall : stuntCall) + ");";
                }
                string TargetBranch()
                {
                    if (targetCall == UnsupportedForwardSentinel)
                        return "throw new global::System.NotSupportedException(\"Cannot forward a protected member.\");";
                    if (targetCall == UnsupportedInitForwardSentinel)
                        return "throw new global::System.NotSupportedException(\"Cannot forward an init-only accessor.\");";
                    if (returnType == null)
                        return "{ " + targetCall + "; return " + invocationName + ".CreateReturn(); }";
                    return "return " + invocationName + ".CreateValueReturn(" + (isDynamic ? "(object)" + targetCall : targetCall) + ");";
                }

                var selfExpr = stuntCall == null ? invocationName + ".Target" : "this";
                return "(" + targetName + ", " + invocationName + ") => { if (object.ReferenceEquals(" + targetName + ", " + selfExpr + ")) " + StuntBranch() + " else " + TargetBranch() + " }";
            }

            void EmitCreateInvocation(
                StringBuilder sb,
                ImmutableArray<IParameterSymbol> parameters,
                string[]? overrideValues,
                string? targetLambda,
                ImmutableArray<ITypeParameterSymbol> typeParameters,
                string? existingMethodExpr,
                bool hasImplementation)
            {
                string methodExpr;
                string? methodRefForSecondUse;
                if (existingMethodExpr != null)
                {
                    methodExpr = existingMethodExpr;
                    methodRefForSecondUse = existingMethodExpr;
                }
                else
                {
                    methodExpr = CurrentMethodExpr(typeParameters, out var cachedField);
                    methodRefForSecondUse = cachedField ?? methodExpr;
                }

                string ValueAt(int index)
                {
                    string val;
                    if (overrideValues != null)
                    {
                        val = overrideValues[index];
                    }
                    else
                    {
                        var p = parameters[index];
                        var holder = GetHolder(p.Type);
                        val = holder != HolderKind.None ? CreateHolderExpr(p) : EscapeIdentifier(p.Name);
                    }
                    return parameters[index].Type.TypeKind == TypeKind.Dynamic ? "(object)" + val : val;
                }

                string ArgTypeAt(int index)
                {
                    var p = parameters[index];
                    return GetHolder(p.Type) != HolderKind.None
                        ? HolderTypeName(p.Type)
                        : p.Type.FmtType();
                }

                if (targetLambda != null && !hasImplementation)
                {
                    sb.Append("new MethodInvocation(this, ").Append(methodExpr).Append(", ").Append(targetLambda).Append(", ");
                    if (parameters.Length == 0)
                    {
                        sb.Append("new ArgumentCollection()");
                    }
                    else if (parameters.Length > 16)
                    {
                        EmitArgumentCollectionInit(sb, parameters, methodRefForSecondUse, ValueAt);
                    }
                    else
                    {
                        sb.Append("ArgumentCollection.Create<");
                        for (var i = 0; i < parameters.Length; i++)
                        {
                            if (i > 0) sb.Append(", ");
                            sb.Append(ArgTypeAt(i));
                        }
                        sb.Append(">(").Append(methodRefForSecondUse).Append(".GetParameters()");
                        for (var i = 0; i < parameters.Length; i++)
                            sb.Append(", ").Append(ValueAt(i));
                        sb.Append(')');
                    }
                    sb.Append(", false)");
                    return;
                }

                if (parameters.Length > 16)
                {
                    sb.Append("new MethodInvocation(this, ").Append(methodExpr);
                    if (targetLambda != null)
                        sb.Append(", ").Append(targetLambda);
                    sb.Append(", ");
                    EmitArgumentCollectionInit(sb, parameters, methodRefForSecondUse, ValueAt);
                    sb.Append(')');
                    return;
                }

                sb.Append("MethodInvocation.Create");
                if (parameters.Length > 0)
                {
                    sb.Append('<');
                    for (var i = 0; i < parameters.Length; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        sb.Append(ArgTypeAt(i));
                    }
                    sb.Append('>');
                }
                sb.Append("(this, ").Append(methodExpr);
                if (targetLambda != null)
                    sb.Append(", ").Append(targetLambda);
                for (var i = 0; i < parameters.Length; i++)
                    sb.Append(", ").Append(ValueAt(i));
                sb.Append(')');
            }

            static void EmitArgumentCollectionInit(StringBuilder sb, ImmutableArray<IParameterSymbol> parameters, string methodExpr, Func<int, string> valueAt)
            {
                sb.Append("new ArgumentCollection(").Append(methodExpr).Append(".GetParameters()) { ");
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append("{ ").Append(SymbolDisplay.FormatLiteral(parameters[i].Name, true)).Append(", ").Append(valueAt(i)).Append(" }");
                }
                sb.Append(" }");
            }

            static string CreateHolderExpr(IParameterSymbol parameter)
            {
                if (GetHolder(parameter.Type) == HolderKind.PointerRef)
                    return "new PointerRef((void*)" + EscapeIdentifier(parameter.Name) + ")";
                return "new " + HolderTypeName(parameter.Type) + "(" + RefSlotExpr(parameter) + ")";
            }

            static string RefSlotExpr(IParameterSymbol parameter)
            {
                var id = EscapeIdentifier(parameter.Name);
                if (parameter.RefKind is RefKind.In or RefKind.RefReadOnlyParameter)
                    return "ref global::System.Runtime.CompilerServices.Unsafe.AsRef(in " + id + ")";
                return "ref " + id;
            }

            void EmitRefOutMethodBody(
                StringBuilder sb,
                string indent,
                IMethodSymbol method,
                ITypeSymbol? returnType,
                bool returnsByRef,
                string? baseCall,
                string? forwarded,
                string prefix,
                string targetName,
                string invocationName)
            {
                var sIndent = indent + "    ";
                var methodVar = prefix + prefix + "method";
                var resultVar = prefix + prefix + "result";

                sb.Append(sIndent).Append("var ").Append(methodVar).Append(" = ").Append(CurrentMethodExpr(method.TypeParameters, out _)).Append(";\n");

                foreach (var p in method.Parameters)
                {
                    if (p.RefKind == RefKind.Out)
                        sb.Append(sIndent).Append(EscapeIdentifier(p.Name)).Append(" = default;\n");
                }

                sb.Append(sIndent).Append("var ").Append(resultVar).Append(" = this.pipeline.Invoke(");
                if (baseCall == null && forwarded == null)
                {
                    EmitCreateInvocation(sb, method.Parameters, null, null, method.TypeParameters, methodVar, hasImplementation: true);
                }
                else if (returnsByRef)
                {
                    EmitCreateInvocation(sb, method.Parameters, null, ForwardingEmitter.RefReturnInvoker(targetName, invocationName),
                        method.TypeParameters, methodVar, hasImplementation: baseCall != null);
                    sb.Append(", true");
                }
                else
                {
                    var lambdaSb = new StringBuilder();
                    lambdaSb.Append('(').Append(targetName).Append(", ").Append(invocationName).Append(") => { ");
                    foreach (var p in method.Parameters)
                    {
                        if (IsRefOut(p))
                            lambdaSb.Append("var ").Append(prefix).Append(p.Name).Append(" = ").Append(PipelineValueExpr(p.Type, p.Name, invocationName)).Append("; ");
                    }

                    string RefOutOutputs(bool useLocals)
                    {
                        var osb = new StringBuilder();
                        EmitArgumentCollectionInit(osb, method.Parameters, methodVar, idx =>
                        {
                            var prm = method.Parameters[idx];
                            return useLocals && IsRefOut(prm) ? prefix + prm.Name : EscapeIdentifier(prm.Name);
                        });
                        return osb.ToString();
                    }

                    if (forwarded == null)
                    {
                        if (returnType == null)
                        {
                            lambdaSb.Append(baseCall).Append("; return ").Append(invocationName)
                                .Append(".CreateValueReturn(null, ").Append(RefOutOutputs(useLocals: true)).Append(");");
                        }
                        else
                        {
                            lambdaSb.Append("return ").Append(invocationName).Append(".CreateValueReturn(")
                                .Append(baseCall).Append(", ").Append(RefOutOutputs(useLocals: true)).Append(");");
                        }
                    }
                    else
                    {
                        string CallBranch(string? call)
                        {
                            if (call == null)
                                return "throw new global::System.NotImplementedException();";
                            if (call == UnsupportedForwardSentinel)
                                return "throw new global::System.NotSupportedException(\"Cannot forward a protected member.\");";
                            if (returnType == null)
                                return "{ " + call + "; return " + invocationName + ".CreateValueReturn(null, " + RefOutOutputs(useLocals: true) + "); }";
                            return "return " + invocationName + ".CreateValueReturn(" + call + ", " + RefOutOutputs(useLocals: true) + ");";
                        }

                        lambdaSb.Append("if (object.ReferenceEquals(").Append(targetName).Append(", this)) ")
                            .Append(CallBranch(baseCall)).Append(" else ").Append(CallBranch(forwarded));
                    }
                    lambdaSb.Append(" }");

                    sb.Append("new MethodInvocation(this, ").Append(methodVar).Append(", ").Append(lambdaSb).Append(", ");
                    EmitArgumentCollectionInit(sb, method.Parameters, methodVar, idx => EscapeIdentifier(method.Parameters[idx].Name));
                    if (baseCall == null)
                        sb.Append(", false");
                    sb.Append("), true");
                }
                sb.Append(");\n");

                foreach (var p in method.Parameters)
                {
                    if (WritesBack(p))
                    {
                        sb.Append(sIndent).Append(EscapeIdentifier(p.Name)).Append(" = ")
                            .Append(ReadValue(resultVar + ".Outputs", p.Type.FmtType(), p.Name)).Append(";\n");
                    }
                }

                if (returnsByRef)
                {
                    sb.Append(sIndent).Append("return ref ").Append(resultVar).Append(".AsRef<")
                        .Append(returnType!.FmtType()).Append(">().Value;\n");
                }
                else if (returnType != null)
                {
                    sb.Append(sIndent).Append("return (").Append(returnType.FmtType()).Append(')')
                        .Append(resultVar).Append(".GetReturnValue(typeof(")
                        .Append(returnType.FmtRuntime()).Append("));\n");
                }

                sb.Append(indent).Append("}\n");
            }

            void EmitHoldBody(
                StringBuilder sb,
                string indent,
                ImmutableArray<IParameterSymbol> parameters,
                ITypeSymbol? returnType,
                bool returnsByRef,
                ImmutableArray<ITypeParameterSymbol> typeParameters,
                string? baseCall,
                string? forwarded,
                string prefix,
                string targetName,
                string invocationName,
                string? overrideTargetLambda,
                bool initializeOutputs,
                bool isAccessor,
                string? accessorParamName = null,
                ITypeSymbol? accessorParamType = null,
                IMethodSymbol? method = null,
                string? receiver = null,
                string? forwardType = null)
            {
                var sIndent = indent + "    ";
                sb.Append(indent).Append("{\n");
                if (method != null)
                    EmitReferenceDispatch(sb, sIndent, method, receiver, forwardType, prefix);

                var finallyList = new List<string>();
                if (initializeOutputs)
                {
                    foreach (var p in parameters)
                    {
                        if (p.RefKind == RefKind.Out)
                            sb.Append(sIndent).Append(EscapeIdentifier(p.Name)).Append(" = default;\n");
                    }
                }

                var hasOutputs = parameters.Any(WritesBack);
                if (isAccessor && accessorParamType != null)
                {
                    var holder = GetHolder(accessorParamType);
                    var hName = HolderLocalName(accessorParamName!, prefix);
                    if (holder == HolderKind.PointerRef)
                    {
                        sb.Append(sIndent).Append("var ").Append(hName).Append(" = new PointerRef((void*)").Append(accessorParamName).Append(");\n");
                    }
                    else if (holder == HolderKind.StructRef)
                    {
                        sb.Append(sIndent).Append("var ").Append(hName).Append(" = new ").Append(HolderTypeName(accessorParamType))
                            .Append("(ref ").Append(accessorParamName).Append(");\n");
                        finallyList.Add(hName + ".Invalidate(ref " + accessorParamName + ");");
                    }
                }
                else
                {
                    foreach (var p in parameters)
                    {
                        var holder = GetHolder(p.Type);
                        if (holder == HolderKind.None)
                            continue;
                        var hName = HolderLocalName(p.Name, prefix);
                        sb.Append(sIndent).Append("var ").Append(hName).Append(" = ").Append(CreateHolderExpr(p)).Append(";\n");
                        if (holder == HolderKind.StructRef)
                            finallyList.Add(hName + ".Invalidate(" + RefSlotExpr(p) + ");");
                    }
                }

                var returnHolder = returnType != null ? GetHolder(returnType) : HolderKind.None;
                var returnIsStruct = returnHolder == HolderKind.StructRef;
                var returnIsPointer = returnHolder == HolderKind.PointerRef;
                var returned = prefix + prefix + "returned";
                var returnedRef = prefix + prefix + "returnedRef";
                if (returnIsStruct)
                {
                    sb.Append(sIndent).Append(returnType!.FmtType()).Append(' ').Append(returned).Append(" = default;\n");
                    sb.Append(sIndent).Append("var ").Append(returnedRef).Append(" = new ").Append(HolderTypeName(returnType!))
                        .Append("(ref ").Append(returned).Append(");\n");
                    finallyList.Add(returnedRef + ".Invalidate(ref " + returned + ");");
                }

                // Target lambda (matches HolderEmitter.Target).
                string? targetLambda = overrideTargetLambda;
                var hasImplementation = true;
                if (targetLambda == null && (baseCall != null || forwarded != null))
                {
                    hasImplementation = baseCall != null;
                    targetLambda = returnsByRef
                        ? ForwardingEmitter.RefReturnInvoker(targetName, invocationName)
                        : BuildHoldTargetLambda(baseCall, forwarded, returnType, returnIsStruct, returnIsPointer, returnedRef,
                            parameters, prefix, targetName, invocationName, isAccessor, accessorParamName, accessorParamType);
                }

                var createSb = new StringBuilder();
                if (isAccessor && accessorParamType != null)
                {
                    var mExpr = CurrentMethodExpr(default, out var cachedField);
                    var mRef = cachedField ?? mExpr;
                    var hType = HolderTypeName(accessorParamType);
                    var hName = HolderLocalName(accessorParamName!, prefix);
                    if (targetLambda != null && !hasImplementation)
                    {
                        createSb.Append("new MethodInvocation(this, ").Append(mExpr).Append(", ").Append(targetLambda)
                            .Append(", ArgumentCollection.Create<").Append(hType).Append(">(").Append(mRef)
                            .Append(".GetParameters(), ").Append(hName).Append("), false)");
                    }
                    else
                    {
                        createSb.Append("MethodInvocation.Create<").Append(hType).Append(">(this, ").Append(mExpr);
                        if (targetLambda != null)
                            createSb.Append(", ").Append(targetLambda);
                        createSb.Append(", ").Append(hName).Append(')');
                    }
                }
                else
                {
                    var values = new string[parameters.Length];
                    for (var i = 0; i < parameters.Length; i++)
                    {
                        var p = parameters[i];
                        values[i] = GetHolder(p.Type) != HolderKind.None
                            ? HolderLocalName(p.Name, prefix)
                            : EscapeIdentifier(p.Name);
                    }
                    EmitCreateInvocation(createSb, parameters, values, targetLambda, typeParameters, null, hasImplementation);
                }

                var createExpr = createSb.ToString();
                var pipelineCall = returnIsStruct || returnIsPointer || returnType == null
                    ? "this.pipeline.Execute(" + createExpr + ")"
                    : returnsByRef
                        ? "this.pipeline.ExecuteRef<" + returnType.FmtType() + ">(" + createExpr + ")"
                        : "this.pipeline.Execute<" + returnType.FmtType() + ">(" + createExpr + ")";

                var bodyIndent = finallyList.Count > 0 ? sIndent + "    " : sIndent;
                if (finallyList.Count > 0)
                    sb.Append(sIndent).Append("try\n").Append(sIndent).Append("{\n");

                if (hasOutputs)
                {
                    var outputsVar = prefix + prefix + "outputs";
                    sb.Append(bodyIndent).Append("var ").Append(outputsVar).Append(" = this.pipeline.Invoke(").Append(createExpr).Append(", true);\n");
                    foreach (var p in parameters)
                    {
                        if (!WritesBack(p) || GetHolder(p.Type) == HolderKind.StructRef)
                            continue;
                        if (GetHolder(p.Type) == HolderKind.PointerRef)
                        {
                            sb.Append(bodyIndent).Append(EscapeIdentifier(p.Name)).Append(" = (")
                                .Append(p.Type.FmtType()).Append(')').Append(outputsVar)
                                .Append(".Outputs.Get<PointerRef>(").Append(SymbolDisplay.FormatLiteral(p.Name, true)).Append(").Value;\n");
                        }
                        else
                        {
                            sb.Append(bodyIndent).Append(EscapeIdentifier(p.Name)).Append(" = ")
                                .Append(ReadValue(outputsVar + ".Outputs", p.Type.FmtType(), p.Name)).Append(";\n");
                        }
                    }
                    pipelineCall = outputsVar;
                }

                if (returnType == null)
                {
                    if (!hasOutputs)
                        sb.Append(bodyIndent).Append(pipelineCall).Append(";\n");
                }
                else if (returnIsStruct)
                {
                    var resVar = prefix + prefix + "result";
                    sb.Append(bodyIndent).Append("var ").Append(resVar).Append(" = ").Append(pipelineCall).Append(";\n");
                    sb.Append(bodyIndent).Append(returned).Append(" = ((").Append(HolderTypeName(returnType)).Append(')')
                        .Append(resVar).Append(".GetReturnValue(typeof(").Append(returnType.FmtRuntime())
                        .Append("))!).Value;\n");
                    sb.Append(bodyIndent).Append("return ").Append(returned).Append(";\n");
                }
                else if (returnIsPointer)
                {
                    var resVar = prefix + prefix + "result";
                    sb.Append(bodyIndent).Append("var ").Append(resVar).Append(" = ").Append(pipelineCall).Append(";\n");
                    sb.Append(bodyIndent).Append("return (").Append(returnType.FmtType()).Append(")((PointerRef)")
                        .Append(resVar).Append(".GetReturnValue(typeof(").Append(returnType.FmtRuntime())
                        .Append("))!).Value;\n");
                }
                else if (returnsByRef)
                {
                    sb.Append(bodyIndent).Append("return ref ");
                    if (hasOutputs)
                        sb.Append(pipelineCall).Append(".AsRef<").Append(returnType.FmtType()).Append(">().Value;\n");
                    else
                        sb.Append(pipelineCall).Append(".Value;\n");
                }
                else
                {
                    sb.Append(bodyIndent).Append("return ");
                    if (hasOutputs)
                        sb.Append('(').Append(returnType.FmtType()).Append(')').Append(pipelineCall)
                            .Append(".GetReturnValue(typeof(").Append(returnType.FmtRuntime()).Append("));\n");
                    else
                        sb.Append(pipelineCall).Append(";\n");
                }

                if (finallyList.Count > 0)
                {
                    sb.Append(sIndent).Append("}\n").Append(sIndent).Append("finally\n").Append(sIndent).Append("{\n");
                    foreach (var stmt in finallyList)
                        sb.Append(bodyIndent).Append(stmt).Append('\n');
                    sb.Append(sIndent).Append("}\n");
                }

                sb.Append(indent).Append("}\n");
            }

            static string BuildHoldTargetLambda(
                string? baseCall,
                string? forwarded,
                ITypeSymbol? returnType,
                bool returnIsStruct,
                bool returnIsPointer,
                string returnedRef,
                ImmutableArray<IParameterSymbol> parameters,
                string prefix,
                string targetName,
                string invocationName,
                bool isAccessor,
                string? accessorParamName,
                ITypeSymbol? accessorParamType)
            {
                var lsb = new StringBuilder();
                lsb.Append('(').Append(targetName).Append(", ").Append(invocationName).Append(") => { ");

                if (!isAccessor)
                {
                    foreach (var p in parameters)
                    {
                        if (!CapturedByRef(p) || GetHolder(p.Type) == HolderKind.StructRef)
                            continue;
                        if (GetHolder(p.Type) == HolderKind.PointerRef)
                        {
                            lsb.Append("var ").Append(prefix).Append(p.Name).Append(" = (")
                                .Append(p.Type.FmtType()).Append(')').Append(HolderLocalName(p.Name, prefix)).Append(".Value; ");
                        }
                        else
                        {
                            lsb.Append("var ").Append(prefix).Append(p.Name).Append(" = ")
                                .Append(PipelineValueExpr(p.Type, p.Name, invocationName)).Append("; ");
                        }
                    }
                }

                var valueExpr = "null";
                if (forwarded == null)
                {
                    if (returnIsStruct)
                    {
                        lsb.Append(returnedRef).Append(".Value = ").Append(baseCall).Append("; ");
                        valueExpr = returnedRef;
                    }
                    else if (returnType == null)
                    {
                        lsb.Append(baseCall).Append("; ");
                    }
                    else
                    {
                        var valVar = prefix + prefix + "value";
                        var expr = returnIsPointer ? "new PointerRef((void*)" + baseCall + ")" : baseCall;
                        lsb.Append("var ").Append(valVar).Append(" = ").Append(expr).Append("; ");
                        valueExpr = valVar;
                    }
                }
                else
                {
                    string InvokeBranch(string? call)
                    {
                        if (call == null)
                            return "throw new global::System.NotImplementedException();";
                        if (call == UnsupportedForwardSentinel)
                            return "throw new global::System.NotSupportedException(\"Cannot forward a protected member.\");";
                        if (call == UnsupportedInitForwardSentinel)
                            return "throw new global::System.NotSupportedException(\"Cannot forward an init-only accessor.\");";
                        if (returnIsStruct)
                            return returnedRef + ".Value = " + call + ";";
                        if (returnType == null)
                            return call + ";";
                        var stored = returnIsPointer ? "new PointerRef((void*)" + call + ")" : call;
                        return prefix + prefix + "value = " + stored + ";";
                    }

                    if (returnIsStruct)
                    {
                        valueExpr = returnedRef;
                    }
                    else if (returnType != null)
                    {
                        var valType = returnIsPointer ? "PointerRef" : returnType.TypeKind == TypeKind.Dynamic ? "object" : returnType.FmtType();
                        lsb.Append(valType).Append(' ').Append(prefix).Append(prefix).Append("value; ");
                        valueExpr = prefix + prefix + "value";
                    }

                    lsb.Append("if (object.ReferenceEquals(").Append(targetName).Append(", this)) ")
                        .Append(InvokeBranch(baseCall)).Append(" else ").Append(InvokeBranch(forwarded)).Append(' ');
                }

                if (!isAccessor)
                {
                    foreach (var p in parameters)
                    {
                        if (CapturedByRef(p) && GetHolder(p.Type) == HolderKind.PointerRef)
                            lsb.Append(HolderLocalName(p.Name, prefix)).Append(".Value = (void*)").Append(prefix).Append(p.Name).Append("; ");
                    }
                }

                lsb.Append("return ").Append(invocationName).Append(".CreateValueReturn(").Append(valueExpr).Append(", ");
                if (isAccessor && accessorParamType != null)
                {
                    lsb.Append("new ArgumentCollection(").Append(invocationName).Append(".MethodBase.GetParameters()) { { ")
                        .Append(SymbolDisplay.FormatLiteral(accessorParamName!, true)).Append(", ")
                        .Append(HolderLocalName(accessorParamName!, prefix)).Append(" } }");
                }
                else
                {
                    EmitArgumentCollectionInit(lsb, parameters, invocationName + ".MethodBase", idx =>
                    {
                        var p = parameters[idx];
                        if (GetHolder(p.Type) != HolderKind.None)
                            return HolderLocalName(p.Name, prefix);
                        return CapturedByRef(p) ? prefix + p.Name : EscapeIdentifier(p.Name);
                    });
                }
                lsb.Append("); }");
                return lsb.ToString();
            }

            void EmitPropertyOrIndexer(StringBuilder sb, string indent, IPropertySymbol property, bool isOverride, INamedTypeSymbol? explicitInterface, string? defaultInstance, string? forwardType)
            {
                var getter = property.GetMethod != null && ImplementableAccessor(property.GetMethod, assembly) ? property.GetMethod : null;
                var setter = property.SetMethod != null && ImplementableAccessor(property.SetMethod, assembly) ? property.SetMethod : null;
                if (getter != null)
                {
                    RegisterAot(property.Type);
                    RegisterAwaitable(property.Type);
                }

                var holder = GetHolder(property.Type);
                var isHeldProp = !property.IsIndexer && holder != HolderKind.None;
                var returnsByRef = getter != null && (getter.ReturnsByRef || getter.ReturnsByRefReadonly);

                EmitPropertyAttributes(sb, indent, property, assembly, assembly);
                if (property.IsIndexer && property.MetadataName != "Item" && explicitInterface == null)
                    sb.Append(indent).Append("[global::System.Runtime.CompilerServices.IndexerNameAttribute(")
                        .Append(SymbolDisplay.FormatLiteral(property.MetadataName, true)).Append(")]\n");
                sb.Append(indent).Append("[CompilerGenerated]\n");
                sb.Append(indent);
                var isUnsafe = UsesPointerType(property.Type) || property.Parameters.Any(p => UsesPointerType(p.Type));
                EmitModifiers(sb, property, isOverride, explicitInterface != null, assembly, isUnsafe: isUnsafe);
                EmitReturnType(sb, property.Type, getter);
                sb.Append(' ');
                if (explicitInterface != null)
                    sb.Append(explicitInterface.FmtType()).Append('.');
                if (property.IsIndexer)
                {
                    sb.Append("this[");
                    EmitParameterList(sb, property.Parameters, assembly, languageVersion);
                    sb.Append(']');
                }
                else
                {
                    sb.Append(EscapeIdentifier(property.Name));
                }

                var receiver = defaultInstance ?? (isOverride && !property.IsAbstract ? "base" : null);
                var propName = EscapeIdentifier(property.Name);

                if (isHeldProp)
                {
                    sb.Append('\n').Append(indent).Append("{\n");
                    var aIndent = indent + "    ";
                    if (getter != null)
                    {
                        var baseCall = receiver == null ? null : receiver + "." + propName;
                        var inaccessible = explicitInterface == null && IsProtectedOrPrivate(getter.DeclaredAccessibility);
                        var forwarded = forwardType == null ? null
                            : inaccessible ? UnsupportedForwardSentinel
                            : "((" + forwardType + ")__target)." + propName;
                        EmitMemberAttributes(sb, aIndent, getter, AttributeTargets.Method, assembly, includeInherited: !isOverride);
                        if (canAnnotateAot)
                            sb.Append(aIndent).Append(SuppressTrimmingAttr).Append('\n');
                        sb.Append(aIndent);
                        if (property.ContainingType.TypeKind != TypeKind.Interface)
                            EmitNarrowedModifiers(sb, property, getter, assembly);
                        sb.Append("get\n");
                        EmitHoldBody(sb, aIndent, ImmutableArray<IParameterSymbol>.Empty, property.Type, returnsByRef, default,
                            baseCall, forwarded, "_", "__target", "__invocation",
                            overrideTargetLambda: null, initializeOutputs: true, isAccessor: true);
                    }
                    if (setter != null)
                    {
                        var hName = HolderLocalName("value", "_");
                        var rhs = holder == HolderKind.PointerRef
                            ? "(" + property.Type.FmtType() + ")" + hName + ".Value"
                            : hName + ".Value";
                        var inaccessible = explicitInterface == null && IsProtectedOrPrivate(setter.DeclaredAccessibility);
                        EmitMemberAttributes(sb, aIndent, setter, AttributeTargets.Method, assembly, includeInherited: !isOverride);
                        if (canAnnotateAot)
                            sb.Append(aIndent).Append(SuppressTrimmingAttr).Append('\n');
                        sb.Append(aIndent);
                        if (property.ContainingType.TypeKind != TypeKind.Interface)
                            EmitNarrowedModifiers(sb, property, setter, assembly);

                        if (setter.IsInitOnly)
                        {
                            var hasBaseInit = isOverride && !setter.IsAbstract;
                            if (!hasBaseInit)
                            {
                                sb.Append("init\n");
                                EmitHoldBody(sb, aIndent, ImmutableArray<IParameterSymbol>.Empty, null, false, default,
                                    null, UnsupportedInitForwardSentinel, "_", "__target", "__invocation",
                                    overrideTargetLambda: null, initializeOutputs: true, isAccessor: true,
                                    accessorParamName: "value", accessorParamType: property.Type);
                            }
                            else
                            {
                                var bIndent = aIndent + "    ";
                                var mExpr = CurrentMethodExpr(default, out _);
                                var hType = HolderTypeName(property.Type);
                                sb.Append("init\n").Append(aIndent).Append("{\n");
                                sb.Append(bIndent).Append("if (this.pipeline.TryGetDirectTarget(out var __direct))\n")
                                    .Append(bIndent).Append("{\n")
                                    .Append(bIndent).Append("    if (__direct != null && !object.ReferenceEquals(__direct, this)) throw new global::System.NotSupportedException(\"Cannot forward an init-only accessor.\");\n")
                                    .Append(bIndent).Append("    base.").Append(propName).Append(" = value;\n")
                                    .Append(bIndent).Append("    return;\n")
                                    .Append(bIndent).Append("}\n");
                                sb.Append(bIndent).Append("var __called = false;\n");
                                if (holder == HolderKind.PointerRef)
                                {
                                    sb.Append(bIndent).Append("void* __value = default;\n");
                                    sb.Append(bIndent).Append("var ").Append(hName).Append(" = new PointerRef((void*)value);\n");
                                    sb.Append(bIndent).Append("this.pipeline.Execute(MethodInvocation.Create<").Append(hType)
                                        .Append(">(this, ").Append(mExpr).Append(", (__target, __invocation) => { if (!object.ReferenceEquals(__target, this)) throw new global::System.NotSupportedException(\"Cannot forward an init-only accessor.\"); __called = true; __value = __invocation.Arguments.Get<PointerRef>(\"value\").Value; return __invocation.CreateReturn(); }, ")
                                        .Append(hName).Append("));\n");
                                    sb.Append(bIndent).Append("if (__called) base.").Append(propName).Append(" = (")
                                        .Append(property.Type.FmtType()).Append(")__value;\n");
                                }
                                else
                                {
                                    sb.Append(bIndent).Append("var ").Append(hName).Append(" = new ").Append(hType).Append("(ref value);\n");
                                    sb.Append(bIndent).Append("try\n").Append(bIndent).Append("{\n");
                                    sb.Append(bIndent).Append("    this.pipeline.Execute(MethodInvocation.Create<").Append(hType)
                                        .Append(">(this, ").Append(mExpr).Append(", (__target, __invocation) => { if (!object.ReferenceEquals(__target, this)) throw new global::System.NotSupportedException(\"Cannot forward an init-only accessor.\"); __called = true; return __invocation.CreateReturn(); }, ")
                                        .Append(hName).Append("));\n");
                                    sb.Append(bIndent).Append("}\n").Append(bIndent).Append("finally\n").Append(bIndent).Append("{\n");
                                    sb.Append(bIndent).Append("    ").Append(hName).Append(".Invalidate(ref value);\n");
                                    sb.Append(bIndent).Append("}\n");
                                    sb.Append(bIndent).Append("if (__called) base.").Append(propName).Append(" = value;\n");
                                }
                                sb.Append(aIndent).Append("}\n");
                            }
                        }
                        else
                        {
                            var baseCall = receiver == null ? null : receiver + "." + propName + " = " + rhs;
                            var forwarded = forwardType == null ? null
                                : inaccessible ? UnsupportedForwardSentinel
                                : "((" + forwardType + ")__target)." + propName + " = " + rhs;
                            sb.Append("set\n");
                            EmitHoldBody(sb, aIndent, ImmutableArray<IParameterSymbol>.Empty, null, false, default,
                                baseCall, forwarded, "_", "__target", "__invocation",
                                overrideTargetLambda: null, initializeOutputs: true, isAccessor: true,
                                accessorParamName: "value", accessorParamType: property.Type);
                        }
                    }
                    sb.Append(indent).Append("}\n");
                    return;
                }

                var prefix = property.IsIndexer ? LocalPrefix(property.Parameters) : "_";
                var targetName = prefix + prefix + "target";
                var invocationName = prefix + prefix + "invocation";

                string FormatIndexerAccess(string recv)
                {
                    var isb = new StringBuilder();
                    isb.Append(recv).Append('[');
                    for (var i = 0; i < property.Parameters.Length; i++)
                    {
                        if (i > 0) isb.Append(", ");
                        isb.Append(PipelineValueExpr(property.Parameters[i].Type, property.Parameters[i].Name, invocationName));
                    }
                    isb.Append(']');
                    return isb.ToString();
                }

                var canCompactPropBase = useCompactDispatch &&
                    !isOverride &&
                    explicitInterface == null &&
                    receiver == null &&
                    !property.IsIndexer &&
                    !isHeldProp &&
                    !isUnsafe &&
                    forwardType != null;
                var canCompactGetter = canCompactPropBase &&
                    getter != null &&
                    !returnsByRef &&
                    !IsProtectedOrPrivate(getter.DeclaredAccessibility) &&
                    IsUniqueClrName(getter.Name);
                var canCompactSetter = canCompactPropBase &&
                    setter != null &&
                    !setter.IsInitOnly &&
                    !IsProtectedOrPrivate(setter.DeclaredAccessibility) &&
                    IsUniqueClrName(setter.Name);

                // Get-only without AOT attribute & without getter attributes can be expression-bodied.
                var getterHasAttrs = getter != null && HasReplicatedAttributes(getter, AttributeTargets.Method, assembly, !isOverride);
                if (getter != null && !returnsByRef && setter == null && !getterHasAttrs && (!canAnnotateAot || canCompactGetter) &&
                    (property.ContainingType.TypeKind == TypeKind.Interface || getter.DeclaredAccessibility == property.DeclaredAccessibility))
                {
                    if (canCompactGetter)
                    {
                        var slotIndex = compactSlots.Count;
                        var expr = "{0}." + propName;
                        var forwardBody = ReturnValueStmt(property.Type.TypeKind == TypeKind.Dynamic ? "(object)" + expr : expr);
                        compactSlots.Add(new CompactSlot(getter.Name, contractType!, forwardType!, forwardBody));
                        var retTypeStr = property.Type.TypeKind == TypeKind.Dynamic ? "object" : property.Type.FmtType();
                        if (canUseDirectTarget && baseType == null)
                        {
                            sb.Append(" => ").Append(DirectTargetExpr()).Append(" is { } __dt ? ((")
                                .Append(forwardType).Append(")__dt).").Append(propName)
                                .Append(" : StuntDispatch.Execute<").Append(retTypeStr)
                                .Append(">(this.pipeline, this, __stunt_m ??= __stunt_init(), ").Append(slotIndex).Append(");\n");
                        }
                        else
                        {
                            sb.Append(" => StuntDispatch.Execute<").Append(retTypeStr)
                                .Append(">(this.pipeline, this, __stunt_m ??= __stunt_init(), ").Append(slotIndex).Append(");\n");
                        }
                        return;
                    }

                    var baseCall = receiver == null ? null : (property.IsIndexer ? FormatIndexerAccess(receiver) : receiver + "." + propName);
                    var inaccessible = explicitInterface == null && IsProtectedOrPrivate(getter.DeclaredAccessibility);
                    var forwarded = forwardType == null ? null
                        : inaccessible ? UnsupportedForwardSentinel
                        : (property.IsIndexer ? FormatIndexerAccess("((" + forwardType + ")" + targetName + ")") : "((" + forwardType + ")" + targetName + ")." + propName);
                    sb.Append(" => ");
                    EmitExecuteExpression(sb, property.Type, false, property.Parameters, baseCall, forwarded, default, targetName, invocationName);
                    sb.Append(";\n");
                    return;
                }

                sb.Append('\n').Append(indent).Append("{\n");
                var accIndent = indent + "    ";
                if (getter != null)
                {
                    EmitMemberAttributes(sb, accIndent, getter, AttributeTargets.Method, assembly, includeInherited: !isOverride);
                    if (canCompactGetter)
                    {
                        var slotIndex = compactSlots.Count;
                        var expr = "{0}." + propName;
                        var forwardBody = ReturnValueStmt(property.Type.TypeKind == TypeKind.Dynamic ? "(object)" + expr : expr);
                        compactSlots.Add(new CompactSlot(getter.Name, contractType!, forwardType!, forwardBody));
                        var retTypeStr = property.Type.TypeKind == TypeKind.Dynamic ? "object" : property.Type.FmtType();
                        if (canUseDirectTarget && baseType == null)
                        {
                            sb.Append(accIndent).Append("get => ").Append(DirectTargetExpr()).Append(" is { } __dt ? ((")
                                .Append(forwardType).Append(")__dt).").Append(propName)
                                .Append(" : StuntDispatch.Execute<").Append(retTypeStr)
                                .Append(">(this.pipeline, this, __stunt_m ??= __stunt_init(), ").Append(slotIndex).Append(");\n");
                        }
                        else
                        {
                            sb.Append(accIndent).Append("get => StuntDispatch.Execute<").Append(retTypeStr)
                                .Append(">(this.pipeline, this, __stunt_m ??= __stunt_init(), ").Append(slotIndex).Append(");\n");
                        }
                    }
                    else
                    {
                        var baseCall = receiver == null ? null : (property.IsIndexer ? FormatIndexerAccess(receiver) : receiver + "." + propName);
                        var inaccessible = explicitInterface == null && IsProtectedOrPrivate(getter.DeclaredAccessibility);
                        var forwarded = forwardType == null ? null
                            : inaccessible ? UnsupportedForwardSentinel
                            : (property.IsIndexer ? FormatIndexerAccess("((" + forwardType + ")" + targetName + ")") : "((" + forwardType + ")" + targetName + ")." + propName);

                        if (canAnnotateAot)
                            sb.Append(accIndent).Append(SuppressTrimmingAttr).Append('\n');
                        sb.Append(accIndent);
                        if (property.ContainingType.TypeKind != TypeKind.Interface)
                            EmitNarrowedModifiers(sb, property, getter, assembly);
                        if (returnsByRef)
                        {
                            var directForward = forwardType == null ? null : inaccessible ? UnsupportedForwardSentinel : forwardType;
                            sb.Append("get\n").Append(accIndent).Append("{\n");
                            EmitReferenceDispatch(sb, accIndent + "    ", getter, receiver, directForward, prefix);
                            sb.Append(accIndent).Append("    return ref ");
                        }
                        else
                            sb.Append("get => ");
                        EmitExecuteExpression(sb, property.Type, returnsByRef, property.Parameters, baseCall, forwarded, default, targetName, invocationName);
                        if (returnsByRef)
                            sb.Append(".Value;\n").Append(accIndent).Append("}\n");
                        else
                            sb.Append(";\n");
                    }
                }
                if (setter != null)
                {
                    EmitMemberAttributes(sb, accIndent, setter, AttributeTargets.Method, assembly, includeInherited: !isOverride);
                    if (canCompactSetter)
                    {
                        var slotIndex = compactSlots.Count;
                        var forwardBody = "{0}." + propName + " = " + ReadIndexValue(property.Type, 0) + "; " + ReturnVoidStmt();
                        compactSlots.Add(new CompactSlot(setter.Name, contractType!, forwardType!, forwardBody));
                        var valTypeStr = property.Type.TypeKind == TypeKind.Dynamic ? "object" : property.Type.FmtType();
                        var valArg = property.Type.TypeKind == TypeKind.Dynamic ? "(object)value" : "value";
                        if (canUseDirectTarget && baseType == null)
                        {
                            sb.Append(accIndent).Append("set { if (").Append(DirectTargetExpr()).Append(" is { } __dt) { ((")
                                .Append(forwardType).Append(")__dt).").Append(propName)
                                .Append(" = value; return; } StuntDispatch.Execute<").Append(valTypeStr)
                                .Append(">(this.pipeline, this, __stunt_m ??= __stunt_init(), ").Append(slotIndex).Append(", ").Append(valArg).Append("); }\n");
                        }
                        else
                        {
                            sb.Append(accIndent).Append("set => StuntDispatch.Execute<").Append(valTypeStr)
                                .Append(">(this.pipeline, this, __stunt_m ??= __stunt_init(), ").Append(slotIndex).Append(", ").Append(valArg).Append(");\n");
                        }
                    }
                    else
                    {
                        var valueExpr = PipelineValueExpr(property.Type, "value", invocationName);
                        var inaccessible = explicitInterface == null && IsProtectedOrPrivate(setter.DeclaredAccessibility);

                        if (canAnnotateAot)
                            sb.Append(accIndent).Append(SuppressTrimmingAttr).Append('\n');
                        sb.Append(accIndent);
                        if (property.ContainingType.TypeKind != TypeKind.Interface)
                            EmitNarrowedModifiers(sb, property, setter, assembly);

                        if (setter.IsInitOnly)
                        {
                            var hasBaseInit = isOverride && !setter.IsAbstract;
                            if (!hasBaseInit)
                            {
                                sb.Append("init => ");
                                EmitSetterExecuteExpression(sb, property.Parameters, property.Type, null, UnsupportedInitForwardSentinel, targetName, invocationName);
                                sb.Append(";\n");
                            }
                            else
                            {
                                var bIndent = accIndent + "    ";
                                var directVar = prefix + prefix + "direct";
                                var calledVar = prefix + prefix + "called";
                                var valLocal = prefix + prefix + "value";
                                sb.Append("init\n").Append(accIndent).Append("{\n");
                                sb.Append(bIndent).Append("if (this.pipeline.TryGetDirectTarget(out var ").Append(directVar).Append("))\n")
                                    .Append(bIndent).Append("{\n")
                                    .Append(bIndent).Append("    if (").Append(directVar).Append(" != null && !object.ReferenceEquals(").Append(directVar).Append(", this)) throw new global::System.NotSupportedException(\"Cannot forward an init-only accessor.\");\n")
                                    .Append(bIndent).Append("    base");
                                if (property.IsIndexer)
                                {
                                    sb.Append('[');
                                    EmitForwardArguments(sb, property.Parameters);
                                    sb.Append(']');
                                }
                                else
                                {
                                    sb.Append('.').Append(propName);
                                }
                                sb.Append(" = value;\n")
                                    .Append(bIndent).Append("    return;\n")
                                    .Append(bIndent).Append("}\n");

                                sb.Append(bIndent).Append("var ").Append(calledVar).Append(" = false;\n");
                                for (var i = 0; i < property.Parameters.Length; i++)
                                {
                                    var pt = property.Parameters[i].Type;
                                    var pTypeStr = pt.TypeKind == TypeKind.Dynamic ? "object" : pt.FmtType();
                                    sb.Append(bIndent).Append(pTypeStr).Append(' ').Append(prefix).Append("p").Append(i).Append(" = default!;\n");
                                }
                                var vTypeStr = property.Type.TypeKind == TypeKind.Dynamic ? "object" : property.Type.FmtType();
                                sb.Append(bIndent).Append(vTypeStr).Append(' ').Append(valLocal).Append(" = default!;\n");

                                var lambdaSb = new StringBuilder();
                                lambdaSb.Append('(').Append(targetName).Append(", ").Append(invocationName).Append(") => { if (!object.ReferenceEquals(")
                                    .Append(targetName).Append(", this)) throw new global::System.NotSupportedException(\"Cannot forward an init-only accessor.\"); ")
                                    .Append(calledVar).Append(" = true; ");
                                for (var i = 0; i < property.Parameters.Length; i++)
                                {
                                    var p = property.Parameters[i];
                                    lambdaSb.Append(prefix).Append("p").Append(i).Append(" = ").Append(PipelineValueExpr(p.Type, p.Name, invocationName)).Append("; ");
                                }
                                lambdaSb.Append(valLocal).Append(" = ").Append(valueExpr).Append("; return ").Append(invocationName).Append(".CreateReturn(); }");

                                sb.Append(bIndent);
                                EmitSetterExecuteWithLambda(sb, property.Parameters, property.Type, lambdaSb.ToString(), hasImplementation: true);
                                sb.Append(";\n");

                                sb.Append(bIndent).Append("if (").Append(calledVar).Append(") base");
                                if (property.IsIndexer)
                                {
                                    sb.Append('[');
                                    for (var i = 0; i < property.Parameters.Length; i++)
                                    {
                                        if (i > 0) sb.Append(", ");
                                        sb.Append(prefix).Append("p").Append(i);
                                    }
                                    sb.Append(']');
                                }
                                else
                                {
                                    sb.Append('.').Append(propName);
                                }
                                sb.Append(" = ").Append(valLocal).Append(";\n");
                                sb.Append(accIndent).Append("}\n");
                            }
                        }
                        else
                        {
                            var baseCall = receiver == null ? null : ((property.IsIndexer ? FormatIndexerAccess(receiver) : receiver + "." + propName) + " = " + valueExpr);
                            var forwarded = forwardType == null ? null
                                : inaccessible ? UnsupportedForwardSentinel
                                : ((property.IsIndexer ? FormatIndexerAccess("((" + forwardType + ")" + targetName + ")") : "((" + forwardType + ")" + targetName + ")." + propName) + " = " + valueExpr);
                            sb.Append("set => ");
                            EmitSetterExecuteExpression(sb, property.Parameters, property.Type, baseCall, forwarded, targetName, invocationName);
                            sb.Append(";\n");
                        }
                    }
                }
                sb.Append(indent).Append("}\n");
            }

            void EmitSetterExecuteExpression(
                StringBuilder sb,
                ImmutableArray<IParameterSymbol> indexParams,
                ITypeSymbol valueType,
                string? baseCall,
                string? forwarded,
                string targetName,
                string invocationName)
            {
                string? targetLambda = null;
                var hasImplementation = true;
                if (baseCall != null || forwarded != null)
                {
                    if (forwarded == null)
                        targetLambda = "(" + targetName + ", " + invocationName + ") => { " + baseCall + "; return " + invocationName + ".CreateReturn(); }";
                    else
                    {
                        hasImplementation = baseCall != null;
                        targetLambda = FormatBranchLambda(null, baseCall, forwarded, targetName, invocationName);
                    }
                }

                EmitSetterExecuteWithLambda(sb, indexParams, valueType, targetLambda, hasImplementation);
            }

            void EmitSetterExecuteWithLambda(
                StringBuilder sb,
                ImmutableArray<IParameterSymbol> indexParams,
                ITypeSymbol valueType,
                string? targetLambda,
                bool hasImplementation)
            {
                var totalCount = indexParams.Length + 1;
                var methodExpr = CurrentMethodExpr(default, out var cachedField);
                var methodRef = cachedField ?? methodExpr;

                string TypeAt(int idx) => (idx < indexParams.Length ? indexParams[idx].Type : valueType).FmtType();
                string NameAt(int idx) => idx < indexParams.Length ? indexParams[idx].Name : "value";
                string ValAt(int idx)
                {
                    var t = idx < indexParams.Length ? indexParams[idx].Type : valueType;
                    var id = idx < indexParams.Length ? EscapeIdentifier(indexParams[idx].Name) : "value";
                    return t.TypeKind == TypeKind.Dynamic ? "(object)" + id : id;
                }

                sb.Append("this.pipeline.Execute(");
                if (targetLambda != null && !hasImplementation)
                {
                    sb.Append("new MethodInvocation(this, ").Append(methodExpr).Append(", ").Append(targetLambda).Append(", ");
                    if (totalCount > 16)
                    {
                        sb.Append("new ArgumentCollection(").Append(methodRef).Append(".GetParameters()) { ");
                        for (var i = 0; i < totalCount; i++)
                        {
                            if (i > 0) sb.Append(", ");
                            sb.Append("{ ").Append(SymbolDisplay.FormatLiteral(NameAt(i), true)).Append(", ").Append(ValAt(i)).Append(" }");
                        }
                        sb.Append(" }");
                    }
                    else
                    {
                        sb.Append("ArgumentCollection.Create<");
                        for (var i = 0; i < totalCount; i++)
                        {
                            if (i > 0) sb.Append(", ");
                            sb.Append(TypeAt(i));
                        }
                        sb.Append(">(").Append(methodRef).Append(".GetParameters()");
                        for (var i = 0; i < totalCount; i++)
                            sb.Append(", ").Append(ValAt(i));
                        sb.Append(')');
                    }
                    sb.Append(", false)");
                }
                else if (totalCount > 16)
                {
                    sb.Append("new MethodInvocation(this, ").Append(methodExpr);
                    if (targetLambda != null) sb.Append(", ").Append(targetLambda);
                    sb.Append(", new ArgumentCollection(").Append(methodRef).Append(".GetParameters()) { ");
                    for (var i = 0; i < totalCount; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        sb.Append("{ ").Append(SymbolDisplay.FormatLiteral(NameAt(i), true)).Append(", ").Append(ValAt(i)).Append(" }");
                    }
                    sb.Append(" })");
                }
                else
                {
                    sb.Append("MethodInvocation.Create<");
                    for (var i = 0; i < totalCount; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        sb.Append(TypeAt(i));
                    }
                    sb.Append(">(this, ").Append(methodExpr);
                    if (targetLambda != null) sb.Append(", ").Append(targetLambda);
                    for (var i = 0; i < totalCount; i++)
                        sb.Append(", ").Append(ValAt(i));
                    sb.Append(')');
                }
                sb.Append(')');
            }

            void EmitEvent(StringBuilder sb, string indent, IEventSymbol ev, bool isOverride, INamedTypeSymbol? explicitInterface, string? defaultInstance, string? forwardType)
            {
                var evName = EscapeIdentifier(ev.Name);
                var evType = ev.Type.FmtType();
                var handler = PipelineValueExpr(ev.Type, "value", "__invocation");
                var inaccessible = explicitInterface == null && IsProtectedOrPrivate(ev.DeclaredAccessibility);
                var isVirtualBase = defaultInstance == null && virtualEvents != null && virtualEvents.Contains(ev.Name);

                EmitMemberAttributes(sb, indent, ev, AttributeTargets.Event, assembly, includeInherited: true);
                sb.Append(indent).Append("[CompilerGenerated]\n");
                sb.Append(indent);
                EmitModifiers(sb, ev, isOverride, explicitInterface != null, assembly, UsesPointerType(ev.Type));
                sb.Append("event ").Append(evType).Append(' ');
                if (explicitInterface != null)
                    sb.Append(explicitInterface.FmtType()).Append('.');
                sb.Append(evName).Append('\n').Append(indent).Append("{\n");

                var aIndent = indent + "    ";
                var isUnsafe = UsesPointerType(ev.Type);
                var canCompactEvent = useCompactDispatch &&
                    !isOverride &&
                    explicitInterface == null &&
                    defaultInstance == null &&
                    !isVirtualBase &&
                    !isUnsafe &&
                    forwardType != null &&
                    !inaccessible &&
                    ev.AddMethod != null &&
                    ev.RemoveMethod != null &&
                    IsUniqueClrName(ev.AddMethod.Name) &&
                    IsUniqueClrName(ev.RemoveMethod.Name);

                void EmitAccessor(string kind, string op, IMethodSymbol? acc)
                {
                    if (acc != null)
                        EmitMemberAttributes(sb, aIndent, acc, AttributeTargets.Method, assembly, includeInherited: !isOverride);
                    if (canCompactEvent && acc != null)
                    {
                        var slotIndex = compactSlots.Count;
                        var forwardBody = "{0}." + evName + " " + op + " " + ReadIndexValue(ev.Type, 0) + "; return __invocation.CreateReturn();";
                        compactSlots.Add(new CompactSlot(acc.Name, contractType!, forwardType!, forwardBody));
                        sb.Append(aIndent).Append(kind).Append(" => StuntDispatch.Execute<").Append(evType)
                            .Append(">(this.pipeline, this, __stunt_m ??= __stunt_init(), ").Append(slotIndex).Append(", value);\n");
                        return;
                    }

                    if (canAnnotateAot)
                        sb.Append(aIndent).Append(SuppressTrimmingAttr).Append('\n');
                    sb.Append(aIndent).Append(kind).Append(" => ");

                    string? baseCall = defaultInstance != null
                        ? defaultInstance + "." + evName + " " + op + " " + handler
                        : isVirtualBase
                            ? "base." + evName + " " + op + " " + handler
                            : null;
                    string? forwarded = forwardType == null ? null
                        : inaccessible ? UnsupportedForwardSentinel
                        : "((" + forwardType + ")__target)." + evName + " " + op + " " + handler;

                    EmitSetterExecuteExpression(sb, ImmutableArray<IParameterSymbol>.Empty, ev.Type, baseCall, forwarded, "__target", "__invocation");
                    sb.Append(";\n");
                }

                EmitAccessor("add", "+=", ev.AddMethod);
                EmitAccessor("remove", "-=", ev.RemoveMethod);
                sb.Append(indent).Append("}\n");
            }

            void EmitDelegateMembers(StringBuilder sb, string indent, INamedTypeSymbol delegateType, IMethodSymbol invoke)
            {
                RegisterAot(invoke.ReturnType);
                RegisterAwaitable(invoke.ReturnType);
                foreach (var p in invoke.Parameters)
                {
                    if (p.RefKind == RefKind.Out)
                        RegisterAot(p.Type);
                }

                var prefix = LocalPrefix(invoke.Parameters);
                var methodField = prefix + "invokeMethod";
                sb.Append(indent).Append("private static MethodBase ").Append(methodField).Append(";\n");

                if (canAnnotateAot)
                    sb.Append(indent).Append(SuppressTrimmingAttr).Append('\n');
                sb.Append(indent).Append("[CompilerGenerated]\n");
                sb.Append(indent).Append("public ").Append(shortName).Append('(').Append(delegateType.FmtBase())
                    .Append(" implementation) => this.implementation = implementation;\n");

                var parameters = invoke.Parameters;
                var returnHolder = GetHolder(invoke.ReturnType);
                var returnsByRef = invoke.ReturnsByRef || invoke.ReturnsByRefReadonly;
                var writesBack = parameters.Any(WritesBack);
                var isUnsafe = UsesPointerType(invoke.ReturnType) ||
                    parameters.Any(p => UsesPointerType(p.Type));

                if (canAnnotateAot)
                    sb.Append(indent).Append(SuppressTrimmingAttr).Append('\n');
                sb.Append(indent).Append("[CompilerGenerated]\n");
                sb.Append(indent).Append(isUnsafe ? "public unsafe " : "public ");
                if (invoke.ReturnsVoid)
                    sb.Append("void");
                else
                    EmitReturnType(sb, invoke.ReturnType, invoke);
                sb.Append(" Invoke(");
                EmitParameterList(sb, parameters, assembly, languageVersion);
                sb.Append(")\n").Append(indent).Append("{\n");

                var sIndent = indent + "    ";
                EmitReferenceDispatch(sb, sIndent, invoke, "this.implementation", delegateType.FmtBase(), prefix);
                var methodVar = prefix + "method";
                sb.Append(sIndent).Append("var ").Append(methodVar).Append(" = (").Append(methodField).Append(" ??= ")
                    .Append(CurrentMethodInitializer(delegateType.FmtRuntime())).Append(");\n");

                foreach (var p in parameters)
                {
                    if (p.RefKind == RefKind.Out)
                        sb.Append(sIndent).Append(EscapeIdentifier(p.Name)).Append(" = default;\n");
                }

                var invalidate = new List<string>();
                for (var i = 0; i < parameters.Length; i++)
                {
                    var holder = GetHolder(parameters[i].Type);
                    if (holder == HolderKind.None)
                        continue;
                    var hName = prefix + "h" + i;
                    sb.Append(sIndent).Append("var ").Append(hName).Append(" = ").Append(CreateHolderExpr(parameters[i])).Append(";\n");
                    if (holder == HolderKind.StructRef)
                        invalidate.Add(hName + ".Invalidate(" + RefSlotExpr(parameters[i]) + ");");
                }

                var slot = prefix + "slot";
                if (returnHolder == HolderKind.StructRef)
                {
                    sb.Append(sIndent).Append(invoke.ReturnType.FmtType()).Append(' ').Append(slot).Append(" = default;\n");
                    sb.Append(sIndent).Append("var ").Append(slot).Append("Ref = new ").Append(HolderTypeName(invoke.ReturnType))
                        .Append("(ref ").Append(slot).Append(");\n");
                    invalidate.Add(slot + "Ref.Invalidate(ref " + slot + ");");
                }

                var bodyIndent = invalidate.Count > 0 ? sIndent + "    " : sIndent;
                if (invalidate.Count > 0)
                    sb.Append(sIndent).Append("try\n").Append(sIndent).Append("{\n");

                var invokerVar = prefix + "invoker";
                sb.Append(bodyIndent).Append("global::Stunts.InvokeHandler ").Append(invokerVar).Append(" = ")
                    .Append(BuildDelegateLambda(delegateType, invoke, methodVar, prefix)).Append(";\n");

                var values = new string[parameters.Length];
                for (var i = 0; i < parameters.Length; i++)
                    values[i] = GetHolder(parameters[i].Type) == HolderKind.None
                        ? EscapeIdentifier(parameters[i].Name)
                        : prefix + "h" + i;

                string CreateDelegateInvocation(bool withImpl)
                {
                    var csb = new StringBuilder();
                    EmitCreateInvocation(csb, parameters, values, invokerVar, default, methodVar, hasImplementation: withImpl);
                    return csb.ToString();
                }

                if (!writesBack && returnHolder == HolderKind.None)
                {
                    string CallStmt(bool withImpl)
                    {
                        var inv = CreateDelegateInvocation(withImpl);
                        if (invoke.ReturnsVoid)
                            return "this.pipeline.Execute(" + inv + ");";
                        var retStr = invoke.ReturnType.FmtType();
                        return returnsByRef
                            ? "return ref this.pipeline.ExecuteRef<" + retStr + ">(" + inv + ").Value;"
                            : "return this.pipeline.Execute<" + retStr + ">(" + inv + ");";
                    }

                    sb.Append(bodyIndent).Append("if (this.implementation == null) { ").Append(CallStmt(false))
                        .Append(" } else { ").Append(CallStmt(true)).Append(" }\n");
                }
                else
                {
                    var resultVar = prefix + "result";
                    sb.Append(bodyIndent).Append("var ").Append(resultVar).Append(" = this.implementation == null ? this.pipeline.Invoke(")
                        .Append(CreateDelegateInvocation(false)).Append(", true) : this.pipeline.Invoke(")
                        .Append(CreateDelegateInvocation(true)).Append(", true);\n");

                    foreach (var p in parameters)
                    {
                        if (!WritesBack(p) || GetHolder(p.Type) == HolderKind.StructRef)
                            continue;
                        var holder = GetHolder(p.Type);
                        var carried = DelegateCarriedType(p.Type);
                        var read = ReadValue(resultVar + ".Outputs", carried, p.Name);
                        sb.Append(bodyIndent).Append(EscapeIdentifier(p.Name)).Append(" = ");
                        if (holder == HolderKind.PointerRef)
                            sb.Append('(').Append(p.Type.FmtType()).Append(')').Append(read).Append(".Value;\n");
                        else
                            sb.Append(read).Append(";\n");
                    }

                    if (returnHolder == HolderKind.StructRef)
                    {
                        sb.Append(bodyIndent).Append(slot).Append(" = ((").Append(HolderTypeName(invoke.ReturnType)).Append(')')
                            .Append(resultVar).Append(".GetReturnValue(typeof(").Append(invoke.ReturnType.FmtRuntime()).Append("))!).Value;\n");
                        sb.Append(bodyIndent).Append("return ").Append(slot).Append(";\n");
                    }
                    else if (returnHolder == HolderKind.PointerRef)
                    {
                        sb.Append(bodyIndent).Append("return (").Append(invoke.ReturnType.FmtType()).Append(")((PointerRef)")
                            .Append(resultVar).Append(".GetReturnValue(typeof(").Append(invoke.ReturnType.FmtRuntime()).Append("))!).Value;\n");
                    }
                    else if (returnsByRef)
                    {
                        sb.Append(bodyIndent).Append("return ref ").Append(resultVar).Append(".AsRef<")
                            .Append(invoke.ReturnType.FmtType()).Append(">().Value;\n");
                    }
                    else if (!invoke.ReturnsVoid)
                    {
                        var runtimeType = invoke.ReturnType.TypeKind == TypeKind.Dynamic ? "object" : invoke.ReturnType.FmtRuntime();
                        sb.Append(bodyIndent).Append("return (").Append(invoke.ReturnType.FmtType()).Append(')')
                            .Append(resultVar).Append(".GetReturnValue(typeof(").Append(runtimeType).Append("));\n");
                    }
                }

                if (invalidate.Count > 0)
                {
                    sb.Append(sIndent).Append("}\n").Append(sIndent).Append("finally\n").Append(sIndent).Append("{\n");
                    foreach (var stmt in invalidate)
                        sb.Append(bodyIndent).Append(stmt).Append('\n');
                    sb.Append(sIndent).Append("}\n");
                }

                sb.Append(indent).Append("}\n");
            }

            static string BuildDelegateLambda(INamedTypeSymbol delegateType, IMethodSymbol invoke, string methodVar, string prefix)
            {
                var targetName = prefix + "target";
                var invocationName = prefix + "invocation";
                if (invoke.ReturnsByRef || invoke.ReturnsByRefReadonly)
                    return ForwardingEmitter.RefReturnInvoker(targetName, invocationName);

                var lsb = new StringBuilder();
                var parameters = invoke.Parameters;
                var writesBack = parameters.Any(WritesBack);
                var copyBack = new List<string>();
                var args = new List<string>(parameters.Length);
                var targetDelegate = prefix + "delegate";

                lsb.Append('(').Append(targetName).Append(", ").Append(invocationName).Append(") => { ");
                lsb.Append("var ").Append(targetDelegate).Append(" = object.ReferenceEquals(").Append(targetName)
                    .Append(", this) ? (this.implementation ?? throw new global::System.NotImplementedException()) : ((")
                    .Append(delegateType.FmtBase()).Append(')').Append(targetName).Append("); ");

                for (var i = 0; i < parameters.Length; i++)
                {
                    var p = parameters[i];
                    var local = prefix + "p" + i;
                    var carried = DelegateCarriedType(p.Type);
                    lsb.Append(carried).Append(' ').Append(local).Append(" = ")
                        .Append(ReadValue(invocationName + ".Arguments", carried, p.Name)).Append("; ");

                    var holder = GetHolder(p.Type);
                    var expr = local;
                    if (holder == HolderKind.StructRef)
                    {
                        expr = local + ".Value";
                    }
                    else if (holder == HolderKind.PointerRef)
                    {
                        expr = "(" + p.Type.FmtType() + ")" + local + ".Value";
                        if (p.RefKind != RefKind.None)
                        {
                            var ptr = prefix + "v" + i;
                            lsb.Append(p.Type.FmtType()).Append(' ').Append(ptr).Append(" = ").Append(expr).Append("; ");
                            if (WritesBack(p))
                                copyBack.Add(local + ".Value = (void*)" + ptr + ";");
                            expr = ptr;
                        }
                    }

                    var refPrefix = p.RefKind switch
                    {
                        RefKind.Ref => "ref ",
                        RefKind.Out => "out ",
                        RefKind.In or RefKind.RefReadOnlyParameter => "in ",
                        _ => "",
                    };
                    args.Add(refPrefix + expr);
                }

                var call = targetDelegate + "(" + string.Join(", ", args) + ")";
                var returnHolder = GetHolder(invoke.ReturnType);
                if (invoke.ReturnsVoid)
                {
                    lsb.Append(call).Append("; ");
                }
                else if (returnHolder == HolderKind.StructRef)
                {
                    lsb.Append(prefix).Append("slotRef.Value = ").Append(call).Append("; ");
                    call = prefix + "slotRef";
                }
                else
                {
                    if (returnHolder == HolderKind.PointerRef)
                        call = "new PointerRef((void*)" + call + ")";
                    if (writesBack)
                    {
                        lsb.Append("var ").Append(prefix).Append("returned = ").Append(call).Append("; ");
                        call = prefix + "returned";
                    }
                    if (invoke.ReturnType.TypeKind == TypeKind.Dynamic)
                        call = "(object)(" + call + ")";
                }

                for (var i = 0; i < copyBack.Count; i++)
                    lsb.Append(copyBack[i]).Append(' ');

                if (invoke.ReturnsVoid && !writesBack)
                {
                    lsb.Append("return ").Append(invocationName).Append(".CreateReturn();");
                }
                else if (!writesBack)
                {
                    lsb.Append("return ").Append(invocationName).Append(".CreateValueReturn(").Append(call).Append(", ").Append(invocationName).Append(".Arguments);");
                }
                else
                {
                    lsb.Append("return ").Append(invocationName).Append(".CreateValueReturn(").Append(invoke.ReturnsVoid ? "null" : call).Append(", ");
                    EmitArgumentCollectionInit(lsb, parameters, methodVar, idx => prefix + "p" + idx);
                    lsb.Append(");");
                }
                lsb.Append(" }");
                return lsb.ToString();
            }

            static string DelegateCarriedType(ITypeSymbol type)
            {
                if (GetHolder(type) != HolderKind.None)
                    return HolderTypeName(type);
                if (type.TypeKind == TypeKind.Dynamic)
                    return "object";
                return IsNullableValueType(type)
                    ? type.FmtType()
                    : type.FmtRuntime();
            }

            static bool IsNullableValueType(ITypeSymbol type)
                => type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;

            static bool HasReplicatedAttributes(ISymbol symbol, AttributeTargets target, IAssemblySymbol assembly, bool includeInherited)
            {
                foreach (var attr in symbol.GetAttributes())
                {
                    if (TryFormatAttribute(attr, symbol, target, assembly, includeInherited, null, out _))
                        return true;
                }
                return false;
            }

            // --- Inline Native AOT registrations (mirrors CSharpAot without SemanticModel re-bind) ---

            void RegisterAwaitable(ITypeSymbol type)
            {
                if (type is not INamedTypeSymbol { IsGenericType: true } named)
                    return;

                var original = named.OriginalDefinition;
                if ((original.Name != "Task" && original.Name != "ValueTask") ||
                    original.Arity != 1 ||
                    original.ContainingType != null ||
                    !IsNamespace(original.ContainingNamespace, "System", "Threading", "Tasks"))
                    return;

                var argument = named.TypeArguments[0];
                if (argument.TypeKind is TypeKind.TypeParameter or TypeKind.Error || argument.IsRefLikeType)
                    return;

                var name = argument.FmtAot();
                if (asyncAdapters.Add(name))
                    aotRegistrations.Add("global::Stunts.AsyncRegistry.Register<" + name + ">();");
            }

            void RegisterAot(ITypeSymbol type)
            {
                if (type.SpecialType == SpecialType.System_Void || type.IsRefLikeType ||
                    type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.TypeParameter or TypeKind.Error ||
                    !aotTypes.Add(type))
                    return;

                var name = type.FmtAot();
                var expression = "default(" + name + ")";
                var fallback = expression;
                var needsRegistration = false;

                if (type is IArrayTypeSymbol array)
                {
                    needsRegistration = true;
                    RegisterAot(array.ElementType);
                    expression = EmptyArray(array);
                }
                else if (type is INamedTypeSymbol named)
                {
                    foreach (var arg in named.TypeArguments)
                        RegisterAot(arg);

                    if (named.SpecialType == SpecialType.System_Array)
                    {
                        needsRegistration = true;
                        expression = "throw new global::System.ArgumentException(\"type\")";
                    }
                    else if (named.IsGenericType && named.Arity == 1 && named.ContainingType == null &&
                        named.Name == "Task" && IsNamespace(named.ContainingNamespace, "System", "Threading", "Tasks"))
                    {
                        needsRegistration = true;
                        var arg = named.TypeArguments[0];
                        var argName = arg.FmtAot();
                        var bang = arg.IsValueType ? "" : "!";
                        expression = "global::System.Threading.Tasks.Task.FromResult<" + argName + ">(provider.GetDefault<" + argName + ">()" + bang + ")";
                    }
                    else if (named.IsGenericType && named.Arity == 1 && named.ContainingType == null &&
                        named.Name == "ValueTask" && IsNamespace(named.ContainingNamespace, "System", "Threading", "Tasks"))
                    {
                        needsRegistration = true;
                        var arg = named.TypeArguments[0];
                        var bang = arg.IsValueType ? "" : "!";
                        expression = "new " + name + "(provider.GetDefault<" + arg.FmtAot() + ">()" + bang + ")";
                    }
                    else if (named.IsGenericType && named.Arity == 1 && named.ContainingType == null &&
                        named.Name == "IEnumerable" && IsNamespace(named.ContainingNamespace, "System", "Collections", "Generic"))
                    {
                        needsRegistration = true;
                        expression = EmptyArray(context.Compilation.CreateArrayTypeSymbol(named.TypeArguments[0]));
                    }
                    else if (StreamRegistration.GetElement(streamDefinition, named) is ITypeSymbol element)
                    {
                        needsRegistration = true;
                        var argument = element.FmtAot();
                        expression = "global::Stunts.AsyncRegistry.EmptyStream<" + argument + ">()";
                        fallback += "!";
                        aotRegistrations.Add("global::Stunts.AsyncRegistry.RegisterStream<" + argument + ">();");
                    }
                    else if (named.Name == "ValueTuple" && named.ContainingType == null &&
                        IsNamespace(named.ContainingNamespace, "System") && named.TypeArguments.Length > 0)
                    {
                        needsRegistration = true;
                        var args = named.TypeArguments.Select(a => a.FmtAot()).ToArray();
                        expression = "new global::System.ValueTuple<" + string.Join(", ", args) + ">(" +
                            string.Join(", ", named.TypeArguments.Select((a, i) => "provider.GetDefault<" + args[i] + ">()" + (a.IsValueType ? "" : "!"))) + ")";
                    }
                    else if (named.Name == "IQueryable" && named.ContainingType == null &&
                        IsNamespace(named.ContainingNamespace, "System", "Linq"))
                    {
                        needsRegistration = true;
                        flags |= StuntCacheFlags.AotQueryable;
                        expression = "throw new global::System.NotSupportedException(\"Queryable defaults require dynamic code. Register a typed DefaultValueProvider factory for Native AOT.\")";
                    }
                    else if (named.IsValueType && !IsBuiltInAotValueType(named))
                    {
                        needsRegistration = true;
                        if (StuntFingerprint.CanConstructValueType(named, assembly))
                            expression = "new " + name + "()";
                    }

                    if (StuntFingerprint.CanConstructValueType(named, assembly))
                        fallback = "new " + name + "()";
                }

                if (needsRegistration)
                    aotRegistrations.Add("global::Stunts.DefaultValueProvider.RegisterGenerated<" + name + ">(provider => " + expression + ", () => " + fallback + ");");
            }

            static bool IsBuiltInAotValueType(INamedTypeSymbol named)
            {
                if (named.TypeKind == TypeKind.Enum)
                    return false;

                if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
                    return true;

                switch (named.SpecialType)
                {
                    case SpecialType.System_Boolean:
                    case SpecialType.System_Char:
                    case SpecialType.System_SByte:
                    case SpecialType.System_Byte:
                    case SpecialType.System_Int16:
                    case SpecialType.System_UInt16:
                    case SpecialType.System_Int32:
                    case SpecialType.System_UInt32:
                    case SpecialType.System_Int64:
                    case SpecialType.System_UInt64:
                    case SpecialType.System_Decimal:
                    case SpecialType.System_Single:
                    case SpecialType.System_Double:
                    case SpecialType.System_IntPtr:
                    case SpecialType.System_UIntPtr:
                    case SpecialType.System_DateTime:
                        return true;
                }

                if (named.ContainingType == null)
                {
                    if (IsNamespace(named.ContainingNamespace, "System") &&
                        named.Name is "Guid" or "TimeSpan" or "DateTimeOffset")
                        return true;
                    if (IsNamespace(named.ContainingNamespace, "System", "Threading") &&
                        named.Name == "CancellationToken")
                        return true;
                }

                return false;
            }

            static string EmptyArray(IArrayTypeSymbol array)
            {
                var ranks = new List<int>(2);
                ITypeSymbol element = array;
                while (element is IArrayTypeSymbol a)
                {
                    ranks.Add(a.Rank);
                    element = a.ElementType;
                }

                var sb = new StringBuilder();
                sb.Append("new ").Append(element.FmtAot());
                for (var i = 0; i < ranks.Count; i++)
                {
                    sb.Append('[');
                    var rank = ranks[i];
                    if (i == 0)
                    {
                        for (var d = 0; d < rank; d++)
                        {
                            if (d > 0) sb.Append(", ");
                            sb.Append('0');
                        }
                    }
                    else
                    {
                        sb.Append(',', rank - 1);
                    }
                    sb.Append(']');
                }
                return sb.ToString();
            }
        }
    }
}
