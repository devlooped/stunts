#pragma warning disable CS0436
using System;
using System.Buffers;
using System.Reflection;
using Xunit;

namespace Stunts.Scenarios.SignatureRefs
{
    public class Counter
    {
        int value = 7;

        public virtual ref readonly int Current() => ref value;

        public virtual void Add(ref readonly int amount) => value += amount;
    }

    public class Buffer
    {
        public virtual int Sum(Span<int> data)
        {
            var total = 0;
            foreach (var item in data)
                total += item;
            return total;
        }

        public virtual Span<int> First(Span<int> data) => data[..1];

        public virtual bool TrySum(ReadOnlySpan<int> data, out int sum)
        {
            sum = 0;
            foreach (var value in data)
                sum += value;
            return true;
        }

        public virtual ReadOnlySpan<int> Values => new[] { 1, 2 };
    }

    public ref struct Token
    {
        public int Value;
        public Token(int value) => Value = value;
    }

    public class Parser
    {
        public virtual int Read(Token token) => token.Value;
    }

    public unsafe class Reader
    {
        public virtual int Read(int* value) => *value;

        public virtual int ReadAndAdvance(ref int* value)
        {
            var result = *value;
            value++;
            return result;
        }

        public virtual void Reset(out int* value) => value = null;
    }

    public delegate int Sum(Span<int> data);

    public delegate Span<int> Slice(Span<int> data, int start);

    public delegate bool TryRead(ReadOnlySpan<int> data, ref Token token, out int value);

    public unsafe delegate int* Advance(int* value, ref int* cursor);

    public delegate ref int At(Span<int> data, int index);

    public unsafe class Test : IRunnable
    {
        public void Run()
        {
            RefReadonlyKeepsTheModifierAndTheValue();
            SpanIsVisibleToTheBehavior();
            SpanReturnProceedsThroughStructRef();
            CustomRefStructRoundTrips();
            PointerIsVisibleToTheBehavior();
            SpanAndOutArgumentsRoundTrip();
            RefStructPropertyReturnsThroughHolder();
            PointerOutputsRoundTrip();
            DelegateSpanIsVisibleToTheBehavior();
            DelegateWithoutImplementationLeavesTheSpanToTheBehavior();
            DelegateSpanReturnProceedsThroughStructRef();
            DelegateRefStructByReferenceRoundTrips();
            DelegatePointersRoundTrip();
            DelegateRefReturnWithASpanArgumentForwards();
            DelegateSpanForwardsThroughTargetBehavior();
            FrameworkDelegatesClosedOverASpanForward();
        }

        static void RefReadonlyKeepsTheModifierAndTheValue()
        {
            var stunt = Stunt.Of<Counter>();
            Counter counter = stunt;

            ref readonly var current = ref counter.Current();
            Assert.Equal(7, current);

            var amount = 3;
            counter.Add(in amount);
            Assert.Equal(10, current);
            Assert.Equal(10, counter.Current());

            var type = counter.GetType();
            Assert.Equal(
                typeof(Counter).GetMethod(nameof(Counter.Current))!.ReturnParameter.GetRequiredCustomModifiers(),
                type.GetMethod(nameof(Counter.Current))!.ReturnParameter.GetRequiredCustomModifiers());
            Assert.Equal(
                typeof(Counter).GetMethod(nameof(Counter.Add))!.GetParameters()[0].GetRequiredCustomModifiers(),
                type.GetMethod(nameof(Counter.Add))!.GetParameters()[0].GetRequiredCustomModifiers());
        }

        static void SpanIsVisibleToTheBehavior()
        {
            var stunt = Stunt.For<Buffer>();
            stunt.AddBehavior((invocation, next) =>
            {
                var span = (SpanRef<int>)invocation.Arguments.GetValue("data")!;
                span.Value[0] = 10;
                return next(invocation);
            }, invocation => !invocation.MethodBase.IsConstructor);

            Buffer buffer = stunt.ToObject();

            Assert.Equal(15, buffer.Sum(new[] { 1, 2, 3 }));
        }

        static void SpanReturnProceedsThroughStructRef()
        {
            var stunt = Stunt.For<Buffer>();
            stunt.AddBehavior((invocation, next) => next(invocation));

            Buffer buffer = stunt.ToObject();

            var data = new[] { 4, 5 };
            Assert.Equal(4, buffer.First(data)[0]);
        }

        static void CustomRefStructRoundTrips()
        {
            var stunt = Stunt.For<Parser>();
            stunt.AddBehavior((invocation, next) =>
            {
                var token = (StructRef<Token>)invocation.Arguments.GetValue("token")!;
                Assert.Equal(1, token.Value.Value);
                token.Value = new Token(4);
                return next(invocation);
            }, invocation => !invocation.MethodBase.IsConstructor);

            Parser parser = stunt.ToObject();

            Assert.Equal(4, parser.Read(new Token(1)));
        }

