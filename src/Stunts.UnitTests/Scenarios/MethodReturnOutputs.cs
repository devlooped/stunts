using System.Linq;
using Xunit;

namespace Stunts.Scenarios.Outputs
{
    public struct BigValue
    {
        public long A;
        public long B;
    }

    public interface ISample
    {
        bool Try(in int input, out int output);
        int Mixed(int value, in int input, ref int byRef, out int output);
        int MixedStruct(in BigValue input, ref int byRef, in int second, out int output);
    }

    /// <summary>
    /// A return lists only the writable <c>ref</c> and <c>out</c> parameters as outputs, never <c>in</c>.
    /// </summary>
    public class Test : IRunnable
    {
        public void Run()
        {
            PropagatesRefAndOutExcludingIn();
            RecordsOutputsWithoutIn();
            StructInAndRefOut();
        }

        static string[] Names(IMethodReturn result)
            => result.Outputs.Select(o => o.Parameter.Name!).ToArray();

        public void PropagatesRefAndOutExcludingIn()
        {
            var stunt = Stunt.For<ISample>();
            ISample sample = stunt.ToObject();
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

        public void RecordsOutputsWithoutIn()
        {
            var stunt = Stunt.For<ISample>();
            ISample sample = stunt.ToObject();
            var recorder = new RecordingBehavior();

            stunt.AddBehavior(recorder);
            stunt.AddBehavior(new ExecuteHandler((m, n) => m.CreateValueReturn(true, 99)));

            var succeeded = sample.Try(5, out var output);

            Assert.True(succeeded);
            Assert.Equal(99, output);
            Assert.Equal(new[] { "output" }, Names(recorder.Invocations[0].Return));
        }

        public void StructInAndRefOut()
        {
            var stunt = Stunt.For<ISample>();
            ISample sample = stunt.ToObject();

            stunt.AddBehavior(new ExecuteHandler((m, n) => m.CreateValueReturn(1, 11, 22)));

            var byRef = 0;
            var big = new BigValue { A = 1, B = 2 };
            sample.MixedStruct(in big, ref byRef, 3, out var output);

            Assert.Equal(11, byRef);
            Assert.Equal(22, output);
            Assert.Equal(1, big.A);
        }
    }
}
