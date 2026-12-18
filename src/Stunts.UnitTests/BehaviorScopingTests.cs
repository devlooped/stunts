using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Xunit;

namespace Stunts.UnitTests
{
    public class BehaviorScopingTests
    {
        [Fact]
        public void When_CombinesOuterPredicateAndInnerAppliesTo_AndShortCircuitsOuter()
        {
            var innerAppliesCalls = 0;
            var executeCalls = 0;
            var inner = new SelectiveBehavior(
                call =>
                {
                    innerAppliesCalls++;
                    return call.MethodBase.Name == nameof(ISample.Alpha);
                },
                (call, next) =>
                {
                    executeCalls++;
                    return call.CreateValueReturn("hit");
                });

            var scoped = inner.When(call => call.MethodBase.Name != nameof(ISample.Beta));
            var pipeline = new BehaviorPipeline(scoped, new DefaultValueBehavior());

            // Outer predicate rejects Beta before inner.AppliesTo runs.
            var betaResult = pipeline.Invoke(MethodInvocation.Create(new object(), typeof(ISample).GetMethod(nameof(ISample.Beta))!));
            Assert.Null(betaResult.ReturnValue);
            Assert.Equal(0, innerAppliesCalls);
            Assert.Equal(0, executeCalls);

            // Outer predicate accepts Gamma, inner.AppliesTo rejects it.
            var gammaResult = pipeline.Invoke(MethodInvocation.Create(new object(), typeof(ISample).GetMethod(nameof(ISample.Gamma))!));
            Assert.Null(gammaResult.ReturnValue);
            Assert.Equal(1, innerAppliesCalls);
            Assert.Equal(0, executeCalls);

            // Both outer predicate and inner.AppliesTo accept Alpha.
            var alphaResult = pipeline.Invoke(MethodInvocation.Create(new object(), typeof(ISample).GetMethod(nameof(ISample.Alpha))!));
            Assert.Equal("hit", alphaResult.ReturnValue);
            Assert.Equal(2, innerAppliesCalls);
            Assert.Equal(1, executeCalls);
        }

        [Fact]
        public void When_ChainedMultipleTimes_EvaluatesInRegistrationOrderAndFlattens()
        {
            var order = new List<string>();
            var inner = new SelectiveBehavior(
                _ =>
                {
                    order.Add("inner");
                    return true;
                },
                (call, _) => call.CreateValueReturn("ok"));

            var scoped = inner
                .When(_ =>
                {
                    order.Add("first");
                    return true;
                })
                .When(_ =>
                {
                    order.Add("second");
                    return true;
                });

            var wrapper = Assert.IsType<ScopedBehavior>(scoped);
            Assert.Same(inner, wrapper.Inner);

            var pipeline = new BehaviorPipeline(scoped);
            var result = pipeline.Invoke(MethodInvocation.Create(new object(), typeof(ISample).GetMethod(nameof(ISample.Alpha))!));

            Assert.Equal("ok", result.ReturnValue);
            Assert.Equal(new[] { "first", "second", "inner" }, order);
        }

        [Fact]
        public void When_NullArgumentsThrowArgumentNullException()
        {
            IStuntBehavior behavior = new DefaultValueBehavior();

            Assert.Throws<ArgumentNullException>(() => ((IStuntBehavior)null!).When(AppliesTo.Methods));
            Assert.Throws<ArgumentNullException>(() => behavior.When(null!));
        }

