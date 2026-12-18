using System;

namespace Stunts
{
    /// <summary>
    /// Wraps an <see cref="IStuntBehavior"/> with an additional <see cref="AppliesToHandler"/>
    /// scope predicate while preserving <see cref="ICloneable"/> and <c>SkipBehaviors</c> identity.
    /// </summary>
    sealed class ScopedBehavior : IStuntBehavior, ICloneable
    {
        readonly IStuntBehavior inner;
        readonly AppliesToHandler appliesTo;

        public ScopedBehavior(IStuntBehavior inner, AppliesToHandler appliesTo)
        {
            this.inner = inner ?? throw new ArgumentNullException(nameof(inner));
            this.appliesTo = appliesTo ?? throw new ArgumentNullException(nameof(appliesTo));
        }

        public IStuntBehavior Inner => inner;

        public AppliesToHandler Scope => appliesTo;

        public bool AppliesTo(IMethodInvocation invocation)
            => appliesTo(invocation) && inner.AppliesTo(invocation);

        public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
            => inner.Execute(invocation, next);

        public object Clone()
        {
            var cloned = inner is ICloneable cloneable
                ? cloneable.Clone() as IStuntBehavior
                    ?? throw new InvalidOperationException(ThisAssembly.Strings.CloneableBehaviorWrongType(inner.GetType()))
                : inner;

            return ReferenceEquals(cloned, inner) ? this : new ScopedBehavior(cloned, appliesTo);
        }

        public override string? ToString() => inner.ToString();

        public static IStuntBehavior Unwrap(IStuntBehavior behavior)
        {
            while (behavior is ScopedBehavior scoped)
                behavior = scoped.inner;

            return behavior;
        }
    }
}
