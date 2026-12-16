using System;
using System.Collections.Generic;
using Xunit;

namespace Stunts.UnitTests.Castle
{
    /// <summary>
    /// A delegate stunt is a real delegate. Its target is the generated instance,
    /// and an implementation argument is the pipeline tail.
    /// </summary>
    public partial class DelegateTests : IRunnable
    {
        public void Run()
        {
            BehaviorHandlesACallWithNoTarget();
            NoTargetLeavesTheTailEmpty();
            ImplementationIsTheTail();
            BehaviorWrapsTheImplementation();
            BehaviorCanReplaceAnArgument();
            RefAndReturnAreWrittenBack();
            NullImplementationThrows();
            PrivateNestedDelegateForwards();
            ParameterNamedMethodForwards();
            ParametersThatHideFieldsForward();
            KeywordParameterNamesForward();
            RefReturnForwards();
            RefReturnIsTheRefTheBehaviorReturns();
            RefReturnWithRefArgumentIsWrittenBack();
            RefReadonlyReturnForwards();
            NullableReturnWithRefArgumentForwards();
            NullableArgumentsForward();
            MoreArgumentsThanCreateOverloadsForward();
            MoreArgumentsThanCreateOverloadsAreWrittenBack();
            TargetBehaviorForwardsToTargetDelegate();
        }

        public void BehaviorHandlesACallWithNoTarget()
        {
            var seen = false;
            Action action = Stunt.For<Action>().AddBehavior((invocation, next) =>
            {
                seen = invocation.MethodBase.Name == "Invoke";
                return invocation.CreateReturn();
            }).ToObject();

            action();

            Assert.True(seen);
            Assert.IsAssignableFrom<IStunt>(action.Target);
        }

        public void NoTargetLeavesTheTailEmpty()
        {
            bool? hasImplementation = null;
            Action action = Stunt.For<Action>().AddBehavior((invocation, next) =>
            {
                hasImplementation = invocation.HasImplementation;
                return next(invocation);
            }).ToObject();

            Assert.Throws<NotImplementedException>(() => action());
            Assert.False(hasImplementation);
        }

        public void ImplementationIsTheTail()
        {
            var called = false;
            Action implementation = () => called = true;
            Action action = Stunt.Of<Action>(implementation);

            action();

            Assert.True(called);
            Assert.NotSame(implementation, action);
        }

        public void BehaviorWrapsTheImplementation()
        {
            var order = new List<string>();
            Action implementation = () => order.Add("impl");
            Action action = Stunt.For<Action>(implementation).AddBehavior((invocation, next) =>
            {
                order.Add("before");
                var result = next(invocation);
                order.Add("after");
                return result;
            }).ToObject();

            action();

            Assert.Equal(new[] { "before", "impl", "after" }, order);
        }

        public void BehaviorCanReplaceAnArgument()
        {
            var seen = 0;
            Action<int> implementation = value => seen = value;
            Action<int> action = Stunt.For<Action<int>>(implementation).AddBehavior((invocation, next) =>
            {
                invocation.Arguments.SetValue("obj", 41);
                return next(invocation);
            }).ToObject();

            action(1);

            Assert.Equal(41, seen);
        }

        public void RefAndReturnAreWrittenBack()
        {
            RefImpl implementation = (ref int value) =>
            {
                var result = value + 1;
                value = result;
                return result;
            };
            RefImpl action = Stunt.For<RefImpl>(implementation).AddBehavior((invocation, next) =>
            {
                invocation.Arguments.SetValue("value", 4);
                return next(invocation);
            }).ToObject();

            var value = 1;
            var returned = action(ref value);

            Assert.Equal(5, returned);
            Assert.Equal(5, value);
        }

        public void NullImplementationThrows()
            => Assert.Throws<ArgumentNullException>(() => Stunt.Of<Action>((Action)null!));

        public void PrivateNestedDelegateForwards()
        {
            var outer = new Outer();
            outer.Run();
        }

        public void ParameterNamedMethodForwards()
        {
            var seen = 0;
            Named implementation = method => seen = method;
            Named action = Stunt.Of<Named>(implementation);

            action(7);

            Assert.Equal(7, seen);
        }

