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

    [Fact]
    public void FallsBackToTheDynamicFactoryWithoutARegistration()
    {
        var assembly = typeof(CompiledStuntFactoryTests).Assembly;
        var factory = new CompiledStuntFactory();
        Assert.False(factory.TryCreateStunt(assembly, typeof(IUnregistered), [typeof(IDisposable)], [], out _));

        var stunt = factory.CreateStunt(assembly, typeof(IUnregistered), [typeof(IDisposable)], []);

        Assert.True(stunt.GetType().Assembly.IsDynamic);
        Assert.IsAssignableFrom<IUnregistered>(stunt);
        Assert.IsAssignableFrom<IDisposable>(stunt);
        Assert.IsAssignableFrom<IStunt>(stunt);

        var handler = Assert.IsType<UnregisteredHandler>(factory.CreateStunt(assembly, typeof(UnregisteredHandler), [], []));
        Assert.IsAssignableFrom<IStunt>(handler.Target);
    }

    [Fact]
    public void AGeneratorWithItsOwnAttributeDoesNotFallBack()
        => Assert.Throws<NotSupportedException>(() => new CompiledStuntFactory(typeof(TestGenerator)).CreateStunt(
            typeof(CompiledStuntFactoryTests).Assembly, typeof(IUnregistered), [], []));

    [Fact]
    public void RegisterResolver_ValidatesArguments()
    {
        var assembly = typeof(CompiledStuntFactoryTests).Assembly;
        Action<ulong> resolver = static _ => { };

        Assert.Throws<ArgumentNullException>(() => CompiledStuntFactory.RegisterResolver((System.Reflection.Assembly)null!, resolver));
        Assert.Throws<ArgumentNullException>(() => CompiledStuntFactory.RegisterResolver(assembly, null!));
        Assert.Throws<ArgumentNullException>(() => CompiledStuntFactory.RegisterResolver((string)null!, resolver));
        Assert.Throws<ArgumentNullException>(() => CompiledStuntFactory.RegisterResolver("SomeAssembly", null!));
        Assert.Throws<ArgumentNullException>(() => CompiledStuntFactory.RegisterResolver(null!, assembly, resolver));
        Assert.Throws<ArgumentNullException>(() => CompiledStuntFactory.RegisterResolver("Gen", (System.Reflection.Assembly)null!, resolver));
        Assert.Throws<ArgumentNullException>(() => CompiledStuntFactory.RegisterResolver("Gen", assembly, null!));
        Assert.Throws<ArgumentNullException>(() => CompiledStuntFactory.RegisterResolver(null!, "SomeAssembly", resolver));
        Assert.Throws<ArgumentNullException>(() => CompiledStuntFactory.RegisterResolver("Gen", (string)null!, resolver));
        Assert.Throws<ArgumentNullException>(() => CompiledStuntFactory.RegisterResolver("Gen", "SomeAssembly", null!));
    }

    [Fact]
    public void RegisterResolver_ResolvesLazilyAndCachesOrderInsensitiveTypes()
    {
        var assembly = typeof(CompiledStuntFactoryTests).Assembly;
        var generator = typeof(LazyGenerator).FullName!;
        var expectedHash = CompiledStuntFactory.TypeHash.Compute(typeof(IAlpha)) ^ CompiledStuntFactory.TypeHash.Compute(typeof(IBeta));
        var resolverCalls = 0;

        CompiledStuntFactory.RegisterResolver(generator, assembly, hash =>
        {
            resolverCalls++;
            if (hash == expectedHash)
            {
                CompiledStuntFactory.Register(generator, assembly, typeof(AlphaBetaProxy),
                    [typeof(IAlpha), typeof(IBeta)],
                    new StuntConstructor(Type.EmptyTypes, static _ => new AlphaBetaProxy()));
            }
        });

        Assert.Equal(0, resolverCalls);

        var factory = new CompiledStuntFactory(typeof(LazyGenerator));
        // Lookup in reversed interface order still matches the XOR hash and registers once.
        var first = factory.CreateStunt(assembly, typeof(IBeta), [typeof(IAlpha)], []);
        Assert.IsType<AlphaBetaProxy>(first);
        Assert.Equal(1, resolverCalls);

        // Subsequent lookups (original order, reversed order, duplicate interface) hit cache without invoking resolver.
        Assert.IsType<AlphaBetaProxy>(factory.CreateStunt(assembly, typeof(IAlpha), [typeof(IBeta)], []));
        Assert.IsType<AlphaBetaProxy>(factory.CreateStunt(assembly, typeof(IBeta), [typeof(IBeta), typeof(IAlpha)], []));
        Assert.Equal(1, resolverCalls);

        // Unrelated generator does not see LazyGenerator's resolver.
        var otherFactory = new CompiledStuntFactory(typeof(OtherGenerator));
        Assert.False(otherFactory.TryCreateStunt(assembly, typeof(IAlpha), [typeof(IBeta)], [], out _));
        Assert.Equal(1, resolverCalls);
    }

    [Fact]
    public void RegisterResolver_HandlesHashCollisionByExactTypeSet()
    {
        var assembly = typeof(CompiledStuntFactoryTests).Assembly;
        var generator = typeof(CollisionGenerator).FullName!;
        var hashA = CompiledStuntFactory.TypeHash.Compute(typeof(IAlpha));

        // Simulate a 64-bit hash collision where one case registers both types.
        CompiledStuntFactory.RegisterResolver(generator, assembly, hash =>
        {
            if (hash == hashA)
            {
                CompiledStuntFactory.Register(generator, assembly, typeof(AlphaProxy),
                    [typeof(IAlpha)],
                    new StuntConstructor(Type.EmptyTypes, static _ => new AlphaProxy()));
                CompiledStuntFactory.Register(generator, assembly, typeof(BetaProxy),
                    [typeof(IBeta)],
                    new StuntConstructor(Type.EmptyTypes, static _ => new BetaProxy()));
            }
        });

        var factory = new CompiledStuntFactory(typeof(CollisionGenerator));
        Assert.IsType<AlphaProxy>(factory.CreateStunt(assembly, typeof(IAlpha), Type.EmptyTypes, []));
        Assert.IsType<BetaProxy>(factory.CreateStunt(assembly, typeof(IBeta), Type.EmptyTypes, []));
        Assert.False(factory.TryCreateStunt(assembly, typeof(IMissing), Type.EmptyTypes, [], out _));
    }

    [Fact]
    public void RegisterResolver_SupportsMultipleResolversPerAssemblyName()
    {
        var assembly = typeof(CompiledStuntFactoryTests).Assembly;
        var name = assembly.GetName().Name!;
        var generator = typeof(MultiResolverGenerator).FullName!;
        var hashAlpha = CompiledStuntFactory.TypeHash.Compute(typeof(IAlpha));
        var hashBeta = CompiledStuntFactory.TypeHash.Compute(typeof(IBeta));

        CompiledStuntFactory.RegisterResolver(generator, name, hash =>
        {
            if (hash == hashAlpha)
            {
                CompiledStuntFactory.Register(generator, name, typeof(AlphaProxy),
                    [typeof(IAlpha)],
                    new StuntConstructor(Type.EmptyTypes, static _ => new AlphaProxy()));
            }
        });

        CompiledStuntFactory.RegisterResolver(generator, name, hash =>
        {
            if (hash == hashBeta)
            {
                CompiledStuntFactory.Register(generator, name, typeof(BetaProxy),
                    [typeof(IBeta)],
                    new StuntConstructor(Type.EmptyTypes, static _ => new BetaProxy()));
            }
        });

        var factory = new CompiledStuntFactory(typeof(MultiResolverGenerator));
        Assert.IsType<AlphaProxy>(factory.CreateStunt(assembly, typeof(IAlpha), Type.EmptyTypes, []));
        Assert.IsType<BetaProxy>(factory.CreateStunt(assembly, typeof(IBeta), Type.EmptyTypes, []));
    }

    sealed class TestGenerator : Attribute { }
    sealed class LazyGenerator : Attribute { }
    sealed class OtherGenerator : Attribute { }
    sealed class CollisionGenerator : Attribute { }
    sealed class MultiResolverGenerator : Attribute { }
    public interface IUnregistered { }
    public delegate int UnregisteredHandler(int value);
    interface IMissing { }
    interface IAlpha { }
    interface IBeta { }
    sealed class Throwing { }
    sealed class AlphaProxy : IAlpha { }
    sealed class BetaProxy : IBeta { }
    sealed class AlphaBetaProxy : IAlpha, IBeta { }
}
