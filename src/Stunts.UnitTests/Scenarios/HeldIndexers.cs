#pragma warning disable CS0436
using System;
using System.Collections.Generic;
using Xunit;

namespace Stunts.Scenarios.HeldIndexers
{
    public interface ILookup
    {
        int this[ReadOnlySpan<char> key] { get; set; }
    }

    public interface IDefaultLookup
    {
        int this[ReadOnlySpan<char> key] => key.Length;
    }

    public class Lookup : ILookup
    {
        public Dictionary<string, int> Values { get; } = new();

        public virtual int this[ReadOnlySpan<char> key]
        {
            get => Values[key.ToString()];
            set => Values[key.ToString()] = value;
        }
    }

    public class GetterOnly
    {
        public virtual int this[ReadOnlySpan<char> key] => key.Length;
    }

    public class SetterOnly
    {
        public string Last = "";

        public virtual int this[ReadOnlySpan<char> key] { set => Last = key.ToString() + value; }
    }

    public ref struct Token
    {
        public int Value;
        public Token(int value) => Value = value;
    }

    public class Mixed
    {
        public string Last = "";

        // Names that start with an underscore must not collide with the generated locals.
        public virtual string this[int _row, in Token token, string? __name]
        {
            get => $"{_row}{token.Value}{__name}";
            set => Last = $"{_row}{token.Value}{__name}{value}";
        }

        public virtual string this[in ReadOnlySpan<char> key, in int scale] => key.ToString() + scale;
    }

    public class Rows
    {
        public int[][] Values = { new[] { 1, 2 }, new[] { 3, 4 } };

        public virtual Span<int> this[int row]
        {
            get => Values[row];
            set => Values[row] = value.ToArray();
        }

        public virtual ref int this[ReadOnlySpan<char> row, int column] => ref Values[row.Length][column];
    }

    public class Initialized
    {
        public string Last = "";

        public virtual int this[ReadOnlySpan<char> key, int scale] { get => 0; init => Last = $"{key}{scale}{value}"; }
    }

    public unsafe class Pointers
    {
        public int* Last;

        public virtual int this[int* key] { get => *key; set => *key = value; }

        public virtual int* this[int offset] { get => Last + offset; set => Last = value + offset; }

        public virtual int* this[int* key, int offset] { get => Last; init => Last = value + offset + *key; }
    }

    public class Restricted
    {
        public string Last = "";

        public virtual int this[ReadOnlySpan<char> key] { get => key.Length; protected set => Last = key.ToString() + value; }

        public void Set(ReadOnlySpan<char> key, int value) => this[key] = value;
    }

    public class Test : IRunnable
    {
        public void Run()
        {
            RunsBaseWithoutBehaviors();
            BehaviorsSeeAndChangeTheKeyAndTheValue();
            BehaviorsReplaceTheHolderOfTheKey();
            HoldersAreInvalidated();
            SingleAccessors();
            MixesHeldAndOrdinaryIndexes();
            HeldValuesRoundTrip();
            RefReturnsRunNatively();
            InitAccessorsAssignBase();
            InitAccessorsReadAReplacedHolderOfTheKey();
            PointersRoundTrip();
            ForwardsToAnotherInstance();
            RunsDefaultImplementations();
            KeepsRestrictedAccessors();
        }

        static StuntReference<T> Next<T>(StuntReference<T> stunt) where T : class
            => stunt.AddBehavior((invocation, next) => next(invocation));

        static void RunsBaseWithoutBehaviors()
        {
            Lookup lookup = Stunt.Of<Lookup>();
            lookup["one"] = 1;

            Assert.Equal(1, lookup["one"]);
            Assert.Throws<KeyNotFoundException>(() => lookup["two"]);
        }

