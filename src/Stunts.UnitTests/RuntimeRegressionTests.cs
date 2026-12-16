using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Stunts.UnitTests.RuntimeRegressions;
using Xunit;

namespace Stunts.UnitTests
{
    public class RuntimeRegressionTests
    {
        [Fact]
        public void ChangingTheParametersOfOneCallDoesNotChangeLaterCalls()
        {
            var method = typeof(MetadataProbe).GetMethod(nameof(MetadataProbe.Take))!;
            var foreign = typeof(MetadataProbe).GetMethod(nameof(MetadataProbe.Name))!.GetParameters()[0];
            var first = MethodInvocation.Create(new MetadataProbe(), method, 1);

            var parameters = ((ArgumentCollection)first.Arguments).Parameters;
            Assert.False(parameters is ParameterInfo[]);
            if (parameters is ICollection collection)
                Assert.False(collection.SyncRoot is ParameterInfo[]);
            if (parameters is IList<ParameterInfo> list)
                Assert.Throws<NotSupportedException>(() => list[0] = foreign);

            var second = MethodInvocation.Create(new MetadataProbe(), method, 2);

            Assert.Same(parameters, ((ArgumentCollection)second.Arguments).Parameters);
            Assert.Equal(typeof(int), parameters[0].ParameterType);
            Assert.Equal(typeof(int), ((ArgumentCollection)second.Arguments).Parameters[0].ParameterType);
            Assert.Equal(2, second.Arguments.Get<int>("value"));
        }

        [Fact]
        public void ChangingTheCallersParameterArrayDoesNotChangeTheCollection()
        {
            var parameters = typeof(MetadataProbe).GetMethod(nameof(MetadataProbe.Give))!.GetParameters();
            var foreign = typeof(MetadataProbe).GetMethod(nameof(MetadataProbe.Name))!.GetParameters()[0];
            var created = ArgumentCollection.Create(parameters, 1);
            var initialized = new ArgumentCollection(parameters) { { "value", 1 } };

            parameters[0] = foreign;

            Assert.Equal(typeof(int), created.Parameters[0].ParameterType);
            Assert.Equal(1, created.Get<int>("value"));
            Assert.Equal(typeof(int), initialized.Parameters[0].ParameterType);
            Assert.Equal(1, initialized.Get<int>("value"));
        }

        [Fact]
        public void AnArgumentCannotTakeTheIdentityOfAnotherParameter()
        {
            var method = typeof(MetadataProbe).GetMethod(nameof(MetadataProbe.Swap))!;
            IArgumentCollection args = ArgumentCollection.Create(method.GetParameters(), 1, 2);

            args.SetValue("a", args.GetValue("b"));
            var result = new MethodInvocation(new MetadataProbe(), method, args).CreateReturn();

            Assert.Equal(2, result.Outputs.GetValue("a"));
            Assert.Equal("a", result.Outputs["a"].Parameter.Name);
            Assert.Equal("b", result.Outputs["b"].Parameter.Name);
        }

        [Fact]
        public void StuntCreatedInAReferencedConstructorDoesNotInheritItsBehaviors()
        {
            using var factory = StuntFactory.UseAmbient(new DynamicStuntFactory());
            IStuntBehavior marker = new DefaultValueBehavior();

            var reference = Stunt.For<Outer>().AddBehavior(marker);
            Outer outer = reference.ToObject();

            Assert.Contains(marker, ((IStunt)outer).Behaviors);
            Assert.DoesNotContain(marker, ((IStunt)outer.Inner).Behaviors);
        }

        [Fact]
        public void StuntCreatedInABuiltConstructorDoesNotInheritItsBehaviorsOrTarget()
        {
            using var factory = StuntFactory.UseAmbient(new DynamicStuntFactory());
            IStuntBehavior marker = new DefaultValueBehavior();

            Outer outer = Stunt.Builder()
                .AddBehavior(marker)
                .Forward(new Outer())
                .Build<Outer>();

            Assert.Contains(marker, ((IStunt)outer).Behaviors);
            Assert.Contains(((IStunt)outer).Behaviors, behavior => behavior is TargetBehavior);

            var inner = ((IStunt)outer.Inner).Behaviors;
            Assert.DoesNotContain(marker, inner);
            Assert.DoesNotContain(inner, behavior => behavior is TargetBehavior);
        }

