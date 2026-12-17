#pragma warning disable CS0436
using System;
using Xunit;

namespace Stunts.Scenarios.NullableArgumentReads
{
#nullable disable
    public interface ILegacy
    {
        string Echo(string value);

        bool TryCopy(string value, out string copy);

        void Swap(ref string value);

        string this[string key] { get; set; }

        string Name { get; set; }

        event EventHandler Changed;
    }

    public class Legacy : ILegacy
    {
        public string Last;

        public virtual string Echo(string value) => value ?? "null";

        public virtual bool TryCopy(string value, out string copy)
        {
            copy = value;
            return value != null;
        }

        public virtual void Swap(ref string value) => value = value == null ? "was null" : null;

        public virtual string this[string key]
        {
            get => key ?? "null key";
            set => Last = (key ?? "null key") + "=" + (value ?? "null");
        }

        public virtual string Name { get; set; } = "initial";

        public virtual event EventHandler Changed;

        public bool HasHandlers => Changed != null;
    }

    public interface IDescriber
    {
        string Describe(string value) => value ?? "null";
    }

    public delegate string Transform(string value);
#nullable restore

    public delegate bool TryCopyHandler(string? value, out string? copy);

    public interface ICache
    {
        bool TryGet(string key, out int value);

        void Update(ref int value);
    }

    public interface IGreeter
    {
        string Greet(string? name);
    }

    /// <summary>
    /// A null the caller passes reaches the base implementation, the default interface
    /// implementation, the target and the delegate implementation through the pipeline, and
    /// comes back from ref and out outputs, while Get of a reference type rejects it.
    /// </summary>
    public class Test : IRunnable
    {
        public void Run()
        {
            BaseVirtualCalls();
            BaseVirtualCallsThroughFallback();
            InvokeReturn();
            ForwardedToTarget();
            DefaultInterfaceImplementation();
            DelegateWithNullableOut();
            DelegateWithObliviousInput();
            StrictGet();
            StrictGetOnInterface();
            BoxedOutputs();
            ObjectValuesForEveryParameter();
            IncompatibleOutputs();
        }

        static ExecuteHandler Proceed => (call, next) => next(call);

        static bool NotConstructor(IMethodInvocation call) => !call.MethodBase.IsConstructor;

        static void Exercise(ILegacy legacy, Func<string?> last)
        {
            Assert.Equal("null", legacy.Echo(null!));

            Assert.False(legacy.TryCopy(null!, out var copy));
            Assert.Null(copy);

            string value = null!;
            legacy.Swap(ref value);
            Assert.Equal("was null", value);
            legacy.Swap(ref value);
            Assert.Null(value);

            Assert.Equal("null key", legacy[null!]);
            legacy[null!] = null!;
            Assert.Equal("null key=null", last());

            legacy.Name = null!;
            Assert.Null(legacy.Name);

            legacy.Changed += null;
            legacy.Changed -= null;
        }

        // Direct emitter.
        static void BaseVirtualCalls()
        {
            Legacy legacy = Stunt.For<Legacy>().AddBehavior(Proceed, NotConstructor).ToObject();
            Exercise(legacy, () => legacy.Last);
            Assert.False(legacy.HasHandlers);
        }

        // A base class that implements an added interface falls back to MemberScaffold and CSharpRewrite.
        static void BaseVirtualCallsThroughFallback()
        {
            Legacy legacy = Stunt.For<Legacy, ILegacy>().AddBehavior(Proceed, NotConstructor).ToObject();
            Exercise(legacy, () => legacy.Last);
            Assert.False(legacy.HasHandlers);
        }

        static void InvokeReturn()
        {
            Legacy legacy = Stunt.For<Legacy>()
                .AddBehavior((call, next) => call.CreateInvokeReturn(), NotConstructor)
                .ToObject();
            Exercise(legacy, () => legacy.Last);

            Legacy fallback = Stunt.For<Legacy, ILegacy>()
                .AddBehavior((call, next) => call.CreateInvokeReturn(), NotConstructor)
                .ToObject();
            Exercise(fallback, () => fallback.Last);
        }

        static void ForwardedToTarget()
        {
            var target = new Legacy();
            ILegacy legacy = Stunt.For<ILegacy>()
                .AddBehavior(Proceed, NotConstructor)
                .AddBehavior(new TargetBehavior(target))
                .ToObject();
            Exercise(legacy, () => target.Last);
        }

