#pragma warning disable CS0436
using Stunts;
using Xunit;

namespace Scenarios.OverrideObject
{
    public class BaseType { }

    /// <summary>
    /// Class stunts can intercept inherited System.Object virtual members and replace their results.
    /// </summary>
    public class Test : IRunnable
    {
        public void Run()
        {
            CheckObjectOverrides();
            using var factory = StuntFactory.UseAmbient(new DynamicStuntFactory());
            CheckObjectOverrides();
        }

        static void CheckObjectOverrides()
        {
            var stunt = Stunt.For<BaseType>();
            BaseType value = stunt.ToObject();
            var recorder = new RecordingBehavior();
            stunt.AddBehavior(recorder);

            value.GetHashCode();
            Assert.Single(recorder.Invocations);
            Assert.Equal(nameof(GetHashCode), recorder.Invocations[0].Invocation.MethodBase.Name);

            value.ToString();
            Assert.Equal(2, recorder.Invocations.Count);
            Assert.Equal(nameof(ToString), recorder.Invocations[1].Invocation.MethodBase.Name);

            value.Equals(new object());
            Assert.Equal(3, recorder.Invocations.Count);
            Assert.Equal(nameof(Equals), recorder.Invocations[2].Invocation.MethodBase.Name);

            stunt.AddBehavior((call, next) => call.MethodBase.Name switch
            {
                nameof(object.ToString) => call.CreateValueReturn("class stunt"),
                nameof(object.GetHashCode) => call.CreateValueReturn(42),
                nameof(object.Equals) => call.CreateValueReturn(true, call.Arguments),
                _ => next(call),
            });

            Assert.Equal("class stunt", value.ToString());
            Assert.Equal(42, value.GetHashCode());
            Assert.True(value.Equals(new object()));
        }
    }
}
