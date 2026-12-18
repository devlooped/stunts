using System;
using System.Collections.Generic;
using System.Reflection;

namespace Stunts
{
    /// <summary>
    /// Represents a method invocation.
    /// </summary>
    public interface IMethodInvocation : IEquatable<IMethodInvocation>
    {
        /// <summary>
        /// The arguments of the method invocation.
        /// </summary>
        IArgumentCollection Arguments { get; }

        /// <summary>
        /// An arbitrary property bag used during the invocation.
        /// </summary>
        IDictionary<string, object> Context { get; }

        /// <summary>
        /// The interface or class declaring the member, the delegate type for a delegate
        /// invocation, or <see langword="null"/> for a constructor.
        /// </summary>
        Type? ContractType { get; }

        /// <summary>
        /// The runtime method being invoked.
        /// </summary>
        MethodBase MethodBase { get; }

        /// <summary>
        /// The stunt object that was the target of the method invocation.
        /// </summary>
        object Target { get; }

        /// <summary>
        /// Behaviors in the pipeline that should be skipped during this invocation.
        /// </summary>
        ISet<Type> SkipBehaviors { get; }

        /// <summary>
        /// Whether <see cref="Invoke"/> runs a member body when the target is the stunt.
        /// </summary>
        /// <remarks>
        /// A class member's invoker calls the base body for the stunt, and so does the invoker of an
        /// interface member with a default implementation. An abstract member and an interface member
        /// without a default implementation have no body: this is <see langword="false"/>, and
        /// <see cref="Invoke"/> throws <see cref="NotImplementedException"/> for the stunt while it
        /// still runs the member on any other instance.
        /// </remarks>
        bool HasImplementation { get; }

        /// <summary>
        /// Invokes the underlying implementation of the method, if <see cref="HasImplementation"/> 
        /// is <see langword="true"/>, optionally overriding the arguments passed to that invocation.
        /// </summary>
        /// <param name="arguments">Ordered list of all arguments to the method invocation, including ref/out arguments.
        /// If not provided, the arguments from the invocation will be used.</param>
        /// <returns>The <see cref="IMethodReturn"/> for the current invocation.</returns>
        /// <exception cref="NotImplementedException">The current method invocation does not have a 
        /// base implementation. In other words, it's either abstract or a member of an interface (with 
        /// no target implementation).</exception>
        IMethodReturn CreateInvokeReturn(IArgumentCollection? arguments = null);

        /// <summary>
        /// Invokes this member on <paramref name="target"/>.
        /// </summary>
        /// <param name="target">The instance that receives the call. The stunt runs its base body, or throws when the member has none. Any other instance runs the member on that instance.</param>
        /// <returns>The result of the call.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="target"/> is <see langword="null"/>.</exception>
        /// <exception cref="NotImplementedException">The invoker has no body for <paramref name="target"/>.</exception>
        IMethodReturn Invoke(object target);

        /// <summary>
        /// Creates the method invocation return that ends the current invocation by providing 
        /// the optional return value (for non-void methods) and all argument values, including 
        /// ref/out arguments.
        /// </summary>
        /// <param name="returnValue">Optional return value from the method invocation. <see langword="null"/> for <see langword="void"/> methods.</param>
        /// <param name="arguments">Ordered list of all arguments to the method invocation, including ref/out arguments. Pass <see cref="Arguments"/> to keep the current arguments, or pass a typed <c>default(T)</c> (such as <c>default(string?)</c>) to the generic extension overload for a <see langword="null"/> output.</param>
        /// <returns>The <see cref="IMethodReturn"/> for the current invocation.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="arguments"/> is <see langword="null"/>. Pass <see cref="Arguments"/> to keep the current arguments, or pass a typed <c>default(T)</c> for a <see langword="null"/> output.</exception>
        IMethodReturn CreateValueReturn(object? returnValue, IArgumentCollection arguments);

        /// <summary>
        /// Creates a method invocation return that represents 
        /// a thrown exception.
        /// </summary>
        /// <param name="exception">The exception to throw from the method invocation.</param>
        /// <returns>The <see cref="IMethodReturn"/> for the current invocation.</returns>
        IMethodReturn CreateExceptionReturn(Exception exception);
    }
}