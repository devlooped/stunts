using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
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

        public PendingStunt(SyntaxNode source, INamedTypeSymbol[] candidate, string @namespace, string shortName, string requester, bool isMetadata)
        {
            Source = source;
            Candidate = candidate;
            Namespace = @namespace;
            ShortName = shortName;
            Requesters = new List<string> { requester };
            IsMetadata = isMetadata;
        }

        public SyntaxNode Source { get; }

        public INamedTypeSymbol[] Candidate { get; }

        public string Namespace { get; }

        public string ShortName { get; set; }

        public string Name => Namespace + "." + ShortName;

        public string Identity => identity ??= NamingConvention.GetIdentity(Candidate);

        public List<string> Requesters { get; }

        public bool IsMetadata { get; }

        public SyntaxNode? Syntax { get; set; }

        public SyntaxNode? Updated { get; set; }

        /// <summary>Complete emitted source from <see cref="DirectStuntEmitter"/>, when used.</summary>
        public string? DirectCode { get; set; }

        public HashSet<INamedTypeSymbol> Defaults { get; set; } = null!;

        /// <summary>The <see cref="StuntCache"/> key, when the cache is enabled.</summary>
        public string? Key { get; set; }

        /// <summary>The result of an earlier generation, which replaces processing.</summary>
        public StuntCacheEntry? Cached { get; set; }

        public StuntCacheFlags Flags { get; set; }

        public GeneratedStunt? Stunt { get; set; }

        public Exception? Error { get; set; }
    }

    readonly struct TypeValidation
    {
        public TypeValidation(
            ISymbol? staticAbstract,
            INamedTypeSymbol? fileLocal,
            ISymbol? inaccessible,
            (string Member, string Reason)? unsupported,
            bool unsupportedRefStruct,
            bool isSealedClass,
            bool isMetadata)
        {
            StaticAbstract = staticAbstract;
            FileLocal = fileLocal;
            Inaccessible = inaccessible;
            Unsupported = unsupported;
            UnsupportedRefStruct = unsupportedRefStruct;
            IsSealedClass = isSealedClass;
            IsMetadata = isMetadata;
        }

        public ISymbol? StaticAbstract { get; }
        public INamedTypeSymbol? FileLocal { get; }
        public ISymbol? Inaccessible { get; }
        public (string Member, string Reason)? Unsupported { get; }
        public bool UnsupportedRefStruct { get; }
        public bool IsSealedClass { get; }
        public bool IsMetadata { get; }
    }

    /// <summary>
    /// Orchestrates stunt validation, deduplication, caching, parallel direct/syntax processing,
    /// default interface implementation emission, and module initializer registration.
    /// </summary>
    static class StuntPipeline
    {
        public static void Execute(
            StuntGenerator generator,
            ProcessorContext context,
            ImmutableArray<DiscoveredTree> discovered,
            ImmutableArray<DiscoveredProviderNode> providerNodes,
            ImmutableArray<IStuntCandidatesProvider> providers)
        {
            var naming = generator.NamingConvention;
            var profile = context.Profile ?? GenProfile.Start();
            context = context with { Profile = profile };

            var closure = StuntClosure.Create(context.Compilation, generator.GeneratorAttribute)!;
            var models = new Dictionary<SyntaxTree, SemanticModel>();

            profile.Mark();
            var candidates = StuntDiscovery.GetStunts(context, closure, generator.RegistrationAttribute, discovered, providerNodes, providers, models);
            profile.Add(ref profile.Discover);

            var hintNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (candidates.Count == 0)
            {
                if (StuntRegistrations.Definitions(context, closure, StuntDiscovery.GetGeneratorMethods(context, closure, discovered, models)) is string emptyDefinitions)
                    context.AddSource(UniqueHintName(closure.DefinitionsTypeName, hintNames), SourceText.From(emptyDefinitions, Encoding.UTF8));

                profile.Write(0);
                return;
            }

            var processors = generator.Processors;
            if (!processors.Any(x => x.Phase == ProcessorPhase.Scaffold))
                processors = processors.Add(new MemberScaffold());

            var options = context.AnalyzerConfigOptions.GlobalOptions;
            var pretty = BuildProperties.EmitCompilerGeneratedFiles(options);
            context = context with { EmbedStunts = BuildProperties.EmbedStunts(options) };
            var canDirectEmit = DirectStuntEmitter.CanEmit(processors, out var defaultImports, out var postFixups);
            var cache = StuntFingerprint.Cacheable(processors) ? StuntCache.Create(options, StuntFingerprint.Version(generator, processors)) : null;
            // DirectStuntEmitter always emits cleanly indented code regardless of EmitCompilerGeneratedFiles,
            // so projects with different values share cache entries when using the default pipeline.
            var fingerprint = cache == null ? null : new StuntFingerprint(context, generator, processors, naming, canDirectEmit ? false : pretty);
            var emitCache = canDirectEmit ? new DirectEmitCache() : null;
            var parallel = new ParallelOptions { CancellationToken = context.CancellationToken };

            var generated = new List<GeneratedStunt>();
            var defaults = new HashSet<string>(StringComparer.Ordinal);

            // Validate each distinct candidate type once (in parallel when large), then apply
            // deterministic diagnostic reporting and deduplication per call site.
            var uniqueTypes = new List<INamedTypeSymbol>();
            var typeIndices = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
            for (var i = 0; i < candidates.Count; i++)
            {
                var types = candidates[i].Types;
                for (var t = 0; t < types.Length; t++)
                {
                    var type = types[t];
                    if (!typeIndices.ContainsKey(type))
                    {
                        typeIndices.Add(type, uniqueTypes.Count);
                        uniqueTypes.Add(type);
                    }
                }
            }

            var refStructHolders = RefStructHolders.Supported(context.Compilation, context.ParseOptions);
            var validations = new TypeValidation[uniqueTypes.Count];
            if (uniqueTypes.Count >= 32)
            {
                Parallel.For(0, uniqueTypes.Count, parallel, i =>
                    validations[i] = ValidateType(uniqueTypes[i], context.Compilation, refStructHolders));
            }
            else
            {
                for (var i = 0; i < uniqueTypes.Count; i++)
                    validations[i] = ValidateType(uniqueTypes[i], context.Compilation, refStructHolders);
            }

            var pending = new List<PendingStunt>(candidates.Count);
            var pendingByName = new Dictionary<string, List<PendingStunt>>(StringComparer.Ordinal);
            var metadataBases = 0;
            for (var i = 0; i < candidates.Count; i++)
            {
                var (source, candidate, requester) = candidates[i];

                INamedTypeSymbol? staticAbstractType = null;
                ISymbol? staticAbstractMember = null;
                if (candidate.Length == 1)
                {
                    if (validations[typeIndices[candidate[0]]].StaticAbstract is ISymbol member)
                    {
                        staticAbstractType = candidate[0];
                        staticAbstractMember = member;
                    }
                }
                else if (InterfaceImplementation.StaticAbstractMember(candidate) is (INamedTypeSymbol type, ISymbol member))
                {
                    staticAbstractType = type;
                    staticAbstractMember = member;
                }
                if (staticAbstractMember != null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        StuntDiagnostics.StaticAbstractInterfaceMember, source.GetLocation(),
                        staticAbstractType!.Name, staticAbstractMember.ToDisplayString()));
                    continue;
                }

                INamedTypeSymbol? fileLocalType = null;
                for (var t = 0; t < candidate.Length; t++)
                {
                    if (validations[typeIndices[candidate[t]]].FileLocal is INamedTypeSymbol fl)
                    {
                        fileLocalType = fl;
                        break;
                    }
                }
                if (fileLocalType != null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        StuntDiagnostics.FileLocalType, source.GetLocation(), fileLocalType.Name));
                    continue;
                }

                INamedTypeSymbol? inaccessibleType = null;
                ISymbol? inaccessibleMember = null;
                for (var t = 0; t < candidate.Length; t++)
                {
                    if (validations[typeIndices[candidate[t]]].Inaccessible is ISymbol member)
                    {
                        inaccessibleType = candidate[t];
                        inaccessibleMember = member;
                        break;
                    }
                }
                if (inaccessibleMember != null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        StuntDiagnostics.InaccessibleInterfaceMember, source.GetLocation(),
                        inaccessibleType!.Name, inaccessibleMember.ToDisplayString()));
                    continue;
                }

                INamedTypeSymbol? unsupportedType = null;
                (string Member, string Reason)? unsupportedInfo = null;
                for (var t = 0; t < candidate.Length; t++)
                {
                    if (validations[typeIndices[candidate[t]]].Unsupported is (string, string) info)
                    {
                        unsupportedType = candidate[t];
                        unsupportedInfo = info;
                        break;
                    }
                }
                if (unsupportedInfo != null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        StuntDiagnostics.UnsupportedRuntimeSignature, source.GetLocation(),
                        unsupportedType!.Name, unsupportedInfo.Value.Member, unsupportedInfo.Value.Reason));
                    continue;
                }

                INamedTypeSymbol? sealedType = null;
                for (var t = 0; t < candidate.Length; t++)
                {
                    if (validations[typeIndices[candidate[t]]].IsSealedClass)
                    {
                        sealedType = candidate[t];
                        break;
                    }
                }
                if (sealedType != null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        StuntDiagnostics.SealedBaseType, source.GetLocation(), sealedType.Name));
                    continue;
                }

                var hasDelegate = false;
                for (var t = 0; t < candidate.Length; t++)
                {
                    if (candidate[t].TypeKind == TypeKind.Delegate)
                    {
                        hasDelegate = true;
                        break;
                    }
                }
                if (hasDelegate && !candidate.TryValidateGeneratorTypes(out _))
                    continue;

                // Required ref-struct members (abstract class members, interface members, delegates,
                // or accessible constructors) are reported as ST023 by UnsafeSignatureAnalyzer.
                // Skip emitting the stunt here so missing holder types do not flood the build with CS0246.
                var hasUnsupportedRefStruct = false;
                for (var t = 0; t < candidate.Length; t++)
                {
                    if (validations[typeIndices[candidate[t]]].UnsupportedRefStruct)
                    {
                        hasUnsupportedRefStruct = true;
                        break;
                    }
                }
                if (hasUnsupportedRefStruct)
                    continue;

                var ns = naming.GetNamespace(candidate);
                var shortName = naming.GetName(candidate);
                var name = ns + "." + shortName;
                if (pendingByName.TryGetValue(name, out var sameName))
                {
                    var identity = NamingConvention.GetIdentity(candidate);
                    PendingStunt? existing = null;
                    for (var s = 0; s < sameName.Count; s++)
                    {
                        if (sameName[s].Identity == identity)
                        {
                            existing = sameName[s];
                            break;
                        }
                    }

                    if (existing != null)
                    {
                        existing.Requesters.Add(requester);
                        continue;
                    }
                }

                var skipNonPartial = false;
                for (var t = 0; t < candidate.Length; t++)
                {
                    if (candidate[t].TypeKind != TypeKind.Interface)
                    {
                        if (NestedTypeStunt.NonPartialContainer(candidate[t]) != null)
                            skipNonPartial = true;
                        break;
                    }
                }
                if (skipNonPartial)
                    continue;

                INamedTypeSymbol? mustNest = null;
                for (var t = 0; t < candidate.Length; t++)
                {
                    if (NestedTypeStunt.MustNest(candidate[t]))
                    {
                        mustNest = candidate[t];
                        break;
                    }
                }
                if (mustNest != null && GenericContainer(mustNest) is INamedTypeSymbol genericContainer)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        StuntDiagnostics.GenericContainingType, source.GetLocation(), mustNest.Name, genericContainer.Name));
                    continue;
                }

                var isMetadata = true;
                for (var t = 0; t < candidate.Length; t++)
                {
                    if (!validations[typeIndices[candidate[t]]].IsMetadata)
                    {
                        isMetadata = false;
                        break;
                    }
                }
                if (isMetadata)
                    metadataBases++;

                var item = new PendingStunt(source, candidate, ns, shortName, requester, isMetadata);
                if (sameName == null)
                    pendingByName.Add(name, sameName = new List<PendingStunt>(1));
                sameName.Add(item);
                pending.Add(item);
            }

            // Names drop namespaces and separators of type arguments, so different types can share one.
            // All of them get the hash, which keeps each name independent of the order of the call sites.
            foreach (var colliding in pendingByName.Values)
            {
                if (colliding.Count <= 1)
                    continue;

                for (var i = 0; i < colliding.Count; i++)
                    colliding[i].ShortName = naming.GetUniqueName(colliding[i].Candidate);
            }

            context = context with { AmbiguousDefaultImplementations = AmbiguousDefaultImplementations(naming, pending) };

            profile.Metadata = metadataBases;
            profile.Mark();
            var hasMisses = pending.Count > 0;
            if (cache != null && pending.Count > 0)
            {
                var keys = new string[pending.Count];
                Parallel.For(0, pending.Count, parallel, index =>
                {
                    var item = pending[index];
                    var key = fingerprint!.Stunt(item.Candidate, item.IsMetadata, CachedNames(context, item));
                    item.Key = key;
                    keys[index] = key;
                });

                var cachedEntries = cache.GetBatch(keys, context.CancellationToken);
                var missCount = 0;
                Parallel.For(0, pending.Count, parallel, index =>
                {
                    if (cachedEntries[index] is StuntCacheEntry entry &&
                        ResolveDefaults(entry.Defaults, pending[index].Candidate) is HashSet<INamedTypeSymbol> cachedDefaults)
                    {
                        pending[index].Cached = entry;
                        pending[index].Defaults = cachedDefaults;
                    }
                    else
                    {
                        Interlocked.Increment(ref missCount);
                    }
                });

                hasMisses = missCount > 0;
            }
            profile.Add(ref profile.Cache);

            var languageVersion = ((CSharpParseOptions)context.ParseOptions).LanguageVersion;
            var objectType = context.Compilation.GetSpecialType(SpecialType.System_Object);
            var suppressAttr = context.Compilation.GetTypeByMetadataName(WellKnownTypes.UnconditionalSuppressMessageAttribute);
            var canAnnotateAot = suppressAttr != null &&
                context.Compilation.IsSymbolAccessibleWithin(suppressAttr, context.Compilation.Assembly);
            var canAnnotateMetadataAot = canAnnotateAot &&
                (suppressAttr!.DeclaringSyntaxReferences.Length == 0 ||
                 !SymbolEqualityComparer.Default.Equals(suppressAttr.ContainingAssembly, context.Compilation.Assembly));

            SyntaxProcessorDriver? driver = null;
            StuntSyntaxFactory? factory = null;
            Compilation? scaffold = null;
            object fallbackLock = new object();
            void EnsureFallback(bool needScaffold, out SyntaxProcessorDriver d, out StuntSyntaxFactory f, out Compilation? s)
            {
                if (driver == null || factory == null || (needScaffold && scaffold == null))
                {
                    lock (fallbackLock)
                    {
                        driver ??= new SyntaxProcessorDriver(processors);
                        factory ??= StuntSyntaxFactory.CreateFactory(context.Language);
                        if (needScaffold && scaffold == null)
                            scaffold = context.Compilation.RemoveAllSyntaxTrees();
                    }
                }

                d = driver;
                f = factory;
                s = scaffold;
            }

            profile.Mark();
            if (hasMisses)
            {
                Parallel.For(0, pending.Count, parallel, index =>
                {
                    var item = pending[index];
                    if (item.Cached != null)
                        return;

                    // In multi-project compiler-server builds, a sibling project may have just
                    // finished and cached this exact stunt in RAM seconds after our batch lookup.
                    if (cache != null && item.Key != null &&
                        cache.TryGetMemory(item.Key) is StuntCacheEntry live &&
                        ResolveDefaults(live.Defaults, item.Candidate) is HashSet<INamedTypeSymbol> liveDefaults)
                    {
                        item.Cached = live;
                        item.Defaults = liveDefaults;
                        cache.RecordLiveHit();
                        return;
                    }

                    try
                    {
                        if (canDirectEmit)
                        {
                            var started = profile.IsEnabled ? Stopwatch.GetTimestamp() : 0;
                            var direct = DirectStuntEmitter.TryEmit(
                                context, naming, item.Candidate, item.ShortName, defaultImports,
                                item.IsMetadata ? canAnnotateMetadataAot : canAnnotateAot,
                                languageVersion, objectType, emitCache);
                            if (profile.IsEnabled)
                                profile.Step("DirectEmit", Stopwatch.GetTimestamp() - started);

                            if (direct is DirectEmitResult result)
                            {
                                var code = result.Code;
                                var flags = result.Flags;
                                if (code != null && !postFixups.IsEmpty)
                                    code = ApplyPostFixups(code, postFixups, context, profile, ref flags);

                                item.DirectCode = code;
                                item.Flags = flags;
                                item.Defaults = result.Defaults;
                                if (cache != null && item.Key != null)
                                    cache.Remember(item.Key, new StuntCacheEntry(flags, DefaultNames(result.Defaults), code));
                                return;
                            }
                        }

                        EnsureFallback(item.IsMetadata, out var fallbackDriver, out var fallbackFactory, out var fallbackScaffold);

                        var createStarted = profile.IsEnabled ? Stopwatch.GetTimestamp() : 0;
                        var syntax = fallbackFactory.CreateSyntax(naming, item.Candidate, item.ShortName, context.EmbedStunts);
                        if (profile.IsEnabled)
                            profile.Step("CreateSyntax", Stopwatch.GetTimestamp() - createStarted);

                        var stuntContext = context with { DefaultImplementations = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default) };
                        if (fallbackScaffold != null && item.IsMetadata)
                            stuntContext = stuntContext with { MetadataScaffold = fallbackScaffold };

                        item.Syntax = syntax;
                        item.Updated = fallbackDriver.Process(syntax, stuntContext);
                        item.Flags = Flags(syntax, item.Updated);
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
            }
            profile.Add(ref profile.Process);

            var pendingDefaults = new List<(INamedTypeSymbol Interface, string Name)>();
            var nativeAot = BuildProperties.NativeAot(options);
            for (var i = 0; i < pending.Count; i++)
            {
                var item = pending[i];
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

                var flags = item.Cached != null ? (item.Flags = item.Cached.Flags) : item.Flags;
                if ((flags & StuntCacheFlags.Unchanged) != 0)
                    continue;

                if (nativeAot)
                {
                    if ((flags & StuntCacheFlags.RuntimeGenericMethod) != 0)
                        context.ReportDiagnostic(Diagnostic.Create(StuntDiagnostics.AotUnsupportedMember, source.GetLocation(), "generated dispatch calls MakeGenericMethod at run time"));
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

                var precomputedCode = item.Cached?.Code ?? item.DirectCode;
                var stunt = item.Stunt = precomputedCode != null
                    ? new GeneratedStunt(item.Name, item.ShortName, candidate, source, null) { Code = precomputedCode }
                    : new GeneratedStunt(item.Name, item.ShortName, candidate, source, item.Updated);
                for (var r = 0; r < item.Requesters.Count; r++)
                    stunt.Assemblies.Add(item.Requesters[r]);
                generated.Add(stunt);

                if (item.Defaults.Count > 0)
                {
                    foreach (var iface in item.Defaults)
                    {
                        var defaultName = DefaultImplementation.FullName(context, iface);
                        if (defaults.Add(defaultName))
                            pendingDefaults.Add((iface, defaultName));
                    }
                }
            }

            List<KeyValuePair<string, StuntCacheEntry>>? toPersist = cache == null ? null : new List<KeyValuePair<string, StuntCacheEntry>>();

            if (pendingDefaults.Count > 0)
            {
                var defaultKeys = cache == null ? null : new string[pendingDefaults.Count];
                var defaultCached = cache == null ? null : new StuntCacheEntry?[pendingDefaults.Count];
                if (cache != null)
                {
                    for (var i = 0; i < pendingDefaults.Count; i++)
                        defaultKeys![i] = fingerprint!.Default(pendingDefaults[i].Interface, pendingDefaults[i].Name);
                    defaultCached = cache.GetBatch(defaultKeys!, context.CancellationToken);
                }

                var defaultCodes = new string[pendingDefaults.Count];
                var newDefaults = cache == null ? null : new StuntCacheEntry?[pendingDefaults.Count];
                Parallel.For(0, pendingDefaults.Count, parallel, index =>
                {
                    if (defaultCached?[index]?.Code is string cachedCode)
                    {
                        defaultCodes[index] = cachedCode;
                        return;
                    }

                    var (iface, _) = pendingDefaults[index];
                    var code = canDirectEmit
                        ? DirectStuntEmitter.TryEmitDefaultImplementation(context, iface, languageVersion, emitCache)
                        : null;
                    code ??= Format(context, SyntaxText.Emit(
                        DefaultImplementation.Driver.Process(DefaultImplementation.CreateSyntax(context, iface), context)), pretty, profile);

                    defaultCodes[index] = code;
                    if (cache != null)
                    {
                        var entry = new StuntCacheEntry(StuntCacheFlags.None, Array.Empty<string>(), code);
                        cache.Remember(defaultKeys![index], entry);
                        newDefaults![index] = entry;
                    }
                });

                for (var index = 0; index < pendingDefaults.Count; index++)
                {
                    AddSource(context, pendingDefaults[index].Name, defaultCodes[index], hintNames);
                    if (newDefaults?[index] is StuntCacheEntry entry)
                        toPersist!.Add(new KeyValuePair<string, StuntCacheEntry>(defaultKeys![index], entry));
                }
            }

            profile.Mark();
            string? registrations = null;
            if (generated.Count > 0)
            {
                if (languageVersion < LanguageVersion.CSharp9)
                    context.ReportDiagnostic(Diagnostic.Create(StuntDiagnostics.LanguageVersionNotSupported, generated[0].Source.GetLocation()));
                else
                    registrations = StuntRegistrations.Register(context, closure, generated);
            }
            profile.Add(ref profile.Register);

            profile.Mark();
            var emitted = new string[generated.Count];
            var needsEmit = false;
            for (var index = 0; index < generated.Count; index++)
            {
                var stunt = generated[index];
                if (stunt.Code != null && !stunt.Rewritten)
                    emitted[index] = stunt.Text = stunt.Code;
                else
                    needsEmit = true;
            }

            if (needsEmit)
            {
                Parallel.For(0, generated.Count, parallel, index =>
                {
                    var stunt = generated[index];
                    if (emitted[index] != null)
                        return;

                    emitted[index] = stunt.Text = stunt.Code == null
                        ? Format(context, SyntaxText.Emit(stunt.Syntax!), pretty, profile)
                        // A cached or directly emitted tree that had forwarders nested in it already has its whitespace.
                        : stunt.Syntax!.ToFullString();
                });
            }
            profile.Add(ref profile.Normalize);

            for (var index = 0; index < generated.Count; index++)
                AddSource(context, generated[index].Name, emitted[index], hintNames);

            if (context.EmbedStunts && generated.Count > 0)
                EmbeddedAttribute.Declare(context);

            if (cache != null)
            {
                profile.Mark();
                var persistItems = new List<PendingStunt>();
                for (var i = 0; i < pending.Count; i++)
                {
                    var item = pending[i];
                    if (item.Cached == null && item.Error == null)
                        persistItems.Add(item);
                }

                if (persistItems.Count > 0)
                {
                    var entries = new KeyValuePair<string, StuntCacheEntry>[persistItems.Count];
                    Parallel.For(0, persistItems.Count, parallel, i =>
                    {
                        var item = persistItems[i];
                        // Registration nests forwarders in some stunts. The entry keeps the text before that.
                        string? code;
                        if (item.Stunt == null)
                            code = null;
                        else if (item.DirectCode != null)
                            code = item.DirectCode;
                        else if (item.Stunt.Rewritten)
                            code = Format(context, SyntaxText.Emit(item.Updated!), pretty, profile);
                        else
                            code = item.Stunt.Text;

                        entries[i] = new KeyValuePair<string, StuntCacheEntry>(
                            item.Key!,
                            new StuntCacheEntry(item.Flags, DefaultNames(item.Defaults), code));
                    });

                    for (var i = 0; i < entries.Length; i++)
                        toPersist!.Add(entries[i]);
                }

                if (toPersist!.Count > 0)
                    cache.AddBatch(toPersist, context.CancellationToken);

                profile.Add(ref profile.Cache);
                profile.Hits = cache.Hits;
                profile.Misses = cache.Misses;
            }

            if (registrations != null)
                context.AddSource(UniqueHintName("Stunts.Generated." + StuntRegistrations.ClassName(closure), hintNames), SourceText.From(registrations, Encoding.UTF8));

            if (StuntRegistrations.Definitions(context, closure, StuntDiscovery.GetGeneratorMethods(context, closure, discovered, models)) is string definitions)
                context.AddSource(UniqueHintName(closure.DefinitionsTypeName, hintNames), SourceText.From(definitions, Encoding.UTF8));

            profile.Write(generated.Count);
        }

        static string ApplyPostFixups(string code, ImmutableArray<ISyntaxProcessor> postFixups, ProcessorContext context, GenProfile profile, ref StuntCacheFlags flags)
        {
            var parseStarted = profile.IsEnabled ? Stopwatch.GetTimestamp() : 0;
            var root = CSharpSyntaxTree.ParseText(code, (CSharpParseOptions)context.ParseOptions, cancellationToken: context.CancellationToken)
                .GetRoot(context.CancellationToken);
            if (profile.IsEnabled)
                profile.Step("PostFixupParse", Stopwatch.GetTimestamp() - parseStarted);

            SyntaxNode current = root;
            for (var i = 0; i < postFixups.Length; i++)
            {
                var processor = postFixups[i];
                var started = profile.IsEnabled ? Stopwatch.GetTimestamp() : 0;
                current = processor.Process(current, context);
                if (profile.IsEnabled)
                    profile.Step(processor.GetType().Name, Stopwatch.GetTimestamp() - started);
            }

            if (ReferenceEquals(current, root))
                return code;

            var emitStarted = profile.IsEnabled ? Stopwatch.GetTimestamp() : 0;
            var emitted = SyntaxText.EmitPreservingTrivia(current, code.Length + 256);
            // Avoid walking every method body in the common case of a syntax-only fixup
            // that adds members to a proxy without any reflection calls.
            flags &= ~StuntCacheFlags.RuntimeGenericMethod;
            if (emitted.IndexOf("MakeGenericMethod", StringComparison.Ordinal) >= 0)
                flags |= GenericDispatchFlag(current);
            if (profile.IsEnabled)
                profile.Step("PostFixupEmit", Stopwatch.GetTimestamp() - emitStarted);

            return emitted;
        }

        static TypeValidation ValidateType(INamedTypeSymbol type, Compilation compilation, bool refStructHolders)
        {
            var staticAbstract = InterfaceImplementation.StaticAbstractMember(type);
            var fileLocal = InterfaceImplementation.FileLocalType(type);
            var inaccessible = InterfaceImplementation.InaccessibleMember(type, compilation);
            var unsupported = RuntimeSignature.UnsupportedInfo(type, compilation, constructors: true, refStructHolders: refStructHolders);
            var unsupportedRefStruct = !refStructHolders && RefStructHolders.RequiresHolders(type, compilation.Assembly, constructors: true);
            var isSealedClass = type.TypeKind == TypeKind.Class && type.IsSealed;
            var isMetadata = MetadataType(type, compilation);
            return new TypeValidation(staticAbstract, fileLocal, inaccessible, unsupported, unsupportedRefStruct, isSealedClass, isMetadata);
        }

        static string[] DefaultNames(HashSet<INamedTypeSymbol> defaults)
        {
            if (defaults.Count == 0)
                return Array.Empty<string>();

            var names = new string[defaults.Count];
            var i = 0;
            foreach (var iface in defaults)
                names[i++] = StuntFingerprint.Name(iface);
            return names;
        }

        // Source types in the current compilation have to be bound with the user compilation.
        // Metadata and referenced-project types bind from references alone, so the generated tree
        // can stay on a treeless compilation.
        static bool MetadataType(ITypeSymbol type, Compilation compilation)
        {
            if (type.TypeKind is TypeKind.Error or TypeKind.TypeParameter or TypeKind.Dynamic)
                return false;
            if (type is IArrayTypeSymbol array)
                return MetadataType(array.ElementType, compilation);
            if (type is not INamedTypeSymbol named)
                return true;
            if (named.DeclaringSyntaxReferences.Length > 0 &&
                SymbolEqualityComparer.Default.Equals(named.ContainingAssembly, compilation.Assembly))
                return false;

            var args = named.TypeArguments;
            for (var i = 0; i < args.Length; i++)
            {
                if (!MetadataType(args[i], compilation))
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
            for (var p = 0; p < pending.Count; p++)
            {
                var candidate = pending[p].Candidate;
                for (var c = 0; c < candidate.Length; c++)
                {
                    var type = candidate[c];
                    var allIfaces = type.AllInterfaces;
                    var checkSelf = type.TypeKind == TypeKind.Interface;
                    var total = allIfaces.Length + (checkSelf ? 1 : 0);
                    for (var i = 0; i < total; i++)
                    {
                        var iface = i < allIfaces.Length ? allIfaces[i] : type;
                        if (!iface.IsGenericType || !visited.Add(iface) || !HasDefaultMember(iface))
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

        static bool HasDefaultMember(INamedTypeSymbol iface)
        {
            var members = iface.GetMembers();
            var hasStaticExplicit = false;
            for (var i = 0; i < members.Length; i++)
            {
                var member = members[i];
                if (!member.IsStatic && !member.IsAbstract && member.Kind is SymbolKind.Method or SymbolKind.Property or SymbolKind.Event)
                    return true;
                if (member is IMethodSymbol { IsStatic: true } staticMethod && !staticMethod.ExplicitInterfaceImplementations.IsEmpty)
                    hasStaticExplicit = true;
            }

            if (hasStaticExplicit)
            {
                var bases = iface.AllInterfaces;
                for (var i = 0; i < bases.Length; i++)
                {
                    if (HasDefaultMember(bases[i]))
                        return true;
                }
            }

            return false;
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
            if (ReferenceEquals(syntax, updated))
                return StuntCacheFlags.Unchanged;

            // Avoid walking every token of huge rewritten trees when member count already changed.
            if (TopMemberCount(syntax) == TopMemberCount(updated) && syntax.IsEquivalentTo(updated))
                return StuntCacheFlags.Unchanged;

            var flags = StuntCacheFlags.NoConstructor | GenericDispatchFlag(updated);
            ScanMemberFlags(updated, ref flags);

            if (updated.ContainsAnnotations && updated.GetAnnotatedNodes("Stunts.AotQueryable").Any())
                flags |= StuntCacheFlags.AotQueryable;

            return flags;
        }

        // A fixup may replace the reflection call or introduce one in a helper. Check the
        // final invocations even when AOT diagnostics are disabled: the cache is shared.
        static StuntCacheFlags GenericDispatchFlag(SyntaxNode syntax)
        {
            foreach (var node in syntax.DescendantNodes())
            {
                if (node is InvocationExpressionSyntax
                    {
                        Expression: MemberAccessExpressionSyntax { Name: IdentifierNameSyntax { Identifier.ValueText: "MakeGenericMethod" } }
                            or MemberBindingExpressionSyntax { Name: IdentifierNameSyntax { Identifier.ValueText: "MakeGenericMethod" } }
                    })
                    return StuntCacheFlags.RuntimeGenericMethod;
            }
            return StuntCacheFlags.None;
        }

        static int TopMemberCount(SyntaxNode node)
        {
            var count = 0;
            if (node is CompilationUnitSyntax unit)
                CountMembers(unit.Members, ref count);
            return count;

            static void CountMembers(SyntaxList<MemberDeclarationSyntax> members, ref int total)
            {
                for (var i = 0; i < members.Count; i++)
                {
                    total++;
                    switch (members[i])
                    {
                        case BaseNamespaceDeclarationSyntax ns:
                            CountMembers(ns.Members, ref total);
                            break;
                        case TypeDeclarationSyntax type:
                            CountMembers(type.Members, ref total);
                            break;
                    }
                }
            }
        }

        static void ScanMemberFlags(SyntaxNode node, ref StuntCacheFlags flags)
        {
            if (node is CompilationUnitSyntax unit)
                ScanMembers(unit.Members, ref flags);

            static void ScanMembers(SyntaxList<MemberDeclarationSyntax> members, ref StuntCacheFlags flags)
            {
                for (var i = 0; i < members.Count; i++)
                {
                    switch (members[i])
                    {
                        case BaseNamespaceDeclarationSyntax ns:
                            ScanMembers(ns.Members, ref flags);
                            break;
                        case TypeDeclarationSyntax type:
                            ScanMembers(type.Members, ref flags);
                            break;
                        case ConstructorDeclarationSyntax ctor when !ctor.Modifiers.Any(SyntaxKind.StaticKeyword):
                            flags &= ~StuntCacheFlags.NoConstructor;
                            break;
                    }
                }
            }
        }

        // The names in the text of a stunt that depend on the other stunts of the generation: its own,
        // and those of the default implementation classes of its interfaces that collide.
        static string CachedNames(ProcessorContext context, PendingStunt item)
        {
            if (context.AmbiguousDefaultImplementations.Count == 0)
                return item.Name;

            var names = new StringBuilder(item.Name);
            var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            for (var c = 0; c < item.Candidate.Length; c++)
            {
                var type = item.Candidate[c];
                if (type.TypeKind == TypeKind.Interface && seen.Add(type))
                    AppendIfAmbiguous(context, type, names);
                var allIfaces = type.AllInterfaces;
                for (var i = 0; i < allIfaces.Length; i++)
                {
                    if (seen.Add(allIfaces[i]))
                        AppendIfAmbiguous(context, allIfaces[i], names);
                }
            }

            return names.ToString();

            static void AppendIfAmbiguous(ProcessorContext ctx, INamedTypeSymbol iface, StringBuilder sb)
            {
                var name = DefaultImplementation.FullName(ctx, iface);
                if (name != ctx.NamingConvention.GetDefaultImplementationFullName(iface))
                    sb.Append('|').Append(name);
            }
        }

        // Finds the interfaces whose default implementation class a stunt calls, by name, among its types.
        static HashSet<INamedTypeSymbol>? ResolveDefaults(IEnumerable<string> names, INamedTypeSymbol[] candidate)
        {
            var defaults = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            List<INamedTypeSymbol>? interfaces = null;
            foreach (var name in names)
            {
                if (interfaces == null)
                {
                    interfaces = new List<INamedTypeSymbol>(candidate.Length + 4);
                    for (var c = 0; c < candidate.Length; c++)
                    {
                        interfaces.Add(candidate[c]);
                        var all = candidate[c].AllInterfaces;
                        for (var i = 0; i < all.Length; i++)
                            interfaces.Add(all[i]);
                    }
                }

                INamedTypeSymbol? match = null;
                for (var i = 0; i < interfaces.Count; i++)
                {
                    if (StuntFingerprint.Name(interfaces[i]) == name)
                    {
                        match = interfaces[i];
                        break;
                    }
                }

                if (match == null)
                    return null;

                defaults.Add(match);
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
