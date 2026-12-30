#pragma warning disable CS0436
using System;
using Xunit;

namespace Stunts.Scenarios.ChangedArguments
{
    public class Greeter
    {
        public virtual string Greet(string name) => $"Hello, {name}";

        public virtual int? Twice(int? value) => value * 2;

        public virtual T Echo<T>(T value) => value;

        public virtual string Describe(dynamic value) => value.ToString();

        public virtual bool TryParse(string text, out int value) => int.TryParse(text, out value);

        public virtual int Sum(Span<int> data, int offset)
        {
            var total = offset;
            foreach (var item in data)
                total += item;
            return total;
        }

        string text = "";

        public virtual ReadOnlySpan<char> Text { get => text; set => text = value.ToString(); }

        public virtual event EventHandler? Changed;

        public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
    }

    public unsafe class Reader
    {
        public virtual int Read(int* value) => *value;

        public virtual int* Current { get; set; }
    }

    public interface IGreeter
    {
        string Greet(string name) => "Hi " + name;
    }

    public interface ICalculator
    {
        int Add(int x, int y);
    }

    public class Calculator : ICalculator
    {
        public int Add(int x, int y) => x + y;
    }

    /// <summary>
    /// A behavior that changes the arguments before it calls next changes what the base
    /// implementation, the default interface implementation or the target receives.
    /// </summary>
    public unsafe class Test : IRunnable
    {
        public void Run()
        {
            ClassMethodReceivesChangedArgument();
            NullableValueTypeArgument();
            GenericArgument();
            DynamicArgument();
            ArgumentNextToAnOutParameter();
            ArgumentNextToARefStruct();
            ReplacedRefStructHolder();
            ReplacedPointerHolder();
            ReplacedRefStructHolderInSetter();
            ReplacedPointerHolderInSetter();
            EventHandlerArgument();
            DefaultInterfaceImplementation();
            ForwardedToTarget();
        }

        static Greeter Rewrite(string method, int index, object? value)
            => Stunt.For<Greeter>()
                .AddBehavior((call, next) => { call.Arguments.SetValue(index, value); return next(call); },
                    appliesTo: call => call.MethodBase.Name == method)
                .ToObject();

        static void ClassMethodReceivesChangedArgument()
            => Assert.Equal("Hello, Stunts", Rewrite(nameof(Greeter.Greet), 0, "Stunts").Greet("world"));

        static void NullableValueTypeArgument()
        {
            Assert.Equal(10, Rewrite(nameof(Greeter.Twice), 0, 5).Twice(1));
            Assert.Null(Rewrite(nameof(Greeter.Twice), 0, null).Twice(1));
        }

        static void GenericArgument()
            => Assert.Equal("changed", Rewrite(nameof(Greeter.Echo), 0, "changed").Echo("original"));

        static void DynamicArgument()
            => Assert.Equal("42", Rewrite(nameof(Greeter.Describe), 0, 42).Describe("original"));

        static void ArgumentNextToAnOutParameter()
        {
            Assert.True(Rewrite(nameof(Greeter.TryParse), 0, "42").TryParse("nope", out var value));
            Assert.Equal(42, value);
        }

        static void ArgumentNextToARefStruct()
            => Assert.Equal(13, Rewrite(nameof(Greeter.Sum), 1, 10).Sum(new[] { 1, 2 }, 0));

        static void ReplacedRefStructHolder()
        {
            Greeter greeter = Stunt.For<Greeter>()
                .AddBehavior((call, next) =>
                {
                    var data = new Span<int>(new[] { 5, 6 });
                    call.Arguments.SetValue("data", new SpanRef<int>(ref data));
                    return next(call);
                }, appliesTo: call => call.MethodBase.Name == nameof(Greeter.Sum))
                .ToObject();

            Assert.Equal(11, greeter.Sum(new[] { 1, 2 }, 0));
        }

        static void ReplacedPointerHolder()
        {
            Reader reader = Stunt.For<Reader>()
                .AddBehavior((call, next) =>
                {
                    var other = 9;
                    call.Arguments.SetValue("value", new PointerRef(&other));
                    return next(call);
                }, appliesTo: call => call.MethodBase.Name == nameof(Reader.Read))
                .ToObject();

            var value = 4;
            Assert.Equal(9, reader.Read(&value));
        }

        static void ReplacedRefStructHolderInSetter()
        {
            Greeter greeter = Stunt.For<Greeter>()
                .AddBehavior((call, next) =>
                {
                    var other = "other".AsSpan();
                    call.Arguments.SetValue("value", new ReadOnlySpanRef<char>(ref other));
                    return next(call);
                }, appliesTo: call => call.MethodBase.Name == "set_" + nameof(Greeter.Text))
                .ToObject();

            greeter.Text = "original";
            Assert.Equal("other", greeter.Text.ToString());
        }

        static void ReplacedPointerHolderInSetter()
        {
            int* values = stackalloc int[] { 4, 9 };
            var other = (nint)(values + 1);
            Reader reader = Stunt.For<Reader>()
                .AddBehavior((call, next) =>
                {
                    call.Arguments.SetValue("value", new PointerRef((void*)other));
                    return next(call);
                }, appliesTo: call => call.MethodBase.Name == "set_" + nameof(Reader.Current))
                .ToObject();

            reader.Current = values;
            Assert.Equal(9, *reader.Current);
        }

        static void EventHandlerArgument()
        {
            var raised = "";
            EventHandler replacement = (sender, args) => raised += "replacement";
            Greeter greeter = Rewrite("add_" + nameof(Greeter.Changed), 0, replacement);

            greeter.Changed += (sender, args) => raised += "original";
            greeter.RaiseChanged();

            Assert.Equal("replacement", raised);
        }

        static void DefaultInterfaceImplementation()
        {
            IGreeter greeter = Stunt.For<IGreeter>()
                .AddBehavior((call, next) => { call.Arguments.SetValue(0, "Stunts"); return next(call); },
                    appliesTo: call => call.MethodBase.Name == nameof(IGreeter.Greet))
                .ToObject();

            Assert.Equal("Hi Stunts", greeter.Greet("world"));
        }

        static void ForwardedToTarget()
        {
            ICalculator calculator = Stunt.For<ICalculator>()
                .AddBehavior((call, next) => { call.Arguments.SetValue("y", 10); return next(call); },
                    appliesTo: call => call.MethodBase.Name == nameof(ICalculator.Add))
                .AddBehavior(new TargetBehavior(new Calculator()))
                .ToObject();

            Assert.Equal(11, calculator.Add(1, 2));
        }
    }
}
