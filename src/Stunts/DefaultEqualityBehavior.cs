using System.Reflection;
using System.Runtime.CompilerServices;

namespace Stunts
{
    /// <summary>
    /// A <see cref="IStuntBehavior"/> that implements a stunt's 
    /// <c>GetHashCode</c> and <c>Equals</c> using <see cref="object.GetHashCode"/> 
    /// and <see cref="object.ReferenceEquals(object, object)"/> respectively.
    /// </summary>
    public sealed class DefaultEqualityBehavior : IStuntBehavior
    {
        /// <summary>
        /// Returns <see langword="true"/> when the invoked member is <see cref="object.GetHashCode"/>
        /// or <see cref="object.Equals(object)"/> (or an override thereof).
        /// </summary>
        public bool AppliesTo(IMethodInvocation invocation)
            => IsObjectGetHashCode(invocation.MethodBase) || IsObjectEquals(invocation.MethodBase);

        /// <summary>
        /// Implements the <see cref="object.GetHashCode"/> and <see cref="object.Equals(object)"/> 
        /// methods.
        /// </summary>
        public IMethodReturn Execute(IMethodInvocation invocation, ExecuteHandler next)
        {
            if (IsObjectGetHashCode(invocation.MethodBase))
                return invocation.CreateValueReturn(RuntimeHelpers.GetHashCode(invocation.Target), invocation.Arguments);
            if (IsObjectEquals(invocation.MethodBase))
                return invocation.CreateValueReturn(ReferenceEquals(invocation.Target, invocation.Arguments.GetValue(0)), invocation.Arguments);

            return next.Invoke(invocation, next);
        }

        static bool IsObjectGetHashCode(MethodBase method)
            => method is MethodInfo info
                && info.Name == nameof(GetHashCode)
                && !info.IsGenericMethod
                && info.GetBaseDefinition().DeclaringType == typeof(object);

        static bool IsObjectEquals(MethodBase method)
            => method is MethodInfo info
                && info.Name == nameof(Equals)
                && !info.IsGenericMethod
                && info.GetBaseDefinition().DeclaringType == typeof(object);
    }
}