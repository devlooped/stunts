using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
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
    /// Emits the module initializer that registers lazy type-set resolvers with the
    /// <c>CompiledStuntFactory</c>, and the stunt definitions of the externally visible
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

        const string ModuleInitializerName = "global::System.Runtime.CompilerServices.ModuleInitializer";
        static readonly AttributeSyntax ModuleInitializer = SyntaxFactory.Attribute(SyntaxFactory.ParseName(ModuleInitializerName));

        static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
            .WithMiscellaneousOptions(SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions & ~SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

        const int DirectSwitchThreshold = 32;
        const int TargetPerBucket = 24;
        const int MinBuckets = 16;
        const int MaxBuckets = 512;

        readonly struct ConstructorSpec
        {
            public ConstructorSpec(string parameterTypes, string body)
                => (ParameterTypes, Body) = (parameterTypes, body);

            public string ParameterTypes { get; }

            public string Body { get; }
        }

        readonly struct RegistrationEntry
        {
            public RegistrationEntry(string requester, ulong hash, string prefix, ConstructorSpec[] constructors)
                => (Requester, Hash, Prefix, Constructors, GenericStuntName, DirectCall) = (requester, hash, prefix, constructors, null, null);

            public RegistrationEntry(string requester, ulong hash, string genericPrefix, string genericStuntName)
                => (Requester, Hash, Prefix, Constructors, GenericStuntName, DirectCall) = (requester, hash, genericPrefix, null, genericStuntName, null);

            public RegistrationEntry(string requester, ulong hash, string directCall)
                => (Requester, Hash, Prefix, Constructors, GenericStuntName, DirectCall) = (requester, hash, null, null, null, directCall);

            public string Requester { get; }

            public ulong Hash { get; }

            public string? Prefix { get; }

            public ConstructorSpec[]? Constructors { get; }

            public string? GenericStuntName { get; }

            public string? DirectCall { get; }

            public RegistrationWarnings Warnings { get; init; }

            public bool IsDirectCall => DirectCall != null;
        }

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
            var entries = new List<RegistrationEntry>(stunts.Count);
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
                var slots = new List<RegistrationEntry>?[fast.Count];
                var parallel = new ParallelOptions { CancellationToken = context.CancellationToken };
                Parallel.For(0, fast.Count, parallel, index =>
                    slots[index] = Entries(context.Compilation, null, fast[index], assemblyName, generator, canRegisterGeneric, useSharedAssembly: true, typeNames, requiredMembers));

                for (var index = 0; index < slots.Length; index++)
                {
                    if (slots[index] is List<RegistrationEntry> list)
                        entries.AddRange(list);
                }
            }
            else
            {
                for (var index = 0; index < fast.Count; index++)
                {
                    if (Entries(context.Compilation, null, fast[index], assemblyName, generator, canRegisterGeneric, useSharedAssembly: true, typeNames, requiredMembers) is List<RegistrationEntry> list)
                        entries.AddRange(list);
                }
            }

            if (slow.Count > 0)
            {
                var trees = slow.ToDictionary(stunt => stunt, stunt => stunt.Syntax == null
                    ? CSharpSyntaxTree.ParseText(stunt.Code!, options, cancellationToken: context.CancellationToken)
                    : SyntaxTree(stunt.Syntax, options));
                var compilation = context.Compilation.AddSyntaxTrees(trees.Values);
                for (var index = 0; index < slow.Count; index++)
                    AppendBound(context, slow[index], trees[slow[index]], compilation, assemblyName, generator, canRegisterGeneric, entries,
                        closure.GeneratedSuffix.Length == 0 ? "__RegisterStunt" + index : $"__RegisterStunt{closure.GeneratedSuffix}_{index}",
                        typeNames, requiredMembers);
            }

            if (entries.Count == 0)
                return null;

            return RegistrationText(context, ClassName(closure), assemblyName, generator, entries);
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
            List<RegistrationEntry> target,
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

            var containers = declaration.Ancestors().OfType<TypeDeclarationSyntax>().ToArray();
            var generatedEntries = Entries(compilation, symbol, stunt, assemblyName, generator, canRegisterGeneric, useSharedAssembly: containers.Length == 0, typeNames, requiredMembers);
            if (generatedEntries == null || generatedEntries.Count == 0)
                return;

            if (containers.Length == 0)
            {
                target.AddRange(generatedEntries);
                return;
            }

            var body = string.Join(" ", generatedEntries.Select(static e => FormatLambdaRegister(e) + ";"));
            var updated = root.ReplaceNodes(containers, (original, rewritten) =>
            {
                var inner = Array.IndexOf(containers, original) - 1;
                var member = inner < 0
                    ? $"[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)] internal static void {method}() {{ {body} }}"
                    : $"[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)] internal static void {method}() => {containers[inner].Identifier.ValueText}.{method}();";
                var forwarder = (MethodDeclarationSyntax)SyntaxFactory.ParseMemberDeclaration(member, options: (CSharpParseOptions)context.ParseOptions)!;
                if (forwarder.Body != null)
                    forwarder = forwarder.WithBody(generatedEntries[0].Warnings.ApplyTo(forwarder.Body));
                // Cached stunts are written without re-emitting, so the member brings its own line break.
                return rewritten.AddMembers(forwarder.WithLeadingTrivia(SyntaxFactory.LineFeed));
            });

            stunt.Syntax = updated;
            stunt.Rewritten = true;
            var outermost = (INamedTypeSymbol)symbol.ContainingType!;
            while (outermost.ContainingType != null)
                outermost = outermost.ContainingType;

            var call = FormatType(outermost, typeNames) + "." + method + "()";
            var hash = generatedEntries[0].Hash;
            for (var i = 0; i < generatedEntries.Count; i++)
                target.Add(new RegistrationEntry(generatedEntries[i].Requester, hash, call));
        }

        static string FormatLambdaRegister(RegistrationEntry entry)
        {
            var sb = new StringBuilder(256);
            sb.Append(entry.Prefix);
            var ctors = entry.Constructors!;
            for (var i = 0; i < ctors.Length; i++)
            {
                if (i > 0)
                    sb.Append(", ");
                sb.Append("new global::Stunts.StuntConstructor(")
                    .Append(ctors[i].ParameterTypes)
                    .Append(", args => ")
                    .Append(ctors[i].Body)
                    .Append(')');
            }
            sb.Append(')');
            return sb.ToString();
        }

        static string RegistrationText(
            ProcessorContext context,
            string className,
            string assemblyName,
            string generator,
            List<RegistrationEntry> entries)
        {
            // Group entries by requesting assembly (current assembly first, then sorted by name).
            var byRequester = new Dictionary<string, List<RegistrationEntry>>(StringComparer.Ordinal);
            var hasSelf = false;
            var needsNoInlining = false;
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry.Requester == assemblyName)
                    hasSelf = true;
                if (!entry.IsDirectCall)
                    needsNoInlining = true;

                if (!byRequester.TryGetValue(entry.Requester, out var list))
                    byRequester.Add(entry.Requester, list = new List<RegistrationEntry>());
                list.Add(entry);
            }

            var groups = new List<(string Requester, List<RegistrationEntry> Entries)>(byRequester.Count);
            if (byRequester.TryGetValue(assemblyName, out var selfEntries))
                groups.Add((assemblyName, selfEntries));

            var otherRequesters = new List<string>(byRequester.Count);
            foreach (var requester in byRequester.Keys)
            {
                if (requester != assemblyName)
                    otherRequesters.Add(requester);
            }
            otherRequesters.Sort(StringComparer.Ordinal);
            for (var i = 0; i < otherRequesters.Count; i++)
                groups.Add((otherRequesters[i], byRequester[otherRequesters[i]]));

            if (!needsNoInlining)
            {
                for (var i = 0; i < groups.Count; i++)
                {
                    if (groups[i].Entries.Count > DirectSwitchThreshold)
                    {
                        needsNoInlining = true;
                        break;
                    }
                }
            }

            var code = new StringBuilder(entries.Count * 240 + 1024)
                .Append("// <auto-generated />\n")
                .Append("#nullable disable\n")
                .Append("#pragma warning disable CA2255\n");

            if (needsNoInlining)
            {
                code.Append("using __MI = global::System.Runtime.CompilerServices.MethodImplAttribute;\n")
                    .Append("using __MO = global::System.Runtime.CompilerServices.MethodImplOptions;\n");
            }

            // A friend assembly can expose the same generator's helper to the typeof below.
            // Before C# 11, distinguish the helpers by assembly instead of file scope.
            var fileLocal = ((CSharpParseOptions)context.ParseOptions).LanguageVersion >= LanguageVersion.CSharp11;
            if (!fileLocal)
                className += "_" + NamingConvention.Hash(assemblyName);

            code.Append("namespace Stunts.Generated\n")
                .Append("{\n")
                .Append(fileLocal ? "    file static class " : "    static class ").Append(className).Append('\n')
                .Append("    {\n");

            if (hasSelf)
                code.Append("        static readonly global::System.Reflection.Assembly Assembly = typeof(").Append(className).Append(").Assembly;\n\n");

            // The fallback can shadow a public type whose constructor is inaccessible.
            var polyfill = NeedsModuleInitializerPolyfill(context.Compilation);
            if (polyfill)
                code.Append("#pragma warning disable CS0436\n");
            code.Append("        [").Append(ModuleInitializerName).Append("]\n");
            if (polyfill)
                code.Append("#pragma warning restore CS0436\n");

            code.Append("        internal static void Initialize()\n")
                .Append("        {\n");

            for (var g = 0; g < groups.Count; g++)
            {
                var resolveName = groups.Count == 1 ? "Resolve" : "Resolve" + g;
                var requesterArg = groups[g].Requester == assemblyName
                    ? "Assembly"
                    : SymbolDisplay.FormatLiteral(groups[g].Requester, true);

                code.Append("            global::Stunts.CompiledStuntFactory.RegisterResolver(")
                    .Append(generator)
                    .Append(requesterArg)
                    .Append(", ")
                    .Append(resolveName)
                    .Append(");\n");
            }

            code.Append("        }\n");

            var helperIndex = 0;
            var ctorIndex = 0;
            for (var g = 0; g < groups.Count; g++)
            {
                var resolveName = groups.Count == 1 ? "Resolve" : "Resolve" + g;
                var groupEntries = groups[g].Entries;

                if (groupEntries.Count <= DirectSwitchThreshold)
                {
                    AppendDirectResolve(code, resolveName, groupEntries, ref helperIndex, ref ctorIndex);
                }
                else
                {
                    var bucketPrefix = groups.Count == 1 ? "B" : "G" + g + "B";
                    AppendBucketedResolve(code, resolveName, bucketPrefix, groupEntries);
                }
            }

            code.Append("    }\n")
                .Append("}\n");

            if (polyfill)
                code.Append('\n').Append(ModuleInitializerPolyfill).Append('\n');

            return code.ToString();
        }

        static bool NeedsModuleInitializerPolyfill(Compilation compilation)
        {
            // A declaration in the project always wins. Adding a second one cannot repair it.
            if (compilation.Assembly.GetTypeByMetadataName(WellKnownTypes.ModuleInitializerAttribute) != null)
                return false;

            // A metadata lookup can be ambiguous even when C# sees one usable constructor.
            // Bind the generated attribute so Roslyn handles friend access and embedded types.
            var tree = compilation.SyntaxTrees.FirstOrDefault();
            return tree == null || compilation.GetSemanticModel(tree).GetSpeculativeSymbolInfo(0, ModuleInitializer).Symbol
                is not IMethodSymbol { Parameters.Length: 0, ContainingType.IsFileLocal: false };
        }

        static void AppendDirectResolve(StringBuilder code, string resolveName, List<RegistrationEntry> entries, ref int helperIndex, ref int ctorIndex)
        {
            var helpers = new List<(string Name, RegistrationEntry Entry)>();
            var cases = GroupByHash(entries);

            code.Append('\n')
                .Append("        static void ").Append(resolveName).Append("(ulong hash)\n")
                .Append("        {\n");

            if (cases.Count == 1)
            {
                code.Append("            if (hash == 0x").Append(cases[0].Hash.ToString("X16", CultureInfo.InvariantCulture)).Append("UL)\n")
                    .Append("            {\n");
                AppendCaseCalls(code, "                ", cases[0].Items, helpers, ref helperIndex);
                code.Append("            }\n");
            }
            else
            {
                code.Append("            switch (hash)\n")
                    .Append("            {\n");
                for (var c = 0; c < cases.Count; c++)
                {
                    code.Append("                case 0x").Append(cases[c].Hash.ToString("X16", CultureInfo.InvariantCulture)).Append("UL: ");
                    AppendInlineCaseCalls(code, cases[c].Items, helpers, ref helperIndex);
                    code.Append(" break;\n");
                }
                code.Append("            }\n");
            }

            code.Append("        }\n");

            for (var i = 0; i < helpers.Count; i++)
                AppendRegisterHelper(code, "        ", helpers[i].Name, helpers[i].Entry, ref ctorIndex);
        }

        static void AppendBucketedResolve(StringBuilder code, string resolveName, string bucketPrefix, List<RegistrationEntry> entries)
        {
            var buckets = MinBuckets;
            while (buckets < MaxBuckets && entries.Count / buckets > TargetPerBucket)
                buckets <<= 1;

            var mask = (ulong)(buckets - 1);
            var partitioned = new List<RegistrationEntry>?[buckets];
            for (var i = 0; i < entries.Count; i++)
            {
                var bucket = (int)(entries[i].Hash & mask);
                (partitioned[bucket] ??= new List<RegistrationEntry>()).Add(entries[i]);
            }

            code.Append('\n')
                .Append("        static void ").Append(resolveName).Append("(ulong hash)\n")
                .Append("        {\n")
                .Append("            switch ((int)(hash & ").Append(mask).Append("UL))\n")
                .Append("            {\n");

            for (var b = 0; b < buckets; b++)
            {
                if (partitioned[b] != null)
                    code.Append("                case ").Append(b).Append(": ").Append(bucketPrefix).Append(b).Append(".Resolve(hash); break;\n");
            }

            code.Append("            }\n")
                .Append("        }\n");

            for (var b = 0; b < buckets; b++)
            {
                if (partitioned[b] is not List<RegistrationEntry> bucketEntries)
                    continue;

                var helpers = new List<(string Name, RegistrationEntry Entry)>(bucketEntries.Count);
                var localIndex = 0;
                var localCtorIndex = 0;
                var cases = GroupByHash(bucketEntries);

                code.Append('\n')
                    .Append("        static class ").Append(bucketPrefix).Append(b).Append('\n')
                    .Append("        {\n")
                    .Append("            [__MI(__MO.NoInlining)]\n")
                    .Append("            internal static void Resolve(ulong hash)\n")
                    .Append("            {\n");

                if (cases.Count == 1)
                {
                    code.Append("                if (hash == 0x").Append(cases[0].Hash.ToString("X16", CultureInfo.InvariantCulture)).Append("UL)\n")
                        .Append("                {\n");
                    AppendCaseCalls(code, "                    ", cases[0].Items, helpers, ref localIndex);
                    code.Append("                }\n");
                }
                else
                {
                    code.Append("                switch (hash)\n")
                        .Append("                {\n");
                    for (var c = 0; c < cases.Count; c++)
                    {
                        code.Append("                    case 0x").Append(cases[c].Hash.ToString("X16", CultureInfo.InvariantCulture)).Append("UL: ");
                        AppendInlineCaseCalls(code, cases[c].Items, helpers, ref localIndex);
                        code.Append(" break;\n");
                    }
                    code.Append("                }\n");
                }

                code.Append("            }\n");

                for (var i = 0; i < helpers.Count; i++)
                    AppendRegisterHelper(code, "            ", helpers[i].Name, helpers[i].Entry, ref localCtorIndex);

                code.Append("        }\n");
            }
        }

        static void AppendRegisterHelper(StringBuilder code, string indent, string methodName, RegistrationEntry entry, ref int ctorIndex)
        {
            code.Append(entry.Warnings.Disable);
            if (entry.GenericStuntName is string genericStuntName)
            {
                var ctorName = "C" + ctorIndex++;
                code.Append('\n')
                    .Append(indent).Append("[__MI(__MO.NoInlining)]\n")
                    .Append(indent).Append("static void ").Append(methodName).Append("() => ").Append(entry.Prefix)
                    .Append("new global::System.Func<").Append(genericStuntName).Append(">(").Append(ctorName).Append("));\n")
                    .Append(indent).Append("static ").Append(genericStuntName).Append(' ').Append(ctorName).Append("() => new ").Append(genericStuntName).Append("();\n")
                    .Append(entry.Warnings.Restore);
                return;
            }

            var ctors = entry.Constructors!;
            var startCtor = ctorIndex;

            code.Append('\n')
                .Append(indent).Append("[__MI(__MO.NoInlining)]\n")
                .Append(indent).Append("static void ").Append(methodName).Append("() => ").Append(entry.Prefix);

            for (var i = 0; i < ctors.Length; i++)
            {
                if (i > 0)
                    code.Append(", ");
                var name = "C" + ctorIndex++;
                code.Append("new global::Stunts.StuntConstructor(")
                    .Append(ctors[i].ParameterTypes)
                    .Append(", new global::System.Func<object[], object>(")
                    .Append(name)
                    .Append("))");
            }

            code.Append(");\n");

            for (var i = 0; i < ctors.Length; i++)
            {
                var body = ctors[i].Body;
                code.Append(indent).Append("static object C").Append(startCtor + i).Append("(object[] args)");
                if (body.Length > 0 && body[0] == '{')
                    code.Append(' ').Append(body).Append('\n');
                else
                    code.Append(" => ").Append(body).Append(";\n");
            }
            code.Append(entry.Warnings.Restore);
        }

        static List<(ulong Hash, List<RegistrationEntry> Items)> GroupByHash(List<RegistrationEntry> entries)
        {
            var result = new List<(ulong Hash, List<RegistrationEntry> Items)>(entries.Count);
            var lookup = new Dictionary<ulong, int>(entries.Count);
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (lookup.TryGetValue(entry.Hash, out var slot))
                {
                    result[slot].Items.Add(entry);
                }
                else
                {
                    lookup.Add(entry.Hash, result.Count);
                    result.Add((entry.Hash, new List<RegistrationEntry>(1) { entry }));
                }
            }

            return result;
        }

        static void AppendCaseCalls(StringBuilder code, string indent, List<RegistrationEntry> items, List<(string Name, RegistrationEntry Entry)> helpers, ref int helperIndex)
        {
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item.IsDirectCall)
                {
                    code.Append(indent).Append(item.DirectCall).Append(";\n");
                }
                else
                {
                    var name = "R" + helperIndex++;
                    helpers.Add((name, item));
                    code.Append(indent).Append(name).Append("();\n");
                }
            }
        }

        static void AppendInlineCaseCalls(StringBuilder code, List<RegistrationEntry> items, List<(string Name, RegistrationEntry Entry)> helpers, ref int helperIndex)
        {
            for (var i = 0; i < items.Count; i++)
            {
                if (i > 0)
                    code.Append(' ');

                var item = items[i];
                if (item.IsDirectCall)
                {
                    code.Append(item.DirectCall).Append(';');
                }
                else
                {
                    var name = "R" + helperIndex++;
                    helpers.Add((name, item));
                    code.Append(name).Append("();");
                }
            }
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

        static List<RegistrationEntry>? Entries(
            Compilation compilation,
            INamedTypeSymbol? symbol,
            GeneratedStunt stunt,
            string assemblyName,
            string generator,
            bool canRegisterGeneric,
            bool useSharedAssembly,
            ConcurrentDictionary<ITypeSymbol, string> typeNames,
            ConcurrentDictionary<INamedTypeSymbol, bool> requiredMembers)
        {
            var stuntName = symbol != null ? FormatType(symbol, typeNames) : "global::" + stunt.Name;
            var delegateType = stunt.Types[0].TypeKind == TypeKind.Delegate ? FormatType(stunt.Types[0], typeNames) : null;
            var unsafeInvoke = HasUnsafeInvoke(stunt.Types[0]);
            var within = (ISymbol?)symbol?.ContainingType ?? compilation.Assembly;

            var constructors = new List<ConstructorSpec>(2);
            var warnings = new RegistrationWarnings();
            var singleParameterlessPublic = false;
            HashSet<string>? signatures = null;
            List<(string Signature, ConstructorSpec Constructor)>? expanded = null;

            var ctors = symbol?.InstanceConstructors ?? BaseConstructors(compilation, stunt);
            for (var c = 0; c < ctors.Length; c++)
            {
                var constructor = ctors[c];
                if (constructor.MethodKind != MethodKind.Constructor || constructor.IsStatic)
                    continue;

                var accessibility = constructor.DeclaredAccessibility;
                if (symbol == null)
                {
                    if (!InterceptedMembers.Accessible(constructor, compilation.Assembly))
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

                var obsolete = AttributeReplication.ObsoleteAttribute(constructor);
                if (!usable || RegistrationWarnings.IsError(obsolete) || RequiresMemberInitializer(constructor, requiredMembers))
                    continue;

                warnings.Add(obsolete);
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
                    (expanded ??= new List<(string, ConstructorSpec)>(1)).Add((headSig, BuildConstructor(stuntName, delegateType, unsafeInvoke, head, emptyArray)));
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

            var hash = TypeHash.Compute(stunt.Types);

            if (canRegisterGeneric && symbol == null && stunt.Types.Length == 1 && delegateType == null &&
                constructors.Count == 1 && singleParameterlessPublic)
            {
                var contractName = FormatType(stunt.Types[0], typeNames);
                var genericResult = new List<RegistrationEntry>(stunt.Assemblies.Count);
                foreach (var assembly in stunt.Assemblies)
                {
                    var requester = assembly == assemblyName
                        ? "Assembly"
                        : SymbolDisplay.FormatLiteral(assembly, true);

                    var genericPrefix = $"global::Stunts.CompiledStuntFactory.Register<{contractName}, {stuntName}>({generator}{requester}, ";
                    genericResult.Add(new RegistrationEntry(assembly, hash, genericPrefix, stuntName) { Warnings = warnings });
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

            var ctorArray = constructors.ToArray();
            var result = new List<RegistrationEntry>(stunt.Assemblies.Count);
            foreach (var assembly in stunt.Assemblies)
            {
                var requester = assembly == assemblyName
                    ? (useSharedAssembly ? "Assembly" : $"typeof({stuntName}).Assembly")
                    : SymbolDisplay.FormatLiteral(assembly, true);

                var prefix = $"global::Stunts.CompiledStuntFactory.Register({generator}{requester}, typeof({stuntName}), {types}, ";
                result.Add(new RegistrationEntry(assembly, hash, prefix, ctorArray) { Warnings = warnings });
            }

            return result;
        }

        static ConstructorSpec BuildConstructor(string stuntName, string? delegateType, bool unsafeInvoke, string[] parameterTypes, string? extraArg)
        {
            string paramTypes;
            if (parameterTypes.Length == 0)
            {
                paramTypes = "global::System.Type.EmptyTypes";
            }
            else
            {
                var pt = new StringBuilder(64);
                pt.Append("new global::System.Type[] { ");
                for (var i = 0; i < parameterTypes.Length; i++)
                {
                    if (i > 0)
                        pt.Append(", ");
                    pt.Append("typeof(").Append(parameterTypes[i]).Append(')');
                }
                pt.Append(" }");
                paramTypes = pt.ToString();
            }

            var sb = new StringBuilder(96);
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
            return new ConstructorSpec(paramTypes, sb.ToString());
        }

        // Deterministic 64-bit FNV-1a over runtime-independent type metadata names,
        // matching CompiledStuntFactory.TypeHash at run time.
        struct TypeHash
        {
            const ulong OffsetBasis = 14695981039346656037UL;
            const ulong Prime = 1099511628211UL;

            ulong hash;

            public static ulong Compute(INamedTypeSymbol[] types)
            {
                if (types.Length == 1)
                    return Compute(types[0]);

                ulong result = 0;
                for (var i = 0; i < types.Length; i++)
                {
                    var current = types[i];
                    var duplicate = false;
                    for (var j = 0; j < i; j++)
                    {
                        if (SymbolEqualityComparer.Default.Equals(types[j], current))
                        {
                            duplicate = true;
                            break;
                        }
                    }

                    if (!duplicate)
                        result ^= Compute(current);
                }

                return result;
            }

            public static ulong Compute(ITypeSymbol type)
            {
                var hasher = new TypeHash { hash = OffsetBasis };
                hasher.AppendType(type);
                return hasher.hash;
            }

            void Append(char c)
            {
                hash ^= c;
                hash *= Prime;
            }

            void Append(string value)
            {
                for (var i = 0; i < value.Length; i++)
                {
                    hash ^= value[i];
                    hash *= Prime;
                }
            }

            void AppendType(ITypeSymbol type)
            {
                if (type.TypeKind == TypeKind.Dynamic)
                {
                    Append("System.Object");
                    return;
                }

                if (type is IArrayTypeSymbol array)
                {
                    AppendType(array.ElementType);
                    Append('[');
                    if (array.Rank == 1 && !array.IsSZArray)
                    {
                        Append('*');
                    }
                    else
                    {
                        for (var i = 1; i < array.Rank; i++)
                            Append(',');
                    }
                    Append(']');
                    return;
                }

                if (type is IPointerTypeSymbol pointer)
                {
                    AppendType(pointer.PointedAtType);
                    Append('*');
                    return;
                }

                if (type is INamedTypeSymbol named)
                {
                    if (named.TupleUnderlyingType is INamedTypeSymbol underlying)
                        named = underlying;

                    AppendDeclaringChain(named);

                    var opened = false;
                    AppendTypeArguments(named, ref opened);
                    if (opened)
                        Append(']');
                }
            }

            void AppendDeclaringChain(INamedTypeSymbol type)
            {
                if (type.ContainingType is INamedTypeSymbol containing)
                {
                    AppendDeclaringChain(containing);
                    Append('+');
                    Append(type.MetadataName);
                }
                else
                {
                    if (type.ContainingNamespace is { IsGlobalNamespace: false } ns)
                    {
                        AppendNamespace(ns);
                        Append('.');
                    }
                    Append(type.MetadataName);
                }
            }

            void AppendNamespace(INamespaceSymbol ns)
            {
                if (ns.ContainingNamespace is { IsGlobalNamespace: false } parent)
                {
                    AppendNamespace(parent);
                    Append('.');
                }
                Append(ns.Name);
            }

            void AppendTypeArguments(INamedTypeSymbol type, ref bool opened)
            {
                if (type.ContainingType is INamedTypeSymbol containing)
                    AppendTypeArguments(containing, ref opened);

                var args = type.TypeArguments;
                for (var i = 0; i < args.Length; i++)
                {
                    Append(opened ? ',' : '[');
                    opened = true;
                    AppendType(args[i]);
                }
            }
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

        // Required members make `new T(...)` illegal unless the constructor is marked SetsRequiredMembers (CS9035).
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