        [Fact]
        public void AddAndInsertBehaviorOverloads_PreserveReceiverAndHandleFactoriesAndNullGuards()
        {
            var pending = BehaviorPipeline.CreatePending();
            var builder = new StuntBuilder();
            var reference = new StuntReference<ISample>(new ManualSample());
            IStunt raw = new ManualSample();

            var factoryCalls = 0;
            StuntBuilder returnedBuilder = builder
                .AddBehavior(new DefaultValueBehavior(), AppliesTo.Methods)
                .InsertBehavior(0, () => { factoryCalls++; return new RecordingBehavior(); }, AppliesTo.ExcludingConstructors);

            Assert.Same(builder, returnedBuilder);
            Assert.Equal(0, factoryCalls);

            StuntReference<ISample> returnedRef = reference
                .AddBehavior(new DefaultValueBehavior(), AppliesTo.Methods)
                .InsertBehavior(0, new RecordingBehavior(), AppliesTo.ExcludingConstructors);

            Assert.Same(reference, returnedRef);

            // Live pipeline invokes factories immediately and wraps the result.
            var liveFactoryCalls = 0;
            var returnedRaw = raw
                .AddBehavior(() => { liveFactoryCalls++; return new DefaultValueBehavior(); }, AppliesTo.Methods)
                .InsertBehavior(0, () => { liveFactoryCalls++; return new RecordingBehavior(); }, AppliesTo.ExcludingConstructors);

            Assert.Same(raw, returnedRaw);
            Assert.Equal(2, liveFactoryCalls);
            Assert.Equal(2, raw.Behaviors.Count);
            Assert.All(raw.Behaviors, b => Assert.IsType<ScopedBehavior>(b));

            // Pending list materializes factories wrapped in ScopedBehavior.
            var pendingStunt = new PendingStunt(pending);
            var materializedCalls = 0;
            pendingStunt
                .AddBehavior(() => { materializedCalls++; return new DefaultValueBehavior(); }, AppliesTo.Methods)
                .InsertBehavior(0, () => { materializedCalls++; return new RecordingBehavior(); }, AppliesTo.ExcludingConstructors);

            Assert.Equal(0, materializedCalls);

            var first = BehaviorPipeline.Materialize(pending);
            var second = BehaviorPipeline.Materialize(pending);

            Assert.Equal(4, materializedCalls);
            Assert.IsType<ScopedBehavior>(first[0]);
            Assert.IsType<ScopedBehavior>(first[1]);
            Assert.NotSame(((ScopedBehavior)first[0]).Inner, ((ScopedBehavior)second[0]).Inner);
            Assert.NotSame(((ScopedBehavior)first[1]).Inner, ((ScopedBehavior)second[1]).Inner);

            // Null guards fire immediately even on pending builders.
            Assert.Throws<ArgumentNullException>(() => ((IStunt)null!).AddBehavior(new DefaultValueBehavior(), AppliesTo.Methods));
            Assert.Throws<ArgumentNullException>(() => ((IStunt)null!).AddBehavior(() => new DefaultValueBehavior(), AppliesTo.Methods));
            Assert.Throws<ArgumentNullException>(() => ((IStunt)null!).InsertBehavior(0, new DefaultValueBehavior(), AppliesTo.Methods));
            Assert.Throws<ArgumentNullException>(() => ((IStunt)null!).InsertBehavior(0, () => new DefaultValueBehavior(), AppliesTo.Methods));

            Assert.Throws<ArgumentNullException>(() => builder.AddBehavior((IStuntBehavior)null!, AppliesTo.Methods));
            Assert.Throws<ArgumentNullException>(() => builder.AddBehavior((Func<IStuntBehavior>)null!, AppliesTo.Methods));
            Assert.Throws<ArgumentNullException>(() => builder.InsertBehavior(0, (IStuntBehavior)null!, AppliesTo.Methods));
            Assert.Throws<ArgumentNullException>(() => builder.InsertBehavior(0, (Func<IStuntBehavior>)null!, AppliesTo.Methods));

            Assert.Throws<ArgumentNullException>(() => builder.AddBehavior(new DefaultValueBehavior(), null!));
            Assert.Throws<ArgumentNullException>(() => builder.AddBehavior(() => new DefaultValueBehavior(), null!));
            Assert.Throws<ArgumentNullException>(() => builder.InsertBehavior(0, new DefaultValueBehavior(), null!));
            Assert.Throws<ArgumentNullException>(() => builder.InsertBehavior(0, () => new DefaultValueBehavior(), null!));

            // Null factory result throws on materialize / live invoke.
            var brokenPending = BehaviorPipeline.CreatePending();
            new PendingStunt(brokenPending).AddBehavior(() => (IStuntBehavior)null!, AppliesTo.Methods);
            Assert.Throws<InvalidOperationException>(() => BehaviorPipeline.Materialize(brokenPending));
            Assert.Throws<InvalidOperationException>(() => raw.AddBehavior(() => (IStuntBehavior)null!, AppliesTo.Methods));
        }