        [Fact]
        public void ConstructionScopeInterceptsOuterVirtualCallsAndIsolatesInnerStunts()
        {
            using var factory = StuntFactory.UseAmbient(new DynamicStuntFactory());

            var refBehavior = new AnonymousBehavior((call, next) =>
                call.MethodBase.Name == nameof(OuterWithVirtualAndInner.Name)
                    ? call.CreateValueReturn("proxy")
                    : next(call));
            var reference = Stunt.For<OuterWithVirtualAndInner>().AddBehavior(refBehavior);
            OuterWithVirtualAndInner referenced = reference.ToObject();

            Assert.Equal("proxy", referenced.Seen);
            Assert.Contains(refBehavior, ((IStunt)referenced).Behaviors);
            Assert.DoesNotContain(refBehavior, ((IStunt)referenced.Inner!).Behaviors);
            Assert.Equal("base", referenced.NestedOuter!.Seen);
            Assert.DoesNotContain(refBehavior, ((IStunt)referenced.NestedOuter!).Behaviors);

            var recorder = new RecordingBehavior();
            OuterWithVirtualAndInner built = Stunt.Builder()
                .AddBehavior(recorder)
                .Forward(new NamedOuterWithVirtualAndInner())
                .Build<OuterWithVirtualAndInner>();

            Assert.Equal("target", built.Seen);
            Assert.Contains(recorder, ((IStunt)built).Behaviors);
            Assert.Contains(((IStunt)built).Behaviors, b => b is TargetBehavior);

            var innerBehaviors = ((IStunt)built.Inner!).Behaviors;
            Assert.DoesNotContain(recorder, innerBehaviors);
            Assert.DoesNotContain(innerBehaviors, b => b is TargetBehavior);

            Assert.Equal("base", built.NestedOuter!.Seen);
            var nestedBehaviors = ((IStunt)built.NestedOuter!).Behaviors;
            Assert.DoesNotContain(recorder, nestedBehaviors);
            Assert.DoesNotContain(nestedBehaviors, b => b is TargetBehavior);
        }

        [Fact]
        public void BehaviorFactoryCreatingInnerStuntDuringMaterializationDoesNotRecurseOrLeak()
        {
            using var factory = StuntFactory.UseAmbient(new DynamicStuntFactory());

            var forFactoryCalls = 0;
            IInner? innerFromFor = null;
            IRegressionCalculator referenced = Stunt.For<IRegressionCalculator>()
                .AddBehavior(() =>
                {
                    forFactoryCalls++;
                    innerFromFor = Stunt.Of<IInner>();
                    return new DefaultValueBehavior();
                })
                .ToObject();

            Assert.Equal(1, forFactoryCalls);
            Assert.NotNull(innerFromFor);
            Assert.Empty(((IStunt)innerFromFor!).Behaviors);
            Assert.Equal(0, referenced.Add(1, 2));

            var builderFactoryCalls = 0;
            IInner? innerFromBuilder = null;
            IStuntBehavior marker = new RecordingBehavior();
            IRegressionCalculator built = Stunt.Builder()
                .AddBehavior(marker)
                .AddBehavior(() =>
                {
                    builderFactoryCalls++;
                    innerFromBuilder = Stunt.Of<IInner>();
                    return new DefaultValueBehavior();
                })
                .Build<IRegressionCalculator>();

            Assert.Equal(1, builderFactoryCalls);
            Assert.NotNull(innerFromBuilder);
            Assert.Empty(((IStunt)innerFromBuilder!).Behaviors);
            Assert.Contains(marker, ((IStunt)built).Behaviors);
            Assert.Equal(0, built.Add(1, 2));
        }

        [Fact]
        public void BehaviorFactoriesOnAHandWrittenListAreCreatedImmediately()
        {
            var stunt = new HandWrittenStunt();

            stunt.AddBehavior(() => new DefaultValueBehavior());
            stunt.AddBehavior<DefaultValueBehavior>();
            stunt.InsertBehavior(0, () => new RecordingBehavior());

            Assert.Collection(stunt.Behaviors,
                behavior => Assert.IsType<RecordingBehavior>(behavior),
                behavior => Assert.IsType<DefaultValueBehavior>(behavior),
                behavior => Assert.IsType<DefaultValueBehavior>(behavior));

            var method = typeof(IRegressionCalculator).GetMethod(nameof(IRegressionCalculator.Add))!;
            var result = new BehaviorPipeline(stunt.Behaviors).Invoke(MethodInvocation.Create(stunt, method, 1, 2), true);

            Assert.Equal(0, result.ReturnValue);
        }