        public void ParametersThatHideFieldsForward()
        {
            var seen = "";
            HidesFields target = (left, right) => seen = left + ":" + right;
            HidesFields action = Stunt.Of<HidesFields>(target);

            action(2, 9);

            Assert.Equal("2:9", seen);
        }

        public void KeywordParameterNamesForward()
        {
            Keyword implementation = (int @class, ref int @event, out int @out) =>
            {
                @out = @class + @event;
                @event++;
                return @out * 2;
            };
            Keyword action = Stunt.For<Keyword>(implementation).AddBehavior((invocation, next) =>
            {
                invocation.Arguments.SetValue("class", 10);
                return next(invocation);
            }).ToObject();

            var value = 2;

            Assert.Equal(24, action(1, ref value, out var sum));
            Assert.Equal(3, value);
            Assert.Equal(12, sum);
        }

        public void RefReturnForwards()
        {
            var values = new[] { 5 };
            Current implementation = () => ref values[0];
            Current action = Stunt.Of<Current>(implementation);

            ref int value = ref action();

            Assert.Equal(5, value);
            value = 9;
            Assert.Equal(9, values[0]);
            values[0] = 11;
            Assert.Equal(11, value);
        }

        public void RefReturnIsTheRefTheBehaviorReturns()
        {
            var held = new Ref<int>(7);
            Current action = Stunt.For<Current>().AddBehavior((invocation, next) =>
                invocation.CreateValueReturn(held)).ToObject();

            ref int value = ref action();
            value = 9;

            Assert.Equal(9, held.Value);
            held.Value = 12;
            Assert.Equal(12, value);
        }

        public void RefReturnWithRefArgumentIsWrittenBack()
        {
            var values = new[] { 1, 2, 3 };
            var called = false;
            Pick implementation = (ref int index) =>
            {
                called = true;
                return ref values[index++];
            };

            Pick native = Stunt.Of<Pick>(implementation);
            var index = 1;
            ref int value = ref native(ref index);

            Assert.True(called);
            Assert.Equal(2, value);
            Assert.Equal(2, index);
            value = 20;
            Assert.Equal(20, values[1]);
            values[1] = 21;
            Assert.Equal(21, value);

            called = false;
            Pick intercepted = Stunt.For<Pick>(implementation).AddBehavior((invocation, next) =>
            {
                invocation.Arguments.SetValue("index", 1);
                return next(invocation);
            }).ToObject();

            var interceptedIndex = 0;
            Assert.Throws<NotSupportedException>(() =>
            {
                _ = intercepted(ref interceptedIndex);
            });
            Assert.False(called);
            Assert.Equal(0, interceptedIndex);
        }

        public void RefReadonlyReturnForwards()
        {
            var values = new[] { "first" };
            Peek implementation = () => ref values[0];
            Peek action = Stunt.Of<Peek>(implementation);

            ref readonly string value = ref action();

            Assert.Equal("first", value);
            values[0] = "second";
            Assert.Equal("second", value);
        }

        public void NullableReturnWithRefArgumentForwards()
        {
            MaybeNext implementation = (ref int value) => value++ < 2 ? value : null;
            MaybeNext action = Stunt.Of<MaybeNext>(implementation);

            var value = 1;

            Assert.Equal(2, action(ref value));
            Assert.Equal(2, value);
            Assert.Null(action(ref value));
            Assert.Equal(3, value);
        }

        public void NullableArgumentsForward()
        {
            Swap implementation = (int? next, ref int? current, out int? previous) =>
            {
                previous = current;
                current = next;
                return previous ?? next;
            };
            Swap action = Stunt.Of<Swap>(implementation);

            int? current = null;

            Assert.Equal(4, action(4, ref current, out var previous));
            Assert.Equal(4, current);
            Assert.Null(previous);

            Assert.Equal(4, action(null, ref current, out previous));
            Assert.Null(current);
            Assert.Equal(4, previous);

            Assert.Null(action(null, ref current, out previous));
        }

