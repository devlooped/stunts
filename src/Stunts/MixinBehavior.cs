using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Stunts
{
    /// <summary>
    /// Forwards invocations declared on <typeparamref name="TContract"/> (and its inherited
    /// interfaces) to a dedicated target instance or lazy factory.
    /// </summary>
    /// <typeparam name="TContract">The interface contract handled by this mixin.</typeparam>
    /// <remarks>
    /// Matching uses <see cref="IMethodInvocation.ContractType"/> without instantiating a lazy
    /// factory: members declared on <typeparamref name="TContract"/> or any interface it inherits
    /// route to the mixin target, while members declared on derived interfaces, unrelated
    /// interfaces, base classes, <see cref="object"/>, or constructors fall through to the rest
    /// of the pipeline.
    /// <para>
    /// Forwarding uses the invocation's own typed invoker (<see cref="IMethodInvocation.Invoke(object)"/>),
    /// requiring no reflection on compiled stunts (Native AOT safe).
    /// </para>
    /// </remarks>
    public sealed class MixinBehavior<TContract> : IStuntBehavior, IDirectRoutingBehavior
        where TContract : class
    {
        readonly TargetBehavior target;

        /// <summary>
        /// Forwards <typeparamref name="TContract"/> calls to <paramref name="target"/>, including disposal
        /// when <typeparamref name="TContract"/> inherits <see cref="IDisposable"/> or <c>IAsyncDisposable</c>.
        /// </summary>
        /// <exception cref="ArgumentException"><typeparamref name="TContract"/> is not an interface.</exception>
        /// <exception cref="ArgumentNullException"><paramref name="target"/> is <see langword="null"/>.</exception>
        public MixinBehavior(TContract target)
            : this(target, forwardDispose: true)
        {
        }

        /// <summary>
        /// Forwards <typeparamref name="TContract"/> calls to <paramref name="target"/>, optionally consuming
        /// disposal calls instead of forwarding them.
        /// </summary>
        /// <param name="target">The instance implementing <typeparamref name="TContract"/>.</param>
        /// <param name="forwardDispose">
        /// <see langword="true"/> to forward parameterless <see cref="IDisposable.Dispose"/> and
        /// <c>IAsyncDisposable.DisposeAsync</c> to <paramref name="target"/>; <see langword="false"/>
        /// to complete them without invoking <paramref name="target"/>.
        /// </param>
        /// <exception cref="ArgumentException"><typeparamref name="TContract"/> is not an interface.</exception>
        /// <exception cref="ArgumentNullException"><paramref name="target"/> is <see langword="null"/>.</exception>
        public MixinBehavior(TContract target, bool forwardDispose)
        {
            ValidateContract();
            if (target == null)
                throw new ArgumentNullException(nameof(target));

            this.target = new TargetBehavior(target, forwardDispose);
        }

        /// <summary>
        /// Forwards <typeparamref name="TContract"/> calls to the instance <paramref name="factory"/> returns
        /// on the first matching call, synchronizing creation with disposal.
        /// </summary>
        /// <exception cref="ArgumentException"><typeparamref name="TContract"/> is not an interface.</exception>
        /// <exception cref="ArgumentNullException"><paramref name="factory"/> is <see langword="null"/>.</exception>
        public MixinBehavior(Func<TContract?> factory)
            : this(factory, forwardDispose: true)
        {
        }

        /// <summary>
        /// Forwards <typeparamref name="TContract"/> calls to the instance <paramref name="factory"/> returns
        /// on the first matching call, optionally consuming disposal calls instead of forwarding them.
        /// </summary>
        /// <param name="factory">Creates the mixin target on the first matching call.</param>
        /// <param name="forwardDispose">
        /// <see langword="true"/> to forward parameterless <see cref="IDisposable.Dispose"/> and
        /// <c>IAsyncDisposable.DisposeAsync</c> to the created target (or complete without creating
        /// it if it has not been materialized yet); <see langword="false"/> to complete them without
        /// invoking <paramref name="factory"/> or disposing the target.
        /// </param>
        /// <exception cref="ArgumentException"><typeparamref name="TContract"/> is not an interface.</exception>
        /// <exception cref="ArgumentNullException"><paramref name="factory"/> is <see langword="null"/>.</exception>
        public MixinBehavior(Func<TContract?> factory, bool forwardDispose)
        {
            ValidateContract();
            if (factory == null)
                throw new ArgumentNullException(nameof(factory));

            target = new TargetBehavior(() => factory(), forwardDispose);
        }

        /// <summary>
        /// Gets whether the mixin target has been created (whether the factory has already run).
        /// </summary>
        public bool IsTargetCreated => target.IsTargetCreated;

        bool IDirectRoutingBehavior.IsFixedDirectRouting => target.FixedTarget != null;

        object? IDirectRoutingBehavior.FixedTarget => target.FixedTarget;

        Type? IDirectRoutingBehavior.SingleInterfaceContract => typeof(TContract);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        bool IDirectRoutingBehavior.TryResolveDirectContract(Type contractType, out object? resolved)
        {
            if (target.FixedTarget != null && MatchesContract(contractType))
            {
                resolved = target.FixedTarget;
                return true;
            }

            resolved = null;
            return false;
        }

        /// <summary>
        /// Gets the mixin target if it has already been created and is not <see langword="null"/>,
        /// without invoking a lazy factory.
        /// </summary>
        /// <param name="target">The created target instance when this method returns <see langword="true"/>; otherwise <see langword="null"/>.</param>
        /// <returns><see langword="true"/> when a non-null target is already available; otherwise <see langword="false"/>.</returns>
        public bool TryGetTarget([NotNullWhen(true)] out TContract? target)
        {
            if (this.target.TryGetTarget(out var value))
            {
                target = (TContract)value;
                return true;
            }

            target = null;
            return false;
        }

        /// <summary>
        /// Returns <see langword="true"/> when <see cref="IMethodInvocation.ContractType"/> is an interface
        /// assignable from <typeparamref name="TContract"/>, without instantiating a lazy factory.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool AppliesTo(IMethodInvocation invocation)
            => MatchesContract(invocation.ContractType);

        /// <summary>
        /// Invokes the member on the mixin target, or falls through to <paramref name="next"/> if a lazy
        /// factory returns <see langword="null"/>.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
            => target.Execute(invocation, next);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool MatchesContract(Type? contract)
            => contract != null && (contract == typeof(TContract) || (contract.IsInterface && contract.IsAssignableFrom(typeof(TContract))));

        static void ValidateContract()
        {
            if (!typeof(TContract).IsInterface)
                throw new ArgumentException(
                    ThisAssembly.Strings.MixinContractMustBeInterface(CSharpTypeName.Format(typeof(TContract))));
        }
    }
}
