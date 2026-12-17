using System;
using Xunit;

namespace Stunts.UnitTests
{
    // The test project does not generate stunts for its own code: the live stunts here are dynamic,
    // and Scenarios/NullableArgumentReads.cs covers the same calls on compiled stunts.
    public class ArgumentBindingAndStrictGetTests
    {
        const string Secret = "PRIVATE";

        public interface ICache
        {
            bool TryGet(string key, out int value);

            void Update(ref int value);
        }

        public interface IGreeter
        {
            string Greet(string? name);
        }

        public interface ISecrets
        {
            void Store(string secret, int count);
        }

        [Fact]
        public void BoxedValueBindsToOutAndRef_Dynamic()
        {
            using var factory = StuntFactory.UseAmbient(new DynamicStuntFactory());
            object? boxed = 42;

            ICache cache = Stunt.For<ICache>()
                .AddBehavior(
                    (call, _) => call.MethodBase.Name == nameof(ICache.TryGet)
                        ? call.CreateValueReturn(true, boxed)
                        : call.CreateReturn(boxed),
                    call => !call.MethodBase.IsConstructor)
                .ToObject();

            Assert.True(cache.TryGet("k", out var value));
            Assert.Equal(42, value);

            var counter = 1;
            cache.Update(ref counter);
            Assert.Equal(42, counter);
        }

        [Fact]
        public void ObjectValuesBindToEveryParameter_Dynamic()
        {
            using var factory = StuntFactory.UseAmbient(new DynamicStuntFactory());
            object?[] values = { "k", 42 };

            ICache cache = Stunt.For<ICache>()
                .AddBehavior(
                    (call, _) => call.CreateValueReturn(true, values[0], values[1]),
                    call => !call.MethodBase.IsConstructor)
                .ToObject();

            Assert.True(cache.TryGet("other", out var value));
            Assert.Equal(42, value);
        }

        [Fact]
        public void IncompatibleRuntimeValueThrowsWithoutTheValue_Dynamic()
        {
            using var factory = StuntFactory.UseAmbient(new DynamicStuntFactory());
            object? bad = "nope";

            ICache cache = Stunt.For<ICache>()
                .AddBehavior(
                    (call, _) => call.MethodBase.Name == nameof(ICache.TryGet)
                        ? call.CreateValueReturn(true, bad)
                        : call.CreateReturn(bad),
                    call => !call.MethodBase.IsConstructor)
                .ToObject();

            var outException = Assert.Throws<ArgumentException>(() => cache.TryGet("k", out _));
            var counter = 1;
            var refException = Assert.Throws<ArgumentException>(() => cache.Update(ref counter));

            foreach (var exception in new[] { outException, refException })
            {
                Assert.Contains("'value'", exception.Message);
                Assert.Contains("string", exception.Message, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("int", exception.Message, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("nope", exception.Message);
            }
        }

        [Fact]
        public void GetThrowsForNullReferenceWhileGetNullableReturnsNull_Dynamic()
        {
            using var factory = StuntFactory.UseAmbient(new DynamicStuntFactory());
            Exception? byName = null;
            Exception? byIndex = null;
            string? nullable = "before";
            string? nullableByIndex = "before";

            IGreeter greeter = Stunt.For<IGreeter>()
                .AddBehavior(
                    (call, _) =>
                    {
                        byName = Record.Exception(() => call.Arguments.Get<string>("name"));
                        byIndex = Record.Exception(() => call.Arguments.Get<string>(0));
                        nullable = call.Arguments.GetNullable<string>("name");
                        nullableByIndex = call.Arguments.GetNullable<string>(0);
                        return call.CreateValueReturn("ok");
                    },
                    call => !call.MethodBase.IsConstructor)
                .ToObject();

            Assert.Equal("ok", greeter.Greet(null));

            Assert.Equal("name", Assert.IsType<ArgumentNullException>(byName).ParamName);
            Assert.Equal("name", Assert.IsType<ArgumentNullException>(byIndex).ParamName);
            Assert.Null(nullable);
            Assert.Null(nullableByIndex);
        }

        [Fact]
        public void GetOnTypedNullArgumentThrows()
        {
            var parameter = typeof(IGreeter).GetMethod(nameof(IGreeter.Greet))!.GetParameters()[0];
            var arguments = new ArgumentCollection(Argument.Create<string?>(parameter, null));

            Assert.Equal("name", Assert.Throws<ArgumentNullException>(() => arguments.Get<string>("name")).ParamName);
            Assert.Null(arguments.GetNullable<string>("name"));
        }

        [Fact]
        public void ValueNotCompatibleNeverIncludesTheValue()
        {
            var method = typeof(ISecrets).GetMethod(nameof(ISecrets.Store))!;
            var count = method.GetParameters()[1];

            IMethodInvocation Call() => MethodInvocation.Create(new object(), method, Secret, 7);

            var exceptions = new Exception[]
            {
                Assert.Throws<ArgumentException>(() => Call().Arguments.Get<int>("secret")),
                Assert.Throws<ArgumentException>(() => Call().Arguments.Get<int>(0)),
                Assert.Throws<ArgumentException>(() => Call().Arguments.GetNullable<int>("secret")),
                Assert.Throws<ArgumentException>(() => Call().Arguments.GetNullable<int>(0)),
                Assert.Throws<ArgumentException>(() => Call().Arguments.Set("count", Secret)),
                Assert.Throws<ArgumentException>(() => Call().Arguments.Set(1, Secret)),
                Assert.Throws<ArgumentException>(() => Call().Arguments.SetValue("count", Secret)),
                Assert.Throws<ArgumentException>(() => Call().Arguments.SetValue(1, Secret)),
                Assert.Throws<ArgumentException>(() => new ObjectArgument(count, Secret)),
                Assert.Throws<ArgumentException>(() => Argument.Create(count, 7).WithRawValue(Secret)),
                Assert.Throws<ArgumentException>(() => new ObjectArgument(count, 7).WithRawValue(Secret)),
            };

            foreach (var exception in exceptions)
            {
                Assert.DoesNotContain(Secret, exception.Message);
                Assert.Contains("string", exception.Message, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("int", exception.Message, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