        static void BehaviorsSeeAndChangeTheKeyAndTheValue()
        {
            var calls = new List<string>();
            Lookup lookup = Stunt.For<Lookup>().AddBehavior((invocation, next) =>
            {
                var key = invocation.Arguments.Get<ReadOnlySpanRef<char>>("key");
                calls.Add($"{invocation.MethodBase.Name}({key.Value})");
                Assert.True(invocation.HasImplementation);
                key.Value = key.Value.Slice(1);
                if (invocation.MethodBase.Name == "set_Item")
                    invocation.Arguments.Set("value", invocation.Arguments.Get<int>("value") * 10);
                return next(invocation);
            }, AppliesTo.Properties.And(invocation => invocation.MethodBase.Name.EndsWith("_Item"))).ToObject();

            lookup["-one"] = 1;

            Assert.Equal(10, lookup.Values["one"]);
            Assert.Equal(10, lookup["-one"]);
            Assert.Equal(new[] { "set_Item(-one)", "get_Item(-one)" }, calls);
        }

        static void BehaviorsReplaceTheHolderOfTheKey()
        {
            GetterOnly stunt = Stunt.For<GetterOnly>().AddBehavior((invocation, next) =>
            {
                ReadOnlySpan<char> other = "longer";
                invocation.Arguments.SetValue("key", new ReadOnlySpanRef<char>(ref other));
                return next(invocation);
            }, AppliesTo.Properties).ToObject();

            Assert.Equal(6, stunt["key"]);
        }

        static void HoldersAreInvalidated()
        {
            var holders = new List<ReadOnlySpanRef<char>>();
            Lookup lookup = Stunt.For<Lookup>().AddBehavior((invocation, next) =>
            {
                holders.Add(invocation.Arguments.Get<ReadOnlySpanRef<char>>("key"));
                return next(invocation);
            }, invocation => invocation.MethodBase.Name.EndsWith("_Item")).ToObject();

            lookup["one"] = 1;
            _ = lookup["one"];
            Assert.Throws<KeyNotFoundException>(() => lookup["two"]);

            Assert.Equal(3, holders.Count);
            foreach (var holder in holders)
                Assert.Throws<InvalidOperationException>(() => { _ = holder.Value.Length; });
        }

        static void SingleAccessors()
        {
            GetterOnly getter = Next(Stunt.For<GetterOnly>()).ToObject();
            Assert.Equal(3, getter["one"]);

            SetterOnly setter = Next(Stunt.For<SetterOnly>()).ToObject();
            setter["one"] = 1;
            Assert.Equal("one1", setter.Last);
        }

        static void MixesHeldAndOrdinaryIndexes()
        {
            Mixed mixed = Next(Stunt.For<Mixed>()).ToObject();
            Assert.Equal("12a", mixed[1, new Token(2), "a"]);
            Assert.Equal("12", mixed[1, new Token(2), null]);
            mixed[1, new Token(2), "a"] = "b";
            Assert.Equal("12ab", mixed.Last);
            Assert.Equal("key3", mixed["key", 3]);
        }

        static void HeldValuesRoundTrip()
        {
            var stunt = Next(Stunt.For<Rows>());
            Rows rows = stunt.ToObject();
            Assert.Equal(new[] { 3, 4 }, rows[1].ToArray());

            rows[1] = new[] { 5, 6, 7 };
            Assert.Equal(new[] { 5, 6, 7 }, rows.Values[1]);

            stunt.InsertBehavior(0, (invocation, next) =>
            {
                invocation.Arguments.Get<SpanRef<int>>("value").Value[0] = 50;
                invocation.Arguments.Set("row", 0);
                return next(invocation);
            }, AppliesTo.PropertySetters);
            rows[1] = new[] { 8 };
            Assert.Equal(new[] { 50 }, rows.Values[0]);
        }

        static void RefReturnsRunNatively()
        {
            Rows rows = Stunt.Of<Rows>();
            rows["r", 1] = 40;
            Assert.Equal(40, rows.Values[1][1]);

            Rows target = new();
            Rows forwarded = Stunt.Builder().Forward(target).Build<Rows>();
            forwarded["r", 1] = 41;
            Assert.Equal(41, target.Values[1][1]);

            // As for any ref return, the pipeline cannot carry the reference.
            Rows intercepted = Next(Stunt.For<Rows>()).ToObject();
            Assert.Throws<NotSupportedException>(() => { _ = intercepted["r", 1]; });
        }

