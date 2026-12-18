using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Stunts.UnitTests
{
    public class TargetBehaviorTests
    {
        static readonly MethodInfo Add = typeof(Calculator).GetMethod(nameof(Calculator.Add))!;
        static readonly ConstructorInfo Constructor = typeof(Calculator).GetConstructor(Type.EmptyTypes)!;
        static readonly MethodInfo DisposeMethod = typeof(IDisposable).GetMethod(nameof(IDisposable.Dispose))!;
        static readonly MethodInfo DisposeAsyncMethod = typeof(IAsyncDisposable).GetMethod(nameof(IAsyncDisposable.DisposeAsync))!;
        static readonly MethodInfo CustomDisposeMethod = typeof(INonDisposable).GetMethod(nameof(INonDisposable.Dispose))!;
        static readonly MethodInfo DisposeBoolMethod = typeof(ParameterizedDisposable).GetMethod(nameof(ParameterizedDisposable.Dispose), new[] { typeof(bool) })!;

        static readonly InvokeHandler Invoker = (target, call) =>
        {
            var calculator = (Calculator)target;
            return call.CreateValueReturn(calculator.Add(
                call.Arguments.Get<int>("x"),
                call.Arguments.Get<int>("y")));
        };

        static readonly InvokeHandler DisposeInvoker = (target, call) =>
        {
            ((IDisposable)target).Dispose();
            return call.CreateReturn();
        };

        static readonly InvokeHandler DisposeAsyncInvoker = (target, call) =>
            call.CreateValueReturn(((IAsyncDisposable)target).DisposeAsync(), call.Arguments);

        [Fact]
        public void NullArgumentsThrow()
        {
            var target = Assert.Throws<ArgumentNullException>(() => new TargetBehavior((object)null!));
            var targetWithFlag = Assert.Throws<ArgumentNullException>(() => new TargetBehavior((object)null!, forwardDispose: false));
            var factory = Assert.Throws<ArgumentNullException>(() => new TargetBehavior((Func<object?>)null!));
            var factoryWithFlag = Assert.Throws<ArgumentNullException>(() => new TargetBehavior((Func<object?>)null!, forwardDispose: false));
            var borrowedTarget = Assert.Throws<ArgumentNullException>(() => TargetBehavior.Borrowed((object)null!));
            var borrowedFactory = Assert.Throws<ArgumentNullException>(() => TargetBehavior.Borrowed((Func<object?>)null!));
            var route = Assert.Throws<ArgumentNullException>(() => TargetBehavior.Route(null!));

            Assert.Equal("target", target.ParamName);
            Assert.Equal("target", targetWithFlag.ParamName);
            Assert.Equal("factory", factory.ParamName);
            Assert.Equal("factory", factoryWithFlag.ParamName);
            Assert.Equal("target", borrowedTarget.ParamName);
            Assert.Equal("factory", borrowedFactory.ParamName);
            Assert.Equal("selector", route.ParamName);
        }

        [Fact]
        public void SkipsConstructorsAndIdentityMembers()
        {
            var behavior = new TargetBehavior(new Calculator());
            var stunt = new object();

            Assert.False(behavior.AppliesTo(MethodInvocation.Create(stunt, Constructor)));
            Assert.False(behavior.AppliesTo(MethodInvocation.Create(stunt, typeof(object).GetMethod(nameof(object.Equals), new[] { typeof(object) })!, stunt)));
            Assert.False(behavior.AppliesTo(MethodInvocation.Create(stunt, typeof(object).GetMethod(nameof(object.GetHashCode))!)));
            Assert.False(behavior.AppliesTo(MethodInvocation.Create(stunt, typeof(object).GetMethod(nameof(object.ToString))!)));
            Assert.True(behavior.AppliesTo(MethodInvocation.Create(stunt, typeof(IFormattable).GetMethod(nameof(IFormattable.ToString), new[] { typeof(string), typeof(IFormatProvider) })!, "G", (IFormatProvider?)null)));
            Assert.True(behavior.AppliesTo(MethodInvocation.Create(stunt, typeof(IEquatable<string>).GetMethod(nameof(IEquatable<string>.Equals), new[] { typeof(string) })!, "a")));
            Assert.True(behavior.AppliesTo(MethodInvocation.Create(stunt, Add, Invoker, 1, 2)));
        }

        [Fact]
        public void ForwardsToTheInstance()
        {
            var calculator = new Calculator();
            var behavior = new TargetBehavior(calculator);
            var invocation = MethodInvocation.Create(new object(), Add, Invoker, 2, 3);

            var result = behavior.Execute(invocation, NextFails);

            Assert.Equal(5, result.ReturnValue);
            Assert.Equal(1, calculator.Adds);
        }

        [Fact]
        public void TargetExceptionKeepsItsIdentity()
        {
            var calculator = new Calculator { Error = new InvalidOperationException("boom") };
            var behavior = new TargetBehavior(calculator);
            var invocation = MethodInvocation.Create(new object(), Add, Invoker, 2, 3);

            var thrown = Assert.Throws<InvalidOperationException>(() => behavior.Execute(invocation, NextFails));

            Assert.Same(calculator.Error, thrown);
        }

        [Fact]
        public void NullFactoryResultCallsNext()
        {
            var runs = 0;
            var behavior = new TargetBehavior(() =>
            {
                runs++;
                return null;
            });
            var invocation = MethodInvocation.Create(new object(), Add, Invoker, 2, 3);
            var calls = 0;

            Assert.False(behavior.IsTargetCreated);
            Assert.False(behavior.TryGetTarget(out var before));
            Assert.Null(before);

            behavior.Execute(invocation, call =>
            {
                calls++;
                Assert.Same(invocation, call);
                return call.CreateReturn();
            });
            behavior.Execute(invocation, call =>
            {
                calls++;
                return call.CreateReturn();
            });

            Assert.Equal(1, runs);
            Assert.Equal(2, calls);
            Assert.True(behavior.IsTargetCreated);
            Assert.False(behavior.TryGetTarget(out var after));
            Assert.Null(after);
        }

        [Fact]
        public void FactoryRunsOncePerBehavior()
        {
            var runs = 0;
            Calculator? created = null;
            TargetBehavior Create() => new TargetBehavior(() =>
            {
                runs++;
                created = new Calculator();
                return created;
            });

            var first = Create();
            var invocation = MethodInvocation.Create(new object(), Add, Invoker, 2, 3);
            first.Execute(invocation, NextFails);
            first.Execute(invocation, NextFails);

            Assert.Equal(1, runs);
            Assert.Equal(2, created!.Adds);

            Create().Execute(invocation, NextFails);

            Assert.Equal(2, runs);
        }

        [Fact]
        public void InspectsFixedLazyAndRoutedTargetsWithoutForcing()
        {
            var calculator = new Calculator();
            var fixedBehavior = new TargetBehavior(calculator);

            Assert.True(fixedBehavior.IsTargetCreated);
            Assert.True(fixedBehavior.TryGetTarget(out var fixedTarget));
            Assert.Same(calculator, fixedTarget);

            var factoryCalls = 0;
            var lazyBehavior = new TargetBehavior(() =>
            {
                factoryCalls++;
                return new Calculator();
            });

            Assert.False(lazyBehavior.IsTargetCreated);
            Assert.False(lazyBehavior.TryGetTarget(out var beforeCreate));
            Assert.Null(beforeCreate);
            Assert.Equal(0, factoryCalls);

            lazyBehavior.Execute(MethodInvocation.Create(new object(), Add, Invoker, 2, 3), NextFails);

            Assert.Equal(1, factoryCalls);
            Assert.True(lazyBehavior.IsTargetCreated);
            Assert.True(lazyBehavior.TryGetTarget(out var afterCreate));
            Assert.IsType<Calculator>(afterCreate);

            var routeCalls = 0;
            var routedBehavior = TargetBehavior.Route(_ =>
            {
                routeCalls++;
                return calculator;
            });

            Assert.False(routedBehavior.IsTargetCreated);
            Assert.False(routedBehavior.TryGetTarget(out var routedTarget));
            Assert.Null(routedTarget);
            Assert.Equal(0, routeCalls);
        }

        [Fact]
        public void RouteSelectsPerCallAndNullFallsThroughToNext()
        {
            var first = new Calculator();
            var second = new Calculator();
            object? active = first;

            var behavior = TargetBehavior.Route(_ => Volatile.Read(ref active));
            var invocation = MethodInvocation.Create(new object(), Add, Invoker, 2, 3);

            Assert.Equal(5, behavior.Execute(invocation, NextFails).ReturnValue);
            Assert.Equal(1, first.Adds);
            Assert.Equal(0, second.Adds);

            Volatile.Write(ref active, second);

            Assert.Equal(5, behavior.Execute(invocation, NextFails).ReturnValue);
            Assert.Equal(1, first.Adds);
            Assert.Equal(1, second.Adds);

            Volatile.Write(ref active, null);
            var fellThrough = false;
            var result = behavior.Execute(invocation, call =>
            {
                fellThrough = true;
                return call.CreateValueReturn(99);
            });

            Assert.True(fellThrough);
            Assert.Equal(99, result.ReturnValue);
        }

        [Fact]
        public void TryGetDirectTargetSupportsFixedAndLazyButExcludesRoute()
        {
            var calculator = new Calculator();

            var fixedPipeline = new BehaviorPipeline(new TargetBehavior(calculator));
            Assert.True(fixedPipeline.TryGetDirectTarget(out var fixedDirect));
            Assert.Same(calculator, fixedDirect);

            var borrowedPipeline = new BehaviorPipeline(TargetBehavior.Borrowed(calculator));
            Assert.True(borrowedPipeline.TryGetDirectTarget(out var borrowedDirect));
            Assert.Same(calculator, borrowedDirect);

            var lazyPipeline = new BehaviorPipeline(new TargetBehavior(() => calculator));
            Assert.True(lazyPipeline.TryGetDirectTarget(out var lazyDirect));
            Assert.Same(calculator, lazyDirect);

            var selectorCalls = 0;
            var routedPipeline = new BehaviorPipeline(TargetBehavior.Route(_ =>
            {
                selectorCalls++;
                return calculator;
            }));
            Assert.False(routedPipeline.TryGetDirectTarget(out var routedDirect));
            Assert.Null(routedDirect);
            Assert.Equal(0, selectorCalls);
        }

        [Fact]
        public async Task BorrowedConsumesSyncAndAsyncDisposeWithoutForwarding()
        {
            var target = new Calculator();
            var behavior = TargetBehavior.Borrowed(target);

            var addResult = behavior.Execute(MethodInvocation.Create(new object(), Add, Invoker, 4, 5), NextFails);
            Assert.Equal(9, addResult.ReturnValue);

            var syncDispose = behavior.Execute(MethodInvocation.Create(new object(), DisposeMethod, DisposeInvoker), NextFails);
            Assert.Null(syncDispose.Exception);
            Assert.Equal(0, target.Disposes);

            var asyncDispose = behavior.Execute(MethodInvocation.Create(new object(), DisposeAsyncMethod, DisposeAsyncInvoker), NextFails);
            Assert.Null(asyncDispose.Exception);
            var vt = Assert.IsType<ValueTask>(asyncDispose.ReturnValue);
            Assert.True(vt.IsCompletedSuccessfully);
            await vt;
            Assert.Equal(0, target.AsyncDisposes);
        }

        [Fact]
        public void BorrowedDoesNotSwallowNonDisposableOrParameterizedDispose()
        {
            var custom = new NonDisposableImpl();
            var customBehavior = TargetBehavior.Borrowed(custom);
            var customResult = customBehavior.Execute(
                MethodInvocation.Create(new object(), CustomDisposeMethod, (t, c) =>
                {
                    ((INonDisposable)t).Dispose();
                    return c.CreateReturn();
                }),
                NextFails);

            Assert.Null(customResult.Exception);
            Assert.Equal(1, custom.Calls);

            var parameterized = new ParameterizedDisposable();
            var paramBehavior = TargetBehavior.Borrowed(parameterized);
            var paramResult = paramBehavior.Execute(
                MethodInvocation.Create(new object(), DisposeBoolMethod, (t, c) =>
                {
                    ((ParameterizedDisposable)t).Dispose(c.Arguments.Get<bool>("disposing"));
                    return c.CreateReturn();
                }, true),
                NextFails);

            Assert.Null(paramResult.Exception);
            Assert.Equal(1, parameterized.ParameterizedCalls);
        }

        [Fact]
        public async Task RouteForwardDisposeFalseConsumesWithoutCallingSelector()
        {
            var selectorCalls = 0;
            var behavior = TargetBehavior.Route(_ =>
            {
                selectorCalls++;
                return new Calculator();
            }, forwardDispose: false);

            var syncDispose = behavior.Execute(MethodInvocation.Create(new object(), DisposeMethod, DisposeInvoker), NextFails);
            Assert.Null(syncDispose.Exception);

            var asyncDispose = behavior.Execute(MethodInvocation.Create(new object(), DisposeAsyncMethod, DisposeAsyncInvoker), NextFails);
            Assert.Null(asyncDispose.Exception);
            await Assert.IsType<ValueTask>(asyncDispose.ReturnValue);

            Assert.Equal(0, selectorCalls);
        }

        [Fact]
        public async Task LazyDisposeBeforeCreationCompletesWithoutInvokingFactory()
        {
            var created = 0;
            var syncBehavior = new TargetBehavior(() =>
            {
                created++;
                return new Calculator();
            });

            var syncDispose = syncBehavior.Execute(MethodInvocation.Create(new object(), DisposeMethod, DisposeInvoker), NextFails);
            Assert.Null(syncDispose.Exception);
            Assert.Equal(0, created);
            Assert.False(syncBehavior.IsTargetCreated);
            Assert.False(syncBehavior.TryGetTarget(out _));

            // Subsequent use after disposing an uncreated lazy target does not leak a new instance.
            Assert.Throws<ObjectDisposedException>(() =>
                syncBehavior.Execute(MethodInvocation.Create(new object(), Add, Invoker, 1, 2), NextFails));
            Assert.Equal(0, created);

            // Second dispose is idempotent.
            Assert.Null(syncBehavior.Execute(MethodInvocation.Create(new object(), DisposeMethod, DisposeInvoker), NextFails).Exception);
            Assert.Equal(0, created);

            var asyncCreated = 0;
            var asyncBehavior = new TargetBehavior(() =>
            {
                asyncCreated++;
                return new Calculator();
            });

            var asyncDispose = asyncBehavior.Execute(MethodInvocation.Create(new object(), DisposeAsyncMethod, DisposeAsyncInvoker), NextFails);
            Assert.Null(asyncDispose.Exception);
            await Assert.IsType<ValueTask>(asyncDispose.ReturnValue);
            Assert.Equal(0, asyncCreated);
            Assert.False(asyncBehavior.IsTargetCreated);
        }

        [Fact]
        public async Task LazyDisposeAfterCreationForwardsToCreatedInstance()
        {
            var created = new Calculator();
            var behavior = new TargetBehavior(() => created);

            behavior.Execute(MethodInvocation.Create(new object(), Add, Invoker, 1, 2), NextFails);
            Assert.True(behavior.IsTargetCreated);

            behavior.Execute(MethodInvocation.Create(new object(), DisposeMethod, DisposeInvoker), NextFails);
            Assert.Equal(1, created.Disposes);

            var asyncResult = behavior.Execute(MethodInvocation.Create(new object(), DisposeAsyncMethod, DisposeAsyncInvoker), NextFails);
            await Assert.IsType<ValueTask>(asyncResult.ReturnValue);
            Assert.Equal(1, created.AsyncDisposes);
        }

        [Fact]
        public void FailingLazyFactoryLeavesTargetUncreatedAndDisposeCompletes()
        {
            var attempts = 0;
            var behavior = new TargetBehavior(() =>
            {
                attempts++;
                throw new InvalidOperationException("init failed");
            });

            Assert.Throws<InvalidOperationException>(() =>
                behavior.Execute(MethodInvocation.Create(new object(), Add, Invoker, 1, 2), NextFails));

            Assert.Equal(1, attempts);
            Assert.False(behavior.IsTargetCreated);
            Assert.False(behavior.TryGetTarget(out _));

            var dispose = behavior.Execute(MethodInvocation.Create(new object(), DisposeMethod, DisposeInvoker), NextFails);
            Assert.Null(dispose.Exception);
            Assert.Equal(1, attempts);
        }

        [Fact]
        public void ReentrantLazyFactoryThrowsInvalidOperation()
        {
            TargetBehavior? behavior = null;
            behavior = new TargetBehavior(() =>
            {
                behavior!.Execute(MethodInvocation.Create(new object(), Add, Invoker, 1, 2), NextFails);
                return new Calculator();
            });

            Assert.Throws<InvalidOperationException>(() =>
                behavior.Execute(MethodInvocation.Create(new object(), Add, Invoker, 1, 2), NextFails));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task LazyCreationAndDisposalRaceNeitherLeaksNorDoubleCreates(bool asyncDispose)
        {
            for (var i = 0; i < 64; i++)
            {
                var createdCount = 0;
                Calculator? created = null;
                var behavior = new TargetBehavior(() =>
                {
                    Interlocked.Increment(ref createdCount);
                    Thread.SpinWait(50);
                    var instance = new Calculator();
                    Volatile.Write(ref created, instance);
                    return instance;
                });

                using var start = new ManualResetEventSlim(false);
                var useTask = Task.Run(() =>
                {
                    start.Wait();
                    try
                    {
                        behavior.Execute(MethodInvocation.Create(new object(), Add, Invoker, 1, 2), NextFails);
                        return (Exception?)null;
                    }
                    catch (ObjectDisposedException ex)
                    {
                        return ex;
                    }
                });

                var disposeTask = Task.Run(async () =>
                {
                    start.Wait();
                    if (asyncDispose)
                    {
                        var result = behavior.Execute(MethodInvocation.Create(new object(), DisposeAsyncMethod, DisposeAsyncInvoker), NextFails);
                        await (ValueTask)result.ReturnValue!;
                    }
                    else
                    {
                        behavior.Execute(MethodInvocation.Create(new object(), DisposeMethod, DisposeInvoker), NextFails);
                    }
                });

                start.Set();
                var useError = await useTask;
                await disposeTask;

                Assert.InRange(createdCount, 0, 1);
                if (createdCount == 1)
                {
                    Assert.Null(useError);
                    Assert.NotNull(created);
                    Assert.Equal(1, asyncDispose ? created!.AsyncDisposes : created!.Disposes);
                }
                else
                {
                    Assert.IsType<ObjectDisposedException>(useError);
                    Assert.Null(created);
                }
            }
        }

        static IMethodReturn NextFails(IMethodInvocation invocation)
            => throw new InvalidOperationException("next");

        public interface INonDisposable
        {
            void Dispose();
        }

        public class NonDisposableImpl : INonDisposable
        {
            public int Calls { get; private set; }

            public void Dispose() => Calls++;
        }

        public class ParameterizedDisposable : IDisposable
        {
            public int ParameterizedCalls { get; private set; }

            public void Dispose() { }

            public void Dispose(bool disposing) => ParameterizedCalls++;
        }

        public class Calculator : IDisposable, IAsyncDisposable
        {
            public Exception? Error { get; set; }

            public int Adds { get; private set; }

            public int Disposes { get; private set; }

            public int AsyncDisposes { get; private set; }

            public int Add(int x, int y)
            {
                Adds++;
                if (Error != null)
                    throw Error;

                return x + y;
            }

            public void Dispose() => Disposes++;

            public ValueTask DisposeAsync()
            {
                AsyncDisposes++;
                return default;
            }
        }
    }
}
