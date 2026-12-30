using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Linq;
using System.Threading.Tasks;
using Library;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Stunts;
using Xunit;

[assembly: Stunt<DependencyInjection.IExplicit>]

namespace DependencyInjection;

public interface IExplicit
{
    int Count();
}

public interface IMissing { }

public interface IOrders
{
    int Count();
}

public sealed class SealedOrders : IOrders
{
    public int Count() => 1;
}

class InternalOrders : IOrders
{
    public int Count() => 2;
}

public interface ICatalog
{
    int Calls { get; }
    int Next();
}

sealed class SealedCatalog : ICatalog
{
    public int Calls { get; private set; }
    public int Next() => ++Calls;
}

public class ClassOrders
{
    public virtual int Count() => 3;
}

public class DecorationTests
{
    [Fact]
    public void FriendAssembliesRegisterTheirOwnStunts()
    {
        Assert.Equal(Castle.Core.Logging.LoggerLevel.Warn, Calculators.GetLevel());
        Assert.Same(typeof(Calculators).Assembly, Calculators.Create().GetType().Assembly);
        var assembly = typeof(IExplicit).Assembly;
        var local = new CompiledStuntFactory().CreateStunt(assembly, typeof(IExplicit), [], []);
        Assert.Same(assembly, local.GetType().Assembly);
    }

    [Fact]
    public void DecoratesAServiceTheLibraryStuntsToo()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ICalculator>(_ => Calculators.Create());
        services.Decorate<ICalculator>(stunt => stunt.AddBehavior(new RecordingBehavior()));