        public void MoreArgumentsThanCreateOverloadsForward()
        {
            Many implementation = (a1, a2, a3, a4, a5, a6, a7, a8, a9, a10, a11, a12, a13, a14, a15, a16, a17)
                => a1 + a2 + a3 + a4 + a5 + a6 + a7 + a8 + a9 + a10 + a11 + a12 + a13 + a14 + a15 + a16 + a17;
            Many action = Stunt.For<Many>(implementation).AddBehavior((invocation, next) =>
            {
                Assert.Equal(17, invocation.Arguments.Count);
                invocation.Arguments.SetValue("a17", 100);
                return next(invocation);
            }).ToObject();

            Assert.Equal(236, action(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17));
            Assert.Throws<NotImplementedException>(() =>
                Stunt.Of<Many>()(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17));
        }

        public void MoreArgumentsThanCreateOverloadsAreWrittenBack()
        {
            ManyOut implementation = (int a1, int a2, int a3, int a4, int a5, int a6, int a7, int a8, int a9,
                int a10, int a11, int a12, int a13, int a14, int a15, int a16, ref int a17, out int sum) =>
            {
                sum = a1 + a2 + a3 + a4 + a5 + a6 + a7 + a8 + a9 + a10 + a11 + a12 + a13 + a14 + a15 + a16 + a17;
                a17 = -a17;
                return sum > 0;
            };
            ManyOut action = Stunt.Of<ManyOut>(implementation);

            var last = 17;

            Assert.True(action(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, ref last, out var sum));
            Assert.Equal(153, sum);
            Assert.Equal(-17, last);
        }

        public void TargetBehaviorForwardsToTargetDelegate()
        {
            var implCalled = false;
            Func<int> implementation = () =>
            {
                implCalled = true;
                return 1;
            };
            Func<int> target = () => 42;

            Func<int> withBody = Stunt.For<Func<int>>(implementation).AddBehavior(new TargetBehavior(target)).ToObject();
            Func<int> withoutBody = Stunt.For<Func<int>>().AddBehavior(new TargetBehavior(target)).ToObject();
            Func<int> builder = Stunt.Builder().Forward<Func<int>>(target).Build<Func<int>>();

            Assert.Equal(42, withBody());
            Assert.Equal(42, withoutBody());
            Assert.Equal(42, builder());
            Assert.False(implCalled);

            bool? hasImpl = null;
            RefImpl refTarget = (ref int value) =>
            {
                value += 10;
                return value;
            };
            RefImpl intercepted = Stunt.For<RefImpl>().AddBehavior((invocation, next) =>
            {
                hasImpl = invocation.HasImplementation;
                invocation.Arguments.SetValue("value", 5);
                return next(invocation);
            }, invocation => !invocation.MethodBase.IsConstructor).AddBehavior(new TargetBehavior(refTarget)).ToObject();

            var value = 1;
            Assert.Equal(15, intercepted(ref value));
            Assert.Equal(15, value);
            Assert.False(hasImpl);

            Func<int> fallback = Stunt.For<Func<int>>(() => 7).AddBehavior(new TargetBehavior(() => null)).ToObject();
            Assert.Equal(7, fallback());

            Func<int> missing = Stunt.For<Func<int>>().AddBehavior(new TargetBehavior(() => null)).ToObject();
            Assert.Throws<NotImplementedException>(() => missing());
        }

        public delegate int RefImpl(ref int value);

        public delegate ref int Current();

        public delegate ref int Pick(ref int index);

        public delegate ref readonly string Peek();

        public delegate int? MaybeNext(ref int value);

        public delegate int? Swap(int? next, ref int? current, out int? previous);

        public delegate int Many(int a1, int a2, int a3, int a4, int a5, int a6, int a7, int a8, int a9,
            int a10, int a11, int a12, int a13, int a14, int a15, int a16, int a17);

        public delegate bool ManyOut(int a1, int a2, int a3, int a4, int a5, int a6, int a7, int a8, int a9,
            int a10, int a11, int a12, int a13, int a14, int a15, int a16, ref int a17, out int sum);

        public delegate void Named(int method);

        public delegate void HidesFields(int implementation, int pipeline);

        public delegate int Keyword(int @class, ref int @event, out int @out);

        public partial class Outer
        {
            public void Run()
            {
                var called = false;
                Hidden implementation = () => called = true;
                Hidden action = Stunt.Of<Hidden>(implementation);

                action();

                Assert.True(called);
            }

            delegate void Hidden();
        }
    }
}
