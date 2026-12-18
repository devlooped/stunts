using System;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Stunts
{
    /// <summary>
    /// Provides cached member-metadata predicates and combinators for scoping
    /// <see cref="IStuntBehavior"/> registrations without inspecting runtime argument values.
    /// </summary>
    public static class AppliesTo
    {
        /// <summary>
        /// Matches regular method invocations, excluding constructors and property or event accessors.
        /// </summary>
        public static AppliesToHandler Methods { get; } = static invocation =>
            RequireInvocation(invocation).MethodBase is MethodInfo { IsSpecialName: false };

        /// <summary>
        /// Matches property and indexer getter or setter invocations (including <c>init</c> accessors).
        /// </summary>
        public static AppliesToHandler Properties { get; } = static invocation =>
            RequireInvocation(invocation).MethodBase is MethodInfo { IsSpecialName: true } info &&
            (HasAccessorPrefix(info.Name, "get_") || HasAccessorPrefix(info.Name, "set_"));

        /// <summary>
        /// Matches property and indexer getter invocations.
        /// </summary>
        public static AppliesToHandler PropertyGetters { get; } = static invocation =>
            RequireInvocation(invocation).MethodBase is MethodInfo { IsSpecialName: true } info &&
            HasAccessorPrefix(info.Name, "get_");

        /// <summary>
        /// Matches property and indexer setter invocations (including <c>init</c> accessors).
        /// </summary>
        public static AppliesToHandler PropertySetters { get; } = static invocation =>
            RequireInvocation(invocation).MethodBase is MethodInfo { IsSpecialName: true } info &&
            HasAccessorPrefix(info.Name, "set_");

        /// <summary>
        /// Matches event <c>add</c> and <c>remove</c> accessor invocations.
        /// </summary>
        public static AppliesToHandler Events { get; } = static invocation =>
            RequireInvocation(invocation).MethodBase is MethodInfo { IsSpecialName: true } info &&
            (HasAccessorPrefix(info.Name, "add_") || HasAccessorPrefix(info.Name, "remove_"));

        /// <summary>
        /// Matches all invocations except constructors.
        /// </summary>
        public static AppliesToHandler ExcludingConstructors { get; } = static invocation =>
            !RequireInvocation(invocation).MethodBase.IsConstructor;

        /// <summary>
        /// Matches invocations whose return type is <see cref="System.Threading.Tasks.Task"/>,
        /// <see cref="System.Threading.Tasks.Task{TResult}"/>,
        /// <see cref="System.Threading.Tasks.ValueTask"/>, or
        /// <see cref="System.Threading.Tasks.ValueTask{TResult}"/>.
        /// </summary>
        public static AppliesToHandler Awaitables { get; } = static invocation =>
            AsyncRegistry.GetAwaitableType(RequireInvocation(invocation).MethodBase) != null;

        /// <summary>
        /// Matches invocations whose return type is <c>System.Collections.Generic.IAsyncEnumerable&lt;T&gt;</c>.
        /// </summary>
        public static AppliesToHandler AsyncStreams { get; } = static invocation =>
            IsAsyncStream(RequireInvocation(invocation).MethodBase);

        /// <summary>
        /// Matches invocations whose <see cref="IMethodInvocation.ContractType"/> is
        /// <typeparamref name="T"/> or a base interface or base class inherited by
        /// <typeparamref name="T"/> (excluding <see cref="object"/> unless <typeparamref name="T"/> is <see cref="object"/>).
        /// </summary>
        /// <typeparam name="T">The contract interface, base class, or delegate type to match.</typeparam>
        public static AppliesToHandler Contract<T>() => ContractPredicate<T>.Handler;

        /// <summary>
        /// Matches invocations where an attribute of type <typeparamref name="T"/> is defined
        /// on the invoked member (including its owning property or event for accessors) or on
        /// <see cref="IMethodInvocation.ContractType"/>, with inheritance enabled.
        /// </summary>
        /// <typeparam name="T">The attribute type to look for.</typeparam>
        public static AppliesToHandler Attribute<T>() where T : Attribute => AttributePredicate<T>.Handler;

        /// <summary>
        /// Returns a predicate that matches when both <paramref name="first"/> and
        /// <paramref name="second"/> return <see langword="true"/>, short-circuiting on <see langword="false"/>.
        /// </summary>
        /// <param name="first">The first predicate to evaluate.</param>
        /// <param name="second">The second predicate to evaluate.</param>
        /// <exception cref="ArgumentNullException"><paramref name="first"/> or <paramref name="second"/> is <see langword="null"/>.</exception>
        public static AppliesToHandler And(this AppliesToHandler first, AppliesToHandler second)
        {
            if (first == null)
                throw new ArgumentNullException(nameof(first));
            if (second == null)
                throw new ArgumentNullException(nameof(second));

            return invocation => first(invocation) && second(invocation);
        }

        /// <summary>
        /// Returns a predicate that matches when either <paramref name="first"/> or
        /// <paramref name="second"/> returns <see langword="true"/>, short-circuiting on <see langword="true"/>.
        /// </summary>
        /// <param name="first">The first predicate to evaluate.</param>
        /// <param name="second">The second predicate to evaluate.</param>
        /// <exception cref="ArgumentNullException"><paramref name="first"/> or <paramref name="second"/> is <see langword="null"/>.</exception>
        public static AppliesToHandler Or(this AppliesToHandler first, AppliesToHandler second)
        {
            if (first == null)
                throw new ArgumentNullException(nameof(first));
            if (second == null)
                throw new ArgumentNullException(nameof(second));

            return invocation => first(invocation) || second(invocation);
        }

        /// <summary>
        /// Returns a predicate that negates <paramref name="predicate"/>.
        /// </summary>
        /// <param name="predicate">The predicate to negate.</param>
        /// <exception cref="ArgumentNullException"><paramref name="predicate"/> is <see langword="null"/>.</exception>
        public static AppliesToHandler Not(this AppliesToHandler predicate)
        {
            if (predicate == null)
                throw new ArgumentNullException(nameof(predicate));

            return invocation => !predicate(invocation);
        }

        static IMethodInvocation RequireInvocation(IMethodInvocation invocation)
            => invocation ?? throw new ArgumentNullException(nameof(invocation));

        internal static bool HasAccessorPrefix(string name, string prefix)
        {
            var start = name.LastIndexOf('.') + 1;
            return name.Length - start >= prefix.Length &&
                string.CompareOrdinal(name, start, prefix, 0, prefix.Length) == 0;
        }

        static bool IsAsyncStream(MethodBase method)
        {
            if (method is not MethodInfo info)
                return false;

            var returnType = info.ReturnType;
            if (!returnType.IsInterface || !returnType.IsGenericType || returnType.IsByRef)
                return false;

#if NET8_0_OR_GREATER
            return returnType.GetGenericTypeDefinition() == typeof(System.Collections.Generic.IAsyncEnumerable<>);
#else
            var definition = returnType.GetGenericTypeDefinition();
            return definition.Namespace == "System.Collections.Generic"
                && definition.Name == "IAsyncEnumerable`1";
#endif
        }

        static class ContractPredicate<T>
        {
            public static readonly AppliesToHandler Handler = static invocation =>
            {
                if (invocation == null)
                    throw new ArgumentNullException(nameof(invocation));

                var contract = invocation.ContractType;
                return contract != null &&
                    (contract == typeof(T) || (contract != typeof(object) && contract.IsAssignableFrom(typeof(T))));
            };
        }

        static class AttributePredicate<T> where T : Attribute
        {
            static readonly object TrueBox = true;
            static readonly object FalseBox = false;
            static readonly ConditionalWeakTable<MethodBase, object> memberCache = new();
            static readonly ConditionalWeakTable<Type, object> contractCache = new();

            public static readonly AppliesToHandler Handler = static invocation =>
            {
                if (invocation == null)
                    throw new ArgumentNullException(nameof(invocation));

                if (ReferenceEquals(
                    memberCache.GetValue(invocation.MethodBase, static method => HasMemberAttribute(method) ? TrueBox : FalseBox),
                    TrueBox))
                    return true;

                var contract = invocation.ContractType;
                if (contract == null)
                    return false;

                return ReferenceEquals(
                    contractCache.GetValue(contract, static type => System.Attribute.IsDefined(type, typeof(T), inherit: true) ? TrueBox : FalseBox),
                    TrueBox);
            };

            static bool HasMemberAttribute(MethodBase method)
            {
                if (System.Attribute.IsDefined(method, typeof(T), inherit: true))
                    return true;

                var associated = MethodMetadata.Get(method).AssociatedMember;
                return associated != null && System.Attribute.IsDefined(associated, typeof(T), inherit: true);
            }
        }
    }
}