        static void DefaultInterfaceImplementation()
        {
            IDescriber describer = Stunt.For<IDescriber>().AddBehavior(Proceed, NotConstructor).ToObject();
            Assert.Equal("null", describer.Describe(null!));
        }

        static void DelegateWithNullableOut()
        {
            TryCopyHandler copy = Stunt.For<TryCopyHandler>((string? value, out string? copied) =>
                {
                    copied = value;
                    return value != null;
                })
                .AddBehavior(Proceed, NotConstructor)
                .ToObject();

            Assert.False(copy(null, out var copied));
            Assert.Null(copied);
            Assert.True(copy("x", out copied));
            Assert.Equal("x", copied);

            TryCopyHandler typedNull = Stunt.For<TryCopyHandler>()
                .AddBehavior((call, next) => call.CreateValueReturn(true, default(string?)), NotConstructor)
                .ToObject();

            Assert.True(typedNull("x", out copied));
            Assert.Null(copied);
        }

        static void DelegateWithObliviousInput()
        {
            Transform transform = Stunt.For<Transform>(value => value ?? "null")
                .AddBehavior(Proceed, NotConstructor)
                .ToObject();

            Assert.Equal("null", transform(null!));
        }

        static void StrictGet()
        {
            Exception? strict = null;
            string? lenient = "before";
            Legacy legacy = Stunt.For<Legacy>()
                .AddBehavior((call, next) =>
                {
                    strict = Record.Exception(() => call.Arguments.Get<string>("value"));
                    lenient = call.Arguments.GetNullable<string>("value");
                    return next(call);
                }, call => call.MethodBase.Name == nameof(Legacy.Echo))
                .ToObject();

            Assert.Equal("null", legacy.Echo(null!));
            Assert.Equal("value", Assert.IsType<ArgumentNullException>(strict).ParamName);
            Assert.Null(lenient);
        }

        static void StrictGetOnInterface()
        {
            Exception? byName = null;
            Exception? byIndex = null;
            string? lenient = "before";
            IGreeter greeter = Stunt.For<IGreeter>()
                .AddBehavior((call, next) =>
                {
                    byName = Record.Exception(() => call.Arguments.Get<string>("name"));
                    byIndex = Record.Exception(() => call.Arguments.Get<string>(0));
                    lenient = call.Arguments.GetNullable<string>("name");
                    return call.CreateValueReturn("ok");
                }, NotConstructor)
                .ToObject();

            Assert.Equal("ok", greeter.Greet(null));
            Assert.Equal("name", Assert.IsType<ArgumentNullException>(byName).ParamName);
            Assert.Equal("name", Assert.IsType<ArgumentNullException>(byIndex).ParamName);
            Assert.Null(lenient);
        }

        static ICache Returning(object? output)
            => Stunt.For<ICache>()
                .AddBehavior(
                    (call, next) => call.MethodBase.Name == nameof(ICache.TryGet)
                        ? call.CreateValueReturn(true, output)
                        : call.CreateReturn(output),
                    NotConstructor)
                .ToObject();

        static void BoxedOutputs()
        {
            var cache = Returning(42);

            Assert.True(cache.TryGet("k", out var value));
            Assert.Equal(42, value);

            var counter = 1;
            cache.Update(ref counter);
            Assert.Equal(42, counter);
        }

        static void ObjectValuesForEveryParameter()
        {
            object?[] values = { "k", 42 };
            ICache cache = Stunt.For<ICache>()
                .AddBehavior((call, next) => call.CreateValueReturn(true, values[0], values[1]), NotConstructor)
                .ToObject();

            Assert.True(cache.TryGet("other", out var value));
            Assert.Equal(42, value);
        }

        static void IncompatibleOutputs()
        {
            var cache = Returning("nope");
            var counter = 1;

            foreach (var exception in new[]
            {
                Assert.Throws<ArgumentException>(() => cache.TryGet("k", out _)),
                Assert.Throws<ArgumentException>(() => cache.Update(ref counter)),
            })
            {
                Assert.Contains("'value'", exception.Message);
                Assert.DoesNotContain("nope", exception.Message);
            }
        }
    }
}