        [Fact]
        public void OverloadResolution_RemainsUnambiguousForExistingCalls()
        {
            IStunt stunt = new ManualSample();

            stunt.AddBehavior((call, next) => next(call));
            stunt.AddBehavior((call, next) => next(call), call => true);
            stunt.AddBehavior((call, next) => next(call), null);
            stunt.AddBehavior((call, next) => next(call), appliesTo: call => true, name: "named");
            stunt.AddBehavior(new DefaultValueBehavior());
            stunt.AddBehavior(new DefaultValueBehavior(), AppliesTo.Methods);
            stunt.AddBehavior(() => new DefaultValueBehavior());
            stunt.AddBehavior(() => new DefaultValueBehavior(), AppliesTo.Methods);

            stunt.InsertBehavior(0, (call, next) => next(call));
            stunt.InsertBehavior(0, (call, next) => next(call), call => true);
            stunt.InsertBehavior(0, (call, next) => next(call), null);
            stunt.InsertBehavior(0, (call, next) => next(call), appliesTo: call => true, name: "named");
            stunt.InsertBehavior(0, new DefaultValueBehavior());
            stunt.InsertBehavior(0, new DefaultValueBehavior(), AppliesTo.Methods);
            stunt.InsertBehavior(0, () => new DefaultValueBehavior());
            stunt.InsertBehavior(0, () => new DefaultValueBehavior(), AppliesTo.Methods);

            Assert.Equal(16, stunt.Behaviors.Count);
        }

        [Fact]
        public void Materialize_ClonesCloneableInnerBehaviorRecursivelyWhenCloneTrue()
        {
            var inner = new CloneableCounter();
            var nonCloneable = new RecordingBehavior();
            var pending = BehaviorPipeline.CreatePending();
            new PendingStunt(pending)
                .AddBehavior(inner, AppliesTo.Methods)
                .AddBehavior(nonCloneable, AppliesTo.ExcludingConstructors);

            // clone: false (used by Stunt.For) keeps the exact instances.
            var uncloned = BehaviorPipeline.Materialize(pending, clone: false);
            Assert.Equal(0, inner.Clones);
            Assert.Same(inner, ((ScopedBehavior)uncloned[0]).Inner);
            Assert.Same(nonCloneable, ((ScopedBehavior)uncloned[1]).Inner);

            // clone: true (used by Stunt.Builder) clones ICloneable inner behaviors and shares plain ones.
            var first = BehaviorPipeline.Materialize(pending, clone: true);
            var second = BehaviorPipeline.Materialize(pending, clone: true);

            Assert.Equal(2, inner.Clones);
            var firstCounter = Assert.IsType<CloneableCounter>(((ScopedBehavior)first[0]).Inner);
            var secondCounter = Assert.IsType<CloneableCounter>(((ScopedBehavior)second[0]).Inner);
            Assert.NotSame(inner, firstCounter);
            Assert.NotSame(inner, secondCounter);
            Assert.NotSame(firstCounter, secondCounter);

            Assert.Same(nonCloneable, ((ScopedBehavior)first[1]).Inner);
            Assert.Same(nonCloneable, ((ScopedBehavior)second[1]).Inner);

            // Bad ICloneable wrapped in ScopedBehavior still throws InvalidOperationException.
            var badPending = BehaviorPipeline.CreatePending();
            new PendingStunt(badPending).AddBehavior(new BadCloneableBehavior().When(AppliesTo.Methods));
            Assert.Throws<InvalidOperationException>(() => BehaviorPipeline.Materialize(badPending, clone: true));
        }

        [Fact]
        public void SkipBehaviors_MatchesUnwrappedInnerTypeWithoutAllocatingWhenEmpty()
        {
            var cacheCalls = 0;
            var cache = new CacheBehavior();
            var scopedCache = cache.When(AppliesTo.Methods);

            var pipeline = new BehaviorPipeline(
                scopedCache,
                new AnonymousBehavior((call, next) =>
                {
                    cacheCalls++;
                    return call.CreateValueReturn(cacheCalls);
                }));

            var method = typeof(ISample).GetMethod(nameof(ISample.Number))!;
            var target = new object();

            // Without SkipBehavior<T>, MethodInvocation.SkipBehaviors stays unallocated.
            var normal = MethodInvocation.Create(target, method);
            Assert.False(normal.HasSkipBehaviors);
            Assert.Equal(1, pipeline.Invoke(normal).ReturnValue);
            Assert.False(normal.HasSkipBehaviors);
            Assert.Equal(1, cacheCalls);

            // Cached hit when not skipped.
            var cached = MethodInvocation.Create(target, method);
            Assert.Equal(1, pipeline.Invoke(cached).ReturnValue);
            Assert.False(cached.HasSkipBehaviors);
            Assert.Equal(1, cacheCalls);

            // Skipping CacheBehavior skips the scoped CacheBehavior.
            var skipped = MethodInvocation.Create(target, method);
            skipped.SkipBehavior<CacheBehavior>();
            Assert.Equal(2, pipeline.Invoke(skipped).ReturnValue);
            Assert.Equal(2, cacheCalls);
        }

