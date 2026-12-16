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

        [Fact(Skip = "Release review phase 5 - runtime behavior")]
        public void StuntCreatedInAReferencedConstructorDoesNotInheritItsBehaviors()
        {
            using var factory = StuntFactory.UseAmbient(new DynamicStuntFactory());
            IStuntBehavior marker = new DefaultValueBehavior();

            var reference = Stunt.For<Outer>().AddBehavior(marker);
            Outer outer = reference.ToObject();

            Assert.Contains(marker, ((IStunt)outer).Behaviors);
            Assert.DoesNotContain(marker, ((IStunt)outer.Inner).Behaviors);
        }

        [Fact(Skip = "Release review phase 5 - runtime behavior")]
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

        [Fact(Skip = "Release review phase 5 - runtime behavior")]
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

        [Fact(Skip = "Release review phase 5 - runtime behavior")]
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

        [Fact(Skip = "Release review phase 5 - runtime behavior")]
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

        [Fact(Skip = "Release review phase 5 - runtime behavior")]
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

        [Fact(Skip = "Release review phase 5 - runtime behavior")]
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

        [Fact(Skip = "Release review phase 5 - runtime behavior")]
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

        [Fact(Skip = "Release review phase 5 - runtime behavior")]
        public void ValueReturnAcceptsOutputsOnlyWithAnInParameter()
        {
            var method = typeof(IMixed).GetMethod(nameof(IMixed.TryRead))!;
            var call = MethodInvocation.Create(new object(), method, 5, 0);

            var outputsOnly = call.CreateValueReturn(true, 7);

            Assert.True((bool)outputsOnly.ReturnValue!);
            Assert.Equal(7, outputsOnly.Outputs.Get<int>("value"));
        }

        [Fact(Skip = "Release review phase 5 - runtime behavior")]
        public void StuntReturnsOutputsOnlyValueForMixedSignature()
        {
            using var factory = StuntFactory.UseAmbient(new DynamicStuntFactory());

            IMixedLookup mixed = Stunt.For<IMixedLookup>()
                .AddBehavior((call, next) => call.CreateValueReturn(true, 42))
                .ToObject();

            Assert.True(mixed.TryGet("key", out var value));
            Assert.Equal(42, value);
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
    }

    // No in parameter, so the dynamic proxy test only depends on the output fix.
    public interface IMixedLookup
    {
        bool TryGet(string key, out int value);
    }
}