        [Fact]
        public void NullBehaviorFactoryThrowsImmediatelyOnHandWrittenStuntAndDefersOnBuilderAndReference()
        {
            using var factory = StuntFactory.UseAmbient(new DynamicStuntFactory());

            var handWritten = new HandWrittenStunt();
            Assert.Throws<InvalidOperationException>(() => handWritten.AddBehavior(() => null!));
            Assert.Throws<InvalidOperationException>(() => handWritten.InsertBehavior(0, () => null!));
            Assert.Empty(handWritten.Behaviors);

            var addBuilder = Stunt.Builder().AddBehavior(() => null!);
            Assert.Throws<InvalidOperationException>(() => addBuilder.Build<IRegressionCalculator>());

            var insertBuilder = Stunt.Builder().InsertBehavior(0, () => null!);
            Assert.Throws<InvalidOperationException>(() => insertBuilder.Build<IRegressionCalculator>());

            var addReference = Stunt.For<IRegressionCalculator>().AddBehavior(() => null!);
            Assert.Throws<InvalidOperationException>(() => addReference.ToObject());

            var insertReference = Stunt.For<IRegressionCalculator>().InsertBehavior(0, () => null!);
            Assert.Throws<InvalidOperationException>(() => insertReference.ToObject());
        }

        [Fact]
        public void InvokingWithTheSameArgumentsKeepsTheCallState()
        {
            var method = typeof(Doubler).GetMethod(nameof(Doubler.Twice))!;
            IMethodInvocation? seen = null;
            var call = new MethodInvocation(new Doubler(), method, (target, invocation) =>
            {
                seen ??= invocation;
                invocation.Context["visited"] = true;
                return invocation.CreateValueReturn(((Doubler)target).Twice(invocation.Arguments.Get<int>("value")));
            }, ArgumentCollection.Create(method.GetParameters(), 21), true);

            call.Context["key"] = "value";
            call.SkipBehaviors.Add(typeof(RecordingBehavior));

            var result = call.CreateInvokeReturn(call.Arguments);

            Assert.Equal(42, result.ReturnValue);
            Assert.NotNull(seen);
            Assert.Equal("value", seen.Context["key"]);
            Assert.True(call.Context.ContainsKey("visited"));
            Assert.Contains(typeof(RecordingBehavior), seen.SkipBehaviors);
            Assert.True(seen.HasImplementation);
            Assert.Equal(42, seen.Invoke(new Doubler()).ReturnValue);
        }