        [Fact]
        public void TryGetDirectTarget_ReturnsFalseForScopedTargetBehavior()
        {
            var target = new object();

            var direct = new BehaviorPipeline(new TargetBehavior(target));
            Assert.True(direct.TryGetDirectTarget(out var resolved));
            Assert.Same(target, resolved);

            var scoped = new BehaviorPipeline(new TargetBehavior(target).When(AppliesTo.Methods));
            Assert.False(scoped.TryGetDirectTarget(out var scopedResolved));
            Assert.Null(scopedResolved);
        }

        [Fact]
        public void Combinators_AndOrNot_ShortCircuitAndValidateNulls()
        {
            AppliesToHandler alwaysTrue = _ => true;
            AppliesToHandler alwaysFalse = _ => false;
            AppliesToHandler throwing = _ => throw new InvalidOperationException("should not evaluate");

            var invocation = MethodInvocation.Create(new object(), typeof(ISample).GetMethod(nameof(ISample.Alpha))!);

            Assert.False(alwaysFalse.And(throwing)(invocation));
            Assert.True(alwaysTrue.Or(throwing)(invocation));
            Assert.True(alwaysTrue.And(alwaysTrue)(invocation));
            Assert.False(alwaysFalse.Or(alwaysFalse)(invocation));
            Assert.False(alwaysTrue.Not()(invocation));
            Assert.True(alwaysFalse.Not()(invocation));

            Assert.Throws<ArgumentNullException>(() => ((AppliesToHandler)null!).And(alwaysTrue));
            Assert.Throws<ArgumentNullException>(() => alwaysTrue.And(null!));
            Assert.Throws<ArgumentNullException>(() => ((AppliesToHandler)null!).Or(alwaysTrue));
            Assert.Throws<ArgumentNullException>(() => alwaysTrue.Or(null!));
            Assert.Throws<ArgumentNullException>(() => ((AppliesToHandler)null!).Not());
        }

        [Fact]
        public void AppliesTo_PredicatesAreCachedAndRejectNullInvocation()
        {
            Assert.Same(AppliesTo.Contract<ISample>(), AppliesTo.Contract<ISample>());
            Assert.Same(AppliesTo.Attribute<MarkerAttribute>(), AppliesTo.Attribute<MarkerAttribute>());

            Assert.Throws<ArgumentNullException>(() => AppliesTo.Methods(null!));
            Assert.Throws<ArgumentNullException>(() => AppliesTo.Properties(null!));
            Assert.Throws<ArgumentNullException>(() => AppliesTo.PropertyGetters(null!));
            Assert.Throws<ArgumentNullException>(() => AppliesTo.PropertySetters(null!));
            Assert.Throws<ArgumentNullException>(() => AppliesTo.Events(null!));
            Assert.Throws<ArgumentNullException>(() => AppliesTo.ExcludingConstructors(null!));
            Assert.Throws<ArgumentNullException>(() => AppliesTo.Awaitables(null!));
            Assert.Throws<ArgumentNullException>(() => AppliesTo.AsyncStreams(null!));
            Assert.Throws<ArgumentNullException>(() => AppliesTo.Contract<ISample>()(null!));
            Assert.Throws<ArgumentNullException>(() => AppliesTo.Attribute<MarkerAttribute>()(null!));
        }

        [Fact]
        public void AppliesTo_InsideIStuntBehaviorImplementation_RequiresNamespaceQualification()
        {
            var behavior = new BehaviorUsingAppliesToHelpers();
            var pipeline = new BehaviorPipeline(behavior, new DefaultValueBehavior());

            var methodCall = MethodInvocation.Create(new object(), typeof(ISample).GetMethod(nameof(ISample.Alpha))!);
            var ctorCall = MethodInvocation.Create(new object(), typeof(ManualSample).GetConstructor(Type.EmptyTypes)!);
            var propCall = MethodInvocation.Create(new object(), typeof(ISample).GetProperty(nameof(ISample.Name))!.GetMethod!);

            Assert.Equal("method", pipeline.Invoke(methodCall).ReturnValue);
            Assert.Null(pipeline.Invoke(ctorCall).ReturnValue);
            Assert.Null(pipeline.Invoke(propCall).ReturnValue);
        }

