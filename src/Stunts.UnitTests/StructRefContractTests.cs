using System;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using Xunit;

namespace Stunts
{
    public class StructRefContractTests
    {
        static readonly Type[] Holders = [typeof(StructRef<>), typeof(SpanRef<>), typeof(ReadOnlySpanRef<>)];

        static bool IsHidden(MemberInfo member) =>
            member.GetCustomAttribute<EditorBrowsableAttribute>()?.State == EditorBrowsableState.Never;

        [Fact]
        public void HolderConstructorsAreHidden()
        {
            foreach (var holder in Holders)
            {
                var ctors = holder.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
                Assert.NotEmpty(ctors);
                Assert.All(ctors, c => Assert.True(IsHidden(c), $"{holder.Name} constructor"));
            }
        }

        [Fact]
        public void HolderInvalidateIsHidden()
        {
            foreach (var holder in Holders)
            {
                var methods = holder.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .Where(m => m.Name == "Invalidate").ToArray();
                Assert.NotEmpty(methods);
                Assert.All(methods, m => Assert.True(IsHidden(m), $"{holder.Name}.Invalidate"));
            }
        }

        [Fact]
        public void HolderValueIsHidden()
        {
            foreach (var holder in Holders)
            {
                var property = holder.GetProperty("Value", BindingFlags.Public | BindingFlags.Instance);
                Assert.NotNull(property);
                Assert.True(IsHidden(property), $"{holder.Name}.Value");
            }
        }

        [Fact]
        public void PointerRefStaysVisible()
        {
            var ctor = Assert.Single(typeof(PointerRef).GetConstructors());
            Assert.False(IsHidden(ctor));
            Assert.False(IsHidden(typeof(PointerRef).GetProperty("Value")!));
        }

        [Fact]
        public void ValueMutatesThroughRefWhileActive()
        {
            var number = 1;
            var holder = new StructRef<int>(ref number);

            holder.Value = 5;

            Assert.Equal(5, number);
            holder.Invalidate(ref number);
        }

        [Fact]
        public void ValueThrowsAfterInvalidate()
        {
            var number = 1;
            var holder = new StructRef<int>(ref number);
            holder.Invalidate(ref number);

            Assert.Throws<InvalidOperationException>(() => holder.Value);
        }
    }
}