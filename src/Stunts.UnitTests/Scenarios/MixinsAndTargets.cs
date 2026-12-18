#pragma warning disable IDE0079
#pragma warning disable CS0436
#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Stunts.Scenarios.MixinsAndTargets
{
    public interface IAccount
    {
        decimal GetBalance(string id);
    }

    public interface IAuditable
    {
        string LastAudit { get; }
        void Record(string entry);
    }

    public interface ICatalog
    {
        string Lookup(string key);
        bool TryLookup(string key, out string value);
    }

    public interface ILeft
    {
        string Run();
    }

    public interface IRight
    {
        string Run();
    }

    public interface IBaseSlot
    {
        string BaseValue();
    }

    public interface IDerivedSlot : IBaseSlot
    {
        string DerivedValue();
    }

    public interface IDisposableService : IDisposable, IAsyncDisposable
    {
        string Work();
    }

    public interface IPlainService
    {
        string Work();
    }

    public interface INonDisposableWithDispose
    {
        void Dispose();
    }

    public interface IRefStore
    {
        ref int Slot();
        bool TrySwap(ref int value, out int previous);
    }

    public class AccountService : IAccount
    {
        public decimal GetBalance(string id) => id.Length * 10m;
    }

    public class AuditService : IAuditable
    {
        public string LastAudit { get; private set; } = "";
        public void Record(string entry) => LastAudit = entry;
    }

    public class Catalog : ICatalog
    {
        readonly string prefix;

        public Catalog(string prefix) => this.prefix = prefix;

        public string Lookup(string key) => prefix + ":" + key;

        public bool TryLookup(string key, out string value)
        {
            value = prefix + ":" + key;
            return true;
        }
    }

    public class LeftImpl : ILeft
    {
        public string Run() => "left";
    }

    public class RightImpl : IRight
    {
        public string Run() => "right";
    }

    public class BaseSlotImpl : IBaseSlot
    {
        public string BaseValue() => "from-base-mixin";
    }

    public class DerivedSlotImpl : IDerivedSlot
    {
        public string BaseValue() => "from-derived-target-base";
        public string DerivedValue() => "from-derived-target";
    }

    public class AccountBase
    {
        public virtual string Owner() => "base-owner";
    }

    public class CustomAccountBase : AccountBase
    {
        public override string Owner() => "forwarded-owner";
    }

    public class DisposableServiceImpl : IDisposableService
    {
        public int WorkCalls { get; private set; }
        public int Disposes { get; private set; }
        public int AsyncDisposes { get; private set; }

        public string Work()
        {
            WorkCalls++;
            return "ok";
        }

        public void Dispose() => Disposes++;

        public ValueTask DisposeAsync()
        {
            AsyncDisposes++;
            return default;
        }
    }

    public class DisposableClassBase : IDisposable, IAsyncDisposable
    {
        public int Disposes { get; private set; }
        public int AsyncDisposes { get; private set; }

        public virtual string Ping() => "base";

        public virtual void Dispose() => Disposes++;

        public virtual ValueTask DisposeAsync()
        {
            AsyncDisposes++;
            return default;
        }
    }

    public class ExplicitDisposableBase
    {
        public void Dispose() { }
    }

    public class NonDisposableTarget : INonDisposableWithDispose
    {
        public int Calls { get; private set; }

        public void Dispose() => Calls++;
    }

    public class RefStoreImpl : IRefStore, IDisposable
    {
        int value = 7;

        public int Disposes { get; private set; }

        public ref int Slot() => ref value;

        public bool TrySwap(ref int value, out int previous)
        {
            previous = this.value;
            this.value = value;
            value = previous;
            return true;
        }

        public void Dispose() => Disposes++;
    }

    public class Test : IRunnable
    {
        public void Run()
        {
            Check(compiled: true);
            using var factory = StuntFactory.UseAmbient(new DynamicStuntFactory());
            Check(compiled: false);
        }

        static void Check(bool compiled)
        {
            ComposesIndependentMixinsWithLazyFactory();
            RoutesDynamicallyWithHotSwapAndNullFallthrough();
            RoutesCollidingInterfaceSlotsToDistinctMixins();
            RoutesInheritedSlotsAndSkipsDerivedSlotsOnBaseOnlyMixin();
            CombinesForwardWithMixinsAndRespectsOrdering();
            ValidatesMixinRegistrationsAndIgnoresUnrelatedBuilds();
            BorrowedTargetConsumesSyncAndAsyncDispose();
            LazyTargetSynchronizesCreationAndDisposal();
            if (compiled)
                DirectTargetFastPathStillWorksForBorrowedTarget();
        }

        static void ComposesIndependentMixinsWithLazyFactory()
        {
            var recorder = new RecordingBehavior();
            var accountService = new AccountService();
            var auditCreations = 0;

            var builder = Stunt.Builder()
                .AddBehavior(recorder)
                .Mixin<IAccount>(accountService)
                .Mixin<IAuditable>(() =>
                {
                    auditCreations++;
                    return new AuditService();
                });

            var account = builder.Build<IAccount, IAuditable>();
            var second = builder.Build<IAccount, IAuditable>();

            // Matching and building never instantiate the lazy mixin factory.
            Assert.Equal(0, auditCreations);

            // Calling IAccount does not instantiate IAuditable's lazy factory either.
            Assert.Equal(30m, account.GetBalance("abc"));
            Assert.Equal(0, auditCreations);

            // System.Object identity methods are not stolen by mixins.
            Assert.False(account.Equals(accountService));
            Assert.Equal(0, auditCreations);

            var auditable = (IAuditable)account;
            auditable.Record("deposit");
            Assert.Equal(1, auditCreations);
            Assert.Equal("deposit", auditable.LastAudit);

            // Second built stunt gets its own lazy mixin instance.
            var secondAudit = (IAuditable)second;
            secondAudit.Record("withdraw");
            Assert.Equal(2, auditCreations);
            Assert.Equal("deposit", auditable.LastAudit);
            Assert.Equal("withdraw", secondAudit.LastAudit);

            // Outer RecordingBehavior saw all calls across both mixins.
            Assert.Contains(recorder.Invocations, r => r.Invocation.MethodBase.Name == nameof(IAccount.GetBalance));
            Assert.Contains(recorder.Invocations, r => r.Invocation.MethodBase.Name == nameof(IAuditable.Record));
        }

        static void RoutesDynamicallyWithHotSwapAndNullFallthrough()
        {
            ICatalog? activeCatalog = new Catalog("v1");
            var routed = Stunt.For<ICatalog>()
                .AddBehavior(TargetBehavior.Route(call => Volatile.Read(ref activeCatalog)))
                .AddBehavior(new DefaultValueBehavior())
                .ToObject();

            Assert.Equal("v1:book", routed.Lookup("book"));
            Assert.True(routed.TryLookup("pen", out var v1Value));
            Assert.Equal("v1:pen", v1Value);

            Volatile.Write(ref activeCatalog, new Catalog("v2"));
            Assert.Equal("v2:book", routed.Lookup("book"));
            Assert.True(routed.TryLookup("pen", out var v2Value));
            Assert.Equal("v2:pen", v2Value);

            // Null route falls through to next (DefaultValueBehavior).
            Volatile.Write(ref activeCatalog, null);
            Assert.Null(routed.Lookup("book"));
            Assert.False(routed.TryLookup("pen", out var fallbackValue));
            Assert.Null(fallbackValue);
        }

        static void RoutesCollidingInterfaceSlotsToDistinctMixins()
        {
            var stunt = Stunt.Builder()
                .Mixin<ILeft>(new LeftImpl())
                .Mixin<IRight>(new RightImpl())
                .Build<ILeft, IRight>();

            Assert.Equal("left", stunt.Run());
            Assert.Equal("right", ((IRight)stunt).Run());
        }

        static void RoutesInheritedSlotsAndSkipsDerivedSlotsOnBaseOnlyMixin()
        {
            // Inherited interface slot (IBaseSlot) routes to Mixin<IDerivedSlot>.
            var fromDerived = Stunt.Builder()
                .Mixin<IDerivedSlot>(new DerivedSlotImpl())
                .Build<IDerivedSlot>();

            Assert.Equal("from-derived-target-base", fromDerived.BaseValue());
            Assert.Equal("from-derived-target", fromDerived.DerivedValue());

            // Derived mixin also covers a base-only build.
            var baseOnlyBuild = Stunt.Builder()
                .Mixin<IDerivedSlot>(new DerivedSlotImpl())
                .Build<IBaseSlot>();

            Assert.Equal("from-derived-target-base", baseOnlyBuild.BaseValue());

            // Base-only mixin handles IBaseSlot, never IDerivedSlot.
            var baseMixinOnly = Stunt.Builder()
                .Mixin<IBaseSlot>(new BaseSlotImpl())
                .Build<IDerivedSlot>();

            Assert.Equal("from-base-mixin", baseMixinOnly.BaseValue());
            Assert.Throws<NotImplementedException>(() => baseMixinOnly.DerivedValue());
        }

        static void CombinesForwardWithMixinsAndRespectsOrdering()
        {
            // Forward target only implements IAccount (not IAuditable), which is covered by Mixin<IAuditable>.
            var log = new List<string>();
            var combined = Stunt.Builder()
                .AddBehavior((call, next) =>
                {
                    if (!call.MethodBase.IsConstructor)
                        log.Add("behavior:" + call.MethodBase.Name);
                    return next(call);
                })
                .Forward(new AccountService())
                .Mixin<IAuditable>(new AuditService())
                .Build<IAccount, IAuditable>();

            Assert.Equal(40m, combined.GetBalance("abcd"));
            ((IAuditable)combined).Record("ok");
            Assert.Equal("ok", ((IAuditable)combined).LastAudit);
            Assert.Equal(new[] { "behavior:GetBalance", "behavior:Record", "behavior:get_LastAudit" }, log);

            // Base class Forward + added interface Mixin.
            var classAndMixin = Stunt.Builder()
                .Forward(new CustomAccountBase())
                .Mixin<IAuditable>(new AuditService())
                .Build<AccountBase, IAuditable>();

            Assert.Equal("forwarded-owner", classAndMixin.Owner());
            ((IAuditable)classAndMixin).Record("cls");
            Assert.Equal("cls", ((IAuditable)classAndMixin).LastAudit);

            // Mixin runs before Forward: IBaseSlot goes to Mixin<IBaseSlot>, while IDerivedSlot falls through to Forward.
            // Because IBaseSlot does NOT cover IDerivedSlot, Forward still requires assignability to IDerivedSlot.
            var partialMixin = Stunt.Builder()
                .Forward(new DerivedSlotImpl())
                .Mixin<IBaseSlot>(new BaseSlotImpl())
                .Build<IDerivedSlot>();

            Assert.Equal("from-base-mixin", partialMixin.BaseValue());
            Assert.Equal("from-derived-target", partialMixin.DerivedValue());

            // Base-only Forward does NOT match Build<IDerivedSlot> even when Mixin<IBaseSlot> is registered.
            var insufficientForward = Stunt.Builder()
                .Forward(new BaseSlotImpl())
                .Mixin<IBaseSlot>(new BaseSlotImpl())
                .Build<IDerivedSlot>();

            Assert.Equal("from-base-mixin", insufficientForward.BaseValue());
            Assert.Throws<NotImplementedException>(() => insufficientForward.DerivedValue());

            // When all requested types are covered by mixins, unrelated Forward registrations are not matched
            // and do not cause AmbiguousMatchException.
            var allCovered = Stunt.Builder()
                .Forward(new LeftImpl())
                .Forward(new RightImpl())
                .Mixin<IAccount>(new AccountService())
                .Mixin<IAuditable>(new AuditService())
                .Build<IAccount, IAuditable>();

            Assert.Equal(20m, allCovered.GetBalance("hi"));
            ((IAuditable)allCovered).Record("done");
            Assert.Equal("done", ((IAuditable)allCovered).LastAudit);
            Assert.DoesNotContain(Stunt.Get(allCovered).Behaviors, b => b is TargetBehavior);

            // Registration order among overlapping mixins: first matching mixin wins.
            var firstWins = Stunt.Builder()
                .Mixin<IBaseSlot>(new BaseSlotImpl())
                .Mixin<IDerivedSlot>(new DerivedSlotImpl())
                .Build<IDerivedSlot>();

            Assert.Equal("from-base-mixin", firstWins.BaseValue());
            Assert.Equal("from-derived-target", firstWins.DerivedValue());

            var derivedFirstWins = Stunt.Builder()
                .Mixin<IDerivedSlot>(new DerivedSlotImpl())
                .Mixin<IBaseSlot>(new BaseSlotImpl())
                .Build<IDerivedSlot>();

            Assert.Equal("from-derived-target-base", derivedFirstWins.BaseValue());
            Assert.Equal("from-derived-target", derivedFirstWins.DerivedValue());
        }

        static void ValidatesMixinRegistrationsAndIgnoresUnrelatedBuilds()
        {
            Assert.Throws<ArgumentException>(() => Stunt.Builder().Mixin(new AccountService()));
            Assert.Throws<ArgumentException>(() => Stunt.Builder().Mixin(() => new AccountService()));
            Assert.Throws<ArgumentNullException>(() => Stunt.Builder().Mixin<IAccount>((IAccount)null!));
            Assert.Throws<ArgumentNullException>(() => Stunt.Builder().Mixin<IAccount>((Func<IAccount>)null!));

            var duplicate = Stunt.Builder().Mixin<IAccount>(new AccountService());
            Assert.Throws<InvalidOperationException>(() => duplicate.Mixin<IAccount>(new AccountService()));
            Assert.Throws<InvalidOperationException>(() => duplicate.Mixin<IAccount>(() => new AccountService()));

            // Unrelated mixins are not attached to builds that do not request them (including System.Object).
            var shared = Stunt.Builder()
                .Mixin<IAccount>(new AccountService())
                .Mixin<IAuditable>(new AuditService());

            var left = shared.Build<ILeft>();
            Assert.Empty(Stunt.Get(left).Behaviors);

            var obj = shared.Build<object>();
            Assert.Empty(Stunt.Get(obj).Behaviors);
        }

        static void BorrowedTargetConsumesSyncAndAsyncDispose()
        {
            // Interface stunt inheriting IDisposable and IAsyncDisposable.
            var inner = new DisposableServiceImpl();
            var stunt = Stunt.For<IDisposableService>()
                .AddBehavior(TargetBehavior.Borrowed(inner))
                .ToObject();

            Assert.Equal("ok", stunt.Work());
            Assert.Equal(1, inner.WorkCalls);

            stunt.Dispose();
            Assert.Equal(0, inner.Disposes);

            var vt = stunt.DisposeAsync();
            Assert.True(vt.IsCompletedSuccessfully);
            vt.GetAwaiter().GetResult();
            Assert.Equal(0, inner.AsyncDisposes);

            // Interface stunt with added IDisposable/IAsyncDisposable interfaces.
            var extraInner = new DisposableServiceImpl();
            var extra = Stunt.For<IPlainService, IDisposable, IAsyncDisposable>()
                .AddBehavior(TargetBehavior.Borrowed(extraInner))
                .ToObject();

            ((IDisposable)extra).Dispose();
            ((IAsyncDisposable)extra).DisposeAsync().GetAwaiter().GetResult();
            Assert.Equal(0, extraInner.Disposes);
            Assert.Equal(0, extraInner.AsyncDisposes);

            // Class stunt with virtual Dispose / DisposeAsync.
            var classInner = new DisposableClassBase();
            var classStunt = Stunt.For<DisposableClassBase>()
                .AddBehavior(TargetBehavior.Borrowed(classInner))
                .ToObject();

            Assert.Equal("base", classStunt.Ping());
            classStunt.Dispose();
            classStunt.DisposeAsync().GetAwaiter().GetResult();
            Assert.Equal(0, classInner.Disposes);
            Assert.Equal(0, classInner.AsyncDisposes);

            // Explicit IDisposable implementation over a class with non-virtual Dispose().
            var explicitStunt = Stunt.For<ExplicitDisposableBase, IDisposable>()
                .AddBehavior(TargetBehavior.Borrowed(new ExplicitDisposableBase()))
                .ToObject();
            ((IDisposable)explicitStunt).Dispose();

            // Non-IDisposable interface with a Dispose() method is NOT swallowed.
            var nonDisp = new NonDisposableTarget();
            var nonDispStunt = Stunt.For<INonDisposableWithDispose>()
                .AddBehavior(TargetBehavior.Borrowed(nonDisp))
                .ToObject();
            nonDispStunt.Dispose();
            Assert.Equal(1, nonDisp.Calls);
        }

        static void LazyTargetSynchronizesCreationAndDisposal()
        {
            // Uncreated lazy target: sync dispose completes without creating.
            var uncreatedSyncRuns = 0;
            var uncreatedSyncBehavior = new TargetBehavior(() =>
            {
                uncreatedSyncRuns++;
                return new DisposableServiceImpl();
            });
            var uncreatedSync = Stunt.For<IDisposableService>()
                .AddBehavior(uncreatedSyncBehavior)
                .ToObject();

            Assert.False(uncreatedSyncBehavior.IsTargetCreated);
            uncreatedSync.Dispose();
            Assert.Equal(0, uncreatedSyncRuns);
            Assert.False(uncreatedSyncBehavior.IsTargetCreated);
            Assert.Throws<ObjectDisposedException>(() => uncreatedSync.Work());
            Assert.Equal(0, uncreatedSyncRuns);

            // Uncreated lazy target: async dispose completes without creating.
            var uncreatedAsyncRuns = 0;
            var uncreatedAsyncBehavior = new TargetBehavior(() =>
            {
                uncreatedAsyncRuns++;
                return new DisposableServiceImpl();
            });
            var uncreatedAsync = Stunt.For<IDisposableService>()
                .AddBehavior(uncreatedAsyncBehavior)
                .ToObject();

            var uncreatedVt = uncreatedAsync.DisposeAsync();
            Assert.True(uncreatedVt.IsCompletedSuccessfully);
            uncreatedVt.GetAwaiter().GetResult();
            Assert.Equal(0, uncreatedAsyncRuns);

            // Created lazy target: sync & async dispose forward to the created target.
            DisposableServiceImpl? created = null;
            var createdBehavior = new TargetBehavior(() =>
            {
                created = new DisposableServiceImpl();
                return created;
            });
            var used = Stunt.For<IDisposableService>()
                .AddBehavior(createdBehavior)
                .ToObject();

            Assert.Equal("ok", used.Work());
            Assert.True(createdBehavior.IsTargetCreated);
            Assert.True(createdBehavior.TryGetTarget(out var target));
            Assert.Same(created, target);

            used.Dispose();
            Assert.Equal(1, created!.Disposes);

            used.DisposeAsync().GetAwaiter().GetResult();
            Assert.Equal(1, created.AsyncDisposes);

            // Borrowed lazy target: dispose neither creates nor disposes.
            var borrowedLazyRuns = 0;
            var borrowedLazy = Stunt.For<IDisposableService>()
                .AddBehavior(TargetBehavior.Borrowed(() =>
                {
                    borrowedLazyRuns++;
                    return new DisposableServiceImpl();
                }))
                .ToObject();

            borrowedLazy.Dispose();
            borrowedLazy.DisposeAsync().GetAwaiter().GetResult();
            Assert.Equal(0, borrowedLazyRuns);
        }

        static void DirectTargetFastPathStillWorksForBorrowedTarget()
        {
            var store = new RefStoreImpl();
            var stunt = Stunt.For<IRefStore, IDisposable>()
                .AddBehavior(TargetBehavior.Borrowed(store))
                .ToObject();

            // ref return uses TryGetDirectTarget fast path directly on store.
            stunt.Slot() = 42;
            Assert.Equal(42, store.Slot());

            // ref/out uses TryGetDirectTarget fast path.
            var incoming = 99;
            Assert.True(stunt.TrySwap(ref incoming, out var previous));
            Assert.Equal(42, previous);
            Assert.Equal(42, incoming);
            Assert.Equal(99, store.Slot());

            // Dispose is still consumed without disposing store.
            ((IDisposable)stunt).Dispose();
            Assert.Equal(0, store.Disposes);
        }
    }
}