        [Fact]
        public void InvokingWithOtherArgumentsKeepsTheCallStateAndTheOriginalValues()
        {
            var method = typeof(Doubler).GetMethod(nameof(Doubler.Twice))!;
            IMethodInvocation? seen = null;
            var call = new MethodInvocation(new Doubler(), method, (target, invocation) =>
            {
                seen ??= invocation;
                return invocation.CreateValueReturn(((Doubler)target).Twice(invocation.Arguments.Get<int>("value")));
            }, ArgumentCollection.Create(method.GetParameters(), 21), true);

            call.Context["key"] = "value";

            var result = call.CreateInvokeReturn(ArgumentCollection.Create(method.GetParameters(), 5));

            Assert.Equal(10, result.ReturnValue);
            Assert.Equal(21, call.Arguments.Get<int>("value"));
            Assert.NotNull(seen);
            Assert.Equal("value", seen.Context["key"]);
            Assert.True(seen.HasImplementation);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void CreateInvokeReturnSharesLazyStateBidirectionallyAndPreservesHasImplementation(bool hasImplementation)
        {
            var method = typeof(Doubler).GetMethod(nameof(Doubler.Twice))!;

            foreach (var mode in new[] { "null", "same", "other" })
            {
                IMethodInvocation? seen = null;
                var call = new MethodInvocation(new Doubler(), method, (target, invocation) =>
                {
                    seen = invocation;
                    invocation.Context["added"] = 1;
                    invocation.SkipBehaviors.Add(typeof(RecordingBehavior));
                    return invocation.CreateValueReturn(((Doubler)target).Twice(invocation.Arguments.Get<int>("value")));
                }, ArgumentCollection.Create(method.GetParameters(), 21), hasImplementation);

                // Deliberately do not touch call.Context or call.SkipBehaviors before CreateInvokeReturn.
                var result = mode switch
                {
                    "null" => call.CreateInvokeReturn(),
                    "same" => call.CreateInvokeReturn(call.Arguments),
                    _ => call.CreateInvokeReturn(ArgumentCollection.Create(method.GetParameters(), 5))
                };

                Assert.Equal(mode == "other" ? 10 : 42, result.ReturnValue);
                Assert.Equal(21, call.Arguments.Get<int>("value"));
                Assert.NotNull(seen);
                Assert.Equal(hasImplementation, seen.HasImplementation);
                Assert.Equal(1, call.Context["added"]);
                Assert.Contains(typeof(RecordingBehavior), call.SkipBehaviors);

                call.Context["after"] = 2;
                call.SkipBehaviors.Add(typeof(DefaultValueBehavior));
                Assert.Equal(2, seen.Context["after"]);
                Assert.Contains(typeof(DefaultValueBehavior), seen.SkipBehaviors);
            }

            var mismatchCall = new MethodInvocation(new Doubler(), method,
                (target, invocation) => invocation.CreateValueReturn(0),
                ArgumentCollection.Create(method.GetParameters(), 21), hasImplementation);
            Assert.Throws<TargetParameterCountException>(() => mismatchCall.CreateInvokeReturn(ArgumentCollection.Empty));
        }

        [Fact]
        public void RecordingBehaviorRecordsAThrowingForwardedTargetOnce()
        {
            var method = typeof(IRunner).GetMethod(nameof(IRunner.Run))!;
            var target = new FailingRunner();
            var recorder = new RecordingBehavior();
            var pipeline = new BehaviorPipeline(recorder, new TargetBehavior(target));
            // Like a generated invocation, the implementation lets the target's exception propagate.
            var call = new MethodInvocation(new object(), method,
                (instance, invocation) => invocation.CreateValueReturn(((IRunner)instance).Run(invocation.Arguments.Get<int>("value"))),
                ArgumentCollection.Create(method.GetParameters(), 5), false);

            var thrown = Assert.Throws<InvalidOperationException>(() => pipeline.Execute(call));

            Assert.Same(target.Error, thrown);
            var recorded = Assert.Single(recorder.Invocations);
            Assert.Same(call, recorded.Invocation);
            Assert.Same(target.Error, recorded.Return.Exception);
        }

        [Fact]
        public void RecordingBehaviorRecordsExceptionReturnAndSynchronousThrowOnceEach()
        {
            var method = typeof(IRunner).GetMethod(nameof(IRunner.Run))!;

            var returnedError = new InvalidOperationException("returned");
            var returnRecorder = new RecordingBehavior();
            var returnPipeline = new BehaviorPipeline(
                returnRecorder,
                new AnonymousBehavior((call, _) => call.CreateExceptionReturn(returnedError)));
            var returnCall = MethodInvocation.Create(new object(), method, 1);

            var thrownFromReturn = Assert.Throws<InvalidOperationException>(() => returnPipeline.Execute(returnCall));
            Assert.Same(returnedError, thrownFromReturn);
            var recordedReturn = Assert.Single(returnRecorder.Invocations);
            Assert.Same(returnCall, recordedReturn.Invocation);
            Assert.Same(returnedError, recordedReturn.Return.Exception);

            var syncError = new InvalidOperationException("thrown");
            var throwRecorder = new RecordingBehavior();
            var throwPipeline = new BehaviorPipeline(
                throwRecorder,
                new AnonymousBehavior((_, _) => throw syncError));
            var throwCall = MethodInvocation.Create(new object(), method, 2);

            var thrownSync = Assert.Throws<InvalidOperationException>(() => throwPipeline.Execute(throwCall));
            Assert.Same(syncError, thrownSync);
            var recordedThrow = Assert.Single(throwRecorder.Invocations);
            Assert.Same(throwCall, recordedThrow.Invocation);
            Assert.Same(syncError, recordedThrow.Return.Exception);
        }

        [Fact]
        public void RegisteredArrayFactoryWinsOverTheArrayFamily()
        {
            var provider = new DefaultValueProvider();

            provider.Register<int[]>(() => new[] { 42 });

            Assert.Equal(new[] { 42 }, provider.GetDefault<int[]>());
            Assert.Empty(provider.GetDefault<string[]>()!);

            Assert.True(provider.Unregister<int[]>());

            var restored = provider.GetDefault<int[]>();
            Assert.NotNull(restored);
            Assert.Empty(restored!);
        }

        [Fact]
        public void DefaultValueProviderExactArrayRegistrationPrecedenceAndUnregister()
        {
            var provider = new DefaultValueProvider();

            provider.Register<int[]>(() => new[] { 42 });
            provider.Register<int[,]>(() => new int[1, 1] { { 7 } });

            Assert.Equal(new[] { 42 }, provider.GetDefault<int[]>());
            var matrix = provider.GetDefault<int[,]>();
            Assert.NotNull(matrix);
            Assert.Equal(7, matrix![0, 0]);
            Assert.Empty(provider.GetDefault<string[]>()!);

            provider.Register(typeof(Array), t => Array.CreateInstance(t.GetElementType()!, 2));
            Assert.Equal(2, provider.GetDefault<string[]>()!.Length);
            Assert.Equal(new[] { 42 }, provider.GetDefault<int[]>());

            Assert.True(provider.Unregister<int[]>());
            Assert.Equal(2, provider.GetDefault<int[]>()!.Length);

            Assert.True(provider.Unregister<Array>());
            Assert.Null(provider.GetDefault<int[]>());
            Assert.Null(provider.GetDefault<string[]>());
        }

        [Fact]
        public void ValueReturnAcceptsOutputsOnlyForMixedSignature()
        {
            var method = typeof(IMixed).GetMethod(nameof(IMixed.TryGet))!;
            var call = MethodInvocation.Create(new object(), method, "key", 0);

            var outputsOnly = call.CreateValueReturn(true, 42);

            Assert.True((bool)outputsOnly.ReturnValue!);
            Assert.Equal(42, outputsOnly.Outputs.Get<int>("value"));

            // The full argument list keeps working.
            var full = call.CreateValueReturn(true, "key", 43);

            Assert.True((bool)full.ReturnValue!);
            Assert.Equal(43, full.Outputs.Get<int>("value"));
        }

        [Fact]
        public void ValueReturnAcceptsOutputsOnlyWithAnInParameter()
        {
            var method = typeof(IMixed).GetMethod(nameof(IMixed.TryRead))!;
            var call = MethodInvocation.Create(new object(), method, 5, 0);

            var outputsOnly = call.CreateValueReturn(true, 7);

            Assert.True((bool)outputsOnly.ReturnValue!);
            Assert.Equal(7, outputsOnly.Outputs.Get<int>("value"));
        }

        [Fact]
        public void StuntReturnsOutputsOnlyValueForMixedSignature()
        {
            using var factory = StuntFactory.UseAmbient(new DynamicStuntFactory());

            IMixedLookup mixed = Stunt.For<IMixedLookup>()
                .AddBehavior((call, next) => call.CreateValueReturn(true, 42))
                .ToObject();

            Assert.True(mixed.TryGet("key", out var value));
            Assert.Equal(42, value);
        }

        [Fact]
        public void CreateValueReturnAndCreateReturnSupportMixedInputsInAndMultipleOutputs()
        {
            var tryMethod = typeof(IMixed).GetMethod(nameof(IMixed.TryCompute))!;
            var tryCall = MethodInvocation.Create(new object(), tryMethod, "k", 5, 1, "init");

            var tryOutputsOnly = tryCall.CreateValueReturn(true, 10, "done");
            Assert.True((bool)tryOutputsOnly.ReturnValue!);
            Assert.Equal(10, tryOutputsOnly.Outputs.Get<int>("count"));
            Assert.Equal("done", tryOutputsOnly.Outputs.Get<string>("label"));
            Assert.Equal("k", tryCall.Arguments.Get<string>("key"));
            Assert.Equal(5, tryCall.Arguments.Get<int>("seed"));
            Assert.Equal(1, tryCall.Arguments.Get<int>("count"));
            Assert.Equal("init", tryCall.Arguments.Get<string>("label"));

            var tryFull = tryCall.CreateValueReturn(true, "k2", 6, 20, "full");
            Assert.True((bool)tryFull.ReturnValue!);
            Assert.Equal(20, tryFull.Outputs.Get<int>("count"));
            Assert.Equal("full", tryFull.Outputs.Get<string>("label"));
            Assert.Equal("k", tryCall.Arguments.Get<string>("key"));
            Assert.Equal(1, tryCall.Arguments.Get<int>("count"));

            Assert.Throws<TargetParameterCountException>(() => tryCall.CreateValueReturn(true, 10));
            Assert.Throws<TargetParameterCountException>(() => tryCall.CreateValueReturn(true, "k", 10, "done"));

            var voidMethod = typeof(IMixed).GetMethod(nameof(IMixed.Compute))!;
            var voidCall = MethodInvocation.Create(new object(), voidMethod, "k", 5, 1, "init");

            var voidOutputsOnly = voidCall.CreateReturn(10, "done");
            Assert.Null(voidOutputsOnly.ReturnValue);
            Assert.Equal(10, voidOutputsOnly.Outputs.Get<int>("count"));
            Assert.Equal("done", voidOutputsOnly.Outputs.Get<string>("label"));
            Assert.Equal("k", voidCall.Arguments.Get<string>("key"));
            Assert.Equal(5, voidCall.Arguments.Get<int>("seed"));
            Assert.Equal(1, voidCall.Arguments.Get<int>("count"));
            Assert.Equal("init", voidCall.Arguments.Get<string>("label"));

            var voidFull = voidCall.CreateReturn("k2", 6, 20, "full");
            Assert.Null(voidFull.ReturnValue);
            Assert.Equal(20, voidFull.Outputs.Get<int>("count"));
            Assert.Equal("full", voidFull.Outputs.Get<string>("label"));
            Assert.Equal("k", voidCall.Arguments.Get<string>("key"));
            Assert.Equal(1, voidCall.Arguments.Get<int>("count"));

            Assert.Throws<TargetParameterCountException>(() => voidCall.CreateReturn(10));
            Assert.Throws<TargetParameterCountException>(() => voidCall.CreateReturn("k", 10, "done"));
        }
    }
}

namespace Stunts.UnitTests.RuntimeRegressions
{
    // Dedicated methods: corrupting their cached metadata cannot affect other tests.
    public class MetadataProbe
    {
        public int Take(int value) => value;