        using var provider = services.BuildServiceProvider();
        var calculator = provider.GetRequiredService<ICalculator>();
        Assert.Equal(0, calculator.Add(1, 2));
        Assert.Same(typeof(DecorationTests).Assembly, calculator.GetType().Assembly);
    }

    [Fact]
    public void ResolvesAndScopesExtensionBehaviors()
    {
        using var meter = new Meter("DependencyInjection.Acceptance");
        var services = new ServiceCollection();
        services.AddSingleton<ILogger>(NullLogger.Instance);
        services.AddSingleton(meter);
        services.AddScoped<ICatalog, SealedCatalog>();
        services.Decorate<ICatalog>(stunt => stunt
            .AddBehavior<ObservabilityBehavior>()
            .AddBehavior(new CacheBehavior().When(AppliesTo.Methods)));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var catalog = scope.ServiceProvider.GetRequiredService<ICatalog>();
        Assert.IsType<ObservabilityBehavior>(((IStunt)catalog).Behaviors[0]);
        Assert.Equal(1, catalog.Next());
        Assert.Equal(1, catalog.Next());
        Assert.Equal(1, catalog.Calls);
    }

    [Fact]
    public void RejectsClassServices()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ClassOrders>();
        var error = Assert.Throws<ArgumentException>(() => services.Decorate<ClassOrders>(_ => { }));
        Assert.Contains("DependencyInjection.ClassOrders", error.Message);
    }

    [Fact]
    public void DecoratesDelegateServices()
    {
        var services = new ServiceCollection();
        services.AddSingleton<Func<int, int>>(value => value + 1);
        services.Decorate<Func<int, int>>(stunt => stunt.AddBehavior((call, next) =>
            call.CreateValueReturn((int)next(call).ReturnValue! * 10)));

        using var provider = services.BuildServiceProvider();
        Assert.Equal(20, provider.GetRequiredService<Func<int, int>>()(1));
    }

    [Theory]
    [InlineData(ServiceLifetime.Singleton)]
    [InlineData(ServiceLifetime.Scoped)]
    public async Task ContainerDisposesTargetlessStunts(ServiceLifetime lifetime)
    {
        var disposals = 0;
        var services = new ServiceCollection();
        services.AddStunt<IResource>(lifetime, stunt => stunt.AddBehavior((call, next) =>
        {
            if (call.MethodBase.Name.EndsWith("Dispose") || call.MethodBase.Name.EndsWith("DisposeAsync"))
                disposals++;
            return next(call);
        }));

        await using (var provider = services.BuildServiceProvider())
        {
            await using var scope = provider.CreateAsyncScope();
            Assert.IsAssignableFrom<IStunt>(scope.ServiceProvider.GetRequiredService<IResource>());
        }

        Assert.Equal(1, disposals);
    }

    [Fact]
    public void RuntimeTypeUsesExplicitRegistrationOrReportsBothOptions()
    {
        var services = new ServiceCollection();
        var add = typeof(StuntServiceCollectionExtensions).GetMethod(nameof(StuntServiceCollectionExtensions.AddStunt))!;
        Action<StuntDecoration> configure = stunt => stunt.AddBehavior<DefaultValueBehavior>();
        foreach (var contract in new[] { typeof(IExplicit), typeof(IMissing) })
            add.MakeGenericMethod(contract).Invoke(null, [services, ServiceLifetime.Singleton, configure]);

        using var provider = services.BuildServiceProvider();
        Assert.Equal(0, provider.GetRequiredService<IExplicit>().Count());
        var error = Assert.Throws<NotSupportedException>(() => provider.GetRequiredService<IMissing>());
        Assert.Contains("[assembly: Stunt<DependencyInjection.IMissing>]", error.Message);
        Assert.Contains("Stunts.DynamicProxy", error.Message);
    }

    [Fact]
    public void PreservesOrderAndWrapsPreviousDecorations()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IOrders, SealedOrders>();
        services.AddTransient<IOrders>(_ => new InternalOrders());
        services.AddKeyedSingleton<IOrders>("other", new SealedOrders());
        services.Decorate<IOrders>(stunt => stunt.AddBehavior((call, next) =>
            call.CreateValueReturn((int)next(call).ReturnValue! + 10)));
        services.Decorate<IOrders>(stunt => stunt.AddBehavior((call, next) =>
            call.CreateValueReturn((int)next(call).ReturnValue! * 2)));

        using var provider = services.BuildServiceProvider();
        var all = provider.GetServices<IOrders>().ToArray();
        Assert.Equal(new[] { 22, 24 }, all.Select(orders => orders.Count()));
        Assert.Same(all[0], provider.GetServices<IOrders>().First());
        Assert.NotSame(all[1], provider.GetRequiredService<IOrders>());
        Assert.Equal(24, provider.GetRequiredService<IOrders>().Count());
        Assert.IsType<SealedOrders>(provider.GetRequiredKeyedService<IOrders>("other"));
    }

    [Fact]
    public void ServiceKeyBindsOnlyToTheAnnotatedParameter()
    {
        var services = new ServiceCollection();
        services.AddSingleton("ordinary");
        services.AddKeyedSingleton<string>("dependency", "keyed");
        services.AddKeyedScoped<IOrders, SharedParameterType>("region");
        services.DecorateKeyed<IOrders>("region", _ => { });
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        Assert.Equal(1, scope.ServiceProvider.GetRequiredKeyedService<IOrders>("region").Count());
    }

    sealed class SharedParameterType(string value, [ServiceKey] string key,
        [FromKeyedServices("dependency")] string dependency) : IOrders
    {
        public int Count() => value == "ordinary" && key == "region" && dependency == "keyed" ? 1 : 0;
    }

    [Fact]
    public void SuppliesOriginalKeyToConstructorAndFactory()
    {
        var services = new ServiceCollection();
        services.AddKeyedScoped<IOrders, KeyedOrders>(7);
        services.AddKeyedScoped<IOrders>(7, (_, key) => new KeyedOrders((int)key! + 1));
        services.DecorateKeyed<IOrders>(7, _ => { });
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var orders = scope.ServiceProvider.GetKeyedServices<IOrders>(7).ToArray();
        Assert.Equal(new[] { 7, 8 }, orders.Select(service => service.Count()));
        Assert.Same(orders[1], scope.ServiceProvider.GetRequiredKeyedService<IOrders>(7));
    }

    [Theory]
    [InlineData(ServiceLifetime.Singleton)]
    [InlineData(ServiceLifetime.Scoped)]
    public void ContainerDisposesOnlyOwnedInstances(ServiceLifetime lifetime)
    {
        var owned = new DisposableOrders();
        var external = new DisposableOrders();
        IServiceCollection services = new ServiceCollection();
        services.AddSingleton<IOrders>(external);
        services.Add(ServiceDescriptor.Describe(typeof(IOrders), _ => owned, lifetime));
        services.Decorate<IOrders>(_ => { });
        services.Decorate<IOrders>(_ => { });
        using (var provider = services.BuildServiceProvider())
        {
            using (var scope = provider.CreateScope())
                Assert.Collection(scope.ServiceProvider.GetServices<IOrders>(),
                    service => Assert.IsAssignableFrom<IStunt>(service),
                    service => Assert.IsAssignableFrom<IStunt>(service));

            Assert.Equal(lifetime == ServiceLifetime.Scoped ? 1 : 0, owned.Disposals);
        }

        Assert.Equal(1, owned.Disposals);
        Assert.Equal(0, external.Disposals);
    }

    [Theory]
    [InlineData(ServiceLifetime.Singleton)]
    [InlineData(ServiceLifetime.Scoped)]
    public async Task BorrowedProxyDoesNotDisposeItsTarget(ServiceLifetime lifetime)
    {
        var owned = new DisposableOrders();
        var external = new DisposableOrders();
        IServiceCollection services = new ServiceCollection();
        services.AddKeyedSingleton<IResource>("a", external);
        services.Add(ServiceDescriptor.DescribeKeyed(typeof(IResource), "a", (_, _) => owned, lifetime));
        services.DecorateKeyed<IResource>("a", _ => { });
        await using (var provider = services.BuildServiceProvider())
        {
            await using (var scope = provider.CreateAsyncScope())
            {
                foreach (var resource in scope.ServiceProvider.GetKeyedServices<IResource>("a"))
                {
                    resource.Dispose();
                    await resource.DisposeAsync();
                }
                Assert.Equal(0, owned.Disposals);
            }
            Assert.Equal(lifetime == ServiceLifetime.Scoped ? 1 : 0, owned.Disposals);
        }

        Assert.Equal(1, owned.Disposals);
        Assert.Equal(0, external.Disposals);
    }

    [Fact]
    public void ResolvesBehaviorsAndClonesRegistrationsPerService()
    {
        var services = new ServiceCollection();
        var prototype = new Counter();
        services.AddScoped<RecordingBehavior>();
        services.AddSingleton<IStuntFactory>(_ => throw new InvalidOperationException("Expected compiled registration"));
        services.AddStunt<IOrders>(ServiceLifetime.Transient, stunt => stunt
            .AddBehavior<RecordingBehavior>()
            .AddBehavior<Injected>()
            .AddBehavior(provider => provider.GetRequiredService<RecordingBehavior>())
            .AddBehavior(prototype));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var first = scope.ServiceProvider.GetRequiredService<IOrders>();
        var second = scope.ServiceProvider.GetRequiredService<IOrders>();
        Assert.Equal(1, first.Count());
        Assert.Equal(2, first.Count());
        Assert.Equal(1, second.Count());
        var behaviors = ((IStunt)first).Behaviors;
        var recorder = scope.ServiceProvider.GetRequiredService<RecordingBehavior>();
        Assert.Same(recorder, behaviors[0]);
        Assert.Same(recorder, Assert.IsType<Injected>(behaviors[1]).Recorder);
        Assert.Same(recorder, behaviors[2]);
        Assert.NotSame(prototype, behaviors[3]);
    }

    [Fact]
    public void RequiresClosedRegistrationForRequestedKey()
    {
        var services = new ServiceCollection();
        services.AddTransient(typeof(IList<>), typeof(List<>));
        var error = Assert.Throws<InvalidOperationException>(() => services.Decorate<IList<int>>(_ => { }));
        Assert.Contains("IList<int>", error.Message);
        services.AddSingleton<IOrders, SealedOrders>();
        error = Assert.Throws<InvalidOperationException>(() => services.DecorateKeyed<IOrders>("unknown", _ => { }));
        Assert.Contains("unknown", error.Message);
    }

    sealed class KeyedOrders([ServiceKey] int key) : IOrders
    {
        public int Count() => key;
    }

    public interface IResource : IDisposable, IAsyncDisposable { }

    sealed class DisposableOrders : IResource, IOrders
    {
        public int Disposals { get; private set; }
        public int Count() => 1;
        public void Dispose() => Disposals++;
        public ValueTask DisposeAsync()
        {
            Disposals++;
            return default;
        }
    }

    sealed class Injected(RecordingBehavior recorder) : IStuntBehavior
    {
        public RecordingBehavior Recorder => recorder;
        public bool AppliesTo(IMethodInvocation invocation) => true;
        public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next) => next(invocation);
    }

    sealed class Counter : IStuntBehavior, ICloneable
    {
        int count;

        public object Clone() => new Counter();
        public bool AppliesTo(IMethodInvocation invocation) => true;
        public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next) => invocation.CreateValueReturn(++count);
    }

    [Fact]
    public void GeneratesOnlyTheServiceContract()
    {
        foreach (IOrders orders in new IOrders[] { new SealedOrders(), new InternalOrders() })
        {
            var services = new ServiceCollection();
            services.AddSingleton(orders);
            services.Decorate<IOrders>(_ => { });
            using var provider = services.BuildServiceProvider();
            var proxy = provider.GetRequiredService<IOrders>();
            Assert.IsAssignableFrom<IStunt>(proxy);
            Assert.Equal(typeof(DecorationTests).Assembly, proxy.GetType().Assembly);
            Assert.Equal(orders.Count(), proxy.Count());
        }
    }
}