        static void PointerIsVisibleToTheBehavior()
        {
            var stunt = Stunt.For<Reader>();
            stunt.AddBehavior((invocation, next) =>
            {
                var pointer = (PointerRef)invocation.Arguments.GetValue("value")!;
                unsafe
                {
                    *(int*)pointer.Value = 9;
                }

                return next(invocation);
            }, invocation => !invocation.MethodBase.IsConstructor);

            var value = 4;
            Reader reader = stunt.ToObject();
            unsafe
            {
                Assert.Equal(9, reader.Read(&value));
            }

            Assert.Equal(9, value);
        }

        static void SpanAndOutArgumentsRoundTrip()
        {
            var stunt = Stunt.For<Buffer>();
            Buffer buffer = stunt.ToObject();
            Assert.True(buffer.TrySum(new[] { 2, 3 }, out var sum));
            Assert.Equal(5, sum);

            stunt.AddBehavior((invocation, next) => invocation.CreateValueReturn(false,
                invocation.Arguments.SetValue("sum", 42)), invocation => invocation.MethodBase.Name == nameof(Buffer.TrySum));
            Assert.False(buffer.TrySum(new[] { 1 }, out sum));
            Assert.Equal(42, sum);
        }

        static void RefStructPropertyReturnsThroughHolder()
        {
            Buffer buffer = Stunt.Of<Buffer>();
            Assert.Equal(2, buffer.Values.Length);
            Assert.Equal(1, buffer.Values[0]);
        }

        static void PointerOutputsRoundTrip()
        {
            int* values = stackalloc int[] { 3, 5 };
            var current = values;
            var stunt = Stunt.For<Reader>();
            Reader reader = stunt.ToObject();
            Assert.Equal(3, reader.ReadAndAdvance(ref current));
            Assert.Equal(5, *current);
            reader.Reset(out current);
            Assert.Equal((nint)0, (nint)current);

            var address = (nint)values;
            stunt.AddBehavior((invocation, next) => invocation.CreateValueReturn(null,
                invocation.Arguments.SetValue("value", new PointerRef((void*)address))),
                invocation => invocation.MethodBase.Name == nameof(Reader.Reset));
            reader.Reset(out current);
            Assert.Equal(address, (nint)current);
        }

        static void DelegateSpanIsVisibleToTheBehavior()
        {
            Sum implementation = data =>
            {
                var total = 0;
                foreach (var item in data)
                    total += item;
                return total;
            };
            Sum sum = Stunt.For<Sum>(implementation).AddBehavior((invocation, next) =>
            {
                var span = (SpanRef<int>)invocation.Arguments.GetValue("data")!;
                span.Value[0] = 10;
                return next(invocation);
            }).ToObject();

            Assert.Equal(15, sum(new[] { 1, 2, 3 }));
        }

        static void DelegateWithoutImplementationLeavesTheSpanToTheBehavior()
        {
            Sum sum = Stunt.For<Sum>().AddBehavior((invocation, next) =>
                invocation.CreateValueReturn(invocation.Arguments.Get<SpanRef<int>>("data").Value.Length),
                invocation => !invocation.MethodBase.IsConstructor).ToObject();

            Assert.Equal(3, sum(new[] { 1, 2, 3 }));

            Sum unhandled = Stunt.Of<Sum>();
            Assert.Throws<NotImplementedException>(() => unhandled(new[] { 1 }));
        }

        static void DelegateSpanReturnProceedsThroughStructRef()
        {
            Slice implementation = (data, start) => data[start..];
            Slice slice = Stunt.For<Slice>(implementation).AddBehavior((invocation, next) =>
            {
                invocation.Arguments.SetValue("start", 2);
                return next(invocation);
            }).ToObject();

            var values = new[] { 4, 5, 6 };
            var rest = slice(values, 1);

            Assert.Equal(1, rest.Length);
            Assert.Equal(6, rest[0]);
        }

        static void DelegateRefStructByReferenceRoundTrips()
        {
            TryRead implementation = (ReadOnlySpan<int> data, ref Token token, out int value) =>
            {
                value = data[token.Value];
                token = new Token(token.Value + 1);
                return true;
            };
            TryRead read = Stunt.Of<TryRead>(implementation);

            var token = new Token(1);
            Assert.True(read(new[] { 7, 8, 9 }, ref token, out var value));
            Assert.Equal(8, value);
            Assert.Equal(2, token.Value);

            TryRead handled = Stunt.For<TryRead>().AddBehavior((invocation, next) =>
            {
                invocation.Arguments.Get<StructRef<Token>>("token").Value = new Token(5);
                return invocation.CreateValueReturn(false, invocation.Arguments.SetValue("value", 42));
            }, invocation => !invocation.MethodBase.IsConstructor).ToObject();

            Assert.False(handled(new[] { 7 }, ref token, out value));
            Assert.Equal(42, value);
            Assert.Equal(5, token.Value);
        }

