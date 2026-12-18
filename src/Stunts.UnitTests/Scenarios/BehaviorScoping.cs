#pragma warning disable IDE0079
#pragma warning disable CS0436
#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Xunit;

namespace Stunts.Scenarios.Scoping
{
    [AttributeUsage(AttributeTargets.Interface)]
    public sealed class ContractMarkerAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Delegate)]
    public sealed class DelegateMarkerAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.All, Inherited = true)]
    public sealed class InheritedTagAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.All, Inherited = false)]
    public sealed class LocalTagAttribute : Attribute { }

    public interface IReadCatalog
    {
        [InheritedTag]
        int Count { get; }

        string Read(string key);
    }

    [ContractMarker]
    public interface ICatalog : IReadCatalog
    {
        string Label { get; set; }
        int this[int index] { get; set; }
        event EventHandler Updated;

        [LocalTag]
        string Fetch(string key);

        [InheritedTag]
        T Echo<T>(T value);

        int MarkedProp { [LocalTag] get; set; }

        [LocalTag]
        event EventHandler TaggedEvent;

        Task RunAsync();
        Task<int> CountAsync();
        ValueTask FlushAsync();
        ValueTask<int> MeasureAsync();
        IAsyncEnumerable<int> StreamAsync();
        Task<IAsyncEnumerable<int>> TaskOfStreamAsync();
    }

    public interface ILeft
    {
        [LocalTag]
        void Run();

        [LocalTag]
        int Slot { get; set; }

        [LocalTag]
        event EventHandler Fired;
    }

    public interface IRight
    {
        void Run();
        int Slot { get; set; }
        event EventHandler Fired;
    }

    public interface IIndexed
    {
        [IndexerName("Entry")]
        string this[int index] { get; set; }
    }

    public class BaseService
    {
        [LocalTag]
        public BaseService() { }

        public virtual string BaseCall() => "base";

        [InheritedTag]
        public virtual int InheritedProp { get; set; }

        public virtual int InitOnly { get; init; }

        public virtual event EventHandler? MarkedEvent { [LocalTag] add { } remove { } }
    }

    public class DerivedService : BaseService
    {
        public override int InheritedProp { get; set; }

        public virtual string DerivedCall() => "derived";
    }

    public interface IByRefTarget
    {
        int Bump(ref int x, out int y);
        void Skip(ref int x, out int y);
    }

    public sealed class ByRefTarget : IByRefTarget
    {
        public int BumpCalls { get; private set; }
        public int SkipCalls { get; private set; }

        public int Bump(ref int x, out int y)
        {
            BumpCalls++;
            y = x * 10;
            x++;
            return y + 1;
        }

        public void Skip(ref int x, out int y)
        {
            SkipCalls++;
            x = 999;
            y = 999;
        }
    }

    [DelegateMarker]
    public delegate int Compute(int x);

    public sealed class CatalogTarget : ICatalog, IDisposable
    {
        public int FetchCalls { get; private set; }
        public int ReadCalls { get; private set; }
        public int CountCalls { get; private set; }
        public int DisposeCalls { get; private set; }

        public int Count
        {
            get
            {
                CountCalls++;
                return CountCalls;
            }
        }

        public string Label { get; set; } = "";
        public int this[int index] { get => index; set { } }
        public event EventHandler? Updated;
        public int MarkedProp { get; set; }
        public event EventHandler? TaggedEvent { add { } remove { } }

        public string Read(string key)
        {
            ReadCalls++;
            return $"{key}#{ReadCalls}";
        }

        public string Fetch(string key)
        {
            FetchCalls++;
            return $"{key}#{FetchCalls}";
        }

        public T Echo<T>(T value) => value;
        public Task RunAsync() => Task.CompletedTask;
        public Task<int> CountAsync() => Task.FromResult(1);
        public ValueTask FlushAsync() => default;
        public ValueTask<int> MeasureAsync() => new(1);
        public async IAsyncEnumerable<int> StreamAsync() { yield return 1; await Task.CompletedTask; }
        public Task<IAsyncEnumerable<int>> TaskOfStreamAsync() => Task.FromResult(StreamAsync());
        public void Raise() => Updated?.Invoke(this, EventArgs.Empty);
        public void Dispose() => DisposeCalls++;
    }

    public class Test : IRunnable
    {
        public void Run()
        {
            RunAll(compiled: true);
            using var factory = StuntFactory.UseAmbient(new DynamicStuntFactory());
            RunAll(compiled: false);
        }

        static void RunAll(bool compiled)
        {
            PlanExample_MethodsAndContractScope_OnCatalogAndDisposable(compiled);
            MemberKindPredicates_AndCombinators_MatchConsistently(compiled);
            ContractScope_HandlesInheritedAndCollidingInterfacesAndClasses();
            AttributeScope_MatchesMembersPropertiesEventsContractsAndDelegates(compiled);
            StuntBuilder_ClonesScopedCacheBehavior_InstanceAndFactory();
            SkipBehavior_SkipsScopedBehavior();
            ScopedTargetBehavior_EvaluatesScopeOnByRefCalls(compiled);
            ScopedTargetBehaviorRoute_EvaluatesScopeOnByRefCalls();
            ScopedMixinBehavior_EvaluatesScopeAndContract();
        }

        static void PlanExample_MethodsAndContractScope_OnCatalogAndDisposable(bool compiled)
        {
            var reads = AppliesTo.Methods.And(AppliesTo.Contract<ICatalog>());
            var target = new CatalogTarget();
            var recorded = new RecordingBehavior();

            var catalog = Stunt.For<ICatalog, IDisposable>()
                .AddBehavior(new CacheBehavior().When(reads))
                .AddBehavior(recorded, AppliesTo.ExcludingConstructors)
                .AddBehavior(new TargetBehavior(target))
                .AddBehavior(new DefaultValueBehavior())
                .ToObject();

            Assert.Equal("a#1", catalog.Fetch("a"));
            Assert.Equal("a#1", catalog.Fetch("a"));
            Assert.Equal(1, target.FetchCalls);

            // Inherited interface method on IReadCatalog is part of ICatalog's contract too.
            Assert.Equal("k#1", catalog.Read("k"));
            Assert.Equal("k#1", catalog.Read("k"));
            Assert.Equal(1, target.ReadCalls);

            // Property getter on ICatalog is excluded by AppliesTo.Methods.
            Assert.Equal(1, catalog.Count);
            Assert.Equal(2, catalog.Count);

            // IDisposable.Dispose is excluded by Contract<ICatalog>() (and void), constructors are excluded from recording,
            // and cache hits for Fetch/Read short-circuit before reaching the inner RecordingBehavior.
            ((IDisposable)catalog).Dispose();
            Assert.Equal(1, target.DisposeCalls);
            Assert.DoesNotContain(recorded.Invocations, r => r.Invocation.MethodBase.IsConstructor);
            Assert.Equal(5, recorded.Invocations.Count);
        }

        static void MemberKindPredicates_AndCombinators_MatchConsistently(bool compiled)
        {
            var methods = new List<string>();
            var props = new List<string>();
            var getters = new List<string>();
            var setters = new List<string>();
            var events = new List<string>();
            var awaitables = new List<string>();
            var streams = new List<string>();
            var nonCtors = new List<string>();

            var stunt = Stunt.For<ICatalog>()
                .AddBehavior(Record(methods), AppliesTo.Methods)
                .AddBehavior(Record(props), AppliesTo.Properties)
                .AddBehavior(Record(getters), AppliesTo.PropertyGetters)
                .AddBehavior(Record(setters), AppliesTo.PropertySetters)
                .AddBehavior(Record(events), AppliesTo.Events)
                .AddBehavior(Record(awaitables), AppliesTo.Awaitables)
                .AddBehavior(Record(streams), AppliesTo.AsyncStreams)
                .AddBehavior(Record(nonCtors), AppliesTo.ExcludingConstructors)
                .AddBehavior(new DefaultValueBehavior());

            ICatalog catalog = stunt.ToObject();
            Assert.DoesNotContain(nonCtors, static name => name.Contains("ctor", StringComparison.Ordinal));
            Assert.Empty(methods);
            Assert.Empty(props);
            Assert.Empty(events);

            catalog.Fetch("x");
            catalog.Echo(42);
            catalog.Label = "hi";
            _ = catalog.Label;
            catalog[0] = 5;
            _ = catalog[0];
            catalog.Updated += OnEvent;
            catalog.Updated -= OnEvent;
            _ = catalog.RunAsync();
            _ = catalog.CountAsync();
            _ = catalog.FlushAsync();
            _ = catalog.MeasureAsync();
            _ = catalog.StreamAsync();
            _ = catalog.TaskOfStreamAsync();

            // Methods excludes constructors, properties, indexers, and events.
            Assert.Equal(8, methods.Count);
            Assert.Contains(nameof(ICatalog.Fetch), methods);
            Assert.Contains(nameof(ICatalog.Echo), methods);
            Assert.Contains(nameof(ICatalog.StreamAsync), methods);
            Assert.Contains(nameof(ICatalog.TaskOfStreamAsync), methods);
            Assert.DoesNotContain(methods, n => n.Contains("Label", StringComparison.Ordinal) || n.Contains("Updated", StringComparison.Ordinal));

            Assert.Equal(new[] { "set_Label", "get_Label", "set_Item", "get_Item" }, props);
            Assert.Equal(new[] { "get_Label", "get_Item" }, getters);
            Assert.Equal(new[] { "set_Label", "set_Item" }, setters);
            Assert.Equal(new[] { "add_Updated", "remove_Updated" }, events);
            Assert.Equal(new[]
            {
                nameof(ICatalog.RunAsync),
                nameof(ICatalog.CountAsync),
                nameof(ICatalog.FlushAsync),
                nameof(ICatalog.MeasureAsync),
                nameof(ICatalog.TaskOfStreamAsync),
            }, awaitables);
            Assert.Equal(new[] { nameof(ICatalog.StreamAsync) }, streams);

            // Init-only setters and custom IndexerName indexers.
            var initSetters = new List<string>();
            var baseService = Stunt.For<BaseService>()
                .AddBehavior(Record(initSetters), AppliesTo.PropertySetters)
                .ToObject();
            // Trigger init accessor via object initializer on another call isn't possible post-ctor,
            // so verify init setter via reflection on the proxy/stunt or BaseService construction.
            var derivedService = Stunt.For<DerivedService>()
                .AddBehavior(Record(initSetters), AppliesTo.PropertySetters)
                .ToObject();
            var initProp = typeof(DerivedService).GetProperty(nameof(BaseService.InitOnly))!;
            initProp.SetValue(derivedService, 7);
            Assert.Equal(new[] { "set_InitOnly" }, initSetters);

            var customIndexerProps = new List<string>();
            var indexed = Stunt.For<IIndexed>()
                .AddBehavior(Record(customIndexerProps), AppliesTo.Properties)
                .AddBehavior(new DefaultValueBehavior())
                .ToObject();
            indexed[1] = "v";
            _ = indexed[1];
            Assert.Equal(new[] { "set_Entry", "get_Entry" }, customIndexerProps);

            // Combinator .Or and .Not
            var propOrEventCalls = 0;
            var notMethodCalls = 0;
            var combo = Stunt.For<ICatalog>()
                .AddBehavior((_, next) => { propOrEventCalls++; return next(_); }, AppliesTo.Properties.Or(AppliesTo.Events))
                .AddBehavior((_, next) => { notMethodCalls++; return next(_); }, AppliesTo.ExcludingConstructors.And(AppliesTo.Methods.Not()))
                .AddBehavior(new DefaultValueBehavior())
                .ToObject();
            combo.Fetch("a");
            Assert.Equal(0, propOrEventCalls);
            Assert.Equal(0, notMethodCalls);
            combo.Label = "x";
            combo.Updated += OnEvent;
            Assert.Equal(2, propOrEventCalls);
            Assert.Equal(2, notMethodCalls);

            // Constructors are excluded by ExcludingConstructors; only compiled intercepts ctors.
            var ctorSeen = false;
            Stunt.For<BaseService>()
                .AddBehavior((call, next) => { if (call.MethodBase.IsConstructor) ctorSeen = true; return next(call); }, AppliesTo.ExcludingConstructors)
                .ToObject();
            Assert.False(ctorSeen);
            if (compiled)
            {
                Stunt.For<BaseService>()
                    .AddBehavior((call, next) => { if (call.MethodBase.IsConstructor) ctorSeen = true; return next(call); })
                    .ToObject();
                Assert.True(ctorSeen);
            }

            static void OnEvent(object? sender, EventArgs e) { }
        }

        static void ContractScope_HandlesInheritedAndCollidingInterfacesAndClasses()
        {
            var leftCalls = 0;
            var rightCalls = 0;
            var leftGetters = 0;
            var leftEvents = 0;

            var colliding = Stunt.For<ILeft, IRight>()
                .AddBehavior((call, next) => { leftCalls++; return next(call); }, AppliesTo.Methods.And(AppliesTo.Contract<ILeft>()))
                .AddBehavior((call, next) => { rightCalls++; return next(call); }, AppliesTo.Methods.And(AppliesTo.Contract<IRight>()))
                .AddBehavior((call, next) => { leftGetters++; return next(call); }, AppliesTo.PropertyGetters.And(AppliesTo.Contract<ILeft>()))
                .AddBehavior((call, next) => { leftEvents++; return next(call); }, AppliesTo.Events.And(AppliesTo.Contract<ILeft>()))
                .AddBehavior(new DefaultValueBehavior())
                .ToObject();

            colliding.Run();
            Assert.Equal(1, leftCalls);
            Assert.Equal(0, rightCalls);

            ((IRight)colliding).Run();
            Assert.Equal(1, leftCalls);
            Assert.Equal(1, rightCalls);

            _ = colliding.Slot;
            _ = ((IRight)colliding).Slot;
            Assert.Equal(1, leftGetters);

            colliding.Fired += OnEvent;
            ((IRight)colliding).Fired += OnEvent;
            Assert.Equal(1, leftEvents);

            // Base vs derived interface inheritance.
            var readScopeCalls = 0;
            var catalogScopeCalls = 0;
            var catalog = Stunt.For<ICatalog, IDisposable>()
                .AddBehavior((call, next) => { readScopeCalls++; return next(call); }, AppliesTo.ExcludingConstructors.And(AppliesTo.Contract<IReadCatalog>()))
                .AddBehavior((call, next) => { catalogScopeCalls++; return next(call); }, AppliesTo.ExcludingConstructors.And(AppliesTo.Contract<ICatalog>()))
                .AddBehavior(new DefaultValueBehavior())
                .ToObject();

            catalog.Read("a");
            Assert.Equal(1, readScopeCalls);
            Assert.Equal(1, catalogScopeCalls);

            catalog.Fetch("b");
            Assert.Equal(1, readScopeCalls);
            Assert.Equal(2, catalogScopeCalls);

            ((IDisposable)catalog).Dispose();
            _ = catalog.ToString();
            Assert.Equal(1, readScopeCalls);
            Assert.Equal(2, catalogScopeCalls);

            // Class inheritance.
            var baseScopeCalls = 0;
            var derivedScopeCalls = 0;
            var service = Stunt.For<DerivedService>()
                .AddBehavior((call, next) => { baseScopeCalls++; return next(call); }, AppliesTo.Methods.And(AppliesTo.Contract<BaseService>()))
                .AddBehavior((call, next) => { derivedScopeCalls++; return next(call); }, AppliesTo.Methods.And(AppliesTo.Contract<DerivedService>()))
                .ToObject();

            service.BaseCall();
            Assert.Equal(1, baseScopeCalls);
            Assert.Equal(1, derivedScopeCalls);

            service.DerivedCall();
            Assert.Equal(1, baseScopeCalls);
            Assert.Equal(2, derivedScopeCalls);

            _ = service.ToString();
            Assert.Equal(1, baseScopeCalls);
            Assert.Equal(2, derivedScopeCalls);

            // Delegate contract.
            var delegateCalls = 0;
            var compute = Stunt.For<Compute>(x => x + 1)
                .AddBehavior((call, next) => { delegateCalls++; return next(call); }, AppliesTo.Methods.And(AppliesTo.Contract<Compute>()))
                .ToObject();
            Assert.Equal(11, compute(10));
            Assert.Equal(1, delegateCalls);

            static void OnEvent(object? sender, EventArgs e) { }
        }

        static void AttributeScope_MatchesMembersPropertiesEventsContractsAndDelegates(bool compiled)
        {
            var localCalls = new List<string>();
            var inheritedCalls = new List<string>();
            var contractMarkerCalls = 0;

            var catalog = Stunt.For<ICatalog, IDisposable>()
                .AddBehavior(Record(localCalls), AppliesTo.Attribute<LocalTagAttribute>())
                .AddBehavior(Record(inheritedCalls), AppliesTo.Attribute<InheritedTagAttribute>())
                .AddBehavior((call, next) => { contractMarkerCalls++; return next(call); }, AppliesTo.Attribute<ContractMarkerAttribute>())
                .AddBehavior(new DefaultValueBehavior())
                .ToObject();

            catalog.Fetch("k");
            catalog.Read("k");
            _ = catalog.Echo(1);
            _ = catalog.Count;
            _ = catalog.MarkedProp;
            catalog.MarkedProp = 5;
            catalog.TaggedEvent += OnEvent;
            catalog.TaggedEvent -= OnEvent;
            ((IDisposable)catalog).Dispose();

            Assert.Equal(new[] { nameof(ICatalog.Fetch), "get_MarkedProp", "add_TaggedEvent", "remove_TaggedEvent" }, localCalls);
            Assert.Equal(new[] { nameof(ICatalog.Echo), "get_Count" }, inheritedCalls);
            // ContractMarkerAttribute is on ICatalog (with AttributeTargets.Interface), not on IReadCatalog or IDisposable.
            Assert.Equal(6, contractMarkerCalls);

            // Colliding interfaces with attribute only on ILeft.
            var collidingTagged = new List<string>();
            var colliding = Stunt.For<ILeft, IRight>()
                .AddBehavior(Record(collidingTagged), AppliesTo.Attribute<LocalTagAttribute>())
                .AddBehavior(new DefaultValueBehavior())
                .ToObject();

            colliding.Run();
            ((IRight)colliding).Run();
            _ = colliding.Slot;
            _ = ((IRight)colliding).Slot;
            colliding.Fired += OnEvent;
            ((IRight)colliding).Fired += OnEvent;

            Assert.Equal(new[] { nameof(ILeft.Run), "get_Slot", "add_Fired" }, collidingTagged);

            // Inherited property attribute on base class overridden in derived class, plus event accessor attribute.
            var basePropHits = 0;
            var derivedTagHits = 0;
            var derived = Stunt.For<DerivedService>()
                .AddBehavior((call, next) => { basePropHits++; return next(call); }, AppliesTo.Attribute<InheritedTagAttribute>())
                .AddBehavior((call, next) => { derivedTagHits++; return next(call); }, AppliesTo.Attribute<LocalTagAttribute>())
                .ToObject();

            derived.InheritedProp = 9;
            _ = derived.InheritedProp;
            derived.MarkedEvent += OnEvent;
            derived.MarkedEvent -= OnEvent;
            Assert.Equal(2, basePropHits);
            Assert.Equal(1, derivedTagHits);

            // Constructor attribute on BaseService (intercepted on compiled stunts).
            var ctorTagHits = 0;
            Stunt.For<BaseService>()
                .AddBehavior((call, next) => { ctorTagHits++; return next(call); }, AppliesTo.Attribute<LocalTagAttribute>())
                .ToObject();
            Assert.Equal(compiled ? 1 : 0, ctorTagHits);

            // Delegate attribute on ContractType.
            var delegateAttrHits = 0;
            var compute = Stunt.For<Compute>(x => x * 2)
                .AddBehavior((call, next) => { delegateAttrHits++; return next(call); }, AppliesTo.Attribute<DelegateMarkerAttribute>())
                .ToObject();
            Assert.Equal(6, compute(3));
            Assert.Equal(1, delegateAttrHits);

            static void OnEvent(object? sender, EventArgs e) { }
        }

        static void StuntBuilder_ClonesScopedCacheBehavior_InstanceAndFactory()
        {
            var reads = AppliesTo.Methods.And(AppliesTo.Contract<ICatalog>());
            var target1 = new CatalogTarget();
            var target2 = new CatalogTarget();

            var builderWithInstance = Stunt.Builder()
                .AddBehavior(new CacheBehavior().When(reads))
                .AddBehavior(new DefaultValueBehavior());

            var calls1 = 0;
            var calls2 = 0;
            var s1 = builderWithInstance.Build<ICatalog>();
            var s2 = builderWithInstance.Build<ICatalog>();

            Stunt.Get(s1).InsertBehavior(1, (call, _) => call.CreateValueReturn($"1:{++calls1}"), AppliesTo.Methods);
            Stunt.Get(s2).InsertBehavior(1, (call, _) => call.CreateValueReturn($"2:{++calls2}"), AppliesTo.Methods);

            Assert.Equal("1:1", s1.Fetch("x"));
            Assert.Equal("1:1", s1.Fetch("x"));
            Assert.Equal("2:1", s2.Fetch("x"));
            Assert.Equal("2:1", s2.Fetch("x"));
            Assert.Equal(1, calls1);
            Assert.Equal(1, calls2);

            // Factory registration with AppliesToHandler stays deferred per Build<T>().
            var created = 0;
            var builderWithFactory = Stunt.Builder()
                .AddBehavior(() => { created++; return new CacheBehavior(); }, reads);

            Assert.Equal(0, created);

            var f1 = builderWithFactory.Build<ICatalog>();
            var f2 = builderWithFactory.Build<ICatalog>();
            Assert.Equal(2, created);

            Stunt.Get(f1).AddBehavior(new TargetBehavior(target1));
            Stunt.Get(f2).AddBehavior(new TargetBehavior(target2));

            Assert.Equal("x#1", f1.Fetch("x"));
            Assert.Equal("x#1", f1.Fetch("x"));
            Assert.Equal("x#1", f2.Fetch("x"));
            Assert.Equal(1, target1.FetchCalls);
            Assert.Equal(1, target2.FetchCalls);
        }

        static void SkipBehavior_SkipsScopedBehavior()
        {
            var target = new CatalogTarget();
            var bypass = false;
            var catalog = Stunt.For<ICatalog>()
                .AddBehavior((call, next) =>
                {
                    if (bypass)
                        call.SkipBehavior<CacheBehavior>();
                    return next(call);
                }, AppliesTo.ExcludingConstructors)
                .AddBehavior(new CacheBehavior(), AppliesTo.Methods.And(AppliesTo.Contract<ICatalog>()))
                .AddBehavior(new TargetBehavior(target))
                .ToObject();

            Assert.Equal("k#1", catalog.Fetch("k"));
            Assert.Equal("k#1", catalog.Fetch("k"));
            Assert.Equal(1, target.FetchCalls);

            bypass = true;
            Assert.Equal("k#2", catalog.Fetch("k"));
            Assert.Equal(2, target.FetchCalls);
        }

        static void ScopedTargetBehavior_EvaluatesScopeOnByRefCalls(bool compiled)
        {
            var target = new ByRefTarget();
            var stunt = Stunt.For<IByRefTarget>()
                .AddBehavior(new TargetBehavior(target), call => call.MethodBase.Name == nameof(IByRefTarget.Bump));

            if (compiled)
                Assert.False(new BehaviorPipeline(stunt.Behaviors).TryGetDirectTarget(out _));

            IByRefTarget proxy = stunt.ToObject();

            var x = 3;
            Assert.Equal(31, proxy.Bump(ref x, out var y));
            Assert.Equal(4, x);
            Assert.Equal(30, y);
            Assert.Equal(1, target.BumpCalls);

            var skippedX = 5;
            Assert.Throws<NotImplementedException>(() => proxy.Skip(ref skippedX, out _));
            Assert.Equal(0, target.SkipCalls);
        }

        static void ScopedTargetBehaviorRoute_EvaluatesScopeOnByRefCalls()
        {
            var bumpTarget = new ByRefTarget();
            var skipTarget = new ByRefTarget();
            var stunt = Stunt.For<IByRefTarget>()
                .AddBehavior(
                    TargetBehavior.Route(_ => bumpTarget),
                    call => call.MethodBase.Name == nameof(IByRefTarget.Bump));

            Assert.False(new BehaviorPipeline(stunt.Behaviors).TryGetDirectTarget(out _));

            IByRefTarget proxy = stunt.ToObject();

            var x = 4;
            Assert.Equal(41, proxy.Bump(ref x, out var y));
            Assert.Equal(5, x);
            Assert.Equal(40, y);
            Assert.Equal(1, bumpTarget.BumpCalls);

            var skippedX = 6;
            Assert.Throws<NotImplementedException>(() => proxy.Skip(ref skippedX, out _));
            Assert.Equal(0, bumpTarget.SkipCalls);
            Assert.Equal(0, skipTarget.SkipCalls);
        }

        static void ScopedMixinBehavior_EvaluatesScopeAndContract()
        {
            var target = new CatalogTarget();
            var catalog = Stunt.For<ICatalog, IDisposable>()
                .AddBehavior(new MixinBehavior<ICatalog>(target).When(AppliesTo.Methods))
                .ToObject();

            Assert.Equal("m#1", catalog.Fetch("m"));
            Assert.Equal(1, target.FetchCalls);

            // Property getter matches MixinBehavior<ICatalog> but is rejected by AppliesTo.Methods.
            Assert.Throws<NotImplementedException>(() => _ = catalog.Count);
            Assert.Equal(0, target.CountCalls);

            // Unrelated IDisposable method matches AppliesTo.Methods but is rejected by MixinBehavior<ICatalog>.
            Assert.Throws<NotImplementedException>(((IDisposable)catalog).Dispose);
            Assert.Equal(0, target.DisposeCalls);
        }

        static ExecuteHandler Record(List<string> names)
            => (call, next) =>
            {
                var name = call.MethodBase.Name;
                var dot = name.LastIndexOf('.');
                if (dot >= 0)
                    name = name.Substring(dot + 1);
                names.Add(name);
                return next(call);
            };
    }
}
