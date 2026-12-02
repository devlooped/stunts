using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Stunts.CodeAnalysis;
using Stunts.Processors;

namespace Stunts
{
    sealed class PendingStunt
    {
        string? identity;

        public PendingStunt(SyntaxNode source, INamedTypeSymbol[] candidate, string @namespace, string shortName, string requester)
        {
            Source = source;
            Candidate = candidate;
            Namespace = @namespace;
            ShortName = shortName;
            Requesters = new List<string> { requester };
        }

        public SyntaxNode Source { get; }

        public INamedTypeSymbol[] Candidate { get; }

        public string Namespace { get; }

        public string ShortName { get; set; }

        public string Name => Namespace + "." + ShortName;

        public string Identity => identity ??= NamingConvention.GetIdentity(Candidate);

        public List<string> Requesters { get; }

        public SyntaxNode Syntax { get; set; } = null!;

        public SyntaxNode Updated { get; set; } = null!;

        public HashSet<INamedTypeSymbol> Defaults { get; set; } = null!;

        /// <summary>The <see cref="StuntCache"/> key, when the cache is enabled.</summary>
        public string? Key { get; set; }

        /// <summary>The result of an earlier generation, which replaces processing.</summary>
        public StuntCacheEntry? Cached { get; set; }

        public StuntCacheFlags Flags { get; set; }

        public GeneratedStunt? Stunt { get; set; }

        public Exception? Error { get; set; }
    }

    /// <summary>
    /// Orchestrates stunt validation, deduplication, caching, parallel syntax processing,
    /// default interface implementation emission, and module initializer registration.
    /// </summary>
    static class StuntPipeline
    {
        public static void Execute(
            StuntGenerator generator,
            ProcessorContext context,
            ImmutableArray<DiscoveredNode> discovered,
            ImmutableArray<DiscoveredProviderNode> providerNodes,
            ImmutableArray<IStuntCandidatesProvider> providers)
        {
            var naming = generator.NamingConvention;
            var profile = GenProfile.Start();
            context = context with { Profile = profile };

            var processors = generator.Processors;
            if (!processors.Any(x => x.Phase == ProcessorPhase.Scaffold))
                processors = processors.Add(new MemberScaffold());

            var options = context.AnalyzerConfigOptions.GlobalOptions;
            var pretty = BuildProperties.EmitCompilerGeneratedFiles(options);
            var cache = StuntFingerprint.Cacheable(processors) ? StuntCache.Create(options, StuntFingerprint.Version(generator, processors)) : null;
            var fingerprint = cache == null ? null : new StuntFingerprint(context, generator, processors, naming, pretty);
            var parallel = new ParallelOptions { CancellationToken = context.CancellationToken };

            var driver = new SyntaxProcessorDriver(processors);
            var factory = StuntSyntaxFactory.CreateFactory(context.Language);
            var closure = StuntClosure.Create(context.Compilation, generator.GeneratorAttribute)!;
            var generated = new List<GeneratedStunt>();
            var defaults = new HashSet<string>();
            var hintNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            profile.Mark();
            var candidates = StuntDiscovery.GetStunts(context, closure, generator.RegistrationAttribute, discovered, providerNodes, providers).ToArray();
            profile.Add(ref profile.Discover);

            var pending = new List<PendingStunt>();
            var pendingByName = new Dictionary<string, List<PendingStunt>>();
            var metadataBases = 0;
            foreach (var (source, candidate, requester) in candidates)
            {
                var staticAbstract = candidate.Select(type => (Type: type, Member: InterfaceImplementation.StaticAbstractMember(type)))
                    .FirstOrDefault(pair => pair.Member != null);
                if (staticAbstract.Member != null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        StuntDiagnostics.StaticAbstractInterfaceMember, source.GetLocation(),
                        staticAbstract.Type.Name, staticAbstract.Member.ToDisplayString()));
                    continue;
                }

