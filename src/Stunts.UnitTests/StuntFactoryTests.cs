using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Stunts.UnitTests
{
    /// <summary>
    /// Replaces the global default factory, which every other test creating stunts reads,
    /// so it runs after the parallel tests, alone.
    /// </summary>
    [CollectionDefinition(nameof(GlobalStuntFactory), DisableParallelization = true)]
    public class GlobalStuntFactory { }

    [Collection(nameof(GlobalStuntFactory))]
    public class StuntFactoryTests
    {
        [Fact]
        public void NotImplementedFactoryThrows()
            => Assert.Throws<NotImplementedException>(() => StuntFactory.NotImplemented.CreateStunt(Assembly.GetExecutingAssembly(), typeof(IDisposable), Array.Empty<Type>(), Array.Empty<object>()));

        [Fact]
        public void ReplaceDefaultFactory()
        {
            var instance = new object();
            var factory = new TestFactory(instance);
            var original = StuntFactory.Default;

            StuntFactory.Default = factory;
            try
            {
                var actual = StuntFactory.Default.CreateStunt(
                    Assembly.GetExecutingAssembly(),
                    typeof(object),
                    new[] { typeof(IFormatProvider) },
                    Array.Empty<object>());

                Assert.Same(instance, actual);
            }
            finally
            {
                StuntFactory.Default = original;
            }
        }

        [Fact]
        public async Task ReplaceFactoryLocally()
        {
            var factory1 = new TestFactory(new object());
            var factory2 = new TestFactory(new object());
            using var barrier = new Barrier(2);

            await Task.WhenAll(
                Task.Run(() =>
                {
                    using var ambient = StuntFactory.UseAmbient(factory1);
                    Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(30)));
                    Assert.Same(factory1, StuntFactory.Default);
                    Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(30)));
                }),
                Task.Run(() =>
                {
                    using var ambient = StuntFactory.UseAmbient(factory2);
                    Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(30)));
                    Assert.Same(factory2, StuntFactory.Default);
                    Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(30)));
                })
            );

            Assert.NotSame(factory1, StuntFactory.Default);
            Assert.NotSame(factory2, StuntFactory.Default);
        }

        [Fact]
        public void DisposingAmbientFactoryRestoresPrevious()
        {
            var outer = new TestFactory(new object());
            var inner = new TestFactory(new object());
            var original = StuntFactory.Default;

            using (StuntFactory.UseAmbient(outer))
            {
                using (StuntFactory.UseAmbient(inner))
                    Assert.Same(inner, StuntFactory.Default);

                Assert.Same(outer, StuntFactory.Default);
            }

            Assert.Same(original, StuntFactory.Default);
        }

        [Fact]
        public void NullFactoriesAreRejected()
        {
            Assert.Throws<ArgumentNullException>(() => StuntFactory.Default = null!);
            Assert.Throws<ArgumentNullException>(() => StuntFactory.UseAmbient(null!));
            Assert.Throws<ArgumentNullException>(() => BehaviorPipelineFactory.Default = null!);
            Assert.Throws<ArgumentNullException>(() => BehaviorPipelineFactory.UseAmbient(null!));
        }

        [Fact]
        public void RegisterFactoryPerAssemblyAllowsCoexistence()
        {
            var assemblyA = typeof(Assert).Assembly;
            var assemblyB = typeof(StuntFactory).Assembly;
            var factoryA = new TestFactory(new object());
            var factoryB = new TestFactory(new object());

            try
            {
                StuntFactory.Register(assemblyA, factoryA);
                StuntFactory.Register(assemblyB, factoryB);

                Assert.Same(factoryA, StuntFactory.GetFactory(assemblyA));
                Assert.Same(factoryB, StuntFactory.GetFactory(assemblyB));
                Assert.Same(StuntFactory.Default, StuntFactory.GetFactory(typeof(string).Assembly));
            }
            finally
            {
                StuntFactory.Unregister(assemblyA);
                StuntFactory.Unregister(assemblyB);
            }
        }

        [Fact]
        public void AmbientFactoryTakesPrecedenceOverRegisteredAssemblyFactory()
        {
            var assembly = typeof(Assert).Assembly;
            var registered = new TestFactory(new object());
            var local = new TestFactory(new object());

            StuntFactory.Register(assembly, registered);
            try
            {
                Assert.Same(registered, StuntFactory.GetFactory(assembly));

                using (StuntFactory.UseAmbient(local))
                    Assert.Same(local, StuntFactory.GetFactory(assembly));

                Assert.Same(registered, StuntFactory.GetFactory(assembly));
            }
            finally
            {
                StuntFactory.Unregister(assembly);
            }

            Assert.Same(StuntFactory.Default, StuntFactory.GetFactory(assembly));
        }

        [Fact]
        public void RegisterUnregisterGetFactoryValidateArguments()
        {
            var factory = new TestFactory(new object());
            var assembly = typeof(Assert).Assembly;

            Assert.Throws<ArgumentNullException>(() => StuntFactory.Register(null!, factory));
            Assert.Throws<ArgumentNullException>(() => StuntFactory.Register(assembly, null!));
            Assert.Throws<ArgumentNullException>(() => StuntFactory.Unregister(null!));
            Assert.Throws<ArgumentNullException>(() => StuntFactory.GetFactory(null!));
        }

        public class TestFactory : IStuntFactory
        {
            object instance;

            public TestFactory(object instance) => this.instance = instance;

            public object CreateStunt(Assembly assembly, Type baseType, Type[] implementedInterfaces, object?[] constructorArguments)
                => instance;
        }
    }
}
