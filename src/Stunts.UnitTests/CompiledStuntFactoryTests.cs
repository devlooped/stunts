using System;
using Xunit;

namespace Stunts.UnitTests;

public class CompiledStuntFactoryTests
{
    [Fact]
    public void OnlyAnAbsentRegistrationReturnsFalse()
    {
        var assembly = typeof(CompiledStuntFactoryTests).Assembly;
        var factory = new CompiledStuntFactory(typeof(TestGenerator));
        Assert.False(factory.TryCreateStunt(assembly, typeof(IMissing), Type.EmptyTypes, [], out var missing));
        Assert.Null(missing);

        var failure = new NotSupportedException("constructor");
        CompiledStuntFactory.Register(typeof(TestGenerator).FullName!, assembly, typeof(Throwing),
            [typeof(Throwing)], new StuntConstructor(Type.EmptyTypes, _ => throw failure));

        Assert.Same(failure, Assert.Throws<NotSupportedException>(() =>
            factory.TryCreateStunt(assembly, typeof(Throwing), Type.EmptyTypes, [], out _)));
    }

    sealed class TestGenerator : Attribute { }
    interface IMissing { }
    sealed class Throwing { }
}