                if (candidate.Select(InterfaceImplementation.FileLocalType).FirstOrDefault(fileLocal => fileLocal != null) is INamedTypeSymbol fileLocalType)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        StuntDiagnostics.FileLocalType, source.GetLocation(), fileLocalType.Name));
                    continue;
                }

                var inaccessible = candidate.Select(type => (Type: type, Member: InterfaceImplementation.InaccessibleMember(type, context.Compilation)))
                    .FirstOrDefault(pair => pair.Member != null);
                if (inaccessible.Member != null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        StuntDiagnostics.InaccessibleInterfaceMember, source.GetLocation(),
                        inaccessible.Type.Name, inaccessible.Member.ToDisplayString()));
                    continue;
                }

                if (candidate.Select(type => RuntimeSignature.Unsupported(type, context.Compilation, source.GetLocation()))
                    .FirstOrDefault(diagnostic => diagnostic != null) is Diagnostic unsupported)
                {
                    context.ReportDiagnostic(unsupported);
                    continue;
                }

                if (candidate.FirstOrDefault(type => type.TypeKind == TypeKind.Class && type.IsSealed) is INamedTypeSymbol sealedType)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        StuntDiagnostics.SealedBaseType, source.GetLocation(), sealedType.Name));
                    continue;
                }

                if (candidate.Any(type => type.TypeKind == TypeKind.Delegate) &&
                    !candidate.TryValidateGeneratorTypes(out _))
                    continue;

                var ns = naming.GetNamespace(candidate);
                var shortName = naming.GetName(candidate);
                var name = ns + "." + shortName;
                if (pendingByName.TryGetValue(name, out var sameName))
                {
                    var identity = NamingConvention.GetIdentity(candidate);
                    if (sameName.FirstOrDefault(other => other.Identity == identity) is PendingStunt existing)
                    {
                        existing.Requesters.Add(requester);
                        continue;
                    }
                }

                if (candidate.FirstOrDefault(type => type.TypeKind != TypeKind.Interface) is INamedTypeSymbol nested &&
                    NestedTypeStunt.NonPartialContainer(nested) != null)
                    continue;

                if (candidate.FirstOrDefault(NestedTypeStunt.MustNest) is INamedTypeSymbol mustNest &&
                    GenericContainer(mustNest) is INamedTypeSymbol genericContainer)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        StuntDiagnostics.GenericContainingType, source.GetLocation(), mustNest.Name, genericContainer.Name));
                    continue;
                }

                if (MetadataTypes(candidate))
                    metadataBases++;

                var item = new PendingStunt(source, candidate, ns, shortName, requester);
                if (sameName == null)
                    pendingByName.Add(name, sameName = new List<PendingStunt>());
                sameName.Add(item);
                pending.Add(item);
            }

            // Names drop namespaces and separators of type arguments, so different types can share one.
            // All of them get the hash, which keeps each name independent of the order of the call sites.
            foreach (var colliding in pendingByName.Values.Where(items => items.Count > 1))
            {
                foreach (var item in colliding)
                    item.ShortName = naming.GetUniqueName(item.Candidate);
            }

            context = context with { AmbiguousDefaultImplementations = AmbiguousDefaultImplementations(naming, pending) };

            profile.Metadata = metadataBases;
            profile.Mark();
            if (cache != null)
            {
                Parallel.For(0, pending.Count, parallel, index =>
                {
                    var item = pending[index];
                    item.Key = fingerprint!.Stunt(item.Candidate, MetadataTypes(item.Candidate), CachedNames(context, item));
                    if (cache.Get(item.Key) is StuntCacheEntry entry &&
                        ResolveDefaults(entry.Defaults, item.Candidate) is HashSet<INamedTypeSymbol> cachedDefaults)
                        (item.Cached, item.Defaults) = (entry, cachedDefaults);
                });
            }
            profile.Add(ref profile.Cache);

            // One shared, treeless compilation. Each stunt adds only its own generated tree.
            var scaffold = metadataBases > 0 && pending.Any(item => item.Cached == null) ? context.Compilation.RemoveAllSyntaxTrees() : null;
            profile.Mark();
            Parallel.For(0, pending.Count, parallel, index =>
            {
                var item = pending[index];
                if (item.Cached != null)
                    return;

                try
                {
                    var started = profile.IsEnabled ? Stopwatch.GetTimestamp() : 0;
                    var syntax = factory.CreateSyntax(naming, item.Candidate, item.ShortName);
                    if (profile.IsEnabled)
                        profile.Step("CreateSyntax", Stopwatch.GetTimestamp() - started);

                    var stuntContext = context with { DefaultImplementations = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default) };
                    if (scaffold != null && MetadataTypes(item.Candidate))
                        stuntContext = stuntContext with { MetadataScaffold = scaffold };

                    item.Syntax = syntax;
                    item.Updated = driver.Process(syntax, stuntContext);
                    // Processors bind in derived compilations. The default implementation classes are
                    // generated, and keyed, from the symbols of the user compilation.
                    item.Defaults = ResolveDefaults(stuntContext.DefaultImplementations.Select(StuntFingerprint.Name), item.Candidate)
                        ?? stuntContext.DefaultImplementations;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    item.Error = ex;
                }
            });
            profile.Add(ref profile.Process);

            var pendingDefaults = new List<(INamedTypeSymbol Interface, string Name)>();
            var nativeAot = BuildProperties.NativeAot(options);
            foreach (var item in pending)
            {
                var source = item.Source;
                var candidate = item.Candidate;
                if (item.Error != null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        StuntDiagnostics.GenerationFailed,
                        source.GetLocation(),
                        string.Join(", ", candidate.Select(type => type.ToDisplayString())),
                        item.Error.Message));
                    continue;
                }

                var flags = item.Flags = item.Cached?.Flags ?? Flags(item.Syntax, item.Updated);
                if ((flags & StuntCacheFlags.Unchanged) != 0)
                    continue;

                if (nativeAot)
                {
                    if ((flags & StuntCacheFlags.GenericMethods) != 0)
                        context.ReportDiagnostic(Diagnostic.Create(StuntDiagnostics.AotUnsupportedMember, source.GetLocation(), "generic intercepted methods require runtime MakeGenericMethod"));
                    if ((flags & StuntCacheFlags.AotQueryable) != 0)
                        context.ReportDiagnostic(Diagnostic.Create(StuntDiagnostics.AotUnsupportedMember, source.GetLocation(), "IQueryable default values require dynamic code; register a typed DefaultValueProvider factory"));
                }

                // At this point, we should have a type that has at least one public constructor
                if ((flags & StuntCacheFlags.NoConstructor) != 0)
                {
                    context.ReportDiagnostic(
                        Diagnostic.Create(
                            StuntDiagnostics.BaseTypeNoConstructor,
                            source.GetLocation(),
                            candidate[0].Name));
                    continue;
                }

                var stunt = item.Stunt = item.Cached is StuntCacheEntry cached
                    ? new GeneratedStunt(item.Name, item.ShortName, candidate, source, null) { Code = cached.Code }
                    : new GeneratedStunt(item.Name, item.ShortName, candidate, source, item.Updated);
                foreach (var requester in item.Requesters)
                    stunt.Assemblies.Add(requester);
                generated.Add(stunt);

                foreach (var iface in item.Defaults)
                {
                    var defaultName = DefaultImplementation.FullName(context, iface);
                    if (defaults.Add(defaultName))
                        pendingDefaults.Add((iface, defaultName));
                }
            }

            if (pendingDefaults.Count > 0)
            {
                var defaultCodes = new string[pendingDefaults.Count];
                Parallel.For(0, pendingDefaults.Count, parallel, index =>
                {
                    var (iface, defaultName) = pendingDefaults[index];
                    var defaultKey = fingerprint?.Default(iface, defaultName);
                    if (defaultKey == null || cache!.Get(defaultKey)?.Code is not string code)
                    {
                        code = Format(context, SyntaxText.Emit(
                            DefaultImplementation.Driver.Process(DefaultImplementation.CreateSyntax(context, iface), context)), pretty, profile);
                        if (defaultKey != null)
                            cache!.Add(defaultKey, new StuntCacheEntry(StuntCacheFlags.None, Array.Empty<string>(), code));
                    }

                    defaultCodes[index] = code;
                });

                for (var index = 0; index < pendingDefaults.Count; index++)
                    AddSource(context, pendingDefaults[index].Name, defaultCodes[index], hintNames);
            }

            profile.Mark();
            string? registrations = null;
            if (generated.Count > 0)
            {
                if (((CSharpParseOptions)context.ParseOptions).LanguageVersion < LanguageVersion.CSharp9)
                    context.ReportDiagnostic(Diagnostic.Create(StuntDiagnostics.LanguageVersionNotSupported, generated[0].Source.GetLocation()));
                else
                    registrations = StuntRegistrations.Register(context, closure, generated);
            }
            profile.Add(ref profile.Register);

            profile.Mark();
            var emitted = new string[generated.Count];
            Parallel.For(0, generated.Count, parallel, index =>
            {
                var stunt = generated[index];
                emitted[index] = stunt.Text = stunt.Code == null ? Format(context, SyntaxText.Emit(stunt.Syntax!), pretty, profile) :
                    // A cached tree is parsed text, so it already has its whitespace.
                    stunt.Rewritten ? stunt.Syntax!.ToFullString() : stunt.Code;
            });
            profile.Add(ref profile.Normalize);

            for (var index = 0; index < generated.Count; index++)
                AddSource(context, generated[index].Name, emitted[index], hintNames);

            if (cache != null)
            {
                profile.Mark();
                Parallel.ForEach(pending.Where(item => item.Cached == null && item.Error == null), parallel, item =>
                {
                    // Registration nests forwarders in some stunts. The entry keeps the text before that.
                    var code = item.Stunt == null ? null :
                        item.Stunt.Rewritten ? Format(context, SyntaxText.Emit(item.Updated), pretty, profile) :
                        item.Stunt.Text;
                    cache.Add(item.Key!, new StuntCacheEntry(item.Flags, item.Defaults.Select(StuntFingerprint.Name).ToArray(), code));
                });
                profile.Add(ref profile.Cache);
                profile.Hits = cache.Hits;
                profile.Misses = cache.Misses;
            }

            if (registrations != null)
                context.AddSource(UniqueHintName("Stunts.Generated." + StuntRegistrations.ClassName(closure), hintNames), SourceText.From(registrations, Encoding.UTF8));

            if (StuntRegistrations.Definitions(context, closure, StuntDiscovery.GetGeneratorMethods(context, closure, discovered)) is string definitions)
                context.AddSource(UniqueHintName(closure.DefinitionsTypeName, hintNames), SourceText.From(definitions, Encoding.UTF8));

            profile.Write(generated.Count);
        }

        // Source types have to be bound with the user compilation. Metadata types
        // bind from references alone, so the generated tree can stay on a treeless compilation.
        static bool MetadataTypes(INamedTypeSymbol[] types)
        {
            foreach (var type in types)
            {
                if (!MetadataType(type))
                    return false;
            }

            return true;
        }

        static bool MetadataType(ITypeSymbol type)
        {
            if (type.TypeKind is TypeKind.Error or TypeKind.TypeParameter or TypeKind.Dynamic)
                return false;
            if (type is IArrayTypeSymbol array)
                return MetadataType(array.ElementType);
            if (type is not INamedTypeSymbol named)
                return true;
            if (named.DeclaringSyntaxReferences.Length > 0)
                return false;

            foreach (var argument in named.TypeArguments)
            {
                if (!MetadataType(argument))
                    return false;
            }

            return true;
        }

        // Default implementation classes are named while stunts are processed in parallel, so the
        // interfaces that would share a name are found upfront. Only generic interfaces can.
        static ISet<string> AmbiguousDefaultImplementations(NamingConvention naming, List<PendingStunt> pending)
        {
            var ambiguous = new HashSet<string>(StringComparer.Ordinal);
            var identities = new Dictionary<string, string>(StringComparer.Ordinal);
            var visited = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            foreach (var item in pending)
            {
                foreach (var type in item.Candidate)
                {
                    foreach (var iface in type.TypeKind == TypeKind.Interface ? type.AllInterfaces.Add(type) : type.AllInterfaces)
                    {
                        if (!iface.IsGenericType || !visited.Add(iface) ||
                            !iface.GetMembers().Any(member => !member.IsStatic && !member.IsAbstract && member.Kind is SymbolKind.Method or SymbolKind.Property or SymbolKind.Event))
                            continue;

                        var name = naming.GetDefaultImplementationFullName(iface);
                        var identity = NamingConvention.GetIdentity(new[] { iface });
                        if (!identities.TryGetValue(name, out var existing))
                            identities.Add(name, identity);
                        else if (existing != identity)
                            ambiguous.Add(name);
                    }
                }
            }

            return ambiguous;
        }

        static INamedTypeSymbol? GenericContainer(INamedTypeSymbol type)
        {
            for (var current = type.ContainingType; current != null; current = current.ContainingType)
            {
                if (current.IsGenericType)
                    return current;
            }

            return null;
        }

        static string UniqueHintName(string name, HashSet<string> hintNames)
        {
            var hintName = name;
            var suffix = 1;
            while (!hintNames.Add(hintName))
                hintName = name + "." + suffix++;

            return hintName;
        }

        static string Format(ProcessorContext context, string code, bool pretty, GenProfile profile)
        {
            if (!pretty)
                return code;

            var started = profile.IsEnabled ? Stopwatch.GetTimestamp() : 0;
            var updated = CSharpSyntaxTree.ParseText(code, (CSharpParseOptions)context.ParseOptions).GetRoot();
            updated = new CSharpFormatter().Visit(updated);
            code = updated.GetText().ToString();
            if (profile.IsEnabled)
                profile.Step("Pretty", Stopwatch.GetTimestamp() - started);

            return code;
        }

        static StuntCacheFlags Flags(SyntaxNode syntax, SyntaxNode updated)
        {
            if (syntax.IsEquivalentTo(updated))
                return StuntCacheFlags.Unchanged;

            var flags = StuntCacheFlags.NoConstructor;
            foreach (var node in updated.DescendantNodes())
            {
                if (node is MethodDeclarationSyntax { TypeParameterList: not null })
                    flags |= StuntCacheFlags.GenericMethods;
                else if (node is ConstructorDeclarationSyntax constructor && !constructor.Modifiers.Any(SyntaxKind.StaticKeyword))
                    flags &= ~StuntCacheFlags.NoConstructor;
            }

            if (updated.GetAnnotatedNodes("Stunts.AotQueryable").Any())
                flags |= StuntCacheFlags.AotQueryable;

            return flags;
        }

        // The names in the text of a stunt that depend on the other stunts of the generation: its own,
        // and those of the default implementation classes of its interfaces that collide.
        static string CachedNames(ProcessorContext context, PendingStunt item)
        {
            var names = new StringBuilder(item.Name);
            if (context.AmbiguousDefaultImplementations.Count > 0)
            {
                foreach (var iface in item.Candidate.Concat(item.Candidate.SelectMany(type => type.AllInterfaces))
                    .Where(type => type.TypeKind == TypeKind.Interface).Distinct(SymbolEqualityComparer.Default).Cast<INamedTypeSymbol>())
                {
                    var name = DefaultImplementation.FullName(context, iface);
                    if (name != context.NamingConvention.GetDefaultImplementationFullName(iface))
                        names.Append('|').Append(name);
                }
            }

            return names.ToString();
        }

        // Finds the interfaces whose default implementation class a stunt calls, by name, among its types.
        static HashSet<INamedTypeSymbol>? ResolveDefaults(IEnumerable<string> names, INamedTypeSymbol[] candidate)
        {
            var defaults = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            INamedTypeSymbol[]? interfaces = null;
            foreach (var name in names)
            {
                interfaces ??= candidate.Concat(candidate.SelectMany(type => type.AllInterfaces)).ToArray();
                if (interfaces.FirstOrDefault(type => StuntFingerprint.Name(type) == name) is not INamedTypeSymbol iface)
                    return null;

                defaults.Add(iface);
            }

            return defaults;
        }

        static void AddSource(ProcessorContext context, string name, string code, HashSet<string> hintNames)
        {
            var hintName = UniqueHintName(name, hintNames);
            var options = context.AnalyzerConfigOptions.GlobalOptions;
            var shouldEmit = BuildProperties.EmitCompilerGeneratedFiles(options);

            context.AddSource(hintName, SourceText.From(code, Encoding.UTF8));

#if DEBUG
            if (Debugger.IsAttached)
            {
                if (shouldEmit &&
                    BuildProperties.IntermediateOutputPath(options) is string intermediateDir &&
                    BuildProperties.MSBuildProjectDirectory(options) is string projectDir)
                {
                    var targetDir = Path.Combine(projectDir, intermediateDir, "generated", nameof(StuntGenerator));
                    Directory.CreateDirectory(targetDir);

                    var filePath = Path.Combine(targetDir, hintName + ".cs");
                    File.WriteAllText(filePath, code);
                    Debugger.Log(0, "", "Stunt Generated: " + filePath + Environment.NewLine);
                }

                Debugger.Log(0, "", string.Join(
                        Environment.NewLine,
                        code.Split('\n')
                            .Select((line, index) => index.ToString().PadLeft(3) + " " + line)) + Environment.NewLine);
            }
#endif
        }
    }
}