        static void InitAccessorsAssignBase()
        {
            var stunt = Stunt.Of<Initialized>();
            var init = typeof(Initialized).GetProperty("Item")!.SetMethod!.CreateDelegate<Init>(stunt);
            init("a", 2, 3);
            Assert.Equal("a23", stunt.Last);

            ReadOnlySpanRef<char>? holder = null;
            Stunt.Get(stunt).AddBehavior((invocation, next) =>
            {
                holder = invocation.Arguments.Get<ReadOnlySpanRef<char>>("key");
                holder.Value = "b";
                invocation.Arguments.Set("scale", 4).Set("value", 5);
                return next(invocation);
            }, AppliesTo.PropertySetters);
            init("a", 2, 3);
            Assert.Equal("b45", stunt.Last);
            Assert.Throws<InvalidOperationException>(() => { _ = holder!.Value.Length; });
        }

        static void InitAccessorsReadAReplacedHolderOfTheKey()
        {
            Initialized stunt = Stunt.For<Initialized>()
                .AddBehavior((invocation, next) =>
                {
                    var other = "other".AsSpan();
                    invocation.Arguments.SetValue("key", new ReadOnlySpanRef<char>(ref other));
                    return next(invocation);
                }, appliesTo: invocation => invocation.MethodBase.Name == "set_Item")
                .ToObject();

            typeof(Initialized).GetProperty("Item")!.SetMethod!.CreateDelegate<Init>(stunt)("a", 2, 3);
            Assert.Equal("other23", stunt.Last);
        }

        delegate void Init(ReadOnlySpan<char> key, int scale, int value);

        unsafe delegate void PointerInit(int* key, int offset, int* value);

        static unsafe void PointersRoundTrip()
        {
            var values = stackalloc int[] { 1, 2, 3, 4 };
            Pointers pointers = Next(Stunt.For<Pointers>()).ToObject();
            Assert.Equal(2, pointers[values + 1]);
            pointers[values + 1] = 20;
            Assert.Equal(20, values[1]);

            pointers[2] = values;
            Assert.Equal(3, *pointers.Last);
            Assert.Equal(4, *pointers[1]);

            var init = typeof(Pointers).GetProperty("Item", new[] { typeof(int*), typeof(int) })!
                .SetMethod!.CreateDelegate<PointerInit>(pointers);
            init(values, 1, values);
            Assert.Equal(3, *pointers.Last);
        }

        static void ForwardsToAnotherInstance()
        {
            var target = new Lookup();
            foreach (var lookup in new ILookup[]
            {
                Stunt.Builder().Forward(target).Build<ILookup>(),
                Stunt.Builder().Forward(target).Build<Lookup>(),
            })
            {
                target.Values.Clear();
                lookup["one"] = 1;
                Assert.Equal(1, target.Values["one"]);
                Assert.Equal(1, lookup["one"]);
            }

            ILookup unhandled = Stunt.Of<ILookup>();
            Assert.Throws<NotImplementedException>(() => unhandled["one"]);
            Assert.Throws<NotImplementedException>(() => unhandled["one"] = 1);
        }

        static void RunsDefaultImplementations()
        {
            var stunt = Next(Stunt.For<IDefaultLookup>());
            IDefaultLookup lookup = stunt.ToObject();
            Assert.Equal(3, lookup["one"]);
        }

        static void KeepsRestrictedAccessors()
        {
            Restricted restricted = Next(Stunt.For<Restricted>()).ToObject();
            restricted.Set("one", 1);
            Assert.Equal("one1", restricted.Last);
            Assert.Equal(3, restricted["one"]);
        }
    }
}
