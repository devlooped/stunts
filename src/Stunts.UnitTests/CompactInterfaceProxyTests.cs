using System;
using Xunit;

namespace Stunts.UnitTests
{
    public class CompactInterfaceProxyTests
    {
        [Fact]
        public void CompiledStuntFactory_GenericRegister_PropagatesCtorExceptionsAndRejectsArgs()
        {
            var assembly = typeof(CompactInterfaceProxyTests).Assembly;
            var gen = typeof(GenericRegAttr).FullName!;
            CompiledStuntFactory.Register<ISample, SampleStunt>(gen, assembly, static () => new SampleStunt());
            CompiledStuntFactory.Register<IThrowing, ThrowingStunt>(gen, assembly, static () => new ThrowingStunt());

            var factory = new CompiledStuntFactory(typeof(GenericRegAttr));
            var instance = factory.CreateStunt(assembly, typeof(ISample), Type.EmptyTypes, Array.Empty<object?>());
            Assert.IsType<SampleStunt>(instance);

            Assert.Throws<MissingMethodException>(() =>
                factory.CreateStunt(assembly, typeof(ISample), Type.EmptyTypes, new object?[] { 123 }));

            Assert.Throws<InvalidOperationException>(() =>
                factory.CreateStunt(assembly, typeof(IThrowing), Type.EmptyTypes, Array.Empty<object?>()));
        }

        public interface ISample { int Echo(int value); }
        public interface IThrowing { }
        sealed class SampleStunt : ISample { public int Echo(int value) => value; }
        sealed class ThrowingStunt : IThrowing { public ThrowingStunt() => throw new InvalidOperationException("ctor-boom"); }
        sealed class GenericRegAttr : Attribute { }
    }
}
