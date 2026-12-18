using System;
using Microsoft.Extensions.DependencyInjection;
using Stunts;
using Xunit;

namespace Sample;

public class ServiceTests
{
    [Fact]
    public void ExplicitFactoryWinsOverDynamicProbe()
    {
        var services = new ServiceCollection();
        var failure = new NotSupportedException("explicit factory");
        services.AddSingleton<IStuntFactory>(_ => throw failure);
        services.AddStunt<ICalculator>(ServiceLifetime.Singleton, _ => { });
        using var provider = services.BuildServiceProvider();
        Assert.Same(failure, Assert.Throws<NotSupportedException>(() => provider.GetRequiredService<ICalculator>()));
    }

    [Fact]
    public void ResolvesWithoutCallingTheStuntApi()
    {
        var services = new ServiceCollection();
        services.AddStunt<ICalculator>(ServiceLifetime.Transient, stunt => stunt.AddBehavior<DefaultValueBehavior>());
        using var provider = services.BuildServiceProvider();
        var calculator = provider.GetRequiredService<ICalculator>();
        Assert.True(calculator.GetType().Assembly.IsDynamic);
        Assert.Equal(0, calculator.Add(1, 2));
    }
}
