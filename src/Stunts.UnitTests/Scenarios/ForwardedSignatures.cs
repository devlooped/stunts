#pragma warning disable IDE0079
#pragma warning disable CS0436
using System;
using Xunit;

namespace Stunts.Scenarios.ForwardedSignatures
{
    public interface IDynamicBag
    {
        dynamic ViewBag { get; }

        dynamic Read(string name);
    }

    public class Bag : IDynamicBag
    {
        public dynamic ViewBag { get; set; }

        public dynamic Read(string name) => ViewBag + name;
    }

    public interface ISpanIndexer
    {
        object this[ReadOnlySpan<int> indexes] { get; set; }

        object this[ReadOnlySpan<char> indexes] { get; }
    }

    public ref struct Token
    {
        public int Value;
        public Token(int value) => Value = value;
    }

    public unsafe interface IHeldSignatures
    {
        int Scale(in int factor);
        void Read(in int factor, out int doubled);
        int Sum(Span<int> data);
        Span<int> Slice(Span<int> data, int start);
        bool TryConsume(ref Token token, out int value);
        Span<int> Values { get; set; }
        int* Advance(int* value, ref int* cursor);
        int* Cursor { get; set; }
    }

    public unsafe class HeldTarget : IHeldSignatures
    {
        int[] values = new[] { 1, 2, 3 };
        int* cursor;

        public int Scale(in int factor) => factor * 3;

        public void Read(in int factor, out int doubled) => doubled = factor * 2;

        public int Sum(Span<int> data)
        {
            var total = 0;
            foreach (var item in data)
                total += item;
            return total;
        }

        public Span<int> Slice(Span<int> data, int start) => data[start..];

        public bool TryConsume(ref Token token, out int value)
        {
            value = token.Value * 10;
            token = new Token(token.Value + 1);
            return true;
        }

        public Span<int> Values
        {
            get => values;
            set => values = value.ToArray();
        }

        public int* Advance(int* value, ref int* cursor)
        {
            this.cursor = value + 1;
            cursor = this.cursor;
            return value + 2;
        }

        public int* Cursor
        {
            get => cursor;
            set => cursor = value;
        }
    }

    public class Test : IRunnable
    {
        public void Run()
        {
            ForwardsADynamicPropertyAndMethod();
            RefStructIndexerStillRuns();
            ForwardsHeldInterfaceSignatures();
        }

        static void ForwardsADynamicPropertyAndMethod()
        {
            var bag = new Bag { ViewBag = "hello" };
            IDynamicBag stunt = Stunt.Builder().Forward(bag).Build<IDynamicBag>();

            Assert.Equal("hello", (string)stunt.ViewBag);
            Assert.Equal("hello!", (string)stunt.Read("!"));
        }

        static void RefStructIndexerStillRuns()
        {
            ISpanIndexer stunt = Stunt.Of<ISpanIndexer>();

            Assert.Throws<NotImplementedException>(() => stunt[new ReadOnlySpan<int>(new[] { 1, 2 })]);
            Assert.Throws<NotImplementedException>(() => stunt[new ReadOnlySpan<int>(new[] { 1, 2 })] = new object());
            Assert.Throws<NotImplementedException>(() => stunt[new ReadOnlySpan<char>(new[] { 'a' })]);
        }

        static unsafe void ForwardsHeldInterfaceSignatures()
        {
            var target = new HeldTarget();
            IHeldSignatures stunt = Stunt.Builder().Forward(target).Build<IHeldSignatures>();

            var factor = 4;
            Assert.Equal(12, stunt.Scale(in factor));

            stunt.Read(in factor, out var doubled);
            Assert.Equal(8, doubled);

            Assert.Equal(9, stunt.Sum(new[] { 2, 3, 4 }));

            var slice = stunt.Slice(new[] { 4, 5, 6 }, 1);
            Assert.Equal(2, slice.Length);
            Assert.Equal(5, slice[0]);

            var token = new Token(3);
            Assert.True(stunt.TryConsume(ref token, out var consumed));
            Assert.Equal(30, consumed);
            Assert.Equal(4, token.Value);

            Assert.Equal(3, stunt.Values.Length);
            stunt.Values = new[] { 8, 9 };
            Assert.Equal(2, target.Values.Length);
            Assert.Equal(8, stunt.Values[0]);

            int* numbers = stackalloc int[] { 10, 20, 30 };
            int* cursor = null;
            var advanced = stunt.Advance(numbers, ref cursor);
            Assert.Equal(20, *cursor);
            Assert.Equal(30, *advanced);

            stunt.Cursor = numbers + 2;
            Assert.Equal(30, *stunt.Cursor);
            Assert.Equal(30, *target.Cursor);

            IHeldSignatures unhandled = Stunt.Of<IHeldSignatures>();
            Assert.Throws<NotImplementedException>(() => unhandled.Scale(in factor));
            Assert.Throws<NotImplementedException>(() => unhandled.Sum(new[] { 1 }));
            Assert.Throws<NotImplementedException>(() => { _ = unhandled.Values; });
            Assert.Throws<NotImplementedException>(() => unhandled.Values = new[] { 1 });
            Assert.Throws<NotImplementedException>(() => unhandled.Advance(numbers, ref cursor));
            Assert.Throws<NotImplementedException>(() => { _ = unhandled.Cursor; });
            Assert.Throws<NotImplementedException>(() => unhandled.Cursor = numbers);
        }
    }
}
