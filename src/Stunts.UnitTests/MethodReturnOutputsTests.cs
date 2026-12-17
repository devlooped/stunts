using System;
using System.Linq;
using System.Reflection;
using Xunit;

namespace Stunts.UnitTests
{
    public struct BigValue
    {
        public long A;
        public long B;
    }

    public interface IOutputsSample
    {
        bool Try(in int input, out int output);
        int InOnly(in int input);
        int StructIn(in BigValue input, int value);
        int Mixed(int value, in int input, ref int byRef, out int output);
        int MixedStruct(in BigValue input, ref int byRef, in int second, out int output);
    }

    public class MethodReturnOutputsTests
    {
        static MethodInfo Method(string name) => typeof(IOutputsSample).GetMethod(name)!;

        static string[] Names(IMethodReturn result)
            => result.Outputs.Select(o => o.Parameter.Name!).ToArray();

        [Fact]
        public void InPlusOut_OutputsContainsOnlyOut()
        {
            var invocation = MethodInvocation.Create(this, Method(nameof(IOutputsSample.Try)), 1, 0);

            var result = new MethodReturn(invocation, true, invocation.Arguments);

            Assert.Equal(new[] { "output" }, Names(result));
        }

        [Fact]
        public void InOnly_OutputsIsEmpty()
        {
            var invocation = MethodInvocation.Create(this, Method(nameof(IOutputsSample.InOnly)), 1);

            var result = new MethodReturn(invocation, 5, invocation.Arguments);

            Assert.Empty(result.Outputs);
        }

        [Fact]
        public void StructInAndByValue_OutputsIsEmpty()
        {
            var invocation = MethodInvocation.Create(this, Method(nameof(IOutputsSample.StructIn)), new BigValue(), 1);

            var result = new MethodReturn(invocation, 5, invocation.Arguments);

            Assert.Empty(result.Outputs);
        }

        [Fact]
        public void ByValueInRefOut_OutputsContainsRefAndOutInOrder()
        {
            var invocation = MethodInvocation.Create(this, Method(nameof(IOutputsSample.Mixed)), 1, 2, 3, 4);

            var result = new MethodReturn(invocation, 5, invocation.Arguments);

            Assert.Equal(new[] { "byRef", "output" }, Names(result));
            Assert.Equal(3, result.Outputs.GetValue(0));
            Assert.Equal(4, result.Outputs.GetValue(1));
        }

        [Fact]
        public void StructInRefInOut_OutputsContainsRefAndOutInOrder()
        {
            var invocation = MethodInvocation.Create(this, Method(nameof(IOutputsSample.MixedStruct)), new BigValue(), 1, 2, 3);

            var result = new MethodReturn(invocation, 5, invocation.Arguments);

            Assert.Equal(new[] { "byRef", "output" }, Names(result));
        }

        [Fact]
        public void CreateValueReturn_WithOutputsOnly_ExcludesIn()
        {
            var invocation = MethodInvocation.Create(this, Method(nameof(IOutputsSample.Mixed)), 1, 2, 3, 4);

            var result = invocation.CreateValueReturn(5, 30, 40);

            Assert.Equal(new[] { "byRef", "output" }, Names(result));
            Assert.Equal(30, result.Outputs.GetValue(0));
            Assert.Equal(40, result.Outputs.GetValue(1));
        }

        [Fact]
        public void CreateValueReturn_WithAllArguments_ExcludesIn()
        {
            var invocation = MethodInvocation.Create(this, Method(nameof(IOutputsSample.Mixed)), 1, 2, 3, 4);

            var result = invocation.CreateValueReturn(5, 10, 20, 30, 40);

            Assert.Equal(new[] { "byRef", "output" }, Names(result));
            Assert.Equal(30, result.Outputs.GetValue(0));
            Assert.Equal(40, result.Outputs.GetValue(1));
        }

        [Fact]
        public void CreateReturn_ExcludesIn()
        {
            var invocation = MethodInvocation.Create(this, Method(nameof(IOutputsSample.Try)), 1, 0);

            var result = invocation.CreateReturn(9);

            Assert.Equal(new[] { "output" }, Names(result));
        }

        static StuntReference<IOutputsSample> CreateDynamic()
        {
            var factory = new DynamicStuntFactory();
            return new StuntReference<IOutputsSample>((IOutputsSample)factory.CreateStunt(
                Assembly.GetExecutingAssembly(), typeof(IOutputsSample), Array.Empty<Type>(), Array.Empty<object>()));
        }

        [Fact]
        public void DynamicStunt_PropagatesRefAndOutExcludingIn()
        {
            var stunt = CreateDynamic();
            IOutputsSample sample = stunt.ToObject();
            string[]? seen = null;

            stunt.AddBehavior(new ExecuteHandler((m, n) =>
            {
                var result = m.CreateValueReturn(7, 30, 40);
                seen = Names(result);
                return result;
            }));

            var byRef = 3;
            var returned = sample.Mixed(1, 2, ref byRef, out var output);

            Assert.Equal(7, returned);
            Assert.Equal(30, byRef);
            Assert.Equal(40, output);
            Assert.Equal(new[] { "byRef", "output" }, seen);
        }

        [Fact]
        public void DynamicStunt_RecordsOutputsWithoutIn()
        {
            var stunt = CreateDynamic();
            IOutputsSample sample = stunt.ToObject();
            var recorder = new RecordingBehavior();

            stunt.AddBehavior(recorder);
            stunt.AddBehavior(new ExecuteHandler((m, n) => m.CreateValueReturn(true, 99)));

            var succeeded = sample.Try(5, out var output);

            Assert.True(succeeded);
            Assert.Equal(99, output);
            Assert.Equal(new[] { "output" }, Names(recorder.Invocations[0].Return));
        }

        [Fact]
        public void DynamicStunt_CustomReturnWithInOutput_DoesNotWriteBackIn()
        {
            var stunt = CreateDynamic();
            IOutputsSample sample = stunt.ToObject();

            // A custom return that lists every argument, including the read-only in parameter.
            stunt.AddBehavior(new ExecuteHandler((m, n) => new MethodReturn(m, true, m.Arguments)));

            var succeeded = sample.Try(5, out var output);

            Assert.True(succeeded);
            Assert.Equal(0, output);
        }
    }
}