        static void DelegatePointersRoundTrip()
        {
            int* values = stackalloc int[] { 3, 5, 8 };
            Advance implementation = (int* value, ref int* cursor) =>
            {
                cursor = value + 1;
                return value + 2;
            };
            Advance advance = Stunt.For<Advance>(implementation).AddBehavior((invocation, next) =>
            {
                var pointer = (PointerRef)invocation.Arguments.GetValue("value")!;
                *(int*)pointer.Value = 4;
                return next(invocation);
            }).ToObject();

            int* cursor = null;
            var last = advance(values, ref cursor);

            Assert.Equal(4, values[0]);
            Assert.Equal(5, *cursor);
            Assert.Equal(8, *last);
        }

        static void DelegateRefReturnWithASpanArgumentForwards()
        {
            var values = new[] { 4, 5, 6 };
            var called = false;
            At implementation = (data, index) =>
            {
                called = true;
                return ref data[index];
            };

            At native = Stunt.Of<At>(implementation);
            ref int value = ref native(values, 1);

            Assert.True(called);
            Assert.Equal(5, value);
            value = 50;
            Assert.Equal(50, values[1]);
            values[1] = 51;
            Assert.Equal(51, value);

            called = false;
            At intercepted = Stunt.For<At>(implementation).AddBehavior((invocation, next) =>
            {
                invocation.Arguments.SetValue("index", 2);
                return next(invocation);
            }).ToObject();

            Assert.Throws<NotSupportedException>(() =>
            {
                _ = intercepted(values, 1);
            });
            Assert.False(called);
        }

        static void DelegateSpanForwardsThroughTargetBehavior()
        {
            var implCalled = false;
            Sum unusedSum = _ =>
            {
                implCalled = true;
                return -1;
            };
            Sum targetSum = data =>
            {
                var total = 0;
                foreach (var item in data)
                    total += item;
                return total;
            };

            foreach (var withBody in new[] { true, false })
            {
                SpanRef<int>? holder = null;
                bool? hasImpl = null;
                var sumRef = withBody ? Stunt.For<Sum>(unusedSum) : Stunt.For<Sum>();
                Sum sum = sumRef
                    .AddBehavior((invocation, next) =>
                    {
                        hasImpl = invocation.HasImplementation;
                        holder = (SpanRef<int>)invocation.Arguments.GetValue("data")!;
                        holder.Value[0] = 10;
                        return next(invocation);
                    }, invocation => !invocation.MethodBase.IsConstructor)
                    .AddBehavior(new TargetBehavior(targetSum))
                    .ToObject();

                Assert.Equal(15, sum(new[] { 1, 2, 3 }));
                Assert.Equal(withBody, hasImpl);
                Assert.Throws<InvalidOperationException>(() =>
                {
                    _ = holder!.Value.Length;
                });
            }

            Slice unusedSlice = (_, _) =>
            {
                implCalled = true;
                return Span<int>.Empty;
            };
            Slice targetSlice = (data, start) => data[start..];

            foreach (var withBody in new[] { true, false })
            {
                SpanRef<int>? argHolder = null;
                SpanRef<int>? retHolder = null;
                var sliceRef = withBody ? Stunt.For<Slice>(unusedSlice) : Stunt.For<Slice>();
                Slice slice = sliceRef
                    .AddBehavior((invocation, next) =>
                    {
                        argHolder = (SpanRef<int>)invocation.Arguments.GetValue("data")!;
                        invocation.Arguments.SetValue("start", 2);
                        var ret = next(invocation);
                        retHolder = (SpanRef<int>)ret.ReturnValue!;
                        Assert.Equal(1, retHolder.Value.Length);
                        Assert.Equal(6, retHolder.Value[0]);
                        return ret;
                    }, invocation => !invocation.MethodBase.IsConstructor)
                    .AddBehavior(new TargetBehavior(targetSlice))
                    .ToObject();

                var rest = slice(new[] { 4, 5, 6 }, 1);
                Assert.Equal(1, rest.Length);
                Assert.Equal(6, rest[0]);
                Assert.Throws<InvalidOperationException>(() =>
                {
                    _ = argHolder!.Value.Length;
                });
                Assert.Throws<InvalidOperationException>(() =>
                {
                    _ = retHolder!.Value.Length;
                });
            }

            Assert.False(implCalled);
        }

        static void FrameworkDelegatesClosedOverASpanForward()
        {
            SpanAction<int, int> fill = Stunt.Of<SpanAction<int, int>>((span, value) => span.Fill(value));
            var filled = new int[2];
            fill(filled, 7);
            Assert.Equal(new[] { 7, 7 }, filled);

            Func<int[], Span<int>> implementation = array => array;
            Func<int[], Span<int>> wrap = Stunt.Of<Func<int[], Span<int>>>(implementation);
            Assert.Equal(2, wrap(filled).Length);
        }
    }
}