        [Fact]
        public void AppliesTo_AsyncStreams_MatchesIAsyncEnumerableOnly()
        {
            var streamCall = MethodInvocation.Create(new object(), typeof(ISample).GetMethod(nameof(ISample.StreamAsync))!);
            var taskOfStreamCall = MethodInvocation.Create(new object(), typeof(ISample).GetMethod(nameof(ISample.TaskOfStreamAsync))!);
            var enumerableCall = MethodInvocation.Create(new object(), typeof(ISample).GetMethod(nameof(ISample.Items))!);
            var taskCall = MethodInvocation.Create(new object(), typeof(ISample).GetMethod(nameof(ISample.RunAsync))!);
            var ctorCall = MethodInvocation.Create(new object(), typeof(ManualSample).GetConstructor(Type.EmptyTypes)!);

            Assert.True(AppliesTo.AsyncStreams(streamCall));
            Assert.False(AppliesTo.Awaitables(streamCall));

            Assert.False(AppliesTo.AsyncStreams(taskOfStreamCall));
            Assert.True(AppliesTo.Awaitables(taskOfStreamCall));

            Assert.False(AppliesTo.AsyncStreams(enumerableCall));
            Assert.False(AppliesTo.AsyncStreams(taskCall));
            Assert.True(AppliesTo.Awaitables(taskCall));
            Assert.False(AppliesTo.AsyncStreams(ctorCall));
        }

        [AttributeUsage(AttributeTargets.All)]
        public sealed class MarkerAttribute : Attribute { }

        public interface ISample
        {
            string? Alpha();
            string? Beta();
            string? Gamma();
            int Number();
            string Name { get; set; }
            Task RunAsync();
            IAsyncEnumerable<int> StreamAsync();
            Task<IAsyncEnumerable<int>> TaskOfStreamAsync();
            IEnumerable<int> Items();
        }

        sealed class ManualSample : ISample, IStunt
        {
            public IList<IStuntBehavior> Behaviors { get; } = new BehaviorsCollection();
            public string? Alpha() => null;
            public string? Beta() => null;
            public string? Gamma() => null;
            public int Number() => 0;
            public string Name { get; set; } = "";
            public Task RunAsync() => Task.CompletedTask;
            public async IAsyncEnumerable<int> StreamAsync() { yield return 1; await Task.CompletedTask; }
            public Task<IAsyncEnumerable<int>> TaskOfStreamAsync() => Task.FromResult(StreamAsync());
            public IEnumerable<int> Items() => Array.Empty<int>();
        }

        sealed class PendingStunt(IList<IStuntBehavior> behaviors) : IStunt
        {
            public IList<IStuntBehavior> Behaviors => behaviors;
        }

        sealed class SelectiveBehavior(AppliesToHandler appliesTo, ExecuteHandler execute) : IStuntBehavior
        {
            public bool AppliesTo(IMethodInvocation invocation) => appliesTo(invocation);

            public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next) => execute(invocation, next);
        }

        sealed class CloneableCounter : IStuntBehavior, ICloneable
        {
            public int Clones { get; private set; }

            public bool AppliesTo(IMethodInvocation invocation) => true;

            public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next) => next(invocation);

            public object Clone()
            {
                Clones++;
                return new CloneableCounter();
            }
        }

        sealed class BadCloneableBehavior : IStuntBehavior, ICloneable
        {
            public bool AppliesTo(IMethodInvocation invocation) => true;

            public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next) => next(invocation);

            public object Clone() => new object();
        }

        // Demonstrates the known wart: inside an IStuntBehavior implementation, simple `AppliesTo`
        // binds to the member method, so static helpers are qualified with `Stunts.AppliesTo`.
        sealed class BehaviorUsingAppliesToHelpers : IStuntBehavior
        {
            static readonly AppliesToHandler Scope =
                Stunts.AppliesTo.Methods.And(Stunts.AppliesTo.Contract<ISample>());

            public bool AppliesTo(IMethodInvocation invocation) => Scope(invocation);

            public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
                => invocation.CreateValueReturn("method");
        }
    }
}
