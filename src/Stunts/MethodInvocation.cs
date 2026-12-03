using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace Stunts
{
    /// <summary>
    /// Default implementation of <see cref="IMethodInvocation"/>.
    /// </summary>
    public sealed partial class MethodInvocation : IEquatable<MethodInvocation>, IMethodInvocation
    {
        readonly InvokeHandler implementation;
        Dictionary<string, object>? context;
        HashSet<Type>? skipBehaviors;

        /// <summary>
        /// Initializes the <see cref="MethodInvocation"/> for a method that has no parameters.
        /// </summary>
        /// <param name="target">The target object where the invocation is being performed.</param>
        /// <param name="method">The method being invoked.</param>
        public MethodInvocation(object target, MethodBase method)
            : this(target, method, ArgumentCollection.Empty)
        {
        }

        /// <summary>
        /// Initializes the <see cref="MethodInvocation"/> with the given parameters.
        /// </summary>
        /// <param name="target">The target object where the invocation is being performed.</param>
        /// <param name="method">The method being invoked.</param>
        /// <param name="arguments">The arguments of the method invocation.</param>
        public MethodInvocation(object target, MethodBase method, IArgumentCollection arguments)
        {
            // TODO: validate that arguments length and type match the method info?
            Target = target ?? throw new ArgumentNullException(nameof(target));
            MethodBase = method ?? throw new ArgumentNullException(nameof(method));
            Arguments = arguments ?? throw new ArgumentNullException(nameof(arguments));

            var paramCount = MethodMetadata.Get(method).Parameters.Length;
            if (paramCount != Arguments.Count)
                throw new TargetParameterCountException(ThisAssembly.Strings.MethodArgumentsMismatch(method.Name, paramCount, Arguments.Count));

            implementation = (_, call) => throw new NotImplementedException(ThisAssembly.Strings.NotImplemented(call.ToString()));
        }

        /// <summary>
        /// Initializes the <see cref="MethodInvocation"/> with the given parameters.
        /// </summary>
        /// <param name="target">The target object where the invocation is being performed.</param>
        /// <param name="method">The method being invoked.</param>
        /// <param name="implementation">Delegate that invokes the member on a target.</param>
        public MethodInvocation(object target, MethodBase method, InvokeHandler implementation)
            : this(target, method, implementation, ArgumentCollection.Empty)
        {
        }

        /// <summary>
        /// Initializes the <see cref="MethodInvocation"/> with the given parameters.
        /// </summary>
        /// <param name="target">The target object where the invocation is being performed.</param>
        /// <param name="method">The method being invoked.</param>
        /// <param name="implementation">Delegate that invokes the member on a target.</param>
        /// <param name="arguments">The arguments of the method invocation.</param>
        public MethodInvocation(object target, MethodBase method, InvokeHandler implementation, IArgumentCollection arguments)
            : this(target, method, implementation, arguments, true)
        {
        }

        /// <summary>
        /// Initializes the <see cref="MethodInvocation"/> with the given parameters.
        /// </summary>
        /// <param name="target">The target object where the invocation is being performed.</param>
        /// <param name="method">The method being invoked.</param>
        /// <param name="implementation">Delegate that invokes the member on a target.</param>
        /// <param name="arguments">The arguments of the method invocation.</param>
        /// <param name="hasImplementation">Whether <paramref name="implementation"/> runs a member body when the
        /// target is the stunt. Pass <see langword="false"/> for an abstract member or an interface member without
        /// a default implementation, whose <paramref name="implementation"/> only runs the member on other instances.</param>
        public MethodInvocation(object target, MethodBase method, InvokeHandler implementation, IArgumentCollection arguments, bool hasImplementation)
        {
            // TODO: validate that arguments length and type match the method info?
            Target = target ?? throw new ArgumentNullException(nameof(target));
            MethodBase = method ?? throw new ArgumentNullException(nameof(method));
            Arguments = arguments ?? throw new ArgumentNullException(nameof(arguments));

            var paramCount = MethodMetadata.Get(method).Parameters.Length;
            if (paramCount != Arguments.Count)
                throw new TargetParameterCountException(ThisAssembly.Strings.MethodArgumentsMismatch(method.Name, paramCount, Arguments.Count));

            this.implementation = implementation ?? throw new ArgumentNullException(nameof(implementation));
            HasImplementation = hasImplementation;
        }

        /// <inheritdoc />
        public IArgumentCollection Arguments { get; }

        /// <inheritdoc />
        public IDictionary<string, object> Context => context ??= new Dictionary<string, object>();

        /// <inheritdoc />
        public MethodBase MethodBase { get; }

        /// <inheritdoc />
        public object Target { get; }

        /// <inheritdoc />
        public ISet<Type> SkipBehaviors => skipBehaviors ??= new HashSet<Type>();

        internal bool HasSkipBehaviors => skipBehaviors != null && skipBehaviors.Count > 0;

        /// <inheritdoc />
        public bool HasImplementation { get; }

        /// <inheritdoc />
        public IMethodReturn CreateExceptionReturn(Exception exception)
            => new MethodReturn(this, exception);

        /// <inheritdoc />
        public IMethodReturn CreateValueReturn(object? returnValue, IArgumentCollection arguments)
            => new MethodReturn(this, returnValue, arguments ?? Arguments);

        /// <inheritdoc />
        public IMethodReturn CreateInvokeReturn(IArgumentCollection? arguments = null)
            => implementation.Invoke(Target, arguments == null ? this : new MethodInvocation(Target, MethodBase, arguments));

        /// <inheritdoc />
        public IMethodReturn Invoke(object target)
        {
            if (target == null)
                throw new ArgumentNullException(nameof(target));

            return implementation.Invoke(target, this);
        }

        /// <summary>
        /// Gets a friendly representation of the invocation.
        /// </summary>
        /// <devdoc>
        /// We don't want to optimize code coverage for this since it's a debugger aid only. 
        /// Annotating this method with DebuggerNonUserCode achieves that.
        /// No actual behavior depends on these strings.
        /// </devdoc>
        [ExcludeFromCodeCoverage]
        [DebuggerNonUserCode]
        public override string ToString()
        {
            var result = new StringBuilder();
            if (MethodBase is MethodInfo info)
            {
                if (info.ReturnType != typeof(void))
                    result.Append(info.ReturnType.GetDisplayName()).Append(" ");
                else
                    result.Append("void ");
            }

            var isevent = false;

            if (MethodBase.IsSpecialName)
            {
                if (MethodBase.Name.Equals("get_Item", StringComparison.Ordinal) ||
                    MethodBase.Name.Equals("set_Item", StringComparison.Ordinal))
                {
                    result.Append("this");
                }
                else if (MethodBase.Name.StartsWith("get_", StringComparison.Ordinal))
                {
                    result.Append(MethodBase.Name.Substring(4));
                }
                else if (MethodBase.Name.StartsWith("set_", StringComparison.Ordinal))
                {
                    result.Append(MethodBase.Name.Substring(4));
                    result.Append(" = ").Append(Arguments.GetValue(0)?.ToString() ?? "null");
                }
                else if (MethodBase.Name.StartsWith("add_", StringComparison.Ordinal))
                {
                    isevent = true;
                    result.Append(MethodBase.Name.Substring(4) + " += ");
                }
                else if (MethodBase.Name.StartsWith("remove_", StringComparison.Ordinal))
                {
                    isevent = true;
                    result.Append(MethodBase.Name.Substring(7) + " -= ");
                }
            }
            else
            {
                result.Append(MethodBase.Name);
            }

            if (MethodBase.IsGenericMethod)
            {
                var generic = ((MethodInfo)MethodBase).GetGenericMethodDefinition();
                result
                    .Append("<")
                    .Append(string.Join(", ", generic.GetGenericArguments().Select(TypeName)))
                    .Append(">");
            }

            // TODO: render indexer arguments?
            if (!MethodBase.IsSpecialName)
            {
                return result
                    .Append("(")
                    .Append(Arguments.ToString())
                    .Append(")")
                    .ToString();
            }
            else if (MethodBase.Name == "get_Item" || MethodBase.Name == "set_Item")
            {
                return result
                    .Append("[")
                    .Append(Arguments.ToString())
                    .Append("]")
                    .ToString();
            }
            else if (isevent)
            {
                var handler = Arguments.Count > 0 ? Arguments.GetValue(0) as Delegate : null;
                return result
                    .Append(handler?.GetMethodInfo().Name ?? "null")
                    .ToString();
            }

            return result.ToString();
        }

        [DebuggerNonUserCode]
        [ExcludeFromCodeCoverage]
        string TypeName(Type type) => type.Name;

        #region Equality

        /// <summary>
        /// Tests the current invocation against another for equality, taking into account the target object 
        /// for reference equality, the object equality of both <see cref="MethodBase"/> and the sequence and 
        /// equality for all <see cref="Arguments"/>.
        /// </summary>
        /// <param name="other">The invocation to compare against.</param>
        /// <returns><see langword="true"/> if the invocations are equal, <see langword="false"/> otherwise.</returns>
        public bool Equals(IMethodInvocation? other)
            => other != null && ReferenceEquals(Target, other.Target) && MethodBase.Equals(other.MethodBase) && Arguments.Equals(other.Arguments);

        /// <summary>
        /// Tests the current invocation against another for equality, taking into account the target object 
        /// for reference equality, the object equality of both <see cref="MethodBase"/> and the sequence and 
        /// equality for all <see cref="Arguments"/>.
        /// </summary>
        /// <returns><see langword="true"/> if the invocations are equal, <see langword="false"/> otherwise.</returns>
        public bool Equals(MethodInvocation? other)
            => Equals((IMethodInvocation?)other);

        /// <summary>
        /// Tests the current invocation against another for equality, taking into account the target object 
        /// for reference equality, the object equality of both <see cref="MethodBase"/> and the sequence and 
        /// equality for all <see cref="Arguments"/>.
        /// </summary>
        /// <returns><see langword="true"/> if the invocations are equal, <see langword="false"/> otherwise.</returns>
        public override bool Equals(object? obj)
            => Equals(obj as IMethodInvocation);

        /// <summary>
        /// Gets the hash code for the current invocation, including the <see cref="Target"/>, <see cref="MethodBase"/> 
        /// and <see cref="Arguments"/>.
        /// </summary>
        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(RuntimeHelpers.GetHashCode(Target));
            hash.Add(MethodBase);
            hash.Add(Arguments);
            return hash.ToHashCode();
        }

        #endregion
    }
}