        public int Give(int value) => value;

        public void Name(string text) { }

        public void Swap(ref int a, ref int b) => (a, b) = (b, a);
    }

    public interface IInner
    {
        int Read();
    }

    public class Outer
    {
        public Outer() => Inner = Stunt.Of<IInner>();

        public IInner Inner { get; }

        public virtual int Value() => 1;
    }

    public class OuterWithVirtualAndInner
    {
        public OuterWithVirtualAndInner()
            : this(true)
        {
        }

        public OuterWithVirtualAndInner(bool createInner)
        {
            Seen = Name();
            if (createInner)
            {
                Inner = Stunt.Of<IInner>();
                NestedOuter = Stunt.Of<OuterWithVirtualAndInner>(false);
            }
        }

        public string Seen { get; }

        public IInner? Inner { get; }

        public OuterWithVirtualAndInner? NestedOuter { get; }

        public virtual string Name() => "base";
    }

    public sealed class NamedOuterWithVirtualAndInner : OuterWithVirtualAndInner
    {
        public NamedOuterWithVirtualAndInner()
            : base(false)
        {
        }

        public override string Name() => "target";
    }

    public interface IRegressionCalculator
    {
        int Add(int x, int y);
    }

    public sealed class HandWrittenStunt : IStunt
    {
        public IList<IStuntBehavior> Behaviors { get; } = new List<IStuntBehavior>();
    }

    public class Doubler
    {
        public virtual int Twice(int value) => value * 2;
    }

    public interface IRunner
    {
        int Run(int value);
    }

    public sealed class FailingRunner : IRunner
    {
        public InvalidOperationException Error { get; } = new InvalidOperationException("boom");

        public int Run(int value) => throw Error;
    }

    public interface IMixed
    {
        bool TryGet(string key, out int value);

        bool TryRead(in int seed, out int value);

        void Compute(string key, in int seed, ref int count, out string label);

        bool TryCompute(string key, in int seed, ref int count, out string label);
    }

    // No in parameter, so the dynamic proxy test only depends on the output fix.
    public interface IMixedLookup
    {
        bool TryGet(string key, out int value);
    }
}
